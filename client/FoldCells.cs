using System;
using System.Reflection;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// The cells a folded bag, vest or headset takes (author 2026-12-05: the tile had the new size but the cells stayed taken): the game changes the cells of the grid after folding only for weapons and their parts
/// (Resize_Helper walks weapons and mods), so for our own foldables it is done here, and a bag that would not fit unfolded is not unfolded.
/// </summary>
internal class FoldCellsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemManipulator), "Fold", new[] { typeof(FoldableComponent), typeof(bool), typeof(bool) });

    [PatchPrefix]
    private static void Prefix(FoldableComponent foldable, out IntVec2 __state)
    {
        __state = foldable?.Item != null ? foldable.Item.CalculateCellSize() : default;
    }

    [PatchPostfix]
    private static void Postfix(FoldableComponent foldable, bool folded, bool simulate, IntVec2 __state, ref Diz.LanguageExtensions.OperationResult<FoldResult> __result)
    {
        try
        {
            var item = foldable?.Item as CompoundItem;
            if (item == null || __result.Failed || !Foldables.IsFoldableKind(item, out _) || !(item.CurrentAddress is GridItemAddress address))
            {
                return;
            }

            var after = simulate ? item.GetSizeAfterFolding(address, foldable, folded) : item.CalculateCellSize();
            var resized = address.Grid.Resize(item, __state, after, simulate);
            if (resized.Failed)
            {
                if (simulate)
                {
                    __result = resized.Error; // no room to unfold it where it lies
                }
                else
                {
                    Plugin.LogError("Fold: the cells of " + item.ShortName + " could not be changed: " + resized.Error);
                }
            }
            else if (!simulate)
            {
                Plugin.Log("TEST fold cells: " + item.TemplateId + " " + __state.X + "x" + __state.Y + " -> " + after.X + "x" + after.Y + " in the grid - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Fold cells: " + e.Message);
        }
    }
}

/// <summary>A folded bag, vest or headset takes nothing in (author 2026-12-05). What lies in it can still be taken out; the loading of saved items does not ask this (it adds without restrictions).</summary>
internal class FoldedTakesNothingPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Grid), "CheckCompatibility", new[] { typeof(Item) });

    [PatchPostfix]
    private static void Postfix(Grid __instance, ref bool __result)
    {
        if (__result && Foldables.IsFolded(__instance.ParentItem))
        {
            __result = false;
        }
    }
}

/// <summary>No free place is found in a folded one either (quick moves and looting go on to the next container).</summary>
internal class FoldedNoPlacePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Grid), "FindFreeSpace", new[] { typeof(Item) });

    [PatchPostfix]
    private static void Postfix(Grid __instance, ref LocationInGrid __result)
    {
        if (__result != null && Foldables.IsFolded(__instance.ParentItem))
        {
            __result = null;
        }
    }
}
