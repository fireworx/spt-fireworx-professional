using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;
using UnityEngine;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;

namespace Professional;

/// <summary>
/// What the player can do on the map he is going to (author 2026-11-24, the change of a map takes about 90 seconds): on the black deploy screen, under the note "Transit to
/// ..." or "Deploying to ...", the quests of this map, the traders still to discover here and the transits from here not used yet. The data is fetched when the
/// screen starts; empty parts are left out. Drawn by <see cref="TransitNotice"/>.
/// </summary>
internal static class Briefing
{
    private const int MaxQuests = 10;

    /// <summary>Header and lines, ready to draw (a line starting with "# " is a header).</summary>
    internal static List<string> Lines = new List<string>();

    /// <summary>The day and the time, drawn in the middle under the title (author 2026-11-27).</summary>
    internal static List<string> DayLines = new List<string>();

    internal static void Prepare(string map)
    {
        Lines = new List<string>();
        DayLines = new List<string>();
        Phases.Clear();
        _loadingSince = UnityEngine.Time.unscaledTime;
        Build(map);
    }

    // ------------------------------------------------------------ the loading of the raid (author 2026-11-26): the game's own status of the deploy screen, which the black briefing covers

    private static readonly List<(string Text, float? Progress)> Phases = new List<(string Text, float? Progress)>();
    private static float _loadingSince;

    /// <summary>How many phases the loading container shows at once.</summary>
    internal const int VisiblePhases = 3;

    /// <summary>The status of the raid loading as the game reports it, one line per phase (a finished phase is marked done), and the time since the briefing began.</summary>
    internal static List<string> LoadingLines()
    {
        var lines = new List<string>();
        var passed = TimeSpan.FromSeconds(UnityEngine.Time.unscaledTime - _loadingSince);
        lines.Add("# RAID LOADING   " + ((int)passed.TotalMinutes).ToString("00") + ":" + passed.Seconds.ToString("00"));
        if (Phases.Count == 0)
        {
            lines.Add("Preparing");
            return lines;
        }

        // a container that scrolls by itself: only the last phases are shown, so the rest of the briefing stays where it is
        var first = Math.Max(0, Phases.Count - VisiblePhases);
        if (first > 0)
        {
            lines[0] += "   (+" + first + " earlier)";
        }

        for (var i = first; i < Phases.Count; i++)
        {
            var phase = Phases[i];
            var last = i == Phases.Count - 1;
            lines.Add("Phase " + (i + 1) + ":  " + phase.Text + (last ? (phase.Progress.HasValue ? "  " + Math.Round(phase.Progress.Value * 100f) + " %" : "") : "   done"));
        }

        return lines;
    }

    /// <summary>The game reports NaN for a phase without a measure ("Loading objects"): no percentage then.</summary>
    private static float? ValidProgress(float? progress) => progress.HasValue && !float.IsNaN(progress.Value) && !float.IsInfinity(progress.Value) ? progress : null;

    /// <summary>The setter of the matching status (status text and progress) of the deploy screen: every change is noted as a phase.</summary>
    private static void StatusChanged((string status, float? progress) value)
    {
        try
        {
            if (!TransitNotice.Active || string.IsNullOrEmpty(value.status))
            {
                return;
            }

            var text = System.Text.RegularExpressions.Regex.Replace(value.status.Localized(), "<[^>]+>", "").Trim();
            if (Phases.Count > 0 && Phases[Phases.Count - 1].Text == text)
            {
                Phases[Phases.Count - 1] = (text, ValidProgress(value.progress));
                return;
            }

            Phases.Add((text, ValidProgress(value.progress)));
            Plugin.Log("TEST briefing loading: phase " + Phases.Count + " \"" + text + "\"" + (ValidProgress(value.progress).HasValue ? " " + Math.Round(value.progress.Value * 100f) + " %" : "") + " after " + Math.Round(UnityEngine.Time.unscaledTime - _loadingSince) + " s - ok." + StartTimes.Memory());
        }
        catch (Exception e)
        {
            Plugin.LogError("Briefing loading status: " + e.Message);
        }
    }

    private static async void Build(string map)
    {
        try
        {
            await Discovery.Load();
            var lines = new List<string>();
            var dayLines = new List<string>();

            // time, day and season of the raid time, and the stations that need fuel or a filter (server route briefing)
            var info = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/briefing", "{}"));
            if ((bool?)info["Ok"] ?? false)
            {
                var clock = RaidClock.Saved.HasValue ? RaidClock.Saved.Value.ToString("00") + ":" + RaidClock.SavedMinute.ToString("00") : "";
                var days = (double)info["HoursToNextSeason"] / 24d;
                dayLines.Add("# THE DAY");
                dayLines.Add((clock.Length > 0 ? "Time " + clock + "     " : "") + (string.IsNullOrEmpty((string)info["Date"]) ? "Day " + (int)info["Day"] : (string)info["Date"]) + "     " + (string)info["Season"]
                          + "   (" + (days >= 1 ? Math.Round(days, 1) + " days" : Math.Round(days * 24d) + " hours") + " to " + ((string)info["NextSeason"]).ToLowerInvariant() + ")");
                var weather = (string)info["Weather"];
                if (!string.IsNullOrEmpty(weather))
                {
                    dayLines.Add("Weather  " + weather);
                }

                var needs = (info["Needs"] as JArray ?? new JArray()).Select(n => (string)n).ToList();
                if (needs.Count > 0)
                {
                    lines.Add("# STATION NEEDS");
                    lines.AddRange(needs);
                }
            }

            // quests of this map, of traders the player has met
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/quests/overview", "{}"));
            var quests = (reply["Quests"] as JArray ?? new JArray())
                .Where(q => KnownQuests.Listed(q) && (q["Maps"] as JArray ?? new JArray()).Any(m => QuestOverview.MapKeyOf((string)m) == map))
                .OrderBy(q => (string)q["Status"] == "Active" ? 0 : 1).ThenBy(q => (string)q["Name"])
                .ToList();
            // quests without a map of their own (many repeatable ones) can be done here too: one line for them
            var anyMap = (reply["Quests"] as JArray ?? new JArray()).Count(q => KnownQuests.Listed(q) && !(q["Maps"] as JArray ?? new JArray()).Any(m => QuestOverview.MapKeyOf((string)m) != null));
            if (quests.Count > 0)
            {
                lines.Add("# QUESTS ON THIS MAP (" + quests.Count + ")");
                foreach (var quest in quests.Take(MaxQuests))
                {
                    lines.Add(QuestOverview.Readable((string)quest["Name"]) + "   " + (((string)quest["Status"]) == "Active" ? "(in progress)" : "(can be accepted)"));
                }

                if (quests.Count > MaxQuests)
                {
                    lines.Add("+ " + (quests.Count - MaxQuests) + " more");
                }
            }

            if (anyMap > 0)
            {
                if (quests.Count == 0)
                {
                    lines.Add("# QUESTS ON THIS MAP (0)");
                }

                lines.Add("+ " + anyMap + " quest(s) that can be done on any map");
            }

            // traders on this map the player has not met yet
            var mapName = FastTravel.MapName(map);
            var traders = PocketMenu.TraderPlaces.Where(p => p.Value.Contains(mapName) && !Discovery.KnowsTrader(p.Key)).Select(p => QuestOverview.TraderName(p.Key)).OrderBy(n => n).ToList();
            if (traders.Count > 0)
            {
                lines.Add("# TRADERS TO DISCOVER HERE");
                lines.AddRange(traders);
            }

            // transits from this map that were not used yet
            var transits = FastTravel.LinkPairs().Where(l => l.A == map || l.B == map).Select(l => l.A == map ? l.B : l.A).Where(o => !Discovery.KnowsLink(map, o)).Select(FastTravel.MapName).OrderBy(n => n).ToList();
            if (transits.Count > 0)
            {
                lines.Add("# TRANSITS NOT USED YET");
                lines.AddRange(transits.Select(t => "to " + t));
            }

            // the black board: what is taken and how far, and how many quests wait (author 2026-11-27)
            try
            {
                var board = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/board/list", "{}"));
                if ((bool?)board["Ok"] ?? false)
                {
                    var slots = board["Slots"] as JArray ?? new JArray();
                    var open = 0;
                    var taken = new List<string>();
                    foreach (var slot in slots)
                    {
                        var active = slot["Active"];
                        if (active == null || active.Type == JTokenType.Null)
                        {
                            open++;
                            continue;
                        }

                        var who = HideoutBuild.Localized((string)slot["Trader"] + " Nickname", (string)slot["Trader"]);
                        taken.Add(who + ": " + ((string)active["Kind"] == "boss" ? "kill the boss " + HideoutBuild.Localized((string)active["Target"], (string)active["Target"]) + " on " + (string)active["Map"] : (string)active["Kind"] == "kill" ? "kill " + (int)active["Count"] + " " + (string)active["Target"] + "  " + Math.Min((int)slot["Progress"], (int)active["Count"]) + " / " + (int)active["Count"] : "hand in an item"));
                    }

                    if (slots.Count > 0)
                    {
                        lines.Add("# BLACK BOARD");
                        lines.AddRange(taken);
                        lines.Add(open + " quest(s) waiting to be taken");
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Briefing board: " + e.Message);
            }

            DayLines = dayLines;
            Lines = lines;
            Plugin.Log("TEST briefing: " + quests.Count + " quest(s), " + traders.Count + " trader(s) to discover, " + transits.Count + " transit(s) not used yet on " + map + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Briefing failed: " + e.Message);
        }
    }

    // ------------------------------------------------------------ the raid start: the screen "Matchmaker Time Has Come" shows the map the raid goes to

    public static void Install()
    {
        var harmony = new Harmony("pro.briefing");
        var count = 0;
        foreach (var method in typeof(MatchmakerTimeHasCome).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(m => m.Name == "Show"))
        {
            harmony.Patch(method, postfix: new HarmonyMethod(typeof(Briefing), nameof(ScreenShown)));
            count++;
        }

        var setter = AccessTools.PropertySetter(typeof(MatchmakerPlayersController), "CurrentMatchingStatus");
        if (setter != null)
        {
            harmony.Patch(setter, postfix: new HarmonyMethod(typeof(Briefing), nameof(StatusChanged)));
        }

        Plugin.Log("Briefing: the raid start screen is followed (patched " + count + " method(s)), the loading status " + (setter != null ? "too" : "NOT found") + ".");
    }

    private static CanvasGroup _gameScreen;
    private static bool _replaced;

    /// <summary>The briefing replaces the game's loading screen (author 2026-12-05): while it is up that screen draws nothing; without it the screen is as before.</summary>
    internal static void ReplaceLoadingScreen()
    {
        if (_gameScreen == null)
        {
            return;
        }

        var replace = TransitNotice.Active;
        if (replace == _replaced)
        {
            return;
        }

        _replaced = replace;
        _gameScreen.alpha = replace ? 0f : 1f;
        _gameScreen.blocksRaycasts = !replace;
        if (replace)
        {
            Plugin.Log("TEST briefing: the game's loading screen is taken out, ours stands in its place - ok.");
        }
    }

    private static void ScreenShown(MatchmakerTimeHasCome __instance, object[] __args)
    {
        try
        {
            _gameScreen = __instance.GetComponent<CanvasGroup>();
            if (_gameScreen == null)
            {
                _gameScreen = __instance.gameObject.AddComponent<CanvasGroup>();
            }

            _replaced = false;
            _gameScreen.alpha = 1f;
            _gameScreen.blocksRaycasts = true;

            foreach (var arg in __args ?? new object[0])
            {
                var settings = arg?.GetType().GetField("RaidSettings", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(arg)
                               ?? arg?.GetType().GetProperty("RaidSettings", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(arg);
                var location = settings?.GetType().GetProperty("SelectedLocation", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(settings)
                               ?? settings?.GetType().GetField("SelectedLocation", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(settings);
                var id = location?.GetType().GetField("Id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(location) as string
                         ?? location?.GetType().GetProperty("Id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(location) as string;
                if (!string.IsNullOrEmpty(id))
                {
                    TransitNotice.StartRaid(FastTravel.Key(id));
                    return;
                }
            }

            Plugin.Log("Briefing: the screen of the raid start was shown, but its map could not be read.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Briefing (raid start): " + e.Message);
        }
    }
}