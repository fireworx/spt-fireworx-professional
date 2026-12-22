using System.Collections;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class GeneratorSlotInfo
{
    public int Index { get; set; }
    public string? Tpl { get; set; }
    public double Value { get; set; }
}

public sealed class GeneratorFuelInfo
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public double Value { get; set; }
}

public sealed class GeneratorResponse : ProResponse
{
    public int Level { get; set; }
    public bool Active { get; set; }
    public List<GeneratorSlotInfo> Slots { get; set; } = [];
    /// <summary>Fuel tanks that lie in the stash.</summary>
    public List<GeneratorFuelInfo> Fuel { get; set; } = [];
    public List<string> FuelTpls { get; set; } = [];
    /// <summary>Real seconds the fuel in the generator lasts while it runs.</summary>
    public double Seconds { get; set; }
    /// <summary>Finished products waiting in the station (bitcoins).</summary>
    public int Ready { get; set; }
    /// <summary>The recipe whose finished product Ready counts; send it to station/collect.</summary>
    public string? ReadyRecipe { get; set; }
    /// <summary>Seconds until the next product is finished (0 = none is being made).</summary>
    public double NextSeconds { get; set; }
}

public sealed class AreaOverview
{
    public int Area { get; set; }
    public string Name { get; set; } = "";
    public int Level { get; set; }
    public int MaxLevel { get; set; }
    /// <summary>The station works with generator power (the "needs fuel" flag of the hideout table).</summary>
    public bool NeedsPower { get; set; }
    /// <summary>The station is switched on (the area flag of the profile; the game lets the player switch stations that need power on and off).</summary>
    public bool Active { get; set; }
    /// <summary>What the levels reached so far give, summed up per kind (from the bonuses of the hideout table).</summary>
    public List<AreaBonus> Bonuses { get; set; } = [];
}

public sealed class AreaBonus
{
    public string Type { get; set; } = "";
    public string? Skill { get; set; }
    public double Value { get; set; }
}

public sealed class AreaOverviewResponse : ProResponse
{
    public List<AreaOverview> Areas { get; set; } = [];
}

public sealed class StationRequest : IRequestData
{
    public int Area { get; set; } = 4;
}

public sealed class GeneratorLoadRequest : IRequestData
{
    public int Area { get; set; } = 4;
    /// <summary>A fuel tank from the stash ...</summary>
    public string? StashId { get; set; }
    /// <summary>... or one the player carries (already taken out of the carried inventory by the client).</summary>
    public List<Item>? Items { get; set; }
}

public sealed class GeneratorUnloadRequest : IRequestData
{
    public int Area { get; set; } = 4;
    public int Index { get; set; }
}

public sealed class StationSwitchRequest : IRequestData
{
    public int Area { get; set; }
    public bool On { get; set; }
}

public sealed class GeneratorToggleRequest : IRequestData
{
    public bool On { get; set; }
}

/// <summary>
/// The hideout generator from inside a raid: which fuel tanks it holds, loading tanks into its slots, switching
/// it on and off, and how long the fuel lasts in real time.
/// </summary>
public static class ProGenerator
{
    private const int GeneratorArea = 4;
    private const int WaterArea = 6;
    private const int AirArea = 17;
    public const int BitcoinArea = 20;
    public const string BitcoinRecipe = "5d5c205bd582a50d042a3c0e";

    // what each station takes, with the amount a full one holds (0 = not a resource)
    private static readonly Dictionary<string, double> Tanks = new()
    {
        ["5d1b371186f774253763a656"] = 60,  // Expeditionary fuel tank
        ["5d1b36a186f7742523398433"] = 100, // Metal fuel tank
    };

    private static readonly Dictionary<string, double> Filters = new()
    {
        ["5d1b385e86f774252167b98a"] = 100, // Water filter
    };

    private static readonly Dictionary<string, double> AirFilters = new()
    {
        ["5d1b2f3f86f774252167a52c"] = 300, // FP-100 filter absorber
    };

    /// <summary>Fuel tanks, water and air filters: tidy up stacks their uses like those of meds (author 2026-12-12).</summary>
    internal static bool IsStationResource(string tpl) => Tanks.ContainsKey(tpl) || Filters.ContainsKey(tpl) || AirFilters.ContainsKey(tpl);

    private static readonly Dictionary<string, double> Cards = new()
    {
        ["57347ca924597744596b4e71"] = 0, // Graphics card
    };

    private static Dictionary<string, double> Accepted(int area)
    {
        return area == WaterArea ? Filters : area == AirArea ? AirFilters : area == BitcoinArea ? Cards : Tanks;
    }

    private static double? Number(object? target, string name)
    {
        var value = ProHideout.Prop(target, name);
        return value == null ? null : Convert.ToDouble(value);
    }

    private static double FuelOf(string tpl, object? upd, int area = GeneratorArea)
    {
        return Number(ProHideout.Prop(upd, "Resource"), "Value") ?? (Accepted(area).TryGetValue(tpl, out var full) ? full : 0);
    }

    /// <summary>
    /// One tank or filter a slot (author 2026-12-12: "the generator, like the water filter, only really one a slot"): of a stack (x6) or of a stack of uses (360/60) one full one goes in, the rest stays
    /// where it was. Returns the entry for the slot (a new id when something stays behind).
    /// </summary>
    private static (string Id, Upd Upd) OneOf(Item source, int area, bool fromStash)
    {
        var tpl = source.Template.ToString();
        var full = Accepted(area).TryGetValue(tpl, out var f) ? f : 0;
        var upd = source.Upd;
        var count = Math.Max(1, upd?.StackObjectsCount ?? 1);
        var value = upd?.Resource?.Value ?? full;
        if (count > 1 && fromStash)
        {
            upd!.StackObjectsCount = count - 1;
            ProLog.Info("Station " + area + ": one of the stack of " + count + " x " + tpl + " goes in, " + (count - 1) + " stay in the stash.");
            return (new MongoId().ToString(), new Upd { StackObjectsCount = 1, SpawnedInSession = upd.SpawnedInSession, Resource = new UpdResource { Value = value } });
        }

        if (full > 0 && value > full + 0.001 && fromStash)
        {
            upd!.Resource!.Value = value - full;
            ProLog.Info("Station " + area + ": one full " + tpl + " (" + full + ") of the stack of uses goes in, " + Math.Round(value - full, 1) + " stay in the stash.");
            return (new MongoId().ToString(), new Upd { StackObjectsCount = 1, SpawnedInSession = upd.SpawnedInSession, Resource = new UpdResource { Value = full } });
        }

        // from the gear the client sends exactly one (it kept the rest)
        if (upd != null)
        {
            upd.StackObjectsCount = 1;
            if (full > 0 && upd.Resource?.Value > full)
            {
                upd.Resource.Value = full;
            }
        }

        return (source.Id.ToString(), upd ?? new Upd { StackObjectsCount = 1 });
    }

    private static object? Area(PmcData pmc, int areaType) => ProStations.Area(pmc, areaType);

    /// <summary>Hideout Management at elite level (5100 points): extra slots and 25 % less filter use.</summary>
    private static bool IsElite(PmcData? pmc)
    {
        var common = ProHideout.Prop(ProHideout.Prop(pmc, "Skills"), "Common") as IEnumerable;
        var skill = common?.Cast<object>().FirstOrDefault(x => ProHideout.Prop(x, "Id")?.ToString() == "HideoutManagement");
        return (Number(skill, "Progress") ?? 0) >= 5100;
    }

    private static int SlotCount(HideoutTable table, object? area, int level, PmcData? pmc, int areaType)
    {
        var fromTable = 0;
        var station = table.Areas.FirstOrDefault(a => (int)a.Type == areaType);
        var stages = ProHideout.Prop(station, "Stages") as IDictionary;
        object? stage = null;
        if (stages != null && stages.Contains(level.ToString()))
        {
            stage = stages[level.ToString()];
            fromTable = ProHideout.AsInt(ProHideout.Prop(stage, "Slots"));
        }

        var inProfile = (ProHideout.Prop(area, "Slots") as IEnumerable)?.Cast<object>().Count() ?? 0;
        if (fromTable == 0 && areaType == BitcoinArea && stages != null)
        {
            // the farm has no slot count in its stages: the bonus "AdditionalSlots" of every level built so far gives the cards (10, 15, 25 = 10 / 25 / 50; author 2026-12-12, it had 1)
            for (var l = 1; l <= level; l++)
            {
                var key = l.ToString();
                if (!stages.Contains(key))
                {
                    continue;
                }

                foreach (var bonus in (ProHideout.Prop(stages[key], "Bonuses") as IEnumerable)?.Cast<object>() ?? [])
                {
                    if (ProHideout.Prop(bonus, "Type")?.ToString() == "AdditionalSlots")
                    {
                        fromTable += (int)Math.Round(Convert.ToDouble(ProHideout.Prop(bonus, "Value") ?? 0));
                    }
                }
            }
        }

        // the profile holds an entry for every slot the generator can ever have (8), the table has no count:
        // level 1 has 2 slots, so assume two per level
        var count = fromTable > 0 ? fromTable : areaType == GeneratorArea ? Math.Max(2, level * 2) : inProfile > 0 ? inProfile : level;
        var elite = IsElite(pmc);
        if (areaType == AirArea)
        {
            // three filter slots, two more with elite Hideout Management
            count = 3 + (elite ? 2 : 0); // not capped by the slot entries there are (a new slot gets its entry when something is put in, author 2026-12-12)
        }
        else if (fromTable == 0 && areaType == GeneratorArea && level >= 3 && elite)
        {
            count += 2; // Hideout Management at elite level: two more slots
        }
        else if (fromTable == 0 && areaType == WaterArea)
        {
            // one filter slot, one more at level 3, one more with elite Hideout Management
            count = 1 + (level >= 3 ? 1 : 0) + (elite ? 1 : 0); // not capped by the one slot entry the profile had (author 2026-12-12: "müsste der Wasserfilter nicht mehr Slots haben")
        }

        ProLog.Trace("station " + areaType + " slots (elite management: " + elite + "): table " + fromTable + " (stage found: " + (stage != null) + ", stages: " + (stages?.Count ?? -1) + "), profile " + inProfile + " -> " + count
            + (stage == null ? "" : "; stage props: " + string.Join(",", stage.GetType().GetProperties().Select(x => x.Name))));
        return count;
    }

    /// <summary>Filter units the air filtering unit uses per second (300 units last about 17 h 39 min).</summary>
    private static double AirFlowPerSecond(HideoutTable table)
    {
        var rate = Number(ProHideout.Prop(table, "Settings"), "AirFilterUnitFlowRate");
        return rate is > 0 ? rate.Value : 0.004722;
    }

    /// <summary>How long the amount in a station lasts, in seconds (generator, water collector, air filtering unit).</summary>
    internal static double LastsSeconds(PmcData pmc, HideoutTable table, int area, double total) =>
        area == GeneratorArea ? total / FlowPerSecond(table)
        // a water filter (100 units) lasts 8 h 12 min = 295.2 s per unit, 25 % longer with elite Hideout Management
        : area == WaterArea ? total * 295.2 / (IsElite(pmc) ? 0.75 : 1)
        : area == AirArea ? total / (AirFlowPerSecond(table) * (IsElite(pmc) ? 0.75 : 1)) : 0;

    private static double FlowPerSecond(HideoutTable table)
    {
        var rate = Number(ProHideout.Prop(table, "Settings"), "GeneratorFuelFlowRate");
        return rate is > 0 ? rate.Value : 1.0 / 867.0; // one unit lasts about 14 min 27 s
    }

    private static object? SlotAt(object area, int index)
    {
        if (ProHideout.Prop(area, "Slots") is not IEnumerable slots)
        {
            return null;
        }

        foreach (var slot in slots)
        {
            if (ProHideout.AsInt(ProHideout.Prop(slot, "LocationIndex")) == index)
            {
                return slot;
            }
        }

        return null;
    }

    private static object? FirstItem(object? slot)
    {
        return (ProHideout.Prop(slot, "Items") as IEnumerable)?.Cast<object>().FirstOrDefault();
    }

    /// <summary>The stations run for the given seconds: the generator uses fuel for it (as much as it has). Returns false when it ran dry.</summary>
    public static bool DrainPassive(PmcData pmc, HideoutTable table, double seconds)
    {
        var area = Area(pmc, GeneratorArea);
        if (area == null || ProHideout.AsInt(ProHideout.Prop(area, "Level")) == 0 || !ProStations.Active(pmc, GeneratorArea))
        {
            return false;
        }

        var need = seconds * FlowPerSecond(table);
        var count = SlotCount(table, area, ProHideout.AsInt(ProHideout.Prop(area, "Level")), pmc, GeneratorArea);
        var tanks = new List<object>();
        double have = 0;
        for (var i = 0; i < count; i++)
        {
            var resource = ProHideout.Prop(ProHideout.Prop(FirstItem(SlotAt(area, i)), "Upd"), "Resource");
            var value = Number(resource, "Value");
            if (resource != null && value > 0)
            {
                tanks.Add(resource);
                have += value.Value;
            }
        }

        var left = Math.Min(need, have);
        foreach (var resource in tanks)
        {
            var value = Number(resource, "Value") ?? 0;
            var take = Math.Min(value, left);
            ProCraft.Set(resource, "Value", value - take);
            left -= take;
            if (left <= 0)
            {
                break;
            }
        }

        ProStations.SaveAreas(pmc);
        ProLog.Trace("fuel: the stations ran " + Math.Round(seconds) + " s and used " + Math.Round(Math.Min(need, have), 3) + " units");
        return have > need;
    }

    /// <summary>
    /// Checks (and, with apply, takes) the generator fuel for something that would have run for the given seconds.
    /// Returns null when it is fine, otherwise why not.
    /// </summary>
    public static string? TakeFuel(PmcData pmc, HideoutTable table, double seconds, bool apply, bool trace = true)
    {
        var area = Area(pmc, GeneratorArea);
        if (area == null || ProHideout.AsInt(ProHideout.Prop(area, "Level")) == 0)
        {
            return "The generator is not built";
        }

        if (!ProStations.Active(pmc, GeneratorArea))
        {
            return "The generator is switched off";
        }

        var need = seconds * FlowPerSecond(table);
        var count = SlotCount(table, area, ProHideout.AsInt(ProHideout.Prop(area, "Level")), pmc, GeneratorArea);
        var tanks = new List<object>();
        double have = 0;
        for (var i = 0; i < count; i++)
        {
            var resource = ProHideout.Prop(ProHideout.Prop(FirstItem(SlotAt(area, i)), "Upd"), "Resource");
            var value = Number(resource, "Value");
            if (resource != null && value > 0)
            {
                tanks.Add(resource);
                have += value.Value;
            }
        }

        if (trace)
        {
            ProLog.Trace("fuel: " + tanks.Count + " tanks with fuel of " + count + " slots, have " + Math.Round(have, 2) + ", need " + Math.Round(need, 2));
        }

        if (have + 1e-9 < need)
        {
            return "Not enough generator fuel (needs " + Math.Round(need, 2) + ", has " + Math.Round(have, 2) + ")";
        }

        if (apply)
        {
            var left = need;
            foreach (var resource in tanks)
            {
                var value = Number(resource, "Value") ?? 0;
                var take = Math.Min(value, left);
                ProCraft.Set(resource, "Value", value - take);
                left -= take;
                if (left <= 0)
                {
                    break;
                }
            }

            ProStations.SaveAreas(pmc);
            ProLog.Info("A craft used " + Math.Round(need, 2) + " units of generator fuel.");
        }

        return null;
    }

    /// <summary>Every station that is built: its level, the highest level and whether it needs the generator.</summary>
    // written by requests that run at the same time (the tiles of the hideout): concurrent (a plain set broke here, 2026-11-29)
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> TracedBonuses = new();

    public static AreaOverviewResponse Overview(MongoId sessionId, ProfileHelper profiles, HideoutTable table)
    {
        var response = new AreaOverviewResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Hideout?.Areas == null)
            {
                return response.NoProfile();
            }

            ReenablePowered(pmc, table);
            foreach (var area in pmc.Hideout.Areas)
            {
                var level = ProHideout.AsInt(ProHideout.Prop(area, "Level"));
                if (level <= 0)
                {
                    continue;
                }

                var type = (int)area.Type;
                var station = table.Areas.FirstOrDefault(a => (int)a.Type == type);
                var stages = ProHideout.Prop(station, "Stages") as IDictionary;
                var max = 0;
                if (stages != null)
                {
                    foreach (var key in stages.Keys)
                    {
                        if (int.TryParse(key?.ToString(), out var number))
                        {
                            max = Math.Max(max, number);
                        }
                    }
                }

                var bonuses = new Dictionary<string, AreaBonus>();
                if (stages != null)
                {
                    foreach (DictionaryEntry pair in stages)
                    {
                        if (!int.TryParse(pair.Key?.ToString(), out var number) || number < 1 || number > level)
                        {
                            continue;
                        }

                        if (ProHideout.Prop(pair.Value, "Bonuses") is not IEnumerable list)
                        {
                            continue;
                        }

                        foreach (var bonus in list)
                        {
                            var kind = ProHideout.Prop(bonus, "Type")?.ToString() ?? "";
                            var value = Number(bonus, "Value");
                            if (kind.Length == 0 || !value.HasValue || Math.Abs(value.Value) < 1e-9 || kind.StartsWith("Unlock") || kind == "TextBonus")
                            {
                                continue;
                            }

                            var skill = ProHideout.Prop(bonus, "SkillType")?.ToString();
                            var key = kind + "/" + skill;
                            if (!bonuses.TryGetValue(key, out var sum))
                            {
                                bonuses[key] = sum = new AreaBonus { Type = kind, Skill = string.IsNullOrEmpty(skill) ? null : skill };
                            }

                            sum.Value += value.Value;
                        }
                    }
                }

                if (TracedBonuses.TryAdd(type + ":" + level, true))
                    ProLog.Trace("station bonuses " + type + " level " + level + ": " + string.Join(", ", bonuses.Values.Select(b => b.Type + (b.Skill != null ? "(" + b.Skill + ")" : "") + "=" + b.Value)));
                response.Areas.Add(new AreaOverview
                {
                    Bonuses = bonuses.Values.ToList(),
                    Area = type,
                    Name = area.Type.ToString() ?? type.ToString(),
                    Level = level,
                    MaxLevel = max,
                    NeedsPower = (bool)(ProHideout.Prop(station, "NeedsFuel") ?? false) && type != 9 && type != 24, // the bed (rest space) and the weapon rack need no power (author 2026-11-28)
                    Active = ProStations.Active(pmc, type)
                });
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("station overview", e);
        }

        return response;
    }

    public static GeneratorResponse Info(MongoId sessionId, StationRequest request, ProfileHelper profiles, HideoutTable table, IServiceProvider services)
    {
        var response = new GeneratorResponse();
        ProLog.Trace("generator build v3");
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var area = pmc == null ? null : Area(pmc, request.Area);
            if (pmc == null || area == null)
            {
                response.Error = "Station not found in the hideout";
                return response;
            }

            ProCraft.RefreshHideout(sessionId, pmc, services);

            response.Level = ProHideout.AsInt(ProHideout.Prop(area, "Level"));
            response.Active = ProStations.Active(pmc, request.Area);
            response.FuelTpls = Accepted(request.Area).Keys.ToList();
            double total = 0;
            var slotCount = SlotCount(table, area, response.Level, pmc, request.Area);
            for (var i = 0; i < slotCount; i++)
            {
                var item = FirstItem(SlotAt(area, i));
                var tpl = ProHideout.Prop(item, "Template")?.ToString();
                var info = new GeneratorSlotInfo { Index = i };
                if (item != null && tpl != null)
                {

                    info.Tpl = tpl;
                    info.Value = FuelOf(tpl, ProHideout.Prop(item, "Upd"), request.Area);
                    total += info.Value;
                }

                response.Slots.Add(info);
            }

            foreach (var item in ProHideout.StashItems(pmc).Where(x => Accepted(request.Area).ContainsKey(x.Template.ToString())))
            {
                // a stack (x6, the Barter Stack Multiplier lets tanks stack) is listed as that many: one of them goes into a slot
                for (var n = Math.Max(1, (int)(item.Upd?.StackObjectsCount ?? 1)); n > 0; n--)
                {
                    response.Fuel.Add(new GeneratorFuelInfo { Id = item.Id.ToString(), Tpl = item.Template.ToString(), Value = FuelOf(item.Template.ToString(), item.Upd, request.Area) });
                }
            }

            var rate = FlowPerSecond(table);
            response.Seconds = LastsSeconds(pmc, table, request.Area, total);
            if (request.Area == BitcoinArea && ProHideout.Prop(pmc.Hideout, "Production") is IDictionary running && running.Contains(new MongoId(BitcoinRecipe)))
            {
                var farm = running[new MongoId(BitcoinRecipe)]!;
                response.Ready = ProCraft.CapProducts(farm, ProCraft.BitcoinCapacity);
                response.ReadyRecipe = BitcoinRecipe;
                if (response.Ready < ProCraft.BitcoinCapacity)
                {
                    var cards = Enumerable.Range(0, slotCount).Count(i => FirstItem(SlotAt(area, i)) != null);
                    var baseSeconds = ProCraft.RecipeSeconds(table, BitcoinRecipe);
                    if (cards > 0 && baseSeconds > 0)
                    {
                        // each card beyond the first speeds the farm up by 4.1225 %
                        var one = baseSeconds / (1 + (cards - 1) * 0.041225);
                        response.NextSeconds = Math.Max(0, one - Convert.ToDouble(ProHideout.Prop(farm, "Progress") ?? 0.0));
                    }
                }
            }
            else if (request.Area == BitcoinArea)
            {
                // the farm has no production of its own yet (the game makes it with the first tick that finds cards): with cards inside the countdown of the first bitcoin is shown anyway
                var cards = Enumerable.Range(0, slotCount).Count(i => FirstItem(SlotAt(area, i)) != null);
                var baseSeconds = ProCraft.RecipeSeconds(table, BitcoinRecipe);
                if (cards > 0 && baseSeconds > 0)
                {
                    response.NextSeconds = baseSeconds / (1 + (cards - 1) * 0.041225);
                }

                ProLog.Trace("station 20 (bitcoin farm): no production entry; " + cards + " card(s), base " + baseSeconds + " s, countdown " + Math.Round(response.NextSeconds) + " s");
            }
            else
            {
                // continuous production of this station (pure water): its finished products wait in Products
                foreach (var (id, entry, recipe) in ProCraft.Productions(pmc, table))
                {
                    if (recipe == null || ProHideout.AsInt(ProHideout.Prop(recipe, "AreaType")) != request.Area || !(bool)(ProHideout.Prop(recipe, "Continuous") ?? false))
                    {
                        continue;
                    }

                    var count = ProCraft.EnsureProducts(entry, recipe);
                    ProLog.Trace("station " + request.Area + " continuous " + id + ": " + count + " products waiting, progress " + ProHideout.Prop(entry, "Progress") + " of " + ProHideout.Prop(recipe, "ProductionTime") + " s, start " + ProHideout.Prop(entry, "StartTimestamp") + ", now " + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                    if (count > 0)
                    {
                        response.Ready += count;
                        response.ReadyRecipe ??= id;
                    }
                    else if (response.Seconds > 0)
                    {
                        response.NextSeconds = Math.Max(0, ProHideout.AsInt(ProHideout.Prop(recipe, "ProductionTime")) - Convert.ToDouble(ProHideout.Prop(entry, "Progress") ?? 0.0));
                    }
                }

                // finished crafts of this station
                foreach (var craft in ProCraft.Ready(sessionId, profiles, table).Crafts.Where(x => x.Area == request.Area && x.Left == 0))
                {
                    response.Ready += craft.Count;
                    response.ReadyRecipe ??= craft.Recipe;
                }
            }

            ProLog.Trace("station/info " + request.Area + " level " + response.Level + ", active " + response.Active + ", fuel " + total + ", rate/s " + rate + ", seconds " + response.Seconds);
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("generator", e);
        }

        return response;
    }

    // the stations the player switched off by hand (author 2026-11-28): they stay off when the generator comes back; all others that need power go on again with it
    private static string ManualFile(PmcData pmc) => System.IO.Path.Combine(ProLog.Folder, "stationsoff", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    private static HashSet<int> ManualOff(PmcData pmc)
    {
        try
        {
            var file = ManualFile(pmc);
            return File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<HashSet<int>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static void SetManual(PmcData pmc, int area, bool off)
    {
        var set = ManualOff(pmc);
        if (off ? set.Add(area) : set.Remove(area))
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ManualFile(pmc))!);
            File.WriteAllText(ManualFile(pmc), System.Text.Json.JsonSerializer.Serialize(set));
        }
    }

    /// <summary>The generator runs: every built station that needs power and was not switched off by hand is on again (the game left them off when the power went).</summary>
    private static int ReenablePowered(PmcData pmc, HideoutTable table)
    {
        var generator = Area(pmc, GeneratorArea);
        if (generator == null || ProHideout.AsInt(ProHideout.Prop(generator, "Level")) <= 0 || !ProStations.Active(pmc, GeneratorArea))
        {
            return 0;
        }

        var manual = ManualOff(pmc);
        var changed = 0;
        foreach (var area in pmc.Hideout?.Areas ?? [])
        {
            var type = (int)area.Type;
            if (type == GeneratorArea || type == 9 || type == 24 || manual.Contains(type) || ProHideout.AsInt(ProHideout.Prop(area, "Level")) <= 0 || ProStations.Active(pmc, type))
            {
                continue;
            }

            var station = table.Areas.FirstOrDefault(a => (int)a.Type == type);
            if ((bool)(ProHideout.Prop(station, "NeedsFuel") ?? false))
            {
                ProStations.SetActive(pmc, type, true);
                changed++;
            }
        }

        if (changed > 0)
        {
            ProLog.Info("TEST generator: " + changed + " station(s) that need power are on again - ok.");
        }

        return changed;
    }

    /// <summary>Switches a built station on or off (the same area flag the game's toggle sets; only built stations).</summary>
    public static GeneratorResponse Switch(MongoId sessionId, StationSwitchRequest request, ProfileHelper profiles)
    {
        // (the hand switch is noted: see ManualOff)
        var response = new GeneratorResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var area = pmc == null ? null : Area(pmc, request.Area);
            var level = area == null ? 0 : Convert.ToInt32(ProHideout.Prop(area, "Level") ?? 0);
            if (area == null || level <= 0)
            {
                response.Error = "That station is not built";
                return response;
            }

            ProStations.SetActive(pmc!, request.Area, request.On);
            SetManual(pmc!, request.Area, !request.On);
            ProLog.Info("Station " + request.Area + " is now " + (request.On ? "on" : "off") + ".");
            response.Ok = true;
            response.Active = request.On;
        }
        catch (Exception e)
        {
            response.Failed("station/switch", e);
        }

        return response;
    }

    public static GeneratorResponse Toggle(MongoId sessionId, GeneratorToggleRequest request, ProfileHelper profiles, HideoutTable table)
    {
        var response = new GeneratorResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var area = pmc == null ? null : Area(pmc, GeneratorArea);
            if (area == null)
            {
                response.Error = "No generator in the hideout";
                return response;
            }

            ProStations.SetActive(pmc!, GeneratorArea, request.On);
            if (request.On)
            {
                ReenablePowered(pmc!, table);
            }

            ProLog.Info("The generator is now " + (request.On ? "on" : "off") + ".");
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("generator", e);
        }

        return response;
    }

    public static GeneratorResponse Load(MongoId sessionId, GeneratorLoadRequest request, ProfileHelper profiles, HideoutTable table)
    {
        lock (ProStations.Lock) // not while SPT's hideout update has the slots: a card put in meanwhile was lost
        {
            return LoadLocked(sessionId, request, profiles, table);
        }
    }

    private static GeneratorResponse LoadLocked(MongoId sessionId, GeneratorLoadRequest request, ProfileHelper profiles, HideoutTable table)
    {
        var response = new GeneratorResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var area = pmc == null ? null : Area(pmc, request.Area);
            if (pmc?.Inventory?.Items == null || area == null)
            {
                response.Error = "Station not found in the hideout";
                return response;
            }

            var level = ProHideout.AsInt(ProHideout.Prop(area, "Level"));
            if (request.Area == WaterArea && level < 3)
            {
                response.Error = "Filters are only used from level 3 (pure water)";
                return response;
            }

            var count = SlotCount(table, area, level, pmc, request.Area);
            var free = Enumerable.Range(0, count).FirstOrDefault(i => FirstItem(SlotAt(area, i)) == null, -1);
            if (free < 0)
            {
                response.Error = "All slots are full";
                return response;
            }

            Item? source;
            if (!string.IsNullOrEmpty(request.StashId))
            {
                source = ProHideout.StashItems(pmc).FirstOrDefault(x => x.Id.ToString() == request.StashId);
            }
            else
            {
                source = request.Items?.FirstOrDefault();
            }

            if (source == null || !Accepted(request.Area).ContainsKey(source.Template.ToString()))
            {
                response.Error = "This station does not take that item";
                return response;
            }

            var stashCount = Math.Max(1, source.Upd?.StackObjectsCount ?? 1);
            var stashFuel = source.Upd?.Resource?.Value;
            var one = OneOf(source, request.Area, !string.IsNullOrEmpty(request.StashId));
            var stays = one.Id != source.Id.ToString();

            // the slot entry
            var slots = ProHideout.Prop(area, "Slots") as IList;
            if (slots == null)
            {
                ProCraft.Set(area, "Slots", null);
                slots = ProHideout.Prop(area, "Slots") as IList;
            }

            var slot = SlotAt(area, free);
            if (slot == null)
            {
                var slotType = slots!.GetType().GetGenericArguments()[0];
                slot = Activator.CreateInstance(slotType)!;
                ProCraft.Set(slot, "LocationIndex", free);
                slots.Add(slot);
            }

            ProCraft.Set(slot, "Items", null);
            var items = (IList)ProHideout.Prop(slot, "Items")!;
            items.Clear();
            var entry = Activator.CreateInstance(items.GetType().GetGenericArguments()[0])!;
            ProCraft.Set(entry, "Id", one.Id);
            ProCraft.Set(entry, "Template", source.Template.ToString());
            ProCraft.Set(entry, "Upd", one.Upd);
            items.Add(entry);

            if (!string.IsNullOrEmpty(request.StashId) && !stays)
            {
                pmc.Inventory.Items.RemoveAll(x => x.Id.ToString() == request.StashId);
            }

            ProStations.SaveAreas(pmc);
            ProLog.Info("Loaded an item (" + FuelOf(source.Template.ToString(), one.Upd, request.Area) + ") into station " + request.Area + " slot " + free + (stays ? ", the rest stays (was x" + stashCount + ", " + stashFuel + ")" : "") + ".");
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("generator", e);
        }

        return response;
    }

    /// <summary>When the station is read: empty fuel tanks go out of their slots into the stash, used up water and air filters are thrown away as in the game (author 2026-12-12).</summary>
    public static int TakeOutEmpty(MongoId sessionId, int areaType, ProfileHelper profiles, HideoutTable table,
        IServiceProvider services, SPTarkov.Server.Core.Services.Commerce.MailSendService mail, SPTarkov.Server.Core.Models.Eft.ItemEvent.ItemEventRouterResponse output)
    {
        if (areaType != GeneratorArea && areaType != WaterArea && areaType != AirArea)
        {
            return 0;
        }

        var taken = 0;
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var area = pmc == null ? null : Area(pmc, areaType);
            var empty = new List<int>();
            foreach (var slot in (ProHideout.Prop(area, "Slots") as IEnumerable)?.Cast<object>() ?? [])
            {
                var entry = FirstItem(slot);
                var value = Number(ProHideout.Prop(ProHideout.Prop(entry, "Upd"), "Resource"), "Value");
                if (entry != null && value != null && value <= 0.0001)
                {
                    empty.Add(ProHideout.AsInt(ProHideout.Prop(slot, "LocationIndex")));
                }
            }

            if (areaType != GeneratorArea && empty.Count > 0)
            {
                foreach (var index in empty)
                {
                    (ProHideout.Prop(SlotAt(area!, index), "Items") as IList)?.Clear();
                }

                ProStations.SaveAreas(pmc!);
                ProLog.Info("TEST stations: " + empty.Count + " used up filter(s) of station " + areaType + " thrown away - ok.");
                return empty.Count;
            }

            foreach (var index in empty)
            {
                if (Unload(sessionId, new GeneratorUnloadRequest { Area = areaType, Index = index }, profiles, table, services, mail, output).Ok)
                {
                    taken++;
                }
            }

            if (taken > 0)
            {
                ProLog.Info("TEST stations: " + taken + " empty fuel tank(s) went into the stash by themselves - ok.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("taking out the empty ones", e);
        }

        return taken;
    }

    /// <summary>Takes the tank out of a slot (empty or not) and puts it into the stash, or mails it if it does not fit.</summary>
    public static GeneratorResponse Unload(MongoId sessionId, GeneratorUnloadRequest request, ProfileHelper profiles, HideoutTable table,
        IServiceProvider services, SPTarkov.Server.Core.Services.Commerce.MailSendService mail, SPTarkov.Server.Core.Models.Eft.ItemEvent.ItemEventRouterResponse output)
    {
        var response = new GeneratorResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var area = pmc == null ? null : Area(pmc, request.Area);
            var slot = area == null ? null : SlotAt(area, request.Index);
            var entry = FirstItem(slot);
            var tpl = ProHideout.Prop(entry, "Template")?.ToString();
            if (pmc == null || entry == null || tpl == null)
            {
                response.Error = "That slot is empty";
                return response;
            }

            var item = new Item
            {
                Id = new MongoId(),
                Template = new MongoId(tpl),
                Upd = ProHideout.Prop(entry, "Upd") as Upd
            };
            (ProHideout.Prop(slot, "Items") as IList)?.Clear();
            ProStations.SaveAreas(pmc);
            var where = ProStash.Put(sessionId, pmc, [item], services, mail, output);
            ProLog.Info("Took an item (" + FuelOf(tpl, item.Upd, request.Area) + ") out of station " + request.Area + " slot " + request.Index + " -> " + where + ".");
            response.Ok = where != "none";
            if (!response.Ok)
            {
                response.Error = "Could not store the item";
            }
        }
        catch (Exception e)
        {
            response.Failed("generator", e);
        }

        return response;
    }
}
