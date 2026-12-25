using System.Text.RegularExpressions;

namespace IdCardScanner.Infrastructure.Persistence;

/// <summary>
/// Runtime data lives under %LOCALAPPDATA%\Scanify (never in the source tree).
/// Set SCANIFY_DATA_DIR to override the root (used by tests and portable runs).
/// </summary>
public sealed class AppPaths
{
    public string Root { get; }
    public string DatabaseDir => Path.Combine(Root, "database");
    public string DatabaseFile => Path.Combine(DatabaseDir, "jobs.sqlite");
    public string JobsDir => Path.Combine(Root, "jobs");
    public string SettingsDir => Path.Combine(Root, "settings");
    public string LogsDir => Path.Combine(Root, "logs");
    public string WebViewDir => Path.Combine(Root, "webview2");

    public AppPaths(string root)
    {
        Root = Path.GetFullPath(root);
        Directory.CreateDirectory(Root);
        Directory.CreateDirectory(DatabaseDir);
        Directory.CreateDirectory(JobsDir);
        Directory.CreateDirectory(SettingsDir);
        Directory.CreateDirectory(LogsDir);
    }

    public static AppPaths CreateDefault()
    {
        var env = Environment.GetEnvironmentVariable("SCANIFY_DATA_DIR");
        var root = !string.IsNullOrWhiteSpace(env)
            ? env!
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scanify");
        return new AppPaths(root);
    }

    private static readonly Regex SafeId = new("^[A-Za-z0-9._-]+$", RegexOptions.Compiled);

    public static string SafeJobFolder(string jobId)
    {
        if (string.IsNullOrWhiteSpace(jobId) || !SafeId.IsMatch(jobId) || jobId.Contains(".."))
            throw new ArgumentException("Invalid job id.", nameof(jobId));
        return jobId;
    }

    public string JobDir(string jobId) => Path.Combine(JobsDir, SafeJobFolder(jobId));
    public string JobExportsDir(string jobId) => Path.Combine(JobDir(jobId), "exports");
    public string JobCardsDir(string jobId, string side) => Path.Combine(JobDir(jobId), "cards", side == "back" ? "backs" : "fronts");
}
