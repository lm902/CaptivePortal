using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Checkin;

var rows = new ConcurrentQueue<string>();
var web = new Web(parts => string.Join("/", parts) switch
{
    "index.html" => new Resource(new MemoryStream("首页"u8.ToArray()), "text/html; charset=utf-8"),
    "assets/测试.js" => new Resource(new MemoryStream("ok"u8.ToArray()), "text/javascript"),
    _ => null
}, s => { if (s == "dbfail") throw new IOException(); rows.Enqueue(s); });
var loop = IPAddress.Loopback;
using var site = new Listener(loop, 0, web);
var home = $"http://127.0.0.1:{site.Port}/";
using var redirect = new Listener(loop, 0, web, home);
int count = 0;
void Test(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine($"PASS {++count} {name}");
}
async Task<string> Raw(string path, string verb = "GET", int? port = null)
{
    using var tcp = new TcpClient();
    await tcp.ConnectAsync(loop, port ?? site.Port);
    var stream = tcp.GetStream();
    await stream.WriteAsync(Encoding.UTF8.GetBytes($"{verb} {path} HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n"));
    return await new StreamReader(stream).ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(4));
}
foreach (var (path, status) in new (string, int)[]{
    ("/",200),("/assets/%E6%B5%8B%E8%AF%95.js",200),("/missing",404),("/%2e%2e/x",400),("/a%2fb",400),
    ("/a%5cb",400),("/a%00",400),("/checkin",400),("/checkin?x=data=",400),("/checkin?data=%",400),
    ("/checkin?data=%80",400),("/checkin?data=%ED%A0%80",400),("/checkin?data=%GG",400),("/checkin?data=dbfail",500)})
    Test((await Raw(path)).StartsWith($"HTTP/1.1 {status} "), path);
Test((await Raw("/")).EndsWith("首页"), "index bytes");
Test((await Raw("/checkin?data=X", "HEAD")).StartsWith("HTTP/1.1 405"), "no HEAD writes");
Test((await Raw("/checkin?data=X", "POST")).StartsWith("HTTP/1.1 405"), "no POST writes");
Test((await Raw("/checkin?data=X", port: redirect.Port)).Contains("Location: " + home), "external redirect");
Test(rows.IsEmpty, "no unintended writes");
foreach (var (raw, data) in new[] { ("A+B", "A+B"), ("A%2BB", "A+B"), ("%2520", "%20"), ("%26%3D", "&="), ("%E5%BC%A0%E4%B8%89", "张三"), ("", ""), ("%F0%9F%98%80", "😀") })
{
    var res = await Raw("/checkin?x=x&data=" + raw + "&y=0");
    Test(res.StartsWith("HTTP/1.1 204") && res.EndsWith("\r\n\r\n") && rows.Last() == data, "decode " + raw);
}
await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Raw("/checkin?data=same")));
Test(rows.Count(x => x == "same") == 20, "concurrent writes");
Entry[] entries = [new("1", "x"), new("2", "x"), new("3", "X"), new("4", "a,\n\""), new("5", "=1")];
var view = Records.View(entries, true);
Test(view.Length == 4 && view[0].Time == "1" && Records.View(entries, false).Length == 5, "first, ordinal, reversible");
Test(Records.Csv(view) == "签到时间,data\r\n\"1\",\"x\"\r\n\"3\",\"X\"\r\n\"4\",\"a,\n\"\"\"\r\n\"5\",\"'=1\"", "CSV escaping and formula guard");

var h = new Hotspot("ap0", IPAddress.Parse("192.168.43.1"));
Test(!Hotspot.Allowed("ap0;id", h.Address) && !Hotspot.Allowed("rmnet0", h.Address) && !Hotspot.Allowed("ap0", loop), "interface checks");
Test(h.Rules(true).Contains("ip6tables") && h.Rules(true).Contains("-i ap0") && !h.Rules(false).Contains("-F FORWARD"), "scoped dual-stack rules");
byte[] q = [0, 1, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0, 3, 119, 119, 119, 0, 0, 1, 0, 1];
var reply = LocalDns.Answer(q, h.Address)!;
Test(reply[7] == 1 && reply.TakeLast(4).SequenceEqual(h.Address.GetAddressBytes()), "local DNS A");
q[18] = 28;
Test(LocalDns.Answer(q, h.Address)![7] == 0, "local DNS AAAA");
Test(LocalDns.Answer(q[..17], h.Address) == null, "truncated DNS");
q[18] = 1;
using (var dns = new LocalDns(loop, 0))
using (var udp = new UdpClient())
using (var tcp = new TcpClient())
using (var deadline = new CancellationTokenSource(5000))
{
    var expected = LocalDns.Answer(q, loop)!;
    await udp.SendAsync(q, new IPEndPoint(loop, dns.UdpPort));
    var datagram = await udp.ReceiveAsync(deadline.Token);
    Test(datagram.Buffer.SequenceEqual(expected), "DNS UDP socket");
    await tcp.ConnectAsync(loop, dns.TcpPort, deadline.Token);
    var stream = tcp.GetStream();
    await stream.WriteAsync(new byte[] { 0, (byte)q.Length }, deadline.Token);
    await stream.WriteAsync(q, deadline.Token);
    var answer = new byte[expected.Length + 2];
    await stream.ReadExactlyAsync(answer, deadline.Token);
    Test(answer[1] == expected.Length && answer[2..].SequenceEqual(expected), "DNS TCP framing");
}
var rand = new Random(42);
for (int i = 0; i < 5000; i++)
{
    var sample = new byte[rand.Next(1, 600)];
    rand.NextBytes(sample);
    if (sample.Length > 12) { sample[2] = 0; sample[4] = 0; sample[5] = 1; }
    _ = LocalDns.Answer(sample, loop);
}
Test(true, "5000 malformed DNS packets handled");
Test((await Raw("/checkin?data=" + new string('x', 16400))).StartsWith("HTTP/1.1 431"), "header limit");
Test((await Raw("/", "HEAD")).EndsWith("\r\n\r\n"), "HEAD empty body");
Test((await Raw("/checkin?data=A%00B")).StartsWith("HTTP/1.1 204") && rows.Last() == "A\0B", "embedded null");
using (var unavailable = new Listener(loop, 0, new Web(_ => throw new IOException(), _ => { })))
    Test((await Raw("/", port: unavailable.Port)).StartsWith("HTTP/1.1 503"), "directory inaccessible");
using var cert = LocalTls.Certificate(loop); using var tls = new Listener(loop, 0, web, home, cert);
using var client = new HttpClient(new HttpClientHandler
{
    UseProxy = false,
    AllowAutoRedirect = false,
    ServerCertificateCustomValidationCallback = (_, c, _, _) => c?.Thumbprint == cert.Thumbprint
});
var result = await client.GetAsync($"https://127.0.0.1:{tls.Port}/");
Test(result.StatusCode == HttpStatusCode.Found && result.Headers.Location?.AbsoluteUri == home, "TLS local redirect with pinned test cert");
Console.WriteLine($"{count} checks passed");
