using System.Diagnostics;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MExplorer;

/// Cửa sổ chính: 1 WebView2 vẽ toàn bộ giao diện (tab, bookmark, sidebar, footer),
/// khung Explorer thật của tab đang mở được đặt đè lên đúng vùng "view" của giao diện.
public sealed class MainForm : Form, IMessageFilter
{
    static Color SplitColor => App.Dark ? Color.FromArgb(0x26, 0x29, 0x2F) : Color.FromArgb(0xE3, 0xE6, 0xEB);
    static Color Chrome => App.Dark ? Color.FromArgb(0x1F, 0x21, 0x26) : Color.FromArgb(0xE9, 0xEB, 0xEF);

    readonly WebView2 _web = new() { Dock = DockStyle.Fill, DefaultBackgroundColor = Chrome };
    readonly List<ExplorerTab> _tabs = new();
    Settings _settings => App.Settings;
    Updater _updater => App.Updater;
    readonly Action _onUpdater;
    int _startActive;
    readonly System.Windows.Forms.Timer _statusTimer = new() { Interval = 600 };
    readonly Dictionary<string, string> _nameCache = new(StringComparer.OrdinalIgnoreCase);
    string? _smokeDir => App.SmokeDir;

    ExplorerTab? _active;
    bool _webReady, _overlay, _initStarted;
    readonly bool _spare;
    public int DropIndex { get; private set; } = -1;
    int _dropX = int.MinValue;
    public int TabCount => _tabs.Count;
    readonly NavTree _nav = new();
    readonly Panel _split = new() { Cursor = Cursors.SizeWE, Visible = false };
    bool _splitDrag;
    // Lề của vùng hiển thị file, tính bằng px CSS (giao diện báo lại số chính xác khi sẵn sàng)
    double _insTop = 144, _insLeft = 0, _insRight = 0, _insBottom = 35;
    string _status = "";
    object[] _quick = Array.Empty<object>(), _drives = Array.Empty<object>();

    /// bounds = null: cửa sổ đầu tiên, lấy lại vị trí lần trước. Có bounds: cửa sổ tách ra từ 1 tab.
    public MainForm(Rectangle? bounds, bool spare = false)
    {
        _spare = spare;
        Text = "MExplorer";
        BackColor = Chrome;
        MinimumSize = new Size(760, 440);
        StartPosition = FormStartPosition.Manual;
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        if (spare) Bounds = new Rectangle(-32000, -32000, 1100, 700);
        else if (bounds == null) RestoreWindow(); else Bounds = bounds.Value;

        Controls.Add(_web);
        Controls.Add(_nav.Host);
        Controls.Add(_split);
        _nav.Host.BringToFront(); _split.BringToFront();
        _nav.Open += (p, newTab) => Go(p, newTab);
        _split.BackColor = SplitColor;
        _split.MouseDown += (_, e) => { if (e.Button == MouseButtons.Left) { _splitDrag = true; _split.Capture = true; } };
        _split.MouseMove += (_, e) =>
        {
            if (!_splitDrag) return;
            double k = DeviceDpi / 96.0;
            var c = PointToClient(Cursor.Position);
            _settings.TreeWidth = (int)Math.Clamp((c.X - _insLeft * k) / k, 120, Math.Max(160, ClientSize.Width / k - 300));
            LayoutView();
        };
        _split.MouseUp += (_, _) => { if (_splitDrag) { _splitDrag = false; _split.Capture = false; _settings.Save(); } };
        Application.AddMessageFilter(this);
        if (!spare) App.Windows.Add(this);

        _onUpdater = () => { if (IsHandleCreated && !IsDisposed) BeginInvoke(PushState); };
        _updater.Changed += _onUpdater;
        _statusTimer.Tick += (_, _) => UpdateStatus();
    }

    /// Mở lại các tab của lần trước (+ thư mục được yêu cầu mở, nếu có).
    public void RestoreSession(string? openPath)
    {
        for (int i = 0; i < _settings.Tabs.Count; i++)
            AddTab(_settings.Tabs[i], i < _settings.TabTitles.Count ? _settings.TabTitles[i] : null, activate: false);
        _startActive = _settings.Active;
        if (!string.IsNullOrWhiteSpace(openPath)) { AddTab(openPath!, null, false); _startActive = _tabs.Count - 1; }
        if (_tabs.Count == 0) AddTab(Shell.ThisPC, null, false);
    }

    /// Cửa sổ dự phòng: tạo sẵn giao diện từ trước (ẩn) để khi tách tab là hiện ra ngay, không bị khựng.
    public void Prewarm()
    {
        _ = Handle;
        _ = _web.Handle;
        _ = InitWebAsync();
    }

    /// Đưa cửa sổ dự phòng vào dùng thật.
    public void MakeReal(Rectangle bounds)
    {
        Bounds = bounds;
        App.Windows.Add(this);
    }

    public void BringUp()
    {
        if (WindowState == FormWindowState.Minimized) Shell.ShowWindow(Handle, 9);
        Shell.SetForegroundWindow(Handle);
        Activate();
    }

    /// App được gọi lần nữa (Win+E, "Mở trong cửa sổ mới", shortcut…): mở thành tab ở cửa sổ này.
    public void OpenExternal(string path)
    {
        if (WindowState == FormWindowState.Minimized) Shell.ShowWindow(Handle, 9 /*SW_RESTORE*/);
        Shell.SetForegroundWindow(Handle);
        Activate();
        path = path.Trim().Trim('"');
        if (path.Length == 2 && path[1] == ':') path += "\\";   // "C:\" bị cắt mất dấu \ khi truyền qua dòng lệnh
        if (string.IsNullOrWhiteSpace(path)) NewTab(""); else Go(path, true);
    }

    public void ApplyTheme()
    {
        BackColor = Chrome;
        _web.DefaultBackgroundColor = Chrome;
        foreach (var t in _tabs) t.ThemeChanged();
        _nav.ApplyTheme();
        _split.BackColor = SplitColor;
        Post(new { type = "theme", theme = App.Dark ? "dark" : "light" });
        PushState();
    }

    protected override void OnActivated(EventArgs e) { base.OnActivated(e); App.Touch(this); }

    // ------------------------------------------------------------------ cửa sổ

    void RestoreWindow()
    {
        var r = new Rectangle(_settings.X, _settings.Y, Math.Max(_settings.W, 760), Math.Max(_settings.H, 440));
        bool visible = _settings.X != int.MinValue && Screen.AllScreens.Any(s => s.WorkingArea.IntersectsWith(r));
        if (!visible)
        {
            var wa = Screen.PrimaryScreen!.WorkingArea;
            r.Width = Math.Min(r.Width, wa.Width); r.Height = Math.Min(r.Height, wa.Height);
            r.X = wa.X + (wa.Width - r.Width) / 2; r.Y = wa.Y + (wa.Height - r.Height) / 2;
        }
        Bounds = r;
        if (_settings.Maximized) WindowState = FormWindowState.Maximized;
    }

    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hWnd);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // Tính lại khung để bỏ thanh tiêu đề mặc định của Windows
        Shell.SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0020);
    }

    protected override void WndProc(ref Message m)
    {
        const int WM_NCCALCSIZE = 0x0083, WM_DEVICECHANGE = 0x0219;
        if (m.Msg == WM_NCCALCSIZE && m.WParam != IntPtr.Zero)
        {
            // Giữ viền kéo giãn trái/phải/dưới của Windows, bỏ phần thanh tiêu đề phía trên
            var before = Marshal.PtrToStructure<RECT>(m.LParam);
            base.WndProc(ref m);
            var after = Marshal.PtrToStructure<RECT>(m.LParam);
            int frame = 0;
            if (IsZoomed(Handle))
            {
                uint dpi = (uint)DeviceDpi;
                frame = Shell.GetSystemMetricsForDpi(33, dpi) + Shell.GetSystemMetricsForDpi(92, dpi);
            }
            after.Top = before.Top + frame;
            Marshal.StructureToPtr(after, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        if (m.Msg == WM_DEVICECHANGE && _webReady)
        {
            base.WndProc(ref m);
            _nameCache.Clear();
            var t = new System.Windows.Forms.Timer { Interval = 1500 };
            t.Tick += (_, _) => { t.Stop(); t.Dispose(); if (!IsDisposed) { BuildSidebar(); PushState(); } };
            t.Start();
            return;
        }
        base.WndProc(ref m);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        await InitWebAsync();
    }

    protected override void SetVisibleCore(bool value)
    {
        // Cửa sổ dự phòng không được tự hiện ra
        base.SetVisibleCore(value && !(_spare && !App.Windows.Contains(this)));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        LayoutView();
        if (_webReady) Post(new { type = "window", maximized = WindowState == FormWindowState.Maximized });
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e) { base.OnDpiChanged(e); LayoutView(); }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Cửa sổ cuối cùng đóng thì nhớ lại các tab + vị trí cho lần mở sau
        if (App.Windows.Count == 1 && _tabs.Count > 0) SaveSettings();
        base.OnFormClosing(e);
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        base.OnFormClosed(e);
        _statusTimer.Stop();
        _updater.Changed -= _onUpdater;
        Application.RemoveMessageFilter(this);
        App.Windows.Remove(this);
        _nav.Dispose();
        foreach (var t in _tabs.ToList()) { t.Changed -= OnTabChanged; t.Dispose(); }
        _tabs.Clear();
        if (App.Windows.Count == 0) Application.ExitThread();
    }

    void SaveSettings()
    {
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        if (WindowState != FormWindowState.Minimized || b.Width > 0)
        {
            _settings.X = b.X; _settings.Y = b.Y; _settings.W = b.Width; _settings.H = b.Height;
        }
        _settings.Maximized = WindowState == FormWindowState.Maximized;
        _settings.Tabs = _tabs.Select(t => t.Path).ToList();
        _settings.TabTitles = _tabs.Select(t => t.Title).ToList();
        _settings.Active = _active == null ? 0 : _tabs.IndexOf(_active);
        _settings.Save();
    }

    // ------------------------------------------------------------------ WebView2

    async Task InitWebAsync()
    {
        if (_initStarted) return;
        _initStarted = true;
        try
        {
            var env = await App.WebEnvironment();
            await _web.EnsureCoreWebView2Async(env);
            var core = _web.CoreWebView2;
            var s = core.Settings;
            s.AreDefaultContextMenusEnabled = false;
            s.AreDevToolsEnabled = false;
            s.IsStatusBarEnabled = false;
            s.IsZoomControlEnabled = false;
            s.AreBrowserAcceleratorKeysEnabled = false;
            s.IsNonClientRegionSupportEnabled = true;   // cho phép kéo cửa sổ bằng header (app-region: drag)
            core.SetVirtualHostNameToFolderMapping("mexplorer.app",
                Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += (_, a) =>
            {
                try { OnWebMessage(a.WebMessageAsJson); }
                catch (Exception ex) { Log.Write("WebMessage: " + ex); }
            };
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.Navigate("https://mexplorer.app/index.html?theme=" + (App.Dark ? "dark" : "light"));
        }
        catch (Exception ex)
        {
            Log.Write("InitWeb: " + ex);
            MessageBox.Show(this,
                "Không khởi tạo được giao diện (Microsoft Edge WebView2).\nHãy cài \"WebView2 Runtime\" của Microsoft rồi mở lại MExplorer.\n\n" + ex.Message,
                "MExplorer", MessageBoxButtons.OK, MessageBoxIcon.Error);
            if (_smokeDir != null) Close();
        }
    }

    void Post(object o)
    {
        if (!_webReady || IsDisposed) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o)); }
        catch (Exception ex) { Log.Write("Post: " + ex.Message); }
    }

    void Toast(string text) => Post(new { type = "toast", text });

    static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static int Int(JsonElement e, string name, int def = -1) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : def;
    static double Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;

    void OnWebMessage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var m = doc.RootElement;
        var tab = _tabs.FirstOrDefault(t => t.Id == Int(m, "id"));
        switch (Str(m, "cmd"))
        {
            case "ready":
                _webReady = true;
                BuildSidebar();
                if (_tabs.Count > 0) Activate(_active ?? _tabs[Math.Clamp(_startActive, 0, _tabs.Count - 1)]);
                _statusTimer.Start();
                if (!App.UpdateChecked && !_spare) { App.UpdateChecked = true; _ = _updater.CheckAsync(); }
                if (_smokeDir != null && !_spare) StartSmoke();
                break;
            case "layout":
                _insTop = Num(m, "top"); _insLeft = Num(m, "left"); _insRight = Num(m, "right"); _insBottom = Num(m, "bottom");
                LayoutView();
                break;
            case "overlay":
                _overlay = m.TryGetProperty("on", out var on) && on.GetBoolean();
                LayoutView();
                break;
            case "newTab": NewTab(Str(m, "path")); break;
            case "closeTab": if (tab != null) CloseTab(tab); break;
            case "activateTab": if (tab != null) Activate(tab); break;
            case "moveTab":
                if (tab != null)
                {
                    _tabs.Remove(tab);
                    _tabs.Insert(Math.Clamp(Int(m, "index", 0), 0, _tabs.Count), tab);
                    PushState();
                }
                break;
            case "nextTab": CycleTab(Int(m, "dir", 1)); break;
            case "nav": Nav(Str(m, "action")); break;
            case "go": Go(Str(m, "path"), false); break;
            case "goNewTab": Go(Str(m, "path"), true); break;
            case "search": Search(Str(m, "text")); break;
            case "toggleBookmark": ToggleBookmark(); break;
            case "moveBookmark":
                {
                    int from = Int(m, "from"), to = Int(m, "to");
                    if (from >= 0 && from < _settings.Bookmarks.Count)
                    {
                        var b = _settings.Bookmarks[from];
                        _settings.Bookmarks.RemoveAt(from);
                        _settings.Bookmarks.Insert(Math.Clamp(to, 0, _settings.Bookmarks.Count), b);
                        _settings.Save(); App.PushAll();
                    }
                    break;
                }
            case "renameBookmark":
                {
                    int i = Int(m, "index"); var name = Str(m, "name").Trim();
                    if (i >= 0 && i < _settings.Bookmarks.Count && name.Length > 0)
                    {
                        _settings.Bookmarks[i].Name = name; _settings.Save(); App.PushAll();
                    }
                    break;
                }
            case "tabMenu": if (tab != null) ShowTabMenu(tab); break;
            case "markMenu": ShowMarkMenu(Int(m, "index")); break;
            case "win": WindowAction(Str(m, "action")); break;
            case "folderOptions": OpenFolderOptions(); break;
            case "checkUpdate": _ = CheckUpdateManual(); break;
            case "applyUpdate": _ = _updater.ApplyAsync(); break;
            case "focusView": _active?.FocusView(); break;
            case "tearTab": if (tab != null) TabDrag.Start(this, tab); break;
            case "dropIndex": DropIndex = Int(m, "index", -1); break;
            case "newFolder": if (_active?.NewFolder() != true) Toast("Không tạo được thư mục ở đây"); break;
            case "setView": _active?.SetView(Str(m, "view")); UpdateStatus(true); break;
            case "viewMenu": ShowViewMenu(); break;
            case "setTheme":
                {
                    var v = Str(m, "value");
                    if (v is "dark" or "light" or "system") { _settings.Theme = v; _settings.Save(); App.ApplyTheme(); }
                    break;
                }
            case "setOption":
                {
                    bool val = m.TryGetProperty("value", out var pv) && pv.ValueKind == JsonValueKind.True;
                    switch (Str(m, "name"))
                    {
                        case "winE": _settings.WinE = val; break;
                        case "newWinTab": _settings.NewWindowAsTab = val; break;
                        case "openFolders": _settings.OpenFolders = val; break;
                    }
                    _settings.Save();
                    if (_smokeDir == null) ShellIntegration.Apply(_settings.WinE, _settings.NewWindowAsTab, _settings.OpenFolders);
                    App.PushAll();
                    break;
                }
        }
    }

    // ------------------------------------------------------------------ bố cục khung Explorer

    void LayoutView()
    {
        if (_active == null) return;
        double k = DeviceDpi / 96.0;
        var c = ClientSize;
        int x = (int)Math.Round(_insLeft * k), y = (int)Math.Round(_insTop * k);
        int w = c.Width - x - (int)Math.Round(_insRight * k), h = c.Height - y - (int)Math.Round(_insBottom * k);
        bool show = _webReady && !_overlay && w > 20 && h > 20 && WindowState != FormWindowState.Minimized;
        // cây thư mục bên trái + thanh kéo đổi độ rộng + khung file
        int tw = (int)Math.Round(Math.Clamp(_settings.TreeWidth, 120, 900) * k), sw = Math.Max(1, (int)Math.Round(3 * k));
        if (w - tw - sw < 240 * k) tw = Math.Max(0, w - sw - (int)(240 * k));
        if (show)
        {
            _nav.Host.Bounds = new Rectangle(x, y, tw, h);
            _split.Bounds = new Rectangle(x + tw, y, sw, h);
            _active.Host.Bounds = new Rectangle(x + tw + sw, y, w - tw - sw, h);
            _nav.Fit();
            if (!_nav.Host.Visible) { _nav.Host.Visible = true; _split.Visible = true; _nav.Host.BringToFront(); _split.BringToFront(); }
            if (!_active.Host.Visible) { _active.Host.Visible = true; _active.Host.BringToFront(); }
        }
        else
        {
            if (_active.Host.Visible) _active.Host.Visible = false;
            if (_nav.Host.Visible) { _nav.Host.Visible = false; _split.Visible = false; }
        }
    }

    // ------------------------------------------------------------------ tab

    ExplorerTab AddTab(string path, string? title, bool activate, int index = -1)
    {
        var t = new ExplorerTab(path, title);
        t.Changed += OnTabChanged;
        if (index < 0 || index > _tabs.Count) _tabs.Add(t); else _tabs.Insert(index, t);
        Controls.Add(t.Host);
        if (activate) Activate(t);
        return t;
    }

    void OnTabChanged(ExplorerTab t)
    {
        if (IsDisposed) return;
        PushState();
        if (t == _active) { UpdateStatus(); _nav.Sync(t.Path); }
    }

    void NewTab(string path) => AddTab(string.IsNullOrWhiteSpace(path) ? Shell.ThisPC : path, null, true);

    void Activate(ExplorerTab t)
    {
        if (_active != null && _active != t) _active.Host.Visible = false;
        _active = t;
        t.EnsureCreated();
        _nav.EnsureCreated();
        LayoutView();
        _nav.Sync(t.Path);
        t.Host.BringToFront();
        PushState();
        UpdateStatus();
    }

    void CloseTab(ExplorerTab t)
    {
        int i = _tabs.IndexOf(t);
        if (i < 0) return;
        if (_tabs.Count == 1) { Close(); return; }   // đóng tab cuối = đóng cửa sổ
        _tabs.Remove(t);
        Controls.Remove(t.Host);
        if (_active == t) { _active = null; Activate(_tabs[Math.Min(i, _tabs.Count - 1)]); }
        else PushState();
        t.Changed -= OnTabChanged;
        t.Dispose();
    }

    // ---- tháo tab ra cửa sổ riêng / gộp tab vào cửa sổ khác (xem TabDrag) ----

    public void ReleaseTab(ExplorerTab t)
    {
        int i = _tabs.IndexOf(t);
        if (i < 0) return;
        _tabs.RemoveAt(i);
        t.Changed -= OnTabChanged;
        t.Host.Visible = false;
        Controls.Remove(t.Host);
        if (_active == t)
        {
            _active = null;
            if (_tabs.Count > 0) Activate(_tabs[Math.Min(i, _tabs.Count - 1)]);
        }
        else PushState();
    }

    public void AdoptAt(ExplorerTab t, int index)
    {
        t.Changed += OnTabChanged;
        if (index < 0 || index > _tabs.Count) _tabs.Add(t); else _tabs.Insert(index, t);
        Controls.Add(t.Host);
        t.ThemeChanged();
        if (_webReady) Activate(t); else _active = t;
    }

    public void MoveTab(ExplorerTab t, int index)
    {
        if (!_tabs.Remove(t)) return;
        _tabs.Insert(Math.Clamp(index < 0 ? _tabs.Count : index, 0, _tabs.Count), t);
        Activate(t);
    }

    /// Vùng thanh tab (toạ độ màn hình), nới thêm 1 chút cho dễ thả.
    public bool StripContains(Point p)
    {
        if (!Visible || WindowState == FormWindowState.Minimized) return false;
        double k = DeviceDpi / 96.0;
        var o = PointToScreen(Point.Empty);
        return new Rectangle(o.X, o.Y - (int)(6 * k), ClientSize.Width, (int)(72 * k)).Contains(p);
    }

    public void ShowDropPreview(Point screen, string title)
    {
        var c = PointToClient(screen);
        int x = (int)Math.Round(c.X / (DeviceDpi / 96.0));
        if (x == _dropX) return;
        _dropX = x;
        Post(new { type = "dropPreview", x, title });
    }

    public void ClearDropPreview()
    {
        if (_dropX == int.MinValue) return;
        _dropX = int.MinValue; DropIndex = -1;
        Post(new { type = "dropPreview", x = (int?)null });
    }

    public void HideTabForDrag(ExplorerTab t) => Post(new { type = "dragHide", id = t.Id });
    public void EndTabDrag() { if (!IsDisposed) { Post(new { type = "dragEnd" }); PushState(); } }

    /// Ảnh chụp cửa sổ hiện tại (để làm ảnh thu nhỏ khi kéo tab).
    public Bitmap Snapshot()
    {
        var bmp = new Bitmap(Math.Max(1, Width), Math.Max(1, Height));
        try { using var g = Graphics.FromImage(bmp); g.CopyFromScreen(Location, Point.Empty, Size); } catch { }
        return bmp;
    }

    void CycleTab(int dir)
    {
        if (_active == null || _tabs.Count < 2) return;
        int i = (_tabs.IndexOf(_active) + (dir < 0 ? -1 : 1) + _tabs.Count) % _tabs.Count;
        Activate(_tabs[i]);
    }

    void Nav(string action)
    {
        if (_active == null) return;
        switch (action)
        {
            case "back": _active.Back(); break;
            case "forward": _active.Forward(); break;
            case "up": _active.Up(); break;
            case "refresh": _active.Refresh(); break;
        }
    }

    void Go(string path, bool newTab)
    {
        path = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"'));
        if (path.Length == 0) return;
        if (File.Exists(path) && !Directory.Exists(path)) path = Path.GetDirectoryName(path) ?? path;
        var pidl = Shell.Parse(path);
        if (pidl == IntPtr.Zero) { Toast("Không tìm thấy đường dẫn này"); return; }
        Shell.Free(pidl);
        if (newTab || _active == null) AddTab(path, null, true);
        else if (!_active.Navigate(path)) Toast("Không mở được thư mục này");
    }

    void Search(string text)
    {
        text = text.Trim();
        if (_active == null || text.Length == 0) return;
        if (!Shell.IsFileSystemPath(_active.Path)) { Toast("Chỉ tìm được trong thư mục thường"); return; }
        var url = "search-ms:query=" + Uri.EscapeDataString(text) + "&crumb=location:" + Uri.EscapeDataString(_active.Path);
        if (!_active.Navigate(url, "Tìm: " + text)) Toast("Không tìm được ở thư mục này");
    }

    // ------------------------------------------------------------------ bookmark

    int BookmarkIndex(string path) =>
        _settings.Bookmarks.FindIndex(b => string.Equals(b.Path, path, StringComparison.OrdinalIgnoreCase));

    void ToggleBookmark()
    {
        if (_active == null) return;
        int i = BookmarkIndex(_active.Path);
        if (i >= 0) { _settings.Bookmarks.RemoveAt(i); Toast("Đã bỏ bookmark"); }
        else { _settings.Bookmarks.Add(new Bookmark { Name = _active.Title, Path = _active.Path }); Toast("Đã thêm bookmark"); }
        _settings.Save();
        App.PushAll();
    }

    void ShowMarkMenu(int index)
    {
        if (index < 0 || index >= _settings.Bookmarks.Count) return;
        var b = _settings.Bookmarks[index];
        new DarkMenu()
            .Item("Mở", () => Go(b.Path, false))
            .Item("Mở trong tab mới", () => Go(b.Path, true))
            .Sep()
            .Item("Đổi tên…", () => Post(new { type = "renameMark", index, name = b.Name }))
            .Item("Xoá bookmark", () => { _settings.Bookmarks.Remove(b); _settings.Save(); App.PushAll(); })
            .Show(Cursor.Position);
    }

    void ShowTabMenu(ExplorerTab t)
    {
        new DarkMenu()
            .Item("Tab mới\tCtrl+T", () => NewTab(""))
            .Item("Nhân đôi tab", () => AddTab(t.Path, t.Title, true, _tabs.IndexOf(t) + 1))
            .Item("Chuyển sang cửa sổ mới", () =>
            {
                double k = DeviceDpi / 96.0;
                var size = WindowState == FormWindowState.Normal ? Size : RestoreBounds.Size;
                TabDrag.DropOutside(this, t, new Point(Left + (int)(40 * k), Top + (int)(40 * k)), size);
            }, _tabs.Count > 1)
            .Sep()
            .Item("Đóng tab\tCtrl+W", () => CloseTab(t))
            .Item("Đóng các tab khác", () =>
            {
                Activate(t);
                foreach (var o in _tabs.Where(x => x != t).ToList()) CloseTab(o);
            }, _tabs.Count > 1)
            .Show(Cursor.Position);
    }

    // ------------------------------------------------------------------ trạng thái gửi cho giao diện

    string DisplayName(string path)
    {
        if (!_nameCache.TryGetValue(path, out var n))
        {
            n = Shell.DisplayName(path);
            if (string.IsNullOrEmpty(n)) n = path;
            _nameCache[path] = n;
        }
        return n;
    }

    void BuildSidebar()
    {
        var quick = new List<object>();
        void Add(string name, string path)
        {
            if (!string.IsNullOrEmpty(path) && (path.StartsWith("::") || Directory.Exists(path))) quick.Add(new { name, path });
        }
        string user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory));
        Add("Downloads", Path.Combine(user, "Downloads"));
        Add("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
        Add("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures));
        Add("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos));
        Add("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic));
        _quick = quick.ToArray();

        var drives = new List<object> { new { name = "This PC", path = Shell.ThisPC, pc = true } };
        try
        {
            foreach (var d in DriveInfo.GetDrives())
            {
                if (d.DriveType == DriveType.Network || d.DriveType == DriveType.CDRom) { drives.Add(new { name = d.Name.TrimEnd('\\'), path = d.Name, pc = false }); continue; }
                if (!d.IsReady) continue;
                drives.Add(new { name = DisplayName(d.Name), path = d.Name, pc = false });
            }
        }
        catch (Exception ex) { Log.Write("Drives: " + ex.Message); }
        _drives = drives.ToArray();
    }

    object[] Crumbs(ExplorerTab t)
    {
        var list = new List<object>();
        var p = t.Path;
        if (p == Shell.ThisPC || !Shell.IsFileSystemPath(p)) { list.Add(new { name = t.Title, path = p }); return list.ToArray(); }
        var root = Path.GetPathRoot(p) ?? p;
        if (!p.StartsWith(@"\\")) list.Add(new { name = "This PC", path = Shell.ThisPC });
        list.Add(new { name = p.StartsWith(@"\\") ? root : DisplayName(root), path = root });
        var cur = root;
        foreach (var seg in p[root.Length..].Split('\\', StringSplitOptions.RemoveEmptyEntries))
        {
            cur = Path.Combine(cur, seg);
            list.Add(new { name = seg, path = cur });
        }
        return list.ToArray();
    }

    public void PushState()
    {
        if (!_webReady || _active == null) return;
        Post(new
        {
            type = "state",
            version = _updater.CurrentVersion,
            tabs = _tabs.Select(t => new { id = t.Id, title = t.Title, path = t.Path }).ToArray(),
            active = _active.Id,
            path = _active.Path,
            editable = Shell.IsFileSystemPath(_active.Path),
            canBack = _active.CanBack,
            canForward = _active.CanForward,
            crumbs = Crumbs(_active),
            bookmarked = BookmarkIndex(_active.Path) >= 0,
            bookmarks = _settings.Bookmarks.Select(b => new { name = b.Name, path = b.Path }).ToArray(),
            quick = _quick,
            drives = _drives,
            update = new { status = _updater.Status, version = _updater.NewVersion, progress = _updater.Progress },
            maximized = WindowState == FormWindowState.Maximized,
            theme = App.Dark ? "dark" : "light",
            themeSetting = _settings.Theme,
            winE = _settings.WinE,
            openFolders = _settings.OpenFolders,
            newWinTab = _settings.NewWindowAsTab,
            status = _status
        });
    }

    string _view = "";

    void UpdateStatus(bool force = false)
    {
        if (_active == null || !_webReady) return;
        var (total, sel) = _active.Counts();
        var s = total < 0 ? "" : sel > 0 ? $"{total} mục · {sel} mục đang chọn" : $"{total} mục";
        var v = _active.GetView();
        if (!force && s == _status && v == _view) return;
        _status = s; _view = v;
        Post(new { type = "status", text = s, view = v });
    }

    void ShowViewMenu()
    {
        if (_active == null) return;
        var cur = _active.GetView();
        var menu = new DarkMenu();
        foreach (var m in ExplorerTab.ViewModes)
        {
            var key = m.key;
            menu.Item((key == cur ? "✓  " : "     ") + m.label, () => { _active?.SetView(key); UpdateStatus(true); });
        }
        menu.Show(Cursor.Position);
    }

    // ------------------------------------------------------------------ hành động khác

    void WindowAction(string a)
    {
        switch (a)
        {
            case "min": WindowState = FormWindowState.Minimized; break;
            case "max": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; break;
            case "close": Close(); break;
            case "resizeTop":
                if (WindowState == FormWindowState.Normal)
                {
                    Shell.ReleaseCapture();
                    Shell.SendMessage(Handle, 0x00A1 /*WM_NCLBUTTONDOWN*/, (IntPtr)12 /*HTTOP*/, IntPtr.Zero);
                }
                break;
        }
    }

    /// Mở hộp thoại Folder Options gốc của Windows Explorer.
    void OpenFolderOptions()
    {
        try { Process.Start(new ProcessStartInfo("rundll32.exe", "shell32.dll,Options_RunDLL 0") { UseShellExecute = false }); }
        catch (Exception ex) { Log.Write("FolderOptions: " + ex.Message); Toast("Không mở được Folder Options"); }
    }

    async Task CheckUpdateManual()
    {
        if (_updater.Status == "available") { await _updater.ApplyAsync(); return; }
        await _updater.CheckAsync();
        switch (_updater.Status)
        {
            case "latest": Toast("Bạn đang dùng bản mới nhất"); break;
            case "available": Toast($"Có bản mới v{_updater.NewVersion} — bấm nút cập nhật lần nữa để cài"); break;
            case "error": Toast("Không kiểm tra được bản cập nhật, hãy thử lại sau"); break;
            case "dev": Toast("Bản chạy thử: chưa cài bằng bộ cài nên không tự cập nhật"); break;
        }
    }

    // ------------------------------------------------------------------ phím tắt khi đang đứng trong khung file

    public bool PreFilterMessage(ref Message m)
    {
        const int WM_KEYFIRST = 0x0100, WM_KEYDOWN = 0x0100, WM_SYSKEYDOWN = 0x0104, WM_KEYLAST = 0x0109, WM_XBUTTONUP = 0x020C;
        var a = _active;
        if (a == null || !a.Created || !a.Host.IsHandleCreated) return false;
        if (m.Msg != WM_XBUTTONUP && (m.Msg < WM_KEYFIRST || m.Msg > WM_KEYLAST)) return false;
        if (m.HWnd != a.Host.Handle && !Shell.IsChild(a.Host.Handle, m.HWnd)) return false;

        if (m.Msg == WM_XBUTTONUP)
        {
            int btn = (int)(((long)m.WParam >> 16) & 0xFFFF);
            if (btn == 1) a.Back(); else if (btn == 2) a.Forward();
            return true;
        }
        if ((m.Msg == WM_KEYDOWN || m.Msg == WM_SYSKEYDOWN) && Shortcut((Keys)((int)(long)m.WParam & 0xFFFF) | ModifierKeys)) return true;

        var msg = new MSG { hwnd = m.HWnd, message = (uint)m.Msg, wParam = m.WParam, lParam = m.LParam };
        return a.TranslateAccelerator(ref msg);
    }

    bool Shortcut(Keys k)
    {
        switch (k)
        {
            case Keys.Control | Keys.T: NewTab(""); return true;
            case Keys.Control | Keys.W: if (_active != null) CloseTab(_active); return true;
            case Keys.Control | Keys.Tab: CycleTab(1); return true;
            case Keys.Control | Keys.Shift | Keys.Tab: CycleTab(-1); return true;
            case Keys.Control | Keys.D: ToggleBookmark(); return true;
            case Keys.Control | Keys.N:
            case Keys.Control | Keys.Shift | Keys.N:
                // Ctrl+N mặc định của Explorer là mở cửa sổ Explorer gốc → đổi thành tạo thư mục mới
                if (_active?.NewFolder() != true) Toast("Không tạo được thư mục ở đây");
                return true;
            case Keys.Control | Keys.L:
            case Keys.Alt | Keys.D:
            case Keys.F4:
                _web.Focus(); Post(new { type = "focusAddr" }); return true;
            case Keys.Control | Keys.E:
            case Keys.Control | Keys.F:
            case Keys.F3:
                _web.Focus(); Post(new { type = "focusSearch" }); return true;
            case Keys.Alt | Keys.Left: _active?.Back(); return true;
            case Keys.Alt | Keys.Right: _active?.Forward(); return true;
            case Keys.Alt | Keys.Up: _active?.Up(); return true;
            case Keys.Back:
                // Đang đổi tên file thì để Backspace xoá chữ như bình thường
                if (Shell.ClassName(Shell.GetFocus()) == "Edit") return false;
                _active?.Back(); return true;
        }
        return false;
    }

    // ------------------------------------------------------------------ tự kiểm tra khi build (CI)

    string SmokeState()
    {
        var (total, sel) = _active?.Counts() ?? (-2, 0);
        return $"tabs={_tabs.Count} created={_active?.Created} path={_active?.Path} title={_active?.Title} items={total} back={_active?.CanBack} fwd={_active?.CanForward} " +
               $"marks={_settings.Bookmarks.Count} hostVisible={_active?.Host.Visible} host={_active?.Host.Bounds} windows={App.Windows.Count} tree={_nav.Selected()} treeHost={_nav.Host.Bounds}";
    }

    Bitmap SmokeShot(string label)
    {
        Shell.SetForegroundWindow(Handle); Activate();
        Application.DoEvents();
        var bmp = new Bitmap(Width, Height);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(Location, Point.Empty, Size);
        var origin = PointToScreen(Point.Empty);
        double k = DeviceDpi / 96.0;
        string Px(string name, double x, double y)
        {
            int px = origin.X - Left + (int)(x * k), py = origin.Y - Top + (int)(y * k);
            if (px < 0 || py < 0 || px >= bmp.Width || py >= bmp.Height) return name + "=out";
            var c = bmp.GetPixel(px, py);
            return $"{name}=#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        double cw = ClientSize.Width / k, ch = ClientSize.Height / k;
        Log.Write($"SMOKE pixels[{label}] " + string.Join(" ",
            Px("header", 200, 8), Px("nav", 5, 80), Px("side", 5, ch - 80), Px("footer", cw / 2, ch - 5),
            Px("navPane", 40, ch - 60), Px("treeTop", 60, 160), Px("viewTopLeft", 320, 150), Px("viewCenter", (230 + cw) / 2, (144 + ch) / 2), Px("viewBottomRight", cw - 30, ch - 60)));
        return bmp;
    }

    void StartSmoke()
    {
        if (App.Windows.Count > 1 || App.Windows[0] != this) return;   // chỉ cửa sổ đầu tiên chạy kịch bản
        if (App.Probe) { StartProbe(); return; }
        int step = 0;
        MainForm? second = null;
        var nf = Path.Combine(_smokeDir!, "nf");
        Directory.CreateDirectory(nf);
        var t = new System.Windows.Forms.Timer { Interval = 5000 };
        t.Tick += (_, _) =>
        {
            t.Interval = 1500;
            try
            {
                Log.Write($"SMOKE step{step} {SmokeState()} view={_active?.GetView()}");
                switch (step++)
                {
                    case 0:
                        Log.Write($"SMOKE webReady={_webReady} client={ClientSize} window={Bounds} dpi={DeviceDpi} insets={_insTop},{_insLeft},{_insRight},{_insBottom} update={_updater.Status} os={Environment.OSVersion.Version} spare={App.Spare != null}");
                        LogChildren();
                        Go(@"C:\", false); return;
                    case 1: _active?.Back(); return;
                    case 2: _active?.Forward(); return;
                    case 3: _active?.Up(); return;
                    case 4: ToggleBookmark(); NewTab(""); return;
                    case 5: CycleTab(1); Go(Environment.GetFolderPath(Environment.SpecialFolder.Windows), false); return;
                    case 6: SmokeShot("dark").Dispose(); _settings.Theme = "light"; App.ApplyTheme(); return;
                    case 7:
                        using (var b = SmokeShot("light")) b.Save(Path.Combine(_smokeDir!, "smoke.png"), ImageFormat.Png);
                        Log.Write($"SMOKE spareBeforeDetach={App.Spare != null}");
                        second = TabDrag.DropOutside(this, _active!, new Point(Left + 60, Top + 60), Size); return;
                    case 8: Log.Write("SMOKE detached: " + second?.SmokeState()); return;
                    case 9: if (second != null && second != this) TabDrag.DropOn(second, second._active!, this, 0); return;
                    case 10: Log.Write($"SMOKE merged tabs={_tabs.Count} windows={App.Windows.Count} firstTab={_tabs[0].Title}"); Go(nf, false); return;
                    case 11: Log.Write("SMOKE newFolder=" + _active?.NewFolder()); return;
                    case 12:
                        Log.Write("SMOKE newFolderExists=" + Directory.GetDirectories(nf).Length + " " + string.Join("|", Directory.GetDirectories(nf).Select(Path.GetFileName)) +
                                  " focus=" + Shell.ClassName(Shell.GetFocus()));
                        SendKeys.SendWait("{ESC}"); return;
                    case 13: _active?.SetView("large"); return;
                    case 14: Log.Write("SMOKE viewAfterLarge=" + _active?.GetView()); _active?.SetView("details"); Go(@"C:\", false); return;
                    case 15:
                        Log.Write("SMOKE select=" + _active?.SelectChild(Environment.GetFolderPath(Environment.SpecialFolder.Windows)));
                        BringUp(); _active?.FocusView(); SendKeys.SendWait("{ENTER}"); return;
                    case 16:
                        {
                            Log.Write($"SMOKE inViewOpen path={_active?.Path} tabs={_tabs.Count}");
                            // bấm chuột thật vào ổ C: trong cây bên trái
                            var pt = _nav.ItemScreenPoint(@"C:\");
                            Log.Write($"SMOKE treeClick at={pt}");
                            if (pt != null)
                            {
                                BringUp();
                                Cursor.Position = pt.Value;
                                Shell.mouse_event(0x2, 0, 0, 0, UIntPtr.Zero);
                                Shell.mouse_event(0x4, 0, 0, 0, UIntPtr.Zero);
                            }
                            return;
                        }
                    case 17: Log.Write($"SMOKE afterTreeClick path={_active?.Path} tree={_nav.Selected()}"); _settings.Theme = "dark"; App.ApplyTheme(); return;
                    case 18: SmokeShot("dark2").Dispose(); LogChildren(); return;
                }
                t.Stop();
                Log.Write(App.Windows.Count == 1 && _tabs.Count == 2 ? "SMOKE done" : "SMOKE FAILED merge");
            }
            catch (Exception ex) { Log.Write("SMOKE error: " + ex); }
            Close();
        };
        t.Start();
    }

    /// Thử nhanh 1 cách gắn khung Explorer: có cây thư mục không, có chuyển thư mục được không.
    void StartProbe()
    {
        int step = 0;
        var t = new System.Windows.Forms.Timer { Interval = 4000 };
        t.Tick += (_, _) =>
        {
            t.Interval = 1500;
            try
            {
                Log.Write($"PROBE[{App.Variant}] step{step} path={_active?.Path} items={_active?.Counts().total} back={_active?.CanBack}");
                switch (step++)
                {
                    case 0: LogChildren(); Go(@"C:\", false); return;
                    case 1: Go(@"C:\Users", false); return;
                    case 2: _active?.Back(); return;
                }
                t.Stop();
                LogChildren();
                Log.Write($"PROBE[{App.Variant}] RESULT path={_active?.Path} back={_active?.CanBack} fwd={_active?.CanForward}");
            }
            catch (Exception ex) { Log.Write("PROBE error: " + ex); }
            Close();
        };
        t.Start();
    }

    void LogChildren()
    {
        var classes = new List<string>();
        if (_active != null) Shell.EnumChildWindows(_active.Host.Handle, (h, _) => { classes.Add(Shell.ClassName(h)); return true; }, IntPtr.Zero);
        Log.Write("SMOKE children=" + string.Join(",", classes.Distinct()));
        classes.Clear();
        if (_nav.Host.IsHandleCreated) Shell.EnumChildWindows(_nav.Host.Handle, (h, _) => { classes.Add(Shell.ClassName(h)); return true; }, IntPtr.Zero);
        Log.Write("SMOKE treeChildren=" + string.Join(",", classes.Distinct()));
    }
}
