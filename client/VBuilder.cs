using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The weapon builder (author 2026-12-03, planned after the builder of the game): a tab with all the weapons of the stash, the carried gear and the hands. A weapon is shown as a picture with a card
/// for each slot; a click on a slot lists the parts that fit it (from the stash, the carried gear, and parts that are not owned, to plan a build and put the missing ones on the wishlist). The plan is
/// a copy of the weapon made of the game's own items (the stats are those of the game); BUILD IT puts what is owned on the real weapon. A weapon in the hands or worn is shut: only the parts that
/// the game allows in a raid can be changed. Builds are saved on the server in a format of their own (gunbuilds\{profile}.json).
/// </summary>
public static partial class VStash
{
    // ---- state of the tab
    private static string _bWeaponId, _bSlotKey, _bSort = "NAME", _bFilter = "";
    private static Weapon _bReal, _bVirtual;
    private static Dictionary<string, string> _bPlan = new Dictionary<string, string>();
    private static bool _bFlip, _bShowBuilds, _bShowQuests;
    private static List<JToken> _bQuestList = new List<JToken>();
    private static List<string> _bLimits = new List<string>();
    private static bool _srcStash = true, _srcInv = true, _srcHands = true, _srcCatalog;
    private static string _wFilter = "";
    private static readonly Dictionary<string, Weapon> Phantoms = new Dictionary<string, Weapon>();
    private static bool _candStash = true, _candInv = true, _candMissing = true;
    private static List<JToken> _bBuilds = new List<JToken>();
    private static readonly HashSet<string> BSkipped = new HashSet<string>();
    private static string _bClass = "";
    private static string _bSelTpl = "";
    private static RectTransform _bDot, _bPicture, _bPictureImage;
    private static Image _bShown;

    private static readonly Dictionary<string, string> ClassNames = new Dictionary<string, string>
    {
        ["assaultRifle"] = "ASSAULT RIFLES", ["assaultCarbine"] = "CARBINES", ["smg"] = "SMGS", ["shotgun"] = "SHOTGUNS", ["marksmanRifle"] = "MARKSMAN", ["sniperRifle"] = "SNIPER",
        ["machinegun"] = "MACHINE GUNS", ["pistol"] = "PISTOLS", ["grenadeLauncher"] = "LAUNCHERS", ["specialWeapon"] = "SPECIAL",
    };

    /// <summary>Where a slot sits on the picture of a weapon (muzzle left, stock right, as the icons are drawn): a rough place by the name of the slot, as fractions of the picture from the left and from the top.</summary>
    private static (float X, float Y) SlotSpot(string key)
    {
        var name = key.Substring(key.LastIndexOf('/') + 1).ToLowerInvariant();
        if (name.Contains("muzzle")) return (0.05f, 0.45f);
        if (name.Contains("barrel")) return (0.2f, 0.45f);
        if (name.Contains("gas")) return (0.3f, 0.36f);
        if (name.Contains("handguard")) return (0.33f, 0.52f);
        if (name.Contains("foregrip")) return (0.3f, 0.72f);
        if (name.Contains("bipod")) return (0.2f, 0.75f);
        if (name.Contains("launcher")) return (0.25f, 0.65f);
        if (name.Contains("tactical")) return (0.32f, 0.62f);
        if (name.Contains("sight_front")) return (0.18f, 0.24f);
        if (name.Contains("sight_rear")) return (0.5f, 0.24f);
        if (name.Contains("scope") || name.Contains("sight")) return (0.45f, 0.2f);
        if (name.Contains("mount")) return (0.4f, 0.26f);
        if (name.Contains("magazine")) return (0.55f, 0.8f);
        if (name.Contains("pistol_grip")) return (0.65f, 0.72f);
        if (name.Contains("charge")) return (0.55f, 0.3f);
        if (name.Contains("stock")) return (0.9f, 0.5f);
        if (name.Contains("reciever") || name.Contains("receiver")) return (0.52f, 0.45f);
        if (name.Contains("trigger") || name.Contains("hammer") || name.Contains("catch")) return (0.6f, 0.62f);
        return (0.5f, 0.5f);
    }

    private static void DotAt(string key)
    {
        try
        {
            if (_bDot == null || _bPicture == null)
            {
                return;
            }

            if (Builder3D.On)
            {
                _bHoverKey = key; // the point follows the turning weapon (Dot3DTick)
                Dot3DTick();
                return;
            }

            var (fx, fy) = SlotSpot(key);
            if (_bFlip)
            {
                fx = 1f - fx;
            }

            var area = _bPicture.rect.size - new Vector2(20f, 20f);
            var shownWidth = area.x;
            var shownHeight = area.y;
            var sprite = _bShown != null ? _bShown.sprite : null;
            if (sprite != null && sprite.rect.width > 1f && sprite.rect.height > 1f)
            {
                var scale = Mathf.Min(area.x / sprite.rect.width, area.y / sprite.rect.height);
                shownWidth = sprite.rect.width * scale;
                shownHeight = sprite.rect.height * scale;
            }

            var left = 10f + (area.x - shownWidth) / 2f;
            var bottom = 10f + (area.y - shownHeight) / 2f;
            _bDot.anchoredPosition = new Vector2(left + fx * shownWidth, bottom + (1f - fy) * shownHeight);
            _bDot.gameObject.SetActive(true);
        }
        catch (Exception)
        {
        }
    }

    private static string _bHoverKey;

    /// <summary>In the 3D picture the point of the slot under the mouse is worked out again every frame (the weapon turns).</summary>
    internal static void Dot3DTick()
    {
        if (_bHoverKey == null || _bDot == null || _bPicture == null)
        {
            return;
        }

        var spot = Builder3D.SpotOf(_bHoverKey);
        if (spot == null)
        {
            _bDot.gameObject.SetActive(false);
            return;
        }

        var size = _bPicture.rect.size;
        _bDot.anchoredPosition = new Vector2(spot.Value.x * size.x, spot.Value.y * size.y);
        _bDot.gameObject.SetActive(true);
    }

    private static void DotOff()
    {
        _bHoverKey = null;
        if (_bDot != null)
        {
            _bDot.gameObject.SetActive(false);
        }
    }

    private static RectTransform BGrid(RectTransform parent, string name, Vector2 cell)
    {
        var node = MessagesPanel.Node(parent, name);
        var grid = node.gameObject.AddComponent<GridLayoutGroup>();
        grid.cellSize = cell;
        grid.spacing = new Vector2(6f, 6f);
        grid.childAlignment = TextAnchor.UpperLeft;
        var fit = node.gameObject.AddComponent<ContentSizeFitter>();
        fit.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        return node;
    }

    private sealed class BWeapon
    {
        public Weapon Item;
        public string Where;
        public bool Locked;
        /// <summary>A weapon you do not own, only to plan a build and wish for it.</summary>
        public bool Phantom;
    }

    private sealed class BNode
    {
        public Slot Slot;
        public string Key;
        public int Depth;
        public Item Part => Slot.ContainedItem;
    }

    private sealed class BCand
    {
        public string Tpl;
        public string Name;
        public int Owned;
        public float Ergo, Recoil, Weight;
        public bool Conflict;
        public string Why;
        public bool Current;
    }

    // ------------------------------------------------------------------ the weapons

    private static List<BWeapon> BuilderWeapons()
    {
        var result = new List<BWeapon>();
        try
        {
            var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
            if (_srcStash && _stash != null)
            {
                foreach (var root in _stash.Grid.Items.ToList())
                {
                    foreach (var weapon in root.GetAllItems().OfType<Weapon>().Where(w => w.CurrentAddress is GridItemAddress))
                    {
                        result.Add(new BWeapon { Item = weapon, Where = "stash", Locked = false });
                    }
                }
            }

            if (equipment != null)
            {
                foreach (var weapon in equipment.GetAllItems().OfType<Weapon>())
                {
                    var worn = weapon.CurrentAddress is SlotItemAddress slotAddress && ReferenceEquals(slotAddress.Container?.ParentItem, equipment);
                    if (worn && _srcHands)
                    {
                        result.Add(new BWeapon { Item = weapon, Where = "worn", Locked = true });
                    }
                    else if (!worn && _srcInv && weapon.CurrentAddress is GridItemAddress)
                    {
                        result.Add(new BWeapon { Item = weapon, Where = "inventory", Locked = false });
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: the weapons: " + e.Message);
        }

        // weapons you do not own: every weapon of the game, to plan a build for it and put the weapon and its parts on the wishlist (kept by template, so the pick survives a redraw)
        if (_srcCatalog)
        {
            try
            {
                var filter = (_wFilter ?? "").Trim().ToLowerInvariant();
                foreach (var template in Singleton<ItemFactory>.Instance.ItemTemplates.Values.Where(x => x is WeaponTemplate))
                {
                    var tpl = template._id.ToString();
                    var name = (tpl + " ShortName").Localized();
                    if (string.IsNullOrEmpty(name) || name == tpl + " ShortName")
                    {
                        continue;
                    }

                    if (filter.Length > 0 && !name.ToLowerInvariant().Contains(filter))
                    {
                        continue;
                    }

                    if (!Phantoms.TryGetValue(tpl, out var phantom) || phantom == null)
                    {
                        phantom = MakeItem(tpl) as Weapon;
                        Phantoms[tpl] = phantom;
                    }

                    if (phantom != null)
                    {
                        result.Add(new BWeapon { Item = phantom, Where = "not owned", Locked = false, Phantom = true });
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Weapon builder: the catalog: " + e.Message);
            }
        }

        return result;
    }

    /// <summary>
    /// Changing a weapon is allowed where Modify is: in the main menu, in a hideout zone or at a trader, and anywhere in a raid with both tools, the Leatherman Multitool and the gun lube (the rule of
    /// the mod's Modify, see RaidModify). Planning is allowed everywhere.
    /// </summary>
    internal static bool ModdingHere()
    {
        var player = GamePlayerOwner.MyPlayer;
        return !Plugin.IsInRaid() || player == null || ZoneService.InZoneNow(player) || RaidModify.HasTools();
    }

    private const string ModdingHint = "Here you can only plan. To change a weapon go to the hideout or a trader, or carry the Leatherman Multitool and the #FireKlean gun lube.";

    /// <summary>In a raid a worn weapon can only be changed where the game allows it (the parts marked as raid moddable).</summary>
    private static bool BuilderRestricted(BWeapon weapon) => weapon != null && weapon.Locked && Plugin.IsInRaid();

    // ------------------------------------------------------------------ the slots and the plan

    private static void CollectNodes(CompoundItem holder, string prefix, int depth, List<BNode> list)
    {
        if (holder?.Slots == null)
        {
            return;
        }

        foreach (var slot in holder.Slots)
        {
            if (holder is Weapon armed && armed.Chambers != null && armed.Chambers.Contains(slot))
            {
                continue; // the chambers are for ammunition
            }

            var key = prefix.Length == 0 ? slot.ID : prefix + "/" + slot.ID;
            list.Add(new BNode { Slot = slot, Key = key, Depth = depth });
            if (slot.ContainedItem is CompoundItem inner && inner.Slots != null && inner.Slots.Length > 0)
            {
                CollectNodes(inner, key, depth + 1, list);
            }
        }
    }

    private static Dictionary<string, string> PlanFrom(Weapon real)
    {
        var plan = new Dictionary<string, string>();
        var nodes = new List<BNode>();
        CollectNodes(real, "", 0, nodes);
        foreach (var node in nodes.Where(n => n.Part != null))
        {
            plan[node.Key] = node.Part.TemplateId.ToString();
        }

        return plan;
    }

    private static void AttachPlan(CompoundItem holder, string prefix, Dictionary<string, string> plan)
    {
        if (holder?.Slots == null)
        {
            return;
        }

        foreach (var slot in holder.Slots)
        {
            if (holder is Weapon armed && armed.Chambers != null && armed.Chambers.Contains(slot))
            {
                continue;
            }

            var key = prefix.Length == 0 ? slot.ID : prefix + "/" + slot.ID;
            if (!plan.TryGetValue(key, out var tpl) || string.IsNullOrEmpty(tpl))
            {
                continue;
            }

            var part = MakeItem(tpl);
            if (part == null)
            {
                continue;
            }

            slot.Add(part); // the raw add of the slot: the copy is only a picture of the plan
            if (part is CompoundItem inner)
            {
                AttachPlan(inner, key, plan);
            }
        }
    }

    /// <summary>A weapon of the game's own items with the parts of the plan (never in an inventory): the stats come from it.</summary>
    private static Weapon BuildVirtual(Weapon real, Dictionary<string, string> plan)
    {
        var copy = MakeItem(real.TemplateId.ToString()) as Weapon;
        if (copy != null)
        {
            AttachPlan(copy, "", plan);
        }

        return copy;
    }

    private static Slot FindSlot(Weapon weapon, string key)
    {
        CompoundItem holder = weapon;
        Slot slot = null;
        foreach (var id in key.Split('/'))
        {
            slot = holder?.Slots?.FirstOrDefault(s => s.ID == id);
            if (slot == null)
            {
                return null;
            }

            holder = slot.ContainedItem as CompoundItem;
        }

        return slot;
    }

    private static void SelectWeapon(BWeapon weapon)
    {
        _bReal = weapon?.Item;
        _bSelTpl = "";
        _bWeaponId = _bReal?.Id;
        _bSlotKey = null;
        _bShowBuilds = false;
        _bShowQuests = false;
        _bLimits = new List<string>();
        BSkipped.Clear();
        _bPlan = _bReal != null ? PlanFrom(_bReal) : new Dictionary<string, string>();
        _bVirtual = _bReal != null ? BuildVirtual(_bReal, _bPlan) : null;
    }

    private static void RebuildVirtual()
    {
        _bVirtual = _bReal != null ? BuildVirtual(_bReal, _bPlan) : null;
    }

    private static bool IsAllowedTemplate(Slot slot, ItemTemplate template)
    {
        var templates = Singleton<ItemFactory>.Instance.ItemTemplates;
        var allowed = new HashSet<string>(slot.Filters.Where(f => f?.Filter != null).SelectMany(f => f.Filter).Select(id => id.ToString()));
        var excluded = new HashSet<string>(slot.Filters.Where(f => f?.ExcludedFilter != null).SelectMany(f => f.ExcludedFilter).Select(id => id.ToString()));
        if (allowed.Count == 0)
        {
            return false;
        }

        var hit = false;
        var current = template;
        for (var step = 0; current != null && step < 12; step++)
        {
            var id = current._id.ToString();
            if (excluded.Contains(id))
            {
                return false;
            }

            hit |= allowed.Contains(id);
            if (current.ParentId == null || !templates.TryGetValue(current.ParentId.Value, out var parent))
            {
                break;
            }

            current = parent;
        }

        return hit;
    }

    /// <summary>The parts of the stash and the carried gear that lie free (not on a weapon), by template.</summary>
    private static Dictionary<string, List<Item>> OwnedFree()
    {
        var map = new Dictionary<string, List<Item>>();
        void Take(IEnumerable<Item> roots)
        {
            foreach (var root in roots)
            {
                foreach (var item in root.GetAllItems())
                {
                    if (item.CurrentAddress is GridItemAddress)
                    {
                        var tpl = item.TemplateId.ToString();
                        if (!map.TryGetValue(tpl, out var list))
                        {
                            map[tpl] = list = new List<Item>();
                        }

                        list.Add(item);
                    }
                }
            }
        }

        try
        {
            if (_candStash && _stash != null)
            {
                Take(_stash.Grid.Items.ToList());
            }

            if (_candInv)
            {
                var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
                foreach (var which in CarryOrder)
                {
                    if (equipment?.GetSlot(which)?.ContainedItem is CompoundItem bag && bag.Grids != null)
                    {
                        foreach (var grid in bag.Grids)
                        {
                            Take(grid.Items.ToList());
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: the parts at hand: " + e.Message);
        }

        return map;
    }

    private static List<BCand> BuilderCandidates(BNode node)
    {
        var result = new List<BCand>();
        var templates = Singleton<ItemFactory>.Instance.ItemTemplates;
        var owned = OwnedFree();
        // the slot of a weapon without what the plan has in this slot (and below it): the fit of each part is tried on it
        var without = new Dictionary<string, string>(_bPlan);
        foreach (var k in without.Keys.Where(k => k == node.Key || k.StartsWith(node.Key + "/", StringComparison.Ordinal)).ToList())
        {
            without.Remove(k);
        }

        var test = BuildVirtual(_bReal, without);
        var testSlot = test != null ? FindSlot(test, node.Key) : null;
        _bPlan.TryGetValue(node.Key, out var currentTpl);
        var filter = (_bFilter ?? "").Trim().ToLowerInvariant();
        foreach (var template in templates.Values)
        {
            if (template == null || !IsAllowedTemplate(node.Slot, template))
            {
                continue;
            }

            var tpl = template._id.ToString();
            var name = (tpl + " Name").Localized();
            if (string.IsNullOrEmpty(name) || name == tpl + " Name")
            {
                name = template._name ?? tpl;
            }

            if (filter.Length > 0 && !name.ToLowerInvariant().Contains(filter))
            {
                continue;
            }

            owned.TryGetValue(tpl, out var have);
            var count = have?.Count ?? 0;
            if (count == 0 && !_candMissing && tpl != currentTpl)
            {
                continue;
            }

            if (count > 0 && !(_candStash || _candInv) && tpl != currentTpl)
            {
                continue;
            }

            var mod = template as ModTemplate;
            result.Add(new BCand { Tpl = tpl, Name = name, Owned = count, Ergo = mod != null ? mod.Ergonomics : 0f, Recoil = mod != null ? mod.Recoil : 0f, Weight = template.Weight, Current = tpl == currentTpl });
        }

        switch (_bSort)
        {
            case "ERGO":
                result = result.OrderByDescending(c => c.Ergo).ThenBy(c => c.Name).ToList();
                break;
            case "RECOIL":
                result = result.OrderBy(c => c.Recoil).ThenBy(c => c.Name).ToList();
                break;
            case "WEIGHT":
                result = result.OrderBy(c => c.Weight).ThenBy(c => c.Name).ToList();
                break;
            default:
                result = result.OrderByDescending(c => c.Current).ThenByDescending(c => c.Owned > 0).ThenBy(c => c.Name).ToList();
                break;
        }

        // the fit (conflicts, blocked slots) of the ones that are shown
        foreach (var cand in result.Take(100))
        {
            try
            {
                var item = MakeItem(cand.Tpl);
                if (item != null && testSlot != null && !cand.Current)
                {
                    var simulated = testSlot.Add(item, true);
                    if (simulated.Failed)
                    {
                        cand.Conflict = true;
                        cand.Why = simulated.Error?.ToString() ?? "does not fit here";
                    }
                }
            }
            catch (Exception)
            {
                // taken as fitting: the real attach says no if it does not
            }
        }

        return result;
    }

    private static bool PlanSet(BNode node, string tpl)
    {
        var plan = new Dictionary<string, string>(_bPlan);
        var children = plan.Where(p => p.Key.StartsWith(node.Key + "/", StringComparison.Ordinal)).ToList();
        foreach (var k in plan.Keys.Where(k => k == node.Key || k.StartsWith(node.Key + "/", StringComparison.Ordinal)).ToList())
        {
            plan.Remove(k);
        }

        var test = BuildVirtual(_bReal, plan);
        var slot = test != null ? FindSlot(test, node.Key) : null;
        var item = MakeItem(tpl);
        if (slot == null || item == null)
        {
            return false;
        }

        var result = slot.Add(item, true);
        if (result.Failed)
        {
            NotificationGate.Warn("It does not fit here: " + (result.Error?.ToString() ?? "conflict"));
            return false;
        }

        plan[node.Key] = tpl;
        // what hung on the old part stays where the new one has a place for it
        var probe = BuildVirtual(_bReal, plan);
        foreach (var child in children)
        {
            var childSlot = probe != null ? FindSlot(probe, child.Key) : null;
            var childItem = MakeItem(child.Value);
            if (childSlot != null && childItem != null && childSlot.ContainedItem == null && childSlot.CheckCompatibility(childItem))
            {
                childSlot.Add(childItem);
                plan[child.Key] = child.Value;
            }
        }

        _bPlan = plan;
        RebuildVirtual();
        return true;
    }

    private static void PlanClear(BNode node)
    {
        foreach (var k in _bPlan.Keys.Where(k => k == node.Key || k.StartsWith(node.Key + "/", StringComparison.Ordinal)).ToList())
        {
            _bPlan.Remove(k);
        }

        RebuildVirtual();
    }

    // ------------------------------------------------------------------ the stats

    private static string StatLine(string name, float real, float plan, bool lowerIsBetter, string unit = "")
    {
        var delta = plan - real;
        var good = Mathf.Abs(delta) < 0.005f ? "" : (delta < 0f) == lowerIsBetter ? "#70d080" : "#e06060";
        var text = name + "  " + plan.ToString("0.##") + unit;
        return good.Length == 0 ? text : text + "   <color=" + good + ">" + (delta > 0f ? "+" : "") + delta.ToString("0.##") + "</color>";
    }

    /// <summary>The values the game itself works out for the planned weapon (the quest is checked with these): effective distance, tactical slots left empty, muzzle velocity, accuracy, and the durability of the real weapon.</summary>
    private static List<string> GameValues()
    {
        var lines = new List<string>();
        try
        {
            if (_bVirtual == null)
            {
                return lines;
            }

            var parts = new List<string>();
            foreach (var attribute in _bVirtual.Attributes ?? new List<ItemAttribute>())
            {
                var id = attribute.Id.ToString();
                if (id.IndexOf("Effective", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("Velocity", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("Accuracy", StringComparison.OrdinalIgnoreCase) >= 0
                    || id.IndexOf("Durab", StringComparison.OrdinalIgnoreCase) >= 0 || id.IndexOf("Tactical", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var value = attribute.StringValue?.Invoke();
                    if (!string.IsNullOrWhiteSpace(value))
                    {
                        parts.Add(attribute.DisplayName + " " + value);
                    }
                }
            }

            parts.Add("empty tactical slots " + _bVirtual.EmptyTacticalSlotCount);
            if (_bReal != null && _bReal.Repairable != null)
            {
                parts.Add("durability of your weapon " + Math.Round(_bReal.Repairable.Durability) + "/" + Math.Round(_bReal.Repairable.MaxDurability));
            }

            lines.Add("The game's own values for this plan: " + string.Join(", ", parts));
            Plugin.Log("TEST weapon builder: game values of the plan - " + string.Join(", ", parts) + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Builder game values: " + e.Message);
        }

        return lines;
    }

    /// <summary>The final plan goes to the server (the parts list and the wishlist follow it), and the answer says for every part how many you have and where it lies (what the Gunsmith Helper showed).</summary>
    private static async Task<List<string>> StoreAndLocate(string questId, string weapon)
    {
        var lines = new List<string>();
        try
        {
            var groups = new JArray(_bPlan.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => new JObject { ["Slot"] = p.Key, ["Options"] = new JArray(p.Value) }));
            await RequestHandler.PostJsonAsync("/pro/builds/store", new JObject { ["Quest"] = questId, ["Weapon"] = weapon, ["Groups"] = groups }.ToString(Newtonsoft.Json.Formatting.None));
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/list", "{}"));
            var quest = (reply["Quests"] as JArray)?.FirstOrDefault(q => (string)q["Id"] == questId);
            if (quest == null)
            {
                return lines;
            }

            var carried = HideoutBuild.Carried(GamePlayerOwner.MyPlayer);
            var missing = 0;
            lines.Add("Parts of the plan, and where they lie:");
            foreach (var part in quest["Parts"] as JArray ?? new JArray())
            {
                var partTpl = (string)part["Tpl"];
                var need = (int)part["Need"];
                carried.TryGetValue(partTpl, out var inHands);
                var have = (int)part["Have"] + inHands;
                if (have < need)
                {
                    missing++;
                }

                lines.Add((have >= need ? "+ " : "- ") + BuildParts.NameOf(partTpl) + "  " + Math.Min(have, need) + "/" + need + "   " + BuildParts.Places(part["Places"] as JArray ?? new JArray(), inHands));
            }

            lines.Add(missing == 0 ? "You have every part." : missing + " part(s) missing: they are on your wishlist (the needs overview lists them).");
        }
        catch (Exception e)
        {
            Plugin.Trace("Builder: store and locate: " + e.Message);
        }

        return lines;
    }

    private static string BuilderStats()
    {
        try
        {
            if (_bReal == null || _bVirtual == null)
            {
                return "";
            }

            return StatLine("ERGONOMICS", _bReal.ErgonomicsTotal, _bVirtual.ErgonomicsTotal, false) + "      "
                   + StatLine("RECOIL", _bReal.RecoilTotal, _bVirtual.RecoilTotal, true) + "      "
                   + StatLine("WEIGHT", _bReal.TotalWeight, _bVirtual.TotalWeight, true, " kg");
        }
        catch (Exception)
        {
            return "";
        }
    }

    // ------------------------------------------------------------------ the tab

    private static RectTransform BRow(RectTransform parent, float height)
    {
        var row = MessagesPanel.Node(parent, "row");
        var size = row.gameObject.AddComponent<LayoutElement>();
        size.minHeight = size.preferredHeight = height;
        var layout = MessagesPanel.Horizontal(row, 8f);
        layout.childAlignment = TextAnchor.MiddleLeft;
        return row;
    }

    private static void BuilderTab(RectTransform column)
    {
        try
        {
            var weapons = BuilderWeapons();
            if (_bReal == null || !weapons.Any(w => w.Item.Id == _bWeaponId))
            {
                SelectWeapon(weapons.FirstOrDefault());
            }
            else if (!ReferenceEquals(weapons.First(w => w.Item.Id == _bWeaponId).Item, _bReal))
            {
                SelectWeapon(weapons.First(w => w.Item.Id == _bWeaponId)); // the window was loaded again: the object of the weapon is another one
            }

            var body = MessagesPanel.Node(column, "builder");
            MessagesPanel.Flexible(body.gameObject, 1f, 1f);
            var layout = MessagesPanel.Horizontal(body, 14f);
            layout.childAlignment = TextAnchor.UpperLeft;
            layout.childForceExpandHeight = true;
            var left = MessagesPanel.Node(body, "weapons");
            MessagesPanel.Fixed(left.gameObject, 340f);
            MessagesPanel.Flexible(left.gameObject, 0f, 1f);
            MessagesPanel.Vertical(left, 8f, new RectOffset(0, 0, 0, 0));
            var middle = MessagesPanel.Node(body, "weapon");
            MessagesPanel.Flexible(middle.gameObject, 1.4f, 1f);
            MessagesPanel.Vertical(middle, 8f, new RectOffset(0, 0, 0, 0));
            RectTransform right = null;
            if (_bShowBuilds || _bShowQuests)
            {
                right = MessagesPanel.Node(body, "parts");
                MessagesPanel.Flexible(right.gameObject, 1.1f, 1f);
                MessagesPanel.Vertical(right, 8f, new RectOffset(0, 0, 0, 0));
            }

            BuilderWeaponList(left, weapons);
            var current = weapons.FirstOrDefault(w => w.Item.Id == _bWeaponId);
            if (current == null)
            {
                MessagesPanel.Text(middle, "No weapon here. Put one in the stash or carry one.", 22f, Dim, false);
                return;
            }

            BuilderWeaponView(middle, current);
            if (right != null)
            {
                BuilderRight(right, current);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: " + e);
            MessagesPanel.Text(column, "The builder could not be shown, see the log.", 22f, Dim, false);
        }
    }

    private static void BuilderWeaponList(RectTransform left, List<BWeapon> weapons)
    {
        MessagesPanel.Text(left, "WEAPONS", 20f, MessagesPanel.Gold, true);
        var sources = BRow(left, 40f);
        void Source(string label, bool on, Action toggle)
        {
            MessagesPanel.Button(sources, (on ? "[x] " : "[ ] ") + label, () => { toggle(); Redraw(); }, true, label.Length > 7 ? 120f : 92f, on);
        }

        Source("STASH", _srcStash, () => _srcStash = !_srcStash);
        Source("INVENTORY", _srcInv, () => _srcInv = !_srcInv);
        Source("HANDS", _srcHands, () => _srcHands = !_srcHands);
        var catalog = BRow(left, 40f);
        MessagesPanel.Button(catalog, (_srcCatalog ? "[x] " : "[ ] ") + "NOT OWNED (PLAN ONLY)", () => { _srcCatalog = !_srcCatalog; Redraw(); }, true, 300f, _srcCatalog);
        if (_srcCatalog)
        {
            BuilderSearch(left, _wFilter, text => { _wFilter = text ?? ""; Redraw(); });
        }

        // the kinds of weapons: a click shows only those (author 2026-12-04)
        var kinds = weapons.GroupBy(w => w.Item.WeapClass ?? "").Where(g => g.Key.Length > 0).OrderBy(g => g.Key).ToList();
        if (kinds.Count > 1)
        {
            var chips = BGrid(left, "kinds", new Vector2(104f, 34f));
            MessagesPanel.Button(chips, "ALL", () => { _bClass = ""; Redraw(); }, true, 104f, _bClass.Length == 0);
            foreach (var kind in kinds)
            {
                var key = kind.Key;
                MessagesPanel.Button(chips, (ClassNames.TryGetValue(key, out var shortName) ? shortName : key.ToUpperInvariant()) + " " + kind.Count(), () => { _bClass = _bClass == key ? "" : key; Redraw(); }, true, 104f, _bClass == key);
            }
        }

        if (_bClass.Length > 0 && !weapons.Any(w => w.Item.WeapClass == _bClass))
        {
            _bClass = "";
        }

        var list = MessagesPanel.Scroll(left);
        foreach (var weapon in weapons.Where(w => _bClass.Length == 0 || w.Item.WeapClass == _bClass).OrderBy(w => w.Where == "worn" ? 0 : w.Where == "inventory" ? 1 : 2).ThenBy(w => w.Item.ShortName.Localized()))
        {
            var chosen = weapon;
            var row = BRow(list, 56f);
            SmallIcon(row, weapon.Item, 100f, 50f);
            var selected = weapon.Item.Id == _bWeaponId;
            var label = weapon.Item.ShortName.Localized() + "   " + (weapon.Phantom ? "[not owned]" : weapon.Where == "worn" ? "[hands / worn" + (weapon.Locked && Plugin.IsInRaid() ? ", locked" : "") + "]" : weapon.Where == "inventory" ? "[carried]" : "[stash]");
            MessagesPanel.Button(row, label, () => { SelectWeapon(chosen); Redraw(); }, true, 200f, selected);
        }
    }

    private static void BuilderWeaponView(RectTransform middle, BWeapon current)
    {
        var head = BRow(middle, 44f);
        var title = MessagesPanel.Text(head, _bReal.Name.Localized().ToUpperInvariant(), 22f, MessagesPanel.Gold, true);
        title.enableWordWrapping = false;
        MessagesPanel.Flexible(title.gameObject, 1f, 0f);
        MessagesPanel.Button(head, _bFlip ? "FLIP: LEFT" : "FLIP: RIGHT", () => { _bFlip = !_bFlip; Redraw(); }, true, 150f, _bFlip);
        MessagesPanel.Button(head, "3D", () => { Builder3D.On = !Builder3D.On; Redraw(); }, true, 70f, Builder3D.On);
        MessagesPanel.Button(head, "?", () => ModHelp.Show("WEAPON BUILDER"), true, 56f, false);

        // the picture of the weapon (turned over on request, for lights and lasers on the other side)
        var picture = MessagesPanel.Node(middle, "picture");
        var pictureSize = picture.gameObject.AddComponent<LayoutElement>();
        pictureSize.minHeight = pictureSize.preferredHeight = 230f;
        picture.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 10);
        var three = Builder3D.On ? Builder3D.Show(picture, _bVirtual ?? _bReal, _bWeaponId + "|" + string.Join("|", _bPlan.OrderBy(k => k.Key).Select(k => k.Key + "=" + k.Value))) : null;
        if (Builder3D.On && three == null)
        {
            Builder3D.On = false; // the preview of the game was not available: the flat picture
        }

        var image = MessagesPanel.Node(picture, "image");
        image.gameObject.SetActive(three == null);
        MessagesPanel.Stretch(image);
        image.offsetMin = new Vector2(10f, 10f);
        image.offsetMax = new Vector2(-10f, -10f);
        image.localScale = new Vector3(_bFlip ? -1f : 1f, 1f, 1f);
        var shown = image.gameObject.AddComponent<Image>();
        shown.preserveAspect = true;
        shown.raycastTarget = false;
        shown.enabled = false;
        var view = image.gameObject.AddComponent<MessagesIcon>();
        var changed = _bPlan.Count != PlanFrom(_bReal).Count || _bPlan.Any(p => !PlanFrom(_bReal).TryGetValue(p.Key, out var real) || real != p.Value);
        try
        {
            view.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(changed && _bVirtual != null ? _bVirtual : _bReal);
        }
        catch (Exception)
        {
            view.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(_bReal);
        }

        view.Target = shown;
        _bPicture = picture;
        _bShown = shown;
        var dot = MessagesPanel.Node(picture, "slot point");
        dot.anchorMin = dot.anchorMax = Vector2.zero;
        dot.pivot = new Vector2(0.5f, 0.5f);
        dot.sizeDelta = new Vector2(16f, 16f);
        dot.localRotation = Quaternion.Euler(0f, 0f, 45f);
        var dotImage = dot.gameObject.AddComponent<Image>();
        dotImage.color = MessagesPanel.Gold;
        dotImage.raycastTarget = false;
        dot.gameObject.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.9f);
        dot.gameObject.SetActive(false);
        _bDot = dot;

        var restricted = BuilderRestricted(current);
        if (restricted)
        {
            MessagesPanel.Text(middle, "Worn weapon in a raid: only the parts the game allows can be changed.", 16f, Dim, false);
        }

        if (!ModdingHere())
        {
            MessagesPanel.Text(middle, ModdingHint, 15f, (Color)new Color32(216, 168, 80, 255), false).enableWordWrapping = true;
        }

        // the slots that can be changed now, as small tiles under the picture: the mouse over one marks its place on the picture, a click opens the parts that fit it below, a right click clears it
        MessagesPanel.Text(middle, "SLOTS   <size=13><color=#8a8a7e>click = parts that fit   |   right click = take the part off   |   mouse over = point on the picture</color></size>", 16f, MessagesPanel.Gold, true).richText = true;
        var chipScroll = MessagesPanel.Scroll(middle);
        var chipLayout = chipScroll.GetComponentInParent<LayoutElement>() ?? chipScroll.parent.GetComponentInParent<LayoutElement>();
        var chipHolder = chipScroll.parent.parent as RectTransform;
        var chipSize = chipHolder != null ? chipHolder.GetComponent<LayoutElement>() : null;
        if (chipSize != null)
        {
            chipSize.flexibleHeight = 0f;
            chipSize.minHeight = chipSize.preferredHeight = 124f;
        }

        var chips = BGrid(chipScroll, "slot tiles", new Vector2(176f, 54f));
        var nodes = new List<BNode>();
        CollectNodes(_bVirtual ?? _bReal, "", 0, nodes);
        var real = PlanFrom(_bReal);
        foreach (var node in nodes)
        {
            var captured = node;
            var chip = MessagesPanel.Node(chips, "slot");
            var selected = node.Key == _bSlotKey;
            chip.gameObject.AddComponent<Image>().color = selected ? new Color32(70, 66, 40, 255) : new Color32(38, 37, 32, 255);
            var layout = MessagesPanel.Horizontal(chip, 4f);
            layout.padding = new RectOffset(4 + 6 * node.Depth, 4, 2, 2);
            layout.childAlignment = TextAnchor.MiddleLeft;
            SmallIcon(chip, node.Part, 58f, 44f);
            var plannedTpl = node.Part?.TemplateId.ToString() ?? "";
            real.TryGetValue(node.Key, out var realTpl);
            var differs = (realTpl ?? "") != plannedTpl;
            var partName = node.Part != null ? node.Part.ShortName.Localized() : "empty";
            var owned = node.Part == null || realTpl == plannedTpl || OwnedFree().ContainsKey(plannedTpl);
            var color = differs ? (owned ? MessagesPanel.Gold : (Color)new Color32(229, 115, 115, 255)) : MessagesPanel.Ink;
            var text = MessagesPanel.Text(chip, "<size=12><color=#8a8a7e>" + node.Slot.Name.Localized() + "</color></size>\n" + partName, 14f, color, false);
            text.richText = true;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            MessagesPanel.Flexible(text.gameObject, 1f, 0f);
            if (node.Part != null && IsWished(node.Part))
            {
                AddFrame(chip, new Color32(80, 150, 255, 255), 2f, "wishlist frame", false);
            }

            chip.gameObject.AddComponent<VStashOfferClick>().Run = () => { _bSlotKey = captured.Key; _bShowBuilds = false; _bSelTpl = captured.Part?.TemplateId.ToString() ?? ""; Redraw(); };
            chip.gameObject.AddComponent<RightClick>().Action = () => { if (captured.Part != null) { PlanClear(captured); Redraw(); } };
            var hover = chip.gameObject.AddComponent<BuilderHover>();
            hover.OnEnter = () => DotAt(captured.Key);
            hover.OnExit = DotOff;
            var tip = chip.gameObject.AddComponent<VStashOfferHover>();
            tip.Item = node.Part;
            tip.Extra = node.Part != null ? "Right click: take it off the plan" : "";
        }

        var stats = MessagesPanel.Text(middle, BuilderStats(), 18f, MessagesPanel.Ink, false);
        stats.richText = true;
        stats.enableWordWrapping = false;
        if (_bLimits.Count > 0)
        {
            MessagesPanel.Text(middle, string.Join("\n", _bLimits), 15f, Dim, false).enableWordWrapping = true;
        }

        BuilderCandidateGrid(middle, current, nodes);
        BuilderButtons(middle, current);
    }

    /// <summary>The parts that fit the chosen slot as a grid of tiles (stash, inventory and what you do not have): a click puts one into the plan.</summary>
    private static void BuilderCandidateGrid(RectTransform middle, BWeapon current, List<BNode> nodes)
    {
        var node = nodes.FirstOrDefault(n => n.Key == _bSlotKey);
        if (node == null)
        {
            MessagesPanel.Text(middle, "Click a slot to see the parts that fit it, the ones you have and the ones you do not.", 16f, Dim, false).enableWordWrapping = true;
            var filler = MessagesPanel.Node(middle, "filler");
            MessagesPanel.Flexible(filler.gameObject, 1f, 1f);
            return;
        }

        var head = BRow(middle, 38f);
        MessagesPanel.Text(head, node.Slot.Name.Localized().ToUpperInvariant(), 18f, MessagesPanel.Gold, true);
        void Source(string label, bool on, Action toggle) => MessagesPanel.Button(head, (on ? "[x] " : "[ ] ") + label, () => { toggle(); Redraw(); }, true, label.Length > 8 ? 130f : 100f, on);
        Source("STASH", _candStash, () => _candStash = !_candStash);
        Source("INVENTORY", _candInv, () => _candInv = !_candInv);
        Source("NOT OWNED", _candMissing, () => _candMissing = !_candMissing);
        var sorts = BRow(middle, 36f);
        foreach (var sort in new[] { "NAME", "ERGO", "RECOIL", "WEIGHT" })
        {
            var chosen = sort;
            MessagesPanel.Button(sorts, chosen, () => { _bSort = chosen; Redraw(); }, true, 86f, _bSort == chosen);
        }

        BuilderSearch(sorts, _bFilter, text => { _bFilter = text ?? ""; Redraw(); });
        var scroll = MessagesPanel.Scroll(middle);
        var grid = BGrid(scroll, "parts", new Vector2(118f, 104f));
        var candidates = BuilderCandidates(node);
        var restricted = BuilderRestricted(current);
        foreach (var cand in candidates.Take(150))
        {
            var chosen = cand;
            var tile = MessagesPanel.Node(grid, "part");
            tile.gameObject.AddComponent<Image>().color = cand.Current ? new Color32(70, 66, 40, 255) : cand.Conflict ? new Color32(60, 34, 34, 255) : cand.Owned > 0 ? new Color32(38, 37, 32, 255) : new Color32(46, 34, 34, 255);
            MessagesPanel.Vertical(tile, 2f, new RectOffset(4, 4, 4, 2));
            var item = MakeItem(cand.Tpl);
            var pictureRow = BRow(tile, 52f);
            SmallIcon(pictureRow, item, 108f, 50f);
            if (item != null && IsWished(item))
            {
                AddFrame(tile, new Color32(80, 150, 255, 255), 2f, "wishlist frame", false);
            }

            if (cand.Tpl == _bSelTpl)
            {
                AddFrame(tile, MessagesPanel.Gold, 2f, "selected frame", false);
            }

            var label = MessagesPanel.Text(tile, cand.Name, 13f, cand.Conflict ? (Color)new Color32(229, 115, 115, 255) : cand.Current ? MessagesPanel.Gold : MessagesPanel.Ink, false);
            label.enableWordWrapping = false;
            label.overflowMode = TextOverflowModes.Ellipsis;
            var numbers = MessagesPanel.Text(tile, (cand.Owned > 0 ? "x" + cand.Owned : "<color=#e06060>not owned</color>") + "  E" + (cand.Ergo > 0 ? "+" : "") + cand.Ergo.ToString("0.#") + " R" + (cand.Recoil > 0 ? "+" : "") + cand.Recoil.ToString("0.#"), 11f, Dim, false);
            numbers.richText = true;
            numbers.enableWordWrapping = false;
            numbers.overflowMode = TextOverflowModes.Ellipsis;
            if (!cand.Conflict && !cand.Current)
            {
                tile.gameObject.AddComponent<VStashOfferClick>().Run = () => { PlanSet(node, chosen.Tpl); _bSelTpl = chosen.Tpl; Redraw(); };
            }
            else
            {
                tile.gameObject.AddComponent<VStashOfferClick>().Run = () => { _bSelTpl = chosen.Tpl; Redraw(); }; // a part of the plan or one that does not fit can be selected too (for the wishlist)
            }

            var hover = tile.gameObject.AddComponent<VStashOfferHover>();
            hover.Item = item;
            hover.Extra = (cand.Conflict ? cand.Why + "\n" : "") + (restricted && item is Mod mod && !mod.RaidModdable ? "Cannot be changed on a worn weapon in a raid\n" : "") + (IsWishedTpl(cand.Tpl) ? "On your wishlist" : "");
        }

        if (candidates.Count > 150)
        {
            MessagesPanel.Text(scroll, "... and " + (candidates.Count - 150) + " more, narrow the search", 14f, Dim, false);
        }
    }

    private static void BuilderButtons(RectTransform middle, BWeapon current)
    {
        var row = BRow(middle, 46f);
        MessagesPanel.Button(row, "BUILD IT", () => _ = ApplyPlan(current), true, 130f, false);
        MessagesPanel.Button(row, "RESET", () => { _bPlan = PlanFrom(_bReal); RebuildVirtual(); BSkipped.Clear(); Redraw(); }, true, 100f, false);
        MessagesPanel.Button(row, "WISH MISSING", () => _ = WishMissing(), true, 170f, false);
        MessagesPanel.Button(row, "SAVE BUILD", () => _ = SaveBuild(), true, 150f, false);
        MessagesPanel.Button(row, "BUILDS", () => _ = ShowBuilds(), true, 110f, _bShowBuilds);
        MessagesPanel.Button(row, "QUESTS", () => _ = ShowQuests(), true, 110f, _bShowQuests); // the gunsmith: weapon quests in progress, the plan is made for them
        if (!string.IsNullOrEmpty(_bSelTpl))
        {
            var wished = IsWishedTpl(_bSelTpl);
            var selected = _bSelTpl;
            MessagesPanel.Button(row, (wished ? "UNWISH SELECTED: " : "WISH SELECTED: ") + TplName(selected), () => _ = WishSelected(selected, !wished), true, 330f, wished);
        }
    }

    /// <summary>The selected part goes on the wishlist or comes off it.</summary>
    private static async Task WishSelected(string tpl, bool on)
    {
        var item = MakeItem(tpl);
        if (item != null && await SetWish(item, on, on ? EWishlistGroup.Equipment : EWishlistGroup.Other))
        {
            NotificationGate.Message(TplName(tpl) + (on ? " is on the wishlist." : " is off the wishlist."));
        }

        Redraw();
    }

    private static void BuilderRight(RectTransform right, BWeapon current)
    {
        if (_bShowBuilds)
        {
            BuilderBuildsPanel(right);
            return;
        }

        if (_bShowQuests)
        {
            BuilderQuestPanel(right);
            return;
        }

        var nodes = new List<BNode>();
        CollectNodes(_bVirtual ?? _bReal, "", 0, nodes);
        var node = nodes.FirstOrDefault(n => n.Key == _bSlotKey);
        if (node == null)
        {
            MessagesPanel.Text(right, "PARTS", 20f, MessagesPanel.Gold, true);
            MessagesPanel.Text(right, "Click a slot of the weapon to see the parts that fit it, the ones you have and the ones you do not.", 17f, Dim, false).enableWordWrapping = true;
            return;
        }

        MessagesPanel.Text(right, node.Slot.Name.Localized().ToUpperInvariant(), 20f, MessagesPanel.Gold, true);
        var sources = BRow(right, 40f);
        void Source(string label, bool on, Action toggle)
        {
            MessagesPanel.Button(sources, (on ? "[x] " : "[ ] ") + label, () => { toggle(); Redraw(); }, true, label.Length > 8 ? 160f : 110f, on);
        }

        Source("STASH", _candStash, () => _candStash = !_candStash);
        Source("INVENTORY", _candInv, () => _candInv = !_candInv);
        Source("NOT OWNED", _candMissing, () => _candMissing = !_candMissing);
        var sorts = BRow(right, 40f);
        foreach (var sort in new[] { "NAME", "ERGO", "RECOIL", "WEIGHT" })
        {
            var chosen = sort;
            MessagesPanel.Button(sorts, chosen, () => { _bSort = chosen; Redraw(); }, true, 96f, _bSort == chosen);
        }

        BuilderSearch(right, _bFilter, text => { _bFilter = text ?? ""; Redraw(); });
        var list = MessagesPanel.Scroll(right);
        var candidates = BuilderCandidates(node);
        var restricted = BuilderRestricted(current);
        foreach (var cand in candidates.Take(100))
        {
            var chosen = cand;
            var row = BRow(list, 58f);
            var item = MakeItem(cand.Tpl);
            SmallIcon(row, item, 56f, 48f);
            if (item != null && IsWished(item))
            {
                AddFrame(row.GetChild(0) as RectTransform ?? row, new Color32(80, 150, 255, 255), 2f, "wishlist frame", false);
            }

            var line = cand.Name + (cand.Current ? "   (in the plan)" : "") + "\n<size=14>"
                       + (cand.Owned > 0 ? "x" + cand.Owned + " owned" : "<color=#e06060>not owned</color>")
                       + "   E " + (cand.Ergo > 0 ? "+" : "") + cand.Ergo.ToString("0.#") + "   R " + (cand.Recoil > 0 ? "+" : "") + cand.Recoil.ToString("0.#") + "%   " + cand.Weight.ToString("0.##") + " kg"
                       + (cand.Conflict ? "   <color=#e06060>" + cand.Why + "</color>" : "") + "</size>";
            var text = MessagesPanel.Text(row, line, 17f, cand.Conflict ? (Color)new Color32(229, 115, 115, 255) : cand.Current ? MessagesPanel.Gold : MessagesPanel.Ink, false);
            text.richText = true;
            text.enableWordWrapping = false;
            text.overflowMode = TextOverflowModes.Ellipsis;
            MessagesPanel.Flexible(text.gameObject, 1f, 0f);
            if (!cand.Conflict && !cand.Current)
            {
                MessagesPanel.Button(row, "PICK", () => { PlanSet(node, chosen.Tpl); Redraw(); }, true, 80f, false);
            }

            var hover = row.gameObject.AddComponent<VStashOfferHover>();
            hover.Item = item;
            hover.Extra = (restricted && item is Mod mod && !mod.RaidModdable ? "Cannot be changed on a worn weapon in a raid\n" : "") + (IsWishedTpl(cand.Tpl) ? "On your wishlist" : "");
        }

        if (candidates.Count > 100)
        {
            MessagesPanel.Text(list, "... and " + (candidates.Count - 100) + " more, narrow the search", 16f, Dim, false);
        }
    }

    /// <summary>A search box that applies when Enter is pressed (the list is drawn again then).</summary>
    private static void BuilderSearch(RectTransform parent, string start, Action<string> apply)
    {
        var holder = MessagesPanel.Node(parent, "search");
        var back = holder.gameObject.AddComponent<Image>();
        back.color = new Color32(231, 229, 212, 28);
        var element = holder.gameObject.AddComponent<LayoutElement>();
        element.minHeight = element.preferredHeight = 40f;
        var viewport = MessagesPanel.Node(holder, "viewport");
        MessagesPanel.Stretch(viewport);
        viewport.offsetMin = new Vector2(12f, 4f);
        viewport.offsetMax = new Vector2(-12f, -4f);
        viewport.gameObject.AddComponent<RectMask2D>();
        var text = MessagesPanel.Text(viewport, "", 18f, MessagesPanel.Ink, false);
        MessagesPanel.Stretch(text.rectTransform);
        text.enableWordWrapping = false;
        var hint = MessagesPanel.Text(viewport, "SEARCH (ENTER)...", 18f, new Color32(231, 229, 212, 110), false);
        MessagesPanel.Stretch(hint.rectTransform);
        hint.enableWordWrapping = false;
        hint.fontStyle = FontStyles.Italic;
        var input = holder.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = viewport;
        input.textComponent = text;
        input.placeholder = hint;
        input.targetGraphic = back;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.onFocusSelectAll = false;
        input.text = start;
        input.onEndEdit.AddListener(value => apply(value));
    }

    private static bool IsWishedTpl(string tpl)
    {
        try
        {
            return StashScreen.CurrentProfile?.WishlistManager?.IsInWishlist(tpl, false, out _) ?? false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ------------------------------------------------------------------ actions

    /// <summary>BUILD IT: what the plan has and you own goes onto the real weapon (one change after the other, the old part to a free place), what is missing is said.</summary>
    /// <summary>While the builder applies several parts the window has to stay: no hands animation then.</summary>
    private static bool _bApplying;

    private static async Task ApplyPlan(BWeapon current)
    {
        _bApplying = true;
        try
        {
            await ApplyParts(current);
        }
        finally
        {
            _bApplying = false;
        }
    }

    private static async Task ApplyParts(BWeapon current)
    {
        if (_busy || _bReal == null)
        {
            return;
        }

        if (current != null && current.Phantom)
        {
            NotificationGate.Warn("You do not own this weapon: WISH MISSING puts it and its parts on the wishlist.");
            return;
        }

        if (!ModdingHere())
        {
            NotificationGate.Warn(ModdingHint);
            return;
        }

        var restricted = BuilderRestricted(current);
        var missing = new List<string>();
        var blocked = new List<string>();
        var done = 0;
        BSkipped.Clear();
        for (var round = 0; round < 60; round++)
        {
            var nodes = new List<BNode>();
            CollectNodes(_bReal, "", 0, nodes);
            BNode work = null;
            var want = "";
            foreach (var node in nodes)
            {
                _bPlan.TryGetValue(node.Key, out var planned);
                planned ??= "";
                var have = node.Part?.TemplateId.ToString() ?? "";
                if (planned != have && !BSkipped.Contains(node.Key))
                {
                    work = node;
                    want = planned;
                    break;
                }
            }

            if (work == null)
            {
                break;
            }

            var name = want.Length > 0 ? (want + " ShortName").Localized() : work.Part?.ShortName.Localized() ?? "";
            if (restricted)
            {
                var oldMod = work.Part as Mod;
                var newMod = want.Length > 0 ? MakeItem(want) as Mod : null;
                if ((oldMod != null && !oldMod.RaidModdable) || (want.Length > 0 && (newMod == null || !newMod.RaidModdable)))
                {
                    BSkipped.Add(work.Key);
                    blocked.Add(name);
                    continue;
                }
            }

            Item source = null;
            if (want.Length > 0)
            {
                var free = OwnedFree();
                source = free.TryGetValue(want, out var list) ? list.FirstOrDefault(i => !LiesIn(i, _bReal)) : null;
                if (source == null)
                {
                    BSkipped.Add(work.Key);
                    missing.Add(name);
                    continue;
                }
            }

            if (work.Part != null && !await TakeOff(_bReal, work.Part))
            {
                BSkipped.Add(work.Key);
                blocked.Add(name);
                continue;
            }

            if (source != null)
            {
                var to = work.Slot.CreateItemAddress();
                if (!await RunMove("attach " + source.ShortName.Localized() + " to " + _bReal.ShortName.Localized(), source, to, ControllerFor(source, to)))
                {
                    BSkipped.Add(work.Key);
                    blocked.Add(name);
                    continue;
                }
            }

            done++;
        }

        RebuildVirtual();
        Plugin.Log("TEST weapon builder: " + _bReal.ShortName.Localized() + ": " + done + " change(s) made, " + missing.Count + " part(s) missing, " + blocked.Count + " not allowed or failed - ok.");
        NotificationGate.Message(done + " change(s) made" + (missing.Count > 0 ? ". Missing: " + string.Join(", ", missing.Distinct()) : "") + (blocked.Count > 0 ? ". Not possible: " + string.Join(", ", blocked.Distinct()) : "") + ".");
        Redraw();
    }

    private static async Task WishMissing()
    {
        if (_bReal == null)
        {
            return;
        }

        var free = OwnedFree();
        var real = PlanFrom(_bReal).Values.ToHashSet();
        var added = 0;
        // a weapon you do not own goes on the wishlist as well
        if (Phantoms.ContainsKey(_bReal.TemplateId.ToString()) && ReferenceEquals(Phantoms[_bReal.TemplateId.ToString()], _bReal) && !IsWishedTpl(_bReal.TemplateId.ToString()) && await SetWish(_bReal, true, EWishlistGroup.Equipment))
        {
            added++;
        }

        foreach (var tpl in _bPlan.Values.Distinct().Where(t => !string.IsNullOrEmpty(t) && !free.ContainsKey(t) && !real.Contains(t)))
        {
            if (IsWishedTpl(tpl))
            {
                continue;
            }

            var item = MakeItem(tpl);
            if (item != null && await SetWish(item, true, EWishlistGroup.Equipment))
            {
                added++;
            }
        }

        NotificationGate.Message(added > 0 ? added + " missing part(s) put on the wishlist." : "Nothing missing that is not on the wishlist already.");
        Plugin.Log("TEST weapon builder: " + added + " missing part(s) put on the wishlist - ok.");
        Redraw();
    }

    private static async Task SaveBuild()
    {
        if (_bReal == null)
        {
            return;
        }

        try
        {
            var name = _bReal.ShortName.Localized() + " " + (_bBuilds.Count + 1);
            var parts = new JArray(_bPlan.Where(p => !string.IsNullOrEmpty(p.Value)).Select(p => new JObject { ["Key"] = p.Key, ["Tpl"] = p.Value }));
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/gunbuild/save", new JObject { ["Name"] = name, ["WeaponTpl"] = _bReal.TemplateId.ToString(), ["Parts"] = parts }.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("The build could not be saved: " + (string)reply["Error"]);
                return;
            }

            _bBuilds = (reply["Builds"] as JArray ?? new JArray()).ToList();
            NotificationGate.Message("Build saved: " + name);
            Plugin.Log("TEST weapon builder: build saved on the server (" + parts.Count + " parts) - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: saving: " + e.Message);
            NotificationGate.Warn("The build could not be saved, see the log.");
        }
    }

    private static async Task ShowBuilds()
    {
        if (_bReal == null)
        {
            return;
        }

        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/gunbuild/list", new JObject { ["WeaponTpl"] = _bReal.TemplateId.ToString() }.ToString(Newtonsoft.Json.Formatting.None)));
            _bBuilds = (reply["Builds"] as JArray ?? new JArray()).ToList();
            _bShowBuilds = !_bShowBuilds;
            Redraw();
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: the builds: " + e.Message);
        }
    }

    private static void BuilderBuildsPanel(RectTransform right)
    {
        MessagesPanel.Text(right, "SAVED BUILDS", 20f, MessagesPanel.Gold, true);
        var list = MessagesPanel.Scroll(right);
        if (_bBuilds.Count == 0)
        {
            MessagesPanel.Text(list, "No saved build for this weapon yet. SAVE BUILD keeps the plan.", 17f, Dim, false).enableWordWrapping = true;
            return;
        }

        foreach (var build in _bBuilds.OrderByDescending(b => (long?)b["Created"] ?? 0))
        {
            var captured = build;
            var row = BRow(list, 52f);
            var text = MessagesPanel.Text(row, (string)build["Name"] + "   " + ((build["Parts"] as JArray)?.Count ?? 0) + " parts", 18f, MessagesPanel.Ink, false);
            text.enableWordWrapping = false;
            MessagesPanel.Flexible(text.gameObject, 1f, 0f);
            MessagesPanel.Button(row, "LOAD", () =>
            {
                _bPlan = new Dictionary<string, string>();
                foreach (var part in captured["Parts"] as JArray ?? new JArray())
                {
                    _bPlan[(string)part["Key"]] = (string)part["Tpl"];
                }

                RebuildVirtual();
                _bShowBuilds = false;
                Redraw();
            }, true, 90f, false);
            MessagesPanel.Button(row, "DELETE", () => _ = DeleteBuild((string)captured["Id"]), true, 110f, false);
        }
    }

    // ------------------------------------------------------------------ the gunsmith: weapon quests

    private static async Task ShowQuests()
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/list", "{}"));
            _bQuestList = (reply["Quests"] as JArray ?? new JArray()).ToList();
            _bShowQuests = !_bShowQuests;
            if (_bShowQuests)
            {
                _bShowBuilds = false;
            }

            Redraw();
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: the quests: " + e.Message);
        }
    }

    private static string TplName(string tpl)
    {
        var name = (tpl + " ShortName").Localized();
        return string.IsNullOrEmpty(name) || name == tpl + " ShortName" ? tpl : name;
    }

    /// <summary>The weapon for a quest (author 2026-12-04, the Gunsmith Helper's propose now sits in the builder): of the weapons the quest can mean, one you own is picked (else one from the catalog, not owned), then the plan is made for it.</summary>
    private static async Task ProposeWeapon(JToken quest)
    {
        try
        {
            var questId = (string)quest["Id"];
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/candidates", new JObject { ["Quest"] = questId }.ToString(Newtonsoft.Json.Formatting.None)));
            var candidates = (reply["Candidates"] as JArray)?.Select(c => (string)c).ToList() ?? new List<string>();
            if (candidates.Count == 0)
            {
                NotificationGate.Warn((string)reply["Error"] ?? "No weapon of that kind is known.");
                return;
            }

            var owned = BuilderWeapons().FirstOrDefault(w => !w.Phantom && candidates.Contains(w.Item.TemplateId.ToString()));
            if (owned == null)
            {
                var tpl = candidates.OrderBy(TplName).First();
                if (!Phantoms.TryGetValue(tpl, out var phantom) || phantom == null)
                {
                    phantom = MakeItem(tpl) as Weapon;
                    Phantoms[tpl] = phantom;
                }

                if (phantom == null)
                {
                    NotificationGate.Warn("The weapon could not be made.");
                    return;
                }

                owned = new BWeapon { Item = phantom, Where = "not owned", Locked = false, Phantom = true };
            }

            SelectWeapon(owned);
            await PlanQuest(quest);
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: propose a weapon: " + e.Message);
        }
    }

    private static void BuilderQuestPanel(RectTransform right)
    {
        MessagesPanel.Text(right, "WEAPON QUESTS", 20f, MessagesPanel.Gold, true);
        var list = MessagesPanel.Scroll(right);
        if (_bQuestList.Count == 0)
        {
            MessagesPanel.Text(list, "No quest in progress asks for a weapon build.", 17f, Dim, false).enableWordWrapping = true;
            return;
        }

        foreach (var quest in _bQuestList)
        {
            var captured = quest;
            var box = MessagesPanel.Node(list, "quest");
            box.gameObject.AddComponent<Image>().color = new Color32(38, 37, 32, 255);
            MessagesPanel.Vertical(box, 4f, new RectOffset(12, 12, 8, 8));
            MessagesPanel.Text(box, (string)quest["Name"], 18f, MessagesPanel.Gold, true).enableWordWrapping = false;
            var weapons = (quest["Weapons"] as JArray)?.Select(w => TplName((string)w)).Take(6).ToList() ?? new List<string>();
            if (weapons.Count > 0)
            {
                MessagesPanel.Text(box, "Weapon: " + string.Join(", ", weapons), 15f, Dim, false).enableWordWrapping = true;
            }

            foreach (var limit in (quest["Limits"] as JArray)?.Select(l => (string)l) ?? Enumerable.Empty<string>())
            {
                MessagesPanel.Text(box, limit, 15f, MessagesPanel.Ink, false).enableWordWrapping = true;
            }

            MessagesPanel.Button(box, "PLAN IT FOR THE WEAPON ON THE LEFT", () => _ = PlanQuest(captured), true, 330f, false);
            MessagesPanel.Button(box, "PROPOSE A WEAPON AND PLAN IT", () => _ = ProposeWeapon(captured), true, 330f, false);
        }
    }

    /// <summary>The server proposes the parts for the quest (the solver of the Gunsmith Helper); they become the plan of the weapon that is picked.</summary>
    private static async Task PlanQuest(JToken quest)
    {
        if (_bReal == null)
        {
            return;
        }

        try
        {
            var tpl = _bReal.TemplateId.ToString();
            var questId = (string)quest["Id"];
            var asked = (quest["Weapons"] as JArray)?.Select(w => (string)w).ToList() ?? new List<string>();
            if (asked.Count > 0 && !asked.Contains(tpl))
            {
                var candidates = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/candidates", new JObject { ["Quest"] = questId }.ToString(Newtonsoft.Json.Formatting.None)));
                if (!((candidates["Candidates"] as JArray)?.Any(c => (string)c == tpl) ?? false))
                {
                    NotificationGate.Warn("This quest asks for: " + string.Join(", ", asked.Select(TplName).Take(5)) + ". Pick such a weapon on the left.");
                    return;
                }
            }

            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/propose", new JObject { ["Quest"] = questId, ["Weapon"] = tpl }.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "The server found no parts for the quest.");
                return;
            }

            var owned = OwnedFree();
            var plan = new Dictionary<string, string>();
            foreach (var group in reply["Groups"] as JArray ?? new JArray())
            {
                var options = (group["Options"] as JArray)?.Select(o => (string)o).ToList() ?? new List<string>();
                var pick = options.FirstOrDefault(o => owned.ContainsKey(o)) ?? options.FirstOrDefault();
                if (!string.IsNullOrEmpty(pick))
                {
                    plan[(string)group["Slot"]] = pick;
                }
            }

            _bPlan = plan;
            _bLimits = ((quest["Limits"] as JArray)?.Select(l => (string)l) ?? Enumerable.Empty<string>()).Concat((reply["Stats"] as JArray)?.Select(s => (string)s) ?? Enumerable.Empty<string>()).ToList();
            RebuildVirtual();
            _bLimits.AddRange(GameValues());

            _bLimits.AddRange(await StoreAndLocate(questId, tpl));

            _bShowQuests = false;
            NotificationGate.Message(((bool?)reply["Valid"] ?? false) ? "Plan made for the quest: the limits hold (estimated)." : "Plan made for the quest, but not all limits are reached (estimated). Change parts and watch the values.");
            Plugin.Log("TEST weapon builder: the plan of the quest " + (string)quest["Name"] + " was made with " + plan.Count + " part(s) - ok.");
            Redraw();
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: planning the quest: " + e.Message);
            NotificationGate.Warn("The plan for the quest failed, see the log.");
        }
    }

    private static async Task DeleteBuild(string id)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/gunbuild/delete", new JObject { ["Id"] = id, ["WeaponTpl"] = _bReal?.TemplateId.ToString() ?? "" }.ToString(Newtonsoft.Json.Formatting.None)));
            _bBuilds = (reply["Builds"] as JArray ?? new JArray()).ToList();
            Redraw();
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builder: deleting a build: " + e.Message);
        }
    }
}
