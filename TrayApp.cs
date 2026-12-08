using Microsoft.Win32;

namespace SunSnap;

sealed class TrayApp : ApplicationContext
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static TrayApp Instance { get; private set; }
    public string HotkeyText { get; private set; } = "none";

    readonly Control ui;
    readonly NotifyIcon tray;
    readonly HotkeyWindow hotkey;
    readonly ToolStripMenuItem captureItem, startupItem;
    EditorForm editor;
    CaptureSession session;

    public TrayApp(EventWaitHandle showEvent)
    {
        Instance = this;
        ui = new Control();
        ui.CreateControl();

        captureItem = new ToolStripMenuItem("Capture", null, (_, _) => StartCapture(250, false)) { Font = new Font(SystemFonts.MenuFont!, FontStyle.Bold) };
        startupItem = new ToolStripMenuItem("Start with Windows", null, (_, _) => ToggleStartup()) { Checked = IsStartupEnabled() };
        var menu = new ContextMenuStrip { Renderer = new FlatRenderer() };
        menu.Items.AddRange(new ToolStripItem[]
        {
            captureItem,
            new ToolStripMenuItem("Open editor", null, (_, _) => OpenEditor(null)),
            new ToolStripMenuItem("Open library folder", null, (_, _) => OpenFolder()),
            new ToolStripSeparator(),
            new ToolStripMenuItem("Change capture shortcut…", null, (_, _) => ChangeHotkey()),
            startupItem,
            new ToolStripSeparator(),
            new ToolStripMenuItem("Buy me a coffee…", null, (_, _) => OpenUrl(SupportUrl)) { ToolTipText = "Support SunSnap on Ko-fi" },
            new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()),
        });

        tray = new NotifyIcon { Icon = TrayIcon(), ContextMenuStrip = menu, Visible = true, Text = "SunSnap" };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) OpenEditor(null); };

        hotkey = new HotkeyWindow();
        hotkey.Pressed += () => StartCapture(0, false);
        RegisterHotkey(showBalloon: true);

        SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
        SystemEvents.PowerModeChanged += OnPowerChanged;
        ThreadPool.RegisterWaitForSingleObject(showEvent, (_, _) => Post(() => OpenEditor(null)), null, -1, false);
    }

    static Icon TrayIcon() => AppIcon.New((int)(16 * Native.GetDpiForSystem() / 96));

    /// <summary>
    /// After sleep or a dock change Explorer can drop or mangle icons it cached for us, so hand the tray
    /// and the editor fresh ones.
    /// </summary>
    void RefreshIcons()
    {
        try
        {
            var old = tray.Icon;
            tray.Icon = TrayIcon();
            old?.Dispose();
            if (editor is { IsDisposed: false, IsHandleCreated: true }) { editor.SyncDpi(); AppIcon.Apply(editor); }
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    void Post(Action a)
    {
        try { if (!ui.IsDisposed) ui.BeginInvoke(a); } catch (Exception ex) { Log.Error(ex); }
    }

    // ---------- hotkey ----------

    void RegisterHotkey(bool showBalloon)
    {
        hotkey.Unregister();
        HotkeyText = "none";
        foreach (var c in new[] { Settings.Current.Hotkey, "PrintScreen", "Ctrl+PrintScreen", "Ctrl+Shift+F12" }.Distinct())
        {
            if (Hotkeys.TryParse(c, out var mods, out var key) && hotkey.Register(mods, key))
            {
                HotkeyText = c;
                break;
            }
        }
        captureItem.Text = $"Capture\t{HotkeyText}";
        tray.Text = $"SunSnap – {HotkeyText} to capture";
        if (showBalloon)
        {
            var msg = HotkeyText == "none"
                ? "Couldn't register a capture shortcut. Right-click this icon to pick one."
                : HotkeyText != Settings.Current.Hotkey
                    ? $"{Settings.Current.Hotkey} is taken by another app, so {HotkeyText} captures instead."
                    : $"Press {HotkeyText} to capture.";
            tray.ShowBalloonTip(3000, "SunSnap is running", msg, ToolTipIcon.None);
        }
    }

    void ChangeHotkey()
    {
        hotkey.Unregister(); // so pressing the current key in the dialog doesn't start a capture
        using var dlg = new HotkeyDialog(Settings.Current.Hotkey);
        if (dlg.ShowDialog() == DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.Result))
        {
            Settings.Current.Hotkey = dlg.Result;
            Settings.Save();
        }
        RegisterHotkey(showBalloon: true);
    }

    // ---------- monitors / power ----------

    void OnDisplayChanged(object sender, EventArgs e) => Post(() =>
    {
        // Dock / undock / resolution change: drop any open capture (its monitor snapshot is now wrong)
        // and make sure the editor is still on a monitor that exists.
        session?.Cancel();
        if (editor is { IsDisposed: false }) editor.EnsureOnScreen();
        RefreshIcons();
    });

    void OnPowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode != PowerModes.Resume) return;
        Post(() =>
        {
            session?.Cancel();
            RegisterHotkey(showBalloon: false);
            if (editor is { IsDisposed: false }) editor.EnsureOnScreen();
            RefreshIcons();
        });
    }

    // ---------- capture ----------

    public void StartCapture(int delayMs, bool fromEditor)
    {
        if (session != null) return;
        bool hideEditor = fromEditor && editor is { IsDisposed: false, Visible: true };
        if (hideEditor)
        {
            editor.Hide();
            delayMs = Math.Max(delayMs, 300);
        }

        if (delayMs <= 0) { Begin(hideEditor); return; }
        var t = new System.Windows.Forms.Timer { Interval = delayMs };
        t.Tick += (_, _) => { t.Stop(); t.Dispose(); Begin(hideEditor); };
        t.Start();
    }

    void Begin(bool restoreEditor)
    {
        try
        {
            session = CaptureSession.Start(OnCaptured, () =>
            {
                session = null;
                if (restoreEditor && editor is { IsDisposed: false, Visible: false }) editor.Show();
            });
        }
        catch (Exception ex)
        {
            session = null;
            Log.Error(ex);
            tray.ShowBalloonTip(3000, "SunSnap", "Capture failed: " + ex.Message, ToolTipIcon.Warning);
            if (restoreEditor && editor is { IsDisposed: false, Visible: false }) editor.Show();
        }
    }

    void OnCaptured(Bitmap image, List<Annotation> anns, CaptureSession.FinishAction action)
    {
        try
        {
            var doc = new SnapDoc { Path = Library.NewPath(), Base = image, Annotations = anns };
            Library.Save(doc, true);
            using (var flat = Render.Flatten(doc.Base, doc.Annotations)) Clip.SetImage(flat);

            if (action == CaptureSession.FinishAction.Editor)
                OpenEditor(doc.Path);
            else if (editor is { IsDisposed: false })
                editor.AddToLibrary(doc.Path);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            tray.ShowBalloonTip(3000, "SunSnap", "Couldn't save the capture: " + ex.Message, ToolTipIcon.Warning);
        }
    }

    // ---------- editor ----------

    public void OpenEditor(string path)
    {
        if (editor == null || editor.IsDisposed)
        {
            editor = new EditorForm();
            editor.FormClosed += (_, _) => editor = null;
            editor.Show();
        }
        else
        {
            if (!editor.Visible) editor.Show();
            if (editor.WindowState == FormWindowState.Minimized) editor.WindowState = FormWindowState.Normal;
        }
        editor.EnsureOnScreen();
        if (path != null) editor.OpenPath(path);
        editor.Activate();
        Native.SetForegroundWindow(editor.Handle);
    }

    const string SupportUrl = "https://ko-fi.com/wiztek";

    static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { Log.Error(ex); }
    }

    public static void OpenFolder() =>
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", $"\"{Library.Root}\"") { UseShellExecute = true });

    // ---------- startup ----------

    static bool IsStartupEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(RunKey);
        return k?.GetValue("SunSnap") != null;
    }

    void ToggleStartup()
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (IsStartupEnabled()) k.DeleteValue("SunSnap", false);
        else k.SetValue("SunSnap", $"\"{Application.ExecutablePath}\"");
        startupItem.Checked = IsStartupEnabled();
    }

    protected override void ExitThreadCore()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
        SystemEvents.PowerModeChanged -= OnPowerChanged;
        session?.Cancel();
        if (editor is { IsDisposed: false }) editor.Close();
        hotkey.Dispose();
        tray.Visible = false;
        tray.Dispose();
        Settings.Save();
        base.ExitThreadCore();
    }
}

sealed class HotkeyDialog : Form
{
    public string Result { get; private set; }
    readonly TextBox box;

    public HotkeyDialog(string current)
    {
        Text = "SunSnap – capture shortcut";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = true;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = new Font("Segoe UI", 9f);
        ClientSize = new Size(380, 150);
        Icon = AppIcon.New();
        TopMost = true;

        var lbl = new Label
        {
            Text = "Click the box and press the shortcut you want.\r\nExamples: PrintScreen, Ctrl+Shift+S, Ctrl+Alt+X",
            AutoSize = true, Location = new Point(12, 12),
        };
        box = new TextBox { ReadOnly = true, Location = new Point(12, 56), Width = 356, Text = current, BackColor = SystemColors.Window, ShortcutsEnabled = false };
        box.KeyDown += OnKey;
        box.KeyUp += (s, e) => { if (e.KeyCode == Keys.PrintScreen) OnKey(s, e); }; // PrtSc only raises KeyUp
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, Location = new Point(212, 108), Size = new Size(75, 28) };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, Location = new Point(293, 108), Size = new Size(75, 28) };
        ok.Click += (_, _) => Result = box.Text;
        Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        CancelButton = cancel;
    }

    void OnKey(object sender, KeyEventArgs e)
    {
        e.SuppressKeyPress = true;
        e.Handled = true;
        if (e.KeyCode is Keys.ControlKey or Keys.ShiftKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.Tab) return;
        var parts = new List<string>();
        if (e.Control) parts.Add("Ctrl");
        if (e.Shift) parts.Add("Shift");
        if (e.Alt) parts.Add("Alt");
        parts.Add(e.KeyCode == Keys.Snapshot ? "PrintScreen" : e.KeyCode.ToString());
        box.Text = string.Join("+", parts);
    }
}
