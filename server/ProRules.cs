using System.Collections;
using System.Text.Json;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace Professional.Server;

/// <summary>The hideout rules, in pro.json next to the other settings (one config file for the whole mod).</summary>
public sealed class ProRulesConfig
{
    /// <summary>Hideout stations are built at once (or after BuildSeconds).</summary>
    public bool InstantBuild { get; set; } = true;
    public double BuildSeconds { get; set; }
    /// <summary>The trader loyalty levels a station level asks for are dropped.</summary>
    public bool IgnoreTraderRequirements { get; set; } = true;
    /// <summary>The levels of other stations a station level asks for are dropped.</summary>
    public bool IgnoreStationRequirements { get; set; } = true;
    /// <summary>Station numbers that stay a requirement even with IgnoreStationRequirements: 22 is the defective wall, which
    /// the gear rack, the gym and the trophy stations need before they can be built; 24 is the first weapon stand, which the second one needs.</summary>
    public List<int> KeepRequirementsFor { get; set; } = [22, 24];
    /// <summary>Crafts (not the endless ones like the bitcoin farm or the water collector) are done at once.</summary>
    public bool InstantCrafts { get; set; } = true;
    /// <summary>The time of a craft when InstantCrafts is on (endless ones excepted); 0 is truly instant.</summary>
    public double CraftSeconds { get; set; } = 10;
    /// <summary>A craft in the raid menu costs generator fuel: the original craft time times the generator's fuel use.
    /// Without enough fuel (or with the generator off) the craft is refused.</summary>
    public bool CraftsCostFuel { get; set; }
    /// <summary>Stash items whose tag (the name you give a case in the game) contains this text are left alone by "Tidy up" and by laying items
    /// into boxes: every other container of the stash (a case with a grid, no armor, rig or backpack) is a box that takes what fits (decided by the author
    /// 2026-11-24, before it was the other way round: only cases tagged "vbow" were boxes). Empty: no container is spared.</summary>
    public string KeepTag { get; set; } = "KEEP";
    /// <summary>The wishlist raises the loot chances (replaces the PityLoot mod, 2026-11-24): the spawn weight of every item on the wishlist is multiplied by this when the loot of a map is generated, for loose loot and for the containers. 1 or less: off.</summary>
    public double WishlistLootMultiplier { get; set; } = 5.0;
    /// <summary>Loot that stays (TODO 8, 2026-11-24): the loot of a map is kept per profile for <see cref="PersistentLootHours"/> hours of raid time (the game hours of the raids plus the hours slept) and loaded again
    /// instead of generating the map anew; checked at the start of a raid. Off: the loot is generated at every raid as before.</summary>
    public bool PersistentLoot { get; set; } = true;
    public double PersistentLootHours { get; set; } = 48;
    /// <summary>The bodies of dead bots stay with the kept loot (author 2026-11-24): all bodies of bots the player shot plus <see cref="PersistentCorpsesOthers"/> other bodies (the ones nearest to the player when the raid ended). Off if it costs too much performance.</summary>
    public bool PersistentCorpses { get; set; } = true;
    public int PersistentCorpsesOthers { get; set; } = 15;
    /// <summary>A body you searched and did not mark with a Loot marker is removed after this many world hours (raid time and sleep); 0 = never (author 2026-11-30).</summary>
    public int PersistentSearchedBodyHours { get; set; } = 24;
    /// <summary>Rolling loot: a room behind a door with a key gets new loot, and the door is locked again, this many world hours after it was opened (author 2026-11-30).</summary>
    public int PersistentLockedRoomHours { get; set; } = 24;
    /// <summary>All cars of a map are rolled anew (fuel) after this many world hours; 0 = never (author 2026-11-30).</summary>
    public int PersistentFuelHours { get; set; } = 36;
    /// <summary>Softcore death: after a death in a raid everything carried stays as it was, health, energy and water are full again.
    /// After a death you wake up at your hideout. Needs a server restart.</summary>
    public bool ImmersionDeath { get; set; }

    /// <summary>With the normal loss on death, the special slots and the secure container stay untouched.</summary>
    public bool KeepSpecialSlotsOnDeath { get; set; } = true;

    /// <summary>Quest hand-over objectives take any item, found in raid or not.</summary>
    public bool HandoverIgnoresFoundInRaid { get; set; } = true;
}

public sealed class RulesRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>Seconds for the pure water production; 0 uses the server data.</summary>
    public double WaterSeconds { get; set; }
    /// <summary>Seconds for one bitcoin with one graphics card; 0 uses the server data.</summary>
    public double BitcoinSeconds { get; set; }
    /// <summary>The time of every craft in percent of the original (1 to 100, the setting Craft Time Percent of the client); 0 keeps the last value.</summary>
    public double CraftPercent { get; set; }
    /// <summary>Open Barters substitute: the part of a barter paid with other items counts this much more (1 to 5); 0 keeps the last value.</summary>
    public double BarterMultiplier { get; set; }
    /// <summary>Open Barters substitute: a barter is worth at least this percentage of the handbook value of what it gives (0 to 100); negative keeps the last value.</summary>
    public double BarterMinPercent { get; set; } = -1;
    /// <summary>Hours of raid time the kept loot of a map stays (the setting Loot Stays Hours of the client); 0 uses pro.json.</summary>
    public double LootHours { get; set; }
    public double RaidTimeFactor { get; set; }
    /// <summary>The setting Rolling Loot of the client (null keeps the last value).</summary>
    public bool? RollingLoot { get; set; }
    /// <summary>The settings Loose and Container Loot Percent of the client (null keeps the last value).</summary>
    public int? LooseLootPercent { get; set; }
    public int? ContainerLootPercent { get; set; }
    /// <summary>The setting Bot Preload Percent of the client (null keeps the last value).</summary>
    public int? BotPreload { get; set; }
    /// <summary>The airdrop settings of the client (null keeps the last value).</summary>
    public int? AirdropFrequency { get; set; }
    public int? AirdropMax { get; set; }
    public int? AirdropFill { get; set; }
    public bool? NoArenaLoot { get; set; }
    /// <summary>The multiplier of the ammo stacks (setting Ammo Stack Multiplier of the client): Tidy up merges ammo up to the original stack size times this; 0 keeps the last value.</summary>
    public int AmmoStacks { get; set; }
    /// <summary>The multiplier of the barter item stacks (setting Barter Stack Multiplier of the client); Tidy up merges barter items up to this many (1 = they do not stack).</summary>
    public int BarterStacks { get; set; }
    /// <summary>The settings Food and Medical Stack Multiplier of the client (things used up in one go).</summary>
    public int FoodStacks { get; set; }
    public int MedStacks { get; set; }
    /// <summary>The setting Trader Level Required of the client: false = trader loyalty levels are no requirement of the stations (null keeps the last value).</summary>
    public bool? TraderLevelRequired { get; set; }
    /// <summary>The setting Skill Level Required of the client: false = skill levels are no requirement of the stations (null keeps the last value).</summary>
    public bool? SkillLevelRequired { get; set; }
    /// <summary>The setting Quest Wait Times of the client: true = the waiting times between quests as the game has them, false (default) = none (null keeps the last value).</summary>
    public bool? QuestWaitOriginal { get; set; }
    /// <summary>The setting Key Uses of the client: 0 = keys have no limit, 1 to 40 = that many uses, -1 = as the game has it (null keeps the last value).</summary>
    public int? KeyUses { get; set; }
    /// <summary>The setting Bot Difficulty of the client: 0 easy, 1 normal, 2 hard, 3 impossible (null keeps the last value).</summary>
    public int? BotDifficulty { get; set; }
    /// <summary>The bodies of dead bots stay (client setting Bodies Stay).</summary>
    public bool? BodiesStay { get; set; }
    /// <summary>How many bodies of others stay (client setting Other Bodies Kept).</summary>
    public int? OtherBodies { get; set; }
    /// <summary>Raid hours until a searched body goes; 0 = never (client setting Searched Body Hours).</summary>
    public int? SearchedBodyHours { get; set; }
}

public sealed class RulesResponse
{
    public bool Ok { get; set; }
    public int Water { get; set; }
    public int Bitcoin { get; set; }
}

/// <summary>Reads the config and applies the hideout rules to the server's hideout data once it is loaded.</summary>
// a late start, after the database and the other mods have loaded
[Injectable(TypePriority = 100000)]
public class ProRules(HideoutTable table) : IOnLoad
{
    private static readonly Dictionary<string, double> OriginalTimes = new();

    /// <summary>The craft times in percent of the original (author 2026-12-02: the original times again, with an immersion slider of 1 to 100 %).</summary>
    private static double _craftPercent = 100;

    private static double Scaled(double original) => Math.Max(1, Math.Round(original * _craftPercent / 100.0));
    private static ProRulesConfig? _config;

    public static ProRulesConfig Config => _config ??= Read();

    private static ProRulesConfig Read()
    {
        // parts of the mod start at the same load order as the loader of the config: whoever asks first must still get the file, not the defaults (author 2026-11-30)
        if (Professional.Server.Core.Config.ProConfig.ConfigPath.Length == 0)
        {
            Professional.Server.Core.Config.ProConfig.Initialize();
        }

        var path = Professional.Server.Core.Config.ProConfig.ConfigPath;
        var options = new JsonSerializerOptions { ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true, PropertyNameCaseInsensitive = true };
        try
        {
            var read = File.Exists(path) ? JsonSerializer.Deserialize<ProRulesConfig>(File.ReadAllText(path), options) ?? new ProRulesConfig() : new ProRulesConfig();
            ProLog.Info("TEST config: pro.json read, searched bodies " + read.PersistentSearchedBodyHours + " h, locked rooms " + read.PersistentLockedRoomHours + " h, loot stays " + read.PersistentLootHours + " h - ok.");
            return read;
        }
        catch (Exception e)
        {
            Console.WriteLine("[FireWorx-PRO] Could not read the config, using the defaults: " + e.Message);
            return new ProRulesConfig();
        }
    }

    /// <summary>The craft time the recipe had before it was set to instant.</summary>
    public static double OriginalSeconds(string recipe, double current)
    {
        return OriginalTimes.TryGetValue(recipe, out var seconds) ? seconds : current;
    }

    private static readonly Dictionary<string, double> ContinuousOriginals = new();

    /// <summary>
    /// Sets the production time of the endless recipes of the water collector (area 6) and the bitcoin farm (area 20),
    /// from the client's BepInEx settings; 0 puts the server's own value back.
    /// </summary>
    /// <summary>The ammo stack multiplier the client reported (1 until it did).</summary>
    public static int AmmoStacks { get; private set; } = 1;

    /// <summary>The barter stack multiplier the client reported (1 until it did).</summary>
    public static int BarterStacks { get; private set; } = 1;
    public static int FoodStacks { get; private set; } = 1;
    public static int MedStacks { get; private set; } = 1;

    /// <summary>Trader loyalty levels count as a requirement of hideout stations (the client's setting, on by default).</summary>
    public static bool TraderLevelRequired { get; private set; } = true;

    /// <summary>Skill levels count as a requirement of hideout stations (the client's setting, on by default).</summary>
    public static bool SkillLevelRequired { get; private set; } = true;

    /// <summary>The waiting times between quests of the game apply (the client's setting, off by default).</summary>
    public static bool QuestWaitOriginal { get; private set; }

    /// <summary>How often a key can be used (the client's setting): 0 = no limit (default), 1 to 40, -1 = as the game has it.</summary>
    public static int KeyUses { get; private set; }

    /// <summary>How well the bots fight (the client's setting): 0 easy, 1 normal (default), 2 hard, 3 impossible. Put into the waves of the raid (ProBotDifficulty).</summary>
    public static int BotDifficulty { get; private set; } = 1;

    public static RulesResponse Apply(RulesRequest request, HideoutTable hideout)
    {
        var response = new RulesResponse();
        try
        {
            ProAirdrops.Apply(request.AirdropFrequency, request.AirdropMax, request.AirdropFill);
            ProArenaLoot.Apply(request.NoArenaLoot);

            if (request.KeyUses.HasValue && request.KeyUses.Value != KeyUses)
            {
                KeyUses = request.KeyUses.Value;
                ProLog.Info("Keys: a key can now be used " + (KeyUses < 0 ? "as often as the game says" : KeyUses == 0 ? "without a limit" : KeyUses + " times") + " (setting of the client).");
                ProKeys.SetTemplates();
            }

            if (request.BotDifficulty.HasValue && request.BotDifficulty.Value != BotDifficulty)
            {
                BotDifficulty = Math.Clamp(request.BotDifficulty.Value, 0, 3);
                ProLog.Info("Bots: the difficulty is now " + ProBotDifficulty.Name(BotDifficulty) + " (setting of the client; bosses and their followers keep their own).");
            }

            // the bodies (author 2026-12-13): always kept, every one; the only setting is the clean up time (1 to 36 raid hours) after which any body and what was left lying goes
            Config.PersistentCorpses = true;
            if (request.SearchedBodyHours.HasValue && Math.Clamp(request.SearchedBodyHours.Value, 1, 36) != Config.PersistentSearchedBodyHours)
            {
                Config.PersistentSearchedBodyHours = Math.Clamp(request.SearchedBodyHours.Value, 1, 36);
                ProLog.Info("TEST bodies: every body is kept, a body (own kills too, searched or not) and what was left lying go after " + Config.PersistentSearchedBodyHours + " raid hours (setting Clean Up Hours) - ok.");
            }

            if (request.AmmoStacks >= 1)
            {
                AmmoStacks = request.AmmoStacks;
            }

            if (request.QuestWaitOriginal.HasValue && request.QuestWaitOriginal.Value != QuestWaitOriginal)
            {
                QuestWaitOriginal = request.QuestWaitOriginal.Value;
                ProLog.Info("Quests: the waiting times between quests are now " + (QuestWaitOriginal ? "as the game has them" : "none") + " (setting of the client).");
            }

            if (request.SkillLevelRequired.HasValue && request.SkillLevelRequired.Value != SkillLevelRequired)
            {
                SkillLevelRequired = request.SkillLevelRequired.Value;
                ProLog.Info("Hideout: skill levels are now " + (SkillLevelRequired ? "a requirement" : "no requirement") + " of the stations (setting of the client).");
            }

            if (request.TraderLevelRequired.HasValue && request.TraderLevelRequired.Value != TraderLevelRequired)
            {
                TraderLevelRequired = request.TraderLevelRequired.Value;
                ProLog.Info("Hideout: trader levels are now " + (TraderLevelRequired ? "a requirement" : "no requirement") + " of the stations (setting of the client).");
            }

            if (request.BarterStacks >= 1)
            {
                BarterStacks = request.BarterStacks;
            }

            if (request.FoodStacks >= 1)
            {
                FoodStacks = request.FoodStacks;
            }

            if (request.MedStacks >= 1)
            {
                MedStacks = request.MedStacks;
            }

            if (request.LooseLootPercent.HasValue && request.ContainerLootPercent.HasValue)
            {
                ProAllContainers.SetAmounts(request.LooseLootPercent.Value, request.ContainerLootPercent.Value);
            }


            ProPersistentLoot.RollingOn = true; // always (author 2026-12-13: no setting any more)

            if (request.LootHours >= 1 && Math.Abs(Config.PersistentLootHours - request.LootHours) > 0.001)
            {
                Config.PersistentLootHours = request.LootHours;
                ProLog.Info("Persistent loot: the kept loot of a map now stays " + request.LootHours + " hours (setting of the client).");
            }

            if (request.RaidTimeFactor >= 1)
            {
                ProGameClock.Factor = request.RaidTimeFactor;
            }

            if (request.BarterMultiplier >= 1)
            {
                ProTrader.BarterMultiplier = Math.Min(5, request.BarterMultiplier);
            }

            if (request.BarterMinPercent >= 0)
            {
                ProTrader.BarterMinPercent = Math.Min(100, request.BarterMinPercent);
            }

            if (request.CraftPercent >= 1 && Math.Abs(_craftPercent - Math.Min(100, request.CraftPercent)) > 0.001)
            {
                _craftPercent = Math.Min(100, request.CraftPercent);
                var all = ProHideout.Prop(ProHideout.Prop(hideout, "Production"), "Recipes") as IEnumerable;
                var changed = 0;
                foreach (var recipe in all?.Cast<object>() ?? [])
                {
                    var key = ProHideout.Prop(recipe, "Id")?.ToString();
                    if (key != null && OriginalTimes.TryGetValue(key, out var original) && !(bool)(ProHideout.Prop(recipe, "Continuous") ?? false))
                    {
                        ProCraft.Set(recipe, "ProductionTime", Scaled(original));
                        changed++;
                    }
                }

                ProLog.Info("Craft times: " + _craftPercent + " % of the original, " + changed + " recipe(s) set.");
            }

            var recipes = ProHideout.Prop(ProHideout.Prop(hideout, "Production"), "Recipes") as IEnumerable;
            foreach (var recipe in recipes?.Cast<object>() ?? [])
            {
                if (!(bool)(ProHideout.Prop(recipe, "Continuous") ?? false))
                {
                    continue;
                }

                var area = ProHideout.AsInt(ProHideout.Prop(recipe, "AreaType"));
                var wanted = area == 6 ? request.WaterSeconds : area == 20 ? request.BitcoinSeconds : -1;
                var id = ProHideout.Prop(recipe, "Id")?.ToString();
                if (wanted < 0 || id == null)
                {
                    continue;
                }

                var current = Convert.ToDouble(ProHideout.Prop(recipe, "ProductionTime") ?? 0);
                if (!ContinuousOriginals.ContainsKey(id))
                {
                    ContinuousOriginals[id] = current;
                }

                var target = wanted > 0 ? wanted : ContinuousOriginals[id];
                if (Math.Abs(target - current) > 0.001)
                {
                    ProCraft.Set(recipe, "ProductionTime", target);
                    ProLog.Info("Production time of the endless recipe " + id + " (area " + area + ") is now " + target + " s (server data: " + ContinuousOriginals[id] + " s).");
                }

                if (area == 6)
                {
                    response.Water++;
                }
                else
                {
                    response.Bitcoin++;
                }
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("rules", e);
        }

        return response;
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var config = Config;
            var stages = 0;
            var dropped = 0;
            var kept = 0;
            var crafts = 0;
            if (config.InstantBuild || config.IgnoreTraderRequirements || config.IgnoreStationRequirements)
            {
                foreach (var area in (ProHideout.Prop(table, "Areas") as IEnumerable ?? Array.Empty<object>()).Cast<object>())
                {
                    if (ProHideout.Prop(area, "Stages") is not IDictionary all)
                    {
                        continue;
                    }

                    foreach (var stage in all.Values)
                    {
                        stages++;
                        if (config.InstantBuild)
                        {
                            ProCraft.Set(stage, "ConstructionTime", config.BuildSeconds);
                        }

                        if (ProHideout.Prop(stage, "Requirements") is IList requirements)
                        {
                            for (var i = requirements.Count - 1; i >= 0; i--)
                            {
                                var kind = ProHideout.Prop(requirements[i], "Type")?.ToString() ?? "";
                                var needed = kind.Equals("Area", StringComparison.OrdinalIgnoreCase) ? ProHideout.AsInt(ProHideout.Prop(requirements[i], "AreaType")) : -1;
                                if (needed >= 0 && (config.KeepRequirementsFor ?? []).Contains(needed))
                                {
                                    kept++;
                                    continue;
                                }

                                if ((config.IgnoreTraderRequirements && kind.Equals("TraderLoyalty", StringComparison.OrdinalIgnoreCase))
                                    || (config.IgnoreStationRequirements && kind.Equals("Area", StringComparison.OrdinalIgnoreCase)))
                                {
                                    requirements.RemoveAt(i);
                                    dropped++;
                                }
                            }
                        }
                    }
                }
            }

            {
                var recipes = ProHideout.Prop(ProHideout.Prop(table, "Production"), "Recipes") as IEnumerable;
                foreach (var recipe in recipes?.Cast<object>() ?? [])
                {
                    if ((bool)(ProHideout.Prop(recipe, "Continuous") ?? false))
                    {
                        continue;
                    }

                    var id = ProHideout.Prop(recipe, "Id")?.ToString();
                    var seconds = Convert.ToDouble(ProHideout.Prop(recipe, "ProductionTime") ?? 0);
                    if (id != null && seconds > 0)
                    {
                        OriginalTimes[id] = seconds;
                        ProCraft.Set(recipe, "ProductionTime", Scaled(seconds));
                        crafts++;
                    }
                }
            }

            Console.WriteLine("[FireWorx-PRO] Hideout rules: " + stages + " station levels checked, " + dropped + " requirements dropped, " + kept + " kept (stations " + string.Join(",", config.KeepRequirementsFor ?? []) + "), "
                + crafts + " craft times noted (the original times, scaled by the setting of the client) " + (config.CraftsCostFuel ? ", crafts in the raid menu cost generator fuel." : "."));
        }
        catch (Exception e)
        {
            Console.WriteLine("[FireWorx-PRO] Hideout rules failed: " + e);
        }

        return Task.CompletedTask;
    }
}


public sealed class QuestFirPatch : SPTarkov.Reflection.Patching.AbstractPatch
{
    private static bool _logged;

    protected override System.Reflection.MethodBase GetTargetMethod() =>
        typeof(SPTarkov.Server.Core.Helpers.Quest.QuestHelper).GetMethod("GetClientQuests", [typeof(SPTarkov.Server.Core.Models.Common.MongoId)])!;

    // the waiting time of a quest after the one before it (author 2026-11-28): none unless the setting Quest Wait Times is on; the originals are kept so the setting can be switched back
    private static void ApplyWait(SPTarkov.Server.Core.Models.Common.MongoId sessionId, IEnumerable<object> quests)
    {
        var changed = 0;
        foreach (var quest in quests ?? [])
        {
            if (ProHideout.Prop(ProHideout.Prop(quest, "Conditions"), "AvailableForStart") is not System.Collections.IEnumerable list)
            {
                continue;
            }

            foreach (var condition in list)
            {
                var current = ProHideout.Prop(condition, "AvailableAfter");
                var value = current == null ? 0 : Convert.ToInt32(current);
                if (value > 0 && !OriginalWait.ContainsKey(condition))
                {
                    OriginalWait[condition] = value;
                }

                if (!OriginalWait.TryGetValue(condition, out var original))
                {
                    continue;
                }

                var wanted = ProRules.QuestWaitOriginal ? original : 0;
                if (wanted != value)
                {
                    ProCraft.Set(condition, "AvailableAfter", wanted);
                    changed++;
                }
            }
        }

        // timers that already run in the profile end at once
        if (!ProRules.QuestWaitOriginal)
        {
            var profiles = Professional.Server.Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Helpers.Profile.ProfileHelper>();
            var pmc = profiles?.GetPmcProfile(sessionId);
            foreach (var status in pmc?.Quests ?? [])
            {
                if (status.Status == SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.AvailableAfter)
                {
                    status.Status = SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.AvailableForStart;
                    status.AvailableAfter = 0;
                    changed++;
                }
            }
        }

        if (changed > 0 && !_waitLogged)
        {
            _waitLogged = true;
            ProLog.Info("TEST quest waiting times: " + changed + " waiting time(s) of quests set (" + (ProRules.QuestWaitOriginal ? "original" : "none") + ") - ok.");
        }
    }

    private static readonly Dictionary<object, int> OriginalWait = new(ReferenceEqualityComparer.Instance);
    private static bool _waitLogged;
    private static HashSet<string> _lastList = [];

    [SPTarkov.Reflection.Patching.PatchPostfix]
    public static void Postfix(object[] __args, IEnumerable<object> __result)
    {
        try
        {
            // the session id is taken from the arguments (a parameter of the struct type made the patch fail: IL Compile Error)
            var sessionId = __args != null && __args.Length > 0 && __args[0] is SPTarkov.Server.Core.Models.Common.MongoId id ? id : default;
            ApplyWait(sessionId, __result);

            // which quests the game is told about, and which are new since the last time (author 2026-11-28: new quests seem to come only after a raid; this shows when the server has them)
            var now = (__result ?? []).Select(q => ProHideout.Prop(q, "Id")?.ToString() ?? "").Where(x => x != "").ToHashSet();
            var fresh = now.Where(x => !_lastList.Contains(x)).ToList();
            ProLog.Info("TEST quest list: " + now.Count + " quest(s) sent to the game, " + (_lastList.Count == 0 ? "first list" : fresh.Count + " new since the last list" + (fresh.Count > 0 ? " (" + string.Join(", ", fresh.Take(8)) + ")" : "")) + " - ok.");
            _lastList = now;
            var changed = 0;
            foreach (var quest in __result ?? [])
            {
                var conditions = ProHideout.Prop(quest, "Conditions");
                foreach (var name in new[] { "AvailableForFinish", "AvailableForStart", "Fail" })
                {
                    if (ProHideout.Prop(conditions, name) is not System.Collections.IEnumerable list)
                    {
                        continue;
                    }

                    foreach (var condition in list)
                    {
                        if (ProHideout.Prop(condition, "ConditionType")?.ToString() is "HandoverItem" or "FindItem" && ProHideout.Prop(condition, "OnlyFoundInRaid") is true)
                        {
                            ProCraft.Set(condition, "OnlyFoundInRaid", false);
                            changed++;
                        }
                    }
                }
            }

            if (changed > 0 && !_logged)
            {
                _logged = true;
                ProLog.Info("TEST quest hand-overs: " + changed + " objective(s) of the quest list set to accept items not found in raid - ok.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("quest fir patch", e);
        }
    }
}

/// <summary>Makes the quests' "hand over" objectives accept items that were not found in raid (the stash and delivered items are not).</summary>
[Injectable(TypePriority = 100001)]
public class ProQuestRules(IServiceProvider services) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (!ProRules.Config.HandoverIgnoresFoundInRaid)
            {
                return Task.CompletedTask;
            }

            // the database service is looked up by name, so its exact namespace does not matter
            var type = typeof(SPTarkov.Server.Core.Models.Utils.IRequestData).Assembly.GetTypes().FirstOrDefault(x => x.Name == "DatabaseService" && x.IsClass);
            var database = type == null ? null : services.GetService(type);
            var changed = 0;
            if (database?.GetType().GetMethod("GetQuests", Type.EmptyTypes)?.Invoke(database, null) is IDictionary quests)
            {
                foreach (var quest in quests.Values)
                {
                    var conditions = ProHideout.Prop(quest, "Conditions");
                    foreach (var name in new[] { "AvailableForFinish", "AvailableForStart", "Fail" })
                    {
                        if (ProHideout.Prop(conditions, name) is not IEnumerable list)
                        {
                            continue;
                        }

                        foreach (var condition in list)
                        {
                            // also the finding objectives (author 2026-12-05: found in raid is switched off as a whole; the counter of "find N stims" stood still until the raid ended)
                            if (ProHideout.Prop(condition, "ConditionType")?.ToString() is "HandoverItem" or "FindItem"
                                && ProHideout.Prop(condition, "OnlyFoundInRaid") is true)
                            {
                                ProCraft.Set(condition, "OnlyFoundInRaid", false);
                                changed++;
                            }
                        }
                    }
                }
            }

            Console.WriteLine("[FireWorx-PRO] Quest hand-overs: " + changed + " objective(s) no longer need found-in-raid items.");
            // the list the client gets is made again every time: the objectives are set there too (the change in the database alone did not reach the client, GCHECK 2026-11-27)
            new QuestFirPatch().Enable();
        }
        catch (Exception e)
        {
            Console.WriteLine("[FireWorx-PRO] Could not change the quest hand-overs: " + e.Message);
        }

        return Task.CompletedTask;
    }
}
