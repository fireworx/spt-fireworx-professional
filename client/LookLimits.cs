using System;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// How far the head turns to the left and right in free look (author 2026-12-14): up to 100 degrees each way; 0 = the game's own limit. Only the turn to the sides (up and down stays
/// the game's). The limit is the game's hard setting MOUSE_LOOK_HORIZONTAL_LIMIT (from / to in degrees); the game's value is kept the first time it is read, so 0 puts it back.
/// Set when the setting changes and at the start of each raid.
/// </summary>
internal static class LookLimits
{
    private static Vector2? _gameHorizontal;
    private static object _world;
    private static string _told;

    internal static void Apply()
    {
        try
        {
            var settings = EFTHardSettings.Instance;
            if (settings == null)
            {
                return;
            }

            _gameHorizontal ??= settings.MOUSE_LOOK_HORIZONTAL_LIMIT;
            var h = Plugin.FreeLookHorizontal;
            var horizontal = h > 0 ? new Vector2(-h, h) : _gameHorizontal.Value;
            settings.MOUSE_LOOK_HORIZONTAL_LIMIT = horizontal;
            var text = "left / right " + horizontal.x.ToString("0") + " / " + horizontal.y.ToString("0") + " (game " + _gameHorizontal.Value.x.ToString("0") + " / " + _gameHorizontal.Value.y.ToString("0")
                       + "; the game's tilt angles " + settings.MinTiltAngle.ToString("0.##") + " / " + settings.MaxTiltAngle.ToString("0.##") + ")";
            if (text != _told)
            {
                _told = text;
                Plugin.Log("TEST free look: the head turns " + text + " - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Free look limits: " + e.Message);
        }
    }


    /// <summary>At the start of each raid the limits are set again (the game may have read its settings anew).</summary>
    internal static void Tick()
    {
        var world = Singleton<GameWorld>.Instantiated ? (object)Singleton<GameWorld>.Instance : null;
        if (world == null || Il2.Same(world, _world))
        {
            return;
        }

        _world = world;
        Apply();
    }
}
