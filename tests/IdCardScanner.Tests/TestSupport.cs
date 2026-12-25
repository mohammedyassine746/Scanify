using IdCardScanner.Core.Models;
using IdCardScanner.Core.Workflow;

namespace IdCardScanner.Tests;

/// <summary>Unique temp folder per test, removed on dispose (best effort).</summary>
public sealed class TempDir : IDisposable
{
    public string Path { get; }

    public TempDir(string prefix = "t")
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "scanify-tests", prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Combine(params string[] parts) => System.IO.Path.Combine(new[] { Path }.Concat(parts).ToArray());

    public void Dispose()
    {
        try { if (Directory.Exists(Path)) Directory.Delete(Path, true); } catch { /* file still locked by a pool */ }
    }
}

/// <summary>Small deterministic job builders for tests.</summary>
internal static class Build
{
    public static Job WithCards(int fronts, int backs, int layout = 10)
    {
        var job = JobWorkflow.CreateNew("ID-TEST01");
        job.Layout = layout;
        job.Count = Math.Max(1, fronts);
        job.Mode = job.Count == 1 ? "single" : "batch";
        for (var i = 0; i < fronts; i++)
        {
            job.Fronts.Add(new Card
            {
                Uid = "F" + (i + 1), Side = "front", Num = i + 1,
                Image = $"cards/fronts/F{i + 1}.png", Thumb = $"thumbs/fronts/F{i + 1}.jpg",
                X = 0.06 + (i % 2) * 0.46, Y = 0.08 + (i / 2) * 0.47, W = 0.40, H = 0.32
            });
        }
        for (var i = 0; i < backs; i++)
        {
            job.Backs.Add(new Card
            {
                Uid = "B" + (i + 1), Side = "back", Num = i + 1,
                Image = $"cards/backs/B{i + 1}.png", Thumb = $"thumbs/backs/B{i + 1}.jpg",
                X = 0.08 + (i % 2) * 0.46, Y = 0.10 + (i / 2) * 0.47, W = 0.40, H = 0.32
            });
        }
        return job;
    }

    /// <summary>Pairs F1-B1, F2-B2 ... in order (unlocked, suggested).</summary>
    public static Job WithPairs(int n, int layout = 10)
    {
        var job = WithCards(n, n, layout);
        for (var i = 0; i < n; i++)
        {
            var id = "P" + (i + 1);
            job.Pairs.Add(new Pair { Id = id, Front = "F" + (i + 1), Back = "B" + (i + 1), Locked = false, Suggested = true });
            job.Qty[id] = 1;
        }
        return job;
    }

    public static void LockAll(Job job)
    {
        foreach (var p in job.Pairs) { p.Locked = true; p.Suggested = false; }
    }
}
