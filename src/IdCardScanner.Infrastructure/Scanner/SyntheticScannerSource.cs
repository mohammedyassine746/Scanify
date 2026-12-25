using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using IdCardScanner.Core.Contracts;
using IdCardScanner.Infrastructure.Imaging;

namespace IdCardScanner.Infrastructure.Scanner;

/// <summary>
/// DEVELOPMENT-ONLY synthetic scanner. It draws card artwork onto a full-bed image so the
/// real detection, crop, pairing and print pipeline can be exercised without hardware.
///
/// It is only activated when the environment variable SCANIFY_FAKE_SCANNER=1 and it always
/// identifies itself as synthetic in the UI (scanner pill + Scan page notice). It must never
/// be presented as a real scan, and it is not a substitute for Canon G2470 validation.
/// </summary>
public sealed class SyntheticScannerSource : IScannerSource
{
    public const string DeviceId = "synthetic-bed";
    private static readonly object ArtLock = new();

    public bool IsSynthetic => true;
    public string DriverName => "Synthetic fixture (no hardware)";

    public Task<ScannerDiscovery> DiscoverAsync(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new ScannerDiscovery
        {
            Devices = new List<ScannerDevice> { new() { Id = DeviceId, Name = "Synthetic test scanner (demo fixture)" } }
        });
    }

    public Task<ScannerCapabilities> GetCapabilitiesAsync(string deviceId, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(new ScannerCapabilities
        {
            Resolutions = new List<int> { 300, 600 },
            ColorModes = new List<string> { "grayscale", "color" },
            BedWidthMm = 210,
            BedHeightMm = 297
        });
    }

    public Task AcquireAsync(ScanRequest request, string outputPath, CancellationToken ct)
    {
        return Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            var dpi = request.Resolution == 600 ? 600 : 300;
            using var bed = RenderBed(request, dpi, ct);
            var dir = Path.GetDirectoryName(outputPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            bed.Save(outputPath, ImageFormat.Png);
        }, ct);
    }

    public void Dispose() { }

    // ---------- rendering ----------

    private static Bitmap RenderBed(ScanRequest request, int dpi, CancellationToken ct)
    {
        var bedW = (int)Math.Round(210 / 25.4 * dpi);
        var bedH = (int)Math.Round(297 / 25.4 * dpi);
        var bmp = new Bitmap(bedW, bedH, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;

        // Scanner lid: light neutral with a soft vignette so it is not a perfectly flat colour.
        using (var lid = new LinearGradientBrush(new Rectangle(0, 0, bedW, bedH), Color.FromArgb(232, 230, 224), Color.FromArgb(208, 205, 198), 90f))
            g.FillRectangle(lid, 0, 0, bedW, bedH);
        using (var vignette = new GraphicsPath())
        {
            vignette.AddEllipse(-bedW / 3f, -bedH / 3f, bedW * 1.66f, bedH * 1.66f);
            using var path = new GraphicsPath();
            path.AddRectangle(new Rectangle(0, 0, bedW, bedH));
            path.AddPath(vignette, false);
            using var dark = new SolidBrush(Color.FromArgb(26, 60, 56, 50));
            g.FillPath(dark, path);
        }
        AddLidTexture(g, bedW, bedH);

        var perPass = 4;
        var start = request.SyntheticPass * perPass;
        var wanted = Math.Clamp(request.ExpectedCount, 1, 20);
        var countThisPass = Math.Clamp(wanted - start, 0, perPass);
        if (countThisPass <= 0) return bmp; // confirmed empty bed

        var cardW = (int)Math.Round(CardDetector.CardWidthMm / 25.4 * dpi);
        var cardH = (int)Math.Round(CardDetector.CardHeightMm / 25.4 * dpi);
        var gapX = (int)Math.Round(14 / 25.4 * dpi);
        var gapY = (int)Math.Round(22 / 25.4 * dpi);
        var originX = (int)Math.Round(12 / 25.4 * dpi);
        var originY = (int)Math.Round(44 / 25.4 * dpi);
        var jitter = new[] { 0, 0.010, -0.006, 0.004, -0.012, 0.008 };

        for (var slot = 0; slot < countThisPass; slot++)
        {
            ct.ThrowIfCancellationRequested();
            var globalIndex = start + slot;
            var person = DemoFixture.People[globalIndex % DemoFixture.People.Length];
            var artPath = GetArt(request.Side, globalIndex % DemoFixture.People.Length);
            using var art = Thumbnailer.LoadUnlocked(artPath);

            var col = slot % 2;
            var row = slot / 2;
            var dx = (float)(originX + col * (cardW + gapX) + jitter[globalIndex % jitter.Length] * bedW);
            var dy = (float)(originY + row * (cardH + gapY) + jitter[(globalIndex + 3) % jitter.Length] * bedH);
            var angle = slot switch { 1 => 3.2f, 2 => -2.4f, _ => 0f };

            var state = g.Save();
            g.TranslateTransform(dx + cardW / 2f, dy + cardH / 2f);
            g.RotateTransform(angle);
            // Card drop shadow + white card edge.
            using (var shadow = new SolidBrush(Color.FromArgb(38, 40, 36, 30)))
                g.FillRectangle(shadow, -cardW / 2f + 6, -cardH / 2f + 9, cardW, cardH);
            using (var edge = new SolidBrush(Color.White))
                g.FillRectangle(edge, -cardW / 2f - 4, -cardH / 2f - 4, cardW + 8, cardH + 8);
            g.DrawImage(art, new RectangleF(-cardW / 2f, -cardH / 2f, cardW, cardH));
            g.Restore(state);
        }

        if (request.ColorMode != "color")
            return ToGrayscale(bmp);
        return bmp;
    }

    private static void AddLidTexture(Graphics g, int bedW, int bedH)
    {
        // Sparse dust specks / faint streaks, deterministic enough not to affect detection.
        var rnd = new Random(20260401);
        using var dust = new SolidBrush(Color.FromArgb(16, 70, 66, 60));
        for (var i = 0; i < 1400; i++)
        {
            var x = rnd.Next(bedW);
            var y = rnd.Next(bedH);
            var r = rnd.Next(1, 3);
            g.FillEllipse(dust, x, y, r, r);
        }
    }

    private static Bitmap ToGrayscale(Bitmap source)
    {
        var result = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(result);
        using var attrs = new ImageAttributes();
        attrs.SetColorMatrix(new ColorMatrix(new[]
        {
            new[] { .299f, .299f, .299f, 0f, 0f },
            new[] { .587f, .587f, .587f, 0f, 0f },
            new[] { .114f, .114f, .114f, 0f, 0f },
            new[] { 0f, 0f, 0f, 1f, 0f },
            new[] { 0f, 0f, 0f, 0f, 1f }
        }));
        g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height), 0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attrs);
        source.Dispose();
        return result;
    }

    private static string GetArt(string side, int personIndex)
    {
        var dir = Path.Combine(Path.GetTempPath(), "scanify-synthetic");
        var path = Path.Combine(dir, $"{(side == "back" ? "back" : "front")}-{personIndex}.png");
        lock (ArtLock)
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0) return path;
            Directory.CreateDirectory(dir);
            if (side == "back") DemoFixture.DrawBack(path, DemoFixture.People[personIndex]);
            else DemoFixture.DrawFront(path, DemoFixture.People[personIndex]);
        }
        return path;
    }
}
