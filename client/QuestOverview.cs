using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// "Quests by map": the quests you can accept now and the ones in progress, sorted by the map they are played on
/// (one quest shows under every map it asks for). Only a list: quests are accepted at the trader.
/// </summary>
public static class QuestOverview
{
    private const string Anywhere = "any";

    // location ids as quests name them; the game's own name is used first, this is the fallback
    private static readonly (string Id, string Name)[] Maps =
    [
        ("55f2d3fd4bdc2d5f408b4567", "Factory"),
        ("59fc81d786f774390775787e", "Factory"), // night
        ("56f40101d2720b2a4d8b45d6", "Customs"),
        ("5704e3c2d2720bac5b8b4567", "Woods"),
        ("5704e554d2720bac5b8b456e", "Shoreline"),
        ("5714dbc024597771384a510d", "Interchange"),
        ("5704e5fad2720bc05b8b4567", "Reserve"),
        ("5704e4dad2720bb55b8b4567", "Lighthouse"),
        ("5714dc692459777137212e12", "Streets of Tarkov"),
        ("653e6760052c01c1c805532f", "Ground Zero"),
        ("65b8d6f5cdde2479cb2a3125", "Ground Zero"),
        ("5b0fc42d86f7744a585f9105", "The Lab"),
    ];

    /// <summary>One id per listed map (the two ground zero levels are one); null for maps that are not in the game here (terminal, suburbs, town, labyrinth).</summary>
    private static string Canonical(string id)
    {
        if (id == Anywhere)
        {
            return id;
        }

        var known = Maps.FirstOrDefault(m => m.Id == id);
        if (known.Id == null)
        {
            return null;
        }

        return Maps.First(m => m.Name == known.Name).Id;
    }

    /// <summary>The key Discovery uses for a canonical map id of the table above.</summary>
    private static string DiscoveryKey(string id)
    {
        switch (Maps.First(m => m.Id == id).Name)
        {
            case "Streets of Tarkov": return "streets";
            case "Ground Zero": return "groundzero";
            case "The Lab": return "laboratory";
            default: return Maps.First(m => m.Id == id).Name.ToLowerInvariant();
        }
    }

    /// <summary>The map key of Discovery/FastTravel for a location id of a quest; null for "any" and for maps that are not in the game here.</summary>
    internal static string MapKeyOf(string id)
    {
        var canonical = Canonical(id);
        return canonical == null || canonical == Anywhere ? null : DiscoveryKey(canonical);
    }

    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("QUESTS BY MAP", "MAPS", "", groups, Load, false);
    }

    /// <summary>The same list sorted by the trader (author 2026-12-05).</summary>
    public static async void OpenByTrader()
    {
        var groups = await LoadByTrader();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("QUESTS BY TRADER", "TRADERS", "", groups, LoadByTrader, false);
    }

    public static Task<List<MessagesPanel.Group>> Load() => Load(false);

    public static Task<List<MessagesPanel.Group>> LoadByTrader() => Load(true);

    /// <summary>
    /// The name of a quest as text: a repeatable quest carries a locale key of the game ("&lt;template&gt; name &lt;trader&gt;", with the suffix "(daily)" behind it); the client
    /// knows the text, the server does not. Anything else stays as it is.
    /// </summary>
    internal static string Readable(string name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return name;
        }

        var m = System.Text.RegularExpressions.Regex.Match(name, @"^([0-9a-f]{24} name [0-9a-f]{24})(.*)$");
        if (!m.Success)
        {
            return name;
        }

        var text = m.Groups[1].Value.Localized();
        return (string.IsNullOrEmpty(text) || text == m.Groups[1].Value ? "Repeatable quest" : text) + m.Groups[2].Value;
    }

    internal static string MapName(string id)
    {
        if (id == Anywhere)
        {
            return "Any map";
        }

        var text = (id + " Name").Localized();
        if (!string.IsNullOrEmpty(text) && text != id + " Name")
        {
            return text;
        }

        var known = Maps.FirstOrDefault(m => m.Id == id);
        return known.Name ?? "Map " + id;
    }

    /// <summary>The quest's name in the game's language (the server's own language can differ); the server's text is the fallback.</summary>
    private static string QuestName(JToken quest)
    {
        var id = (string)quest["Id"];
        var text = (id + " name").Localized();
        return string.IsNullOrEmpty(text) || text == id + " name" ? Readable((string)quest["Name"]) : text;
    }

    private static System.Func<UnityEngine.Sprite> TraderPortrait(string id)
    {
        return string.IsNullOrEmpty(id) ? null : () => ZoneService.PortraitSprite(id);
    }

    /// <summary>How far a quest in progress is (the mean of its objectives), and whether it can be handed in; -1 without a character in the world.</summary>
    internal static (int Percent, bool Ready) Progress(string questId)
    {
        try
        {
            var quest = GamePlayerOwner.MyPlayer?.QuestController?.Quests?.FirstOrDefault(q => q.Id == questId);
            if (quest == null || quest.QuestStatus != EFT.Quests.EQuestStatus.Started && quest.QuestStatus != EFT.Quests.EQuestStatus.AvailableForFinish)
            {
                return (-1, false);
            }

            var parts = new List<double>();
            foreach (var condition in quest.NecessaryConditions)
            {
                var done = quest.CompletedConditions.Contains(condition.id) || quest.IsConditionDone(condition);
                var total = Convert.ToDouble(condition.value);
                var current = !done && total > 0 && quest.ProgressCheckers.TryGetValue(condition, out var checker) ? Convert.ToDouble(checker.CurrentValue) : 0d;
                parts.Add(done ? 1d : total > 0 ? Math.Min(1d, current / total) : 0d);
            }

            return parts.Count == 0 ? (-1, false) : ((int)Math.Floor(parts.Average() * 100d), quest.QuestStatus == EFT.Quests.EQuestStatus.AvailableForFinish);
        }
        catch (Exception e)
        {
            Plugin.Trace("Quest progress: " + e.Message);
            return (-1, false);
        }
    }

    internal static string TraderName(string id)
    {
        var text = (id + " Nickname").Localized();
        return string.IsNullOrEmpty(text) || text == id + " Nickname" ? id : text;
    }

    private static async Task<List<MessagesPanel.Group>> Load(bool byTrader)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/quests/overview", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Quest overview failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the quests.");
                return null;
            }

            await Discovery.Load();
            var byMap = new Dictionary<string, List<JToken>>();
            foreach (var quest in reply["Quests"] as JArray ?? new JArray())
            {
                // only what the player has found out: quests of traders he has met, on maps he has been to
                if (!KnownQuests.Listed(quest))
                {
                    continue;
                }

                var maps = (quest["Maps"] as JArray)?.Select(m => (string)m).ToList() ?? new List<string>();
                if (maps.Count == 0)
                {
                    maps.Add(Anywhere);
                }

                var places = maps.Select(Canonical).Where(m => m != null && (m == Anywhere || KnownQuests.Always(quest) || Discovery.KnowsMap(DiscoveryKey(m)))).Distinct().ToList();
                if (byTrader && places.Count > 0)
                {
                    quest["PlaceNames"] = string.Join(", ", places.Select(MapName));
                    places = new List<string> { (string)quest["TraderId"] }; // one line per quest, under its trader
                }

                foreach (var raw in places)
                {
                    var map = raw;
                    if (!byMap.TryGetValue(map, out var list))
                    {
                        byMap[map] = list = new List<JToken>();
                    }

                    list.Add(quest);
                }
            }

            // the maps in the order of the table, other ids after them by name, "any map" last
            int Order(string id)
            {
                if (id == Anywhere)
                {
                    return int.MaxValue;
                }

                var index = Array.FindIndex(Maps, m => m.Id == id);
                return index >= 0 ? index : 1000;
            }

            var groups = new List<MessagesPanel.Group>();
            foreach (var id in byMap.Keys.OrderBy(k => byTrader ? 0 : Order(k)).ThenBy(k => byTrader ? TraderName(k) : MapName(k)))
            {
                var quests = byMap[id]
                    .OrderBy(q => (string)q["Status"] == "Available" ? 0 : 1)
                    .ThenBy(q => TraderName((string)q["TraderId"]))
                    .ThenBy(QuestName);
                var group = new MessagesPanel.Group { Key = id };
                var available = 0;
                foreach (var quest in quests)
                {
                    var isAvailable = (string)quest["Status"] == "Available";
                    available += isAvailable ? 1 : 0;
                    var level = (int?)quest["MinLevel"] ?? 0;
                    var questId = (string)quest["Id"];
                    var tracked = (bool?)quest["Tracked"] ?? true;
                    var (percent, ready) = Progress(questId);
                    ready |= (bool?)quest["Ready"] ?? false;
                    group.Rows.Add(new MessagesPanel.Row
                    {
                        Back = ready ? (Color)new Color32(70, 160, 70, 70) : (Color?)null,
                        Act = isAvailable ? (Func<Task<bool>>)null : () => QuestTrack.Toggle(questId, !tracked),
                        Verb = tracked ? "UNTRACK" : "TRACK",
                        NoBulk = true,
                        DetailKey = group.Key + "|" + questId,
                        Detail = parent => VStash.BuildQuestDetail(parent, questId), // READ: the text, the objectives and the rewards, without accepting or handing in (author 2026-12-03)
                        Label = QuestName(quest) + (isAvailable || percent < 0 ? "" : "   " + percent + " %") + (tracked ? "" : "   (not tracked)"),
                        Portrait = TraderPortrait((string)quest["TraderId"]),
                        Note = (byTrader ? (string)quest["PlaceNames"] : TraderName((string)quest["TraderId"])) + (level > 1 ? "   level " + level : "") + "   "
                               + (isAvailable ? "can be accepted" : "in progress"),
                    });
                }

                group.Name = (byTrader ? TraderName(id) : MapName(id)) + "  (" + available + " / " + group.Rows.Count + ")";
                if (available > 0)
                {
                    group.Tint = (Color)new Color32(150, 200, 120, 255);
                }

                groups.Add(group);
            }

            if (groups.Count == 0)
            {
                NotificationGate.Warn("There are no quests to show.");
                return null;
            }

            return groups;
        }
        catch (Exception e)
        {
            Plugin.LogError("Quest overview failed: " + e);
            NotificationGate.Warn("Could not read the quests.");
            return null;
        }
    }
}
