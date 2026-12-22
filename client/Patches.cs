using System.Reflection;
using EFT.Interactive;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>5.0: walking into an exit reaches the game as OnPlayerEnter(Player); trader, hideout and quest exits start no countdown by that (only by the menu).</summary>
internal class ExfilPlayerEnterPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExfiltrationPoint), nameof(ExfiltrationPoint.OnPlayerEnter));

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    private static bool Prefix(ExfiltrationPoint __instance, EFT.Player obj)
    {
        try
        {
            return !ZoneService.TryEnterPlayer(__instance, obj);
        }
        catch (System.Exception e)
        {
            Plugin.LogError("Exit guard: " + e.Message);
            return true;
        }
    }
}

/// <summary>5.0: the countdown of a trader, hideout or quest exit is not started by the game's own way (Proceed) - only by Exit in our menu.</summary>
internal class ExfilProceedGuardPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExfiltrationPoint), nameof(ExfiltrationPoint.Proceed));

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    private static bool Prefix(ExfiltrationPoint __instance, EFT.Player player)
    {
        try
        {
            return !ZoneService.BlockCountdown(__instance, player, "Proceed");
        }
        catch (System.Exception e)
        {
            Plugin.LogError("Exit guard (Proceed): " + e.Message);
            return true;
        }
    }
}

/// <summary>5.0: the status Countdown of a trader, hideout or quest exit is only set when our menu asked for it (SetStatusLogged and ExternalSetStatus).</summary>
internal class ExfilStatusGuardPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExfiltrationPoint), nameof(ExfiltrationPoint.SetStatusLogged));

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    private static bool Prefix(ExfiltrationPoint __instance, EExfiltrationStatus targetStatus)
    {
        return Guard(__instance, targetStatus, "SetStatusLogged");
    }

    internal static bool Guard(ExfiltrationPoint point, EExfiltrationStatus targetStatus, string way)
    {
        try
        {
            return targetStatus != EExfiltrationStatus.Countdown || !ZoneService.BlockCountdown(point, null, way);
        }
        catch (System.Exception e)
        {
            Plugin.LogError("Exit guard (status): " + e.Message);
            return true;
        }
    }
}

internal class ExfilExternalStatusGuardPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExfiltrationPoint), nameof(ExfiltrationPoint.ExternalSetStatus));

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    private static bool Prefix(ExfiltrationPoint __instance, EExfiltrationStatus targetStatus)
    {
        return ExfilStatusGuardPatch.Guard(__instance, targetStatus, "ExternalSetStatus");
    }
}

internal class ExfilStatusSetterGuardPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.PropertySetter(typeof(ExfiltrationPoint), nameof(ExfiltrationPoint.Status));

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    private static bool Prefix(ExfiltrationPoint __instance, EExfiltrationStatus value)
    {
        return ExfilStatusGuardPatch.Guard(__instance, value, "Status");
    }
}

/// <summary>5.0 check (author 2026-12-11: a transit counted down at once): what the transit point does when the player walks in - its time and whether it is confirmed already.</summary>
internal class TransitEnterLogPatch : ModulePatch
{
    private static int _logged;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(TransitPoint), nameof(TransitPoint.GroupEnter));

    [PatchPostfix]
    private static void Postfix(TransitPoint __instance, EFT.Player player)
    {
        try
        {
            if (player == null || !player.IsYourPlayer || _logged++ >= 10)
            {
                return;
            }

            Plugin.Log("TEST transit enter: " + __instance.name + " (id " + __instance.parameters?.id + ", time " + __instance.parameters?.time + " s, activate after " + __instance.parameters?.activateAfterSec
                       + " s, confirmed " + __instance.IsConfirmed(player.ProfileId) + ").");
        }
        catch (System.Exception e)
        {
            Plugin.LogError("Transit enter log: " + e.Message);
        }
    }
}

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
