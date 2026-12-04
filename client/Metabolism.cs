using System;
using System.Reflection;
using EFT.HealthSystem;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>
/// Hunger and thirst of the player (author 2026-12-01): the base drain of energy and water times the setting Hunger And Thirst Drain; none at all in the debug god mode (F1). Only the drain of
/// living is touched, not what stimulants, wounds or food do. The bots keep theirs.
/// </summary>
internal static class Metabolism
{
    internal static void Scale(object existence, ref float damage)
    {
        try
        {
            var controller = Traverse.Create(existence).Property("HealthController").GetValue() as ActiveHealthController
                             ?? Traverse.Create(existence).Field("HealthController").GetValue() as ActiveHealthController;
            if (controller?.Player == null || !controller.Player.IsYourPlayer)
            {
                return;
            }

            damage *= DebugCheat.On || ZoneProtect.Active ? 0f : Plugin.DrainPercent / 100f;
        }
        catch (Exception e)
        {
            Plugin.Trace("Hunger and thirst: " + e.Message);
        }
    }

    internal static MethodBase Target(string name) => AccessTools.Method(AccessTools.Inner(typeof(ActiveHealthController), "Existence"), name);
}

internal class EnergyDrainPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => Metabolism.Target("GetEnergyDamage");

    [PatchPostfix]
    private static void Postfix(object __instance, ref float __result) => Metabolism.Scale(__instance, ref __result);
}

internal class HydrationDrainPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => Metabolism.Target("GetHydrationDamage");

    [PatchPostfix]
    private static void Postfix(object __instance, ref float __result) => Metabolism.Scale(__instance, ref __result);
}