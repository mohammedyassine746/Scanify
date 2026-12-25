using IdCardScanner.Core.Contracts;
using IdCardScanner.Core.Models;
using IdCardScanner.Core.Workflow;

namespace IdCardScanner.Core.Layout;

public sealed class PrintGeometry
{
    public int Layout { get; init; }
    public int Cols { get; init; } = 2;
    public int Rows { get; init; }
    public double PaperW { get; init; } = 210;
    public double PaperH { get; init; } = 297;
    public double CardW { get; init; } = 85.6;
    public double CardH { get; init; } = 53.98;
    public double GapX { get; init; } = 4;
    public double GapY { get; init; } = 4;
    public double PadX { get; init; }
    public double PadY { get; init; }
    public bool Fits => PadX >= 0 && PadY >= 0;

    /// <summary>Top-left corner (mm) of the card cell at a grid slot (row-major, 2 columns).</summary>
    public (double X, double Y) SlotOrigin(int slotIndex)
    {
        var col = slotIndex % Cols;
        var row = slotIndex / Cols;
        return (PadX + col * (CardW + GapX), PadY + row * (CardH + GapY));
    }

    /// <summary>Card rectangle (mm) for a grid slot.</summary>
    public (double X, double Y, double W, double H) SlotRect(int slotIndex)
    {
        var (x, y) = SlotOrigin(slotIndex);
        return (x, y, CardW, CardH);
    }
}

public sealed class CopyItem
{
    public string PairId { get; init; } = "";
    public int CopyIndex { get; init; }
}

/// <summary>
/// Deterministic print planning shared by the on-screen preview and the PDF exporter.
/// Paper A4 portrait 210 x 297 mm, card ID-1 85.60 x 53.98 mm, 4 mm gaps, 2 columns.
/// </summary>
public static class PrintPlanner
{
    public const double PaperW = 210, PaperH = 297, CardW = 85.6, CardH = 53.98, GapX = 4, GapY = 4;
    public const int Cols = 2;

    public static PrintGeometry Geometry(int layout)
    {
        var n = JobWorkflow.Layouts.Contains(layout) ? layout : 10;
        var rows = (int)Math.Ceiling(n / 2.0);
        var padX = (PaperW - 2 * CardW - GapX) / 2.0;                       // 17.4 mm each side
        var padY = (PaperH - rows * CardH - (rows - 1) * GapY) / 2.0;      // 5.55 / 34.54 / 63.53 / 92.52 / 121.51 mm
        return new PrintGeometry
        {
            Layout = n,
            Rows = rows,
            PadX = Math.Round(padX, 3),
            PadY = Math.Round(padY, 3)
        };
    }

    /// <summary>2 columns: a long-edge duplex flip mirrors left/right within the same row.</summary>
    public static int MirrorSlot(int index) => index ^ 1;

    /// <summary>
    /// Dotted cut guides, in millimetres, positioned strictly inside the 4 mm gaps:
    /// one vertical guide down the centre column gap, and one horizontal guide through
    /// the centre of every gap between rows. No guide ever touches a card rectangle.
    /// </summary>
    public static List<GuideLine> CutGuideLines(PrintGeometry g)
    {
        var lines = new List<GuideLine>();
        if (!g.Fits) return lines;
        var totalW = g.Cols * g.CardW + (g.Cols - 1) * g.GapX;
        var totalH = g.Rows * g.CardH + (g.Rows - 1) * g.GapY;
        static double r2(double v) => Math.Round(v, 3);

        // Vertical guide: centre of the gap between the two columns, spanning the full card block height.
        var vx = g.PadX + g.CardW + g.GapX / 2.0;
        lines.Add(new GuideLine { X1 = r2(vx), Y1 = r2(g.PadY), X2 = r2(vx), Y2 = r2(g.PadY + totalH) });

        // Horizontal guides: centre of each gap between consecutive rows, spanning the full card block width.
        for (var r = 1; r < g.Rows; r++)
        {
            var hy = g.PadY + r * g.CardH + (r - 0.5) * g.GapY;
            lines.Add(new GuideLine { X1 = r2(g.PadX), Y1 = r2(hy), X2 = r2(g.PadX + totalW), Y2 = r2(hy) });
        }
        return lines;
    }

    /// <summary>Approved pairs in pair order, each repeated by its quantity (deterministic).</summary>
    public static List<CopyItem> ExpandCopies(Job job)
    {
        var list = new List<CopyItem>();
        foreach (var pair in job.Pairs.Where(p => p.Locked))
        {
            var qty = JobWorkflow.QtyOf(job, pair.Id);
            for (var c = 0; c < qty; c++) list.Add(new CopyItem { PairId = pair.Id, CopyIndex = c });
        }
        return list;
    }

    public static PrintPlan Build(Job job, bool cutGuides = true)
    {
        var g = Geometry(job.Layout);
        var copies = ExpandCopies(job);
        var pagesPerSide = copies.Count > 0 ? (int)Math.Ceiling(copies.Count / (double)g.Layout) : 0;
        var pages = new List<PlanPage>();

        for (var p = 0; p < pagesPerSide; p++)
        {
            var start = p * g.Layout;
            foreach (var side in new[] { "front", "back" })
            {
                var slots = new List<PlanSlot?>();
                for (var i = 0; i < g.Layout; i++)
                {
                    // Back pages place the mirrored copy in grid slot i so fronts and backs align after a long-edge flip.
                    var idx = side == "back" ? MirrorSlot(i) : i;
                    var copyIndex = start + idx;
                    if (copyIndex >= copies.Count) { slots.Add(null); continue; }
                    var item = copies[copyIndex];
                    var pair = JobWorkflow.FindPair(job, item.PairId);
                    if (pair == null) { slots.Add(null); continue; }
                    var card = side == "front"
                        ? JobWorkflow.FindCard(job, "front", pair.Front)
                        : JobWorkflow.FindCard(job, "back", pair.Back);
                    if (card == null) { slots.Add(null); continue; }
                    slots.Add(new PlanSlot
                    {
                        PairId = pair.Id,
                        CopyNo = copyIndex + 1,
                        CardUid = card.Uid,
                        CardNum = card.Num,
                        Image = card.Image,
                        Thumb = card.Thumb,
                        Label = card.Label,
                        Sub = card.Sub,
                        Demo = card.Demo,
                        Rot = card.Rot,
                        Uncertain = card.Uncertain,
                        Side = side
                    });
                }
                pages.Add(new PlanPage
                {
                    Side = side,
                    SheetIndex = p,
                    PageIndex = pages.Count,
                    Slots = slots
                });
            }
        }

        return new PrintPlan
        {
            Layout = g.Layout,
            PerSheet = g.Layout,
            Rows = g.Rows,
            PagesPerSide = pagesPerSide,
            Sheets = pagesPerSide,
            TotalCopies = copies.Count,
            PaperW = PaperW,
            PaperH = PaperH,
            CardW = CardW,
            CardH = CardH,
            GapX = g.GapX,
            GapY = g.GapY,
            PadX = g.PadX,
            PadY = g.PadY,
            Fits = g.Fits,
            CutGuides = cutGuides,
            Guides = cutGuides ? CutGuideLines(g) : new List<GuideLine>(),
            Pages = pages
        };
    }

    /// <summary>Human-readable layout fit text shown in Print settings and Settings.</summary>
    public static string LayoutFitText(int layout)
    {
        var g = Geometry(layout);
        static string Mm(double v) => (Math.Round(v * 10) / 10).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);
        var fit = g.Fits ? "fits A4 portrait." : "does not fit A4.";
        return $"{g.Layout} pairs per A4 sheet — 2 × {g.Rows} cards at ID-1 85.60 × 53.98 mm (not stretched) · {g.GapX} mm gaps · margins {Mm(g.PadX)} mm sides, {Mm(g.PadY)} mm top/bottom — {fit}";
    }
}
