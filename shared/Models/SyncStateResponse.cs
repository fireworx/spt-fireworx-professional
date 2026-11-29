using Professional.Shared.Definitions;
using Professional.Shared.Enums;

namespace Professional.Shared.Models;

public class SyncStateResponse
{
    public string CurrentMap { get; set; } = "";
    public bool NewCharacter { get; set; }
    public Dictionary<string, List<string>> QuestExfils { get; set; } = new();
    public Dictionary<RaidLocation, Dictionary<string, List<CustomExfil>>>? CustomExfils { get; set; }
    public HashSet<string> RaidFirItems { get; set; } = new();
}