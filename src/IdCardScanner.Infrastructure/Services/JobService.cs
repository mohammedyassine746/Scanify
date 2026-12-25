using IdCardScanner.Core.Contracts;
using IdCardScanner.Core.Layout;
using IdCardScanner.Core.Models;
using IdCardScanner.Core.Pairing;
using IdCardScanner.Core.Workflow;
using IdCardScanner.Infrastructure.Export;
using IdCardScanner.Infrastructure.Imaging;
using IdCardScanner.Infrastructure.Persistence;
using IdCardScanner.Infrastructure.Scanner;

namespace IdCardScanner.Infrastructure.Services;

/// <summary>
/// Application service behind the WebView bridge. Owns the current job, the local
/// SQLite library, the job folders, the scan loop and the PDF export. Every rule
/// (pairing, locking, quantities, counts) is enforced here through JobWorkflow, so
/// the UI can never bypass a guard by sending a crafted message.
/// </summary>
public sealed class JobService
{
    private readonly AppPaths _paths;
    private readonly SqliteStore _store;
    private readonly AppSettingsService _settings;
    private readonly IScannerSource _scanner;
    private readonly object _gate = new();

    private Job _current;
    /// <summary>True once the current job has been written to the library.</summary>
    private bool _currentPersisted;
    /// <summary>True after the current job was removed from the library (delete / clear): keep it in memory only.</summary>
    private bool _detached;

    private ScannerStatus _scannerStatus = new()
    {
        Available = false,
        State = "unavailable",
        Message = "Scanner status has not been checked yet."
    };

    private CancellationTokenSource? _scanCts;
    private bool _scanning;
    private string _scanSide = "front";

    public event Action<ScanProgress>? ScanProgressChanged;

    public JobService(AppPaths paths, SqliteStore store, AppSettingsService settings, IScannerSource scanner)
    {
        _paths = paths;
        _store = store;
        _settings = settings;
        _scanner = scanner;
        _current = CreateFreshJobLocked();
        RestoreCurrentJobLocked();
    }

    public string DataRoot => _paths.Root;
    public string ScannerDriverName => _scanner.DriverName;
    public bool ScannerIsSynthetic => _scanner.IsSynthetic;

    // ============================================================
    //  STATE
    // ============================================================

    private Job CreateFreshJobLocked()
    {
        var job = JobWorkflow.CreateNew();
        job.Layout = _settings.Current.DefaultLayout;
        return job;
    }

    private void RestoreCurrentJobLocked()
    {
        try
        {
            var id = _store.GetSetting("currentJobId");
            if (string.IsNullOrWhiteSpace(id)) return;
            var job = _store.GetJob(id);
            if (job == null) return;
            JobWorkflow.CleanPairs(job);
            if (job.IsDemo) EnsureDemoFiles(job);
            _current = job;
            _currentPersisted = true;
            _detached = false;
        }
        catch
        {
            // A corrupt current-job pointer must never stop the app from starting.
        }
    }

    private void EnsureDemoFiles(Job job)
    {
        var dir = _paths.JobDir(job.Id);
        var missing = job.Fronts.Concat(job.Backs).Any(c => string.IsNullOrEmpty(c.Image) || !File.Exists(Path.Combine(dir, c.Image)));
        if (!missing) return;
        // Demo images are generated fixtures: recreate them if the folder was removed by hand.
        var fresh = DemoFixture.Create(dir, job.Layout, job.CreatedAt, job.UpdatedAt);
        job.Fronts = fresh.Fronts;
        job.Backs = fresh.Backs;
        job.Pairs = fresh.Pairs;
        job.Qty = fresh.Qty;
    }

    public AppState GetState()
    {
        lock (_gate) return BuildStateLocked();
    }

    private AppState BuildStateLocked()
    {
        var job = _current.Clone();
        var settings = _settings.Current;
        var plan = PrintPlanner.Build(job, settings.CutGuides);
        var summary = JobWorkflow.Summarize(job, plan.TotalCopies);
        var scanner = CloneScannerStatus(_scannerStatus);
        if (_scanning) scanner.State = "scanning";
        return new AppState
        {
            Job = job,
            Summary = summary,
            Plan = plan,
            Settings = settings,
            Scanner = scanner,
            Jobs = ListJobsLocked(),
            DataRoot = _paths.Root
        };
    }

    private static ScannerStatus CloneScannerStatus(ScannerStatus s) => new()
    {
        Available = s.Available,
        State = s.State,
        Devices = s.Devices.Select(d => new ScannerDevice { Id = d.Id, Name = d.Name }).ToList(),
        SelectedDeviceId = s.SelectedDeviceId,
        Message = s.Message,
        Resolutions = new List<int>(s.Resolutions),
        ColorModes = new List<string>(s.ColorModes),
        BedWidthMm = s.BedWidthMm,
        BedHeightMm = s.BedHeightMm,
        Synthetic = s.Synthetic,
        PendingHardwareValidation = s.PendingHardwareValidation
    };

    private List<JobListItem> ListJobsLocked()
    {
        var list = new List<JobListItem>();
        foreach (var job in _store.ListJobs())
        {
            var locked = job.Pairs.Count(p => p.Locked);
            var approved = job.Fronts.Count > 0 && job.Backs.Count > 0 && job.Pairs.Count > 0 && locked == job.Pairs.Count;
            list.Add(new JobListItem
            {
                Id = job.Id,
                ExpectedCount = job.Count,
                Fronts = job.Fronts.Count,
                Backs = job.Backs.Count,
                Pairs = job.Pairs.Count,
                LockedPairs = locked,
                TotalCopies = JobWorkflow.ApprovedTotal(job),
                IsDemo = job.IsDemo,
                Approved = approved,
                Printed = job.Printed,
                HasExport = !string.IsNullOrEmpty(job.ExportedPdf),
                CreatedAt = job.CreatedAt,
                UpdatedAt = job.UpdatedAt
            });
        }
        return list;
    }

    /// <summary>Writes the current job to SQLite when it is (or should be) part of the library.</summary>
    private void PersistIfNeededLocked()
    {
        if (_detached) return;
        if (!_currentPersisted && !_current.HasScans && !_current.IsDemo) return;
        try
        {
            _store.UpsertJob(_current);
            _store.SetSetting("currentJobId", _current.Id);
            _currentPersisted = true;
            _detached = false;
        }
        catch
        {
            // Storage failures must not crash a scan; the in-memory job stays usable.
        }
    }

    // ============================================================
    //  JOB LIFECYCLE
    // ============================================================

    public (AppState State, OperationResult Result) NewJob()
    {
        lock (_gate)
        {
            if (_scanning) return (BuildStateLocked(), OperationResult.Warn("Stop the running scan before starting a new job.", "SCANNING"));
            _current = CreateFreshJobLocked();
            _currentPersisted = false;
            _detached = false;
            _store.SetSetting("currentJobId", "");
            return (BuildStateLocked(), OperationResult.Success("New job " + _current.Id + " created."));
        }
    }

    public (AppState State, OperationResult Result) LoadDemo()
    {
        lock (_gate)
        {
            if (_scanning) return (BuildStateLocked(), OperationResult.Warn("Stop the running scan before loading the example.", "SCANNING"));
            var jobDir = _paths.JobDir(DemoFixture.DemoJobId);
            if (Directory.Exists(jobDir))
            {
                try { Directory.Delete(jobDir, recursive: true); } catch { /* files may be open; the fixture overwrites them anyway */ }
            }
            var job = DemoFixture.Create(jobDir, _settings.Current.DefaultLayout);
            _current = job;
            _currentPersisted = true;
            _detached = false;
            _store.UpsertJob(job);
            _store.SetSetting("currentJobId", job.Id);
            return (BuildStateLocked(), OperationResult.Success("Example loaded: 4 fictional cards. The backs are shuffled — match each back to its front.", "info"));
        }
    }

    public (AppState State, OperationResult Result) SaveJob()
    {
        lock (_gate)
        {
            if (!_current.HasScans && !_current.IsDemo)
                return (BuildStateLocked(), OperationResult.Warn("Scan at least one card before saving the job.", "EMPTY_JOB"));
            if (_scanning)
                return (BuildStateLocked(), OperationResult.Warn("Stop the running scan before saving.", "SCANNING"));
            // A demo job deleted from the library loses its folder; recreate the fixture files
            // before saving it again so its images never point at missing files.
            if (_current.IsDemo) EnsureDemoFiles(_current);
            JobWorkflow.Touch(_current);
            _detached = false;
            _currentPersisted = true;
            _store.UpsertJob(_current);
            _store.SetSetting("currentJobId", _current.Id);
            return (BuildStateLocked(), OperationResult.Success("Job " + _current.Id + " saved on this PC."));
        }
    }

    public (AppState State, OperationResult Result) OpenJob(string id)
    {
        lock (_gate)
        {
            if (_scanning) return (BuildStateLocked(), OperationResult.Warn("Stop the running scan before opening another job.", "SCANNING"));
            if (string.IsNullOrWhiteSpace(id)) return (BuildStateLocked(), OperationResult.Error("No job id was provided.", "BAD_REQUEST"));
            var job = _store.GetJob(id);
            if (job == null) return (BuildStateLocked(), OperationResult.Error("That saved job could not be found.", "NOT_FOUND"));
            JobWorkflow.CleanPairs(job);
            if (job.IsDemo) EnsureDemoFiles(job);
            _current = job;
            _currentPersisted = true;
            _detached = false;
            _store.SetSetting("currentJobId", job.Id);
            var opened = job.Pairs.Count > 0 && job.Backs.Count > 0;
            return (BuildStateLocked(), OperationResult.Success("Saved job " + job.Id + " reopened." + (opened ? " Review the pairs and continue." : "")));
        }
    }

    public (AppState State, OperationResult Result) DeleteJob(string id)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(id)) return (BuildStateLocked(), OperationResult.Error("No job id was provided.", "BAD_REQUEST"));
            _store.DeleteJob(id);
            TryDeleteJobFolder(id);
            if (string.Equals(_current.Id, id, StringComparison.Ordinal))
            {
                // The open job stays on screen but is no longer in the library until saved again.
                _detached = true;
                _currentPersisted = false;
                _store.SetSetting("currentJobId", "");
            }
            return (BuildStateLocked(), OperationResult.Success("Saved job " + id + " deleted.", "info"));
        }
    }

    public (AppState State, OperationResult Result) ClearJobs()
    {
        lock (_gate)
        {
            var count = _store.CountJobs();
            _store.ClearJobs();
            foreach (var dir in SafeJobDirectories())
            {
                try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
            }
            if (!_detached && _currentPersisted)
            {
                // The open job stays usable in memory; it is no longer in the library.
                _detached = true;
                _currentPersisted = false;
            }
            _store.SetSetting("currentJobId", "");
            return (BuildStateLocked(), OperationResult.Success(count > 0 ? "Saved job library cleared." : "There are no saved jobs to clear.", "info"));
        }
    }

    private List<string> SafeJobDirectories()
    {
        var list = new List<string>();
        if (!Directory.Exists(_paths.JobsDir)) return list;
        foreach (var dir in Directory.EnumerateDirectories(_paths.JobsDir))
        {
            var name = Path.GetFileName(dir);
            try
            {
                AppPaths.SafeJobFolder(name);
                list.Add(dir);
            }
            catch { /* ignore unexpected folders that are not ours */ }
        }
        return list;
    }

    private void TryDeleteJobFolder(string id)
    {
        try
        {
            var dir = _paths.JobDir(id);
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
        catch { /* the database row is gone; a locked file can be cleaned up later */ }
    }

    // ============================================================
    //  WORKFLOW MUTATIONS
    // ============================================================

    private (AppState State, OperationResult Result) Mutate(Func<Job, OperationResult> action)
    {
        lock (_gate)
        {
            if (_scanning)
                return (BuildStateLocked(), OperationResult.Warn("A scan is running. Stop it before editing the job.", "SCANNING"));
            var result = action(_current);
            if (result.Ok) JobWorkflow.Touch(_current);
            PersistIfNeededLocked();
            return (BuildStateLocked(), result);
        }
    }

    public (AppState State, OperationResult Result) SetCount(int count) =>
        Mutate(job => JobWorkflow.SetCount(job, count));

    public (AppState State, OperationResult Result) PairCards(string frontUid, string backUid) =>
        Mutate(job => JobWorkflow.PairCards(job, frontUid, backUid));

    public (AppState State, OperationResult Result) Unpair(string pairId) =>
        Mutate(job => JobWorkflow.Unpair(job, pairId));

    public (AppState State, OperationResult Result) ApprovePair(string pairId) =>
        Mutate(job => JobWorkflow.ApprovePair(job, pairId));

    public (AppState State, OperationResult Result) UnlockPair(string pairId) =>
        Mutate(job => JobWorkflow.UnlockPair(job, pairId));

    public (AppState State, OperationResult Result) ChangePairSide(string pairId, string side, string uid) =>
        Mutate(job => JobWorkflow.ChangePairSide(job, pairId, side, uid));

    public (AppState State, OperationResult Result) ApproveAll(bool allowUnpaired) =>
        Mutate(job => JobWorkflow.ApproveAll(job, allowUnpaired));

    public (AppState State, OperationResult Result) SetQty(string pairId, double value) =>
        Mutate(job => JobWorkflow.SetQty(job, pairId, value));

    public (AppState State, OperationResult Result) SetLayout(int layout)
    {
        var res = Mutate(job => JobWorkflow.SetLayout(job, layout));
        if (res.Result.Ok)
        {
            _settings.Update(new AppSettingsPatch { DefaultLayout = JobWorkflow.Layouts.Contains(layout) ? layout : 10 });
            lock (_gate) res.State.Settings = _settings.Current;
        }
        return res;
    }

    public (AppState State, OperationResult Result) RotateCard(string side, string uid, int delta)
    {
        if (delta is not (-90 or 90 or 180))
            return (GetState(), OperationResult.Error("Rotation must be -90, 90 or 180 degrees.", "BAD_REQUEST"));
        return Mutate(job => JobWorkflow.RotateCard(job, side, uid, delta));
    }

    public (AppState State, OperationResult Result) DeleteCard(string side, string uid)
    {
        string? image = null, thumb = null;
        var res = Mutate(job =>
        {
            var card = JobWorkflow.FindCard(job, side, uid);
            if (card != null) { image = card.Image; thumb = card.Thumb; }
            return JobWorkflow.DeleteCard(job, side, uid);
        });
        if (res.Result.Ok)
        {
            // Remove the crop files of the deleted card (best effort; the bed scans are kept).
            TryDeleteJobFile(res.State.Job.Id, image);
            TryDeleteJobFile(res.State.Job.Id, thumb);
        }
        return res;
    }

    private void TryDeleteJobFile(string jobId, string? relative)
    {
        try
        {
            if (string.IsNullOrEmpty(relative)) return;
            var full = PdfExporter.ResolveInsideJob(_paths.JobDir(jobId), relative!);
            if (full != null && File.Exists(full)) File.Delete(full);
        }
        catch { /* best effort */ }
    }

    // ============================================================
    //  SETTINGS
    // ============================================================

    public (AppState State, OperationResult Result) UpdateSettings(AppSettingsPatch patch)
    {
        lock (_gate)
        {
            var updated = _settings.Update(patch);
            // Keep the open job's layout in sync when the default layout changes.
            if (patch.DefaultLayout.HasValue && !_scanning)
            {
                _current.Layout = updated.DefaultLayout;
                JobWorkflow.Touch(_current);
                PersistIfNeededLocked();
            }
            return (BuildStateLocked(), OperationResult.Success());
        }
    }

    // ============================================================
    //  PDF EXPORT
    // ============================================================

    /// <summary>
    /// Exports the current batch to a real PDF at outputPath. The caller (host) is
    /// responsible for choosing outputPath via the Save dialog; when null, a path
    /// inside the job's exports folder is generated. Never auto-prints.
    /// </summary>
    public (AppState State, OperationResult Result, ExportResult? Export) ExportPdf(string? outputPath)
    {
        lock (_gate)
        {
            if (_scanning) return (BuildStateLocked(), OperationResult.Warn("Stop the running scan before exporting.", "SCANNING"), null);
            var locked = _current.Pairs.Count(p => p.Locked);
            if (locked == 0)
                return (BuildStateLocked(), OperationResult.Warn("Approve at least one pair before exporting.", "NO_APPROVED_PAIRS"), null);
            var plan = PrintPlanner.Build(_current, _settings.Current.CutGuides);
            if (plan.TotalCopies <= 0)
                return (BuildStateLocked(), OperationResult.Warn("Nothing to export — every approved card is set to 0 copies. Raise a quantity first.", "NOTHING_TO_EXPORT"), null);

            var jobDir = _paths.JobDir(_current.Id);
            Directory.CreateDirectory(jobDir);
            var path = outputPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                var exportsDir = _paths.JobExportsDir(_current.Id);
                Directory.CreateDirectory(exportsDir);
                path = Path.Combine(exportsDir, $"{_current.Id}-{DateTime.Now:yyyyMMdd-HHmmss}.pdf");
            }
            try
            {
                var export = PdfExporter.Export(_current, jobDir, path!, _settings.Current.CutGuides);
                _current.ExportedPdf = export.Path;
                _current.Printed = true;
                JobWorkflow.Touch(_current);
                PersistIfNeededLocked();
                var msg = $"Exported {export.Pages} page(s) · {export.Sheets} sheet(s) · {export.Copies} card copies to {export.FileName}.";
                if (export.Warnings.Count > 0) msg += " " + string.Join(" ", export.Warnings);
                var result = OperationResult.Success(msg, export.Warnings.Count > 0 ? "info" : "success");
                return (BuildStateLocked(), result, export);
            }
            catch (Exception ex)
            {
                return (BuildStateLocked(), OperationResult.Error("The PDF could not be written: " + ex.Message, "EXPORT_FAILED"), null);
            }
        }
    }

    /// <summary>Only the PDF path recorded on the current job can be opened or revealed from the UI.</summary>
    public string? RecordedExportPath()
    {
        lock (_gate)
        {
            var p = _current.ExportedPdf;
            return !string.IsNullOrWhiteSpace(p) && File.Exists(p) ? p : null;
        }
    }

    // ============================================================
    //  SCANNER
    // ============================================================

    /// <summary>Discovers scanners (or the synthetic fixture) and caches the status.</summary>
    public async Task<ScannerStatus> RefreshScannerAsync()
    {
        var settings = _settings.Current;
        ScannerStatus status;
        try
        {
            var discovery = await _scanner.DiscoverAsync(CancellationToken.None).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(discovery.Error))
            {
                status = Unavailable(discovery.Error!, "error");
            }
            else if (discovery.Devices.Count == 0)
            {
                status = Unavailable("No WIA scanner found. Connect your scanner (for example a Canon PIXMA G2470), install its driver and switch it on, then check again.", "unavailable");
            }
            else
            {
                var selected = discovery.Devices.FirstOrDefault(d => string.Equals(d.Id, settings.ScannerDevice, StringComparison.OrdinalIgnoreCase))
                               ?? discovery.Devices[0];
                ScannerCapabilities caps;
                try { caps = await _scanner.GetCapabilitiesAsync(selected.Id, CancellationToken.None).ConfigureAwait(false); }
                catch { caps = new ScannerCapabilities(); }
                status = new ScannerStatus
                {
                    Available = true,
                    State = "connected",
                    Devices = discovery.Devices,
                    SelectedDeviceId = selected.Id,
                    Message = _scanner.IsSynthetic
                        ? "Synthetic test scanner active — synthetic cards only, no hardware."
                        : "Scanner ready: " + selected.Name,
                    Resolutions = caps.Resolutions,
                    ColorModes = caps.ColorModes,
                    BedWidthMm = caps.BedWidthMm,
                    BedHeightMm = caps.BedHeightMm,
                    Synthetic = _scanner.IsSynthetic,
                    PendingHardwareValidation = !_scanner.IsSynthetic
                };
            }
        }
        catch (Exception ex)
        {
            status = Unavailable("Scanner check failed: " + ex.Message, "error");
        }

        lock (_gate)
        {
            // Do not clobber the selected device with a failed refresh.
            _scannerStatus = status;
            return CloneScannerStatus(status);
        }
    }

    private static ScannerStatus Unavailable(string message, string state) => new()
    {
        Available = false,
        State = state,
        Message = message,
        PendingHardwareValidation = true
    };

    /// <summary>
    /// Starts the repeated full-bed scan loop for one side. Returns immediately; progress
    /// is pushed through <see cref="ScanProgressChanged"/> and the loop persists each pass.
    /// Rescanning a side that already has cards replaces that side (fronts rescan also
    /// clears backs/pairs/qty; backs rescan clears backs/pairs/qty).
    /// </summary>
    public (AppState State, OperationResult Result) BeginScan(string side)
    {
        side = side == "back" ? "back" : "front";
        lock (_gate)
        {
            if (_scanning) return (BuildStateLocked(), OperationResult.Warn("A scan is already running.", "BUSY"));
            if (!_scannerStatus.Available)
                return (BuildStateLocked(), OperationResult.Warn(_scannerStatus.Message ?? "No scanner is available.", "NO_SCANNER"));
            if (side == "back" && _current.Fronts.Count == 0)
                return (BuildStateLocked(), OperationResult.Warn("Scan the fronts first.", "NO_FRONTS"));

            var job = _current;
            if (side == "front")
            {
                job.Fronts.Clear();
                job.Backs.Clear();
                job.Pairs.Clear();
                job.Qty.Clear();
            }
            else
            {
                job.Backs.Clear();
                job.Pairs.Clear();
                job.Qty.Clear();
            }
            job.IsDemo = false;
            job.Printed = false;
            job.ExportedPdf = null;
            JobWorkflow.Touch(job);
            PersistIfNeededLocked();

            _scanning = true;
            _scanSide = side;
            _scanCts = new CancellationTokenSource();
            var ct = _scanCts.Token;
            var state = BuildStateLocked();
            _ = Task.Run(() => RunScanLoopAsync(side, ct));
            return (state, OperationResult.Success(null));
        }
    }

    /// <summary>Manual Stop: cancels the loop; cards already captured from completed passes are kept.</summary>
    public (AppState State, OperationResult Result) RequestStopScan()
    {
        lock (_gate)
        {
            if (!_scanning) return (BuildStateLocked(), OperationResult.Info("No scan is running."));
            try { _scanCts?.Cancel(); } catch { }
            return (BuildStateLocked(), OperationResult.Info("Stopping the scan after the current step…"));
        }
    }

    private void Emit(ScanProgress progress)
    {
        try { ScanProgressChanged?.Invoke(progress); } catch { /* a closed window must not break the loop */ }
    }

    private async Task RunScanLoopAsync(string side, CancellationToken ct)
    {
        var settings = _settings.Current;
        var dpi = settings.ScanResolution;
        var maxPasses = settings.RepeatedScanning ? 20 : 1;
        var stoppedByUser = false;
        string? errorMessage = null;
        var pass = 0;
        var totalAdded = 0;

        try
        {
            while (pass < maxPasses)
            {
                ct.ThrowIfCancellationRequested();
                pass++;

                string jobId; int expected; string scansDir; string bedName; string bedPath;
                lock (_gate)
                {
                    jobId = _current.Id;
                    expected = _current.Count;
                    scansDir = Path.Combine(_paths.JobDir(jobId), "scans", side == "back" ? "backs" : "fronts");
                    Directory.CreateDirectory(scansDir);
                    bedName = NextScanFileName(scansDir);
                    bedPath = Path.Combine(scansDir, bedName);
                }

                Emit(new ScanProgress
                {
                    Side = side, Phase = "starting", Pass = pass,
                    Message = side == "front"
                        ? $"Pass {pass} — scanning the full bed for the fronts…"
                        : $"Pass {pass} — scanning the full bed for the backs…",
                    Fronts = CountSide("front"), Backs = CountSide("back")
                });

                await _scanner.AcquireAsync(new ScanRequest
                {
                    Side = side,
                    Resolution = dpi,
                    ColorMode = settings.ColorMode,
                    DeviceId = settings.ScannerDevice,
                    ExpectedCount = expected,
                    SyntheticPass = pass - 1
                }, bedPath, ct).ConfigureAwait(false);

                ct.ThrowIfCancellationRequested();
                Emit(new ScanProgress
                {
                    Side = side, Phase = "processing", Pass = pass,
                    Message = $"Pass {pass} — detecting and cropping cards…",
                    Fronts = CountSide("front"), Backs = CountSide("back")
                });

                var crops = await Task.Run(() => CardDetector.Detect(bedPath, dpi, settings.FlagAmbiguous), ct).ConfigureAwait(false);

                if (crops.Count == 0)
                {
                    // Confirmed empty bed: never save an empty scan as a card and do not keep the blank bed image.
                    TryDeleteFile(bedPath);
                    Emit(new ScanProgress
                    {
                        Side = side, Phase = "empty", Pass = pass,
                        Message = $"Pass {pass} — empty bed confirmed. Stopping automatically.",
                        Fronts = CountSide("front"), Backs = CountSide("back")
                    });
                    break;
                }

                var addedThisPass = 0;
                lock (_gate)
                {
                    var job = _current;
                    var jobDir = _paths.JobDir(job.Id);
                    var sub = side == "back" ? "backs" : "fronts";
                    foreach (var crop in crops)
                    {
                        var uid = NextCardUid(job, side);
                        var rel = $"cards/{sub}/{uid}.png";
                        var thumbRel = $"thumbs/{sub}/{uid}.jpg";
                        var full = Path.Combine(jobDir, rel.Replace('/', Path.DirectorySeparatorChar));
                        CardDetector.SaveCrop(bedPath, crop, dpi, full);
                        Thumbnailer.Create(full, Path.Combine(jobDir, thumbRel.Replace('/', Path.DirectorySeparatorChar)));
                        var card = new Card
                        {
                            Uid = uid,
                            Side = side,
                            Num = 0,
                            Image = rel,
                            Thumb = thumbRel,
                            Rot = 0,
                            Uncertain = crop.Uncertain,
                            X = crop.X, Y = crop.Y, W = crop.W, H = crop.H
                        };
                        if (side == "back") job.Backs.Add(card); else job.Fronts.Add(card);
                        addedThisPass++;
                    }
                    JobWorkflow.Relabel(job);
                    JobWorkflow.Touch(job);
                    job.Printed = false;
                    PersistIfNeededLocked();
                }

                totalAdded += addedThisPass;
                Emit(new ScanProgress
                {
                    Side = side, Phase = "pass", Pass = pass, Detected = crops.Count, Added = addedThisPass,
                    Fronts = CountSide("front"), Backs = CountSide("back"),
                    Message = $"Pass {pass} — {addedThisPass} card(s) detected and cropped.{(settings.RepeatedScanning ? " Place the next cards on the glass, or leave the bed empty to finish." : "")}"
                });

                if (!settings.RepeatedScanning) break;
            }

            if (pass >= maxPasses && settings.RepeatedScanning)
            {
                Emit(new ScanProgress
                {
                    Side = side, Phase = "pass", Pass = pass,
                    Message = $"Reached the safety limit of {maxPasses} passes — scan stopped automatically.",
                    Fronts = CountSide("front"), Backs = CountSide("back")
                });
            }
        }
        catch (OperationCanceledException)
        {
            stoppedByUser = true;
        }
        catch (Exception ex)
        {
            errorMessage = ex.Message;
        }
        finally
        {
            var finalState = FinalizeScan(side, settings, stoppedByUser, errorMessage, pass, totalAdded);
            Emit(finalState);
        }
    }

    private ScanProgress FinalizeScan(string side, AppSettings settings, bool stoppedByUser, string? errorMessage, int pass, int added)
    {
        lock (_gate)
        {
            var job = _current;
            JobWorkflow.CleanPairs(job);
            if (settings.SuggestPairs)
            {
                try { PairingService.ApplySuggestions(job); } catch { /* suggestions are best effort */ }
            }
            JobWorkflow.Touch(job);
            PersistIfNeededLocked();

            _scanning = false;
            _scanSide = "front";
            try { _scanCts?.Dispose(); } catch { }
            _scanCts = null;

            string phase, message;
            if (errorMessage != null)
            {
                phase = "error";
                message = "Scan failed: " + errorMessage;
            }
            else if (stoppedByUser)
            {
                phase = "stopped";
                message = added > 0
                    ? $"Scan stopped manually. {added} card(s) from completed passes were kept."
                    : "Scan stopped manually. Nothing was captured.";
            }
            else
            {
                phase = "done";
                message = side == "front"
                    ? (added > 0
                        ? $"{added} front card(s) captured. Flip the cards in place without rearranging them, then scan the backs."
                        : "No cards were detected on the bed. Place the fronts face-down on the glass and scan again.")
                    : (added > 0
                        ? $"{added} back card(s) captured. Position-based pairs are only suggestions — review and approve every pair."
                        : "No cards were detected on the bed. Place the backs on the glass and scan again.");
                if (side == "back" && added > 0 && job.Fronts.Count != job.Backs.Count)
                    message += $" Front and back counts differ ({job.Fronts.Count} fronts vs {job.Backs.Count} backs).";
            }

            return new ScanProgress
            {
                Side = side,
                Phase = phase,
                Pass = pass,
                Added = added,
                Fronts = job.Fronts.Count,
                Backs = job.Backs.Count,
                Message = message,
                Done = true
            };
        }
    }

    private int CountSide(string side)
    {
        lock (_gate) return side == "back" ? _current.Backs.Count : _current.Fronts.Count;
    }

    private static string NextCardUid(Job job, string side)
    {
        var prefix = side == "back" ? "B" : "F";
        var max = 0;
        foreach (var c in job.Fronts.Concat(job.Backs))
        {
            if (c.Uid.Length > 1 && c.Uid[0] == prefix[0] && int.TryParse(c.Uid[1..], out var n)) max = Math.Max(max, n);
        }
        return prefix + (max + 1);
    }

    private static string NextScanFileName(string scansDir)
    {
        var max = 0;
        foreach (var file in Directory.EnumerateFiles(scansDir, "scan-*.png"))
        {
            var name = Path.GetFileNameWithoutExtension(file);
            if (name.Length > 5 && int.TryParse(name[5..], out var n)) max = Math.Max(max, n);
        }
        return $"scan-{max + 1:000}.png";
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* best effort */ }
    }
}
