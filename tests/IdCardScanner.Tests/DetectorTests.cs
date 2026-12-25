using IdCardScanner.Infrastructure.Imaging;
using IdCardScanner.Infrastructure.Scanner;
using PdfSharp.Drawing;
using Xunit;

namespace IdCardScanner.Tests;

/// <summary>
/// Exercises the real detection + crop pipeline on full-bed images produced by the
/// synthetic scanner source (no hardware required). The same CardDetector code runs
/// on real WIA scans once the hardware is available.
/// </summary>
public class DetectorTests
{
    private static async Task<string> AcquireAsync(TempDir tmp, ScanRequest request, string name = "bed.png")
    {
        using var scanner = new SyntheticScannerSource();
        var path = tmp.Combine(name);
        await scanner.AcquireAsync(request, path, CancellationToken.None);
        Assert.True(File.Exists(path));
        return path;
    }

    [Fact]
    public async Task SyntheticScanner_IdentifiesItselfAndReportsCapabilities()
    {
        using var scanner = new SyntheticScannerSource();
        Assert.True(scanner.IsSynthetic);
        Assert.Contains("Synthetic", scanner.DriverName);

        var discovery = await scanner.DiscoverAsync(CancellationToken.None);
        Assert.Null(discovery.Error);
        var device = Assert.Single(discovery.Devices);
        Assert.Equal(SyntheticScannerSource.DeviceId, device.Id);
        Assert.Contains("Synthetic", device.Name);

        var caps = await scanner.GetCapabilitiesAsync(device.Id, CancellationToken.None);
        Assert.Equal(new[] { 300, 600 }, caps.Resolutions.ToArray());
        Assert.Equal(new[] { "grayscale", "color" }, caps.ColorModes.ToArray());
        Assert.Equal(210, caps.BedWidthMm);
        Assert.Equal(297, caps.BedHeightMm);
    }

    [Fact]
    public async Task Detect_FindsFourCardsOnAFourCardSyntheticBed_AndCropsUprightId1Images()
    {
        using var tmp = new TempDir("detect4");
        var bed = await AcquireAsync(tmp, new ScanRequest
        {
            Side = "front", Resolution = 300, ColorMode = "grayscale", ExpectedCount = 4, SyntheticPass = 0
        });

        var crops = CardDetector.Detect(bed, 300, flagAmbiguous: true);

        Assert.Equal(4, crops.Count);
        Assert.Equal(new[] { 0, 1, 2, 3 }, crops.Select(c => c.Index).ToArray());
        for (var i = 0; i < crops.Count; i++)
        {
            var c = crops[i];
            Assert.Equal(4, c.Corners.Length);
            Assert.InRange(c.Aspect, 1.30, 1.90); // ID-1 is ~1.586; perspective may shift it slightly
            Assert.InRange(c.X, 0, 1);
            Assert.InRange(c.Y, 0, 1);
            Assert.True(c.W > 0.1 && c.W < 0.8);
            Assert.True(c.H > 0.05 && c.H < 0.8);
            Assert.True(c.Confidence > 0.4, $"Crop {i} confidence was {c.Confidence}");
        }
        // Row-major order: the first two detections are the top row (left then right).
        Assert.True(crops[0].X < crops[1].X);
        Assert.True(crops[2].X < crops[3].X);
        Assert.True(crops[0].Y < crops[2].Y);
        Assert.True(crops[1].Y < crops[3].Y);

        // SaveCrop writes a normalised ID-1 PNG (1011 x 638 at 300 DPI).
        var dest = tmp.Combine("crop.png");
        CardDetector.SaveCrop(bed, crops[0], 300, dest);
        Assert.True(File.Exists(dest));
        using var img = XImage.FromFile(dest);
        Assert.Equal(1011, img.PixelWidth);
        Assert.Equal(638, img.PixelHeight);
    }

    [Fact]
    public async Task Detect_EmptyBed_ReturnsNoCards()
    {
        using var tmp = new TempDir("detect0");
        // Pass 1 of a one-card job is past the first synthetic pass -> the bed is empty.
        var bed = await AcquireAsync(tmp, new ScanRequest
        {
            Side = "front", Resolution = 300, ColorMode = "grayscale", ExpectedCount = 1, SyntheticPass = 1
        });

        var crops = CardDetector.Detect(bed, 300, flagAmbiguous: true);

        Assert.Empty(crops);
    }

    [Fact]
    public async Task Detect_600DpiScan_StillFindsTheCards_AndCropsAtDoubleResolution()
    {
        using var tmp = new TempDir("detect600");
        var bed = await AcquireAsync(tmp, new ScanRequest
        {
            Side = "back", Resolution = 600, ColorMode = "color", ExpectedCount = 1, SyntheticPass = 0
        });

        var crops = CardDetector.Detect(bed, 600, flagAmbiguous: true);

        var crop = Assert.Single(crops);
        Assert.InRange(crop.Aspect, 1.30, 1.90);

        var dest = tmp.Combine("crop600.png");
        CardDetector.SaveCrop(bed, crop, 600, dest);
        using var img = XImage.FromFile(dest);
        Assert.Equal(2022, img.PixelWidth);
        Assert.Equal(1275, img.PixelHeight); // 53.98 mm at 600 DPI rounds to 1275 px
    }

    [Fact]
    public void Detect_MissingFile_Throws()
    {
        using var tmp = new TempDir("detectmissing");
        Assert.Throws<InvalidOperationException>(() => CardDetector.Detect(tmp.Combine("nope.png"), 300));
    }

    [Theory]
    [InlineData(300, 1011, 638)]
    [InlineData(600, 2022, 1275)]
    [InlineData(0, 1011, 638)]
    [InlineData(-50, 1011, 638)]
    public void TargetSize_IsId1AtTheRequestedDpi(int dpi, int w, int h)
    {
        Assert.Equal((w, h), CardDetector.TargetSize(dpi));
    }

    [Fact]
    public void CardDetector_ConstantsMatchId1()
    {
        Assert.Equal(85.60, CardDetector.CardWidthMm, 2);
        Assert.Equal(53.98, CardDetector.CardHeightMm, 2);
        Assert.Equal(1.5858, CardDetector.CardAspect, 3);
    }
}
