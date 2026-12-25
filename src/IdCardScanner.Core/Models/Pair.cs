namespace IdCardScanner.Core.Models;

/// <summary>A front card paired with a back card. Only locked (approved) pairs are printed.</summary>
public sealed class Pair
{
    public string Id { get; set; } = "";
    public string Front { get; set; } = "";
    public string Back { get; set; } = "";
    public bool Locked { get; set; }
    /// <summary>True while the pair is still a position-based suggestion.</summary>
    public bool Suggested { get; set; }

    public Pair Clone() => (Pair)MemberwiseClone();
}
