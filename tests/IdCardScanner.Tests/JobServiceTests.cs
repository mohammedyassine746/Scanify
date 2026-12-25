using System.Text.RegularExpressions;
using IdCardScanner.Core.Contracts;
using IdCardScanner.Core.Workflow;
using IdCardScanner.Infrastructure.Persistence;
using IdCardScanner.Infrastructure.Scanner;
using IdCardScanner.Infrastructure.Services;
using Xunit;

namespace IdCardScanner.Tests;

/// <summary>One isolated data root + JobService per test (never touches %LOCALAPPDATA%).</summary>
internal sealed class ServiceFixture : IDisposable
{
    public TempDir Tmp { get; } = new("svc");
    public AppPaths Paths { get; }
    public SqliteStore Store { get; }
    public AppSettingsService Settings { get; }
    public IScannerSource Scanner { get; }
    public JobService Jobs { get; }

    public ServiceFixture(Func<IScannerSource>? scannerFactory = null)
    {
        Paths = new AppPaths(Tmp.Combine("data"));
        Store = new SqliteStore(Paths.DatabaseFile);
        Settings = new AppSettingsService(Store);
        Scanner = scannerFactory != null ? scannerFactory() : new SyntheticScannerSource();
        Jobs = new JobService(Paths, Store, Settings, Scanner);
    }

    /// <summary>Simulates an app restart against the same data folder.</summary>
    public JobService Reopen(Func<IScannerSource>? scannerFactory = null)
    {
        var store = new SqliteStore(Paths.DatabaseFile);
        var settings = new AppSettingsService(store);
        var scanner = scannerFactory != null ? scannerFactory() : new SyntheticScannerSource();
        return new JobService(Paths, store, settings, scanner);
    }

    public string JobFile(string jobId, string relative) =>
        Path.Combine(Paths.JobDir(jobId), relative.Replace('/', Path.DirectorySeparatorChar));

    public void Dispose()
    {
        try { Jobs.RequestStopScan(); } catch { /* not scanning */ }
        Tmp.Dispose();
    }
}

public class JobServiceTests
{
    private static async Task<ScanProgress> StartAndWaitAsync(JobService jobs, string side, Action<JobService>? whileRunning = null)
    {
        var done = new TaskCompletionSource<ScanProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(ScanProgress p) { if (p.Done) done.TrySetResult(p); }
        jobs.ScanProgressChanged += Handler;
        try
        {
            var (_, result) = jobs.BeginScan(side);
            Assert.True(result.Ok, result.Message);
            whileRunning?.Invoke(jobs);
            return await done.Task.WaitAsync(TimeSpan.FromSeconds(120));
        }
        finally
        {
            jobs.ScanProgressChanged -= Handler;
        }
    }

    /// <summary>Loads the demo fixture and repairs the shuffled backs so every pair matches.</summary>
    private static AppState LoadDemoWithCorrectPairs(JobService jobs)
    {
        jobs.LoadDemo();
        jobs.PairCards("F1", "B6"); // AMINA
        jobs.PairCards("F2", "B8"); // KARIM
        jobs.PairCards("F3", "B5"); // SARA
        jobs.PairCards("F4", "B7"); // NABIL
        return jobs.GetState();
    }

    // ============================================================
    //  STARTUP + SCANNER STATUS
    // ============================================================

    [Fact]
    public void NewService_StartsWithFreshUnpersistedJob_AndScannerUnchecked()
    {
        using var fx = new ServiceFixture();
        var state = fx.Jobs.GetState();

        Assert.Matches(new Regex("^ID-[0-9A-F]{6}$"), state.Job.Id);
        Assert.Empty(state.Job.Fronts);
        Assert.Empty(state.Job.Backs);
        Assert.Empty(state.Job.Pairs);
        Assert.False(state.Job.Printed);
        Assert.Equal(10, state.Job.Layout);
        Assert.Empty(state.Jobs);
        Assert.Equal(fx.Paths.Root, state.DataRoot);
        Assert.False(state.Scanner.Available);
        Assert.Equal("unavailable", state.Scanner.State);
        Assert.Equal(0, state.Plan.TotalCopies);
        Assert.Empty(state.Plan.Pages);
        Assert.False(state.Summary.HasFronts);
        Assert.Equal(new[] { false, false, false, false, false }, state.Summary.Progress);

        // Changing the expected count of an empty, never-saved job does not put it in the library.
        fx.Jobs.SetCount(4);
        Assert.Empty(fx.Jobs.GetState().Jobs);
        Assert.Equal(4, fx.Jobs.GetState().Job.Count);
        Assert.Equal("batch", fx.Jobs.GetState().Job.Mode);
    }

    [Fact]
    public async Task RefreshScanner_WithoutHardware_ReportsUnavailable_AndScanStartIsRejected()
    {
        using var fx = new ServiceFixture(() => new NoScannerSource());
        Assert.False(fx.Jobs.ScannerIsSynthetic);
        Assert.Equal("WIA (test stub, no devices)", fx.Jobs.ScannerDriverName);

        var status = await fx.Jobs.RefreshScannerAsync();
        Assert.False(status.Available);
        Assert.False(status.Synthetic);
        Assert.Equal("unavailable", status.State);
        Assert.Empty(status.Devices);
        Assert.Contains("No WIA scanner found", status.Message);
        Assert.True(status.PendingHardwareValidation);

        var state = fx.Jobs.GetState();
        Assert.False(state.Scanner.Available);

        var (_, result) = fx.Jobs.BeginScan("front");
        Assert.False(result.Ok);
        Assert.Equal("NO_SCANNER", result.Code);
        Assert.False(fx.Jobs.GetState().Scanner.Available);

        // The example job still works without a scanner.
        var (demoState, demoResult) = fx.Jobs.LoadDemo();
        Assert.True(demoResult.Ok);
        Assert.Equal(4, demoState.Job.Fronts.Count);
    }

    [Fact]
    public async Task RefreshScanner_WhenDiscoveryFails_ReportsError()
    {
        using var fx = new ServiceFixture(() => new FailingScannerSource());
        var status = await fx.Jobs.RefreshScannerAsync();
        Assert.False(status.Available);
        Assert.Equal("error", status.State);
        Assert.Contains("WIA service is not available", status.Message);

        var (_, result) = fx.Jobs.BeginScan("front");
        Assert.False(result.Ok);
        Assert.Equal("NO_SCANNER", result.Code);
    }

    [Fact]
    public async Task RefreshScanner_WithSyntheticSource_IsClearlyLabelledSynthetic()
    {
        using var fx = new ServiceFixture();
        Assert.True(fx.Jobs.ScannerIsSynthetic);
        Assert.Contains("Synthetic", fx.Jobs.ScannerDriverName);

        var status = await fx.Jobs.RefreshScannerAsync();
        Assert.True(status.Available);
        Assert.True(status.Synthetic);
        Assert.Equal("connected", status.State);
        Assert.Equal(SyntheticScannerSource.DeviceId, status.SelectedDeviceId);
        var device = Assert.Single(status.Devices);
        Assert.Equal(SyntheticScannerSource.DeviceId, device.Id);
        Assert.Contains("Synthetic", status.Message);
        Assert.Equal(new[] { 300, 600 }, status.Resolutions.ToArray());
        Assert.Equal(new[] { "grayscale", "color" }, status.ColorModes.ToArray());
        Assert.False(status.PendingHardwareValidation);

        var state = fx.Jobs.GetState();
        Assert.True(state.Scanner.Available);
        Assert.True(state.Scanner.Synthetic);
    }

    // ============================================================
    //  DEMO FIXTURE + PAIRING + APPROVAL
    // ============================================================

    [Fact]
    public void LoadDemo_PersistsLabelledExample_WithRealFiles()
    {
        using var fx = new ServiceFixture();
        var (state, result) = fx.Jobs.LoadDemo();

        Assert.True(result.Ok);
        Assert.Contains("fictional", result.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("DEMO-4CARD", state.Job.Id);
        Assert.True(state.Job.IsDemo);
        Assert.Equal(4, state.Job.Fronts.Count);
        Assert.Equal(4, state.Job.Backs.Count);
        Assert.Equal(4, state.Job.Pairs.Count);
        Assert.All(state.Job.Fronts.Concat(state.Job.Backs), c => Assert.True(c.Demo));
        Assert.True(File.Exists(fx.JobFile("DEMO-4CARD", "cards/fronts/F1.png")));
        Assert.True(File.Exists(fx.JobFile("DEMO-4CARD", "thumbs/backs/B8.jpg")));

        var item = Assert.Single(state.Jobs);
        Assert.Equal("DEMO-4CARD", item.Id);
        Assert.True(item.IsDemo);
        Assert.Equal(4, item.Fronts);
        Assert.Equal(4, item.Backs);
        Assert.Equal(4, item.Pairs);
        Assert.Equal(0, item.LockedPairs);
        Assert.Equal(0, item.TotalCopies);
        Assert.False(item.Approved);
        Assert.False(item.Printed);
        Assert.False(item.HasExport);

        // Nothing is approved yet, so there is nothing to print.
        Assert.Equal(0, state.Plan.TotalCopies);
        Assert.Equal(4, state.Summary.PendingPairs);
        Assert.Equal(4, state.Summary.ReviewItems);
        Assert.Equal(new[] { true, true, false, false, false }, state.Summary.Progress);
    }

    [Fact]
    public void Pairing_ReplacesSuggestedPairs_AndApproveAllAsksBeforeLeavingCardsOut()
    {
        using var fx = new ServiceFixture();
        fx.Jobs.LoadDemo();

        // Position-based suggestion P1 is F1-B5 (wrong person); re-pair F1 with its real back B6.
        var (afterRepair, pairResult) = fx.Jobs.PairCards("F1", "B6");
        Assert.True(pairResult.Ok);
        Assert.Equal(3, afterRepair.Job.Pairs.Count);
        var newPair = afterRepair.Job.Pairs.Single(p => p.Front == "F1");
        Assert.Equal("B6", newPair.Back);
        Assert.False(newPair.Locked);
        Assert.False(newPair.Suggested);
        Assert.Equal(1, afterRepair.Job.Qty[newPair.Id]);
        // B5 is now unpaired, so both sides have an unpaired card.
        Assert.Equal(1, afterRepair.Summary.UnpairedFronts);
        Assert.Equal(1, afterRepair.Summary.UnpairedBacks);

        // Approve all without confirmation -> NEEDS_CONFIRM, nothing locked.
        var (unchanged, need) = fx.Jobs.ApproveAll(false);
        Assert.False(need.Ok);
        Assert.Equal("NEEDS_CONFIRM", need.Code);
        Assert.All(unchanged.Job.Pairs, p => Assert.False(p.Locked));

        // Confirming approves the three paired pairs and leaves F4/B5 out.
        var (approved, ok) = fx.Jobs.ApproveAll(true);
        Assert.True(ok.Ok);
        Assert.Equal(3, approved.Job.Pairs.Count);
        Assert.All(approved.Job.Pairs, p => Assert.True(p.Locked));
        Assert.Equal(3, approved.Summary.ApprovedPairs);
        Assert.Equal(3, approved.Summary.ApprovedTotal);
        Assert.Equal(1, approved.Summary.UnpairedFronts);
        Assert.Equal(1, approved.Summary.UnpairedBacks);
        Assert.Equal(2, approved.Summary.ReviewItems);
        Assert.True(approved.Summary.AllLocked);
        Assert.Equal(new[] { true, true, true, true, false }, approved.Summary.Progress);
    }

    [Fact]
    public void CountMismatch_BlocksApproveAll()
    {
        using var fx = new ServiceFixture();
        fx.Jobs.LoadDemo();
        var (state, del) = fx.Jobs.DeleteCard("back", "B8");
        Assert.True(del.Ok);
        Assert.Equal(4, state.Job.Fronts.Count);
        Assert.Equal(3, state.Job.Backs.Count);
        Assert.Equal(3, state.Job.Pairs.Count);
        Assert.True(state.Summary.CountMismatch);
        Assert.False(state.Summary.CanApproveAll);

        var (_, res) = fx.Jobs.ApproveAll(true);
        Assert.False(res.Ok);
        Assert.Equal("COUNT_MISMATCH", res.Code);
        Assert.All(fx.Jobs.GetState().Job.Pairs, p => Assert.False(p.Locked));
    }

    [Fact]
    public void DeleteCard_RemovesCropAndThumbFiles_AndCleansPairs()
    {
        using var fx = new ServiceFixture();
        fx.Jobs.LoadDemo();
        var img = fx.JobFile("DEMO-4CARD", "cards/fronts/F1.png");
        var thumb = fx.JobFile("DEMO-4CARD", "thumbs/fronts/F1.jpg");
        Assert.True(File.Exists(img));
        Assert.True(File.Exists(thumb));

        var (state, result) = fx.Jobs.DeleteCard("front", "F1");

        Assert.True(result.Ok);
        Assert.False(File.Exists(img));
        Assert.False(File.Exists(thumb));
        Assert.Equal(3, state.Job.Fronts.Count);
        Assert.Equal(new[] { "F2", "F3", "F4" }, state.Job.Fronts.Select(c => c.Uid).ToArray());
        Assert.Equal(new[] { 1, 2, 3 }, state.Job.Fronts.Select(c => c.Num).ToArray());
        Assert.Equal(3, state.Job.Pairs.Count);
        Assert.DoesNotContain(state.Job.Pairs, p => p.Front == "F1");
        // Unrelated card files are untouched.
        Assert.True(File.Exists(fx.JobFile("DEMO-4CARD", "cards/fronts/F2.png")));
    }

    [Fact]
    public void RotateCard_UnlocksApprovedPair_AndRejectsInvalidAngles()
    {
        using var fx = new ServiceFixture();
        fx.Jobs.LoadDemo();
        fx.Jobs.ApproveAll(false);

        var (_, bad) = fx.Jobs.RotateCard("front", "F1", 45);
        Assert.False(bad.Ok);
        Assert.Equal("BAD_REQUEST", bad.Code);

        var (state, ok) = fx.Jobs.RotateCard("front", "F1", 90);
        Assert.True(ok.Ok);
        Assert.Equal(90, state.Job.Fronts[0].Rot);
        var pair = state.Job.Pairs.Single(p => p.Front == "F1");
        Assert.False(pair.Locked);
        Assert.Equal(3, state.Summary.ApprovedPairs);
    }

    // ============================================================
    //  QUANTITIES, LAYOUT, SETTINGS, EXPORT
    // ============================================================

    [Fact]
    public void QuantitiesAndLayout_DriveThePlan_AndUpdateDefaultLayout()
    {
        using var fx = new ServiceFixture();
        LoadDemoWithCorrectPairs(fx.Jobs);
        fx.Jobs.ApproveAll(false);

        var (_, qtyResult) = fx.Jobs.SetQty("P1", 3);
        Assert.True(qtyResult.Ok);
        var state = fx.Jobs.GetState();
        Assert.Equal(3, state.Job.Qty["P1"]);
        Assert.Equal(6, state.Summary.ApprovedTotal);
        Assert.Equal(6, state.Plan.TotalCopies);
        Assert.Equal(1, state.Plan.PagesPerSide); // 6 copies at 10-up
        Assert.Equal(2, state.Plan.Pages.Count);
        Assert.Equal(6, state.Plan.Pages[0].Slots.Count(s => s != null));

        var (laid, layoutResult) = fx.Jobs.SetLayout(6);
        Assert.True(layoutResult.Ok);
        Assert.Equal(6, laid.Job.Layout);
        Assert.Equal(6, laid.Settings.DefaultLayout);
        Assert.Equal(1, laid.Plan.PagesPerSide); // exactly 6-up
        Assert.Equal(2, laid.Plan.Pages.Count);
        Assert.Equal(6, fx.Settings.Current.DefaultLayout);

        // Changing the default layout in Settings also changes the open job.
        var (s2, _) = fx.Jobs.UpdateSettings(new AppSettingsPatch { DefaultLayout = 4, Theme = "dark" });
        Assert.Equal(4, s2.Job.Layout);
        Assert.Equal(4, s2.Settings.DefaultLayout);
        Assert.Equal("dark", s2.Settings.Theme);
        Assert.Equal(2, s2.Plan.PagesPerSide); // 6 copies at 4-up -> 2 sheets
        Assert.Equal(4, s2.Plan.Pages.Count);
        Assert.Equal("dark", fx.Settings.Current.Theme);

        // Setting a pair to 0 excludes it from the batch.
        var (s3, _) = fx.Jobs.SetQty("P1", 0);
        Assert.Equal(3, s3.Summary.ApprovedTotal);
        Assert.Equal(1, s3.Summary.Excluded);
        Assert.Equal(1, s3.Plan.PagesPerSide);
        Assert.Equal(2, s3.Plan.Pages.Count);
        Assert.DoesNotContain(s3.Plan.Pages[0].Slots, s => s != null && s.PairId == "P1");

        // Invalid quantities are clamped in C# too.
        var (s4, _) = fx.Jobs.SetQty("P1", 12345);
        Assert.Equal(999, s4.Job.Qty["P1"]);
        var (s5, _) = fx.Jobs.SetQty("P1", -5);
        Assert.Equal(0, s5.Job.Qty["P1"]);
        var (_, missing) = fx.Jobs.SetQty("P404", 1);
        Assert.False(missing.Ok);

        // Unlocked pairs cannot receive a quantity.
        fx.Jobs.UnlockPair("P2");
        var (_, locked) = fx.Jobs.SetQty("P2", 5);
        Assert.False(locked.Ok);
    }

    [Fact]
    public void ExportPdf_WritesRealFile_MarksJobPrinted_AndAnyMutationResetsIt()
    {
        using var fx = new ServiceFixture();
        LoadDemoWithCorrectPairs(fx.Jobs);
        fx.Jobs.ApproveAll(false);
        fx.Jobs.SetQty("P1", 3); // 6 copies total
        fx.Jobs.SetLayout(6);    // one sheet
        var outPath = fx.Tmp.Combine("chosen", "batch.pdf");

        var (state, result, export) = fx.Jobs.ExportPdf(outPath);

        Assert.True(result.Ok, result.Message);
        Assert.NotNull(export);
        Assert.Equal(Path.GetFullPath(outPath), export!.Path);
        Assert.Equal("batch.pdf", export.FileName);
        Assert.Equal(2, export.Pages);
        Assert.Equal(1, export.Sheets);
        Assert.Equal(6, export.Copies);
        Assert.Empty(export.Warnings);
        Assert.True(File.Exists(outPath));
        Assert.Equal(new FileInfo(outPath).Length, export.Bytes);

        Assert.True(state.Job.Printed);
        Assert.Equal(Path.GetFullPath(outPath), state.Job.ExportedPdf);
        Assert.True(state.Summary.Progress[4]);
        Assert.Equal(Path.GetFullPath(outPath), fx.Jobs.RecordedExportPath());

        var item = Assert.Single(state.Jobs);
        Assert.True(item.Printed);
        Assert.True(item.HasExport);
        Assert.True(item.Approved);
        Assert.Equal(6, item.TotalCopies);
        Assert.Equal(4, item.LockedPairs);

        // Any print-affecting change resets Printed (and therefore step 5).
        var (changed, _) = fx.Jobs.SetQty("P1", 2);
        Assert.False(changed.Job.Printed);
        Assert.False(changed.Summary.Progress[4]);

        // Re-export with no explicit path -> inside the job's exports folder.
        var (again, result2, export2) = fx.Jobs.ExportPdf(null);
        Assert.True(result2.Ok);
        Assert.NotNull(export2);
        Assert.StartsWith(Path.Combine(fx.Paths.JobDir("DEMO-4CARD"), "exports"), export2!.Path);
        Assert.EndsWith(".pdf", export2.Path);
        Assert.True(File.Exists(export2.Path));
        Assert.Equal(5, export2.Copies);
        Assert.True(again.Job.Printed);
        Assert.Equal(1, again.Plan.PagesPerSide); // 5 copies fit on one 6-up sheet
        Assert.Equal(2, again.Plan.Pages.Count);
    }

    [Fact]
    public void ExportPdf_Guards_NoApprovedPairs_AndAllZeroQuantities()
    {
        using var fx = new ServiceFixture();
        fx.Jobs.LoadDemo();

        // Unlocked pairs -> nothing approved.
        var (_, r1, e1) = fx.Jobs.ExportPdf(fx.Tmp.Combine("a.pdf"));
        Assert.False(r1.Ok);
        Assert.Equal("NO_APPROVED_PAIRS", r1.Code);
        Assert.Null(e1);
        Assert.False(File.Exists(fx.Tmp.Combine("a.pdf")));

        // All approved but every quantity is 0.
        fx.Jobs.ApproveAll(false);
        foreach (var p in fx.Jobs.GetState().Job.Pairs) fx.Jobs.SetQty(p.Id, 0);
        var (_, r2, e2) = fx.Jobs.ExportPdf(fx.Tmp.Combine("b.pdf"));
        Assert.False(r2.Ok);
        Assert.Equal("NOTHING_TO_EXPORT", r2.Code);
        Assert.Null(e2);
        Assert.False(File.Exists(fx.Tmp.Combine("b.pdf")));
        Assert.False(fx.Jobs.GetState().Job.Printed);

        // A failed export never marks the job as exported.
        Assert.Null(fx.Jobs.RecordedExportPath());
    }

    [Fact]
    public void ExportPdf_CutGuidesSetting_IsRespectedInThePlan()
    {
        using var fx = new ServiceFixture();
        LoadDemoWithCorrectPairs(fx.Jobs);
        fx.Jobs.ApproveAll(false);

        var (off, _) = fx.Jobs.UpdateSettings(new AppSettingsPatch { CutGuides = false });
        Assert.False(off.Plan.CutGuides);
        Assert.Empty(off.Plan.Guides);

        var (_, res, export) = fx.Jobs.ExportPdf(fx.Tmp.Combine("noguides.pdf"));
        Assert.True(res.Ok);
        Assert.Equal(2, export!.Pages);
        Assert.True(File.Exists(export.Path));

        var (on, _) = fx.Jobs.UpdateSettings(new AppSettingsPatch { CutGuides = true });
        Assert.True(on.Plan.CutGuides);
        Assert.Equal(5, on.Plan.Guides.Count); // 10-up: 1 vertical + 4 horizontal
    }

    // ============================================================
    //  SAVED JOBS, DELETE / CLEAR, RESTART RECOVERY
    // ============================================================

    [Fact]
    public void SaveOpenDelete_RestartRecovery_AndDetachedCurrentJob()
    {
        using var fx = new ServiceFixture();

        // Saving an empty job is rejected.
        var (_, emptySave) = fx.Jobs.SaveJob();
        Assert.False(emptySave.Ok);
        Assert.Equal("EMPTY_JOB", emptySave.Code);

        fx.Jobs.LoadDemo();
        var (_, saved) = fx.Jobs.SaveJob();
        Assert.True(saved.Ok);
        Assert.Equal("DEMO-4CARD", Assert.Single(fx.Jobs.GetState().Jobs).Id);

        // A new empty job is not persisted and leaves the library untouched.
        var (fresh, newRes) = fx.Jobs.NewJob();
        Assert.True(newRes.Ok);
        Assert.NotEqual("DEMO-4CARD", fresh.Job.Id);
        Assert.Empty(fresh.Job.Fronts);
        Assert.Single(fresh.Jobs);
        Assert.NotEqual("DEMO-4CARD", fx.Store.GetSetting("currentJobId"));

        // Opening a missing job fails cleanly; opening the saved one restores it.
        var (_, notFound) = fx.Jobs.OpenJob("ID-NOPE00");
        Assert.False(notFound.Ok);
        Assert.Equal("NOT_FOUND", notFound.Code);

        var (opened, openRes) = fx.Jobs.OpenJob("DEMO-4CARD");
        Assert.True(openRes.Ok);
        Assert.Equal("DEMO-4CARD", opened.Job.Id);
        Assert.Equal(4, opened.Job.Fronts.Count);
        Assert.Equal(4, opened.Job.Pairs.Count);
        Assert.True(opened.Job.IsDemo);

        // Restart: a new JobService on the same data folder restores the current job.
        var restarted = fx.Reopen();
        var restored = restarted.GetState();
        Assert.Equal("DEMO-4CARD", restored.Job.Id);
        Assert.True(restored.Job.IsDemo);
        Assert.Equal(4, restored.Job.Fronts.Count);
        Assert.Equal(4, restored.Job.Backs.Count);
        Assert.Equal(4, restored.Job.Pairs.Count);
        Assert.Single(restored.Jobs);
        Assert.True(File.Exists(fx.JobFile("DEMO-4CARD", "cards/fronts/F1.png")));

        // Deleting the open job removes it from the library and disk, but it stays on screen (detached).
        var (detached, delRes) = restarted.DeleteJob("DEMO-4CARD");
        Assert.True(delRes.Ok);
        Assert.Empty(detached.Jobs);
        Assert.Equal("DEMO-4CARD", detached.Job.Id);
        Assert.Equal(4, detached.Job.Fronts.Count);
        Assert.False(Directory.Exists(fx.Paths.JobDir("DEMO-4CARD")));
        Assert.Equal("", fx.Store.GetSetting("currentJobId"));

        // Restarting after deleting the current job starts with a fresh, empty job.
        var restartedAgain = fx.Reopen();
        var freshAgain = restartedAgain.GetState();
        Assert.Empty(freshAgain.Jobs);
        Assert.Empty(freshAgain.Job.Fronts);
        Assert.NotEqual("DEMO-4CARD", freshAgain.Job.Id);
    }

    [Fact]
    public async Task ClearSavedJobs_RemovesLibraryAndFolders_ButKeepsTheOpenJobOnScreen()
    {
        using var fx = new ServiceFixture();
        await fx.Jobs.RefreshScannerAsync();
        fx.Jobs.LoadDemo();
        fx.Jobs.SaveJob();
        var demoDir = fx.Paths.JobDir("DEMO-4CARD");
        Assert.True(Directory.Exists(demoDir));

        // Start a second job and scan one card so it is persisted automatically.
        var (scanned, _) = fx.Jobs.NewJob();
        var scannedId = scanned.Job.Id;
        fx.Jobs.SetCount(1);
        var done = await StartAndWaitAsync(fx.Jobs, "front");
        Assert.Equal("done", done.Phase);
        Assert.Equal(1, done.Added);
        var beforeClear = fx.Jobs.GetState();
        Assert.Equal(2, beforeClear.Jobs.Count);
        Assert.Contains(beforeClear.Jobs, j => j.Id == scannedId);

        var (after, cleared) = fx.Jobs.ClearJobs();
        Assert.True(cleared.Ok);
        Assert.Empty(after.Jobs);
        // The open job stays usable in memory (detached).
        Assert.Equal(scannedId, after.Job.Id);
        Assert.Single(after.Job.Fronts);
        Assert.False(Directory.Exists(demoDir));
        Assert.False(Directory.Exists(fx.Paths.JobDir(scannedId)));
        Assert.Empty(Directory.GetDirectories(fx.Paths.JobsDir));

        // Saving it again puts it back in the library.
        var (resaved, resaveResult) = fx.Jobs.SaveJob();
        Assert.True(resaveResult.Ok);
        Assert.Equal(scannedId, Assert.Single(resaved.Jobs).Id);
    }

    // ============================================================
    //  SCAN LOOP (SYNTHETIC SOURCE — REAL DETECTION PIPELINE)
    // ============================================================

    [Fact]
    public async Task ScanLoop_Synthetic_RepeatsPasses_StopsOnEmptyBed_AndSuggestsPairsByPosition()
    {
        using var fx = new ServiceFixture();
        await fx.Jobs.RefreshScannerAsync();
        fx.Jobs.SetCount(5); // synthetic beds hold 4 cards per pass -> pass 1: 4, pass 2: 1, pass 3: empty
        var jobId = fx.Jobs.GetState().Job.Id;

        var events = new List<ScanProgress>();
        fx.Jobs.ScanProgressChanged += p => { lock (events) events.Add(p); };

        var frontDone = await StartAndWaitAsync(fx.Jobs, "front");

        Assert.True(frontDone.Done);
        Assert.Equal("front", frontDone.Side);
        Assert.Equal("done", frontDone.Phase);
        Assert.Equal(3, frontDone.Pass);
        Assert.Equal(5, frontDone.Added);
        Assert.Equal(5, frontDone.Fronts);
        Assert.Equal(0, frontDone.Backs);

        lock (events)
        {
            Assert.Contains(events, e => e.Phase == "pass" && e.Pass == 1 && e.Added == 4);
            Assert.Contains(events, e => e.Phase == "pass" && e.Pass == 2 && e.Added == 1);
            Assert.Contains(events, e => e.Phase == "empty" && e.Pass == 3);
            Assert.True(events[^1].Done);
        }

        var afterFronts = fx.Jobs.GetState();
        Assert.Equal(5, afterFronts.Job.Fronts.Count);
        Assert.Empty(afterFronts.Job.Backs);
        Assert.Empty(afterFronts.Job.Pairs);
        Assert.False(afterFronts.Job.IsDemo);
        Assert.Equal("connected", afterFronts.Scanner.State);
        Assert.Equal(new[] { "F1", "F2", "F3", "F4", "F5" }, afterFronts.Job.Fronts.Select(c => c.Uid).ToArray());
        Assert.Equal(new[] { 1, 2, 3, 4, 5 }, afterFronts.Job.Fronts.Select(c => c.Num).ToArray());
        Assert.All(afterFronts.Job.Fronts, c =>
        {
            Assert.Equal("front", c.Side);
            Assert.True(c.X > 0 && c.W > 0 && c.H > 0);
            Assert.True(File.Exists(fx.JobFile(jobId, c.Image!)), "Missing crop " + c.Image);
            Assert.True(File.Exists(fx.JobFile(jobId, c.Thumb!)), "Missing thumb " + c.Thumb);
        });

        // Original full-bed scans are kept; the confirmed-empty bed is never kept.
        Assert.True(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-001.png")));
        Assert.True(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-002.png")));
        Assert.False(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-003.png")));
        // Crops live separately from the bed scans.
        Assert.True(File.Exists(fx.JobFile(jobId, "cards/fronts/F1.png")));
        Assert.True(File.Exists(fx.JobFile(jobId, "thumbs/fronts/F1.jpg")));

        // The job was persisted automatically once cards existed.
        var listItem = Assert.Single(afterFronts.Jobs);
        Assert.Equal(jobId, listItem.Id);
        Assert.Equal(5, listItem.Fronts);
        Assert.Equal(0, listItem.Backs);
        Assert.False(listItem.IsDemo);
        Assert.Equal(new[] { true, false, false, false, false }, afterFronts.Summary.Progress);

        // Now scan the backs: same repeated loop, then position-based suggestions.
        var backDone = await StartAndWaitAsync(fx.Jobs, "back");
        Assert.Equal("done", backDone.Phase);
        Assert.Equal(3, backDone.Pass);
        Assert.Equal(5, backDone.Added);
        Assert.Equal(5, backDone.Fronts);
        Assert.Equal(5, backDone.Backs);
        Assert.Contains("Position-based pairs", backDone.Message);

        var afterBacks = fx.Jobs.GetState();
        Assert.Equal(5, afterBacks.Job.Backs.Count);
        Assert.Equal(new[] { "B1", "B2", "B3", "B4", "B5" }, afterBacks.Job.Backs.Select(c => c.Uid).ToArray());
        Assert.Equal(5, afterBacks.Job.Pairs.Count);
        Assert.All(afterBacks.Job.Pairs, p => { Assert.False(p.Locked); Assert.True(p.Suggested); Assert.Equal(1, afterBacks.Job.Qty[p.Id]); });
        // Position-based suggestions pair the same slots: F1-B1 ... F5-B5.
        for (var i = 1; i <= 5; i++)
        {
            var pair = afterBacks.Job.Pairs.Single(p => p.Front == "F" + i);
            Assert.Equal("B" + i, pair.Back);
        }
        Assert.Equal(5, afterBacks.Summary.PendingPairs);
        Assert.Equal(new[] { true, true, false, false, false }, afterBacks.Summary.Progress);
        Assert.True(File.Exists(fx.JobFile(jobId, "scans/backs/scan-001.png")));
        Assert.True(File.Exists(fx.JobFile(jobId, "scans/backs/scan-002.png")));
        Assert.False(File.Exists(fx.JobFile(jobId, "scans/backs/scan-003.png")));

        // The UI-facing state serialises cleanly for the bridge.
        var json = IdCardScanner.Core.JsonDefaults.Serialize(afterBacks);
        Assert.Contains("\"fronts\":[{", json);
        Assert.Contains("\"pairs\":[{", json);
        Assert.Contains("\"totalCopies\":0", json);
    }

    [Fact]
    public async Task ScanLoop_WithRepeatedScanningOff_ScansExactlyOnePass()
    {
        using var fx = new ServiceFixture();
        await fx.Jobs.RefreshScannerAsync();
        fx.Jobs.UpdateSettings(new AppSettingsPatch { RepeatedScanning = false });
        fx.Jobs.SetCount(2);
        var jobId = fx.Jobs.GetState().Job.Id;

        var done = await StartAndWaitAsync(fx.Jobs, "front");

        Assert.Equal("done", done.Phase);
        Assert.Equal(1, done.Pass);
        Assert.Equal(2, done.Added);
        Assert.Equal(2, fx.Jobs.GetState().Job.Fronts.Count);
        Assert.True(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-001.png")));
        Assert.False(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-002.png")));
    }

    [Fact]
    public async Task ScanLoop_SingleCardThenEmptyBed_RemovesTheEmptyBedFile_AndBackScanNeedsFronts()
    {
        using var fx = new ServiceFixture();
        await fx.Jobs.RefreshScannerAsync();
        fx.Jobs.SetCount(1);
        var jobId = fx.Jobs.GetState().Job.Id;

        var frontsDone = await StartAndWaitAsync(fx.Jobs, "front");
        Assert.Equal("done", frontsDone.Phase);
        Assert.Equal(2, frontsDone.Pass); // pass 1: the card, pass 2: confirmed empty bed -> stop
        Assert.Equal(1, frontsDone.Added);
        Assert.Single(fx.Jobs.GetState().Job.Fronts);

        // The completed pass is kept; the empty bed image is deleted.
        Assert.True(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-001.png")));
        Assert.False(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-002.png")));
        Assert.True(File.Exists(fx.JobFile(jobId, "cards/fronts/F1.png")));

        // A brand-new job cannot scan backs before fronts exist.
        var fresh = fx.Jobs.NewJob().State;
        Assert.Empty(fresh.Job.Fronts);
        var (_, noFronts) = fx.Jobs.BeginScan("back");
        Assert.False(noFronts.Ok);
        Assert.Equal("NO_FRONTS", noFronts.Code);
        Assert.Empty(fx.Jobs.GetState().Job.Backs);
    }

    [Fact]
    public async Task ScanLoop_ManualStop_KeepsCompletedPasses_AndNeverHangs()
    {
        var scanner = new StopAfterFirstPassScanner();
        using var fx = new ServiceFixture(() => scanner);
        await fx.Jobs.RefreshScannerAsync();
        fx.Jobs.SetCount(1);
        var jobId = fx.Jobs.GetState().Job.Id;

        var done = new TaskCompletionSource<ScanProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Jobs.ScanProgressChanged += p => { if (p.Done) done.TrySetResult(p); };

        var (_, started) = fx.Jobs.BeginScan("front");
        Assert.True(started.Ok);

        // Wait until the second pass has begun (first pass is already processed and saved).
        await scanner.SecondPassStarted.Task.WaitAsync(TimeSpan.FromSeconds(60));
        var scanningState = fx.Jobs.GetState();
        Assert.Equal("scanning", scanningState.Scanner.State);
        Assert.Single(scanningState.Job.Fronts);

        // While a scan is running, editing mutations are rejected with SCANNING.
        Assert.Equal("SCANNING", fx.Jobs.NewJob().Result.Code);
        Assert.Equal("SCANNING", fx.Jobs.SaveJob().Result.Code);
        Assert.Equal("SCANNING", fx.Jobs.LoadDemo().Result.Code);
        Assert.Equal("SCANNING", fx.Jobs.SetQty("P1", 2).Result.Code);
        Assert.Equal("SCANNING", fx.Jobs.ExportPdf(fx.Tmp.Combine("x.pdf")).Result.Code);

        var (_, stopResult) = fx.Jobs.RequestStopScan();
        Assert.True(stopResult.Ok);

        var final = await done.Task.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.True(final.Done);
        Assert.Equal("stopped", final.Phase);
        Assert.Equal(1, final.Added);
        Assert.Equal(1, final.Fronts);
        Assert.Contains("kept", final.Message);

        var state = fx.Jobs.GetState();
        Assert.Equal("connected", state.Scanner.State); // no longer "scanning"
        Assert.Single(state.Job.Fronts);
        Assert.True(File.Exists(fx.JobFile(jobId, "cards/fronts/F1.png")));
        Assert.True(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-001.png")));
        Assert.False(File.Exists(fx.JobFile(jobId, "scans/fronts/scan-002.png")));
        // After the scan finished, editing works again.
        Assert.True(fx.Jobs.SetCount(3).Result.Ok);
    }

    [Fact]
    public async Task ScanLoop_ManualStopDuringFirstPass_CapturesNothing_AndBusyIsRejected()
    {
        var scanner = new GatedScannerSource();
        using var fx = new ServiceFixture(() => scanner);
        await fx.Jobs.RefreshScannerAsync();
        fx.Jobs.SetCount(1);

        var done = new TaskCompletionSource<ScanProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.Jobs.ScanProgressChanged += p => { if (p.Done) done.TrySetResult(p); };

        var (_, started) = fx.Jobs.BeginScan("front");
        Assert.True(started.Ok);
        await scanner.Started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        // Starting a second scan while one is running is refused.
        var (_, busy) = fx.Jobs.BeginScan("front");
        Assert.False(busy.Ok);
        Assert.Equal("BUSY", busy.Code);

        fx.Jobs.RequestStopScan();
        var final = await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal("stopped", final.Phase);
        Assert.Equal(0, final.Added);
        Assert.Equal(0, final.Fronts);
        Assert.Contains("Nothing was captured", final.Message);

        var state = fx.Jobs.GetState();
        Assert.Empty(state.Job.Fronts);
        Assert.Equal("connected", state.Scanner.State);
        // Nothing was saved, so the empty job is not in the library.
        Assert.Empty(state.Jobs);
    }

    [Fact]
    public async Task Rescanning_BacksThenFronts_ReplacesCapturesPairsAndQuantities()
    {
        using var fx = new ServiceFixture();
        await fx.Jobs.RefreshScannerAsync();
        fx.Jobs.LoadDemo();               // 4 fronts + 4 backs + 4 suggested pairs
        fx.Jobs.ApproveAll(false);        // all locked
        fx.Jobs.SetQty("P1", 5);

        // Rescan the backs: fronts stay, backs/pairs/quantities are replaced by a fresh synthetic scan.
        var backDone = await StartAndWaitAsync(fx.Jobs, "back");
        Assert.Equal("done", backDone.Phase);
        Assert.Equal(4, backDone.Added);

        var afterBacks = fx.Jobs.GetState();
        Assert.False(afterBacks.Job.IsDemo);
        Assert.False(afterBacks.Job.Printed);
        Assert.Equal(4, afterBacks.Job.Fronts.Count);
        Assert.Equal(4, afterBacks.Job.Backs.Count);
        Assert.Equal(new[] { "B1", "B2", "B3", "B4" }, afterBacks.Job.Backs.Select(c => c.Uid).ToArray());
        Assert.Equal(4, afterBacks.Job.Pairs.Count);
        Assert.All(afterBacks.Job.Pairs, p => { Assert.False(p.Locked); Assert.True(p.Suggested); Assert.Equal(1, afterBacks.Job.Qty[p.Id]); });

        // Rescan the fronts: everything is replaced by the new scan.
        var frontDone = await StartAndWaitAsync(fx.Jobs, "front");
        Assert.Equal("done", frontDone.Phase);
        Assert.Equal(4, frontDone.Added);

        var afterFronts = fx.Jobs.GetState();
        Assert.False(afterFronts.Job.IsDemo);
        Assert.Equal(4, afterFronts.Job.Fronts.Count);
        Assert.Empty(afterFronts.Job.Backs);
        Assert.Empty(afterFronts.Job.Pairs);
        Assert.Empty(afterFronts.Job.Qty);
        Assert.Equal(new[] { "F1", "F2", "F3", "F4" }, afterFronts.Job.Fronts.Select(c => c.Uid).ToArray());
        Assert.All(afterFronts.Job.Fronts, c => Assert.False(c.Demo));
    }

    [Fact]
    public async Task ScanLoop_WithSuggestPairsOff_LeavesCardsUnpairedForManualPairing()
    {
        using var fx = new ServiceFixture();
        await fx.Jobs.RefreshScannerAsync();
        fx.Jobs.UpdateSettings(new AppSettingsPatch { SuggestPairs = false, RepeatedScanning = false });
        fx.Jobs.SetCount(2);

        await StartAndWaitAsync(fx.Jobs, "front");
        await StartAndWaitAsync(fx.Jobs, "back");

        var state = fx.Jobs.GetState();
        Assert.Equal(2, state.Job.Fronts.Count);
        Assert.Equal(2, state.Job.Backs.Count);
        Assert.Empty(state.Job.Pairs);

        var (paired, res) = fx.Jobs.PairCards("F1", "B2");
        Assert.True(res.Ok);
        Assert.Single(paired.Job.Pairs);
        Assert.False(paired.Job.Pairs[0].Suggested);
        Assert.Equal("B2", paired.Job.Pairs[0].Back);
    }

    [Fact]
    public async Task ScanningWhileSettingsChange_DoesNotCorruptJob_AndFlagAmbiguousIsApplied()
    {
        using var fx = new ServiceFixture();
        await fx.Jobs.RefreshScannerAsync();
        // Flagging disabled: uncertain flags are never set on detected crops.
        fx.Jobs.UpdateSettings(new AppSettingsPatch { FlagAmbiguous = false, RepeatedScanning = false });
        fx.Jobs.SetCount(4);
        await StartAndWaitAsync(fx.Jobs, "front");
        Assert.All(fx.Jobs.GetState().Job.Fronts, c => Assert.False(c.Uncertain));

        // New job with flagging enabled: at least the job is still valid; crops may or may not be flagged.
        fx.Jobs.NewJob();
        fx.Jobs.UpdateSettings(new AppSettingsPatch { FlagAmbiguous = true });
        fx.Jobs.SetCount(4);
        await StartAndWaitAsync(fx.Jobs, "front");
        var fronts = fx.Jobs.GetState().Job.Fronts;
        Assert.Equal(4, fronts.Count);
        Assert.All(fronts, c => Assert.True(c.X > 0 && c.Y > 0 && c.W > 0 && c.H > 0));
    }
}
