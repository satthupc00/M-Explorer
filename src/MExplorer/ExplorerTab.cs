using System.Runtime.InteropServices;

namespace MExplorer;

/// Một tab = một khung Explorer thật của Windows (IExplorerBrowser) nằm trong 1 Panel.
[ComVisible(true)]
public sealed class ExplorerTab : IExplorerBrowserEvents, IComServiceProvider, IExplorerPaneVisibility, ICommDlgBrowser3, IDisposable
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
    bool _treeThemed;
    readonly HashSet<Guid> _seenServices = new();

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
            var v = App.Variant;   // f = bật khung (cây thư mục), s = gắn site, b = đặt option trước Initialize
            // Cho khung Explorer hỏi app: bật cây thư mục thật của Windows bên trái
            if (v.Contains('s')) ((IObjectWithSite)eb).SetSite(this);
            int opts = Shell.EBO_NOBORDER | (v.Contains('f') ? Shell.EBO_SHOWFRAMES : 0);
            if (v.Contains('b')) eb.SetOptions(opts);
            var rc = new RECT { Right = Math.Max(Host.Width, 10), Bottom = Math.Max(Host.Height, 10) };
            var fs = new FOLDERSETTINGS { ViewMode = 4 /*FVM_DETAILS*/, fFlags = 0 };
            int hr = eb.Initialize(Host.Handle, ref rc, ref fs);
            if (hr != 0) throw new COMException("IExplorerBrowser.Initialize", hr);
            eb.SetOptions(opts);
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
            int hr = _eb.BrowseToIDList(pidl, Shell.SBSP_SAMEBROWSER | Shell.SBSP_ABSOLUTE);
            if (hr != 0 || App.SmokeDir != null) Log.Write($"Navigate {path} hr=0x{hr:X8}");
            return hr == 0;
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
        try { _eb?.BrowseToIDList(IntPtr.Zero, Shell.SBSP_SAMEBROWSER | Shell.SBSP_PARENT); } catch { }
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
        Host.BackColor = App.Dark ? Color.FromArgb(0x19, 0x19, 0x19) : Color.White;
        if (_eb == null || !Host.IsHandleCreated) return;
        try
        {
            // khung file nhớ theme lúc tạo → tạo lại khung, mở lại đúng thư mục (lịch sử lùi/tiến giữ nguyên)
            var title = Title;
            DestroyBrowser();
            _pendingTitle = title;
            EnsureCreated();
        }
        catch { }
    }

    /// Cây thư mục bên trái: tô màu theo theme của app (Explorer gốc cũng làm y như vậy).
    public void ThemeTree()
    {
        if (!Host.IsHandleCreated) return;
        bool dark = App.Dark;
        Shell.EnumChildWindows(Host.Handle, (h, _) =>
        {
            var cls = Shell.ClassName(h);
            if (cls == "SysTreeView32")
            {
                Shell.SetWindowTheme(h, dark ? "DarkMode_Explorer" : "Explorer", null);
                Shell.SendMessage(h, 0x1100 + 29 /*TVM_SETBKCOLOR*/, IntPtr.Zero, dark ? (IntPtr)0x191919 : (IntPtr)(-1));
                Shell.SendMessage(h, 0x1100 + 30 /*TVM_SETTEXTCOLOR*/, IntPtr.Zero, dark ? (IntPtr)0xFFFFFF : (IntPtr)(-1));
            }
            else if (cls == "ScrollBar" || cls == "NamespaceTreeControl")
                Shell.SetWindowTheme(h, dark ? "DarkMode_Explorer" : "Explorer", null);
            return true;
        }, IntPtr.Zero);
    }

    IShellView? View()
    {
        try { return _eb != null && _eb.GetCurrentView(ref Shell.IID_IShellView, out var v) == 0 ? v as IShellView : null; }
        catch { return null; }
    }

    /// Tạo thư mục mới trong thư mục đang mở (giống Ctrl+Shift+N của Explorer: tạo xong vào luôn chế độ đổi tên).
    public bool NewFolder()
    {
        var sv = View();
        if (sv == null) return false;
        var iid = Shell.IID_IContextMenu;
        if (sv.GetItemObject(0 /*SVGIO_BACKGROUND*/, ref iid, out var p) != 0 || p == IntPtr.Zero) return false;
        var cm = (IContextMenu)Marshal.GetObjectForIUnknown(p);
        Marshal.Release(p);
        var menu = Shell.CreatePopupMenu();
        var verb = Marshal.StringToHGlobalAnsi("NewFolder");
        // ghi lại các thư mục đang có để tìm ra thư mục vừa tạo
        string[] before = Array.Empty<string>();
        try { if (Shell.IsFileSystemPath(Path)) before = Directory.GetDirectories(Path); } catch { }
        try
        {
            // gắn menu với khung file: Windows sẽ tự chọn thư mục mới và vào chế độ đổi tên (như Explorer)
            try { ((IObjectWithSite)cm).SetSite(sv); } catch { }
            cm.QueryContextMenu(menu, 0, 1, 0x7FFF, 0);
            sv.GetWindow(out var hwnd);
            var ci = new CMINVOKECOMMANDINFO { cbSize = Marshal.SizeOf<CMINVOKECOMMANDINFO>(), hwnd = hwnd, lpVerb = verb, nShow = 1 };
            int hr = cm.InvokeCommand(ref ci);
            if (hr != 0) Log.Write($"NewFolder hr=0x{hr:X8}");
            else RenameNew(before, 0);
            return hr == 0;
        }
        catch (Exception ex) { Log.Write("NewFolder: " + ex.Message); return false; }
        finally
        {
            try { ((IObjectWithSite)cm).SetSite(null); } catch { }
            Marshal.FreeHGlobal(verb); Shell.DestroyMenu(menu); Marshal.ReleaseComObject(cm);
        }
    }

    /// Dự phòng: nếu Windows chưa tự vào chế độ đổi tên, tự tìm thư mục mới rồi chọn + đổi tên.
    void RenameNew(string[] before, int attempt)
    {
        if (attempt > 25 || before.Length == 0 && !Shell.IsFileSystemPath(Path)) return;
        var t = new System.Windows.Forms.Timer { Interval = 80 };
        t.Tick += (_, _) =>
        {
            t.Stop(); t.Dispose();
            try
            {
                if (Shell.ClassName(Shell.GetFocus()) == "Edit") return;   // đã đang đổi tên
                var created = Directory.GetDirectories(Path).Except(before, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
                var sv = View();
                var pidl = created == null ? IntPtr.Zero : Shell.Parse(created);
                bool ok = false;
                if (sv != null && pidl != IntPtr.Zero)
                    ok = sv.SelectItem(Shell.ILFindLastID(pidl), 0x3 /*EDIT*/ | 0x4 | 0x8 | 0x10) == 0;
                Shell.Free(pidl);
                if (!ok) RenameNew(before, attempt + 1);
            }
            catch { }
        };
        t.Start();
    }

    // Kiểu xem giống Explorer: tên → (FOLDERVIEWMODE, cỡ icon)
    public static readonly (string key, string label, uint mode, int size)[] ViewModes =
    {
        ("xl", "Icon rất lớn", 1, 256), ("large", "Icon lớn", 1, 96), ("medium", "Icon vừa", 1, 48), ("small", "Icon nhỏ", 2, 16),
        ("list", "Danh sách", 3, 16), ("details", "Chi tiết", 4, 16), ("tiles", "Ô xếp", 6, 48), ("content", "Nội dung", 8, 32),
    };

    IFolderView2? View2()
    {
        try { return _eb != null && _eb.GetCurrentView(ref Shell.IID_IFolderView2, out var v) == 0 ? v as IFolderView2 : null; }
        catch { return null; }
    }

    public void SetView(string key)
    {
        var m = ViewModes.FirstOrDefault(x => x.key == key);
        if (m.key == null) return;
        try { View2()?.SetViewModeAndIconSize(m.mode, m.size); } catch (Exception ex) { Log.Write("SetView: " + ex.Message); }
    }

    public string GetView()
    {
        try
        {
            var fv = View2();
            if (fv == null || fv.GetViewModeAndIconSize(out var mode, out var size) != 0) return "";
            if (mode != 1) return ViewModes.FirstOrDefault(x => x.mode == mode).key ?? "";
            return size >= 192 ? "xl" : size >= 72 ? "large" : size >= 40 ? "medium" : "small";
        }
        catch { return ""; }
    }

    /// Chọn 1 mục trong thư mục đang mở (dùng cho tự kiểm tra).
    public bool SelectChild(string fullPath)
    {
        var sv = View();
        var pidl = Shell.Parse(fullPath);
        if (sv == null || pidl == IntPtr.Zero) { Shell.Free(pidl); return false; }
        try { return sv.SelectItem(Shell.ILFindLastID(pidl), 1 | 4 | 8 | 0x10) == 0; }
        finally { Shell.Free(pidl); }
    }

    // ---- IComServiceProvider / IExplorerPaneVisibility: chỉ bật cây thư mục, tắt các thanh khác ----
    public int QueryService(ref Guid guidService, ref Guid riid, out IntPtr ppvObject)
    {
        ppvObject = IntPtr.Zero;
        if (App.SmokeDir != null && _seenServices.Add(guidService)) Log.Write($"QueryService {guidService} {riid}");
        if (guidService == Shell.IID_ICommDlgBrowser &&
            (riid == Shell.IID_ICommDlgBrowser || riid == typeof(ICommDlgBrowser3).GUID))
        {
            ppvObject = Marshal.GetComInterfaceForObject(this, typeof(ICommDlgBrowser3));
            return 0;
        }
        if (guidService == Shell.SID_ExplorerPaneVisibility)
        {
            ppvObject = Marshal.GetComInterfaceForObject(this, typeof(IExplorerPaneVisibility));
            return 0;
        }
        return unchecked((int)0x80004002); // E_NOINTERFACE
    }

    // ---- ICommDlgBrowser: double-click / Enter vào thư mục thì đi vào ngay trong tab này ----
    public int OnDefaultCommand(IntPtr ppshv)
    {
        if (App.SmokeDir != null) Log.Write("OnDefaultCommand");
        try
        {
            var fv = View2();
            if (fv == null || fv.GetSelection(0, out var p) != 0 || p == IntPtr.Zero) return 1;
            var arr = (IShellItemArray)Marshal.GetObjectForIUnknown(p);
            Marshal.Release(p);
            if (arr.GetCount(out var n) != 0 || n != 1 || arr.GetItemAt(0, out var it) != 0) return 1;
            // thư mục thật (kể cả ổ đĩa, thư mục đặc biệt); file zip để Windows tự xử lý như bình thường
            // GetAttributes trả S_FALSE (1) khi không có đủ mọi thuộc tính được hỏi → chỉ coi số âm là lỗi
            if (it.GetAttributes(0x20000000 /*FOLDER*/ | 0x00400000 /*STREAM*/ | 0x00010000 /*LINK*/, out var a) < 0) return 1;
            if (App.SmokeDir != null) Log.Write($"OnDefaultCommand attrs=0x{a:X8}");
            if ((a & 0x20000000) == 0 || (a & 0x00410000) != 0) return 1;
            if (it.GetDisplayName(Shell.SIGDN_DESKTOPABSOLUTEPARSING, out var np) != 0 || np == IntPtr.Zero) return 1;
            string path;
            try { path = Marshal.PtrToStringUni(np) ?? ""; } finally { Marshal.FreeCoTaskMem(np); }
            if (path.Length == 0) return 1;
            // làm sau khi khung file xử lý xong sự kiện hiện tại
            Host.BeginInvoke(() => Navigate(path));
            return 0;
        }
        catch (Exception ex) { Log.Write("OnDefaultCommand: " + ex.Message); return 1; }
    }

    public int OnStateChange(IntPtr ppshv, uint uChange) => 0;
    public int IncludeObject(IntPtr ppshv, IntPtr pidl) => 0;
    public int Notify(IntPtr ppshv, uint type) => 0;
    public int GetDefaultMenuText(IntPtr ppshv, IntPtr text, int cch) => 1;        // S_FALSE: dùng chữ mặc định của Windows
    public int GetViewFlags(out uint flags) { flags = 0x10; return 0; }           // không cần hỏi IncludeObject (hiện đủ như Explorer)
    public int OnColumnClicked(IntPtr ppshv, int col) => unchecked((int)0x80004001);
    public int GetCurrentFilter(IntPtr spec, int cch) => unchecked((int)0x80004001);
    public int OnPreViewCreated(IntPtr ppshv) => 0;

    public int GetPaneState(ref Guid ep, out uint peps)
    {
        peps = (ep == Shell.EP_NavPane ? Shell.EPS_DEFAULT_ON : Shell.EPS_DEFAULT_OFF) | Shell.EPS_FORCE;
        if (App.SmokeDir != null) Log.Write($"GetPaneState {ep} -> 0x{peps:X}");
        return 0;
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
    public int OnNavigationPending(IntPtr pidlFolder)
    {
        if (App.SmokeDir != null) Log.Write("NavPending " + Shell.Name(pidlFolder, Shell.SIGDN_DESKTOPABSOLUTEPARSING));
        return 0;
    }
    public int OnViewCreated(object psv) => 0;

    public int OnNavigationComplete(IntPtr pidlFolder)
    {
        try
        {
            var p = Shell.Name(pidlFolder, Shell.SIGDN_DESKTOPABSOLUTEPARSING);
            var t = Shell.Name(pidlFolder, Shell.SIGDN_NORMALDISPLAY);
            if (!string.IsNullOrEmpty(p)) Path = p;
            if (!_treeThemed) { _treeThemed = true; ThemeTree(); }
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
        Log.Write("NavFailed " + Shell.Name(pidlFolder, Shell.SIGDN_DESKTOPABSOLUTEPARSING));
        _historyNav = false; _pendingTitle = null;
        Changed?.Invoke(this);
        return 0;
    }

    void DestroyBrowser()
    {
        try
        {
            if (_eb != null)
            {
                if (_cookie != 0) _eb.Unadvise(_cookie);
                _cookie = 0;
                _eb.Destroy();
                try { ((IObjectWithSite)_eb).SetSite(null); } catch { }
                Marshal.FinalReleaseComObject(_eb);
            }
        }
        catch { }
        _eb = null;
        _treeThemed = false;
    }

    public void Dispose()
    {
        DestroyBrowser();
        Host.Dispose();
    }
}
