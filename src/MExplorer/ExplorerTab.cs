using System.Runtime.InteropServices;

namespace MExplorer;

/// Một tab = một khung Explorer thật của Windows (IExplorerBrowser) nằm trong 1 Panel.
[ComVisible(true)]
public sealed class ExplorerTab : IExplorerBrowserEvents, IDisposable
{
    static int _nextId = 1;
    public int Id { get; } = _nextId++;
    public string Path { get; private set; }
    public string Title { get; private set; }
    public Panel Host { get; } = new() { Visible = false, BackColor = App.Dark ? Color.FromArgb(0x2B, 0x2D, 0x31) : Color.White };
    public bool Created => _eb != null;
    public bool CanBack => _index > 0;
    public bool CanForward => _index < _history.Count - 1;
    public event Action<ExplorerTab>? Changed;

    IExplorerBrowser? _eb;
    uint _cookie;
    readonly List<string> _history = new();
    int _index = -1;
    bool _historyNav;
    string? _pendingTitle;

    public ExplorerTab(string path, string? title = null)
    {
        Path = path;
        Title = string.IsNullOrEmpty(title) ? FallbackTitle(path) : title!;
        Host.Resize += (_, _) => Fit();
    }

    static string FallbackTitle(string path)
    {
        if (path == Shell.ThisPC) return "This PC";
        var t = path.TrimEnd('\\');
        var i = t.LastIndexOf('\\');
        return i >= 0 && i < t.Length - 1 ? t[(i + 1)..] : path;
    }

    /// Tạo khung Explorer (chỉ gọi khi tab được mở lần đầu, để app khởi động nhanh).
    public void EnsureCreated()
    {
        if (_eb != null) return;
        try
        {
            _ = Host.Handle;
            var eb = (IExplorerBrowser)Activator.CreateInstance(Type.GetTypeFromCLSID(Shell.CLSID_ExplorerBrowser)!)!;
            var rc = new RECT { Right = Math.Max(Host.Width, 10), Bottom = Math.Max(Host.Height, 10) };
            var fs = new FOLDERSETTINGS { ViewMode = 4 /*FVM_DETAILS*/, fFlags = 0 };
            int hr = eb.Initialize(Host.Handle, ref rc, ref fs);
            if (hr != 0) throw new COMException("IExplorerBrowser.Initialize", hr);
            eb.SetOptions(Shell.EBO_NOBORDER);
            eb.SetPropertyBag("MExplorer");
            eb.Advise(this, out _cookie);
            _eb = eb;
            Navigate(Path);
        }
        catch (Exception ex) { Log.Write("EnsureCreated: " + ex); }
    }

    void Fit()
    {
        if (_eb == null || Host.Width <= 0 || Host.Height <= 0) return;
        try { _eb.SetRect(IntPtr.Zero, new RECT { Right = Host.Width, Bottom = Host.Height }); } catch { }
    }

    public bool Navigate(string path, string? title = null)
    {
        if (_eb == null) { Path = path; Title = title ?? FallbackTitle(path); return true; }
        var pidl = Shell.Parse(path);
        if (pidl == IntPtr.Zero) return false;
        try
        {
            _pendingTitle = title;
            return _eb.BrowseToIDList(pidl, Shell.SBSP_ABSOLUTE) == 0;
        }
        finally { Shell.Free(pidl); }
    }

    public void Back() { if (CanBack) GoHistory(_index - 1); }
    public void Forward() { if (CanForward) GoHistory(_index + 1); }

    void GoHistory(int i)
    {
        int old = _index;
        _historyNav = true; _index = i;
        if (!Navigate(_history[i])) { _historyNav = false; _index = old; }
    }

    public void Up()
    {
        try { _eb?.BrowseToIDList(IntPtr.Zero, Shell.SBSP_PARENT); } catch { }
    }

    public void Refresh()
    {
        try
        {
            if (_eb != null && _eb.GetCurrentView(ref Shell.IID_IShellView, out var v) == 0 && v is IShellView sv) sv.Refresh();
        }
        catch { }
    }

    public void FocusView()
    {
        try
        {
            if (_eb != null && _eb.GetCurrentView(ref Shell.IID_IShellView, out var v) == 0 && v is IShellView sv) sv.UIActivate(2);
        }
        catch { }
    }

    /// Đổi theme sáng/tối: báo cho khung file của Windows vẽ lại.
    public void ThemeChanged()
    {
        Host.BackColor = App.Dark ? Color.FromArgb(0x2B, 0x2D, 0x31) : Color.White;
        if (_eb == null || !Host.IsHandleCreated) return;
        try
        {
            Shell.EnumChildWindows(Host.Handle, (h, _) => { Shell.SendMessage(h, 0x031A /*WM_THEMECHANGED*/, IntPtr.Zero, IntPtr.Zero); return true; }, IntPtr.Zero);
            Refresh();
        }
        catch { }
    }

    /// Số mục trong thư mục và số mục đang chọn (-1 nếu chưa có).
    public (int total, int selected) Counts()
    {
        try
        {
            if (_eb != null && _eb.GetCurrentView(ref Shell.IID_IFolderView, out var v) == 0 && v is IFolderView fv)
            {
                fv.ItemCount(2 /*SVGIO_ALLVIEW*/, out int all);
                fv.ItemCount(1 /*SVGIO_SELECTION*/, out int sel);
                return (all, sel);
            }
        }
        catch { }
        return (-1, 0);
    }

    public bool TranslateAccelerator(ref MSG msg)
    {
        try { return _eb is IInputObject io && io.TranslateAcceleratorIO(ref msg) == 0; }
        catch { return false; }
    }

    // ---- IExplorerBrowserEvents ----
    public int OnNavigationPending(IntPtr pidlFolder) => 0;
    public int OnViewCreated(object psv) => 0;

    public int OnNavigationComplete(IntPtr pidlFolder)
    {
        try
        {
            var p = Shell.Name(pidlFolder, Shell.SIGDN_DESKTOPABSOLUTEPARSING);
            var t = Shell.Name(pidlFolder, Shell.SIGDN_NORMALDISPLAY);
            if (!string.IsNullOrEmpty(p)) Path = p;
            Title = _pendingTitle ?? (string.IsNullOrEmpty(t) ? FallbackTitle(Path) : t);
            _pendingTitle = null;
            if (_historyNav) _historyNav = false;
            else if (_index < 0 || !string.Equals(_history[_index], Path, StringComparison.OrdinalIgnoreCase))
            {
                if (_index < _history.Count - 1) _history.RemoveRange(_index + 1, _history.Count - _index - 1);
                _history.Add(Path); _index = _history.Count - 1;
            }
            Changed?.Invoke(this);
        }
        catch (Exception ex) { Log.Write("OnNavigationComplete: " + ex.Message); }
        return 0;
    }

    public int OnNavigationFailed(IntPtr pidlFolder)
    {
        _historyNav = false; _pendingTitle = null;
        Changed?.Invoke(this);
        return 0;
    }

    public void Dispose()
    {
        try
        {
            if (_eb != null)
            {
                if (_cookie != 0) _eb.Unadvise(_cookie);
                _eb.Destroy();
                Marshal.FinalReleaseComObject(_eb);
                _eb = null;
            }
        }
        catch { }
        Host.Dispose();
    }
}
