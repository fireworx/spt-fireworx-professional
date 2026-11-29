using System;
using System.Collections.Generic;
using Professional.Shared.Definitions;
using Professional.Shared.Enums;

namespace Professional.Core.State;

public sealed class ProState
{
    public bool IsRefreshing { get; set; }
    public DateTime LastRefreshUtc { get; set; }
    public bool HasShownWarningMessage { get; set; }
    public string CurrentMap { get; set; } = string.Empty;
    public bool NewCharacter { get; set; }
    public int CustomExfilsCacheVersion = 0;
    public Dictionary<string, List<string>> QuestExfils { get; set; } = new();
    public Dictionary<RaidLocation, Dictionary<string, List<CustomExfil>>> CustomExfils { get; set; } = new();
    public HashSet<string> RaidFirItems { get; set; } = new();
}