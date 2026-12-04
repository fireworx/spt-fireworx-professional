using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>The doors of the maps with the hideout and the traders bound to them (kept by the server per profile, notes/PLAN-Tuerbindung.md).</summary>
internal static class DoorBinds
{
    internal const string Hideout = "hideout";

    internal sealed class Bound
    {
        public string Map, Key, Title;
        public Vector3 Middle, Front;
        public List<string> Entries = new List<string>();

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
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/doorbind/info", "{}"));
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
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/doorbind/set", body.ToString(Formatting.None)));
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