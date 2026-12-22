using System.Collections;
using System.Reflection;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Routers;

namespace Professional.Server;

public sealed class HideoutBuildRequest : IRequestData
{
    public int Area { get; set; }
    /// <summary>What the client could not pay from the carried inventory: taken from the stash on the server.</summary>
    public List<HideoutCostEntry> Take { get; set; } = [];
}

public sealed class HideoutContributeRequest : IRequestData
{
    public int Area { get; set; }
    /// <summary>What the client has already taken out of the carried inventory to hand in for this station.</summary>
    public List<HideoutCostEntry> Carried { get; set; } = [];
    /// <summary>What is taken out of the stash on the server for this station.</summary>
    public List<HideoutCostEntry> Take { get; set; } = [];
}

public sealed class HideoutCostEntry
{
    public string Tpl { get; set; } = "";
    public int Count { get; set; }
    /// <summary>How much of it lies in the stash (only filled in the list reply).</summary>
    public int Stash { get; set; }
    /// <summary>Other templates that count the same (a quest takes any of several variants, e.g. a USEC or a BEAR tag); Stash is the sum over all of them.</summary>
    public List<string> Any { get; set; } = [];
    /// <summary>Quests: how many were already handed in (or left); Count is what is still missing.</summary>
    public int Handed { get; set; }
    /// <summary>Quests: how many lie in the key ring or the map case (they have to be taken out first).</summary>
    public int Ring { get; set; }
    public int MapCase { get; set; }
}

/// <summary>A requirement of a station that is not material: another station, a skill, a trader level.</summary>
public sealed class HideoutOtherRequirement
{
    /// <summary>Area, Skill or TraderLoyalty.</summary>
    public string Kind { get; set; } = "";
    /// <summary>The station number, the skill name or the trader id.</summary>
    public string Id { get; set; } = "";
    public int Level { get; set; }
    public bool Met { get; set; }
}

public sealed class HideoutAreaInfo
{
    public int Area { get; set; }
    public int Level { get; set; }
    public bool Maxed { get; set; }
    /// <summary>The materials of this station are on the wishlist (default; the player can switch it off).</summary>
    public bool Wish { get; set; }
    /// <summary>What the next level adds (the bonuses of the next stage in the hideout table, summed per kind; unlocks with value 1).</summary>
    public List<AreaBonus> Effects { get; set; } = [];
    public List<HideoutCostEntry> Items { get; set; } = [];
    public List<HideoutOtherRequirement> Others { get; set; } = [];
}

public sealed class HideoutListResponse : ProResponse
{
    /// <summary>Skill points the server gave with this step (skill name to points); the client adds them to its own skills.</summary>
    public Dictionary<string, double> SkillPoints { get; set; } = [];
    public List<HideoutAreaInfo> Areas { get; set; } = [];
}

/// <summary>
/// Building hideout stations from inside a raid. The materials are taken from the carried inventory by
/// the client; the server checks the other requirements of the level (other stations, skills, trader
/// level) and runs its own "construction finished" step, which sets the level and its bonuses.
/// The way of raising a station is the one ZeroMenuTime uses (https://github.com/r2rka1/ZeroMenuTime, MIT).
/// </summary>
public static class ProHideout
{
    internal static object? Prop(object? target, string name)
    {
        return target?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(target);
    }

    internal static int AsInt(object? value)
    {
        return value == null ? 0 : Convert.ToInt32(value);
    }

    /// <summary>The items that lie in the stash (directly or inside a container there), not the carried equipment; what is marked "don't touch" and what lies in it is left out
    /// (crafts, fuel, builds, the needs do not use it, author 2026-12-12), <paramref name="all"/> true: those as well.</summary>
    internal static List<Item> StashItems(PmcData pmc, bool all = false)
    {
        var items = StashItemsAll(pmc);
        return all || items.Count == 0 ? items : items.Where(x => !ProDontTouch.Covered(x, _lastById!)).ToList();
    }

    [ThreadStatic] private static Dictionary<string, Item>? _lastById;

    private static List<Item> StashItemsAll(PmcData pmc)
    {
        // a copy: another request (tidy up, sort) may change the inventory at the same time (found 2026-11-26: 'Collection was modified' in the needs)
        // the copy itself can meet the change (2026-11-29, stock list: "Destination array was not long enough"): it is taken again
        var all = new List<Item>();
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                all = (pmc.Inventory?.Items ?? []).ToList();
                break;
            }
            catch (Exception e) when (attempt < 5 && e is ArgumentException or InvalidOperationException)
            {
                Thread.Sleep(10);
            }
        }

        var stash = pmc.Inventory?.Stash?.ToString();
        var byId = new Dictionary<string, Item>();
        foreach (var item in all)
        {
            byId[item.Id.ToString()] = item;
        }

        _lastById = byId;

        var result = new List<Item>();
        if (stash == null)
        {
            return result;
        }

        foreach (var item in all)
        {
            var current = item;
            for (var i = 0; i < 64 && current.ParentId != null; i++)
            {
                var parent = current.ParentId.ToString();
                if (parent == stash)
                {
                    result.Add(item);
                    break;
                }

                if (!byId.TryGetValue(parent, out var up))
                {
                    break;
                }

                current = up;
            }
        }

        return result;
    }

    /// <summary>One line about the stash for the log: how many items lie in it and the sum of their stacks.</summary>
    internal static string Snapshot(PmcData? pmc)
    {
        if (pmc?.Inventory?.Items == null)
        {
            return "stash: no profile";
        }

        var stash = StashItems(pmc);
        return "stash: " + stash.Count + " items, stacks " + stash.Sum(StackOf) + ", profile items " + pmc.Inventory.Items.Count;
    }

    internal static int StackOf(Item item)
    {
        return (int)(item.Upd?.StackObjectsCount ?? 1);
    }

    internal static int InStash(List<Item> stash, string tpl)
    {
        return stash.Where(x => x.Template.ToString() == tpl && !HoldsThings(x, stash)).Sum(StackOf);
    }

    /// <summary>
    /// A box, case, rig or bag with something stored in it. It is never used up as material: it would take its content with it (a junk box with 100 items was handed in this way on 2026-11-29).
    /// Mounted parts of a weapon and rounds in a magazine are not stored things.
    /// </summary>
    internal static bool HoldsThings(Item item, List<Item> all)
    {
        var id = item.Id.ToString();
        return all.Any(c => c.ParentId == id && c.Location != null && c.SlotId != "cartridges");
    }

    /// <summary>Takes count of tpl out of the stash; returns false (and changes nothing) if there is not enough.</summary>
    internal static bool TakeFromStash(PmcData pmc, List<Item> stash, string tpl, int count)
    {
        if (InStash(stash, tpl) < count)
        {
            return false;
        }

        var left = count;
        foreach (var item in stash.Where(x => x.Template.ToString() == tpl && !HoldsThings(x, stash)).OrderBy(StackOf).ToList())
        {
            if (left <= 0)
            {
                break;
            }

            var have = StackOf(item);
            if (have > left)
            {
                item.Upd ??= new Upd();
                item.Upd.StackObjectsCount = have - left;
                left = 0;
            }
            else
            {
                // gone, with whatever sits inside it
                var doomed = new HashSet<string> { item.Id.ToString() };
                bool grew;
                do
                {
                    grew = false;
                    foreach (var other in pmc.Inventory!.Items!)
                    {
                        if (other.ParentId != null && doomed.Contains(other.ParentId.ToString()) && doomed.Add(other.Id.ToString()))
                        {
                            grew = true;
                        }
                    }
                } while (grew);

                pmc.Inventory!.Items!.RemoveAll(x => doomed.Contains(x.Id.ToString()));
                left -= have;
            }
        }

        return true;
    }

    internal static int Paid(Dictionary<string, int> paid, string tpl)
    {
        return paid.TryGetValue(tpl, out var count) ? count : 0;
    }

    /// <summary>Everything already handed in for a station: by this add-on's own transfer and by Hideout In Progress.</summary>
    internal static Dictionary<string, int> AllPaid(PmcData pmc, object areaType)
    {
        var result = HideoutInProgressCompat.Paid(pmc, areaType);
        foreach (var pair in HideoutOwnStore.Paid(pmc, areaType))
        {
            result[pair.Key] = Paid(result, pair.Key) + pair.Value;
        }

        return result;
    }

    internal static Stage? NextStage(HideoutTable table, object areaType, int level)
    {
        var station = table.Areas.FirstOrDefault(a => Equals(a.Type, areaType));
        Stage? next = null;
        return station?.Stages != null && station.Stages.TryGetValue((level + 1).ToString(), out next) ? next : null;
    }

    internal static List<HideoutOtherRequirement> Others(PmcData pmc, IEnumerable<object>? requirements)
    {
        var result = new List<HideoutOtherRequirement>();
        var levels = (pmc.Hideout?.Areas ?? []).ToDictionary(a => ((int)a.Type).ToString(), a => a.Level ?? 0);
        foreach (var need in requirements ?? [])
        {
            var kind = Prop(need, "Type")?.ToString() ?? "";
            if (kind.Equals("Area", StringComparison.OrdinalIgnoreCase))
            {
                var area = AsInt(Prop(need, "AreaType"));
                var wanted = AsInt(Prop(need, "RequiredLevel"));
                levels.TryGetValue(area.ToString(), out var have);
                result.Add(new HideoutOtherRequirement { Kind = "Area", Id = area.ToString(), Level = wanted, Met = have >= wanted });
            }
            else if (ProRules.SkillLevelRequired && kind.Equals("Skill", StringComparison.OrdinalIgnoreCase))
            {
                var name = Prop(need, "SkillName")?.ToString() ?? "";
                var wanted = AsInt(Prop(need, "SkillLevel"));
                var skill = pmc.Skills?.Common?.FirstOrDefault(s => s.Id.ToString() == name);
                var have = (int)((skill?.Progress ?? 0) / 100);
                result.Add(new HideoutOtherRequirement { Kind = "Skill", Id = name, Level = wanted, Met = have >= wanted });
            }
            else if (ProRules.TraderLevelRequired && kind.Equals("TraderLoyalty", StringComparison.OrdinalIgnoreCase))
            {
                var trader = Prop(need, "TraderId")?.ToString() ?? "";
                var wanted = AsInt(Prop(need, "LoyaltyLevel"));
                var have = 0;
                if (pmc.TradersInfo != null && pmc.TradersInfo.TryGetValue(new MongoId(trader), out var info))
                {
                    have = info.LoyaltyLevel ?? 0;
                }

                result.Add(new HideoutOtherRequirement { Kind = "TraderLoyalty", Id = trader, Level = wanted, Met = have >= wanted });
            }
        }

        return result;
    }

    public static HideoutListResponse List(MongoId sessionId, ProfileHelper profiles, HideoutTable table)
    {
        var response = new HideoutListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Hideout?.Areas == null)
            {
                response.Error = "No hideout in the profile";
                return response;
            }

            var stash = StashItems(pmc);
            ProLog.Trace("hideout/list " + Snapshot(pmc));
            var onStations = ProWishStation.On(pmc);
            foreach (var area in pmc.Hideout.Areas)
            {
                var level = area.Level ?? 0;
                var info = new HideoutAreaInfo { Area = (int)area.Type, Level = level, Wish = onStations.Contains((int)area.Type) };
                var next = NextStage(table, area.Type, level);
                if (next == null)
                {
                    info.Maxed = true;
                }
                else
                {
                    var paid = AllPaid(pmc, area.Type);
                    info.Items = (next.Requirements ?? [])
                        .Where(r => string.Equals(r.Type, "Item", StringComparison.OrdinalIgnoreCase))
                        .Select(r => new HideoutCostEntry { Tpl = r.TemplateId.ToString(), Count = Math.Max(0, (r.Count ?? 0) - Paid(paid, r.TemplateId.ToString())), Stash = InStash(stash, r.TemplateId.ToString()) })
                        .Where(x => x.Count > 0)
                        .ToList();
                    info.Others = Others(pmc, next.Requirements);
                    var effects = new Dictionary<string, AreaBonus>();
                    foreach (var bonus in Prop(next, "Bonuses") as IEnumerable ?? Array.Empty<object>())
                    {
                        var kind = Prop(bonus, "Type")?.ToString() ?? "";
                        var value = Convert.ToDouble(Prop(bonus, "Value") ?? 0d);
                        var unlock = kind.StartsWith("Unlock", StringComparison.Ordinal);
                        if (kind.Length == 0 || kind == "TextBonus" || (!unlock && Math.Abs(value) < 1e-9))
                        {
                            continue;
                        }

                        var skill = Prop(bonus, "SkillType")?.ToString();
                        var key = kind + "/" + skill;
                        if (!effects.TryGetValue(key, out var sum))
                        {
                            effects[key] = sum = new AreaBonus { Type = kind, Skill = string.IsNullOrEmpty(skill) ? null : skill };
                        }

                        sum.Value += unlock ? 1d : value;
                    }

                    info.Effects = effects.Values.ToList();
                }

                response.Areas.Add(info);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("hideout", e);
        }

        return response;
    }

    /// <summary>
    /// Hands in materials for a station ahead of time. The client has taken them out of the carried inventory; they are written to the
    /// add-on's own file and count as paid for the next level (in the list and when building).
    /// </summary>
    public static HideoutListResponse Contribute(MongoId sessionId, HideoutContributeRequest request, ProfileHelper profiles, HideoutTable table)
    {
        var response = new HideoutListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var area = pmc?.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == request.Area);
            if (pmc == null || area == null)
            {
                response.Error = "No station numbered " + request.Area;
                return response;
            }

            var next = NextStage(table, area.Type, area.Level ?? 0);
            if (next == null)
            {
                response.Error = "Already at its highest level";
                return response;
            }

            var paid = AllPaid(pmc, area.Type);
            var give = new Dictionary<string, (int Carried, int Stash)>();
            foreach (var t in (request.Carried ?? []).Where(t => t.Count > 0))
            {
                give[t.Tpl] = (t.Count, 0);
            }

            foreach (var t in (request.Take ?? []).Where(t => t.Count > 0))
            {
                give[t.Tpl] = (give.TryGetValue(t.Tpl, out var g) ? g.Carried : 0, t.Count);
            }

            var stash = StashItems(pmc);
            foreach (var (tpl, part) in give)
            {
                if (tpl is "5449016a4bdc2d6f028b456f" or "5696686a4bdc2da3298b456a" or "569668774bdc2da2298b4568")
                {
                    response.Error = "Money is only spent when the level is built";
                    return response;
                }

                var need = (next.Requirements ?? []).Where(r => string.Equals(r.Type, "Item", StringComparison.OrdinalIgnoreCase) && r.TemplateId.ToString() == tpl).Sum(r => r.Count ?? 0);
                if (part.Carried + part.Stash > Math.Max(0, need - Paid(paid, tpl)))
                {
                    response.Error = "More of " + tpl + " than the station still needs";
                    return response;
                }

                if (part.Stash > 0 && InStash(stash, tpl) < part.Stash)
                {
                    response.Error = "Not enough of " + tpl + " in the stash";
                    return response;
                }
            }

            foreach (var (tpl, part) in give)
            {
                if (part.Stash > 0)
                {
                    TakeFromStash(pmc, stash, tpl, part.Stash);
                    stash = StashItems(pmc);
                }

                HideoutOwnStore.Add(pmc, area.Type, tpl, part.Carried + part.Stash);
                ProLog.Info("Handed in " + (part.Carried + part.Stash) + " x " + tpl + " for " + area.Type + " (" + part.Stash + " from the stash).");
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("hideout", e);
        }

        return response;
    }

    public static HideoutListResponse Build(MongoId sessionId, HideoutBuildRequest request, ProfileHelper profiles,
        HideoutTable table, HideoutController controller, EventOutputHolder outputs)
    {
        var response = new HideoutListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var area = pmc?.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == request.Area);
            if (pmc == null || area == null)
            {
                response.Error = "No station numbered " + request.Area;
                return response;
            }

            var before = area.Level ?? 0;
            var next = NextStage(table, area.Type, before);
            if (next == null)
            {
                response.Error = "Already at its highest level";
                return response;
            }

            if (Others(pmc, next.Requirements).Any(x => !x.Met))
            {
                response.Error = "Other requirements are not met";
                return response;
            }

            // what the client could not pay from the carried inventory comes out of the stash
            var paidBefore = AllPaid(pmc, area.Type);
            var stash = StashItems(pmc);
            var take = (request.Take ?? []).Where(t => t.Count > 0).ToList();
            ProLog.Trace("hideout/build area " + request.Area + " level " + before + ": from stash " + string.Join(", ", take.Select(t => t.Count + " x " + t.Tpl)) + "; " + Snapshot(pmc));
            foreach (var t in take)
            {
                var wanted = Math.Max(0, (next.Requirements ?? []).Where(r => string.Equals(r.Type, "Item", StringComparison.OrdinalIgnoreCase) && r.TemplateId.ToString() == t.Tpl).Sum(r => r.Count ?? 0) - Paid(paidBefore, t.Tpl));
                if (t.Count > wanted || InStash(stash, t.Tpl) < t.Count)
                {
                    response.Error = "Not enough of " + t.Tpl + " in the stash";
                    return response;
                }
            }

            foreach (var t in take)
            {
                TakeFromStash(pmc, stash, t.Tpl, t.Count);
                ProLog.Info("Took " + t.Count + " x " + t.Tpl + " from the stash for " + area.Type + ".");
                stash = StashItems(pmc);
            }

            ProLog.Trace("hideout/build after paying: " + Snapshot(pmc));

            // the server's own "construction finished" step: level, bonuses, a bigger stash, skill points
            var skillsBefore = ProSkills.Snapshot(pmc);
            controller.UpgradeComplete(pmc, new HideoutUpgradeCompleteRequestData
            {
                Action = "HideoutUpgradeComplete",
                AreaType = area.Type,
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            }, sessionId, outputs.GetOutput(sessionId));

            if ((area.Level ?? 0) == before)
            {
                response.Error = "The level did not change";
                return response;
            }

            response.SkillPoints = ProSkills.Delta(skillsBefore, pmc);
            ProSkillBank.Add(pmc, response.SkillPoints);
            HideoutInProgressCompat.Clear(pmc, area.Type);
            HideoutOwnStore.Clear(pmc, area.Type);
            ProLog.Info("" + area.Type + " is now level " + area.Level + ".");
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("hideout", e);
        }

        return response;
    }
}

/// <summary>
/// Compatibility with the mod Hideout In Progress (tyfon7, MIT): what it has taken from the stash for a station is remembered in its
/// own profile file and counts as paid. When that mod is installed, its numbers are read through its own helper (so its cache stays
/// right), subtracted from what a level costs here and cleared when the level is built. Without it nothing changes.
/// </summary>
internal static class HideoutInProgressCompat
{
    private static object? _helper;
    private static bool _looked;

    private static object? Helper()
    {
        if (_looked)
        {
            return _helper;
        }

        _looked = true;
        try
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                var type = assembly.GetType("HideoutInProgress.Server.StartUpgradePatch");
                var field = type?.GetField("ProfileDataHelper", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);
                var helper = field?.GetValue(null);
                if (helper != null)
                {
                    _helper = helper;
                    ProLog.Info("Hideout In Progress found: its contributions count as paid.");
                    break;
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("hideout (Hideout In Progress)", e);
        }

        return _helper;
    }

    private static IDictionary? Progresses(PmcData pmc, out object? data)
    {
        data = null;
        var helper = Helper();
        var id = ProHideout.Prop(pmc, "Id");
        if (helper == null || id == null)
        {
            return null;
        }

        data = helper.GetType().GetMethod("GetProfileData")?.Invoke(helper, [id]);
        return ProHideout.Prop(data, "AreaProgresses") as IDictionary;
    }

    /// <summary>How much of each material the other mod already took for this station (template id to count).</summary>
    internal static Dictionary<string, int> Paid(PmcData pmc, object areaType)
    {
        var result = new Dictionary<string, int>();
        try
        {
            var progresses = Progresses(pmc, out _);
            if (progresses != null && progresses.Contains(areaType) && progresses[areaType] is IEnumerable<KeyValuePair<string, int>> list)
            {
                foreach (var pair in list)
                {
                    result[pair.Key] = pair.Value;
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("hideout (Hideout In Progress)", e);
        }

        return result;
    }

    /// <summary>The station was built: its contributions are used up.</summary>
    internal static void Clear(PmcData pmc, object areaType)
    {
        try
        {
            var progresses = Progresses(pmc, out _);
            if (progresses != null && progresses.Contains(areaType))
            {
                progresses.Remove(areaType);
                var helper = Helper();
                helper?.GetType().GetMethod("SaveProfileData")?.Invoke(helper, [ProHideout.Prop(pmc, "Id")]);
                ProLog.Info("Hideout In Progress: contributions for " + areaType + " cleared.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("hideout (Hideout In Progress)", e);
        }
    }
}

/// <summary>
/// The add-on's own memory of materials handed in ahead of time for a station: one small file per profile in the mod folder
/// (hideout-progress/&lt;profile id&gt;.json, station number to template id to count).
/// </summary>
internal static class HideoutOwnStore
{
    private static readonly object Lock = new();
    private static readonly Dictionary<string, Dictionary<string, Dictionary<string, int>>> Cache = new();

    private static string FileOf(PmcData pmc)
    {
        var id = ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown";
        return System.IO.Path.Combine(ProLog.Folder, "hideout-progress", id + ".json");
    }

    private static Dictionary<string, Dictionary<string, int>> Data(PmcData pmc)
    {
        var file = FileOf(pmc);
        if (Cache.TryGetValue(file, out var data))
        {
            return data;
        }

        data = new Dictionary<string, Dictionary<string, int>>();
        try
        {
            if (File.Exists(file))
            {
                data = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, int>>>(File.ReadAllText(file)) ?? data;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("hideout (own progress file)", e);
        }

        Cache[file] = data;
        return data;
    }

    private static void Save(PmcData pmc)
    {
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(Data(pmc)));
    }

    internal static Dictionary<string, int> Paid(PmcData pmc, object areaType)
    {
        lock (Lock)
        {
            var key = ((int)areaType).ToString();
            return Data(pmc).TryGetValue(key, out var list) ? new Dictionary<string, int>(list) : new Dictionary<string, int>();
        }
    }

    internal static void Add(PmcData pmc, object areaType, string tpl, int count)
    {
        lock (Lock)
        {
            var key = ((int)areaType).ToString();
            var data = Data(pmc);
            if (!data.TryGetValue(key, out var list))
            {
                list = new Dictionary<string, int>();
                data[key] = list;
            }

            list[tpl] = (list.TryGetValue(tpl, out var have) ? have : 0) + count;
            Save(pmc);
        }
    }

    /// <summary>Everything handed in ahead of time (a copy): station number to template id to count (the transfer exports it).</summary>
    internal static Dictionary<string, Dictionary<string, int>> All(PmcData pmc)
    {
        lock (Lock)
        {
            return Data(pmc).ToDictionary(e => e.Key, e => new Dictionary<string, int>(e.Value));
        }
    }

    /// <summary>Replaces everything handed in ahead of time (the transfer imports it).</summary>
    internal static void Replace(PmcData pmc, Dictionary<string, Dictionary<string, int>> paid)
    {
        lock (Lock)
        {
            var data = Data(pmc);
            data.Clear();
            foreach (var (area, list) in paid.Where(e => e.Value.Count > 0))
            {
                data[area] = new Dictionary<string, int>(list);
            }

            Save(pmc);
        }
    }

    internal static void Clear(PmcData pmc, object areaType)
    {
        lock (Lock)
        {
            if (Data(pmc).Remove(((int)areaType).ToString()))
            {
                Save(pmc);
                ProLog.Info("Handed-in materials for " + areaType + " used up.");
            }
        }
    }
}
