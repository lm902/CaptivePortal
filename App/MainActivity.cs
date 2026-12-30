using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Android.Widget;
using Checkin;

namespace EventApp;

[Activity(MainLauncher = true, Exported = true, LaunchMode = LaunchMode.SingleTask)]
public sealed class MainActivity : Activity
{
    static WeakReference<MainActivity>? current;
    public static void CloseScreen() { if (current?.TryGetTarget(out var a) == true) a.FinishAndRemoveTask(); }
    T V<T>(int id) where T : View => FindViewById<T>(id)!;
    ISharedPreferences Prefs => GetSharedPreferences("settings", FileCreationMode.Private)!;
    Entry[] rows = [], all = [];
    bool painting;
    const string Lan = "android.permission.ACCESS_LOCAL_NETWORK";
    bool Allowed => Build.VERSION.SdkInt < (BuildVersionCodes)37 || CheckSelfPermission(Lan) == Permission.Granted;
    void Tip(string msg) => Toast.MakeText(this, msg, ToastLength.Long)!.Show();
    void Confirm(string title, string text, Action action) => new AlertDialog.Builder(this)!
        .SetTitle(title)!.SetMessage(text)!.SetNegativeButton("取消", (_, _) => Paint())!
        .SetPositiveButton("确认", (_, _) => action())!.Show();
    void Start()
    {
        StartForegroundService(new Intent(this, typeof(Host)));
        Host.Current?.Detect();
    }
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        current = new(this);
        SetContentView(Resource.Layout.activity_main);
        Window!.InsetsController?.SetSystemBarsAppearance((int)WindowInsetsControllerAppearance.LightStatusBars, (int)WindowInsetsControllerAppearance.LightStatusBars);
        // Keep the records and bottom controls reachable in landscape and split screen.
        var root = V<View>(Resource.Id.root);
        root.LayoutChange += (_, _) =>
        {
            var top = V<ScrollView>(Resource.Id.top);
            if (top.ChildCount == 0 || root.Height <= 0) return;
            var child = top.GetChildAt(0)!;
            int height = Math.Min(child.MeasuredHeight, (int)(root.Height * 0.47));
            if (height > 0 && top.LayoutParameters!.Height != height)
            {
                var p = top.LayoutParameters!;
                p.Height = height;
                top.LayoutParameters = p;
            }
        };
        var list = V<ListView>(Resource.Id.rows);
        list.EmptyView = V<TextView>(Resource.Id.empty);
        var unique = V<Switch>(Resource.Id.unique);
        unique.Checked = Prefs.GetBoolean("unique", false);
        unique.CheckedChange += (_, _) => { Prefs.Edit()!.PutBoolean("unique", unique.Checked)!.Apply(); Present(); };
        V<Button>(Resource.Id.pick).Click += (_, _) => StartActivityForResult(
            new Intent(Intent.ActionOpenDocumentTree).AddFlags(ActivityFlags.GrantReadUriPermission | ActivityFlags.GrantPersistableUriPermission), 10);
        V<Button>(Resource.Id.network).Click += (_, _) => Choose();
        V<Button>(Resource.Id.refresh).Click += (_, _) =>
        {
            if (!Allowed) RequestPermissions([Lan], 20);
            else Host.Current?.Detect();
        };
        V<Button>(Resource.Id.preview).Click += (_, _) =>
        {
            try { StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse("http://127.0.0.1:8080/"))); }
            catch { Tip("找不到浏览器"); }
        };
        V<Button>(Resource.Id.quit).Click += (_, _) => Confirm("退出服务", "停止签到并恢复网络，系统热点状态保持不变。", () =>
        {
            if (Host.Current is { } host) _ = host.Set(false, true); else FinishAndRemoveTask();
        });
        V<Switch>(Resource.Id.portal).CheckedChange += (_, e) =>
        {
            if (painting || Host.Current is not { } host) return;
            bool enable = e.IsChecked; Paint();
            if (!enable) { _ = host.Set(false); return; }
            if (!Allowed) { RequestPermissions([Lan], 20); return; }
            if (host.Site is not { } h) { Choose(); return; }
            if (!Prefs.Contains("tree")) { Tip("请先选择包含 index.html 的目录"); return; }
            Confirm("开启签到引导", $"请确认 {h.Device}（{h.Address}）是活动热点。连接设备将不能通过此热点上网。请勿选择普通 Wi-Fi 接口。", () => { if (host.Site == h) _ = host.Set(true); });
        };
        V<Button>(Resource.Id.copy).Click += (_, _) =>
        {
            var csv = Records.Csv(rows);
            if (System.Text.Encoding.Unicode.GetByteCount(csv) > 750000) { Tip("内容过大，无法安全复制到系统剪贴板"); return; }
            try
            {
                ((ClipboardManager)GetSystemService(ClipboardService)!).PrimaryClip = ClipData.NewPlainText("签到记录", csv);
                Tip($"已复制 {rows.Length} 条记录");
            }
            catch { Tip("复制失败，请检查剪贴板权限或数据大小"); }
        };
        V<Button>(Resource.Id.clear).Click += (_, _) => Confirm("清空全部记录", $"当前共 {all.Length} 条，包括去重隐藏的记录。确认后不可撤销。", () =>
        {
            try { Host.Database.ClearAll(); } catch { Tip("清空失败，请检查设备存储"); }
        });
        var permissions = new List<string>();
        if (!Allowed) permissions.Add(Lan);
        if (CheckSelfPermission("android.permission.POST_NOTIFICATIONS") != Permission.Granted) permissions.Add("android.permission.POST_NOTIFICATIONS");
        if (permissions.Count != 0) RequestPermissions(permissions.ToArray(), 20);
        else Start();
    }
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        Start(); Paint();
    }
    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != 10 || resultCode != Result.Ok || data?.Data is not { } uri) return;
        try
        {
            var old = Prefs.GetString("tree", null);
            ContentResolver!.TakePersistableUriPermission(uri, ActivityFlags.GrantReadUriPermission);
            Prefs.Edit()!.PutString("tree", uri.ToString())!.Apply();
            if (old != null && old != uri.ToString())
                try { ContentResolver.ReleasePersistableUriPermission(Android.Net.Uri.Parse(old)!, ActivityFlags.GrantReadUriPermission); } catch { }
            Paint();
            using var file = Filesite.Open(this, ["index.html"])?.Body;
            if (file == null) Tip("目录中缺少 index.html");
        }
        catch { Tip("无法读取此目录，请重新选择"); }
    }
    protected override void OnStart()
    {
        base.OnStart(); Host.Changed += Paint; Storage.Changed += Reload;
        Paint(); Reload();
    }
    protected override void OnStop()
    {
        Host.Changed -= Paint; Storage.Changed -= Reload; base.OnStop();
    }
    void Choose()
    {
        try
        {
            var options = Network.Candidates();
            if (options.Length == 0) { Tip("未发现热点地址，请先手动开启系统热点"); return; }
            new AlertDialog.Builder(this)!.SetTitle("请选择活动热点接口")!.SetItems(
                options.Select(h => $"{h.Device}   {h.Address}").ToArray(), (_, e) =>
                {
                    var h = options[e.Which];
                    Prefs.Edit()!.PutString("device", h.Device)!.Apply();
                    Host.Current?.Bind(h);
                })!.Show();
        }
        catch (Exception e) { Tip(e.Message); }
    }
    void Paint()
    {
        painting = true;
        var host = Host.Current;
        var portal = V<Switch>(Resource.Id.portal);
        portal.Checked = host?.Active == true;
        portal.Enabled = host?.Busy == false;
        foreach (int id in new[] { Resource.Id.network, Resource.Id.refresh, Resource.Id.pick })
            V<Button>(id).Enabled = portal.Enabled && !portal.Checked;
        V<Button>(Resource.Id.quit).Enabled = host?.Busy != true;
        V<TextView>(Resource.Id.state).Text = host switch
        {
            null => "正在启动服务…", { Busy: true } => "正在配置网络，请稍候…",
            { Active: true } => $"{host.Site?.Device}  ·  已开启引导和断网规则",
            { Online: true } => $"{host.Site?.Device}  ·  HTTP 运行中，引导已关闭",
            _ => "请开启系统热点，刷新或选择接口"
        };
        V<TextView>(Resource.Id.address).Text = host?.Site?.Home ?? "http://127.0.0.1:8080/";
        var tree = Prefs.GetString("tree", null);
        V<TextView>(Resource.Id.folder).Text = tree == null ? "请选择静态文件夹" : Android.Net.Uri.Parse(tree)?.LastPathSegment;
        var error = V<TextView>(Resource.Id.error);
        error.Text = Allowed ? host?.Error : "缺少局域网权限，请点击刷新授权";
        error.Visibility = string.IsNullOrEmpty(error.Text) ? ViewStates.Gone : ViewStates.Visible;
        painting = false;
    }
    int version;
    void Reload()
    {
        int ticket = Interlocked.Increment(ref version);
        _ = Task.Run(async () =>
        {
            await Task.Delay(80);
            if (ticket != version) return;
            Entry[] snapshot;
            try { snapshot = Host.Database.Read(); }
            catch { RunOnUiThread(() => Tip("读取记录失败，请检查设备存储")); return; }
            RunOnUiThread(() => { if (ticket == version && !IsDestroyed) { all = snapshot; Present(); } });
        });
    }
    void Present()
    {
        rows = Records.View(all, V<Switch>(Resource.Id.unique).Checked);
        V<TextView>(Resource.Id.count).Text = $"签到记录  {rows.Length} / {all.Length}";
        V<ListView>(Resource.Id.rows).Adapter = new RowAdapter(this, rows);
        V<Button>(Resource.Id.copy).Enabled = rows.Length > 0;
        V<Button>(Resource.Id.clear).Enabled = all.Length > 0;
        V<Button>(Resource.Id.clear).Alpha = all.Length > 0 ? 1f : 0.48f;
        V<Button>(Resource.Id.copy).Alpha = rows.Length > 0 ? 1f : 0.48f;
    }
}

sealed class RowAdapter(Activity activity, Entry[] rows) : BaseAdapter<Entry>
{
    public override int Count => rows.Length;
    public override Entry this[int position] => rows[position];
    public override long GetItemId(int position) => position;
    public override View GetView(int position, View? convertView, ViewGroup? parent)
    {
        var view = convertView ?? activity.LayoutInflater.Inflate(Resource.Layout.entry, parent, false)!;
        var data = view.FindViewById<TextView>(Android.Resource.Id.Text1)!;
        data.Text = rows[position].Data;
        data.SetMaxLines(3);
        view.FindViewById<TextView>(Android.Resource.Id.Text2)!.Text = rows[position].Time;
        return view;
    }
}
