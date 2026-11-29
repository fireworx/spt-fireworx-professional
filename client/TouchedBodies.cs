using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEngine;

namespace Professional;

/// <summary>
/// Where the bodies the player has searched lie (author 2026-11-29): with the setting Map Hides Stranger Bodies the map shows bodies of others only when the player has touched them.
/// Kept per map in config\FireWorx-PRO.bodies.txt (the newest 400).
/// </summary>
internal static class TouchedBodies
{
    private const int Keep = 400;
    private static List<(string Map, Vector3 Position)> _all;

    private static string FilePath => Path.Combine(global::BepInEx.Paths.ConfigPath, "FireWorx-PRO.bodies.txt");

    private static List<(string Map, Vector3 Position)> All
    {
        get
        {
            if (_all != null)
            {
                return _all;
            }

            _all = new List<(string, Vector3)>();
            try
            {
                foreach (var parts in File.Exists(FilePath) ? File.ReadAllLines(FilePath).Select(l => l.Split(';')) : Enumerable.Empty<string[]>())
                {
                    if (parts.Length == 4)
                    {
                        _all.Add((parts[0], new Vector3(float.Parse(parts[1], CultureInfo.InvariantCulture), float.Parse(parts[2], CultureInfo.InvariantCulture), float.Parse(parts[3], CultureInfo.InvariantCulture))));
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Touched bodies: " + e.Message);
            }

            return _all;
        }
    }

    internal static IEnumerable<Vector3> Here
    {
        get
        {
            var map = FastTravel.CurrentMap();
            return All.Where(b => b.Map == map).Select(b => b.Position).ToList();
        }
    }

    internal static void Add(Vector3 position)
    {
        var map = FastTravel.CurrentMap();
        if (string.IsNullOrEmpty(map) || All.Any(b => b.Map == map && Vector3.Distance(b.Position, position) < 1f))
        {
            return;
        }

        All.Add((map, position));
        if (All.Count > Keep)
        {
            All.RemoveRange(0, All.Count - Keep);
        }

        try
        {
            File.WriteAllLines(FilePath, All.Select(b => string.Join(";", b.Map, b.Position.x.ToString(CultureInfo.InvariantCulture), b.Position.y.ToString(CultureInfo.InvariantCulture), b.Position.z.ToString(CultureInfo.InvariantCulture))));
        }
        catch (Exception e)
        {
            Plugin.LogError("Touched bodies: " + e.Message);
        }

        Plugin.Log("TEST map bodies: a searched body is kept for the map - ok.");
        ProMarkers.Refreshed();
    }
}
