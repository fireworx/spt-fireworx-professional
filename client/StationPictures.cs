using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Comfort.Common;
using EFT.Hideout;
using UnityEngine;

namespace Professional;

/// <summary>
/// The pictures of the stations (author 2026-11-27): the game's hideout data (HideoutRepresentation, the 28 station records the 2D menu of the game uses) holds a sprite per station (AreaTemplate.AreaIcon).
/// The hideout menu uses them as the background of its tiles.
/// </summary>
internal static class StationPictures
{
    private static readonly Dictionary<int, Sprite> Cache = new Dictionary<int, Sprite>();
    private static bool _logged;

    /// <summary>The sprite of the station (its area number), or null when the game has none.</summary>
    internal static Sprite Get(int area)
    {
        if (Cache.TryGetValue(area, out var known) && known != null)
        {
            return known;
        }

        try
        {
            var representation = Singleton<HideoutRepresentation>.Instance;
            var field = typeof(HideoutRepresentation).GetField("_areaDatas", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var datas = field?.GetValue(representation) as IEnumerable;
            if (datas == null)
            {
                return null;
            }

            var found = 0;
            foreach (AreaData data in datas)
            {
                var sprite = data?.Template?.AreaIcon;
                if (sprite != null)
                {
                    Cache[(int)data.Template.Type] = sprite;
                    found++;
                }
            }

            if (!_logged && found > 0)
            {
                _logged = true;
                Plugin.Log("TEST station pictures: " + found + " station sprite(s) found in the game's hideout data - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Station pictures: " + e.Message);
        }

        return Cache.TryGetValue(area, out var sprite2) ? sprite2 : null;
    }
}
