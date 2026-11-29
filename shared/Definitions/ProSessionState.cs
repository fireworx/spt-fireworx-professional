namespace Professional.Shared.Definitions;

public sealed class ProSessionState
{
    public bool IsNewCharacter { get; set; }

    /// <summary>Where the player stood when he chose "Exit and save" at a trader's door (the place in front of it); the next raid starts there. Set shortly before the extraction.</summary>
    public ResumePoint? Resume { get; set; }
    public string CurrentMap { get; set; } = "";
    public string LastExit { get; set; } = "";
    public TransitState? TransitState { get; set; }
    public HideoutState? HideoutState { get; set; }
    public HashSet<string> QuestExfils { get; set; } = [];
    public HashSet<string>? RaidFirItems { get; set; }
    public string Version { get; set; } = ProModInfo.Version;
    public HashSet<string> HideoutTraders { get; set; } = [];
}