using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using EFT.Quests;
using UnityEngine;

namespace Professional;

/// <summary>
/// Quests that count only with certain gear or weapons (author 2026-12-05, e.g. Setup: kill PMCs wearing UN gear with a certain shotgun): the pieces are marked like quest items, and under the quest each such objective says
/// what of it you wear right now. Read from the conditions of the accepted quests of the game; lists that name categories or very many items (any rifle) are left alone.
/// </summary>
internal static class QuestGear
{
    private const int Specific = 30;
    private static readonly EquipmentSlot[] Weapons = { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster };
    private static HashSet<string> _wanted = new HashSet<string>();
    private static float _at = -100f;

    private static object Field(object owner, string name)
    {
        for (var type = owner?.GetType(); type != null; type = type.BaseType)
        {
            var field = type.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (field != null)
            {
                return field.GetValue(owner);
            }
        }

        return null;
    }

    internal static IEnumerable<object> Inner(Condition condition) =>
        (Field(Field(condition, "_templateConditions"), "Conditions") as IEnumerable)?.Cast<object>() ?? Enumerable.Empty<object>();

    private static List<string> Strings(object value) => (value as IEnumerable)?.Cast<object>().Select(o => o.ToString()).ToList() ?? new List<string>();

    private static List<List<string>> Groups(object value) => (value as IEnumerable)?.Cast<object>().Select(Strings).Where(g => g.Count > 0).ToList() ?? new List<List<string>>();

    /// <summary>The items an accepted quest wants worn or used (read anew every 5 s).</summary>
    internal static bool Wants(string template)
    {
        if (Time.unscaledTime - _at > 5f)
        {
            _at = Time.unscaledTime;
            try
            {
                var set = new HashSet<string>();
                var controller = GamePlayerOwner.MyPlayer?.QuestController;
                foreach (var quest in controller?.Quests.Where(q => q.QuestStatus == EQuestStatus.Started && QuestTrack.Tracked(q.Id)) ?? Enumerable.Empty<Quest>())
                {
                    foreach (var condition in quest.GetConditions<ConditionCounterCreator>(EQuestStatus.AvailableForFinish).Where(c => !quest.IsConditionDone(c)))
                    {
                        foreach (var part in Inner(condition))
                        {
                            var weapons = part is ConditionKills ? Strings(Field(part, "weapon")) : new List<string>();
                            var worn = part is ConditionEquipment gear ? Groups(gear.equipmentInclusive).SelectMany(g => g).ToList() : new List<string>();
                            foreach (var list in new[] { weapons, worn }.Where(l => l.Count <= Specific))
                            {
                                set.UnionWith(list);
                            }
                        }
                    }
                }

                _wanted = set;
            }
            catch (Exception e)
            {
                _at = Time.unscaledTime + 30f;
                Plugin.Trace("Quest gear: " + e.Message);
            }
        }

        return _wanted.Contains(template);
    }

    private static string Name(string template) => (template + " ShortName").Localized();

    /// <summary>The line under an objective: what of the demanded gear and weapons is on you; null when the objective demands none.</summary>
    internal static string Status(Player player, Condition condition)
    {
        try
        {
            var equipment = player?.Profile?.Inventory?.Equipment;
            if (equipment == null || !(condition is ConditionCounterCreator))
            {
                return null;
            }

            var worn = new HashSet<string>(equipment.Slots.Where(s => s.ContainedItem != null).Select(s => s.ContainedItem.TemplateId.ToString()));
            var held = new HashSet<string>(Weapons.Select(s => equipment.GetSlot(s)?.ContainedItem).Where(i => i != null).Select(i => i.TemplateId.ToString()));
            string Mark(string tpl, bool on) => (on ? "<color=#4CD964>+ " : "<color=#D9604C>- ") + Name(tpl) + "</color>";
            var lines = new List<string>();
            foreach (var part in Inner(condition))
            {
                if (part is ConditionKills)
                {
                    var weapons = Strings(Field(part, "weapon"));
                    if (weapons.Count > 0 && weapons.Count <= Specific)
                    {
                        var mine = weapons.Where(held.Contains).ToList();
                        lines.Add("Weapon: " + (mine.Count > 0 ? string.Join(", ", mine.Select(t => Mark(t, true))) : "<color=#D9604C>none of " + string.Join(", ", weapons.Select(Name)) + "</color>"));
                    }
                }
                else if (part is ConditionEquipment gear)
                {
                    var wanted = Groups(gear.equipmentInclusive);
                    if (wanted.Count > 0)
                    {
                        // one of the groups is enough; every piece of that group must be on
                        var best = wanted.OrderBy(g => g.Count(t => !worn.Contains(t))).First();
                        var ready = best.All(worn.Contains);
                        lines.Add("Wear" + (wanted.Count > 1 ? " (1 of " + wanted.Count + " sets)" : "") + ": " + string.Join(", ", best.Select(t => Mark(t, worn.Contains(t)))) + (ready ? "  <color=#4CD964>ready</color>" : ""));
                    }

                    var banned = Groups(gear.equipmentExclusive).Where(g => g.All(worn.Contains)).SelectMany(g => g).Distinct().ToList();
                    if (Groups(gear.equipmentExclusive).Count > 0)
                    {
                        lines.Add(banned.Count > 0 ? "<color=#D9604C>Take off: " + string.Join(", ", banned.Select(Name)) + "</color>" : "<color=#4CD964>Nothing forbidden is worn</color>");
                    }
                }
            }

            return lines.Count == 0 ? null : "    " + string.Join("\n    ", lines);
        }
        catch (Exception e)
        {
            Plugin.Trace("Quest gear: " + e.Message);
            return null;
        }
    }
}
