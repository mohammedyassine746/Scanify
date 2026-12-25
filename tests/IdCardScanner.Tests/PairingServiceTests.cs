using IdCardScanner.Core.Pairing;
using IdCardScanner.Core.Workflow;
using Xunit;

namespace IdCardScanner.Tests;

public class PairingServiceTests
{
    [Fact]
    public void Compute_PairsCardsByNearestBedPosition()
    {
        var job = Build.WithCards(2, 2);
        // Fronts sit top-left and bottom-right; backs are stored in the opposite order.
        job.Fronts[0].X = 0.05; job.Fronts[0].Y = 0.10;
        job.Fronts[1].X = 0.50; job.Fronts[1].Y = 0.55;
        job.Backs[0].X = 0.52; job.Backs[0].Y = 0.57;   // near F2
        job.Backs[1].X = 0.07; job.Backs[1].Y = 0.12;   // near F1

        var suggestions = PairingService.Compute(job);

        Assert.Equal(2, suggestions.Count);
        Assert.Contains(suggestions, s => s.FrontUid == "F1" && s.BackUid == "B2" && s.Confident);
        Assert.Contains(suggestions, s => s.FrontUid == "F2" && s.BackUid == "B1" && s.Confident);
        Assert.All(suggestions, s => Assert.True(s.Distance <= PairingService.ConfidentDistance));
        // Computing suggestions never mutates the job.
        Assert.Empty(job.Pairs);
    }

    [Fact]
    public void Compute_LeavesDistantCardsUnpaired_AndNeverReusesACard()
    {
        var job = Build.WithCards(2, 2);
        job.Fronts[0].X = 0.02; job.Fronts[0].Y = 0.02;
        job.Fronts[1].X = 0.30; job.Fronts[1].Y = 0.02;
        job.Backs[0].X = 0.04; job.Backs[0].Y = 0.04;   // close to both fronts, closer to F1
        job.Backs[1].X = 0.90; job.Backs[1].Y = 0.90;   // far away from everything

        var suggestions = PairingService.Compute(job);

        var only = Assert.Single(suggestions);
        Assert.Equal("F1", only.FrontUid);
        Assert.Equal("B1", only.BackUid);
    }

    [Fact]
    public void Compute_MarksShiftsBeyondConfidenceAsUncertainSuggestions()
    {
        var job = Build.WithCards(1, 1);
        // Centre distance ~0.30 (below MaxSuggestionDistance 0.45, above ConfidentDistance 0.12).
        job.Fronts[0].X = 0.0; job.Fronts[0].Y = 0.0;
        job.Backs[0].X = 0.10; job.Backs[0].Y = 0.10;
        job.Fronts[0].W = 0.40; job.Fronts[0].H = 0.40;
        job.Backs[0].W = 0.40; job.Backs[0].H = 0.40;
        // Centres: front (0.20, 0.20), back (0.30, 0.30) -> distance ~0.141 > 0.12
        var s = Assert.Single(PairingService.Compute(job));
        Assert.False(s.Confident);
        Assert.True(s.Distance > PairingService.ConfidentDistance);
        Assert.True(s.Distance <= PairingService.MaxSuggestionDistance);
    }

    [Fact]
    public void Compute_WithoutPositions_FallsBackToScanOrder()
    {
        var job = Build.WithCards(2, 2);
        foreach (var c in job.Fronts.Concat(job.Backs)) { c.X = 0; c.Y = 0; c.W = 0; c.H = 0; }

        var suggestions = PairingService.Compute(job);

        Assert.Equal(2, suggestions.Count);
        Assert.Equal(("F1", "B1"), (suggestions[0].FrontUid, suggestions[0].BackUid));
        Assert.Equal(("F2", "B2"), (suggestions[1].FrontUid, suggestions[1].BackUid));
        Assert.All(suggestions, s => { Assert.False(s.Confident); Assert.Equal(0, s.Distance); });
    }

    [Fact]
    public void Compute_OnlyConsidersUnpairedCards()
    {
        var job = Build.WithPairs(2);
        job.Pairs.RemoveAt(1); // P1 (F1-B1) stays, F2 and B2 are free
        var suggestions = PairingService.Compute(job);
        var s = Assert.Single(suggestions);
        Assert.Equal("F2", s.FrontUid);
        Assert.Equal("B2", s.BackUid);
    }

    [Fact]
    public void ApplySuggestions_AddsUnlockedSuggestedPairs_WithDefaultQuantity()
    {
        var job = Build.WithCards(2, 2);
        var created = PairingService.ApplySuggestions(job);

        Assert.Equal(2, created.Count);
        Assert.All(created, p => { Assert.False(p.Locked); Assert.True(p.Suggested); });
        Assert.Equal(2, job.Pairs.Count);
        Assert.Equal(1, job.Qty["P1"]);
        Assert.Equal(1, job.Qty["P2"]);
        Assert.Equal(("F1", "B1"), (job.Pairs[0].Front, job.Pairs[0].Back));
        Assert.Equal(("F2", "B2"), (job.Pairs[1].Front, job.Pairs[1].Back));

        // Running again finds nothing new to suggest.
        Assert.Empty(PairingService.ApplySuggestions(job));
    }

    [Fact]
    public void ApplySuggestions_NeverTouchesExistingOrLockedPairs()
    {
        var job = Build.WithCards(3, 3);
        JobWorkflow.PairCards(job, "F2", "B2");
        JobWorkflow.ApprovePair(job, "P1");
        JobWorkflow.SetQty(job, "P1", 4);

        var created = PairingService.ApplySuggestions(job);

        Assert.Equal(2, created.Count);
        Assert.All(created, p => Assert.True(p.Suggested));
        var locked = JobWorkflow.FindPair(job, "P1")!;
        Assert.True(locked.Locked);
        Assert.Equal("F2", locked.Front);
        Assert.Equal("B2", locked.Back);
        Assert.Equal(4, job.Qty["P1"]);
        // Remaining pairs cover the remaining cards one-to-one.
        Assert.Equal(new[] { "F1", "F3" }, created.Select(p => p.Front).OrderBy(x => x).ToArray());
        Assert.Equal(new[] { "B1", "B3" }, created.Select(p => p.Back).OrderBy(x => x).ToArray());
        Assert.Equal(3, job.Pairs.Count);
        Assert.All(job.Pairs, p => Assert.Equal(1, job.Qty[p.Id] == 4 ? 1 : job.Qty[p.Id]));
    }

    [Fact]
    public void Compute_UsesOnlyPositions_NotLabelsOrDemoNames()
    {
        // Demo fixture backs are shuffled: position-based suggestions pair F1 with B5 (wrong person).
        var job = Build.WithCards(4, 4);
        job.Backs[0].Label = "SARA BOUAZZA";
        job.Backs[1].Label = "AMINA BENALI";
        job.Backs[2].Label = "NABIL KHELLAF";
        job.Backs[3].Label = "KARIM MANSOUR";
        foreach (var c in job.Fronts.Concat(job.Backs)) { c.Demo = true; c.Label ??= "AMINA BENALI"; }

        var suggestions = PairingService.Compute(job);

        Assert.Equal(4, suggestions.Count);
        Assert.All(suggestions, s => Assert.True(s.Confident));
        Assert.Equal(("F1", "B1"), (suggestions[0].FrontUid, suggestions[0].BackUid));
        Assert.Equal(("F2", "B2"), (suggestions[1].FrontUid, suggestions[1].BackUid));
        Assert.Equal(("F3", "B3"), (suggestions[2].FrontUid, suggestions[2].BackUid));
        Assert.Equal(("F4", "B4"), (suggestions[3].FrontUid, suggestions[3].BackUid));
    }
}
