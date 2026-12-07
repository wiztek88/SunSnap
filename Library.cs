using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace SnapDock;

public sealed class SnapDoc
{
    public string Path;
    public Bitmap Base;
    public List<Annotation> Annotations = new();
}

/// <summary>
/// Library layout (in Pictures\SnapDock by default):
///   Snap 2026-12-03 14.05.22.png            flattened image – what you drag into email/Teams
///   .snapdock\Snap ... .base.png            original pixels
///   .snapdock\Snap ... .json                editable annotations
///   .snapdock\thumbs\Snap ... .png          thumbnail cache
/// </summary>
static class Library
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string Root
    {
        get
        {
            var r = Settings.Current.Folder;
            if (string.IsNullOrWhiteSpace(r))
                r = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "SnapDock");
            Directory.CreateDirectory(r);
            return r;
        }
    }

    static string Meta
    {
        get
        {
            var m = System.IO.Path.Combine(Root, ".snapdock");
            if (!Directory.Exists(m))
            {
                var di = Directory.CreateDirectory(m);
                di.Attributes |= FileAttributes.Hidden;
            }
            return m;
        }
    }

    static string Name(string p) => System.IO.Path.GetFileNameWithoutExtension(p);
    static string BasePath(string p) => System.IO.Path.Combine(Meta, Name(p) + ".base.png");
    static string JsonPath(string p) => System.IO.Path.Combine(Meta, Name(p) + ".json");

    public static string ThumbPath(string p)
    {
        var d = System.IO.Path.Combine(Meta, "thumbs");
        Directory.CreateDirectory(d);
        return System.IO.Path.Combine(d, Name(p) + ".png");
    }

    public static string NewPath()
    {
        var stamp = "Snap " + DateTime.Now.ToString("yyyy-MM-dd HH.mm.ss");
        var p = System.IO.Path.Combine(Root, stamp + ".png");
        int i = 2;
        while (File.Exists(p)) p = System.IO.Path.Combine(Root, $"{stamp} ({i++}).png");
        return p;
    }

    public static List<FileInfo> List() =>
        new DirectoryInfo(Root).GetFiles("*.png").OrderByDescending(f => f.CreationTimeUtc).ToList();

    public static void Save(SnapDoc d, bool writeBase)
    {
        var bp = BasePath(d.Path);
        if (writeBase || !File.Exists(bp)) SavePng(d.Base, bp);
        File.WriteAllText(JsonPath(d.Path), JsonSerializer.Serialize(d.Annotations, Json));
        using var flat = Render.Flatten(d.Base, d.Annotations);
        SavePng(flat, d.Path);
    }

    public static SnapDoc Load(string p)
    {
        var doc = new SnapDoc { Path = p };
        var bp = BasePath(p);
        if (File.Exists(bp))
        {
            doc.Base = LoadBitmap(bp);
            try
            {
                var jp = JsonPath(p);
                if (File.Exists(jp))
                    doc.Annotations = JsonSerializer.Deserialize<List<Annotation>>(File.ReadAllText(jp), Json) ?? new();
            }
            catch (Exception ex) { Log.Error(ex); }
        }
        else
        {
            doc.Base = LoadBitmap(p); // a plain image someone dropped into the folder
        }
        return doc;
    }

    public static string Import(string file)
    {
        using var bmp = LoadBitmap(file);
        var d = new SnapDoc { Path = NewPath(), Base = bmp };
        Save(d, true);
        return d.Path;
    }

    public static void Delete(string p)
    {
        foreach (var f in new[] { p, BasePath(p), JsonPath(p) })
            if (File.Exists(f))
                FileSystem.DeleteFile(f, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin);
        try { File.Delete(ThumbPath(p)); } catch { }
    }

    public static Bitmap LoadBitmap(string p)
    {
        var bytes = File.ReadAllBytes(p); // never hold a lock on the file
        using var ms = new MemoryStream(bytes);
        using var img = Image.FromStream(ms);
        var bmp = new Bitmap(img.Width, img.Height, PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.CompositingMode = CompositingMode.SourceCopy;
        g.DrawImage(img, new Rectangle(0, 0, img.Width, img.Height));
        return bmp;
    }

    public static void SavePng(Bitmap b, string p)
    {
        var tmp = p + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        b.Save(tmp, ImageFormat.Png);
        File.Move(tmp, p, true);
    }
}

static class Thumbs
{
    public static Bitmap Get(string src, Size box)
    {
        var tp = Library.ThumbPath(src);
        if (File.Exists(tp) && File.GetLastWriteTimeUtc(tp) >= File.GetLastWriteTimeUtc(src))
        {
            var cached = Library.LoadBitmap(tp);
            if (cached.Size == box) return cached;
            cached.Dispose();
        }

        using var img = Library.LoadBitmap(src);
        var t = new Bitmap(box.Width, box.Height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(t))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            float s = Math.Min(1f, Math.Min((box.Width - 4f) / img.Width, (box.Height - 4f) / img.Height));
            int w = Math.Max(1, (int)(img.Width * s)), h = Math.Max(1, (int)(img.Height * s));
            var r = new Rectangle((box.Width - w) / 2, (box.Height - h) / 2, w, h);
            g.DrawImage(img, r);
            using var pen = new Pen(Color.FromArgb(205, 205, 205));
            g.DrawRectangle(pen, r.X - 1, r.Y - 1, r.Width + 1, r.Height + 1);
        }
        try { Library.SavePng(t, tp); } catch { }
        return t;
    }
}

static class Clip
{
    public static void SetImage(Bitmap b)
    {
        try
        {
            var data = new DataObject();
            data.SetData(DataFormats.Bitmap, true, b);
            var ms = new MemoryStream();
            b.Save(ms, ImageFormat.Png);
            data.SetData("PNG", false, ms); // keeps quality in Teams/Outlook/Word
            Clipboard.SetDataObject(data, true, 10, 100);
        }
        catch (Exception ex) { Log.Error(ex); }
    }
}
