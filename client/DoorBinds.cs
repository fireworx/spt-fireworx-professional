using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>The doors of the maps with the hideout and the traders bound to them (kept by the server per profile, notes/PLAN-Tuerbindung.md).</summary>
internal static class DoorBinds
{
    internal const string Hideout = "hideout";

    /// <summary>
    /// The key of a point set where the player stands (author 2026-12-12, like a transit): a zone of 2 x 2 m instead of a door; the old door bindings keep working and can be deleted.
    /// </summary>
    internal const string SpotPrefix = "spot:";

    /// <summary>The player stands in the 2 x 2 m zone of a point (and not more than 2 m above or below it).</summary>
    internal static bool Inside(Bound point, Vector3 at) => point != null && point.IsSpot && Mathf.Abs(at.x - point.Front.x) <= 1f && Mathf.Abs(at.z - point.Front.z) <= 1f && Mathf.Abs(at.y - point.Front.y) <= 2f;

    /// <summary>A new point where the player stands: the key, and a place 1 m ahead the way he looks (the hideout puts him there facing that way).</summary>
    internal static (string Key, string Title, Vector3 Middle, Vector3 Front) NewSpot(EFT.Player player)
    {
        var at = player.Position;
        var look = Quaternion.Euler(0f, player.Transform.eulerAngles.y, 0f) * Vector3.forward;
        look.y = 0f;
        look = look.sqrMagnitude < 0.01f ? Vector3.forward : look.normalized;
        return (SpotPrefix + Guid.NewGuid().ToString("N").Substring(0, 8), "Point " + at.x.ToString("0") + " / " + at.z.ToString("0"), at + look, at);
    }

    /// <summary>Takes everything off a point or door (author 2026-12-12: trader points can be deleted); the start point of the mod keeps the hideout.</summary>
    internal static async Task<State> Delete(Bound point)
    {
        State state = null;
        foreach (var entry in point.Entries.ToList())
        {
            if (entry == Hideout && point.Default)
            {
                continue;
            }

            state = await Set(point.Map, point.Key, point.Title, point.Middle, point.Front, entry, false) ?? state;
        }

        Plugin.Log("TEST door bind: the point " + point.Title + " (" + point.Key + ") on " + point.Map + " was deleted - " + (state != null ? "ok." : "failed."));
        return state;
    }

    internal sealed class Bound
    {
        public string Map, Key, Title;
        public Vector3 Middle, Front;

        /// <summary>
        /// Where the door is drawn on maps and marked: its middle, unless that lies far from the place in front of it where it was bound (the middle of some doors is the origin of a group of
        /// objects, the Bloked door of Factory 46 m away, author 2026-12-12: "the trader points of the raid map are wrong"); then that place.
        /// </summary>
        public Vector3 Spot => IsSpot ? Front : Vector3.Distance(new Vector3(Middle.x, 0f, Middle.z), new Vector3(Front.x, 0f, Front.z)) > 4f ? Front : new Vector3(Middle.x, Front.y, Middle.z);
        public List<string> Entries = new List<string>();

        /// <summary>A point set where the player stood (2 x 2 m), not a door.</summary>
        public bool IsSpot => Key != null && Key.StartsWith(SpotPrefix, StringComparison.Ordinal);

        /// <summary>The start point of the mod (the fallback of the hideout), not stored in the profile.</summary>
        public bool Default;
    }

    internal sealed class State
    {
        public List<Bound> Doors = new List<Bound>();
        public List<(string Id, string Name)> Traders = new List<(string, string)>();

        public string NameOf(string entry) => entry == Hideout ? "Hideout" : Traders.FirstOrDefault(t => t.Id == entry).Name ?? entry;
    }

    private static Vector3 Vec(JToken token) => token == null ? Vector3.zero : new Vector3((float?)token["X"] ?? 0f, (float?)token["Y"] ?? 0f, (float?)token["Z"] ?? 0f);

    private static JObject Json(Vector3 v) => new JObject { ["X"] = v.x, ["Y"] = v.y, ["Z"] = v.z };

    private static State Parse(JObject reply)
    {
        var state = new State();
        foreach (var door in reply["Doors"] as JArray ?? new JArray())
        {
            state.Doors.Add(new Bound
            {
                Map = (string)door["Map"], Key = (string)door["Key"], Title = (string)door["Title"], Middle = Vec(door["Middle"]), Front = Vec(door["Front"]),
                Entries = (door["Entries"] as JArray ?? new JArray()).Select(e => (string)e).ToList(), Default = (bool?)door["Default"] ?? false,
            });
        }

        foreach (var trader in reply["Traders"] as JArray ?? new JArray())
        {
            state.Traders.Add(((string)trader["Id"], (string)trader["Name"]));
        }

        return state;
    }

    /// <summary>The state of the last successful Load (the world map draws the traders from it).</summary>
    internal static State Last;

    internal static async Task<State> Load()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/doorbind/info");
            var parsed = (bool?)reply["Ok"] ?? false ? Parse(reply) : null;
            if (parsed != null)
            {
                Last = parsed;
            }

            return parsed;
        }
        catch (Exception e)
        {
            Plugin.LogError("Door binds: " + e.Message);
            return null;
        }
    }

    internal static async Task<State> Set(string map, string key, string title, Vector3 middle, Vector3 front, string entry, bool on)
    {
        try
        {
            var body = new JObject { ["Map"] = map, ["Key"] = key, ["Title"] = title, ["Middle"] = Json(middle), ["Front"] = Json(front), ["Entry"] = entry, ["On"] = on };
            var reply = await ProServer.Ask("/pro/doorbind/set", body.ToString(Formatting.None));
            Professional.Core.Services.RaidService.RefreshSoon();
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Door binding failed: " + (string)reply["Error"]);
                return null;
            }

            Plugin.Log("TEST door bind: " + entry + (on ? " bound to " : " taken off ") + key + " on " + map + " - ok.");
            return Parse(reply);
        }
        catch (Exception e)
        {
            Plugin.LogError("Door binds: " + e.Message);
            NotificationGate.Warn("Door binding failed, see log.");
            return null;
        }
    }
}