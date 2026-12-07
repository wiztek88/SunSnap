using System.Drawing.Drawing2D;
using System.Drawing.Text;
using Microsoft.Win32;

namespace SnapDock;

/// <summary>
/// Flat, square, Segoe UI. Neutral greys with one restrained blue accent; follows the Windows
/// light/dark app setting. No rounded corners, shadows, gradients or coloured side bars.
/// </summary>
static class Theme
{
    public static bool Dark { get; private set; }
    public static Color Window, Panel, Border, Text, Muted, Hover, Selected, Accent, AccentText, CanvasBg;

    // The capture overlay toolbar sits on top of arbitrary screen content, so it is always dark.
    public static readonly Color BarBg = Color.FromArgb(32, 33, 36);
    public static readonly Color BarBorder = Color.FromArgb(70, 72, 77);
    public static readonly Color BarHover = Color.FromArgb(58, 60, 65);
    public static readonly Color BarText = Color.FromArgb(232, 234, 237);
    public static readonly Color BarAccent = Color.FromArgb(11, 74, 143);
    public static readonly Color BarAccentLine = Color.FromArgb(106, 166, 240);

    // Windows 11's UI font when present (sharper, better spaced at 100% scaling), else Segoe UI.
    public static readonly string UiFamily = Glyphs.HasFont("Segoe UI Variable Text") ? "Segoe UI Variable Text" : "Segoe UI";
    public static readonly string UiFamilySemibold = Glyphs.HasFont("Segoe UI Variable Text Semibold") ? "Segoe UI Variable Text Semibold" : "Segoe UI Semibold";

    static Theme() => Refresh();

    public static void Refresh()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            Dark = k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { Dark = false; }

        if (Dark)
        {
            Window = Color.FromArgb(32, 32, 32);
            Panel = Color.FromArgb(39, 39, 39);
            Border = Color.FromArgb(62, 62, 62);
            Text = Color.FromArgb(230, 230, 230);
            Muted = Color.FromArgb(155, 155, 155);
            Hover = Color.FromArgb(52, 52, 52);
            Selected = Color.FromArgb(33, 56, 86);
            Accent = Color.FromArgb(106, 166, 240);
            AccentText = Color.FromArgb(16, 16, 16);
            CanvasBg = Color.FromArgb(24, 24, 24);
        }
        else
        {
            Window = Color.White;
            Panel = Color.FromArgb(246, 246, 246);
            Border = Color.FromArgb(210, 210, 210);
            Text = Color.FromArgb(31, 31, 31);
            Muted = Color.FromArgb(102, 102, 102);
            Hover = Color.FromArgb(232, 232, 232);
            Selected = Color.FromArgb(220, 232, 245);
            Accent = Color.FromArgb(11, 74, 143);
            AccentText = Color.White;
            CanvasBg = Color.FromArgb(226, 226, 226);
        }
    }

    public static void ApplyTitleBar(Form f)
    {
        int v = Dark ? 1 : 0;
        Native.DwmSetWindowAttribute(f.Handle, 20 /*DWMWA_USE_IMMERSIVE_DARK_MODE*/, ref v, sizeof(int));
    }

    public static void ApplyScrollbars(Control c) =>
        Native.SetWindowTheme(c.Handle, Dark ? "DarkMode_Explorer" : "Explorer", null);
}

static class Glyphs
{
    public const string Select = "", Arrow = "", Box = "", Ellipse = "", Highlight = "",
        Pen = "", Text = "", Callout = "", Blur = "", Crop = "", Undo = "",
        Redo = "", Copy = "", Save = "", Folder = "", Camera = "", Fit = "",
        Actual = "", Close = "", Delete = "", CalloutOutline = "\uE8BD", Palette = "", Step = "step";

    static readonly string Family = HasFont("Segoe Fluent Icons") ? "Segoe Fluent Icons" : "Segoe MDL2 Assets";

    internal static bool HasFont(string name)
    {
        using var c = new InstalledFontCollection();
        return c.Families.Any(f => f.Name == name);
    }

    public static string For(ToolKind k) => k switch
    {
        ToolKind.Select => Select, ToolKind.Arrow => Arrow, ToolKind.Rect => Box, ToolKind.Ellipse => Ellipse,
        ToolKind.Highlight => Highlight, ToolKind.Pen => Pen, ToolKind.Text => Text, ToolKind.Callout => Callout, ToolKind.CalloutOutline => CalloutOutline,
        ToolKind.Step => Step, ToolKind.Blur => Blur, ToolKind.Crop => Crop, _ => Select,
    };

    /// <summary>
    /// Draws an icon with GDI ClearType at a whole-pixel size, the way Windows itself draws them,
    /// so icons are as sharp as the text next to them (needs an opaque background, which all our
    /// toolbars have).
    /// </summary>
    public static void Draw(Graphics g, string glyph, RectangleF rf, Color c, float pxF)
    {
        int px = Math.Max(8, (int)Math.Round(pxF));
        var r = Rectangle.Round(rf);
        if (glyph == Step)
        {
            var st = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            int d = px - (px % 2);
            var cr = new Rectangle(r.X + (r.Width - d) / 2, r.Y + (r.Height - d) / 2, d, d);
            using var pen = new Pen(c, Math.Max(1f, px / 14f));
            g.DrawEllipse(pen, cr.X + 0.5f, cr.Y + 0.5f, cr.Width - 1, cr.Height - 1);
            g.Restore(st);
            using var nf = new Font(Theme.UiFamilySemibold, Math.Max(7, (int)Math.Round(px * 0.6f)), GraphicsUnit.Pixel);
            TextRenderer.DrawText(g, "1", nf, cr, c,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
            return;
        }
        using var f = new Font(Family, px, GraphicsUnit.Pixel);
        TextRenderer.DrawText(g, glyph, f, r, c,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.SingleLine);
    }

    /// <summary>Empty bitmap that only reserves the icon's space in a ToolStrip; FlatRenderer draws the glyph.</summary>
    public static Bitmap Placeholder(int size) => new(size, size);
}

/// <summary>Flat renderer for tool strips, menus and the status bar.</summary>
sealed class FlatRenderer : ToolStripRenderer
{
    static void Fill(Graphics g, Rectangle r, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillRectangle(b, r);
    }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) =>
        Fill(e.Graphics, e.AffectedBounds, e.ToolStrip is ToolStripDropDown ? Theme.Window : Theme.Panel);

    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border);
        var r = e.ToolStrip.ClientRectangle;
        if (e.ToolStrip is ToolStripDropDown)
            e.Graphics.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
        else if (e.ToolStrip is StatusStrip)
            e.Graphics.DrawLine(pen, 0, 0, r.Width, 0);
        else
            e.Graphics.DrawLine(pen, 0, r.Height - 1, r.Width, r.Height - 1);
    }

    protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
    {
        var r = new Rectangle(Point.Empty, e.Item.Size);
        var b = e.Item as ToolStripButton;
        if (IsPrimary(e.Item))
        {
            Fill(e.Graphics, r, e.Item.Selected ? ControlPaint.Light(Theme.Accent, 0.15f) : Theme.Accent);
            return;
        }
        if (b is { Checked: true })
        {
            Fill(e.Graphics, r, Theme.Selected);
            using var pen = new Pen(Theme.Accent);
            e.Graphics.DrawRectangle(pen, 0, 0, r.Width - 1, r.Height - 1);
        }
        else if (e.Item.Pressed) Fill(e.Graphics, r, Theme.Selected);
        else if (e.Item.Selected && e.Item.Enabled) Fill(e.Graphics, r, Theme.Hover);
    }

    protected override void OnRenderDropDownButtonBackground(ToolStripItemRenderEventArgs e)
    {
        if ((e.Item.Pressed || e.Item.Selected) && e.Item.Enabled)
            Fill(e.Graphics, new Rectangle(Point.Empty, e.Item.Size), Theme.Hover);
    }

    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Selected && e.Item.Enabled)
            Fill(e.Graphics, new Rectangle(2, 0, e.Item.Width - 4, e.Item.Height), Theme.Hover);
    }

    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) => Fill(e.Graphics, e.AffectedBounds, Theme.Window);

    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var pen = new Pen(Theme.Border);
        var s = e.Item.Size;
        if (e.Vertical) e.Graphics.DrawLine(pen, s.Width / 2, 4, s.Width / 2, s.Height - 4);
        else e.Graphics.DrawLine(pen, 4, s.Height / 2, s.Width - 4, s.Height / 2);
    }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = IsPrimary(e.Item) ? Theme.AccentText
            : !e.Item.Enabled ? Theme.Muted : e.Item.Tag as string == "muted" ? Theme.Muted : Theme.Text;
        base.OnRenderItemText(e);
    }

    static bool IsPrimary(ToolStripItem item) => item.Tag as string == "primary";

    /// <summary>Items whose image is a glyph drawn here with ClearType instead of a pre-rendered bitmap.</summary>
    public static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ToolStripItem, string> GlyphOf = new();

    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e)
    {
        if (!GlyphOf.TryGetValue(e.Item, out var glyph)) { base.OnRenderItemImage(e); return; }
        var color = IsPrimary(e.Item) ? Theme.AccentText : e.Item.Enabled ? Theme.Text : Color.FromArgb(110, Theme.Muted);
        if (!e.Item.Enabled) color = Theme.Dark ? Color.FromArgb(95, 95, 95) : Color.FromArgb(180, 180, 180);
        Glyphs.Draw(e.Graphics, glyph, e.ImageRectangle, color, e.ImageRectangle.Height);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.Muted;
        base.OnRenderArrow(e);
    }

    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        var r = e.ImageRectangle;
        Glyphs.Draw(e.Graphics, "", r, Theme.Text, r.Height * 0.9f);
    }
}
