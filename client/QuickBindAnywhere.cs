using System;
using System.Reflection;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
    /// Quick slots (author 2026-12-08): the game binds only items in the rig, the pockets or a weapon slot; every item the player carries (also in the backpack) can be bound.
    /// Items outside the player's gear (the stash, a body, a container) stay refused.
    /// </summary>
    internal sealed class QuickBindAnywherePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InventoryController), nameof(InventoryController.IsAtBindablePlace));

        /// <summary>The item lies in the gear of the player (walked up by the addresses and compared by id: the root of the game was not the gear for a Grizzly in a worn backpack).</summary>
        private static bool InPlayerGear(InventoryController controller, Item item)
        {
            var equipment = controller?.Inventory?.Equipment;
            if (equipment == null)
            {
                return false;
            }

            var current = item;
            for (var steps = 0; current != null && steps < 20; steps++)
            {
                if (Il2.Same(current, equipment))
                {
                    return true;
                }

                current = current.CurrentAddress?.Container?.ParentItem;
            }

            return false;
        }

        [PatchPostfix]
        private static void Postfix(InventoryController __instance, Item item, ref bool __result)
        {
            if (__result || item == null)
            {
                return;
            }

            try
            {
                if (InPlayerGear(__instance, item))
                {
                    __result = true;
                }
            }
            catch (Exception e)
            {
                Plugin.Trace("Quick bind anywhere: " + e.Message);
            }
        }
    }
