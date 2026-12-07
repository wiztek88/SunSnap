using System.Text.Json.Serialization;

namespace SnapDock;

/// <summary>A filled text box with an arrow pointing at something (tip = TX,TY; box top-left = X,Y).</summary>
public sealed class CalloutAnn : Annotation, ITextAnn
{
    static readonly object MeasureLock = new();
    static readonly Graphics Measure = Graphics.FromImage(new Bitmap(1, 1));

    public float TX { get; set; }
    public float TY { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public string Text { get; set; } = "";
    public float FontSize { get; set; } = 18;
    /// <summary>Outline style: white box with a coloured border and coloured text, instead of a filled box.</summary>
    public bool Outline { get; set; }

    public override ToolKind Kind => Outline ? ToolKind.CalloutOutline : ToolKind.Callout;
    [JsonIgnore] public string FontName => "Segoe UI Semibold";
    [JsonIgnore] public FontStyle Style => FontStyle.Regular;
    [JsonIgnore] float Pad => FontSize * 0.6f + (Outline ? Width / 2 : 0);
    [JsonIgnore] public PointF TextOrigin => new(X + Pad, Y + Pad);
    [JsonIgnore] public Color TextColor => Outline ? (IsLight(Color) ? Color.FromArgb(20, 20, 20) : Color) : IsLight(Color) ? Color.FromArgb(20, 20, 20) : Color.White;
    [JsonIgnore] public Color TextBack => Outline ? Color.White : Color;

    public override void ApplyWidth(float w) { Width = w; FontSize = 10 + w * 2; }

    [JsonIgnore]
    public RectangleF Box
    {
        get
        {
            SizeF sz;
            lock (MeasureLock)
            {
                using var f = new Font(FontName, FontSize, Style, GraphicsUnit.Pixel);
                var t = string.IsNullOrEmpty(Text) ? "W" : Text;
                if (t.EndsWith('\n')) t += "W";
                sz = Measure.MeasureString(t, f, PointF.Empty, StringFormat.GenericTypographic);
            }
            float w = Math.Max(sz.Width, FontSize * 4) + Pad * 2, h = sz.Height + Pad * 2;
            return new RectangleF(X, Y, w, h);
        }
    }

    PointF? ArrowStart(RectangleF box)
    {
        var c = new PointF(box.X + box.Width / 2, box.Y + box.Height / 2);
        var inflated = box;
        inflated.Inflate(4, 4);
        if (inflated.Contains(TX, TY)) return null;
        float dx = TX - c.X, dy = TY - c.Y;
        float tx = dx > 0 ? (box.Right - c.X) / dx : dx < 0 ? (box.Left - c.X) / dx : float.MaxValue;
        float ty = dy > 0 ? (box.Bottom - c.Y) / dy : dy < 0 ? (box.Top - c.Y) / dy : float.MaxValue;
        float t = Math.Min(tx, ty);
        return new PointF(c.X + dx * t, c.Y + dy * t);
    }

    /// <summary>A plain click (no drag) puts the box up and to the right of the tip.</summary>
    public void FinishPlacement()
    {
        var b = Box;
        var c = new PointF(b.X + b.Width / 2, b.Y + b.Height / 2);
        if (MathF.Abs(c.X - TX) < 12 && MathF.Abs(c.Y - TY) < 12)
        {
            X = TX + FontSize * 2;
            Y = TY - FontSize * 3.5f - b.Height;
            if (Y < 0) Y = TY + FontSize * 2.5f;
        }
    }

    public override RectangleF Bounds
    {
        get
        {
            var r = RectangleF.Union(Box, new RectangleF(TX, TY, 0, 0));
            r.Inflate(Width + 2, Width + 2);
            return r;
        }
    }

    public override RectangleF PaintBounds
    {
        get
        {
            var box = Box;
            var s = ArrowStart(box);
            return s == null ? box : RectangleF.Union(box, ArrowAnn.ArrowExtent(s.Value, new PointF(TX, TY), Width));
        }
    }

    public override bool HitTest(PointF p, float tol)
    {
        var box = Box;
        var b = box;
        b.Inflate(tol, tol);
        if (b.Contains(p)) return true;
        var s = ArrowStart(box);
        return s != null && SegDist(p, s.Value, new PointF(TX, TY)) <= tol + Math.Max(Width, 6) / 2;
    }

    public override PointF[] Handles
    {
        get
        {
            var b = Box;
            return new[] { new PointF(TX, TY), new PointF(b.X + b.Width / 2, b.Y + b.Height / 2) };
        }
    }

    public override void MoveHandle(int i, PointF p)
    {
        if (i == 0) { TX = p.X; TY = p.Y; return; }
        DragTo(p);
    }

    public override void Offset(float dx, float dy) { TX += dx; TY += dy; X += dx; Y += dy; }

    public override void DragTo(PointF p)
    {
        var b = Box;
        X = p.X - b.Width / 2;
        Y = p.Y - b.Height / 2;
    }

    public override void Draw(Graphics g, Bitmap source)
    {
        var box = Box;
        var start = ArrowStart(box);
        if (start != null) ArrowAnn.DrawArrow(g, Color, Width, start.Value, new PointF(TX, TY));
        if (Outline)
        {
            g.FillRectangle(Brushes.White, box);
            using var border = new Pen(Color, Width) { Alignment = System.Drawing.Drawing2D.PenAlignment.Inset };
            g.DrawRectangle(border, box.X, box.Y, box.Width, box.Height);
        }
        else
        {
            using var fill = new SolidBrush(Color);
            g.FillRectangle(fill, box);
        }
        if (!string.IsNullOrEmpty(Text))
        {
            using var f = new Font(FontName, FontSize, Style, GraphicsUnit.Pixel);
            using var tb = new SolidBrush(TextColor);
            g.DrawString(Text, f, tb, TextOrigin, StringFormat.GenericTypographic);
        }
    }
}

/// <summary>The in-place text box used to type into a Text or Callout annotation.</summary>
static class InlineText
{
    public static TextBox Create(ITextAnn t, Point location, float zoom)
    {
        var tb = new TextBox
        {
            Multiline = true,
            AcceptsReturn = true,
            WordWrap = false,
            ScrollBars = ScrollBars.None,
            BorderStyle = BorderStyle.None,
            Font = new Font(t.FontName, Math.Max(8, t.FontSize * zoom), t.Style, GraphicsUnit.Pixel),
            ForeColor = t.TextColor,
            BackColor = t.TextBack,
            Text = t.Text,
            Location = location,
        };
        Fit(tb);
        tb.TextChanged += (_, _) => Fit(tb);
        return tb;
    }

    static void Fit(TextBox tb)
    {
        var sz = TextRenderer.MeasureText(tb.Text + "W", tb.Font);
        if (tb.Text.EndsWith('\n')) sz.Height += tb.Font.Height;
        tb.Size = new Size(Math.Max(sz.Width + 6, tb.Font.Height * 3), sz.Height + 2);
    }
}
