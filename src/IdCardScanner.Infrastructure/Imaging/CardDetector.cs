using OpenCvSharp;

namespace IdCardScanner.Infrastructure.Imaging;

/// <summary>One card-shaped object found on a full-bed scan.</summary>
public sealed class DetectedCrop
{
    public int Index { get; set; }
    /// <summary>0..1 confidence from rectangle fit, aspect ratio and size plausibility.</summary>
    public double Confidence { get; set; }
    /// <summary>True when the operator should visually check this crop (low confidence, odd aspect, near bed edge).</summary>
    public bool Uncertain { get; set; }
    public string? FlagReason { get; set; }
    /// <summary>Approximate position on the scanner bed, normalised 0..1 (used for positional pairing suggestions).</summary>
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }
    /// <summary>Measured long/short side ratio of the detection.</summary>
    public double Aspect { get; set; }
    /// <summary>Four ordered corners in full-resolution bed pixels: top-left, top-right, bottom-right, bottom-left.</summary>
    public Point2f[] Corners { get; set; } = Array.Empty<Point2f>();
}

/// <summary>
/// Full-bed multi-card detection, crop, perspective correction and ID-1 normalisation.
///
/// Pipeline (all in memory-bounded Mats, disposed immediately):
///   1. Downscale the full-bed scan to ~900 px wide for analysis.
///   2. Build candidate foreground masks three ways (Canny edges, Otsu both
///      polarities, adaptive threshold) so dark lids and light lids both work.
///   3. For every external contour validate ID-1 geometry: area, min-area-rect
///      side lengths in millimetres (using the scan DPI) and aspect ratio.
///   4. De-duplicate overlapping candidates (keep the highest confidence).
///   5. Sort row-major (top-to-bottom, left-to-right within a row) for stable F1..Fn ids.
///   6. Warp each card's four corners to an upright ID-1 image at the scan DPI
///      (1011 x 638 px at 300 DPI, 2022 x 1276 px at 600 DPI) with the longest
///      edge as the top edge (landscape). A 180-degree flip cannot be detected
///      reliably without OCR, so it is left to the operator's rotate button.
///
/// No OCR, no face detection and no identity matching is performed here.
/// </summary>
public static class CardDetector
{
    public const double CardWidthMm = 85.60;
    public const double CardHeightMm = 53.98;
    public const double CardAspect = CardWidthMm / CardHeightMm; // 1.5858

    private const double AnalysisWidth = 900;
    private const int MaxCards = 20;

    // Plausible physical size window (mm) — generous enough for small perspective distortion.
    private const double MinLongMm = 50, MaxLongMm = 110;
    private const double MinShortMm = 28, MaxShortMm = 74;
    private const double MaxAspectError = 0.22;   // ±22 % around 1.586
    private const double MinRectangularity = 0.78;
    private const double MinConfidence = 0.45;

    private sealed class Candidate
    {
        public Point2f[] Box = Array.Empty<Point2f>(); // 4 corners in small-image pixels
        public double Confidence;
        public double AspectError;
        public double Aspect;
        public double Extent;
        public Rect Bounds; // small-image axis-aligned bounds
    }

    /// <summary>Detects all plausible ID-1 cards on a full-bed scan. Returns an empty list for an empty bed.</summary>
    public static List<DetectedCrop> Detect(string bedImagePath, double dpi, bool flagAmbiguous = true)
    {
        if (dpi <= 0) dpi = 300;
        using var src = Cv2.ImRead(bedImagePath, ImreadModes.Grayscale);
        if (src.Empty()) throw new InvalidOperationException("The scan image could not be read.");

        var scale = Math.Min(1.0, AnalysisWidth / src.Width);
        var sw = Math.Max(1, (int)Math.Round(src.Width * scale));
        var sh = Math.Max(1, (int)Math.Round(src.Height * scale));
        using var small = new Mat();
        if (scale < 1.0) Cv2.Resize(src, small, new OpenCvSharp.Size(sw, sh), 0, 0, InterpolationFlags.Area);
        else src.CopyTo(small);

        using var blurred = new Mat();
        Cv2.GaussianBlur(small, blurred, new OpenCvSharp.Size(5, 5), 0);

        var candidates = new List<Candidate>();
        var mmPerPx = 25.4 / dpi / scale;

        // Pass A: Canny edges (strong borders on any lid colour).
        using (var edges = new Mat())
        {
            Cv2.Canny(blurred, edges, 30, 90);
            using var k3 = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(3, 3));
            Cv2.Dilate(edges, edges, k3, iterations: 2);
            Cv2.MorphologyEx(edges, edges, MorphTypes.Close, k3, iterations: 2);
            Collect(edges, candidates, mmPerPx, sw, sh);
        }

        // Pass B: Otsu threshold, both polarities (bright cards on dark lid, dark cards on light lid).
        using (var otsu = new Mat())
        {
            Cv2.Threshold(blurred, otsu, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
            using var k = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(5, 5));
            using var bright = new Mat();
            Cv2.MorphologyEx(otsu, bright, MorphTypes.Close, k, iterations: 2);
            Collect(bright, candidates, mmPerPx, sw, sh);

            using var dark = new Mat();
            Cv2.BitwiseNot(otsu, dark);
            Cv2.MorphologyEx(dark, dark, MorphTypes.Close, k, iterations: 2);
            Collect(dark, candidates, mmPerPx, sw, sh);
        }

        // Pass C: adaptive threshold (handles uneven lid lighting / gradients).
        using (var adaptive = new Mat())
        {
            var block = Math.Max(31, ((Math.Min(sw, sh) / 16) | 1));
            Cv2.AdaptiveThreshold(blurred, adaptive, 255, AdaptiveThresholdTypes.GaussianC, ThresholdTypes.BinaryInv, block, 6);
            using var k = Cv2.GetStructuringElement(MorphShapes.Rect, new OpenCvSharp.Size(7, 7));
            Cv2.MorphologyEx(adaptive, adaptive, MorphTypes.Close, k, iterations: 2);
            Collect(adaptive, candidates, mmPerPx, sw, sh);
        }

        // De-duplicate: highest confidence first, skip anything overlapping an accepted card.
        var accepted = new List<Candidate>();
        foreach (var c in candidates.OrderByDescending(c => c.Confidence))
        {
            if (accepted.Count >= MaxCards) break;
            if (accepted.Any(a => Overlaps(a.Bounds, c.Bounds))) continue;
            accepted.Add(c);
        }

        // Row-major ordering: group into rows by vertical centre, then sort left-to-right.
        if (accepted.Count > 1)
        {
            var medianH = accepted.Select(a => (double)a.Bounds.Height).OrderBy(h => h).ElementAt(accepted.Count / 2);
            var rowTol = Math.Max(8, medianH * 0.45);
            accepted = accepted
                .OrderBy(a => a.Bounds.Y + a.Bounds.Height / 2.0)
                .Aggregate(new List<List<Candidate>>(), (rows, c) =>
                {
                    var cy = c.Bounds.Y + c.Bounds.Height / 2.0;
                    var row = rows.LastOrDefault();
                    if (row != null)
                    {
                        var rowCy = row.Average(x => x.Bounds.Y + x.Bounds.Height / 2.0);
                        if (Math.Abs(cy - rowCy) <= rowTol) { row.Add(c); return rows; }
                    }
                    rows.Add(new List<Candidate> { c });
                    return rows;
                })
                .SelectMany(r => r.OrderBy(c => c.Bounds.X))
                .ToList();
        }

        var result = new List<DetectedCrop>();
        var bedArea = (double)sw * sh;
        for (var i = 0; i < accepted.Count; i++)
        {
            var c = accepted[i];
            var corners = c.Box.Select(p => new Point2f(p.X / (float)scale, p.Y / (float)scale)).ToArray();
            var ordered = OrderCorners(corners);

            // Normalised bed position from the bounding box of the four corners (clamped 0..1).
            var minX = ordered.Min(p => p.X); var maxX = ordered.Max(p => p.X);
            var minY = ordered.Min(p => p.Y); var maxY = ordered.Max(p => p.Y);
            var bedW = (double)src.Width; var bedH = (double)src.Height;
            var nx = Math.Clamp(minX / bedW, 0, 1);
            var ny = Math.Clamp(minY / bedH, 0, 1);
            var nw = Math.Clamp((maxX - minX) / bedW, 0, 1 - nx);
            var nh = Math.Clamp((maxY - minY) / bedH, 0, 1 - ny);

            // Review flags: low confidence, borderline aspect ratio, close to the bed edge, or unusually large/small.
            var flags = new List<string>();
            if (c.Confidence < 0.62) flags.Add("low-confidence detection");
            if (c.AspectError > 0.10) flags.Add("aspect ratio differs from ID-1");
            var edgePx = Math.Max(4, (int)(Math.Min(sw, sh) * 0.012));
            if (c.Bounds.X <= edgePx || c.Bounds.Y <= edgePx || c.Bounds.Right >= sw - edgePx || c.Bounds.Bottom >= sh - edgePx)
                flags.Add("card is close to the bed edge");
            if (c.Bounds.Width * (double)c.Bounds.Height / bedArea > 0.20) flags.Add("large detection — check for merged cards");

            result.Add(new DetectedCrop
            {
                Index = i,
                Confidence = Math.Round(c.Confidence, 3),
                Uncertain = flagAmbiguous && flags.Count > 0,
                FlagReason = flags.Count > 0 ? string.Join("; ", flags) : null,
                X = Math.Round(nx, 4),
                Y = Math.Round(ny, 4),
                W = Math.Round(nw, 4),
                H = Math.Round(nh, 4),
                Aspect = Math.Round(c.Aspect, 3),
                Corners = ordered
            });
        }
        return result;
    }

    /// <summary>Target pixel size of a normalised ID-1 crop at the given DPI (never upscales a low-res scan claim).</summary>
    public static (int W, int H) TargetSize(double dpi)
    {
        if (dpi <= 0) dpi = 300;
        var w = (int)Math.Round(CardWidthMm / 25.4 * dpi);
        var h = (int)Math.Round(CardHeightMm / 25.4 * dpi);
        return (w, h);
    }

    /// <summary>
    /// Crops one detection from the full-bed scan, applies perspective correction and writes an
    /// upright ID-1 PNG (longest edge on top) to destPath.
    /// </summary>
    public static void SaveCrop(string bedImagePath, DetectedCrop crop, double dpi, string destPath)
    {
        var dir = Path.GetDirectoryName(destPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

        using var src = Cv2.ImRead(bedImagePath, ImreadModes.Color);
        if (src.Empty()) throw new InvalidOperationException("The scan image could not be read for cropping.");
        if (crop.Corners.Length != 4) throw new ArgumentException("A crop needs exactly four corners.", nameof(crop));

        var (w, h) = TargetSize(dpi);
        var dst = new[]
        {
            new Point2f(0, 0), new Point2f(w - 1, 0), new Point2f(w - 1, h - 1), new Point2f(0, h - 1)
        };
        using var m = Cv2.GetPerspectiveTransform(crop.Corners, dst);
        using var outMat = new Mat();
        Cv2.WarpPerspective(src, outMat, m, new OpenCvSharp.Size(w, h), InterpolationFlags.Linear, BorderTypes.Replicate);
        if (!Cv2.ImWrite(destPath, outMat))
            throw new IOException("The processed card image could not be written.");
    }

    // ---------- internals ----------

    private static void Collect(Mat mask, List<Candidate> candidates, double mmPerPx, int bedW, int bedH)
    {
        Cv2.FindContours(mask, out Point[][] contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var bedArea = (double)bedW * bedH;
        foreach (var contour in contours)
        {
            if (contour.Length < 4) continue;
            var area = Cv2.ContourArea(contour);
            if (area < bedArea * 0.004 || area > bedArea * 0.60) continue;

            var rect = Cv2.MinAreaRect(contour);
            var rw = rect.Size.Width;
            var rh = rect.Size.Height;
            if (rw < 4 || rh < 4) continue;
            var rectArea = (double)rw * rh;
            var extent = area / rectArea;
            if (extent < MinRectangularity) continue;

            var longMm = Math.Max(rw, rh) * mmPerPx;
            var shortMm = Math.Min(rw, rh) * mmPerPx;
            if (longMm < MinLongMm || longMm > MaxLongMm || shortMm < MinShortMm || shortMm > MaxShortMm) continue;

            var aspect = longMm / shortMm;
            var aspectError = Math.Abs(aspect - CardAspect) / CardAspect;
            if (aspectError > MaxAspectError) continue;

            var confidence = Math.Clamp(1.0 - aspectError / 0.25, 0, 1) * 0.6 + Math.Clamp(extent, 0, 1) * 0.4;
            if (confidence < MinConfidence) continue;

            var bounds = Cv2.BoundingRect(contour);
            candidates.Add(new Candidate
            {
                Box = rect.Points(),
                Confidence = confidence,
                AspectError = aspectError,
                Aspect = aspect,
                Extent = extent,
                Bounds = bounds
            });
        }
    }

    private static bool Overlaps(Rect a, Rect b)
    {
        var inter = a & b; // OpenCvSharp Rect intersection
        var interArea = (double)Math.Max(0, inter.Width) * Math.Max(0, inter.Height);
        var minArea = Math.Min((double)a.Width * a.Height, (double)b.Width * b.Height);
        return minArea > 0 && interArea / minArea > 0.35;
    }

    /// <summary>
    /// Orders four arbitrary corners clockwise (image coordinates, y down) starting at the
    /// first corner of the longest edge, so the warped card is landscape with the longest
    /// edge on top. A 180-degree orientation error is still possible and stays a manual rotate.
    /// </summary>
    public static Point2f[] OrderCorners(Point2f[] points)
    {
        if (points.Length != 4) return points;
        var cx = points.Average(p => p.X);
        var cy = points.Average(p => p.Y);
        var sorted = points.OrderBy(p => Math.Atan2(p.Y - cy, p.X - cx)).ToArray();
        var best = 0;
        var bestLen = -1.0;
        for (var i = 0; i < 4; i++)
        {
            var a = sorted[i];
            var b = sorted[(i + 1) % 4];
            var len = (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);
            if (len > bestLen) { bestLen = len; best = i; }
        }
        return new[] { sorted[best], sorted[(best + 1) % 4], sorted[(best + 2) % 4], sorted[(best + 3) % 4] };
    }
}
