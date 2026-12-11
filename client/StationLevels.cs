using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The levels of the hideout stations the player has built (author 2026-11-26: what he does not have, the menu does not show: no Repair without a workbench, no Gym without a gym).
/// Asked from the server (station overview, only built stations are in it) while the player stands at the hideout door and after building; the menus use the last answer.
/// Area numbers are those of the game (EAreaType).
/// </summary>
internal static class StationLevels
{
    internal const int WaterCloset = 2, WaterCollector = 6, MedStation = 7, Kitchen = 8, RestSpace = 9, Workbench = 10, IntelligenceCenter = 11, ScavCase = 14, PlaceOfFame = 16,
        BoozeGenerator = 19, BitcoinFarm = 20, Gym = 23, WeaponStand = 24, WeaponStandSecondary = 25, EquipmentPresetsStand = 26, CircleOfCultists = 27;

    private static Dictionary<int, int> _levels = new Dictionary<int, int>();
    private static float _next;
    private static bool _busy;

    /// <summary>Counts up whenever the built stations changed, so a menu built before can be built again.</summary>
    internal static int Version { get; private set; }

    /// <summary>The server has answered at least once.</summary>
    internal static bool Known { get; private set; }

    internal static void Invalidate() => _next = 0f;

    private static bool _wasNear;

    /// <summary>Asks the server only while the player stands at the hideout door (the menu is only there): at once when he arrives, and after building or a change of the levels (no timer); asked again after 5 s only when the answer failed.</summary>
    internal static void Tick()
    {
        if (!Plugin.IsInRaid())
        {
            _wasNear = false;
            return;
        }

        var near = DoorInteraction.NearHideoutDoor(Comfort.Common.Singleton<EFT.GameWorld>.Instance?.MainPlayer);
        if (near && !_wasNear)
        {
            _next = 0f; // arrived: the levels are asked for now
        }

        _wasNear = near;
        if (!near || _busy || Time.unscaledTime < _next)
        {
            return;
        }

        _next = float.MaxValue; // answered: not asked again until he arrives anew or a build calls Invalidate
        Fetch();
    }

    /// <summary>At least one of the stations is built (level 1 or more).</summary>
    internal static bool Has(params int[] areas) => areas.Any(a => _levels.TryGetValue(a, out var level) && level > 0);

    private static async void Fetch()
    {
        _busy = true;
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/station/overview", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                _next = Time.unscaledTime + 5f;
                return;
            }

            var map = new Dictionary<int, int>();
            foreach (var area in reply["Areas"] as JArray ?? new JArray())
            {
                map[(int)area["Area"]] = (int)area["Level"];
            }

            if (!Known || map.Count != _levels.Count || map.Any(p => !_levels.TryGetValue(p.Key, out var level) || level != p.Value))
            {
                _levels = map;
                Known = true;
                Version++;
                Plugin.Log("TEST station levels: " + map.Count + " station(s) built (" + string.Join(", ", map.OrderBy(p => p.Key).Select(p => p.Key + "=" + p.Value)) + ") - the menu shows only what is built - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Station levels: " + e.Message);
            _next = Time.unscaledTime + 5f;
        }
        finally
        {
            _busy = false;
        }
    }
}
