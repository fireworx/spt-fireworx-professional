using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The search of a body or a container in the window (author 2026-12-05): as in the game the items are unknown ("?") until they are searched, one after another, with the search of the game itself, so the setting
/// Search Time, the skills and the Search experience apply. The stash and the traders stay as they are (everything is known there).
/// </summary>
public static partial class VStash
{
    /// <summary>What is looted has to be searched.</summary>
    // the search operation of the game always runs, also at 0 % (2026-12-08: without it the content of a container counts as not existing, every move failed with UnknownItemError)
    internal static bool Searching => _mode == Mode.Loot && _loot != null && _canvas != null && Plugin.IsInRaid()
                                      && !SeenStore.Has("searched:" + _loot.Id); // searched to the end once: it is not searched again, also in a later raid (author 2026-12-05)

    private static SearchableItem _searchingNow;
    private static float _searchAt;
    private static int _unknownShown = -1;

    private static IPlayerSearchController Search => GamePlayerOwner.MyPlayer?.InventoryController?.SearchController as IPlayerSearchController;

    private static void SearchTick()
    {
        if (!Searching)
        {
            StopSearch();
            _unknownShown = -1;
            return;
        }

        if (Time.unscaledTime < _searchAt)
        {
            return;
        }

        _searchAt = Time.unscaledTime + 0.25f;
        try
        {
            var search = Search;
            if (search == null)
            {
                return;
            }

            // the loot itself, the containers worn by a body and the cases opened in a window
            var targets = new List<SearchableItem>();
            if (_loot is SearchableItem whole)
            {
                targets.Add(whole);
            }

            if (_loot is InventoryEquipment body)
            {
                // also what cannot be taken from the body (the pockets): SPT 5.0 refuses every item of an unsearched container (UnknownItemError, a grenade in the pockets)
                targets.AddRange(body.Slots.Select(s => s.ContainedItem).OfType<SearchableItem>());
            }

            targets.AddRange(OpenBoxes.Select(id => Items.TryGetValue(id, out var box) ? box : null).OfType<SearchableItem>().Where(InLoot));

            var unknown = targets.Sum(t => t.Grids.SelectMany(g => g.Items).Count(i => !search.IsItemKnown(i)));
            if (unknown != _unknownShown)
            {
                DiscoverKnown(search);
                if (_unknownShown >= 0)
                {
                    RedrawItems();
                }

                _unknownShown = unknown;
            }

            bool Open(SearchableItem t) => !search.IsSearched(t) || search.ContainsUnknownItems(t);
            if (_searchingNow != null && targets.Contains(_searchingNow) && Open(_searchingNow))
            {
                return;
            }

            var next = targets.FirstOrDefault(Open);
            if (next == null && targets.Count > 0)
            {
                _searchingNow = null;
                DiscoverKnown(search);
                SeenStore.Add("searched:" + _loot.Id);
                Plugin.Log("TEST loot search: " + _loot.ShortName.Localized() + " is searched to the end, it stays so - ok.");
                RedrawItems();
                return;
            }

            if (next != null && !Il2.Same(next, _searchingNow) && search.CanStartNewSearchOperation())
            {
                _searchingNow = next;
                search.SearchContents(next);
                Plugin.Log("TEST loot search: searching " + next.ShortName.Localized() + ", " + next.Grids.Sum(g => g.Items.Count()) + " item(s).");
            }
        }
        catch (Exception e)
        {
            _searchAt = Time.unscaledTime + 10f;
            Plugin.LogError("Virtual stash: the search failed: " + e);
        }
    }

    /// <summary>
    /// SPT 5.0: the search of the game makes the found items known, but the items in the gear of a body (grenades in a rig) stay undiscovered, and every move of them
    /// fails with UnknownItemError. Every known item of the loot is discovered as well.
    /// </summary>
    private static void DiscoverKnown(IPlayerSearchController search)
    {
        try
        {
            var active = (search as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<ActiveSearchController>();
            if (active == null || _loot == null)
            {
                return;
            }

            foreach (var item in _loot.GetAllItems().ToArray())
            {
                if (!Il2.Same(item, _loot) && search.IsItemKnown(item))
                {
                    active.DiscoverItem(item);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Discover known loot: " + e.Message);
        }
    }

    private static void StopSearch()
    {
        if (_searchingNow == null)
        {
            return;
        }

        try
        {
            Search?.StopSearching(_searchingNow.Id);
        }
        catch (Exception e)
        {
            Plugin.Trace("Stopping the search: " + e.Message);
        }

        _searchingNow = null;
    }

    private static bool Unsearched(Item item) => Searching && item.CurrentAddress is GridItemAddress && InLoot(item) && !InLockedPiece(item) && Search?.IsItemKnown(item) == false;

    /// <summary>The item, or a container it lies in, cannot be taken from the body (a locked slot).</summary>
    private static bool InLockedPiece(Item item)
    {
        var current = item;
        for (var steps = 0; current != null && !Il2.Same(current, _loot) && steps < 20; steps++)
        {
            if (Unlootable(current))
            {
                return true;
            }

            current = current.CurrentAddress?.Container?.ParentItem;
        }

        return false;
    }

    /// <summary>An item that is not searched yet: its place with a question mark, nothing can be done with it.</summary>
    private static void DrawUnknown(VStashBlock block, Item item, int x, int y, bool rotated)
    {
        var cells = item.CalculateCellSize();
        var w = rotated ? cells.Y : cells.X;
        var h = rotated ? cells.X : cells.Y;
        var box = MessagesPanel.Node(block.transform, "unknown");
        box.anchorMin = box.anchorMax = box.pivot = new Vector2(0f, 1f);
        box.anchoredPosition = new Vector2(x * CellSize + 1f, -(y * CellSize + 1f));
        box.sizeDelta = new Vector2(w * CellSize - 2f, h * CellSize - 2f);
        box.gameObject.AddComponent<Image>().color = new Color32(70, 40, 38, 255);
        var text = Ui.Overlay(box, "question", "?", 22f, MessagesPanel.Dim, TextAlignmentOptions.Center);
    }
}
