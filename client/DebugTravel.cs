using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Debug fast travel (config "Z Debug" - "Debug Travel", off by default; key F3): a list of every trader point and the hideout,
/// grouped by map. On the map you stand on the player is put there at once (Teleport); on another map a free transit starts that reports the
/// point's identifier as its exit name, and Profi's server spawns the player at that exfil (see <c>ProDebugTravel</c>). Profi
/// itself is not changed and its state is not written.
/// </summary>
internal static class DebugTravel
{
    private const string HideoutPicture = "59faff1d86f7746c51718c9c";
    private const string TraderPicture = "5449016a4bdc2d6f028b456f"; // roubles

    private static bool _busy;
    private static float _grace;

    /// <summary>True while the list is open (Escape closes it).</summary>
    internal static bool Active { get; private set; }

    private sealed class Entry
    {
        public string Kind, Map, Id;
        public List<string> TraderIds = new List<string>();
        /// <summary>The name shown and told (a V-Ex point); else the traders or the hideout.</summary>
        public string Name;
        public bool HasPos;
        public Vector3 Pos;
    }

    // the target of a transit that is under way: on arrival the distance to it goes into the log (proves where Profi put the player)
    private static Entry _pending;
    private static float _pendingUntil;
    private static float _pendingSeen;

    private static void CheckArrival()
    {
        if (_pending == null)
        {
            return;
        }

        if (Time.unscaledTime > _pendingUntil)
        {
            Plugin.Log("Debug travel: no arrival on " + _pending.Map + " seen within 5 minutes, check dropped.");
            _pending = null;
            return;
        }

        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null || !Plugin.IsInRaid() || FastTravel.CurrentMap() != _pending.Map)
        {
            _pendingSeen = 0f; // still loading, or still on the old map
            return;
        }

        if (_pendingSeen == 0f)
        {
            _pendingSeen = Time.unscaledTime;
        }

        if (Time.unscaledTime - _pendingSeen < 2f)
        {
            return; // the spawn has settled
        }

        if (_pending.Kind == "door" && _pending.HasPos)
        {
            // a door of another map: the transit ends at the arrival point of the map, from there the player goes to the place in front of the door
            var target = _pending.Pos;
            if (_pending.Name != null && Physics.Raycast(target + new Vector3(0f, 6f, 0f), Vector3.down, out var ground, 20f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
            {
                target = ground.point; // a V-Ex point of the map data: its height may be a little off
            }

            player.Teleport(target + new Vector3(0f, 0.2f, 0f));
        }

        var position = player.Position;
        var distance = _pending.HasPos ? Vector3.Distance(position, _pending.Pos) : -1f;
        Plugin.Log("Debug travel: arrived on " + _pending.Map + " at " + position + ", " + (distance < 0f ? "target position unknown" : distance.ToString("0.0") + " m from " + _pending.Id + " at " + _pending.Pos)
            + (distance >= 0f ? (distance <= 8f ? " (at the point)." : " (NOT at the point).") : "."));
        _pending = null;
    }

    internal static void Tick()
    {
        CheckArrival();
        if (Active && !MessagesPanel.IsOpen && Time.unscaledTime > _grace)
        {
            Active = false;
        }

        if (!Plugin.DebugTravelEnabled || !Il2.Down(Plugin.DebugTravelKey) || !Plugin.IsInRaid() || Singleton<GameWorld>.Instance?.MainPlayer == null)
        {
            return;
        }

        if (MessagesPanel.IsOpen)
        {
            if (Active)
            {
                Close();
            }

            return;
        }

        if (!_busy && Cursor.lockState == CursorLockMode.Locked)
        {
            Open();
        }
    }

    internal static void Close()
    {
        MessagesPanel.Close();
        Active = false;
    }

    private static Item Picture(string tpl)
    {
        try
        {
            return ItemTile.FromTpl(tpl);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static async void Open()
    {
        _busy = true;
        try
        {
            var reply = await ProServer.Ask("/pro/debugtravel/list");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Debug travel: the list failed: " + reply["Error"]);
                NotificationGate.Warn("Debug travel: the list could not be read (see the log).");
                return;
            }

            var entries = (reply["Entries"] as JArray ?? new JArray()).Select(e => new Entry
            {
                Kind = (string)e["Kind"],
                Map = (string)e["Map"],
                Id = (string)e["Id"],
                TraderIds = (e["TraderIds"] as JArray ?? new JArray()).Select(t => (string)t).ToList(),
                HasPos = (bool?)e["HasPos"] ?? false,
                Pos = new Vector3((float?)e["X"] ?? 0f, (float?)e["Y"] ?? 0f, (float?)e["Z"] ?? 0f),
            }).ToList();

            var here = FastTravel.CurrentMap();
            var groups = new List<MessagesPanel.Group>();
            foreach (var map in entries.Select(e => e.Map).Distinct().OrderBy(m => m == here ? 0 : 1).ThenBy(m => FastTravel.MapName(m)))
            {
                var group = new MessagesPanel.Group { Key = map, Name = FastTravel.MapName(map) + (map == here ? "  (here)" : "") };
                foreach (var entry in entries.Where(e => e.Map == map).OrderBy(e => e.Kind == "hideout" ? 0 : 1).ThenBy(e => e.Id))
                {
                    var target = entry;
                    var teleport = map == here && entry.HasPos;
                    group.Rows.Add(new MessagesPanel.Row
                    {
                        Item = Picture(entry.Kind == "hideout" ? HideoutPicture : TraderPicture),
                        Label = entry.Kind == "hideout" ? "Hideout" : string.Join(", ", entry.TraderIds.Select(ZoneService.TraderName)) + (entry.Kind == "door" ? (entry.Id != null && entry.Id.StartsWith(DoorBinds.SpotPrefix, StringComparison.Ordinal) ? "  (point)" : "  (door)") : ""),
                        Note = teleport ? "teleport" : entry.Kind == "door" ? "transit, then to the door" : "transit",
                        Verb = "GO",
                        NoBulk = true,
                        Act = () =>
                        {
                            Go(target, teleport);
                            return Task.FromResult(false);
                        },
                    });
                }

                AddVex(group, map);
                AddWays(group, map, here);
                groups.Add(group);
            }

            // maps without a point (Reserve has no trader and no hideout; author 2026-11-25): the transit to the map, the arrival point of Profi (static_transitions.json) is where it ends
            foreach (var key in FastTravel.MapKeys().Where(k => k != here && !entries.Any(e => e.Map == k)).OrderBy(k => FastTravel.MapName(k)))
            {
                var map = key;
                var group = new MessagesPanel.Group { Key = map, Name = FastTravel.MapName(map) };
                AddVex(group, map);
                AddWays(group, map, here);
                groups.Add(group);
            }

            // the V-Ex points of this map (author 2026-12-13): a teleport into the zone, discovered or not; in the group of this map, no section of their own
            if (VexPoints.Points.Count > 0)
            {
                var vex = groups.FirstOrDefault(g => g.Key == here);
                var made = vex == null;
                vex ??= new MessagesPanel.Group { Key = here, Name = FastTravel.MapName(here) + "  (here)" };
                var me = GamePlayerOwner.MyPlayer;
                var at = 0;
                foreach (var point in VexPoints.Points.OrderBy(p => me != null ? Vector3.Distance(p.At, me.Position) : 0f))
                {
                    var p = point;
                    vex.Rows.Insert(Math.Min(at++, vex.Rows.Count), new MessagesPanel.Row
                    {
                        Item = Picture("62a0a124de7ac81993580542"),
                        Label = "V-Ex " + p.Title + (p.ByHand ? "  (set by hand)" : "") + (me != null ? "   " + Vector3.Distance(p.At, me.Position).ToString("0") + " m" : "") + (Discovery.KnowsVex(here, p.Key) ? "" : "   (not discovered)"),
                        Note = "teleport into the V-Ex point",
                        Verb = "GO",
                        NoBulk = true,
                        Act = () =>
                        {
                            Close();
                            Plugin.Log("Debug travel: teleport to the V-Ex point " + p.Title + " at " + p.At + ".");
                            GamePlayerOwner.MyPlayer?.Teleport(p.At + new Vector3(0f, 0.2f, 0f));
                            NotificationGate.Message("Debug travel: V-Ex " + p.Title + ".");
                            return Task.FromResult(false);
                        },
                    });
                }

                if (made)
                {
                    groups.Insert(0, vex);
                }
            }

            if (groups.Count == 0)
            {
                NotificationGate.Warn("Debug travel: the server lists no trader points or hideout.");
                return;
            }

            groups.Add(TimeGroup());
            groups.AddRange(KnownGroups(entries));

            Active = true;
            _grace = Time.unscaledTime + 5f;
            Plugin.Log("Debug travel: " + entries.Count + " point(s) on " + groups.Count + " map(s), standing on " + here + ".");
            MessagesPanel.Open("DEBUG TRAVEL", "MAPS", "GO", groups, null, false);
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug travel: " + e);
            NotificationGate.Warn("Debug travel failed (see the log).");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>
    /// The ways of a map in the list (author 2026-11-28), after the trader points and the hideout: the transits that leave the map (named by where they lead; GO puts you at the point), the
    /// arrivals of the ways that end on the map (where you land when you enter it that way), and the random spawn (not on the map you stand on). No key or card is asked.
    /// </summary>
    private static void AddWays(MessagesPanel.Group group, string map, string here)
    {
        foreach (var p in FastTravel.ServerPoints.Where(p => string.Equals(p.From, map, StringComparison.OrdinalIgnoreCase)).OrderBy(p => FastTravel.MapName(p.To)))
        {
            var point = p;
            var teleport = map == here;
            group.Rows.Add(new MessagesPanel.Row
            {
                Item = Picture(TraderPicture),
                Label = "Transit to " + FastTravel.MapName(point.To),
                Note = (teleport ? "teleport to the point" : "transit, then to the point") + (point.Random ? ", ends at a random spawn" : point.HasArrival ? "" : ", no end set: does nothing"),
                Verb = "GO",
                NoBulk = true,
                Act = () =>
                {
                    GoTo(map, teleport, point.Position, point.Id, "transit point " + point.Id);
                    return Task.FromResult(false);
                },
            });
        }

        foreach (var p in FastTravel.ServerPoints.Where(p => string.Equals(p.To, map, StringComparison.OrdinalIgnoreCase) && p.HasArrival && !p.Random).OrderBy(p => FastTravel.MapName(p.From)))
        {
            var point = p;
            var teleport = map == here;
            group.Rows.Add(new MessagesPanel.Row
            {
                Item = Picture(TraderPicture),
                Label = "Arrival from " + FastTravel.MapName(point.From),
                Note = teleport ? "teleport to where the way ends" : "transit, lands where the way from " + FastTravel.MapName(point.From) + " ends",
                Verb = "GO",
                NoBulk = true,
                Act = () =>
                {
                    var at = point.Arrival;
                    GoTo(map, teleport, at, "debug-at:" + at.x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ";" + at.y.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ";"
                        + at.z.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ";0", "arrival from " + point.From);
                    return Task.FromResult(false);
                },
            });
        }

        if (map != here)
        {
            group.Rows.Add(new MessagesPanel.Row
            {
                Item = Picture(TraderPicture),
                Label = "Random spawn",
                Note = "transit, a random spawn point",
                Verb = "GO",
                NoBulk = true,
                Act = () =>
                {
                    GoTo(map, false, Vector3.zero, "debug-random", "random spawn point");
                    return Task.FromResult(false);
                },
            });
        }
    }

    private static void GoTo(string map, bool teleport, Vector3 position, string exitName, string what)
    {
        Close();
        Plugin.Log("Debug travel: " + (teleport ? "teleport" : "transit") + " to " + map + ", " + what + ".");
        if (teleport)
        {
            GamePlayerOwner.MyPlayer?.Teleport(position + new Vector3(0f, 0.2f, 0f));
            return;
        }

        _ = FastTravel.TravelTo(map, exitName);
    }

    /// <summary>A group of the list that only moves the time (author 2026-11-24): the clock of the raid and the time of the hideout (productions, rentals, the age of the kept loot) like sleeping, but no energy or water is used.</summary>
    private static MessagesPanel.Group TimeGroup()
    {
        var group = new MessagesPanel.Group { Key = "time", Name = "Time (clock only, no needs)" };
        void Add(string label, Func<double> hours)
        {
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = label,
                Note = RaidClock.Now() is DateTime now ? "now " + now.ToString("HH:mm") : "",
                Verb = "SET",
                NoBulk = true,
                Act = () =>
                {
                    _ = AdvanceTime(hours());
                    return Task.FromResult(false);
                },
            });
        }

        foreach (var h in new[] { 1, 3, 6, 12, 24 })
        {
            var hours = h;
            Add("+" + hours + " hour" + (hours == 1 ? "" : "s"), () => hours);
        }

        Add("Until 06:00", () => RaidClock.Now() is DateTime now ? RestWindow.HoursUntil(now, 6) : 0);
        Add("Until 21:00", () => RaidClock.Now() is DateTime now ? RestWindow.HoursUntil(now, 21) : 0);
        return group;
    }

    /// <summary>The debug menu of what is known (author 2026-11-24): maps, the transits between them and the traders can be switched on and off by hand.</summary>
    private static List<MessagesPanel.Group> KnownGroups(List<Entry> entries)
    {
        var maps = new MessagesPanel.Group { Key = "known-maps", Name = "Known maps (debug)" };
        foreach (var key in FastTravel.MapKeys().OrderBy(k => FastTravel.MapName(k)))
        {
            var id = key;
            var known = Discovery.KnowsMap(id);
            maps.Rows.Add(KnownRow(FastTravel.MapName(id), known, () => SetKnown("map", id, "", !known)));
        }

        var links = new MessagesPanel.Group { Key = "known-links", Name = "Known transits (debug)" };
        foreach (var (a, b) in FastTravel.LinkPairs())
        {
            var first = a;
            var second = b;
            var known = Discovery.KnowsLink(first, second);
            links.Rows.Add(KnownRow(FastTravel.MapName(first) + "  <->  " + FastTravel.MapName(second), known, () => SetKnown("link", first + "|" + second, "", !known)));
        }

        var traders = new MessagesPanel.Group { Key = "known-traders", Name = "Known traders (debug)" };
        foreach (var entry in entries.Where(e => e.Kind == "trader").SelectMany(e => e.TraderIds.Select(t => (Trader: t, e.Map))).GroupBy(x => x.Trader).Select(g => g.First()).OrderBy(x => ZoneService.TraderName(x.Trader)))
        {
            var id = entry.Trader;
            var map = entry.Map;
            var known = Discovery.KnowsTrader(id);
            traders.Rows.Add(KnownRow(ZoneService.TraderName(id), known, () => SetKnown("trader", id, map, !known)));
        }

        return new List<MessagesPanel.Group> { maps, links, traders };
    }

    private static MessagesPanel.Row KnownRow(string label, bool known, Func<Task<bool>> toggle)
    {
        return new MessagesPanel.Row { Label = label, Note = known ? "known" : "unknown", Good = known, Verb = known ? "FORGET" : "LEARN", NoBulk = true, Act = toggle };
    }

    private static async Task<bool> SetKnown(string kind, string id, string map, bool on)
    {
        try
        {
            var body = new JObject { ["Kind"] = kind, ["Id"] = id, ["Map"] = map, ["On"] = on };
            var reply = await ProServer.Ask("/pro/discovery/debug", body.ToString(Newtonsoft.Json.Formatting.None));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Debug: " + reply["Error"]);
                return false;
            }

            await Discovery.Load(true);
            Plugin.Log("Debug travel: " + kind + " " + id + " is " + (on ? "known" : "unknown") + " now.");
            Close();
            Open(); // the list again with the new state
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug travel: " + e);
            NotificationGate.Warn("Debug travel failed (see the log).");
        }

        return false;
    }

    private static async Task AdvanceTime(double hours)
    {
        try
        {
            if (hours <= 0)
            {
                NotificationGate.Warn("Debug time: nothing to move.");
                return;
            }

            var reply = await ProServer.Ask("/pro/rest/sleep", "{\"Hours\":" + hours.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"Rented\":true}");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Debug time: the server refused: " + reply["Error"]);
                NotificationGate.Warn("Debug time: " + reply["Error"]);
                return;
            }

            var moved = RaidClock.Skip(hours);
            var now = RaidClock.Now();
            Plugin.Log("Debug time: moved " + Math.Round(hours, 2) + " hours (clock moved: " + moved + (now.HasValue ? ", now " + now.Value.ToString("HH:mm") : "") + ").");
            NotificationGate.Message("Debug time: +" + Math.Round(hours, 1) + " h" + (now.HasValue ? ", it is " + now.Value.ToString("HH:mm") : "") + ".");
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug time: " + e);
            NotificationGate.Warn("Debug time failed (see the log).");
        }
    }

    /// <summary>The V-Ex points of another map (author 2026-12-13): the transit to the map, then into the point (as a door of another map).</summary>
    private static void AddVex(MessagesPanel.Group group, string map)
    {
        if (map == FastTravel.CurrentMap())
        {
            return; // this map has its own group on top (teleport)
        }

        foreach (var point in VexPoints.AllOn(map).OrderBy(p => p.Title))
        {
            var target = new Entry { Kind = "door", Map = map, Id = "vex:" + point.Key, Name = "V-Ex " + point.Title, HasPos = true, Pos = point.At };
            group.Rows.Add(new MessagesPanel.Row
            {
                Item = Picture("62a0a124de7ac81993580542"),
                Label = "V-Ex " + point.Title + (point.ByHand ? "  (set by hand)" : ""),
                Note = "transit, then into the V-Ex point" + (Discovery.KnowsVex(map, point.Key) ? "" : ", not discovered yet"),
                Verb = "GO",
                NoBulk = true,
                Act = () =>
                {
                    Go(target, false);
                    return Task.FromResult(false);
                },
            });
        }
    }

    private static async void Go(Entry entry, bool teleport)
    {
        Close();
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return;
            }

            var name = entry.Name ?? (entry.Kind == "hideout" ? "the hideout" : string.Join(", ", entry.TraderIds.Select(ZoneService.TraderName)));
            if (teleport)
            {
                Plugin.Log("Debug travel: teleport to " + entry.Id + " at " + entry.Pos + ".");
                player.Teleport(entry.Pos + new Vector3(0f, 0.2f, 0f));
                NotificationGate.Message("Debug travel: " + name + ".");
                return;
            }

            Plugin.Log("Debug travel: transit to " + entry.Map + (entry.Kind == "door" ? ", then to the door " + entry.Id : ", exit " + entry.Id) + ".");
            _pending = entry;
            _pendingUntil = Time.unscaledTime + 300f;
            _pendingSeen = 0f;
            NotificationGate.Message("Debug travel: " + name + " on " + FastTravel.MapName(entry.Map) + ".");
            await FastTravel.TravelTo(entry.Map, entry.Kind == "door" ? null : entry.Id);
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug travel: " + e);
            NotificationGate.Warn("Debug travel failed (see the log).");
        }
    }
}
