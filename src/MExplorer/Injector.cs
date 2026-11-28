using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace MExplorer;

/// Gắn add-on (MExplorerHook.dll) vào mọi cửa sổ Explorer: mỗi luồng cửa sổ Explorer được móc 1 lần.
public sealed class Injector : IDisposable
{
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumProc(IntPtr h, IntPtr l);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryW(string path);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr mod, string name);
    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, IntPtr fn, IntPtr mod, uint tid);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr h);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern uint RegisterWindowMessage(string s);
    [DllImport("kernel32.dll")] static extern IntPtr OpenThread(uint access, bool inherit, uint tid);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    const uint EVENT_OBJECT_SHOW = 0x8002, WINEVENT_SKIPOWNPROCESS = 0x2;

    IntPtr _mod, _proc, _evHook;
    readonly Dictionary<uint, IntPtr> _hooks = new();
    readonly WinEventProc _cb;
    readonly System.Windows.Forms.Timer _cleanup = new() { Interval = 60000 };
    public string DllPath { get; private set; } = "";
    public bool Running => _proc != IntPtr.Zero;

    public Injector()
    {
        _cb = OnWinEvent;
        _cleanup.Tick += (_, _) => Cleanup();
    }

    /// Chép DLL ra chỗ riêng theo phiên bản (bản đang nạp trong Explorer không bị khoá khi cập nhật).
    static string PrepareDll()
    {
        var src = Path.Combine(AppContext.BaseDirectory, "MExplorerHook.dll");
        if (!File.Exists(src)) throw new FileNotFoundException("MExplorerHook.dll not found", src);
        var bytes = File.ReadAllBytes(src);
        var hash = Convert.ToHexString(SHA256.HashData(bytes))[..10];
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MExplorer", "hook");
        Directory.CreateDirectory(dir);
        var dst = Path.Combine(dir, $"MExplorerHook-{App.Version}-{hash}.dll");
        if (!File.Exists(dst)) File.WriteAllBytes(dst, bytes);
        foreach (var old in Directory.GetFiles(dir, "MExplorerHook-*.dll"))
            if (!string.Equals(old, dst, StringComparison.OrdinalIgnoreCase)) { try { File.Delete(old); } catch { /* đang nạp trong Explorer: xoá lần sau */ } }
        return dst;
    }

    public void Start()
    {
        if (Running) return;
        try
        {
            DllPath = PrepareDll();
            _mod = LoadLibraryW(DllPath);
            if (_mod == IntPtr.Zero) throw new Exception("LoadLibrary failed: " + Marshal.GetLastWin32Error());
            _proc = GetProcAddress(_mod, "MxGetMsgProc");
            if (_proc == IntPtr.Zero) throw new Exception("MxGetMsgProc not found");
            _evHook = SetWinEventHook(EVENT_OBJECT_SHOW, EVENT_OBJECT_SHOW, IntPtr.Zero, _cb, 0, 0, WINEVENT_SKIPOWNPROCESS);
            foreach (var h in ExplorerWindows()) Inject(h);
            _cleanup.Start();
            Log.Write($"Injector started: {DllPath}");
        }
        catch (Exception ex) { Log.Write("Injector.Start: " + ex); _proc = IntPtr.Zero; }
    }

    static List<IntPtr> ExplorerWindows()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { if (IsExplorerFrame(h)) list.Add(h); return true; }, IntPtr.Zero);
        return list;
    }

    static bool IsExplorerFrame(IntPtr h)
    {
        var sb = new StringBuilder(64);
        GetClassName(h, sb, 64);
        return sb.ToString() == "CabinetWClass";
    }

    void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != 0 || hwnd == IntPtr.Zero || !IsExplorerFrame(hwnd)) return;
        Inject(hwnd);
    }

    void Inject(IntPtr hwnd)
    {
        try
        {
            uint tid = GetWindowThreadProcessId(hwnd, out uint pid);
            if (tid == 0) return;
            if (!_hooks.ContainsKey(tid))
            {
                string name;
                try { name = Process.GetProcessById((int)pid).ProcessName; } catch { return; }
                if (!name.Equals("explorer", StringComparison.OrdinalIgnoreCase)) return;
                var h = SetWindowsHookEx(3 /*WH_GETMESSAGE*/, _proc, _mod, tid);
                if (h == IntPtr.Zero) { Log.Write($"SetWindowsHookEx failed tid={tid} err={Marshal.GetLastWin32Error()}"); return; }
                _hooks[tid] = h;
                Log.Write($"Hooked explorer thread {tid}");
            }
            PostMessage(hwnd, 0 /*WM_NULL*/, IntPtr.Zero, IntPtr.Zero);   // để add-on gắn vào cửa sổ ngay
        }
        catch (Exception ex) { Log.Write("Inject: " + ex.Message); }
    }

    void Cleanup()
    {
        foreach (var (tid, h) in _hooks.ToList())
        {
            var th = OpenThread(0x00100000 /*SYNCHRONIZE*/, false, tid);
            bool dead = th == IntPtr.Zero || WaitForSingleObject(th, 0) == 0;
            if (th != IntPtr.Zero) CloseHandle(th);
            if (dead) { UnhookWindowsHookEx(h); _hooks.Remove(tid); }
        }
    }

    static void PostToFrames(string message)
    {
        uint msg = RegisterWindowMessage(message);
        foreach (var h in ExplorerWindows()) PostMessage(h, msg, IntPtr.Zero, IntPtr.Zero);
    }

    /// Bookmark đổi → báo mọi cửa sổ Explorer vẽ lại.
    public void BroadcastReload() => PostToFrames("MExplorer.Reload");

    /// Gỡ thanh MExplorer khỏi mọi cửa sổ Explorer đang mở.
    public void DetachAll() => PostToFrames("MExplorer.Detach");

    public void Stop()
    {
        _cleanup.Stop();
        if (_evHook != IntPtr.Zero) { UnhookWinEvent(_evHook); _evHook = IntPtr.Zero; }
        foreach (var h in _hooks.Values) UnhookWindowsHookEx(h);
        _hooks.Clear();
        _proc = IntPtr.Zero;
    }

    public void Dispose() => Stop();
}
