using System.Drawing.Drawing2D;
using System.Text.Json.Serialization;

namespace SnapDock;

public enum ToolKind { Select, Arrow, Rect, Ellipse, Highlight, Pen, Text, Callout, CalloutOutline, Step, Blur, Crop }

/// <summary>Annotations you type into (Text, Callout).</summary>
public interface ITextAnn
{
    string Text { get; set; }
    float FontSize { get; }
    string FontName { get; }
    FontStyle Style { get; }
    PointF TextOrigin { get; }
    Color TextColor { get; }
    Color TextBack { get; }
}

/// <summary>An editable markup object. Coordinates are image pixels.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(ArrowAnn), "arrow")]
[JsonDerivedType(typeof(RectAnn), "rect")]
[JsonDerivedType(typeof(EllipseAnn), "ellipse")]
[JsonDerivedType(typeof(HighlightAnn), "highlight")]
[JsonDerivedType(typeof(BlurAnn), "blur")]
[JsonDerivedType(typeof(PenAnn), "pen")]
[JsonDerivedType(typeof(TextAnn), "text")]
[JsonDerivedType(typeof(StepAnn), "step")]
[JsonDerivedType(typeof(CalloutAnn), "callout")]
public abstract class Annotation
{
    public int Argb { get; set; } = Color.Red.ToArgb();
    public float Width { get; set; } = 4;

    [JsonIgnore] public Color Color { get => Color.FromArgb(Argb); set => Argb = value.ToArgb(); }
    [JsonIgnore] public abstract ToolKind Kind { get; }
    [JsonIgnore] public abstract RectangleF Bounds { get; }
    /// <summary>The area actually painted (used to grow the image when a shape hangs over its edge).</summary>
    [JsonIgnore] public virtual RectangleF PaintBounds => Bounds;
    [JsonIgnore] public virtual bool IsTooSmall => false;
    [JsonIgnore] public virtual PointF[] Handles => Array.Empty<PointF>();

    public abstract void Draw(Graphics g, Bitmap source);
    public abstract void Offset(float dx, float dy);
    public abstract void DragTo(PointF p);
    public virtual void MoveHandle(int index, PointF p) { }
    public virtual void ApplyWidth(float w) => Width = w;
    public virtual Annotation Clone() => (Annotation)MemberwiseClone();

    public virtual bool HitTest(PointF p, float tol)
    {
        var b = Bounds;
        b.Inflate(tol, tol);
        return b.Contains(p);
    }

    protected static float SegDist(PointF p, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y;
        float len2 = dx * dx + dy * dy;
        float t = len2 < 0.0001f ? 0 : Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / len2, 0, 1);
        float x = a.X + t * dx - p.X, y = a.Y + t * dy - p.Y;
        return MathF.Sqrt(x * x + y * y);
    }

    public static bool IsLight(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B > 170;
}

public abstract class TwoPointAnn : Annotation
{
    public float X1 { get; set; }
    public float Y1 { get; set; }
    public float X2 { get; set; }
    public float Y2 { get; set; }

    [JsonIgnore]
    public RectangleF Rect => RectangleF.FromLTRB(Math.Min(X1, X2), Math.Min(Y1, Y2), Math.Max(X1, X2), Math.Max(Y1, Y2));

    public override RectangleF Bounds { get { var r = Rect; r.Inflate(Width / 2, Width / 2); return r; } }
    public override bool IsTooSmall => Math.Abs(X2 - X1) < 3 && Math.Abs(Y2 - Y1) < 3;
    public override void Offset(float dx, float dy) { X1 += dx; Y1 += dy; X2 += dx; Y2 += dy; }
    public override void DragTo(PointF p) { X2 = p.X; Y2 = p.Y; }

    public override PointF[] Handles => new[] { new PointF(X1, Y1), new PointF(X2, Y1), new PointF(X1, Y2), new PointF(X2, Y2) };

    public override void MoveHandle(int i, PointF p)
    {
        switch (i)
        {
            case 0: X1 = p.X; Y1 = p.Y; break;
            case 1: X2 = p.X; Y1 = p.Y; break;
            case 2: X1 = p.X; Y2 = p.Y; break;
            case 3: X2 = p.X; Y2 = p.Y; break;
        }
    }
}

public sealed class ArrowAnn : TwoPointAnn
{
    public override ToolKind Kind => ToolKind.Arrow;
    public override PointF[] Handles => new[] { new PointF(X1, Y1), new PointF(X2, Y2) };
    public override void MoveHandle(int i, PointF p) { if (i == 0) { X1 = p.X; Y1 = p.Y; } else { X2 = p.X; Y2 = p.Y; } }
    public override bool HitTest(PointF p, float tol) => SegDist(p, new(X1, Y1), new(X2, Y2)) <= tol + Math.Max(Width, 8) / 2;
    public override RectangleF Bounds { get { var r = Rect; float h = Math.Max(12, Width * 3.5f); r.Inflate(h, h); return r; } }

    public override void Draw(Graphics g, Bitmap source) => DrawArrow(g, Color, Width, new PointF(X1, Y1), new PointF(X2, Y2));

    public override RectangleF PaintBounds => ArrowExtent(new PointF(X1, Y1), new PointF(X2, Y2), Width);

    public static RectangleF ArrowExtent(PointF a, PointF b, float width)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, len = MathF.Sqrt(dx * dx + dy * dy);
        float w2 = width / 2;
        if (len < 0.5f) return new RectangleF(a.X - w2, a.Y - w2, width, width);
        float ux = dx / len, uy = dy / len;
        float head = Math.Min(Math.Max(12, width * 3.5f), len), hw = head * 0.55f;
        var bp = new PointF(b.X - ux * head, b.Y - uy * head);
        PointF[] pts = { b, new(bp.X - uy * hw, bp.Y + ux * hw), new(bp.X + uy * hw, bp.Y - ux * hw) };
        float minX = Math.Min(a.X - w2, pts.Min(p => p.X)), minY = Math.Min(a.Y - w2, pts.Min(p => p.Y));
        float maxX = Math.Max(a.X + w2, pts.Max(p => p.X)), maxY = Math.Max(a.Y + w2, pts.Max(p => p.Y));
        return RectangleF.FromLTRB(minX, minY, maxX, maxY);
    }

    public static void DrawArrow(Graphics g, Color color, float width, PointF a, PointF b)
    {
        float dx = b.X - a.X, dy = b.Y - a.Y, len = MathF.Sqrt(dx * dx + dy * dy);
        if (len < 0.5f) return;
        float ux = dx / len, uy = dy / len;
        float head = Math.Min(Math.Max(12, width * 3.5f), len);
        float hw = head * 0.55f;
        var basePt = new PointF(b.X - ux * head, b.Y - uy * head);
        using var pen = new Pen(color, width) { StartCap = LineCap.Round, EndCap = LineCap.Flat };
        if (len > head) g.DrawLine(pen, a.X, a.Y, basePt.X + ux, basePt.Y + uy);
        PointF[] tri = { b, new(basePt.X - uy * hw, basePt.Y + ux * hw), new(basePt.X + uy * hw, basePt.Y - ux * hw) };
        using var br = new SolidBrush(color);
        g.FillPolygon(br, tri);
    }
}

public sealed class RectAnn : TwoPointAnn
{
    public override ToolKind Kind => ToolKind.Rect;
    public override void Draw(Graphics g, Bitmap source)
    {
        var r = Rect;
        using var pen = new Pen(Color, Width) { LineJoin = LineJoin.Miter };
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
    }
}

public sealed class EllipseAnn : TwoPointAnn
{
    public override ToolKind Kind => ToolKind.Ellipse;
    public override void Draw(Graphics g, Bitmap source)
    {
        using var pen = new Pen(Color, Width);
        g.DrawEllipse(pen, Rect);
    }
}

public sealed class HighlightAnn : TwoPointAnn
{
    public override ToolKind Kind => ToolKind.Highlight;
    public override RectangleF Bounds => Rect;
    public override void Draw(Graphics g, Bitmap source)
    {
        using var br = new SolidBrush(Color.FromArgb(105, Color));
        g.FillRectangle(br, Rect);
    }
}

public sealed class BlurAnn : TwoPointAnn
{
    public override ToolKind Kind => ToolKind.Blur;
    public override RectangleF Bounds => Rect;
    public override void Draw(Graphics g, Bitmap source)
    {
        var r = Rectangle.Round(Rect);
        r.Intersect(new Rectangle(0, 0, source.Width, source.Height));
        if (r.Width < 2 || r.Height < 2) return;
        int block = Math.Max(5, (int)(Width * 2.5f));
        int sw = Math.Max(1, r.Width / block), sh = Math.Max(1, r.Height / block);
        using var small = new Bitmap(sw, sh);
        using (var gs = Graphics.FromImage(small))
        {
            gs.InterpolationMode = InterpolationMode.HighQualityBicubic;
            gs.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using var ia = new System.Drawing.Imaging.ImageAttributes();
            ia.SetWrapMode(WrapMode.TileFlipXY);
            gs.DrawImage(source, new Rectangle(0, 0, sw, sh), r.X, r.Y, r.Width, r.Height, GraphicsUnit.Pixel, ia);
        }
        var st = g.Save();
        g.InterpolationMode = InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = PixelOffsetMode.Half;
        g.SmoothingMode = SmoothingMode.None;
        g.DrawImage(small, r);
        g.Restore(st);
    }
}

public sealed class PenAnn : Annotation
{
    public List<float> Pts { get; set; } = new();
    public override ToolKind Kind => ToolKind.Pen;

    IEnumerable<PointF> Points()
    {
        for (int i = 0; i + 1 < Pts.Count; i += 2) yield return new PointF(Pts[i], Pts[i + 1]);
    }

    public override RectangleF Bounds
    {
        get
        {
            if (Pts.Count < 2) return RectangleF.Empty;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (var p in Points()) { minX = Math.Min(minX, p.X); minY = Math.Min(minY, p.Y); maxX = Math.Max(maxX, p.X); maxY = Math.Max(maxY, p.Y); }
            var r = RectangleF.FromLTRB(minX, minY, maxX, maxY);
            r.Inflate(Width / 2, Width / 2);
            return r;
        }
    }

    public override bool HitTest(PointF p, float tol)
    {
        var pts = Points().ToArray();
        if (pts.Length == 1) return SegDist(p, pts[0], pts[0]) <= tol + Width / 2;
        for (int i = 1; i < pts.Length; i++)
            if (SegDist(p, pts[i - 1], pts[i]) <= tol + Width / 2) return true;
        return false;
    }

    public override void Offset(float dx, float dy)
    {
        for (int i = 0; i + 1 < Pts.Count; i += 2) { Pts[i] += dx; Pts[i + 1] += dy; }
    }

    public override void DragTo(PointF p)
    {
        if (Pts.Count >= 2)
        {
            float dx = p.X - Pts[^2], dy = p.Y - Pts[^1];
            if (dx * dx + dy * dy < 1) return;
        }
        Pts.Add(p.X); Pts.Add(p.Y);
    }

    public override void Draw(Graphics g, Bitmap source)
    {
        var pts = Points().ToArray();
        if (pts.Length == 0) return;
        if (pts.Length == 1)
        {
            using var b = new SolidBrush(Color);
            g.FillEllipse(b, pts[0].X - Width / 2, pts[0].Y - Width / 2, Width, Width);
            return;
        }
        using var pen = new Pen(Color, Width) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        g.DrawLines(pen, pts);
    }

    public override Annotation Clone()
    {
        var c = (PenAnn)MemberwiseClone();
        c.Pts = new List<float>(Pts);
        return c;
    }
}

public sealed class TextAnn : Annotation, ITextAnn
{
    [JsonIgnore] public string FontName => "Segoe UI";
    [JsonIgnore] public FontStyle Style => FontStyle.Bold;
    [JsonIgnore] public PointF TextOrigin => new(X, Y);
    [JsonIgnore] public Color TextColor => Color;
    [JsonIgnore] public Color TextBack => IsLight(Color) ? Color.FromArgb(45, 45, 45) : Color.White;

    public float X { get; set; }
    public float Y { get; set; }
    public string Text { get; set; } = "";
    public float FontSize { get; set; } = 24;
    public override ToolKind Kind => ToolKind.Text;

    public override void ApplyWidth(float w) { Width = w; FontSize = 12 + w * 3; }

    GraphicsPath BuildPath()
    {
        var path = new GraphicsPath();
        using var ff = new FontFamily("Segoe UI");
        path.AddString(Text ?? "", ff, (int)FontStyle.Bold, FontSize, new PointF(X, Y), StringFormat.GenericDefault);
        return path;
    }

    float Outline => Math.Max(2, FontSize / 6);

    public override RectangleF Bounds
    {
        get
        {
            if (string.IsNullOrEmpty(Text)) return new RectangleF(X, Y, FontSize, FontSize);
            using var p = BuildPath();
            var b = p.GetBounds();
            b.Inflate(Outline, Outline);
            return b;
        }
    }

    public override void Offset(float dx, float dy) { X += dx; Y += dy; }
    public override void DragTo(PointF p) { }

    public override void Draw(Graphics g, Bitmap source)
    {
        if (string.IsNullOrEmpty(Text)) return;
        using var path = BuildPath();
        using var outline = new Pen(IsLight(Color) ? Color.FromArgb(40, 40, 40) : Color.White, Outline) { LineJoin = LineJoin.Round };
        using var fill = new SolidBrush(Color);
        g.DrawPath(outline, path);
        g.FillPath(fill, path);
    }
}

public sealed class StepAnn : Annotation
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Radius { get; set; } = 20;
    public int Number { get; set; } = 1;
    public override ToolKind Kind => ToolKind.Step;

    public override void ApplyWidth(float w) { Width = w; Radius = 12 + w * 2; }
    public override RectangleF Bounds => new(X - Radius - 2, Y - Radius - 2, Radius * 2 + 4, Radius * 2 + 4);
    public override bool HitTest(PointF p, float tol) => MathF.Sqrt((p.X - X) * (p.X - X) + (p.Y - Y) * (p.Y - Y)) <= Radius + tol;

    // One handle on the rim (bottom-right): drag it to make the number bigger or smaller.
    public override PointF[] Handles => new[] { new PointF(X + Radius * 0.7071f, Y + Radius * 0.7071f) };
    public override void MoveHandle(int i, PointF p) => Resize(MathF.Sqrt((p.X - X) * (p.X - X) + (p.Y - Y) * (p.Y - Y)));
    public void Resize(float radius) => Radius = Math.Clamp(radius, 8, 300);
    public override void Offset(float dx, float dy) { X += dx; Y += dy; }
    public override void DragTo(PointF p) { X = p.X; Y = p.Y; }

    public override void Draw(Graphics g, Bitmap source)
    {
        var r = new RectangleF(X - Radius, Y - Radius, Radius * 2, Radius * 2);
        using var fill = new SolidBrush(Color);
        g.FillEllipse(fill, r);
        using var ring = new Pen(Color.White, Math.Max(2, Radius / 10));
        g.DrawEllipse(ring, r);
        using var font = new Font("Segoe UI", Radius * 1.05f, FontStyle.Bold, GraphicsUnit.Pixel);
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var tb = new SolidBrush(IsLight(Color) ? Color.Black : Color.White);
        g.DrawString(Number.ToString(), font, tb, r, sf);
    }
}

/// <summary>Per-tool colour and width, remembered between sessions (like Snagit's tool styles).</summary>
public static class Styles
{
    public static readonly Color[] Palette =
    {
        Color.FromArgb(229, 57, 53),   // red
        Color.FromArgb(251, 140, 0),   // orange
        Color.FromArgb(255, 222, 0),   // yellow
        Color.FromArgb(67, 160, 71),   // green
        Color.FromArgb(30, 136, 229),  // blue
        Color.FromArgb(142, 36, 170),  // purple
        Color.FromArgb(33, 33, 33),    // black
        Color.White,
    };

    public static readonly (string Name, float Value)[] Widths = { ("Thin", 2), ("Medium", 4), ("Thick", 6), ("Heavy", 10) };

    public static Color ColorFor(ToolKind k)
    {
        if (Settings.Current.ToolColors.TryGetValue(k.ToString(), out var argb)) return Color.FromArgb(argb);
        return k switch { ToolKind.Highlight => Palette[2], ToolKind.Callout => Palette[4], _ => Palette[0] };
    }

    public static float WidthFor(ToolKind k) =>
        Settings.Current.ToolWidths.TryGetValue(k.ToString(), out var w) ? w : 4;

    public static void SetColor(ToolKind k, Color c) { Settings.Current.ToolColors[k.ToString()] = c.ToArgb(); Settings.Save(); }
    public static void SetWidth(ToolKind k, float w) { Settings.Current.ToolWidths[k.ToString()] = w; Settings.Save(); }

    public static Annotation Create(ToolKind k, PointF p, IEnumerable<Annotation> existing)
    {
        Annotation a = k switch
        {
            ToolKind.Arrow => new ArrowAnn { X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y },
            ToolKind.Rect => new RectAnn { X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y },
            ToolKind.Ellipse => new EllipseAnn { X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y },
            ToolKind.Highlight => new HighlightAnn { X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y },
            ToolKind.Blur => new BlurAnn { X1 = p.X, Y1 = p.Y, X2 = p.X, Y2 = p.Y },
            ToolKind.Pen => new PenAnn { Pts = new List<float> { p.X, p.Y } },
            ToolKind.Text => new TextAnn { X = p.X, Y = p.Y },
            ToolKind.Callout => new CalloutAnn { TX = p.X, TY = p.Y, X = p.X, Y = p.Y },
            ToolKind.CalloutOutline => new CalloutAnn { TX = p.X, TY = p.Y, X = p.X, Y = p.Y, Outline = true },
            ToolKind.Step => new StepAnn
            {
                X = p.X, Y = p.Y,
                Number = existing.OfType<StepAnn>().Select(s => s.Number).DefaultIfEmpty(0).Max() + 1,
            },
            _ => null,
        };
        if (a == null) return null;
        a.Color = ColorFor(k);
        a.ApplyWidth(WidthFor(k));
        return a;
    }
}

static class Render
{
    public static void Setup(Graphics g)
    {
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        g.PixelOffsetMode = PixelOffsetMode.Half;
    }

    /// <summary>The image plus any shapes hanging over its edges, in image coordinates.</summary>
    public static Rectangle Extent(Bitmap b, IEnumerable<Annotation> anns)
    {
        RectangleF r = new(0, 0, b.Width, b.Height);
        foreach (var a in anns)
        {
            var pb = a.PaintBounds;
            if (pb.Width > 0 || pb.Height > 0) r = RectangleF.Union(r, pb);
        }
        return Rectangle.FromLTRB((int)Math.Floor(r.Left), (int)Math.Floor(r.Top), (int)Math.Ceiling(r.Right), (int)Math.Ceiling(r.Bottom));
    }

    /// <summary>Final image: grows with a white margin when shapes extend past the captured area.</summary>
    public static Bitmap Flatten(Bitmap b, IEnumerable<Annotation> anns)
    {
        var list = anns.ToList();
        var e = Extent(b, list);
        var r = new Bitmap(e.Width, e.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(r);
        if (e.X != 0 || e.Y != 0 || e.Width != b.Width || e.Height != b.Height) g.Clear(Color.White);
        g.TranslateTransform(-e.X, -e.Y);
        g.DrawImage(b, new Rectangle(0, 0, b.Width, b.Height));
        Setup(g);
        foreach (var a in list) a.Draw(g, b);
        return r;
    }
}

