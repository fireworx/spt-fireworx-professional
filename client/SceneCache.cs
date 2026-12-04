using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace Professional;

/// <summary>
/// The points of a map that never move (transit points), looked up once per raid: a search over the whole scene (FindObjectsOfType) took 250 to 800 ms in a raid, and the markers, the notices,
/// the transit time and the fast travel each did it on their own (author 2026-12-03).
/// </summary>
internal static class SceneCache
{
    private static TransitPoint[] _transits;
    private static object _world;
    private static float _retry;

    internal static void Reset()
    {
        _transits = null;
        _world = null;
    }

    internal static TransitPoint[] Transits()
    {
        var world = Singleton<GameWorld>.Instantiated ? (object)Singleton<GameWorld>.Instance : null;
        var stale = _transits == null || !ReferenceEquals(world, _world);
        // an empty list or a destroyed point is looked for again, at most every 5 seconds (the points are made when the raid starts)
        var retry = !stale && Time.unscaledTime > _retry && (_transits.Length == 0 || _transits.Any(p => p == null));
        if (stale || retry)
        {
            _retry = Time.unscaledTime + 5f;
            _transits = UnityEngine.Object.FindObjectsOfType<TransitPoint>().Where(p => p != null).ToArray();
            _world = world;
        }

        return _transits;
    }
}
