using System;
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

namespace Professional;

/// <summary>
/// What is left of the stash window (removed 2026-11-24, the author: the stash is in the inventory; the window with its boxes, simple view and tidy up
/// is in the git history, commit 2305f59): taking items of one kind out of the stash into the carried inventory for a quest hand-over (PACK in the
/// needs overview of the pocket menu). Taking an item moves it out of the stash on the server (as mail) and it is picked up straight away.
/// </summary>
public static class StashWindow
{
    /// <summary>
    /// "Tidy up stash" (right column of the pocket menu tab, restored 2026-11-24): the server lays the loose items of the stash into the boxes (cases with
    /// every container without KEEP in its name). The inventory with the open stash is closed first (it saves what it holds), and the stash is opened again afterwards, so the
    /// open screen never shows an out of date copy.
    /// </summary>
    internal static async void TidyUp()
    {
        MessagesPanel.LockInput(true); // the click of the button must not become a shot when the inventory closes (author 2026-11-24)
        try
        {
            if (!await CloseInventory())
            {
                return;
            }

            await Tidy();
            StashScreen.Show();
            await Task.Delay(600);
        }
        finally
        {
            MessagesPanel.LockInput(false);
        }
    }

    /// <summary>"Sort stash" (right column of the pocket menu tab): like the stash outside the raid, everything is pushed up. Same way as <see cref="TidyUp"/>.</summary>
    internal static async void SortUp()
    {
        MessagesPanel.LockInput(true);
        try
        {
            if (!await CloseInventory())
            {
                return;
            }

            await Sort();
            StashScreen.Show();
            await Task.Delay(600);
        }
        finally
        {
            MessagesPanel.LockInput(false);
        }
    }

    /// <summary>Closes the inventory and waits until the stash screen has saved; false when it did not finish.</summary>
    internal static async Task<bool> CloseInventory()
    {
        var player = GamePlayerOwner.MyPlayer;
        var owner = player?.GetComponent<GamePlayerOwner>() ?? UnityEngine.Object.FindObjectOfType<GamePlayerOwner>();
        owner?.CloseInventoryIfOpen();
        for (var i = 0; i < 50 && StashScreen.Active; i++)
        {
            await Task.Delay(100);
        }

        if (StashScreen.Active)
        {
            NotificationGate.Warn("The stash is still being saved, try again in a moment.");
            return false;
        }

        return true;
    }

    internal static async Task<bool> Sort()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/stash/compact");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Sort stash failed: " + reply["Error"]);
                NotificationGate.Warn("Could not sort the stash: " + reply["Error"]);
                return false;
            }

            var moved = (int?)reply["Moved"] ?? 0;
            NotificationGate.Message(moved == 0 ? "The stash is sorted already." : moved + " items moved up.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Sort stash failed: " + e);
            NotificationGate.Warn("Could not sort the stash, see log.");
            return false;
        }
    }

    /// <summary>Asks the server to lay the loose items of the stash into the boxes.</summary>
    internal static async Task<bool> Tidy()
    {
        try
        {
            Plugin.PushRules(); // the server merges ammo up to the stack size of the setting
            var reply = await ProServer.Ask("/pro/stash/tidy");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Tidy up failed: " + reply["Error"]);
                NotificationGate.Warn("Could not tidy up: " + reply["Error"]);
                return false;
            }

            var boxes = (int?)reply["Boxes"] ?? 0;
            var moved = (int?)reply["Moved"] ?? 0;
            var stayed = (int?)reply["Stayed"] ?? 0;
            var folded = (int?)reply["Folded"] ?? 0;
            var foldNote = folded > 0 ? " " + folded + " folded." : "";
            var merged = (int?)reply["Merged"] ?? 0;
            foldNote += merged > 0 ? " " + merged + " stacked onto others." : "";
            NotificationGate.Message(boxes == 0
                ? "No containers found in the stash." + foldNote
                : moved + " items went into the boxes, " + stayed + " stayed in the stash." + foldNote);
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Tidy up failed: " + e);
            NotificationGate.Warn("Could not tidy up, see log.");
            return false;
        }
    }

    /// <summary>Takes items of one kind out of the stash into the carried inventory until at least this many are carried over (a quest hand-over).</summary>
    internal static Task<bool> Pack(string tpl, int missing, string name) => Pack(new[] { tpl }, missing, name);

    /// <summary>Packs what is missing of any of these kinds (a quest that takes any of 18 kinds of paper, author 2026-12-12: no PACK for them).</summary>
    internal static async Task<bool> Pack(IEnumerable<string> tpls, int missing, string name)
    {
        var kinds = new HashSet<string>(tpls);
        try
        {
            var reply = await ProServer.Ask("/pro/stash/list");
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Could not read the stash.");
                return false;
            }

            var entries = (reply["Items"] as JArray ?? new JArray()).Where(e => kinds.Contains((string)e["Tpl"])).OrderBy(e => (int)e["Inside"]).ToList();
            var got = 0;
            var taken = 0;
            foreach (var entry in entries)
            {
                if (got >= missing)
                {
                    break;
                }

                if (!await Take((string)entry["Id"], name, true, Math.Max(1, missing - got)))
                {
                    break;
                }

                got += Math.Max(1, (int?)entry["Count"] ?? 1);
                taken++;
            }

            if (taken > 0)
            {
                NotificationGate.Message("Packed " + got + " x " + name + ".");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Packing from the stash failed: " + e);
            NotificationGate.Warn("Could not pack the item, see log.");
        }

        return false;
    }

    internal static Task<bool> TakeOne(string id, string name, bool quiet = false) => Take(id, name, quiet);

    private static async Task<bool> Take(string id, string name, bool quiet = false, int count = 0)
    {
        var guarded = false;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return false;
            }

            var body = JsonConvert.SerializeObject(new { Id = id, Count = count });
            var reply = await ProServer.Ask("/pro/stash/take", body);
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Taking " + name + " from the stash failed: " + reply["Error"]);
                NotificationGate.Warn("Could not take " + name + ": " + reply["Error"]);
                return false;
            }

            var flat = reply["Items"].ToString().ParseJsonTo<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<FlatItem>>();
            var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(flat, true);
            if (tree.Items == null || !tree.Items.TryGetValue(id, out var root) || root == null)
            {
                Plugin.LogError("Stash item " + id + " did not come back as an item tree.");
                NotificationGate.Warn("Could not take " + name + ", see log.");
                return false;
            }

            StatsGuard.Begin(player.Profile);
            guarded = true;
            if (!await LocalTrade.Give(player, root))
            {
                NotificationGate.Warn("No room for " + name + ". It stays in the stash.");
                return false;
            }

            StatsGuard.Revert();
            var removed = await ProServer.Ask("/pro/stash/remove", body);
            Plugin.Trace("Stash take " + name + " (" + id + "): into the inventory, removed from the stash = " + ((bool?)removed["Ok"] ?? false));
            if (!((bool?)removed["Ok"] ?? false))
            {
                Plugin.LogError("Removing " + name + " from the stash failed: " + removed["Error"] + " (it is in the inventory and still in the stash)");
            }

            if (!quiet)
            {
                NotificationGate.Message("Took " + name + ".");
            }

            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Taking from the stash failed: " + e);
            NotificationGate.Warn("Could not take the item, see log.");
            return false;
        }
        finally
        {
            if (guarded)
            {
                StatsGuard.Revert();
                StatsGuard.End();
            }
        }
    }
}
