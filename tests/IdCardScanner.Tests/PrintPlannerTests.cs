using IdCardScanner.Core.Layout;
using IdCardScanner.Core.Workflow;
using Xunit;

namespace IdCardScanner.Tests;

public class PrintPlannerTests
{
    [Theory]
    [InlineData(10, 5, 5.55)]
    [InlineData(8, 4, 34.54)]
    [InlineData(6, 3, 63.53)]
    [InlineData(4, 2, 92.52)]
    [InlineData(2, 1, 121.51)]
    public void Geometry_MatchesTheSpecifiedLayouts(int layout, int rows, double padY)
    {
        var g = PrintPlanner.Geometry(layout);
        Assert.Equal(layout, g.Layout);
        Assert.Equal(2, g.Cols);
        Assert.Equal(rows, g.Rows);
        Assert.Equal(210, g.PaperW);
        Assert.Equal(297, g.PaperH);
        Assert.Equal(85.6, g.CardW);
        Assert.Equal(53.98, g.CardH);
        Assert.Equal(4, g.GapX);
        Assert.Equal(4, g.GapY);
        Assert.Equal(17.4, g.PadX, 3);
        Assert.Equal(padY, g.PadY, 3);
        Assert.True(g.Fits);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(5)]
    [InlineData(7)]
    [InlineData(9)]
    [InlineData(12)]
    [InlineData(100)]
    public void Geometry_UnsupportedLayoutsFallBackToTen(int layout)
    {
        var g = PrintPlanner.Geometry(layout);
        Assert.Equal(10, g.Layout);
        Assert.Equal(5, g.Rows);
    }

    [Fact]
    public void SlotOrigins_UseRowMajorTwoColumnGrid()
    {
        var g = PrintPlanner.Geometry(10);
        var (x0, y0) = g.SlotOrigin(0);
        Assert.Equal(17.4, x0, 3);
        Assert.Equal(5.55, y0, 3);

        var (x1, y1) = g.SlotOrigin(1);
        Assert.Equal(17.4 + 85.6 + 4, x1, 3); // 107.0
        Assert.Equal(y0, y1, 3);

        var (x2, y2) = g.SlotOrigin(2);
        Assert.Equal(x0, x2, 3);
        Assert.Equal(y0 + 53.98 + 4, y2, 3);

        var (_, yLast) = g.SlotOrigin(9);
        Assert.Equal(y0 + 4 * (53.98 + 4), yLast, 3);
        // Bottom margin equals the top margin.
        Assert.Equal(297, yLast + 53.98 + g.PadY, 3);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(1, 0)]
    [InlineData(2, 3)]
    [InlineData(3, 2)]
    [InlineData(8, 9)]
    [InlineData(9, 8)]
    public void MirrorSlot_SwapsLeftAndRightWithinTheRow(int slot, int expected)
    {
        Assert.Equal(expected, PrintPlanner.MirrorSlot(slot));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(8)]
    [InlineData(6)]
    [InlineData(4)]
    [InlineData(2)]
    public void CutGuides_AreOnePerGap_AndNeverTouchACard(int layout)
    {
        var g = PrintPlanner.Geometry(layout);
        var lines = PrintPlanner.CutGuideLines(g);
        Assert.Equal(g.Rows, lines.Count); // 1 vertical + (rows - 1) horizontal

        var verticals = lines.Where(l => Math.Abs(l.X1 - l.X2) < 1e-9).ToList();
        var horizontals = lines.Where(l => Math.Abs(l.Y1 - l.Y2) < 1e-9).ToList();
        Assert.Single(verticals);
        Assert.Equal(g.Rows - 1, horizontals.Count);

        // Vertical guide runs down the centre of the column gap.
        var v = verticals[0];
        Assert.Equal(17.4 + 85.6 + 2.0, v.X1, 3); // 105.0 mm
        Assert.Equal(g.PadY, Math.Min(v.Y1, v.Y2), 3);
        Assert.Equal(g.PadY + g.Rows * 53.98 + (g.Rows - 1) * 4, Math.Max(v.Y1, v.Y2), 3);

        // Horizontal guides run through the centre of each row gap, left to right card edge.
        for (var r = 1; r < g.Rows; r++)
        {
            var h = horizontals[r - 1];
            var expectedY = g.PadY + r * 53.98 + (r - 0.5) * 4;
            Assert.Equal(expectedY, h.Y1, 3);
            Assert.Equal(g.PadX, Math.Min(h.X1, h.X2), 3);
            Assert.Equal(g.PadX + 2 * 85.6 + 4, Math.Max(h.X1, h.X2), 3);
        }

        // No guide segment passes through the interior of any card rectangle.
        for (var i = 0; i < g.Layout; i++)
        {
            var (cx, cy, cw, ch) = g.SlotRect(i);
            foreach (var l in lines)
            {
                if (Math.Abs(l.X1 - l.X2) < 1e-9)
                {
                    var inside = l.X1 > cx + 1e-6 && l.X1 < cx + cw - 1e-6 &&
                                 Math.Max(Math.Min(l.Y1, l.Y2), cy) < Math.Min(Math.Max(l.Y1, l.Y2), cy + ch) - 1e-6;
                    Assert.False(inside, $"Vertical guide crosses card slot {i} in layout {layout}.");
                }
                else
                {
                    var inside = l.Y1 > cy + 1e-6 && l.Y1 < cy + ch - 1e-6 &&
                                 Math.Max(Math.Min(l.X1, l.X2), cx) < Math.Min(Math.Max(l.X1, l.X2), cx + cw) - 1e-6;
                    Assert.False(inside, $"Horizontal guide crosses card slot {i} in layout {layout}.");
                }
            }
        }
    }

    [Fact]
    public void Build_WithNoApprovedCopies_ProducesAnEmptyPlan()
    {
        var unlocked = Build.WithPairs(2);
        var p1 = PrintPlanner.Build(unlocked, true);
        Assert.Equal(0, p1.TotalCopies);
        Assert.Equal(0, p1.PagesPerSide);
        Assert.Empty(p1.Pages);
        Assert.NotEmpty(p1.Guides); // guides depend only on the layout

        var zero = Build.WithPairs(2);
        Build.LockAll(zero);
        zero.Qty["P1"] = 0;
        zero.Qty["P2"] = 0;
        var p2 = PrintPlanner.Build(zero, true);
        Assert.Equal(0, p2.TotalCopies);
        Assert.Empty(p2.Pages);
    }

    [Fact]
    public void Build_ExpandsLockedPairsByQuantity_InOrder_AndExcludesZeroAndUnlocked()
    {
        var job = Build.WithPairs(6, layout: 6);
        Build.LockAll(job);
        job.Pairs[5].Locked = false; // P6 excluded (not approved)
        job.Qty["P1"] = 3;
        job.Qty["P2"] = 2;
        job.Qty["P3"] = 1;
        job.Qty["P4"] = 1;
        job.Qty["P5"] = 0; // excluded (0 copies)
        job.Qty["P6"] = 9; // ignored: unlocked

        var copies = PrintPlanner.ExpandCopies(job);
        Assert.Equal(new[] { "P1", "P1", "P1", "P2", "P2", "P3", "P4" }, copies.Select(c => c.PairId).ToArray());
        Assert.Equal(new[] { 0, 1, 2, 0, 1, 0, 0 }, copies.Select(c => c.CopyIndex).ToArray());

        var plan = PrintPlanner.Build(job, true);
        Assert.Equal(6, plan.PerSheet);
        Assert.Equal(7, plan.TotalCopies);
        Assert.Equal(2, plan.PagesPerSide);
        Assert.Equal(2, plan.Sheets);
        Assert.Equal(4, plan.Pages.Count);
        Assert.True(plan.Fits);

        // Page order: front 1, back 1, front 2, back 2 ...
        Assert.Equal(new[] { "front", "back", "front", "back" }, plan.Pages.Select(p => p.Side).ToArray());
        Assert.Equal(new[] { 0, 0, 1, 1 }, plan.Pages.Select(p => p.SheetIndex).ToArray());
        Assert.Equal(new[] { 0, 1, 2, 3 }, plan.Pages.Select(p => p.PageIndex).ToArray());

        var f1 = plan.Pages[0];
        Assert.Equal(new[] { "P1", "P1", "P1", "P2", "P2", "P3" }, f1.Slots.Select(s => s!.PairId).ToArray());
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, f1.Slots.Select(s => s!.CopyNo).ToArray());
        Assert.All(f1.Slots, s => Assert.Equal("front", s!.Side));
        Assert.Equal(new[] { "F1", "F1", "F1", "F2", "F2", "F3" }, f1.Slots.Select(s => s!.CardUid).ToArray());

        var f2 = plan.Pages[2];
        Assert.Equal("P4", f2.Slots[0]!.PairId);
        Assert.Equal(7, f2.Slots[0]!.CopyNo);
        Assert.All(f2.Slots.Skip(1), s => Assert.Null(s)); // blank slots on the last sheet stay empty

        var b2 = plan.Pages[3];
        Assert.Equal("P4", b2.Slots[1]!.PairId); // mirrored from slot 0
        Assert.Equal(7, b2.Slots[1]!.CopyNo);
        Assert.All(b2.Slots.Where((_, i) => i != 1), s => Assert.Null(s));
    }

    [Theory]
    [InlineData(10)]
    [InlineData(8)]
    [InlineData(6)]
    [InlineData(4)]
    [InlineData(2)]
    public void Build_BackPagesMirrorFrontPages_UsingTheBackCard(int layout)
    {
        var job = Build.WithPairs(layout, layout);
        Build.LockAll(job);
        // Give each pair a different quantity so every slot is distinguishable.
        for (var i = 0; i < layout; i++) job.Qty["P" + (i + 1)] = i + 1;

        var plan = PrintPlanner.Build(job, true);
        var expectedCopies = Enumerable.Range(1, layout).Sum();
        Assert.Equal(expectedCopies, plan.TotalCopies);
        Assert.Equal(2 * plan.PagesPerSide, plan.Pages.Count);

        for (var sheet = 0; sheet < plan.PagesPerSide; sheet++)
        {
            var front = plan.Pages.Single(p => p.SheetIndex == sheet && p.Side == "front");
            var back = plan.Pages.Single(p => p.SheetIndex == sheet && p.Side == "back");
            Assert.Equal(layout, front.Slots.Count);
            Assert.Equal(layout, back.Slots.Count);

            for (var i = 0; i < layout; i++)
            {
                // Slot i on the back holds the copy that was at slot i^1 on the front,
                // with that copy's back-side card; if the mirrored front slot is empty, so is this back slot.
                var fs = front.Slots[i];
                var bs = back.Slots[i];
                var mirrored = front.Slots[PrintPlanner.MirrorSlot(i)];
                if (mirrored == null)
                {
                    Assert.Null(bs);
                    continue;
                }
                Assert.NotNull(bs);
                Assert.Equal(mirrored.PairId, bs!.PairId);
                Assert.Equal(mirrored.CopyNo, bs.CopyNo);
                Assert.Equal("back", bs.Side);
                Assert.Equal("B" + int.Parse(bs.PairId[1..]), bs.CardUid);
                Assert.Equal("F" + int.Parse(mirrored.PairId[1..]), mirrored.CardUid);
            }
        }
    }

    [Fact]
    public void Build_LastSheetKeepsTrailingSlotsEmpty()
    {
        var job = Build.WithPairs(3, layout: 10);
        Build.LockAll(job);
        job.Qty["P1"] = 4; // total 6 copies on a 10-up sheet
        var plan = PrintPlanner.Build(job, true);

        Assert.Equal(1, plan.PagesPerSide);
        var front = plan.Pages[0];
        var back = plan.Pages[1];
        Assert.Equal(10, front.Slots.Count);
        Assert.Equal(6, front.Slots.Count(s => s != null));
        Assert.All(front.Slots.Skip(6), s => Assert.Null(s));
        // Mirroring a null slot (index 6 -> 7, 7 -> 6, 8 -> 9, 9 -> 8) keeps them empty.
        Assert.All(back.Slots.Skip(6), s => Assert.Null(s));
        Assert.NotNull(back.Slots[4]); // slot 4 mirrors front slot 5 (filled)
        Assert.NotNull(back.Slots[5]); // slot 5 mirrors front slot 4 (filled)
        Assert.Equal(front.Slots[5]!.PairId, back.Slots[4]!.PairId);
        Assert.Equal(front.Slots[4]!.PairId, back.Slots[5]!.PairId);
    }

    [Fact]
    public void Build_WithoutCutGuides_EmitsNoGuideLines()
    {
        var job = Build.WithPairs(2, layout: 4);
        Build.LockAll(job);
        var plan = PrintPlanner.Build(job, cutGuides: false);
        Assert.False(plan.CutGuides);
        Assert.Empty(plan.Guides);
        Assert.Equal(1, plan.PagesPerSide); // 2 copies fit on one 4-up sheet

        var withGuides = PrintPlanner.Build(job, cutGuides: true);
        Assert.True(withGuides.CutGuides);
        Assert.Equal(2, withGuides.Guides.Count); // 1 vertical + 1 horizontal for 2 rows
    }

    [Fact]
    public void Build_CopiesCardMetadataIntoSlots()
    {
        var job = Build.WithPairs(1, layout: 2);
        Build.LockAll(job);
        job.Fronts[0].Rot = 90;
        job.Fronts[0].Label = "AMINA BENALI";
        job.Fronts[0].Demo = true;
        job.Fronts[0].Uncertain = true;

        var plan = PrintPlanner.Build(job, true);
        var slot = plan.Pages[0].Slots[0]!;
        Assert.Equal("F1", slot.CardUid);
        Assert.Equal(1, slot.CardNum);
        Assert.Equal("cards/fronts/F1.png", slot.Image);
        Assert.Equal("thumbs/fronts/F1.jpg", slot.Thumb);
        Assert.Equal("AMINA BENALI", slot.Label);
        Assert.Equal(90, slot.Rot);
        Assert.True(slot.Demo);
        Assert.True(slot.Uncertain);
        Assert.Equal("front", slot.Side);
    }

    [Theory]
    [InlineData(10, "10 pairs per A4 sheet", "2 × 5 cards", "17.4 mm sides", "5.6 mm top/bottom", "fits A4 portrait")]
    [InlineData(8, "8 pairs per A4 sheet", "2 × 4 cards", "34.5 mm top/bottom", "fits A4 portrait")]
    [InlineData(6, "6 pairs per A4 sheet", "2 × 3 cards", "63.5 mm top/bottom", "fits A4 portrait")]
    [InlineData(4, "4 pairs per A4 sheet", "2 × 2 cards", "92.5 mm top/bottom", "fits A4 portrait")]
    [InlineData(2, "2 pairs per A4 sheet", "2 × 1 cards", "121.5 mm top/bottom", "fits A4 portrait")]
    public void LayoutFitText_DescribesGeometry(int layout, params string[] fragments)
    {
        var text = PrintPlanner.LayoutFitText(layout);
        foreach (var fragment in fragments) Assert.Contains(fragment, text);
        Assert.Contains("85.60 × 53.98 mm", text);
        Assert.Contains("4 mm gaps", text);
    }
}
