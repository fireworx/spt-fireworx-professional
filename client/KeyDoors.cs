using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Professional;

/// <summary>
/// Which door a key opens (author 2026-12-03: the item popup of a key should say which room on the map): the game's data does not name the rooms, but every locked door of a raid map
/// knows its key. Each raid the doors with a key are noted (map, name of the door and of the place it hangs in, position) in a file of the config folder; the popup of a key then shows
/// the doors seen so far. A key whose map was not visited yet says so.
/// </summary>
internal static class KeyDoors
{
    private static string FilePath => Path.Combine(global::BepInEx.Paths.ConfigPath, "FireWorx-PRO.keydoors.json");
    private static JObject _data;
    private static GameWorld _scanned;
    private static float _at;
    private static GameWorld _seen;

    private static JObject Data
    {
        get
        {
            if (_data == null)
            {
                try
                {
                    _data = File.Exists(FilePath) ? JObject.Parse(File.ReadAllText(FilePath)) : new JObject();
                }
                catch (Exception)
                {
                    _data = new JObject();
                }
            }

            return _data;
        }
    }

    private static string Place(Transform door)
    {
        var names = new List<string>();
        for (var t = door; t != null && names.Count < 6; t = t.parent)
        {
            names.Add(t.name);
        }

        return string.Join(" < ", names);
    }

    internal static void Tick()
    {
        var world = Singleton<GameWorld>.Instance;
        if (world != null && !ReferenceEquals(world, _seen) && Plugin.IsInRaid()) // counted from the raid, not from the loading
        {
            _seen = world;
            _at = Time.unscaledTime + 14f; // not in the first frames of the raid, where everything else searches the scene too
        }

        if (world == null || ReferenceEquals(world, _scanned) || !Plugin.IsInRaid() || Time.unscaledTime < _at)
        {
            return;
        }

        _at = Time.unscaledTime + 30f;
        try
        {
            var map = world.LocationId?.ToLowerInvariant();
            var doors = UnityEngine.Object.FindObjectsOfType<Door>(true).Where(d => d != null && !string.IsNullOrEmpty(d.KeyId)).ToList();
            if (string.IsNullOrEmpty(map) || doors.Count == 0)
            {
                return;
            }

            _scanned = world;
            foreach (var group in doors.GroupBy(d => d.KeyId))
            {
                var list = new JArray();
                foreach (var d in group.Take(4))
                {
                    var p = d.transform.position;
                    list.Add(new JObject { ["Map"] = map, ["Door"] = Place(d.transform), ["At"] = Math.Round(p.x) + ", " + Math.Round(p.y) + ", " + Math.Round(p.z) });
                }

                Data[group.Key] = list;
            }

            File.WriteAllText(FilePath, Data.ToString(Newtonsoft.Json.Formatting.None));
            Plugin.Log("TEST key doors: " + doors.Count + " door(s) with a key on " + map + ", " + Data.Count + " key(s) known in all - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Key doors: " + e.Message);
        }
    }

    /// <summary>The door(s) of a key as popup lines, or a note that the map was not seen yet; null for an item that is no key.</summary>
    internal static string Describe(EFT.InventoryLogic.Item item)
    {
        var component = Keyring.KeyOf(item);
        if (component == null)
        {
            return null;
        }

        var keyId = component.Template.KeyId;
        if (string.IsNullOrEmpty(keyId) || !(Data[keyId] is JArray list) || list.Count == 0)
        {
            return "Door not seen yet (go to the map it belongs to)";
        }

        return string.Join("\n", list.Select(d => "Opens: " + Readable((string)d["Door"]) + " (" + MapName((string)d["Map"]) + ", " + (string)d["At"] + ")"));
    }

    /// <summary>The side (USEC, BEAR) and the level of a dog tag for its tile, or null.</summary>
    internal static (string Side, string Level)? TagParts(EFT.InventoryLogic.Item item)
    {
        try
        {
            foreach (var component in item.Components)
            {
                if (component == null || component.GetType().Name != "DogtagComponent")
                {
                    continue;
                }

                object Read(string name) => component.GetType().GetProperty(name)?.GetValue(component) ?? component.GetType().GetField(name)?.GetValue(component);
                return ((Read("Side")?.ToString() ?? "").ToUpperInvariant(), Read("Level")?.ToString() ?? "");
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    /// <summary>"USEC, level 42, Nickname" for a dog tag (side, level and name of the one it was taken from), else null.</summary>
    internal static string TagInfo(EFT.InventoryLogic.Item item)
    {
        try
        {
            foreach (var component in item.Components)
            {
                if (component == null || component.GetType().Name != "DogtagComponent")
                {
                    continue;
                }

                object Read(string name) => component.GetType().GetProperty(name)?.GetValue(component) ?? component.GetType().GetField(name)?.GetValue(component);
                var side = Read("Side")?.ToString();
                var level = Read("Level");
                var nick = Read("Nickname")?.ToString();
                return (string.IsNullOrEmpty(side) ? "" : side.ToUpperInvariant() + ", ") + "level " + level + (string.IsNullOrEmpty(nick) ? "" : ", " + nick);
            }
        }
        catch (Exception)
        {
        }

        return null;
    }

    private static string MapName(string id)
    {
        try
        {
            return FastTravel.MapName(FastTravel.Key(id));
        }
        catch (Exception)
        {
            return id;
        }
    }

    /// <summary>The name of the place a door hangs in, without the model names of the door ("Outside_Door_Metal_17_R_210-100_Door", "DOORS", "Variant"): "bytovka (1)" becomes "Bytovka"; a door without a place is just "a door".</summary>
    private static string Readable(string path)
    {
        foreach (var name in (path ?? "").Split(new[] { " < " }, StringSplitOptions.RemoveEmptyEntries))
        {
            var lower = name.ToLowerInvariant();
            if (lower.Contains("door") || lower.Contains("variant") || lower.Contains("_box") || lower.Length < 3)
            {
                continue;
            }

            var clean = System.Text.RegularExpressions.Regex.Replace(name.Replace('_', ' '), @"\s*\(\d+\)$", "").Trim();
            return clean.Length == 0 ? "a door" : char.ToUpperInvariant(clean[0]) + clean.Substring(1);
        }

        return "a door";
    }
}
