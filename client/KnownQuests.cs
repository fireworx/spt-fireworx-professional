using System;
using System.Collections.Generic;
using EFT;
using EFT.Quests;
using Newtonsoft.Json.Linq;

namespace Professional;

/// <summary>
/// The setting Hide Unknown Quests (author 2026-12-05: only accepted quests are known): with it on, the briefing, Quests by map and the needs overview show the quests in progress only; what a trader offers is seen at
/// the trader.
/// </summary>
internal static class KnownQuests
{
    /// <summary>The BTR driver sits in a vehicle and has no place to be met: their quests are always shown (author 2026-12-05).</summary>
    internal static bool Always(JToken quest) => (string)quest["TraderId"] == "656f0f98d80a697f855d34b1";

    /// <summary>A chapter or step of the main story: it has no trader to meet, so it is listed without one (author 2026-12-12); its maps are filtered like the others.</summary>
    internal static bool Story(JToken quest) => (bool?)quest["Story"] == true;

    /// <summary>Shown in the lists: the trader is met and the quest is to be shown, or it is one of the BTR driver that is not finished.</summary>
    internal static bool Listed(JToken quest)
    {
        if (Story(quest))
        {
            return Show(quest);
        }

        if (!Always(quest))
        {
            return Discovery.KnowsTrader((string)quest["TraderId"]) && Show(quest);
        }

        Note();
        return !Finished.Contains((string)quest["Id"]);
    }

    /// <summary>Not finished or failed (the quest lists show every other one, author 2026-12-12).</summary>
    internal static bool Open(JToken quest)
    {
        Note();
        return !Finished.Contains((string)quest["Id"]);
    }

    /// <summary>Is this entry of the quest overview of the server to be shown?</summary>
    internal static bool Show(JToken quest)
    {
        Note();
        return !Finished.Contains((string)quest["Id"]) && (!Plugin.HideUnknownQuests || (string)quest["Status"] != "Available");
    }

    // the server learns of a hand-in in a raid only when the profile comes to it: what the game here has seen as done stays out of the lists for this session (author 2026-12-05: a finished quest in the briefing)
    private static readonly HashSet<string> Finished = new HashSet<string>();

    /// <summary>Remembers the quests the game has as finished or failed (also called every few seconds in a raid: at the briefing of the next one no character is there).</summary>
    internal static void Note()
    {
        try
        {
            var quests = GamePlayerOwner.MyPlayer?.QuestController?.Quests;
            if (quests == null)
            {
                return;
            }

            foreach (var quest in quests)
            {
                if (quest.QuestStatus == EQuestStatus.Success || quest.QuestStatus == EQuestStatus.Fail)
                {
                    Finished.Add(quest.Id);
                }
                else if (quest.QuestStatus == EQuestStatus.Started || quest.QuestStatus == EQuestStatus.AvailableForStart)
                {
                    Finished.Remove(quest.Id); // a repeatable one or a restarted one
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Finished quests: " + e.Message);
        }
    }
}
