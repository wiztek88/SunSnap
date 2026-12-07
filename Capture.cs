using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using UIA = System.Windows.Automation;

namespace SnapDock;

/// <summary>
/// One capture = one overlay window per monitor, each built from a fresh monitor list.
/// Monitors are never cached, and every window is closed and disposed afterwards, so a
/// dock/undock between captures (or even during one) can't leave stale state behind.
/// </summary>
sealed class CaptureSession
{
    public enum FinishAction { Editor, Copy }

    readonly List<OverlayForm> forms = new();
    readonly Action<Bitmap, List<Annotation>, FinishAction> onDone;
    readonly Action onEnd;
    readonly ElementProbe probe = new();
    bool ended;

    CaptureSession(Action<Bitmap, List<Annotation>, FinishAction> onDone, Action onEnd)
    {
        this.onDone = onDone;
        this.onEnd = onEnd;
        probe.Result += (seq, pt, chain) =>
        {
            foreach (var f in forms.ToArray())
            {
                if (!f.Monitor.Contains(pt)) continue;
                try { f.BeginInvoke(() => f.OnProbe(pt, chain)); } catch { }
            }
        };
    }

    public ElementProbe Probe => probe;

    public static CaptureSession Start(Action<Bitmap, List<Annotation>, FinishAction> onDone, Action onEnd)
    {
        var s = new CaptureSession(onDone, onEnd);
        var windows = WindowList.Visible();
        var monitors = Monitors.All();

        // Grab every monitor first, before any overlay is visible.
        var shots = monitors.Select(m => (m.Bounds, Shot: Grab(m.Bounds))).ToList();
        foreach (var (bounds, shot) in shots)
            s.forms.Add(new OverlayForm(s, bounds, shot, windows));

        foreach (var f in s.forms) f.Show();
        var cur = Native.CursorPos();
        var active = s.forms.FirstOrDefault(f => f.Monitor.Contains(cur)) ?? s.forms[0];
        active.Activate();
        Native.SetForegroundWindow(active.Handle);
        return s;
    }

    static Bitmap Grab(Rectangle r)
    {
        var bmp = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppPArgb);
        using var g = Graphics.FromImage(bmp);
        // Direct BitBlt: .NET's CopyFromScreen rejects SourceCopy|CaptureBlt, and CaptureBlt is
        // needed so layered windows (menus, tooltips, some app windows) are included.
        var dst = g.GetHdc();
        var src = Native.GetDC(IntPtr.Zero);
        try
        {
            if (!Native.BitBlt(dst, 0, 0, r.Width, r.Height, src, r.X, r.Y, Native.SRCCOPY | Native.CAPTUREBLT))
                throw new System.ComponentModel.Win32Exception();
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, src);
            g.ReleaseHdc(dst);
        }
        return bmp;
    }

    public void NotifyStarted(OverlayForm owner)
    {
        foreach (var f in forms)
            if (f != owner) f.ResetToIdle();
    }

    public void Cancel() => End();

    public void Finish(Bitmap image, List<Annotation> anns, FinishAction action)
    {
        End();
        onDone(image, anns, action);
    }

    void End()
    {
        if (ended) return;
        ended = true;
        probe.Dispose();
        foreach (var f in forms)
        {
            try { f.Close(); f.Dispose(); } catch (Exception ex) { Log.Error(ex); }
        }
        forms.Clear();
        onEnd();
    }
}

/// <summary>
/// Finds the UI element under a point the way Snagit does: asks Windows UI Automation for the
/// window's element tree and walks down to the smallest element containing the point (a button,
/// a panel, an image, a table…). Runs on its own thread so a slow app never freezes the overlay;
/// only the latest request is processed.
/// </summary>
sealed class ElementProbe : IDisposable
{
    readonly AutoResetEvent signal = new(false);
    readonly object gate = new();
    (Point Pt, IntPtr Hwnd, int Seq)? pending;
    volatile bool stop;
    int seq;

    public event Action<int, Point, List<Rectangle>> Result;

    public ElementProbe()
    {
        var t = new Thread(Run) { IsBackground = true, Name = "SnapDock element probe" };
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
    }

    public void Request(Point screenPt, IntPtr hwnd)
    {
        lock (gate) pending = (screenPt, hwnd, ++seq);
        signal.Set();
    }

    void Run()
    {
        try
        {
            var cr = new UIA.CacheRequest();
            cr.Add(UIA.AutomationElement.BoundingRectangleProperty);
            cr.TreeFilter = UIA.Automation.ControlViewCondition;
            using (cr.Activate())
            {
                while (!stop)
                {
                    signal.WaitOne();
                    if (stop) return;
                    (Point Pt, IntPtr Hwnd, int Seq)? job;
                    lock (gate) { job = pending; pending = null; }
                    if (job == null) continue;
                    List<Rectangle> chain;
                    try { chain = Walk(job.Value.Pt, job.Value.Hwnd); }
                    catch { chain = new List<Rectangle>(); }
                    if (!stop) Result?.Invoke(job.Value.Seq, job.Value.Pt, chain);
                }
            }
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    static List<Rectangle> Walk(Point pt, IntPtr hwnd)
    {
        var chain = new List<Rectangle>();
        var el = UIA.AutomationElement.FromHandle(hwnd);
        for (int depth = 0; depth < 32 && el != null; depth++)
        {
            UIA.AutomationElementCollection kids;
            try { kids = el.FindAll(UIA.TreeScope.Children, UIA.Automation.ControlViewCondition); }
            catch { break; }

            UIA.AutomationElement best = null;
            Rectangle bestR = Rectangle.Empty;
            long bestArea = long.MaxValue;
            int n = 0;
            foreach (UIA.AutomationElement k in kids)
            {
                if (++n > 800) break;
                System.Windows.Rect r;
                try { r = k.Cached.BoundingRectangle; } catch { continue; }
                if (r.IsEmpty || double.IsInfinity(r.Width) || r.Width < 4 || r.Height < 4) continue;
                var rr = new Rectangle((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height));
                if (!rr.Contains(pt)) continue;
                long area = (long)rr.Width * rr.Height;
                if (area < bestArea) { best = k; bestR = rr; bestArea = area; }
            }
            if (best == null) break;
            if (chain.Count == 0 || chain[^1] != bestR) chain.Add(bestR);
            el = best;
        }
        return chain;
    }

    public void Dispose()
    {
        stop = true;
        signal.Set();
    }
}

sealed class OverlayForm : Form
{
    enum Mode { Idle, Dragging, Annotating }

    sealed class Btn
    {
        public Rectangle R;
        public string Glyph, Label, Tip;
        public Action Click;
        public Func<bool> Active;
        public Color? Swatch;
        public bool Primary;
    }

    static ToolKind lastTool = ToolKind.Select;
    static readonly int OwnPid = Environment.ProcessId;

    readonly CaptureSession session;
    readonly Bitmap shot, dim;
    readonly List<(WinInfo Info, Rectangle Rect)> windows = new();
    readonly List<Annotation> anns = new();
    readonly List<Btn> buttons = new();
    readonly HashSet<Rectangle> snapRects = new();

    public Rectangle Monitor { get; }

    Mode mode = Mode.Idle;
    Point dragStart, cursor = new(-100000, -100000);
    Rectangle sel, hover, toolbar;
    Annotation draft;
    ToolKind tool = lastTool;
    float scale = 1;
    Font uiFont, smallFont;
    Btn hot;

    // element snapping
    WinInfo hoverWindow;
    List<Rectangle> chain = new();
    int levelUp;

    // typing into a Text / Callout
    TextBox textBox;
    Annotation textAnn;
    bool textIsNew;

    public OverlayForm(CaptureSession s, Rectangle monitor, Bitmap shot, List<WinInfo> screenWindows)
    {
        session = s;
        Monitor = monitor;
        this.shot = shot;

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        TopMost = true;
        KeyPreview = true;
        DoubleBuffered = true;
        Cursor = Cursors.Cross;
        BackColor = Color.Black;
        Text = "SnapDock capture";
        Bounds = monitor;

        dim = new Bitmap(shot.Width, shot.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(dim))
        {
            g.DrawImage(shot, new Rectangle(0, 0, shot.Width, shot.Height));
            using var b = new SolidBrush(Color.FromArgb(115, 0, 0, 0));
            g.FillRectangle(b, 0, 0, shot.Width, shot.Height);
        }

        var client = new Rectangle(Point.Empty, monitor.Size);
        foreach (var w in screenWindows)
        {
            var r = w.Rect;
            r.Offset(-monitor.X, -monitor.Y);
            r.Intersect(client);
            if (r.Width > 4 && r.Height > 4)
            {
                windows.Add((w, r));
                snapRects.Add(r);
            }
        }
        snapRects.Add(client);
        hover = client;
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: keep out of Alt+Tab
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        UpdateScale();
    }

    void UpdateScale()
    {
        scale = Math.Max(1, Native.GetDpiForWindow(Handle)) / 96f;
        uiFont?.Dispose();
        smallFont?.Dispose();
        uiFont = new Font(Theme.UiFamily, (float)Math.Round(13 * scale), GraphicsUnit.Pixel);
        smallFont = new Font(Theme.UiFamily, (float)Math.Round(12 * scale), GraphicsUnit.Pixel);
    }

    void PinToMonitor() =>
        Native.SetWindowPos(Handle, Native.HWND_TOPMOST, Monitor.X, Monitor.Y, Monitor.Width, Monitor.Height, Native.SWP_NOACTIVATE);

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        PinToMonitor();
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_DPICHANGED)
        {
            // Don't let Windows rescale us: we must cover exactly this monitor's physical pixels.
            PinToMonitor();
            UpdateScale();
            if (mode == Mode.Annotating) LayoutToolbar();
            Invalidate();
            m.Result = IntPtr.Zero;
            return;
        }
        base.WndProc(ref m);
    }

    public void ResetToIdle()
    {
        CloseText(false);
        mode = Mode.Idle;
        sel = Rectangle.Empty;
        anns.Clear();
        draft = null;
        picked = null;
        movingAnn = false;
        buttons.Clear();
        toolbar = Rectangle.Empty;
        Cursor = Cursors.Cross;
        Invalidate();
    }

    // ---------- element snapping ----------

    (WinInfo Info, Rectangle Rect)? WindowAt(Point p)
    {
        foreach (var w in windows)
            if (w.Rect.Contains(p)) return w;
        return null;
    }

    void Probe(Point clientPt)
    {
        var w = WindowAt(clientPt);
        if (w == null || w.Value.Info.Pid == OwnPid) return;
        session.Probe.Request(new Point(clientPt.X + Monitor.X, clientPt.Y + Monitor.Y), w.Value.Info.Hwnd);
    }

    /// <summary>Called on the UI thread with the element chain (outer → inner) under a screen point.</summary>
    public void OnProbe(Point screenPt, List<Rectangle> screenChain)
    {
        if (IsDisposed) return;
        var client = new Rectangle(Point.Empty, Monitor.Size);
        var w = WindowAt(new Point(screenPt.X - Monitor.X, screenPt.Y - Monitor.Y));
        var list = new List<Rectangle>();
        foreach (var r0 in screenChain)
        {
            var r = r0;
            r.Offset(-Monitor.X, -Monitor.Y);
            r.Intersect(client);
            if (w != null) r.Intersect(w.Value.Rect);
            if (r.Width < 6 || r.Height < 6) continue;
            if (list.Count > 0 && list[^1] == r) continue;
            list.Add(r);
            snapRects.Add(r);
        }
        chain = list;
        if (mode == Mode.Idle)
        {
            hover = ComputeHover();
            Invalidate();
        }
    }

    /// <summary>Window → panel → control… the deepest element under the cursor, or a parent of it after mouse-wheel up.</summary>
    Rectangle ComputeHover()
    {
        var w = WindowAt(cursor);
        if (w == null) return ClientRectangle;
        var levels = new List<Rectangle> { w.Value.Rect };
        foreach (var r in chain)
            if (r.Contains(cursor) && w.Value.Rect.Contains(r) && r != levels[^1]) levels.Add(r);
        levelUp = Math.Clamp(levelUp, 0, levels.Count - 1);
        return levels[levels.Count - 1 - levelUp];
    }

    Point Snap(Point p)
    {
        if ((ModifierKeys & Keys.Alt) != 0) return p;
        int th = (int)(7 * scale);
        int bx = p.X, by = p.Y, dx = th + 1, dy = th + 1;
        foreach (var r in snapRects)
        {
            if (p.Y >= r.Top - th && p.Y <= r.Bottom + th)
            {
                foreach (var x in new[] { r.Left, r.Right })
                    if (Math.Abs(x - p.X) < dx) { dx = Math.Abs(x - p.X); bx = x; }
            }
            if (p.X >= r.Left - th && p.X <= r.Right + th)
            {
                foreach (var y in new[] { r.Top, r.Bottom })
                    if (Math.Abs(y - p.Y) < dy) { dy = Math.Abs(y - p.Y); by = y; }
            }
        }
        return new Point(bx, by);
    }

    // ---------- input ----------

    protected override bool ProcessCmdKey(ref Message msg, Keys k)
    {
        if (textBox != null) return base.ProcessCmdKey(ref msg, k);
        switch (k)
        {
            case Keys.Escape:
                if (draft != null) { draft = null; Invalidate(); }
                else session.Cancel();
                return true;
            case Keys.Enter:
                if (mode == Mode.Annotating) Finish(CaptureSession.FinishAction.Editor);
                return true;
            case Keys.Control | Keys.C:
                if (mode == Mode.Annotating) Finish(CaptureSession.FinishAction.Copy);
                return true;
            case Keys.Control | Keys.Z:
                if (anns.Count > 0) { anns.RemoveAt(anns.Count - 1); picked = null; Invalidate(); }
                return true;
            case Keys.Delete:
            case Keys.Back:
                DeletePicked();
                return true;
            case Keys.F:
                if (mode == Mode.Idle)
                {
                    session.NotifyStarted(this);
                    sel = ClientRectangle;
                    EnterAnnotating();
                    return true;
                }
                break;
        }
        if (mode == Mode.Annotating)
        {
            ToolKind? t = k switch
            {
                Keys.H => ToolKind.Highlight, Keys.R => ToolKind.Rect, Keys.E => ToolKind.Ellipse,
                Keys.A => ToolKind.Arrow, Keys.L => ToolKind.Callout, Keys.O => ToolKind.CalloutOutline, Keys.T => ToolKind.Text,
                Keys.P => ToolKind.Pen, Keys.N => ToolKind.Step, Keys.B => ToolKind.Blur, Keys.V => ToolKind.Select,
                _ => null,
            };
            if (t != null) { SetTool(t.Value); return true; }
        }
        return base.ProcessCmdKey(ref msg, k);
    }

    void SetTool(ToolKind t)
    {
        tool = lastTool = t;
        Invalidate();
    }

    Point Clamp(Point p) => new(Math.Clamp(p.X, 0, Width), Math.Clamp(p.Y, 0, Height));

    static Rectangle Norm(Point a, Point b) =>
        Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        base.OnMouseWheel(e);
        if (mode == Mode.Annotating)
        {
            if (HitAnn(e.Location) is StepAnn s)
            {
                s.Resize(s.Radius * (e.Delta > 0 ? 1.12f : 1 / 1.12f));
                picked = s;
                Invalidate();
            }
            return;
        }
        if (mode != Mode.Idle) return;
        levelUp += e.Delta > 0 ? 1 : -1;
        if (levelUp < 0) levelUp = 0;
        hover = ComputeHover();
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (textBox != null) { CloseText(true); return; }
        if (!ContainsFocus) Activate();

        if (e.Button == MouseButtons.Right)
        {
            if (draft != null) { draft = null; Invalidate(); return; }
            if (mode == Mode.Annotating && (sel.Contains(e.Location) || toolbar.Contains(e.Location)))
            {
                picked = sel.Contains(e.Location) ? HitAnn(e.Location) : null;
                Invalidate();
                ShowMenu(e.Location);
                return;
            }
            session.Cancel();
            return;
        }
        if (e.Button != MouseButtons.Left) return;

        if (mode == Mode.Annotating)
        {
            var b = buttons.FirstOrDefault(x => x.R.Contains(e.Location));
            if (b != null) { b.Click(); Invalidate(); return; }
            if (toolbar.Contains(e.Location)) return;
            // Shapes can sit outside the selection too (the saved image grows to include them).
            var hitAny = (ModifierKeys & Keys.Shift) == 0 || tool == ToolKind.Select ? HitAnn(e.Location) : null;
            if (hitAny != null)
            {
                picked = hitAny;
                movingAnn = true;
                lastMove = e.Location;
                Invalidate();
                return;
            }
            if (sel.Contains(e.Location))
            {
                // Drag an existing shape to move it (Shift draws on top instead).
                var hit = (ModifierKeys & Keys.Shift) == 0 || tool == ToolKind.Select ? HitAnn(e.Location) : null;
                picked = hit;
                if (hit != null)
                {
                    movingAnn = true;
                    lastMove = e.Location;
                    Invalidate();
                    return;
                }
                if (tool == ToolKind.Text)
                    BeginText(Styles.Create(ToolKind.Text, e.Location, anns), true);
                else if (tool != ToolKind.Select)
                {
                    draft = Styles.Create(tool, e.Location, anns);
                    Invalidate();
                }
                return;
            }
            if (anns.Count > 0) return; // don't throw away markup on a stray click
        }

        session.NotifyStarted(this);
        mode = Mode.Dragging;
        dragStart = Snap(e.Location);
        sel = Rectangle.Empty;
        buttons.Clear();
        toolbar = Rectangle.Empty;
        Invalidate();
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var prev = cursor;
        cursor = e.Location;
        switch (mode)
        {
            case Mode.Idle:
            {
                var before = WindowAt(prev)?.Info;
                var now = WindowAt(cursor)?.Info;
                if (before != now) { levelUp = 0; chain = new List<Rectangle>(); }
                hover = ComputeHover();
                Probe(cursor);
                break;
            }
            case Mode.Dragging:
                sel = Norm(dragStart, Snap(Clamp(e.Location)));
                Probe(cursor);
                break;
            case Mode.Annotating:
                if (movingAnn && picked != null)
                {
                    picked.Offset(e.X - lastMove.X, e.Y - lastMove.Y);
                    lastMove = e.Location;
                }
                else if (draft != null) draft.DragTo(Clamp(e.Location));
                else
                {
                    var b = buttons.FirstOrDefault(x => x.R.Contains(e.Location));
                    if (b != hot) { hot = b; Invalidate(toolbarWithTip()); }
                    bool overShape = ((ModifierKeys & Keys.Shift) == 0 || tool == ToolKind.Select) && HitAnn(e.Location) != null;
                    Cursor = b != null ? Cursors.Hand
                        : overShape ? Cursors.SizeAll
                        : sel.Contains(e.Location) && tool != ToolKind.Select ? (tool == ToolKind.Text ? Cursors.IBeam : Cursors.Cross)
                        : Cursors.Default;
                    return;
                }
                break;
        }
        Invalidate();
    }

    Rectangle toolbarWithTip()
    {
        var r = toolbar;
        r.Inflate(0, (int)(40 * scale));
        return r;
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button != MouseButtons.Left) return;
        if (mode == Mode.Dragging)
        {
            if (sel.Width < 5 && sel.Height < 5) sel = hover.IsEmpty ? ClientRectangle : hover; // click = element / window / monitor
            if (sel.Width < 2 || sel.Height < 2) { ResetToIdle(); return; }
            EnterAnnotating();
        }
        else if (mode == Mode.Annotating && movingAnn)
        {
            movingAnn = false;
        }
        else if (mode == Mode.Annotating && draft != null)
        {
            var d = draft;
            draft = null;
            if (d is CalloutAnn c)
            {
                c.FinishPlacement();
                BeginText(c, true);
            }
            else if (!d.IsTooSmall) { anns.Add(d); picked = d; }
            Invalidate();
        }
    }

    protected override void OnMouseDoubleClick(MouseEventArgs e)
    {
        base.OnMouseDoubleClick(e);
        if (mode != Mode.Annotating || textBox != null || e.Button != MouseButtons.Left) return;
        if (HitAnn(e.Location) is Annotation a and ITextAnn)
        {
            movingAnn = false;
            BeginText(a, false);
        }
    }

    // ---------- shape picking / right-click menu ----------

    Annotation picked;       // last shape clicked: outlined, Delete removes it
    bool movingAnn;
    Point lastMove;

    Annotation HitAnn(Point p)
    {
        for (int i = anns.Count - 1; i >= 0; i--)
            if (anns[i].HitTest(p, 6 * scale)) return anns[i];
        return null;
    }

    void DeletePicked()
    {
        if (picked == null) return;
        anns.Remove(picked);
        picked = null;
        Invalidate();
    }

    void ShowMenu(Point at)
    {
        var m = new ContextMenuStrip { Renderer = new FlatRenderer() };
        m.Items.Add("Copy\tCtrl+C", null, (_, _) => Finish(CaptureSession.FinishAction.Copy));
        m.Items.Add("Open in editor\tEnter", null, (_, _) => Finish(CaptureSession.FinishAction.Editor));
        if (picked != null)
        {
            m.Items.Add(new ToolStripSeparator());
            var target = picked;
            if (target is ITextAnn) m.Items.Add("Edit text", null, (_, _) => BeginText(target, false));
            m.Items.Add("Delete shape\tDel", null, (_, _) => DeletePicked());
        }
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Cancel capture\tEsc", null, (_, _) => session.Cancel());
        m.Closed += (_, _) => { try { if (!IsDisposed) BeginInvoke(m.Dispose); else m.Dispose(); } catch { } };
        m.Show(this, at);
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        cursor = new Point(-100000, -100000);
        hot = null;
        Invalidate();
    }

    void EnterAnnotating()
    {
        mode = Mode.Annotating;
        Cursor = Cursors.Default;
        LayoutToolbar();
        Invalidate();
    }

    void Finish(CaptureSession.FinishAction action)
    {
        CloseText(true);
        if (mode != Mode.Annotating || sel.Width < 1 || sel.Height < 1) return;
        var img = new Bitmap(sel.Width, sel.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(img))
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.DrawImage(shot, new Rectangle(0, 0, sel.Width, sel.Height), sel, GraphicsUnit.Pixel);
        }
        var list = anns.Select(a => { var c = a.Clone(); c.Offset(-sel.X, -sel.Y); return c; }).ToList();
        session.Finish(img, list, action);
    }

    // ---------- typing ----------

    void BeginText(Annotation a, bool isNew)
    {
        var t = (ITextAnn)a;
        textAnn = a;
        textIsNew = isNew;
        if (isNew) anns.Add(a);
        var o = t.TextOrigin;
        textBox = InlineText.Create(t, new Point((int)o.X, (int)o.Y), 1);
        textBox.TextChanged += (_, _) => { t.Text = textBox?.Text ?? t.Text; Invalidate(); };
        textBox.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Enter && !e.Shift) { e.SuppressKeyPress = true; BeginInvoke(() => CloseText(true)); }
            else if (e.KeyCode == Keys.Escape) { e.SuppressKeyPress = true; BeginInvoke(() => CloseText(false)); }
        };
        Controls.Add(textBox);
        textBox.Focus();
        Invalidate();
    }

    void CloseText(bool commit)
    {
        if (textBox == null) return;
        var tb = textBox;
        textBox = null;
        var t = (ITextAnn)textAnn;
        t.Text = commit ? tb.Text.TrimEnd() : "";
        Controls.Remove(tb);
        tb.Dispose();
        if (string.IsNullOrEmpty(t.Text)) anns.Remove(textAnn);
        textAnn = null;
        Focus();
        Invalidate();
    }

    // ---------- toolbar ----------

    void LayoutToolbar()
    {
        buttons.Clear();
        int h = (int)(36 * scale), gap = (int)(2 * scale), sep = (int)(9 * scale), pad = (int)(14 * scale);
        int x = 0;

        void Add(Btn b, int w)
        {
            b.R = new Rectangle(x, 0, w, h);
            buttons.Add(b);
            x += w + gap;
        }

        foreach (var (k, tip) in new[]
                 {
                     (ToolKind.Callout, "Callout – filled box with arrow (L)"),
                     (ToolKind.CalloutOutline, "Callout – outline box with arrow (O)"), (ToolKind.Arrow, "Arrow (A)"),
                     (ToolKind.Rect, "Box (R)"), (ToolKind.Highlight, "Highlight (H)"), (ToolKind.Text, "Text (T)"),
                     (ToolKind.Pen, "Pen (P)"), (ToolKind.Step, "Step number (N)"), (ToolKind.Blur, "Blur (B)"),
                 })
            Add(new Btn { Glyph = Glyphs.For(k), Tip = tip, Click = () => SetTool(tool == k ? ToolKind.Select : k), Active = () => tool == k }, h);

        x += sep;
        foreach (var c in Styles.Palette.Take(6))
            Add(new Btn
            {
                Swatch = c, Tip = "Colour for the selected tool",
                Click = () => { if (tool != ToolKind.Select) Styles.SetColor(tool, c); },
                Active = () => tool != ToolKind.Select && Styles.ColorFor(tool).ToArgb() == c.ToArgb(),
            }, (int)(24 * scale));
        x += sep;
        Add(new Btn { Glyph = Glyphs.Undo, Tip = "Undo (Ctrl+Z)", Click = () => { if (anns.Count > 0) anns.RemoveAt(anns.Count - 1); } }, h);
        Add(new Btn { Glyph = Glyphs.Copy, Tip = "Copy and close (Ctrl+C)", Click = () => Finish(CaptureSession.FinishAction.Copy) }, h);
        x += sep;
        int ew = TextRenderer.MeasureText("Open in editor", uiFont).Width + pad * 2;
        Add(new Btn { Label = "Open in editor", Tip = "Enter", Primary = true, Click = () => Finish(CaptureSession.FinishAction.Editor) }, ew);
        Add(new Btn { Glyph = Glyphs.Close, Tip = "Cancel (Esc)", Click = () => session.Cancel() }, h);

        int total = x - gap, m = (int)(10 * scale), p = (int)(4 * scale);
        int tx = Math.Clamp(sel.Left, m + p, Math.Max(m + p, Width - total - m - p));
        int ty = sel.Bottom + m + p;
        if (ty + h + m + p > Height)
        {
            ty = sel.Top - h - m - p;
            if (ty < m + p) ty = sel.Bottom - h - m - p;
        }
        foreach (var b in buttons) b.R.Offset(tx, ty);
        toolbar = new Rectangle(tx, ty, total, h);
        toolbar.Inflate(p, p);
    }

    // ---------- self-test previews ----------

    internal void PreviewAnnotating(Rectangle selection, List<Annotation> list, ToolKind t)
    {
        sel = selection;
        anns.Clear();
        anns.AddRange(list);
        tool = t;
        mode = Mode.Annotating;
        LayoutToolbar();
        hot = buttons.FirstOrDefault(b => b.Active?.Invoke() == true && b.Glyph != null);
    }

    internal void PreviewIdle(Rectangle element, Point at)
    {
        mode = Mode.Idle;
        hot = null;
        hover = element;
        cursor = at;
    }

    // ---------- painting ----------

    protected override void OnPaintBackground(PaintEventArgs e) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        var clip = e.ClipRectangle;
        g.DrawImage(dim, clip, clip, GraphicsUnit.Pixel);

        var focus = mode == Mode.Idle ? hover : sel;
        bool onThisMonitor = ClientRectangle.Contains(cursor);

        if (mode != Mode.Annotating && onThisMonitor) DrawGuides(g);

        if (!focus.IsEmpty && (mode != Mode.Idle || onThisMonitor))
        {
            g.DrawImage(shot, focus, focus, GraphicsUnit.Pixel);
            using var pen = new Pen(Theme.BarAccentLine, Math.Max(1, (int)(1.5f * scale))) { Alignment = PenAlignment.Inset };
            g.DrawRectangle(pen, focus);
            if (mode != Mode.Idle) DrawCorners(g, focus);
        }

        if (mode == Mode.Annotating)
        {
            var st = g.Save();
            Render.Setup(g);
            foreach (var a in anns) a.Draw(g, shot);
            draft?.Draw(g, shot);
            g.Restore(st);
            if (picked != null && anns.Contains(picked) && textBox == null)
            {
                var b = picked.Bounds;
                using var dash = new Pen(Theme.BarAccentLine, 1) { DashStyle = DashStyle.Dash };
                g.DrawRectangle(dash, b.X, b.Y, b.Width, b.Height);
            }
            DrawToolbar(g);
        }
        else if (onThisMonitor)
        {
            if (!focus.IsEmpty) DrawSizeLabel(g, focus);
            DrawLoupe(g);
            if (mode == Mode.Idle) DrawHint(g);
        }
    }

    void DrawGuides(Graphics g)
    {
        using var pen = new Pen(Color.FromArgb(110, Theme.BarAccentLine), 1) { DashStyle = DashStyle.Dash };
        g.DrawLine(pen, 0, cursor.Y, Width, cursor.Y);
        g.DrawLine(pen, cursor.X, 0, cursor.X, Height);
    }

    void DrawCorners(Graphics g, Rectangle r)
    {
        int s = (int)(5 * scale);
        using var fill = new SolidBrush(Color.White);
        using var border = new Pen(Theme.BarAccent, 1);
        foreach (var p in new[] { new Point(r.Left, r.Top), new Point(r.Right, r.Top), new Point(r.Left, r.Bottom), new Point(r.Right, r.Bottom) })
        {
            var hr = new Rectangle(p.X - s / 2 - 1, p.Y - s / 2 - 1, s, s);
            g.FillRectangle(fill, hr);
            g.DrawRectangle(border, hr);
        }
    }

    void DrawPill(Graphics g, Rectangle r, string text, Font f)
    {
        using var bg = new SolidBrush(Theme.BarBg);
        using var border = new Pen(Theme.BarBorder);
        g.FillRectangle(bg, r);
        g.DrawRectangle(border, r.X, r.Y, r.Width - 1, r.Height - 1);
        TextRenderer.DrawText(g, text, f, r, Theme.BarText,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    void DrawSizeLabel(Graphics g, Rectangle r)
    {
        var text = $"{r.Width} × {r.Height}";
        var sz = TextRenderer.MeasureText(text, smallFont);
        int padX = (int)(8 * scale), padY = (int)(4 * scale), gap = (int)(6 * scale);
        var box = new Rectangle(r.X, r.Y - sz.Height - padY * 2 - gap, sz.Width + padX * 2, sz.Height + padY * 2);
        if (box.Y < 0) box.Y = r.Y + gap;
        box.X = Math.Clamp(box.X, 0, Math.Max(0, Width - box.Width));
        DrawPill(g, box, text, smallFont);
    }

    void DrawHint(Graphics g)
    {
        const string text = "Drag to select     Click to capture the highlighted area     Scroll to grow / shrink it     F  full screen     Esc  cancel";
        var sz = TextRenderer.MeasureText(text, smallFont);
        int padX = (int)(14 * scale), padY = (int)(7 * scale);
        var box = new Rectangle((Width - sz.Width) / 2 - padX, (int)(20 * scale), sz.Width + padX * 2, sz.Height + padY * 2);
        DrawPill(g, box, text, smallFont);
    }

    void DrawLoupe(Graphics g)
    {
        const int n = 11;
        int z = Math.Max(4, (int)Math.Round(6 * scale));
        int size = n * z;
        int infoH = (int)(20 * scale);
        int off = (int)(20 * scale);
        int ox = cursor.X + off, oy = cursor.Y + off;
        if (ox + size > Width) ox = cursor.X - off - size;
        if (oy + size + infoH > Height) oy = cursor.Y - off - size - infoH;

        var dst = new Rectangle(ox, oy, size, size);
        g.FillRectangle(Brushes.Black, dst);
        var src = new Rectangle(cursor.X - n / 2, cursor.Y - n / 2, n, n);
        var vis = Rectangle.Intersect(src, new Rectangle(0, 0, shot.Width, shot.Height));
        if (!vis.IsEmpty)
        {
            var d = new Rectangle(dst.X + (vis.X - src.X) * z, dst.Y + (vis.Y - src.Y) * z, vis.Width * z, vis.Height * z);
            var st = g.Save();
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(shot, d, vis, GraphicsUnit.Pixel);
            g.Restore(st);
        }

        int cx = dst.X + (n / 2) * z, cy = dst.Y + (n / 2) * z;
        using (var c = new Pen(Color.White, 1)) g.DrawRectangle(c, cx - 1, cy - 1, z + 1, z + 1);
        using (var border = new Pen(Theme.BarBorder, 1)) g.DrawRectangle(border, dst.X, dst.Y, dst.Width - 1, dst.Height - 1);

        string info = $"{cursor.X}, {cursor.Y}";
        if (cursor.X >= 0 && cursor.Y >= 0 && cursor.X < shot.Width && cursor.Y < shot.Height)
        {
            var px = shot.GetPixel(cursor.X, cursor.Y);
            info += $"  #{px.R:X2}{px.G:X2}{px.B:X2}";
        }
        var ib = new Rectangle(dst.X, dst.Bottom - 1, Math.Max(size, TextRenderer.MeasureText(info, smallFont).Width + (int)(10 * scale)), infoH);
        DrawPill(g, ib, info, smallFont);
    }

    void DrawToolbar(Graphics g)
    {
        using var bg = new SolidBrush(Theme.BarBg);
        using var border = new Pen(Theme.BarBorder);
        using var hoverBrush = new SolidBrush(Theme.BarHover);
        using var accent = new SolidBrush(Theme.BarAccent);
        using var accentLine = new Pen(Theme.BarAccentLine, 1);
        g.FillRectangle(bg, toolbar);
        g.DrawRectangle(border, toolbar.X, toolbar.Y, toolbar.Width - 1, toolbar.Height - 1);

        float glyphPx = (float)Math.Round(16 * scale);
        foreach (var b in buttons)
        {
            bool active = b.Active?.Invoke() ?? false;
            bool isHot = b == hot;
            if (b.Swatch is Color c)
            {
                var r = b.R;
                int s = (int)(14 * scale);
                var sw = new Rectangle(r.X + (r.Width - s) / 2, r.Y + (r.Height - s) / 2, s, s);
                using var sb = new SolidBrush(c);
                g.FillRectangle(sb, sw);
                using var swBorder = new Pen(Color.FromArgb(120, 255, 255, 255));
                g.DrawRectangle(swBorder, sw.X, sw.Y, sw.Width - 1, sw.Height - 1);
                if (active || isHot)
                {
                    var o = sw;
                    o.Inflate((int)(3 * scale), (int)(3 * scale));
                    using var ring = new Pen(active ? Theme.BarAccentLine : Theme.BarText, Math.Max(1, scale));
                    g.DrawRectangle(ring, o.X, o.Y, o.Width - 1, o.Height - 1);
                }
                continue;
            }

            if (b.Primary)
            {
                g.FillRectangle(accent, b.R);
                if (isHot) g.DrawRectangle(accentLine, b.R.X, b.R.Y, b.R.Width - 1, b.R.Height - 1);
                TextRenderer.DrawText(g, b.Label, uiFont, b.R, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                continue;
            }

            if (active)
            {
                g.FillRectangle(accent, b.R);
                g.DrawRectangle(accentLine, b.R.X, b.R.Y, b.R.Width - 1, b.R.Height - 1);
            }
            else if (isHot) g.FillRectangle(hoverBrush, b.R);
            Glyphs.Draw(g, b.Glyph, b.R, Theme.BarText, glyphPx);
        }

        if (hot?.Tip != null)
        {
            var sz = TextRenderer.MeasureText(hot.Tip, smallFont);
            int padX = (int)(8 * scale), padY = (int)(4 * scale), gap = (int)(6 * scale);
            var tip = new Rectangle(hot.R.X, 0, sz.Width + padX * 2, sz.Height + padY * 2);
            bool above = toolbar.Top - tip.Height - gap >= 0 && toolbar.Top > sel.Top;
            tip.Y = above || toolbar.Bottom + tip.Height + gap > Height ? toolbar.Top - tip.Height - gap : toolbar.Bottom + gap;
            tip.X = Math.Clamp(tip.X, 0, Math.Max(0, Width - tip.Width));
            DrawPill(g, tip, hot.Tip, smallFont);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            shot.Dispose();
            dim.Dispose();
            uiFont?.Dispose();
            smallFont?.Dispose();
        }
        base.Dispose(disposing);
    }
}

