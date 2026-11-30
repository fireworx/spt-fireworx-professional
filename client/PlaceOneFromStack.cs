using System;
using System.Reflection;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>
/// Placing a quest item uses up ONE piece of a stack (author 2026-11-28: "Farming - Part 1" asks for the toolset at two places; a barter had brought them as one item with the number 2, and the
/// placing took the whole item). The game's action of the objective (LeaveItemAtLocation, <c>InteractionContextHelper.CG_GetAvailableActions5.method_0</c>) removes the whole item with
/// <c>ItemManipulator.Remove</c>; for a stack the same is done here with one piece taken out (<see cref="LocalTrade.Take"/> splits it). The idea and the place are from the mod
/// BarterItemsStacks by slpf (PlaceItemTriggerPatch).
/// </summary>
internal sealed class PlaceOneFromStackPatch : ModulePatch
{
    private static FieldInfo _owner, _item, _trigger;

    protected override MethodBase GetTargetMethod()
    {
        var type = AccessTools.TypeByName("EFT.InteractionContextHelper+CG_GetAvailableActions5");
        return type == null ? null : AccessTools.Method(type, "method_0");
    }

    [PatchPrefix]
    private static bool Prefix(object __instance, bool successful)
    {
        try
        {
            var type = __instance.GetType();
            _item = _item ?? type.GetField("resultItem");
            _owner = _owner ?? type.GetField("owner");
            _trigger = _trigger ?? type.GetField("itemTrigger");
            var item = _item?.GetValue(__instance) as Item;
            var owner = _owner?.GetValue(__instance) as GamePlayerOwner;
            var trigger = _trigger?.GetValue(__instance) as TriggerWithId;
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
