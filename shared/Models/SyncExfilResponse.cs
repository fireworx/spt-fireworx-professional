using Professional.Shared.Definitions;
using Professional.Shared.Enums;

namespace Professional.Shared.Models;

public class SyncExfilResponse
{
    public int Version { get; set; }
    public Dictionary<RaidLocation, Dictionary<string, List<CustomExfil>>>? CustomExfils { get; set; }
}