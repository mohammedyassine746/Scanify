using IdCardScanner.Core;
using IdCardScanner.Core.Contracts;
using IdCardScanner.Core.Workflow;
using IdCardScanner.Infrastructure.Persistence;

namespace IdCardScanner.Infrastructure.Services;

/// <summary>
/// Loads, validates and persists user preferences in the SQLite settings table
/// (key "app.settings"). Every value is validated on the way in so a malformed
/// patch can never store an unsupported theme, layout or scan mode.
/// </summary>
public sealed class AppSettingsService
{
    public const string SettingsKey = "app.settings";
    private readonly SqliteStore _store;
    private readonly object _gate = new();
    private AppSettings _current;

    public AppSettingsService(SqliteStore store)
    {
        _store = store;
        _current = Load();
    }

    public AppSettings Current
    {
        get { lock (_gate) return Clone(_current); }
    }

    private AppSettings Load()
    {
        try
        {
            var raw = _store.GetSetting(SettingsKey);
            if (!string.IsNullOrWhiteSpace(raw))
            {
                var loaded = JsonDefaults.Deserialize<AppSettings>(raw);
                if (loaded != null) return Sanitize(loaded);
            }
        }
        catch { /* corrupt settings fall back to defaults */ }
        return new AppSettings();
    }

    /// <summary>Applies a partial update, validates, persists and returns the new settings.</summary>
    public AppSettings Update(AppSettingsPatch patch)
    {
        lock (_gate)
        {
            var next = Clone(_current);
            if (patch.Theme != null) next.Theme = patch.Theme;
            if (patch.DefaultLayout.HasValue) next.DefaultLayout = patch.DefaultLayout.Value;
            if (patch.ScannerDevice != null) next.ScannerDevice = patch.ScannerDevice;
            if (patch.ScanResolution.HasValue) next.ScanResolution = patch.ScanResolution.Value;
            if (patch.ColorMode != null) next.ColorMode = patch.ColorMode;
            if (patch.RepeatedScanning.HasValue) next.RepeatedScanning = patch.RepeatedScanning.Value;
            if (patch.StopAfterEmpty.HasValue) next.StopAfterEmpty = patch.StopAfterEmpty.Value;
            if (patch.FlagAmbiguous.HasValue) next.FlagAmbiguous = patch.FlagAmbiguous.Value;
            if (patch.SuggestPairs.HasValue) next.SuggestPairs = patch.SuggestPairs.Value;
            if (patch.CutGuides.HasValue) next.CutGuides = patch.CutGuides.Value;
            _current = Sanitize(next);
            _store.SetSetting(SettingsKey, JsonDefaults.Serialize(_current));
            return Clone(_current);
        }
    }

    private static AppSettings Sanitize(AppSettings s)
    {
        s.Theme = s.Theme is "light" or "dark" or "system" ? s.Theme : "system";
        if (!JobWorkflow.Layouts.Contains(s.DefaultLayout)) s.DefaultLayout = 10;
        s.ScanResolution = s.ScanResolution is 300 or 600 ? s.ScanResolution : 300;
        s.ColorMode = s.ColorMode is "color" ? "color" : "grayscale";
        s.ScannerDevice = (s.ScannerDevice ?? "").Trim();
        if (s.ScannerDevice.Length > 512) s.ScannerDevice = s.ScannerDevice[..512];
        return s;
    }

    private static AppSettings Clone(AppSettings s) => new()
    {
        Theme = s.Theme,
        DefaultLayout = s.DefaultLayout,
        ScannerDevice = s.ScannerDevice,
        ScanResolution = s.ScanResolution,
        ColorMode = s.ColorMode,
        RepeatedScanning = s.RepeatedScanning,
        StopAfterEmpty = s.StopAfterEmpty,
        FlagAmbiguous = s.FlagAmbiguous,
        SuggestPairs = s.SuggestPairs,
        CutGuides = s.CutGuides
    };
}
