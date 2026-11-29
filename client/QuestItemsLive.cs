using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.Quests;
using UnityEngine;

namespace Professional;

/// <summary>
/// Quest items of a quest accepted in the running raid (author 2026-11-29). The game puts every quest item of the map into the world when the raid starts and switches off the ones no started quest
/// asks for; accepting a quest later switches nothing on. Every few seconds the switched off ones are looked at: if a started quest now asks for one (and it is not found yet) it is switched on.
/// Nothing is spawned anew.
/// </summary>
internal static class QuestItemsLive
{
    private static float _next;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 5f;
        if (!Plugin.IsInRaid())
        {
            return;
        }

        try
        {
            var world = Singleton<GameWorld>.Instance;
            var player = world?.MainPlayer;
            if (player?.QuestController == null)
            {
                return;
            }

            List<LootItem> hidden = null;
            for (var i = 0; i < world.LootItems.Count; i++)
            {
                if (world.LootItems.GetByIndex(i) is LootItem loot && loot != null && loot.Item != null && loot.Item.QuestItem && !loot.gameObject.activeSelf)
                {
                    (hidden ??= new List<LootItem>()).Add(loot);
                }
            }

            if (hidden == null)
            {
                return;
            }

            var carried = new HashSet<string>(player.Profile.Inventory.GetPlayerItems(EPlayerItems.QuestItems).Where(x => x != null).Select(x => x.StringTemplateId));
            var wanted = new HashSet<string>();
            foreach (var quest in player.QuestController.Quests.Where(q => q.QuestStatus == EQuestStatus.Started))
            {
                foreach (var condition in quest.GetConditions<ConditionFindItem>(EQuestStatus.AvailableForFinish))
                {
                    if (quest.CompletedConditions.Contains(condition.id) || (quest.ProgressCheckers.TryGetValue(condition, out var checker) && checker.Test()))
                    {
                        continue;
                    }

                    foreach (var target in condition.target)
                    {
                        wanted.Add(target);
                    }
                }
            }

            foreach (var loot in hidden)
            {
                var template = loot.Item.StringTemplateId;
                if (!wanted.Contains(template) || carried.Contains(template))
                {
                    continue;
                }

                loot.ValidProfiles = new MongoID[] { player.ProfileId };
                loot.gameObject.SetActive(true);
                NotificationGate.Message("A quest item of your new quest is on this map: " + loot.Item.ShortName.Localized());
                Plugin.Log("TEST quest item live: " + loot.Item.ShortName.Localized() + " switched on at " + loot.transform.position + " - ok.");
            }
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 60f;
            Plugin.LogError("Quest items: " + e.Message);
        }
    }
}
