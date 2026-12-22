using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Transits in the debug menu (OFFEN 7, author 2026-11-26, notes/PLAN-Transits.md): the transits of the map the player stands on can be moved here, deleted and made; the place is where the
/// player stands, the direction the way he looks. The arrival on the destination map is set separately ("arrival from ... here") or follows the transit back. The server keeps them for
/// the whole server and lets only admins change them.
/// </summary>
internal static class TransitEdit
{
    internal sealed class Transit
    {
        public string Id, Map, Dest;
        public bool Own, TwoWay, HasArrival, HasReturn;
        public Vector3 Position, Arrival;
        public float Size;
        /// <summary>The templates of the items the way needs (the player must carry them).</summary>
        public List<string> Needs = new List<string>();
    }

    /// <summary>The last list from the server (admins only), for the markers of the map.</summary>
    internal static List<Transit> Cache = new List<Transit>();

    /// <summary>Transit points without a way: their way was deleted, they can be linked again.</summary>
    internal static List<(string Id, string Map, Vector3 Position, float Rot, float Size)> Spots = new List<(string, string, Vector3, float, float)>();

    private static string _deleteAsked;
    private static float _deleteAskedAt;

    internal static async Task<List<Transit>> Load()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/transit/list");
            var list = Read(reply);
            if (list != null)
            {
                Cache = list;
            }

            return list;
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: the list could not be read: " + e.Message);
            return null;
        }
    }

    private static List<Transit> Read(JObject reply)
    {
        if (!((bool?)reply["Ok"] ?? false))
        {
            Plugin.LogError("Transits: the server refused: " + reply["Error"]);
            return null;
        }

        Spots = (reply["Spots"] as JArray ?? new JArray()).Select(p => ((string)p["Id"], (string)p["Map"], new Vector3((float?)p["X"] ?? 0f, (float?)p["Y"] ?? 0f, (float?)p["Z"] ?? 0f), (float?)p["R"] ?? 0f, (float?)p["Size"] ?? 0f)).ToList();
        return (reply["Transits"] as JArray ?? new JArray()).Select(t => new Transit
        {
            Id = (string)t["Id"], Map = (string)t["Map"], Dest = (string)t["Dest"], Own = (bool?)t["Own"] ?? false, TwoWay = (bool?)t["TwoWay"] ?? false,
            HasArrival = (bool?)t["HasArrival"] ?? false, HasReturn = (bool?)t["HasReturn"] ?? false,
            Position = new Vector3((float?)t["X"] ?? 0f, (float?)t["Y"] ?? 0f, (float?)t["Z"] ?? 0f),
            Arrival = new Vector3((float?)t["AX"] ?? 0f, (float?)t["AY"] ?? 0f, (float?)t["AZ"] ?? 0f),
            Size = (float?)t["Size"] ?? 0f,
            Needs = (t["Needs"] as JArray ?? new JArray()).Select(n => (string)n["Tpl"]).Where(n => !string.IsNullOrEmpty(n)).ToList(),
        }).ToList();
    }

    /// <summary>Sets the items a way needs (the player must carry them to use it); an empty list takes the need away.</summary>
    internal static async void SetNeeds(string id, List<string> tpls, Action done)
    {
        try
        {
            var body = new { Id = id, Needs = tpls.Select(t => new { Tpl = t, Count = 1 }).ToList() };
            var reply = await ProServer.Ask("/pro/transit/needs", JsonConvert.SerializeObject(body));
            if ((bool?)reply["Ok"] ?? false)
            {
                LastResult = "SAVED: the way needs " + (tpls.Count == 0 ? "nothing" : string.Join(", ", tpls.Select(FastTravel.ItemName)));
                Plugin.Log("TEST transit needs: " + id + " needs " + (tpls.Count == 0 ? "nothing" : string.Join(", ", tpls)) + " - ok.");
            }
            else
            {
                LastResult = "NOT saved: " + (string)reply["Error"];
                NotificationGate.Warn("Needs: " + (string)reply["Error"]);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The need could not be saved (see the log).");
        }

        done();
    }

    /// <summary>Reads the list again (markers of the map, fast travel) after a change.</summary>
    internal static async Task Refresh()
    {
        await Load();
        await FastTravel.LoadServerLinks();
        ProMarkers.RaiseChanged();
    }

    internal static string Status(Transit t)
    {
        var parts = new List<string>();
        if (!t.HasArrival)
        {
            parts.Add("no arrival point on " + FastTravel.MapName(t.Dest) + " yet: stand there and set \"Arrival for the way from " + FastTravel.MapName(t.Map) + "\"");
        }

        if (t.TwoWay && !t.HasReturn)
        {
            parts.Add("the way back from " + FastTravel.MapName(t.Dest) + " is missing");
        }

        return parts.Count == 0 ? (t.TwoWay ? "ok (two ways)" : "ok (one way)") + (t.Own ? ", changed by an admin" : "") : string.Join("; ", parts);
    }

    private static MessagesPanel.Row SizeRow(Player player, string id, string map, float size, string label, Action done)
    {
        var now = size > 0f ? size : 5f;
        var next = now < 3f ? 3f : now < 5f ? 5f : 2f;
        return new MessagesPanel.Row
        {
            Label = label + ": " + now + " x " + now + " m",
            Verb = next + " x " + next,
            NoBulk = true,
            Act = () =>
            {
                Point(player, id, map, next, done);
                return Task.FromResult(false);
            },
        };
    }

    private static async void Point(Player player, string id, string map, float size, Action done)
    {
        try
        {
            var p = player.Position;
            var body = new { Id = id, Map = map, X = p.x, Y = p.y, Z = p.z, R = player.Transform.eulerAngles.y, Size = size };
            var reply = await ProServer.Ask("/pro/transit/point", JsonConvert.SerializeObject(body));
            Finish(reply, string.IsNullOrEmpty(id) ? "Free point added (" + size + " x " + size + " m)." : "Zone now " + size + " x " + size + " m.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The point could not be saved (see the log).");
        }

        done();
    }

    internal static MessagesPanel.Group Group(Player player, string map, List<Transit> all, Action done)
    {
        var group = new MessagesPanel.Group { Key = "transits", Name = "Transits on " + FastTravel.MapName(map) };
        group.Rows.Add(new MessagesPanel.Row
        {
            Label = "New free point where you stand (zone 2 x 2 m), link it on the world map",
            Verb = "ADD",
            NoBulk = true,
            Act = () =>
            {
                Point(player, "", map, 2f, done);
                return Task.FromResult(false);
            },
        });
        foreach (var spot in Spots.Where(p => string.Equals(p.Map, map, StringComparison.OrdinalIgnoreCase)).OrderBy(p => Vector3.Distance(p.Position, player.Position)))
        {
            group.Rows.Add(SizeRow(player, spot.Id, map, spot.Size, "Free point, " + Vector3.Distance(spot.Position, player.Position).ToString("0") + " m away", done));
        }

        foreach (var transit in all.Where(t => string.Equals(t.Map, map, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.Dest))
        {
            var t = transit;
            var ok = t.HasArrival && (!t.TwoWay || t.HasReturn);
            var first = group.Rows.Count;
            group.Rows.Add(new MessagesPanel.Row { Label = "To " + FastTravel.MapName(t.Dest) + "   (" + t.Id + ")", Note = Status(t), Good = ok, NoBulk = true });
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = "    move it here (where you stand, the way you look)",
                Verb = "MOVE",
                NoBulk = true,
                Act = () =>
                {
                    Set(player, t.Id, map, t.Dest, t.TwoWay, done);
                    return Task.FromResult(false);
                },
            });
            group.Rows.Add(SizeRow(player, t.Id, map, t.Size, "    its zone", done));
            var deleteRow = new MessagesPanel.Row { Label = "    delete it", Verb = "DELETE", NoBulk = true };
            var own = group.Rows.Skip(first).ToList();
            own.Add(deleteRow);
            deleteRow.Act = async () =>
            {
                MessagesPanel.KeepAsIs(); // only the lines of this transit change (author 2026-12-13: a delete drew the whole menu anew)
                if (_deleteAsked == t.Id && Time.unscaledTime - _deleteAskedAt < 10f)
                {
                    _deleteAsked = null;
                    if (await DeleteNow(t.Id))
                    {
                        own.ForEach(MessagesPanel.DropRow);
                    }
                    else
                    {
                        MessagesPanel.SetLabel(deleteRow, "    delete it");
                    }
                }
                else
                {
                    _deleteAsked = t.Id;
                    _deleteAskedAt = Time.unscaledTime;
                    MessagesPanel.SetLabel(deleteRow, "    delete it   (press again to delete)");
                    NotificationGate.Warn("Press DELETE again within 10 seconds to delete the transit to " + FastTravel.MapName(t.Dest) + ".");
                }

                return false;
            };
            group.Rows.Add(deleteRow);
        }

        foreach (var transit in all.Where(t => string.Equals(t.Dest, map, StringComparison.OrdinalIgnoreCase)).OrderBy(t => t.Map))
        {
            var t = transit;
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = "Arrival for the way from " + FastTravel.MapName(t.Map),
                Note = t.HasArrival ? "set (SET moves it here)" : "missing: without it the transit does not work",
                Good = t.HasArrival,
                Verb = "SET",
                NoBulk = true,
                Act = () =>
                {
                    Arrival(player, t.Map, map, done);
                    return Task.FromResult(false);
                },
            });
        }

        foreach (var key in FastTravel.MapKeys().Where(k => !string.Equals(k, map, StringComparison.OrdinalIgnoreCase)).OrderBy(k => FastTravel.MapName(k)))
        {
            var dest = key;
            var row = new MessagesPanel.Row { Label = "New transit to " + FastTravel.MapName(dest), Note = all.Any(t => string.Equals(t.Map, map, StringComparison.OrdinalIgnoreCase) && string.Equals(t.Dest, dest, StringComparison.OrdinalIgnoreCase)) ? "there is one already" : "", NoBulk = true };
            row.Buttons = new List<(string, Func<Task<bool>>)>();
            if (dest != "labyrinth")
            {
                row.Buttons.Add(("TWO WAYS", () => { Set(player, "", map, dest, true, done); return Task.FromResult(false); }));
                row.Buttons.Add(("ONE WAY", () => { Set(player, "", map, dest, false, done); return Task.FromResult(false); }));
            }

            // every map (Labs and the Labyrinth too, author 2026-11-28): a free transit to a random spawn point, no key or card needed
            row.Buttons.Add(("RANDOM SPAWN", () =>
            {
                done();
                Plugin.Log("Debug travel: transit to " + dest + ", random spawn point.");
                _ = FastTravel.TravelTo(dest, "debug-random");
                return Task.FromResult(false);
            }));
            group.Rows.Add(row);
        }

        return group;
    }

    /// <summary>Moves the start of a way to a point picked on the world map (author 2026-12-05: ways that lie on each other are taken apart this way).</summary>
    internal static async void MoveTo(string id, string map, string dest, bool twoWay, Vector3 at, float rot, Action done)
    {
        try
        {
            var body = new { Id = id, Map = map, Dest = dest, X = at.x, Y = at.y, Z = at.z, R = rot, TwoWay = twoWay };
            var reply = await ProServer.Ask("/pro/transit/set", JsonConvert.SerializeObject(body));
            Finish(reply, "Transit moved: " + FastTravel.MapName(map) + " to " + FastTravel.MapName(dest) + ".");
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The transit could not be moved (see the log).");
        }

        done();
    }

    internal static async void Set(Player player, string id, string map, string dest, bool twoWay, Action done)
    {
        try
        {
            var p = player.Position;
            var body = new { Id = id, Map = map, Dest = dest, X = p.x, Y = p.y, Z = p.z, R = player.Transform.eulerAngles.y, TwoWay = twoWay };
            var reply = await ProServer.Ask("/pro/transit/set", JsonConvert.SerializeObject(body));
            Finish(reply, (string.IsNullOrEmpty(id) ? "Transit made" : "Transit moved") + ": " + FastTravel.MapName(map) + " to " + FastTravel.MapName(dest) + (twoWay ? " (two ways)" : " (one way)") + ".");
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The transit could not be saved (see the log).");
        }

        done();
    }

    /// <summary>
    /// Links a transit point of map A with one of map B (author 2026-11-26, debug mode of the world map): mode 1 = there (the way from A leaves at the point of A and ends at the point of B), 2 = back
    /// (the way from B leaves at the point of B and ends at the point of A), 3 = both. An existing transit of the pair is moved, else one is made; the places come from the points, not from where the admin stands.
    /// </summary>
    /// <summary>What the last link did, shown in the bar of the debug map ("Saved: ..." or "NOT saved: ...").</summary>
    internal static string LastResult;

    /// <summary>The official player spawn points of the maps (from the server), by map key: a map without any transit point is entered at one of them.</summary>
    internal static Dictionary<string, List<(Vector3 Pos, float Rot)>> Spawns = new Dictionary<string, List<(Vector3, float)>>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The place of the hideout on each map that has it (from the list of the debug travel): a way that ends there is drawn only on the debug map (author 2026-11-28).</summary>
    internal static Dictionary<string, Vector3> HideoutPos = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);

    internal static async Task LoadHideouts()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/debugtravel/list");
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            var result = new Dictionary<string, Vector3>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in reply["Entries"] as JArray ?? new JArray())
            {
                if ((string)e["Kind"] == "hideout" && ((bool?)e["HasPos"] ?? false))
                {
                    result[(string)e["Map"]] = new Vector3((float?)e["X"] ?? 0f, (float?)e["Y"] ?? 0f, (float?)e["Z"] ?? 0f);
                }
            }

            HideoutPos = result;
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout places: " + e.Message);
        }
    }

    /// <summary>True when the arrival of a way is the hideout of its destination map.</summary>
    internal static bool EndsAtHideout(string dest, Vector3 arrival) => HideoutPos.TryGetValue(dest ?? "", out var h) && Vector3.Distance(h, arrival) < 4f;

    internal static async Task LoadSpawns()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/transit/spawns");
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            var result = new Dictionary<string, List<(Vector3, float)>>(StringComparer.OrdinalIgnoreCase);
            foreach (var map in reply["Maps"] as JObject ?? new JObject())
            {
                var list = new List<(Vector3, float)>();
                foreach (var p in map.Value as JArray ?? new JArray())
                {
                    list.Add((new Vector3((float?)p["X"] ?? 0f, (float?)p["Y"] ?? 0f, (float?)p["Z"] ?? 0f), (float?)p["R"] ?? 0f));
                }

                result[map.Key] = list;
            }

            Spawns = result;
        }
        catch (Exception e)
        {
            Plugin.LogError("Transit spawns: " + e.Message);
        }
    }

    /// <summary>The way from a map to another that starts at this point (within 8 m), or null.</summary>
    internal static Transit WayAt(string from, string to, Vector3 point) => Cache
        .Where(t => string.Equals(t.Map, from, StringComparison.OrdinalIgnoreCase) && string.Equals(t.Dest, to, StringComparison.OrdinalIgnoreCase))
        .Select(t => (Way: t, Away: Vector2.Distance(new Vector2(t.Position.x, t.Position.z), new Vector2(point.x, point.z))))
        .Where(x => x.Away < 8f).OrderBy(x => x.Away).Select(x => x.Way).FirstOrDefault();

    internal static async void Link(string mapA, Vector3 pointA, float rotA, string mapB, Vector3 pointB, float rotB, int mode, Action done)
    {
        LastResult = "NOT saved.";
        try
        {
            async System.Threading.Tasks.Task<bool> One(string from, Vector3 leave, float leaveRot, string to, Vector3 arrive, float arriveRot, bool twoWay, bool random = false)
            {
                // only a way that starts at this very point is changed; else a new one is made (several ways between two maps, author 2026-12-05)
                var existing = WayAt(from, to, leave);
                var end = new { X = arrive.x, Y = arrive.y, Z = arrive.z, R = arriveRot, Random = random };
                var set = await ProServer.Ask("/pro/transit/set", JsonConvert.SerializeObject(new { Id = existing?.Id ?? "", Map = from, Dest = to, X = leave.x, Y = leave.y, Z = leave.z, R = leaveRot, TwoWay = twoWay, Arrival = end }));
                if (!((bool?)set["Ok"] ?? false))
                {
                    LastResult = "NOT saved: " + FastTravel.MapName(from) + " > " + FastTravel.MapName(to) + ": " + (string)set["Error"];
                    Plugin.Log("Transit link " + from + " > " + to + " refused by the server: " + (string)set["Error"]);
                    NotificationGate.Warn("Transit " + FastTravel.MapName(from) + " to " + FastTravel.MapName(to) + ": " + (string)set["Error"]);
                    return false;
                }

                return true;
            }

            var ok = true;
            if (mode == 4 || (mode & 1) != 0)
            {
                ok &= await One(mapA, pointA, rotA, mapB, pointB, rotB, mode == 3, mode == 4); // 4: there, ending at a random spawn point of the map
            }

            if (ok && mode != 4 && (mode & 2) != 0)
            {
                ok &= await One(mapB, pointB, rotB, mapA, pointA, rotA, mode == 3);
            }

            if (ok)
            {
                // like every other change of a transit: the raid gets the new list at once (it asks every 5 s for a while) and the map mod builds its markers again
                LastResult = "SAVED (counts from the next raid start): " + FastTravel.MapName(mapA) + (mode == 3 ? " <-> " : mode == 2 ? " < " : " > ") + FastTravel.MapName(mapB) + (mode == 4 ? " (random spawn)" : "");
                NotificationGate.Message("Linked " + FastTravel.MapName(mapA) + (mode == 3 ? " <-> " : mode == 1 ? " > " : " < ") + FastTravel.MapName(mapB) + ".");
                Plugin.Log("TEST transit link: " + mapA + " " + (mode == 3 ? "<->" : mode == 1 ? ">" : "<") + " " + mapB + " set from the points of the map - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The link could not be saved (see the log).");
        }

        done();
    }

    /// <summary>Puts the shipped default network (the transits, their arrivals and the doors of the traders) back; it takes effect when the server starts the next time (author 2026-11-26, TODO 18).</summary>
    internal static async void ResetNetwork(Action done)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/network/reset");
            if (reply.Value<bool?>("Ok") == true)
            {
                LastResult = reply.Value<string>("Message") ?? "The default network is back.";
                NotificationGate.Message(LastResult);
                Plugin.Log("TEST network reset: " + LastResult + " - ok.");
            }
            else
            {
                NotificationGate.Warn(reply.Value<string>("Error") ?? "The network could not be reset.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The network could not be reset (see the log).");
        }

        done();
    }

    /// <summary>Deletes the way of a transit (its point stays free), or with withPoint the point too; the id of a free point removes that.</summary>
    /// <summary>Deletes the transit and tells whether the server took it (the debug menu then takes out only its lines).</summary>
    private static async Task<bool> DeleteNow(string id)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/transit/delete", JsonConvert.SerializeObject(new { Id = id, WithPoint = false }));
            Finish(reply, id.StartsWith("SPOT_", StringComparison.Ordinal) ? "Point removed." : "Transit deleted, its point stays.");
            return (bool?)reply["Ok"] ?? false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The transit could not be deleted (see the log).");
            return false;
        }
    }

    internal static async void Delete(string id, Action done, bool withPoint = false)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/transit/delete", JsonConvert.SerializeObject(new { Id = id, WithPoint = withPoint }));
            Finish(reply, id.StartsWith("SPOT_", StringComparison.Ordinal) ? "Point removed." : withPoint ? "Transit and point deleted." : "Transit deleted, its point stays.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The transit could not be deleted (see the log).");
        }

        done();
    }

    internal static async void Arrival(Player player, string from, string to, Action done)
    {
        try
        {
            var p = player.Position;
            var body = new { From = from, To = to, X = p.x, Y = p.y, Z = p.z, R = player.Transform.eulerAngles.y };
            var reply = await ProServer.Ask("/pro/transit/arrival", JsonConvert.SerializeObject(body));
            Finish(reply, "Arrival set: the way from " + FastTravel.MapName(from) + " ends here.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Transits: " + e);
            NotificationGate.Warn("The arrival could not be saved (see the log).");
        }

        done();
    }

    private static void Finish(JObject reply, string message)
    {
        if ((bool?)reply["Ok"] ?? false)
        {
            NotificationGate.Message(message + " It counts from the next raid start, or press APPLY NOW on the world map.");
            Plugin.Log("TEST transit edit: " + message + " - ok.");
            _ = Refresh(); // the markers of the map and the fast travel
        }
        else
        {
            NotificationGate.Warn("Transit: " + reply["Error"]);
            Plugin.LogError("Transits: the server refused: " + reply["Error"]);
        }
    }
}