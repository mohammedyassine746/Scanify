using IdCardScanner.Core.Models;

namespace IdCardScanner.Core.Contracts;

/// <summary>User-level outcome of a workflow operation (never an exception for expected guards).</summary>
public sealed class OperationResult
{
    public bool Ok { get; set; } = true;
    /// <summary>success | info | warn | error</summary>
    public string Level { get; set; } = "success";
    public string? Message { get; set; }
    /// <summary>Optional machine-readable code, e.g. NEEDS_CONFIRM, LOCKED, COUNT_MISMATCH.</summary>
    public string? Code { get; set; }

    public static OperationResult Success(string? message = null, string level = "success") => new() { Ok = true, Level = level, Message = message };
    public static OperationResult Info(string? message) => new() { Ok = true, Level = "info", Message = message };
    public static OperationResult Warn(string message, string? code = null) => new() { Ok = false, Level = "warn", Message = message, Code = code };
    public static OperationResult Error(string message, string? code = null) => new() { Ok = false, Level = "error", Message = message, Code = code };
}

/// <summary>Derived, read-only facts about a job that the UI uses for badges, guards and the stepper.</summary>
public sealed class JobSummary
{
    public int ExpectedCount { get; set; }
    public int ApprovedPairs { get; set; }
    public int LockedCount { get; set; }
    public int PendingPairs { get; set; }
    public int TotalPairs { get; set; }
    public int UnpairedFronts { get; set; }
    public int UnpairedBacks { get; set; }
    public int ApprovedTotal { get; set; }
    public int Excluded { get; set; }
    public int PagesPerSide { get; set; }
    public int Sheets { get; set; }
    public int ReviewItems { get; set; }
    public int TotalCopies { get; set; }
    public bool CountMismatch { get; set; }
    public bool AllLocked { get; set; }
    public bool HasFronts { get; set; }
    public bool HasBacks { get; set; }
    public bool CanApproveAll { get; set; }
    /// <summary>[fronts, backs, all locked, approved copies > 0, printed]</summary>
    public bool[] Progress { get; set; } = Array.Empty<bool>();
}

public sealed class PrintPlan
{
    public int Layout { get; set; }
    public int PerSheet { get; set; }
    public int Rows { get; set; }
    public int PagesPerSide { get; set; }
    public int Sheets { get; set; }
    public int TotalCopies { get; set; }
    public double PaperW { get; set; }
    public double PaperH { get; set; }
    public double CardW { get; set; }
    public double CardH { get; set; }
    public double GapX { get; set; }
    public double GapY { get; set; }
    public double PadX { get; set; }
    public double PadY { get; set; }
    public bool Fits { get; set; }
    public bool CutGuides { get; set; }
    /// <summary>Dotted cut-guide segments in millimetres (origin = top-left of the A4 sheet). They sit in the gaps only.</summary>
    public List<GuideLine> Guides { get; set; } = new();
    public List<PlanPage> Pages { get; set; } = new();
}

/// <summary>One straight cut-guide segment on the A4 sheet, in millimetres.</summary>
public sealed class GuideLine
{
    public double X1 { get; set; }
    public double Y1 { get; set; }
    public double X2 { get; set; }
    public double Y2 { get; set; }
}

public sealed class PlanPage
{
    /// <summary>front | back</summary>
    public string Side { get; set; } = "front";
    public int SheetIndex { get; set; }
    /// <summary>Zero-based index of this page in the exported PDF (front, back, front, back ...).</summary>
    public int PageIndex { get; set; }
    /// <summary>One entry per grid slot (row-major, 2 columns); null = intentionally empty slot.</summary>
    public List<PlanSlot?> Slots { get; set; } = new();
}

public sealed class PlanSlot
{
    public string PairId { get; set; } = "";
    public int CopyNo { get; set; }
    public string CardUid { get; set; } = "";
    public int CardNum { get; set; }
    /// <summary>Relative image path inside the job folder (e.g. cards/fronts/F1.png).</summary>
    public string? Image { get; set; }
    /// <summary>Relative thumbnail path inside the job folder (e.g. thumbs/fronts/F1.jpg).</summary>
    public string? Thumb { get; set; }
    public string? Label { get; set; }
    public string? Sub { get; set; }
    public bool Demo { get; set; }
    public int Rot { get; set; }
    public bool Uncertain { get; set; }
    public string Side { get; set; } = "front";
}

public sealed class ScannerDevice
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class ScannerStatus
{
    public bool Available { get; set; }
    /// <summary>connected | unavailable | busy | scanning | error</summary>
    public string State { get; set; } = "unavailable";
    public List<ScannerDevice> Devices { get; set; } = new();
    public string SelectedDeviceId { get; set; } = "";
    public string Message { get; set; } = "";
    public List<int> Resolutions { get; set; } = new();
    public List<string> ColorModes { get; set; } = new();
    public double BedWidthMm { get; set; }
    public double BedHeightMm { get; set; }
    /// <summary>True when the synthetic fixture source is active (development / no-hardware testing only).</summary>
    public bool Synthetic { get; set; }
    /// <summary>True until the WIA path has been validated on a real Canon PIXMA G2470.</summary>
    public bool PendingHardwareValidation { get; set; } = true;
}

/// <summary>Persisted application preferences (SQLite settings table, key "app.settings").</summary>
public sealed class AppSettings
{
    public string Theme { get; set; } = "system";
    public int DefaultLayout { get; set; } = 10;
    public string ScannerDevice { get; set; } = "";
    public int ScanResolution { get; set; } = 300;
    /// <summary>grayscale | color</summary>
    public string ColorMode { get; set; } = "grayscale";
    public bool RepeatedScanning { get; set; } = true;
    public bool StopAfterEmpty { get; set; } = true;
    public bool FlagAmbiguous { get; set; } = true;
    public bool SuggestPairs { get; set; } = true;
    public bool CutGuides { get; set; } = true;
}

/// <summary>Partial settings update sent from the UI. Null fields are left unchanged.</summary>
public sealed class AppSettingsPatch
{
    public string? Theme { get; set; }
    public int? DefaultLayout { get; set; }
    public string? ScannerDevice { get; set; }
    public int? ScanResolution { get; set; }
    public string? ColorMode { get; set; }
    public bool? RepeatedScanning { get; set; }
    public bool? StopAfterEmpty { get; set; }
    public bool? FlagAmbiguous { get; set; }
    public bool? SuggestPairs { get; set; }
    public bool? CutGuides { get; set; }
}

/// <summary>Row shown on the Saved Jobs page.</summary>
public sealed class JobListItem
{
    public string Id { get; set; } = "";
    public int ExpectedCount { get; set; }
    public int Fronts { get; set; }
    public int Backs { get; set; }
    public int Pairs { get; set; }
    public int LockedPairs { get; set; }
    public int TotalCopies { get; set; }
    public bool IsDemo { get; set; }
    public bool Approved { get; set; }
    public bool Printed { get; set; }
    public bool HasExport { get; set; }
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
}

/// <summary>Everything the UI needs to render after any state change.</summary>
public sealed class AppState
{
    public Job Job { get; set; } = new();
    public JobSummary Summary { get; set; } = new();
    public PrintPlan Plan { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
    public ScannerStatus Scanner { get; set; } = new();
    public List<JobListItem> Jobs { get; set; } = new();
    /// <summary>Informational display path of the local data root (never used for filesystem access from JS).</summary>
    public string DataRoot { get; set; } = "";
}

/// <summary>Result of one PDF export.</summary>
public sealed class ExportResult
{
    public string Path { get; set; } = "";
    public string FileName { get; set; } = "";
    public int Pages { get; set; }
    public int Sheets { get; set; }
    public int Copies { get; set; }
    public long Bytes { get; set; }
    public List<string> Warnings { get; set; } = new();
}

/// <summary>Progress payload pushed to the WebView as a "scan" event.</summary>
public sealed class ScanProgress
{
    /// <summary>front | back</summary>
    public string Side { get; set; } = "front";
    /// <summary>starting | acquiring | processing | pass | empty | stopping | done | stopped | error</summary>
    public string Phase { get; set; } = "starting";
    public int Pass { get; set; }
    public int Detected { get; set; }
    public int Added { get; set; }
    public int Fronts { get; set; }
    public int Backs { get; set; }
    public string Message { get; set; } = "";
    public bool Done { get; set; }
}
