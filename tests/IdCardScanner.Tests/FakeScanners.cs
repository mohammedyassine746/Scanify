using IdCardScanner.Core.Contracts;
using IdCardScanner.Infrastructure.Scanner;

namespace IdCardScanner.Tests;

/// <summary>A WIA-like source that finds no devices (used to test the "no scanner" path).</summary>
internal sealed class NoScannerSource : IScannerSource
{
    public bool IsSynthetic => false;
    public string DriverName => "WIA (test stub, no devices)";
    public Task<ScannerDiscovery> DiscoverAsync(CancellationToken ct) => Task.FromResult(new ScannerDiscovery());
    public Task<ScannerCapabilities> GetCapabilitiesAsync(string deviceId, CancellationToken ct) => Task.FromResult(new ScannerCapabilities());
    public Task AcquireAsync(ScanRequest request, string outputPath, CancellationToken ct) =>
        throw new InvalidOperationException("Acquire must never be called without a scanner.");
    public void Dispose() { }
}

/// <summary>A WIA-like source whose discovery fails (driver error path).</summary>
internal sealed class FailingScannerSource : IScannerSource
{
    public bool IsSynthetic => false;
    public string DriverName => "WIA (test stub, failing)";
    public Task<ScannerDiscovery> DiscoverAsync(CancellationToken ct) =>
        Task.FromResult(new ScannerDiscovery { Error = "WIA service is not available." });
    public Task<ScannerCapabilities> GetCapabilitiesAsync(string deviceId, CancellationToken ct) => Task.FromResult(new ScannerCapabilities());
    public Task AcquireAsync(ScanRequest request, string outputPath, CancellationToken ct) =>
        throw new InvalidOperationException("Acquire must never be called when discovery failed.");
    public void Dispose() { }
}

/// <summary>
/// Synthetic source whose acquisition never completes until cancelled. Used to test the
/// manual Stop path and that mutations are rejected while a scan is running.
/// </summary>
internal sealed class GatedScannerSource : IScannerSource
{
    private readonly SyntheticScannerSource _inner = new();
    private int _acquires;
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public int Acquires => Volatile.Read(ref _acquires);
    public bool IsSynthetic => true;
    public string DriverName => "Gated synthetic (test)";

    public Task<ScannerDiscovery> DiscoverAsync(CancellationToken ct) => _inner.DiscoverAsync(ct);
    public Task<ScannerCapabilities> GetCapabilitiesAsync(string deviceId, CancellationToken ct) => _inner.GetCapabilitiesAsync(deviceId, ct);

    public async Task AcquireAsync(ScanRequest request, string outputPath, CancellationToken ct)
    {
        Interlocked.Increment(ref _acquires);
        Started.TrySetResult();
        await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    public void Dispose() => _inner.Dispose();
}

/// <summary>
/// Synthetic source that completes the first pass normally and then blocks on the second
/// pass until cancelled. Used to verify that completed passes are kept on manual Stop.
/// </summary>
internal sealed class StopAfterFirstPassScanner : IScannerSource
{
    private readonly SyntheticScannerSource _inner = new();
    private int _calls;
    public TaskCompletionSource SecondPassStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool IsSynthetic => true;
    public string DriverName => "Stop-after-first-pass synthetic (test)";

    public Task<ScannerDiscovery> DiscoverAsync(CancellationToken ct) => _inner.DiscoverAsync(ct);
    public Task<ScannerCapabilities> GetCapabilitiesAsync(string deviceId, CancellationToken ct) => _inner.GetCapabilitiesAsync(deviceId, ct);

    public async Task AcquireAsync(ScanRequest request, string outputPath, CancellationToken ct)
    {
        var call = Interlocked.Increment(ref _calls);
        if (call == 1)
        {
            await _inner.AcquireAsync(request, outputPath, ct).ConfigureAwait(false);
            return;
        }
        SecondPassStarted.TrySetResult();
        await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
    }

    public void Dispose() => _inner.Dispose();
}
