using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// The interaction at a door the hideout or traders are bound to (step 3 of notes/PLAN-Tuerbindung.md, author 2026-11-25): looking at the door shows the prompt of the game with
/// what hangs on it: the hideout, and for every trader "Visit" (his screen) and "inventory and stash" (the rented stash). The crates stay as the fallback.
/// While a menu of the door is open the player is invisible and immortal (<see cref="DebugGhost"/>). The zones for the inventory (the hideout menu in the pocket menu tab, the traders of a
/// zone) count a door close by like a zone.
/// </summary>
internal static class DoorInteraction
{
    private const float LookDistance = 4f;
    private const float NearDistance = 5f;
    private const float BindRange = 8f;

    private static DoorBinds.State _state;
    private static string _stateMap;
    private static bool _loading;
    private static float _next;
    private static bool _ghostForMenu;
    private static float _menusClosedSince;
    private static string _promptKey;

    /// <summary>The bindings are read again (after a binding was changed).</summary>
    internal static void Reload()
    {
        _state = null;
    }

    /// <summary>The doors of this map with the hideout or traders (for the markers of the map).</summary>
    internal static List<DoorBinds.Bound> DoorsOnMap() => Here();

    internal static string EntryName(string id) => _state?.NameOf(id) ?? id;

    private static List<DoorBinds.Bound> Here()
    {
        var map = FastTravel.CurrentMap();
        return _state == null || _stateMap != map ? new List<DoorBinds.Bound>() : _state.Doors.Where(d => d.Map == map && d.Entries.Count > 0).ToList();
    }

    private static float DistanceTo(Player player, DoorBinds.Bound door) => Mathf.Min(Vector3.Distance(player.Position, door.Middle), Vector3.Distance(player.Position, door.Front));

    /// <summary>The doors of this map are read (the crates wait for it, else they would be put and taken away again at every start).</summary>
    internal static bool Ready => _state != null && _stateMap == FastTravel.CurrentMap();

    /// <summary>Every trader of the list is bound to a door of this map (the crate of their point is not needed any more); false for an empty list or while the doors are not read yet.</summary>
    internal static bool AllBound(List<string> traders)
    {
        if (traders == null || traders.Count == 0 || _state == null)
        {
            return false;
        }

        var bound = new HashSet<string>(Here().SelectMany(d => d.Entries));
        return traders.All(bound.Contains);
    }

    /// <summary>The player stands at a door the hideout is bound to.</summary>
    internal static bool NearHideoutDoor(Player player) => player != null && Here().Any(d => d.Entries.Contains(DoorBinds.Hideout) && DistanceTo(player, d) <= NearDistance);

    /// <summary>The traders bound to the doors the player stands at (null when none).</summary>
    internal static List<string> TradersNear(Player player)
    {
        if (player == null)
        {
            return null;
        }

        var ids = Here().Where(d => DistanceTo(player, d) <= NearDistance).SelectMany(d => d.Entries).Where(e => e != DoorBinds.Hideout).Distinct().ToList();
        return ids.Count == 0 ? null : ids;
    }

    private static async Task Load(string map)
    {
        _loading = true;
        try
        {
            var state = await DoorBinds.Load();
            if (state != null)
            {
                _state = state;
                _stateMap = map;
                Plugin.Log("Door interaction: " + Here().Count + " door(s) with a hideout or traders bound on " + map + ".");
                ProMarkers.RaiseChanged(); // the map draws the doors
            }
        }
        finally
        {
            _loading = false;
        }
    }

    private static readonly HashSet<string> Met = new HashSet<string>();
    private static string _metMap;

    /// <summary>
    /// Standing near the door of a trader (6 m) means meeting him (author 2026-11-28: the case trader at his door was not noticed): the server is told once per raid, so he is known from then on
    /// (the marker above his door turns green, the black board and the menus show him). Before, only the zones of the game and the inventory key at a trader did that.
    /// </summary>
    private static void MeetNear(Player player, List<DoorBinds.Bound> doors, string map)
    {
        if (_metMap != map)
        {
            _metMap = map;
            Met.Clear();
        }

        foreach (var door in doors)
        {
            var traders = door.Entries.Where(e => e != DoorBinds.Hideout && !Discovery.KnowsTrader(e) && !Met.Contains(map + "|" + door.Key + "|" + e)).ToList();
            if (traders.Count == 0 || DistanceTo(player, door) > 6f)
            {
                continue;
            }

            foreach (var trader in traders)
            {
                Met.Add(map + "|" + door.Key + "|" + trader);
            }

            _ = Discovery.Note(map, traders);
            Plugin.Log("TEST trader met at the door: " + string.Join(", ", traders.Select(t => _state?.NameOf(t) ?? t)) + " (" + door.Title + ") - ok.");
        }
    }

    internal static void Tick()
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null || !Plugin.IsInRaid())
        {
            ZoneService.ClearDoorPrompt();
            _promptKey = null;
            EndGhost();
            return;
        }

        GhostWatch();
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 0.1f;
        var map = FastTravel.CurrentMap();
        if (_state == null || _stateMap != map)
        {
            if (!_loading && map != null)
            {
                _ = Load(map);
            }

            return;
        }

        if (DebugMenu.Active || MessagesPanel.IsOpen || _ghostForMenu)
        {
            ZoneService.ClearDoorPrompt();
            _promptKey = null;
            return;
        }

        var doors = Here();
        MeetNear(player, doors, map);
        var key = doors.Count == 0 ? null : DebugMenu.DoorKeyInFront(LookDistance);
        // a door bound by a path can be a big group of objects (a case trader sat on "OUTDOOR" of customs): the prompt only counts near the place where it was bound (author 2026-11-27)
        var door = key == null ? null : doors.FirstOrDefault(d => d.Key == key && DistanceTo(player, d) <= BindRange);
        // a point set where the player stood (2 x 2 m, author 2026-12-12): standing in it is enough, no door to look at
        if (door == null)
        {
            door = doors.FirstOrDefault(d => DoorBinds.Inside(d, player.Position));
            key = door?.Key;
        }

        if (door == null)
        {
            ZoneService.ClearDoorPrompt();
            _promptKey = null;
            return;
        }

        if (_promptKey != key)
        {
            _promptKey = key;
            Plugin.Log("TEST door interaction: looking at " + door.Title + " with " + string.Join(", ", door.Entries.Select(e => _state.NameOf(e))) + " - ok.");
        }

        ZoneService.ShowDoorPrompt(key + "#" + StationLevels.Version, Entries(player, door)); // the menu is built again when a station was built
    }

    private static List<(string Label, Action Action)> Entries(Player player, DoorBinds.Bound door)
    {
        var list = new List<(string Label, Action Action)>();
        foreach (var entry in door.Entries)
        {
            var id = entry;
            var name = _state.NameOf(id);
            if (id == DoorBinds.Hideout)
            {
                list.Add(("Hideout: inventory and menu", () => Use(player, () => StashScreen.Show())));
            }
            else
            {
                list.Add(("Visit " + name, () => Use(player, () => ZoneService.OpenTraderAtDoor(id))));
                list.Add((name + ": inventory and stash", () => Use(player, () => _ = RentStashScreen.TryShow(id))));
            }
        }

        if (!door.Entries.Contains(DoorBinds.Hideout) && door.Entries.Any(id => Plugin.BedPrice(TraderLevel.Of(player, id)) != null))
        {
            // saving at a trader's door (author 2026-11-26): only where there is a bed (loyalty level 2 or more, no rented stash needed); the next raid goes on here
            // (the hideout has its own "Exit and save" in its menu)
            list.Add(("Exit and save", () => ZoneService.ExitAtDoorArmed(door))); // two presses, then straight out (author 2026-11-28)
        }

        return list;
    }

    /// <summary>Runs an action of the door: the player is invisible and immortal until its menus are closed.</summary>
    private static void Use(Player player, Action action)
    {
        try
        {
            _ghostForMenu = true;
            _menusClosedSince = 0f;
            DebugGhost.Begin(player);
            ZoneService.ClearDoorPrompt();
            action();
        }
        catch (Exception e)
        {
            Plugin.LogError("Door interaction: " + e);
            EndGhost();
        }
    }

    private static bool MenuOpen() => ZoneService.TraderScreenOpen || RentStashScreen.Active || StashScreen.Active || MessagesPanel.IsOpen;

    private static void GhostWatch()
    {
        if (!_ghostForMenu)
        {
            return;
        }

        if (MenuOpen())
        {
            _menusClosedSince = 0f;
            return;
        }

        if (_menusClosedSince == 0f)
        {
            _menusClosedSince = Time.unscaledTime;
        }
        else if (Time.unscaledTime - _menusClosedSince > 1.5f)
        {
            EndGhost();
        }
    }

    private static void EndGhost()
    {
        if (!_ghostForMenu)
        {
            return;
        }

        _ghostForMenu = false;
        if (!DebugMenu.Active)
        {
            DebugGhost.End();
        }
    }
}