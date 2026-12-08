using System.Drawing.Imaging;

namespace SunSnap;

/// <summary>
/// Developer check: `SunSnap.exe --selftest <folder>` renders the editor and the capture toolbar
/// from a synthetic image into PNGs and probes the taskbar's UI elements. Uses a throwaway library
/// folder and never writes settings.
/// </summary>
static class SelfTest
{
    public static void Run(string outDir)
    {
        Directory.CreateDirectory(outDir);
        Settings.ReadOnly = true;
        Settings.Current.Folder = Path.Combine(outDir, "library");
        if (Directory.Exists(Settings.Current.Folder)) Directory.Delete(Settings.Current.Folder, true);
        var report = new List<string>();
        IconPreview(Path.Combine(outDir, "icon-preview.png"));

        using var sample = MakeSample(900, 560);
        var doc = new SnapDoc
        {
            Path = Library.NewPath(),
            Base = new Bitmap(sample),
            Annotations =
            {
                new HighlightAnn { X1 = 40, Y1 = 118, X2 = 420, Y2 = 146, Color = Styles.Palette[2] },
                new RectAnn { X1 = 470, Y1 = 90, X2 = 860, Y2 = 250, Color = Styles.Palette[0], Width = 4 },
                new CalloutAnn { TX = 640, TY = 300, X = 560, Y = 400, Text = "Click Save when you're done", Color = Styles.Palette[4], FontSize = 18, Width = 4 },
                new CalloutAnn { TX = 330, TY = 252, X = 120, Y = 420, Text = "Pick the task to edit", Color = Styles.Palette[0], FontSize = 18, Width = 3, Outline = true },
                new StepAnn { X = 451, Y = 132, Number = 1, Radius = 17, Color = Styles.Palette[0] },
                new CalloutAnn { TX = 60, TY = 90, X = -230, Y = -60, Text = "Shapes can go past the edge", Color = Styles.Palette[3], FontSize = 16, Width = 3 },
                new StepAnn { X = 466, Y = 296, Number = 2, Radius = 15, Color = Styles.Palette[0] },
                new BlurAnn { X1 = 640, Y1 = 8, X2 = 890, Y2 = 36 },
            },
        };
        Library.Save(doc, true);
        Library.Save(new SnapDoc { Path = Library.NewPath(), Base = MakeSample(640, 400) }, true);

        // Editor
        var ed = new EditorForm { StartPosition = FormStartPosition.Manual };
        ed.Show();
        ed.Bounds = new Rectangle(ed.Bounds.X, ed.Bounds.Y, (int)(1300 * ed.DeviceDpi / 96f), (int)(800 * ed.DeviceDpi / 96f));
        ed.OpenPath(doc.Path);
        Pump(2500);
        Save(ed, Path.Combine(outDir, "editor.png"));

        // Move test: with the Arrow tool active, drag the red box; it should move, not draw a new arrow.
        var canvas = (Canvas)typeof(EditorForm).GetField("canvas", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance).GetValue(ed);
        ed.SetTool(ToolKind.Arrow);
        var box = ed.Doc.Annotations.OfType<RectAnn>().First();
        float x0 = box.X1, count0 = ed.Doc.Annotations.Count, z = canvas.Zoom;
        void Mouse(string name, int x, int y) => typeof(Canvas).GetMethod(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
            .Invoke(canvas, new object[] { new MouseEventArgs(MouseButtons.Left, 1, x, y, 0) });
        var sp = canvas.ScreenOf(new PointF(box.X1, (box.Y1 + box.Y2) / 2));
        int sx = sp.X, sy = sp.Y;
        Mouse("OnMouseDown", sx, sy); Mouse("OnMouseMove", sx + 40, sy + 20); Mouse("OnMouseUp", sx + 40, sy + 20);
        report.Add($"move test: box moved {box.X1 - x0:0.#}px (expect ~{40 / z:0.#}), shapes {count0} -> {ed.Doc.Annotations.Count} (expect same), selected={canvas.Selected == box}");
        var e0 = canvas.ScreenOf(new PointF(860, 520));
        Mouse("OnMouseDown", e0.X, e0.Y); Mouse("OnMouseMove", e0.X + 160, e0.Y + 30); Mouse("OnMouseUp", e0.X + 160, e0.Y + 30); // ends past the right edge
        Pump(300);
        Save(ed, Path.Combine(outDir, "editor-extended.png"));
        report.Add($"draw test on empty area: shapes now {ed.Doc.Annotations.Count} (expect {count0 + 1}), new one selected={canvas.Selected is ArrowAnn}");
        DpiCycle(ed, report, outDir);
        ed.Close();

        // Overlay toolbar (annotating state) and idle state (loupe + hover)
        var mon = new Rectangle(0, 0, 1400, 860);
        using var shot = new Bitmap(mon.Width, mon.Height, PixelFormat.Format32bppPArgb);
        using (var g = Graphics.FromImage(shot)) { g.Clear(Color.FromArgb(240, 240, 240)); g.DrawImage(sample, new Rectangle(250, 120, 900, 560)); }
        var session = typeof(CaptureSession);
        var ov = new OverlayForm(null, mon, new Bitmap(shot), new List<WinInfo>());
        _ = ov.Handle;
        ov.PreviewAnnotating(new Rectangle(250, 120, 900, 560), doc.Annotations.Select(a => { var c = a.Clone(); c.Offset(250, 120); return c; }).ToList(), ToolKind.Callout);
        Save(ov, Path.Combine(outDir, "overlay-toolbar.png"));
        ov.PreviewIdle(new Rectangle(290, 230, 380, 40), new Point(480, 250));
        Save(ov, Path.Combine(outDir, "overlay-idle.png"));
        ov.Dispose();

        // Element probe against the taskbar
        var tray = WindowList.Visible().FirstOrDefault(w =>
        {
            var sb = new System.Text.StringBuilder(64);
            Native.GetClassName(w.Hwnd, sb, 64);
            return sb.ToString() == "Shell_TrayWnd";
        });
        if (tray != null)
        {
            using var probe = new ElementProbe();
            var done = new ManualResetEventSlim();
            List<Rectangle> chain = null;
            probe.Result += (_, _, c) => { chain = c; done.Set(); };
            var pt = new Point(tray.Rect.X + tray.Rect.Width / 2, tray.Rect.Y + tray.Rect.Height / 2);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            probe.Request(pt, tray.Hwnd);
            done.Wait(10000);
            report.Add($"probe taskbar at {pt}: {chain?.Count ?? -1} levels in {sw.ElapsedMilliseconds} ms: {string.Join(" > ", chain ?? new())}");
        }
        else report.Add("probe: taskbar not found");

        var ctx = Native.GetThreadDpiAwarenessContext();
        report.Add($"dpi awareness: {Native.GetAwarenessFromDpiAwarenessContext(ctx)} (2 = per-monitor), system dpi {Native.GetDpiForSystem()}");
        File.WriteAllLines(Path.Combine(outDir, "report.txt"), report);
    }

    /// <summary>Simulates dock/undock: sends WM_DPICHANGED back and forth and checks sizes come back.</summary>
    static void DpiCycle(EditorForm ed, List<string> report, string outDir)
    {
        var f = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
        var bar = (ToolStrip)typeof(EditorForm).GetField("bar", f).GetValue(ed);
        string State()
        {
            var item = bar.Items.OfType<ToolStripButton>().Skip(1).First();
            var status = ed.Controls.OfType<StatusStrip>().FirstOrDefault();
            return $"dpi {ed.DeviceDpi}: form font {ed.Font.SizeInPoints:0.##}pt/{ed.Font.Height}px, bar h {bar.Height}, bar font {bar.Font.Height}px, img {bar.ImageScalingSize.Width}, item pad {item.Padding.Left} size {item.Width}x{item.Height}, bar pad {bar.Padding.Left}/{bar.Padding.Top}, status h {status?.Height}";
        }
        int start = ed.DeviceDpi;
        report.Add("dpi cycle start  " + State());
        foreach (var dpi in new[] { 144, 96, 120, 144, 96, 144, 96 })
        {
            var b = ed.Bounds;
            var rc = new int[] { b.X, b.Y, b.X + b.Width * dpi / ed.DeviceDpi, b.Y + b.Height * dpi / ed.DeviceDpi };
            var h = System.Runtime.InteropServices.GCHandle.Alloc(rc, System.Runtime.InteropServices.GCHandleType.Pinned);
            try { Native.SendMessage(ed.Handle, 0x02E0 /*WM_DPICHANGED*/, (IntPtr)((dpi << 16) | dpi), h.AddrOfPinnedObject()); }
            finally { h.Free(); }
            Pump(250);
            report.Add("dpi cycle        " + State());
        }
        Save(ed, Path.Combine(outDir, "editor-after-dpi-cycle.png"));
    }

    /// <summary>The app icon at its real sizes (top) and enlarged 4x (below), on light and dark.</summary>
    static void IconPreview(string path)
    {
        int[] sizes = { 16, 20, 24, 32, 48 };
        using var b = new Bitmap(1000, 560);
        using var g = Graphics.FromImage(b);
        g.Clear(Color.White);
        using (var dark = new SolidBrush(Color.FromArgb(32, 32, 32))) g.FillRectangle(dark, 0, 280, 1000, 280);
        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        foreach (int top in new[] { 20, 300 })
        {
            int x = 20;
            foreach (var s in sizes)
            {
                using var ic = AppIcon.Draw(s);
                g.DrawImage(ic, x, top, s, s);
                g.DrawImage(ic, new Rectangle(x, top + 60, s * 4, s * 4));
                x += s * 4 + 24;
            }
            using var big = AppIcon.Draw(256);
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.DrawImage(big, new Rectangle(760, top, 220, 220));
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.NearestNeighbor;
        }
        b.Save(path, ImageFormat.Png);
    }

    static void Pump(int ms)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms) { Application.DoEvents(); Thread.Sleep(15); }
    }

    static void Save(Control c, string path)
    {
        using var b = new Bitmap(c.Width, c.Height);
        c.DrawToBitmap(b, new Rectangle(Point.Empty, c.Size));
        b.Save(path, ImageFormat.Png);
    }

    /// <summary>A generic task-planner window to annotate in screenshots and tests.</summary>
    static Bitmap MakeSample(int w, int h)
    {
        var b = new Bitmap(w, h);
        using var g = Graphics.FromImage(b);
        g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
        g.Clear(Color.White);
        using var head = new SolidBrush(Color.FromArgb(30, 41, 59));
        g.FillRectangle(head, 0, 0, w, 44);
        using var f = new Font("Segoe UI", 11);
        using var fs = new Font("Segoe UI", 9.5f);
        using var fb = new Font("Segoe UI Semibold", 12);
        using var light = new SolidBrush(Color.FromArgb(203, 213, 225));
        g.DrawString("Team Planner", fb, Brushes.White, 14, 11);
        g.DrawString("Board     Calendar     Files", f, light, 160, 12);
        g.DrawString("alex.morgan@example.com", fs, light, w - 250, 14);

        using var grid = new Pen(Color.FromArgb(226, 232, 240));
        using var muted = new SolidBrush(Color.FromArgb(100, 116, 139));
        g.DrawString("This week", fb, Brushes.Black, 20, 60);
        string[] tasks = { "Design review", "Update homepage copy", "Fix login timeout", "Plan team offsite", "Order new monitors", "Write release notes", "Clean up backlog", "Book client demo", "Quarterly survey" };
        string[] status = { "Done", "In progress", "To do", "To do", "Done", "In progress", "To do", "To do", "Done" };
        for (int i = 0; i < tasks.Length; i++)
        {
            int y = 90 + i * 28;
            g.DrawLine(grid, 20, y, w / 2, y);
            g.DrawString(tasks[i], f, Brushes.Black, 40, y + 4);
            g.DrawString(status[i], fs, muted, w / 2 - 95, y + 6);
        }

        g.DrawRectangle(grid, w / 2 + 20, 90, w / 2 - 40, 160);
        g.DrawString("Update homepage copy", fb, Brushes.Black, w / 2 + 36, 104);
        g.DrawString("Due        Friday 12 Dec", f, muted, w / 2 + 36, 140);
        g.DrawString("Owner     Alex", f, muted, w / 2 + 36, 168);
        g.DrawString("Status     In progress", f, muted, w / 2 + 36, 196);
        using var btn = new SolidBrush(Color.FromArgb(37, 99, 235));
        g.FillRectangle(btn, w / 2 + 36, 280, 120, 32);
        g.DrawString("Save", f, Brushes.White, w / 2 + 76, 286);
        return b;
    }}
