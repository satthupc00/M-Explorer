namespace MExplorer;

/// Kéo tab ra khỏi thanh tab (kiểu Clover / Chrome):
/// - Có nhiều tab: 1 ảnh thu nhỏ mờ của cửa sổ đi theo chuột. Thả ra chỗ trống → tab thành cửa sổ mới.
/// - Chỉ 1 tab: kéo nguyên cửa sổ đi theo chuột.
/// - Rê lên thanh tab của cửa sổ nào (kể cả cửa sổ cũ): tab chen vào đúng chỗ con trỏ, thả ra là gộp.
/// - Esc: huỷ.
public static class TabDrag
{
    static System.Windows.Forms.Timer? _timer;
    static PreviewForm? _preview;
    static MainForm _src = null!;
    static ExplorerTab _tab = null!;
    static MainForm? _target;
    static bool _wholeWindow;
    static Point _grab;           // vị trí con trỏ so với góc trên-trái cửa sổ (px màn hình)
    static Size _size;

    public static bool Active => _timer != null;

    public static void Start(MainForm src, ExplorerTab tab)
    {
        if (Active) return;
        _src = src; _tab = tab; _target = null;
        _wholeWindow = src.TabCount == 1;
        double k = src.DeviceDpi / 96.0;
        _size = src.WindowState == FormWindowState.Normal ? src.Size : src.RestoreBounds.Size;
        var cur = Cursor.Position;

        if (_wholeWindow)
        {
            if (src.WindowState == FormWindowState.Maximized)
            {
                src.WindowState = FormWindowState.Normal;
                src.Bounds = new Rectangle(cur.X - (int)(150 * k), cur.Y - (int)(36 * k), _size.Width, _size.Height);
            }
            _grab = new Point(cur.X - src.Left, cur.Y - src.Top);
        }
        else
        {
            _grab = new Point((int)(150 * k), (int)(36 * k));
            _preview = new PreviewForm(src.Snapshot(), k);
            src.HideTabForDrag(tab);
        }
        _timer = new System.Windows.Forms.Timer { Interval = 10 };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    static void Tick()
    {
        try
        {
            if (_src.IsDisposed) { Stop(); return; }
            if ((Shell.GetAsyncKeyState(0x1B) & 0x8000) != 0) { Cancel(); return; }
            var p = Cursor.Position;
            bool down = (Shell.GetAsyncKeyState(0x01) & 0x8000) != 0;

            var skip = new List<IntPtr>();
            if (_preview != null) skip.Add(_preview.Handle);
            if (_wholeWindow) skip.Add(_src.Handle);
            var top = Shell.TopWindowAt(p, skip);
            var target = App.Windows.FirstOrDefault(w => !w.IsDisposed && w.IsHandleCreated && w.Handle == top && w.StripContains(p));
            if (_wholeWindow && target == _src) target = null;

            if (target != _target) { _target?.ClearDropPreview(); _target = target; }

            if (target != null)
            {
                target.ShowDropPreview(p, _tab.Title);
                if (_preview != null && _preview.Visible) _preview.Hide();
                if (_wholeWindow && _src.Visible) _src.Hide();
            }
            else
            {
                if (_preview != null)
                {
                    _preview.Location = new Point(p.X + 14, p.Y + 10);
                    if (!_preview.Visible) _preview.Show();
                }
                if (_wholeWindow)
                {
                    _src.Location = new Point(p.X - _grab.X, p.Y - _grab.Y);
                    if (!_src.Visible) _src.Show();
                }
            }

            if (!down) Finish(p);
        }
        catch (Exception ex) { Log.Write("TabDrag: " + ex); Stop(); }
    }

    static void Finish(Point p)
    {
        var target = _target;
        int index = target?.DropIndex ?? -1;
        Stop();
        if (target != null)
        {
            target.ClearDropPreview();
            DropOn(_src, _tab, target, index);
        }
        else if (!_wholeWindow) DropOutside(_src, _tab, new Point(p.X - _grab.X, p.Y - _grab.Y), _size);
        _src.EndTabDrag();
    }

    static void Cancel()
    {
        _target?.ClearDropPreview();
        bool whole = _wholeWindow;
        Stop();
        if (whole && !_src.Visible) _src.Show();
        _src.EndTabDrag();
    }

    static void Stop()
    {
        _timer?.Stop(); _timer?.Dispose(); _timer = null;
        _preview?.Close(); _preview?.Dispose(); _preview = null;
        _target = null;
    }

    /// Thả tab lên thanh tab của 1 cửa sổ (đổi chỗ nếu là chính cửa sổ đó, gộp nếu là cửa sổ khác).
    public static void DropOn(MainForm src, ExplorerTab tab, MainForm target, int index)
    {
        if (target == src) { src.MoveTab(tab, index); return; }
        src.ReleaseTab(tab);
        target.AdoptAt(tab, index);
        if (src.TabCount == 0) src.Close();
        target.BringUp();
    }

    /// Thả tab ra chỗ trống: thành cửa sổ mới tại vị trí đó.
    public static MainForm DropOutside(MainForm src, ExplorerTab tab, Point location, Size size)
    {
        src.ReleaseTab(tab);
        var w = App.TakeWindow(new Rectangle(location, size));
        w.AdoptAt(tab, -1);
        w.Show();
        w.BringUp();
        return w;
    }

    /// Ảnh thu nhỏ mờ đi theo chuột. Không nhận chuột (click xuyên qua), không cướp focus.
    sealed class PreviewForm : Form
    {
        public PreviewForm(Bitmap shot, double k)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Opacity = 0.82;
            int w = (int)(300 * k);
            int h = Math.Max(40, shot.Height * w / Math.Max(1, shot.Width));
            Size = new Size(w, h);
            BackgroundImage = new Bitmap(shot, w, h);
            BackgroundImageLayout = ImageLayout.Stretch;
            shot.Dispose();
            Location = new Point(-32000, -32000);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x20 /*TRANSPARENT*/ | 0x80 /*TOOLWINDOW*/ | 0x80000 /*LAYERED*/ | 0x08000000 /*NOACTIVATE*/;
                return cp;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using var pen = new Pen(Color.FromArgb(0xE5, 0x38, 0x3B), 2);
            e.Graphics.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) BackgroundImage?.Dispose();
            base.Dispose(disposing);
        }
    }
}
