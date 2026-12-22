using System;
using System.Reflection;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// Placing a quest item uses up ONE piece of a stack (author 2026-11-28: "Farming - Part 1" asks for the toolset at two places; a barter had brought them as one item with the number 2, and the
/// placing took the whole item). The game's action of the objective (LeaveItemAtLocation) removes the whole item with
/// <c>ItemManipulator.Remove</c>; for a stack the same is done here with one piece taken out (<see cref="LocalTrade.Take"/> splits it). In 5.0 the action is the lambda
/// <c>EFT.InteractionContextHelper+__c__DisplayClass8_0._GetAvailableActions_b__2(bool)</c>, which holds the same state (owner, resultItem, itemTrigger).
/// The idea and the place are from the mod BarterItemsStacks by slpf (PlaceItemTriggerPatch).
/// </summary>
internal sealed class PlaceOneFromStackPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        var type = AccessTools.TypeByName("EFT.InteractionContextHelper+__c__DisplayClass8_0");
        return type == null ? null : AccessTools.Method(type, "_GetAvailableActions_b__2", new[] { typeof(bool) });
    }

    [PatchPrefix]
    private static bool Prefix(EFT.InteractionContextHelper.__c__DisplayClass8_0 __instance, bool successful)
    {
        try
        {
            var item = __instance.resultItem;
            var owner = __instance.owner;
            var trigger = __instance.itemTrigger;
            if (item == null || owner == null || trigger == null || item.StackObjectsCount <= 1)
            {
                return true; // one piece: the game does it as it is
            }

            owner.Player.PlantItemNetwork(item.TemplateId, trigger.Id, successful);
            owner.CloseObjectivesPanel();
            if (successful)
            {
                TakeOne(owner, item);
            }

            return false;
        }
        catch (Exception e)
        {
            Plugin.Trace("Place one from stack: " + e.Message);
            return true;
        }
    }

    private static async void TakeOne(GamePlayerOwner owner, Item item)
    {
        try
        {
            var before = item.StackObjectsCount;
            if (await LocalTrade.TakeForServer(owner.Player, item, 1))
            {
                owner.ClearInteractionState();
                Plugin.Log("TEST place one: " + item.ShortName.Localized() + ", one piece used up, " + (before - 1) + " left in the stack - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Place one from stack: " + e);
        }
    }
}
