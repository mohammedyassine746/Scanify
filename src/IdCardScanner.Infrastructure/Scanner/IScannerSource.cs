using IdCardScanner.Core.Contracts;

namespace IdCardScanner.Infrastructure.Scanner;

/// <summary>Parameters for one full-bed acquisition.</summary>
public sealed class ScanRequest
{
    /// <summary>front | back</summary>
    public string Side { get; set; } = "front";
    public int Resolution { get; set; } = 300;
    /// <summary>grayscale | color</summary>
    public string ColorMode { get; set; } = "grayscale";
    public string DeviceId { get; set; } = "";
    /// <summary>Expected physical card count for this job (used only by the synthetic fixture source).</summary>
    public int ExpectedCount { get; set; } = 1;
    /// <summary>Zero-based synthetic pass index (ignored by real WIA acquisition).</summary>
    public int SyntheticPass { get; set; }
}

public sealed class ScannerDiscovery
{
    public List<ScannerDevice> Devices { get; set; } = new();
    public string? Error { get; set; }
}

public sealed class ScannerCapabilities
{
    public List<int> Resolutions { get; set; } = new() { 300 };
    public List<string> ColorModes { get; set; } = new() { "grayscale" };
    public double BedWidthMm { get; set; } = 215.9;
    public double BedHeightMm { get; set; } = 297;
}

/// <summary>
/// Abstraction over the acquisition hardware. The production implementation is
/// <see cref="WiaScannerSource"/>; <see cref="SyntheticScannerSource"/> exists only for
/// development without a scanner (enabled explicitly with SCANIFY_FAKE_SCANNER=1)
/// and always identifies itself as synthetic.
/// </summary>
public interface IScannerSource : IDisposable
{
    bool IsSynthetic { get; }
    string DriverName { get; }
    Task<ScannerDiscovery> DiscoverAsync(CancellationToken ct);
    Task<ScannerCapabilities> GetCapabilitiesAsync(string deviceId, CancellationToken ct);
    /// <summary>Acquires one full-bed image and writes it as a PNG file to outputPath.</summary>
    Task AcquireAsync(ScanRequest request, string outputPath, CancellationToken ct);
}
