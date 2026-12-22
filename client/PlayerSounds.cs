using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using UnityEngine.Audio;

namespace Professional;

/// <summary>
/// Own sounds and the sounds of the bots (author 2026-12-13): "Own Sounds Volume" makes the sounds of your own character quieter for your ears (steps, gear, reloading, searching, handling);
/// "Bot Sounds Volume" makes the steps, gear and looting of bots louder and heard from farther away. Gunshots are never changed (author 2026-12-13: "do not make the shots of the bots louder").
/// Which sound is whose is told by the mixer group of the game the source plays into (the own player's groups, the movement group of the other players, the gunshot groups); a source that plays into
/// no such group counts as own when it sits at the own player (within 2 m: the weapon in the hands, the reloading). What the bots hear is not changed.
/// </summary>
internal static class PlayerSounds
{
    private static IntPtr _own, _ownMove, _theirMove, _roomTone;
    private static readonly HashSet<IntPtr> Shots = new HashSet<IntPtr>();
    internal static float Own = 1f, Bots = 1f, World = 1f, Wind = 1f, Rain = 1f;
    internal static bool On;
    private static float _next;
    private static Player _me;
    private static readonly HashSet<IntPtr> Told = new HashSet<IntPtr>();
    private static IntPtr _audio;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 2f;
        try
        {
            if (On)
            {
                PerfLine();
            }

            Own = Plugin.OwnSoundsPercent / 100f;
            Bots = Plugin.BotSoundsPercent / 100f;
            World = Plugin.WorldSoundsPercent / 100f;
            Wind = Plugin.WindSoundsPercent / 100f;
            Rain = Plugin.RainSoundsPercent / 100f;
            WindTick();
            _me = GamePlayerOwner.MyPlayer;
            var audio = MonoBehaviourSingleton<BetterAudio>.Instance;
            On = Plugin.IsInRaid() && _me != null && audio != null && (Math.Abs(Own - 1f) > 0.001f || Math.Abs(Bots - 1f) > 0.001f || Math.Abs(World - 1f) > 0.001f);
            if (!On)
            {
                return;
            }

            if (_audio != audio.Pointer)
            {
                _audio = audio.Pointer; // a new raid has its own audio
                GroupKind.Clear();
                SourceKind.Clear();
                _own = Ptr(audio.ClientPlayerMixerGroup);
                _ownMove = Ptr(audio.ClientPlayerMovementMixer);
                _theirMove = Ptr(audio.ObservedPlayerMovementMixer);
                _roomTone = Ptr(audio.AmbientInRoomToneMixer);
                Shots.Clear();
                foreach (var group in new[] { audio.GunshotMixerGroup, audio.GunshotOccludedMixerGroup, audio.GunsInstrumentalMixer, audio.GunshotsVehicleInMixer, audio.AmbientFirefightMixer })
                {
                    var p = Ptr(group);
                    if (p != IntPtr.Zero)
                    {
                        Shots.Add(p);
                    }
                }

                Plugin.Log("TEST sounds: own " + Plugin.OwnSoundsPercent + " %, bots " + Plugin.BotSoundsPercent + " %, by the mixer groups (own " + (_own != IntPtr.Zero) + ", own movement " + (_ownMove != IntPtr.Zero) + ", others' movement " + (_theirMove != IntPtr.Zero) + ", " + Shots.Count + " gunshot group(s) left alone) - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Sounds: " + e.Message);
        }
    }

    private static IntPtr Ptr(AudioMixerGroup group) => group == null ? IntPtr.Zero : group.Pointer;

    // what a source is (0 other, 1 own, 2 a bot's movement, 3 the world: nature and common sounds, 4 the room tone indoors, which takes the place of the wind), kept a while per source and per mixer group: the volume is asked many times a frame for every playing source, and every look at the
    // AudioSource and its group is a call into the game (author 2026-12-13: "something lags" after the patches reached the real sources)
    private static readonly Dictionary<IntPtr, sbyte> GroupKind = new Dictionary<IntPtr, sbyte>();
    private static readonly Dictionary<IntPtr, (sbyte kind, int frame)> SourceKind = new Dictionary<IntPtr, (sbyte, int)>();
    internal static long Ticks, Calls;
    private static float _perfNext;

    /// <summary>The factor of a source: own, a bot's movement, or 1 (gunshots and everything else).</summary>
    internal static float Factor(BetterSource source, out bool bot)
    {
        var kind = Kind(source);
        bot = kind == 2;
        return kind == 1 ? Own : kind == 2 ? Bots : kind == 3 ? World : kind == 4 ? Wind : 1f;
    }

    private static sbyte Kind(BetterSource source)
    {
        var frame = Time.frameCount;
        var key = source.Pointer;
        if (SourceKind.TryGetValue(key, out var known) && frame - known.frame < 90)
        {
            return known.kind; // a pooled source can be given to another player: looked at again after 90 frames
        }

        var group = source.Source1?.outputAudioMixerGroup;
        var p = group == null ? IntPtr.Zero : group.Pointer;
        if (!GroupKind.TryGetValue(p, out var kind))
        {
            kind = 0;
            if (p != IntPtr.Zero && !Shots.Contains(p))
            {
                // the own player's groups (ClientPlayer, ClientPlayerMovement, ClientPlayerSpeech ...); nature, ambience and the sounds of the world stay (they were taken as own when near the player)
                if (p == _own || p == _ownMove || (group.name ?? "").StartsWith("ClientPlayer", StringComparison.Ordinal))
                {
                    kind = 1;
                    Note("own", group);
                }
                else if (p == _theirMove)
                {
                    kind = 2;
                }
                else if (p == _roomTone)
                {
                    kind = 4; // inside a building the game plays its room tone instead of the wind (author 2026-12-13): it follows Wind Sounds Volume
                    Plugin.Log("TEST sounds: room tone in the group '" + group.name + "' at " + Math.Round(Wind * 100f) + " % (Wind Sounds Volume).");
                }
                else if (group.name == "NatureSounds" || group.name == "CommonSounds")
                {
                    kind = 3; // setting World Sounds Volume (author 2026-12-13)
                    Plugin.Log("TEST sounds: world sound in the group '" + group.name + "' at " + Math.Round(World * 100f) + " %.");
                }
            }

            if (kind == 0 && p != IntPtr.Zero && GroupKind.Count < 60)
            {
                Plugin.Log("TEST sounds: the group '" + group.name + "' is left as it is.");
            }

            GroupKind[p] = kind;
        }

        if (SourceKind.Count > 4096)
        {
            SourceKind.Clear();
        }

        SourceKind[key] = (kind, frame);
        return kind;
    }

    // the wind and the rain are not BetterSources: the WindAmbientBlender and the PrecipitationAmbientBlender play them on two plain AudioSources each with a volume factor of their own
    // (_globalsVolumeMult); that factor is set from the settings Wind Sounds Volume and Rain Sounds Volume (author 2026-12-13), at 0 % both sources are muted too
    private sealed class Ambient
    {
        internal string Name;
        internal Func<UnityEngine.Object> Find;
        internal Func<UnityEngine.Object, float> Get;
        internal Action<UnityEngine.Object, float> Set;
        internal Func<UnityEngine.Object, AudioSource[]> Sources;
        internal UnityEngine.Object Obj;
        internal float Base = -1f, Told = -2f, Look;
    }

    private static readonly Ambient WindAmb = new Ambient
    {
        Name = "wind",
        Find = () => UnityEngine.Object.FindObjectOfType<Audio.AmbientSubsystem.WindAmbientBlender>(),
        Get = o => ((Audio.AmbientSubsystem.WindAmbientBlender)o)._globalsVolumeMult,
        Set = (o, v) => ((Audio.AmbientSubsystem.WindAmbientBlender)o)._globalsVolumeMult = v,
        Sources = o => new[] { ((Audio.AmbientSubsystem.WindAmbientBlender)o)._windSource, ((Audio.AmbientSubsystem.WindAmbientBlender)o)._windMixSource },
    };

    private static readonly Ambient RainAmb = new Ambient
    {
        Name = "rain",
        Find = () => UnityEngine.Object.FindObjectOfType<Audio.AmbientSubsystem.PrecipitationAmbientBlender>(),
        Get = o => ((Audio.AmbientSubsystem.PrecipitationAmbientBlender)o)._globalsVolumeMult,
        Set = (o, v) => ((Audio.AmbientSubsystem.PrecipitationAmbientBlender)o)._globalsVolumeMult = v,
        Sources = o => new[] { ((Audio.AmbientSubsystem.PrecipitationAmbientBlender)o)._precipitationSource, ((Audio.AmbientSubsystem.PrecipitationAmbientBlender)o)._precipitationMixSource },
    };

    private static void WindTick()
    {
        Knob(WindAmb, Wind);
        Knob(RainAmb, Rain);
    }

    private static void Knob(Ambient a, float factor)
    {
        try
        {
            if (!Plugin.IsInRaid())
            {
                a.Obj = null;
                return;
            }

            if (a.Obj == null || !a.Obj)
            {
                if (Time.unscaledTime < a.Look)
                {
                    return;
                }

                a.Look = Time.unscaledTime + 10f;
                a.Obj = a.Find();
                a.Base = -1f;
                a.Told = -2f;
                if (a.Obj == null)
                {
                    return;
                }
            }

            // the game sets the factor again now and then (settings, season): a value other than the one set here is the new base
            var now = a.Get(a.Obj);
            if (a.Base < 0f || Math.Abs(now - a.Base * factor) > 0.0001f && Math.Abs(now - a.Base * a.Told) > 0.0001f)
            {
                a.Base = now;
            }

            var mult = a.Base * factor;
            if (Math.Abs(now - mult) > 0.0001f)
            {
                a.Set(a.Obj, mult);
            }

            var mute = factor <= 0.001f;
            foreach (var source in a.Sources(a.Obj))
            {
                if (source != null && source.mute != mute)
                {
                    source.mute = mute;
                }
            }

            if (Math.Abs(a.Told - factor) > 0.001f)
            {
                a.Told = factor;
                Plugin.Log("TEST sounds: " + a.Name + " at " + Math.Round(factor * 100f) + " % (factor of the game " + Math.Round(a.Base, 2) + " -> " + Math.Round(mult, 2) + (mute ? ", muted" : "") + ") - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace(a.Name + " sounds: " + e.Message);
        }
    }

    /// <summary>Every 10 s in a raid: how much time the volume patches took.</summary>
    private static void PerfLine()
    {
        if (Time.unscaledTime < _perfNext)
        {
            return;
        }

        _perfNext = Time.unscaledTime + 10f;
        if (Calls > 0)
        {
            Plugin.Log("TEST sounds perf: " + Calls + " call(s) of the volume patches in 10 s, " + Math.Round(Ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency, 1) + " ms in all, " + SourceKind.Count + " source(s) known.");
        }

        Calls = 0;
        Ticks = 0;
    }

    private static void Note(string what, AudioMixerGroup group)
    {
        if (Told.Count >= 12 || !Told.Add(group == null ? IntPtr.Zero : group.Pointer))
        {
            return;
        }

        Plugin.Log("TEST sounds: " + what + " sound in the group '" + (group == null ? "no group" : group.name) + "' at " + Math.Round(Own * 100f) + " %.");
    }
}

/// <summary>
/// The final volume of a source: own quieter, the movement of bots louder. BetterSource.CalculateFinalVolume and SetRolloff are abstract, the game runs the ones of SimpleSource, SuperSource and
/// SuperSourceDistant (author 2026-12-13: "I still hear myself" - the patches sat on the abstract ones and were never called), so each of the three is patched.
/// </summary>
internal static class PlayerSoundsPatches
{
    internal static void Volume(BetterSource source, ref float result)
    {
        if (!PlayerSounds.On || source == null)
        {
            return;
        }

        var start = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            var factor = PlayerSounds.Factor(source, out _);
            if (Math.Abs(factor - 1f) > 0.001f)
            {
                result = Math.Min(1f, result * factor);
            }
        }
        catch (Exception)
        {
            // a source in the middle of being set up
        }

        PlayerSounds.Calls++;
        PlayerSounds.Ticks += System.Diagnostics.Stopwatch.GetTimestamp() - start;
    }

    /// <summary>The reach of a bot's movement sound grows with its volume (heard from farther away).</summary>
    internal static void Rolloff(BetterSource source, ref float distance)
    {
        if (!PlayerSounds.On || source == null || PlayerSounds.Bots <= 1f)
        {
            return;
        }

        try
        {
            if (PlayerSounds.Factor(source, out var bot) > 1f && bot)
            {
                distance *= PlayerSounds.Bots;
            }
        }
        catch (Exception)
        {
            // a source in the middle of being set up
        }
    }
}

internal sealed class SimpleSourceVolumePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SimpleSource), "CalculateFinalVolume");

    [PatchPostfix]
    private static void Postfix(SimpleSource __instance, ref float __result) => PlayerSoundsPatches.Volume(__instance, ref __result);
}

internal sealed class SimpleSourceRolloffPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SimpleSource), nameof(SimpleSource.SetRolloff));

    [PatchPrefix]
    private static void Prefix(SimpleSource __instance, ref float distance) => PlayerSoundsPatches.Rolloff(__instance, ref distance);
}

internal sealed class SuperSourceVolumePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SuperSource), "CalculateFinalVolume");

    [PatchPostfix]
    private static void Postfix(SuperSource __instance, ref float __result) => PlayerSoundsPatches.Volume(__instance, ref __result);
}

internal sealed class SuperSourceRolloffPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SuperSource), nameof(SuperSource.SetRolloff));

    [PatchPrefix]
    private static void Prefix(SuperSource __instance, ref float distance) => PlayerSoundsPatches.Rolloff(__instance, ref distance);
}

internal sealed class SuperSourceDistantVolumePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SuperSourceDistant), "CalculateFinalVolume");

    [PatchPostfix]
    private static void Postfix(SuperSourceDistant __instance, ref float __result) => PlayerSoundsPatches.Volume(__instance, ref __result);
}

internal sealed class SuperSourceDistantRolloffPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SuperSourceDistant), nameof(SuperSourceDistant.SetRolloff));

    [PatchPrefix]
    private static void Prefix(SuperSourceDistant __instance, ref float distance) => PlayerSoundsPatches.Rolloff(__instance, ref distance);
}
