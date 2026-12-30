using System.Net;
using System.Net.Sockets;
using System.Buffers.Binary;

namespace Checkin;

// Offline, authoritative wildcard for hotspot clients. No upstream queries or query logs.
public sealed class LocalDns : IDisposable
{
    readonly UdpClient udp;
    readonly TcpListener tcp;
    public int TcpPort => ((IPEndPoint)tcp.LocalEndpoint).Port;
    public int UdpPort => ((IPEndPoint)udp.Client.LocalEndPoint!).Port;
    readonly CancellationTokenSource stop = new();
    public static byte[]? Answer(byte[] q, IPAddress ip)
    {
        if (q.Length < 17 || (q[2] & 0xf8) != 0 || q[4] != 0 || q[5] != 1) return null;
        int pos = 12;
        while (pos < q.Length && q[pos] != 0)
        {
            if (q[pos] > 63) return null;
            pos += q[pos] + 1;
        }
        if (pos > 266 || pos + 5 > q.Length || q[pos + 3] != 0 || q[pos + 4] != 1) return null;
        bool a = q[pos + 1] == 0 && q[pos + 2] == 1;
        var reply = q[..(pos + 5)];
        reply[2] = (byte)(0x84 | (q[2] & 1)); reply[3] = 0x80;
        Array.Clear(reply, 6, 6);
        if (!a) return reply;
        reply[7] = 1;
        return [.. reply, 192, 12, 0, 1, 0, 1, 0, 0, 0, 0, 0, 4, .. ip.GetAddressBytes()];
    }
    public LocalDns(IPAddress ip, int port)
    {
        udp = new(new IPEndPoint(ip, port));
        tcp = new(ip, port);
        try { tcp.Start(32); } catch { udp.Dispose(); throw; }
        var ct = stop.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
                try
                {
                    var q = await udp.ReceiveAsync(ct);
                    if (Answer(q.Buffer, ip) is { } bytes) await udp.SendAsync(bytes, q.RemoteEndPoint, ct);
                }
                catch (SocketException) when (!ct.IsCancellationRequested) { }
        }, ct);
        _ = Task.Run(async () =>
        {
            var gate = new SemaphoreSlim(12);
            while (!ct.IsCancellationRequested)
            {
                var client = await tcp.AcceptTcpClientAsync(ct);
                if (!gate.Wait(0)) { client.Dispose(); continue; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    using (var limit = CancellationTokenSource.CreateLinkedTokenSource(ct))
                        try
                        {
                            limit.CancelAfter(3000);
                            var s = client.GetStream();
                            var size = new byte[2];
                            await s.ReadExactlyAsync(size, limit.Token);
                            int n = BinaryPrimitives.ReadUInt16BigEndian(size);
                            if (n > 4096) return;
                            var q = new byte[n];
                            await s.ReadExactlyAsync(q, limit.Token);
                            if (Answer(q, ip) is { } bytes)
                            {
                                BinaryPrimitives.WriteUInt16BigEndian(size, (ushort)bytes.Length);
                                await s.WriteAsync(size, limit.Token);
                                await s.WriteAsync(bytes, limit.Token);
                            }
                        }
                        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException) { }
                        finally { if (!ct.IsCancellationRequested) gate.Release(); }
                });
            }
        }, ct);
    }
    public void Dispose() { stop.Cancel(); udp.Dispose(); tcp.Stop(); }
}
