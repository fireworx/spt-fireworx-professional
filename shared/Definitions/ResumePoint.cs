namespace Professional.Shared.Definitions;

public sealed class ResumePoint
{
    /// <summary>The short name of the map the client uses (customs, woods, ...).</summary>
    public string Map { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    public DateTime SetAtUtc { get; set; }
}
