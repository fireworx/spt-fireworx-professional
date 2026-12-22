using System;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// In the hideout zone the key that opens the inventory (Tab) shows the stash next to the gear, in the right column (decided by the author
/// 2026-11-23). The raid's inventory screen takes one extra container there (the stash goes into the right column). The stash is the one of <see cref="StashScreen"/> (loaded from the server, only changes are sent back).
/// Whether the player stands in the zone is asked when the key is pressed (<see cref="ZoneService.PlayerInHideoutZone"/>).
/// </summary>
internal class InventoryStashPatch : ModulePatch
{
    private static bool _bypass, _opening;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(EftGamePlayerOwner), "ShowInventoryScreen");
    }

    [PatchPrefix]
    private static bool Prefix(EftGamePlayerOwner __instance, Il2CppSystem.Action exitAction, CompoundItem lootItem, EInventoryTab tab)
    {
        if (_bypass)
        {
            return true;
        }

        // the setting switches the window in a raid off (the game's own screens)
        if (!VStash.RaidWindowOn && !VStash.IsOpen)
        {
            return true;
        }

        // our own window is open (or opening): a second key press opens nothing
        if (VStash.IsOpen)
        {
            return false;
        }

        // a body or a container that is searched (not the screens of the stash and of the rented stash, which pass a container too): our window shows it on the right
        if (lootItem != null && !StashScreen.Active && !RentStashScreen.Active && GamePlayerOwner.MyPlayer != null && !_opening)
        {
            var modding = LooseModdingPatch.TakeRequest(lootItem);
            VStash.OpenRaid(exitAction, lootItem);
            if (modding)
            {
                VStash.InspectOwn(lootItem); // "Modding" of a loose item: its inspect window (plates, parts), "Search" shows what is in it (author 2026-12-12)
                Plugin.Log("TEST loose item modding: " + lootItem.ShortName.Localized() + " opened in the inspect window - ok.");
            }

            return false;
        }

        // only the plain key (no container, tab unchanged); the stash screen itself and everything else that passes a container goes through
        if (lootItem != null || tab != EInventoryTab.Unchanged)
        {
            return true;
        }

        if (_opening)
        {
            return false; // the stash is being loaded: a second key press does not open a second screen
        }

        var player = GamePlayerOwner.MyPlayer;
        if (StashScreen.Active || RentStashScreen.Active || player == null)
        {
            return true;
        }

        // the place is set when a zone is entered or left (author 2026-12-13); the key only reads it
        if (Place.Current == Place.Kind.Hideout)
        {
            Plugin.Log("Inventory: place Hideout, our window shows the stash next to the gear.");
            VStash.OpenFromGame(exitAction);
            return false;
        }

        if (Place.Current == Place.Kind.Trader && Place.Traders.Count > 0)
        {
            var traders = Place.Traders;
            var trader = traders[0];
            _ = Discovery.Note(FastTravel.CurrentMap(), traders.ToList()); // a trader you stand at is known (the black board needs it)
            // at a trader our window opens on the TRADER tab (author 2026-12-02: the original screen is not wanted); the rented stash of the trader follows in that tab
            Plugin.Log("Inventory: at a trader (" + ZoneService.TraderName(trader) + "), our window opens on the TRADER tab.");
            VStash.OpenRaid(exitAction, null, VStash.ZoneTabIndex);
            return false;
        }

        // anywhere else in a raid: the inventory alone, in our window
        if (Plugin.IsInRaid())
        {
            Plugin.Log("Inventory: place " + Place.Current + ", our window shows the inventory alone.");
            VStash.OpenRaid(exitAction, null);
            return false;
        }

        return true;
    }

    private static async void Open(EftGamePlayerOwner owner, Il2CppSystem.Action exitAction, EInventoryTab tab, Func<System.Threading.Tasks.Task<bool>> show, string what)
    {
        _opening = true;
        try
        {
            Plugin.Log(what);
            if (await show())
            {
                return;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Inventory: the stash could not be shown: " + e.Message);
        }
        finally
        {
            _opening = false;
        }

        // the stash could not be shown: the normal inventory opens as the game would have done
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                exitAction?.Invoke();
                return;
            }

            _bypass = true;
            owner.ShowInventoryScreen(exitAction, player.HealthController, player.InventoryController, player.QuestController, player.AchievementsController, player.PrestigeController, null, tab);
        }
        catch (Exception e)
        {
            Plugin.LogError("Inventory: opening the normal inventory failed: " + e);
            exitAction?.Invoke();
        }
        finally
        {
            _bypass = false;
        }
    }
}
