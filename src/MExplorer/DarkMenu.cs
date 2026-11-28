namespace MExplorer;

/// Menu chuột phải màu tối theo bộ màu Mondiro.
public sealed class DarkMenu : ContextMenuStrip
{
    sealed class Colors : ProfessionalColorTable
    {
        static readonly Color Panel = Color.FromArgb(0x26, 0x29, 0x2F), Line = Color.FromArgb(0x36, 0x3A, 0x42), Sel = Color.FromArgb(0x3A, 0x24, 0x26);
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
        Renderer = new ToolStripProfessionalRenderer(new Colors()) { RoundedEdges = false };
        ForeColor = Color.FromArgb(0xE8, 0xE9, 0xEC);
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
