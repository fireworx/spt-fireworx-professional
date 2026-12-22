using System.Reflection;
using EFT.Interactive;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Professional.Core.Services;

namespace Professional.Core.Patches;

internal class ExfiltrationPointOnTriggerEnterPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ExfiltrationPoint).GetMethod(
            "IPhysicsTrigger.OnTriggerEnter",
            BindingFlags.Instance | BindingFlags.NonPublic);
    }

    [PatchPrefix]
    private static bool Prefix(ExfiltrationPoint __instance, Collider col)
    {
        return !ExfilService.ShouldSuppressSpawnOverlap(__instance, col);
    }
}