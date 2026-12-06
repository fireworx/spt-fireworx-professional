using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Professional;

/// <summary>
/// Why an item is on the wishlist, for the popup over it (author 2026-12-06): every need that asks for it, with the amount and what is there, and the name of the quest, station, craft or
/// build. Filled whenever the automatic wishlist is worked out; what is on the list without any of these was put there by the player.
/// </summary>
internal static class WishReasons
{
    private static Dictionary<string, List<string>> _reasons = new Dictionary<string, List<string>>();
    private static float _at = -1000f;

    /// <summary>The needs were not read for a while (the popup asks for them then).</summary>
    internal static bool Stale => Time.unscaledTime - _at > 90f;

    internal static void Asked() => _at = Time.unscaledTime;

    internal static string For(string tpl) => _reasons.TryGetValue(tpl, out var lines) ? string.Join("\n", lines.Take(8)) + (lines.Count > 8 ? "\n- and " + (lines.Count - 8) + " more" : "") : "- added by you";

    internal static void Take(JObject needs, Func<string, int, int> have)
    {
        var map = new Dictionary<string, List<string>>();

        void Add(JToken cost, string what)
        {
            var tpl = (string)cost["Tpl"];
            if (string.IsNullOrEmpty(tpl))
            {
                return;
            }

            var count = (int?)cost["Count"] ?? 1;
            var there = have(tpl, (int?)cost["Stash"] ?? 0);
            var line = "- " + what + ": " + count + "x (have " + there + ")";
            foreach (var key in new[] { tpl }.Concat((cost["Any"] as JArray ?? new JArray()).Select(a => (string)a)).Distinct())
            {
                if (!map.TryGetValue(key, out var lines))
                {
                    map[key] = lines = new List<string>();
                }

                if (!lines.Contains(line))
                {
                    lines.Add(line);
                }
            }
        }

        IEnumerable<JToken> All(JToken list) => list as JArray ?? new JArray();

        try
        {
            foreach (var quest in All(needs["QuestList"]))
            {
                var name = (string)quest["Name"];
                var id = (string)quest["Id"];
                var local = (id + " name").Localized();
                foreach (var cost in All(quest["Items"]))
                {
                    Add(cost, "Quest " + (local != id + " name" && !string.IsNullOrEmpty(local) ? local : name));
                }
            }

            foreach (var station in All(needs["Stations"]))
            {
                var area = (int?)station["Area"] ?? -1;
                var key = "hideout_area_" + area + "_name";
                var label = key.Localized();
                foreach (var cost in All(station["Items"]))
                {
                    Add(cost, "Hideout " + (label == key ? "station " + area : label) + " level " + (((int?)station["Level"] ?? 0) + 1));
                }
            }

            foreach (var cost in All(needs["Tools"]))
            {
                Add(cost, "Hideout tool for crafting");
            }

            foreach (var craft in All(needs["CraftList"]))
            {
                var product = (string)craft["Product"];
                var label = string.IsNullOrEmpty(product) ? "" : (product + " ShortName").Localized();
                foreach (var cost in All(craft["Items"]).Concat(All(craft["Tools"])))
                {
                    Add(cost, "Wished craft " + label);
                }
            }

            foreach (var build in All(needs["BuildList"]))
            {
                foreach (var cost in All(build["Items"]))
                {
                    Add(cost, "Weapon build " + (string)build["Name"]);
                }
            }

            foreach (var cost in All(needs["Reserves"]))
            {
                Add(cost, "Stock to keep in the stash");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Wish reasons: " + e.Message);
        }

        _reasons = map;
        _at = Time.unscaledTime;
    }

    internal static void Key(string tpl, string map, int there, int wanted)
    {
        if (!_reasons.TryGetValue(tpl, out var lines))
        {
            _reasons[tpl] = lines = new List<string>();
        }

        var line = "- Key" + (string.IsNullOrEmpty(map) ? "" : " (" + map + ")") + ": " + wanted + "x (have " + there + ")";
        if (!lines.Contains(line))
        {
            lines.Add(line);
        }
    }
}
