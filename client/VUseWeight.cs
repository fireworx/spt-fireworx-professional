using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// The weight of a stack of uses (author 2026-12-13: "the weights of our merged ones are not always right"): food, drinks, meds and fuel merged above their maximum (120/40 = three)
/// weigh as many full ones as they hold, not one. The game asks Item.Weight; for the items noted here it is multiplied. The note is kept by the item's native pointer (cheap: the getter is asked
/// very often) and made new where uses change (merge, take one out, the window drawn, a raid begun).
/// </summary>
public static partial class VStash
{
    internal static readonly Dictionary<IntPtr, int> UseStackFactor = new Dictionary<IntPtr, int>();

    /// <summary>The factor of one item anew: more than one full one is noted, else it is taken off.</summary>
    internal static void NoteUseStack(Item item)
    {
        try
        {
            if (item == null)
            {
                return;
            }

            var full = FullOnes(item);
            if (full > 1)
            {
                UseStackFactor[item.Pointer] = full;
            }
            else
            {
                UseStackFactor.Remove(item.Pointer);
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Use stack weight: " + e.Message);
        }
    }

    /// <summary>All items of a root (the stash, the gear) looked at again.</summary>
    internal static void NoteUseStacks(Item root)
    {
        try
        {
            if (root == null)
            {
                return;
            }

            var before = UseStackFactor.Count;
            foreach (var item in root.GetAllItems())
            {
                if (item.Comp<MedKitComponent>() != null || item.Comp<FoodDrinkComponent>() != null || item.Comp<ResourceComponent>() != null)
                {
                    NoteUseStack(item);
                }
            }

            if (UseStackFactor.Count != before)
            {
                Plugin.Log("TEST use stack weight: " + UseStackFactor.Count + " stack(s) of uses weigh as many full ones as they hold - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Use stack weight: " + e.Message);
        }
    }

    private static Player _weightPlayer;

    /// <summary>A raid begun: its gear is made of new items, they are looked at once.</summary>
    internal static void UseWeightTick()
    {
        var me = GamePlayerOwner.MyPlayer;
        if (me == null || Il2.Same(me, _weightPlayer))
        {
            return;
        }

        _weightPlayer = me;
        NoteUseStacks(me.InventoryController?.Inventory?.Equipment);
    }
}

/// <summary>Item.Weight of a stack of uses: as many full ones as it holds.</summary>
internal sealed class UseStackWeightPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.PropertyGetter(typeof(Item), "Weight");

    [PatchPostfix]
    private static void Postfix(Item __instance, ref float __result)
    {
        if (VStash.UseStackFactor.Count > 0 && __instance != null && VStash.UseStackFactor.TryGetValue(__instance.Pointer, out var factor))
        {
            __result *= factor;
        }
    }
}
