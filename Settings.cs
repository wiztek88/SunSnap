using System.Text.Json;

namespace SunSnap;

public sealed class Settings
{
    public string Hotkey { get; set; } = "PrintScreen";
    public string Folder { get; set; }
    public int[] EditorBounds { get; set; }
    public bool EditorMaximized { get; set; }
    public Dictionary<string, int> ToolColors { get; set; } = new();
    public Dictionary<string, float> ToolWidths { get; set; } = new();

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SunSnap");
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
/// The SunSnap mark (blue square, white crop corners, yellow highlight bar), drawn on whole pixels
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

        // Crop corners ("snap") sit near the edges so the sun has room in the middle.
        int t = Math.Max(2, R(s * 0.08));      // corner stroke
        int m = Math.Max(2, R(s * 0.12)) + inset, len = R(s * 0.26);
        g.FillRectangle(Brushes.White, m, m, len, t);
        g.FillRectangle(Brushes.White, m, m, t, len);
        g.FillRectangle(Brushes.White, s - m - len, s - m - t, len, t);
        g.FillRectangle(Brushes.White, s - m - t, s - m - len, t, len);

        // The sun. Tiny sizes: just a disc. Small: disc plus four straight rays on whole pixels so they
        // stay crisp. Large: eight rays.
        using var sun = new SolidBrush(Color.FromArgb(255, 200, 40));
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
        float c = s / 2f;
        if (s < 24)
        {
            float rd = s * 0.20f;
            g.FillEllipse(sun, c - rd, c - rd, rd * 2, rd * 2);
        }
        else if (s < 48)
        {
            float rd = s * 0.15f;
            g.FillEllipse(sun, c - rd, c - rd, rd * 2, rd * 2);
            int w = 2, half = s / 2, a = R(s * 0.23), b = R(s * 0.31); // ray from a to b px out from the centre
            g.FillRectangle(sun, half - w / 2, half - b, w, b - a);
            g.FillRectangle(sun, half - w / 2, half + a, w, b - a);
            g.FillRectangle(sun, half - b, half - w / 2, b - a, w);
            g.FillRectangle(sun, half + a, half - w / 2, b - a, w);
        }
        else
        {
            float rd = s * 0.13f;
            g.FillEllipse(sun, c - rd, c - rd, rd * 2, rd * 2);
            using var ray = new Pen(sun.Color, s * 0.05f) { StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            float r1 = rd + s * 0.07f, r2 = rd + s * 0.15f;
            for (int i = 0; i < 8; i++)
            {
                double ang = i * Math.PI / 4;
                float dx = (float)Math.Cos(ang), dy = (float)Math.Sin(ang);
                g.DrawLine(ray, c + dx * r1, c + dy * r1, c + dx * r2, c + dy * r2);
            }
        }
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

