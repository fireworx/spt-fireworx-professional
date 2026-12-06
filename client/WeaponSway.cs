using System;
using System.Linq;
using EFT;
using EFT.Animations;
using UnityEngine;

namespace Professional;

/// <summary>
/// Immersion settings for the wobble of the weapon in the hands (author 2026-12-03): No Weapon Sway (the breathing of the aim), No Weapon Inertia (the weapon that lags behind when you turn or move, and the weight that makes starting, stopping and turning sluggish)
/// and No Weapon Walk Bob (the swing of the weapon while walking). On by default (switch each off in the settings for the game's own feel); recoil stays. The values are set every frame on the weapon animation of the own player.
/// </summary>
internal static class WeaponSway
{
    private static bool _logged;
    private static System.Reflection.FieldInfo[] _movement;
    private static System.Reflection.FieldInfo _aimSpeed, _overweight;

    // the game's own value of a setting that is set every frame: kept the first time it is seen (and again when the game changes it), so a part of it can stay
    private static readonly System.Collections.Generic.Dictionary<string, (Vector3 Base, Vector3 Written)> Memory = new System.Collections.Generic.Dictionary<string, (Vector3, Vector3)>();

    private static Vector3 Scaled(object owner, string name, Vector3 current, Func<Vector3, Vector3> target)
    {
        if (Memory.Count > 300)
        {
            Memory.Clear();
        }

        var key = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(owner) + name;
        var original = Memory.TryGetValue(key, out var seen) && (seen.Written - current).sqrMagnitude < 1e-10f ? seen.Base : current;
        var written = target(original);
        Memory[key] = (original, written);
        return written;
    }

    private static float Keep(object owner, string name, float current, float percentRemoved) => Scaled(owner, name, new Vector3(current, 0f, 0f), v => v * (1f - percentRemoved / 100f)).x;

    private static void MovementInertia(Player player, float percent)
    {
        var physical = player.Physical;
        if (physical != null)
        {
            physical.Inertia = Keep(physical, "I", physical.Inertia, percent);
            physical.MoveSideInertia = Keep(physical, "S", physical.MoveSideInertia, percent);
            physical.MoveDiagonalInertia = Keep(physical, "D", physical.MoveDiagonalInertia, percent);
        }

        var context = player.MovementContext;
        if (context == null)
        {
            return;
        }

        _movement ??= context.GetType().GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)
            .Where(f => (f.Name.Contains("WalkInertia") || f.Name.Contains("SprintBrakeInertia") || f.Name == "_poseInertia" || f.Name == "_currentPoseInertia") && (f.FieldType == typeof(float) || f.FieldType == typeof(Vector2))).ToArray();
        foreach (var field in _movement)
        {
            var now = field.GetValue(context);
            if (field.FieldType == typeof(float))
            {
                field.SetValue(context, Keep(context, field.Name, (float)now, percent));
            }
            else
            {
                var v = (Vector2)now;
                var r = Scaled(context, field.Name, new Vector3(v.x, v.y, 0f), x => x * (1f - percent / 100f));
                field.SetValue(context, new Vector2(r.x, r.y));
            }
        }
    }

    internal static void Tick()
    {
        var sway = Plugin.WeaponSwayRemoval;
        var inertia = Plugin.WeaponInertiaRemoval;
        var aim = Plugin.InstantAimingPercent;
        var movement = 100 - Plugin.MovementInertiaPercent; // what is taken away of the inertia of the movement
        if (sway <= 0 && inertia <= 0 && movement <= 0 && aim <= 0 && !Plugin.NoWeaponWalkBob)
        {
            return;
        }

        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var animation = player != null && player.IsYourPlayer ? player.ProceduralWeaponAnimation : null;
            if (animation == null)
            {
                return;
            }

            if (sway > 0 && animation.Breath != null)
            {
                animation.Breath.Intensity = Keep(animation.Breath, "B", animation.Breath.Intensity, sway);
            }

            if (inertia > 0 && animation.MotionReact != null)
            {
                animation.MotionReact.SwayFactors = Scaled(animation.MotionReact, "F", animation.MotionReact.SwayFactors, v => v * (1f - inertia / 100f));
            }

            // the inertia of the movement (its own slider since 2026-12-05): how sluggish starting, stopping, turning and the sprint brake are with weight
            if (movement > 0)
            {
                MovementInertia(player, movement);
            }

            // aiming: from the game's own speed (0 %) to at once (100 %)
            if (aim > 0)
            {
                var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                _aimSpeed ??= animation.GetType().GetField("_aimingSpeed", flags);
                if (_aimSpeed != null)
                {
                    var now = (float)_aimSpeed.GetValue(animation);
                    _aimSpeed.SetValue(animation, Scaled(animation, "A", new Vector3(now, 0f, 0f), v => new Vector3(Mathf.Lerp(v.x, 100f, aim / 100f), 0f, 0f)).x);
                }

                _overweight ??= animation.GetType().GetField("_overweightAimingMultiplier", flags);
                if (_overweight != null)
                {
                    var now = (float)_overweight.GetValue(animation);
                    _overweight.SetValue(animation, Scaled(animation, "O", new Vector3(now, 0f, 0f), v => new Vector3(Mathf.Lerp(v.x, 1f, aim / 100f), 0f, 0f)).x);
                }
            }

            if (Plugin.NoWeaponWalkBob)
            {
                animation.Mask &= ~EProceduralAnimationMask.Walking;
            }

            if (!_logged)
            {
                _logged = true;
                Plugin.Log("TEST weapon sway: sway removed " + sway + " %, inertia removed " + inertia + " %, instant aiming " + aim + " %, walk bob off " + Plugin.NoWeaponWalkBob + " - set on the weapon animation - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Weapon sway: " + e.Message);
        }
    }
}
