namespace IdCardScanner.Core.Models;

/// <summary>
/// A scan job. Stored as JSON in SQLite plus its image files under the job folder.
/// No client names or other personal records exist in this model.
/// </summary>
public sealed class Job
{
    public string Id { get; set; } = "";
    public int Count { get; set; } = 1;
    public string Mode { get; set; } = "single"; // single | batch
    public List<Card> Fronts { get; set; } = new();
    public List<Card> Backs { get; set; } = new();
    public List<Pair> Pairs { get; set; } = new();
    /// <summary>Copy quantity per pair id (0..999, default 1).</summary>
    public Dictionary<string, int> Qty { get; set; } = new();
    public bool IsDemo { get; set; }
    public int Layout { get; set; } = 10;
    public bool Printed { get; set; }
    public string? ExportedPdf { get; set; }
    public string CreatedAt { get; set; } = "";
    public string UpdatedAt { get; set; } = "";

    public bool HasScans => Fronts.Count > 0 || Backs.Count > 0;

    public Job Clone() => new()
    {
        Id = Id,
        Count = Count,
        Mode = Mode,
        Fronts = Fronts.Select(c => c.Clone()).ToList(),
        Backs = Backs.Select(c => c.Clone()).ToList(),
        Pairs = Pairs.Select(p => p.Clone()).ToList(),
        Qty = new Dictionary<string, int>(Qty),
        IsDemo = IsDemo,
        Layout = Layout,
        Printed = Printed,
        ExportedPdf = ExportedPdf,
        CreatedAt = CreatedAt,
        UpdatedAt = UpdatedAt
    };
}
