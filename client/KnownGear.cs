using System;
using System.Linq;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// Everything the player carries counts as known (author 2026-11-25: small fuel tanks and a rifle magazine in the pack showed as "unsearched"): the items that came into the
/// inventory by a way that does not tell the search controller of the player (hand-ins, returns, stack splits of this add-on) are entered as known, otherwise the pack shows them
/// with the dark "unsearched" background. Items of containers that are not carried (bodies, loot) are not touched.
/// </summary>
internal static class KnownGear
{
    private static float _next;
    private static int _total;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 1f;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null || !Plugin.IsInRaid())
            {
                return;
            }

            var search = player.InventoryController?.SearchController as IPlayerSearchController;
            var items = player.Profile?.Inventory?.Equipment?.GetAllItems();
            if (search == null || items == null)
            {
                return;
            }

            var fixedNow = 0;
            foreach (var item in items.ToArray())
            {
                if (!search.IsItemKnown(item))
                {
                    search.SetItemAsKnown(item, true);
                    fixedNow++;
                }
            }

            if (fixedNow > 0)
            {
                _total += fixedNow;
                Plugin.Log("TEST known gear: " + fixedNow + " carried item(s) were not known to the search controller, entered as known (" + _total + " in all) - ok.");
            }
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 30f;
            Plugin.LogError("Known gear: " + e.Message);
        }
    }
}
