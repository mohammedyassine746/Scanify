using System.Collections;
using System.Runtime.ExceptionServices;
using IdCardScanner.Core.Contracts;

namespace IdCardScanner.Infrastructure.Scanner;

/// <summary>
/// WIA acquisition through the Windows Image Acquisition automation object
/// (ProgID "WIA.DeviceManager"), which is the COM scripting surface that ships
/// with Windows and works with the installed Canon PIXMA G2470 WIA driver.
///
/// Everything is enumerated dynamically: no device path or USB id is hardcoded.
/// Supported resolutions / colour modes are read from the driver when the driver
/// exposes list properties; otherwise safe defaults (300 DPI grayscale) are used.
/// Acquisition is blocking inside the driver, so cancellation is checked before
/// and after Transfer; the UI's Stop action stops the loop after the current pass.
///
/// HARDWARE STATUS: the WIA path is written against the documented WIA automation
/// model but has not been validated on a physical Canon PIXMA G2470 yet. Use the
/// synthetic fixture (SCANIFY_FAKE_SCANNER=1) for workflow testing meanwhile.
/// </summary>
public sealed class WiaScannerSource : IScannerSource
{
    // WIA item property ids (WIA 1.0/2.0 shared constants).
    private const int WiaIpaDataType = 6146;   // 1 = grayscale, 2 = colour
    private const int WiaIpsXRes = 6148;
    private const int WiaIpsYRes = 6149;
    private const int WiaIpsXPos = 6153;
    private const int WiaIpsYPos = 6154;
    private const int WiaIpsXExtent = 6155;
    private const int WiaIpsYExtent = 6156;

    private const string PngFormatId = "{B96B3CAF-0728-11D3-9D7B-0000F81EF32E}";
    private static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromMinutes(3);

    public bool IsSynthetic => false;
    public string DriverName => "WIA 2.0 automation";

    public Task<ScannerDiscovery> DiscoverAsync(CancellationToken ct) =>
        Task.Run(() => RunSta(Discover, DiscoveryTimeout, ct), ct);

    public Task<ScannerCapabilities> GetCapabilitiesAsync(string deviceId, CancellationToken ct) =>
        Task.Run(() => RunSta(() => ReadCapabilities(deviceId), DiscoveryTimeout, ct), ct);

    public Task AcquireAsync(ScanRequest request, string outputPath, CancellationToken ct) =>
        Task.Run(() => RunSta(() => { Acquire(request, outputPath); return true; }, TransferTimeout, ct), ct);

    public void Dispose() { }

    // ---------- discovery ----------

    private static ScannerDiscovery Discover()
    {
        try
        {
            var manager = CreateManager();
            var devices = new List<ScannerDevice>();
            dynamic infos = manager.DeviceInfos;
            var count = Convert.ToInt32(infos.Count);
            for (var i = 1; i <= count; i++)
            {
                dynamic info = infos[i];
                // Type 1 = scanner; cameras/video devices are ignored.
                if (Convert.ToInt32(info.Type) != 1) continue;
                var id = Convert.ToString(info.DeviceID) ?? "";
                var name = ReadProperty(info, "Name") ?? "Scanner";
                if (string.IsNullOrWhiteSpace(id)) continue;
                devices.Add(new ScannerDevice { Id = id, Name = name });
            }
            return new ScannerDiscovery { Devices = devices };
        }
        catch (Exception ex)
        {
            return new ScannerDiscovery { Error = Friendly(ex, "WIA device discovery failed") };
        }
    }

    private static ScannerCapabilities ReadCapabilities(string deviceId)
    {
        var caps = new ScannerCapabilities();
        try
        {
            var device = Connect(deviceId);
            var item = device.Items[1];

            List<object?> resolutionValues = ReadList(item, WiaIpsXRes);
            var resolutions = resolutionValues
                .Select(v => (int)Math.Round(ToDouble(v)))
                .Where(v => v >= 75 && v <= 1200)
                .Distinct().OrderBy(v => v).ToList();
            if (resolutions.Count > 0)
            {
                if (!resolutions.Contains(300)) resolutions.Insert(0, 300);
                caps.Resolutions = resolutions;
            }

            List<object?> modeValues = ReadList(item, WiaIpaDataType);
            var modes = modeValues
                .Select(v => Convert.ToInt32(ToDouble(v)))
                .Where(v => v is 1 or 2)
                .Select(v => v == 2 ? "color" : "grayscale")
                .Distinct().ToList();
            if (modes.Count > 0) caps.ColorModes = modes;

            var hMil = ToDouble(ReadProperty(device, "Horizontal Bed Size"));
            var vMil = ToDouble(ReadProperty(device, "Vertical Bed Size"));
            if (hMil > 0) caps.BedWidthMm = Math.Round(hMil / 1000.0 * 25.4, 1);
            if (vMil > 0) caps.BedHeightMm = Math.Round(vMil / 1000.0 * 25.4, 1);
        }
        catch
        {
            // Capability probing is best-effort: fall back to 300 DPI grayscale.
        }
        return caps;
    }

    // ---------- acquisition ----------

    private static void Acquire(ScanRequest request, string outputPath)
    {
        if (request.Resolution is not (300 or 600)) request.Resolution = 300;
        var device = Connect(request.DeviceId);
        var item = device.Items[1];

        TrySet(item, WiaIpaDataType, request.ColorMode == "color" ? 2 : 1);
        TrySet(item, WiaIpsXRes, request.Resolution);
        TrySet(item, WiaIpsYRes, request.Resolution);

        // Scan the full usable bed: origin (0,0) and the bed extent converted to pixels.
        var (extentW, extentH) = BedExtentPixels((object)device, request.Resolution);
        TrySet(item, WiaIpsXPos, 0);
        TrySet(item, WiaIpsYPos, 0);
        TrySet(item, WiaIpsXExtent, extentW);
        TrySet(item, WiaIpsYExtent, extentH);

        object? transfer;
        try
        {
            transfer = item.Transfer(PngFormatId);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(Friendly(ex, "The scanner did not return an image"), ex);
        }
        SaveTransferResult(transfer, outputPath);
    }

    private static void SaveTransferResult(object? result, string outputPath)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        switch (result)
        {
            case null:
                throw new InvalidOperationException("The scanner returned no image. Check that a card is on the glass and the lid is closed.");
            case byte[] bytes:
                File.WriteAllBytes(outputPath, bytes);
                return;
            case string path when File.Exists(path):
                File.Copy(path, outputPath, overwrite: true);
                return;
            default:
                // WIA automation returns an ImageFile object for PNG/TIFF: save it through SaveFile().
                try
                {
                    dynamic imageFile = result;
                    imageFile.SaveFile(outputPath);
                    if (File.Exists(outputPath) && new FileInfo(outputPath).Length > 0) return;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("The scanner image could not be saved: " + ex.Message, ex);
                }
                throw new InvalidOperationException("The scanner returned an unsupported image object.");
        }
    }

    private static (int W, int H) BedExtentPixels(object device, int dpi)
    {
        var hMil = ToDouble(ReadProperty(device, "Horizontal Bed Size"));
        var vMil = ToDouble(ReadProperty(device, "Vertical Bed Size"));
        if (hMil <= 0) hMil = 8.5 * 1000;   // safe fallback: letter-width glass
        if (vMil <= 0) vMil = 11.0 * 1000;
        return ((int)Math.Round(hMil / 1000.0 * dpi), (int)Math.Round(vMil / 1000.0 * dpi));
    }

    // ---------- COM helpers ----------

    private static dynamic CreateManager()
    {
        var type = Type.GetTypeFromProgID("WIA.DeviceManager");
        if (type == null)
            throw new InvalidOperationException("WIA is not available on this PC. Install the scanner driver (WIA) and try again.");
        return Activator.CreateInstance(type)
               ?? throw new InvalidOperationException("The WIA device manager could not be started.");
    }

    private static dynamic Connect(string deviceId)
    {
        var manager = CreateManager();
        dynamic infos = manager.DeviceInfos;
        var count = Convert.ToInt32(infos.Count);
        for (var i = 1; i <= count; i++)
        {
            dynamic info = infos[i];
            if (Convert.ToInt32(info.Type) != 1) continue;
            var id = Convert.ToString(info.DeviceID) ?? "";
            if (!string.IsNullOrEmpty(deviceId) && !string.Equals(id, deviceId, StringComparison.OrdinalIgnoreCase)) continue;
            return info.Connect();
        }
        throw new InvalidOperationException(string.IsNullOrEmpty(deviceId)
            ? "No WIA scanner is connected."
            : "The selected scanner is not connected. Reconnect it and refresh the device list.");
    }

    private static string? ReadProperty(object comObject, string name)
    {
        try
        {
            dynamic target = comObject;
            dynamic props = target.Properties;
            var count = Convert.ToInt32(props.Count);
            for (var i = 1; i <= count; i++)
            {
                dynamic p = props[i];
                var pName = Convert.ToString(p.Name) ?? "";
                if (!pName.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                return Convert.ToString(p.Value);
            }
        }
        catch { }
        return null;
    }

    private static List<object?> ReadList(object item, int propertyId)
    {
        var values = new List<object?>();
        try
        {
            dynamic target = item;
            dynamic props = target.Properties;
            var count = Convert.ToInt32(props.Count);
            for (var i = 1; i <= count; i++)
            {
                dynamic p = props[i];
                if (Convert.ToInt32(p.PropertyID) != propertyId) continue;
                var subType = Convert.ToString(p.SubType) ?? "";
                if (!subType.Equals("List", StringComparison.OrdinalIgnoreCase)) return values;
                if (p.SubTypeValues is IEnumerable list)
                {
                    foreach (var v in list)
                    {
                        if (v == null) continue;
                        values.Add(v);
                    }
                }
                return values;
            }
        }
        catch { }
        return values;
    }

    private static void TrySet(object item, int propertyId, object value)
    {
        try
        {
            dynamic target = item;
            dynamic props = target.Properties;
            var count = Convert.ToInt32(props.Count);
            for (var i = 1; i <= count; i++)
            {
                dynamic p = props[i];
                if (Convert.ToInt32(p.PropertyID) != propertyId) continue;
                p.Value = value;
                return;
            }
        }
        catch
        {
            // Unsupported property: the driver keeps its default for that setting.
        }
    }

    private static double ToDouble(object? value)
    {
        try { return value == null ? 0 : Convert.ToDouble(value); }
        catch { return 0; }
    }

    private static string Friendly(Exception ex, string prefix)
    {
        var inner = ex;
        while (inner.InnerException != null) inner = inner.InnerException;
        var message = inner.Message;
        if (inner is System.Runtime.InteropServices.COMException com)
            message += $" (0x{com.HResult:X8})";
        return $"{prefix}: {message}";
    }

    /// <summary>Runs a blocking COM call on a dedicated STA thread with a timeout.</summary>
    private static T RunSta<T>(Func<T> action, TimeSpan timeout, CancellationToken ct)
    {
        T result = default!;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception ex) { error = ex; }
        })
        {
            IsBackground = true,
            Name = "WIA acquisition"
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        var deadline = DateTime.UtcNow + timeout;
        while (!thread.Join(50))
        {
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            if (DateTime.UtcNow > deadline) throw new TimeoutException("The scanner did not respond in time. Check that it is switched on and not busy.");
        }
        ct.ThrowIfCancellationRequested();
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
        return result;
    }
}
