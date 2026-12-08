using System.Diagnostics;
using Microsoft.Win32;

namespace SunSnap;

/// <summary>
/// One-time move from the app's old name (SnapDock) to SunSnap, run at start-up. Each step only acts
/// when the old item exists and the new one doesn't, so it is safe to run every time; anything that
/// can't be moved is left where it was and used from there, so no captures are ever lost.
/// </summary>
static class Migration
{
    const string Old = "SnapDock";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    /// <summary>Before settings load: close the old app and move its settings folder.</summary>
    public static void BeforeSettings()
    {
        // The old app holds the capture shortcut and would capture alongside us; close it.
        foreach (var p in Process.GetProcessesByName(Old))
        {
            try { p.Kill(); p.WaitForExit(3000); } catch { }
            p.Dispose();
        }

        var oldDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Old);
        if (!TryMoveDir(oldDir, Settings.Dir) && !Directory.Exists(Settings.Dir) && File.Exists(Path.Combine(oldDir, "settings.json")))
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir); // couldn't move the folder: at least bring the settings
                File.Copy(Path.Combine(oldDir, "settings.json"), Path.Combine(Settings.Dir, "settings.json"));
            }
            catch (Exception ex) { Log.Error(ex); }
        }
    }

    /// <summary>After settings load: move the capture library and the start-with-Windows entry.</summary>
    public static void AfterSettings()
    {
        var s = Settings.Current;
        if (string.IsNullOrWhiteSpace(s.Folder))
        {
            var pics = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);
            string oldLib = Path.Combine(pics, Old), newLib = Path.Combine(pics, "SunSnap");
            if (Directory.Exists(oldLib) && !Directory.Exists(newLib) && !TryMoveDir(oldLib, newLib))
            {
                s.Folder = oldLib; // couldn't move (file in use, OneDrive busy…): keep using the old folder
                Settings.Save();
            }
        }
        // Editable markup lives in a hidden folder inside the library, renamed along with the app.
        try { TryMoveDir(Path.Combine(Library.Root, ".snapdock"), Path.Combine(Library.Root, ".sunsnap")); }
        catch (Exception ex) { Log.Error(ex); }

        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            if (k?.GetValue(Old) != null)
            {
                k.DeleteValue(Old, false);
                k.SetValue("SunSnap", $"\"{Application.ExecutablePath}\"");
            }
        }
        catch (Exception ex) { Log.Error(ex); }
    }

    static bool TryMoveDir(string from, string to)
    {
        if (!Directory.Exists(from) || Directory.Exists(to)) return false;
        try
        {
            Directory.Move(from, to);
            return true;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            return false;
        }
    }
}
