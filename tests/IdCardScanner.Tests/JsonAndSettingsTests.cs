using IdCardScanner.Core;
using IdCardScanner.Core.Contracts;
using IdCardScanner.Core.Models;
using IdCardScanner.Core.Workflow;
using IdCardScanner.Infrastructure.Persistence;
using IdCardScanner.Infrastructure.Services;
using Xunit;

namespace IdCardScanner.Tests;

public class JsonAndSettingsTests
{
    [Fact]
    public void JsonDefaults_SerializesAppStateAsCamelCase_AndOmitsNulls()
    {
        var job = JobWorkflow.CreateNew("ID-ABC123");
        job.Fronts.Add(new Card { Uid = "F1", Side = "front", Num = 1, Image = "cards/fronts/F1.png", Thumb = "thumbs/fronts/F1.jpg" });
        var state = new AppState { Job = job, DataRoot = @"C:\data" };

        var json = JsonDefaults.Serialize(state);

        Assert.Contains("\"job\":{", json);
        Assert.Contains("\"id\":\"ID-ABC123\"", json);
        Assert.Contains("\"count\":1", json);
        Assert.Contains("\"fronts\":[{", json);
        Assert.Contains("\"uid\":\"F1\"", json);
        Assert.Contains("\"summary\":{", json);
        Assert.Contains("\"plan\":{", json);
        Assert.Contains("\"settings\":{", json);
        Assert.Contains("\"scanner\":{", json);
        Assert.Contains("\"dataRoot\":", json);
        Assert.DoesNotContain("\"Job\":", json);
        // Null properties are omitted (e.g. ExportedPdf, card Label/Sub).
        Assert.DoesNotContain("exportedPdf", json);
        Assert.DoesNotContain("\"label\"", json);
        Assert.DoesNotContain("\"sub\"", json);

        // Round-trip keeps the document intact.
        var back = JsonDefaults.Deserialize<AppState>(json);
        Assert.NotNull(back);
        Assert.Equal("ID-ABC123", back!.Job.Id);
        Assert.Equal("F1", Assert.Single(back.Job.Fronts).Uid);
        Assert.Equal(@"C:\data", back.DataRoot);
    }

    [Fact]
    public void JsonDefaults_SerializesOperationResultAndScanProgressCamelCase()
    {
        var warn = JsonDefaults.Serialize(OperationResult.Warn("Careful.", "NEEDS_CONFIRM"));
        Assert.Contains("\"ok\":false", warn);
        Assert.Contains("\"level\":\"warn\"", warn);
        Assert.Contains("\"message\":\"Careful.\"", warn);
        Assert.Contains("\"code\":\"NEEDS_CONFIRM\"", warn);

        var progress = JsonDefaults.Serialize(new ScanProgress { Side = "back", Phase = "pass", Pass = 2, Added = 4, Done = false });
        Assert.Contains("\"side\":\"back\"", progress);
        Assert.Contains("\"phase\":\"pass\"", progress);
        Assert.Contains("\"pass\":2", progress);
        Assert.Contains("\"added\":4", progress);
        Assert.Contains("\"done\":false", progress);
    }

    [Fact]
    public void Settings_DefaultsAreSafe()
    {
        using var tmp = new TempDir("settings");
        var store = new SqliteStore(tmp.Combine("jobs.sqlite"));
        var s = new AppSettingsService(store).Current;

        Assert.Equal("system", s.Theme);
        Assert.Equal(10, s.DefaultLayout);
        Assert.Equal("", s.ScannerDevice);
        Assert.Equal(300, s.ScanResolution);
        Assert.Equal("grayscale", s.ColorMode);
        Assert.True(s.RepeatedScanning);
        Assert.True(s.StopAfterEmpty);
        Assert.True(s.FlagAmbiguous);
        Assert.True(s.SuggestPairs);
        Assert.True(s.CutGuides);
    }

    [Fact]
    public void Settings_PatchIsPartial_Validated_PersistedAndReloaded()
    {
        using var tmp = new TempDir("settings");
        var db = tmp.Combine("jobs.sqlite");
        var store = new SqliteStore(db);
        var svc = new AppSettingsService(store);

        var after1 = svc.Update(new AppSettingsPatch { Theme = "dark", DefaultLayout = 4, ScanResolution = 600, ColorMode = "color" });
        Assert.Equal("dark", after1.Theme);
        Assert.Equal(4, after1.DefaultLayout);
        Assert.Equal(600, after1.ScanResolution);
        Assert.Equal("color", after1.ColorMode);
        Assert.True(after1.RepeatedScanning); // untouched by the patch

        // Invalid values are sanitised, never stored verbatim.
        var after2 = svc.Update(new AppSettingsPatch
        {
            Theme = "neon",
            DefaultLayout = 7,
            ScanResolution = 150,
            ColorMode = "cmyk",
            ScannerDevice = "  wia-device-1  ",
            RepeatedScanning = false,
            StopAfterEmpty = false,
            FlagAmbiguous = false,
            SuggestPairs = false,
            CutGuides = false
        });
        Assert.Equal("system", after2.Theme);
        Assert.Equal(10, after2.DefaultLayout);
        Assert.Equal(300, after2.ScanResolution);
        Assert.Equal("grayscale", after2.ColorMode);
        Assert.Equal("wia-device-1", after2.ScannerDevice);
        Assert.False(after2.RepeatedScanning);
        Assert.False(after2.StopAfterEmpty);
        Assert.False(after2.FlagAmbiguous);
        Assert.False(after2.SuggestPairs);
        Assert.False(after2.CutGuides);

        // A second service on the same database reads back what was stored.
        var reloaded = new AppSettingsService(new SqliteStore(db)).Current;
        Assert.Equal("system", reloaded.Theme);
        Assert.Equal("wia-device-1", reloaded.ScannerDevice);
        Assert.False(reloaded.RepeatedScanning);
        Assert.False(reloaded.CutGuides);
        Assert.Equal("grayscale", reloaded.ColorMode); // the invalid "cmyk" value was sanitised
    }

    [Fact]
    public void Settings_CorruptStoredJsonFallsBackToDefaults()
    {
        using var tmp = new TempDir("settings");
        var store = new SqliteStore(tmp.Combine("jobs.sqlite"));
        store.SetSetting(AppSettingsService.SettingsKey, "{ this is not json");

        var s = new AppSettingsService(store).Current;
        Assert.Equal("system", s.Theme);
        Assert.Equal(10, s.DefaultLayout);
        Assert.True(s.RepeatedScanning);
    }
}
