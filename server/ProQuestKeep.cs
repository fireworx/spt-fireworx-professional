using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Services.InRaid;

namespace Professional.Server;

/// <summary>
/// Quests handed in during a raid stay handed in (author 2026-12-12: "why are Jaeger's quests there again, they were handed in"): the raid end takes the quests of the profile the client
/// brings back, which is the state of the raid start. What the server knows to be further on (handed in, failed, started at a trader or on the board in the raid, or not in that list at all)
/// is put into the profile of the raid end first.
/// </summary>
public sealed class QuestKeepRaidEndPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(LocationLifecycleService).GetMethod(
            "HandlePostRaidPmc",
            BindingFlags.Instance | BindingFlags.NonPublic,
            Type.DefaultBinder,
            [typeof(MongoId), typeof(SptProfile), typeof(PmcData), typeof(bool), typeof(bool), typeof(bool), typeof(EndLocalRaidRequestData), typeof(string)],
            null
        )!;
    }

    [PatchPrefix]
    public static void Prefix(SptProfile fullServerProfile, EndLocalRaidRequestData request)
    {
        try
        {
            var server = fullServerProfile?.CharacterData?.PmcData?.Quests;
            var brought = request?.Results?.Profile;
            if (server == null || brought == null)
            {
                return;
            }

            brought.Quests ??= [];
            var byId = brought.Quests.GroupBy(q => q.QId.ToString()).ToDictionary(g => g.Key, g => g.First());
            var kept = new List<string>();
            foreach (var quest in server)
            {
                var id = quest.QId.ToString();
                if (!byId.TryGetValue(id, out var theirs))
                {
                    brought.Quests.Add(quest);
                    kept.Add(id + " (" + quest.Status + ", not in the raid's list)");
                    continue;
                }

                if (Further(quest.Status, theirs.Status))
                {
                    brought.Quests[brought.Quests.IndexOf(theirs)] = quest;
                    kept.Add(id + " (" + theirs.Status + " -> " + quest.Status + ")");
                }
            }

            if (kept.Count > 0)
            {
                ProLog.Info("TEST quest keep: " + kept.Count + " quest(s) the server knows further on kept at the raid end: " + string.Join(", ", kept) + " - ok.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("quest keep at the raid end", e);
        }
    }

    /// <summary>The server's state is further on than the raid's: a quest ended on the server (handed in, failed) that the raid still has open, or started on the server while the raid had it not started.</summary>
    private static bool Further(QuestStatusEnum server, QuestStatusEnum raid)
    {
        var ended = server is QuestStatusEnum.Success or QuestStatusEnum.Fail or QuestStatusEnum.MarkedAsFailed or QuestStatusEnum.Expired;
        var raidOpen = raid is QuestStatusEnum.Locked or QuestStatusEnum.AvailableForStart or QuestStatusEnum.Started or QuestStatusEnum.AvailableForFinish;
        if (ended && raidOpen)
        {
            return true;
        }

        return server is QuestStatusEnum.Started or QuestStatusEnum.AvailableForFinish && raid is QuestStatusEnum.Locked or QuestStatusEnum.AvailableForStart;
    }
}
