using System.Drawing.Imaging;

namespace SnapDock;

/// <summary>Companion editor: library of every snap on the left, markup canvas on the right.</summary>
sealed class EditorForm : Form
{
    sealed record Snapshot(Bitmap Base, List<Annotation> Anns);

    readonly ToolStrip bar;
    readonly SplitContainer split;
    readonly ListView lib;
    readonly ImageList thumbs = new() { ColorDepth = ColorDepth.Depth32Bit };
    readonly Panel host;
    readonly Canvas canvas;
    readonly ToolStripStatusLabel stInfo, stHint;
    readonly Dictionary<ToolKind, ToolStripButton> toolButtons = new();
    readonly ToolStripDropDownButton colorButton, widthButton;
    readonly ToolStripButton undoButton, redoButton;
    readonly System.Windows.Forms.Timer autosave = new() { Interval = 1200 };
    readonly List<Snapshot> undo = new(), redo = new();

    public SnapDoc Doc { get; private set; }
    public ToolKind Tool { get; private set; } = ToolKind.Arrow;
    bool dirty, baseDirty, fitMode = true;

    public EditorForm()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96F, 96F);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "SnapDock";
        Icon = AppIcon.New();
        Font = new Font(Theme.UiFamily, 9.75F);
        Size = new Size(1280, 820);
        MinimumSize = new Size(640, 400);
        StartPosition = FormStartPosition.Manual;
        KeyPreview = true;
        AllowDrop = true;

        // ---- toolbar ----
        Theme.Refresh();
        BackColor = Theme.Window;
        ForeColor = Theme.Text;
        var renderer = new FlatRenderer();
        bar = new ToolStrip
        {
            GripStyle = ToolStripGripStyle.Hidden,
            Padding = new Padding(8, 6, 8, 6),
            Renderer = renderer,
            BackColor = Theme.Panel,
            ImageScalingSize = new Size(18, 18),
        };
        var newBtn = new ToolStripButton("New capture") { ToolTipText = "New capture (Ctrl+N)", Tag = "primary", DisplayStyle = ToolStripItemDisplayStyle.ImageAndText };
        newBtn.Click += (_, _) => TrayApp.Instance?.StartCapture(0, true);
        AddIcon(newBtn, Glyphs.Camera, true);
        bar.Items.Add(newBtn);
        bar.Items.Add(new ToolStripSeparator());

        foreach (var (k, label, key) in new[]
                 {
                     (ToolKind.Select, "Select", "V"), (ToolKind.Callout, "Callout – filled box with arrow", "L"),
                     (ToolKind.CalloutOutline, "Callout – outline box with arrow", "O"),
                     (ToolKind.Arrow, "Arrow", "A"), (ToolKind.Rect, "Box", "R"), (ToolKind.Ellipse, "Ellipse", "E"),
                     (ToolKind.Highlight, "Highlight", "H"), (ToolKind.Text, "Text", "T"), (ToolKind.Pen, "Pen", "P"),
                     (ToolKind.Step, "Step number", "N"), (ToolKind.Blur, "Blur", "B"), (ToolKind.Crop, "Crop", "C"),
                 })
        {
            var b = new ToolStripButton(label) { ToolTipText = $"{label} ({key})", DisplayStyle = ToolStripItemDisplayStyle.Image };
            b.Click += (_, _) => SetTool(k);
            AddIcon(b, Glyphs.For(k));
            toolButtons[k] = b;
            bar.Items.Add(b);
        }
        bar.Items.Add(new ToolStripSeparator());

        colorButton = new ToolStripDropDownButton("Colour") { ToolTipText = "Colour", DisplayStyle = ToolStripItemDisplayStyle.Image };
        foreach (var c in Styles.Palette)
        {
            var item = new ToolStripMenuItem(ColorName(c), Swatch(c));
            item.Click += (_, _) => ApplyColor(c);
            colorButton.DropDownItems.Add(item);
        }
        colorButton.DropDownItems.Add(new ToolStripSeparator());
        var more = new ToolStripMenuItem("More colours…");
        more.Click += (_, _) =>
        {
            using var dlg = new ColorDialog { FullOpen = true, Color = CurrentColor() };
            if (dlg.ShowDialog(this) == DialogResult.OK) ApplyColor(dlg.Color);
        };
        colorButton.DropDownItems.Add(more);
        colorButton.DropDown.Renderer = renderer;
        bar.Items.Add(colorButton);

        widthButton = new ToolStripDropDownButton("Medium") { ToolTipText = "Line width / text size" };
        foreach (var (name, w) in Styles.Widths)
        {
            var item = new ToolStripMenuItem(name);
            item.Click += (_, _) => ApplyWidth(w);
            widthButton.DropDownItems.Add(item);
        }
        widthButton.DropDown.Renderer = renderer;
        bar.Items.Add(widthButton);
        bar.Items.Add(new ToolStripSeparator());

        undoButton = new ToolStripButton("Undo") { ToolTipText = "Undo (Ctrl+Z)", DisplayStyle = ToolStripItemDisplayStyle.Image };
        undoButton.Click += (_, _) => Undo();
        AddIcon(undoButton, Glyphs.Undo);
        redoButton = new ToolStripButton("Redo") { ToolTipText = "Redo (Ctrl+Y)", DisplayStyle = ToolStripItemDisplayStyle.Image };
        redoButton.Click += (_, _) => Redo();
        AddIcon(redoButton, Glyphs.Redo);
        bar.Items.Add(undoButton);
        bar.Items.Add(redoButton);
        bar.Items.Add(new ToolStripSeparator());

        var copyBtn = new ToolStripButton("Copy") { ToolTipText = "Copy image (Ctrl+C)", DisplayStyle = ToolStripItemDisplayStyle.ImageAndText };
        copyBtn.Click += (_, _) => CopyCurrent();
        AddIcon(copyBtn, Glyphs.Copy);
        var saveAsBtn = new ToolStripButton("Save as") { ToolTipText = "Export a copy (Ctrl+Shift+S)", DisplayStyle = ToolStripItemDisplayStyle.ImageAndText };
        saveAsBtn.Click += (_, _) => SaveAs();
        AddIcon(saveAsBtn, Glyphs.Save);
        var folderBtn = new ToolStripButton("Show in folder") { ToolTipText = "Show this capture in File Explorer", DisplayStyle = ToolStripItemDisplayStyle.Image };
        folderBtn.Click += (_, _) => ShowInFolder(Doc?.Path);
        AddIcon(folderBtn, Glyphs.Folder);
        bar.Items.AddRange(new ToolStripItem[] { copyBtn, saveAsBtn, folderBtn });

        var fitBtn = new ToolStripButton("Fit") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Fit to window (Ctrl+0)", DisplayStyle = ToolStripItemDisplayStyle.Image };
        fitBtn.Click += (_, _) => FitZoom();
        AddIcon(fitBtn, Glyphs.Fit);
        var oneBtn = new ToolStripButton("100%") { Alignment = ToolStripItemAlignment.Right, ToolTipText = "Actual pixels (Ctrl+1)" };
        oneBtn.Click += (_, _) => { fitMode = false; SetZoom(1); };
        bar.Items.Add(oneBtn);
        bar.Items.Add(fitBtn);

        // ---- library + canvas ----
        split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, FixedPanel = FixedPanel.Panel2,
            SplitterWidth = 1, BackColor = Theme.Border,
        };
        split.Panel1.BackColor = Theme.CanvasBg;
        split.Panel2.BackColor = Theme.Window;

        lib = new ListView
        {
            Dock = DockStyle.Fill,
            View = View.LargeIcon,
            LargeImageList = thumbs,
            MultiSelect = true,
            HideSelection = false,
            BorderStyle = BorderStyle.None,
            ShowItemToolTips = true,
            AllowDrop = true,
            OwnerDraw = true,
            Alignment = ListViewAlignment.Left, // one row that scrolls sideways
            BackColor = Theme.Window,
            ForeColor = Theme.Text,
        };
        lib.DrawItem += DrawLibraryItem;
        lib.SelectedIndexChanged += (_, _) => OnLibrarySelection();
        lib.ItemDrag += (_, _) => DragOut();
        lib.ContextMenuStrip = BuildLibraryMenu();
        lib.ContextMenuStrip.Renderer = renderer;
        lib.DragEnter += OnDragEnter;
        lib.DragDrop += OnDragDrop;
        // Library header: title on the left, "Open folder" on the right.
        libHeader = new ToolStrip
        {
            Dock = DockStyle.Top,
            AutoSize = false,
            Height = 30,
            GripStyle = ToolStripGripStyle.Hidden,
            Renderer = renderer,
            BackColor = Theme.Panel,
            CanOverflow = false,
            ShowItemToolTips = true,
        };
        libTitle = new ToolStripLabel("Library") { Tag = "muted" };
        var openLibBtn = new ToolStripButton("Open folder")
        {
            Alignment = ToolStripItemAlignment.Right,
            DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
            ToolTipText = "Open the library folder in File Explorer (Ctrl+E)",
        };
        openLibBtn.Click += (_, _) => TrayApp.OpenFolder();
        AddIcon(openLibBtn, Glyphs.Folder);
        libHeader.Items.AddRange(new ToolStripItem[] { libTitle, openLibBtn });
        lib.MouseWheel += (_, e) => Native.SendMessage(lib.Handle, 0x1000 + 20 /*LVM_SCROLL*/, (IntPtr)(-e.Delta), IntPtr.Zero);
        split.Panel2.Controls.Add(lib);
        split.Panel2.Controls.Add(libHeader);

        host = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = Theme.CanvasBg, AllowDrop = true };
        host.AutoScrollMargin = Size.Empty;
        canvas = new Canvas(this) { Visible = false };
        host.Controls.Add(canvas);
        host.Resize += (_, _) => { if (fitMode) FitZoom(); else LayoutCanvas(); };
        host.Paint += PaintHost;
        host.Scroll += (_, _) => host.Invalidate();
        host.DragEnter += OnDragEnter;
        host.DragDrop += OnDragDrop;
        canvas.MouseWheel += OnCanvasWheel;
        canvas.Move += (_, _) => host.Invalidate();
        split.Panel1.Controls.Add(host);

        // ---- status ----
        status = new StatusStrip { SizingGrip = false, Renderer = renderer, BackColor = Theme.Panel, Padding = new Padding(10, 3, 10, 3) };
        stInfo = new ToolStripStatusLabel { Spring = true, TextAlign = ContentAlignment.MiddleLeft, Tag = "muted" };
        stHint = new ToolStripStatusLabel { TextAlign = ContentAlignment.MiddleRight, Tag = "muted" };
        status.Items.AddRange(new ToolStripItem[] { stInfo, stHint });

        Controls.Add(split);
        Controls.Add(bar);
        Controls.Add(status);
        DragEnter += OnDragEnter;
        DragDrop += OnDragDrop;

        autosave.Tick += (_, _) => SaveNow();
        ResumeLayout(false);
        PerformLayout();

        SetTool(Tool);
    }

    // ---------- window placement (the undock-proof bit) ----------

    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var s = Settings.Current;
        if (s.EditorBounds is { Length: 4 })
            Bounds = new Rectangle(s.EditorBounds[0], s.EditorBounds[1], s.EditorBounds[2], s.EditorBounds[3]);
        else
            CenterOn(Monitors.AtCursor().WorkArea);
        EnsureOnScreen();
        if (s.EditorMaximized) WindowState = FormWindowState.Maximized;

        SizeStrip();
        Theme.ApplyScrollbars(lib);
        Theme.ApplyScrollbars(host);
        RefreshIcons();
        LoadLibrary();
        if (lib.Items.Count > 0) lib.Items[0].Selected = true;
        UpdateStatus();
    }

    void CenterOn(Rectangle area)
    {
        int w = Math.Min(Width, area.Width), h = Math.Min(Height, area.Height);
        if (w < area.Width * 0.5) w = (int)(area.Width * 0.8);
        if (h < area.Height * 0.5) h = (int)(area.Height * 0.8);
        Bounds = new Rectangle(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    /// <summary>If the editor's monitor went away (undock), bring it back onto one that exists.</summary>
    public void EnsureOnScreen()
    {
        var areas = Monitors.All().Select(m => m.WorkArea).ToList();
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        bool visible = areas.Any(a =>
        {
            var i = Rectangle.Intersect(a, new Rectangle(b.X, b.Y, b.Width, Math.Min(b.Height, 40))); // title bar must be reachable
            return i.Width >= 120 && i.Height >= 20;
        });
        if (visible) return;

        bool wasMax = WindowState == FormWindowState.Maximized;
        if (WindowState != FormWindowState.Normal) WindowState = FormWindowState.Normal;
        CenterOn(Monitors.AtCursor().WorkArea);
        if (wasMax) WindowState = FormWindowState.Maximized;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        canvas.CommitText();
        SaveNow();
        var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
        Settings.Current.EditorBounds = new[] { b.X, b.Y, b.Width, b.Height };
        Settings.Current.EditorMaximized = WindowState == FormWindowState.Maximized;
        Settings.Save();
        base.OnFormClosing(e);
    }

    // ---------- library ----------

    Size ThumbSize => new(Math.Min(256, (int)(132 * DeviceDpi / 96f)), Math.Min(256, (int)(84 * DeviceDpi / 96f)));

    /// <summary>Library strip height: header + one row of thumbnails + labels + scrollbar.</summary>
    void SizeStrip()
    {
        float s = DeviceDpi / 96f;
        int h = libHeader.Height + ThumbSize.Height + (int)(40 * s) + SystemInformation.GetHorizontalScrollBarHeightForDpi(DeviceDpi) + (int)(4 * s);
        split.Panel2MinSize = Math.Min(h, 400);
        int d = split.ClientSize.Height - h - split.SplitterWidth;
        if (d > 80) split.SplitterDistance = d;
    }

    void LoadLibrary()
    {
        lib.BeginUpdate();
        lib.Items.Clear();
        thumbs.Images.Clear();
        thumbs.ImageSize = ThumbSize;
        var paths = new List<string>();
        foreach (var fi in Library.List())
        {
            lib.Items.Add(MakeItem(fi.FullName));
            paths.Add(fi.FullName);
        }
        lib.EndUpdate();
        SetIconSpacing();
        UpdateHeader();
        QueueThumbs(paths);
    }

    static ListViewItem MakeItem(string path)
    {
        DateTime t;
        try { t = File.GetCreationTime(path); } catch { t = DateTime.Now; }
        return new ListViewItem(t.ToString("d MMM  HH:mm:ss")) { Name = path, Tag = path, ImageKey = path, ToolTipText = Path.GetFileName(path) };
    }

    void QueueThumbs(IEnumerable<string> paths)
    {
        var size = thumbs.ImageSize;
        var list = paths.ToList();
        Task.Run(() =>
        {
            foreach (var p in list)
            {
                Bitmap t;
                try { t = Thumbs.Get(p, size); }
                catch (Exception ex) { Log.Error(ex); continue; }
                try
                {
                    if (IsDisposed) { t.Dispose(); return; }
                    BeginInvoke(() => SetThumb(p, t));
                }
                catch { t.Dispose(); return; }
            }
        });
    }

    void SetThumb(string path, Bitmap t)
    {
        using (t)
        {
            if (IsDisposed || t.Size != thumbs.ImageSize) return;
            int idx = thumbs.Images.IndexOfKey(path);
            if (idx >= 0) thumbs.Images[idx] = new Bitmap(t);
            else thumbs.Images.Add(path, new Bitmap(t));
            var item = lib.Items[path];
            if (item != null)
            {
                item.ImageKey = path;
                lib.RedrawItems(item.Index, item.Index, false);
            }
        }
    }

    public void AddToLibrary(string path)
    {
        if (lib.Items[path] != null) return;
        lib.Items.Insert(0, MakeItem(path));
        UpdateHeader();
        QueueThumbs(new[] { path });
    }

    public void OpenPath(string path)
    {
        AddToLibrary(path);
        var item = lib.Items[path];
        lib.SelectedItems.Clear();
        item.Selected = true;
        item.Focused = true;
        item.EnsureVisible();
        if (Doc?.Path != path) LoadDoc(path);
    }

    void OnLibrarySelection()
    {
        if (lib.SelectedItems.Count != 1) return;
        var p = (string)lib.SelectedItems[0].Tag;
        if (Doc?.Path != p) LoadDoc(p);
    }

    void LoadDoc(string path)
    {
        canvas.CommitText();
        SaveNow();
        try
        {
            Doc = Library.Load(path);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            Doc = null;
            stInfo.Text = "Couldn't open " + Path.GetFileName(path) + ": " + ex.Message;
        }
        undo.Clear();
        redo.Clear();
        dirty = baseDirty = false;
        canvas.ResetState();
        canvas.Visible = Doc != null;
        host.Invalidate();
        FitZoom();
        UpdateUndoButtons();
        UpdateStyleButtons();
        UpdateStatus();
    }

    ContextMenuStrip BuildLibraryMenu()
    {
        var m = new ContextMenuStrip();
        m.Items.Add("Copy image", null, (_, _) =>
        {
            if (lib.SelectedItems.Count == 0) return;
            SaveNow();
            using var b = Library.LoadBitmap((string)lib.SelectedItems[0].Tag);
            Clip.SetImage(b);
        });
        m.Items.Add("Show in folder", null, (_, _) => { if (lib.SelectedItems.Count > 0) ShowInFolder((string)lib.SelectedItems[0].Tag); });
        m.Items.Add(new ToolStripSeparator());
        m.Items.Add("Delete (to Recycle Bin)", null, (_, _) => DeleteSelectedFiles());
        return m;
    }

    void DeleteSelectedFiles()
    {
        var items = lib.SelectedItems.Cast<ListViewItem>().ToList();
        if (items.Count == 0) return;
        int idx = items.Min(i => i.Index);
        foreach (var it in items)
        {
            var p = (string)it.Tag;
            if (Doc?.Path == p)
            {
                autosave.Stop();
                Doc = null;
                dirty = false;
                canvas.ResetState();
                canvas.Visible = false;
            }
            try { Library.Delete(p); }
            catch (Exception ex) { Log.Error(ex); MessageBox.Show(this, ex.Message, "Couldn't delete", MessageBoxButtons.OK, MessageBoxIcon.Warning); continue; }
            lib.Items.Remove(it);
        }
        if (lib.Items.Count > 0)
        {
            var next = lib.Items[Math.Min(idx, lib.Items.Count - 1)];
            next.Selected = true;
            next.Focused = true;
        }
        host.Invalidate();
        UpdateHeader();
        UpdateStatus();
    }

    void DragOut()
    {
        SaveNow();
        var paths = lib.SelectedItems.Cast<ListViewItem>().Select(i => (string)i.Tag).ToArray();
        if (paths.Length == 0) return;
        var data = new DataObject(DataFormats.FileDrop, paths);
        lib.DoDragDrop(data, DragDropEffects.Copy);
    }

    void OnDragEnter(object sender, DragEventArgs e)
    {
        e.Effect = e.Data?.GetDataPresent(DataFormats.FileDrop) == true ? DragDropEffects.Copy : DragDropEffects.None;
    }

    void OnDragDrop(object sender, DragEventArgs e)
    {
        if (e.Data?.GetData(DataFormats.FileDrop) is not string[] files) return;
        string lastAdded = null;
        foreach (var f in files)
        {
            var ext = Path.GetExtension(f).ToLowerInvariant();
            if (ext is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif")) continue;
            if (string.Equals(Path.GetDirectoryName(f), Library.Root, StringComparison.OrdinalIgnoreCase)) continue; // our own item
            try
            {
                lastAdded = Library.Import(f);
                AddToLibrary(lastAdded);
            }
            catch (Exception ex) { Log.Error(ex); }
        }
        if (lastAdded != null) OpenPath(lastAdded);
    }

    internal static void ShowInFolder(string path)
    {
        if (path == null) { TrayApp.OpenFolder(); return; }
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
    }

    // ---------- zoom / layout ----------

    void FitZoom()
    {
        fitMode = true;
        if (Doc == null) return;
        var cs = host.ClientSize;
        if (cs.Width < 50 || cs.Height < 50) return;
        var ext = Render.Extent(Doc.Base, Doc.Annotations);
        float m = 56 * DeviceDpi / 96f; // leave room around the image to draw past its edge
        float z = Math.Min(1f, Math.Min((cs.Width - m) / ext.Width, (cs.Height - m) / ext.Height));
        SetZoom(Math.Max(0.05f, z));
    }

    void SetZoom(float z)
    {
        if (Doc == null) return;
        canvas.SetZoom(Math.Clamp(z, 0.05f, 8f));
        LayoutCanvas();
        UpdateStatus();
    }

    void LayoutCanvas()
    {
        if (Doc == null) return;
        canvas.Relayout(host.ClientSize);
        canvas.Location = host.AutoScrollPosition;
        lastExtent = Render.Extent(Doc.Base, Doc.Annotations);
    }

    void OnCanvasWheel(object sender, MouseEventArgs e)
    {
        if ((ModifierKeys & Keys.Control) == 0 && canvas.TryWheelResize(e.Location, e.Delta)) return;
        if ((ModifierKeys & Keys.Control) != 0)
        {
            fitMode = false;
            SetZoom(canvas.Zoom * (e.Delta > 0 ? 1.15f : 1 / 1.15f));
            return;
        }
        var pos = new Point(-host.AutoScrollPosition.X, -host.AutoScrollPosition.Y);
        if ((ModifierKeys & Keys.Shift) != 0) pos.X -= e.Delta;
        else pos.Y -= e.Delta;
        host.AutoScrollPosition = pos;
    }

    // ---------- look ----------

    readonly List<(ToolStripItem Item, string Glyph, bool Primary)> icons = new();
    ToolStrip libHeader;
    ToolStripLabel libTitle;

    void AddIcon(ToolStripItem item, string glyph, bool primary = false) => icons.Add((item, glyph, primary));

    StatusStrip status;
    int laidOutDpi;

    /// <summary>
    /// Sets every DPI-dependent size from scratch for the current monitor. WinForms rescales these
    /// relative to their previous values on each DPI change, which rounds up a pixel at a time, so after
    /// a few dock/undock cycles the toolbar kept growing. Absolute values can't drift.
    /// </summary>
    void ApplyDpiLayout()
    {
        float s = DeviceDpi / 96f;
        int S(float v) => (int)Math.Round(v * s);
        laidOutDpi = DeviceDpi;
        SuspendLayout();
        bar.Padding = new Padding(S(8), S(6), S(8), S(6));
        bar.Font = Font;
        status.Padding = new Padding(S(10), S(3), S(10), S(3));
        status.Font = Font;
        libHeader.Height = S(34);
        libHeader.Padding = new Padding(S(6), S(2), S(8), S(2));
        libHeader.Font = Font;
        var oldFont = libTitle.Font;
        libTitle.Font = new Font(Theme.UiFamilySemibold, 9F * s);
        if (oldFont != Font && oldFont != libHeader.Font) oldFont.Dispose();
        int px = S(16), p = S(6);
        bar.ImageScalingSize = new Size(px, px);
        foreach (var (item, _, _) in icons) item.Padding = new Padding(p);
        ResumeLayout(true);
        if (thumbs.ImageSize != ThumbSize)
        {
            thumbs.ImageSize = ThumbSize; // clears the list; re-render the thumbnails at the new size
            SetIconSpacing();
            QueueThumbs(lib.Items.Cast<ListViewItem>().Select(i => (string)i.Tag).ToList());
        }
        SizeStrip();
    }

    /// <summary>
    /// A hidden window (the editor hides while you capture, and starts hidden) isn't told when the
    /// monitor under it changes scaling, so it can come back laid out for the wrong DPI. If Windows'
    /// DPI for the window differs from what WinForms thinks, replay the DPI change so everything rescales.
    /// </summary>
    internal void SyncDpi()
    {
        if (!IsHandleCreated || IsDisposed) return;
        int actual = (int)Native.GetDpiForWindow(Handle);
        if (actual <= 0) return;
        if (actual != DeviceDpi)
        {
            var b = WindowState == FormWindowState.Normal ? Bounds : RestoreBounds;
            var rc = new Native.RECT { Left = b.X, Top = b.Y, Right = b.X + b.Width * actual / DeviceDpi, Bottom = b.Y + b.Height * actual / DeviceDpi };
            var h = System.Runtime.InteropServices.GCHandle.Alloc(rc, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { Native.SendMessage(Handle, 0x02E0 /*WM_DPICHANGED*/, (IntPtr)((actual << 16) | actual), h.AddrOfPinnedObject()); }
            finally { h.Free(); }
            EnsureOnScreen();
        }
        else if (laidOutDpi != DeviceDpi) ApplyDpiLayout();
    }

    void RefreshIcons()
    {
        int s = (int)Math.Round(16 * DeviceDpi / 96f);
        foreach (var (item, glyph, primary) in icons)
        {
            var old = item.Image;
            item.Image = Glyphs.Placeholder(s);
            FlatRenderer.GlyphOf.AddOrUpdate(item, glyph);
            item.ImageScaling = ToolStripItemImageScaling.None;
            old?.Dispose();
        }
        ApplyDpiLayout();
        UpdateStyleButtons();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyTitleBar(this);
        AppIcon.Apply(this);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        SyncDpi();
        AppIcon.Apply(this);
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        RefreshIcons();
        AppIcon.Apply(this);
        // The tool strips finish their own rescale after this returns; set the absolute sizes again once they have.
        BeginInvoke(ApplyDpiLayout);
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        base.OnVisibleChanged(e);
        if (Visible && IsHandleCreated) BeginInvoke(SyncDpi);
    }

    void SetIconSpacing()
    {
        var t = thumbs.ImageSize;
        int cx = t.Width + (int)(18 * DeviceDpi / 96f), cy = t.Height + (int)(40 * DeviceDpi / 96f);
        Native.SendMessage(lib.Handle, 0x1000 + 53 /*LVM_SETICONSPACING*/, IntPtr.Zero, (IntPtr)((cy << 16) | (cx & 0xFFFF)));
    }

    void DrawLibraryItem(object sender, DrawListViewItemEventArgs e)
    {
        var g = e.Graphics;
        var r = e.Bounds;
        bool sel = e.Item.Selected;
        using (var bg = new SolidBrush(sel ? Theme.Selected : Theme.Window)) g.FillRectangle(bg, r);
        if (sel)
        {
            using var pen = new Pen(Theme.Accent);
            g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
        }

        var ts = thumbs.ImageSize;
        int pad = (int)(6 * DeviceDpi / 96f);
        var ir = new Rectangle(r.X + (r.Width - ts.Width) / 2, r.Y + pad, ts.Width, ts.Height);
        int idx = thumbs.Images.IndexOfKey(e.Item.ImageKey);
        if (idx >= 0) thumbs.Draw(g, ir.Location, idx);
        else
        {
            using var ph = new Pen(Theme.Border);
            g.DrawRectangle(ph, ir.X + 8, ir.Y + 8, ir.Width - 17, ir.Height - 17);
        }

        var tr = new Rectangle(r.X + 2, ir.Bottom + pad / 2, r.Width - 4, r.Bottom - ir.Bottom - pad / 2);
        TextRenderer.DrawText(g, e.Item.Text, lib.Font, tr, sel ? Theme.Text : Theme.Muted,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
    }

    void PaintHost(object sender, PaintEventArgs e)
    {
        if (Doc == null)
        {
            var text = lib.Items.Count == 0
                ? $"No captures yet.\r\nPress {TrayApp.Instance?.HotkeyText ?? "the capture shortcut"} or click New capture."
                : "Select a capture from the library.";
            using var f = new Font(Theme.UiFamily, 10.5F);
            TextRenderer.DrawText(e.Graphics, text, f, host.ClientRectangle, Theme.Muted,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
            return;
        }
    }

    void UpdateHeader() => libTitle.Text = $"Library  ·  {lib.Items.Count}";

    // ---------- tools & styles ----------

    public void SetTool(ToolKind k)
    {
        canvas.CommitText();
        canvas.CancelDrag();
        Tool = k;
        foreach (var (kind, b) in toolButtons) b.Checked = kind == k;
        UpdateStyleButtons();
    }

    Color CurrentColor() => canvas.Selected?.Color ?? Styles.ColorFor(Tool);
    float CurrentWidth() => canvas.Selected?.Width ?? Styles.WidthFor(Tool);

    public void UpdateStyleButtons()
    {
        var old = colorButton.Image;
        colorButton.Image = Swatch(CurrentColor());
        old?.Dispose();
        var w = CurrentWidth();
        widthButton.Text = Styles.Widths.OrderBy(x => Math.Abs(x.Value - w)).First().Name;
        bool styled = canvas.Selected != null || Tool is not (ToolKind.Select or ToolKind.Crop);
        colorButton.Enabled = styled && Tool != ToolKind.Blur;
        widthButton.Enabled = styled && Tool != ToolKind.Highlight;
    }

    void ApplyColor(Color c)
    {
        if (canvas.Selected != null)
        {
            PushUndo();
            canvas.Selected.Color = c;
            Styles.SetColor(canvas.Selected.Kind, c);
            MarkDirty();
        }
        else Styles.SetColor(Tool, c);
        UpdateStyleButtons();
    }

    void ApplyWidth(float w)
    {
        if (canvas.Selected != null)
        {
            PushUndo();
            canvas.Selected.ApplyWidth(w);
            Styles.SetWidth(canvas.Selected.Kind, w);
            MarkDirty();
        }
        else Styles.SetWidth(Tool, w);
        UpdateStyleButtons();
    }

    static Bitmap Swatch(Color c)
    {
        var b = new Bitmap(16, 16);
        using var g = Graphics.FromImage(b);
        using var br = new SolidBrush(c);
        g.FillRectangle(br, 1, 1, 14, 14);
        g.DrawRectangle(Pens.Gray, 1, 1, 13, 13);
        return b;
    }

    static string ColorName(Color c)
    {
        string[] names = { "Red", "Orange", "Yellow", "Green", "Blue", "Purple", "Black", "White" };
        int i = Array.FindIndex(Styles.Palette, p => p.ToArgb() == c.ToArgb());
        return i >= 0 ? names[i] : $"#{c.R:X2}{c.G:X2}{c.B:X2}";
    }

    // ---------- document changes, undo, save ----------

    Snapshot TakeSnapshot() => new(Doc.Base, Doc.Annotations.Select(a => a.Clone()).ToList());

    public void PushUndo()
    {
        if (Doc == null) return;
        undo.Add(TakeSnapshot());
        if (undo.Count > 200) undo.RemoveAt(0);
        redo.Clear();
        UpdateUndoButtons();
    }

    public void DropLastUndo()
    {
        if (undo.Count > 0) undo.RemoveAt(undo.Count - 1);
        UpdateUndoButtons();
    }

    void Undo()
    {
        canvas.CommitText();
        if (Doc == null || undo.Count == 0) return;
        redo.Add(TakeSnapshot());
        var s = undo[^1];
        undo.RemoveAt(undo.Count - 1);
        Restore(s);
    }

    void Redo()
    {
        canvas.CommitText();
        if (Doc == null || redo.Count == 0) return;
        undo.Add(TakeSnapshot());
        var s = redo[^1];
        redo.RemoveAt(redo.Count - 1);
        Restore(s);
    }

    void Restore(Snapshot s)
    {
        bool sizeChanged = s.Base.Size != Doc.Base.Size;
        if (!ReferenceEquals(s.Base, Doc.Base)) baseDirty = true;
        Doc.Base = s.Base;
        Doc.Annotations = s.Anns;
        canvas.ClearSelection();
        if (sizeChanged) FitZoom();
        MarkDirty();
        UpdateStatus();
    }

    Rectangle lastExtent;

    public void MarkDirty()
    {
        dirty = true;
        if (Doc != null && Render.Extent(Doc.Base, Doc.Annotations) != lastExtent)
        {
            if (fitMode) FitZoom(); else LayoutCanvas();
            UpdateStatus();
        }
        autosave.Stop();
        autosave.Start();
        canvas.Invalidate();
        UpdateUndoButtons();
    }

    void UpdateUndoButtons()
    {
        undoButton.Enabled = undo.Count > 0;
        redoButton.Enabled = redo.Count > 0;
    }

    public void ApplyCrop(Rectangle r)
    {
        PushUndo();
        var nb = new Bitmap(r.Width, r.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(nb))
        {
            g.Clear(Color.White); // crop may include the white margin around shapes past the edge
            g.DrawImage(Doc.Base, new Rectangle(-r.X, -r.Y, Doc.Base.Width, Doc.Base.Height));
        }
        foreach (var a in Doc.Annotations) a.Offset(-r.X, -r.Y);
        Doc.Base = nb;
        baseDirty = true;
        SetTool(ToolKind.Select);
        FitZoom();
        MarkDirty();
        UpdateStatus();
    }

    void SaveNow()
    {
        autosave.Stop();
        if (Doc == null || !dirty) return;
        try
        {
            Library.Save(Doc, baseDirty);
            dirty = baseDirty = false;
            QueueThumbs(new[] { Doc.Path });
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            stInfo.Text = "Save failed: " + ex.Message;
        }
    }

    internal void CopyCurrent()
    {
        canvas.CommitText();
        if (Doc == null) return;
        using var flat = Render.Flatten(Doc.Base, Doc.Annotations);
        Clip.SetImage(flat);
        stInfo.Text = "Copied to clipboard.";
    }

    internal void SaveAs()
    {
        canvas.CommitText();
        if (Doc == null) return;
        using var dlg = new SaveFileDialog
        {
            Filter = "PNG image|*.png|JPEG image|*.jpg",
            FileName = Path.GetFileNameWithoutExtension(Doc.Path),
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
        };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        using var flat = Render.Flatten(Doc.Base, Doc.Annotations);
        var jpg = dlg.FileName.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) || dlg.FileName.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase);
        flat.Save(dlg.FileName, jpg ? ImageFormat.Jpeg : ImageFormat.Png);
        stInfo.Text = "Saved " + dlg.FileName;
    }

    void UpdateStatus()
    {
        stHint.Text = $"Capture: {TrayApp.Instance?.HotkeyText}";
        stInfo.Text = Doc == null
            ? $"{lib.Items.Count} captures in {Library.Root}"
            : $"{Render.Extent(Doc.Base, Doc.Annotations).Width} × {Render.Extent(Doc.Base, Doc.Annotations).Height} px    ·    {canvas.Zoom:P0}    ·    {Path.GetFileName(Doc.Path)}";
    }

    // ---------- keyboard ----------

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (canvas.IsEditingText || ActiveControl is TextBox) return base.ProcessCmdKey(ref msg, keyData);

        switch (keyData)
        {
            case Keys.Control | Keys.Z: Undo(); return true;
            case Keys.Control | Keys.Y:
            case Keys.Control | Keys.Shift | Keys.Z: Redo(); return true;
            case Keys.Control | Keys.C: CopyCurrent(); return true;
            case Keys.Control | Keys.S: SaveNow(); stInfo.Text = "Saved."; return true;
            case Keys.Control | Keys.Shift | Keys.S: SaveAs(); return true;
            case Keys.Control | Keys.N: TrayApp.Instance?.StartCapture(0, true); return true;
            case Keys.Control | Keys.E: TrayApp.OpenFolder(); return true;
            case Keys.Control | Keys.D0: FitZoom(); return true;
            case Keys.Control | Keys.D1: fitMode = false; SetZoom(1); return true;
            case Keys.Delete:
                if (lib.Focused) DeleteSelectedFiles();
                else canvas.DeleteSelected();
                return true;
            case Keys.Escape:
                canvas.CancelDrag();
                canvas.ClearSelection();
                return true;
        }

        if (!lib.Focused)
        {
            ToolKind? t = keyData switch
            {
                Keys.V => ToolKind.Select, Keys.A => ToolKind.Arrow, Keys.R => ToolKind.Rect, Keys.E => ToolKind.Ellipse,
                Keys.H => ToolKind.Highlight, Keys.P => ToolKind.Pen, Keys.T => ToolKind.Text, Keys.N => ToolKind.Step,
                Keys.B => ToolKind.Blur, Keys.C => ToolKind.Crop, Keys.L => ToolKind.Callout, Keys.O => ToolKind.CalloutOutline,
                _ => null,
            };
            if (t != null) { SetTool(t.Value); return true; }
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }
}


