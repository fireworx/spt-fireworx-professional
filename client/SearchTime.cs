using System;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// SPT 5.0: the patches on the two waits of the search do not take, IL2CPP has made them part of the state machine of the search (the log says so: "is inlined ... Calls from those skip this patch").
/// The setting Search Time is kept here instead, in the window of the add-on: 0 = everything in the container is known at once, 1 to 99 = the unknown items show one by one, the first after 2 s and then
/// every 1 to 2 s, scaled by the percent (the original times); 100 = the game's own search is left alone.
/// </summary>
internal static class SearchPace
{
    private static CompoundItem _loot;
    private static bool _active;
    private static float _next;

    /// <summary>
    /// Everything the player carries is known and discovered (author 2026-12-08): items taken before the discover fix, or put in by the add-on, were still unknown in the gear,
    /// and a move of them failed with UnknownItemError.
    /// </summary>
    internal static void DiscoverCarried()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var search = player?.InventoryController?.SearchController as IPlayerSearchController;
            var active = (search as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<ActiveSearchController>();
            var equipment = player?.Profile?.Inventory?.Equipment;
            if (search == null || active == null || equipment == null)
            {
                return;
            }

            var fixedCount = 0;
            foreach (var item in equipment.GetAllItems().ToArray())
            {
                if (Il2.Same(item, equipment))
                {
                    continue;
                }

                if (!search.IsItemKnown(item))
                {
                    search.SetItemAsKnown(item, false);
                    fixedCount++;
                }

                active.DiscoverItem(item);
            }

            if (fixedCount > 0)
            {
                Plugin.Log("TEST carried items: " + fixedCount + " unknown item(s) in the gear are known now - ok.");
                VStash.RedrawSoon();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Carried items could not be discovered: " + e.Message);
        }
    }

    /// <summary>
    /// SPT 5.0: before the player's controller works on an item (from a body, a container, the virtual stash) the item and what it holds are known and discovered by the
    /// player's search, or the game refuses it (UnknownItemError, ItemState NonExistent).
    /// </summary>
    internal static void Prime(Item item)
    {
        try
        {
            if (item == null || !Plugin.IsInRaid())
            {
                return;
            }

            var search = GamePlayerOwner.MyPlayer?.InventoryController?.SearchController as IPlayerSearchController;
            var active = (search as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<ActiveSearchController>();
            if (search == null || active == null)
            {
                return;
            }

            foreach (var part in item.GetAllItems().ToArray())
            {
                if (!search.IsItemKnown(part))
                {
                    search.SetItemAsKnown(part, false); // only unknown ones: a known item gives "Item is already found" in the game's log
                }

                active.DiscoverItem(part);
                if (part is SearchableItem inner)
                {
                    MarkSearched(active, inner);
                }
            }

            // the containers it lies in count as searched (the item is shown, so it was found): a body searched in an earlier session kept its pockets unsearched
            var parent = item.CurrentAddress?.Container?.ParentItem;
            for (var steps = 0; parent != null && steps < 12; steps++)
            {
                if (parent is SearchableItem box)
                {
                    MarkSearched(active, box);
                }

                parent = parent.CurrentAddress?.Container?.ParentItem;
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Prime item: " + e.Message);
        }
    }

    /// <summary>A container counts as searched for the player (the list of searched containers of the game's search controller).</summary>
    internal static void MarkSearched(ActiveSearchController active, SearchableItem box)
    {
        var searched = active?._searchedItems;
        if (searched != null && box != null && !searched.Contains(box))
        {
            searched.Add(box);
        }
    }

    /// <summary>Search time 0 %: every container of the loot counts as searched and everything in it is known and discovered at once, without the game's search operation.</summary>
    internal static int SearchAllNow(CompoundItem loot)
    {
        var search = GamePlayerOwner.MyPlayer?.InventoryController?.SearchController as IPlayerSearchController;
        var active = (search as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<ActiveSearchController>();
        if (search == null || active == null || loot == null)
        {
            return 0;
        }

        var boxes = 0;
        foreach (var part in loot.GetAllItems().ToArray())
        {
            if (part is SearchableItem box)
            {
                MarkSearched(active, box);
                boxes++;
            }

            if (!Il2.Same(part, loot))
            {
                if (!search.IsItemKnown(part))
                {
                    search.SetItemAsKnown(part, false); // only unknown ones: a known item gives "Item is already found" in the game's log
                }

                active.DiscoverItem(part);
            }
        }

        return boxes;
    }

    /// <summary>What the player's search thinks of an item (for the log when a move is refused).</summary>
    internal static string State(Item item)
    {
        try
        {
            var search = GamePlayerOwner.MyPlayer?.InventoryController?.SearchController as IPlayerSearchController;
            var active = (search as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<ActiveSearchController>();
            if (search == null || item == null)
            {
                return "no search";
            }

            var parent = item.CurrentAddress?.Container?.ParentItem;
            return "known=" + search.IsItemKnown(item) + ", discovered=" + (active?._discoveredItems?.Contains(item).ToString() ?? "?")
                   + ", observer=" + active?.GetObserverItemState(item, item.CurrentAddress) + ", in " + (parent?.ShortName.Localized() ?? "?")
                   + (parent is SearchableItem box ? " (searched=" + search.IsSearched(box) + ")" : "");
        }
        catch (Exception e)
        {
            return "state unknown: " + e.Message;
        }
    }

    internal static void Start(CompoundItem loot)
    {
        DiscoverCarried();
        _active = false;
        var percent = Plugin.SearchTimePercent;
        if (loot == null || percent >= 100 && !SeenStore.Has("searched:" + loot.Id))
        {
            return;
        }

        _loot = loot;
        if (loot != null && SeenStore.Has("searched:" + loot.Id))
        {
            // searched in an earlier raid (it is not searched again): the items are shown, but the controller of this raid has to know and discover them and count its containers as searched, or every move fails (UnknownItemError)
            SearchAllNow(loot);
            Reveal(all: true);
            return;
        }

        if (percent <= 0)
        {
            var boxes = SearchAllNow(loot);
            Reveal(all: true);
            Plugin.Log("TEST search time: 0 % - " + boxes + " container(s) of " + loot.ShortName.Localized() + " count as searched at once - ok.");
            VStash.RedrawSoon();
            return;
        }

        _active = true;
        _next = UnityEngine.Time.unscaledTime + 2f * percent / 100f;
    }

    internal static void Tick()
    {
        if (!_active || UnityEngine.Time.unscaledTime < _next)
        {
            return;
        }

        if (!VStash.IsOpen || _loot == null)
        {
            _active = false;
            return;
        }

        _next = UnityEngine.Time.unscaledTime + UnityEngine.Random.Range(1, 3) * Plugin.SearchTimePercent / 100f;
        Reveal(all: false);
    }

    private static void Reveal(bool all)
    {
        try
        {
            var search = GamePlayerOwner.MyPlayer?.InventoryController?.SearchController as IPlayerSearchController;
            if (search == null)
            {
                _active = false;
                return;
            }

            // SPT 5.0: the controller keeps known and discovered items apart; an item that is only known shows in the window but cannot be touched
            // ((UnknownItemError) "ItemState: NonExistent" on every move). The game's search discovers each found item, so the reveal does the same.
            var active = (GamePlayerOwner.MyPlayer?.InventoryController?.SearchController as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<ActiveSearchController>();

            var shown = 0;
            foreach (var item in _loot.GetAllItems().ToArray())
            {
                if (all && active != null && !Il2.Same(item, _loot))
                {
                    active.DiscoverItem(item); // also the ones that are known already (a container searched in an earlier raid)
                }

                if (!search.IsItemKnown(item))
                {
                    search.SetItemAsKnown(item, true);
                    active?.DiscoverItem(item);
                    // the item is also examined (its name and values are known, like after looking at it in the encyclopedia of the profile)
                    var profile = GamePlayerOwner.MyPlayer?.Profile;
                    if (profile != null && !profile.Examined(item))
                    {
                        profile.LearnInEncyclopedia(item.TemplateId);
                    }

                    shown++;
                    if (!all)
                    {
                        break;
                    }
                }
            }

            if (shown == 0)
            {
                _active = false;
                return;
            }

            VStash.RedrawSoon();
            if (all)
            {
                Plugin.Log("TEST search time: 0 % - " + shown + " item(s) of the container are known at once - ok.");
            }
        }
        catch (Exception e)
        {
            _active = false;
            Plugin.LogError("Search pace: " + e.Message);
        }
    }
}
