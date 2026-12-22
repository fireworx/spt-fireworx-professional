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
    /// <summary>Quests: the items of objectives that are already done (handed in or left).</summary>
    public List<HideoutCostEntry> Done { get; set; } = [];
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
    /// <summary>The objectives that want the zone as "quest id|condition id": the client takes the marker off when all of them are done in the raid (author 2026-12-11).</summary>
    public List<string> Owners { get; set; } = [];
}

public sealed class QuestZonesResponse : ProResponse
{
    public List<QuestZoneEntry> Zones { get; set; } = [];
    /// <summary>Items that start a quest when found (a story chapter, author 2026-12-12), as long as that quest has not started: the raid map shows where one lies.</summary>
    public List<string> Starters { get; set; } = [];
    /// <summary>Items a running quest wants found (a step of the main story: "find the fax"), not found yet (author 2026-12-12): the raid map shows where one lies.</summary>
    public List<string> Finds { get; set; } = [];

    /// <summary>The quest things of the running quests, also the ones found already (author 2026-12-13: Moreman's personnel file was thrown away): they can not be thrown away.</summary>
    public List<string> Keep { get; set; } = [];
}

public sealed class NeedsResponse : ProResponse
{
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
}

/// <summary>
/// What is still needed in the hideout, for the pocket menu (and the automatic wishlist): the materials of the next level of every station
/// whose own station requirements are met (a station behind an unbuilt station is left out), the tools of every recipe that can be crafted,
/// and the stock the player wants to keep in the stash.
/// </summary>
public static class ProNeeds
{
    internal const string WaterFilter = "5d1b385e86f774252167b98a";
    internal const string ExpeditionaryTank = "5d1b371186f774253763a656";
    internal const string MetalTank = "5d1b36a186f7742523398433";

    public static NeedsResponse Get(MongoId sessionId, ProfileHelper profiles, HideoutTable table, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Utils.JsonUtil json, IServiceProvider services)
    {
        ProStock.Services = services;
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
            response.Reserves = ProStock.Needs(pmc, table, stash); // the stock the player wants (author 2026-11-29)
            response.Quests = QuestHandovers(sessionId, pmc, stash, quests, response.QuestList);
            response.CraftList = ProWishCraft.Sources(pmc, table, stash);
            response.Crafts = ProWishCraft.Needs(pmc, table, stash);
            response.Builds = ProBuilds.Needs(sessionId, profiles, quests, json);
            response.BuildList = ProBuilds.Sources(sessionId, profiles, quests, json);
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("needs", e);
        }

        return response;
    }

    /// <summary>The templates that the quests in progress still ask for (hand in, find, place): for the loot boost of the wishlist.</summary>
    private static SPTarkov.Server.Core.Helpers.Items.ItemHelper? _itemHelper;

    /// <summary>The item a FindItem objective names is a quest item (it lies at a fixed place of a map).</summary>
    private static bool IsQuestItem(string? tpl)
    {
        try
        {
            if (string.IsNullOrEmpty(tpl))
            {
                return false;
            }

            _itemHelper ??= ProKeepCase.Items ?? Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Helpers.Items.ItemHelper>(); // the registry never had the ItemHelper (author 2026-12-13: no FindItem quest item was ever wanted, the shipment report on Customs had no marker); ProKeepCase gets it at the start
            return _itemHelper?.GetItem(new MongoId(tpl)).Value?.Properties?.QuestItem == true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static HashSet<string> QuestItemTemplates(MongoId sessionId, SPTarkov.Server.Core.Models.Eft.Common.PmcData pmc, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests)
    {
        try
        {
            var stash = ProHideout.StashItems(pmc);
            return QuestHandovers(sessionId, pmc, stash, quests, []).Select(e => e.Tpl).Where(t => !string.IsNullOrEmpty(t)).ToHashSet();
        }
        catch (Exception e)
        {
            ProLog.Error("quest item templates", e);
            return [];
        }
    }

    /// <summary>The zones that the quests in progress still ask for: visit a place, place or leave an item, be in a zone (to kill there).</summary>
    public static QuestZonesResponse QuestZones(MongoId sessionId, ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests,
        SPTarkov.Server.Core.Helpers.Traders.TraderHelper? routerTraders = null)
    {
        ProQuests.Traders = routerTraders ?? ProQuests.Traders;
        var response = new QuestZonesResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return response.NoProfile();
            }

            var progress = (ProHideout.Prop(pmc, "Quests") as IEnumerable)?.Cast<object>().ToList() ?? [];
            var seen = new Dictionary<string, QuestZoneEntry>();
            var owner = "";
            // how far each counted objective has got (for the label of a hidden quest: "3/10 kills")
            var counters = new Dictionary<string, int>();
            foreach (var counter in (ProHideout.Prop(pmc, "TaskConditionCounters") as IDictionary)?.Values.Cast<object>() ?? [])
            {
                var counterId = ProHideout.Prop(counter, "Id")?.ToString();
                if (!string.IsNullOrEmpty(counterId))
                {
                    counters[counterId] = ProHideout.AsInt(ProHideout.Prop(counter, "Value"));
                }
            }

            var traderHelper = (ProQuests.Traders ?? Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Helpers.Traders.TraderHelper>());
            void Add(string? zone, string kind, string quest)
            {
                if (string.IsNullOrEmpty(zone))
                {
                    return;
                }

                if (!seen.TryGetValue(zone + "|" + kind, out var entry))
                {
                    seen[zone + "|" + kind] = entry = new QuestZoneEntry { Zone = zone, Kind = kind, Quest = quest };
                    response.Zones.Add(entry);
                }

                if (!entry.Owners.Contains(owner))
                {
                    entry.Owners.Add(owner);
                }
            }

            foreach (var (quest, state, suffix) in ProQuests.AllQuests(sessionId, pmc, quests))
            {
                if (!ProQuestTrack.Tracked(sessionId, quest.Id.ToString()))
                {
                    continue; // not tracked (author 2026-12-05)
                }

                if (state != "Started")
                {
                    continue;
                }

                var mine = progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == quest.Id.ToString());
                var done = (ProHideout.Prop(mine, "CompletedConditions") as IEnumerable)?.Cast<object>().Select(x => x.ToString()).ToHashSet() ?? [];
                // a hidden quest of the game (no name in the language file) keeps its marker, named "Hidden quest" (author 2026-12-11: it showed as "<id> name (kill)")
                var hidden = ProQuests.Hidden(quests, quest);
                var name = (hidden ? "Hidden quest" : ProQuests.NameOf(quests, quest)) + suffix;
                foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
                {
                    var keepTpl = condition.Target?.IsList == true ? condition.Target.List?.FirstOrDefault() : condition.Target?.Item;
                    if (!string.IsNullOrEmpty(keepTpl) && !response.Keep.Contains(keepTpl)
                        && (condition.ConditionType == "CompletableItem" || ((condition.ConditionType == "FindItem" || condition.ConditionType == "HandoverItem" || condition.ConditionType == "LeaveItemAtLocation") && IsQuestItem(keepTpl))))
                    {
                        response.Keep.Add(keepTpl);
                    }

                    if (done.Contains(condition.Id.ToString()))
                    {
                        continue;
                    }

                    // a step whose earlier steps are not done yet does not count (author 2026-12-13: the Interchange visit of a hidden quest showed before the Woods visit and the report)
                    if ((condition.VisibilityConditions ?? []).Any(v => v.ConditionType == "CompleteCondition" && !string.IsNullOrEmpty(v.Target) && !done.Contains(v.Target)))
                    {
                        continue;
                    }

                    owner = quest.Id + "|" + condition.Id;
                    // a quest item to find and pick up (FindItem of an item marked as quest item, author 2026-12-13: the shipment lists of Shipment Tracking were not on the map); a normal item to find in raid is not marked
                    var findTpl = condition.Target?.IsList == true ? condition.Target.List?.FirstOrDefault() : condition.Target?.Item;
                    if (condition.ConditionType == "CompletableItem" || (condition.ConditionType == "FindItem" && IsQuestItem(findTpl)))
                    {
                        if (!string.IsNullOrEmpty(findTpl) && !response.Finds.Contains(findTpl))
                        {
                            response.Finds.Add(findTpl);
                        }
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
                            // 5.0 names the zones in a list (zoneIds, author 2026-12-12: Chemical Experiments had no marker), 4.x in one field
                            foreach (var zone in (condition.ZoneIds ?? []).Append(condition.ZoneId).Where(z => !string.IsNullOrEmpty(z)).Distinct())
                            {
                                Add(zone, "place", name);
                            }

                            break;
                        case "CounterCreator":
                            var inner = condition.Counter?.Conditions ?? [];
                            var kills = inner.Any(c => c.ConditionType == "Kills" || c.ConditionType == "Shots");
                            var label = name;
                            if (hidden && kills)
                            {
                                // a hidden quest says whose it is and how far it got (author 2026-12-11): "Hidden quest - BTR Driver 3/10 kills"
                                var trader = "";
                                try
                                {
                                    trader = traderHelper?.GetTrader(quest.TraderId, sessionId)?.Nickname ?? "";
                                }
                                catch (Exception)
                                {
                                }

                                var have = counters.TryGetValue(condition.Id.ToString(), out var c1) ? c1 : counters.TryGetValue(condition.Counter?.Id.ToString() ?? "", out var c2) ? c2 : 0;
                                label = "Hidden quest" + (trader.Length > 0 ? " - " + trader : "") + " " + have + "/" + (int)(condition.Value ?? 0) + " kills";
                            }

                            foreach (var part in inner)
                            {
                                if (part.ConditionType == "InZone")
                                {
                                    foreach (var zone in part.Zones ?? [])
                                    {
                                        Add(zone, kills ? "kill" : "visit", label);
                                    }
                                }
                                else if (part.ConditionType == "VisitPlace")
                                {
                                    foreach (var zone in part.Target?.IsList == true ? part.Target.List ?? [] : part.Target?.Item != null ? [part.Target.Item] : [])
                                    {
                                        Add(zone, "visit", name);
                                    }
                                }
                                else if (part.ConditionType == "LaunchFlare")
                                {
                                    // shoot a flare in a zone (author 2026-12-13: these had no marker)
                                    foreach (var zone in part.Target?.IsList == true ? part.Target.List ?? [] : part.Target?.Item != null ? [part.Target.Item] : [])
                                    {
                                        Add(zone, "flare", name);
                                    }
                                }
                                else if (part.ConditionType == "ExitName")
                                {
                                    Add(part.ExitName, "exit", name); // leave the raid through this exit or transit
                                }
                            }

                            break;
                        case "LocationTrigger":
                            // something to use at a place (a terminal, an intercom ...)
                            foreach (var zone in condition.Target?.IsList == true ? condition.Target.List ?? [] : condition.Target?.Item != null ? [condition.Target.Item] : [])
                            {
                                Add(zone, "use", name);
                            }

                            break;
                        case "SearchAndDestroy":
                            // things to find and destroy (the cameras of Woods, Customs, Lighthouse ...)
                            foreach (var zone in condition.Target?.IsList == true ? condition.Target.List ?? [] : condition.Target?.Item != null ? [condition.Target.Item] : [])
                            {
                                Add(zone, "destroy", name);
                            }

                            break;
                    }
                }
            }

            // the items that start a quest when they are found (CompletableItem), while the quest is not started yet (author 2026-12-12)
            try
            {
                foreach (var quest in quests.GetQuestsFromDb())
                {
                    var start = quest.Conditions?.AvailableForStart ?? [];
                    var item = start.FirstOrDefault(c => c.ConditionType == "CompletableItem");
                    var tpl = item?.Target?.Item?.ToString();
                    if (string.IsNullOrEmpty(tpl) || response.Starters.Contains(tpl))
                    {
                        continue;
                    }

                    var mine = progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == quest.Id.ToString());
                    var status = ProHideout.Prop(mine, "Status")?.ToString() ?? "";
                    if (status is "Started" or "AvailableForFinish" or "Success" or "Fail" or "FailRestartable" or "MarkedAsFailed" or "Expired")
                    {
                        continue;
                    }

                    response.Starters.Add(tpl);
                }
            }
            catch (Exception e)
            {
                ProLog.Info("Quest zones: the starting items were not read (" + e.Message + ").");
            }

            response.Ok = true;
            ProLog.Info("TEST quest zones: " + response.Starters.Count + " item(s) that start a quest, " + response.Finds.Count + " to find for a running quest, " + response.Keep.Count + " kept (not thrown away), " + response.Zones.Count + " zone(s) of the quests in progress (" + string.Join(", ", response.Zones.GroupBy(z => z.Kind).Select(g => g.Count() + " " + g.Key)) + ") - ok.");
        }
        catch (Exception e)
        {
            response.Failed("quest zones", e);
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
            // how far each objective has got (3 of 7 tags handed in)
            var counters = new Dictionary<string, int>();
            foreach (var counter in (ProHideout.Prop(pmc, "TaskConditionCounters") as IDictionary)?.Values.Cast<object>() ?? [])
            {
                var counterId = ProHideout.Prop(counter, "Id")?.ToString();
                if (!string.IsNullOrEmpty(counterId))
                {
                    counters[counterId] = ProHideout.AsInt(ProHideout.Prop(counter, "Value"));
                }
            }

            var handedTotal = 0;
            var inCases = 0;
            foreach (var (quest, state, suffix) in ProQuests.AllQuests(sessionId, pmc, quests))
            {
                if (!ProQuestTrack.Tracked(sessionId, quest.Id.ToString()))
                {
                    continue; // not tracked (author 2026-12-05)
                }

                if (state != "Started")
                {
                    continue;
                }

                var mine = progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == quest.Id.ToString());
                var finished = new Dictionary<string, int>();
                var partly = new Dictionary<string, int>();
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
                    if ((!isHand && !isPlace && !isFind) || condition.Target == null)
                    {
                        continue;
                    }

                    var isDone = done.Contains(condition.Id.ToString());
                    if (isDone && isFind)
                    {
                        continue;
                    }

                    var bucket = isHand ? own : isPlace ? ownPlace : ownFind;

                    var count = Math.Max(1, (int)(condition.Value ?? 1));
                    var handed = !isFind && counters.TryGetValue(condition.Id.ToString(), out var reached) ? Math.Clamp(reached, 0, count) : 0;
                    var tpls = new List<string>();
                    if (condition.Target.IsList)
                    {
                        tpls.AddRange(condition.Target.List ?? []);
                    }
                    else if (condition.Target.Item != null)
                    {
                        tpls.Add(condition.Target.Item);
                    }

                    // done: listed as handed in, nothing of it is needed any more
                    if (isDone || (!isFind && handed >= count))
                    {
                        if (tpls.Count > 0)
                        {
                            finished[tpls[0]] = (finished.TryGetValue(tpls[0], out var before) ? before : 0) + count;
                            handedTotal++;
                        }

                        continue;
                    }

                    count -= handed;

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
                        if (handed > 0)
                        {
                            partly[tpl] = handed;
                        }
                    }
                }

                // an item that is handed in or left somewhere already has its own list: the find step is not shown twice
                foreach (var tpl in ownFind.Keys.Where(t => own.ContainsKey(t) || ownPlace.ContainsKey(t) || finished.ContainsKey(t)).ToList())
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
                            var entry = new HideoutCostEntry { Tpl = w.Key, Count = w.Value, Any = others, Stash = find ? InQuestStash(pmc, w.Key) : ProHideout.InStash(stash, w.Key) + others.Sum(o => ProHideout.InStash(stash, o)) };
                            if (!find)
                            {
                                entry.Handed = partly.TryGetValue(w.Key, out var part) ? part : 0;
                                entry.Ring = ProKeyring.CountOf(pmc, w.Key);
                                inCases += entry.Ring > 0 ? 1 : 0;
                            }

                            return entry;
                        }).ToList();
                        // the finished objectives of the quest are listed once, with its hand-over list (or the first list there is)
                        var doneEntries = finished.Select(f => new HideoutCostEntry { Tpl = f.Key, Count = f.Value }).ToList();
                        finished.Clear();
                        perQuest.Add(new NeedSource { Id = quest.Id.ToString(), Name = name ?? "", Place = place, Find = find, TraderId = quest.TraderId.ToString(), Places = PlacesOf(quest.TraderId.ToString()), Maps = maps.Where(m => !string.IsNullOrEmpty(m)).Distinct().ToList(), Items = entries, Done = doneEntries });
                    }
                }
            }

            ProLog.Info("TEST needs quests: " + handedTotal + " finished objective(s) listed as handed in, " + inCases + " needed item(s) found in the key ring or the map case - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("needs (quests)", e);
        }

        return wanted.Select(w => new HideoutCostEntry { Tpl = w.Key, Count = w.Value, Stash = ProHideout.InStash(stash, w.Key) }).ToList();
    }
}
