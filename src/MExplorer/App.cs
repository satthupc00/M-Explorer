using System.IO.Pipes;
using System.Text;
using Microsoft.Win32;

namespace MExplorer;

/// Phần dùng chung cho mọi cửa sổ MExplorer.
public static class App
{
    public static Settings Settings = new();
    public static Updater Updater = null!;
    /// Các cửa sổ đang mở, cửa sổ dùng gần nhất nằm cuối.
    public static readonly List<MainForm> Windows = new();
    public static string? SmokeDir;
    public static bool UpdateChecked;
    /// Cách gắn khung Explorer (dùng để thử nghiệm khi build): f = khung + cây thư mục, s = site, b = option trước Initialize
    public static string Variant = "fs";
    public static bool Probe;
    /// Cửa sổ dự phòng đã tạo sẵn giao diện (ẩn), dùng khi tách tab để hiện ra ngay.
    public static MainForm? Spare;
    static Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment>? _env;

    /// Dùng chung 1 môi trường WebView2 cho mọi cửa sổ (tạo cửa sổ mới nhanh hơn).
    public static Task<Microsoft.Web.WebView2.Core.CoreWebView2Environment> WebEnvironment() =>
        _env ??= Microsoft.Web.WebView2.Core.CoreWebView2Environment.CreateAsync(null, Path.Combine(Log.Dir, "WebView2"),
            new Microsoft.Web.WebView2.Core.CoreWebView2EnvironmentOptions("--enable-lcd-text"));

    public static void PrepareSpare()
    {
        if (Spare != null || Windows.Count == 0) return;
        try { Spare = new MainForm(null, spare: true); Spare.Prewarm(); }
        catch (Exception ex) { Log.Write("Spare: " + ex.Message); Spare = null; }
    }

    /// Lấy 1 cửa sổ mới (ưu tiên cửa sổ dự phòng), rồi chuẩn bị sẵn cửa sổ dự phòng tiếp theo.
    public static MainForm TakeWindow(Rectangle bounds)
    {
        MainForm w;
        if (Spare != null && !Spare.IsDisposed) { w = Spare; Spare = null; w.MakeReal(bounds); }
        else w = new MainForm(bounds);
        var t = new System.Windows.Forms.Timer { Interval = 1500 };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); PrepareSpare(); };
        t.Start();
        return w;
    }

    public static bool Dark => Settings.Theme switch { "light" => false, "system" => SystemDark(), _ => true };

    static bool SystemDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    public static MainForm? Current => Windows.LastOrDefault();
    public static void Touch(MainForm f) { if (Windows.Remove(f)) Windows.Add(f); }
    public static void PushAll() { foreach (var w in Windows.ToList()) w.PushState(); }

    public static void ApplyTheme()
    {
        Shell.SetAppMode(Dark);
        foreach (var w in Windows.ToList()) w.ApplyTheme();
        Spare?.ApplyTheme();
    }
}

/// Chỉ chạy 1 MExplorer: lần mở sau gửi đường dẫn sang app đang chạy để mở thành tab.
public static class SingleInstance
{
    static Mutex? _mutex;
    static string Name => "MExplorer-" + new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());

    public static bool TryBecomePrimary()
    {
        _mutex = new Mutex(true, @"Local\" + Name, out bool created);
        return created;
    }

    public static bool SendToPrimary(string path)
    {
        try
        {
            Shell.AllowSetForegroundWindow(-1);
            using var c = new NamedPipeClientStream(".", Name, PipeDirection.Out);
            c.Connect(2500);
            var bytes = Encoding.UTF8.GetBytes(path);
            c.Write(bytes, 0, bytes.Length);
            return true;
        }
        catch { return false; }
    }

    public static void Listen(Action<string> onPath)
    {
        var t = new Thread(() =>
        {
            while (true)
            {
                try
                {
                    using var s = new NamedPipeServerStream(Name, PipeDirection.In, 1);
                    s.WaitForConnection();
                    using var r = new StreamReader(s, Encoding.UTF8);
                    onPath(r.ReadToEnd());
                }
                catch (Exception ex) { Log.Write("Pipe: " + ex.Message); Thread.Sleep(500); }
            }
        }) { IsBackground = true };
        t.Start();
    }
}

/// Gắn MExplorer vào Windows (chỉ ghi trong phần registry của người dùng hiện tại, gỡ lại được).
public static class ShellIntegration
{
    const string WinERoot = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}";
    const string NewWinRoot = @"Software\Classes\Folder\shell\opennewwindow";
    const string DirOpenRoot = @"Software\Classes\Directory\shell\open";
    const string DriveOpenRoot = @"Software\Classes\Drive\shell\open";
    const string Marker = "MExplorer";

    public static void Apply(bool winE, bool newWindowAsTab, bool openFolders)
    {
        var exe = Environment.ProcessPath ?? Application.ExecutablePath;
        Set(WinERoot, WinERoot + @"\shell\opennewwindow\command", winE, $"\"{exe}\"");
        Set(NewWinRoot, NewWinRoot + @"\command", newWindowAsTab, $"\"{exe}\" \"%1\"");
        // "Mở" thư mục / ổ đĩa từ app khác, desktop, hộp thoại… (lệnh "open" của Windows)
        Set(DirOpenRoot, DirOpenRoot + @"\command", openFolders, $"\"{exe}\" \"%1\"");
        Set(DriveOpenRoot, DriveOpenRoot + @"\command", openFolders, $"\"{exe}\" \"%1\"");
        // Windows để lệnh mặc định của thư mục / ổ đĩa là "none" → phải đặt "open" thì mở (double-click, app khác) mới đi qua lệnh trên
        SetDefaultVerb(@"Software\Classes\Directory\shell", openFolders);
        SetDefaultVerb(@"Software\Classes\Drive\shell", openFolders);
    }

    static void SetDefaultVerb(string key, bool on)
    {
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(key);
            bool ours = k.GetValue(Marker) != null;
            if (on && (ours || k.GetValue("") == null)) { k.SetValue("", "open"); k.SetValue(Marker, 1); }
            else if (!on && ours) { k.DeleteValue("", false); k.DeleteValue(Marker, false); }
        }
        catch (Exception ex) { Log.Write("SetDefaultVerb: " + ex.Message); }
    }

    static void Set(string root, string commandKey, bool on, string command)
    {
        try
        {
            if (on)
            {
                using var k = Registry.CurrentUser.CreateSubKey(commandKey);
                k.SetValue("", command);
                k.SetValue("DelegateExecute", "");
                k.SetValue(Marker, 1);
            }
            else
            {
                bool ours;
                using (var k = Registry.CurrentUser.OpenSubKey(commandKey)) ours = k?.GetValue(Marker) != null;
                if (ours) Registry.CurrentUser.DeleteSubKeyTree(root, false);
            }
        }
        catch (Exception ex) { Log.Write("ShellIntegration: " + ex.Message); }
    }
}
