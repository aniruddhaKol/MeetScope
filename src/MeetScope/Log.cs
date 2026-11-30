namespace MeetScope;

public static class Log
{
    static readonly object Gate = new();
    static string? _sessionLog;
    /// <summary>App log lives in %LOCALAPPDATA%\MeetScope so the install folder stays clean.</summary>
    public static readonly string AppLogDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MeetScope");

    public static void SetSession(string? folder) =>
        _sessionLog = folder == null ? null : Path.Combine(folder, "meetscope.log");

    public static void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}";
        lock (Gate)
        {
            try { Directory.CreateDirectory(AppLogDir); File.AppendAllText(Path.Combine(AppLogDir, "meetscope.log"), line); } catch { }
            if (_sessionLog != null) try { File.AppendAllText(_sessionLog, line); } catch { }
        }
    }
}

/// <summary>Folder of MeetScope.exe (AppContext.BaseDirectory is a temp folder inside a single-file exe).</summary>
public static class AppPaths
{
    public static readonly string ExeDir =
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
}
