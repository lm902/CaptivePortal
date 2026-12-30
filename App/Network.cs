using System.Net;
using System.Net.NetworkInformation;
using Checkin;

namespace EventApp;

static class Network
{
    public static Hotspot[] Candidates() => NetworkInterface.GetAllNetworkInterfaces()
        .SelectMany(n => n.GetIPProperties().UnicastAddresses.Select(a => new Hotspot(n.Name, a.Address)))
        .Where(h => Hotspot.Allowed(h.Device, h.Address))
        .OrderBy(h => h.Device == "wlan0").ThenBy(h => h.Device).ToArray();

    // Use Android's process API and one argument per field. No HTTP or folder input enters su.
    public static Task Apply(Hotspot h, bool enable) => Task.Run(async () =>
    {
        using var p = Java.Lang.Runtime.GetRuntime()!.Exec(new[] { "su", "-c", h.Rules(enable) })
            ?? throw new InvalidOperationException("无法启动 su");
        p.OutputStream?.Close();
        using var stderr = new StreamReader(p.ErrorStream!);
        using var stdout = new StreamReader(p.InputStream!);
        var error = Task.Run(stderr.ReadToEnd);
        var output = Task.Run(stdout.ReadToEnd);
        if (!p.WaitFor(45, Java.Util.Concurrent.TimeUnit.Seconds!))
        {
            p.DestroyForcibly();
            throw new TimeoutException("KernelSU 授权或操作超时");
        }
        await output;
        var message = (await error).Trim();
        if (p.ExitValue() != 0) throw new InvalidOperationException(message.Length > 0 ? message : "请检查 KernelSU 授权和防火墙支持");
    });
}
