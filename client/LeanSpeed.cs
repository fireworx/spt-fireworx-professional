using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// Immersion slider Instant Leaning (author 2026-12-05): 0 = as the game leans, 100 = the lean is there at once. In between the lean is pushed towards where it is going, faster the higher the value.
/// Only for the own character.
/// </summary>
internal class LeanSpeedPatch : ModulePatch
{
    /// <summary>Extra lean per second at 99 % (the whole lean is 5 either way).</summary>
    private const float Fastest = 40f;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MovementContext), "SmoothTilt");

    [PatchPostfix]
    private static void Postfix(MovementContext __instance, float deltaTime)
    {
        var percent = Plugin.InstantLeaningPercent;
        var player = GamePlayerOwner.MyPlayer;
        if (percent <= 0 || player == null || !ReferenceEquals(player.MovementContext, __instance) || __instance.TiltDiff < float.Epsilon)
        {
            return;
        }

        var share = percent / 100f;
        __instance.SmoothedTilt = percent >= 100 ? __instance.Tilt : Mathf.MoveTowards(__instance.SmoothedTilt, __instance.Tilt, deltaTime * Fastest * share * share);
        if (player.ProceduralWeaponAnimation != null)
        {
            player.ProceduralWeaponAnimation.SmoothedTilt = __instance.SmoothedTilt;
        }
    }
}
