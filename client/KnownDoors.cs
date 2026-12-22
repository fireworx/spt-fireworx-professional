#if SPT5
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The locked doors the player has looked at (kept on the server, /pro/doors), for the raid map: red without the key, green with it. On 4.x this lived in DynamicMapsCompat; on 5.0
/// there is no DynamicMaps, so it stands alone (DynamicMapsCompat.DoorKnown and RingChanged lead here).
/// </summary>
internal static class KnownDoors
{
    private static readonly List<(string Map, string Key, float X, float Y, float Z)> Doors = new List<(string, string, float, float, float)>();
    private static bool _loaded, _loading;

    /// <summary>A door was learned or the key ring changed: the map draws its doors again.</summary>
    internal static event Action Changed;

    private static JObject Json(string map, string key, Vector3 world) => new JObject { ["Map"] = map, ["Key"] = key, ["X"] = world.x, ["Y"] = world.y, ["Z"] = world.z };

    /// <summary>Asks the server for the known doors, once.</summary>
    private static async void Load()
    {
        if (_loaded || _loading)
        {
            return;
        }

        _loading = true;
        try
        {
            var reply = await ProServer.Ask("/pro/doors", new JObject { ["Add"] = new JArray() }.ToString(Newtonsoft.Json.Formatting.None));
            Doors.Clear();
            foreach (var door in reply["Doors"] as JArray ?? new JArray())
            {
                Doors.Add(((string)door["Map"], (string)door["Key"], (float)door["X"], (float)door["Y"], (float)door["Z"]));
            }

            _loaded = true;
            Plugin.Log("Known doors: " + Doors.Count + " door(s) read from the server.");
            Changed?.Invoke();
        }
        catch (Exception e)
        {
            Plugin.LogError("Known doors could not be read from the server: " + e.Message);
        }
        finally
        {
            _loading = false;
        }
    }

    /// <summary>A door that needs a key was looked at: it shows on the map from now on (a door within 2 m of a known one counts as the same).</summary>
    internal static void Known(string key, Vector3 world)
    {
        Load();
        if (!_loaded)
        {
            return; // the list is not there yet; the door is told when it is looked at again
        }

        var map = FastTravel.CurrentMap();
        for (var i = 0; i < Doors.Count; i++)
        {
            var door = Doors[i];
            if (door.Map == map && door.Key == key && (door.X - world.x) * (door.X - world.x) + (door.Z - world.z) * (door.Z - world.z) < 4f)
            {
                if (door.Y == 0f && world.y != 0f)
                {
                    Doors[i] = (door.Map, door.Key, door.X, world.y, door.Z); // a door of the first version gets its height
                    Tell(map, key, world);
                    Changed?.Invoke();
                }

                return;
            }
        }

        Doors.Add((map, key, world.x, world.y, world.z));
        Tell(map, key, world);
        Changed?.Invoke();
    }

    private static async void Tell(string map, string key, Vector3 world)
    {
        try
        {
            await RequestHandler.PostJsonAsync("/pro/doors", new JObject { ["Add"] = new JArray { Json(map, key, world) } }.ToString(Newtonsoft.Json.Formatting.None));
        }
        catch (Exception e)
        {
            Plugin.LogError("A known door could not be sent to the server: " + e.Message);
        }
    }

    internal static void RingChanged() => Changed?.Invoke();

    /// <summary>The doors of this map the player has looked at (key template id and the position in the world).</summary>
    internal static List<(string Key, Vector3 World)> Of(string map)
    {
        Load();
        return Doors.Where(d => d.Map == map).Select(d => (d.Key, new Vector3(d.X, d.Y, d.Z))).ToList();
    }
}
#endif
