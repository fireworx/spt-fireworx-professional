using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Professional.Shared.Data;
using UnityEngine;

namespace Professional;

/// <summary>
/// V-Ex points (author 2026-12-13: "on every map but Terminal at these points, when no quest uses them, a 2 x 2 point (set/delete in the debug menu); there fast travel and delivery must be
/// possible, they must be discovered and are then shown on the map"). Each vehicle exit of the scene (an exit that wants money) gets a zone of 2 x 2 m on the ground at its middle, unless a quest
/// that is running wants that exit (Information Source and the like: then the exit is the quest's). Walking in discovers it; while you stand in it the pocket menu has Fast travel and
/// Deliver from inventory (the parcel comes as "V-Ex Delivery"). The debug menu deletes a point (or brings it back) and sets one by hand where you stand; the server keeps that.
/// </summary>
internal static class VexPoints
{
    internal sealed class Point
    {
        public string Key, Title;
        public Vector3 At;
        public bool ByHand;
    }

    private static readonly List<Point> Here = new List<Point>();
    private static readonly List<Point> OffHere = new List<Point>();
    private static List<JToken> _byHand = new List<JToken>();
    private static HashSet<string> _off = new HashSet<string>();
    /// <summary>The exit points of every map as the server keeps them (a client told them when the map was loaded; author 2026-12-13): the world map and the transit editor.</summary>
    private static List<JToken> _seen = new List<JToken>();
    private static bool _loaded;
    /// <summary>The V-Ex exits of the map (name and ground), searched once per map: the search of all exits took 133 ms every 30 s (a hitch, author 2026-12-13).</summary>
    private static List<(string Name, Vector3 At)> _exits;
    private static string _exitsMap, _runningSig;

    /// <summary>
    /// The exits that want money (PassageRequirement TransferItem in the locations of SPT 5.0, read 2026-12-13): in the scene the exits carry no requirements (the log of the exits showed none
    /// on Customs), so they are known by name. Terminal is left out by the map check.
    /// </summary>
    private static readonly HashSet<string> PaidExits = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ex_customs_pmc_auto", "South V-Ex", "Heli", "ex_interchange_pmc_auto", "V-Ex_light", "Sandbox_VExit", "Shorl_V-Ex", "E7_car",
    };
    private static bool _admin, _loading;
    private static string _map, _built;
    private static float _next, _rebuild;
    private static Point _inside;

    internal static bool Admin => _admin;

    /// <summary>The point the player stands in, or null.</summary>
    internal static Point Inside => _inside;

    /// <summary>The points of this map (discovered or not) and the exit points of it that were deleted.</summary>
    internal static IReadOnlyList<Point> Points => Here;
    internal static IReadOnlyList<Point> Deleted => OffHere;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 0.25f;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var map = Plugin.IsInRaid() ? FastTravel.CurrentMap() : null;
            if (player == null || string.IsNullOrEmpty(map) || map == "terminal")
            {
                _inside = null;
                _map = null;
                return;
            }

            if (_map != map)
            {
                _map = map;
                _built = null;
                Here.Clear();
                OffHere.Clear();
                _ = Load();
                return;
            }

            if (_built != map || Time.unscaledTime > _rebuild)
            {
                _rebuild = Time.unscaledTime + 30f;
                var sig = RunningSig(player);
                if (_built != map || sig != _runningSig)
                {
                    _runningSig = sig;
                    Build(player, map); // a quest that was taken or handed in changes which exits are the quest's
                }
            }

            var at = player.Position;
            var inside = Here.FirstOrDefault(p => Mathf.Abs(at.x - p.At.x) <= 1f && Mathf.Abs(at.z - p.At.z) <= 1f && Mathf.Abs(at.y - p.At.y) <= 2f);
            if (inside != null && inside != _inside)
            {
                Plugin.Log("TEST vex point: in " + inside.Title + " (" + inside.Key + ") on " + map + " - ok.");
                Discovery.MarkVex(map, inside.Key, inside.Title);
            }

            _inside = inside;
            Place.InVex(inside != null);
            if (inside != null)
            {
                Toasts.Sticky("vex", "V-Ex point " + inside.Title + "\nFast travel and delivery: open the inventory (right side)", () => _inside != null);
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Vex points: " + e.Message);
        }
    }

    internal static async Task Load()
    {
        if (_loading)
        {
            return;
        }

        _loading = true;
        try
        {
            var reply = await ProServer.Ask("/pro/vex/info");
            if ((bool?)reply["Ok"] ?? false)
            {
                Take(reply);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Vex points: " + e.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    private static void Take(JObject reply)
    {
        _byHand = (reply["Points"] as JArray ?? new JArray()).ToList();
        _off = new HashSet<string>((reply["Off"] as JArray ?? new JArray()).Select(o => (string)o), StringComparer.OrdinalIgnoreCase);
        _admin = (bool?)reply["Admin"] ?? false;
        _seen = (reply["Seen"] as JArray ?? new JArray()).ToList();
        _loaded = true;
        _built = null; // built again with what the server keeps
    }

    private static void Build(EFT.Player player, string map)
    {
        _built = map;
        Here.Clear();
        OffHere.Clear();
        var location = Singleton<GameWorld>.Instance?.LocationId ?? "";
        var running = new HashSet<string>(player.QuestController?.Quests?.Where(q => q != null && q.QuestStatus == EFT.Quests.EQuestStatus.Started).Select(q => q.Id) ?? Enumerable.Empty<string>());
        var quest = new List<string>();
        if (_exitsMap != map || _exits == null)
        {
            _exitsMap = map;
            _exits = new List<(string, Vector3)>();
            var names = new HashSet<string>();
            var seen = new List<string>();
            foreach (var exit in UnityEngine.Object.FindObjectsOfType<ExfiltrationPoint>(true))
            {
                var n = exit?.Settings?.Name;
                try
                {
                    seen.Add(n + " [" + exit.GetType().Name + ", " + exit.Settings?.ExfiltrationType + ", " + string.Join("/", (exit.Requirements ?? new ExfiltrationRequirement[0]).Where(r => r != null).Select(r => r.Requirement + ":" + r.Id)) + "]");
                }
                catch (Exception e)
                {
                    seen.Add(n + " [" + e.Message + "]");
                }

                var paid = exit.Requirements != null && exit.Requirements.Any(r => r != null && r.Requirement == ERequirementState.TransferItem);
                if (!string.IsNullOrEmpty(n) && (paid || PaidExits.Contains(n.Trim())) && names.Add(n))
                {
                    _exits.Add((n, Ground(exit)));
                }
            }

            Plugin.Log("TEST vex exits: " + map + " has " + seen.Count + " exit(s): " + string.Join("; ", seen));
        }

        TellSeen(map); // also when the server's list came after the exits were searched

        foreach (var (name, ground) in _exits)
        {
            // a running quest that wants this exit keeps it for itself (author 2026-12-13: only while the quest runs)
            var wanted = ExfilQuests.List.Where(q => running.Contains(q.Key)).Any(q => q.Value.Any(m => string.Equals(m.Key, location, StringComparison.OrdinalIgnoreCase) && m.Value.Contains(name)));
            if (wanted)
            {
                quest.Add(name);
                continue;
            }

            var point = new Point { Key = name, Title = name.Localized(), At = ground };
            (_off.Contains(map + "|" + name) ? OffHere : Here).Add(point);
        }

        foreach (var p in _byHand.Where(p => string.Equals((string)p["Map"], map, StringComparison.OrdinalIgnoreCase)))
        {
            var at = OnGround(new Vector3((float?)p["X"] ?? 0f, (float?)p["Y"] ?? 0f, (float?)p["Z"] ?? 0f));
            // a point set by hand at an exit stands for it (the V-Ex exits of the map data were taken as points by hand, author 2026-12-13): the exit point is not laid twice
            Here.RemoveAll(e => !e.ByHand && Vector2.Distance(new Vector2(e.At.x, e.At.z), new Vector2(at.x, at.z)) < 8f);
            Here.Add(new Point { Key = (string)p["Key"], Title = (string)p["Title"], At = at, ByHand = true });
        }

        Plugin.Log("TEST vex points: " + map + " has " + Here.Count + " point(s) (" + string.Join(", ", Here.Select(p => p.Title + (p.ByHand ? " by hand" : "") + (Discovery.KnowsVex(map, p.Key) ? " known" : ""))) + ")"
            + (OffHere.Count > 0 ? ", " + OffHere.Count + " deleted" : "") + (quest.Count > 0 ? ", kept for a running quest: " + string.Join(", ", quest) : "") + " - ok.");
    }

    private static string RunningSig(EFT.Player player)
    {
        var ids = player.QuestController?.Quests?.Where(q => q != null && q.QuestStatus == EFT.Quests.EQuestStatus.Started).Select(q => q.Id).OrderBy(i => i, StringComparer.Ordinal);
        return ids == null ? "" : string.Join(",", ids);
    }

    /// <summary>The server learns the exit points of this map once (when what it keeps differs): the world map shows them for every map.</summary>
    private static async void TellSeen(string map)
    {
        try
        {
            var kept = _seen.Where(s => string.Equals((string)s["Map"], map, StringComparison.OrdinalIgnoreCase)).Select(s => (string)s["Key"]).OrderBy(k => k, StringComparer.Ordinal).ToList();
            var now = _exits.Select(e => e.Name).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (!_loaded || kept.SequenceEqual(now))
            {
                return;
            }

            var list = new JArray(_exits.Select(e => new JObject { ["Key"] = e.Name, ["Title"] = e.Name.Localized(), ["X"] = e.At.x, ["Y"] = e.At.y, ["Z"] = e.At.z }));
            var body = new JObject { ["Kind"] = "seen", ["Map"] = map, ["List"] = list };
            var reply = await ProServer.Ask("/pro/vex/set", body.ToString(Formatting.None));
            if ((bool?)reply["Ok"] ?? false)
            {
                _seen = (reply["Seen"] as JArray ?? new JArray()).ToList();
                Plugin.Log("TEST vex points seen: " + map + " told to the server (" + now.Count + " exit point(s)) - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Vex points seen: " + e.Message);
        }
    }

    /// <summary>The V-Ex points of a map for the world map: the exit points the server knows (not deleted) and the ones set by hand.</summary>
    internal static List<Point> AllOn(string map)
    {
        var list = _seen.Where(s => string.Equals((string)s["Map"], map, StringComparison.OrdinalIgnoreCase) && !_off.Contains(map + "|" + (string)s["Key"]))
            .Select(s => new Point { Key = (string)s["Key"], Title = (string)s["Title"], At = new Vector3((float?)s["X"] ?? 0f, (float?)s["Y"] ?? 0f, (float?)s["Z"] ?? 0f) }).ToList();
        var hand = _byHand.Where(p => string.Equals((string)p["Map"], map, StringComparison.OrdinalIgnoreCase))
            .Select(p => new Point { Key = (string)p["Key"], Title = (string)p["Title"], At = new Vector3((float?)p["X"] ?? 0f, (float?)p["Y"] ?? 0f, (float?)p["Z"] ?? 0f), ByHand = true }).ToList();
        list.RemoveAll(e => hand.Any(h => Vector2.Distance(new Vector2(e.At.x, e.At.z), new Vector2(h.At.x, h.At.z)) < 8f)); // a point by hand at an exit stands for it (as in the raid)
        list.AddRange(hand);
        return list;
    }

    /// <summary>A point of the map data on the ground of the scene (its height may be off by a few metres): the nearest ground from 6 m above it down.</summary>
    private static Vector3 OnGround(Vector3 at)
    {
        if (Physics.Raycast(at + new Vector3(0f, 6f, 0f), Vector3.down, out var hit, 20f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            return hit.point;
        }

        return at;
    }

    /// <summary>The middle of the exit on the ground below it (the trigger of the exit is a box in the air around the car).</summary>
    private static Vector3 Ground(ExfiltrationPoint exit)
    {
        var collider = exit.GetComponent<Collider>();
        var middle = collider != null ? collider.bounds.center : exit.transform.position;
        var low = collider != null ? collider.bounds.min.y : middle.y;
        if (Physics.Raycast(new Vector3(middle.x, low + 3f, middle.z), Vector3.down, out var hit, 30f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            return hit.point;
        }

        return new Vector3(middle.x, low, middle.z);
    }

    /// <summary>What the pocket menu offers in a V-Ex point.</summary>
    internal static List<PocketMenu.Entry> Entries()
    {
        var list = new List<PocketMenu.Entry>();
        if (_inside == null)
        {
            return list;
        }

        if (Plugin.FastTravelEnabled)
        {
            list.Add(new PocketMenu.Entry { Label = "Fast travel (V-Ex)", Picture = "62a0a124de7ac81993580542", Open = () => { FastTravel.Open(); return Task.CompletedTask; } });
        }

        if (Plugin.DeliveryEnabled)
        {
            list.Add(new PocketMenu.Entry { Label = "Deliver from inventory (V-Ex)", Picture = "5448ba0b4bdc2d02308b456c", Open = () => { Delivery.Open("vex", false); return Task.CompletedTask; } });
        }

        return list;
    }

    // ---- the debug menu ----

    internal static async Task<bool> Change(string kind, string key, string title, Vector3 at)
    {
        try
        {
            var body = new JObject { ["Kind"] = kind, ["Map"] = FastTravel.CurrentMap(), ["Key"] = key, ["Title"] = title ?? "", ["X"] = at.x, ["Y"] = at.y, ["Z"] = at.z };
            var reply = await ProServer.Ask("/pro/vex/set", body.ToString(Formatting.None));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("V-Ex point: " + (string)reply["Error"]);
                return false;
            }

            Take(reply);
            Plugin.Log("TEST vex point: " + kind + " " + key + " - ok.");
            ProMarkers.RaiseChanged();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Vex points: " + e.Message);
            return false;
        }
    }
}
