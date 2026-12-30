using Android.App;
using Android.Content;
using Android.OS;
using Checkin;
using System.Net;
using System.Security.Cryptography.X509Certificates;

namespace EventApp;

[Service(Name = "cn.lm902.captiveportal.Host", Exported = false)]
public sealed class Host : Service
{
    public static Host? Current { get; private set; }
    public static event Action? Changed;

    static readonly Lazy<Storage> db = new(() => new Storage(Application.Context));
    internal static Storage Database => db.Value;
    public Hotspot? Site { get; private set; }
    public bool Active { get; private set; }
    public bool Busy { get; private set; }
    public string Error { get; private set; } = "";
    public bool Online => http != null;
    Web web = null!;
    Listener? http, local, redirect, secure;
    LocalDns? dns;
    X509Certificate2? cert;
    const string channel = "checkin";
    ISharedPreferences Prefs => GetSharedPreferences("settings", FileCreationMode.Private)!;
    public override IBinder? OnBind(Intent? intent) => null;
    Notification Note()
    {
        var flags = PendingIntentFlags.Immutable | PendingIntentFlags.UpdateCurrent;
        var open = PendingIntent.GetActivity(this, 0, new Intent(this, typeof(MainActivity)), flags);
        var exit = PendingIntent.GetService(this, 1, new Intent(this, typeof(Host)).SetAction("exit"), flags);
        return new Notification.Builder(this, channel).SetContentTitle(Active ? "热点签到 · 引导已开启" : "热点签到")
            .SetSmallIcon(Resource.Drawable.mark).SetContentText(Site?.Home ?? "本机服务 · 127.0.0.1:8080")
            .SetContentIntent(open).SetOngoing(true).AddAction(new Notification.Action.Builder(
                Android.Graphics.Drawables.Icon.CreateWithResource(this, Resource.Drawable.mark), "退出", exit).Build()).Build();
    }
    public override void OnCreate()
    {
        base.OnCreate();
        var manager = GetSystemService(NotificationService) as NotificationManager;
        manager!.CreateNotificationChannel(new NotificationChannel(channel, "签到服务", NotificationImportance.Low));
        StartForeground(902, Note());
        Current = this;
        web = new(parts => Filesite.Open(this, parts), Database.Add);
        try { local = new(IPAddress.Loopback, 8080, web); Detect(); }
        catch (Exception e) { Error = e.Message; }
        Changed?.Invoke();
    }
    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == "exit") _ = Set(false, true);
        return StartCommandResult.NotSticky;
    }
    void UpdateNote()
    {
        (GetSystemService(NotificationService) as NotificationManager)!.Notify(902, Note());
        Changed?.Invoke();
    }
    public void Detect()
    {
        if (Busy || Active) return;
        try
        {
            var candidates = Network.Candidates();
            var match = candidates.FirstOrDefault(c => c.Device == Prefs.GetString("device", ""));
            match ??= candidates.FirstOrDefault(c => c.Device != "wlan0");
            Bind(match);
        }
        catch (Exception e) { Error = e.Message; UpdateNote(); }
    }
    public void Bind(Hotspot? h)
    {
        if (Busy || Active) return;
        Error = "";
        if (h != Site || http == null)
        {
            http?.Dispose(); http = null; Site = null;
            try
            {
                if (h != null) { http = new(h.Address, 8080, web); Site = h; }
            }
            catch (Exception e) { Error = e.Message; }
        }
        UpdateNote();
    }
    void ClosePortal()
    {
        dns?.Dispose(); secure?.Dispose(); redirect?.Dispose(); cert?.Dispose();
        dns = null; secure = null; redirect = null; cert = null;
    }
    public async Task Set(bool enable, bool exit = false)
    {
        if (Busy) return;
        Busy = true; Error = ""; UpdateNote();
        bool attempted = false;
        try
        {
            var h = Site;
            if (enable && !Active)
            {
                if (h == null || !Network.Candidates().Contains(h)) throw new InvalidOperationException("请刷新并确认热点接口");
                await Task.Run(() =>
                {
                    using var index = Filesite.Open(this, ["index.html"])?.Body ?? throw new InvalidOperationException("找不到 index.html");
                });
                cert = await Task.Run(() => LocalTls.Certificate(h.Address));
                redirect = new(h.Address, 8081, web, h.Home);
                secure = new(h.Address, 8443, web, h.Home, cert);
                dns = new(h.Address, 1053);
                attempted = true;
                await Network.Apply(h, true);
                Active = true;
            }
            else if (!enable && Active)
            {
                await Network.Apply(h!, false);
                Active = false; ClosePortal();
            }
            if (exit) { StopSelf(); MainActivity.CloseScreen(); }
        }
        catch (Exception e)
        {
            Error = e.Message;
            if (enable)
            {
                if (attempted)
                {
                    try { await Network.Apply(Site!, false); }
                    catch { Active = true; Error += " · 请关闭开关重试清理"; }
                }
                if (!Active) ClosePortal();
            }
        }
        finally { Busy = false; UpdateNote(); }
    }
    public override void OnDestroy()
    {
        Current = null; ClosePortal(); http?.Dispose(); local?.Dispose();
        StopForeground(StopForegroundFlags.Remove);
        base.OnDestroy(); Changed?.Invoke();
    }
}
