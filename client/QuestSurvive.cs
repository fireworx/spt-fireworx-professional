using System;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Quests;
using UnityEngine;

namespace Professional;

/// <summary>
/// "Survive and extract" at the trader (author 2026-12-05, for testing without any need to have been on the map): in the open world a raid rarely ends, so such an objective counts as done while you stand at the trader the
/// quest belongs to. Objectives that name a certain exit stay as they are (the quest exits lead to the hideout). Setting Survive Counts At The Trader.
/// </summary>
internal static class QuestSurvive
{
    private static float _next;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 3f;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (!Plugin.SurviveAtTrader || player?.QuestController == null || !Plugin.IsInRaid() || !ZoneService.TraderZoneAt(player, out var traders))
            {
                return;
            }

            foreach (var quest in player.QuestController.Quests.Where(q => q.QuestStatus == EQuestStatus.Started && traders.Contains(q.Template.TraderId)).ToList())
            {
                foreach (var condition in quest.GetConditions<ConditionCounterCreator>(EQuestStatus.AvailableForFinish).Where(c => !quest.IsConditionDone(c)).ToList())
                {
                    var parts = QuestGear.Inner(condition).ToList();
                    if (!parts.Any(p => p is ConditionExitStatus exit && exit.status.Contains(ExitStatus.Survived))
                        || parts.Any(p => !(p is ConditionExitStatus || p is ConditionLocation)))
                    {
                        continue;
                    }

                    var counter = player.Profile.GetTaskConditionCounter(quest, condition.id);
                    if (counter.Value < (int)condition.value)
                    {
                        counter.Value = (int)condition.value;
                        Plugin.Log("TEST survive at trader: " + quest.Template.Name + ", \"survive and extract\" counted as done - ok.");
                        NotificationGate.Quest("Survive and extract: counted at the trader.");
                    }
                }
            }
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 60f;
            Plugin.LogError("Survive at the trader: " + e.Message);
        }
    }
}
