using System.Collections;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace Professional.Server;

/// <summary>One reason for needing items: a wished craft or a quest (Id = recipe id or quest id), with its own list.</summary>
public sealed class NeedSource
{
    public string Id { get; set; } = "";
    /// <summary>Crafts: the product template.</summary>
    public string Product { get; set; } = "";
    /// <summary>Quests: the name, and the maps the quest is to be done on (empty: any map).</summary>
    public string Name { get; set; } = "";
    public List<string> Maps { get; set; } = [];
    /// <summary>Quests: the trader the quest is handed in to, and where that trader can be found (maps, from Profi's trader locations).</summary>
    public string TraderId { get; set; } = "";
    public List<string> Places { get; set; } = [];
    /// <summary>Quests: the items are to be left at a place on the map (hide / plant) and not handed in to the trader.</summary>
    public bool Place { get; set; }
    /// <summary>Quests: the items are to be found on the map (a quest item); they cannot be bought or taken from the stash.</summary>
    public bool Find { get; set; }
    /// <summary>Crafts: how often it is wished.</summary>
    public int Times { get; set; }
    public List<HideoutCostEntry> Items { get; set; } = [];
    /// <summary>Crafts: tools (needed once, not used up).</summary>
    public List<HideoutCostEntry> Tools { get; set; } = [];
}

/// <summary>A zone of the map an active quest asks for (author 2026-11-28): the id of the zone in the scene, what is done there, and the quest.</summary>
public sealed class QuestZoneEntry
{
    public string Zone { get; set; } = "";
    /// <summary>"visit" (go there), "place" (place or leave an item), "kill" (kill or stay in the zone).</summary>
    public string Kind { get; set; } = "";
    public string Quest { get; set; } = "";
}

public sealed class QuestZonesResponse
{
    public bool Ok { get; set; }
    public List<QuestZoneEntry> Zones { get; set; } = [];
    public string? Error { get; set; }
}

public sealed class NeedsResponse
{
    public bool Ok { get; set; }
    /// <summary>Per station: the materials of the next level that are still missing (after what was handed in).</summary>
    public List<HideoutAreaInfo> Stations { get; set; } = [];
    /// <summary>Tools of the recipes that can be crafted now (Count = how many are needed, Stash = how many lie in the stash).</summary>
    public List<HideoutCostEntry> Tools { get; set; } = [];
    /// <summary>Stock that should always lie in the stash (a water filter and a fuel tank to refill with).</summary>
    public List<HideoutCostEntry> Reserves { get; set; } = [];
    /// <summary>Items that quests in progress still ask to hand in (Count = how many, Stash = how many lie in the stash).</summary>
    public List<HideoutCostEntry> Quests { get; set; } = [];
    /// <summary>What the crafts on the player's wished list need in total (items times the count, tools once).</summary>
    public List<HideoutCostEntry> Crafts { get; set; } = [];
    /// <summary>The parts of the WISH and QUEST weapon builds and of the weapon quests in progress (Count = needed, Stash = there on the server).</summary>
    public List<HideoutCostEntry> Builds { get; set; } = [];
    /// <summary>The weapon builds and weapon quests one by one (for the overview).</summary>
    public List<NeedSource> BuildList { get; set; } = [];
    /// <summary>The wished crafts one by one (for the overview).</summary>
    public List<NeedSource> CraftList { get; set; } = [];
    /// <summary>The quests in progress one by one, with the items they still want handed in.</summary>
    public List<NeedSource> QuestList { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>
/// What is still needed in the hideout, for the pocket menu (and the automatic wishlist): the materials of the next level of every station
/// whose own station requirements are met (a station behind an unbuilt station is left out), the tools of every recipe that can be crafted,
/// and the stock of water filter and fuel that should always be in the stash.
/// </summary>
public static class ProNeeds
{
    internal const string WaterFilter = "5d1b385e86f774252167b98a";
    internal const string ExpeditionaryTank = "5d1b371186f774253763a656";
    internal const string MetalTank = "5d1b36a186f7742523398433";

    public static NeedsResponse Get(MongoId sessionId, ProfileHelper profiles, HideoutTable table, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Utils.JsonUtil json)
    {
        var response = new NeedsResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Hideout?.Areas == null)
            {
                response.Error = "No hideout in the profile";
                return response;
            }

            var stash = ProHideout.StashItems(pmc);
            var onStations = ProWishStation.On(pmc);
            foreach (var area in pmc.Hideout.Areas)
            {
                var next = ProHideout.NextStage(table, area.Type, area.Level ?? 0);
                if (next == null || !onStations.Contains((int)area.Type))
                {
                    continue; // built to the end, or the player did not put this station on the wishlist
                }

                // a station behind an unbuilt station (gym behind the wall) is not looked at yet
                if (ProHideout.Others(pmc, next.Requirements).Any(x => x.Kind == "Area" && !x.Met))
                {
                    continue;
                }

                var paid = ProHideout.AllPaid(pmc, area.Type);
                var items = (next.Requirements ?? [])
                    .Where(r => string.Equals(r.Type, "Item", StringComparison.OrdinalIgnoreCase))
                    .GroupBy(r => r.TemplateId.ToString())
                    .Select(g => new HideoutCostEntry { Tpl = g.Key, Count = Math.Max(0, g.Sum(r => r.Count ?? 0) - ProHideout.Paid(paid, g.Key)), Stash = ProHideout.InStash(stash, g.Key) })
                    .Where(x => x.Count > 0)
                    .ToList();
                if (items.Count > 0)
                {
                    response.Stations.Add(new HideoutAreaInfo { Area = (int)area.Type, Level = area.Level ?? 0, Items = items });
                }
            }

            var tools = new Dictionary<string, int>();
            foreach (var recipe in ProCraft.Recipes(table))
            {
                var id = ProHideout.Prop(recipe, "Id")?.ToString() ?? "";
                if (id == "" || !ProCraft.Unlocked(pmc, recipe, id))
                {
                    continue;
                }

                var requirements = (ProHideout.Prop(recipe, "Requirements") as IEnumerable)?.Cast<object>().ToList() ?? [];
                if (ProHideout.Others(pmc, requirements).Any(x => x.Kind == "Area" && !x.Met))
                {
                    continue;
                }

                foreach (var need in requirements)
                {
                    if (!(ProHideout.Prop(need, "Type")?.ToString() ?? "").Equals("Tool", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var tpl = ProHideout.Prop(need, "TemplateId")?.ToString() ?? "";
                    var count = Math.Max(1, ProHideout.AsInt(ProHideout.Prop(need, "Count")));
                    tools[tpl] = Math.Max(tools.TryGetValue(tpl, out var have) ? have : 0, count);
                }
            }

            response.Tools = tools.Where(t => t.Key != "").Select(t => new HideoutCostEntry { Tpl = t.Key, Count = t.Value, Stash = ProHideout.InStash(stash, t.Key) }).ToList();
            response.Reserves =
            [
                new HideoutCostEntry { Tpl = WaterFilter, Count = 1, Stash = ProHideout.InStash(stash, WaterFilter) },
                new HideoutCostEntry { Tpl = ExpeditionaryTank, Count = 1, Stash = ProHideout.InStash(stash, ExpeditionaryTank) + ProHideout.InStash(stash, MetalTank) },
            ];
            response.Quests = QuestHandovers(sessionId, pmc, stash, quests, response.QuestList);
            response.CraftList = ProWishCraft.Sources(pmc, table, stash);
            response.Crafts = ProWishCraft.Needs(pmc, table, stash);
            response.Builds = ProBuilds.Needs(sessionId, profiles, quests, json);
            response.BuildList = ProBuilds.Sources(sessionId, profiles, quests, json);
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("needs", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>The zones that the quests in progress still ask for: visit a place, place or leave an item, be in a zone (to kill there).</summary>
    public static QuestZonesResponse QuestZones(MongoId sessionId, ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests)
    {
        var response = new QuestZonesResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            var progress = (ProHideout.Prop(pmc, "Quests") as IEnumerable)?.Cast<object>().ToList() ?? [];
            var seen = new HashSet<string>();
            void Add(string? zone, string kind, string quest)
            {
                if (!string.IsNullOrEmpty(zone) && seen.Add(zone + "|" + kind))
                {
                    response.Zones.Add(new QuestZoneEntry { Zone = zone, Kind = kind, Quest = quest });
                }
            }

            foreach (var (quest, state, suffix) in ProQuests.AllQuests(sessionId, pmc, quests))
            {
                if (state != "Started")
                {
                    continue;
                }

                var mine = progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == quest.Id.ToString());
                var done = (ProHideout.Prop(mine, "CompletedConditions") as IEnumerable)?.Cast<object>().Select(x => x.ToString()).ToHashSet() ?? [];
                var name = ProQuests.NameOf(quests, quest) + suffix;
                foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
                {
                    if (done.Contains(condition.Id.ToString()))
                    {
                        continue;
                    }

                    switch (condition.ConditionType)
                    {
                        case "VisitPlace":
                            foreach (var zone in condition.Target?.IsList == true ? condition.Target.List ?? [] : condition.Target?.Item != null ? [condition.Target.Item] : [])
                            {
                                Add(zone, "visit", name);
                            }

                            break;
                        case "PlaceBeacon":
                        case "LeaveItemAtLocation":
                            Add(condition.ZoneId, "place", name);
                            break;
                        case "CounterCreator":
                            var inner = condition.Counter?.Conditions ?? [];
                            var kills = inner.Any(c => c.ConditionType == "Kills" || c.ConditionType == "Shots");
                            foreach (var part in inner)
                            {
                                if (part.ConditionType == "InZone")
                                {
                                    foreach (var zone in part.Zones ?? [])
                                    {
                                        Add(zone, kills ? "kill" : "visit", name);
                                    }
                                }
                                else if (part.ConditionType == "VisitPlace")
                                {
                                    foreach (var zone in part.Target?.IsList == true ? part.Target.List ?? [] : part.Target?.Item != null ? [part.Target.Item] : [])
                                    {
                                        Add(zone, "visit", name);
                                    }
                                }
                            }

                            break;
                    }
                }
            }

            response.Ok = true;
            ProLog.Info("TEST quest zones: " + response.Zones.Count + " zone(s) of the quests in progress (" + string.Join(", ", response.Zones.GroupBy(z => z.Kind).Select(g => g.Count() + " " + g.Key)) + ") - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("quest zones", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>How many of an item lie in the quest stash (the game keeps found quest items there itself).</summary>
    private static int InQuestStash(SPTarkov.Server.Core.Models.Eft.Common.PmcData pmc, string tpl)
    {
        try
        {
            var stashId = ProHideout.Prop(pmc.Inventory, "QuestStashItems")?.ToString();
            if (string.IsNullOrEmpty(stashId) || pmc.Inventory?.Items == null)
            {
                return 0;
            }

            return pmc.Inventory.Items.Where(x => x.ParentId == stashId && x.Template.ToString() == tpl).Sum(x => ProHideout.StackOf(x));
        }
        catch (Exception)
        {
            return 0;
        }
    }

    private static bool _placesLogged;

    /// <summary>
    /// Where a trader can be found: the map (or place) of each of its locations in Profi's trader list. The properties of a location are looked up
    /// by name (anything called map or location), so it works with the fields Profi has; they are written to the log once.
    /// </summary>
    internal static List<string> PlacesOf(string traderId)
    {
        var places = new List<string>();
        try
        {
            foreach (var loc in Core.Services.HideoutService.GetTraderLocations().Where(t => string.Equals(t.TraderId, traderId, StringComparison.Ordinal)))
            {
                var properties = loc.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0).ToList();
                if (!_placesLogged)
                {
                    _placesLogged = true;
                    ProLog.Info("trader location properties: " + string.Join(", ", properties.Select(p => p.Name + "=" + p.GetValue(loc))));
                }

                foreach (var property in properties.Where(p => p.PropertyType == typeof(string)
                    && (p.Name.Contains("map", StringComparison.OrdinalIgnoreCase) || p.Name.Contains("location", StringComparison.OrdinalIgnoreCase))))
                {
                    var value = property.GetValue(loc)?.ToString();
                    if (!string.IsNullOrWhiteSpace(value) && !places.Contains(value))
                    {
                        places.Add(value);
                    }
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("needs (trader places)", e);
        }

        return places;
    }

    /// <summary>The "hand over item" conditions of the quests in progress that are not done yet.</summary>
    private static List<HideoutCostEntry> QuestHandovers(MongoId sessionId, SPTarkov.Server.Core.Models.Eft.Common.PmcData pmc, List<SPTarkov.Server.Core.Models.Eft.Common.Tables.Item> stash,
        SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, List<NeedSource> perQuest)
    {
        var wanted = new Dictionary<string, int>();
        try
        {
            var progress = (ProHideout.Prop(pmc, "Quests") as IEnumerable)?.Cast<object>().ToList() ?? [];
            foreach (var (quest, state, suffix) in ProQuests.AllQuests(sessionId, pmc, quests))
            {
                if (state != "Started")
                {
                    continue;
                }

                var mine = progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == quest.Id.ToString());
                var own = new Dictionary<string, int>();
                var ownPlace = new Dictionary<string, int>();
                var ownFind = new Dictionary<string, int>();
                var variants = new Dictionary<string, List<string>>();
                var done = (ProHideout.Prop(mine, "CompletedConditions") as IEnumerable)?.Cast<object>().Select(x => x.ToString()).ToHashSet() ?? [];
                foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
                {
                    var isHand = condition.ConditionType == "HandoverItem";
                    var isPlace = condition.ConditionType == "LeaveItemAtLocation" || condition.ConditionType == "PlaceBeacon";
                    var isFind = condition.ConditionType == "FindItem";
                    if ((!isHand && !isPlace && !isFind) || done.Contains(condition.Id.ToString()) || condition.Target == null)
                    {
                        continue;
                    }

                    var bucket = isHand ? own : isPlace ? ownPlace : ownFind;

                    var count = Math.Max(1, (int)(condition.Value ?? 1));
                    var tpls = new List<string>();
                    if (condition.Target.IsList)
                    {
                        tpls.AddRange(condition.Target.List ?? []);
                    }
                    else if (condition.Target.Item != null)
                    {
                        tpls.Add(condition.Target.Item);
                    }

                    // a hand-over that takes any of several variants: counted together in the overview (author 2026-11-28: 7 tags, USEC or BEAR)
                    if (isHand && tpls.Count > 1)
                    {
                        var distinct = tpls.Distinct().ToList();
                        if (distinct.Count > 1)
                        {
                            variants[distinct[0]] = distinct.Skip(1).ToList();
                        }
                    }

                    foreach (var tpl in tpls)
                    {
                        if (!isFind)
                        {
                            wanted[tpl] = Math.Max(wanted.TryGetValue(tpl, out var have) ? have : 0, count);
                        }

                        bucket[tpl] = Math.Max(bucket.TryGetValue(tpl, out var mineHave) ? mineHave : 0, count);
                    }
                }

                // an item that is handed in or left somewhere already has its own list: the find step is not shown twice
                foreach (var tpl in ownFind.Keys.Where(t => own.ContainsKey(t) || ownPlace.ContainsKey(t)).ToList())
                {
                    ownFind.Remove(tpl);
                }

                if (own.Count > 0 || ownPlace.Count > 0 || ownFind.Count > 0)
                {
                    var maps = new List<string>();
                    foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
                    {
                        foreach (var part in condition.Counter?.Conditions ?? [])
                        {
                            if (part.ConditionType == "Location" && part.Target != null)
                            {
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
                    }

                    if (!string.IsNullOrEmpty(quest.Location) && quest.Location != "any")
                    {
                        maps.Add(quest.Location);
                    }

                    var name = ProQuests.NameOf(quests, quest) + suffix;

                    foreach (var (bag, place, find) in new[] { (own, false, false), (ownPlace, true, false), (ownFind, false, true) })
                    {
                        if (bag.Count == 0)
                        {
                            continue;
                        }

                        // the other variants of a hand-over are folded into the first one
                        var folded = bag == own ? variants.Values.SelectMany(v => v).Where(v => variants.Keys.All(k => k != v)).ToHashSet() : new HashSet<string>();
                        var entries = bag.Where(w => !folded.Contains(w.Key)).Select(w =>
                        {
                            var others = bag == own && variants.TryGetValue(w.Key, out var alt) ? alt : new List<string>();
                            return new HideoutCostEntry { Tpl = w.Key, Count = w.Value, Any = others, Stash = find ? InQuestStash(pmc, w.Key) : ProHideout.InStash(stash, w.Key) + others.Sum(o => ProHideout.InStash(stash, o)) };
                        }).ToList();
                        perQuest.Add(new NeedSource { Id = quest.Id.ToString(), Name = name ?? "", Place = place, Find = find, TraderId = quest.TraderId.ToString(), Places = PlacesOf(quest.TraderId.ToString()), Maps = maps.Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList(), Items = entries });
                    }
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("needs (quests)", e);
        }

        return wanted.Select(w => new HideoutCostEntry { Tpl = w.Key, Count = w.Value, Stash = ProHideout.InStash(stash, w.Key) }).ToList();
    }
}
