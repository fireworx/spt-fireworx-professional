using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class RepairKitEntry
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public double Resource { get; set; }
    public double Max { get; set; }
}

public sealed class RepairKitsResponse
{
    public bool Ok { get; set; }
    public List<RepairKitEntry> Items { get; set; } = [];
    public string? Error { get; set; }
}

public sealed class RepairKitRequest : IRequestData
{
    public string Id { get; set; } = "";
    public double Resource { get; set; }
}

public sealed class RepairKitResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
}

public sealed class RepairPriceRequest : IRequestData
{
    public string Tpl { get; set; } = "";
}

public sealed class RepairPriceResponse
{
    public bool Ok { get; set; }
    public double Price { get; set; }
    public string? Error { get; set; }
}

/// <summary>The repair kits in the stash (also in the boxes), for the repair station in the raid.</summary>
public static class ProRepair
{
    // Armor repair kit, Weapon repair kit
    private static readonly string[] Kits = ["591094e086f7747caa7bb2ef", "5910968f86f77425cf569c32"];

    internal static bool InStash(Item item, List<Item> items, string stash)
    {
        var current = item;
        for (var i = 0; i < 20 && current != null; i++)
        {
            if (current.ParentId == stash)
            {
                return true;
            }

            var parent = current.ParentId;
            current = parent == null ? null : items.FirstOrDefault(x => x.Id.ToString() == parent);
        }

        return false;
    }

    public static RepairKitsResponse List(MongoId sessionId, ProfileHelper profiles, IServiceProvider services)
    {
        var response = new RepairKitsResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            var stash = pmc?.Inventory?.Stash?.ToString();
            var helperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            dynamic? helper = helperType == null ? null : services.GetService(helperType);
            if (items == null || stash == null)
            {
                response.Error = "No inventory";
                return response;
            }

            foreach (var item in items.Where(x => Kits.Contains(x.Template.ToString()) && InStash(x, items, stash)))
            {
                double max = 0;
                try
                {
                    max = (double)(helper?.GetItem(item.Template).Value.Properties.MaxRepairResource ?? 0);
                }
                catch (Exception)
                {
                    // unknown: the client takes the bigger of the two values
                }

                var resource = item.Upd?.RepairKit?.Resource ?? max;
                response.Items.Add(new RepairKitEntry { Id = item.Id.ToString(), Tpl = item.Template.ToString(), Resource = resource, Max = max > 0 ? max : resource });
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("repair kits", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>The price of an item (handbook), which the repair shop bases its cost on.</summary>
    public static RepairPriceResponse Price(RepairPriceRequest request, IServiceProvider services)
    {
        var response = new RepairPriceResponse();
        try
        {
            var helperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            dynamic? helper = helperType == null ? null : services.GetService(helperType);
            if (helper == null)
            {
                response.Error = "No item helper";
                return response;
            }

            double? price = helper.GetItemPrice(new MongoId(request.Tpl));
            response.Price = price ?? 0;
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("repair price", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>Sets what is left of a kit in the stash; an empty kit is removed.</summary>
    public static RepairKitResponse Use(MongoId sessionId, RepairKitRequest request, ProfileHelper profiles)
    {
        var response = new RepairKitResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            var stash = pmc?.Inventory?.Stash?.ToString();
            var kit = items?.FirstOrDefault(x => x.Id.ToString() == request.Id);
            if (items == null || stash == null || kit == null || !Kits.Contains(kit.Template.ToString()) || !InStash(kit, items, stash))
            {
                response.Error = "That kit is not in the stash";
                return response;
            }

            if (request.Resource <= 0.001)
            {
                items.RemoveAll(x => x.Id.ToString() == request.Id);
                ProLog.Info("Repair kit " + kit.Template + " from the stash is used up.");
            }
            else
            {
                kit.Upd ??= new Upd();
                kit.Upd.RepairKit = new UpdRepairKit { Resource = request.Resource };
                ProLog.Info("Repair kit " + kit.Template + " in the stash has " + Math.Round(request.Resource, 1) + " left.");
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("repair kit use", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
