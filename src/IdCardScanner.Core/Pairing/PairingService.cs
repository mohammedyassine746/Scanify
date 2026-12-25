using IdCardScanner.Core.Models;
using IdCardScanner.Core.Workflow;

namespace IdCardScanner.Core.Pairing;

public sealed class PairSuggestion
{
    public string FrontUid { get; init; } = "";
    public string BackUid { get; init; } = "";
    public double Distance { get; init; }
    public bool Confident { get; init; }
}

/// <summary>
/// Position-based front/back pair suggestions.
/// Uses ONLY the approximate normalised bed position stored on each card
/// (X/Y/W/H in 0..1 of the scanner bed). There is no OCR, no name matching,
/// no face recognition and no automatic side classification. The result is
/// always an unlocked suggestion that the operator has to review and approve.
/// </summary>
public static class PairingService
{
    /// <summary>Normalised centre distance up to which a suggestion is treated as confident.</summary>
    public const double ConfidentDistance = 0.12;
    /// <summary>Larger shifts are left unpaired so the operator pairs them manually.</summary>
    public const double MaxSuggestionDistance = 0.45;

    public static (double X, double Y) Center(Card c) => (c.X + c.W / 2.0, c.Y + c.H / 2.0);

    public static double Distance(Card a, Card b)
    {
        var (ax, ay) = Center(a);
        var (bx, by) = Center(b);
        return Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));
    }

    /// <summary>Computes the best one-to-one suggestion list without mutating the job.</summary>
    public static List<PairSuggestion> Compute(Job job)
    {
        var fronts = JobWorkflow.UnpairedFronts(job).ToList();
        var backs = JobWorkflow.UnpairedBacks(job).ToList();
        var result = new List<PairSuggestion>();
        if (fronts.Count == 0 || backs.Count == 0) return result;

        // Cards without a recorded position (e.g. legacy data) fall back to scan order.
        var hasPositions = fronts.Concat(backs).All(c => c.W > 0 && c.H > 0);
        if (!hasPositions)
        {
            var n = Math.Min(fronts.Count, backs.Count);
            for (var i = 0; i < n; i++)
                result.Add(new PairSuggestion { FrontUid = fronts[i].Uid, BackUid = backs[i].Uid, Distance = 0, Confident = false });
            return result;
        }

        // Greedy global assignment: closest front/back pairs first, each card used at most once.
        var candidates = new List<PairSuggestion>();
        foreach (var f in fronts)
        foreach (var b in backs)
        {
            var d = Distance(f, b);
            if (d <= MaxSuggestionDistance)
                candidates.Add(new PairSuggestion { FrontUid = f.Uid, BackUid = b.Uid, Distance = Math.Round(d, 4), Confident = d <= ConfidentDistance });
        }

        var usedF = new HashSet<string>();
        var usedB = new HashSet<string>();
        foreach (var c in candidates.OrderBy(c => c.Distance).ThenBy(c => c.FrontUid).ThenBy(c => c.BackUid))
        {
            if (usedF.Contains(c.FrontUid) || usedB.Contains(c.BackUid)) continue;
            usedF.Add(c.FrontUid);
            usedB.Add(c.BackUid);
            result.Add(c);
        }
        return result;
    }

    /// <summary>
    /// Adds unlocked suggested pairs for the currently unpaired cards. Existing pairs
    /// (including locked ones) are never touched, and a quantity of 1 is seeded for each new pair.
    /// Returns the newly created pairs.
    /// </summary>
    public static List<Pair> ApplySuggestions(Job job)
    {
        var created = new List<Pair>();
        foreach (var s in Compute(job))
        {
            var id = "P" + JobWorkflow.NextPairId(job);
            var pair = new Pair { Id = id, Front = s.FrontUid, Back = s.BackUid, Locked = false, Suggested = true };
            job.Pairs.Add(pair);
            if (!job.Qty.ContainsKey(id)) job.Qty[id] = 1;
            created.Add(pair);
        }
        return created;
    }
}
