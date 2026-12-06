using System.Reflection;
using EFT;
using EFT.HealthSystem;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>Immersion slider Fall Damage (author 2026-12-05): the share of the game's fall damage the own character takes, 100 = as the game does it (default), 0 = none (no damage and no broken legs from falling).</summary>
internal class FallDamagePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ActiveHealthController), "HandleFall");

    [PatchPrefix]
    private static bool Prefix(ActiveHealthController __instance, ref float __result, out float __state)
    {
        __state = -1f;
        var percent = Plugin.FallDamagePercent;
        var player = GamePlayerOwner.MyPlayer;
        if (percent >= 100 || player?.Physical == null || !ReferenceEquals(__instance.Player, player))
        {
            return true;
        }

        if (percent <= 0)
        {
            __result = 0f;
            return false;
        }

        __state = player.Physical.FallDamageMultiplier;
        player.Physical.FallDamageMultiplier = __state * percent / 100f;
        return true;
    }

    [PatchPostfix]
    private static void Postfix(ActiveHealthController __instance, float __state)
    {
        if (__state >= 0f && __instance.Player?.Physical != null)
        {
            __instance.Player.Physical.FallDamageMultiplier = __state;
        }
    }
}
