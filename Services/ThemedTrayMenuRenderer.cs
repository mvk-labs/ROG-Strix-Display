using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RogBrightness.Services;

/// <summary>
/// Sistem tepsisi sağ tık menüsünü (ContextMenuStrip) aktif ROG/ASUS temasıyla uyumlu çizer.
/// </summary>
public sealed class ThemedTrayMenuRenderer : ToolStripProfessionalRenderer
{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwcpRoundSmall = 3;
    private const int DwmwaUseImmersiveDarkMode = 20;

    private static readonly Font MenuRegularFont = new("Segoe UI", 9.5f, FontStyle.Regular);
    private static readonly Font MenuBoldFont = new("Segoe UI", 9.5f, FontStyle.Bold);

    private readonly ThemePalette _p;

    public ThemedTrayMenuRenderer(ThemePalette palette) : base(new PaletteColorTable(palette))
    {
        _p = palette;
        RoundedEdges = false;
    }

    public static void ApplyTo(ContextMenuStrip? menu)
    {
        if (menu == null) return;
        var p = ThemeService.Current;
        menu.ShowImageMargin = false;
        menu.ShowCheckMargin = false;
        menu.BackColor = ToDrawingColor(p.BgCard);
        menu.ForeColor = ToDrawingColor(p.TextPrimary);
        menu.Font = MenuRegularFont;
        menu.Padding = new Padding(4, 5, 4, 5);
        menu.Renderer = new ThemedTrayMenuRenderer(p);

        for (var i = 0; i < menu.Items.Count; i++)
        {
            var item = menu.Items[i];
            if (item is ToolStripMenuItem mi)
            {
                mi.ForeColor = ToDrawingColor(p.TextPrimary);
                mi.BackColor = ToDrawingColor(p.BgCard);
                mi.Padding = new Padding(8, 4, 14, 4);
                mi.Font = i == 0 ? MenuBoldFont : MenuRegularFont;
            }
        }

        menu.HandleCreated -= OnMenuHandleCreated;
        if (menu.IsHandleCreated)
            ApplyWindowAttributes(menu.Handle, p.IsLight);
        else
            menu.HandleCreated += OnMenuHandleCreated;
    }

    private static void OnMenuHandleCreated(object? sender, EventArgs e)
    {
        if (sender is ContextMenuStrip menu && menu.IsHandleCreated)
            ApplyWindowAttributes(menu.Handle, ThemeService.Current.IsLight);
    }

    private static void ApplyWindowAttributes(IntPtr hwnd, bool isLight)
    {
        try
        {
            var corner = DwmwcpRoundSmall;
            DwmSetWindowAttribute(hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));
            var dark = isLight ? 0 : 1;
            DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));
        }
        catch { }
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
    {
        using var b = new SolidBrush(ToDrawingColor(_p.BgCard));
        e.Graphics.FillRectangle(b, e.AffectedBounds);
    }

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        var r = new Rectangle(0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        using var pen = new Pen(ToDrawingColor(_p.BorderStrong), 1f);
        e.Graphics.DrawRectangle(pen, r);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(3, 1, e.Item.Width - 6, e.Item.Height - 2);

        if (e.Item.Selected && e.Item.Enabled)
        {
            using var path = RoundRect(rect, 4);
            using var fill = new SolidBrush(ToDrawingColor(_p.BgHover));
            g.FillPath(fill, path);

            var bar = new Rectangle(rect.X + 1, rect.Y + 4, 3, Math.Max(6, rect.Height - 8));
            using var accent = new SolidBrush(ToDrawingColor(_p.Accent));
            g.FillRectangle(accent, bar);
        }
        else
        {
            using var bg = new SolidBrush(ToDrawingColor(_p.BgCard));
            g.FillRectangle(bg, e.Item.ContentRectangle);
        }
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? ToDrawingColor(_p.TextPrimary) : ToDrawingColor(_p.TextMuted);
        base.OnRenderItemText(e);
    }

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        var y = e.Item.Height / 2;
        using var pen = new Pen(ToDrawingColor(_p.DividerLine), 1f);
        e.Graphics.DrawLine(pen, 10, y, e.Item.Width - 10, y);
    }

    private static Color ToDrawingColor(string hex)
    {
        try { return ColorTranslator.FromHtml(hex); }
        catch { return Color.FromArgb(20, 22, 30); }
    }

    private static GraphicsPath RoundRect(Rectangle r, int radius)
    {
        var path = new GraphicsPath();
        if (r.Width <= 0 || r.Height <= 0)
            return path;
        var d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0)
        {
            path.AddRectangle(r);
            return path;
        }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private sealed class PaletteColorTable : ProfessionalColorTable
    {
        private readonly Color _bg, _hover, _border, _sep;
        public PaletteColorTable(ThemePalette p)
        {
            _bg = ToDrawingColor(p.BgCard);
            _hover = ToDrawingColor(p.BgHover);
            _border = ToDrawingColor(p.BorderStrong);
            _sep = ToDrawingColor(p.DividerLine);
        }
        public override Color ToolStripDropDownBackground => _bg;
        public override Color MenuBorder => _border;
        public override Color MenuItemBorder => _hover;
        public override Color MenuItemSelected => _hover;
        public override Color ImageMarginGradientBegin => _bg;
        public override Color ImageMarginGradientMiddle => _bg;
        public override Color ImageMarginGradientEnd => _bg;
        public override Color SeparatorDark => _sep;
        public override Color SeparatorLight => _sep;
    }
}
