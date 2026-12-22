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
    private static GameWorld _seen;
    private static ObstacleCollider[] _todo = Array.Empty<ObstacleCollider>();
    private static int _done, _found;
    private const int PerFrame = 400;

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
        if (world == null || !Plugin.IsInRaid() || Il2.Same(world, _scanned))
        {
            return;
        }

        try
        {
            // the scene is searched when the raid comes up (the loading screen hitches anyway) and the bushes are switched off a share per frame
            // (author 2026-12-13: all at once took 100 to 200 ms, 8827 bushes on Shoreline, a hitch 15 s into the raid)
            if (!Il2.Same(world, _seen))
            {
                _seen = world;
                _todo = UnityEngine.Object.FindObjectsOfType<ObstacleCollider>(true);
                _done = 0;
                _found = _todo.Length;
                Switched.Clear();
                return;
            }

            var end = Math.Min(_todo.Length, _done + PerFrame);
            for (; _done < end; _done++)
            {
                var obstacle = _todo[_done];
                if (obstacle == null || !IsBush(obstacle.transform))
                {
                    continue;
                }

                foreach (var collider in obstacle.GetComponents<Collider>())
                {
                    if (collider.enabled)
                    {
                        collider.enabled = false;
                        Switched.Add(collider);
                    }
                }
            }

            if (_done < _todo.Length)
            {
                return;
            }

            _scanned = world;
            var names = Switched.Count == 0 ? string.Join(", ", _todo.Where(o => o != null).Select(o => o.name).Distinct().Take(8)) : "";
            _todo = Array.Empty<ObstacleCollider>();
            Plugin.Log("TEST bush slowdown: " + _found + " obstacle collider(s) in the raid, " + Switched.Count + " of bushes switched off, " + PerFrame + " per frame"
                + (Switched.Count == 0 ? " (none matched: names " + names + ")" : "") + " - ok.");
        }
        catch (Exception e)
        {
            _scanned = world;
            Plugin.Trace("Bush walk: " + e.Message);
        }
    }
}
