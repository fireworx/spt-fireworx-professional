using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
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
        if (percent <= 0 || player == null || !Il2.Same(player.MovementContext, __instance) || __instance.TiltDiff < float.Epsilon)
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

/// <summary>5.0: MovementContext.SmoothTilt is built into its callers (CallerCount 0), the patch above is never reached (author 2026-12-10: "lehnen geht nicht").
/// The lean is pushed every frame instead, the same way.</summary>
internal static class LeanSpeed
{
    private const float Fastest = 40f;
    private static bool _logged;

    internal static void Tick()
    {
        var percent = Plugin.InstantLeaningPercent;
        if (percent <= 0)
        {
            return;
        }

        var player = GamePlayerOwner.MyPlayer;
        var context = player?.MovementContext;
        if (context == null || Mathf.Abs(context.Tilt - context.SmoothedTilt) < 0.001f)
        {
            return;
        }

        var share = percent / 100f;
        context.SmoothedTilt = percent >= 100 ? context.Tilt : Mathf.MoveTowards(context.SmoothedTilt, context.Tilt, Time.deltaTime * Fastest * share * share);
        if (player.ProceduralWeaponAnimation != null)
        {
            player.ProceduralWeaponAnimation.SmoothedTilt = context.SmoothedTilt;
        }

        if (!_logged)
        {
            _logged = true;
            Plugin.Log("TEST instant leaning: " + percent + " %, the lean is pushed every frame (tilt " + context.Tilt.ToString("0.0") + ") - ok.");
        }
    }
}
