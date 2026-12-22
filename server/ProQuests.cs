using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

/// <summary>One quest of the overview: what it is called, who gives it and on which maps it is played.</summary>
public sealed class QuestOverviewItem
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TraderId { get; set; } = "";
    /// <summary>"Available" (can be accepted now) or "Active" (accepted, not handed in yet).</summary>
    public string Status { get; set; } = "";
    public int MinLevel { get; set; }
    /// <summary>Everything is done: it can be handed in.</summary>
    public bool Ready { get; set; }
    public bool Tracked { get; set; } = true;
    /// <summary>The location ids the quest asks for; empty when it is not tied to a map.</summary>
    public List<string> Maps { get; set; } = [];
    /// <summary>A chapter of the main story (the game's own story quests), not a side quest of a trader (author 2026-12-12).</summary>
    public bool Story { get; set; }
    /// <summary>Offered, but its start conditions are not met yet: what it still needs ("3 quests of Peacekeeper done (you 0)"), empty when it can be accepted (author 2026-12-12).</summary>
    public string Waits { get; set; } = "";
    /// <summary>What it does to other quests (author 2026-12-12, e.g. Chemical - Part 4 against Big Customer and Out of Curiosity): "Handing it in fails ..." (accepting is always possible, author 2026-12-12) or, rare, "Accepting it fails ...".</summary>
    public List<string> Consequences { get; set; } = [];
}

public sealed class QuestOverviewResponse : ProResponse
{
    public List<QuestOverviewItem> Quests { get; set; } = [];
    /// <summary>Traders whose talk has something for a quest of the player right now (to take, to go on or to hand in) - the QUESTS page hints at TALK only for them.</summary>
    public List<string> TalkTraders { get; set; } = [];
    /// <summary>Per trader what his next quests still wait for (loyalty level with standing and sales, player level, standing), author 2026-12-12.</summary>
    public List<TraderNextEntry> Next { get; set; } = [];
    /// <summary>
    /// The objectives of the story chapters that are "finish step X" (they have no text in the game, the quest window showed their ids, author 2026-12-12): condition id -> what that step asks.
    /// </summary>
    public Dictionary<string, string> StoryObjectives { get; set; } = [];
    /// <summary>The maps of those steps (location ids): the client names only the ones the player knows (author 2026-12-12).</summary>
    public Dictionary<string, List<string>> StoryObjectiveMaps { get; set; } = [];
}

public sealed class TraderNextEntry
{
    public string TraderId { get; set; } = "";
    /// <summary>"loyalty level 2: standing 0.20 (you 0.12), sales 1,000,000 RUB (you 420,000) - player level 15 (you 12)".</summary>
    public string Text { get; set; } = "";
    /// <summary>How many quests wait for exactly that.</summary>
    public int Count { get; set; }
}

/// <summary>
/// Which quests each trader's talk deals with (author 2026-12-11: the hint to talk to a trader shall only stand when the talk really has something): read once from the game's talk data
/// (dialogue.json) - the quests named by an action (accept, hand in, finish) or by a condition of a line, for the trader of the talk and its sub traders.
/// </summary>
internal static class ProTalkQuests
{
    private static Dictionary<string, HashSet<string>>? _byTrader;
    private static Dictionary<string, HashSet<string>>? _accepted;
    private static Dictionary<string, HashSet<string>>? _variables;

    /// <summary>Per variable the talk sets: the traders whose talk sets it.</summary>
    internal static Dictionary<string, HashSet<string>> TradersSetting()
    {
        ByTrader();
        return _variables ?? new Dictionary<string, HashSet<string>>();
    }

    /// <summary>Per trader: the quests his talk hands out (an AcceptQuest action).</summary>
    internal static Dictionary<string, HashSet<string>> AcceptedByTrader()
    {
        ByTrader();
        return _accepted ?? new Dictionary<string, HashSet<string>>();
    }

    internal static Dictionary<string, HashSet<string>> ByTrader()
    {
        if (_byTrader != null)
        {
            return _byTrader;
        }

        var map = new Dictionary<string, HashSet<string>>();
        var accepted = new Dictionary<string, HashSet<string>>();
        var variables = new Dictionary<string, HashSet<string>>();
        try
        {
            var file = System.IO.Path.Combine(AppContext.BaseDirectory, "SPT_Data", "database", "templates", "dialogue.json");
            using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllBytes(file));
            foreach (var dialog in doc.RootElement.GetProperty("elements").EnumerateArray())
            {
                var traders = new List<string>();
                if (dialog.TryGetProperty("Trader", out var trader) && trader.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    traders.Add(trader.GetString()!);
                }

                if (dialog.TryGetProperty("SubTraders", out var subs) && subs.ValueKind == System.Text.Json.JsonValueKind.Array)
                {
                    traders.AddRange(subs.EnumerateArray().Where(s => s.ValueKind == System.Text.Json.JsonValueKind.String).Select(s => s.GetString()!));
                }

                var questIds = new HashSet<string>();
                var handed = new HashSet<string>();
                if (dialog.TryGetProperty("Lines", out var lines))
                {
                    foreach (var line in lines.EnumerateArray())
                    {
                        Collect(line, questIds);
                        if (line.TryGetProperty("Actions", out var actions) && actions.ValueKind == System.Text.Json.JsonValueKind.Array)
                        {
                            foreach (var action in actions.EnumerateArray())
                            {
                                if (action.TryGetProperty("type", out var type) && type.GetString() == "AcceptQuest" && action.TryGetProperty("questId", out var q) && q.ValueKind == System.Text.Json.JsonValueKind.String)
                                {
                                    handed.Add(q.GetString()!);
                                }

                                if (action.TryGetProperty("type", out var setType) && setType.GetString() == "SetVariable" && action.TryGetProperty("variableId", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
                                {
                                    foreach (var t in traders.Where(t => !string.IsNullOrEmpty(t)))
                                    {
                                        if (!variables.TryGetValue(v.GetString()!, out var who))
                                        {
                                            variables[v.GetString()!] = who = new HashSet<string>();
                                        }

                                        who.Add(t);
                                    }
                                }
                            }
                        }
                    }
                }

                foreach (var t in traders.Where(t => !string.IsNullOrEmpty(t)))
                {
                    if (!map.TryGetValue(t, out var set))
                    {
                        map[t] = set = new HashSet<string>();
                    }

                    set.UnionWith(questIds);
                    if (!accepted.TryGetValue(t, out var given))
                    {
                        accepted[t] = given = new HashSet<string>();
                    }

                    given.UnionWith(handed);
                }
            }

            ProLog.Info("TEST talk quests: the talks of " + map.Count + " trader(s) deal with " + map.Values.SelectMany(s => s).Distinct().Count() + " quest(s).");
        }
        catch (Exception e)
        {
            ProLog.Info("Talk quests: the talk data could not be read: " + e.Message);
        }

        _accepted = accepted;
        _variables = variables;
        return _byTrader = map;
    }

    private static void Collect(System.Text.Json.JsonElement node, HashSet<string> found)
    {
        if (node.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            foreach (var property in node.EnumerateObject())
            {
                if ((property.Name == "questId" || property.Name == "QuestId") && property.Value.ValueKind == System.Text.Json.JsonValueKind.String)
                {
                    found.Add(property.Value.GetString()!);
                }
                else if (property.Name != "AnimationData")
                {
                    Collect(property.Value, found);
                }
            }
        }
        else if (node.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var child in node.EnumerateArray())
            {
                Collect(child, found);
            }
        }
    }
}

public static class ProQuests
{
    /// <summary>
    /// The quests the player can accept now and the ones in progress, with the maps they are played on. The list is the one the
    /// game's own quest list is made from (level, trader level and earlier quests are already checked).
    /// </summary>
    /// <summary>
    /// All quests the player sees: the quests of the database (`GetClientQuests`) and the repeatable ones (daily, weekly, scav; the ones the mod
    /// repeatablequestconfig makes too), which the profile keeps in <c>RepeatableQuests</c>. The state is the one of `SptStatus` ("AvailableForStart", "Started", ...);
    /// a repeatable quest that is not in the quest progress of the profile yet is available. The suffix names the kind of a repeatable quest.
    /// </summary>
    public static IEnumerable<(SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest Quest, string State, string Suffix)> AllQuests(
        MongoId sessionId, SPTarkov.Server.Core.Models.Eft.Common.PmcData? pmc, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests)
    {
        foreach (var quest in quests.GetClientQuests(sessionId))
        {
            yield return (quest, quest.SptStatus?.ToString() ?? "", "");
        }

        if (pmc == null)
        {
            yield break;
        }

        var progress = (ProHideout.Prop(pmc, "Quests") as System.Collections.IEnumerable)?.Cast<object>().ToList() ?? [];
        var kinds = ProHideout.Prop(pmc, "RepeatableQuests") as System.Collections.IEnumerable;
        foreach (var kind in kinds?.Cast<object>() ?? [])
        {
            var kindName = ProHideout.Prop(kind, "Name")?.ToString() ?? "";
            var active = (ProHideout.Prop(kind, "ActiveQuests") as System.Collections.IEnumerable)?.Cast<SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest>() ?? [];
            foreach (var quest in active)
            {
                var mine = progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == quest.Id.ToString());
                var state = mine == null ? "AvailableForStart" : ProHideout.Prop(mine, "Status")?.ToString() ?? "";
                yield return (quest, state, kindName.Length > 0 ? " (" + kindName.ToLowerInvariant() + ")" : " (repeatable)");
            }
        }
    }

    private static IDictionary<string, string>? LocaleDb(SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests)
    {
        try
        {
            // SPT 5.0: GetLocaleDb has an optional language now (no method without parameters for reflection); the registered service is asked directly
            var registered = Professional.Server.Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Services.Locales.LocaleService>();
            if (registered != null)
            {
                return registered.GetLocaleDb(ProLanguage.Game); // the game's language, not the server's (author 2026-12-12)
            }

            var field = quests.GetType().GetField("<localeService>P", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var service = field?.GetValue(quests);
            return service?.GetType().GetMethod("GetLocaleDb", Type.EmptyTypes)?.Invoke(service, null) as IDictionary<string, string>;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The name of a quest: the locale text of "&lt;id&gt; name". A repeatable quest has a key in <c>Name</c> ("&lt;template&gt; name &lt;trader&gt;") that no locale has a text for
    /// (the game shows its description, not a title), so a title is made from what the quest asks: "Eliminate 5 Scavs", "Hand in 3 x Salewa", "Exploration".
    /// </summary>
    /// <summary>A quest the game keeps hidden: not repeatable and no name in the language file.</summary>
    internal static bool Hidden(SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest quest)
    {
        if (quest is SPTarkov.Server.Core.Models.Eft.Common.Tables.RepeatableQuest)
        {
            return false;
        }

        var db = LocaleDb(quests);
        return db != null && (!db.TryGetValue(quest.Id + " name", out var text) || string.IsNullOrWhiteSpace(text));
    }

    /// <summary>A trader's name in the game's language ("Therapist", not the database's "therapist"), the nickname of the database when the locale has none.</summary>
    internal static string TraderName(SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Helpers.Traders.TraderHelper? traders, string id, MongoId sessionId)
    {
        var db = LocaleDb(quests);
        if (db != null && db.TryGetValue(id + " Nickname", out var text) && !string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        try
        {
            return traders?.GetTrader(new MongoId(id), sessionId)?.Nickname ?? id;
        }
        catch (Exception)
        {
            return id;
        }
    }

    internal static string NameOf(SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest quest)
    {
        var id = quest.Id.ToString();
        var db = LocaleDb(quests);
        if (db != null)
        {
            foreach (var key in new[] { id + " name", quest.Name })
            {
                if (!string.IsNullOrEmpty(key) && db.TryGetValue(key, out var text) && !string.IsNullOrEmpty(text))
                {
                    return text;
                }
            }
        }

        if (quest is SPTarkov.Server.Core.Models.Eft.Common.Tables.RepeatableQuest)
        {
            return RepeatableTitle(db, quest);
        }

        // a step of the main story has no name in the language files (the BTR driver's ammunition, author 2026-12-12: the hover said "Quest 69b3... name"): its chapter and what it asks
        if (quest.IsStoryQuest == true && StoryStep(quests, quest, []) is { } step)
        {
            return step;
        }

        return string.IsNullOrEmpty(quest.Name) ? (quest.Name ?? id) : quest.Name;
    }

    private static string Item(IDictionary<string, string>? db, string? tpl)
    {
        return tpl != null && db != null && db.TryGetValue(tpl + " ShortName", out var name) && !string.IsNullOrEmpty(name) ? name : "items";
    }

    private static string RepeatableTitle(IDictionary<string, string>? db, SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest quest)
    {
        try
        {
            foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
            {
                if (condition.ConditionType == "HandoverItem" && condition.Target != null)
                {
                    var tpl = condition.Target.IsList ? condition.Target.List?.FirstOrDefault() : condition.Target.Item;
                    return "Hand in " + Math.Max(1, (int)(condition.Value ?? 1)) + " x " + Item(db, tpl);
                }

                foreach (var part in condition.Counter?.Conditions ?? [])
                {
                    if (part.ConditionType == "Kills" && part.Target != null)
                    {
                        var target = part.Target.IsList ? part.Target.List?.FirstOrDefault() : part.Target.Item;
                        var who = target switch { "Savage" => "Scavs", "AnyPmc" => "PMCs", "Usec" => "USEC", "Bear" => "BEAR", null => "targets", _ => target };
                        return "Eliminate " + Math.Max(1, (int)(condition.Value ?? 1)) + " " + who;
                    }
                }
            }
        }
        catch (Exception)
        {
            // falls through to the type
        }

        return quest.Type.ToString();
    }
    /// <summary>
    /// Per quest what it does to others (author 2026-12-12): a quest fails when another one is accepted or finished (its fail conditions of the kind Quest). Only named quests that are not
    /// finished or failed yet are told.
    /// </summary>
    private static Dictionary<string, List<string>> FailIndex(MongoId sessionId, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, List<object> progress)
    {
        var index = new Dictionary<string, List<string>>();
        try
        {
            var traders = (Traders ?? Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Helpers.Traders.TraderHelper>());
            string Status(string id) => ProHideout.Prop(progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == id), "Status")?.ToString() ?? "";
            foreach (var victim in quests.GetQuestsFromDb())
            {
                if (Hidden(quests, victim) || Status(victim.Id.ToString()) is "Success" or "Fail" or "FailRestartable" or "MarkedAsFailed" or "Expired")
                {
                    continue;
                }

                var trader = "";
                try
                {
                    trader = TraderName(quests, traders, victim.TraderId.ToString(), sessionId);
                }
                catch (Exception)
                {
                }

                var name = NameOf(quests, victim) + (trader.Length > 0 ? " (" + trader + ")" : "");
                foreach (var condition in victim.Conditions?.Fail ?? [])
                {
                    if (condition.ConditionType != "Quest")
                    {
                        continue;
                    }

                    var target = condition.Target?.IsList == true ? condition.Target.List?.FirstOrDefault() : condition.Target?.Item;
                    var states = condition.Status?.Select(s => s.ToString()).ToList() ?? [];
                    if (string.IsNullOrEmpty(target) || target == victim.Id.ToString())
                    {
                        continue;
                    }

                    string? text = states.Contains("Success") ? "Handing it in fails " + name : states.Contains("Started") ? "Accepting it fails " + name : null;
                    if (text == null)
                    {
                        continue;
                    }

                    if (!index.TryGetValue(target, out var list))
                    {
                        index[target] = list = [];
                    }

                    if (!list.Contains(text))
                    {
                        list.Add(text);
                    }
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Info("Quests overview: the consequences were not read (" + e.Message + ").");
        }

        return index;
    }

    private static bool Compare(double have, string? method, double want) => method switch
    {
        "<=" => have <= want,
        "<" => have < want,
        ">" => have > want,
        "==" => Math.Abs(have - want) < 0.0001,
        "!=" => Math.Abs(have - want) >= 0.0001,
        _ => have >= want,
    };

    /// <summary>
    /// What the next quests of each trader wait for (author 2026-12-12: some traders give quests again only with more standing or money moved): the locked quests whose quests before are done and
    /// whose talk variables are set, but that still need a loyalty level, a player level or standing. The nearest one per trader is told (the fewest steps missing), with how many wait for the same.
    /// </summary>
    private static Dictionary<string, List<string>>? _groups;

    /// <summary>
    /// The quest groups of 1.3.5 (questVariables.json, author 2026-12-12): a start condition "variable X >= 3" where X is a group means "3 quests of this group done" (Peacekeeper's Master Key
    /// waits for 3 of his earlier quests). The server does not check it and offered the quest; the value is the number of members handed in.
    /// </summary>
    private static Dictionary<string, List<string>> Groups()
    {
        if (_groups != null)
        {
            return _groups;
        }

        _groups = new Dictionary<string, List<string>>();
        try
        {
            var file = System.IO.Path.Combine(AppContext.BaseDirectory, "SPT_Data", "database", "templates", "questVariables.json");
            using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
            foreach (var group in doc.RootElement.EnumerateObject())
            {
                if (group.Value.TryGetProperty("quests", out var members) && members.ValueKind == System.Text.Json.JsonValueKind.Object)
                {
                    _groups[group.Name] = members.EnumerateObject().Select(m => m.Name).ToList();
                }
            }

            ProLog.Info("Quests: " + _groups.Count + " quest group(s) read (a start condition on a group counts its quests handed in).");
        }
        catch (Exception e)
        {
            ProLog.Info("Quests: the quest groups were not read (" + e.Message + ").");
        }

        return _groups;
    }

    /// <summary>Per quest that the server offers but whose start conditions are not met yet: what it still needs (filled by <see cref="NextQuests"/>).</summary>
    private static Dictionary<string, string> _waits = new();

    private static List<TraderNextEntry> NextQuests(MongoId sessionId, SPTarkov.Server.Core.Models.Eft.Common.PmcData? pmc, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, List<object> progress)
    {
        var result = new List<TraderNextEntry>();
        var waits = new Dictionary<string, string>();
        _waits = waits;
        if (pmc == null)
        {
            return result;
        }

        try
        {
            var traders = (Traders ?? Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Helpers.Traders.TraderHelper>());
            var statuses = new Dictionary<string, string>();
            foreach (var q in progress)
            {
                var id = (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString();
                if (!string.IsNullOrEmpty(id))
                {
                    statuses[id] = ProHideout.Prop(q, "Status")?.ToString() ?? "";
                }
            }

            var variables = new Dictionary<string, double>();
            if (ProHideout.Prop(pmc, "Variables") is System.Collections.IDictionary vars)
            {
                foreach (System.Collections.DictionaryEntry v in vars)
                {
                    try
                    {
                        variables[v.Key.ToString()!] = Convert.ToDouble(v.Value);
                    }
                    catch (Exception)
                    {
                    }
                }
            }

            var level = ProHideout.AsInt(ProHideout.Prop(ProHideout.Prop(pmc, "Info"), "Level"));
            (int Level, double Standing, double Sales) Info(string trader)
            {
                if (pmc.TradersInfo != null && pmc.TradersInfo.TryGetValue(new MongoId(trader), out var info) && info != null)
                {
                    return (info.LoyaltyLevel ?? 1, info.Standing ?? 0, info.SalesSum ?? 0);
                }

                return (1, 0, 0);
            }

            var best = new Dictionary<string, (int Missing, string Text, int Count)>();
            foreach (var quest in quests.GetQuestsFromDb())
            {
                var id = quest.Id.ToString();
                var traderId = quest.TraderId.ToString();
                statuses.TryGetValue(id, out var status);
                if (!string.IsNullOrEmpty(status) && status != "Locked" && status != "AvailableForStart" || Hidden(quests, quest))
                {
                    continue; // only quests not open yet (or offered by the server without their conditions met), and only ones the player sees
                }

                var parts = new List<string>();
                var missing = 0;
                var blocked = false;
                foreach (var condition in quest.Conditions?.AvailableForStart ?? [])
                {
                    var target = condition.Target?.IsList == true ? condition.Target.List?.FirstOrDefault() : condition.Target?.Item;
                    var want = condition.Value ?? 0;
                    switch (condition.ConditionType)
                    {
                        case "Quest":
                            var need = condition.Status?.Select(s => s.ToString()).ToList() ?? [];
                            statuses.TryGetValue(target ?? "", out var before);
                            blocked |= need.Count > 0 && !need.Contains(string.IsNullOrEmpty(before) ? "Locked" : before);
                            break;
                        case "GlobalVariableValue":
                            if (Groups().TryGetValue(target ?? "", out var members))
                            {
                                // a group of quests: that many of them handed in
                                var handed = members.Count(m => statuses.TryGetValue(m, out var ms) && ms == "Success");
                                if (!Compare(handed, condition.CompareMethod, want))
                                {
                                    var owner = members.Select(m => quests.GetQuestFromDb(new MongoId(m), pmc)?.TraderId.ToString()).Where(t => t != null).GroupBy(t => t).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
                                    var ownerName = owner == null ? "" : TraderName(quests, traders, owner, sessionId);
                                    parts.Add((int)want + " quests" + (ownerName.Length > 0 ? " of " + ownerName : "") + " done (you " + handed + ")");
                                    missing += 3 * Math.Max(1, (int)want - handed);
                                }

                                break;
                            }

                            variables.TryGetValue(target ?? "", out var have);
                            blocked |= !Compare(have, condition.CompareMethod, want); // the talk sets it: the TALK hint is for that
                            break;
                        case "Level":
                            if (!Compare(level, condition.CompareMethod, want))
                            {
                                parts.Add("player level " + (int)want + " (you " + level + ")");
                                missing += (int)want - level;
                            }

                            break;
                        case "TraderLoyalty":
                            var (ll, standing, sales) = Info(target ?? traderId);
                            if (!Compare(ll, condition.CompareMethod, want))
                            {
                                var name = target != null && target != traderId ? TraderName(quests, traders, target, sessionId) + " " : "";
                                var text = name + "loyalty level " + (int)want;
                                var levels = traders?.GetTrader(new MongoId(target ?? traderId), sessionId)?.LoyaltyLevels;
                                var step = levels != null && (int)want - 1 < levels.Count && (int)want >= 1 ? levels[(int)want - 1] : null;
                                if (step != null)
                                {
                                    var needs = new List<string>();
                                    if (step.MinStanding > standing + 0.0001)
                                    {
                                        needs.Add("standing " + step.MinStanding.ToString("0.00") + " (you " + standing.ToString("0.00") + ")");
                                    }

                                    if (step.MinSalesSum > sales)
                                    {
                                        needs.Add("money moved " + step.MinSalesSum.ToString("N0") + " (you " + sales.ToString("N0") + ")");
                                    }

                                    if (step.MinLevel > level)
                                    {
                                        needs.Add("player level " + step.MinLevel + " (you " + level + ")");
                                    }

                                    text += needs.Count > 0 ? ": " + string.Join(", ", needs) : "";
                                }

                                parts.Add(text);
                                missing += 10 * ((int)want - ll);
                            }

                            break;
                        case "TraderStanding":
                            var (_, has, _) = Info(target ?? traderId);
                            if (!Compare(has, condition.CompareMethod, want))
                            {
                                parts.Add("standing " + want.ToString("0.00") + " (you " + has.ToString("0.00") + ")");
                                missing += 5;
                            }

                            break;
                        default:
                            break;
                    }
                }

                if (blocked || parts.Count == 0)
                {
                    continue;
                }

                var line = string.Join(" - ", parts.Distinct());
                if (status == "AvailableForStart")
                {
                    waits[id] = line; // offered, but not yet to be accepted (it counts for the next quests of the trader too)
                }

                if (!best.TryGetValue(traderId, out var known) || missing < known.Missing)
                {
                    best[traderId] = (missing, line, 1);
                }
                else if (known.Text == line)
                {
                    best[traderId] = (known.Missing, known.Text, known.Count + 1);
                }
            }

            foreach (var (trader, entry) in best)
            {
                result.Add(new TraderNextEntry { TraderId = trader, Text = entry.Text, Count = entry.Count });
            }

            ProLog.Info("TEST quests next: " + result.Count + " trader(s) with quests that wait for level or standing (" + string.Join("; ", result.Select(r => r.TraderId + ": " + r.Text + " x" + r.Count)) + ").");
        }
        catch (Exception e)
        {
            ProLog.Info("Quests overview: what the next quests wait for was not read (" + e.Message + ").");
        }

        return result;
    }

    /// <summary>
    /// The location id of a map: the objectives name the map by its name ("bigmap", "Woods", "Sandbox_high"), the quest by its id; both are sent as the id (author 2026-12-12: the trader tab
    /// showed "Map bigmap, Customs" and "Woods, Woods"). A name that is not known stays as it is.
    /// </summary>
    private static readonly Dictionary<string, string> LocationIds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["bigmap"] = "56f40101d2720b2a4d8b45d6", ["factory4_day"] = "55f2d3fd4bdc2d5f408b4567", ["factory4_night"] = "59fc81d786f774390775787e", ["icebreaker"] = "69af492a4819ea4ba10a69c5",
        ["interchange"] = "5714dbc024597771384a510d", ["laboratory"] = "5b0fc42d86f7744a585f9105", ["labyrinth"] = "6733700029c367a3d40b02af", ["lighthouse"] = "5704e4dad2720bb55b8b4567",
        ["rezervbase"] = "5704e5fad2720bc05b8b4567", ["sandbox"] = "653e6760052c01c1c805532f", ["sandbox_high"] = "65b8d6f5cdde2479cb2a3125", ["sandbox_start"] = "653e6760052c01c1c805532f",
        ["shoreline"] = "5704e554d2720bac5b8b456e", ["suburbs"] = "5714dc342459777137212e0b", ["tarkovstreets"] = "5714dc692459777137212e12", ["terminal"] = "65cc8f81a9aac3e77d0cfd3e",
        ["town"] = "5704e47ed2720bb35b8b4568", ["woods"] = "5704e3c2d2720bac5b8b4567",
    };

    private static string LocationId(string map) => LocationIds.TryGetValue(map, out var id) ? id : map;

    private static Dictionary<string, string>? _chapterOf;

    /// <summary>The chapter of the main story a quest belongs to (read once from the game's notes of the story, mainQuestNotes.json); null when none.</summary>
    private static string? ChapterOf(string questId)
    {
        if (_chapterOf == null)
        {
            _chapterOf = new Dictionary<string, string>();
            try
            {
                var file = System.IO.Path.Combine(AppContext.BaseDirectory, "SPT_Data", "database", "templates", "mainQuestNotes.json");
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(file));
                foreach (var note in doc.RootElement.EnumerateArray())
                {
                    var chapter = note.TryGetProperty("chapterId", out var c) ? c.GetString() : null;
                    if (string.IsNullOrEmpty(chapter) || !note.TryGetProperty("links", out var links) || !links.TryGetProperty("items", out var items))
                    {
                        continue;
                    }

                    foreach (var item in items.EnumerateArray())
                    {
                        foreach (var quest in item.TryGetProperty("quests", out var qs) ? qs.EnumerateArray() : default)
                        {
                            var id = quest.GetString();
                            if (!string.IsNullOrEmpty(id))
                            {
                                _chapterOf.TryAdd(id, chapter);
                            }
                        }
                    }
                }

                ProLog.Info("Story: " + _chapterOf.Count + " quest step(s) with their chapter read from the notes of the story.");
            }
            catch (Exception e)
            {
                ProLog.Info("Story: the chapters were not read (" + e.Message + ").");
            }
        }

        return _chapterOf.TryGetValue(questId, out var found) ? found : null;
    }

    /// <summary>
    /// A running step of the main story as one line (author 2026-12-12): the chapter and what is still open, e.g. "The Unheard - find: Cargo transport fax, Document on changes ...". The steps have
    /// no name of their own; the game shows them in its story window only.
    /// </summary>
    private static string? StoryStep(SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest quest, List<object> progress)
    {
        try
        {
            var db = LocaleDb(quests);
            string Text(string key) => db != null && db.TryGetValue(key, out var t) && !string.IsNullOrWhiteSpace(t) ? t : "";
            var chapterId = ChapterOf(quest.Id.ToString());
            var chapter = chapterId == null ? "" : Text(chapterId + " name");
            var mine = progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == quest.Id.ToString());
            var done = (ProHideout.Prop(mine, "CompletedConditions") as System.Collections.IEnumerable)?.Cast<object>().Select(x => x?.ToString() ?? "").ToHashSet() ?? [];
            return (chapter.Length > 0 ? chapter : "Story") + " - " + StepWhat(db, quest, done);
        }
        catch (Exception e)
        {
            ProLog.Info("Story: the step " + quest.Id + " was not read (" + e.Message + ").");
            return null;
        }
    }

    /// <summary>What a step of the story asks, the objectives in <paramref name="done"/> left out: "find: A, B; visit a place".</summary>
    private static string StepWhat(IDictionary<string, string>? db, SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest quest, HashSet<string> done)
    {
        {
            string Text(string key) => db != null && db.TryGetValue(key, out var t) && !string.IsNullOrWhiteSpace(t) ? t : "";
            var find = new List<string>();
            var hand = new List<string>();
            var other = new List<string>();
            foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
            {
                if (done.Contains(condition.Id.ToString()))
                {
                    continue;
                }

                var tpl = condition.Target?.IsList == true ? condition.Target.List?.FirstOrDefault() : condition.Target?.Item;
                var item = tpl == null ? "" : Text(tpl + " Name");
                switch (condition.ConditionType)
                {
                    case "CompletableItem":
                    case "FindItem":
                        find.Add(item.Length > 0 ? item : "an item");
                        break;
                    case "HandoverItem":
                        hand.Add(item.Length > 0 ? item : "an item");
                        break;
                    case "LeaveItemAtLocation":
                    case "PlaceBeacon":
                        other.Add("place " + (item.Length > 0 ? item : "an item"));
                        break;
                    case "GlobalVariableValue":
                        other.Add("talk or go on in the story");
                        break;
                    case "CounterCreator":
                        var parts = condition.Counter?.Conditions ?? [];
                        if (parts.Any(p => p.ConditionType == "Kills"))
                        {
                            other.Add("kill " + (int)(condition.Value ?? 1));
                        }
                        else if (parts.Any(p => p.ConditionType == "VisitPlace"))
                        {
                            other.Add("visit a place");
                        }
                        else
                        {
                            other.Add("an objective");
                        }

                        break;
                    default:
                        other.Add("an objective");
                        break;
                }
            }

            var what = new List<string>();
            if (find.Count > 0)
            {
                what.Add("find: " + string.Join(", ", find.Distinct()));
            }

            if (hand.Count > 0)
            {
                what.Add("hand over: " + string.Join(", ", hand.Distinct()));
            }

            what.AddRange(other.Distinct());
            return what.Count > 0 ? string.Join("; ", what) : "next step";
        }
    }

    /// <summary>The maps a step of the story is played on, in the game's language (author 2026-12-12): its own map and the maps its objectives name; empty for "any map".</summary>
    private static List<string> StepMaps(SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest quest)
    {
        var ids = new List<string>();
        if (!string.IsNullOrEmpty(quest.Location) && quest.Location != "any")
        {
            ids.Add(quest.Location);
        }

        foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
        {
            foreach (var part in condition.Counter?.Conditions ?? [])
            {
                if (part.ConditionType == "Location" && part.Target != null)
                {
                    ids.AddRange(part.Target.IsList ? part.Target.List ?? [] : part.Target.Item != null ? [part.Target.Item] : []);
                }
            }
        }

        return ids.Where(i => !string.IsNullOrEmpty(i)).Select(LocationId).Distinct().ToList();
    }

    /// <summary>The objectives "finish step X" of the story chapters with what each step asks (see <see cref="QuestOverviewResponse.StoryObjectives"/>).</summary>
    private static Dictionary<string, string> StoryObjectives(SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, Dictionary<string, List<string>> maps)
    {
        var result = new Dictionary<string, string>();
        try
        {
            var db = LocaleDb(quests);
            var all = quests.GetQuestsFromDb().ToDictionary(q => q.Id.ToString());
            foreach (var chapter in all.Values.Where(q => q.IsStoryQuest == true && !Hidden(quests, q)))
            {
                var step = 0;
                foreach (var condition in chapter.Conditions?.AvailableForFinish ?? [])
                {
                    if (condition.ConditionType != "Quest")
                    {
                        continue;
                    }

                    step++;
                    var target = condition.Target?.IsList == true ? condition.Target.List?.FirstOrDefault() : condition.Target?.Item;
                    if (db != null && db.TryGetValue(condition.Id.ToString(), out var own) && !string.IsNullOrWhiteSpace(own))
                    {
                        continue; // the game has a text of its own
                    }

                    // a step that is not in the quest data, or that asks nothing of its own (it only waits for the story), is named by its number alone
                    SPTarkov.Server.Core.Models.Eft.Common.Tables.Quest? inner = null;
                    if (target != null)
                    {
                        all.TryGetValue(target, out inner);
                    }

                    var what = inner != null ? StepWhat(db, inner, []) : "next step";
                    result[condition.Id.ToString()] = "Step " + step + (what == "next step" ? "" : ": " + what);
                    if (inner != null && StepMaps(inner) is { Count: > 0 } where)
                    {
                        maps[condition.Id.ToString()] = where;
                    }
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Info("Story: the objectives of the chapters were not read (" + e.Message + ").");
        }

        return result;
    }

    /// <summary>The trader helper of the router (author 2026-12-12: asked by reflection it was not found, the names and the loyalty levels of the traders were missing).</summary>
    internal static SPTarkov.Server.Core.Helpers.Traders.TraderHelper? Traders;

    public static QuestOverviewResponse Overview(MongoId sessionId, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Helpers.Profile.ProfileHelper profiles,
        SPTarkov.Server.Core.Helpers.Traders.TraderHelper? traderHelper = null)
    {
        Traders = traderHelper ?? Traders;
        var response = new QuestOverviewResponse();
        var hidden = 0;
        try
        {
            var setters = ProTalkQuests.TradersSetting();
            var accepts = ProTalkQuests.AcceptedByTrader();
            var talkTraders = new HashSet<string>();
            var talkWhy = new List<string>();
            var pmc = profiles.GetPmcProfile(sessionId);
            var progress = (ProHideout.Prop(pmc!, "Quests") as System.Collections.IEnumerable)?.Cast<object>().ToList() ?? [];
            var failIndex = FailIndex(sessionId, quests, progress);
            foreach (var (quest, state, suffix) in AllQuests(sessionId, pmc, quests))
            {
                // the talk of a trader has something only when it hands out a quest that can be taken now, or when a running quest still waits for a talk (an objective of a variable the talk
                // sets, "Talk to Therapist"); a line that only mentions a running quest is no reason (author 2026-12-11: the hint stood at 9 traders and no talk opened a quest)
                var questId = quest.Id.ToString();
                if (state == "AvailableForStart")
                {
                    foreach (var (traderId, ids) in accepts)
                    {
                        if (ids.Contains(questId) && talkTraders.Add(traderId))
                        {
                            talkWhy.Add(traderId + " hands out " + questId);
                        }
                    }
                }
                else if (state is "Started" or "AvailableForFinish")
                {
                    // only a quest the player sees (the hidden story quests move on by many talks and conditions the game alone knows), and only a variable that the talk of one
                    // trader sets (a variable many traders set says nothing about whom to talk to)
                    var talkConditions = Hidden(quests, quest) ? [] : (quest.Conditions?.AvailableForFinish ?? []).Where(c => c.ConditionType == "GlobalVariableValue").ToList();
                    var mine = talkConditions.Count == 0 ? null : progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == questId);
                    var done = (ProHideout.Prop(mine, "CompletedConditions") as System.Collections.IEnumerable)?.Cast<object>().Select(x => x?.ToString() ?? "").ToHashSet() ?? [];
                    foreach (var condition in talkConditions.Where(c => !done.Contains(c.Id.ToString())))
                    {
                        var variable = condition.Target?.IsList == true ? condition.Target.List?.FirstOrDefault() : condition.Target?.Item;
                        if (variable != null && setters.TryGetValue(variable, out var who) && who.Count == 1 && talkTraders.Add(who.First()))
                        {
                            talkWhy.Add(who.First() + " waits for a talk about " + questId);
                        }
                    }
                }

                string status;
                if (state == "AvailableForStart")
                {
                    status = "Available";
                }
                else if (state == "Started" || state == "AvailableForFinish")
                {
                    status = "Active";
                }
                else
                {
                    continue;
                }

                // hidden quests of the game (no name in the language files, e.g. the instant ones at Therapist) are not listed - the game does not show them either (author 2026-12-11);
                // a running step of the main story is, under its chapter and with what it asks (author 2026-12-12: "I started a quest line and see nothing")
                string? storyStep = null;
                if (Hidden(quests, quest))
                {
                    storyStep = state is "Started" or "AvailableForFinish" && quest.IsStoryQuest == true ? StoryStep(quests, quest, progress) : null;
                    if (storyStep == null)
                    {
                        hidden++;
                        continue;
                    }
                }

                var maps = new List<string>();
                foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
                {
                    foreach (var part in condition.Counter?.Conditions ?? [])
                    {
                        if (part.ConditionType != "Location" || part.Target == null)
                        {
                            continue;
                        }

                        if (part.Target.IsList)
                        {
                            maps.AddRange(part.Target.List ?? []);
                        }
                        else if (part.Target.Item != null)
                        {
                            maps.Add(part.Target.Item);
                        }
                    }
                }

                if (!string.IsNullOrEmpty(quest.Location) && quest.Location != "any")
                {
                    maps.Add(quest.Location);
                }

                var level = quest.Conditions?.AvailableForStart?.FirstOrDefault(c => c.ConditionType == "Level")?.Value;
                response.Quests.Add(new QuestOverviewItem
                {
                    Id = quest.Id.ToString(),
                    Name = storyStep ?? NameOf(quests, quest) + suffix,
                    TraderId = quest.TraderId.ToString(),
                    Status = status,
                    Ready = state == "AvailableForFinish",
                    Tracked = ProQuestTrack.Tracked(sessionId, quest.Id.ToString()),
                    MinLevel = (int)(level ?? 0),
                    Maps = maps.Where(m => !string.IsNullOrEmpty(m)).Select(LocationId).Distinct().ToList(),
                    Story = quest.IsStoryQuest == true,
                    Consequences = failIndex.TryGetValue(quest.Id.ToString(), out var consequences) ? consequences : [],
                });
            }

            response.TalkTraders = talkTraders.ToList();
            response.Next = NextQuests(sessionId, pmc, quests, progress);
            foreach (var item in response.Quests.Where(q => q.Status == "Available"))
            {
                item.Waits = _waits.TryGetValue(item.Id, out var waits) ? waits : "";
            }
            response.StoryObjectives = StoryObjectives(quests, response.StoryObjectiveMaps);
            if (talkWhy.Count > 0)
            {
                ProLog.Info("TEST talk hint: " + string.Join("; ", talkWhy) + ".");
            }
            response.Ok = true;
            ProLog.Info("TEST quests overview: " + response.Quests.Count(q => q.Story) + " story chapter(s), " + response.Quests.Count(q => q.Consequences.Count > 0) + " with consequences for other quests ("
                        + string.Join("; ", response.Quests.Where(q => q.Consequences.Count > 0).Select(q => q.Name + ": " + string.Join(", ", q.Consequences))) + ").");
            ProLog.Info("TEST quests overview: " + response.Quests.Count + " quest(s), " + response.Quests.Count(q => q.Name.EndsWith(")")) + " of them with a suffix (repeatable), " + hidden + " hidden one(s) without a name left out, " + response.TalkTraders.Count + " trader(s) with something to talk about.");
        }
        catch (Exception e)
        {
            response.Failed("quests", e);
        }

        return response;
    }
}
