using System;
using System.Reflection;
using UnityEngine;

namespace Professional;

/// <summary>
/// The time of the transits (author 2026-11-26: a slider from 3 to 20 seconds, 20 as in the original game, in the immersion settings): every transit point of the raid gets the seconds of the setting
/// "Transit Countdown" (1 to 20, default 1) as its time (<c>TransitPoint.parameters.time</c>, the seconds the player stays in the zone until the transit starts). Looked at every 3 seconds, so points that are made later
/// (the transits of the admins) get it too.
/// </summary>
internal sealed class TransitTimePatch : SPTushonka.Reflection.Patching.ModulePatch
{
    protected override MethodBase GetTargetMethod() => typeof(EFT.Interactive.TransitPoint).GetMethod("CreateGroup", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    // the countdown is read from the point when a group is made, so it is set right there (every point, also those made later)
    private static int _told;

    [SPTushonka.Reflection.Patching.PatchPrefix]
    private static void Prefix(EFT.Interactive.TransitPoint __instance)
    {
        try
        {
            var field = Acc.Of(__instance.GetType(), "parameters");
            var parameters = field?.GetValue(__instance);
            var time = Acc.Of(parameters?.GetType(), "time");
            if (time != null)
            {
                time.SetValue(parameters, Convert.ChangeType(Mathf.RoundToInt(Plugin.TransitTimeSeconds), time.FieldType));
            }

            if (_told++ < 5)
            {
                Plugin.Log("TEST transit time: " + __instance.name + " counts " + (time == null ? "? (time not found)" : time.GetValue(parameters) + " s") + " (setting Transit Countdown " + Mathf.RoundToInt(Plugin.TransitTimeSeconds) + " s).");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Transit time patch: " + e.Message);
        }
    }
}

/// <summary>
/// A transit point without an end does nothing (author 2026-11-28): when the player steps into a point that has no complete way (no arrival point set, not even a random one), the entering is
/// ignored, so no countdown starts and no transit happens; one line in the log tells it. Only when the list of the server is known, and only for a point the server knows.
/// </summary>
internal sealed class TransitWithoutEndPatch : SPTushonka.Reflection.Patching.ModulePatch
{
    private static readonly System.Collections.Generic.HashSet<int> Told = new System.Collections.Generic.HashSet<int>();

    protected override MethodBase GetTargetMethod() => typeof(EFT.Interactive.TransitPoint).GetMethod("OnTriggerEnter", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

    [SPTushonka.Reflection.Patching.PatchPrefix]
    private static bool Prefix(EFT.Interactive.TransitPoint __instance)
    {
        try
        {
            var here = FastTravel.CurrentMap();
            var points = FastTravel.ServerPoints;
            if (points.Count == 0 || string.IsNullOrEmpty(here))
            {
                return true; // the list is not known: the game goes on as it is
            }

            var position = __instance.transform.position;
            FastTravel.ServerPoint nearest = null;
            var best = 25f;
            foreach (var p in points)
            {
                if (!string.Equals(p.From, here, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var d = Vector3.Distance(p.Position, position);
                if (d < best)
                {
                    best = d;
                    nearest = p;
                }
            }

            if (nearest == null || nearest.HasArrival)
            {
                return true; // a point the server does not know is left alone; a complete way works
            }

            if (Told.Add(__instance.GetInstanceID()))
            {
                Plugin.Log("TEST transit without end: the point to " + nearest.To + " at " + position + " has no arrival point, it does nothing - ok.");
            }

            return false;
        }
        catch (Exception e)
        {
            Plugin.Trace("Transit without end: " + e.Message);
            return true;
        }
    }
}

internal static class TransitTime
{
    private static float _next;
    private static object _world;
    private static int _scans;
    private static readonly float[] Delays = { 15f, 30f, 75f };
    private static Acc _parameters, _time;
    private static float _logged;

    internal static void Tick()
    {
        // not needed any more (perf check 2026-11-28): TransitTimePatch sets the time when a group is made; each search of the whole scene cost 120 ms
        if (!Plugin.TransitScanFallback)
        {
            return;
        }

        if (Time.unscaledTime < _next)
        {
            return;
        }

        if (!Plugin.IsInRaid())
        {
            _next = Time.unscaledTime + 3f;
            return;
        }

        // a search of the whole scene costs about a tenth of a second (a hitch every 3 s before, found with the time measurement 2026-11-28): now at the start of the raid and three more times (the
        // points made later get it too), then no more
        var world = Comfort.Common.Singleton<EFT.GameWorld>.Instance;
        if (!Il2.Same(world, _world))
        {
            _world = world;
            _scans = 0;
        }

        if (_scans >= Delays.Length)
        {
            _next = Time.unscaledTime + 30f;
            return;
        }

        _next = Time.unscaledTime + Delays[_scans];
        _scans++;

        try
        {
            _parameters = _parameters ?? Acc.Of(typeof(EFT.Interactive.TransitPoint), "parameters");
            var seconds = Mathf.RoundToInt(Plugin.TransitTimeSeconds);
            var changed = 0;
            foreach (var point in SceneObjects.Transits())
            {
                var parameters = _parameters?.GetValue(point);
                if (parameters == null)
                {
                    continue;
                }

                _time = _time ?? Acc.Of(parameters.GetType(), "time");
                // the field is a ushort in the game (an int test never matched, the countdown stayed at the 15 to 20 seconds of the data)
                if (_time == null || Convert.ToInt32(_time.GetValue(parameters)) == seconds)
                {
                    continue;
                }

                _time.SetValue(parameters, Convert.ChangeType(seconds, _time.FieldType));
                changed++;
            }

            if (changed > 0 && Time.unscaledTime - _logged > 30f)
            {
                _logged = Time.unscaledTime;
                Plugin.Log("TEST transit time: " + changed + " transit point(s) set to " + seconds + " s - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Transit time: " + e.Message);
        }
    }
}
