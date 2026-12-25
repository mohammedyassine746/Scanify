using IdCardScanner.Core.Contracts;
using IdCardScanner.Core.Models;

namespace IdCardScanner.Core.Workflow;

/// <summary>
/// Pure job workflow rules: scan-stage counters, pairing, approval locking, quantities.
/// The UI never mutates these directly; every change goes through here and is validated.
/// </summary>
public static class JobWorkflow
{
    public const int MaxCopies = 999;
    public static readonly int[] Layouts = { 10, 8, 6, 4, 2 };

    public static Job CreateNew(string? id = null)
    {
        var now = DateTime.UtcNow.ToString("O");
        return new Job
        {
            Id = id ?? RandomId(),
            Count = 1,
            Mode = "single",
            Layout = 10,
            CreatedAt = now,
            UpdatedAt = now
        };
    }

    public static string RandomId()
    {
        Span<byte> bytes = stackalloc byte[3];
        System.Security.Cryptography.RandomNumberGenerator.Fill(bytes);
        return "ID-" + Convert.ToHexString(bytes);
    }

    public static void Touch(Job job) => job.UpdatedAt = DateTime.UtcNow.ToString("O");

    // ---------- derived helpers ----------

    public static IEnumerable<Pair> ApprovedPairs(Job job) => job.Pairs.Where(p => p.Locked);
    public static bool AllLocked(Job job) => job.Pairs.Count > 0 && job.Pairs.All(p => p.Locked);
    public static Pair? FindPair(Job job, string id) => job.Pairs.FirstOrDefault(p => p.Id == id);
    public static Pair? PairOfCard(Job job, string uid) => job.Pairs.FirstOrDefault(p => p.Front == uid || p.Back == uid);
    public static Card? FindCard(Job job, string side, string uid) =>
        (side == "back" ? job.Backs : job.Fronts).FirstOrDefault(c => c.Uid == uid);
    public static Card? FindCardAny(Job job, string uid) =>
        job.Fronts.FirstOrDefault(c => c.Uid == uid) ?? job.Backs.FirstOrDefault(c => c.Uid == uid);

    public static List<Card> UnpairedFronts(Job job)
    {
        var used = job.Pairs.Select(p => p.Front).ToHashSet();
        return job.Fronts.Where(c => !used.Contains(c.Uid)).ToList();
    }

    public static List<Card> UnpairedBacks(Job job)
    {
        var used = job.Pairs.Select(p => p.Back).ToHashSet();
        return job.Backs.Where(c => !used.Contains(c.Uid)).ToList();
    }

    public static int QtyOf(Job job, string pairId) =>
        job.Qty.TryGetValue(pairId, out var q) ? Math.Clamp(q, 0, MaxCopies) : 1;

    public static int ApprovedTotal(Job job) => ApprovedPairs(job).Sum(p => QtyOf(job, p.Id));

    public static string CardLabel(Card card) => Cap(card.Side) + " " + card.Num.ToString("00");
    public static string CardName(Card card) =>
        !string.IsNullOrWhiteSpace(card.Label) ? card.Label! : Cap(card.Side) + " scan " + card.Num.ToString("00");

    public static string PairDisplayName(Job job, Pair pair)
    {
        var front = FindCard(job, "front", pair.Front);
        if (front != null && front.Demo && !string.IsNullOrWhiteSpace(front.Label)) return front.Label!;
        var idx = job.Pairs.FindIndex(p => p.Id == pair.Id);
        return "Card pair " + (idx + 1);
    }

    private static string Cap(string s) => string.IsNullOrEmpty(s) ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public static void Relabel(Job job)
    {
        for (var i = 0; i < job.Fronts.Count; i++) job.Fronts[i].Num = i + 1;
        for (var i = 0; i < job.Backs.Count; i++) job.Backs[i].Num = i + 1;
    }

    public static bool CleanPairs(Job job)
    {
        var changed = false;
        var fSet = job.Fronts.Select(c => c.Uid).ToHashSet();
        var bSet = job.Backs.Select(c => c.Uid).ToHashSet();
        var usedF = new HashSet<string>();
        var usedB = new HashSet<string>();
        var kept = new List<Pair>();
        foreach (var p in job.Pairs)
        {
            if (p == null || !fSet.Contains(p.Front) || !bSet.Contains(p.Back) || !usedF.Add(p.Front) || !usedB.Add(p.Back))
            {
                if (p != null) job.Qty.Remove(p.Id);
                changed = true;
                continue;
            }
            if (!job.Qty.TryGetValue(p.Id, out var q)) job.Qty[p.Id] = 1;
            else
            {
                var clamped = Math.Clamp(q, 0, MaxCopies);
                if (clamped != q) job.Qty[p.Id] = clamped;
            }
            kept.Add(p);
        }
        job.Pairs = kept;
        foreach (var key in job.Qty.Keys.Where(k => kept.All(p => p.Id != k)).ToList()) job.Qty.Remove(key);
        return changed;
    }

    public static int NextPairId(Job job)
    {
        var used = job.Pairs.Select(p => p.Id).ToHashSet();
        var n = 1;
        while (used.Contains("P" + n)) n++;
        return n;
    }

    private static Pair? RemovePairInternal(Job job, string pairId)
    {
        var pair = FindPair(job, pairId);
        if (pair == null) return null;
        job.Qty.Remove(pairId);
        job.Pairs.Remove(pair);
        return pair;
    }

    // ---------- mutations ----------

    public static OperationResult SetCount(Job job, int count)
    {
        job.Count = Math.Clamp(count, 1, 20);
        job.Mode = job.Count == 1 ? "single" : "batch";
        return OperationResult.Success();
    }

    public static OperationResult PairCards(Job job, string frontUid, string backUid)
    {
        var f = FindCard(job, "front", frontUid);
        var b = FindCard(job, "back", backUid);
        if (f == null || b == null) return OperationResult.Error("That card could not be found in this job.");
        var pf = PairOfCard(job, frontUid);
        var pb = PairOfCard(job, backUid);
        if ((pf?.Locked ?? false) || (pb?.Locked ?? false))
            return OperationResult.Warn("That card is in a locked pair. Unlock the pair before changing it.");
        if (pf != null && pb != null && pf.Id == pb.Id)
            return OperationResult.Info("Those two cards are already paired.");

        var removed = new HashSet<string>();
        if (pf != null) removed.Add(pf.Id);
        if (pb != null) removed.Add(pb.Id);
        foreach (var id in removed) job.Qty.Remove(id);
        job.Pairs.RemoveAll(p => removed.Contains(p.Id));

        var newPair = new Pair { Id = "P" + NextPairId(job), Front = frontUid, Back = backUid, Locked = false, Suggested = false };
        job.Pairs.Add(newPair);
        job.Qty[newPair.Id] = 1;
        job.Printed = false;
        CleanPairs(job);
        return OperationResult.Success(
            $"{CardLabel(b)} paired with {CardLabel(f)}" +
            (removed.Count > 0 ? " — the previous pairing was replaced" : "") +
            ". Check the preview, then approve & lock.");
    }

    public static OperationResult Unpair(Job job, string pairId)
    {
        var pair = FindPair(job, pairId);
        if (pair == null) return OperationResult.Error("That pair no longer exists.");
        if (pair.Locked) return OperationResult.Warn("Unlock the pair before changing it.");
        RemovePairInternal(job, pairId);
        job.Printed = false;
        return OperationResult.Info("Pair removed — both cards are unpaired.");
    }

    public static OperationResult ApprovePair(Job job, string pairId)
    {
        var pair = FindPair(job, pairId);
        if (pair == null) return OperationResult.Error("That pair no longer exists.");
        if (pair.Locked) return OperationResult.Info("This pair is already approved and locked.");
        pair.Locked = true;
        pair.Suggested = false;
        if (!job.Qty.ContainsKey(pair.Id)) job.Qty[pair.Id] = 1;
        job.Printed = false;
        var idx = job.Pairs.FindIndex(p => p.Id == pair.Id) + 1;
        return OperationResult.Success($"Pair #{idx} approved and locked.");
    }

    public static OperationResult UnlockPair(Job job, string pairId)
    {
        var pair = FindPair(job, pairId);
        if (pair == null) return OperationResult.Error("That pair no longer exists.");
        if (!pair.Locked) return OperationResult.Info("This pair is already open for editing.");
        pair.Locked = false;
        job.Printed = false;
        return OperationResult.Info("Pair unlocked. Drag a back onto a front or use the dropdowns to edit it.");
    }

    public static OperationResult ChangePairSide(Job job, string pairId, string side, string uid)
    {
        var pair = FindPair(job, pairId);
        if (pair == null) return OperationResult.Error("That pair no longer exists.");
        if (pair.Locked) return OperationResult.Warn("Unlock the pair before changing it.");
        if (side != "front" && side != "back") return OperationResult.Error("Unknown side.");
        if (string.IsNullOrEmpty(uid))
        {
            RemovePairInternal(job, pairId);
            job.Printed = false;
            return OperationResult.Info("Pair removed — both cards are unpaired.");
        }
        var current = side == "front" ? pair.Front : pair.Back;
        if (uid == current) return OperationResult.Info(null);
        var target = FindCard(job, side, uid);
        if (target == null) return OperationResult.Warn("That card could not be found in this job.");
        if (PairOfCard(job, uid) != null) return OperationResult.Warn("That card is already paired elsewhere. Unpair it first.");
        if (side == "front") pair.Front = uid; else pair.Back = uid;
        pair.Suggested = false;
        job.Printed = false;
        var idx = job.Pairs.FindIndex(p => p.Id == pair.Id) + 1;
        return OperationResult.Info($"{CardLabel(target)} moved into pair #{idx}.");
    }

    public static OperationResult ApproveAll(Job job, bool allowUnpaired)
    {
        if (job.Fronts.Count == 0 || job.Backs.Count == 0)
            return OperationResult.Warn("Scan both the fronts and the backs first.");
        if (job.Fronts.Count != job.Backs.Count)
            return OperationResult.Error("Front and back counts must match before approving all. Rescan one side to match.", "COUNT_MISMATCH");
        if (job.Pairs.Count == 0)
            return OperationResult.Warn("Pair at least one back with a front first.");
        var uf = UnpairedFronts(job).Count;
        var ub = UnpairedBacks(job).Count;
        if ((uf > 0 || ub > 0) && !allowUnpaired)
        {
            return OperationResult.Warn(
                $"{uf} front(s) and {ub} back(s) are still unpaired and will be left out of copies and printing. You can come back and pair them later.",
                "NEEDS_CONFIRM");
        }
        foreach (var p in job.Pairs)
        {
            p.Locked = true;
            p.Suggested = false;
            if (!job.Qty.ContainsKey(p.Id)) job.Qty[p.Id] = 1;
        }
        job.Printed = false;
        return OperationResult.Success($"{job.Pairs.Count} pair(s) approved and locked. Set copy quantities next.");
    }

    public static OperationResult RotateCard(Job job, string side, string uid, int delta)
    {
        var c = FindCard(job, side, uid);
        if (c == null) return OperationResult.Error("That card could not be found in this job.");
        c.Rot = (((c.Rot + delta) % 360) + 360) % 360;
        c.Uncertain = false;
        var unlocked = false;
        var pair = PairOfCard(job, uid);
        if (pair != null && pair.Locked)
        {
            pair.Locked = false;
            unlocked = true;
        }
        job.Printed = false;
        var deg = delta == 180 ? "180°" : (delta < 0 ? "left 90°" : "right 90°");
        return OperationResult.Info($"{CardLabel(c)} rotated {deg}{(unlocked ? " — its pair was unlocked for review" : "")}.");
    }

    public static OperationResult DeleteCard(Job job, string side, string uid)
    {
        var c = FindCard(job, side, uid);
        if (c == null) return OperationResult.Error("That card could not be found in this job.");
        var pair = PairOfCard(job, uid);
        if (pair != null) RemovePairInternal(job, pair.Id);
        if (side == "back") job.Backs.RemoveAll(x => x.Uid == uid);
        else job.Fronts.RemoveAll(x => x.Uid == uid);
        Relabel(job);
        job.Printed = false;
        CleanPairs(job);
        return OperationResult.Info($"{Cap(side)} crop deleted.");
    }

    public static OperationResult SetQty(Job job, string pairId, double value)
    {
        var pair = FindPair(job, pairId);
        if (pair == null) return OperationResult.Error("That pair no longer exists.");
        if (!pair.Locked) return OperationResult.Warn("Approve & lock the pair before setting copies.");
        var prev = QtyOf(job, pairId);
        if (double.IsNaN(value) || double.IsInfinity(value)) value = prev;
        var next = Math.Clamp((int)Math.Round(value, MidpointRounding.AwayFromZero), 0, MaxCopies);
        if (next == prev) return OperationResult.Info(null);
        job.Qty[pairId] = next;
        job.Printed = false;
        return next == 0
            ? OperationResult.Info($"{PairDisplayName(job, pair)} excluded — 0 copies.")
            : OperationResult.Success($"Copies for {PairDisplayName(job, pair)} set to {next}.");
    }

    public static OperationResult SetLayout(Job job, int layout)
    {
        if (!Layouts.Contains(layout)) layout = 10;
        job.Layout = layout;
        job.Printed = false;
        return OperationResult.Success();
    }

    public static JobSummary Summarize(Job job, int totalCopies)
    {
        var approved = ApprovedPairs(job).ToList();
        var locked = approved.Count;
        var total = job.Pairs.Count;
        var allLocked = total > 0 && job.Pairs.All(p => p.Locked);
        var approvedTotal = approved.Sum(p => QtyOf(job, p.Id));
        var perSheet = Layouts.Contains(job.Layout) ? job.Layout : 10;
        var pages = approvedTotal > 0 ? (int)Math.Ceiling(approvedTotal / (double)perSheet) : 0;
        var uf = UnpairedFronts(job).Count;
        var ub = UnpairedBacks(job).Count;
        var hasF = job.Fronts.Count > 0;
        var hasB = job.Backs.Count > 0;
        var mismatch = hasB && job.Fronts.Count != job.Backs.Count;
        var progress = new[]
        {
            hasF,
            hasB,
            allLocked,
            allLocked && approved.Any(p => QtyOf(job, p.Id) > 0),
            job.Printed
        };
        return new JobSummary
        {
            ExpectedCount = job.Count,
            ApprovedPairs = locked,
            LockedCount = locked,
            PendingPairs = total - locked,
            TotalPairs = total,
            UnpairedFronts = uf,
            UnpairedBacks = ub,
            ApprovedTotal = approvedTotal,
            Excluded = approved.Count(p => QtyOf(job, p.Id) == 0),
            PagesPerSide = pages,
            Sheets = pages,
            ReviewItems = (total - locked) + Math.Max(0, job.Fronts.Count + job.Backs.Count - total * 2),
            TotalCopies = totalCopies,
            CountMismatch = mismatch,
            AllLocked = allLocked,
            HasFronts = hasF,
            HasBacks = hasB,
            CanApproveAll = hasF && hasB && job.Fronts.Count == job.Backs.Count && total > 0,
            Progress = progress
        };
    }
}
