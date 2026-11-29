using System;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;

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
    private static bool Prefix(EftGamePlayerOwner __instance, Action exitAction, CompoundItem lootItem, EInventoryTab tab)
    {
        // only the plain key (no container, tab unchanged); the stash screen itself and everything else that passes a container goes through
        if (_bypass || lootItem != null || tab != EInventoryTab.Unchanged)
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

        if (ZoneService.PlayerInHideoutZone(player))
        {
            Open(__instance, exitAction, tab, () => StashScreen.TryShow(), "Inventory: in the hideout zone, the stash is shown next to the gear.");
            return false;
        }

        if (ZoneService.TraderZoneAt(player, out var traders))
        {
            var trader = traders[0];
            _ = Discovery.Note(FastTravel.CurrentMap(), traders.ToList()); // a trader you stand at is known (the black board needs it)
            KnownQuests.Visit(trader); // and what he offers
            Open(__instance, exitAction, tab, () => RentStashScreen.TryShow(trader), "Inventory: at a trader (" + ZoneService.TraderName(trader) + "), his rented stash is shown next to the gear.");
            return false;
        }

        return true;
    }

    private static async void Open(EftGamePlayerOwner owner, Action exitAction, EInventoryTab tab, Func<System.Threading.Tasks.Task<bool>> show, string what)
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
