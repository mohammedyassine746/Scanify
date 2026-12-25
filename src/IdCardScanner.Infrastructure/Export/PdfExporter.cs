using IdCardScanner.Core.Contracts;
using IdCardScanner.Core.Layout;
using IdCardScanner.Core.Models;
using IdCardScanner.Core.Workflow;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace IdCardScanner.Infrastructure.Export;

/// <summary>
/// Writes the print batch as a real A4 PDF using the shared PrintPlanner geometry
/// (the same plan that drives the on-screen preview):
///   - Page size exactly 210 x 297 mm (portrait), one PDF page per sheet side.
///   - Page order: front 1, back 1, front 2, back 2 ...
///   - Every card is drawn at ID-1 85.60 x 53.98 mm inside its grid slot, never
///     stretched (a 90/270 degree manual rotation is fitted uniformly and centred).
///   - Back pages use the planner's mirrored slots so duplex long-edge flipping
///     lines front and back up.
///   - Dotted cut guides are drawn in the 4 mm gaps only, never around a card.
///   - Unused slots on the last sheet stay empty. Nothing is auto-printed.
/// </summary>
public static class PdfExporter
{
    private const double GuideWidthPt = 0.6;
    private static readonly XColor GuideColor = XColor.FromArgb(150, 145, 136);

    static PdfExporter()
    {
        // PDFsharp 6.x refuses to create a document until a license is declared.
        // This project relies on PDFsharp's open-source AGPL-3.0 license (see README).
        PdfSharp.PdfSharpLicense.SetAgplLicense();
    }

    public static ExportResult Export(Job job, string jobDir, string outputPath, bool cutGuides)
    {
        var plan = PrintPlanner.Build(job, cutGuides);
        if (plan.Pages.Count == 0 || plan.TotalCopies == 0)
            throw new InvalidOperationException("There is nothing to export. Approve at least one pair and set a copy quantity above 0.");

        var warnings = new List<string>();
        var fullOutput = Path.GetFullPath(outputPath);
        var outDir = Path.GetDirectoryName(fullOutput);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);

        var doc = new PdfDocument();
        doc.Info.Title = "Scanify " + job.Id;
        doc.Info.Author = "Scanify";
        doc.Info.Subject = "ID-1 cards on A4";
        doc.Info.Creator = "Scanify desktop";

        var loaded = new Dictionary<string, (XImage? Image, MemoryStream? Stream)>(StringComparer.OrdinalIgnoreCase);
        var tempPath = fullOutput + ".tmp";
        try
        {
            foreach (var planPage in plan.Pages)
            {
                var page = doc.AddPage();
                page.Width = XUnit.FromMillimeter(plan.PaperW);
                page.Height = XUnit.FromMillimeter(plan.PaperH);

                using var gfx = XGraphics.FromPdfPage(page);

                // 1) Dotted cut guides first, strictly in the gaps.
                if (plan.CutGuides)
                {
                    var pen = new XPen(GuideColor, GuideWidthPt) { DashStyle = XDashStyle.Dot, LineCap = XLineCap.Round };
                    foreach (var g in plan.Guides)
                        gfx.DrawLine(pen, Mm(g.X1), Mm(g.Y1), Mm(g.X2), Mm(g.Y2));
                }

                // 2) Cards, one per non-empty grid slot.
                for (var i = 0; i < planPage.Slots.Count; i++)
                {
                    var slot = planPage.Slots[i];
                    if (slot == null || string.IsNullOrEmpty(slot.Image)) continue;

                    var image = LoadImage(jobDir, slot.Image, loaded);
                    if (image == null)
                    {
                        warnings.Add($"Missing image for {slot.PairId} ({slot.Image}) — slot left empty.");
                        continue;
                    }

                    var (x, y, w, h) = GeometryFor(plan, i);
                    DrawCard(gfx, image, x, y, w, h, NormalizeRot(slot.Rot));
                }
            }

            doc.Save(tempPath);
            File.Move(tempPath, fullOutput, overwrite: true);
        }
        finally
        {
            foreach (var entry in loaded.Values)
            {
                entry.Image?.Dispose();
                entry.Stream?.Dispose();
            }
            doc.Dispose();
            try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { /* best effort */ }
        }

        var info = new FileInfo(fullOutput);
        return new ExportResult
        {
            Path = fullOutput,
            FileName = info.Name,
            Pages = plan.Pages.Count,
            Sheets = plan.Sheets,
            Copies = plan.TotalCopies,
            Bytes = info.Length,
            Warnings = warnings
        };
    }

    /// <summary>Top-left and size (mm) of a grid slot, computed from the plan geometry.</summary>
    private static (double X, double Y, double W, double H) GeometryFor(PrintPlan plan, int slotIndex)
    {
        var col = slotIndex % 2;
        var row = slotIndex / 2;
        return (plan.PadX + col * (plan.CardW + plan.GapX), plan.PadY + row * (plan.CardH + plan.GapY), plan.CardW, plan.CardH);
    }

    private static XImage? LoadImage(string jobDir, string relativePath, Dictionary<string, (XImage? Image, MemoryStream? Stream)> cache)
    {
        if (cache.TryGetValue(relativePath, out var cached)) return cached.Image;
        XImage? image = null;
        MemoryStream? stream = null;
        try
        {
            var full = ResolveInsideJob(jobDir, relativePath);
            if (full != null && File.Exists(full))
            {
                // Copy to memory so the job file is not locked for the whole export. PDFsharp keeps
                // reading from this stream lazily, so it must stay open until the document is saved.
                stream = new MemoryStream(File.ReadAllBytes(full));
                image = XImage.FromStream(stream);
            }
        }
        catch
        {
            image?.Dispose();
            image = null;
            stream?.Dispose();
            stream = null;
        }
        cache[relativePath] = (image, stream);
        return image;
    }

    /// <summary>Resolves a job-relative image path and refuses anything that escapes the job folder.</summary>
    public static string? ResolveInsideJob(string jobDir, string relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath)) return null;
        var root = Path.GetFullPath(jobDir);
        if (!root.EndsWith(Path.DirectorySeparatorChar)) root += Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relativePath.Replace('/', Path.DirectorySeparatorChar)));
        return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
    }

    private static int NormalizeRot(int rot) => (((rot % 360) + 360) % 360);

    /// <summary>
    /// Draws one card image centred in its ID-1 slot. 0/180 degrees fill the slot
    /// exactly (the crop is already ID-1 aspect). 90/270 degrees are scaled down
    /// uniformly so the rotated image still fits inside the slot — never stretched.
    /// </summary>
    private static void DrawCard(XGraphics gfx, XImage image, double xMm, double yMm, double wMm, double hMm, int rot)
    {
        var portrait = rot is 90 or 270;
        var scale = portrait ? Math.Min(wMm / hMm, hMm / wMm) : 1.0;
        var drawW = wMm * scale;
        var drawH = hMm * scale;
        var cx = xMm + wMm / 2.0;
        var cy = yMm + hMm / 2.0;

        var state = gfx.Save();
        try
        {
            if (rot != 0)
            {
                gfx.TranslateTransform(Mm(cx), Mm(cy));
                gfx.RotateTransform(rot);
                gfx.DrawImage(image, Mm(-drawW / 2.0), Mm(-drawH / 2.0), Mm(drawW), Mm(drawH));
            }
            else
            {
                gfx.DrawImage(image, Mm(xMm), Mm(yMm), Mm(drawW), Mm(drawH));
            }
        }
        finally
        {
            gfx.Restore(state);
        }
    }

    private static double Mm(double mm) => XUnit.FromMillimeter(mm).Point;
}
