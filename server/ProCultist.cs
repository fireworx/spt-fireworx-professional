using System.Collections;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Routers;

namespace Professional.Server;

public sealed class CultistItem
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public int Count { get; set; }
}

public sealed class CultistResponse : ProResponse
{
    public int Level { get; set; }
    /// <summary>idle (items can be put in), running, ready (the reward can be collected).</summary>
    public string State { get; set; } = "idle";
    public int Left { get; set; }
    /// <summary>What lies in the circle: the sacrifice while idle, the reward when ready.</summary>
    public List<CultistItem> Circle { get; set; } = [];
    /// <summary>Estimated value of the sacrifice in roubles.</summary>
    public double Value { get; set; }
    public string? Where { get; set; }
}

/// <summary>
/// The circle of cultists from inside a raid: items from the stash are laid into the circle, the sacrifice is started the way the
/// hideout does (the server generates the reward and its time), and the finished reward is collected into the stash.
/// </summary>
public static class ProCultist
{
    private const int CircleArea = 27;
    private const string Grid = "CircleOfCultistsGrid1";

    private static string? StashId(PmcData pmc)
    {
        var stashes = pmc.Inventory?.HideoutAreaStashes;
        return stashes != null && stashes.TryGetValue(CircleArea.ToString(), out var id) ? id.ToString() : null;
    }

    private static (string Id, object Entry)? Active(PmcData pmc)
    {
        if (ProHideout.Prop(pmc.Hideout, "Production") is not IDictionary dict)
        {
            return null;
        }

        foreach (DictionaryEntry pair in dict)
        {
            if (pair.Value != null && (bool)(ProHideout.Prop(pair.Value, "SptIsCultistCircle") ?? false))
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
        // the hideout update can reset the progress of a finished sacrifice to 0 (seen after sleeping): the start time says it as well
        var start = Convert.ToInt64(ProHideout.Prop(entry, "StartTimestamp") ?? 0L);
        if (start > 0)
        {
            // (the clock of the machine does not count: the hideout runs on raid time)
        }

        if ((bool)(ProHideout.Prop(entry, "SptIsComplete") ?? false))
        {
            left = 0;
        }

        return left <= 1 ? 0 : (int)Math.Ceiling(left);
    }

    private static List<Item> CircleRoots(PmcData pmc)
    {
        var stash = StashId(pmc);
        return stash == null ? [] : (pmc.Inventory?.Items ?? []).Where(x => x.ParentId == stash && x.SlotId == Grid).ToList();
    }

    private static HashSet<string> TreeOf(PmcData pmc, IEnumerable<Item> roots)
    {
        var ids = new HashSet<string>(roots.Select(r => r.Id.ToString()));
        bool grew;
        do
        {
            grew = false;
            foreach (var other in pmc.Inventory!.Items!)
            {
                if (other.ParentId != null && ids.Contains(other.ParentId) && ids.Add(other.Id.ToString()))
                {
                    grew = true;
                }
            }
        } while (grew);

        return ids;
    }

    private static double Price(IServiceProvider services, string tpl)
    {
        try
        {
            var type = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            dynamic? helper = type == null ? null : services.GetService(type);
            return helper == null ? 0 : Convert.ToDouble((object?)helper.GetItemPrice(new MongoId(tpl)) ?? 0.0);
        }
        catch
        {
            return 0;
        }
    }

    public static CultistResponse Info(MongoId sessionId, ProfileHelper profiles, IServiceProvider services)
    {
        var response = new CultistResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return response.NoProfile();
            }

            ProCraft.RefreshHideout(sessionId, pmc, services);
            response.Level = pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == CircleArea)?.Level ?? 0;
            var active = Active(pmc);
            if (active != null)
            {
                response.Left = Left(active.Value.Entry);
                response.State = response.Left > 0 ? "running" : "ready";
                ProLog.Trace("cultist circle " + active.Value.Id + ": progress " + ProHideout.Prop(active.Value.Entry, "Progress") + " of " + ProHideout.Prop(active.Value.Entry, "ProductionTime") + " s, start " + ProHideout.Prop(active.Value.Entry, "StartTimestamp") + ", complete " + ProHideout.Prop(active.Value.Entry, "SptIsComplete") + ", left " + response.Left + " s");
            }

            if (response.State != "running")
            {
                foreach (var item in CircleRoots(pmc))
                {
                    var count = ProHideout.StackOf(item);
                    response.Circle.Add(new CultistItem { Id = item.Id.ToString(), Tpl = item.Template.ToString(), Count = count });
                    if (response.State == "idle")
                    {
                        response.Value += Price(services, item.Template.ToString()) * count;
                    }
                }
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("cultist", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    /// <summary>Lays an item (with its parts) from the stash into the circle.</summary>
    public static CultistResponse Put(MongoId sessionId, StashTakeRequest request, ProfileHelper profiles, IServiceProvider services)
    {
        var response = new CultistResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var circle = pmc == null ? null : StashId(pmc);
            if (pmc == null || circle == null || (pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == CircleArea)?.Level ?? 0) <= 0)
            {
                response.Error = "The circle of cultists is not built";
                return response;
            }

            if (Active(pmc) != null)
            {
                response.Error = "The circle is busy";
                return response;
            }

            var (root, _) = ProStash.Tree(pmc, request.Id);
            if (root == null)
            {
                response.Error = "That item is not in the stash";
                return response;
            }

            var place = new ItemLocation { X = 0, Y = 0, R = ItemRotation.Horizontal, IsSearched = true };
            var count = root.Upd?.StackObjectsCount ?? 1;
            if (count > 1)
            {
                // of a stack one goes into the circle, the rest stays in the stash (author 2026-12-13)
                root.Upd!.StackObjectsCount = count - 1;
                pmc.Inventory!.Items!.Add(new Item { Id = new MongoId(), Template = root.Template, ParentId = circle, SlotId = Grid, Location = place, Upd = new Upd { StackObjectsCount = 1, SpawnedInSession = root.Upd.SpawnedInSession } });
                ProLog.Info("TEST cultist circle: one of the stack of " + count + " x " + root.Template + " put into the circle, " + (count - 1) + " stay in the stash - ok.");
                response.Ok = true;
                return response;
            }

            var index = pmc.Inventory!.Items!.FindIndex(x => x.Id == root.Id);
            pmc.Inventory.Items[index] = root with { ParentId = circle, SlotId = Grid, Location = place };
            ProLog.Info("Put " + root.Template + " into the circle of cultists.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("cultist", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    /// <summary>Moves everything given (circle roots with their parts) into the stash.</summary>
    private static string ToStash(MongoId sessionId, PmcData pmc, List<Item> roots, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, SPTarkov.Server.Core.Routers.EventOutputHolder outputs)
    {
        var ids = TreeOf(pmc, roots);
        var moved = pmc.Inventory!.Items!.Where(x => ids.Contains(x.Id.ToString())).ToList();
        pmc.Inventory.Items.RemoveAll(x => ids.Contains(x.Id.ToString()));
        var rootIds = new HashSet<string>(roots.Select(r => r.Id.ToString()));
        moved = moved.Select(x => rootIds.Contains(x.Id.ToString()) ? x with { ParentId = null, SlotId = null, Location = null } : x).ToList();
        return ProStash.Put(sessionId, pmc, moved, services, mail, outputs.GetOutput(sessionId));
    }

    /// <summary>Takes one item back out of the circle into the stash.</summary>
    public static CultistResponse Return(MongoId sessionId, StashTakeRequest request, ProfileHelper profiles, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, EventOutputHolder outputs)
    {
        var response = new CultistResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || Active(pmc) != null)
            {
                response.Error = pmc == null ? "No profile" : "The circle is busy";
                return response;
            }

            var root = CircleRoots(pmc).FirstOrDefault(x => x.Id.ToString() == request.Id);
            if (root == null)
            {
                response.Error = "That item is not in the circle";
                return response;
            }

            response.Where = ToStash(sessionId, pmc, [root], services, mail, outputs);
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("cultist", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    public static CultistResponse Start(MongoId sessionId, ProfileHelper profiles, HideoutController controller, IServiceProvider services)
    {
        var response = new CultistResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return response.NoProfile();
            }

            if ((pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == CircleArea)?.Level ?? 0) <= 0)
            {
                response.Error = "The circle of cultists is not built";
                return response;
            }

            if (Active(pmc) != null)
            {
                response.Error = "The circle is busy";
                return response;
            }

            var roots = CircleRoots(pmc);
            if (roots.Count == 0)
            {
                response.Error = "Nothing lies in the circle";
                return response;
            }

            var request = new HideoutCircleOfCultistProductionStartRequestData
            {
                Action = "HideoutCircleOfCultistProductionStart",
                Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
            };
            var output = controller.CircleOfCultistProductionStart(sessionId, pmc, request);
            var warning = (ProHideout.Prop(output, "Warnings") as IEnumerable)?.Cast<object>().FirstOrDefault();
            if (warning != null)
            {
                response.Error = ProHideout.Prop(warning, "ErrorMessage")?.ToString() ?? "The hideout refused";
                return response;
            }

            var active = Active(pmc);
            ProLog.Info("Started a sacrifice in the circle of cultists (" + roots.Count + " item(s), " + (active == null ? "no production found" : Left(active.Value.Entry) + " s") + ").");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("cultist", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    public static CultistResponse Collect(MongoId sessionId, ProfileHelper profiles, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, EventOutputHolder outputs)
    {
        var response = new CultistResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return response.NoProfile();
            }

            ProCraft.RefreshHideout(sessionId, pmc, services);
            var active = Active(pmc);
            if (active == null || Left(active.Value.Entry) > 0)
            {
                response.Error = "The sacrifice is not finished";
                return response;
            }

            var roots = CircleRoots(pmc);
            response.Where = roots.Count == 0 ? "none" : ToStash(sessionId, pmc, roots, services, mail, outputs);
            if (ProHideout.Prop(pmc.Hideout, "Production") is IDictionary running && running.Contains(new MongoId(active.Value.Id)))
            {
                running.Remove(new MongoId(active.Value.Id));
            }

            ProLog.Info("Collected the reward of the circle of cultists: " + roots.Count + " item(s) (" + response.Where + ").");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("cultist", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }
}
