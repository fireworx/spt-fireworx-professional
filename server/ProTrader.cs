using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class TraderListRequest : IRequestData
{
    public List<string> Traders { get; set; } = [];
}

public sealed class TraderAssortRequest : IRequestData
{
    public string Trader { get; set; } = "";
}

public sealed class TraderInfoEntry
{
    public string Id { get; set; } = "";
    public string Nickname { get; set; } = "";
    public int Level { get; set; }
    public double Standing { get; set; }
    public double SalesSum { get; set; }
    public string Currency { get; set; } = "";
    public bool Unlocked { get; set; }
}

public sealed class TraderListResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<TraderInfoEntry> Traders { get; set; } = [];
}

public sealed class TraderPrice
{
    public string Tpl { get; set; } = "";
    public double Count { get; set; }
}

public sealed class TraderOffer
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    /// <summary>The stack the trader has (0 with Unlimited).</summary>
    public int Stock { get; set; }
    public bool Unlimited { get; set; }
    public int BuyMax { get; set; }
    public int BuyDone { get; set; }
    /// <summary>The loyalty level of the trader that is needed.</summary>
    public int Level { get; set; }
    public bool Locked { get; set; }
    /// <summary>What the offer costs (money or barter items), the first way of paying.</summary>
    public List<TraderPrice> Price { get; set; } = [];
    /// <summary>The number of parts of the offer when it is a weapon or a set (the root item is the offer).</summary>
    public int Parts { get; set; }
}

public sealed class TraderAssortResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public int Level { get; set; }
    public List<TraderOffer> Offers { get; set; } = [];
}

/// <summary>
/// The traders for the TRADER tab of the PRO window (author 2026-12-02: the server is the truth, the window only shows): the traders of the zone with their level and standing, and the assortment of a trader with
/// the prices, the loyalty levels and the stock. Buying and selling follow (the server pays out of the stash, puts the goods into the stash).
/// </summary>
public static class ProTrader
{
    public static TraderListResponse List(MongoId sessionId, TraderListRequest request, ProfileHelper profiles, TraderHelper traders)
    {
        var response = new TraderListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            foreach (var id in request.Traders ?? [])
            {
                var trader = traders.GetTrader(new MongoId(id), sessionId);
                if (trader == null)
                {
                    continue;
                }

                object? info = null;
                if (pmc?.TradersInfo != null)
                {
                    pmc.TradersInfo.TryGetValue(new MongoId(id), out var found);
                    info = found;
                }

                response.Traders.Add(new TraderInfoEntry
                {
                    Id = id,
                    Nickname = ProHideout.Prop(trader, "Nickname")?.ToString() ?? "",
                    Level = ProHideout.AsInt(ProHideout.Prop(info, "LoyaltyLevel")),
                    Standing = Convert.ToDouble(ProHideout.Prop(info, "Standing") ?? 0.0),
                    SalesSum = Convert.ToDouble(ProHideout.Prop(info, "SalesSum") ?? 0.0),
                    Currency = ProHideout.Prop(trader, "Currency")?.ToString() ?? "",
                    Unlocked = (bool)(ProHideout.Prop(info, "Unlocked") ?? true),
                });
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("trader list", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    public static TraderAssortResponse Assort(MongoId sessionId, TraderAssortRequest request, ProfileHelper profiles, TraderAssortHelper assorts)
    {
        var response = new TraderAssortResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || string.IsNullOrEmpty(request.Trader))
            {
                response.Error = "No profile or trader";
                return response;
            }

            object? info = null;
            if (pmc.TradersInfo != null)
            {
                pmc.TradersInfo.TryGetValue(new MongoId(request.Trader), out var found);
                info = found;
            }

            response.Level = ProHideout.AsInt(ProHideout.Prop(info, "LoyaltyLevel"));
            var assort = assorts.GetAssort(sessionId, new MongoId(request.Trader), true);
            var items = assort.Items ?? [];
            var children = items.Where(i => i.ParentId != null && i.ParentId != "hideout").GroupBy(i => i.ParentId!).ToDictionary(g => g.Key, g => g.Count());
            foreach (var item in items.Where(i => i.ParentId == "hideout"))
            {
                var id = item.Id.ToString();
                var offer = new TraderOffer
                {
                    Id = id,
                    Tpl = item.Template.ToString(),
                    Stock = (int)(item.Upd?.StackObjectsCount ?? 0),
                    Unlimited = item.Upd?.UnlimitedCount ?? false,
                    BuyMax = (int)(item.Upd?.BuyRestrictionMax ?? 0),
                    BuyDone = (int)(item.Upd?.BuyRestrictionCurrent ?? 0),
                    Level = assort.LoyalLevelItems != null && assort.LoyalLevelItems.TryGetValue(item.Id, out var level) ? level : 1,
                    Parts = children.TryGetValue(id, out var count) ? count : 0,
                };
                offer.Locked = offer.Level > response.Level;
                if (assort.BarterScheme != null && assort.BarterScheme.TryGetValue(item.Id, out var schemes) && schemes.Count > 0)
                {
                    foreach (var requirement in schemes[0])
                    {
                        offer.Price.Add(new TraderPrice { Tpl = requirement.Template.ToString(), Count = requirement.Count ?? 0 });
                    }
                }

                response.Offers.Add(offer);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("trader assort", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    // ------------------------------------------------------------------ buying, selling and barter with substitutes

    /// <summary>The setting Barter Substitute Multiplier (1 to 5): the part of a barter that is paid with other items counts this much more.</summary>
    public static double BarterMultiplier = 1.0;

    /// <summary>The setting Barter Minimum Value (0 to 100 %): a barter is worth at least this share of the handbook value of what it gives.</summary>
    public static double BarterMinPercent = 75.0;

    private static readonly HashSet<string> Money = ["5449016a4bdc2d6f028b456f", "5696686a4bdc2da3298b456a", "569668774bdc2da2298b4568"];

    /// <summary>What the trader pays for one piece of an item: the handbook price times (100 - the buy coefficient of his level) / 100; null when he does not buy it.</summary>
    public static double? SellEach(TraderHelper traders, HandbookHelper handbook, ItemHelper items, PmcData pmc, string traderId, string tpl)
    {
        var trader = traders.GetTrader(new MongoId(traderId), null);
        if (trader == null || Money.Contains(tpl))
        {
            return null;
        }

        var price = handbook.GetTemplatePrice(new MongoId(tpl));
        if (price <= 0)
        {
            return null;
        }

        var buys = trader.ItemsBuy;
        var accepted = buys == null || buys.IdList.Contains(new MongoId(tpl)) || (buys.Category.Count > 0 && items.IsOfBaseclasses(new MongoId(tpl), buys.Category));
        if (!accepted)
        {
            return null;
        }

        var prohibited = trader.ItemsBuyProhibited;
        if (prohibited != null && (prohibited.IdList.Contains(new MongoId(tpl)) || (prohibited.Category.Count > 0 && items.IsOfBaseclasses(new MongoId(tpl), prohibited.Category))))
        {
            return null;
        }

        var level = 1;
        if (pmc.TradersInfo != null && pmc.TradersInfo.TryGetValue(new MongoId(traderId), out var info))
        {
            level = info?.LoyaltyLevel ?? 1;
        }

        var levels = trader.LoyaltyLevels ?? [];
        var coefficient = levels.Count == 0 ? 0 : levels[Math.Clamp(level - 1, 0, levels.Count - 1)].BuyPriceCoefficient ?? 0;
        return Math.Max(1, Math.Floor(price * (100 - coefficient) / 100.0));
    }

    public static TraderSellResponse Sell(MongoId sessionId, TraderSellRequest request, ProfileHelper profiles, TraderHelper traders, HandbookHelper handbook, ItemHelper items)
    {
        var response = new TraderSellResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var trader = traders.GetTrader(new MongoId(request.Trader), sessionId);
            if (pmc == null || trader == null)
            {
                response.Error = "No profile or trader";
                return response;
            }

            var currency = (trader.Currency?.GetCurrencyTpl() ?? new MongoId("5449016a4bdc2d6f028b456f")).ToString();
            double total = 0;
            foreach (var entry in request.Items ?? [])
            {
                var each = SellEach(traders, handbook, items, pmc, request.Trader, entry.Tpl);
                var accepted = each != null;
                var inRoubles = accepted ? each!.Value * entry.Count : 0;
                var priced = accepted ? handbook.FromRoubles(inRoubles, new MongoId(currency)) : 0;
                response.Prices.Add(new TraderSellPrice { Id = entry.Id ?? "", Tpl = entry.Tpl, Each = accepted ? each!.Value : 0, Total = Math.Floor(priced), Accepted = accepted });
                total += accepted ? Math.Floor(priced) : 0;
            }

            response.Total = total;
            response.Currency = currency;
            if (request.Commit && total > 0 && response.Prices.All(p => p.Accepted))
            {
                ProMail.RecordTrade(sessionId, new TradeReport { TraderId = request.Trader, Money = [new MoneyAmount { Tpl = currency, Count = total }] }, profiles, traders, handbook);
                ProLog.Info("Trader sell: " + request.Trader + " pays " + total + " (" + currency + ") for " + request.Items.Count + " kind(s) of item.");
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("trader sell", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>
    /// Is what the client pays enough for the offer? Money (or the exact barter items) as the offer asks; and, for a barter, the substitution of Open Barters (own code): the exact items of the offer count at their
    /// handbook value up to the asked quantity, what is surplus or not asked for counts at what the trader pays for it; the barter is worth at least BarterMinPercent of the handbook value of what it gives,
    /// and the part that is paid with other items counts BarterMultiplier times.
    /// </summary>
    public static (string? Problem, double ShortBy) CheckPayment(TraderOffer offer, int count, List<TraderItemRef> paid, double rewardValue, PmcData pmc, string traderId, TraderHelper traders, HandbookHelper handbook, ItemHelper items)
    {
        var problem = Check(offer, count, paid, rewardValue, pmc, traderId, traders, handbook, items, out var shortBy);
        return (problem, shortBy);
    }

    private static string? Check(TraderOffer offer, int count, List<TraderItemRef> paid, double rewardValue, PmcData pmc, string traderId, TraderHelper traders, HandbookHelper handbook, ItemHelper items, out double shortBy)
    {
        shortBy = 0;
        var required = offer.Price.Select(p => (p.Tpl, Count: p.Count * count)).ToList();
        var have = paid.GroupBy(p => p.Tpl).ToDictionary(g => g.Key, g => g.Sum(x => x.Count));
        if (required.All(r => Money.Contains(r.Tpl)))
        {
            foreach (var r in required)
            {
                if ((have.TryGetValue(r.Tpl, out var got) ? got : 0) + 0.0001 < r.Count)
                {
                    return "Not enough money paid";
                }
            }

            return null;
        }

        double exactValue = 0, requiredValue = 0, extraValue = 0;
        var used = new Dictionary<string, double>();
        foreach (var r in required)
        {
            var value = handbook.GetTemplatePrice(new MongoId(r.Tpl));
            var got = have.TryGetValue(r.Tpl, out var g) ? g : 0;
            var exact = Math.Min(got, r.Count);
            used[r.Tpl] = exact;
            exactValue += exact * value;
            requiredValue += r.Count * value;
        }

        foreach (var pair in have)
        {
            var left = pair.Value - (used.TryGetValue(pair.Key, out var u) ? u : 0); // surplus of a required item, or an item that was not asked for
            if (left <= 0)
            {
                continue;
            }

            if (Money.Contains(pair.Key))
            {
                extraValue += handbook.InRoubles(left, new MongoId(pair.Key)); // money can pay a barter too, at its face value
                continue;
            }

            var each = SellEach(traders, handbook, items, pmc, traderId, pair.Key);
            if (each == null)
            {
                return "The trader does not take " + pair.Key + " in a barter";
            }

            extraValue += left * each.Value;
        }

        var requiredTotal = Math.Max(requiredValue, BarterMinPercent / 100.0 * rewardValue * count);
        var missingValue = Math.Max(0, requiredTotal - exactValue);
        var needed = missingValue * Math.Max(1.0, BarterMultiplier);
        if (extraValue + 0.0001 >= needed)
        {
            return null;
        }

        shortBy = Math.Ceiling(needed - extraValue);
        return "The barter is short by " + shortBy + " roubles of value";
    }

    public static TraderBuyResponse Buy(MongoId sessionId, TraderBuyRequest request, ProfileHelper profiles, TraderHelper traders, TraderAssortHelper assorts, HandbookHelper handbook, ItemHelper items)
    {
        var response = new TraderBuyResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var full = profiles.GetFullProfile(sessionId);
            if (pmc == null || full == null || request.Count < 1)
            {
                response.Error = "No profile or amount";
                return response;
            }

            var listing = Assort(sessionId, new TraderAssortRequest { Trader = request.Trader }, profiles, assorts);
            var offer = listing.Ok ? listing.Offers.FirstOrDefault(o => o.Id == request.Offer) : null;
            if (offer == null)
            {
                response.Error = "The offer is not there (any more)";
                return response;
            }

            if (offer.Locked)
            {
                response.Error = "The trader needs level " + offer.Level;
                return response;
            }

            if (!offer.Unlimited && request.Count > offer.Stock)
            {
                response.Error = "The trader has only " + offer.Stock;
                return response;
            }

            if (offer.BuyMax > 0 && offer.BuyDone + request.Count > offer.BuyMax)
            {
                response.Error = "Buy limit: " + offer.BuyDone + " / " + offer.BuyMax + " are bought already";
                return response;
            }

            var live = traders.GetTraderAssortsByTraderId(new MongoId(request.Trader));
            var tree = (live?.Items ?? []).ToList();
            var root = tree.FirstOrDefault(i => i.Id.ToString() == request.Offer && i.ParentId == "hideout");
            if (live == null || root == null)
            {
                response.Error = "The offer is not in the assortment";
                return response;
            }

            var reward = tree.Where(i => IsInTree(tree, i, request.Offer)).Sum(i => handbook.GetTemplatePrice(i.Template));
            var problem = Check(offer, request.Count, request.Paid ?? [], reward, pmc, request.Trader, traders, handbook, items, out _);
            if (problem != null)
            {
                response.Error = problem;
                return response;
            }

            // the goods: the offer with everything on it, new ids, in stacks that the item allows
            var stackMax = (int)Math.Max(1, items.GetItem(root.Template).Value?.Properties?.StackMaxSize ?? 1);
            var perTree = stackMax > 1 ? Math.Min(request.Count, stackMax) : 1;
            var left = request.Count;
            while (left > 0)
            {
                var piece = stackMax > 1 ? Math.Min(left, stackMax) : 1;
                response.Goods.AddRange(CopyTree(tree, request.Offer, piece, stackMax > 1));
                left -= piece;
            }

            // the books: the stock, the limit, the sales of the trader
            if (!offer.Unlimited)
            {
                var index = live.Items!.FindIndex(i => i.Id.ToString() == request.Offer);
                var old = live.Items[index];
                live.Items[index] = old with { Upd = (old.Upd ?? new Upd()) with { StackObjectsCount = Math.Max(0, (old.Upd?.StackObjectsCount ?? 0) - request.Count) } };
            }

            if (offer.BuyMax > 0)
            {
                if (full.TraderPurchases == null)
                {
                    full.TraderPurchases = new Dictionary<MongoId, Dictionary<MongoId, TraderPurchaseData>?>();
                }
                if (!full.TraderPurchases.TryGetValue(new MongoId(request.Trader), out var perTrader) || perTrader == null)
                {
                    perTrader = full.TraderPurchases[new MongoId(request.Trader)] = new Dictionary<MongoId, TraderPurchaseData>();
                }

                perTrader.TryGetValue(new MongoId(request.Offer), out var before);
                perTrader[new MongoId(request.Offer)] = new TraderPurchaseData { PurchaseCount = (before?.PurchaseCount ?? 0) + request.Count, PurchaseTimestamp = before?.PurchaseTimestamp ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds() };
            }

            var paidMoney = (request.Paid ?? []).Where(p => Money.Contains(p.Tpl)).Select(p => new MoneyAmount { Tpl = p.Tpl, Count = p.Count }).ToList();
            if (paidMoney.Count > 0)
            {
                ProMail.RecordTrade(sessionId, new TradeReport { TraderId = request.Trader, Money = paidMoney }, profiles, traders, handbook);
            }

            ProLog.Info("Trader buy: " + request.Count + " x " + root.Template + " from " + request.Trader + ", paid " + string.Join(", ", (request.Paid ?? []).Select(p => p.Count + " x " + p.Tpl)) + ".");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("trader buy", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    private static bool IsInTree(List<Item> tree, Item item, string rootId)
    {
        for (var step = 0; item != null && step < 40; step++)
        {
            if (item.Id.ToString() == rootId)
            {
                return true;
            }

            var parent = item.ParentId;
            item = parent == null ? null! : tree.Find(i => i.Id.ToString() == parent)!;
        }

        return false;
    }

    /// <summary>The offer and everything that hangs on it, with new ids; the root has no parent and the stack count of the purchase.</summary>
    private static List<Item> CopyTree(List<Item> tree, string rootId, int count, bool stack)
    {
        var map = new Dictionary<string, MongoId>();
        var parts = tree.Where(i => IsInTree(tree, i, rootId)).ToList();
        foreach (var part in parts)
        {
            map[part.Id.ToString()] = new MongoId();
        }

        var result = new List<Item>();
        foreach (var part in parts)
        {
            var isRoot = part.Id.ToString() == rootId;
            var upd = (part.Upd ?? new Upd()) with { UnlimitedCount = null, BuyRestrictionMax = null, BuyRestrictionCurrent = null, SpawnedInSession = false };
            if (isRoot && stack)
            {
                upd = upd with { StackObjectsCount = count };
            }
            else if (isRoot)
            {
                upd = upd with { StackObjectsCount = 1 };
            }

            result.Add(part with { Id = map[part.Id.ToString()], ParentId = isRoot ? null : map[part.ParentId!].ToString(), SlotId = isRoot ? null : part.SlotId, Location = null, Upd = upd });
        }

        return result;
    }
}

public sealed class TraderItemRef
{
    public string Tpl { get; set; } = "";
    public double Count { get; set; }
    public string? Id { get; set; }
}

public sealed class TraderBuyRequest : IRequestData
{
    public string Trader { get; set; } = "";
    public string Offer { get; set; } = "";
    public int Count { get; set; } = 1;
    /// <summary>What the client pays with (money, the items of a barter, substitutes): taken out of the inventory by the client after the server accepted.</summary>
    public List<TraderItemRef> Paid { get; set; } = [];
}

public sealed class TraderBuyResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    /// <summary>The goods as flat items with new ids (the roots have no parent): the client puts them into the inventory or the stash of the trader.</summary>
    public List<Item> Goods { get; set; } = [];
}

public sealed class TraderSellRequest : IRequestData
{
    public string Trader { get; set; } = "";
    public List<TraderItemRef> Items { get; set; } = [];
    /// <summary>False only asks for the prices; true books the sale (the client then takes the items and gives the money).</summary>
    public bool Commit { get; set; }
}

public sealed class TraderSellPrice
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public double Each { get; set; }
    public double Total { get; set; }
    public bool Accepted { get; set; }
}

public sealed class TraderSellResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<TraderSellPrice> Prices { get; set; } = [];
    public double Total { get; set; }
    public string Currency { get; set; } = "";
}

public sealed class TraderCheckRequest : IRequestData
{
    public string Trader { get; set; } = "";
    public string Offer { get; set; } = "";
    public int Count { get; set; } = 1;
    public List<TraderItemRef> Paid { get; set; } = [];
}

public sealed class TraderCheckResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    /// <summary>Null when the payment is enough; else what is missing.</summary>
    public string? Problem { get; set; }
    /// <summary>How many roubles of value are missing (a barter paid with other items or money); 0 when nothing is.</summary>
    public double ShortBy { get; set; }
}

public static class ProTraderCheck
{
    /// <summary>Is the payment enough for the offer (with the substitution of Open Barters for barters)? The table of the window asks this before the deal.</summary>
    public static TraderCheckResponse Run(MongoId sessionId, TraderCheckRequest request, ProfileHelper profiles, TraderHelper traders, TraderAssortHelper assorts, HandbookHelper handbook, ItemHelper items)
    {
        var response = new TraderCheckResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var listing = ProTrader.Assort(sessionId, new TraderAssortRequest { Trader = request.Trader }, profiles, assorts);
            var offer = listing.Ok ? listing.Offers.FirstOrDefault(o => o.Id == request.Offer) : null;
            var live = traders.GetTraderAssortsByTraderId(new MongoId(request.Trader));
            if (pmc == null || offer == null || live?.Items == null)
            {
                response.Error = "The offer is not there";
                return response;
            }

            var reward = live.Items.Where(i => i.Id.ToString() == request.Offer || (i.ParentId != null && i.ParentId != "hideout")).Take(60).Sum(i => handbook.GetTemplatePrice(i.Template));
            var verdict = ProTrader.CheckPayment(offer, request.Count, request.Paid, reward, pmc, request.Trader, traders, handbook, items);
            response.Problem = verdict.Problem;
            response.ShortBy = verdict.ShortBy;
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("trader check", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
