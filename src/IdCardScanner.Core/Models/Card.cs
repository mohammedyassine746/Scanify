namespace IdCardScanner.Core.Models;

/// <summary>One captured card crop (front or back) belonging to a job.</summary>
public sealed class Card
{
    /// <summary>Stable id: F1..Fn for fronts, B1..Bn for backs (unique within a job).</summary>
    public string Uid { get; set; } = "";
    public string Side { get; set; } = "front"; // "front" | "back"
    public int Num { get; set; }
    /// <summary>Relative image path inside the job folder, e.g. cards/fronts/F1.png.</summary>
    public string? Image { get; set; }
    /// <summary>Relative thumbnail path inside the job folder, e.g. thumbs/fronts/F1.jpg (used for grids; full image only on demand).</summary>
    public string? Thumb { get; set; }
    /// <summary>Display name. Only fictional demo cards carry a label.</summary>
    public string? Label { get; set; }
    public string? Sub { get; set; }
    public bool Demo { get; set; }
    /// <summary>Clockwise rotation in degrees: 0, 90, 180 or 270.</summary>
    public int Rot { get; set; }
    /// <summary>True when detection was uncertain and the crop needs a visual check.</summary>
    public bool Uncertain { get; set; }
    // Approximate position on the scanner bed, normalised 0..1 (used for positional suggestions later).
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; }
    public double H { get; set; }

    public Card Clone() => (Card)MemberwiseClone();
}
