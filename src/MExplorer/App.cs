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
    const string Marker = "MExplorer";

    public static void Apply(bool winE, bool newWindowAsTab)
    {
        var exe = Environment.ProcessPath ?? Application.ExecutablePath;
        Set(WinERoot, WinERoot + @"\shell\opennewwindow\command", winE, $"\"{exe}\"");
        Set(NewWinRoot, NewWinRoot + @"\command", newWindowAsTab, $"\"{exe}\" \"%1\"");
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
