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
    private static Member[] _movement;
    private static Member _inertiaSettings;
    private static Member[] _times;
    private static string _timesLog;
    private static Member _aimSpeed, _overweight;

    /// <summary>A value of the game found by name: a field (Mono, 4.1.6) or, in the IL2CPP game (5.0), the property that stands for the field (author 2026-12-11: GetField found nothing there, Instant Aiming did nothing).</summary>
    private sealed class Member
    {
        public string Name;
        public Type Type;
        public Func<object, object> Get;
        public Action<object, object> Set;

        private const System.Reflection.BindingFlags Flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;

        private static Member Of(System.Reflection.FieldInfo f) => new Member { Name = f.Name, Type = f.FieldType, Get = f.GetValue, Set = f.SetValue };

        private static Member Of(System.Reflection.PropertyInfo p) => new Member { Name = p.Name, Type = p.PropertyType, Get = p.GetValue, Set = p.SetValue };

        private static bool Usable(System.Reflection.PropertyInfo p) => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && !p.Name.Contains("k__BackingField");

        public static Member Find(Type type, string name)
        {
            var field = type.GetField(name, Flags);
            if (field != null)
            {
                return Of(field);
            }

            var property = type.GetProperty(name, Flags);
            return property != null && Usable(property) ? Of(property) : null;
        }

        public static Member[] All(Type type, Func<string, bool> wanted)
        {
            bool Fits(Type t) => t == typeof(float) || t == typeof(Vector2);
            var list = type.GetFields(Flags).Where(f => wanted(f.Name) && Fits(f.FieldType)).Select(Of).ToList();
            if (list.Count == 0)
            {
                list = type.GetProperties(Flags).Where(p => wanted(p.Name) && Usable(p) && Fits(p.PropertyType)).Select(Of).ToList();
            }

            return list.ToArray();
        }
    }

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

        // the times of the game's inertia settings (author 2026-12-14: with all inertia off the player still made a step after letting go): how long the move goes on without input, how long starting and
        // stopping take, the blend of a new direction. These are the game's settings for everyone, so bots stop as sharply; scaled from the game's own values like the rest.
        _inertiaSettings ??= Member.Find(context.GetType(), "InertiaSettings");
        var settings = _inertiaSettings?.Get(context);
        if (settings != null)
        {
            _times ??= Member.All(settings.GetType(), n => n == "MaxTimeWithoutInput" || n == "MoveTimeRange" || n == "MinDirectionBlendTime" || n == "SideTime" || n == "DiagonalTime" || n == "DiagonalStayTimeRange");
            var log = new System.Text.StringBuilder();
            foreach (var time in _times)
            {
                var now = time.Get(settings);
                if (time.Type == typeof(float))
                {
                    var set = Keep(settings, "T" + time.Name, (float)now, percent);
                    time.Set(settings, set);
                    log.Append(time.Name).Append(' ').Append(((float)now).ToString("0.###")).Append("->").Append(set.ToString("0.###")).Append(' ');
                }
                else
                {
                    var v = (Vector2)now;
                    var r = Scaled(settings, "T" + time.Name, new Vector3(v.x, v.y, 0f), x => x * (1f - percent / 100f));
                    time.Set(settings, new Vector2(r.x, r.y));
                    log.Append(time.Name).Append(' ').Append(v.x.ToString("0.###")).Append('/').Append(v.y.ToString("0.###")).Append("->").Append(r.x.ToString("0.###")).Append('/').Append(r.y.ToString("0.###")).Append(' ');
                }
            }

            var text = _times.Length + " time(s): " + log.ToString().Trim();
            if (_timesLog == null)
            {
                _timesLog = text;
                Plugin.Log("TEST movement inertia: " + percent + " % taken away, the game's inertia " + text);
            }
        }

        _movement ??= Member.All(context.GetType(), n => n.Contains("WalkInertia") || n.Contains("SprintBrakeInertia") || n == "_poseInertia" || n == "_currentPoseInertia");
        foreach (var field in _movement)
        {
            var now = field.Get(context);
            if (field.Type == typeof(float))
            {
                field.Set(context, Keep(context, field.Name, (float)now, percent));
            }
            else
            {
                var v = (Vector2)now;
                var r = Scaled(context, field.Name, new Vector3(v.x, v.y, 0f), x => x * (1f - percent / 100f));
                field.Set(context, new Vector2(r.x, r.y));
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
                _aimSpeed ??= Member.Find(animation.GetType(), "_aimingSpeed");
                if (_aimSpeed != null)
                {
                    var now = (float)_aimSpeed.Get(animation);
                    _aimSpeed.Set(animation, Scaled(animation, "A", new Vector3(now, 0f, 0f), v => new Vector3(Mathf.Lerp(v.x, 100f, aim / 100f), 0f, 0f)).x);
                }

                _overweight ??= Member.Find(animation.GetType(), "_overweightAimingMultiplier");
                if (_overweight != null)
                {
                    var now = (float)_overweight.Get(animation);
                    _overweight.Set(animation, Scaled(animation, "O", new Vector3(now, 0f, 0f), v => new Vector3(Mathf.Lerp(v.x, 1f, aim / 100f), 0f, 0f)).x);
                }
            }

            if (Plugin.NoWeaponWalkBob)
            {
                animation.Mask &= ~EProceduralAnimationMask.Walking;
            }

            if (!_logged)
            {
                _logged = true;
                Plugin.Log("TEST weapon sway: sway removed " + sway + " %, inertia removed " + inertia + " %, instant aiming " + aim + " %, walk bob off " + Plugin.NoWeaponWalkBob + " - set on the weapon animation (aiming speed " + (_aimSpeed != null ? "found" : "NOT found") + ", overweight aiming "
                           + (_overweight != null ? "found" : "NOT found") + ", " + (_movement?.Length ?? 0) + " movement inertia value(s)) - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Weapon sway: " + e.Message);
        }
    }
}
