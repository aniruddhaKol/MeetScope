namespace MeetScope;

static class Program
{
    const string MutexName = "Quadrafort.MeetScope.SingleInstance";
    const string ShowEventName = "Quadrafort.MeetScope.AlreadyRunning";

    [STAThread]
    static int Main()
    {
        // only one MeetScope at a time: a second start just tells the running one, which shows a toast
        using var mutex = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            try { using var ev = EventWaitHandle.OpenExisting(ShowEventName); ev.Set(); } catch { }
            return 0;
        }
        using var alreadyRunning = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        ApplicationConfiguration.Initialize();
        Application.ThreadException += (_, e) => Log.Write($"UI error: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Fatal: {e.ExceptionObject}");
        Log.Write($"MeetScope {Application.ProductVersion} started. {AppInfo.Line}");
        Application.Run(new TrayApp(alreadyRunning));
        GC.KeepAlive(mutex);
        return 0;
    }
}
