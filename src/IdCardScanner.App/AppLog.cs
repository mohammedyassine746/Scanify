using System.Text;

namespace IdCardScanner.App;

/// <summary>Tiny append-only log file under the data folder (never logs card contents).</summary>
internal static class AppLog
{
    private static readonly object Gate = new();
    private static string? _file;

    public static void Init(string logsDir)
    {
        try
        {
            Directory.CreateDirectory(logsDir);
            _file = Path.Combine(logsDir, "app.log");
        }
        catch { _file = null; }
    }

    public static void Write(string message)
    {
        if (_file == null) return;
        try
        {
            lock (Gate)
                File.AppendAllText(_file, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}{Environment.NewLine}", Encoding.UTF8);
        }
        catch { /* logging must never crash the app */ }
    }
}
