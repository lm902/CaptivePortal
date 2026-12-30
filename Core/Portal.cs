using System.Text;
using System.Net;
using System.Net.Sockets;
using System.Net.Security;
using System.Security.Cryptography.X509Certificates;

namespace Checkin;

public record Entry(string Time, string Data);
public static class Records
{
    public static Entry[] View(IEnumerable<Entry> rows, bool unique) =>
        (unique ? rows.DistinctBy(r => r.Data, StringComparer.Ordinal) : rows).ToArray();

    // Spreadsheet-safe copy. Raw values in SQLite remain unchanged.
    static string Field(string s)
    {
        if (s.TrimStart() is ['=' or '+' or '-' or '@', ..] || s is ['\t' or '\r' or '\n', ..])
            s = "'" + s;
        return "\"" + s.Replace("\"", "\"\"") + "\"";
    }
    public static string Csv(IEnumerable<Entry> rows) =>
        "签到时间,data\r\n" + string.Join("\r\n", rows.Select(r => Field(r.Time) + "," + Field(r.Data)));
}

public record Resource(Stream Body, string Mime);
public sealed class Web(Func<string[], Resource?> open, Action<string> save)
{
    static readonly UTF8Encoding Strict = new(false, true);
    public static string Decode(string raw)
    {
        var bytes = Strict.GetBytes(raw);
        int n = 0;
        for (int i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == '%')
            {
                if (i + 2 >= bytes.Length || !Uri.IsHexDigit((char)bytes[i + 1]) || !Uri.IsHexDigit((char)bytes[i + 2]))
                    throw new FormatException();
                bytes[n++] = (byte)(16 * Uri.FromHex((char)bytes[i + 1]) + Uri.FromHex((char)bytes[i + 2]));
                i += 2;
            }
            else bytes[n++] = bytes[i];
        }
        return Strict.GetString(bytes, 0, n);
    }

    static async Task Reply(Stream s, int code, string? redirect = null, Resource? file = null, bool head = false, CancellationToken ct = default)
    {
        string reason = code switch
        {
            200 => "OK",
            204 => "No Content",
            302 => "Found",
            400 => "Bad Request",
            404 => "Not Found",
            405 => "Method Not Allowed",
            431 => "Request Header Fields Too Large",
            503 => "Service Unavailable",
            _ => "Internal Server Error"
        };
        string extra = redirect == null ? "" : "Location: " + redirect + "\r\n";
        if (file != null) extra += "Content-Type: " + file.Mime + "\r\n";
        if (code == 405) extra += "Allow: GET, HEAD\r\n";
        await s.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {reason}\r\nConnection: close\r\nCache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nX-Content-Type-Options: nosniff\r\n{extra}\r\n"), ct);
        if (!head && file != null) await file.Body.CopyToAsync(s, ct);
    }

    public async Task Serve(Stream s, string home, bool redirectOnly, CancellationToken ct)
    {
        byte[] buf = new byte[16384];
        int used = 0, end;
        while ((end = buf.AsSpan(0, used).IndexOf("\r\n\r\n"u8)) < 0)
        {
            if (used == buf.Length) { await Reply(s, 431, ct: ct); return; }
            int read = await s.ReadAsync(buf.AsMemory(used), ct);
            if (read == 0) return;
            used += read;
        }
        if (redirectOnly) { await Reply(s, 302, home, ct: ct); return; }
        Resource? file = null;
        bool head = false;
        int status;
        try
        {
            var line = Strict.GetString(buf, 0, buf.AsSpan().IndexOf("\r\n"u8)).Split(' ');
            if (line.Length != 3 || !line[1].StartsWith('/') || line[1].StartsWith("//") || !line[2].StartsWith("HTTP/1."))
                throw new FormatException();
            head = line[0] == "HEAD";
            var target = line[1].Split('?', 2);
            if (line[0] != "GET" && !head) status = 405;
            else if (target[0] == "/checkin")
            {
                if (head) status = 405;
                else
                {
                    var param = target.ElementAtOrDefault(1)?.Split('&').FirstOrDefault(x => x.StartsWith("data=", StringComparison.Ordinal));
                    if (param == null) throw new FormatException();
                    string data = Decode(param[5..]);
                    try { save(data); status = 204; } catch { status = 500; }
                }
            }
            else
            {
                string[] parts = (target[0] == "/" ? "index.html" : target[0][1..]).Split('/').Select(Decode).ToArray();
                if (parts.Length > 32 || parts.Any(p => p is "" or "." or ".." || p.IndexOfAny(['/', '\\', '\0']) >= 0))
                    throw new FormatException();
                file = open(parts);
                status = file == null ? 404 : 200;
            }
        }
        catch (Exception ex) when (ex is FormatException or DecoderFallbackException) { status = 400; }
        catch { status = 503; }
        using (file?.Body) await Reply(s, status, file: file, head: head, ct: ct);
    }
}

// One listener per bound interface. Redirect listeners have no access to the check-in route.
public sealed class Listener : IDisposable
{
    readonly TcpListener tcp;
    readonly CancellationTokenSource quit = new();
    readonly SemaphoreSlim slots = new(48);
    public int Port => ((IPEndPoint)tcp.LocalEndpoint).Port;
    public Listener(IPAddress ip, int port, Web web, string home = "", X509Certificate2? cert = null)
    {
        tcp = new(ip, port);
        tcp.Start(64);
        _ = Task.Run(async () =>
        {
            try
            {
                while (!quit.IsCancellationRequested)
                {
                    var client = await tcp.AcceptTcpClientAsync(quit.Token);
                    if (!slots.Wait(0)) { client.Dispose(); continue; }
                    _ = Task.Run(async () =>
                    {
                        using (client)
                        using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(quit.Token))
                            try
                            {
                                timeout.CancelAfter(TimeSpan.FromSeconds(20));
                                var stream = client.GetStream();
                                using var tls = cert == null ? null : new SslStream(stream);
                                if (tls != null) await tls.AuthenticateAsServerAsync(new SslServerAuthenticationOptions { ServerCertificate = cert }, timeout.Token);
                                await web.Serve((Stream?)tls ?? stream, home, home.Length > 0, timeout.Token);
                                // A FIN before discarding excess request bytes preserves an error response.
                                if (tls != null) await tls.ShutdownAsync();
                                client.Client.Shutdown(SocketShutdown.Send);
                                if (stream.DataAvailable)
                                {
                                    byte[] discard = new byte[2048];
                                    for (int i = 0; i < 16 && stream.DataAvailable; i++)
                                        if (await stream.ReadAsync(discard, timeout.Token) == 0) break;
                                }
                            }
                            catch (Exception e) when (e is IOException or OperationCanceledException or System.Security.Authentication.AuthenticationException or SocketException or ObjectDisposedException) { }
                            finally { slots.Release(); }
                    });
                }
            }
            catch (Exception) when (quit.IsCancellationRequested) { }
        });
    }
    public void Dispose() { quit.Cancel(); tcp.Stop(); }
}
