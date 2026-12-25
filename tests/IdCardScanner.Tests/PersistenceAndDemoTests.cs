using IdCardScanner.Core.Layout;
using IdCardScanner.Core.Models;
using IdCardScanner.Core.Workflow;
using IdCardScanner.Infrastructure.Export;
using IdCardScanner.Infrastructure.Imaging;
using IdCardScanner.Infrastructure.Persistence;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using Xunit;

namespace IdCardScanner.Tests;

public class PersistenceAndDemoTests
{
    [Fact]
    public void SqliteStore_UpsertsGetsListsAndDeletesJobs()
    {
        using var tmp = new TempDir("store");
        var store = new SqliteStore(tmp.Combine("database", "jobs.sqlite"));

        var job = Build.WithPairs(2, layout: 6);
        job.Id = "ID-111111";
        job.IsDemo = true;
        job.Printed = true;
        job.ExportedPdf = @"C:\exports\cards.pdf";
        job.Fronts[0].Rot = 90;
        job.Fronts[0].Uncertain = true;
        job.Fronts[0].Label = "AMINA BENALI";
        job.Fronts[0].Demo = true;
        job.Pairs[0].Locked = true;
        job.Qty["P1"] = 7;
        job.UpdatedAt = "2026-01-02T03:04:05.0000000Z";

        store.UpsertJob(job);
        Assert.Equal(1, store.CountJobs());

        var got = store.GetJob("ID-111111");
        Assert.NotNull(got);
        Assert.Equal("ID-111111", got!.Id);
        Assert.Equal(6, got.Layout);
        Assert.True(got.IsDemo);
        Assert.True(got.Printed);
        Assert.Equal(@"C:\exports\cards.pdf", got.ExportedPdf);
        Assert.Equal(2, got.Fronts.Count);
        Assert.Equal(2, got.Backs.Count);
        Assert.Equal(90, got.Fronts[0].Rot);
        Assert.True(got.Fronts[0].Uncertain);
        Assert.Equal("AMINA BENALI", got.Fronts[0].Label);
        Assert.True(got.Fronts[0].Demo);
        Assert.Equal("cards/fronts/F1.png", got.Fronts[0].Image);
        Assert.Equal(0.06, got.Fronts[0].X);
        Assert.Equal(2, got.Pairs.Count);
        Assert.True(got.Pairs[0].Locked);
        Assert.Equal(7, got.Qty["P1"]);
        Assert.Equal("2026-01-02T03:04:05.0000000Z", got.UpdatedAt);

        // Upsert replaces instead of duplicating.
        job.Qty["P1"] = 9;
        store.UpsertJob(job);
        Assert.Equal(1, store.CountJobs());
        Assert.Equal(9, store.GetJob("ID-111111")!.Qty["P1"]);

        var other = JobWorkflow.CreateNew("ID-222222");
        other.UpdatedAt = "2026-02-02T00:00:00.0000000Z";
        store.UpsertJob(other);
        Assert.Equal(2, store.CountJobs());
        var list = store.ListJobs();
        Assert.Equal(2, list.Count);
        Assert.Equal("ID-222222", list[0].Id); // newest first

        store.DeleteJob("ID-111111");
        Assert.Null(store.GetJob("ID-111111"));
        Assert.Equal(1, store.CountJobs());

        store.ClearJobs();
        Assert.Equal(0, store.CountJobs());
        Assert.Empty(store.ListJobs());
        Assert.Null(store.GetJob("ID-222222"));
    }

    [Fact]
    public void SqliteStore_SettingsRoundTrip()
    {
        using var tmp = new TempDir("store");
        var db = tmp.Combine("jobs.sqlite");
        var store = new SqliteStore(db);

        Assert.Null(store.GetSetting("missing"));
        store.SetSetting("currentJobId", "ID-AAAAAA");
        Assert.Equal("ID-AAAAAA", store.GetSetting("currentJobId"));
        store.SetSetting("currentJobId", "ID-BBBBBB");
        Assert.Equal("ID-BBBBBB", store.GetSetting("currentJobId"));
        store.SetSetting("other", "x");

        var all = new SqliteStore(db).GetAllSettings();
        Assert.Equal("ID-BBBBBB", all["currentJobId"]);
        Assert.Equal("x", all["other"]);
    }

    [Fact]
    public void DemoFixture_CreatesFourFictionalCards_WithRealFilesAndShuffledBacks()
    {
        using var tmp = new TempDir("demo");
        var job = DemoFixture.Create(tmp.Path, layout: 6);

        Assert.Equal(DemoFixture.DemoJobId, job.Id);
        Assert.Equal("DEMO-4CARD", job.Id);
        Assert.True(job.IsDemo);
        Assert.Equal(4, job.Count);
        Assert.Equal("batch", job.Mode);
        Assert.Equal(6, job.Layout);

        Assert.Equal(4, job.Fronts.Count);
        Assert.Equal(4, job.Backs.Count);
        Assert.Equal(new[] { "F1", "F2", "F3", "F4" }, job.Fronts.Select(c => c.Uid).ToArray());
        Assert.Equal(new[] { "B5", "B6", "B7", "B8" }, job.Backs.Select(c => c.Uid).ToArray());

        // Fronts show the four fictional people in order.
        Assert.Equal(DemoFixture.People.Select(p => p.Name), job.Fronts.Select(c => c.Label).ToArray());
        // Backs are intentionally shuffled: slot i holds person BackOrder[i].
        for (var i = 0; i < 4; i++)
        {
            var person = DemoFixture.People[DemoFixture.BackOrder[i]];
            Assert.Equal(person.Name, job.Backs[i].Label);
            Assert.NotEqual(job.Fronts[i].Label, job.Backs[i].Label); // every suggested pair is wrong
            Assert.Contains("DEMO-", job.Backs[i].Sub);
        }

        // Every card is labelled as fictional, carries real image + thumbnail files at ID-1 300 DPI.
        foreach (var card in job.Fronts.Concat(job.Backs))
        {
            Assert.True(card.Demo);
            Assert.False(string.IsNullOrWhiteSpace(card.Label));
            Assert.False(string.IsNullOrWhiteSpace(card.Sub));
            Assert.False(string.IsNullOrWhiteSpace(card.Image));
            Assert.False(string.IsNullOrWhiteSpace(card.Thumb));
            Assert.True(card.W > 0 && card.H > 0);

            var imagePath = tmp.Combine(card.Image!.Replace('/', Path.DirectorySeparatorChar));
            var thumbPath = tmp.Combine(card.Thumb!.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(imagePath), "Missing demo image " + imagePath);
            Assert.True(File.Exists(thumbPath), "Missing demo thumbnail " + thumbPath);
            Assert.True(new FileInfo(imagePath).Length > 5000);
            Assert.True(new FileInfo(thumbPath).Length > 500);

            using var img = XImage.FromFile(imagePath);
            Assert.Equal(DemoFixture.ImageWidth, img.PixelWidth);
            Assert.Equal(DemoFixture.ImageHeight, img.PixelHeight);
        }

        // Four suggested, unlocked pairs, each with quantity 1.
        Assert.Equal(4, job.Pairs.Count);
        for (var i = 0; i < 4; i++)
        {
            var pair = job.Pairs[i];
            Assert.Equal("P" + (i + 1), pair.Id);
            Assert.Equal("F" + (i + 1), pair.Front);
            Assert.Equal("B" + (i + 5), pair.Back);
            Assert.False(pair.Locked);
            Assert.True(pair.Suggested);
            Assert.Equal(1, job.Qty[pair.Id]);
        }
    }

    [Fact]
    public void DemoFixture_CorrectPersonMatchingNeedsManualRepair()
    {
        using var tmp = new TempDir("demo");
        var job = DemoFixture.Create(tmp.Path, 10);

        // Back B5 belongs to SARA BOUAZZA, whose front is F3.
        var saraBack = job.Backs.Single(b => b.Label == "SARA BOUAZZA");
        var saraFront = job.Fronts.Single(f => f.Label == "SARA BOUAZZA");
        Assert.Equal("B5", saraBack.Uid);
        Assert.Equal("F3", saraFront.Uid);

        // The suggested pair for F3 uses B7 (NABIL) — the operator must re-pair it.
        var suggested = job.Pairs.Single(p => p.Front == "F3");
        Assert.Equal("B7", suggested.Back);
        Assert.NotEqual(saraBack.Uid, suggested.Back);

        // After repairing all four pairs, every pair's labels match.
        JobWorkflow.PairCards(job, saraFront.Uid, saraBack.Uid);
        JobWorkflow.PairCards(job, "F1", job.Backs.Single(b => b.Label == "AMINA BENALI").Uid);
        JobWorkflow.PairCards(job, "F2", job.Backs.Single(b => b.Label == "KARIM MANSOUR").Uid);
        JobWorkflow.PairCards(job, "F4", job.Backs.Single(b => b.Label == "NABIL KHELLAF").Uid);
        Assert.Equal(4, job.Pairs.Count);
        Assert.All(job.Pairs, p =>
            Assert.Equal(JobWorkflow.FindCard(job, "front", p.Front)!.Label, JobWorkflow.FindCard(job, "back", p.Back)!.Label));
    }

    [Fact]
    public void PdfExporter_WritesRealA4PdfWithOnePairOfPagesPerSheet()
    {
        using var tmp = new TempDir("pdf");
        var jobDir = tmp.Combine("job");
        var job = DemoFixture.Create(jobDir, layout: 6);
        // Repair pairs so fronts/backs match, then approve everything.
        JobWorkflow.PairCards(job, "F1", "B6");
        JobWorkflow.PairCards(job, "F2", "B8");
        JobWorkflow.PairCards(job, "F3", "B5");
        JobWorkflow.PairCards(job, "F4", "B7");
        Build.LockAll(job);
        job.Qty["P1"] = 3; // 3 + 1 + 1 + 1 = 6 copies -> exactly one 6-up sheet
        var outPath = tmp.Combine("out", "cards.pdf");

        var result = PdfExporter.Export(job, jobDir, outPath, cutGuides: true);

        Assert.True(File.Exists(outPath));
        Assert.Equal(Path.GetFullPath(outPath), result.Path);
        Assert.Equal("cards.pdf", result.FileName);
        Assert.Equal(2, result.Pages);
        Assert.Equal(1, result.Sheets);
        Assert.Equal(6, result.Copies);
        Assert.Empty(result.Warnings);
        Assert.Equal(new FileInfo(outPath).Length, result.Bytes);
        Assert.True(result.Bytes > 10_000);
        Assert.False(File.Exists(outPath + ".tmp")); // temp file was moved into place

        using var pdf = PdfReader.Open(outPath, PdfDocumentOpenMode.Import);
        Assert.Equal(2, pdf.PageCount);
        foreach (var page in pdf.Pages)
        {
            Assert.Equal(595.28, page.Width.Point, 1);   // 210 mm
            Assert.Equal(841.89, page.Height.Point, 1);  // 297 mm
            Assert.True(page.Width.Point < page.Height.Point); // portrait
        }
    }

    [Fact]
    public void PdfExporter_MultiSheetOrder_AndBlankSlotsStillProducePages()
    {
        using var tmp = new TempDir("pdf");
        var jobDir = tmp.Combine("job");
        var job = DemoFixture.Create(jobDir, layout: 4);
        Build.LockAll(job);
        job.Qty["P1"] = 5;
        job.Qty["P2"] = 1;
        job.Qty["P3"] = 1;
        job.Qty["P4"] = 0; // excluded
        var outPath = tmp.Combine("multi.pdf");

        var plan = PrintPlanner.Build(job, true);
        Assert.Equal(7, plan.TotalCopies);
        Assert.Equal(2, plan.PagesPerSide);
        Assert.Equal(new[] { "front", "back", "front", "back" }, plan.Pages.Select(p => p.Side).ToArray());

        var result = PdfExporter.Export(job, jobDir, outPath, cutGuides: true);
        Assert.Equal(4, result.Pages);
        Assert.Equal(2, result.Sheets);
        Assert.Equal(7, result.Copies);
        Assert.Empty(result.Warnings);

        using var pdf = PdfReader.Open(outPath, PdfDocumentOpenMode.Import);
        Assert.Equal(4, pdf.PageCount);
    }

    [Fact]
    public void PdfExporter_WithoutCutGuides_StillWritesTheSamePages()
    {
        using var tmp = new TempDir("pdf");
        var jobDir = tmp.Combine("job");
        var job = DemoFixture.Create(jobDir, layout: 2);
        Build.LockAll(job);
        job.Qty["P1"] = 1; job.Qty["P2"] = 1; job.Qty["P3"] = 1; job.Qty["P4"] = 1; // 4 copies, layout 2 -> 2 sheets

        var withGuides = PdfExporter.Export(job, jobDir, tmp.Combine("guides.pdf"), cutGuides: true);
        var noGuides = PdfExporter.Export(job, jobDir, tmp.Combine("noguides.pdf"), cutGuides: false);

        Assert.Equal(4, withGuides.Pages);
        Assert.Equal(4, noGuides.Pages);
        Assert.Equal(2, noGuides.Sheets);
        Assert.Empty(noGuides.Warnings);
        Assert.True(File.Exists(tmp.Combine("noguides.pdf")));
        Assert.True(new FileInfo(tmp.Combine("noguides.pdf")).Length > 10_000);
    }

    [Fact]
    public void PdfExporter_MissingImageIsReportedAsWarning_AndStillWritesOtherSlots()
    {
        using var tmp = new TempDir("pdf");
        var jobDir = tmp.Combine("job");
        var job = DemoFixture.Create(jobDir, layout: 4);
        Build.LockAll(job);
        File.Delete(tmp.Combine("job", "cards", "fronts", "F1.png")); // referenced by P1's front
        var outPath = tmp.Combine("warn.pdf");

        var result = PdfExporter.Export(job, jobDir, outPath, cutGuides: true);

        Assert.Single(result.Warnings);
        Assert.Contains("P1", result.Warnings[0]);
        Assert.Equal(2, result.Pages);
        Assert.Equal(4, result.Copies);
        Assert.True(File.Exists(outPath));
    }

    [Fact]
    public void PdfExporter_NothingToExport_Throws()
    {
        using var tmp = new TempDir("pdf");
        var jobDir = tmp.Combine("job");
        Directory.CreateDirectory(jobDir);
        var job = DemoFixture.Create(jobDir, layout: 10); // pairs are still unlocked

        var ex = Assert.Throws<InvalidOperationException>(() => PdfExporter.Export(job, jobDir, tmp.Combine("x.pdf"), true));
        Assert.Contains("nothing to export", ex.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(tmp.Combine("x.pdf")));
    }

    [Fact]
    public void ResolveInsideJob_AllowsOnlyPathsInsideTheJobFolder()
    {
        using var tmp = new TempDir("resolve");
        var jobDir = tmp.Combine("jobs", "ID-123456");
        Directory.CreateDirectory(jobDir);

        var ok = PdfExporter.ResolveInsideJob(jobDir, "cards/fronts/F1.png");
        Assert.Equal(Path.GetFullPath(Path.Combine(jobDir, "cards", "fronts", "F1.png")), ok);

        Assert.Null(PdfExporter.ResolveInsideJob(jobDir, "../ID-654321/cards/fronts/F1.png"));
        Assert.Null(PdfExporter.ResolveInsideJob(jobDir, "..\\..\\secret.txt"));
        Assert.Null(PdfExporter.ResolveInsideJob(jobDir, ""));
        Assert.Null(PdfExporter.ResolveInsideJob(jobDir, "   "));
        Assert.Null(PdfExporter.ResolveInsideJob(jobDir, Path.Combine(tmp.Path, "outside.png")));
        // A sibling folder whose name merely starts with the job folder name is rejected too.
        var sibling = jobDir + "-evil";
        Directory.CreateDirectory(sibling);
        Assert.Null(PdfExporter.ResolveInsideJob(jobDir, "../ID-123456-evil/cards/fronts/F1.png"));
    }

    [Fact]
    public void AppPaths_RejectsUnsafeJobIds()
    {
        using var tmp = new TempDir("paths");
        var paths = new AppPaths(tmp.Path);

        Assert.Equal("ID-ABC123", AppPaths.SafeJobFolder("ID-ABC123"));
        Assert.Equal("DEMO-4CARD", AppPaths.SafeJobFolder("DEMO-4CARD"));
        Assert.Throws<ArgumentException>(() => AppPaths.SafeJobFolder(".."));
        Assert.Throws<ArgumentException>(() => AppPaths.SafeJobFolder("a/b"));
        Assert.Throws<ArgumentException>(() => AppPaths.SafeJobFolder("a\\b"));
        Assert.Throws<ArgumentException>(() => AppPaths.SafeJobFolder(""));
        Assert.Throws<ArgumentException>(() => AppPaths.SafeJobFolder("ID..X"));

        Assert.StartsWith(Path.GetFullPath(tmp.Path), paths.JobDir("ID-OK"));
        Assert.True(Directory.Exists(paths.DatabaseDir));
        Assert.True(Directory.Exists(paths.JobsDir));
        Assert.True(Directory.Exists(paths.LogsDir));
        Assert.True(Directory.Exists(paths.SettingsDir));
        Assert.Equal(Path.Combine(paths.JobDir("ID-OK"), "cards", "backs"), paths.JobCardsDir("ID-OK", "back"));
        Assert.Equal(Path.Combine(paths.JobDir("ID-OK"), "cards", "fronts"), paths.JobCardsDir("ID-OK", "front"));
    }
}
