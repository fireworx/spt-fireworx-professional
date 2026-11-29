using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>
/// Stacks of food and medicine (author 2026-11-29): only things that are used up in one go (no fill level) can stack. The game itself takes one piece off a stack when such a thing is used up
/// (MedEffectHelper.RemoveItem), but the stack shares one fill value, which is empty then: it is filled again for the pieces that stay.
/// </summary>
internal static class ConsumableStacks
{
    internal static readonly HashSet<string> FoodClasses = new HashSet<string> { "5448e8d04bdc2ddf718b4569", "5448e8d64bdc2dce718b4568" };                             // food, drink
    internal static readonly HashSet<string> MedClasses = new HashSet<string> { "5448f3ac4bdc2dce718b4569", "5448f3a14bdc2d27728b4569", "5448f3a64bdc2d60728b456a" };  // medical, drugs, stimulators
}

internal class StackedUsePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MedEffectHelper), nameof(MedEffectHelper.RemoveItem));

    [PatchPrefix]
    private static void Prefix(Item item, out bool __state) => __state = item != null && item.StackObjectsCount > 1;

    [PatchPostfix]
    private static void Postfix(Item item, bool __state, bool __result)
    {
        if (!__state || !__result)
        {
            return;
        }

        var food = item.GetItemComponent<FoodDrinkComponent>();
        if (food != null && food.MaxResource <= 1.01f)
        {
            food.HpPercent = food.MaxResource;
        }

        var kit = item.GetItemComponent<MedKitComponent>();
        if (kit != null && kit.MaxHpResource <= 1)
        {
            kit.HpResource = kit.MaxHpResource;
        }

        item.RaiseRefreshEvent();
        Plugin.Log("TEST stacked use: one " + item.ShortName.Localized() + " used, " + item.StackObjectsCount + " left in the stack - ok.");
    }
}
