using System.Text.Json;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class StockRequest : IRequestData
{
    public string Tpl { get; set; } = "";
    /// <summary>How many more (or less) to keep; at 0 the entry is gone.</summary>
    public int Delta { get; set; }
    /// <summary>What goes on the wishlist while some are missing: item, ingredients or both (empty = unchanged).</summary>
    public string? Mode { get; set; }
    /// <summary>The recipe the ingredients are taken from (empty = unchanged).</summary>
    public string? Recipe { get; set; }
}

public sealed class StockStored
{
    public int Keep { get; set; }
    public string Mode { get; set; } = "item";
    public string Recipe { get; set; } = "";
}

public sealed class StockEntry
{
    public string Tpl { get; set; } = "";
    public int Keep { get; set; }
    public string Mode { get; set; } = "item";
    public string Recipe { get; set; } = "";
    /// <summary>The full ones in the stash.</summary>
    public int Have { get; set; }
    public List<CraftRecipe> Recipes { get; set; } = [];
}

public sealed class StockResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<StockEntry> Entries { get; set; } = [];
}

/// <summary>
/// The stock to keep (author 2026-11-29): the player says how many of an item he wants in the stash (stock/&lt;profile id&gt;.json). Only full ones count, variants do not count together.
/// While some are missing the item, the ingredients of the missing ones (one level of a recipe whose station is built; tools once) or both go on the wishlist.
/// </summary>
public static class ProStock
{
    private static readonly object Gate = new();

    private static string FileOf(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "stock", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    private static Dictionary<string, StockStored> Load(PmcData pmc)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                return JsonSerializer.Deserialize<Dictionary<string, StockStored>>(File.ReadAllText(file)) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stock (own file)", e);
        }

        return [];
    }

    private static void Save(PmcData pmc, Dictionary<string, StockStored> stock)
    {
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(stock));
    }

    public static StockResponse List(MongoId sessionId, ProfileHelper profiles, HideoutTable table)
    {
        var response = new StockResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            lock (Gate)
            {
                response.Entries = Entries(pmc, table, ProHideout.StashItems(pmc));
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stock", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    public static StockResponse Set(MongoId sessionId, StockRequest request, ProfileHelper profiles, HideoutTable table)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || string.IsNullOrWhiteSpace(request.Tpl))
            {
                return new StockResponse { Error = "No profile or no item" };
            }

            lock (Gate)
            {
                var stock = Load(pmc);
                if (!stock.TryGetValue(request.Tpl, out var stored))
                {
                    stored = new StockStored();
                }

                var before = stored.Keep;
                stored.Keep = Math.Clamp(stored.Keep + request.Delta, 0, 999);
                if (request.Mode is "item" or "ingredients" or "both")
                {
                    stored.Mode = request.Mode;
                }

                if (!string.IsNullOrEmpty(request.Recipe))
                {
                    stored.Recipe = request.Recipe;
                }

                if (stored.Keep == 0)
                {
                    stock.Remove(request.Tpl);
                }
                else
                {
                    stock[request.Tpl] = stored;
                }

                Save(pmc, stock);
                ProLog.Info("TEST stock: " + request.Tpl + " keep " + before + " -> " + stored.Keep + " (" + stored.Mode + ") - ok.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stock set", e);
            return new StockResponse { Error = e.GetType().Name + ": " + e.Message };
        }

        return List(sessionId, profiles, table);
    }

    /// <summary>What goes into the needs of the wishlist: the items themselves (all entries, with how many are there) and the ingredients of what is missing.</summary>
    public static List<HideoutCostEntry> Needs(PmcData pmc, HideoutTable table, List<Item> stash)
    {
        var items = new Dictionary<string, HideoutCostEntry>();
        var ingredients = new Dictionary<string, int>();
        var tools = new Dictionary<string, int>();
        try
        {
            List<StockEntry> entries;
            lock (Gate)
            {
                entries = Entries(pmc, table, stash);
            }

            foreach (var entry in entries)
            {
                if (entry.Mode is "item" or "both")
                {
                    items[entry.Tpl] = new HideoutCostEntry { Tpl = entry.Tpl, Count = entry.Keep, Stash = entry.Have };
                }

                var missing = entry.Keep - entry.Have;
                var recipe = entry.Recipes.FirstOrDefault(r => r.Id == entry.Recipe) ?? entry.Recipes.FirstOrDefault();
                if (entry.Mode == "item" || missing <= 0 || recipe == null)
                {
                    continue;
                }

                var crafts = (missing + recipe.Count - 1) / recipe.Count;
                foreach (var cost in recipe.Items)
                {
                    ingredients[cost.Tpl] = (ingredients.TryGetValue(cost.Tpl, out var have) ? have : 0) + cost.Count * crafts;
                }

                foreach (var tool in recipe.Tools)
                {
                    tools[tool.Tpl] = Math.Max(tools.TryGetValue(tool.Tpl, out var have) ? have : 0, tool.Count);
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stock (needs)", e);
        }

        return items.Values
            .Concat(ingredients.Concat(tools).GroupBy(x => x.Key).Select(g => new HideoutCostEntry { Tpl = g.Key, Count = g.Sum(x => x.Value), Stash = ProHideout.InStash(stash, g.Key) }))
            .ToList();
    }

    private static List<StockEntry> Entries(PmcData pmc, HideoutTable table, List<Item> stash)
    {
        var stock = Load(pmc);
        if (stock.Count == 0)
        {
            return [];
        }

        // only recipes whose station is built far enough
        var recipes = ProCraft.Recipes(table)
            .Select(r => ProCraft.DescribeRecipe(pmc, r, stash))
            .Where(r => r != null && stock.ContainsKey(r.Product) && !r.Others.Any(o => o.Kind == "Area" && !o.Met))
            .Select(r => r!)
            .ToList();
        var helper = ItemHelper();
        return stock.Select(s =>
        {
            var own = recipes.Where(r => r.Product == s.Key).ToList();
            foreach (var recipe in own)
            {
                recipe.ProductStacks = [];
            }

            return new StockEntry
            {
                Tpl = s.Key,
                Keep = s.Value.Keep,
                Mode = own.Count == 0 ? "item" : s.Value.Mode,
                Recipe = own.Any(r => r.Id == s.Value.Recipe) ? s.Value.Recipe : own.FirstOrDefault()?.Id ?? "",
                Have = FullInStash(stash, s.Key, helper),
                Recipes = own,
            };
        }).ToList();
    }

    /// <summary>The services of the server (set by the routes): the item templates are read through them.</summary>
    internal static IServiceProvider? Services;

    private static object? ItemHelper()
    {
        var type = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
        return type == null ? null : Services?.GetService(type);
    }

    /// <summary>The full items of a kind in the stash: a started one (part used, part filled) does not count (author 2026-11-29).</summary>
    private static int FullInStash(List<Item> stash, string tpl, object? helper)
    {
        object? properties = null;
        try
        {
            dynamic? dynamicHelper = helper;
            properties = dynamicHelper?.GetItem(new MongoId(tpl)).Value.Properties;
        }
        catch (Exception e)
        {
            ProLog.Trace("stock: no template for " + tpl + ": " + e.Message);
        }

        bool Started(Item item)
        {
            foreach (var (part, value, max) in new[] { ("MedKit", "HpResource", "MaxHpResource"), ("FoodDrink", "HpPercent", "MaxResource"), ("Resource", "Value", "MaxResource"), ("RepairKit", "Resource", "MaxRepairResource") })
            {
                var level = ProHideout.Prop(ProHideout.Prop(item.Upd, part), value);
                var full = ProHideout.Prop(properties, max);
                if (level != null && full != null && Convert.ToDouble(level) < Convert.ToDouble(full) - 0.001)
                {
                    return true;
                }
            }

            return false;
        }

        return stash.Where(x => x.Template.ToString() == tpl && !Started(x)).Sum(ProHideout.StackOf);
    }
}
