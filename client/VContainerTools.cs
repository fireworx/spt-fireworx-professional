using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;
using Grid = EFT.InventoryLogic.Grid;

namespace Professional;

/// <summary>
/// MERGE, SORT, PULL and SPILL for one container (author 2026-12-13): in the menu of a rig, a backpack or a case (stash, gear, a body), and in the bar of an opened container window left of its X.
/// MERGE joins the stacks of a kind inside it; SORT orders what lies in it; PULL takes the same kinds out of the other containers around it (only offered when something is in it);
/// SPILL moves what is in it into the other containers on the same side (the gear into the gear, the stash into the stash, a body into the body; author 2026-12-13) and so empties it where there is room.
/// Every move is a move of the game; only the changed places are drawn again.
/// </summary>
public static partial class VStash
{
    /// <summary>A container the tools work on: grids, no weapon, not the stash itself.</summary>
    internal static bool ToolBox(Item item) => item is CompoundItem box && !(item is Weapon) && !(item is Stash) && box.Grids != null && box.Grids.Length > 0;

    /// <summary>The four entries for the menu of a container.</summary>
    private static void ToolMenu(Action<string, Func<Task<bool>>> add, Item item)
    {
        if (!ToolBox(item) || DontTouch(item) || (item.CurrentAddress == null && !Il2.Same(item, _loot)))
        {
            return;
        }

        var box = (CompoundItem)item;
        if (Inside(box).Count == 0)
        {
            return; // an empty one: nothing to merge, sort or spill, and PULL only takes the kinds that are in it (author 2026-12-13)
        }

        add("MERGE", () => MergeIn(box));
        add("SORT", () => SortIn(box));
        add("PULL", () => PullInto(box));
        add("SPILL", () => SpillOut(box));
    }

    /// <summary>The bars with the four buttons: they are shown while something is in the container, and follow when it is emptied or filled.</summary>
    private static readonly List<(CompoundItem Box, GameObject Group)> ToolBars = new List<(CompoundItem, GameObject)>();

    private static void ToolBarsFollow()
    {
        ToolBars.RemoveAll(b => b.Group == null);
        foreach (var (box, group) in ToolBars)
        {
            try
            {
                var show = Inside(box).Count > 0;
                if (group.activeSelf != show)
                {
                    group.SetActive(show);
                }
            }
            catch (Exception)
            {
                // the container is gone: its window goes with the next drawing
            }
        }
    }

    /// <summary>The four buttons in a bar (an opened container, the searched container), right before its X.</summary>
    private static void ToolButtons(RectTransform bar, CompoundItem box)
    {
        if (!ToolBox(box) || DontTouch(box))
        {
            return;
        }

        var group = MessagesPanel.Node(bar, "container tools");
        MessagesPanel.Horizontal(group, 8f);
        MessagesPanel.Button(group, "MERGE", () => _ = MergeIn(box), true, 78f, false);
        MessagesPanel.Button(group, "SORT", () => _ = SortIn(box), true, 64f, false);
        MessagesPanel.Button(group, "PULL", () => _ = PullInto(box), true, 62f, false);
        MessagesPanel.Button(group, "SPILL", () => _ = SpillOut(box), true, 68f, false);
        group.gameObject.SetActive(Inside(box).Count > 0);
        ToolBars.Add((box, group.gameObject));
    }

    /// <summary>What lies directly in the grids of the container.</summary>
    private static List<Item> Inside(CompoundItem box) => box.Grids.SelectMany(g => g.Items.ToList()).ToList();

    /// <summary>An item the tools may move: not marked don't touch, not unsearched, not unlootable, not pinned.</summary>
    private static bool Movable(Item item) => item != null && !DontTouch(item) && !Unsearched(item) && !Unlootable(item) && item.PinLockState == EItemPinLockState.Free;

    /// <summary>Where the container lies: the stash (or the rented stash), a body or searched container, or the own gear.</summary>
    private enum ToolWorld { Stash, Rent, Loot, Gear }

    private static ToolWorld WorldOf(Item box) => StashHolds(box) && !(RentOn() && RentStashScreen.Holds(box)) ? ToolWorld.Stash : RentOn() && RentStashScreen.Holds(box) ? ToolWorld.Rent : InLoot(box) || Il2.Same(box, _loot) ? ToolWorld.Loot : ToolWorld.Gear;

    /// <summary>The grids of the carried containers (backpack, rig, pockets), without the given container and what lies in it.</summary>
    private static List<Grid> CarriedGrids(Item without)
    {
        var grids = new List<Grid>();
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        foreach (var which in CarryOrder)
        {
            if (equipment?.GetSlot(which)?.ContainedItem is CompoundItem box && box.Grids != null && !Il2.Same(box, without) && !LiesIn(box, without))
            {
                grids.AddRange(box.Grids);
            }
        }

        return grids;
    }

    /// <summary>The grids around the container in its place: what PULL takes from (deep: the containers in them too), what SPILL fills (the top grids only).</summary>
    private static List<Grid> AroundGrids(CompoundItem box, bool spill)
    {
        var grids = new List<Grid>();
        switch (WorldOf(box))
        {
            case ToolWorld.Stash:
                grids.Add(_stash.Grid);
                break;
            case ToolWorld.Rent:
                grids.Add(RentStashScreen.Stash.Grid);
                break;
            case ToolWorld.Loot:
                if (_loot != null)
                {
                    foreach (var part in _loot.GetAllItems().OfType<CompoundItem>())
                    {
                        if (part.Grids != null && !(part is Weapon) && !Il2.Same(part, box) && !LiesIn(part, box))
                        {
                            grids.AddRange(part.Grids);
                        }
                    }
                }

                break;
            default:
                grids.AddRange(CarriedGrids(box));
                break;
        }

        if (!spill)
        {
            grids = Deep(grids);
        }

        return grids.Where(g => g != null && g.ParentItem != null && !Il2.Same(g.ParentItem, box) && !LiesIn(g.ParentItem, box) && !DontTouch(g.ParentItem)).Distinct().ToList();
    }

    /// <summary>One move now (simulated first); false when the game refuses it.</summary>
    private static bool ToolMove(Item item, ItemAddress to)
    {
        var controller = ControllerFor(item, to);
        if (controller == null || (_menuController != null && Il2.Same(controller, _menuController)))
        {
            return false;
        }

        if (ItemManipulator.Move(item, to, controller, true).Failed)
        {
            return false;
        }

        return ItemMove.ApplyNow(ItemManipulator.Move(item, to, controller, false), controller, "Container tools: move " + item.ShortName.Localized(), out _);
    }

    /// <summary>One stack onto another of its kind now; false when nothing went over.</summary>
    private static bool ToolMerge(Item source, Item target)
    {
        var controller = ControllerFor(source, target.CurrentAddress);
        if (controller == null || (_menuController != null && Il2.Same(controller, _menuController)) || target.StackObjectsCount >= target.StackMaxSize)
        {
            return false;
        }

        if (ItemManipulator.TransferOrMerge(source, target, controller, true).Failed)
        {
            return false;
        }

        var done = ItemManipulator.TransferOrMerge(source, target, controller, false);
        if (done.Failed)
        {
            return false;
        }

        done.Value.RaiseEvents(controller, CommandStatus.Begin);
        done.Value.RaiseEvents(controller, CommandStatus.Succeed);
        StashScreen.Touch();
        return true;
    }

    /// <summary>The item onto the stacks of its kind with room in these grids, then to a free place there; true when all of it went.</summary>
    private static bool ToolPut(Item item, List<Grid> grids)
    {
        if (Stacks(item))
        {
            foreach (var target in Deep(grids).SelectMany(g => g.Items.ToList()).Where(t => !Il2.Same(t, item) && t.TemplateId == item.TemplateId && t.StackObjectsCount < t.StackMaxSize && !DontTouch(t)).ToList())
            {
                if (item.CurrentAddress == null || item.StackObjectsCount <= 0)
                {
                    return true;
                }

                ToolMerge(item, target);
            }

            if (item.CurrentAddress == null || item.StackObjectsCount <= 0)
            {
                return true;
            }
        }

        foreach (var grid in grids)
        {
            var to = grid.FindLocationForItem(item);
            if (to != null && ToolMove(item, to))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The frame of every tool: one at a time, never on the worn gear in the main menu, the stash sent and the changed places drawn afterwards.</summary>
    private static async Task<bool> ToolJob(string what, CompoundItem box, Func<string> job)
    {
        if (_busy)
        {
            NotificationGate.Warn("One moment, saving.");
            return false;
        }

        if (DontTouch(box))
        {
            NotificationGate.Warn(box.ShortName.Localized() + " is marked don't touch.");
            return false;
        }

        if (_menuController != null && WorldOf(box) == ToolWorld.Gear)
        {
            NotificationGate.Warn("Gear can only be moved while you are in the world.");
            return false;
        }

        CloseMenu();
        _busy = true;
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var said = job();
            Plugin.Log("TEST container tools: " + what + " " + box.ShortName.Localized() + " (" + WorldOf(box) + "): " + said + " in " + watch.ElapsedMilliseconds + " ms - ok.");
            NotificationGate.Message(box.ShortName.Localized() + ": " + said + ".");
            await SyncStash();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Container tools: " + what + " " + box.ShortName.Localized() + ": " + e);
            return false;
        }
        finally
        {
            _busy = false;
            RedrawItems();
        }
    }

    /// <summary>MERGE: the stacks of each kind inside are joined, the fullest first.</summary>
    private static Task<bool> MergeIn(CompoundItem box) => ToolJob("merge", box, () =>
    {
        var merged = 0;
        foreach (var kind in Inside(box).Where(i => Stacks(i) && Movable(i)).GroupBy(i => i.TemplateId.ToString()).Where(g => g.Count() > 1))
        {
            var stacks = kind.OrderByDescending(i => i.StackObjectsCount).ToList();
            for (var t = 0; t < stacks.Count; t++)
            {
                var target = stacks[t];
                if (target.CurrentAddress == null || target.StackObjectsCount <= 0)
                {
                    continue;
                }

                for (var s = stacks.Count - 1; s > t && target.StackObjectsCount < target.StackMaxSize; s--)
                {
                    var source = stacks[s];
                    if (source.CurrentAddress != null && source.StackObjectsCount > 0 && ToolMerge(source, target))
                    {
                        merged++;
                    }
                }
            }
        }

        // food, drinks, meds and fuel (author 2026-12-13: two drinks in the backpack were "nothing to merge"): the uses of the emptier ones go into the fullest of the kind
        var usesMerged = 0;
        foreach (var kind in Inside(box).Where(i => !Stacks(i) && Movable(i) && UsesOf(i, out _, out _)).GroupBy(i => FuelTanks.Contains(i.TemplateId.ToString()) ? "fuel" : i.TemplateId.ToString()).Where(g => g.Count() > 1))
        {
            float Left(Item i) => UsesOf(i, out var g, out _) ? g() : 0f;
            var all = kind.OrderByDescending(Left).ToList();
            for (var t = 0; t < all.Count; t++)
            {
                for (var s = all.Count - 1; s > t; s--)
                {
                    if (all[s].CurrentAddress != null && Left(all[s]) > 0.001f && UsesInto(all[s], all[t]) > 0.001f)
                    {
                        usesMerged++;
                    }
                }
            }
        }

        return merged + usesMerged == 0 ? "nothing to merge" : string.Join(", ", new[] { merged > 0 ? merged + " stack(s) merged" : null, usesMerged > 0 ? usesMerged + " food, drink or med(s) put together" : null }.Where(x => x != null));
    });

    /// <summary>The order of SORT: weapons and gear, then magazines, ammunition, grenades, medicine, food, keys, money, the rest; the same kind together, the fullest stack first, the big ones first.</summary>
    private static int ToolRank(Item item)
    {
        if (item is Weapon) return 0;
        if (item is CompoundItem c && c.Grids != null && c.Grids.Length > 0) return 1;
        if (item is Magazine) return 2;
        if (item is Ammo || item is AmmoBox) return 3;
        if (item is ThrowWeap) return 4;
        if (item is Meds) return 5;
        if (item is FoodDrink) return 6;
        if (Keyring.KeyOf(item) != null) return 7;
        if (MoneyTpl.Contains(item.TemplateId.ToString())) return 8;
        return 9;
    }

    /// <summary>SORT: the game's own sorting where it can (your gear, a body in the world), otherwise ordered here and moved place by place.</summary>
    private static Task<bool> SortIn(CompoundItem box) => ToolJob("sort", box, () =>
    {
        var items = Inside(box);
        if (items.All(Movable) && ControllerFor(box, null) is InventoryController own && WorldOf(box) != ToolWorld.Stash && WorldOf(box) != ToolWorld.Rent)
        {
            try
            {
                if (ItemManipulator.Sort(box, own, true).Succeeded && ItemMove.ApplyNow(ItemManipulator.Sort(box, own, false), own, "Container tools: sort " + box.ShortName.Localized(), out _))
                {
                    return items.Count + " item(s) sorted (the game's sorting)";
                }
            }
            catch (Exception e)
            {
                Plugin.Log("Container tools: the game's sorting of " + box.ShortName.Localized() + " did not work (" + e.Message + "), sorted here.");
            }
        }

        return SortHere(box, items);
    });

    /// <summary>The plan: every grid of the container filled from the top left in the order of ToolRank; the fixed items stay. Then the moves, a blocking one parked where no planned place is.</summary>
    private static string SortHere(CompoundItem box, List<Item> items)
    {
        var grids = box.Grids.ToList();
        var taken = grids.Select(g => new bool[g.GridWidth, g.GridHeight]).ToList();
        bool Free(int gi, int x, int y, int w, int h)
        {
            if (x + w > grids[gi].GridWidth || y + h > grids[gi].GridHeight)
            {
                return false;
            }

            for (var i = x; i < x + w; i++)
            {
                for (var j = y; j < y + h; j++)
                {
                    if (taken[gi][i, j])
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        void Take(int gi, int x, int y, int w, int h)
        {
            for (var i = x; i < x + w; i++)
            {
                for (var j = y; j < y + h; j++)
                {
                    taken[gi][i, j] = true;
                }
            }
        }

        (int W, int H) SizeAt(Item item, bool vertical)
        {
            var size = item.CalculateCellSize();
            return vertical ? (size.Y, size.X) : (size.X, size.Y);
        }

        // the fixed ones (don't touch, pinned ...) keep their cells
        foreach (var item in items.Where(i => !Movable(i)))
        {
            if (item.CurrentAddress is GridItemAddress at)
            {
                var gi = grids.FindIndex(g => Il2.Same(g, at.Grid));
                var (w, h) = SizeAt(item, at.LocationInGrid.r == ItemRotation.Vertical);
                if (gi >= 0)
                {
                    Take(gi, at.LocationInGrid.x, at.LocationInGrid.y, Math.Min(w, grids[gi].GridWidth - at.LocationInGrid.x), Math.Min(h, grids[gi].GridHeight - at.LocationInGrid.y));
                }
            }
        }

        var order = items.Where(Movable).OrderBy(ToolRank).ThenBy(i => i.TemplateId.ToString(), StringComparer.Ordinal).ThenByDescending(i => i.StackObjectsCount)
            .ThenByDescending(i => { var s = i.CalculateCellSize(); return s.X * s.Y; }).ToList();
        var plan = new Dictionary<string, (int Grid, int X, int Y, bool Vertical)>();
        foreach (var item in order)
        {
            var placed = false;
            for (var gi = 0; gi < grids.Count && !placed; gi++)
            {
                for (var y = 0; y < grids[gi].GridHeight && !placed; y++)
                {
                    for (var x = 0; x < grids[gi].GridWidth && !placed; x++)
                    {
                        foreach (var vertical in new[] { false, true })
                        {
                            var (w, h) = SizeAt(item, vertical);
                            if (vertical && w == h)
                            {
                                continue;
                            }

                            if (Free(gi, x, y, w, h))
                            {
                                Take(gi, x, y, w, h);
                                plan[item.Id] = (gi, x, y, vertical);
                                placed = true;
                                break;
                            }
                        }
                    }
                }
            }

            if (!placed)
            {
                return "it does not fit sorted (" + order.Count + " item(s)), nothing moved";
            }
        }

        bool AtPlace(Item item)
        {
            var p = plan[item.Id];
            return item.CurrentAddress is GridItemAddress at && Il2.Same(at.Grid, grids[p.Grid]) && at.LocationInGrid.x == p.X && at.LocationInGrid.y == p.Y
                   && (at.LocationInGrid.r == ItemRotation.Vertical) == p.Vertical;
        }

        ItemAddress Target(Item item)
        {
            var p = plan[item.Id];
            return grids[p.Grid].CreateItemAddress(new LocationInGrid(p.X, p.Y, p.Vertical ? ItemRotation.Vertical : ItemRotation.Horizontal));
        }

        var moved = 0;
        var parked = 0;
        for (var pass = 0; pass < order.Count * 3 + 3; pass++)
        {
            var pending = order.Where(i => !AtPlace(i)).ToList();
            if (pending.Count == 0)
            {
                break;
            }

            var progress = false;
            foreach (var item in pending)
            {
                if (ToolMove(item, Target(item)))
                {
                    moved++;
                    progress = true;
                }
            }

            if (progress)
            {
                continue;
            }

            // nothing could go to its place: one that is in the way goes to a cell no planned place uses (inside), or out to the grids around for a moment
            var wanted = grids.Select(g => new bool[g.GridWidth, g.GridHeight]).ToList();
            foreach (var item in pending)
            {
                var p = plan[item.Id];
                var (w, h) = SizeAt(item, p.Vertical);
                for (var i = p.X; i < p.X + w; i++)
                {
                    for (var j = p.Y; j < p.Y + h; j++)
                    {
                        wanted[p.Grid][i, j] = true;
                    }
                }
            }

            var moverParked = false;
            foreach (var blocker in pending)
            {
                for (var gi = 0; gi < grids.Count && !moverParked; gi++)
                {
                    for (var y = 0; y < grids[gi].GridHeight && !moverParked; y++)
                    {
                        for (var x = 0; x < grids[gi].GridWidth && !moverParked; x++)
                        {
                            var (w, h) = SizeAt(blocker, false);
                            if (x + w > grids[gi].GridWidth || y + h > grids[gi].GridHeight)
                            {
                                continue;
                            }

                            var clear = true;
                            for (var i = x; i < x + w && clear; i++)
                            {
                                for (var j = y; j < y + h && clear; j++)
                                {
                                    clear = !wanted[gi][i, j];
                                }
                            }

                            if (clear && ToolMove(blocker, grids[gi].CreateItemAddress(new LocationInGrid(x, y, ItemRotation.Horizontal))))
                            {
                                moverParked = true;
                            }
                        }
                    }
                }

                if (!moverParked)
                {
                    foreach (var outside in AroundGrids(box, true))
                    {
                        var to = outside.FindLocationForItem(blocker);
                        if (to != null && ToolMove(blocker, to))
                        {
                            moverParked = true;
                            break;
                        }
                    }
                }

                if (moverParked)
                {
                    parked++;
                    break;
                }
            }

            if (!moverParked)
            {
                break;
            }
        }

        var left = order.Count(i => !AtPlace(i));
        return left == 0 ? order.Count + " item(s) sorted (" + moved + " move(s), " + parked + " parked for a moment)" : "partly sorted, " + left + " item(s) could not go to their place";
    }

    /// <summary>PULL: the kinds that are in it (an empty one: ammunition and money) come out of the containers around it, onto its stacks first.</summary>
    private static Task<bool> PullInto(CompoundItem box) => ToolJob("pull", box, () =>
    {
        var kinds = new HashSet<string>(Inside(box).Select(i => i.TemplateId.ToString()));
        if (kinds.Count == 0)
        {
            return "it is empty: PULL takes only the kinds that are in it";
        }

        var sources = AroundGrids(box, false).SelectMany(g => g.Items.ToList())
            .Where(i => kinds.Contains(i.TemplateId.ToString()) && Movable(i) && i.CurrentAddress is GridItemAddress && !Il2.Same(i, box) && !LiesIn(i, box) && !LiesIn(box, i) && !InHands(i)).ToList();
        if (sources.Count == 0)
        {
            return "nothing of its kinds found around it";
        }

        var into = box.Grids.ToList();
        var got = 0;
        foreach (var item in sources)
        {
            if (ToolPut(item, into))
            {
                got++;
            }
        }

        return got == 0 ? "no room for " + sources.Count + " item(s) found" : got + " of " + sources.Count + " item(s) pulled in";
    });

    /// <summary>SPILL: what is in it goes into the containers around it (the stash: the stash, a body: your gear); what finds no room stays.</summary>
    private static Task<bool> SpillOut(CompoundItem box) => ToolJob("spill", box, () =>
    {
        var targets = AroundGrids(box, true);
        if (targets.Count == 0)
        {
            return "there is no other container to put it in";
        }

        var items = Inside(box).Where(Movable).ToList();
        var gone = 0;
        foreach (var item in items)
        {
            if (ToolPut(item, targets))
            {
                gone++;
            }
        }

        var left = Inside(box).Count;
        return gone + " item(s) moved out" + (left == 0 ? ", it is empty" : ", " + left + " stay (no room)");
    });
}
