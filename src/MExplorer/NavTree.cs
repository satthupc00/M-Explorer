using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace MExplorer;

[ComImport, Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItem
{
    [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetParent(out IShellItem ppsi);
    [PreserveSig] int GetDisplayName(uint sigdnName, out IntPtr ppszName);
    [PreserveSig] int GetAttributes(uint sfgaoMask, out uint psfgaoAttribs);
    [PreserveSig] int Compare(IShellItem psi, uint hint, out int piOrder);
}

[ComImport, Guid("b63ea76d-1f85-456f-a19c-48159efa858b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IShellItemArray
{
    [PreserveSig] int BindToHandler(IntPtr pbc, ref Guid bhid, ref Guid riid, out IntPtr ppvOut);
    [PreserveSig] int GetPropertyStore(int flags, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetPropertyDescriptionList(IntPtr keyType, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int GetAttributes(int dwAttribFlags, uint sfgaoMask, out uint psfgaoAttribs);
    [PreserveSig] int GetCount(out uint pdwNumItems);
    [PreserveSig] int GetItemAt(uint dwIndex, out IShellItem ppsi);
    [PreserveSig] int EnumItems(out IntPtr ppenumShellItems);
}

[ComImport, Guid("028212A3-B627-47e9-8856-C14265554E4F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface INameSpaceTreeControl
{
    [PreserveSig] int Initialize(IntPtr hwndParent, ref RECT prc, uint nsctsFlags);
    [PreserveSig] int TreeAdvise([MarshalAs(UnmanagedType.IUnknown)] object punk, out uint pdwCookie);
    [PreserveSig] int TreeUnadvise(uint dwCookie);
    [PreserveSig] int AppendRoot(IShellItem psiRoot, uint grfEnumFlags, uint grfRootStyle, IntPtr pif);
    [PreserveSig] int InsertRoot(int iIndex, IShellItem psiRoot, uint grfEnumFlags, uint grfRootStyle, IntPtr pif);
    [PreserveSig] int RemoveRoot(IShellItem psiRoot);
    [PreserveSig] int RemoveAllRoots();
    [PreserveSig] int GetRootItems(out IShellItemArray ppsiaRootItems);
    [PreserveSig] int SetItemState(IShellItem psi, uint nstcisMask, uint nstcisFlags);
    [PreserveSig] int GetItemState(IShellItem psi, uint nstcisMask, out uint pnstcisFlags);
    [PreserveSig] int GetSelectedItems(out IShellItemArray psiaItems);
    [PreserveSig] int GetItemCustomState(IShellItem psi, out int piStateNumber);
    [PreserveSig] int SetItemCustomState(IShellItem psi, int iStateNumber);
    [PreserveSig] int EnsureItemVisible(IShellItem psi);
    [PreserveSig] int SetTheme([MarshalAs(UnmanagedType.LPWStr)] string pszTheme);
    [PreserveSig] int GetNextItem(IShellItem? psi, int nstcgi, out IShellItem ppsiNext);
    [PreserveSig] int HitTest(ref POINT ppt, out IShellItem ppsiOut);
    [PreserveSig] int GetItemRect(IShellItem psi, out RECT prect);
    [PreserveSig] int CollapseAll();
}

[ComImport, Guid("93D77985-B3D8-4484-8318-672CDDA002CE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface INameSpaceTreeControlEvents
{
    [PreserveSig] int OnItemClick(IShellItem psi, uint nstceHitTest, uint nstceClickType);
    [PreserveSig] int OnPropertyItemCommit(IShellItem psi);
    [PreserveSig] int OnItemStateChanging(IShellItem psi, uint nstcisMask, uint nstcisState);
    [PreserveSig] int OnItemStateChanged(IShellItem psi, uint nstcisMask, uint nstcisState);
    [PreserveSig] int OnSelectionChanged(IShellItemArray psiaSelection);
    [PreserveSig] int OnKeyboardInput(uint uMsg, IntPtr wParam, IntPtr lParam);
    [PreserveSig] int OnBeforeExpand(IShellItem psi);
    [PreserveSig] int OnAfterExpand(IShellItem psi);
    [PreserveSig] int OnBeginLabelEdit(IShellItem psi);
    [PreserveSig] int OnEndLabelEdit(IShellItem psi);
    [PreserveSig] int OnGetToolTip(IShellItem psi, IntPtr pszTip, int cchTip);
    [PreserveSig] int OnBeforeItemDelete(IShellItem psi);
    [PreserveSig] int OnItemAdded(IShellItem psi, int fIsRoot);
    [PreserveSig] int OnItemDeleted(IShellItem psi, int fIsRoot);
    [PreserveSig] int OnBeforeContextMenu(IShellItem psi, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int OnAfterContextMenu(IShellItem psi, IntPtr pcmIn, ref Guid riid, out IntPtr ppv);
    [PreserveSig] int OnBeforeStateImageChange(IShellItem psi);
    [PreserveSig] int OnGetDefaultIconIndex(IShellItem psi, out int piDefaultIcon, out int piOpenIcon);
}

/// Cây thư mục bên trái: chính control cây của Windows Explorer (Quick access, This PC, Network…),
/// tự mở tới thư mục của tab đang xem (theo cài đặt "Expand to open folder" của Explorer).
[ComVisible(true)]
public sealed class NavTree : INameSpaceTreeControlEvents, IDisposable
{
    const int E_NOTIMPL = unchecked((int)0x80004001);
    const uint NSTCIS_SELECTED = 0x1, NSTCIS_EXPANDED = 0x2;
    const uint SIGDN_DESKTOPABSOLUTEPARSING = 0x80028000;

    public Panel Host { get; } = new() { Visible = false };
    public event Action<string, bool>? Open;   // (đường dẫn, mở tab mới?)

    INameSpaceTreeControl? _tree;
    uint _cookie;
    bool _syncing;
    string _lastSynced = "";

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHCreateItemFromParsingName(string path, IntPtr pbc, ref Guid riid, out IShellItem ppv);

    static IShellItem? Item(string path)
    {
        var iid = typeof(IShellItem).GUID;
        return SHCreateItemFromParsingName(path, IntPtr.Zero, ref iid, out var it) == 0 ? it : null;
    }

    static string PathOf(IShellItem it)
    {
        if (it.GetDisplayName(SIGDN_DESKTOPABSOLUTEPARSING, out var p) != 0 || p == IntPtr.Zero) return "";
        try { return Marshal.PtrToStringUni(p) ?? ""; } finally { Marshal.FreeCoTaskMem(p); }
    }

    static int ExplorerAdvanced(string name, int def)
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced");
            return k?.GetValue(name) is int v ? v : def;
        }
        catch { return def; }
    }

    public void EnsureCreated()
    {
        if (_tree != null) return;
        try
        {
            _ = Host.Handle;
            var t = (INameSpaceTreeControl)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AE054212-3535-4430-83ED-D501AA6680E6"))!)!;
            var rc = new RECT { Right = Math.Max(Host.Width, 10), Bottom = Math.Max(Host.Height, 10) };
            // có mũi tên mở rộng, chọn cả hàng, luôn hiện mục đang chọn, cuộn ngang tự động, mũi tên mờ dần như Explorer
            uint style = 0x1 | 0x8 | 0x40 | 0x80 | 0x20000 | 0x100000 | 0x200000;
            int hr = t.Initialize(Host.Handle, ref rc, style);
            if (hr != 0) throw new COMException("NSTC.Initialize", hr);
            t.TreeAdvise(this, out _cookie);
            _tree = t;

            uint en = 0x20 /*FOLDERS*/ | 0x1000 /*NAVIGATION_ENUM*/ | (ExplorerAdvanced("Hidden", 2) == 1 ? 0x80u /*INCLUDEHIDDEN*/ : 0);
            void Root(string parse, uint style2) { var it = Item(parse); if (it != null) t.AppendRoot(it, en, style2, IntPtr.Zero); }
            Root("::{679f85cb-0220-4080-b29b-5540cc05aab6}", 0x2);  // Quick access (mở sẵn)
            Root(Shell.ThisPC, 0x0);                                  // This PC
            Root("::{F02C1A0D-BE21-4350-88B0-7367FC96EF3C}", 0x0);   // Network
            ApplyTheme();
            Fit();
        }
        catch (Exception ex) { Log.Write("NavTree: " + ex); _tree = null; }
    }

    public void Fit()
    {
        if (!Host.IsHandleCreated) return;
        Shell.EnumChildWindows(Host.Handle, (h, _) =>
        {
            if (Shell.GetParent(h) == Host.Handle) Shell.SetWindowPos(h, IntPtr.Zero, 0, 0, Host.Width, Host.Height, 0x0004 | 0x0010);
            return true;
        }, IntPtr.Zero);
    }

    public void ApplyTheme()
    {
        bool dark = App.Dark;
        Host.BackColor = dark ? Color.FromArgb(0x19, 0x19, 0x19) : Color.White;
        if (_tree == null) return;
        try { _tree.SetTheme(dark ? "DarkMode_Explorer" : "Explorer"); } catch { }
        Shell.EnumChildWindows(Host.Handle, (h, _) =>
        {
            var cls = Shell.ClassName(h);
            if (cls == "SysTreeView32")
            {
                Shell.SetWindowTheme(h, dark ? "DarkMode_Explorer" : "Explorer", null);
                Shell.SendMessage(h, 0x1100 + 29 /*TVM_SETBKCOLOR*/, IntPtr.Zero, dark ? (IntPtr)0x191919 : (IntPtr)(-1));
                Shell.SendMessage(h, 0x1100 + 30 /*TVM_SETTEXTCOLOR*/, IntPtr.Zero, dark ? (IntPtr)0xFFFFFF : (IntPtr)(-1));
                Shell.SendMessage(h, 0x031A /*WM_THEMECHANGED*/, IntPtr.Zero, IntPtr.Zero);
            }
            else if (cls == "ScrollBar") Shell.SetWindowTheme(h, dark ? "DarkMode_Explorer" : "Explorer", null);
            return true;
        }, IntPtr.Zero);
    }

    /// Đánh dấu thư mục đang xem trong cây; mở các nhánh cha nếu Explorer đang bật "Expand to open folder".
    public void Sync(string path)
    {
        if (_tree == null || string.IsNullOrEmpty(path) || path.StartsWith("search-ms:", StringComparison.OrdinalIgnoreCase)) return;
        if (string.Equals(path, _lastSynced, StringComparison.OrdinalIgnoreCase)) return;
        _lastSynced = path;
        var it = Item(path);
        if (it == null) return;
        _syncing = true;
        try
        {
            bool expand = ExplorerAdvanced("NavPaneExpandToCurrentFolder", 0) == 1;
            if (expand)
            {
                // mở lần lượt từ gốc xuống các thư mục cha
                var chain = new List<IShellItem>();
                for (var p = it; p.GetParent(out var parent) == 0 && parent != null; p = parent) chain.Insert(0, parent);
                foreach (var a in chain) _tree.SetItemState(a, NSTCIS_EXPANDED, NSTCIS_EXPANDED);
            }
            _tree.SetItemState(it, NSTCIS_SELECTED, NSTCIS_SELECTED);
            if (expand) _tree.EnsureItemVisible(it);
        }
        catch (Exception ex) { Log.Write("NavTree.Sync: " + ex.Message); }
        finally { _syncing = false; }
    }

    /// Điểm giữa của 1 mục trên màn hình (dùng cho tự kiểm tra bấm chuột thật).
    public Point? ItemScreenPoint(string path)
    {
        var it = Item(path);
        if (_tree == null || it == null || _tree.GetItemRect(it, out var r) != 0) return null;
        var o = Host.PointToScreen(Point.Empty);
        return new Point(o.X + r.Left + Math.Min(60, (r.Right - r.Left) / 2), o.Y + (r.Top + r.Bottom) / 2);
    }

    /// Đường dẫn mục đang chọn trong cây (dùng cho tự kiểm tra).
    public string Selected()
    {
        try
        {
            if (_tree == null || _tree.GetSelectedItems(out var arr) != 0 || arr == null) return "";
            arr.GetCount(out var n);
            return n > 0 && arr.GetItemAt(0, out var it) == 0 ? PathOf(it) : "";
        }
        catch { return ""; }
    }

    // ---- sự kiện của cây ----
    // Lưu ý: các sự kiện "đang đổi" (Changing / Before…) mà trả mã lỗi thì cây sẽ CHẶN thao tác,
    // nên chúng phải trả S_OK. Chỉ trả S_FALSE / E_NOTIMPL ở những chỗ muốn Windows làm mặc định.
    const int S_OK = 0, S_FALSE = 1;

    public int OnItemClick(IShellItem psi, uint hit, uint click)
    {
        if ((click & 0x3) == 0x2)   // chuột giữa: mở tab mới
        {
            var p = PathOf(psi);
            if (p.Length > 0) Open?.Invoke(p, true);
            return S_OK;
        }
        return S_FALSE;
    }

    public int OnSelectionChanged(IShellItemArray sel)
    {
        if (_syncing) return 0;
        try
        {
            sel.GetCount(out var n);
            if (n > 0 && sel.GetItemAt(0, out var it) == 0)
            {
                var p = PathOf(it);
                if (p.Length > 0) { _lastSynced = p; Open?.Invoke(p, false); }
            }
        }
        catch (Exception ex) { Log.Write("NavTree.Select: " + ex.Message); }
        return 0;
    }

    public int OnPropertyItemCommit(IShellItem psi) => S_FALSE;
    public int OnItemStateChanging(IShellItem psi, uint m, uint s) => S_OK;
    public int OnItemStateChanged(IShellItem psi, uint m, uint s) => S_OK;
    public int OnKeyboardInput(uint uMsg, IntPtr w, IntPtr l) => S_FALSE; // để cây tự xử lý phím
    public int OnBeforeExpand(IShellItem psi) => S_OK;
    public int OnAfterExpand(IShellItem psi) => S_OK;
    public int OnBeginLabelEdit(IShellItem psi) => S_OK;
    public int OnEndLabelEdit(IShellItem psi) => S_OK;
    public int OnGetToolTip(IShellItem psi, IntPtr tip, int cch) => E_NOTIMPL;
    public int OnBeforeItemDelete(IShellItem psi) => S_OK;
    public int OnItemAdded(IShellItem psi, int root) => S_OK;
    public int OnItemDeleted(IShellItem psi, int root) => S_OK;
    public int OnBeforeContextMenu(IShellItem psi, ref Guid riid, out IntPtr ppv) { ppv = IntPtr.Zero; return E_NOTIMPL; }
    public int OnAfterContextMenu(IShellItem psi, IntPtr pcm, ref Guid riid, out IntPtr ppv) { ppv = IntPtr.Zero; return E_NOTIMPL; }
    public int OnBeforeStateImageChange(IShellItem psi) => S_OK;
    public int OnGetDefaultIconIndex(IShellItem psi, out int a, out int b) { a = b = 0; return E_NOTIMPL; }

    public void Dispose()
    {
        try
        {
            if (_tree != null)
            {
                if (_cookie != 0) _tree.TreeUnadvise(_cookie);
                Marshal.FinalReleaseComObject(_tree);
                _tree = null;
            }
        }
        catch { }
        Host.Dispose();
    }
}
