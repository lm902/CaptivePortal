using System.Net;
using System.Text.RegularExpressions;

namespace Checkin;

public record Hotspot(string Device, IPAddress Address)
{
    public string Home => $"http://{Address}:8080/";
    public static bool Allowed(string name, IPAddress ip) =>
        Regex.IsMatch(name, @"\A(?:ap|wlan|swlan|softap|wifi|br_ap|ap_br|bridge|br_softap|wlan_ap)[a-zA-Z0-9_.-]{0,6}\z") &&
        ip.GetAddressBytes() is [10, _, _, _] or [192, 168, _, _] or [172, >= 16 and <= 31, _, _];

    // Only touch our own named chains and exact interface-specific jumps.
    public string Rules(bool enable)
    {
        if (!Allowed(Device, Address)) throw new ArgumentException("无效热点接口");
        var lines = new List<string> { "export PATH=/system/bin:/system/xbin:$PATH", "set -e", "rc=0" };
        void Chain(string bin, string table, string parent, string name, string[] entries)
        {
            string prefix = $"{bin} -w 3 -t {table}";
            string jump = $"{parent} -i {Device} -j {name}";
            if (enable)
            {
                lines.Add($"{prefix} -N {name}");
                foreach (var entry in entries) lines.Add($"{prefix} -A {name} {entry}");
                lines.Add($"{prefix} -I {parent} 1 -i {Device} -j {name}");
                lines.Add($"{prefix} -C {jump}");
            }
            else
            {
                lines.Add($"{prefix} -S {parent} >/dev/null || rc=1");
                lines.Add($"if {prefix} -S {name} >/dev/null 2>&1; then");
                lines.Add($"  if {prefix} -C {jump} 2>/dev/null; then {prefix} -D {jump} || rc=1; fi");
                lines.Add($"  {prefix} -F {name} || rc=1");
                lines.Add($"  {prefix} -X {name} || rc=1");
                lines.Add("fi");
            }
        }
        void Block()
        {
            Chain("iptables", "filter", "FORWARD", "LM902_F", ["-j DROP"]);
            Chain("ip6tables", "filter", "FORWARD", "LM902_F", ["-j DROP"]);
        }
        if (enable) Block();
        Chain("iptables", "nat", "PREROUTING", "LM902_WEB", [
            "-p udp --dport 53 -j REDIRECT --to-ports 1053",
            "-p tcp --dport 53 -j REDIRECT --to-ports 1053",
            "-p tcp --dport 80 -j REDIRECT --to-ports 8081",
            "-p tcp --dport 443 -j REDIRECT --to-ports 8443"]);
        if (!enable) Block();
        lines.Add("exit $rc");
        return string.Join('\n', lines);
    }
}
