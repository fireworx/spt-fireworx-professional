using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The map case: the plan maps kept with the profile (one of each). DynamicMaps with "Require a map in your inventory" only looks at the
/// worn equipment; when it finds no map there, the maps of the case get a second chance (its check is followed by a Harmony postfix).
/// Filled and emptied from the hideout menu: maps come from the stash or from what is carried and go back to the stash.
/// </summary>
public static class MapCase
{
    private static readonly HashSet<string> Maps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static GameWorld _world;
    private static Type _utils;
    private static bool _patched, _gaveUp;
    private static int _tries;
    private static float _next;

    /// <summary>The maps in the case as the client knows them (template ids), for the case tiles.</summary>
    internal static List<string> Snapshot() => Maps.ToList();

    /// <summary>True when the player has the map of this location (key as <see cref="FastTravel.Key"/>) in the case or on him; always true when DynamicMaps does not require a map or is not there.</summary>
    internal static bool Owns(string key) => Owns(key, out _);

    internal static bool Owns(string key, out string why)
    {
        why = "";
        try
        {
            if (!Plugin.ForceMapRequirement || _utils == null)
            {
                why = "no requirement (rule " + Plugin.ForceMapRequirement + ", DynamicMaps hooked " + (_utils != null) + ")";
                return true;
            }

            var lookup = _utils.GetField("MapLookUp", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) as IDictionary;
            if (lookup == null)
            {
                why = "no lookup table";
                return true;
            }

            var carried = new HashSet<string>(Maps, StringComparer.OrdinalIgnoreCase); // only the maps in the case count (author 2026-11-26)

            foreach (DictionaryEntry entry in lookup)
            {
                if (string.Equals(FastTravel.Key((string)entry.Key), key, StringComparison.OrdinalIgnoreCase) && carried.Contains((string)entry.Value))
                {
                    why = "template " + entry.Value + " in case " + Maps.Contains((string)entry.Value) + ", location " + entry.Key;
                    return true;
                }
            }

            why = "not in the map case (" + carried.Count + " map(s) in it)";
            return false;
        }
        catch (Exception e)
        {
            Plugin.Trace("Map case check failed: " + e.Message);
            why = "check failed";
            return true;
        }
    }

    /// <summary>Called every frame: reads the case at the start of a raid and hooks DynamicMaps once it is there.</summary>
    public static void Tick()
    {
        var world = Singleton<GameWorld>.Instance;
        if (world != null && world != _world && Plugin.IsInRaid())
        {
            _world = world;
            _ = Refresh();
        }

        if (_patched || _gaveUp || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 5f;
        if (++_tries > 24)
        {
            _gaveUp = true;
            return;
        }

        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a =>
                {
                    try
                    {
                        return a.GetType("DynamicMaps.Utils.GameUtils", false);
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                })
                .FirstOrDefault(t => t != null);
            var method = type?.GetMethod("ShouldShowMapInRaid", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (method == null)
            {
                return;
            }

            _utils = type;
            _patched = true;
            new Harmony("pro.mapcase").Patch(method, postfix: new HarmonyMethod(typeof(MapCase), nameof(ShouldShowPost)));
            Plugin.Log("DynamicMaps found: the maps of the map case count as maps in the inventory.");
        }
        catch (Exception e)
        {
            _gaveUp = true;
            Plugin.LogError("Map case: DynamicMaps could not be hooked: " + e.Message);
        }
    }

    /// <summary>DynamicMaps found no map among the carried things: the case may hold the map of this location.</summary>
    public static void ShouldShowPost(ref bool __result)
    {
        if (__result || Maps.Count == 0)
        {
            return;
        }

        try
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            var lookup = _utils?.GetField("MapLookUp", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) as IDictionary;
            var location = player?.Location;
            if (location != null && lookup != null && lookup.Contains(location) && Maps.Contains((string)lookup[location]))
            {
                __result = true;
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Map case check failed: " + e.Message);
        }
    }

    /// <summary>The case was read from the server at least once (see Keyring.Loaded).</summary>
    internal static bool Loaded;

    public static async Task<JObject> Refresh()
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mapcase/list", "{}"));
            if ((bool?)reply["Ok"] ?? false)
            {
                var before = new HashSet<string>(Maps, StringComparer.OrdinalIgnoreCase);
                Maps.Clear();
                foreach (var tpl in reply["Maps"] as JArray ?? new JArray())
                {
                    Maps.Add((string)tpl);
                }

                if (!before.SetEquals(Maps))
                {
                    WorldMap.Invalidate(); // a map went into the case or out of it: the world map is made again (author 2026-11-26)
                }

                Loaded = true;
                Plugin.Log("Map case: " + Maps.Count + " map(s).");
                return reply;
            }

            Plugin.LogError("Map case: " + reply["Error"]);
        }
        catch (Exception e)
        {
            Plugin.LogError("Map case could not be read: " + e.Message);
        }

        return null;
    }

    // --- the window ------------------------------------------------------------------------------------------------------------

    /// <summary>One window for the key ring and the map case.</summary>
    public static async void Open()
    {
        var groups = await Both();
        if (groups != null)
        {
            MessagesPanel.Open("CASES", "CASES", "", groups, Both, false);
        }
    }

    private static async Task<List<MessagesPanel.Group>> Both()
    {
        var keys = await Keyring.Groups();
        var maps = await Groups();
        if (keys == null && maps == null)
        {
            return null;
        }

        var all = new List<MessagesPanel.Group>();
        all.AddRange(keys ?? new List<MessagesPanel.Group>());
        all.AddRange(maps ?? new List<MessagesPanel.Group>());
        return all;
    }

    private static Item Make(string tpl)
    {
        try
        {
            return Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string Name(Item item, string tpl) => item != null ? item.ShortName.Localized() : tpl;

    internal static async Task<List<MessagesPanel.Group>> Groups()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var reply = await Refresh();
            if (player == null || reply == null)
            {
                NotificationGate.Warn("Could not read the map case.");
                return null;
            }

            var inCase = new MessagesPanel.Group { Key = "mcase", Name = "Map case (" + Maps.Count + " maps)" };
            foreach (var tpl in Maps.ToList())
            {
                var t = tpl;
                var item = Make(t);
                inCase.Rows.Add(new MessagesPanel.Row { Item = item, Label = Name(item, t), Verb = "TAKE OUT", NoBulk = true, Act = () => TakeOut(t) });
            }

            if (inCase.Rows.Count == 0)
            {
                inCase.Rows.Add(new MessagesPanel.Row { Label = "The map case is empty. Maps in it count as maps in your inventory." });
            }

            var stash = new MessagesPanel.Group { Key = "mstash", Name = "Maps in the stash" };
            foreach (var entry in reply["Stash"] as JArray ?? new JArray())
            {
                var id = (string)entry["Id"];
                var tpl = (string)entry["Tpl"];
                var item = Make(tpl);
                stash.Rows.Add(new MessagesPanel.Row { Item = item, Label = Name(item, tpl), Verb = "PUT IN", NoBulk = true, Act = () => PutIn(player, null, id, tpl) });
            }

            if (stash.Rows.Count == 0)
            {
                stash.Rows.Add(new MessagesPanel.Row { Label = "No map in the stash." });
            }

            var carried = new MessagesPanel.Group { Key = "mcarried", Name = "Maps you carry" };
            foreach (var (item, container) in LocalTrade.SendableItems(player))
            {
                var tpl = item.TemplateId.ToString();
                if (Maps.Contains(tpl) || !IsMapItem(item))
                {
                    continue;
                }

                var it = item;
                carried.Rows.Add(new MessagesPanel.Row
                {
                    Item = it, Label = Name(it, tpl) + "   (" + container + ")", Verb = "PUT IN", NoBulk = true, Act = () => PutIn(player, it, null, tpl)
                });
            }

            if (carried.Rows.Count == 0)
            {
                carried.Rows.Add(new MessagesPanel.Row { Label = "You carry no map." });
            }

            return new List<MessagesPanel.Group> { inCase, stash, carried };
        }
        catch (Exception e)
        {
            Plugin.LogError("Map case window failed: " + e);
            NotificationGate.Warn("Could not open the map case, see log.");
            return null;
        }
    }

    /// <summary>A plan map: the item type of the maps ("Map" in the game's item types).</summary>
    internal static bool IsMapItem(Item item)
    {
        try
        {
            return item.GetType().Name.IndexOf("Map", StringComparison.OrdinalIgnoreCase) >= 0
                   || (item.Template?.Parent != null && item.Template.Parent.ToString() == "567849dd4bdc2d150f8b456e");
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static async Task<bool> TakeOut(string tpl)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mapcase/take", JsonConvert.SerializeObject(new { Tpl = tpl })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Could not take the map out: " + reply["Error"]);
                return false;
            }

            NotificationGate.Message("Map taken out, it is in your stash.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Taking a map out failed: " + e);
            NotificationGate.Warn("Could not take the map out, see log.");
            return false;
        }
    }

    internal static async Task<bool> PutIn(Player player, Item carried, string stashId, string tpl)
    {
        var guarded = false;
        try
        {
            if (carried != null)
            {
                StatsGuard.Begin(player.Profile);
                guarded = true;
                if (!await LocalTrade.TakeForServer(player, carried, 1))
                {
                    NotificationGate.Warn("Could not take the map out of your inventory.");
                    return false;
                }
            }

            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mapcase/put", JsonConvert.SerializeObject(new { Id = stashId ?? "", Tpl = tpl })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Map case: putting a map in failed on the server: " + reply["Error"] + (carried != null ? " (the map was already taken)" : ""));
                if (carried != null)
                {
                    await LocalTrade.Give(player, carried);
                }

                NotificationGate.Warn("Could not put the map in: " + reply["Error"]);
                return false;
            }

            NotificationGate.Message("Map put into the map case.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Putting a map in failed: " + e);
            NotificationGate.Warn("Could not put the map in, see log.");
            return false;
        }
        finally
        {
            if (guarded)
            {
                StatsGuard.Revert();
                StatsGuard.End();
            }
        }
    }
}
