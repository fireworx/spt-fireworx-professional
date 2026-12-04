using System.Collections;
using System.Reflection;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Routers;

namespace Professional.Server;

public sealed class CraftRequest : IRequestData
{
    public string Recipe { get; set; } = "";
    /// <summary>What the client could not pay from the carried inventory: taken from the stash on the server.</summary>
    public List<HideoutCostEntry> Take { get; set; } = [];
}

public sealed class ProductStack
{
    public int Count { get; set; }
    public double? Fill { get; set; }
}

public sealed class CraftRecipe
{
    public string Id { get; set; } = "";
    public int Area { get; set; }
    public string Product { get; set; } = "";
    public int Count { get; set; }
    public int Seconds { get; set; }
    /// <summary>The stacks of the product in the stash: how many in each and its fill level (null when it has none), so the client can leave out started containers.</summary>
    public List<ProductStack> ProductStacks { get; set; } = [];
    /// <summary>Consumed.</summary>
    public List<HideoutCostEntry> Items { get; set; } = [];
    /// <summary>Only needed, not consumed.</summary>
    public List<HideoutCostEntry> Tools { get; set; } = [];
    public List<HideoutOtherRequirement> Others { get; set; } = [];
    /// <summary>Set when crafts cost generator fuel and it is not enough (or the generator is off): the client does not offer the craft.</summary>
    public string? FuelError { get; set; }
}

public sealed class CraftReady
{
    public string Recipe { get; set; } = "";
    public int Area { get; set; }
    public string Product { get; set; } = "";
    public int Count { get; set; }
    /// <summary>Seconds still to go; 0 when it can be collected.</summary>
    public int Left { get; set; }
}

public sealed class CraftReadyResponse
{
    public bool Ok { get; set; }
    public List<CraftReady> Crafts { get; set; } = [];
    public string? Error { get; set; }
}

public sealed class CraftListResponse
{
    public bool Ok { get; set; }
    /// <summary>After collecting a craft: "stash" or "mail".</summary>
    public string? Where { get; set; }
    /// <summary>Skill points the server gave with this step (skill name to points); the client adds them to its own skills.</summary>
    public Dictionary<string, double> SkillPoints { get; set; } = [];
    public List<CraftRecipe> Recipes { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>
/// Crafting at the stations from inside a raid. The client pays what it carries, the server pays the rest out
/// of the stash and then starts the production the way the hideout screen does; the product is collected in
/// the hideout after the raid, like any other craft.
/// </summary>
public static class ProCraft
{
    internal static IEnumerable<object> Recipes(HideoutTable table)
    {
        var list = ProHideout.Prop(ProHideout.Prop(table, "Production"), "Recipes") as IEnumerable;
        return list?.Cast<object>() ?? [];
    }

    private static bool Running(PmcData pmc, string id)
    {
        return ProHideout.Prop(pmc.Hideout, "Production") is IDictionary dict && dict.Contains(new MongoId(id));
    }

    internal static bool Unlocked(PmcData pmc, object recipe, string id)
    {
        if (!(bool)(ProHideout.Prop(recipe, "Locked") ?? false))
        {
            return true;
        }

        var unlocked = ProHideout.Prop(ProHideout.Prop(pmc, "UnlockedInfo"), "UnlockedProductionRecipe") as IEnumerable;
        return unlocked != null && unlocked.Cast<object>().Any(x => x.ToString() == id);
    }

    internal static CraftRecipe? DescribeRecipe(PmcData pmc, object recipe, List<Item> stash) => Describe(pmc, recipe, stash);

    private static CraftRecipe? Describe(PmcData pmc, object recipe, List<Item> stash)
    {
        var id = ProHideout.Prop(recipe, "Id")?.ToString() ?? "";
        if (id == "" || (bool)(ProHideout.Prop(recipe, "Continuous") ?? false) || !Unlocked(pmc, recipe, id))
        {
            return null;
        }

        var result = new CraftRecipe
        {
            Id = id,
            Area = ProHideout.AsInt(ProHideout.Prop(recipe, "AreaType")),
            Product = ProHideout.Prop(recipe, "EndProduct")?.ToString() ?? "",
            Count = Math.Max(1, ProHideout.AsInt(ProHideout.Prop(recipe, "Count"))),
            Seconds = ProHideout.AsInt(ProHideout.Prop(recipe, "ProductionTime")),
        };

        foreach (var held in stash.Where(x => x.Template.ToString() == result.Product))
        {
            result.ProductStacks.Add(new ProductStack { Count = ProHideout.StackOf(held), Fill = ProStash.FillOf(held, stash) });
        }

        var requirements = (ProHideout.Prop(recipe, "Requirements") as IEnumerable)?.Cast<object>().ToList() ?? [];
        foreach (var need in requirements)
        {
            var kind = ProHideout.Prop(need, "Type")?.ToString() ?? "";
            if (kind.Equals("Item", StringComparison.OrdinalIgnoreCase) || kind.Equals("Tool", StringComparison.OrdinalIgnoreCase))
            {
                var tpl = ProHideout.Prop(need, "TemplateId")?.ToString() ?? "";
                var entry = new HideoutCostEntry
                {
                    Tpl = tpl,
                    Count = Math.Max(1, ProHideout.AsInt(ProHideout.Prop(need, "Count"))),
                    Stash = ProHideout.InStash(stash, tpl),
                };
                (kind.Equals("Tool", StringComparison.OrdinalIgnoreCase) ? result.Tools : result.Items).Add(entry);
            }
            else if (!kind.Equals("Area", StringComparison.OrdinalIgnoreCase) && !kind.Equals("Skill", StringComparison.OrdinalIgnoreCase)
                     && !kind.Equals("TraderLoyalty", StringComparison.OrdinalIgnoreCase))
            {
                ProLog.Trace("craft skipped: area " + result.Area + ", product " + result.Product + ", requirement type " + kind);
                return null; // fuel resources, quest conditions: not supported here
            }
        }

        result.Others = ProHideout.Others(pmc, requirements);
        return result;
    }

    public static CraftListResponse List(MongoId sessionId, ProfileHelper profiles, HideoutTable table)
    {
        var response = new CraftListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            ProLog.Trace("hideout/recipes " + ProHideout.Snapshot(pmc));
            if (pmc?.Hideout?.Areas == null)
            {
                response.Error = "No hideout in the profile";
                return response;
            }

            var stash = ProHideout.StashItems(pmc);
            // only the stations that are built (author 2026-11-26): the basic recipes of a station have no requirement of their own for it, so the station is checked here
            var built = pmc.Hideout.Areas.Where(a => (a.Level ?? 0) > 0).Select(a => (int)a.Type).ToHashSet();
            foreach (var recipe in Recipes(table))
            {
                var described = Describe(pmc, recipe, stash);
                if (described == null || Running(pmc, described.Id) || !built.Contains(described.Area))
                {
                    continue;
                }

                if (ProRules.Config.CraftsCostFuel)
                {
                    described.FuelError = ProGenerator.TakeFuel(pmc, table, ProRules.OriginalSeconds(described.Id, described.Seconds), false, false);
                }

                response.Recipes.Add(described);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("craft", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    internal static void Set(object target, string name, object? value, bool quiet = false)
    {
        var property = target.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        if (property == null || !property.CanWrite)
        {
            if (!quiet)
            {
                ProLog.Info("Craft: no property " + name + " on " + target.GetType().Name);
            }

            return;
        }

        var type = property.PropertyType;
        var wanted = Nullable.GetUnderlyingType(type) ?? type;
        if (value is string text && wanted == typeof(MongoId))
        {
            value = new MongoId(text);
        }
        else if (value == null && wanted.IsClass)
        {
            value = Activator.CreateInstance(wanted);
        }
        else if (value != null && wanted.IsPrimitive)
        {
            value = Convert.ChangeType(value, wanted);
        }

        property.SetValue(target, value);
    }

    /// <summary>Calls a method of the hideout controller by name, building its arguments from their types.</summary>
    internal static string? Call(HideoutController controller, string[] names, string action, PmcData pmc, string recipe,
        MongoId sessionId, ItemEventRouterResponse output)
    {
        var method = controller.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => names.Contains(m.Name))
            .OrderBy(m => Array.IndexOf(names, m.Name))
            .FirstOrDefault();
        if (method == null)
        {
            return "No method " + names[0] + " found on the hideout controller";
        }

        var args = new List<object?>();
        foreach (var parameter in method.GetParameters())
        {
            var type = parameter.ParameterType;
            if (type == typeof(PmcData))
            {
                args.Add(pmc);
            }
            else if (type == typeof(MongoId))
            {
                args.Add(sessionId);
            }
            else if (type == typeof(ItemEventRouterResponse))
            {
                args.Add(output);
            }
            else
            {
                var request = Activator.CreateInstance(type)!;
                Set(request, "Action", action);
                Set(request, "RecipeId", recipe);
                Set(request, "Items", null);
                Set(request, "Tools", null);
                Set(request, "Timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                args.Add(request);
            }
        }

        var reply = method.Invoke(controller, args.ToArray());
        if (reply is Task task)
        {
            task.GetAwaiter().GetResult();
            reply = task.GetType().GetProperty("Result")?.GetValue(task);
        }

        var warnings = ProHideout.Prop(reply ?? output, "Warnings") as IEnumerable;
        var first = warnings?.Cast<object>().FirstOrDefault();
        return first == null ? null : ProHideout.Prop(first, "ErrorMessage")?.ToString() ?? "The hideout refused";
    }

    private static string? StartProduction(HideoutController controller, PmcData pmc, string recipe, MongoId sessionId, ItemEventRouterResponse output)
    {
        return Call(controller, ["SingleProductionStart", "StartProduction", "HideoutSingleProductionStart"], "HideoutSingleProductionStart", pmc, recipe, sessionId, output);
    }

    public static CraftListResponse Craft(MongoId sessionId, CraftRequest request, ProfileHelper profiles, HideoutTable table,
        HideoutController controller, EventOutputHolder outputs)
    {
        var response = new CraftListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            var stash = ProHideout.StashItems(pmc);
            var recipe = Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == request.Recipe);
            var described = recipe == null ? null : Describe(pmc, recipe, stash);
            if (described == null)
            {
                response.Error = "Unknown or unsupported recipe";
                return response;
            }

            if (Running(pmc, described.Id))
            {
                response.Error = "This recipe is already in production";
                return response;
            }

            // a station makes one thing at a time
            if (Productions(pmc, table).Any(p => p.Recipe != null && !(bool)(ProHideout.Prop(p.Recipe, "Continuous") ?? false)
                && ProHideout.AsInt(ProHideout.Prop(p.Recipe, "AreaType")) == described.Area))
            {
                response.Error = "This station is busy: collect its finished craft first";
                return response;
            }

            if (described.Others.Any(x => !x.Met))
            {
                response.Error = "Other requirements are not met";
                return response;
            }

            var take = (request.Take ?? []).Where(t => t.Count > 0).ToList();
            foreach (var t in take)
            {
                var wanted = described.Items.Where(i => i.Tpl == t.Tpl).Sum(i => i.Count);
                if (t.Count > wanted || ProHideout.InStash(stash, t.Tpl) < t.Count)
                {
                    response.Error = "Not enough of " + t.Tpl + " in the stash";
                    return response;
                }
            }

            var fuelSeconds = ProRules.OriginalSeconds(described.Id, described.Seconds);
            if (ProRules.Config.CraftsCostFuel)
            {
                var fuelError = ProGenerator.TakeFuel(pmc, table, fuelSeconds, false);
                if (fuelError != null)
                {
                    response.Error = fuelError;
                    return response;
                }
            }

            ProLog.Trace("hideout/craft " + described.Id + " (" + described.Product + "): from stash " + string.Join(", ", take.Select(t => t.Count + " x " + t.Tpl)) + "; " + ProHideout.Snapshot(pmc));
            var error = StartProduction(controller, pmc, described.Id, sessionId, outputs.GetOutput(sessionId));
            if (error != null)
            {
                response.Error = error;
                return response;
            }

            // paid only after the hideout accepted the craft
            foreach (var t in take)
            {
                ProHideout.TakeFromStash(pmc, stash, t.Tpl, t.Count);
                ProLog.Info("Took " + t.Count + " x " + t.Tpl + " from the stash for a craft.");
                stash = ProHideout.StashItems(pmc);
            }

            if (ProRules.Config.CraftsCostFuel)
            {
                ProGenerator.TakeFuel(pmc, table, fuelSeconds, true);
            }

            ProWishCraft.Started(pmc, described.Id);
            ProLog.Info("Started crafting " + described.Product + " (" + described.Id + ").");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("craft", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    // ---------------------------------------------------------------------------------------------
    // Crafts that run or are finished.
    // ---------------------------------------------------------------------------------------------

    internal static List<(string Id, object Entry, object? Recipe)> Productions(PmcData pmc, HideoutTable table)
    {
        var result = new List<(string, object, object?)>();
        if (ProHideout.Prop(pmc.Hideout, "Production") is not IDictionary dict)
        {
            return result;
        }

        var recipes = Recipes(table).ToDictionary(r => ProHideout.Prop(r, "Id")?.ToString() ?? "", r => r);
        foreach (DictionaryEntry pair in dict)
        {
            var id = pair.Key.ToString() ?? "";
            if (pair.Value != null && recipes.TryGetValue(id, out var recipe))
            {
                result.Add((id, pair.Value, recipe));
            }
        }

        return result;
    }

    /// <summary>
    /// Brings the hideout up to the real time before a station is read: the server's own hideout update (the one that advances every
    /// production, the fuel and the filters from the time stamps) only runs on its own schedule, so what a station shows in a raid can be
    /// behind what the hideout screen showed out of the raid. This runs it now.
    /// </summary>
    internal static void RefreshHideout(MongoId sessionId, PmcData pmc, IServiceProvider services)
    {
        try
        {
            ProGameClock.LiveCredit(sessionId.ToString()); // the raid time that passed in the running raid counts now
            var type = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "HideoutHelper" && t.IsClass);
            var helper = type == null ? null : services.GetService(type);
            var method = type?.GetMethods().FirstOrDefault(m => m.Name == "UpdatePlayerHideout" && m.GetParameters().Length == 1);
            if (helper == null || method == null)
            {
                ProLog.Info("hideout refresh: no UpdatePlayerHideout found (helper " + (helper != null) + "; methods: "
                    + string.Join(", ", type?.GetMethods().Where(m => m.Name.Contains("Update", StringComparison.Ordinal)).Select(m => m.Name + "(" + string.Join(",", m.GetParameters().Select(x => x.ParameterType.Name)) + ")") ?? []) + ")");
                return;
            }

            string Snapshot()
            {
                var parts = new List<string>();
                if (ProHideout.Prop(pmc.Hideout, "Production") is IDictionary dict)
                {
                    foreach (DictionaryEntry pair in dict)
                    {
                        var products = (ProHideout.Prop(pair.Value, "Products") as ICollection)?.Count ?? 0;
                        parts.Add(pair.Key.ToString()![..Math.Min(6, pair.Key.ToString()!.Length)] + ":" + Math.Round(Convert.ToDouble(ProHideout.Prop(pair.Value, "Progress") ?? 0.0)) + "/" + products);
                    }
                }

                return string.Join(" ", parts) + " last " + ProHideout.Prop(pmc.Hideout, "SptUpdateLastRunTimestamp") + " now " + DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            }

            var before = Snapshot();
            var parameter = method.GetParameters()[0].ParameterType;
            method.Invoke(helper, [parameter == typeof(string) ? sessionId.ToString() : sessionId]);
            ProLog.Info("hideout refresh: before [" + before + "] after [" + Snapshot() + "]");
        }
        catch (Exception e)
        {
            ProLog.Info("hideout refresh failed: " + (e.InnerException ?? e).Message);
        }
    }

    /// <summary>
    /// A continuous production (pure water) that has run longer than its production time can still hold no finished product:
    /// the hideout update does not always turn the progress into products. This does it: one product per full production time.
    /// Returns how many products wait afterwards.
    /// </summary>
    /// <summary>The bitcoin farm holds at most this many finished bitcoins; while it is full it produces nothing more.</summary>
    internal const int BitcoinCapacity = 3;

    /// <summary>The production time of a recipe in seconds, 0 when it is not found.</summary>
    internal static double RecipeSeconds(HideoutTable table, string recipeId)
    {
        var recipe = Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == recipeId);
        if (recipe != null)
        {
            return ProHideout.AsInt(ProHideout.Prop(recipe, "ProductionTime"));
        }

        return 0;
    }

    internal static int CapProducts(object entry, int max)
    {
        if (ProHideout.Prop(entry, "Products") is not IList list)
        {
            return 0;
        }

        if (list.Count >= max)
        {
            while (list.Count > max)
            {
                list.RemoveAt(list.Count - 1);
            }

            Set(entry, "Progress", 0.0);
        }

        return list.Count;
    }

    internal static int EnsureProducts(object entry, object recipe)
    {
        var products = ProHideout.Prop(entry, "Products");
        if (products == null)
        {
            Set(entry, "Products", null);
            products = ProHideout.Prop(entry, "Products");
        }

        if (products is not IList list)
        {
            return 0;
        }

        // the collector holds one finished product: while it waits, nothing more is produced (the progress stays at zero)
        if (list.Count > 0)
        {
            while (list.Count > 1)
            {
                list.RemoveAt(list.Count - 1);
            }

            Set(entry, "Progress", 0.0);
            return 1;
        }

        var seconds = ProHideout.AsInt(ProHideout.Prop(recipe, "ProductionTime"));
        var product = ProHideout.Prop(recipe, "EndProduct")?.ToString();
        if (seconds <= 0 || string.IsNullOrEmpty(product))
        {
            return 0;
        }

        var progress = Convert.ToDouble(ProHideout.Prop(entry, "Progress") ?? 0.0);
        var made = progress >= seconds ? 1 : 0;
        if (made <= 0)
        {
            return 0;
        }

        var count = Math.Max(1, ProHideout.AsInt(ProHideout.Prop(recipe, "Count")));
        for (var i = 0; i < made; i++)
        {
            list.Add(new Item { Id = new MongoId(), Template = new MongoId(product), Upd = new Upd { StackObjectsCount = count } });
        }

        Set(entry, "Progress", 0.0);
        ProLog.Trace("continuous production: made " + made + " products from the progress");
        return made;
    }

    private static DateTime _readyLogged = DateTime.MinValue;

    public static CraftReadyResponse Ready(MongoId sessionId, ProfileHelper profiles, HideoutTable table, IServiceProvider? services = null)
    {
        var response = new CraftReadyResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            if (services != null)
            {
                RefreshHideout(sessionId, pmc, services); // the raid time that passed counts before the times left are read
            }
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var (id, entry, recipe) in Productions(pmc, table))
            {
                if (recipe == null || (bool)(ProHideout.Prop(recipe, "Continuous") ?? false))
                {
                    continue;
                }

                // the time of the craft is the one the production itself carries (the game shortens it by the crafting skill at the start: 116.4 s instead of 120 s of the recipe); the time of the recipe only when it has none
                var seconds = Convert.ToDouble(ProHideout.Prop(entry, "ProductionTime") ?? 0.0);
                if (seconds <= 0)
                {
                    seconds = ProHideout.AsInt(ProHideout.Prop(recipe, "ProductionTime"));
                }

                var start = Convert.ToInt64(ProHideout.Prop(entry, "StartTimestamp") ?? 0L);
                var progress = Convert.ToDouble(ProHideout.Prop(entry, "Progress") ?? 0.0);
                var left = (int)Math.Ceiling(Math.Max(0, seconds - progress)); // the hideout runs on raid time: the progress says it, not the clock of the machine
                if (progress >= seconds - 0.001)
                {
                    left = 0;
                }

                if (DateTime.UtcNow - _readyLogged > TimeSpan.FromSeconds(10))
                {
                    _readyLogged = DateTime.UtcNow;
                    ProLog.Info("TEST craft state: " + id.ToString()[..Math.Min(6, id.ToString().Length)] + " progress " + Math.Round(progress, 1) + " of " + seconds + " s (recipe), entry: in progress " + ProHideout.Prop(entry, "InProgress")
                        + ", own time " + ProHideout.Prop(entry, "ProductionTime") + ", complete " + ProHideout.Prop(entry, "SptIsComplete") + ", left " + left + " - state.");
                }

                response.Crafts.Add(new CraftReady
                {
                    Recipe = id,
                    Area = ProHideout.AsInt(ProHideout.Prop(recipe, "AreaType")),
                    Product = ProHideout.Prop(recipe, "EndProduct")?.ToString() ?? "",
                    Count = Math.Max(1, ProHideout.AsInt(ProHideout.Prop(recipe, "Count"))),
                    Left = left,
                });
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("craft", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>
    /// Takes a finished craft the way the hideout does (skill points, limits). The product lands in the stash,
    /// where "Open stash" reaches it in the raid; if the stash has no room it is mailed instead.
    /// </summary>
    public static CraftListResponse Collect(MongoId sessionId, CraftRequest request, ProfileHelper profiles, HideoutTable table,
        HideoutController controller, EventOutputHolder outputs, SPTarkov.Server.Core.Services.Commerce.MailSendService mail, IServiceProvider services)
    {
        var response = new CraftListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No profile";
                return response;
            }

            RefreshHideout(sessionId, pmc, services);
            var continuous = request.Recipe == ProGenerator.BitcoinRecipe
                || (bool)(ProHideout.Prop(Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == request.Recipe), "Continuous") ?? false);
            var ready = Ready(sessionId, profiles, table).Crafts.FirstOrDefault(c => c.Recipe == request.Recipe);
            if (!continuous && (ready == null || ready.Left > 0))
            {
                ProLog.Info("Collect refused: recipe " + request.Recipe + ", " + (ready == null ? "not among the productions" : "left " + ready.Left + " s") + ".");
                response.Error = "This craft is not finished";
                return response;
            }

            if (continuous && ProHideout.Prop(pmc.Hideout, "Production") is IDictionary open && open.Contains(new MongoId(request.Recipe)))
            {
                if (request.Recipe == ProGenerator.BitcoinRecipe)
                {
                    CapProducts(open[new MongoId(request.Recipe)]!, BitcoinCapacity);
                }

                var recipeData = Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == request.Recipe);
                if (recipeData != null && request.Recipe != ProGenerator.BitcoinRecipe)
                {
                    EnsureProducts(open[new MongoId(request.Recipe)]!, recipeData);
                }
            }

            ProLog.Trace("hideout/collect " + request.Recipe + " before: " + ProHideout.Snapshot(pmc));
            var before = new HashSet<string>(pmc.Inventory.Items.Select(x => x.Id.ToString()));
            var skillsBefore = ProSkills.Snapshot(pmc);
            var error = Call(controller, ["TakeProduction", "HideoutTakeProduction"], "HideoutTakeProduction", pmc, request.Recipe, sessionId, outputs.GetOutput(sessionId));
            if (error == null && continuous && request.Recipe != ProGenerator.BitcoinRecipe
                && ProHideout.Prop(pmc.Hideout, "Production") is IDictionary water && water.Contains(new MongoId(request.Recipe))
                && ProHideout.Prop(water[new MongoId(request.Recipe)], "Products") is IList waiting)
            {
                // the hideout hands out one product per call and leaves it listed: take the listed products one by one
                // and remove each one, so every waiting product is given out exactly once
                var total = waiting.Count;
                var taken = 0;
                while (taken < total && waiting.Count > 0)
                {
                    if (taken > 0)
                    {
                        error = Call(controller, ["TakeProduction", "HideoutTakeProduction"], "HideoutTakeProduction", pmc, request.Recipe, sessionId, outputs.GetOutput(sessionId));
                        if (error != null)
                        {
                            break;
                        }
                    }

                    waiting.RemoveAt(0);
                    taken++;
                }

                ProLog.Trace("hideout/collect: " + taken + " of " + total + " waiting products handed out");
            }

            response.SkillPoints = ProSkills.Delta(skillsBefore, pmc);
            ProSkillBank.Add(pmc, response.SkillPoints);
            var added = pmc.Inventory.Items.Where(x => !before.Contains(x.Id.ToString())).ToList();
            ProLog.Trace("hideout/collect: the hideout added " + added.Count + " items" + (error != null ? ", warning: " + error : ""));
            if (added.Count > 0)
            {
                // the hideout put the product into the stash; a box that takes it gets it
                ProStash.BoxNew(pmc, added, services);
                response.Where = "stash";
            }
            else
            {
                // no room in the stash: the product comes by mail instead
                var recipe = Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == request.Recipe);
                var product = ProHideout.Prop(recipe, "EndProduct")?.ToString();
                if (recipe == null || string.IsNullOrEmpty(product))
                {
                    response.Error = error ?? "The hideout gave out nothing";
                    return response;
                }

                var count = Math.Max(1, ProHideout.AsInt(ProHideout.Prop(recipe, "Count")));
                var parcel = new List<Item>
                {
                    new Item { Id = new MongoId(), Template = new MongoId(product), Upd = new Upd { StackObjectsCount = count } }
                };
                mail.SendDirectNpcMessageToPlayer(sessionId, "656f0f98d80a697f855d34b1",
                    SPTarkov.Server.Core.Models.Enums.MessageType.MessageWithItems,
                    "Your finished craft from the hideout (the stash was full).", parcel, ProMailKeep.Seconds(sessionId));
                response.Where = "mail";
            }

            // the craft is done and handed over: it must not be collectable again
            if (!continuous && ProHideout.Prop(pmc.Hideout, "Production") is IDictionary running && running.Contains(new MongoId(request.Recipe)))
            {
                running.Remove(new MongoId(request.Recipe));
            }

            ProLog.Trace("hideout/collect after: " + ProHideout.Snapshot(pmc) + ", still listed: " + Ready(sessionId, profiles, table).Crafts.Any(c => c.Recipe == request.Recipe));
            ProLog.Info("Collected craft " + request.Recipe + " into the " + response.Where + ".");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("craft", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    /// <summary>
    /// Cancels a craft that is still running (author 2026-12-02): the production is removed and the material the craft used comes back into the stash (by mail where it does not fit). Tools were never used up.
    /// A finished craft is collected instead; the endless ones (water, bitcoin) cannot be cancelled.
    /// </summary>
    public static CraftListResponse Cancel(MongoId sessionId, CraftRequest request, ProfileHelper profiles, HideoutTable table, EventOutputHolder outputs,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, IServiceProvider services)
    {
        var response = new CraftListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No profile";
                return response;
            }

            var recipe = Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == request.Recipe);
            if (recipe == null || (bool)(ProHideout.Prop(recipe, "Continuous") ?? false))
            {
                response.Error = "This production cannot be cancelled";
                return response;
            }

            if (!Running(pmc, request.Recipe))
            {
                response.Error = "This craft is not running";
                return response;
            }

            var ready = Ready(sessionId, profiles, table).Crafts.FirstOrDefault(c => c.Recipe == request.Recipe);
            if (ready != null && ready.Left <= 0)
            {
                response.Error = "This craft is finished: collect it";
                return response;
            }

            var described = Describe(pmc, recipe, ProHideout.StashItems(pmc));
            if (described == null)
            {
                response.Error = "Unknown recipe";
                return response;
            }

            ((IDictionary)ProHideout.Prop(pmc.Hideout, "Production")!).Remove(new MongoId(request.Recipe));
            var parcel = described.Items.Where(i => i.Count > 0)
                .Select(i => new Item { Id = new MongoId(), Template = new MongoId(i.Tpl), Upd = new Upd { StackObjectsCount = i.Count, SpawnedInSession = true } })
                .ToList();
            response.Where = parcel.Count == 0 ? "stash" : ProStash.Put(sessionId, pmc, parcel, services, mail, outputs.GetOutput(sessionId));
            ProLog.Info("Cancelled the craft " + described.Product + " (" + request.Recipe + "): " + parcel.Count + " kind(s) of material back into the " + response.Where + ".");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("craft cancel", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }
}
