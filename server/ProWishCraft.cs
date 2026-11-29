using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class WishCraftRequest : IRequestData
{
    public string Recipe { get; set; } = "";
    /// <summary>+1 / -1 (any number); ignored with Clear.</summary>
    public int Delta { get; set; }
    /// <summary>Takes the craft off the list completely.</summary>
    public bool Clear { get; set; }
}

public sealed class WishCraftEntry
{
    public string Recipe { get; set; } = "";
    public int Count { get; set; }
}

public sealed class WishCraftResponse
{
    public bool Ok { get; set; }
    public List<WishCraftEntry> Crafts { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>
/// Crafts the player wants (two fuel tanks, say): only the recipe and how often is stored (wishcrafts/&lt;profile id&gt;.json in the mod folder).
/// What they need is worked out again on every request from the recipe as it is then, so the wishlist follows changes by itself.
/// Starting a wished craft counts one off the list.
/// </summary>
public static class ProWishCraft
{
    private static readonly object Lock = new();

    private static string FileOf(PmcData pmc)
    {
        var id = ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown";
        return System.IO.Path.Combine(ProLog.Folder, "wishcrafts", id + ".json");
    }

    private static Dictionary<string, int> Load(PmcData pmc)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, int>>(File.ReadAllText(file)) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Error("wish crafts (own file)", e);
        }

        return [];
    }

    private static void Save(PmcData pmc, Dictionary<string, int> crafts)
    {
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(crafts));
    }

    private static List<WishCraftEntry> Entries(Dictionary<string, int> crafts) =>
        crafts.Where(c => c.Value > 0).Select(c => new WishCraftEntry { Recipe = c.Key, Count = c.Value }).ToList();

    public static WishCraftResponse List(MongoId sessionId, ProfileHelper profiles)
    {
        var response = new WishCraftResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            lock (Lock)
            {
                response.Crafts = Entries(Load(pmc));
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("wish crafts", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    public static WishCraftResponse Set(MongoId sessionId, WishCraftRequest request, ProfileHelper profiles)
    {
        var response = new WishCraftResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || string.IsNullOrWhiteSpace(request.Recipe))
            {
                response.Error = "No profile or no recipe";
                return response;
            }

            lock (Lock)
            {
                var crafts = Load(pmc);
                crafts.TryGetValue(request.Recipe, out var have);
                var now = request.Clear ? 0 : Math.Clamp(have + request.Delta, 0, 99);
                if (now == 0)
                {
                    crafts.Remove(request.Recipe);
                }
                else
                {
                    crafts[request.Recipe] = now;
                }

                Save(pmc, crafts);
                ProLog.Info("Wished crafts: " + request.Recipe + " " + have + " -> " + now + ".");
                response.Crafts = Entries(crafts);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("wish crafts", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>A wished craft was started: one off the list.</summary>
    public static void Started(PmcData pmc, string recipe)
    {
        try
        {
            lock (Lock)
            {
                var crafts = Load(pmc);
                if (crafts.TryGetValue(recipe, out var have) && have > 0)
                {
                    if (have <= 1)
                    {
                        crafts.Remove(recipe);
                    }
                    else
                    {
                        crafts[recipe] = have - 1;
                    }

                    Save(pmc, crafts);
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("wish crafts (started)", e);
        }
    }

    /// <summary>What the wished crafts need in total, worked out from the recipes now: the items times the count, tools once.</summary>
    public static List<HideoutCostEntry> Needs(PmcData pmc, HideoutTable table, List<Item> stash)
    {
        var total = new Dictionary<string, int>();
        try
        {
            Dictionary<string, int> crafts;
            lock (Lock)
            {
                crafts = Load(pmc);
            }

            foreach (var wish in crafts.Where(c => c.Value > 0))
            {
                var recipe = ProCraft.Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == wish.Key);
                var described = recipe == null ? null : ProCraft.DescribeRecipe(pmc, recipe, stash);
                if (described == null)
                {
                    continue; // gone, or not unlocked (any more)
                }

                foreach (var item in described.Items)
                {
                    total[item.Tpl] = (total.TryGetValue(item.Tpl, out var have) ? have : 0) + item.Count * wish.Value;
                }

                foreach (var tool in described.Tools)
                {
                    total[tool.Tpl] = Math.Max(total.TryGetValue(tool.Tpl, out var have) ? have : 0, tool.Count);
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("wish crafts (needs)", e);
        }

        return total.Select(t => new HideoutCostEntry { Tpl = t.Key, Count = t.Value, Stash = ProHideout.InStash(stash, t.Key) }).ToList();
    }

    /// <summary>The wished crafts one by one: product, how often, the items (times the count) and the tools.</summary>
    public static List<NeedSource> Sources(PmcData pmc, HideoutTable table, List<Item> stash)
    {
        var result = new List<NeedSource>();
        try
        {
            Dictionary<string, int> crafts;
            lock (Lock)
            {
                crafts = Load(pmc);
            }

            foreach (var wish in crafts.Where(c => c.Value > 0))
            {
                var recipe = ProCraft.Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == wish.Key);
                var described = recipe == null ? null : ProCraft.DescribeRecipe(pmc, recipe, stash);
                if (described == null)
                {
                    continue;
                }

                result.Add(new NeedSource
                {
                    Id = wish.Key,
                    Product = described.Product,
                    Times = wish.Value,
                    Items = described.Items.Select(i => new HideoutCostEntry { Tpl = i.Tpl, Count = i.Count * wish.Value, Stash = i.Stash }).ToList(),
                    Tools = described.Tools
                });
            }
        }
        catch (Exception e)
        {
            ProLog.Error("wish crafts (sources)", e);
        }

        return result;
    }
}
