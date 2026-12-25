using System.Text.RegularExpressions;
using IdCardScanner.Core.Workflow;
using Xunit;

namespace IdCardScanner.Tests;

public class JobWorkflowTests
{
    [Fact]
    public void CreateNew_UsesRandomIdAndSafeDefaults()
    {
        var a = JobWorkflow.CreateNew();
        var b = JobWorkflow.CreateNew();
        Assert.Matches(new Regex("^ID-[0-9A-F]{6}$"), a.Id);
        Assert.NotEqual(a.Id, b.Id);
        Assert.Equal(1, a.Count);
        Assert.Equal("single", a.Mode);
        Assert.Equal(10, a.Layout);
        Assert.Empty(a.Fronts);
        Assert.Empty(a.Pairs);
        Assert.False(a.Printed);
        Assert.False(a.IsDemo);
    }

    [Theory]
    [InlineData(0, 1, "single")]
    [InlineData(1, 1, "single")]
    [InlineData(2, 2, "batch")]
    [InlineData(4, 4, "batch")]
    [InlineData(99, 20, "batch")]
    public void SetCount_ClampsToOneThroughTwentyAndSetsMode(int input, int expected, string mode)
    {
        var job = Build.WithCards(0, 0);
        JobWorkflow.SetCount(job, input);
        Assert.Equal(expected, job.Count);
        Assert.Equal(mode, job.Mode);
    }

    [Fact]
    public void PairCards_CreatesUnlockedPair_AndReplacesPreviousPairings()
    {
        var job = Build.WithCards(2, 2);
        var r1 = JobWorkflow.PairCards(job, "F1", "B1");
        var r2 = JobWorkflow.PairCards(job, "F2", "B2");
        Assert.True(r1.Ok);
        Assert.True(r2.Ok);
        Assert.Equal(2, job.Pairs.Count);
        Assert.All(job.Pairs, p => Assert.False(p.Locked));
        Assert.Equal(1, job.Qty["P1"]);
        Assert.Equal(1, job.Qty["P2"]);

        // Approve P1 and give it a custom quantity, then unlock it and re-pair F1 with B2.
        JobWorkflow.ApprovePair(job, "P1");
        JobWorkflow.SetQty(job, "P1", 7);
        JobWorkflow.UnlockPair(job, "P1");
        job.Printed = true;

        var r3 = JobWorkflow.PairCards(job, "F1", "B2");
        Assert.True(r3.Ok);
        Assert.Contains("replaced", r3.Message);
        var pair = Assert.Single(job.Pairs);
        Assert.Equal("F1", pair.Front);
        Assert.Equal("B2", pair.Back);
        Assert.False(pair.Locked);
        Assert.False(pair.Suggested);
        Assert.Equal(1, job.Qty[pair.Id]);
        Assert.False(job.Printed);
        // Only the new pair's quantity remains (the replaced pairs' quantities are gone).
        Assert.Single(job.Qty);
        Assert.Equal(1, job.Qty[pair.Id]);
    }

    [Fact]
    public void PairCards_RejectsCardsInLockedPairs_AndUnknownCards()
    {
        var job = Build.WithPairs(2);
        JobWorkflow.ApprovePair(job, "P1");

        var lockedFront = JobWorkflow.PairCards(job, "F1", "B2");
        Assert.False(lockedFront.Ok);
        Assert.Contains("locked", lockedFront.Message, StringComparison.OrdinalIgnoreCase);

        var lockedBack = JobWorkflow.PairCards(job, "F2", "B1");
        Assert.False(lockedBack.Ok);
        Assert.Equal(2, job.Pairs.Count);

        var missing = JobWorkflow.PairCards(job, "F9", "B1");
        Assert.False(missing.Ok);
        Assert.Equal("error", missing.Level);

        // Pairing the same two cards again is a harmless no-op.
        var same = JobWorkflow.PairCards(job, "F2", "B2");
        Assert.True(same.Ok);
        Assert.Equal(2, job.Pairs.Count);
    }

    [Fact]
    public void Unpair_RefusesLockedPair_AndRemovesUnlockedPairWithQuantity()
    {
        var job = Build.WithPairs(2);
        JobWorkflow.ApprovePair(job, "P1");

        var refused = JobWorkflow.Unpair(job, "P1");
        Assert.False(refused.Ok);
        Assert.Equal(2, job.Pairs.Count);

        JobWorkflow.SetQty(job, "P2", 3);
        job.Printed = true;
        var removed = JobWorkflow.Unpair(job, "P2");
        Assert.True(removed.Ok);
        Assert.Equal("P1", Assert.Single(job.Pairs).Id);
        Assert.DoesNotContain("P2", job.Qty.Keys);
        Assert.False(job.Printed);
        Assert.Single(JobWorkflow.UnpairedFronts(job)); // only F2 is free; F1 stays paired
        Assert.Single(JobWorkflow.UnpairedBacks(job));  // only B2 is free; B1 stays paired
    }

    [Fact]
    public void ApproveAndUnlock_ToggleLock_AndSeedQuantity()
    {
        var job = Build.WithPairs(1);
        job.Qty.Clear();
        Assert.Equal(1, JobWorkflow.QtyOf(job, "P1")); // default when missing

        var approved = JobWorkflow.ApprovePair(job, "P1");
        Assert.True(approved.Ok);
        Assert.True(job.Pairs[0].Locked);
        Assert.False(job.Pairs[0].Suggested);
        Assert.True(job.Qty.ContainsKey("P1"));

        var again = JobWorkflow.ApprovePair(job, "P1");
        Assert.True(again.Ok);
        Assert.Equal("info", again.Level);

        job.Printed = true;
        var unlocked = JobWorkflow.UnlockPair(job, "P1");
        Assert.True(unlocked.Ok);
        Assert.False(job.Pairs[0].Locked);
        Assert.False(job.Printed);

        var missing = JobWorkflow.ApprovePair(job, "P404");
        Assert.False(missing.Ok);
        Assert.False(JobWorkflow.UnlockPair(job, "P404").Ok);
    }

    [Fact]
    public void ApproveAll_Guards_CountMismatch_NeedsConfirm_ThenLocksAllPairs()
    {
        var empty = Build.WithCards(0, 0);
        Assert.False(JobWorkflow.ApproveAll(empty, false).Ok);

        var mismatch = Build.WithPairs(2);
        mismatch.Backs.RemoveAt(1); // 2 fronts vs 1 back
        JobWorkflow.CleanPairs(mismatch);
        var mm = JobWorkflow.ApproveAll(mismatch, true);
        Assert.False(mm.Ok);
        Assert.Equal("COUNT_MISMATCH", mm.Code);
        Assert.False(mismatch.Pairs[0].Locked);

        // Equal counts but one front and one back left unpaired.
        var partial = Build.WithCards(2, 2);
        JobWorkflow.PairCards(partial, "F1", "B1");
        var need = JobWorkflow.ApproveAll(partial, allowUnpaired: false);
        Assert.False(need.Ok);
        Assert.Equal("NEEDS_CONFIRM", need.Code);
        Assert.False(partial.Pairs[0].Locked);

        partial.Printed = true;
        var ok = JobWorkflow.ApproveAll(partial, allowUnpaired: true);
        Assert.True(ok.Ok);
        Assert.True(partial.Pairs[0].Locked);
        Assert.False(partial.Pairs[0].Suggested);
        Assert.False(partial.Printed);

        // No pairs at all cannot be approved.
        var noPairs = Build.WithCards(2, 2);
        var none = JobWorkflow.ApproveAll(noPairs, true);
        Assert.False(none.Ok);
        Assert.Null(none.Code);
    }

    [Fact]
    public void SetQty_RequiresLockedPair_ClampsRoundsAndResetsPrinted()
    {
        var job = Build.WithPairs(1);
        var unlocked = JobWorkflow.SetQty(job, "P1", 4);
        Assert.False(unlocked.Ok);
        Assert.Equal(1, JobWorkflow.QtyOf(job, "P1"));

        JobWorkflow.ApprovePair(job, "P1");
        job.Printed = true;
        Assert.True(JobWorkflow.SetQty(job, "P1", 5).Ok);
        Assert.Equal(5, job.Qty["P1"]);
        Assert.False(job.Printed);

        job.Printed = true;
        JobWorkflow.SetQty(job, "P1", 5000);
        Assert.Equal(JobWorkflow.MaxCopies, job.Qty["P1"]); // 999
        Assert.False(job.Printed);

        JobWorkflow.SetQty(job, "P1", -3);
        Assert.Equal(0, job.Qty["P1"]);

        JobWorkflow.SetQty(job, "P1", 2.5);
        Assert.Equal(3, job.Qty["P1"]); // away-from-zero rounding

        JobWorkflow.SetQty(job, "P1", double.NaN);
        Assert.Equal(3, job.Qty["P1"]); // NaN keeps the previous value

        job.Printed = true;
        var same = JobWorkflow.SetQty(job, "P1", 3);
        Assert.True(same.Ok);
        Assert.True(job.Printed); // no actual change -> export stays valid

        Assert.False(JobWorkflow.SetQty(job, "P404", 1).Ok);
    }

    [Fact]
    public void ChangePairSide_Reassigns_RejectsCardsPairedElsewhere_AndEmptyUidUnpairs()
    {
        var job = Build.WithCards(3, 2);
        JobWorkflow.PairCards(job, "F1", "B1");
        JobWorkflow.PairCards(job, "F2", "B2");
        // P1 = F1-B1, P2 = F2-B2, F3 is free.

        var taken = JobWorkflow.ChangePairSide(job, "P1", "front", "F2");
        Assert.False(taken.Ok);
        Assert.Equal("F1", JobWorkflow.FindPair(job, "P1")!.Front);

        var takenBack = JobWorkflow.ChangePairSide(job, "P1", "back", "B2");
        Assert.False(takenBack.Ok);

        job.Printed = true;
        var moved = JobWorkflow.ChangePairSide(job, "P1", "front", "F3");
        Assert.True(moved.Ok);
        Assert.Equal("F3", JobWorkflow.FindPair(job, "P1")!.Front);
        Assert.False(JobWorkflow.FindPair(job, "P1")!.Suggested);
        Assert.False(job.Printed);

        var noop = JobWorkflow.ChangePairSide(job, "P1", "front", "F3");
        Assert.True(noop.Ok);

        var badSide = JobWorkflow.ChangePairSide(job, "P1", "left", "F1");
        Assert.False(badSide.Ok);

        var cleared = JobWorkflow.ChangePairSide(job, "P1", "back", "");
        Assert.True(cleared.Ok);
        Assert.Null(JobWorkflow.FindPair(job, "P1"));
        Assert.DoesNotContain("P1", job.Qty.Keys);

        JobWorkflow.ApprovePair(job, "P2");
        var locked = JobWorkflow.ChangePairSide(job, "P2", "front", "");
        Assert.False(locked.Ok);
    }

    [Fact]
    public void RotateCard_NormalisesQuarterTurns_UnlocksPair_AndClearsUncertainFlag()
    {
        var job = Build.WithPairs(1);
        job.Fronts[0].Uncertain = true;
        JobWorkflow.ApprovePair(job, "P1");

        var r1 = JobWorkflow.RotateCard(job, "front", "F1", -90);
        Assert.True(r1.Ok);
        Assert.Equal(270, job.Fronts[0].Rot);
        Assert.False(job.Fronts[0].Uncertain);
        Assert.False(job.Pairs[0].Locked);

        JobWorkflow.RotateCard(job, "front", "F1", 90);
        Assert.Equal(0, job.Fronts[0].Rot);
        JobWorkflow.RotateCard(job, "front", "F1", 180);
        Assert.Equal(180, job.Fronts[0].Rot);

        job.Printed = true;
        JobWorkflow.RotateCard(job, "back", "B1", 90);
        Assert.Equal(90, job.Backs[0].Rot);
        Assert.False(job.Printed);

        Assert.False(JobWorkflow.RotateCard(job, "front", "F404", 90).Ok);
    }

    [Fact]
    public void DeleteCard_RemovesItsPair_RelabelsRemainingCards_AndResetsPrinted()
    {
        var job = Build.WithCards(3, 2);
        JobWorkflow.PairCards(job, "F2", "B1");
        JobWorkflow.ApprovePair(job, "P1");
        JobWorkflow.SetQty(job, "P1", 4);
        job.Printed = true;

        var result = JobWorkflow.DeleteCard(job, "front", "F2");
        Assert.True(result.Ok);
        Assert.Equal(new[] { "F1", "F3" }, job.Fronts.Select(c => c.Uid).ToArray());
        Assert.Equal(new[] { 1, 2 }, job.Fronts.Select(c => c.Num).ToArray());
        Assert.Empty(job.Pairs);
        Assert.Empty(job.Qty);
        Assert.False(job.Printed);
        Assert.Equal(2, job.Backs.Count);

        Assert.False(JobWorkflow.DeleteCard(job, "back", "B9").Ok);
    }

    [Fact]
    public void EveryPrintAffectingMutation_ResetsPrinted()
    {
        static void AssertResets(Action<IdCardScanner.Core.Models.Job> act)
        {
            var job = Build.WithPairs(3);
            JobWorkflow.ApprovePair(job, "P1"); // P1 locked; P2 (F2-B2) and P3 (F3-B3) stay unlocked
            JobWorkflow.SetQty(job, "P1", 2);
            job.Printed = true;
            act(job);
            Assert.False(job.Printed);
        }

        AssertResets(j => JobWorkflow.PairCards(j, "F2", "B3"));   // replaces the unlocked P2 and P3
        AssertResets(j => JobWorkflow.Unpair(j, "P3"));
        AssertResets(j => JobWorkflow.ApprovePair(j, "P3"));
        AssertResets(j => JobWorkflow.UnlockPair(j, "P1"));
        AssertResets(j => JobWorkflow.ChangePairSide(j, "P3", "back", ""));
        AssertResets(j => JobWorkflow.ApproveAll(j, true));
        AssertResets(j => JobWorkflow.SetQty(j, "P1", 5));
        AssertResets(j => JobWorkflow.SetLayout(j, 4));
        AssertResets(j => JobWorkflow.RotateCard(j, "front", "F1", 90));
        AssertResets(j => JobWorkflow.DeleteCard(j, "back", "B3"));
    }

    [Fact]
    public void SetLayout_AcceptsOnlySupportedLayouts()
    {
        var job = Build.WithPairs(1);
        job.Printed = true;
        JobWorkflow.SetLayout(job, 4);
        Assert.Equal(4, job.Layout);
        Assert.False(job.Printed);
        JobWorkflow.SetLayout(job, 7);
        Assert.Equal(10, job.Layout);
        JobWorkflow.SetLayout(job, 2);
        Assert.Equal(2, job.Layout);
    }

    [Fact]
    public void CleanPairs_RemovesOrphansDuplicatesAndStrayQuantities()
    {
        var job = Build.WithCards(2, 2);
        job.Pairs.Add(new IdCardScanner.Core.Models.Pair { Id = "P1", Front = "F1", Back = "B1" });
        job.Pairs.Add(new IdCardScanner.Core.Models.Pair { Id = "P2", Front = "F1", Back = "B2" }); // front reused
        job.Pairs.Add(new IdCardScanner.Core.Models.Pair { Id = "P3", Front = "F9", Back = "B2" }); // missing front
        job.Qty["P1"] = 5000;
        job.Qty["P2"] = 2;
        job.Qty["P3"] = 3;
        job.Qty["PX"] = 9;

        var changed = JobWorkflow.CleanPairs(job);

        Assert.True(changed);
        var kept = Assert.Single(job.Pairs);
        Assert.Equal("P1", kept.Id);
        Assert.Equal(999, job.Qty["P1"]);
        Assert.Equal(new[] { "P1" }, job.Qty.Keys.ToArray());
    }

    [Fact]
    public void Summarize_ReportsCountsPagesAndProgressFlags()
    {
        var job = Build.WithPairs(4, layout: 4);
        JobWorkflow.ApprovePair(job, "P1");
        JobWorkflow.ApprovePair(job, "P2");
        JobWorkflow.SetQty(job, "P1", 5);
        JobWorkflow.SetQty(job, "P2", 0);

        var plan = IdCardScanner.Core.Layout.PrintPlanner.Build(job, true);
        var s = JobWorkflow.Summarize(job, plan.TotalCopies);

        Assert.Equal(2, s.ApprovedPairs);
        Assert.Equal(2, s.PendingPairs);
        Assert.Equal(4, s.TotalPairs);
        Assert.Equal(5, s.ApprovedTotal);
        Assert.Equal(5, s.TotalCopies);
        Assert.Equal(1, s.Excluded);
        Assert.Equal(2, s.PagesPerSide);
        Assert.Equal(2, s.Sheets);
        Assert.False(s.CountMismatch);
        Assert.False(s.AllLocked);
        Assert.True(s.CanApproveAll); // equal counts and at least one pair — approving all still asks about the unlocked pairs
        Assert.Equal(0, s.UnpairedFronts);
        Assert.Equal(0, s.UnpairedBacks);
        Assert.Equal(new[] { true, true, false, false, false }, s.Progress);

        // Unpaired cards + pending pairs are review items.
        var partial = Build.WithCards(3, 2);
        JobWorkflow.PairCards(partial, "F1", "B1");
        var ps = JobWorkflow.Summarize(partial, 0);
        Assert.True(ps.CountMismatch);
        Assert.Equal(2, ps.UnpairedFronts); // F2 and F3
        Assert.Equal(1, ps.UnpairedBacks);  // B2
        Assert.False(ps.CanApproveAll);
        Assert.Equal(1 + 3, ps.ReviewItems); // 1 pending pair + 3 unpaired cards
        Assert.Equal(0, ps.PagesPerSide);
        Assert.Equal(new[] { true, true, false, false, false }, ps.Progress);

        // All locked with copies > 0 lights step 4; Printed lights step 5.
        var full = Build.WithPairs(2, layout: 4);
        Build.LockAll(full);
        full.Printed = true;
        var fs = JobWorkflow.Summarize(full, 2);
        Assert.True(fs.AllLocked);
        Assert.True(fs.CanApproveAll);
        Assert.Equal(new[] { true, true, true, true, true }, fs.Progress);
        Assert.Equal(1, fs.PagesPerSide);
    }

    [Fact]
    public void Relabel_NumbersFrontsAndBacksSeparately()
    {
        var job = Build.WithCards(3, 2);
        job.Fronts[0].Num = 99;
        job.Backs[1].Num = 99;
        JobWorkflow.Relabel(job);
        Assert.Equal(new[] { 1, 2, 3 }, job.Fronts.Select(c => c.Num).ToArray());
        Assert.Equal(new[] { 1, 2 }, job.Backs.Select(c => c.Num).ToArray());
    }

    [Fact]
    public void CardNameAndPairDisplayName_UseLabelWhenPresent()
    {
        var job = Build.WithPairs(2);
        Assert.Equal("Front scan 01", JobWorkflow.CardName(job.Fronts[0]));
        Assert.Equal("Front 01", JobWorkflow.CardLabel(job.Fronts[0]));
        Assert.Equal("Card pair 1", JobWorkflow.PairDisplayName(job, job.Pairs[0]));

        job.Fronts[0].Demo = true;
        job.Fronts[0].Label = "AMINA BENALI";
        Assert.Equal("AMINA BENALI", JobWorkflow.CardName(job.Fronts[0]));
        Assert.Equal("AMINA BENALI", JobWorkflow.PairDisplayName(job, job.Pairs[0]));
    }
}
