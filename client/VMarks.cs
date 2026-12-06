using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;

namespace Professional;

/// <summary>
/// Marks of the window (author 2026-12-05): equipment slots that another piece blocks, the items an active quest asks for, the level of the character on the own tag slot,
/// menus above everything and the removal of emptied ammunition boxes.
/// </summary>
public static partial class VStash
{
    /// <summary>An empty slot that cannot be used: a helmet with ears or face, an armored rig (no body armor).</summary>
    private static bool Blocked(Slot slot)
    {
        try
        {
            if (slot == null || slot.ContainedItem != null)
            {
                return false;
            }

            if (slot.BlockerSlots != null && slot.BlockerSlots.Any(s => s?.ContainedItem != null))
            {
                return true;
            }

            if (!(slot.ParentItem is InventoryEquipment equipment))
            {
                return false;
            }

            foreach (var other in equipment.Slots)
            {
                var worn = other.ContainedItem;
                var blocker = worn?.GetItemComponent<SlotBlockerComponent>();
                if (blocker == null)
                {
                    continue;
                }

                var template = blocker.Template;
                if (blocker.ConflictingSlotNames != null && blocker.ConflictingSlotNames.Contains(slot.ID)
                    || slot.ID == "Earpiece" && template.BlocksEarpiece || slot.ID == "Eyewear" && template.BlocksEyewear || slot.ID == "FaceCover" && template.BlocksFaceCover
                    || slot.ID == "Headwear" && template.BlocksHeadwear || slot.ID == "ArmorVest" && template.BlocksArmorVest)
                {
                    return true;
                }
            }

            // a respirator or helmet that goes with hardly any headset (the DevTac Ronin: 14 of 15 conflict) takes the place of the earpiece as well
            if (slot.ID == "Earpiece" && equipment.GetSlot(EquipmentSlot.Headwear)?.ContainedItem is Item head && ConflictingHeadsets(head) >= 10)
            {
                return true;
            }

            // an armored rig takes the place of the body armor
            return slot.ID == "ArmorVest" && equipment.GetSlot(EquipmentSlot.TacticalVest)?.ContainedItem is Item rig && rig.GetAllItems().Any(i => i.GetItemComponent<ArmorComponent>() != null);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The armor of an item with its plates: the highest class and the durability of every part that has one; null for what protects nothing.</summary>
    private static (int Class, string Condition, int Percent)? ArmorOf(Item item)
    {
        try
        {
            if (item == null)
            {
                return null;
            }

            var parts = item.GetItemComponentsInChildren<ArmorComponent>(true).Where(a => a != null && a.ArmorClass > 0).ToList();
            if (parts.Count == 0)
            {
                return null;
            }

            var lines = new List<string>();
            float now = 0f, full = 0f;
            foreach (var part in parts)
            {
                var repair = part.Item.GetItemComponent<RepairableComponent>();
                if (repair != null && repair.MaxDurability > 0)
                {
                    now += repair.Durability;
                    full += repair.MaxDurability;
                    lines.Add(part.Item.ShortName.Localized() + "  class " + part.ArmorClass + ":  " + Math.Round(repair.Durability) + " / " + Math.Round(repair.MaxDurability));
                }
            }

            const int most = 10;
            if (lines.Count > most)
            {
                var more = lines.Count - most;
                lines = lines.Take(most).Concat(new[] { "... " + more + " more part(s)" }).ToList();
            }

            return (parts.Max(a => a.ArmorClass), string.Join("\n", lines), full > 0f ? (int)Math.Round(now * 100f / full) : -1);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The condition of armor as on any worn item: the bar at the bottom and the percent at the bottom right (top right for a rig, whose bottom right says how full it is).</summary>
    private static void ArmorCondition(RectTransform box, int percent, bool top)
    {
        var share = Mathf.Clamp01(percent / 100f);
        var bar = MessagesPanel.Node(box, "armor bar");
        bar.anchorMin = new Vector2(0f, 0f);
        bar.anchorMax = new Vector2(share, 0f);
        bar.pivot = new Vector2(0f, 0f);
        bar.offsetMin = Vector2.zero;
        bar.offsetMax = new Vector2(0f, 3f);
        var image = bar.gameObject.AddComponent<UnityEngine.UI.Image>();
        image.color = share > 0.5f ? new Color32(90, 200, 110, 230) : share > 0.2f ? new Color32(230, 190, 70, 230) : new Color32(220, 80, 70, 230);
        image.raycastTarget = false;
        var node = MessagesPanel.Node(box, "armor percent");
        MessagesPanel.Stretch(node);
        var text = node.gameObject.AddComponent<TextMeshProUGUI>();
        text.text = percent + "%";
        text.fontSize = 12f;
        text.color = MessagesPanel.Ink;
        text.alignment = top ? TextAlignmentOptions.TopRight : TextAlignmentOptions.BottomRight;
        text.margin = top ? new Vector4(0f, 3f, 3f, 0f) : new Vector4(0f, 0f, 3f, 4f);
        text.raycastTarget = false;
    }

    private static void ClassLabel(RectTransform box, int armorClass)
    {
        var node = MessagesPanel.Node(box, "armor class");
        MessagesPanel.Stretch(node);
        var text = node.gameObject.AddComponent<TextMeshProUGUI>();
        text.text = "C" + armorClass;
        text.fontSize = 13f;
        text.fontStyle = FontStyles.Bold;
        text.color = MessagesPanel.Ink;
        text.alignment = TextAlignmentOptions.BottomLeft;
        text.margin = new Vector4(3f, 0f, 0f, 4f);
        text.raycastTarget = false;
    }

    /// <summary>The magazine built into a weapon that is loaded round by round (pump and bolt guns), else null.</summary>
    private static Magazine Inner(Item item)
    {
        try
        {
            return item is Weapon weapon && weapon.ReloadMode == Weapon.EReloadMode.InternalMagazine ? weapon.GetCurrentMagazine() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// A built-in magazine of a weapon in a slot (sling, back) is not loaded by the game while the weapon is not in the hands (author 2026-12-05): it is taken into the hands first.
    /// </summary>
    private static async System.Threading.Tasks.Task<bool> HandsFor(Magazine magazine)
    {
        try
        {
            var weapon = magazine.Parent?.Container?.ParentItem as Weapon;
            var player = GamePlayerOwner.MyPlayer;
            if (weapon == null || player == null || !Plugin.IsInRaid() || InHands(weapon) || !(weapon.CurrentAddress is SlotItemAddress at && at.Container?.ParentItem is InventoryEquipment))
            {
                return true;
            }

            player.SetItemInHands(weapon, _ => { });
            for (var wait = 0; wait < 40 && !InHands(weapon); wait++)
            {
                await System.Threading.Tasks.Task.Delay(100);
            }

            await System.Threading.Tasks.Task.Delay(600); // the drawing of the weapon
            var there = InHands(weapon);
            Plugin.Log("TEST virtual stash: " + weapon.ShortName.Localized() + " taken into the hands to be loaded - " + (there ? "ok." : "it did not come."));
            if (!there)
            {
                NotificationGate.Warn("Take " + weapon.ShortName.Localized() + " into your hands to load it.");
            }

            return there;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the weapon could not be taken into the hands: " + e.Message);
            return true;
        }
    }

    /// <summary>Why the game refused, in plain words where it is known (author 2026-12-05: the texts with the item ids could not be read).</summary>
    private static string Why(string error)
    {
        if (string.IsNullOrEmpty(error))
        {
            return "It does not work.";
        }

        if (error.Contains("requires slot ArmorVest") && error.Contains("blocked"))
        {
            return "Take off your body armor first: an armored rig does not go with it.";
        }

        if (error.Contains("requires slot TacticalVest") && error.Contains("blocked"))
        {
            return "Take off your armored rig first: body armor does not go with it.";
        }

        // the ids of the items say nothing to the player
        return "It does not work: " + System.Text.RegularExpressions.Regex.Replace(error, @"\s*\(id: [0-9a-f]+\)", "");
    }

    private static int ConflictingHeadsets(Item head)
    {
        var templates = Comfort.Common.Singleton<ItemFactory>.Instance?.ItemTemplates;
        var conflicting = (head.Template as CompoundItemTemplate)?.ConflictingItems;
        if (templates == null || conflicting == null)
        {
            return 0;
        }

        return conflicting.Count(id => templates.TryGetValue(id, out var other) && other.ParentId.ToString() == "5645bcb74bdc2ded0b8b4578");
    }

    internal static void QuestsChanged() => _questAsked = -100f;

    private static HashSet<string> _questWanted = new HashSet<string>();
    private static float _questAsked = -100f;

    /// <summary>An active quest asks for this item (the needs list of the server, read at most every 20 s), or it is a quest item.</summary>
    private static bool QuestWants(Item item)
    {
        if (Time.unscaledTime - _questAsked > 20f)
        {
            _questAsked = Time.unscaledTime;
            LoadQuestWanted();
        }

        return item.QuestItem || _questWanted.Contains(item.TemplateId.ToString()) || QuestGear.Wants(item.TemplateId.ToString());
    }

    private static async void LoadQuestWanted()
    {
        try
        {
            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/needs", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            QuestStock.Read(reply);
            var set = new HashSet<string>();
            foreach (var entry in reply["Quests"] as JArray ?? new JArray())
            {
                set.Add((string)entry["Tpl"] ?? "");
            }

            foreach (var quest in reply["QuestList"] as JArray ?? new JArray())
            {
                foreach (var entry in quest["Items"] as JArray ?? new JArray())
                {
                    set.Add((string)entry["Tpl"] ?? "");
                    foreach (var other in entry["Any"] as JArray ?? new JArray())
                    {
                        set.Add((string)other);
                    }
                }
            }

            if (!set.SetEquals(_questWanted))
            {
                _questWanted = set;
                Plugin.Log("TEST quest marks: " + set.Count + " item kind(s) wanted by the quests - ok.");
                Redraw();
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Quest marks: " + e.Message);
        }
    }

    private static void QuestMark(RectTransform box, Item item = null)
    {
        // turquoise = still to collect; purple = there is enough of it in the gear and the stash together (author 2026-12-05)
        var colour = (Color32)(item != null && QuestStock.Has(item.TemplateId.ToString()) ? QuestStock.Enough : LootMarkers.QuestColour);
        AddFrame(box, colour, 2f, "quest frame", false);
        var node = MessagesPanel.Node(box, "quest mark");
        MessagesPanel.Stretch(node);
        var text = node.gameObject.AddComponent<TextMeshProUGUI>();
        text.text = "!";
        text.fontSize = 18f;
        text.fontStyle = FontStyles.Bold;
        text.color = colour;
        text.alignment = TextAlignmentOptions.Top;
        text.raycastTarget = false;
    }

    /// <summary>The level of the character on the own tag slot.</summary>
    private static void OwnLevel(RectTransform cell)
    {
        var level = StashScreen.CurrentProfile?.Info?.Level;
        if (level == null)
        {
            return;
        }

        foreach (var old in cell.GetComponentsInChildren<Transform>(true).Where(t => t.name == "dog tag level").ToList())
        {
            old.gameObject.SetActive(false);
        }

        var node = MessagesPanel.Node(cell, "own level");
        MessagesPanel.Stretch(node);
        var text = node.gameObject.AddComponent<TextMeshProUGUI>();
        text.text = level.Value.ToString();
        text.fontSize = 20f;
        text.fontStyle = FontStyles.Bold;
        text.color = MessagesPanel.Gold;
        text.alignment = TextAlignmentOptions.Center;
        text.raycastTarget = false;
    }

    /// <summary>A menu lies above every other layer of the window (opened containers, inspect windows).</summary>
    private static void OnTop(RectTransform menu)
    {
        var layer = menu.gameObject.AddComponent<Canvas>();
        layer.overrideSorting = true;
        layer.sortingOrder = (_canvas.GetComponent<Canvas>()?.sortingOrder ?? 0) + 30;
        menu.gameObject.AddComponent<UnityEngine.UI.GraphicRaycaster>();
    }

    private static readonly Dictionary<string, Item> Emptied = new Dictionary<string, Item>();
    private static readonly HashSet<string> EmptiedTried = new HashSet<string>();

    /// <summary>An ammunition box without cartridges is removed.</summary>
    private static async void DropEmptied()
    {
        if (Emptied.Count == 0 || _busy || _canvas == null)
        {
            return;
        }

        var pair = Emptied.First();
        Emptied.Remove(pair.Key);
        if (!(pair.Value is AmmoBox box) || box.Count > 0 || box.PinLockState == EItemPinLockState.Locked || box.CurrentAddress == null || !EmptiedTried.Add(box.Id))
        {
            return;
        }

        try
        {
            var controller = ControllerFor(box, null);
            var gone = await Run("remove the empty box " + box.ShortName.Localized(), s => ItemManipulator.Discard(box, controller, s), controller);
            Plugin.Log("TEST empty ammo box: " + box.ShortName.Localized() + (gone ? " removed - ok." : " stayed."));
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: removing an empty ammunition box: " + e.Message);
        }
    }
}
