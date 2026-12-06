using System;
using System.Reflection;
using Comfort.Common;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// Immersion slider Weight Slowdown (author 2026-12-05): how much of the game's overweight penalty works, 100 = as the game does it (default), 0 = none. The penalty grows with the carried weight; the slider takes that
/// share of it: slower walking and sprinting, the stamina it costs, the noise and the fall damage. Only for the own character; the weight limits stay.
/// </summary>
internal class WeightSlowdownPatch : ModulePatch
{
    private static GameWorld _applied;
    private static float _next;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(global::Physical), "OnWeightUpdated");

    [PatchPostfix]
    private static void Postfix(global::Physical __instance)
    {
        try
        {
            var percent = Plugin.WeightSlowdownPercent;
            var player = GamePlayerOwner.MyPlayer;
            if (percent >= 100 || player == null || !ReferenceEquals(player.Physical, __instance))
            {
                return;
            }

            var share = percent / 100f;
            __instance.Overweight *= share;
            __instance.WalkOverweight *= share;
            __instance.SprintOverweight *= share;
            __instance.WalkSpeedLimit = 1f - (1f - __instance.WalkSpeedLimit) * share;
            __instance.MaxPoseLevel = __instance.Overweight >= 1f ? 0.9f : 1f;
            __instance.FallDamageMultiplier = Mathf.Lerp(1f, __instance.StaminaParameters.FallDamageMultiplier, __instance.Overweight);
            Traverse.Create(__instance).Method("InvokeWeightRelatedValuesUpdate").GetValue();
        }
        catch (Exception e)
        {
            Plugin.LogError("Weight slowdown: " + e.Message);
        }
    }

    /// <summary>The game works the weight out before the own character is known: once per raid, and after the slider was moved, it is worked out again.</summary>
    internal static void Again() => _applied = null;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 3f;
        var world = Singleton<GameWorld>.Instance;
        var player = GamePlayerOwner.MyPlayer;
        if (world == null || player?.Physical == null || ReferenceEquals(world, _applied) || !Plugin.IsInRaid())
        {
            return;
        }

        _applied = world;
        try
        {
            player.Physical.OnWeightUpdated();
            if (Plugin.WeightSlowdownPercent < 100)
            {
                Plugin.Log("TEST weight slowdown: " + Plugin.WeightSlowdownPercent + " % of the overweight penalty works.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Weight slowdown: " + e.Message);
        }
    }
}
