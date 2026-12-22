using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// "Quests by map": the quests you can accept now and the ones in progress, sorted by the map they are played on
/// (one quest shows under every map it asks for). Only a list: quests are accepted at the trader.
/// </summary>
public static class QuestOverview
{
    private const string Anywhere = "any";
    /// <summary>The group of the main story chapters, apart from the side quests of the traders (author 2026-12-12).</summary>
    private const string StoryGroup = "story";

    /// <summary>The groups of quests on maps the player has not been on and of persons he has not met (author 2026-12-12: everything is listed, what is not known says so).</summary>
    private const string UnknownMap = "unknown map", UnknownPerson = "unknown person";

    /// <summary>What a quest does to others ("Finishing it fails Big Customer (Prapor)"), one line (author 2026-12-12); empty when nothing.</summary>
    internal static string Consequences(JToken quest)
    {
        var list = (quest?["Consequences"] as JArray)?.Select(c => (string)c).Where(c => !string.IsNullOrEmpty(c)).ToList();
        var text = list == null || list.Count == 0 ? "" : "(!) " + string.Join(" - ", list);
        var id = (string)quest?["Id"];
        if (!string.IsNullOrEmpty(id))
        {
            ConsequencesById[id] = text; // the hand-in window warns with it
        }

        return text;
    }

    /// <summary>The objectives "finish step X" of the story chapters with what the step asks (author 2026-12-12: the quest window showed their ids); read with the overview.</summary>
    internal static readonly Dictionary<string, string> StoryObjectives = new Dictionary<string, string>();

    internal static void NoteStoryObjectives(JToken reply)
    {
        if (reply?["StoryObjectives"] is JObject objectives)
        {
            foreach (var pair in objectives)
            {
                StoryObjectives[pair.Key] = (string)pair.Value;
            }
        }

        if (reply?["StoryObjectiveMaps"] is JObject maps)
        {
            foreach (var pair in maps)
            {
                StoryObjectiveMaps[pair.Key] = (pair.Value as JArray ?? new JArray()).Select(m => (string)m).ToList();
            }
        }
    }

    private static readonly Dictionary<string, List<string>> StoryObjectiveMaps = new Dictionary<string, List<string>>();

    /// <summary>
    /// The text of a story objective with its maps: only maps the player knows are named, the others are "map not known" (author 2026-12-12: the lists only show what the player has found out).
    /// Null when the objective is not one of the story.
    /// </summary>
    internal static string StoryObjective(string conditionId)
    {
        if (!StoryObjectives.TryGetValue(conditionId ?? "", out var text))
        {
            return null;
        }

        if (!StoryObjectiveMaps.TryGetValue(conditionId, out var maps) || maps.Count == 0)
        {
            return text;
        }

        var names = maps.Select(m => !Plugin.HideUnknownQuests || KnownMap(m) ? MapName(m) : "map not known").Distinct().ToList();
        return text + " (" + string.Join(", ", names) + ")";
    }

    /// <summary>The player has been on the map (a map the quest lists do not know, Terminal or Icebreaker, counts as known by its name only when he has seen it).</summary>
    private static bool KnownMap(string id)
    {
        var key = MapKeyOf(id);
        return key != null ? Discovery.KnowsMap(key) : Discovery.NamedMaps.Contains(FastTravel.Key(MapNameKey(id)), StringComparer.OrdinalIgnoreCase);
    }

    private static string MapNameKey(string id) => id == "65cc8f81a9aac3e77d0cfd3e" ? "terminal" : id == "69af492a4819ea4ba10a69c5" ? "icebreaker" : id == "6733700029c367a3d40b02af" ? "labyrinth" : id;

    /// <summary>The consequences of each quest as last read from the server (empty when none).</summary>
    internal static readonly Dictionary<string, string> ConsequencesById = new Dictionary<string, string>();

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

        MessagesPanel.Open("QUESTS BY PERSON", "PERSONS", "", groups, LoadByTrader, false);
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
                var done = quest.CompletedConditions.Contains(condition) || quest.IsConditionDone(condition);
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
            var reply = await ProServer.Ask("/pro/quests/overview");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Quest overview failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the quests.");
                return null;
            }

            await Discovery.Load();
            NoteStoryObjectives(reply);
            var byMap = new Dictionary<string, List<JToken>>();
            foreach (var quest in reply["Quests"] as JArray ?? new JArray())
            {
                // everything is listed (author 2026-12-12). With Hide Unknown Quests on, what the player has not found out yet is not named: a new quest is "New quest - visit <person>",
                // a person not met "person not known", a map not visited "map not known"; off, everything is named
                if (!KnownQuests.Open(quest))
                {
                    continue;
                }

                var mask = Plugin.HideUnknownQuests;
                var traderKnown = !mask || KnownQuests.Story(quest) || KnownQuests.Always(quest) || Discovery.KnowsTrader((string)quest["TraderId"]);
                quest["TraderKnown"] = traderKnown;
                var maps = (quest["Maps"] as JArray)?.Select(m => (string)m).ToList() ?? new List<string>();
                var all = maps.Select(Canonical).Where(m => m != null).Distinct().ToList();
                if (all.Count == 0)
                {
                    all.Add(Anywhere);
                }

                var places = all.Where(m => m == Anywhere || !mask || KnownQuests.Always(quest) || Discovery.KnowsMap(DiscoveryKey(m))).ToList();
                var unknownMaps = all.Count - places.Count;
                quest["PlaceNames"] = string.Join(", ", places.Where(p => p != Anywhere).Select(MapName).Concat(unknownMaps > 0 ? new[] { "map not known" } : new string[0]));
                if (unknownMaps > 0)
                {
                    places.Add(UnknownMap);
                }

                if (KnownQuests.Story(quest))
                {
                    places = new List<string> { StoryGroup }; // a chapter of the main story stands in its own group, not among the side quests
                }
                else if (byTrader)
                {
                    places = new List<string> { traderKnown ? (string)quest["TraderId"] : UnknownPerson }; // one line per quest, under its person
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

                if (id == StoryGroup)
                {
                    return -1;
                }

                if (id == UnknownMap || id == UnknownPerson)
                {
                    return int.MaxValue - 1;
                }

                var index = Array.FindIndex(Maps, m => m.Id == id);
                return index >= 0 ? index : 1000;
            }

            var groups = new List<MessagesPanel.Group>();
            foreach (var id in byMap.Keys.OrderBy(k => k == StoryGroup ? -1 : k == UnknownPerson || k == UnknownMap ? 1 : byTrader ? 0 : Order(k)).ThenBy(k => byTrader ? TraderName(k) : MapName(k)))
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
                    available += isAvailable && string.IsNullOrEmpty((string)quest["Waits"]) ? 1 : 0; // only what can be taken now counts
                    var level = (int?)quest["MinLevel"] ?? 0;
                    var questId = (string)quest["Id"];
                    var tracked = (bool?)quest["Tracked"] ?? true;
                    var known = (bool?)quest["TraderKnown"] ?? true;
                    var waits = isAvailable ? (string)quest["Waits"] ?? "" : ""; // offered, but its start conditions are not met yet (author 2026-12-12)
                    var hidden = isAvailable && Plugin.HideUnknownQuests && !KnownQuests.Story(quest); // its name is seen at the person
                    var consequences = Consequences(quest);
                    var (percent, ready) = Progress(questId);
                    ready |= (bool?)quest["Ready"] ?? false;
                    group.Rows.Add(new MessagesPanel.Row
                    {
                        Back = ready ? (Color)new Color32(70, 160, 70, 70) : (Color?)null,
                        Act = isAvailable ? (Func<Task<bool>>)null : () => QuestTrack.Toggle(questId, !tracked),
                        Verb = tracked ? "UNTRACK" : "TRACK",
                        NoBulk = true,
                        DetailKey = hidden ? null : group.Key + "|" + questId,
                        Detail = hidden ? null : parent => VStash.BuildQuestDetail(parent, questId), // READ: the text, the objectives and the rewards, without accepting or handing in (author 2026-12-03)
                        Label = (hidden ? "New quest" : QuestName(quest)) + (isAvailable || percent < 0 ? "" : "   " + percent + " %") + (tracked ? "" : "   (not tracked)"),
                        Portrait = known ? TraderPortrait((string)quest["TraderId"]) : null,
                        Note = (id == StoryGroup ? "story chapter" + (string.IsNullOrEmpty((string)quest["PlaceNames"]) ? "" : "   " + (string)quest["PlaceNames"])
                                   : byTrader ? (string)quest["PlaceNames"] + (known ? "" : "   person not known") : known ? TraderName((string)quest["TraderId"]) : "person not known")
                               + (level > 1 ? "   level " + level : "") + "   "
                               + (waits.Length > 0 ? "needs " + waits : hidden ? "visit " + (known ? TraderName((string)quest["TraderId"]) : "person") : isAvailable ? "can be accepted" : "in progress") + (hidden || consequences.Length == 0 ? "" : "   " + consequences),
                    });
                }

                group.Name = (id == StoryGroup ? "Main story" : id == UnknownPerson ? "Person not known" : id == UnknownMap ? "Map not known" : byTrader ? TraderName(id) : MapName(id)) + "  (" + available + " / " + group.Rows.Count + ")";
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
