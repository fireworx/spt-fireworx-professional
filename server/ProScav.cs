using System.Collections;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Routers;

namespace Professional.Server;

public sealed class ScavRecipeInfo
{
    public string Id { get; set; } = "";
    public int Seconds { get; set; }
    public List<HideoutCostEntry> Items { get; set; } = [];
    public List<HideoutOtherRequirement> Others { get; set; } = [];
    /// <summary>What the case can hold, e.g. "Common 1-2, Rare 0-1".</summary>
    public string Rewards { get; set; } = "";
}

public sealed class ScavRunning
{
    public string Recipe { get; set; } = "";
    /// <summary>Seconds still to go; 0 when it can be collected.</summary>
    public int Left { get; set; }
}

public sealed class ScavListResponse
{
    public bool Ok { get; set; }
    public int Level { get; set; }
    public List<ScavRecipeInfo> Recipes { get; set; } = [];
    public ScavRunning? Running { get; set; }
    /// <summary>After collecting: "stash".</summary>
    public string? Where { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// The scav case from inside a raid: recipes, starting one with items (what the client could not pay from the carried
/// inventory comes out of the stash), and collecting the finished case into the stash.
/// </summary>
public static class ProScav
{
    private const int ScavCaseArea = 14;

    private static IEnumerable<object> Recipes(HideoutTable table)
    {
        var list = ProHideout.Prop(ProHideout.Prop(table, "Production"), "ScavRecipes") as IEnumerable;
        return list?.Cast<object>() ?? [];
    }

    private static string Range(object? minMax, string name)
    {
        var low = ProHideout.AsInt(ProHideout.Prop(minMax, "Min"));
        var high = ProHideout.AsInt(ProHideout.Prop(minMax, "Max"));
        return high <= 0 ? "" : name + " " + (low == high ? low.ToString() : low + "-" + high);
    }

    /// <summary>The scav case that runs or waits in the profile (a scav case production has a time stamp and the scav case flag).</summary>
    private static (string Id, object Entry)? Active(PmcData pmc)
    {
        if (ProHideout.Prop(pmc.Hideout, "Production") is not IDictionary dict)
        {
            return null;
        }

        foreach (DictionaryEntry pair in dict)
        {
            if (pair.Value != null && (bool)(ProHideout.Prop(pair.Value, "SptIsScavCase") ?? false) && !(bool)(ProHideout.Prop(pair.Value, "SptIsComplete") ?? false))
            {
                return (pair.Key.ToString()!, pair.Value);
            }
        }

        return null;
    }

    private static int Left(object entry)
    {
        var total = Convert.ToDouble(ProHideout.Prop(entry, "ProductionTime") ?? 0.0);
        var progress = Convert.ToDouble(ProHideout.Prop(entry, "Progress") ?? 0.0);
        var left = total - progress;
        return left <= 1 ? 0 : (int)Math.Ceiling(left);
    }

    public static ScavListResponse List(MongoId sessionId, ProfileHelper profiles, HideoutTable table, IServiceProvider services)
    {
        var response = new ScavListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            ProCraft.RefreshHideout(sessionId, pmc, services);
            var area = pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == ScavCaseArea);
            response.Level = area?.Level ?? 0;
            var stash = ProHideout.StashItems(pmc);
            foreach (var recipe in Recipes(table))
            {
                var id = ProHideout.Prop(recipe, "Id")?.ToString() ?? "";
                var info = new ScavRecipeInfo { Id = id, Seconds = ProHideout.AsInt(ProHideout.Prop(recipe, "ProductionTime")) };
                var requirements = (ProHideout.Prop(recipe, "Requirements") as IEnumerable)?.Cast<object>().ToList() ?? [];
                foreach (var need in requirements)
                {
                    if (string.Equals(ProHideout.Prop(need, "Type")?.ToString(), "Item", StringComparison.OrdinalIgnoreCase))
                    {
                        var tpl = ProHideout.Prop(need, "TemplateId")?.ToString() ?? "";
                        info.Items.Add(new HideoutCostEntry { Tpl = tpl, Count = Math.Max(1, ProHideout.AsInt(ProHideout.Prop(need, "Count"))), Stash = ProHideout.InStash(stash, tpl) });
                    }
                }

                info.Others = ProHideout.Others(pmc, requirements);
                var end = ProHideout.Prop(recipe, "EndProducts");
                info.Rewards = string.Join(", ", new[] { Range(ProHideout.Prop(end, "Common"), "Common"), Range(ProHideout.Prop(end, "Rare"), "Rare"), Range(ProHideout.Prop(end, "Superrare"), "Super rare") }.Where(x => x != ""));
                response.Recipes.Add(info);
            }

            var active = Active(pmc);
            if (active != null)
            {
                response.Running = new ScavRunning { Recipe = active.Value.Id, Left = Left(active.Value.Entry) };
                ProLog.Trace("scav case " + active.Value.Id + ": progress " + ProHideout.Prop(active.Value.Entry, "Progress") + " of " + ProHideout.Prop(active.Value.Entry, "ProductionTime") + " s");
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("scav", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    public static ScavListResponse Start(MongoId sessionId, CraftRequest request, ProfileHelper profiles, HideoutTable table,
        HideoutController controller, EventOutputHolder outputs)
    {
        var response = new ScavListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var recipe = Recipes(table).FirstOrDefault(r => ProHideout.Prop(r, "Id")?.ToString() == request.Recipe);
            if (pmc == null || recipe == null)
            {
                response.Error = "Unknown recipe";
                return response;
            }

            if ((pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == ScavCaseArea)?.Level ?? 0) <= 0)
            {
                response.Error = "The scav case is not built";
                return response;
            }

            if (Active(pmc) != null)
            {
                response.Error = "The scav case is busy: collect its finished case first";
                return response;
            }

            var requirements = (ProHideout.Prop(recipe, "Requirements") as IEnumerable)?.Cast<object>().ToList() ?? [];
            if (ProHideout.Others(pmc, requirements).Any(x => !x.Met))
            {
                response.Error = "Other requirements are not met";
                return response;
            }

            var stash = ProHideout.StashItems(pmc);
            var items = new List<IdWithCount>();
            foreach (var t in (request.Take ?? []).Where(t => t.Count > 0))
            {
                var wanted = requirements.Where(n => ProHideout.Prop(n, "TemplateId")?.ToString() == t.Tpl).Sum(n => Math.Max(1, ProHideout.AsInt(ProHideout.Prop(n, "Count"))));
                if (t.Count > wanted || ProHideout.InStash(stash, t.Tpl) < t.Count)
                {
                    response.Error = "Not enough of " + t.Tpl + " in the stash";
                    return response;
                }

                var left = t.Count;
                foreach (var item in stash.Where(x => x.Template.ToString() == t.Tpl))
                {
                    if (left <= 0)
                    {
                        break;
                    }

                    var take = Math.Min(left, ProHideout.StackOf(item));
                    items.Add(new IdWithCount { Id = item.Id, Count = take });
                    left -= take;
                }
            }

            ProLog.Trace("scav case start " + request.Recipe + ": from stash " + string.Join(", ", items.Select(i => i.Count + " x " + i.Id)));
            var start = new HideoutScavCaseStartRequestData
            {
                Action = "HideoutScavCaseProductionStart",
                RecipeId = new MongoId(request.Recipe),
                Items = items,
                Tools = [],
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            var output = controller.ScavCaseProductionStart(pmc, start, sessionId);
            var warning = (ProHideout.Prop(output, "Warnings") as IEnumerable)?.Cast<object>().FirstOrDefault();
            if (warning != null)
            {
                response.Error = ProHideout.Prop(warning, "ErrorMessage")?.ToString() ?? "The hideout refused";
                return response;
            }

            ProLog.Info("Started scav case " + request.Recipe + ".");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("scav", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    public static ScavListResponse Collect(MongoId sessionId, CraftRequest request, ProfileHelper profiles, HideoutController controller,
        EventOutputHolder outputs, IServiceProvider services)
    {
        var response = new ScavListResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No profile";
                return response;
            }

            ProCraft.RefreshHideout(sessionId, pmc, services);
            var active = Active(pmc);
            if (active == null || active.Value.Id != request.Recipe || Left(active.Value.Entry) > 0)
            {
                response.Error = "The case is not finished";
                return response;
            }

            var before = new HashSet<string>(pmc.Inventory.Items.Select(x => x.Id.ToString()));
            var error = ProCraft.Call(controller, ["TakeProduction", "HideoutTakeProduction"], "HideoutTakeProduction", pmc, request.Recipe, sessionId, outputs.GetOutput(sessionId));
            var added = pmc.Inventory.Items.Where(x => !before.Contains(x.Id.ToString())).ToList();
            ProLog.Trace("scav case collect: the hideout added " + added.Count + " items" + (error != null ? ", warning: " + error : ""));
            if (added.Count == 0)
            {
                response.Error = error ?? "The case gave out nothing (is the stash full?)";
                return response;
            }

            ProStash.BoxNew(pmc, added, services);
            if (ProHideout.Prop(pmc.Hideout, "Production") is IDictionary running && running.Contains(new MongoId(request.Recipe)))
            {
                running.Remove(new MongoId(request.Recipe));
            }

            response.Where = "stash";
            ProLog.Info("Collected scav case " + request.Recipe + ": " + added.Count + " item(s) into the stash.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("scav", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }
}
