using System.Drawing.Drawing2D;

namespace SnapDock;

/// <summary>
/// Draws the current snap and handles all the drawing tools. The control always fills the
/// visible area; the image sits inside it, so shapes can be drawn or dragged past the image
/// edge, and the saved image grows (white margin) to include them.
/// </summary>
sealed class Canvas : Control
{
    readonly EditorForm ed;
    public float Zoom { get; private set; } = 1;
    public Annotation Selected { get; private set; }
    public bool IsEditingText => textBox != null;

    PointF origin;          // screen position of image pixel (0,0)
    Rectangle extent;       // image + shapes, in image coordinates

    Annotation draft;
    int handle = -1;
    bool moving, pushed;
    PointF last;

    bool cropping;
    PointF cropStart;
    RectangleF cropRect;

    TextBox textBox;
    Annotation editAnn;
    bool editIsNew;
    string editOriginal;

    Bitmap zoomCache;
    Bitmap zoomCacheSrc;
    float zoomCacheZoom;

    public Canvas(EditorForm ed)
    {
        this.ed = ed;
        SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint
                 | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
        TabStop = true;
        BackColor = Theme.CanvasBg;
    }

    SnapDoc Doc => ed.Doc;
    float Dpi => DeviceDpi / 96f;
    PointF ToImg(Point p) => new((p.X - origin.X) / Zoom, (p.Y - origin.Y) / Zoom);
    PointF ToScr(PointF p) => new(origin.X + p.X * Zoom, origin.Y + p.Y * Zoom);
    internal Point ScreenOf(PointF p) { var s = ToScr(p); return new Point((int)s.X, (int)s.Y); }
    RectangleF ToScr(RectangleF r) => new(origin.X + r.X * Zoom, origin.Y + r.Y * Zoom, r.Width * Zoom, r.Height * Zoom);

    public void SetZoom(float z)
    {
        Zoom = z;
        Invalidate();
    }

    /// <summary>Sizes the control to fill the viewport (or more, when zoomed in) and centres the image + shapes in it.</summary>
    public void Relayout(Size viewport)
    {
        if (Doc == null) return;
        extent = Render.Extent(Doc.Base, Doc.Annotations);
        int pad = (int)(24 * Dpi);
        int cw = (int)Math.Ceiling(extent.Width * Zoom) + pad * 2, ch = (int)Math.Ceiling(extent.Height * Zoom) + pad * 2;
        Size = new Size(Math.Max(viewport.Width, cw), Math.Max(viewport.Height, ch));
        origin = new PointF(
            (float)Math.Round((Width - extent.Width * Zoom) / 2f - extent.X * Zoom),
            (float)Math.Round((Height - extent.Height * Zoom) / 2f - extent.Y * Zoom));
        Invalidate();
    }

    public void ResetState()
    {
        CancelText();
        Selected = null;
        draft = null;
        handle = -1;
        moving = false;
        cropping = false;
        Invalidate();
    }

    public void ClearSelection()
    {
        if (Selected == null) return;
        Selected = null;
        Invalidate();
        ed.UpdateStyleButtons();
    }

    public void DeleteSelected()
    {
        if (Selected == null || Doc == null) return;
        ed.PushUndo();
        Doc.Annotations.Remove(Selected);
        Selected = null;
        ed.MarkDirty();
        ed.UpdateStyleButtons();
    }

    public void CancelDrag()
    {
        draft = null;
        cropping = false;
        Invalidate();
    }

    Annotation HitTest(PointF p)
    {
        for (int i = Doc.Annotations.Count - 1; i >= 0; i--)
            if (Doc.Annotations[i].HitTest(p, 6 / Zoom)) return Doc.Annotations[i];
        return null;
    }

    int HandleAt(Point screen)
    {
        if (Selected == null) return -1;
        var hs = Selected.Handles;
        float r = 7 * Dpi;
        for (int i = 0; i < hs.Length; i++)
        {
            var s = ToScr(hs[i]);
            if (Math.Abs(s.X - screen.X) <= r && Math.Abs(s.Y - screen.Y) <= r) return i;
        }
        return -1;
    }

    // ---------- mouse ----------

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (textBox != null) { CommitText(); return; }
        Focus();
        if (Doc == null) return;
        var p = ToImg(e.Location);

        if (e.Button == MouseButtons.Right)
        {
            Selected = HitTest(p);
            ed.UpdateStyleButtons();
            Invalidate();
            ShowMenu(e.Location);
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (ed.Tool == ToolKind.Crop)
        {
            cropping = true;
            cropStart = p;
            cropRect = RectangleF.Empty;
            return;
        }

        // With any tool: grab a handle of the selected shape, or drag an existing shape to move it.
        // Hold Shift to draw on top of a shape instead.
        handle = HandleAt(e.Location);
        if (handle >= 0) { pushed = false; last = p; return; }
        var hit = (ModifierKeys & Keys.Shift) == 0 || ed.Tool == ToolKind.Select ? HitTest(p) : null;
        if (hit != null || ed.Tool == ToolKind.Select)
        {
            Selected = hit;
            if (hit != null) { moving = true; pushed = false; last = p; }
            ed.UpdateStyleButtons();
            Invalidate();
            return;
        }

        Selected = null;
        ed.UpdateStyleButtons();
        if (ed.Tool == ToolKind.Text)
            BeginText(Styles.Create(ToolKind.Text, p, Doc.Annotations), true);
        else
        {
            draft = Styles.Create(ed.Tool, p, Doc.Annotations);
            Invalidate();
        }
    }

    void ShowMenu(Point at)
    {
        var m = new ContextMenuStrip { Renderer = new FlatRenderer() };
        m.Items.Add("Copy image\tCtrl+C", null, (_, _) => ed.CopyCurrent());
        m.Items.Add("Save as…\tCtrl+Shift+S", null, (_, _) => ed.SaveAs());
        m.Items.Add("Show in folder", null, (_, _) => EditorForm.ShowInFolder(Doc?.Path));
        if (Selected != null)
        {
            m.Items.Add(new ToolStripSeparator());
            if (Selected is ITextAnn)
            {
                var target = Selected;
                m.Items.Add("Edit text", null, (_, _) => BeginText(target, false));
            }
            m.Items.Add("Bring to front", null, (_, _) => Reorder(true));
            m.Items.Add("Send to back", null, (_, _) => Reorder(false));
            m.Items.Add("Delete shape\tDel", null, (_, _) => DeleteSelected());
        }
        m.Closed += (_, _) => { try { if (!IsDisposed) BeginInvoke(m.Dispose); else m.Dispose(); } catch { } };
        m.Show(this, at);
    }

    void Reorder(bool front)
    {
        if (Selected == null) return;
        ed.PushUndo();
        Doc.Annotations.Remove(Selected);
        if (front) Doc.Annotations.Add(Selected); else Doc.Annotations.Insert(0, Selected);
        ed.MarkDirty();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (Doc == null) return;
        var p = ToImg(e.Location);

        if (handle >= 0 && Selected != null)
        {
            if (!pushed) { ed.PushUndo(); pushed = true; }
            Selected.MoveHandle(handle, p);
            Invalidate();
        }
        else if (moving && Selected != null)
        {
            if (!pushed) { ed.PushUndo(); pushed = true; }
            Selected.Offset(p.X - last.X, p.Y - last.Y);
            last = p;
            Invalidate();
        }
        else if (draft != null)
        {
            draft.DragTo(p);
            Invalidate();
        }
        else if (cropping)
        {
            var c = new PointF(Math.Clamp(p.X, extent.Left, extent.Right), Math.Clamp(p.Y, extent.Top, extent.Bottom));
            cropRect = RectangleF.FromLTRB(Math.Min(cropStart.X, c.X), Math.Min(cropStart.Y, c.Y), Math.Max(cropStart.X, c.X), Math.Max(cropStart.Y, c.Y));
            Invalidate();
        }
        else
        {
            bool overShape = ed.Tool != ToolKind.Crop && (HandleAt(e.Location) >= 0
                || ((ModifierKeys & Keys.Shift) == 0 || ed.Tool == ToolKind.Select) && HitTest(p) != null);
            Cursor = overShape ? Cursors.SizeAll : ed.Tool switch
            {
                ToolKind.Select => Cursors.Default,
                ToolKind.Text => Cursors.IBeam,
                _ => Cursors.Cross,
            };
        }
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        base.OnMouseUp(e);
        if (Doc == null) return;

        if (handle >= 0 || moving)
        {
            handle = -1;
            moving = false;
            if (pushed) ed.MarkDirty();
        }
        else if (draft != null)
        {
            var d = draft;
            draft = null;
            if (d is CalloutAnn c)
            {
                c.FinishPlacement();
                BeginText(c, true); // type straight into the new callout
            }
            else if (!d.IsTooSmall)
            {
                ed.PushUndo();
                Doc.Annotations.Add(d);
                Selected = d; // show its handles so it can be adjusted or moved straight away
                ed.MarkDirty();
                ed.UpdateStyleButtons();
            }
            Invalidate();
        }
        else if (cropping)
        {
            cropping = false;
            var r = Rectangle.Round(cropRect);
            r.Intersect(extent);
            if (r.Width >= 4 && r.Height >= 4) ed.ApplyCrop(r);
            Invalidate();
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (Doc == null || e.Button != MouseButtons.Left || textBox != null) return;
        if (HitTest(ToImg(e.Location)) is ITextAnn t)
        {
            moving = false;
            handle = -1;
            BeginText((Annotation)t, false);
        }
    }

    /// <summary>Mouse wheel over a step number makes it bigger or smaller.</summary>
    public bool TryWheelResize(Point at, int delta)
    {
        if (Doc == null || textBox != null || HitTest(ToImg(at)) is not StepAnn s) return false;
        ed.PushUndo();
        s.Resize(s.Radius * (delta > 0 ? 1.12f : 1 / 1.12f));
        Selected = s;
        ed.MarkDirty();
        return true;
    }

    // ---------- typing (Text and Callout) ----------

    void BeginText(Annotation a, bool isNew)
    {
        var t = (ITextAnn)a;
        editAnn = a;
        editIsNew = isNew;
        editOriginal = t.Text;
        ed.PushUndo();
        if (isNew) Doc.Annotations.Add(a);
        Selected = null;

        var o = ToScr(t.TextOrigin);
        textBox = InlineText.Create(t, new Point((int)o.X, (int)o.Y), Zoom);
        textBox.TextChanged += (_, _) => { if (textBox != null) { t.Text = textBox.Text; Invalidate(); } };
        textBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; BeginInvoke(CommitText); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; BeginInvoke(CancelText); }
        };
        textBox.LostFocus += (_, _) => BeginInvoke(CommitText);
        Controls.Add(textBox);
        textBox.Focus();
        textBox.SelectionStart = textBox.TextLength;
        Invalidate();
    }

    public void CommitText()
    {
        if (textBox == null) return;
        var tb = textBox;
        textBox = null;
        var t = (ITextAnn)editAnn;
        t.Text = tb.Text.TrimEnd();
        Controls.Remove(tb);
        tb.Dispose();

        if (t.Text.Length > 0) Selected = editAnn;
        if (t.Text.Length == 0)
        {
            Doc.Annotations.Remove(editAnn);
            if (editIsNew) ed.DropLastUndo(); else ed.MarkDirty();
        }
        else if (editIsNew || t.Text != editOriginal) ed.MarkDirty();
        else ed.DropLastUndo();

        editAnn = null;
        Focus();
        ed.UpdateStyleButtons();
        Invalidate();
    }

    void CancelText()
    {
        if (textBox == null) return;
        var tb = textBox;
        textBox = null;
        Controls.Remove(tb);
        tb.Dispose();
        if (Doc != null)
        {
            if (editIsNew) Doc.Annotations.Remove(editAnn);
            else ((ITextAnn)editAnn).Text = editOriginal;
            ed.DropLastUndo();
        }
        editAnn = null;
        Invalidate();
    }

    // ---------- paint ----------

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        using (var bg = new SolidBrush(Theme.CanvasBg)) g.FillRectangle(bg, e.ClipRectangle);
        if (Doc == null) return;
        var img = Doc.Base;

        // white page for the image plus anything hanging off its edges
        var ext = Rectangle.Round(ToScr(extent));
        g.FillRectangle(Brushes.White, ext);
        using (var border = new Pen(Theme.Border)) g.DrawRectangle(border, ext.X - 1, ext.Y - 1, ext.Width + 1, ext.Height + 1);

        var ir = new Rectangle((int)origin.X, (int)origin.Y, (int)Math.Round(img.Width * Zoom), (int)Math.Round(img.Height * Zoom));
        if (Math.Abs(Zoom - 1) < 0.001f)
        {
            g.DrawImage(img, ir, new Rectangle(0, 0, img.Width, img.Height), GraphicsUnit.Pixel);
        }
        else if (Zoom < 1)
        {
            if (zoomCache == null || zoomCacheSrc != img || Math.Abs(zoomCacheZoom - Zoom) > 0.0001f || zoomCache.Size != ir.Size)
            {
                zoomCache?.Dispose();
                zoomCache = new Bitmap(Math.Max(1, ir.Width), Math.Max(1, ir.Height));
                using var gc = Graphics.FromImage(zoomCache);
                gc.InterpolationMode = InterpolationMode.HighQualityBicubic;
                gc.PixelOffsetMode = PixelOffsetMode.HighQuality;
                gc.DrawImage(img, new Rectangle(0, 0, zoomCache.Width, zoomCache.Height));
                zoomCacheSrc = img;
                zoomCacheZoom = Zoom;
            }
            g.DrawImage(zoomCache, ir, new Rectangle(0, 0, zoomCache.Width, zoomCache.Height), GraphicsUnit.Pixel);
        }
        else
        {
            var st0 = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(img, ir);
            g.Restore(st0);
        }

        var st = g.Save();
        g.TranslateTransform(origin.X, origin.Y);
        g.ScaleTransform(Zoom, Zoom);
        Render.Setup(g);
        foreach (var a in Doc.Annotations) a.Draw(g, img);
        draft?.Draw(g, img);
        g.Restore(st);

        if (Selected != null) DrawSelection(g);
        if (cropping && !cropRect.IsEmpty) DrawCrop(g);
    }

    void DrawSelection(Graphics g)
    {
        var r = ToScr(Selected.Bounds);
        using var dash = new Pen(Theme.BarAccentLine, 1) { DashStyle = DashStyle.Dash };
        g.DrawRectangle(dash, r.X, r.Y, r.Width, r.Height);
        float hs = 4 * Dpi;
        using var border = new Pen(Theme.BarAccent, Math.Max(1, Dpi));
        foreach (var h in Selected.Handles)
        {
            var s = ToScr(h);
            var hr = new RectangleF(s.X - hs, s.Y - hs, hs * 2, hs * 2);
            g.FillRectangle(Brushes.White, hr);
            g.DrawRectangle(border, hr.X, hr.Y, hr.Width, hr.Height);
        }
    }

    void DrawCrop(Graphics g)
    {
        var r = ToScr(cropRect);
        using var shade = new SolidBrush(Color.FromArgb(140, 0, 0, 0));
        using var region = new Region(ClientRectangle);
        region.Exclude(r);
        g.FillRegion(shade, region);
        using var pen = new Pen(Theme.BarAccentLine, Math.Max(1, 1.5f * Dpi));
        g.DrawRectangle(pen, r.X, r.Y, r.Width, r.Height);
        var label = $"{(int)cropRect.Width} × {(int)cropRect.Height}";
        using var f = new Font(Theme.UiFamily, (float)Math.Round(12 * Dpi), GraphicsUnit.Pixel);
        var sz = TextRenderer.MeasureText(label, f);
        var box = new Rectangle((int)r.X, (int)Math.Max(0, r.Y - sz.Height - 8), sz.Width + 12, sz.Height + 6);
        using var bg = new SolidBrush(Theme.BarBg);
        g.FillRectangle(bg, box);
        TextRenderer.DrawText(g, label, f, box, Theme.BarText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) zoomCache?.Dispose();
        base.Dispose(disposing);
    }
}
