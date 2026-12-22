using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace Professional;

/// <summary>
/// Floating markers (author 2026-11-28, after Amandsense) at head height: at the doors of traders (the picture of a trader the player has met with the name under it, a red square with
/// "Unknown trader" for one he has not), at the door of the hideout (green, "Hideout"), at transits (green with the destination when the way is known, red "Unknown transit" when not) and
/// at the exits of the game (green with the name). Seen from the player's camera within Trader Marker Distance; dimmed behind walls and then seen from a third of the distance only; not shown
/// with a menu or the inventory open. Settings Trader Markers, Hideout Marker and Transit Markers in the Immersion Settings (all default on).
/// </summary>
internal static class TraderMarkers
{
    private static readonly Color Known = new Color(0.35f, 0.9f, 0.4f, 1f);
    private static readonly Color Unknown = new Color(0.95f, 0.3f, 0.3f, 1f);
    private static readonly Color Vex = new Color(0.9f, 0.3f, 0.9f, 1f); // magenta as on the raid map
    private static GUIStyle _style;
    private static float _logged;

    private sealed class Marker
    {
        public string Key, Text;
        public Vector3 Spot;
        public Color Color;
        public string Trader; // a met trader: the picture
    }

    private static readonly Dictionary<string, (float At, bool Blocked)> Sight = new Dictionary<string, (float, bool)>();
    private static int _mask = -1;

    // the transits and exits of the map are looked for every few seconds
    private static List<Marker> _places = new List<Marker>();
    private static float _scan;
    private static object _world;
    private static Acc _parameters, _id, _location;

    /// <summary>Whether the level's walls or ground lie between the camera and the place (looked at four times a second per place; the last 0.8 m before it do not count).</summary>
    private static bool Blocked(string key, Vector3 from, Vector3 to) => SightCheck.Blocked("t:" + key, from, to);

    private static bool Hidden()
    {
        if (!Plugin.IsInRaid() || Cursor.visible || TransitNotice.Active || MessagesPanel.IsOpen)
        {
            return true;
        }

        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        return player == null || player.HealthController == null || !player.HealthController.IsAlive || player.IsInventoryOpened || !DoorInteraction.Ready;
    }

    // what the scene has: found twice per raid at most (a search of the whole scene costs a quarter of a second, found 2026-11-28 with the time measurement: a hitch every 3 s), kept as it is
    private static readonly List<(int Id, string Dest, Vector3 Position)> RawTransits = new List<(int, string, Vector3)>();
    private static readonly List<(int Instance, string Name, Vector3 Position)> RawExits = new List<(int, string, Vector3)>();
    private static int _found;
    private static float _foundAt;

    /// <summary>The transits changed in the raid: the scene is searched again.</summary>
    internal static void Rescan()
    {
        _found = 0;
        _foundAt = -100f;
        _scan = 0f;
    }

    private static void Find()
    {
        _foundAt = Time.unscaledTime;
        _found++;
        RawTransits.Clear();
        RawExits.Clear();
        try
        {
            _parameters = _parameters ?? Acc.Of(typeof(TransitPoint), "parameters");
            foreach (var p in SceneObjects.Transits())
            {
                var parameters = _parameters?.GetValue(p);
                _id = _id ?? Acc.Of(parameters?.GetType(), "id");
                _location = _location ?? Acc.Of(parameters?.GetType(), "location");
                if (_id?.GetValue(parameters) is int id && _location?.GetValue(parameters) is string location)
                {
                    RawTransits.Add((id, FastTravel.Key(location), p.transform.position));
                }
            }

            foreach (var e in ZoneService.AllExitPoints())
            {
                // the points of the mod (hideout, traders) are shown by their doors
                if (e == null || !e.isActiveAndEnabled || (e.Settings?.Name ?? "").StartsWith("PRO_", StringComparison.OrdinalIgnoreCase) || e.name.StartsWith("PRO_", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // a native exit gets a marker only when a quest keeps it (author 2026-11-28, Screenshot Eastern Rocks); one that is linked shows as the transit it is
                if (!Professional.Core.Patches.NativeExitReport.QuestKeepsExit(e.Settings?.Name))
                {
                    continue;
                }

                var name = e.Settings?.Name;
                RawExits.Add((e.GetInstanceID(), string.IsNullOrEmpty(name) ? "Exit" : name.Localized(), e.transform.position));
            }
        }
        catch (Exception ex)
        {
            Plugin.Trace("Markers (transits): " + ex.Message);
        }
    }

    // transits and exits of the map (the state known / unknown is looked at every 3 s, the scene is not searched again)
    private static void Scan(GameWorld world, string here)
    {
        if (!Il2.Same(world, _world))
        {
            _found = 0;
            RawTransits.Clear();
            RawExits.Clear();
        }

        _world = world;
        _scan = Time.unscaledTime + 3f;
        if ((_found == 0 || (_found == 1 && Time.unscaledTime - _foundAt > 30f)) && Time.unscaledTime - _foundAt > 25f) // never more often than every 25 s (perf check 2026-11-28: 7 searches of 250 ms per raid)
        {
            Find();
        }

        var list = new List<Marker>();
        foreach (var (id, dest, position) in RawTransits)
        {
            if (string.IsNullOrEmpty(dest) || string.Equals(dest, here, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var known = Discovery.KnowsLink(here, dest);
            list.Add(new Marker { Key = "transit:" + id, Spot = position, Color = known ? Known : Unknown, Text = known ? FastTravel.MapName(dest) : "Unknown transit" });
        }

        foreach (var (instance, name, position) in RawExits)
        {
            // an exit that was linked (a transit stands at the same place, author 2026-11-28 screenshot: "Woods" and "Scav Checkpoint" one above the other): only the transit is shown
            var linked = false;
            foreach (var (_, _, transitPosition) in RawTransits)
            {
                if (Vector3.Distance(transitPosition, position) < 8f)
                {
                    linked = true;
                    break;
                }
            }

            if (linked)
            {
                continue;
            }

            list.Add(new Marker { Key = "exit:" + instance, Spot = position, Color = Known, Text = name });
        }

        _places = list;
    }

    private static List<Marker> Collect(GameWorld world, string here)
    {
        var all = new List<Marker>();
        foreach (var door in DoorInteraction.DoorsOnMap())
        {
            // head height above the ground; where the bound thing is big (a group of objects, the middle far from where the player stood when he bound it) the place in front of it is taken
            var spot = door.Spot;
            foreach (var entry in door.Entries)
            {
                if (entry == DoorBinds.Hideout)
                {
                    if (Plugin.HideoutMarkerOn)
                    {
                        all.Add(new Marker { Key = "door:" + door.Key + ":" + entry, Spot = spot, Color = Known, Text = "Hideout" });
                    }
                }
                else if (Plugin.TraderMarkersOn)
                {
                    var known = Discovery.KnowsTrader(entry);
                    all.Add(new Marker { Key = "door:" + door.Key + ":" + entry, Spot = spot, Color = known ? Known : Unknown, Text = known ? DoorInteraction.EntryName(entry) : "Unknown trader", Trader = known ? entry : null });
                }
            }
        }

        if (Plugin.TransitMarkersOn)
        {
            if (!Il2.Same(world, _world) || Time.unscaledTime > _scan)
            {
                Scan(world, here);
            }

            // the V-Ex points (author 2026-12-13): magenta with the name when discovered, red "Unknown V-Ex" when not; the exit of the game at the same place is not shown twice
            var vex = VexPoints.Points;
            foreach (var place in _places)
            {
                if (!place.Key.StartsWith("exit:", StringComparison.Ordinal) || !vex.Any(v => Vector3.Distance(v.At, place.Spot) < 12f))
                {
                    all.Add(place);
                }
            }

            foreach (var v in vex)
            {
                var known = Discovery.KnowsVex(here, v.Key);
                all.Add(new Marker { Key = "vex:" + v.Key, Spot = v.At, Color = known ? Vex : Unknown, Text = known ? "V-Ex " + v.Title : "Unknown V-Ex" });
            }
        }

        return all;
    }

    public static void Draw()
    {
        if (Event.current.type != EventType.Repaint || Hidden() || !(Plugin.TraderMarkersOn || Plugin.HideoutMarkerOn || Plugin.TransitMarkersOn))
        {
            return;
        }

        try
        {
            var camera = Camera.main;
            var world = Singleton<GameWorld>.Instance;
            var player = world.MainPlayer;
            if (camera == null)
            {
                return;
            }

            var range = Math.Max(10f, Plugin.TraderMarkerDistance);
            var scale = Screen.height / 1080f;
            _style = _style ?? new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperCenter, fontStyle = FontStyle.Bold, clipping = TextClipping.Overflow };
            _style.fontSize = Mathf.Max(11, Mathf.RoundToInt(16f * scale));
            var shown = 0;
            var sameSpot = new Dictionary<Vector3, float>(); // markers at one place hang one below the other
            foreach (var marker in Collect(world, FastTravel.CurrentMap()))
            {
                var point = marker.Spot + Vector3.up * 1.75f;
                var distance = Vector3.Distance(player.Position, point);
                if (distance > range)
                {
                    continue;
                }

                var screen = Il2.ToScreen(camera, point);
                if (screen.z <= 0f || screen.x < -50f || screen.x > Screen.width + 50f || screen.y < -50f || screen.y > Screen.height + 50f)
                {
                    continue;
                }

                // a wall in the way (a place inside a building): dimmed and seen from a third of the range only
                var blocked = Blocked(marker.Key, camera.transform.position, point);
                var reach = blocked ? range / 3f : range;
                if (distance > reach)
                {
                    continue;
                }

                var alpha = Mathf.Clamp01((reach - distance) / (reach * 0.2f)) * (blocked ? 0.35f : 1f);
                // far away only the coloured square, within 10 m the picture and the name (author 2026-11-28)
                var near = distance <= NearDistance;
                var top = Screen.height - screen.y - (near ? 32f : 6f) * scale; // the picture is centred on head height
                if (sameSpot.TryGetValue(marker.Spot, out var used))
                {
                    top += used;
                }

                var before = top;
                DrawOne(marker, screen.x, ref top, alpha, scale, near);
                sameSpot[marker.Spot] = (sameSpot.TryGetValue(marker.Spot, out var kept) ? kept : 0f) + (top - before);
                shown++;
            }

            if (shown > 0 && Time.unscaledTime - _logged > 30f)
            {
                _logged = Time.unscaledTime;
                Plugin.Log("TEST markers: " + shown + " place(s) marked within " + (int)range + " m - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Markers: " + e.Message);
        }
    }

    /// <summary>Within this distance (metres) a marker shows its picture and name, farther away only the coloured square.</summary>
    private const float NearDistance = 10f;

    private static void DrawOne(Marker marker, float x, ref float top, float alpha, float scale, bool near)
    {
        var previous = GUI.color;
        var size = 64f * scale;
        var color = marker.Color;
        if (!near)
        {
            var small = 12f * scale;
            GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha);
            GUI.DrawTexture(new Rect(x - small / 2f - 1f, top - 1f, small + 2f, small + 2f), Texture2D.whiteTexture);
            GUI.color = new Color(color.r, color.g, color.b, alpha);
            GUI.DrawTexture(new Rect(x - small / 2f, top, small, small), Texture2D.whiteTexture);
            GUI.color = previous;
            top += small + 4f;
            return;
        }

        if (marker.Trader != null)
        {
            // the trader's picture (the one of the trader screen) in a frame of the colour, the name under it; the frame alone until the picture is loaded
            var portrait = ZoneService.PortraitSprite(marker.Trader);
            var frame = new Rect(x - size / 2f, top, size, size);
            GUI.color = new Color(color.r, color.g, color.b, alpha);
            GUI.DrawTexture(new Rect(frame.x - 3f, frame.y - 3f, frame.width + 6f, frame.height + 6f), Texture2D.whiteTexture);
            GUI.color = new Color(0.1f, 0.1f, 0.1f, alpha);
            GUI.DrawTexture(frame, Texture2D.whiteTexture);
            if (portrait != null && portrait.texture != null)
            {
                GUI.color = new Color(1f, 1f, 1f, alpha);
                GUI.DrawTexture(frame, portrait.texture, ScaleMode.ScaleToFit);
            }

            top += size + 4f;
        }
        else
        {
            // a coloured square and the text
            var box = 12f * scale;
            GUI.color = new Color(0f, 0f, 0f, 0.6f * alpha);
            GUI.DrawTexture(new Rect(x - box / 2f - 1f, top - 1f, box + 2f, box + 2f), Texture2D.whiteTexture);
            GUI.color = new Color(color.r, color.g, color.b, alpha);
            GUI.DrawTexture(new Rect(x - box / 2f, top, box, box), Texture2D.whiteTexture);
            top += box + 2f;
        }

        var line = new Rect(x - 200f, top, 400f, _style.fontSize + 6f);
        var content = new GUIContent(marker.Text);
        GUI.color = Color.white;
        // a dark edge under the text keeps it readable on any ground
        GUI.contentColor = new Color(0f, 0f, 0f, 0.8f * alpha);
        GUI.Label(new Rect(line.x + 1f, line.y + 1f, line.width, line.height), content, _style);
        GUI.contentColor = new Color(color.r, color.g, color.b, alpha);
        GUI.Label(line, content, _style);
        GUI.contentColor = Color.white;
        GUI.color = previous;
        top += _style.fontSize + 10f;
    }
}
