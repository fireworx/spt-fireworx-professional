using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.UI;
using UnityEngine;

namespace Professional;

/// <summary>
/// A signal for the things the player has not seen yet (author 2026-11-26): coming near (setting POI Notice Distance, 40 m) the door of a trader he has not met, or a transit whose way he does not
/// know, plays a sound and shows "You are near a POI." each time he comes in (again after he went 10 m further away). Nothing tells what it is, so the discovery stays one.
/// </summary>
internal static class PoiNotice
{
    /// <summary>The places the player is near now: he is told when he comes in, again when he comes back after leaving (10 m further than the distance).</summary>
    private static readonly HashSet<string> Told = new HashSet<string>();
    private static float _next, _scan;
    private static int _scans;
    private static object _world;
    private static List<(int Id, Vector3 Position, string Dest)> _transits = new List<(int, Vector3, string)>();
    private static FieldInfo _parameters, _id, _location;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 1f;
        var distance = Plugin.PoiDistance;
        var world = Singleton<GameWorld>.Instance;
        if (distance <= 0f || world == null || !Plugin.IsInRaid() || TransitNotice.Active || MessagesPanel.IsOpen)
        {
            return;
        }

        if (!ReferenceEquals(world, _world))
        {
            _world = world;
            Told.Clear();
            _scan = 0f;
            _scans = 0;
        }

        var player = world.MainPlayer;
        if (player == null || Singleton<AbstractGame>.Instance?.Status != GameStatus.Started)
        {
            return;
        }

        try
        {
            var here = FastTravel.CurrentMap();
            if (!DoorInteraction.Ready)
            {
                return;
            }

            foreach (var door in DoorInteraction.DoorsOnMap())
            {
                var unseen = door.Entries.Any(e => e != DoorBinds.Hideout && !Discovery.KnowsTrader(e));
                if (!unseen)
                {
                    continue;
                }

                var d = Vector3.Distance(player.Position, door.Middle);
                if (d > distance + 10f)
                {
                    Told.Remove("door:" + door.Key);
                }
                else if (d <= distance && Told.Add("door:" + door.Key))
                {
                    Signal("trader door " + door.Title);
                    return;
                }
            }

            // the scene is searched twice per raid (a search of the whole scene costs a quarter of a second: a hitch every 10 s before, found with the time measurement 2026-11-28)
            if (Time.unscaledTime > _scan && _scans < 2)
            {
                _scans++;
                _scan = Time.unscaledTime + 30f;
                _parameters = _parameters ?? typeof(EFT.Interactive.TransitPoint).GetField("parameters", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                var list = new List<(int, Vector3, string)>();
                foreach (var p in UnityEngine.Object.FindObjectsOfType<EFT.Interactive.TransitPoint>())
                {
                    var parameters = _parameters?.GetValue(p);
                    _id = _id ?? parameters?.GetType().GetField("id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    _location = _location ?? parameters?.GetType().GetField("location", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                    if (_id?.GetValue(parameters) is int id && _location?.GetValue(parameters) is string location)
                    {
                        list.Add((id, p.transform.position, FastTravel.Key(location)));
                    }
                }

                _transits = list;
            }

            foreach (var (id, position, dest) in _transits)
            {
                if (string.IsNullOrEmpty(dest) || string.Equals(dest, here, StringComparison.OrdinalIgnoreCase) || Discovery.KnowsLink(here, dest))
                {
                    continue;
                }

                var d = Vector3.Distance(player.Position, position);
                if (d > distance + 10f)
                {
                    Told.Remove("transit:" + id);
                }
                else if (d <= distance && Told.Add("transit:" + id))
                {
                    Signal("transit " + id);
                    return;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("POI notice: " + e.Message);
        }
    }

    private static void Signal(string what)
    {
        try
        {
            // the sound of a new message of the menu (author 2026-11-26)
            Singleton<GUISounds>.Instance?.PlayChatSound(ESocialNetworkSoundType.IncomingMessage);
        }
        catch (Exception)
        {
            // no sound
        }

        NotificationGate.Message("You are near a POI.");
        Plugin.Log("TEST POI notice: near " + what + " (not seen yet) - ok.");
    }
}