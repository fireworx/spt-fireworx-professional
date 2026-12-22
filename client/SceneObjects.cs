using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace Professional;

/// <summary>
/// The doors, trunks and containers of the raid, searched once and shared (author 2026-12-14: SafeKeys, RollingLoot, PersistentLoot and KeyDoors each searched the whole scene at raid
/// start, 100 to 300 ms each). All are kept for the whole raid (author 2026-12-14: a search again after a minute made RollingLoot, which waits for filled containers, search
/// the scene every 20 s); an airdrop crate that lands later is not among them, as it was not for these modules before.
/// Destroyed ones are left out; "inactive" also gives those on switched off objects. A landed airdrop crate makes the containers be searched once more (ContainersChanged).
/// The transit points live here too (author 2026-12-14, before in their own SceneCache): a search over the whole scene took 250 to 800 ms, and the markers, the notices,
/// the transit time and the fast travel each did it on their own (author 2026-12-03).
/// </summary>
internal static class SceneObjects
{
    private static object _world;
    private static Door[] _doors;
    private static Trunk[] _trunks;
    private static LootableContainer[] _containers;
    private static TransitPoint[] _transits;
    private static float _transitRetry;

    /// <summary>All of it is searched again (the raid ends).</summary>
    internal static void Reset()
    {
        _world = null;
        _doors = null;
        _trunks = null;
        _containers = null;
        _transits = null;
    }

    /// <summary>A container came into the raid after the search (an airdrop crate): the next ask searches again.</summary>
    internal static void ContainersChanged() => _containers = null;

    private static void Check()
    {
        var world = Singleton<GameWorld>.Instantiated ? (object)Singleton<GameWorld>.Instance : null;
        if (!Il2.Same(world, _world))
        {
            _world = world;
            _doors = null;
            _trunks = null;
            _containers = null;
            _transits = null;
        }
    }

    internal static IEnumerable<Door> Doors(bool inactive)
    {
        Check();
        var doors = _doors ?? UnityEngine.Object.FindObjectsOfType<Door>(true).ToArray();
        _doors = doors.Length > 0 ? doors : null; // none found (too early in the raid): searched again next time
        return doors.Where(d => d != null && (inactive || d.gameObject.activeInHierarchy));
    }

    internal static IEnumerable<Trunk> Trunks(bool inactive)
    {
        Check();
        var trunks = _trunks ?? UnityEngine.Object.FindObjectsOfType<Trunk>(true).ToArray();
        _trunks = trunks.Length > 0 ? trunks : null;
        return trunks.Where(t => t != null && (inactive || t.gameObject.activeInHierarchy));
    }

    internal static IEnumerable<LootableContainer> Containers(bool inactive)
    {
        Check();
        var containers = _containers;
        if (containers == null)
        {
            containers = UnityEngine.Object.FindObjectsOfType<LootableContainer>(true).ToArray();
            _containers = containers.Length > 0 ? containers : null;
        }

        return containers.Where(c => c != null && (inactive || c.gameObject.activeInHierarchy));
    }

    internal static TransitPoint[] Transits()
    {
        Check();
        // an empty list or a destroyed point is looked for again, at most every 5 seconds (the points are made when the raid starts)
        var retry = _transits != null && Time.unscaledTime > _transitRetry && (_transits.Length == 0 || _transits.Any(p => p == null));
        if (_transits == null || retry)
        {
            _transitRetry = Time.unscaledTime + 5f;
            _transits = UnityEngine.Object.FindObjectsOfType<TransitPoint>().Where(p => p != null).ToArray();
        }

        return _transits;
    }
}
