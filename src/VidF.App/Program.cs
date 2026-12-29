using Avalonia;

namespace VidF.App;

static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        TakeOver();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => CrashLog.Write(e.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, e) => { CrashLog.Write(e.Exception); e.SetObserved(); };
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    /// <summary>Bis 1.0.1 hieß das Programm vid-f. Einstellungen und Markierungen ziehen mit um.</summary>
    static void TakeOver()
    {
        var old = Path.Combine(Path.GetDirectoryName(CrashLog.Folder)!, "vid-f");
        try { if (Directory.Exists(old) && !Directory.Exists(CrashLog.Folder)) Directory.Move(old, CrashLog.Folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();
}

static class CrashLog
{
    public static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Kadr");

    public static void Write(Exception? e)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.AppendAllText(Path.Combine(Folder, "fehler.log"), $"{DateTime.Now:s} {e}\n\n");
        }
        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
    }
}
