namespace SurabilityLauncher.Core;

/// <summary>Minimal append-only file logger (<c>logs\launcher.log</c>). Callers must never pass secrets.</summary>
public static class AppLog
{
    private static readonly object Gate = new();
    private static string? _file;

    public static event Action<string>? Line;

    public static bool EchoToConsole { get; set; }

    public static void Init(DataPaths paths)
    {
        Directory.CreateDirectory(paths.LogsDir);
        _file = paths.LogFile;
        try
        {
            var fi = new FileInfo(_file);
            if (fi.Exists && fi.Length > 5 * 1024 * 1024)
                File.Move(_file, _file + ".1", overwrite: true);
        }
        catch (IOException) { }
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg) => Write("ERROR", msg);
    public static void Error(string msg, Exception ex) => Write("ERROR", $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{level}] {msg}";
        lock (Gate)
        {
            if (_file != null)
            {
                try { File.AppendAllText(_file, line + Environment.NewLine); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            if (EchoToConsole) Console.WriteLine(line);
        }
        Line?.Invoke(line);
    }
}
