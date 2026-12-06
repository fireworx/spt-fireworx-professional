using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.Quests;
using UnityEngine;

namespace Professional;

/// <summary>
/// Notices for accepted quests (author 2026-12-05): the demanded gear is on; the time of day for the kills has come; a weapon is built to the demands of a weapon quest (Gunsmith) and can be handed in.
/// </summary>
internal static class QuestNotify
{
    private static float _next;
    private static GameWorld _world;
    private static readonly HashSet<string> Told = new HashSet<string>();
    private static readonly Dictionary<string, (float At, string Quest)> Weapons = new Dictionary<string, (float, string)>();

    private static IEnumerable<Quest> Started() => GamePlayerOwner.MyPlayer?.QuestController?.Quests?.Where(q => q.QuestStatus == EQuestStatus.Started && QuestTrack.Tracked(q.Id)) ?? Enumerable.Empty<Quest>();

    /// <summary>The line for a weapon that an accepted weapon quest takes as it is ("Mechanic: Gunsmith - Part 1"), else null; looked at anew every few seconds.</summary>
    internal static string HandInFor(Item item, bool tell = true)
    {
        if (!(item is Weapon weapon))
        {
            return null;
        }

        if (Weapons.TryGetValue(weapon.Id, out var known) && Time.unscaledTime - known.At < 3f)
        {
            return known.Quest;
        }

        string fits = null;
        try
        {
            foreach (var quest in Started())
            {
                foreach (var condition in quest.GetConditions<ConditionWeaponAssembly>(EQuestStatus.AvailableForFinish).Where(c => !quest.IsConditionDone(c)))
                {
                    if (condition.target.Contains(weapon.TemplateId.ToString()) && Inventory.IsWeaponFitsCondition(weapon, condition))
                    {
                        fits = ZoneService.TraderName(quest.Template.TraderId) + ": " + quest.Template.Name;
                        break;
                    }
                }

                if (fits != null)
                {
                    break;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Weapon quest check: " + e.Message);
        }

        Weapons[weapon.Id] = (Time.unscaledTime, fits);
        if (tell && fits != null && Told.Add("weapon/" + weapon.Id + "/" + fits))
        {
            NotificationGate.Quest("You can hand in your " + weapon.ShortName.Localized() + " - " + fits);
            Plugin.Log("TEST quest notice: " + weapon.ShortName.Localized() + " can be handed in, " + fits + " - ok.");
        }

        return fits;
    }

    /// <summary>Says a thing once when it becomes true, and again after it was not true in between.</summary>
    private static void Tell(string key, bool now, string text)
    {
        if (!now)
        {
            Told.Remove(key);
        }
        else if (Told.Add(key))
        {
            NotificationGate.Quest(text);
            Plugin.Log("TEST quest notice: " + text);
        }
    }

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 3f;
        try
        {
            var world = Singleton<GameWorld>.Instance;
            var player = GamePlayerOwner.MyPlayer;
            var equipment = player?.Profile?.Inventory?.Equipment;
            if (world == null || equipment == null || !Plugin.IsInRaid())
            {
                return;
            }

            if (!ReferenceEquals(world, _world))
            {
                _world = world;
                Told.Clear();
                _next = Time.unscaledTime + 20f; // the raid is still starting
                return;
            }

            KnownQuests.Note(); // what was handed in stays out of the next briefing
            foreach (var weapon in equipment.GetAllItems().OfType<Weapon>().ToList())
            {
                HandInFor(weapon);
            }

            var worn = new HashSet<string>(equipment.Slots.Where(s => s.ContainedItem != null).Select(s => s.ContainedItem.TemplateId.ToString()));
            var held = new HashSet<string>(equipment.GetAllItems().OfType<Weapon>().Where(w => w.CurrentAddress is SlotItemAddress a && a.Container?.ParentItem is InventoryEquipment).Select(w => w.TemplateId.ToString()));
            var clock = world.GameDateTime;
            var hour = clock == null ? -1 : clock.Calculate().Hour;
            foreach (var quest in Started().ToList())
            {
                foreach (var condition in quest.GetConditions<ConditionCounterCreator>(EQuestStatus.AvailableForFinish).Where(c => !quest.IsConditionDone(c)))
                {
                    var parts = QuestGear.Inner(condition).ToList();
                    var gear = parts.OfType<ConditionEquipment>().FirstOrDefault(g => g.equipmentInclusive != null && g.equipmentInclusive.Length > 0);
                    var kills = parts.OfType<ConditionKills>().FirstOrDefault();
                    if (gear != null)
                    {
                        var ready = gear.equipmentInclusive.Any(group => group.All(worn.Contains))
                                    && (kills?.weapon == null || kills.weapon.Length == 0 || kills.weapon.Length > 30 || kills.weapon.Any(held.Contains));
                        Tell("gear/" + condition.id, ready, "Right gear on for the quest: " + quest.Template.Name);
                    }

                    var time = kills?.daytime;
                    if (time != null && time.from != time.to && hour >= 0)
                    {
                        var now = time.from < time.to ? hour >= time.from && hour < time.to : hour >= time.from || hour < time.to;
                        Tell("time/" + condition.id, now, "Now is the time (" + time.from + ":00 - " + time.to + ":00) for the quest: " + quest.Template.Name);
                    }
                }
            }
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 60f;
            Plugin.LogError("Quest notices: " + e.Message);
        }
    }
}
