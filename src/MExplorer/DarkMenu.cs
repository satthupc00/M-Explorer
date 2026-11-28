namespace MExplorer;

/// Menu chuột phải màu tối theo bộ màu Mondiro.
public sealed class DarkMenu : ContextMenuStrip
{
    sealed class Colors : ProfessionalColorTable
    {
        readonly Color Panel, Line, Sel;
        public Colors(bool dark)
        {
            Panel = dark ? Color.FromArgb(0x26, 0x29, 0x2F) : Color.FromArgb(0xF6, 0xF7, 0xF9);
            Line = dark ? Color.FromArgb(0x36, 0x3A, 0x42) : Color.FromArgb(0xD3, 0xD7, 0xDE);
            Sel = dark ? Color.FromArgb(0x3A, 0x24, 0x26) : Color.FromArgb(0xFB, 0xE3, 0xE3);
        }
        public override Color ToolStripDropDownBackground => Panel;
        public override Color ImageMarginGradientBegin => Panel;
        public override Color ImageMarginGradientMiddle => Panel;
        public override Color ImageMarginGradientEnd => Panel;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Color.FromArgb(0xE5, 0x38, 0x3B);
        public override Color MenuItemSelected => Sel;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Line;
    }

    public DarkMenu()
    {
        bool dark = App.Dark;
        Renderer = new ToolStripProfessionalRenderer(new Colors(dark)) { RoundedEdges = false };
        ForeColor = dark ? Color.FromArgb(0xE8, 0xE9, 0xEC) : Color.FromArgb(0x1F, 0x21, 0x26);
        ShowImageMargin = false;
        Font = new Font("Segoe UI", 9.5f);
    }

    public DarkMenu Item(string text, Action onClick, bool enabled = true)
    {
        var it = new ToolStripMenuItem(text) { ForeColor = ForeColor, Enabled = enabled, Padding = new Padding(4, 4, 4, 4) };
        it.Click += (_, _) => onClick();
        Items.Add(it);
        return this;
    }

    public DarkMenu Sep() { Items.Add(new ToolStripSeparator()); return this; }
}
