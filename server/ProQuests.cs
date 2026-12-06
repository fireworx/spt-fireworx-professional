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
}

public sealed class QuestOverviewResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<QuestOverviewItem> Quests { get; set; } = [];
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

        return string.IsNullOrEmpty(quest.QuestName) ? (quest.Name ?? id) : quest.QuestName;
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
    public static QuestOverviewResponse Overview(MongoId sessionId, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Helpers.Profile.ProfileHelper profiles)
    {
        var response = new QuestOverviewResponse();
        try
        {
            foreach (var (quest, state, suffix) in AllQuests(sessionId, profiles.GetPmcProfile(sessionId), quests))
            {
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
                    Name = NameOf(quests, quest) + suffix,
                    TraderId = quest.TraderId.ToString(),
                    Status = status,
                    Ready = state == "AvailableForFinish",
                    Tracked = ProQuestTrack.Tracked(sessionId, quest.Id.ToString()),
                    MinLevel = (int)(level ?? 0),
                    Maps = maps.Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList(),
                });
            }

            response.Ok = true;
            ProLog.Info("TEST quests overview: " + response.Quests.Count + " quest(s), " + response.Quests.Count(q => q.Name.EndsWith(")")) + " of them with a suffix (repeatable).");
        }
        catch (Exception e)
        {
            ProLog.Error("quests", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
