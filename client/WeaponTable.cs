using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using JsonType;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Utils;

namespace Professional;

/// <summary>
/// What is left of the weapon table (removed 2026-11-24, the old window is in the git history, commit 9d7d34b): an empty stand-in stash for the weapon
/// builds screens outside the hideout zone, and the helper that finds the top items of a flat item list. In the hideout zone the screens get the real
/// stash (<see cref="StashScreen.OpenForParts"/>).
/// </summary>
public static class WeaponTable
{
    private const string Route = "/pro/weapontable/";

    /// <summary>The top items of a flat item list (ids) and how many items sit below each.</summary>
    internal static List<(JToken Item, int Below)> Roots(JArray flat)
    {
        var ids = new HashSet<string>(flat.Select(x => (string)x["_id"]));
        var children = flat.Where(x => !string.IsNullOrEmpty((string)x["parentId"]) && ids.Contains((string)x["parentId"]))
            .GroupBy(x => (string)x["parentId"]).ToDictionary(g => g.Key, g => g.Select(x => (string)x["_id"]).ToList());
        int Count(string id) => children.TryGetValue(id, out var list) ? list.Count + list.Sum(Count) : 0;
        return flat.Where(x => string.IsNullOrEmpty((string)x["parentId"]) || !ids.Contains((string)x["parentId"]))
            .Select(x => (x, Count((string)x["_id"]))).ToList();
    }

    /// <summary>
    /// An empty stash for the weapon builds screens outside the hideout zone ("the stash of the profile" they read; only what you carry counts there):
    /// one 10x10 grid, nothing kept on the server.
    /// </summary>
    public static Stash EmptyStash(Player player)
    {
        try
        {
            var stash = Singleton<ItemFactory>.Instance.CreateFakeStash();
            stash.Grids[0] = new CornucopiaGrid(Guid.NewGuid().ToString(), 10, 10, false, new ItemFilter[0], stash);
            new ItemController(stash, player.ProfileId, player.Profile.Nickname);
            return stash;
        }
        catch (Exception e)
        {
            Plugin.LogError("Creating the empty stand-in stash failed: " + e);
            NotificationGate.Warn("Could not open the weapon screen, see log.");
            return null;
        }
    }
}