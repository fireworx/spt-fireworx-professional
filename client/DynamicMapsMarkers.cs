using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using DynamicMaps.Data;
using DynamicMaps.DynamicMarkers;
using DynamicMaps.UI;
using DynamicMaps.UI.Components;
using DynamicMaps.Utils;
using EFT.InventoryLogic;
using HarmonyLib;
using MapMarker = DynamicMaps.UI.Components.MapMarker;
using UnityEngine;

namespace Professional;

/// <summary>
/// The markers of <see cref="ProMarkers"/> on the map of the DynamicMaps mod: its own marker provider is added when the map reads its settings. The only part of the
/// add-on that touches the types of DynamicMaps, so it is entered only when that mod is loaded.
/// </summary>
internal static class DynamicMapsMarkers
{
    private static bool _done;
    private static int _tries;
    private static float _next;

    /// <summary>Called every frame: looks for the mod and, once it is loaded, hooks it (a few tries).</summary>
    internal static void Tick()
    {
        if (_done || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 5f;
        if (++_tries > 12)
        {
            _done = true;
            return;
        }

        if (!AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "DynamicMaps"))
        {
            return;
        }

        _done = true;
        try
        {
            Install();
        }
        catch (Exception e)
        {
            Plugin.LogError("DynamicMaps markers could not be installed: " + e.Message);
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Install()
    {
        var method = AccessTools.Method(typeof(ModdedMapScreen), "ReadConfig");
        if (method == null)
        {
            Plugin.Log("DynamicMaps found, but its map screen has no ReadConfig: no markers of ours on its map.");
            return;
        }

        var harmony = new Harmony("pro.dynamicmaps.markers");
        harmony.Patch(method, postfix: new HarmonyMethod(typeof(DynamicMapsMarkers), nameof(AfterReadConfig)));

        // the locked door markers of its map data are taken away when they are made (setting Hide Unknown Doors On Map); the known doors are drawn by the provider below
        var add = AccessTools.Method(typeof(MapView), "AddMapMarker", new[] { typeof(MapMarkerDef) });
        if (add != null)
        {
            harmony.Patch(add, postfix: new HarmonyMethod(typeof(DynamicMapsMarkers), nameof(AfterAddMarker)));
        }
        // the transit markers of its map data (StaticMarkers, "Transit to <map>", from tarkov.dev) are the ones drawn on its map (author 2026-11-26): they are kept by our rule (only the ways you know, setting
        // Only Used Transits On Map) and shown in the raid; its own TransitMarkerProvider is switched off (DynamicMapsCompat), so there is one marker per transit
        var load = AccessTools.Method(typeof(MapView), "LoadMap", new[] { typeof(MapDef) });
        if (load != null)
        {
            harmony.Patch(load, prefix: new HarmonyMethod(typeof(DynamicMapsMarkers), nameof(BeforeLoadMap)));
        }

        Plugin.Log("DynamicMaps found: our own markers and the bodies of the kept loot are drawn on its map.");
    }

    /// <summary>The positions (map coordinates: x, z of the world, height) of the locked doors of its map data, by key; filled when DynamicMaps makes them.</summary>
    internal static readonly Dictionary<string, List<Vector3>> StaticDoors = new Dictionary<string, List<Vector3>>();

    private static int _staticTransitsLogged;

    /// <summary>The map a static transit marker leads to, from its text ("Transit to The Lab").</summary>
    private static string TransitTarget(string text)
    {
        var name = (text ?? "").Trim();
        if (name.StartsWith("Transit to ", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring("Transit to ".Length).Trim();
        }

        if (name.Equals("The Lab", StringComparison.OrdinalIgnoreCase))
        {
            return "laboratory";
        }

        return FastTravel.MapKeys().FirstOrDefault(k => string.Equals(FastTravel.MapName(k), name, StringComparison.OrdinalIgnoreCase) || string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The transit markers of the map data that are shown (map, destination, place).</summary>
    internal static readonly HashSet<(string Map, string Target, Vector2 At)> Kept = new HashSet<(string, string, Vector2)>();

    private static void BeforeLoadMap(MapDef mapDef)
    {
        try
        {
            var here = FastTravel.Key(mapDef?.MapInternalNames?.FirstOrDefault());
            var kept = 0;
            var removed = 0;
            foreach (var marker in mapDef?.StaticMarkers?.Where(m => m != null && m.Category == "Transit").ToList() ?? new List<MapMarkerDef>())
            {
                var target = TransitTarget(marker.Text);
                if (Plugin.OnlyUsedTransits && target != null && !Discovery.KnowsLink(here, target))
                {
                    mapDef.StaticMarkers.Remove(marker);
                    removed++;
                    continue;
                }

                // a way that was moved (Transit Editor) is not where the map data has it: that marker goes, ours is drawn at the point
                var points = FastTravel.ServerPoints.Where(p => target != null && string.Equals(p.From, here, StringComparison.OrdinalIgnoreCase) && string.Equals(p.To, target, StringComparison.OrdinalIgnoreCase)).ToList();
                if (points.Count > 0 && !points.Any(p => Vector2.Distance(new Vector2(p.Position.x, p.Position.z), new Vector2(marker.Position.x, marker.Position.y)) < 15f))
                {
                    mapDef.StaticMarkers.Remove(marker);
                    removed++;
                    continue;
                }

                marker.ShowInRaid = true;
                kept++;
                Kept.Add((here, target, new Vector2(marker.Position.x, marker.Position.y)));
            }

            if ((kept > 0 || removed > 0) && _staticTransitsLogged++ < 12)
            {
                Plugin.Log("DynamicMaps: " + here + ": " + kept + " transit marker(s) of the map data shown in the raid, " + removed + " left out (way not known).");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Static transit markers: " + e.Message);
        }
    }
    private static void AfterAddMarker(MapView __instance, MapMarkerDef markerDef, MapMarker __result)
    {
        try
        {
            if (Plugin.HideUnknownDoors && __result != null && markerDef != null && markerDef.Category == "LockedDoor")
            {
                // its position (map coordinates) is kept: a door we know without a height (first version) is put on its floor with it
                if (!string.IsNullOrEmpty(markerDef.AssociatedItemId))
                {
                    if (!StaticDoors.TryGetValue(markerDef.AssociatedItemId, out var list))
                    {
                        StaticDoors[markerDef.AssociatedItemId] = list = new List<Vector3>();
                    }

                    list.Add(markerDef.Position);
                }

                __instance.RemoveMapMarker(__result);
            }
        }
        catch (Exception)
        {
            // the marker stays
        }
    }

    private static void AfterReadConfig(ModdedMapScreen __instance)
    {
        try
        {
            __instance.AddRemoveMarkerProvider<ProMarkerProvider>(true);
        }
        catch (Exception e)
        {
            Plugin.LogError("DynamicMaps markers: " + e.Message);
        }
    }
}

public class ProMarkerProvider : IDynamicMarkerProvider
{
    private MapView _view;
    private readonly List<MapMarker> _markers = new List<MapMarker>();

    public ProMarkerProvider()
    {
        ProMarkers.Changed += Refresh;
        DynamicMapsCompat.DoorsChanged += Refresh;
    }

    public void OnShowOutOfRaid(MapView map)
    {
        _view = map;
        Clear();
    }

    public void OnHideOutOfRaid(MapView map)
    {
    }

    public void OnShowInRaid(MapView map)
    {
        _view = map;
        if (Plugin.DebugMenuEnabled)
        {
            _ = TransitEdit.Refresh(); // the points of the debug mode are read once the map is shown
        }

        Refresh();
    }

    public void OnHideInRaid(MapView map)
    {
    }

    public void OnRaidEnd(MapView map)
    {
        _view = map;
        Clear();
    }

    public void OnMapChanged(MapView map, MapDef mapDef)
    {
        _view = map;
        Refresh();
    }

    public void OnDisable(MapView map)
    {
        ProMarkers.Changed -= Refresh;
        DynamicMapsCompat.DoorsChanged -= Refresh;
        Clear();
    }

    private void Refresh()
    {
        Clear();
        if (_view == null || !GameUtils.IsInRaid())
        {
            return;
        }

        // a Loot marker at a body (set in its loot screen) makes the body gold, shot by the player or not; the marker itself is not drawn then, so there are not two markers
        var gold = new Color(1f, 0.84f, 0f);
        var lootMarkers = ProMarkers.User.Where(m => m.IsLoot).ToList();
        // setting Map Hides Stranger Bodies (author 2026-11-29): bodies of others only when the player has touched them
        var hide = Plugin.HideStrangerBodies;
        var corpses = UnityEngine.Object.FindObjectsOfType<EFT.Interactive.Corpse>().Where(c => c != null && !string.IsNullOrEmpty(c.PlayerProfileID)).ToList();
        // your own kills are drawn here, DynamicMaps' marker for them is switched off (no second mark on them): golden while not searched, red after that (author 2026-11-29)
        DynamicMapsCompat.ForceOwnCorpsesOff();
        var ownBodies = corpses.Where(c => Kills.Mine.Contains(c.PlayerProfileID)).ToList();
        var own = ownBodies.Select(c => c.transform.position).ToList();
        // searched = what the loot memory knows by the body itself (author 2026-11-30: remembered places showed bodies as searched where the player had never been, another bot had died near an old one)
        var touched = corpses.Where(c => SeenStore.Has("body:" + c.PlayerProfileID)).Select(c => c.transform.position).ToList();
        var grey = new Color(0.55f, 0.55f, 0.55f); // a stranger's body you have searched
        if (hide)
        {
            // searched bodies of this raid that are not part of the kept loot (DynamicMaps does not show them then)
            foreach (var position in touched.Where(p => !ProMarkers.Bodies.Any(b => Vector3.Distance(b.Position, p) <= ProMarkers.BodyReach)
                         && !own.Any(o => Vector3.Distance(o, p) <= ProMarkers.BodyReach)
                         && corpses.Any(c => Vector3.Distance(c.transform.position, p) <= ProMarkers.BodyReach))) // a body that is gone (rolling loot) leaves no marker behind
            {
                Add(position, "Body (searched)", "PRO Body", "Markers/skull.png", grey);
            }
        }

        var notLooted = 0;
        foreach (var body in ownBodies)
        {
            var position = body.transform.position;
            var marked = lootMarkers.Any(m => Vector3.Distance(m.Position, position) <= ProMarkers.BodyReach);
            var done = SeenStore.Has("body:" + body.PlayerProfileID);
            notLooted += done ? 0 : 1;
            Add(position, marked ? "Body (looted)" : done ? "Body (shot by you)" : "Body (shot by you, not looted)", marked ? "PRO Looted Body" : "PRO Killed Body", "Markers/skull.png", marked || !done ? gold : Color.red);
        }

        if (ownBodies.Count > 0)
        {
            Plugin.Log("TEST map bodies: " + ownBodies.Count + " own kill(s) on the map, " + notLooted + " not looted yet (gold) - ok.");
        }

        foreach (var (position, mine) in ProMarkers.Bodies)
        {
            if (own.Any(o => Vector3.Distance(o, position) <= ProMarkers.BodyReach))
            {
                continue; // drawn above
            }

            var looted = lootMarkers.Any(m => Vector3.Distance(m.Position, position) <= ProMarkers.BodyReach);
            var searched = !mine && touched.Any(p => Vector3.Distance(p, position) <= ProMarkers.BodyReach);
            if (hide && !mine && !looted && !searched)
            {
                continue;
            }

            Add(position, looted ? "Body (looted)" : mine ? "Body (shot by you)" : searched ? "Body (searched)" : "Body", looted ? "PRO Looted Body" : mine ? "PRO Killed Body" : "PRO Body", "Markers/skull.png", looted ? gold : mine ? (touched.Any(p => Vector3.Distance(p, position) <= ProMarkers.BodyReach) ? Color.red : gold) : searched ? grey : Color.white);
        }

        foreach (var crate in Airdrops.Landed)
        {
            Add(crate, "Airdrop", "PRO Airdrop", "Markers/airdrop.png", Color.white);
        }

        foreach (var marker in ProMarkers.User)
        {
            if (marker.IsLoot && ProMarkers.Bodies.Any(b => Vector3.Distance(b.Position, marker.Position) <= ProMarkers.BodyReach))
            {
                continue; // drawn as the gold body
            }

            Add(marker.Position, marker.IsLoot ? "Loot" : "POI", marker.IsLoot ? "PRO Loot" : "PRO Marker", marker.IsLoot ? "Markers/backpack.png" : "Markers/star.png", marker.IsLoot ? Color.cyan : Color.yellow);
        }

        // the hideout and the traders at their doors (author 2026-11-26): the hideout door always, the doors of the traders you have met (setting Only Met Traders), the zones of the old trader points are not drawn any more
        foreach (var door in DoorInteraction.DoorsOnMap())
        {
            if (door.Entries.Contains(DoorBinds.Hideout))
            {
                Add(door.Middle, "Hideout", "Extract", // the category of the map that shows its name when the layer is on top (author 2026-11-26)
                     "Markers/exit.png", gold);
            }

            var traders = door.Entries.Where(e => e != DoorBinds.Hideout && (!Plugin.OnlyMetTraders || Discovery.KnowsTrader(e))).Select(DoorInteraction.EntryName).ToList();
            if (traders.Count > 0)
            {
                Add(door.Middle, string.Join(", ", traders), "Extract", "Markers/door_with_key.png", Color.cyan);
            }
        }

        // our ways where they start on this map, unless a marker of the map data stands there already (author 2026-12-05: a moved transit was not on the map)
        var onMap = FastTravel.CurrentMap();
        foreach (var point in FastTravel.ServerPoints)
        {
            if (!string.Equals(point.From, onMap, StringComparison.OrdinalIgnoreCase) || (Plugin.OnlyUsedTransits && !Discovery.KnowsLink(point.From, point.To))
                || DynamicMapsMarkers.Kept.Any(k => string.Equals(k.Map, onMap, StringComparison.OrdinalIgnoreCase) && string.Equals(k.Target, point.To, StringComparison.OrdinalIgnoreCase) && Vector2.Distance(k.At, new Vector2(point.Position.x, point.Position.z)) < 15f))
            {
                continue;
            }

            Add(point.Position, "Transit to " + FastTravel.MapName(point.To), "Transit", "Markers/transit.png", Color.white);
        }

        // the debug mode (an admin, debug on): the transit points of this map and where the ways to it end: green when both points are there (and the way back, if it is expected), yellow when a point is missing
        if (Plugin.DebugMenuEnabled)
        {
            var here = FastTravel.CurrentMap();
            foreach (var t in TransitEdit.Cache)
            {
                var ok = t.HasArrival && (!t.TwoWay || t.HasReturn);
                if (t.Map == here && Plugin.DebugTransitMarkers)
                {
                    Add(t.Position, "Transit to " + FastTravel.MapName(t.Dest) + " - " + (ok ? "ok" : !t.HasArrival ? "arrival missing" : "way back missing"), "Transit", "Markers/star.png", ok ? Color.green : Color.yellow);
                }

                if (t.Dest == here && t.HasArrival && Plugin.DebugArrivalMarkers)
                {
                    Add(t.Arrival, "Arrival from " + FastTravel.MapName(t.Map) + (ok ? "" : " - way back missing"), "Transit", "Markers/star.png", ok ? Color.green : Color.yellow);
                }
            }
        }

        // the locked doors the player has looked at: red without the key, green with it (in the pack, in the pockets or in the key ring)
        if (Plugin.HideUnknownDoors)
        {
            var doors = DynamicMapsCompat.DoorsOf(FastTravel.CurrentMap());
            var owned = OwnedKeys();
            foreach (var (key, looked) in doors)
            {
                var world = looked;
                if (DynamicMapsMarkers.StaticDoors.TryGetValue(key, out var statics))
                {
                    // the door of the map data nearest to the one looked at (within 6 m): its position and height are the ones of the map
                    var best = statics.OrderBy(s => (s.x - looked.x) * (s.x - looked.x) + (s.y - looked.z) * (s.y - looked.z)).First();
                    if ((best.x - looked.x) * (best.x - looked.x) + (best.y - looked.z) * (best.y - looked.z) <= 36f)
                    {
                        world = new Vector3(best.x, best.z, best.y);
                    }
                }

                var has = owned.Contains(key);
                Add(world, "Door - " + KeyName(key), "PRO Door", has ? "Markers/door_with_key.png" : "Markers/door_with_lock.png", has ? Color.green : Color.red);
            }

            if (!_doorsLogged || _doorsLogged && doors.Count != _lastDoors)
            {
                _doorsLogged = true;
                _lastDoors = doors.Count;
                Plugin.Log("TEST map doors: " + doors.Count + " known door(s) drawn by the add-on, the locked door markers of DynamicMaps are left out - ok.");
            }
        }
    }

    private static bool _doorsLogged;
    private static int _lastDoors;

    private static HashSet<string> OwnedKeys()
    {
        var owned = new HashSet<string>(Keyring.Tpls());
        try
        {
            var equipment = EFT.GamePlayerOwner.MyPlayer?.Inventory?.Equipment;
            foreach (var item in equipment?.GetAllItems() ?? new Item[0])
            {
                owned.Add(item.StringTemplateId);
            }
        }
        catch (Exception)
        {
            // the ring alone
        }

        return owned;
    }

    private static string KeyName(string key)
    {
        try
        {
            var item = Comfort.Common.Singleton<EFT.ItemFactory>.Instance.CreateItem(EFT.MongoID.Generate(), key, null);
            return EFT.LocalizationExtensions.Localized(item.ShortName);
        }
        catch (Exception)
        {
            return "key";
        }
    }

    // The map takes map coordinates (x, z, y), like its own MathUtils.ConvertToMapPosition.
    private void Add(Vector3 position, string text, string category, string image, Color color)
    {
        try
        {
            var marker = _view.AddMapMarker(new MapMarkerDef { Text = text, ImagePath = image, Position = new Vector3(position.x, position.z, position.y), Category = category, Color = color, ShowInRaid = true });
            if (marker != null)
            {
                _markers.Add(marker);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("DynamicMaps markers: " + e.Message);
        }
    }

    private void Clear()
    {
        foreach (var marker in _markers)
        {
            try
            {
                _view?.RemoveMapMarker(marker);
            }
            catch (Exception)
            {
                // the marker is gone already
            }
        }

        _markers.Clear();
    }
}