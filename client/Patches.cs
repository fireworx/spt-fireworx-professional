using System.Reflection;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

// Runs before Profi's own prefix on the same method; returning false skips the vanilla extraction.
internal class ExfilEnterPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ExfiltrationPoint).GetMethod(
            "IPhysicsTrigger.OnTriggerEnter",
            BindingFlags.Instance | BindingFlags.NonPublic);
    }

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    private static bool Prefix(ExfiltrationPoint __instance, Collider col)
    {
        return !ZoneService.TryEnter(__instance, col);
    }
}
