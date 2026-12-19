using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace MExplorer;

public static class Log
{
    static readonly object Gate = new();
    public static string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MExplorer");
    public static void Write(string line)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Dir);
                var f = Path.Combine(Dir, "log.txt");
                if (File.Exists(f) && new FileInfo(f).Length > 512 * 1024) File.Delete(f);
                File.AppendAllText(f, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}");
            }
        }
        catch { }
    }
}

public sealed class Bookmark { public string name { get; set; } = ""; public string path { get; set; } = ""; }

/// Phần dùng chung: đường dẫn, cài đặt (lưu trong registry để add-on trong Explorer đọc được), bookmark.
public static class App
{
    public const string RegKey = @"Software\MExplorer";
    public static string? SmokeDir;
    public static Updater Updater = null!;
    public static Injector Injector = null!;
    public static Form Host = null!;   // cửa sổ ẩn để nhận lệnh trên luồng giao diện

    public static string DataDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "MExplorer");
    public static string BookmarkFile => Path.Combine(DataDir, "bookmarks.txt");
    public static string ExePath => Environment.ProcessPath ?? Application.ExecutablePath;

    public static string Version
    {
        get
        {
            var v = typeof(App).Assembly.GetName().Version;
            return v == null ? "2.0.0" : $"{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    // ---------------------------------------------------------------- registry

    public static int GetInt(string name, int def)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RegKey); return k?.GetValue(name) is int v ? v : def; }
        catch { return def; }
    }

    public static void SetInt(string name, int v)
    {
        try { using var k = Registry.CurrentUser.CreateSubKey(RegKey); k.SetValue(name, v, RegistryValueKind.DWord); } catch (Exception ex) { Log.Write("SetInt: " + ex.Message); }
    }

    public static string GetStr(string name)
    {
        try { using var k = Registry.CurrentUser.OpenSubKey(RegKey); return k?.GetValue(name) as string ?? ""; }
        catch { return ""; }
    }

    public static void SetStr(string name, string v)
    {
        try { using var k = Registry.CurrentUser.CreateSubKey(RegKey); k.SetValue(name, v); } catch (Exception ex) { Log.Write("SetStr: " + ex.Message); }
    }

    public static bool AutoMerge { get => GetInt("AutoMerge", 1) != 0; set => SetInt("AutoMerge", value ? 1 : 0); }
    public static bool TabsInTitle { get => GetInt("TabsInTitle", 1) != 0; set => SetInt("TabsInTitle", value ? 1 : 0); }
    public static bool StartWithWindows { get => GetInt("StartWithWindows", 1) != 0; set { SetInt("StartWithWindows", value ? 1 : 0); ApplyStartup(); } }

    public static bool Dark
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
            }
            catch { return false; }
        }
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static void ApplyStartup()
    {
        if (SmokeDir != null) return;
        try
        {
            using var k = Registry.CurrentUser.CreateSubKey(RunKey);
            if (StartWithWindows) k.SetValue("MExplorer", $"\"{ExePath}\" --background");
            else k.DeleteValue("MExplorer", false);
        }
        catch (Exception ex) { Log.Write("ApplyStartup: " + ex.Message); }
    }

    /// Ghi các thông tin add-on trong Explorer cần (đường dẫn app, phiên bản).
    public static void WriteHostInfo()
    {
        SetStr("HostPath", ExePath);
        SetStr("Version", Version);
        if (GetInt("AutoMerge", -1) == -1) SetInt("AutoMerge", 1);
        if (GetInt("TabsInTitle", -1) == -1) SetInt("TabsInTitle", 1);
    }

    /// Khi gỡ app: dọn hết những gì đã ghi vào Windows.
    public static void Uninstall()
    {
        LegacyIntegration.Remove();
        try { using var k = Registry.CurrentUser.CreateSubKey(RunKey); k.DeleteValue("MExplorer", false); } catch { }
        Injector.DetachAll();
        try { Registry.CurrentUser.DeleteSubKeyTree(RegKey, false); } catch { }
    }

    // ---------------------------------------------------------------- bookmark (file chung với add-on)

    public static List<Bookmark> LoadBookmarks()
    {
        var list = new List<Bookmark>();
        try
        {
            if (!File.Exists(BookmarkFile)) return list;
            foreach (var line in File.ReadAllLines(BookmarkFile, Encoding.UTF8))
            {
                int t = line.IndexOf('\t');
                if (t <= 0 || t == line.Length - 1) continue;
                list.Add(new Bookmark { name = line[..t], path = line[(t + 1)..] });
            }
        }
        catch (Exception ex) { Log.Write("LoadBookmarks: " + ex.Message); }
        return list;
    }

    public static void SaveBookmarks(IEnumerable<Bookmark> list)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            var tmp = BookmarkFile + ".tmp";
            File.WriteAllLines(tmp, list.Where(b => b.path.Length > 0)
                .Select(b => b.name.Replace('\t', ' ').Replace('\n', ' ').Trim() + "\t" + b.path.Trim()), new UTF8Encoding(false));
            File.Move(tmp, BookmarkFile, true);
            Injector.BroadcastReload();
        }
        catch (Exception ex) { Log.Write("SaveBookmarks: " + ex.Message); }
    }

    /// Bản 1.x lưu bookmark trong settings.json → chuyển sang file bookmark của bản 2.
    public static void MigrateFromV1()
    {
        try
        {
            var old = Path.Combine(DataDir, "settings.json");
            if (File.Exists(BookmarkFile) || !File.Exists(old)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(old));
            if (!doc.RootElement.TryGetProperty("Bookmarks", out var arr) || arr.ValueKind != JsonValueKind.Array) return;
            var list = new List<Bookmark>();
            foreach (var b in arr.EnumerateArray())
            {
                var name = b.TryGetProperty("Name", out var n) ? n.GetString() ?? "" : "";
                var path = b.TryGetProperty("Path", out var p) ? p.GetString() ?? "" : "";
                if (path.Length > 0) list.Add(new Bookmark { name = name.Length > 0 ? name : path, path = path });
            }
            if (list.Count > 0) { SaveBookmarks(list); Log.Write($"Migrated {list.Count} bookmarks from v1"); }
        }
        catch (Exception ex) { Log.Write("MigrateFromV1: " + ex.Message); }
    }

    // ---------------------------------------------------------------- Explorer

    public static void RestartExplorer()
    {
        try
        {
            foreach (var p in Process.GetProcessesByName("explorer")) { try { p.Kill(); p.WaitForExit(5000); } catch { } }
            Thread.Sleep(800);
            if (Process.GetProcessesByName("explorer").Length == 0) Process.Start(new ProcessStartInfo("explorer.exe") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write("RestartExplorer: " + ex.Message); }
    }

    public static void OpenFolderOptions()
    {
        try { Process.Start(new ProcessStartInfo("rundll32.exe", "shell32.dll,Options_RunDLL 0") { UseShellExecute = false }); }
        catch (Exception ex) { Log.Write("FolderOptions: " + ex.Message); }
    }

    public static void OpenInExplorer(string path)
    {
        try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + path.Trim().Trim('"') + "\"") { UseShellExecute = false }); }
        catch (Exception ex) { Log.Write("OpenInExplorer: " + ex.Message); }
    }
}

/// Chỉ chạy 1 MExplorer: lần mở sau gửi lệnh (vd "--settings") sang app đang chạy.
public static class SingleInstance
{
    static Mutex? _mutex;
    static string Name => "MExplorer2-" + new string(Environment.UserName.Where(char.IsLetterOrDigit).ToArray());

    public static bool TryBecomePrimary()
    {
        _mutex = new Mutex(true, @"Local\" + Name, out bool created);
        return created;
    }

    public static bool Send(string command)
    {
        try
        {
            AllowSetForegroundWindow(-1);
            using var c = new NamedPipeClientStream(".", Name, PipeDirection.Out);
            c.Connect(2500);
            var bytes = Encoding.UTF8.GetBytes(command);
            c.Write(bytes, 0, bytes.Length);
            return true;
        }
        catch { return false; }
    }

    public static void Listen(Action<string> onCommand)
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
                    onCommand(r.ReadToEnd());
                }
                catch (Exception ex) { Log.Write("Pipe: " + ex.Message); Thread.Sleep(500); }
            }
        }) { IsBackground = true };
        t.Start();
    }

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
}

/// Bản 1.x có thể đã đổi Win+E / "mở thư mục" sang MExplorer → trả lại cho Explorer gốc.
public static class LegacyIntegration
{
    const string Marker = "MExplorer";

    public static void Remove()
    {
        RemoveIfOurs(@"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}", @"\shell\opennewwindow\command");
        RemoveIfOurs(@"Software\Classes\Folder\shell\opennewwindow", @"\command");
        RemoveIfOurs(@"Software\Classes\Directory\shell\open", @"\command");
        RemoveIfOurs(@"Software\Classes\Drive\shell\open", @"\command");
        RestoreDefaultVerb(@"Software\Classes\Directory\shell");
        RestoreDefaultVerb(@"Software\Classes\Drive\shell");
    }

    static void RemoveIfOurs(string root, string commandSuffix)
    {
        try
        {
            bool ours;
            using (var k = Registry.CurrentUser.OpenSubKey(root + commandSuffix)) ours = k?.GetValue(Marker) != null;
            if (ours) { Registry.CurrentUser.DeleteSubKeyTree(root, false); Log.Write("Removed legacy " + root); }
        }
        catch (Exception ex) { Log.Write("Legacy: " + ex.Message); }
    }

    static void RestoreDefaultVerb(string key)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(key, true);
            if (k?.GetValue(Marker) != null) { k.DeleteValue("", false); k.DeleteValue(Marker, false); Log.Write("Restored default verb " + key); }
        }
        catch (Exception ex) { Log.Write("Legacy verb: " + ex.Message); }
    }
}
