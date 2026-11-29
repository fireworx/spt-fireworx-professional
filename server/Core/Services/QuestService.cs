using Professional.Shared.Data;
using Professional.Shared.Definitions;

namespace Professional.Server.Core.Services;

public static class QuestService
{
    public static Dictionary<string, List<string>> BuildExfilList(ProSessionState state)
    {
        return BuildExfilList(state.QuestExfils);
    }

    public static Dictionary<string, List<string>> BuildExfilList(IReadOnlyCollection<string> questIds)
    {
        Dictionary<string, List<string>> exfilList = new();

        if (questIds.Count == 0)
        {
            return exfilList;
        }

        foreach (var quests in questIds)
        {
            ExfilQuests.List.TryGetValue(quests, out var list);
            if (list == null)
            {
                continue;
            }

            foreach (var quest in list)
            {
                if (!exfilList.TryGetValue(quest.Key, out var exfils))
                {
                    exfils = new List<string>();
                    exfilList.Add(quest.Key, exfils);
                }

                foreach (var exfil in quest.Value)
                {
                    if (!exfils.Contains(exfil))
                    {
                        exfils.Add(exfil);
                    }
                }
            }
        }

        return exfilList;
    }

    /// <summary>
    /// The quests the mod used to add (the relocation quest and the quests that opened traders at the hideout): they are gone (author 2026-11-25); an accepted copy is taken
    /// out of the profiles.
    /// </summary>
    public static readonly HashSet<string> RemovedQuestIds =
    [
        "69eaa4700000000000000000", "69ebf5f00000000000000000", "69ec04000000000000000000", "69ec12100000000000000000",
        "69ec20200000000000000000", "69ec58600000000000000000", "69ec82900000000000000000", "69ecacc00000000000000000",
    ];
}
