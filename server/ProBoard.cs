using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Services.InRaid;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class BoardOffer
{
    /// <summary>kill, high (hand in an item of high value) or low (hand in an item of low value).</summary>
    public string Kind { get; set; } = "kill";
    /// <summary>usec, bear or scav (kill quests).</summary>
    public string Target { get; set; } = "";
    public int Count { get; set; } = 1;
    /// <summary>The item of a barter quest.</summary>
    public string Tpl { get; set; } = "";
    public long Reward { get; set; }
    /// <summary>A boss quest: the map the boss is hunted on (raid name) and the currency of the pay (template of roubles, dollars or euros).</summary>
    public string Map { get; set; } = "";
    public string Currency { get; set; } = "";
}

public sealed class BoardSlot
{
    public string Trader { get; set; } = "";
    public int Index { get; set; }
    public List<BoardOffer> Offers { get; set; } = [];
    /// <summary>The offer the player took (null = none yet); it cannot be given back.</summary>
    public BoardOffer? Active { get; set; }
    public int Progress { get; set; }
    /// <summary>The kills are done; the reward is sent the next time the board is asked for.</summary>
    public bool Done { get; set; }
    /// <summary>Raid hours at which the slot gets new offers after a quest was done (0 = now).</summary>
    public double ReadyAt { get; set; }
}

public sealed class BoardData
{
    public List<BoardSlot> Slots { get; set; } = [];
}

public sealed class BoardRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Trader { get; set; } = "";
    public int Index { get; set; }
    /// <summary>The offer of the slot the player takes (accept).</summary>
    public int Offer { get; set; }
    /// <summary>A kill in the raid (route kill): the role and the side of the victim.</summary>
    public string Role { get; set; } = "";
    public string Side { get; set; } = "";
    /// <summary>A hand-in (route turnin): "carried" (the client took the item out of the inventory at a trader) or "rent" (out of the rented stash of the trader named in Stash).</summary>
    public string Source { get; set; } = "";
    public string Stash { get; set; } = "";
}

public sealed class BoardResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public int Intelligence { get; set; }
    /// <summary>The raid time of the profile in hours (the slots' ReadyAt is on the same clock).</summary>
    public double Hours { get; set; }
    public List<BoardSlot> Slots { get; set; } = [];
}

/// <summary>
/// The black board (author 2026-11-27): the repeatable quests of the game are off, this is the own version. Each known trader of the game (no mod traders) has 2 quests plus 1 for each level of the
/// skill Intelligence. The first quest of a trader is always a kill quest (2 to 5 kills of USEC, BEAR or Scavs); from the second one the player picks: a kill quest, a barter quest for an item of high
/// value or one of low value. Reward: 20000 to 25000 roubles per kill, or the price of the item times five. A quest cannot be given back. The kills of a raid count at its end; the reward comes by
/// message of the trader the next time the board is asked for.
/// </summary>
public static class ProBoard
{
    private static readonly object Gate = new();
    private static readonly Random Dice = new();
    private const string Roubles = "5449016a4bdc2d6f028b456f";
    private const string BarterBase = "5448eb774bdc2d0a728b4567";

    // the traders of the game with quests: Prapor, Therapist, Skier, Peacekeeper, Mechanic, Ragman, Jaeger
    private static readonly HashSet<string> GameTraders =
    [
        "54cb50c76803fa8b248b4571", "54cb57776803fa99248b456e", "58330581ace78e27b8b10cee", "5935c25fb3acc3127c3d8cd9",
        "5a7c2eca46aef81a7ca2145d", "5ac3b934156ae10c4430e83c", "5c0647fdd443bc2504c2d371",
    ];

    private static IServiceProvider? _svc;
    private static bool _icMax;
    private const int BossSlot = 100;
    /// <summary>The most quests that can be taken at the same time, in all, fixed (author 2026-11-28).</summary>
    private const int MaxTaken = 15;
    private const string Dollars = "5696686a4bdc2d3d1d8b4569";
    private const string Euros = "569668774bdc2dda2d8b4568";
    /// <summary>After a quest is done the slot waits this many hours of raid time for new offers (author 2026-11-28, against farming).</summary>
    private const double CooldownHours = 24;
    private const int BossLoyalty = 4; // the loyalty level of the trader (author 2026-11-27)
    private const double BossPayRoubles = 500000;
    private static Dictionary<string, List<string>>? _bosses;
    private static readonly Dictionary<string, double> Prices = new();
    private static List<string>? _high;
    private static List<string>? _low;

    private static string FileOf(PmcData pmc) => System.IO.Path.Combine(ProLog.Folder, "board", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    private static BoardData Load(PmcData pmc)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<BoardData>(File.ReadAllText(file)) ?? new BoardData();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("board read", e);
        }

        return new BoardData();
    }

    private static void Save(PmcData pmc, BoardData data)
    {
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(data));
    }

    private static int Intelligence(PmcData pmc)
    {
        var skill = pmc.Skills?.Common?.FirstOrDefault(s => s.Id.ToString() == "Intelligence");
        return (int)((skill?.Progress ?? 0) / 100);
    }

    private static BoardOffer NewKill()
    {
        var perKill = Dice.Next(40, 51) * 500; // 20000 to 25000
        var count = Dice.Next(2, 6);
        var target = new[] { "usec", "bear", "scav" }[Dice.Next(3)];
        return new BoardOffer { Kind = "kill", Target = target, Count = count, Reward = (long)count * perKill };
    }

    private static BoardOffer? NewBarter(string kind, IServiceProvider services)
    {
        EnsurePool(services);
        var pool = kind == "high" ? _high : _low;
        if (pool == null || pool.Count == 0)
        {
            return null;
        }

        var tpl = pool[Dice.Next(pool.Count)];
        var price = Prices.TryGetValue(tpl, out var known) ? known : Price(services, tpl);
        return new BoardOffer { Kind = kind, Tpl = tpl, Count = 1, Reward = (long)Math.Round(price * 5) };
    }

    private static dynamic? Service(IServiceProvider services, string name)
    {
        var type = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == name && t.IsClass);
        return type == null ? null : services.GetService(type);
    }

    private static double Price(IServiceProvider services, string tpl)
    {
        try
        {
            dynamic? handbook = Service(services, "HandbookHelper");
            return handbook == null ? 0d : Convert.ToDouble(handbook.GetTemplatePrice(new MongoId(tpl)));
        }
        catch (Exception)
        {
            return 0d;
        }
    }

    // the barter items by price: low = the cheaper 40 percent, high = the dearest 20 percent
    private static void EnsurePool(IServiceProvider services)
    {
        if (_high != null && _low != null)
        {
            return;
        }

        try
        {
            dynamic? itemHelper = Service(services, "ItemHelper");
            dynamic? handbook = Service(services, "HandbookHelper");
            var dbType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "DatabaseService" && t.IsClass);
            dynamic? database = dbType == null ? null : services.GetService(dbType);
            if (itemHelper == null || handbook == null)
            {
                return;
            }

            var priced = new List<(string Tpl, double Price)>();
            foreach (dynamic item in itemHelper.GetItemsClone())
            {
                try
                {
                    var id = (MongoId)item.Id;
                    if (!(bool)itemHelper.IsOfBaseclass(id, new MongoId(BarterBase)))
                    {
                        continue;
                    }

                    if ((bool?)item.Properties?.QuestItem == true)
                    {
                        continue;
                    }

                    var price = Convert.ToDouble(handbook.GetTemplatePrice(id));
                    if (price > 0)
                    {
                        Prices[id.ToString()] = price;
                        priced.Add((id.ToString(), price));
                    }
                }
                catch (Exception)
                {
                    // an item without the data is left out
                }
            }

            // what a trader sells is no job (author 2026-11-28): it could be bought and handed in for five times the price
            var sold = new HashSet<string>();
            try
            {
                dynamic? traders = database?.GetTraders();
                foreach (dynamic trader in traders?.Values ?? new List<object>())
                {
                    foreach (dynamic assortItem in trader?.Assort?.Items ?? new List<object>())
                    {
                        sold.Add(((MongoId)assortItem.Template).ToString());
                    }
                }
            }
            catch (Exception e)
            {
                ProLog.Error("board sold items", e);
            }

            priced = priced.Where(p => !sold.Contains(p.Tpl)).OrderBy(p => p.Price).ToList();
            var low = Math.Max(1, priced.Count * 4 / 10);
            var high = Math.Max(1, priced.Count / 5);
            _low = priced.Take(low).Select(p => p.Tpl).ToList();
            _high = priced.Skip(priced.Count - high).Select(p => p.Tpl).ToList();
            ProLog.Info("Board: " + priced.Count + " barter items priced, " + _low.Count + " cheap and " + _high.Count + " dear ones for the quests.");
        }
        catch (Exception e)
        {
            ProLog.Error("board pool", e);
        }
    }

    // the bosses that spawn on each map (the locations of the database: boss spawns with a chance above 0)
    private static Dictionary<string, List<string>> Bosses()
    {
        if (_bosses != null)
        {
            return _bosses;
        }

        var result = new Dictionary<string, List<string>>();
        try
        {
            var table = Professional.Server.Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Models.Spt.Tables.LocationTable>();
            foreach (var raid in new[] { Professional.Shared.Enums.RaidLocation.GroundZero, Professional.Shared.Enums.RaidLocation.Streets, Professional.Shared.Enums.RaidLocation.Woods, Professional.Shared.Enums.RaidLocation.Customs, Professional.Shared.Enums.RaidLocation.Interchange, Professional.Shared.Enums.RaidLocation.Lighthouse, Professional.Shared.Enums.RaidLocation.Reserve, Professional.Shared.Enums.RaidLocation.Shoreline })
            {
                var location = Professional.Server.Core.Services.ExfilService.LocationOfRaid(table, raid);
                var roles = (location?.Base?.BossLocationSpawn ?? [])
                    .Where(s => (s.BossChance ?? 0) > 0 && (s.BossName ?? "").StartsWith("boss", StringComparison.OrdinalIgnoreCase) && !(s.BossName ?? "").Equals("bossTest", StringComparison.OrdinalIgnoreCase))
                    .Select(s => s.BossName!).Distinct().ToList();
                if (roles.Count > 0)
                {
                    result[raid.ToString()] = roles;
                }
            }

            ProLog.Info("Board: bosses per map: " + string.Join(", ", result.Select(r => r.Key + " " + string.Join("/", r.Value))));
        }
        catch (Exception e)
        {
            ProLog.Error("board bosses", e);
        }

        _bosses = result;
        return result;
    }

    // the boss quest of a trader with standing 4: 500000 roubles, or the same value in dollars or euros; with the Intelligence Center on its top level the player picks the map (and its boss), else one is rolled
    private static List<BoardOffer> BossOffers(IServiceProvider services, bool pick)
    {
        var pairs = Bosses().SelectMany(m => m.Value.Select(b => (Map: m.Key, Boss: b))).ToList();
        var offers = new List<BoardOffer>();
        if (pairs.Count == 0)
        {
            return offers;
        }

        var chosen = pick ? pairs : [pairs[Dice.Next(pairs.Count)]];
        var currency = new[] { Roubles, Dollars, Euros }[Dice.Next(3)];
        foreach (var pair in chosen)
        {
            var price = currency == Roubles ? 1d : Math.Max(1d, Prices.TryGetValue(currency, out var known) ? known : Price(services, currency));
            offers.Add(new BoardOffer { Kind = "boss", Target = pair.Boss, Map = pair.Map, Count = 1, Currency = currency, Reward = (long)Math.Round(BossPayRoubles / price) });
        }

        return offers;
    }

    private static List<BoardOffer> NewOffers(int index, IServiceProvider services)
    {
        if (index == BossSlot)
        {
            return BossOffers(services, _icMax);
        }

        var offers = new List<BoardOffer> { NewKill() };
        if (index > 0)
        {
            var high = NewBarter("high", services);
            var low = NewBarter("low", services);
            if (high != null)
            {
                offers.Add(high);
            }

            if (low != null)
            {
                offers.Add(low);
            }
        }

        return offers;
    }

    /// <summary>The board as the player sees it: every known trader of the game with his quests. Finished kill quests are paid first.</summary>
    public static BoardResponse List(MongoId sessionId, ProfileHelper profiles, JsonUtil json, IServiceProvider services, MailSendService mail)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return new BoardResponse { Error = "No profile" };
            }

            _svc = services;
            lock (Gate)
            {
                var data = Load(pmc);
                var intelligence = Intelligence(pmc);
                var slots = 2 + intelligence;
                var known = ProDiscovery.KnownTraders(pmc, json).Where(t => GameTraders.Contains(t)).ToList();
                foreach (var trader in known)
                {
                    for (var i = 0; i < slots; i++)
                    {
                        if (!data.Slots.Any(s => s.Trader == trader && s.Index == i))
                        {
                            data.Slots.Add(new BoardSlot { Trader = trader, Index = i, Offers = NewOffers(i, services) });
                        }
                    }
                }

                // loyalty level 4 with a trader: one more quest, a boss (author 2026-11-27); the Intelligence Center on its top level lets the player pick the map
                _icMax = (pmc.Hideout?.Areas?.FirstOrDefault(a => a.Type.ToString() == "IntelligenceCenter")?.Level ?? 0) >= 3;
                var bossTraders = known.Where(t => pmc.TradersInfo != null && pmc.TradersInfo.TryGetValue(new MongoId(t), out var info) && (info.LoyaltyLevel ?? 0) >= BossLoyalty).ToList();
                foreach (var trader in bossTraders)
                {
                    var boss = data.Slots.FirstOrDefault(s => s.Trader == trader && s.Index == BossSlot);
                    if (boss == null)
                    {
                        data.Slots.Add(new BoardSlot { Trader = trader, Index = BossSlot, Offers = BossOffers(services, _icMax) });
                    }
                    else if (boss.Active == null && boss.Offers.Count > 0 && (_icMax ? boss.Offers.Count <= 1 : boss.Offers.Count != 1))
                    {
                        boss.Offers = BossOffers(services, _icMax); // the Intelligence Center changed: pick or roll
                    }
                }

                PayDone(sessionId, data, mail);
                // a slot whose wait is over gets new offers
                var now = ProPersistentLoot.Hours(sessionId.ToString());
                foreach (var waiting in data.Slots.Where(s => s.Active == null && s.Offers.Count == 0 && s.ReadyAt <= now))
                {
                    waiting.Offers = NewOffers(waiting.Index, services);
                    waiting.ReadyAt = 0;
                }

                Save(pmc, data);
                return new BoardResponse
                {
                    Ok = true,
                    Hours = now,
                    Intelligence = intelligence,
                    Slots = data.Slots.Where(s => known.Contains(s.Trader) && (s.Index < slots || (s.Index == BossSlot && bossTraders.Contains(s.Trader))))
                        .OrderBy(s => s.Trader).ThenBy(s => s.Index).ToList(),
                };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("board list", e);
            return new BoardResponse { Error = e.Message };
        }
    }

    /// <summary>A kill in the raid, live (author 2026-11-27): counted at once; a quest that is done is paid at once.</summary>
    public static BoardResponse Kill(MongoId sessionId, BoardRequest request, ProfileHelper profiles, IServiceProvider services, MailSendService mail)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return new BoardResponse { Error = "No profile" };
            }

            _svc = services;
            CountKills(pmc, [new Victim { Role = request.Role, Side = request.Side }]);
            lock (Gate)
            {
                var data = Load(pmc);
                if (data.Slots.Any(s => s.Done))
                {
                    PayDone(sessionId, data, mail);
                    Save(pmc, data);
                }
            }

            return new BoardResponse { Ok = true };
        }
        catch (Exception e)
        {
            ProLog.Error("board kill", e);
            return new BoardResponse { Error = e.Message };
        }
    }

    public static BoardResponse Accept(MongoId sessionId, BoardRequest request, ProfileHelper profiles)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return new BoardResponse { Error = "No profile" };
            }

            lock (Gate)
            {
                var data = Load(pmc);
                var slot = data.Slots.FirstOrDefault(s => s.Trader == request.Trader && s.Index == request.Index);
                if (slot == null || slot.Active != null || request.Offer < 0 || request.Offer >= slot.Offers.Count)
                {
                    return new BoardResponse { Error = "This quest cannot be taken." };
                }

                if (data.Slots.Count(s => s.Active != null) >= MaxTaken)
                {
                    return new BoardResponse { Error = "You carry " + MaxTaken + " quests already, the most there can be. Hand one in first." };
                }

                slot.Active = slot.Offers[request.Offer];
                slot.Progress = 0;
                Save(pmc, data);
                ProLog.Info("TEST board: quest taken from " + slot.Trader + " (" + slot.Active.Kind + (slot.Active.Kind == "kill" ? ", " + slot.Active.Count + " " + slot.Active.Target : slot.Active.Kind == "boss" ? ", " + slot.Active.Target + " on " + slot.Active.Map : ", " + slot.Active.Tpl) + ", reward " + slot.Active.Reward + ") - ok.");
                return new BoardResponse { Ok = true, Message = "Quest taken." };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("board accept", e);
            return new BoardResponse { Error = e.Message };
        }
    }

    /// <summary>Hands in the item of a barter quest from the stash; the reward is sent at once.</summary>
    public static BoardResponse TurnIn(MongoId sessionId, BoardRequest request, ProfileHelper profiles, IServiceProvider services, MailSendService mail, JsonUtil json)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return new BoardResponse { Error = "No profile" };
            }

            _svc = services;
            lock (Gate)
            {
                var data = Load(pmc);
                var slot = data.Slots.FirstOrDefault(s => s.Trader == request.Trader && s.Index == request.Index);
                if (slot?.Active == null || slot.Active.Kind == "kill")
                {
                    return new BoardResponse { Error = "There is nothing to hand in for this quest." };
                }

                // only from the inventory at a trader (the client took it out) or from the rented stash of a trader (author 2026-11-28); never straight from the stash of the hideout
                if (request.Source == "rent")
                {
                    if (!ProRentStash.TakeItems(pmc, request.Stash, slot.Active.Tpl, slot.Active.Count, json))
                    {
                        return new BoardResponse { Error = "The item is not in the stash of this trader." };
                    }
                }
                else if (request.Source != "carried")
                {
                    return new BoardResponse { Error = "Hand it in from your inventory at a trader, or at the stash of a trader." };
                }

                Complete(sessionId, data, slot, mail);
                Save(pmc, data);
                ProLog.Info("TEST board: barter quest of " + slot.Trader + " handed in - ok.");
                return new BoardResponse { Ok = true, Message = "Handed in. The reward is in your messages." };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("board turnin", e);
            return new BoardResponse { Error = e.Message };
        }
    }

    // the quest is paid and the slot gets new offers
    private static void Complete(MongoId sessionId, BoardData data, BoardSlot slot, MailSendService mail)
    {
        var reward = slot.Active?.Reward ?? 0;
        if (reward > 0)
        {
            var parcels = new List<Item>();
            var currency = string.IsNullOrEmpty(slot.Active?.Currency) ? Roubles : slot.Active!.Currency;
            for (var left = reward; left > 0;)
            {
                var chunk = Math.Min(left, 500000L);
                parcels.Add(new Item { Id = new MongoId(), Template = new MongoId(currency), Upd = new Upd { StackObjectsCount = chunk } });
                left -= chunk;
            }

            mail.SendDirectNpcMessageToPlayer(sessionId, slot.Trader, SPTarkov.Server.Core.Models.Enums.MessageType.MessageWithItems,
                "Job done. Here is your pay.", parcels, ProMailKeep.Seconds(sessionId));
        }

        // the standing with the trader grows with the job (author 2026-11-27): 0.01 per kill, 0.03 for a barter quest
        try
        {
            dynamic? traders = _svc == null ? null : Service(_svc, "TraderHelper");
            var standing = slot.Active?.Kind == "kill" ? 0.01 * (slot.Active?.Count ?? 1) : slot.Active?.Kind == "boss" ? 0.05 : 0.03;
            traders?.AddStandingToTrader(sessionId, new MongoId(slot.Trader), standing);
            ProLog.Info("TEST board: standing with " + slot.Trader + " +" + standing.ToString("0.00") + " - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("board standing", e);
        }

        slot.Active = null;
        slot.Progress = 0;
        slot.Done = false;
        slot.Offers = [];
        slot.ReadyAt = ProPersistentLoot.Hours(sessionId.ToString()) + CooldownHours;
    }

    private static void PayDone(MongoId sessionId, BoardData data, MailSendService mail)
    {
        foreach (var slot in data.Slots.Where(s => s.Done && s.Active != null).ToList())
        {
            Complete(sessionId, data, slot, mail);
            ProLog.Info("TEST board: kill quest of " + slot.Trader + " paid - ok.");
        }
    }

    /// <summary>The kills of the raid count for the active kill quests (called at the end of the raid).</summary>
    public static void CountKills(PmcData pmc, IEnumerable<Victim>? victims)
    {
        if (victims == null)
        {
            return;
        }

        var counts = new Dictionary<string, int> { ["usec"] = 0, ["bear"] = 0, ["scav"] = 0 };
        foreach (var victim in victims)
        {
            var role = (victim.Role ?? "").ToLowerInvariant();
            var side = (victim.Side ?? "").ToLowerInvariant();
            if (role == "pmcusec" || side == "usec")
            {
                counts["usec"]++;
            }
            else if (role == "pmcbear" || side == "bear")
            {
                counts["bear"]++;
            }
            else if (role is "assault" or "marksman" or "cursedassault" or "assaultgroup" || side == "savage" && !role.StartsWith("boss") && !role.StartsWith("follower") && !role.Contains("sectant"))
            {
                counts["scav"]++;
            }
        }

        var roles = victims.Select(v => v.Role ?? "").ToList();
        if (counts.Values.Sum() == 0 && !roles.Any(r => r.StartsWith("boss", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        lock (Gate)
        {
            var data = Load(pmc);
            var changed = false;
            foreach (var slot in data.Slots.Where(s => s.Active is { Kind: "boss" } && !s.Done))
            {
                if (roles.Any(r => string.Equals(r, slot.Active!.Target, StringComparison.OrdinalIgnoreCase)))
                {
                    slot.Progress = slot.Active!.Count;
                    slot.Done = true;
                    changed = true;
                    ProLog.Info("TEST board: boss " + slot.Active.Target + " killed for " + slot.Trader + " - ok.");
                }
            }
            foreach (var slot in data.Slots.Where(s => s.Active is { Kind: "kill" } && !s.Done))
            {
                var add = counts.TryGetValue(slot.Active!.Target, out var n) ? n : 0;
                if (add > 0)
                {
                    slot.Progress += add;
                    slot.Done = slot.Progress >= slot.Active.Count;
                    changed = true;
                    ProLog.Info("TEST board: " + add + " kill(s) of " + slot.Active.Target + " counted for " + slot.Trader + " (" + Math.Min(slot.Progress, slot.Active.Count) + " of " + slot.Active.Count + ") - ok.");
                }
            }

            if (changed)
            {
                Save(pmc, data);
            }
        }
    }
}

public sealed class BoardRaidEndPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(LocationLifecycleService).GetMethod(
            "HandlePostRaidPmc",
            BindingFlags.Instance | BindingFlags.NonPublic,
            Type.DefaultBinder,
            [typeof(MongoId), typeof(SptProfile), typeof(PmcData), typeof(bool), typeof(bool), typeof(bool), typeof(EndLocalRaidRequestData), typeof(string)],
            null
        )!;
    }

    [PatchPostfix]
    public static void Postfix(SptProfile fullServerProfile, EndLocalRaidRequestData request)
    {
        try
        {
            ProBoard.CountKills(fullServerProfile.CharacterData.PmcData, request?.Results?.Profile?.Stats?.Eft?.Victims);
        }
        catch (Exception e)
        {
            ProLog.Error("board kills", e);
        }
    }
}

/// <summary>The repeatable quests of the game are off (the black board replaces them): the server offers none.</summary>
[SPTarkov.DI.Annotations.Injectable(TypePriority = SPTarkov.Server.Core.DI.OnLoadOrder.PostLoad + 200)]
public sealed class ProRepeatablesOff(SPTarkov.Server.Core.Models.Spt.Config.QuestConfig questConfig, SPTarkov.Server.Core.Models.Spt.Config.PmcChatResponseConfig chatConfig) : SPTarkov.Server.Core.DI.IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            foreach (var config in questConfig.RepeatableQuests)
            {
                config.NumQuests = 0;
            }

            ProLog.Info("Board: the repeatable quests of the game are off (" + questConfig.RepeatableQuests.Count + " kind(s) set to none).");

            // no chat messages of killed or killing PMC bots ("ENJOY MY LOOT" and the like, author 2026-11-28)
            chatConfig.Victim.ResponseChancePercent = 0;
            chatConfig.Killer.ResponseChancePercent = 0;
            ProLog.Info("Messages: the chat answers of PMC bots after kills are off.");
        }
        catch (Exception e)
        {
            ProLog.Error("board start", e);
        }

        return Task.CompletedTask;
    }
}
