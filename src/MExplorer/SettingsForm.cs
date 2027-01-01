using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace MExplorer;

/// Cửa sổ Cài đặt (giao diện web theo chuẩn Mondiro, theo theme sáng / tối của Windows).
public sealed class SettingsForm : Form
{
    static SettingsForm? _open;
    static Task<CoreWebView2Environment>? _env;

    readonly WebView2 _web = new() { Dock = DockStyle.Fill };
    bool _ready;
    string? _page;
    readonly Action _onUpdate;

    static Color Bg => App.Dark ? Color.FromArgb(0x1F, 0x21, 0x26) : Color.FromArgb(0xE9, 0xEB, 0xEF);

    public static void Open(string? page)
    {
        if (_open == null || _open.IsDisposed) { _open = new SettingsForm(page); _open.Show(); }
        else
        {
            if (_open.WindowState == FormWindowState.Minimized) _open.WindowState = FormWindowState.Normal;
            if (page != null) _open.ShowPage(page);
        }
        _open.Activate();
        SetForegroundWindow(_open.Handle);
        if (page == "update") _ = App.Updater.CheckAsync();
    }

    SettingsForm(string? page)
    {
        _page = page;
        Text = "M Explorer";
        BackColor = Bg;
        _web.DefaultBackgroundColor = Bg;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(720, 760);
        MinimumSize = new Size(560, 480);
        try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
        Controls.Add(_web);
        _onUpdate = () => { if (IsHandleCreated && !IsDisposed) BeginInvoke(PushState); };
        App.Updater.Changed += _onUpdate;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0004 | 0x0020);   // tính lại khung: bỏ thanh tiêu đề mặc định
        int dark = App.Dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, 20, ref dark, 4);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x0083 /*WM_NCCALCSIZE*/ && m.WParam != IntPtr.Zero)
        {
            var before = Marshal.PtrToStructure<RECT>(m.LParam);
            base.WndProc(ref m);
            var after = Marshal.PtrToStructure<RECT>(m.LParam);
            int frame = 0;
            if (IsZoomed(Handle)) { uint dpi = (uint)DeviceDpi; frame = GetSystemMetricsForDpi(33, dpi) + GetSystemMetricsForDpi(92, dpi); }
            after.Top = before.Top + frame;
            Marshal.StructureToPtr(after, m.LParam, false);
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    protected override async void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        try
        {
            _env ??= CoreWebView2Environment.CreateAsync(null, Path.Combine(App.DataDir, "WebView2"));
            await _web.EnsureCoreWebView2Async(await _env);
            var core = _web.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false;
            core.Settings.AreDevToolsEnabled = false;
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false;
            core.Settings.IsNonClientRegionSupportEnabled = true;
            core.SetVirtualHostNameToFolderMapping("mexplorer.app", Path.Combine(AppContext.BaseDirectory, "wwwroot"), CoreWebView2HostResourceAccessKind.Allow);
            core.WebMessageReceived += (_, a) => { try { OnMessage(a.WebMessageAsJson); } catch (Exception ex) { Log.Write("Settings msg: " + ex); } };
            core.NewWindowRequested += (_, a) => a.Handled = true;
            core.Navigate("https://mexplorer.app/settings.html?theme=" + (App.Dark ? "dark" : "light"));
        }
        catch (Exception ex)
        {
            Log.Write("Settings WebView2: " + ex);
            MessageBox.Show(this, "Không mở được cửa sổ Cài đặt (thiếu Microsoft Edge WebView2 Runtime).\n\n" + ex.Message, "M Explorer", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Close();
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        App.Updater.Changed -= _onUpdate;
        base.OnFormClosed(e);
    }

    void Post(object o)
    {
        if (!_ready || IsDisposed) return;
        try { _web.CoreWebView2.PostWebMessageAsJson(JsonSerializer.Serialize(o)); } catch { }
    }

    void ShowPage(string page) { _page = page; Post(new { type = "page", page }); }

    void PushState()
    {
        var u = App.Updater;
        Post(new
        {
            type = "state",
            version = App.Version,
            theme = App.Dark ? "dark" : "light",
            autoMerge = App.AutoMerge,
            tabsInTitle = App.TabsInTitle,
            startup = App.StartWithWindows,
            running = App.Injector.Running,
            bookmarks = App.LoadBookmarks(),
            update = new { status = u.Status, version = u.NewVersion, progress = u.Progress },
            maximized = WindowState == FormWindowState.Maximized
        });
    }

    static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    void OnMessage(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var m = doc.RootElement;
        switch (Str(m, "cmd"))
        {
            case "ready":
                _ready = true;
                PushState();
                if (_page != null) ShowPage(_page);
                break;
            case "win":
                switch (Str(m, "action"))
                {
                    case "min": WindowState = FormWindowState.Minimized; break;
                    case "max": WindowState = WindowState == FormWindowState.Maximized ? FormWindowState.Normal : FormWindowState.Maximized; PushState(); break;
                    case "close": Close(); break;
                }
                break;
            case "setOption":
            {
                bool v = m.TryGetProperty("value", out var pv) && pv.ValueKind == JsonValueKind.True;
                switch (Str(m, "name"))
                {
                    case "autoMerge": App.AutoMerge = v; break;
                    case "tabsInTitle": App.TabsInTitle = v; break;
                    case "startup": App.StartWithWindows = v; break;
                }
                PushState();
                break;
            }
            case "saveBookmarks":
            {
                var list = new List<Bookmark>();
                if (m.TryGetProperty("list", out var arr) && arr.ValueKind == JsonValueKind.Array)
                    foreach (var b in arr.EnumerateArray()) list.Add(new Bookmark { name = Str(b, "name"), path = Str(b, "path") });
                App.SaveBookmarks(list);
                PushState();
                break;
            }
            case "openPath": App.OpenInExplorer(Str(m, "path")); break;
            case "checkUpdate": _ = App.Updater.CheckAsync(); break;
            case "applyUpdate": _ = App.Updater.ApplyAsync(); break;
            case "folderOptions": App.OpenFolderOptions(); break;
            case "restartExplorer": App.RestartExplorer(); break;
            case "quit": Close(); Program.Quit(); break;
        }
    }

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] static extern int GetSystemMetricsForDpi(int i, uint dpi);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr a, int x, int y, int cx, int cy, uint f);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
}
