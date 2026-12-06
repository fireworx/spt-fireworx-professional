using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace Professional;

/// <summary>
/// No Bush Slowdown (author 2026-12-04, default off): the obstacle colliders of the bushes (hazel bush, filbert ...) are switched off once per raid, so pushing through a bush neither slows the player nor drops him from
/// running to walking; switched on again when the setting goes off. The way is the one of BushWhackerStandalone by minihazel (MIT): the bushes are ObstacleCollider components, found by the name of their object or its parent.
/// </summary>
internal static class BushWalk
{
    private static readonly List<Collider> Switched = new List<Collider>();
    private static GameWorld _scanned;
    private static float _at;
    private static GameWorld _seen;

    private static bool IsBush(Transform t)
    {
        // only the object itself and its parent (as BushWhackerStandalone does): a name higher up the hierarchy matched all 2644 obstacles of a map
        for (var node = t; node != null && (node == t || node == t.parent); node = node.parent)
        {
            var name = node.name.ToLowerInvariant();
            if (name.Contains("filbert") || name.Contains("fibert") || name.Contains("bush") || name.Contains("swamp"))
            {
                return true;
            }
        }

        return false;
    }

    internal static void Tick()
    {
        if (!Plugin.NoBushSlowdown)
        {
            if (Switched.Count > 0)
            {
                foreach (var collider in Switched.Where(c => c != null))
                {
                    collider.enabled = true;
                }

                Switched.Clear();
                _scanned = null;
            }

            return;
        }

        var world = Singleton<GameWorld>.Instance;
        if (world != null && !ReferenceEquals(world, _seen) && Plugin.IsInRaid()) // counted from the raid, not from the loading
        {
            _seen = world;
            _at = Time.unscaledTime + 17f; // staggered: each search of the whole scene gets its own moment
        }

        if (world == null || ReferenceEquals(world, _scanned) || !Plugin.IsInRaid() || Time.unscaledTime < _at)
        {
            return;
        }

        _at = Time.unscaledTime + 5f;
        try
        {
            var obstacles = UnityEngine.Object.FindObjectsOfType<ObstacleCollider>(true);
            Switched.Clear();
            foreach (var obstacle in obstacles.Where(o => o != null && IsBush(o.transform)))
            {
                foreach (var collider in obstacle.GetComponents<Collider>())
                {
                    if (collider.enabled)
                    {
                        collider.enabled = false;
                        Switched.Add(collider);
                    }
                }
            }

            _scanned = world;
            Plugin.Log("TEST bush slowdown: " + obstacles.Length + " obstacle collider(s) in the raid, " + Switched.Count + " of bushes switched off"
                + (Switched.Count == 0 ? " (none matched: names " + string.Join(", ", obstacles.Select(o => o.name).Distinct().Take(8)) + ")" : "") + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Bush walk: " + e.Message);
        }
    }
}
