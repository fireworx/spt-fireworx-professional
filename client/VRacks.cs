using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using Newtonsoft.Json.Linq;
using EFT;
using EFT.InventoryLogic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Professional;

/// <summary>The planned item of an empty slot of the gear rack (not owned there): the builder takes it up to change the plan.</summary>
internal sealed class GearRackRef
{
    public string Slot;
    public Item Item;
}

/// <summary>
/// The weapon racks and the gear rack in the hideout tab (author 2026-12-12), drawn with the blocks of the window from the virtual containers of <see cref="StandStore"/>:
/// a move goes through the controllers and only the changed grids, slots and lists are drawn again, nothing is read again.
/// WEAPON RACK: on the left all weapons of the stash and on you (a list, the one in the hands framed), on the right each built rack as its grid; drag and drop between them,
/// a click on the left puts it onto the first rack with room, Ctrl + click on a rack weapon puts it into the stash.
/// GEAR RACK: the mannequins as loadouts side by side like the inventory; a slot remembers what belongs there (kept when it is emptied, the planned item faint on red);
/// left click chooses a slot and lists below what fits, Shift + click opens the builder, right click puts it into the stash (on an empty planned slot: forgets the plan);
/// EQUIP (what you wear there into the stash, the loadout onto you), COMPLETE (the planned items and parts from the stash), WISH MISSING.
/// </summary>
public static partial class VStash
{
    private const int RackListCells = 8;
    private static RectTransform _standHost;
    private static int _standView; // 1 weapon racks, 2 gear rack
    private static int _standGeneration;
    private static VStashBlock _gSelectedBlock, _gList;
    private static TextMeshProUGUI _gListHead;

    /// <summary>The planned items of empty slots by slot ("Stand1/Headwear"); the same object while the plan names the same template (the inspect window stays on it).</summary>
    internal static readonly Dictionary<string, GearRackRef> RackItems = new Dictionary<string, GearRackRef>();
    private static readonly Dictionary<string, Item> Ghosts = new Dictionary<string, Item>();

    private static readonly (string Slot, int X, int Row, int W, int H)[] GearLayout =
    {
        ("Earpiece", 0, 0, 1, 1), ("Headwear", 1, 0, 2, 2), ("FaceCover", 3, 0, 2, 2), ("Eyewear", 5, 0, 1, 1),
        ("ArmorVest", 0, 1, 2, 2), ("TacticalVest", 2, 1, 2, 2), ("Backpack", 4, 1, 2, 2),
        ("FirstPrimaryWeapon", 0, 2, 6, 2),
        ("SecondPrimaryWeapon", 0, 3, 6, 2),
        ("Holster", 0, 4, 2, 2), ("Scabbard", 2, 4, 2, 2), ("ArmBand", 4, 4, 1, 1),
    };

    /// <summary>The hideout tab shows a stand: a change of items is drawn place by place there too.</summary>
    private static bool BlocksOnly() => _tab == ZoneTabIndex && _standView != 0 && _standHost != null && _standHost.gameObject != null && _standHost.gameObject.activeInHierarchy;

    internal static void WeaponRacksOpen() => StandOpen(1);

    internal static void GearRackOpen() => StandOpen(2);

    private static void StandOpen(int view)
    {
        _standHost = MessagesPanel.Host;
        MessagesPanel.Host = null;
        if (_standHost == null)
        {
            StandsWindow.Open();
            return;
        }

        _standView = view;
        _ = StandDraw();
    }

    private static async Task StandDraw()
    {
        var generation = ++_standGeneration;
        var host = _standHost;
        var view = _standView;
        try
        {
            var loaded = await StandStore.Load();
            if (generation != _standGeneration || host == null || host.gameObject == null)
            {
                return;
            }

            for (var i = host.childCount - 1; i >= 0; i--)
            {
                var child = host.GetChild(i).gameObject;
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }

            Blocks.RemoveAll(b => b == null);
            if (!loaded)
            {
                MessagesPanel.Text(host, "The stands could not be read, see the log.", 22f, MessagesPanel.Gold, false);
                return;
            }

            var keep = _part;
            _part = "stands";
            try
            {
                if (view == 1)
                {
                    DrawWeaponRacks(host);
                }
                else
                {
                    DrawGearRack(host);
                }
            }
            finally
            {
                _part = keep;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Stands: drawing failed: " + e);
        }
    }

    // ------------------------------------------------------------------ lists of items as a packed grid

    /// <summary>A place that shows a list of items packed into a grid of this many cells across; filled by <see cref="FillList"/> and drawn again alone when the list changes.</summary>
    private static VStashBlock ListBlock(RectTransform parent, int across, Func<List<Item>> source)
    {
        var field = MessagesPanel.Node(parent, "list");
        var size = field.gameObject.AddComponent<LayoutElement>();
        size.minWidth = size.preferredWidth = across * CellSize;
        size.minHeight = size.preferredHeight = CellSize;
        field.gameObject.AddComponent<Image>().color = new Color32(0, 0, 0, 90);
        var block = field.gameObject.AddComponent<VStashBlock>();
        block.List = source;
        block.Width = across;
        block.Height = 1;
        block.Part = _part;
        Blocks.Add(block);
        return block;
    }

    /// <summary>The list of a place drawn anew: its tiles go, the items of the list are packed again (only this place).</summary>
    private static void FillList(VStashBlock block)
    {
        if (block == null || block.List == null)
        {
            return;
        }

        foreach (var box in block.GetComponentsInChildren<VStashBox>(true).Where(b => b != null && b.Home == block).ToList())
        {
            if (Items.TryGetValue(box.Id, out var shown) && !(StashHolds(shown) || StandStore.Holds(shown)))
            {
                Items.Remove(box.Id);
            }

            AllBoxes.Remove(box);
            box.gameObject.SetActive(false);
            UnityEngine.Object.Destroy(box.gameObject);
        }

        for (var i = block.transform.childCount - 1; i >= 0; i--)
        {
            var child = block.transform.GetChild(i).gameObject;
            if (child.GetComponent<VStashBox>() == null)
            {
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }

        var across = Math.Max(1, block.Width);
        var taken = new List<bool[]>();
        bool Free(int x, int y, int w, int h)
        {
            for (var yy = y; yy < y + h; yy++)
            {
                while (taken.Count <= yy)
                {
                    taken.Add(new bool[across]);
                }

                for (var xx = x; xx < x + w; xx++)
                {
                    if (taken[yy][xx])
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        var items = new List<Item>();
        try
        {
            items = block.List();
        }
        catch (Exception e)
        {
            Plugin.LogError("Stands: a list could not be read: " + e.Message);
        }

        foreach (var item in items)
        {
            var cells = item.CalculateCellSize();
            var w = Math.Min(across, Math.Max(1, cells.X));
            var h = Math.Max(1, cells.Y);
            var done = false;
            for (var y = 0; !done && y < 400; y++)
            {
                for (var x = 0; x + w <= across; x++)
                {
                    if (!Free(x, y, w, h))
                    {
                        continue;
                    }

                    for (var yy = y; yy < y + h; yy++)
                    {
                        for (var xx = x; xx < x + w; xx++)
                        {
                            taken[yy][xx] = true;
                        }
                    }

                    DrawAt(block, item, x, y, false, !block.Fixed, cells.X > across ? w : 0, cells.X > across ? h : 0);
                    done = true;
                    break;
                }
            }
        }

        var rows = Math.Max(1, taken.Count);
        block.Height = rows;
        var rect = (RectTransform)block.transform;
        var layout = block.GetComponent<LayoutElement>();
        if (layout != null)
        {
            layout.minHeight = layout.preferredHeight = rows * CellSize;
        }

        rect.sizeDelta = new Vector2(across * CellSize, rows * CellSize);
        block.Decorate?.Invoke(block);
        block.Sig = ContentSig(block);
    }

    /// <summary>The tile of an item in a place, null when it is not drawn there.</summary>
    private static RectTransform TileOf(VStashBlock block, Item item) =>
        item == null ? null : block.GetComponentsInChildren<VStashBox>(true).FirstOrDefault(b => b != null && b.Home == block && b.Id == item.Id && !b.Handle)?.transform as RectTransform;

    /// <summary>Into a free place of the stash (a rack, the gear rack, a list).</summary>
    private static async Task<bool> IntoStash(Item item)
    {
        if (_stash == null)
        {
            NotificationGate.Warn("The stash is not open: open the window with the inventory key in the hideout.");
            return false;
        }

        if (InHands(item) && !await ReleaseHands(item))
        {
            NotificationGate.Warn("It could not be taken out of your hands.");
            return false;
        }

        var to = _stash.Grid.FindLocationForItem(item);
        if (to == null)
        {
            NotificationGate.Warn("There is no room in the stash for " + item.ShortName.Localized() + ".");
            return false;
        }

        return await RunMove("into the stash: " + item.ShortName.Localized(), item, to, ControllerFor(item, to));
    }

    /// <summary>Ctrl + click while a stand is shown: from a stand into the stash, a weapon onto the first weapon rack with room, something that fits onto the chosen slot of the gear rack.</summary>
    private static async Task<bool> StandQuickMove(Item item)
    {
        if (!BlocksOnly())
        {
            return false;
        }

        if (item?.CurrentAddress == null)
        {
            return true; // a picture of the WISH list: not an item you have
        }

        if (StandStore.Holds(item))
        {
            await IntoStash(item);
            return true;
        }

        if (_standView == 1 && item is Weapon)
        {
            await OntoRack(item);
            return true;
        }

        if (_standView == 2 && _gSelectedBlock?.Slot != null && _gSelectedBlock.Slot.CheckCompatibility(item))
        {
            await IntoGearSlot(_gSelectedBlock, item);
            return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ the weapon racks

    private static string RackName(int area) => area == 25 ? "WEAPON RACK 2" : "WEAPON RACK";

    /// <summary>The weapons that lie free in the stash and on you (not parts of something), the one in the hands first.</summary>
    private static List<Item> RackWeapons()
    {
        var list = new List<Item>();
        var hands = GamePlayerOwner.MyPlayer?.HandsController?.Item;
        var grid = StandStore.All.Where(s => s.Area == 24 || s.Area == 25).Select(s => s.Root.Grids?.FirstOrDefault()).FirstOrDefault(g => g != null);
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        void Take(IEnumerable<Item> items, bool worn)
        {
            foreach (var weapon in items.OfType<Weapon>())
            {
                var free = weapon.CurrentAddress is GridItemAddress || (worn && Il2.Same(weapon.CurrentAddress?.Container?.ParentItem, equipment));
                if (free && !list.Any(x => Il2.Same(x, weapon)) && (grid == null || grid.CheckCompatibility(weapon)))
                {
                    list.Add(weapon);
                }
            }
        }

        if (equipment != null)
        {
            Take(equipment.GetAllItems(), true);
        }

        if (_stash != null)
        {
            Take(_stash.GetAllItems(), false);
        }

        return list.OrderByDescending(w => hands != null && Il2.Same(w, hands)).ThenByDescending(w => equipment != null && LiesIn(w, equipment))
            .ThenByDescending(w => w.CalculateCellSize().Y).ThenByDescending(w => w.CalculateCellSize().X).ThenBy(w => w.ShortName.Localized()).ToList();
    }

    private static void DrawWeaponRacks(RectTransform host)
    {
        var racks = StandStore.All.Where(s => (s.Area == 24 || s.Area == 25) && s.Root.Grids != null && s.Root.Grids.Length > 0).ToList();
        if (racks.Count == 0)
        {
            MessagesPanel.Text(host, "No weapon rack is built yet.", 22f, MessagesPanel.Gold, false);
            return;
        }

        var content = MessagesPanel.Scroll(host);
        var row = MessagesPanel.Node(content, "racks row");
        var layout = MessagesPanel.Horizontal(row, 40f);
        layout.childAlignment = TextAnchor.UpperLeft;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;

        var left = MessagesPanel.Node(row, "weapons");
        MessagesPanel.Vertical(left, 6f, new RectOffset(0, 0, 0, 0));
        MessagesPanel.Fixed(left.gameObject, RackListCells * CellSize);
        MessagesPanel.Text(left, "WEAPONS  <size=14><color=#8a8a7e>stash and on you</color></size>", 20f, MessagesPanel.Gold, true).richText = true;
        var list = ListBlock(left, RackListCells, RackWeapons);
        list.OnLeft = (item, shift) => _ = OntoRack(item); // a click: onto the first rack with room
        list.OnDropHere = item => StandStore.Holds(item) ? IntoStash(item) : Task.CompletedTask; // a rack weapon let go here goes into the stash
        list.Decorate = b =>
        {
            var hands = GamePlayerOwner.MyPlayer?.HandsController?.Item;
            var tile = TileOf(b, hands);
            if (tile != null)
            {
                AddFrame(tile, new Color32(230, 190, 80, 255), 3f, "hands frame", false); // the weapon in the hands
            }
        };
        FillList(list);
        if (_stash == null)
        {
            MessagesPanel.Text(left, "The stash is not open here: open the window with the inventory key in the hideout to see its weapons.", 15f, Dim, false).enableWordWrapping = true;
        }

        var right = MessagesPanel.Node(row, "racks");
        MessagesPanel.Vertical(right, 6f, new RectOffset(0, 0, 0, 0));
        foreach (var stand in racks)
        {
            var grid = stand.Root.Grids[0];
            var label = MessagesPanel.Text(right, "", 20f, MessagesPanel.Ink, true);
            label.enableWordWrapping = false;
            var block = GridBlock(right, grid.GridWidth, grid.GridHeight, grid, null);
            var area = stand.Area;
            block.Decorate = b =>
            {
                var used = b.Grid.Items.Sum(i => i.CalculateCellSize().X * i.CalculateCellSize().Y);
                label.text = RackName(area) + "  " + used + "/" + (b.Grid.GridWidth * b.Grid.GridHeight);
            };
            foreach (var item in grid.Items.ToList())
            {
                Draw(block, item);
            }

            block.Decorate(block);
            block.Sig = ContentSig(block);
        }

        Plugin.Log("TEST weapon racks as containers: " + list.List().Count + " weapon(s) on the left, " + string.Join(", ", racks.Select(r => RackName(r.Area) + " " + r.Root.Grids[0].Items.Count() + " weapon(s)")) + " - ok.");
    }

    /// <summary>A weapon onto the first rack with room.</summary>
    private static async Task OntoRack(Item item)
    {
        foreach (var stand in StandStore.All.Where(s => s.Area == 24 || s.Area == 25))
        {
            var grid = stand.Root.Grids?.FirstOrDefault();
            if (grid == null || !grid.CheckCompatibility(item))
            {
                continue;
            }

            var to = grid.FindLocationForItem(item);
            if (to == null)
            {
                continue;
            }

            if (InHands(item) && !await ReleaseHands(item))
            {
                NotificationGate.Warn("It could not be taken out of your hands.");
                return;
            }

            await RunMove("onto " + RackName(stand.Area).ToLowerInvariant() + ": " + item.ShortName.Localized(), item, to, ControllerFor(item, to));
            return;
        }

        NotificationGate.Warn("There is no room left on the racks for " + item.ShortName.Localized() + ".");
    }

    // ------------------------------------------------------------------ the gear rack

    private static string Pretty(string slot)
    {
        var spaced = System.Text.RegularExpressions.Regex.Replace(slot ?? "", "([a-z])([A-Z])", "$1 $2");
        return spaced.Replace("First Primary Weapon", "Primary").Replace("Second Primary Weapon", "Secondary").Replace("Tactical Vest", "Rig").Replace("Armor Vest", "Armor");
    }

    /// <summary>"Stand1/Headwear" of a slot block of the gear rack.</summary>
    private static string GearName(VStashBlock block)
    {
        var mannequin = block?.Slot?.ParentItem;
        return mannequin?.CurrentAddress?.Container?.ID + "/" + block?.Slot?.ID;
    }

    private static bool PlanSame(Dictionary<string, string> a, Dictionary<string, string> b) =>
        a.Count == b.Count && a.All(p => b.TryGetValue(p.Key, out var other) && other == p.Value);

    /// <summary>The slot is not as its plan says: empty, another item, or other parts.</summary>
    private static bool GearOff(string name, Item item)
    {
        if (!StandStore.Plans.TryGetValue(name, out var plan) || string.IsNullOrEmpty(plan.Tpl))
        {
            return false;
        }

        return item == null || item.TemplateId.ToString() != plan.Tpl || (item is CompoundItem holder && !PlanSame(PlanFrom(holder), plan.Parts));
    }

    /// <summary>The planned item with its planned parts, for the picture of an empty slot.</summary>
    private static Item GhostPictureOf(string tpl, Dictionary<string, string> plan)
    {
        try
        {
            var copy = ItemTile.FromTpl(tpl);
            if (copy is CompoundItem holder && plan != null && plan.Count > 0)
            {
                AttachPlan(holder, "", plan);
            }

            return copy;
        }
        catch (Exception e)
        {
            Plugin.LogError("Gear rack: the planned " + tpl + " could not be drawn: " + e.Message);
            return null;
        }
    }

    /// <summary>The marks of a slot of the gear rack, again with every drawing of it: the planned item of an empty slot (faint on red), red when it is not as planned, gold when chosen.</summary>
    private static void GearDecorate(VStashBlock block)
    {
        for (var i = block.transform.childCount - 1; i >= 0; i--)
        {
            var child = block.transform.GetChild(i).gameObject;
            if (child.name.StartsWith("deco", StringComparison.Ordinal))
            {
                child.SetActive(false);
                UnityEngine.Object.Destroy(child);
            }
        }

        var name = GearName(block);
        var item = block.Slot?.ContainedItem;
        StandStore.Plans.TryGetValue(name, out var plan);
        var seenBefore = GearSeen.TryGetValue(name, out var seen);
        GearSeen[name] = item?.Id.ToString();
        if (item != null && (string.IsNullOrEmpty(plan.Tpl) || (plan.Tpl != item.TemplateId.ToString() && seenBefore && seen != item.Id.ToString())))
        {
            // something new in the slot: the loadout remembers it as it is (the plan is what the loadout shall hold)
            StandStore.SetPlan(name, item.TemplateId.ToString(), item is CompoundItem holder ? PlanFrom(holder) : new Dictionary<string, string>());
            StandStore.Plans.TryGetValue(name, out plan);
            Plugin.Log("TEST gear rack plan: " + name + " remembers " + item.ShortName.Localized() + " - ok.");
        }

        var rect = (RectTransform)block.transform;
        var ground = block.GetComponent<Image>();
        if (item == null && !string.IsNullOrEmpty(plan.Tpl))
        {
            if (ground != null)
            {
                ground.color = new Color32(110, 36, 32, 200);
            }

            var picture = GhostPictureOf(plan.Tpl, plan.Parts);
            if (picture != null)
            {
                var ghost = MessagesPanel.Node(rect, "deco ghost");
                MessagesPanel.Stretch(ghost);
                ghost.offsetMin = new Vector2(3f, 3f);
                ghost.offsetMax = new Vector2(-3f, -3f);
                var image = ItemTile.Picture(ghost, picture);
                if (image != null)
                {
                    image.raycastTarget = false;
                }

                ghost.gameObject.AddComponent<CanvasGroup>().alpha = 0.5f;
                ghost.gameObject.GetComponent<CanvasGroup>().blocksRaycasts = false;
            }

            if (block.Label != null)
            {
                block.Label.text = ((plan.Tpl + " ShortName").Localized() + " (missing)").ToUpperInvariant();
            }

            if (!Ghosts.TryGetValue(name, out var bare) || bare == null || bare.TemplateId.ToString() != plan.Tpl)
            {
                Ghosts[name] = bare = ItemTile.FromTpl(plan.Tpl);
            }

            if (bare != null)
            {
                RackItems[bare.Id.ToString()] = new GearRackRef { Slot = name, Item = bare };
            }
        }

        if (GearOff(name, item))
        {
            foreach (var image in AddFrame(rect, new Color32(229, 90, 80, 255), 2f, "deco off", false))
            {
                image.raycastTarget = false;
            }
        }

        if (block == _gSelectedBlock)
        {
            foreach (var image in AddFrame(rect, MessagesPanel.Gold, 3f, "deco chosen", false))
            {
                image.raycastTarget = false;
            }
        }
    }

    /// <summary>What fits the chosen slot of the gear rack, from the stash and from you (the planned one first).</summary>
    private static List<Item> GearCandidates()
    {
        var slot = _gSelectedBlock?.Slot;
        if (slot == null || _gSelectedBlock == null || _gSelectedBlock.gameObject == null)
        {
            return new List<Item>();
        }

        StandStore.Plans.TryGetValue(GearName(_gSelectedBlock), out var plan);
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var found = new List<Item>();
        void Take(IEnumerable<Item> items, bool worn)
        {
            foreach (var item in items)
            {
                var free = item.CurrentAddress is GridItemAddress || (worn && Il2.Same(item.CurrentAddress?.Container?.ParentItem, equipment));
                if (!free || Il2.Same(item, slot.ContainedItem) || item is InventoryEquipment || DontTouch(item)) // "don't touch" is not used
                {
                    continue;
                }

                try
                {
                    if (slot.CheckCompatibility(item))
                    {
                        found.Add(item);
                    }
                }
                catch (Exception)
                {
                    // not for this slot
                }
            }
        }

        if (equipment != null)
        {
            Take(equipment.GetAllItems(), true);
        }

        if (_stash != null)
        {
            Take(_stash.GetAllItems(), false);
        }

        var hands = GamePlayerOwner.MyPlayer?.HandsController?.Item;
        return found.Distinct().OrderByDescending(i => !string.IsNullOrEmpty(plan.Tpl) && i.TemplateId.ToString() == plan.Tpl).ThenByDescending(i => hands != null && Il2.Same(i, hands))
            .ThenByDescending(i => equipment != null && LiesIn(i, equipment)).ThenByDescending(i => i.CalculateCellSize().Y).ThenBy(i => i.ShortName.Localized()).Take(200).ToList();
    }

    private static void DrawGearRack(RectTransform host)
    {
        var gear = StandStore.Of(26);
        var mannequins = gear?.Root.Slots?.Where(s => s.ContainedItem is CompoundItem).OrderBy(s => s.ID).ToList() ?? new List<Slot>();
        if (mannequins.Count == 0)
        {
            MessagesPanel.Text(host, "The gear rack has no mannequin yet.", 22f, MessagesPanel.Gold, false);
            return;
        }

        var content = MessagesPanel.Scroll(host);
        var cell = CellSize;
        const float gapX = 6f, head = 26f, rowGap = 12f, standGap = 34f, top = 34f;
        var standWidth = 6 * cell + 5 * gapX;
        var rowHeight = head + 2 * cell + rowGap;
        var board = MessagesPanel.Node(content, "loadouts");
        var size = board.gameObject.AddComponent<LayoutElement>();
        size.minHeight = size.preferredHeight = top + 5 * rowHeight;
        size.minWidth = size.preferredWidth = mannequins.Count * standWidth + (mannequins.Count - 1) * standGap;
        var flow = new Flow { Area = board, MaxHeight = 100000f };
        var oldSelected = _gSelectedBlock != null ? GearNameSafe(_gSelectedBlock) : _gSelectedName;
        _gSelectedBlock = null;
        var slotBlocks = new List<VStashBlock>();
        for (var i = 0; i < mannequins.Count; i++)
        {
            var mannequin = (CompoundItem)mannequins[i].ContainedItem;
            var number = new string(mannequins[i].ID.Where(char.IsDigit).ToArray());
            var left = i * (standWidth + standGap);
            var title = MessagesPanel.Text(board, "LOADOUT " + number, 22f, MessagesPanel.Ink, true);
            title.enableWordWrapping = false;
            var titleRect = title.rectTransform;
            titleRect.anchorMin = titleRect.anchorMax = titleRect.pivot = new Vector2(0f, 1f);
            titleRect.anchoredPosition = new Vector2(left, 0f);
            titleRect.sizeDelta = new Vector2(standWidth, 30f);
            foreach (var (slotName, x, row, w, h) in GearLayout)
            {
                var slot = mannequin.Slots?.FirstOrDefault(s => s.ID == slotName);
                if (slot == null)
                {
                    continue;
                }

                var at = new Vector2(left + x * (cell + gapX), -(top + row * rowHeight));
                SlotBox(flow, at, slot, Pretty(slotName), w, h);
                var block = Blocks[Blocks.Count - 1];
                block.NoGrids = true;
                block.Decorate = GearDecorate;
                block.OnLeft = (item, shift) =>
                {
                    if (shift)
                    {
                        GearBuilder(block);
                    }
                    else
                    {
                        GearChoose(block);
                    }
                };
                block.OnRight = item => _ = IntoStash(item); // the loadout keeps the plan
                block.OnDropHere = item => IntoGearSlot(block, item); // dragged onto it: as a click (the occupant into the stash, a rig or backpack emptied first)
                var click = block.gameObject.AddComponent<GearSlotClick>(); // the empty slot (an item has its own clicks)
                click.Left = () => GearChoose(block);
                click.ShiftLeft = () => GearBuilder(block);
                click.Right = () => GearForget(block);
                slotBlocks.Add(block);
                if (GearName(block) == oldSelected)
                {
                    _gSelectedBlock = block;
                }
            }
        }

        foreach (var block in slotBlocks)
        {
            GearDecorate(block);
            block.Sig = ContentSig(block);
        }

        // per loadout: EQUIP, COMPLETE, WISH MISSING
        var buttons = MessagesPanel.Node(content, "loadout buttons");
        var buttonRow = MessagesPanel.Horizontal(buttons, standGap);
        buttonRow.childAlignment = TextAnchor.MiddleLeft;
        buttonRow.childForceExpandWidth = false;
        var rowSize = buttons.gameObject.AddComponent<LayoutElement>();
        rowSize.minHeight = rowSize.preferredHeight = 44f;
        foreach (var slotOfStand in mannequins)
        {
            var mannequin = (CompoundItem)slotOfStand.ContainedItem;
            var number = new string(slotOfStand.ID.Where(char.IsDigit).ToArray());
            var pair = MessagesPanel.Node(buttons, "loadout " + number);
            MessagesPanel.Fixed(pair.gameObject, standWidth);
            MessagesPanel.Horizontal(pair, 6f).childForceExpandWidth = false;
            MessagesPanel.Button(pair, "EQUIP", () => _ = GearEquip(mannequin, number), true, standWidth * 0.18f, false);
            MessagesPanel.Button(pair, "COPY GEAR", () => GearCopy(mannequin, number), true, standWidth * 0.24f - 6f, false);
            MessagesPanel.Button(pair, "COMPLETE", () => _ = GearComplete(mannequin, number), true, standWidth * 0.25f - 6f, false);
            MessagesPanel.Button(pair, "WISH MISSING", () => _ = GearWish(mannequin, number), true, standWidth * 0.33f - 6f, false);
        }

        // what fits the chosen slot: STASH (what you have) or WISH (every item of the game, to plan and wish), with a search
        _gToolbar = MessagesPanel.Node(content, "gear list bar");
        var bar = MessagesPanel.Horizontal(_gToolbar, 8f);
        bar.childAlignment = TextAnchor.MiddleLeft;
        bar.childForceExpandWidth = false;
        var barSize = _gToolbar.gameObject.AddComponent<LayoutElement>();
        barSize.minHeight = barSize.preferredHeight = 42f;
        _gListHead = MessagesPanel.Text(content, "", 18f, MessagesPanel.Gold, true);
        _gListHead.enableWordWrapping = true;
        var across = Math.Max(6, Mathf.FloorToInt(size.preferredWidth / cell));
        _gList = ListBlock(content, across, GearListItems);
        _gList.Fixed = _gWishMode;
        _gList.OnLeft = (item, shift) => GearListClick(item);
        _gList.OnRight = item => { if (_gWishMode) _ = GearUnwish(item); };
        _gList.OnDropHere = item => StandStore.Holds(item) ? IntoStash(item) : Task.CompletedTask;
        _gList.Decorate = GearListDecorate;
        GearToolbar();
        FillList(_gList);
        Plugin.Log("TEST gear rack as containers: " + mannequins.Count + " loadout(s), " + slotBlocks.Count(b => b.Slot.ContainedItem != null) + " item(s), "
            + slotBlocks.Count(b => GearOff(GearName(b), b.Slot.ContainedItem)) + " not as planned - ok.");
    }

    private static string _gSelectedName;
    private static bool _gWishMode;
    private static string _gFilter = "";
    private static RectTransform _gToolbar;
    private static readonly Dictionary<string, Item> GearPhantoms = new Dictionary<string, Item>();
    private static readonly Dictionary<string, List<string>> WishTpls = new Dictionary<string, List<string>>();

    /// <summary>The bar above the list: STASH | WISH and the search; drawn again alone when switched.</summary>
    private static void GearToolbar()
    {
        if (_gToolbar == null)
        {
            return;
        }

        for (var i = _gToolbar.childCount - 1; i >= 0; i--)
        {
            var child = _gToolbar.GetChild(i).gameObject;
            child.SetActive(false);
            UnityEngine.Object.Destroy(child);
        }

        MessagesPanel.Button(_gToolbar, "STASH", () => GearMode(false), true, 120f, !_gWishMode);
        MessagesPanel.Button(_gToolbar, "WISH", () => GearMode(true), true, 120f, _gWishMode);
        var search = MessagesPanel.Node(_gToolbar, "search box");
        MessagesPanel.Fixed(search.gameObject, 420f);
        MessagesPanel.Vertical(search, 0f, new RectOffset(0, 0, 0, 0));
        BuilderSearch(search, _gFilter, text =>
        {
            _gFilter = text ?? "";
            FillList(_gList);
            Plugin.Log("TEST gear rack search: \"" + _gFilter + "\" in " + (_gWishMode ? "WISH" : "STASH") + ": " + (_gList?.List().Count ?? 0) + " item(s) - ok.");
        });
    }

    /// <summary>STASH or WISH: the bar and the list are drawn again, nothing else.</summary>
    private static void GearMode(bool wish)
    {
        if (_gWishMode == wish)
        {
            return;
        }

        _gWishMode = wish;
        if (_gList != null)
        {
            _gList.Fixed = wish;
        }

        if (wish)
        {
            _ = GearLoadBuilds(); // builds saved in the BUILDER since show up
        }

        GearToolbar();
        FillList(_gList);
        Plugin.Log("TEST gear rack list: " + (wish ? "WISH" : "STASH") + " - " + (_gList?.List().Count ?? 0) + " item(s) for the chosen slot - ok.");
    }

    private static bool GearMatches(string name) =>
        string.IsNullOrWhiteSpace(_gFilter) || (name ?? "").IndexOf(_gFilter.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;

    /// <summary>The list below: what you have that fits the chosen slot, or (WISH) every item of the game that fits it; both by the search.</summary>
    private static List<Item> GearListItems()
    {
        if (!_gWishMode)
        {
            return GearCandidates().Where(i => GearMatches(i.ShortName.Localized()) || GearMatches(i.Name.Localized())).ToList();
        }

        var slot = _gSelectedBlock?.Slot;
        if (slot == null || _gSelectedBlock == null || _gSelectedBlock.gameObject == null)
        {
            return new List<Item>();
        }

        if (IsWeaponSlot(slot.ID))
        {
            return GearBuildItems(slot);
        }

        if (!WishTpls.TryGetValue(slot.ID, out var fitting))
        {
            // a class of items (a node such as "assault rifle") is no item: the ids that are the parent of another template are left out
            var classes = new HashSet<string>();
            try
            {
                foreach (var template in Singleton<ItemFactory>.Instance.ItemTemplates.Values)
                {
                    var parent = template.ParentId;
                    if (parent != null && parent.HasValue)
                    {
                        classes.Add(parent.Value.ToString());
                    }
                }
            }
            catch (Exception)
            {
                // without it some classes may show
            }

            // once per kind of slot: every item of the game that may go in (the search then only reads names)
            var watch = System.Diagnostics.Stopwatch.StartNew();
            fitting = new List<string>();
            try
            {
                foreach (var template in Singleton<ItemFactory>.Instance.ItemTemplates.Values)
                {
                    try
                    {
                        var id = template._id.ToString();
                        var known = (id + " ShortName").Localized();
                        if (!classes.Contains(id) && !string.IsNullOrEmpty(known) && known != id + " ShortName" && !template.QuestItem && IsAllowedTemplate(slot, template))
                        {
                            fitting.Add(id);
                        }
                    }
                    catch (Exception)
                    {
                        // not for this slot
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Gear rack: the items of the game: " + e.Message);
            }

            WishTpls[slot.ID] = fitting;
            Plugin.Log("TEST gear rack wish list: " + fitting.Count + " item(s) of the game fit " + slot.ID + " (" + watch.ElapsedMilliseconds + " ms, once) - ok.");
        }

        var found = new List<Item>();
        try
        {
            foreach (var tpl in fitting)
            {
                if (!(GearMatches((tpl + " ShortName").Localized()) || GearMatches((tpl + " Name").Localized())))
                {
                    continue;
                }

                if (!GearPhantoms.TryGetValue(tpl, out var phantom) || phantom == null)
                {
                    GearPhantoms[tpl] = phantom = ItemTile.FromTpl(tpl);
                }

                if (phantom != null)
                {
                    found.Add(phantom);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Gear rack: the items of the game: " + e.Message);
        }

        StandStore.Plans.TryGetValue(GearName(_gSelectedBlock), out var plan);
        return found.OrderByDescending(i => !string.IsNullOrEmpty(plan.Tpl) && i.TemplateId.ToString() == plan.Tpl).ThenBy(i => i.ShortName.Localized()).Take(300).ToList();
    }

    private static bool IsWeaponSlot(string slot) => slot == "FirstPrimaryWeapon" || slot == "SecondPrimaryWeapon" || slot == "Holster";

    /// <summary>Your saved weapon builds (BUILDER, SAVE BUILD), read when WISH is shown: for the weapon slots WISH offers only them (author 2026-12-12).</summary>
    private static List<JToken> _gBuilds;
    private static bool _gBuildsAsked;
    private static readonly Dictionary<string, (JToken Build, Item Picture)> BuildPictures = new Dictionary<string, (JToken, Item)>();

    private static async Task GearLoadBuilds()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/gunbuild/list", new JObject { ["WeaponTpl"] = "" }.ToString(Newtonsoft.Json.Formatting.None));
            _gBuilds = (reply["Builds"] as JArray ?? new JArray()).ToList();
            Plugin.Log("TEST gear rack builds: " + _gBuilds.Count + " saved weapon build(s) for the weapon slots - ok.");
        }
        catch (Exception e)
        {
            _gBuilds = new List<JToken>();
            Plugin.LogError("Gear rack: the weapon builds: " + e.Message);
        }

        if (_gWishMode && _gSelectedBlock != null && IsWeaponSlot(_gSelectedBlock.Slot?.ID))
        {
            FillList(_gList);
        }
    }

    private static Dictionary<string, string> GearBuildParts(JToken build)
    {
        var parts = new Dictionary<string, string>();
        foreach (var part in build["Parts"] as JArray ?? new JArray())
        {
            var key = (string)part["Key"];
            if (!string.IsNullOrEmpty(key))
            {
                parts[key] = (string)part["Tpl"];
            }
        }

        return parts;
    }

    /// <summary>The saved builds whose weapon fits the slot, each as the weapon with its planned parts.</summary>
    private static List<Item> GearBuildItems(Slot slot)
    {
        var found = new List<Item>();
        if (_gBuilds == null)
        {
            if (!_gBuildsAsked)
            {
                _gBuildsAsked = true;
                _ = GearLoadBuilds(); // WISH was on when the window opened: read them now, the list follows
            }

            return found;
        }

        var templates = Singleton<ItemFactory>.Instance.ItemTemplates;
        foreach (var build in _gBuilds.OrderBy(b => (string)b["Name"]))
        {
            var id = (string)build["Id"] ?? (string)build["Name"];
            var tpl = (string)build["WeaponTpl"];
            var name = (string)build["Name"] ?? "";
            if (string.IsNullOrEmpty(tpl) || !(GearMatches(name) || GearMatches((tpl + " ShortName").Localized())))
            {
                continue;
            }

            try
            {
                MongoID key = tpl;
                if (!templates.TryGetValue(key, out var template) || !IsAllowedTemplate(slot, template))
                {
                    continue;
                }
            }
            catch (Exception)
            {
                continue;
            }

            if (!BuildPictures.TryGetValue(id, out var pictured) || pictured.Picture == null)
            {
                pictured = (build, GhostPictureOf(tpl, GearBuildParts(build)));
                BuildPictures[id] = pictured;
            }

            if (pictured.Picture != null)
            {
                found.Add(pictured.Picture);
            }
        }

        return found;
    }

    private static JToken BuildOf(Item picture) => BuildPictures.Values.FirstOrDefault(p => p.Picture != null && Il2.Same(p.Picture, picture)).Build;

    /// <summary>A build chosen for a weapon slot: the slot plans the weapon with the parts of the build; what you do not own goes on the wishlist (one toast).</summary>
    private static async Task GearBuildPick(VStashBlock block, JToken build)
    {
        var name = GearName(block);
        var tpl = (string)build["WeaponTpl"];
        var parts = GearBuildParts(build);
        StandStore.SetPlan(name, tpl, parts);
        Ghosts.Remove(name);
        RedrawSlot(block);
        var owned = OwnedFree();
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var have = new HashSet<string>((_stash?.GetAllItems() ?? Enumerable.Empty<Item>()).Concat(equipment?.GetAllItems() ?? Enumerable.Empty<Item>()).Select(i => i.TemplateId.ToString()));
        var added = 0;
        foreach (var want in new[] { tpl }.Where(t => !have.Contains(t)).Concat(parts.Values.Distinct().Where(t => !string.IsNullOrEmpty(t) && !owned.ContainsKey(t))))
        {
            if (IsWishedTpl(want))
            {
                continue;
            }

            var item = ItemTile.FromTpl(want);
            if (item != null && await SetWish(item, true, EWishlistGroup.Equipment, true))
            {
                added++;
            }
        }

        FillList(_gList);
        Plugin.Log("TEST gear rack build pick: " + name + " planned as the build \"" + (string)build["Name"] + "\" (" + parts.Count + " part(s)), " + added + " missing put on the wishlist - ok.");
        NotificationGate.Message(Pretty(block.Slot.ID) + ": the build " + (string)build["Name"] + " is planned" + (added > 0 ? ", " + added + " missing item(s) and part(s) on the wishlist" : "") + ". COMPLETE builds it from the stash.");
    }

    /// <summary>A click in the list: STASH puts it into the chosen slot; WISH makes it the plan of the slot and puts it on the wishlist.</summary>
    private static void GearListClick(Item item)
    {
        if (_gSelectedBlock == null || item == null)
        {
            return;
        }

        if (!_gWishMode)
        {
            _ = IntoGearSlot(_gSelectedBlock, item);
            return;
        }

        var build = IsWeaponSlot(_gSelectedBlock.Slot?.ID) ? BuildOf(item) : null;
        if (build != null)
        {
            _ = GearBuildPick(_gSelectedBlock, build);
            return;
        }

        _ = GearWishPick(_gSelectedBlock, item);
    }

    private static async Task GearWishPick(VStashBlock block, Item phantom)
    {
        var name = GearName(block);
        var tpl = phantom.TemplateId.ToString();
        StandStore.SetPlan(name, tpl, new Dictionary<string, string>());
        Ghosts.Remove(name);
        RedrawSlot(block);
        var wished = IsWishedTpl(tpl) || await SetWish(phantom, true, EWishlistGroup.Equipment);
        FillList(_gList);
        Plugin.Log("TEST gear rack wish pick: " + name + " planned as " + phantom.ShortName.Localized() + (wished ? ", on the wishlist" : "") + " - ok.");
        NotificationGate.Message(Pretty(block.Slot.ID) + ": " + phantom.ShortName.Localized() + " is planned" + (wished ? " and on the wishlist" : "") + "; Shift + click on the slot plans its parts.");
    }

    private static async Task GearUnwish(Item phantom)
    {
        if (!IsWishedTpl(phantom.TemplateId.ToString()))
        {
            return;
        }

        await SetWish(phantom, false, EWishlistGroup.Equipment);
        FillList(_gList);
        Plugin.Log("TEST gear rack unwish: " + phantom.ShortName.Localized() + " off the wishlist - ok.");
    }

    /// <summary>The marks of the list: the planned item green, in WISH what is on the wishlist gold.</summary>
    private static void GearListDecorate(VStashBlock block)
    {
        GearListHead();
        if (_gSelectedBlock == null)
        {
            return;
        }

        StandStore.Plans.TryGetValue(GearName(_gSelectedBlock), out var plan);
        foreach (var box in block.GetComponentsInChildren<VStashBox>(true).Where(b => b != null && b.Home == block && !b.Handle).ToList())
        {
            if (!Items.TryGetValue(box.Id, out var item))
            {
                continue;
            }

            var tpl = item.TemplateId.ToString();
            var rect = (RectTransform)box.transform;
            var build = _gWishMode ? BuildOf(item) : null;
            if (build != null)
            {
                Ui.Overlay(rect, "build name", (string)build["Name"], 13f, MessagesPanel.Gold, TMPro.TextAlignmentOptions.BottomLeft, new Vector4(4f, 2f, 4f, 2f), false);
            }

            if (!string.IsNullOrEmpty(plan.Tpl) && tpl == plan.Tpl)
            {
                foreach (var image in AddFrame(rect, new Color32(110, 200, 90, 255), 3f, "planned frame", false))
                {
                    image.raycastTarget = false;
                }
            }
            else if (_gWishMode && IsWishedTpl(tpl))
            {
                foreach (var image in AddFrame(rect, MessagesPanel.Gold, 2f, "wished frame", false))
                {
                    image.raycastTarget = false;
                }
            }
        }
    }

    private static string GearNameSafe(VStashBlock block)
    {
        try
        {
            return block != null && block.gameObject != null ? GearName(block) : _gSelectedName;
        }
        catch (Exception)
        {
            return _gSelectedName;
        }
    }

    private static void GearListHead()
    {
        if (_gListHead == null)
        {
            return;
        }

        if (_gSelectedBlock == null)
        {
            _gListHead.text = "Click a slot: what fits it from the stash and from you is shown here. Shift + click: build it. Right click: into the stash.";
            return;
        }

        var name = GearName(_gSelectedBlock);
        var count = _gList?.List().Count ?? 0;
        var head = Pretty(_gSelectedBlock.Slot.ID).ToUpperInvariant() + " OF LOADOUT " + new string(name.TakeWhile(c => c != '/').Where(char.IsDigit).ToArray()) + ":  " + count;
        _gListHead.text = _gWishMode && IsWeaponSlot(_gSelectedBlock.Slot.ID)
            ? head + " of your weapon builds fit" + (count > 0 ? "  (click: plan the build, what you lack goes on the wishlist)" : _gBuilds == null ? "  (reading ...)" : "  - none: build the weapon in BUILDER and SAVE BUILD, then it shows here")
            : _gWishMode
            ? head + " item(s) of the game that fit" + (count > 0 ? "  (click: plan it and wish it, right click: off the wishlist)" : "  - nothing fits the search")
            : head + " that fit" + (count > 0 ? "  (click or drag one onto it)" : string.IsNullOrWhiteSpace(_gFilter) ? "  - nothing in the stash or on you fits (WISH shows every item)" : "  - nothing fits the search");
    }

    /// <summary>A slot is chosen (or no longer): its frame and the list below change, nothing else is drawn.</summary>
    private static void GearChoose(VStashBlock block)
    {
        var old = _gSelectedBlock;
        _gSelectedBlock = old == block ? null : block;
        _gSelectedName = _gSelectedBlock != null ? GearName(_gSelectedBlock) : null;
        if (old != null && old.gameObject != null)
        {
            GearDecorate(old);
        }

        if (_gSelectedBlock != null)
        {
            GearDecorate(_gSelectedBlock);
        }

        FillList(_gList);
    }

    /// <summary>Shift + click: the inspect window with the builder for the item of the slot, or for the planned one of an empty slot.</summary>
    private static void GearBuilder(VStashBlock block)
    {
        var name = GearName(block);
        var item = block.Slot?.ContainedItem ?? (Ghosts.TryGetValue(name, out var ghost) ? ghost : null);
        if (item == null)
        {
            NotificationGate.Warn("The slot is empty: put something in first.");
            return;
        }

        if (!BuilderFits(item))
        {
            NotificationGate.Warn(item.ShortName.Localized() + " has no parts to build.");
            return;
        }

        _inspectValues = false;
        Plugin.Log("TEST gear rack builder: " + item.ShortName.Localized() + " of " + name + (block.Slot?.ContainedItem == null ? " (planned, the slot is empty)" : "") + " opened - ok.");
        InspectOwn(item);
    }

    /// <summary>Right click on an empty planned slot: the loadout forgets what belongs there.</summary>
    private static void GearForget(VStashBlock block)
    {
        var name = GearName(block);
        if (block.Slot?.ContainedItem != null || !StandStore.Plans.ContainsKey(name))
        {
            return;
        }

        var tpl = StandStore.Plans[name].Tpl;
        StandStore.SetPlan(name, "", null);
        Ghosts.Remove(name);
        RedrawSlot(block);
        Plugin.Log("TEST gear rack plan: " + name + " forgotten - ok.");
        NotificationGate.Message("The loadout forgot " + (tpl + " ShortName").Localized() + ".");
    }

    /// <summary>Something onto a slot of the gear rack: what is in it goes into the stash first.</summary>
    private static async Task<bool> IntoGearSlot(VStashBlock block, Item item)
    {
        var slot = block.Slot;
        if (slot == null || item == null)
        {
            return false;
        }

        if (InHands(item) && !await ReleaseHands(item))
        {
            NotificationGate.Warn("It could not be taken out of your hands.");
            return false;
        }

        var occupant = slot.ContainedItem;
        if (occupant != null && !Il2.Same(occupant, item) && !await IntoStash(occupant))
        {
            return false;
        }

        if (!await EmptyIntoStash(item))
        {
            return false;
        }

        var to = slot.CreateItemAddress();
        return await RunMove("onto the gear rack (" + GearName(block) + "): " + item.ShortName.Localized(), item, to, ControllerFor(item, to));
    }

    /// <summary>The slots of a mannequin that the loadout shows (not its pockets and secure container: those belong to the mannequin).</summary>
    private static IEnumerable<Slot> GearSlots(CompoundItem mannequin) => mannequin.Slots.Where(s => GearLayout.Any(g => g.Slot == s.ID));

    /// <summary>A rig, vest or backpack goes onto a mannequin empty (author 2026-12-12: "den Inhalt nicht speichern, in den Stash kippen"): what is in its grids goes into the stash first.</summary>
    private static async Task<bool> EmptyIntoStash(Item item)
    {
        if (!(item is CompoundItem holder) || holder is Weapon || holder.Grids == null || holder.Grids.Length == 0)
        {
            return true;
        }

        var inside = holder.Grids.SelectMany(g => g.Items).ToList();
        if (inside.Count == 0)
        {
            return true;
        }

        var moved = 0;
        foreach (var thing in inside)
        {
            if (!await IntoStash(thing))
            {
                NotificationGate.Warn(item.ShortName.Localized() + " could not be emptied (" + moved + " of " + inside.Count + " moved): make room in the stash.");
                return false;
            }

            moved++;
        }

        Plugin.Log("TEST gear rack empty: " + item.ShortName.Localized() + ": " + moved + " item(s) into the stash before it goes onto the mannequin - ok.");
        NotificationGate.Message(item.ShortName.Localized() + ": " + moved + " item(s) put into the stash, it goes onto the loadout empty.");
        return true;
    }

    private static List<VStashBlock> GearBlocksOf(CompoundItem mannequin) =>
        Blocks.Where(b => b != null && b.NoGrids && b.Slot != null && Il2.Same(b.Slot.ParentItem, mannequin)).ToList();

    /// <summary>EQUIP: what you wear in the slots of the loadout goes into the stash, the loadout comes onto you; the loadout keeps its plan.</summary>
    private static async Task GearEquip(CompoundItem mannequin, string number)
    {
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        if (equipment == null)
        {
            return;
        }

        var equipped = 0;
        var stored = 0;
        var failed = new List<string>();
        foreach (var slot in GearSlots(mannequin).Where(s => s.ContainedItem != null).ToList())
        {
            if (!Enum.TryParse<EquipmentSlot>(slot.ID, out var which))
            {
                continue;
            }

            var item = slot.ContainedItem;
            var name = item.ShortName.Localized();
            var worn = equipment.GetSlot(which)?.ContainedItem;
            if (worn != null)
            {
                if (!await IntoStash(worn))
                {
                    failed.Add(name);
                    continue;
                }

                stored++;
            }

            var to = equipment.GetSlot(which)?.CreateItemAddress();
            if (to == null || !await RunMove("equip " + name, item, to, ControllerFor(item, to)))
            {
                failed.Add(name);
                continue;
            }

            equipped++;
        }

        Plugin.Log("TEST gear rack equip: loadout " + number + ": " + stored + " worn item(s) into the stash, " + equipped + " put on" + (failed.Count > 0 ? ", not: " + string.Join(", ", failed) : "") + " - ok.");
        NotificationGate.Message("Loadout " + number + ": " + equipped + " item(s) put on" + (stored > 0 ? ", " + stored + " of yours into the stash" : "") + (failed.Count > 0 ? ". Not: " + string.Join(", ", failed) : "") + ".");
    }

    /// <summary>The item last seen in each slot of the gear rack: only an item newly put in becomes the plan by itself (a copied plan stays though the slot holds another).</summary>
    private static readonly Dictionary<string, string> GearSeen = new Dictionary<string, string>();

    /// <summary>COPY GEAR: what you wear now becomes the plan of the loadout, slot by slot with its parts; the items stay on you, COMPLETE and WISH MISSING then work from it.
    /// Slots where you wear nothing keep their plan.</summary>
    private static void GearCopy(CompoundItem mannequin, string number)
    {
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        if (equipment == null)
        {
            return;
        }

        var stand = mannequin.CurrentAddress?.Container?.ID;
        var copied = new List<string>();
        foreach (var slot in GearSlots(mannequin))
        {
            if (!Enum.TryParse<EquipmentSlot>(slot.ID, out var which))
            {
                continue;
            }

            var worn = equipment.GetSlot(which)?.ContainedItem;
            if (worn == null)
            {
                continue;
            }

            var name = stand + "/" + slot.ID;
            StandStore.SetPlan(name, worn.TemplateId.ToString(), worn is CompoundItem holder ? PlanFrom(holder) : new Dictionary<string, string>());
            Ghosts.Remove(name);
            copied.Add(worn.ShortName.Localized());
            foreach (var block in Blocks.Where(b => b != null && b.NoGrids && b.Slot == slot).ToList())
            {
                RedrawSlot(block);
            }
        }

        Plugin.Log("TEST gear rack copy gear: loadout " + number + ": " + copied.Count + " slot(s) planned from your gear (" + string.Join(", ", copied) + ") - ok.");
        NotificationGate.Message(copied.Count > 0 ? "Loadout " + number + ": the plan is now your gear (" + copied.Count + " slot(s)); COMPLETE fills it, WISH MISSING wishes what you lack." : "You wear nothing to copy.");
    }

    /// <summary>COMPLETE: each planned slot that is empty or holds something else gets the planned item from the stash or from you (the one built most like the plan), then the parts are built on.</summary>
    private static async Task GearComplete(CompoundItem mannequin, string number)
    {
        var filled = 0;
        var built = 0;
        var missing = new List<string>();
        var stand = mannequin.CurrentAddress?.Container?.ID;
        foreach (var slot in GearSlots(mannequin).ToList())
        {
            var name = stand + "/" + slot.ID;
            if (!StandStore.Plans.TryGetValue(name, out var plan) || string.IsNullOrEmpty(plan.Tpl))
            {
                continue;
            }

            if (slot.ContainedItem == null || slot.ContainedItem.TemplateId.ToString() != plan.Tpl)
            {
                var block = Blocks.FirstOrDefault(b => b != null && b.NoGrids && b.Slot == slot);
                var old = _gSelectedBlock;
                _gSelectedBlock = block;
                var pick = GearCandidates().Where(i => i.TemplateId.ToString() == plan.Tpl && !InHands(i))
                    .OrderByDescending(i => i is CompoundItem h && PlanSame(PlanFrom(h), plan.Parts))
                    .ThenByDescending(i => i is CompoundItem h2 ? PlanFrom(h2).Count(p => plan.Parts.TryGetValue(p.Key, out var want) && want == p.Value) : 0)
                    .FirstOrDefault();
                _gSelectedBlock = old;
                if (pick == null)
                {
                    missing.Add((plan.Tpl + " ShortName").Localized());
                    continue;
                }

                if (block != null && await IntoGearSlot(block, pick))
                {
                    filled++;
                }
            }

            if (slot.ContainedItem is CompoundItem item && item.TemplateId.ToString() == plan.Tpl && !PlanSame(PlanFrom(item), plan.Parts))
            {
                _bReal = item;
                _bWeaponId = item.Id;
                _bPlan = new Dictionary<string, string>(plan.Parts);
                RebuildVirtual();
                _bApplying = true;
                try
                {
                    await ApplyParts(new BWeapon { Item = item, Where = "stash", Locked = false });
                    built++;
                }
                finally
                {
                    _bApplying = false;
                }
            }
        }

        Plugin.Log("TEST gear rack complete: loadout " + number + ": " + filled + " slot(s) filled, " + built + " item(s) built" + (missing.Count > 0 ? ", missing: " + string.Join(", ", missing) : "") + " - ok.");
        NotificationGate.Message("Loadout " + number + ": " + filled + " slot(s) filled, " + built + " item(s) built" + (missing.Count > 0 ? ". Missing: " + string.Join(", ", missing) + " (WISH MISSING)" : "") + ".");
    }

    /// <summary>WISH MISSING: what the plans of the loadout need and you do not have, the planned items as well as their parts.</summary>
    private static async Task GearWish(CompoundItem mannequin, string number)
    {
        var free = OwnedFree();
        var stand = mannequin.CurrentAddress?.Container?.ID;
        var added = 0;
        var armorParts = ArmorPartsOwned();
        async Task Wish(string tpl)
        {
            if (string.IsNullOrEmpty(tpl) || IsWishedTpl(tpl))
            {
                return;
            }

            var item = ItemTile.FromTpl(tpl);
            if (item != null && await SetWish(item, true, EWishlistGroup.Equipment, true))
            {
                added++;
            }
        }

        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var owned = new HashSet<string>((_stash?.GetAllItems() ?? Enumerable.Empty<Item>()).Concat(equipment?.GetAllItems() ?? Enumerable.Empty<Item>()).Select(i => i.TemplateId.ToString()));
        foreach (var slot in GearSlots(mannequin))
        {
            if (!StandStore.Plans.TryGetValue(stand + "/" + slot.ID, out var plan) || string.IsNullOrEmpty(plan.Tpl))
            {
                continue;
            }

            var has = slot.ContainedItem != null && slot.ContainedItem.TemplateId.ToString() == plan.Tpl;
            if (!has && !owned.Contains(plan.Tpl))
            {
                await Wish(plan.Tpl);
            }

            var real = has && slot.ContainedItem is CompoundItem holder ? PlanFrom(holder).Values.ToHashSet() : new HashSet<string>();
            foreach (var tpl in plan.Parts.Values.Distinct().Where(t => !string.IsNullOrEmpty(t) && !real.Contains(t) && !free.ContainsKey(t) && !armorParts.Contains(t)))
            {
                await Wish(tpl);
            }
        }

        Plugin.Log("TEST gear rack wish missing: loadout " + number + ": " + added + " item(s) and part(s) put on the wishlist - ok.");
        NotificationGate.Message(added > 0 ? "Loadout " + number + ": " + added + " missing item(s) and part(s) put on the wishlist." : "Loadout " + number + ": nothing missing that is not on the wishlist already.");
    }

    // ------------------------------------------------------------------ the builder and the plans of the gear rack

    /// <summary>The slot of the gear rack whose plan the builder works on: the item stands in it, or it is the planned one of the empty slot.</summary>
    private static string GearPlanSlot(Item item)
    {
        if (item == null)
        {
            return null;
        }

        if (RackItems.TryGetValue(item.Id.ToString(), out var ghost))
        {
            return ghost.Slot;
        }

        return StandStore.GearSlotOf(item);
    }

    /// <summary>The planned item of an empty slot (not owned there).</summary>
    private static bool GhostOfGearRack(Item item) => item != null && RackItems.ContainsKey(item.Id.ToString());

    private static bool OnGearRack(Item item) => GearPlanSlot(item) != null;

    /// <summary>The kept plan of the slot, when the builder takes up its item (or the planned one).</summary>
    private static Dictionary<string, string> RackPlanOf(Item item)
    {
        var slot = GearPlanSlot(item);
        return slot != null && StandStore.Plans.TryGetValue(slot, out var plan) && plan.Tpl == item.TemplateId.ToString() ? new Dictionary<string, string>(plan.Parts) : null;
    }

    /// <summary>The plan of the builder changed: for the gear rack it is kept as the plan of the slot; the slot's marks are drawn again (only that slot).</summary>
    private static void RackPlanSave()
    {
        var slot = GearPlanSlot(_bReal);
        if (slot == null)
        {
            return;
        }

        StandStore.SetPlan(slot, _bReal.TemplateId.ToString(), new Dictionary<string, string>(_bPlan));
        Plugin.Log("TEST gear rack plan: " + slot + " = " + _bReal.ShortName.Localized() + " with " + _bPlan.Count + " part(s) - ok.");
        foreach (var block in Blocks.Where(b => b != null && b.NoGrids && GearName(b) == slot).ToList())
        {
            RedrawSlot(block);
        }
    }
}

/// <summary>An empty slot of the gear rack: left click, Shift + left click, right click (an item in it has the clicks of its tile).</summary>
public class GearSlotClick : MonoBehaviour, IPointerClickHandler
{
    public GearSlotClick(IntPtr pointer) : base(pointer)
    {
    }

    public Action Left, ShiftLeft, Right;

    public void OnPointerClick(PointerEventData data)
    {
        if (data.button == PointerEventData.InputButton.Right)
        {
            Right?.Invoke();
            return;
        }

        if (data.button != PointerEventData.InputButton.Left)
        {
            return;
        }

        if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
        {
            ShiftLeft?.Invoke();
        }
        else
        {
            Left?.Invoke();
        }
    }
}
