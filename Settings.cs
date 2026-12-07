using System.Text.Json;

namespace SnapDock;

public sealed class Settings
{
    public string Hotkey { get; set; } = "PrintScreen";
    public string Folder { get; set; }
    public int[] EditorBounds { get; set; }
    public bool EditorMaximized { get; set; }
    public Dictionary<string, int> ToolColors { get; set; } = new();
    public Dictionary<string, float> ToolWidths { get; set; } = new();

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SnapDock");
    static string FilePath => Path.Combine(Dir, "settings.json");

    public static Settings Current { get; private set; } = new();
    public static bool ReadOnly;

    public static void Load()
    {
        try
        {
            if (File.Exists(FilePath))
                Current = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings();
        }
        catch (Exception ex) { Log.Error(ex); Current = new Settings(); }
        Current.ToolColors ??= new();
        Current.ToolWidths ??= new();
    }

    public static void Save()
    {
        if (ReadOnly) return;
        try
        {
            Directory.CreateDirectory(Dir);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Error(ex); }
    }
}

static class Log
{
    public static void Error(Exception ex)
    {
        try
        {
            Directory.CreateDirectory(Settings.Dir);
            File.AppendAllText(Path.Combine(Settings.Dir, "error.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}\r\n\r\n");
        }
        catch { }
    }
}

static class Hotkeys
{
    public static bool TryParse(string s, out uint mods, out Keys key)
    {
        mods = 0; key = Keys.None;
        if (string.IsNullOrWhiteSpace(s)) return false;
        foreach (var raw in s.Split('+'))
        {
            var part = raw.Trim();
            switch (part.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= Native.MOD_CONTROL; break;
                case "shift": mods |= Native.MOD_SHIFT; break;
                case "alt": mods |= Native.MOD_ALT; break;
                case "win": mods |= Native.MOD_WIN; break;
                default:
                    if (!Enum.TryParse(part, true, out key)) return false;
                    break;
            }
        }
        return key != Keys.None;
    }
}

/// <summary>Hidden window that receives WM_HOTKEY.</summary>
sealed class HotkeyWindow : NativeWindow, IDisposable
{
    const int Id = 0x5D01;
    bool registered;
    public event Action Pressed;

    public HotkeyWindow() => CreateHandle(new CreateParams());

    public bool Register(uint mods, Keys key)
    {
        Unregister();
        registered = Native.RegisterHotKey(Handle, Id, mods | Native.MOD_NOREPEAT, (uint)key);
        return registered;
    }

    public void Unregister()
    {
        if (registered) Native.UnregisterHotKey(Handle, Id);
        registered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == Native.WM_HOTKEY && (int)m.WParam == Id) Pressed?.Invoke();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }
}

/// <summary>
/// The SnapDock mark (blue square, white crop corners, yellow highlight bar), drawn on whole pixels
/// at the exact size Windows asks for, so it is sharp in the tray, title bar and taskbar at any scaling.
/// </summary>
static class AppIcon
{
    // Raw icon handles used only for WM_SETICON. They are never wrapped in Icon objects, so nothing in
    // WinForms can dispose them; a destroyed handle gets reused by Windows and the taskbar then shows
    // whatever bitmap took its place.
    static readonly Dictionary<int, IntPtr> handles = new();
    static byte[] ico;

    static IntPtr Handle(int size)
    {
        size = Math.Clamp(size, 16, 256);
        if (handles.TryGetValue(size, out var h)) return h;
        using var bmp = Draw(size);
        h = bmp.GetHicon();
        handles[size] = h;
        return h;
    }

    /// <summary>A new, independently owned multi-size icon (caller owns it). WinForms picks the size it needs.</summary>
    public static Icon New() => new(new MemoryStream(IcoBytes()));

    /// <summary>A new, independently owned icon at the closest size.</summary>
    public static Icon New(int size) => new(new MemoryStream(IcoBytes()), size, size);

    static byte[] IcoBytes()
    {
        if (ico != null) return ico;
        using var ms = new MemoryStream();
        WriteIco(ms);
        return ico = ms.ToArray();
    }

    public static Bitmap Draw(int s)
    {
        var bmp = new Bitmap(s, s, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.Clear(Color.Transparent);
        int R(double v) => (int)Math.Round(v);
        int inset = s >= 32 ? R(s * 0.03) : 0;
        using (var bg = new SolidBrush(Color.FromArgb(11, 74, 143)))
            g.FillRectangle(bg, inset, inset, s - inset * 2, s - inset * 2);

        int t = Math.Max(2, R(s * 0.09));      // corner stroke
        int m = R(s * 0.19), len = R(s * 0.31); // margin and arm length
        g.FillRectangle(Brushes.White, m, m, len, t);
        g.FillRectangle(Brushes.White, m, m, t, len);
        g.FillRectangle(Brushes.White, s - m - len, s - m - t, len, t);
        g.FillRectangle(Brushes.White, s - m - t, s - m - len, t, len);

        using var hl = new SolidBrush(Color.FromArgb(255, 214, 0));
        int bh = Math.Max(2, R(s * 0.16));
        g.FillRectangle(hl, R(s * 0.3), (s - bh) / 2, s - 2 * R(s * 0.3), bh);
        return bmp;
    }

    /// <summary>Writes a multi-size .ico (PNG entries) – used to make the exe's own icon.</summary>
    public static void WriteIco(string path)
    {
        using var fs = File.Create(path);
        WriteIco(fs);
    }

    static void WriteIco(Stream fs)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };
        var pngs = sizes.Select(s => { using var b = Draw(s); using var ms = new MemoryStream(); b.Save(ms, System.Drawing.Imaging.ImageFormat.Png); return ms.ToArray(); }).ToList();
        using var w = new BinaryWriter(fs, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
        int offset = 6 + 16 * sizes.Length;
        for (int i = 0; i < sizes.Length; i++)
        {
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
            w.Write((byte)0); w.Write((byte)0);
            w.Write((short)1); w.Write((short)32);
            w.Write(pngs[i].Length); w.Write(offset);
            offset += pngs[i].Length;
        }
        foreach (var p in pngs) w.Write(p);
    }

    /// <summary>Gives a window sharp small and large icons for its monitor's scaling.</summary>
    public static void Apply(Form f)
    {
        int dpi = (int)Math.Max(96, Native.GetDpiForWindow(f.Handle));
        Native.SendMessage(f.Handle, 0x0080 /*WM_SETICON*/, IntPtr.Zero, Handle(16 * dpi / 96));
        Native.SendMessage(f.Handle, 0x0080, (IntPtr)1, Handle(32 * dpi / 96));
    }
}

