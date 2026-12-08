namespace SunSnap;

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--make-icon")
        {
            AppIcon.WriteIco(args[1]);
            return;
        }
        if (args.Length == 2 && args[0] == "--selftest")
        {
            ApplicationConfiguration.Initialize();
            SelfTest.Run(args[1]);
            return;
        }

        using var mutex = new Mutex(true, "SunSnap.SingleInstance." + Environment.UserName, out bool first);
        var showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, "SunSnap.Show." + Environment.UserName);
        if (!first)
        {
            showEvent.Set(); // already running: just pop the editor open
            return;
        }

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Error(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => { if (e.ExceptionObject is Exception ex) Log.Error(ex); };

        ApplicationConfiguration.Initialize();
        Migration.BeforeSettings();
        Settings.Load();
        Migration.AfterSettings();
        Application.Run(new TrayApp(showEvent));
        GC.KeepAlive(mutex);
    }
}

