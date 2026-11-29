using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class TableRequest : IRequestData
{
    /// <summary>put: a stash item (with its parts). take: an item of the table.</summary>
    public string Id { get; set; } = "";
    /// <summary>put: carried items (with their parts), already taken out of the raid inventory by the client. save: the whole table.</summary>
    public List<Item>? Items { get; set; }
}

public sealed class TableResponse
{
    public bool Ok { get; set; }
    public List<Item> Table { get; set; } = [];
    /// <summary>The weapons and parts of the stash that can be put on the table.</summary>
    public List<StashEntry> Stash { get; set; } = [];
    /// <summary>take: where it went ("stash", "mail" or "both").</summary>
    public string? Where { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// The weapon table: a virtual workbench (10x10) per profile for the weapon builds screen. Weapons and parts are moved onto it from
/// the stash (or from what you carry) and back; the screen works on what lies on the table, and the client saves the table as it is
/// when the screen closes. Kept in a file next to the other state of the add-on, so nothing is lost.
/// </summary>
public static class ProWeaponTable
{
    private static readonly MongoId[] Wanted =
    [
        new MongoId("5422acb9af1c889c16000029"), // weapon
        new MongoId("5448fe124bdc2da5018b4567"), // mod
        new MongoId("5448bc234bdc2d3c308b4569"), // magazine
    ];

    private static string FileOf(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "weapontable", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    private static List<Item> Read(PmcData pmc, JsonUtil json)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                return json.Deserialize<List<Item>>(File.ReadAllText(file)) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Error("weapon table read", e);
        }

        return [];
    }

    private static void Write(PmcData pmc, List<Item> items, JsonUtil json)
    {
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, json.Serialize(items) ?? "[]");
    }

    private static bool IsRoot(Item item, HashSet<string> ids) => item.ParentId == null || !ids.Contains(item.ParentId);

    /// <summary>The item with everything in or on it, from a flat list.</summary>
    internal static List<Item> Below(List<Item> items, string rootId)
    {
        var ids = new HashSet<string> { rootId };
        bool grew;
        do
        {
            grew = false;
            foreach (var other in items)
            {
                if (other.ParentId != null && ids.Contains(other.ParentId) && ids.Add(other.Id.ToString()))
                {
                    grew = true;
                }
            }
        }
        while (grew);
        return items.Where(x => ids.Contains(x.Id.ToString())).ToList();
    }

    public static TableResponse Info(MongoId sessionId, ProfileHelper profiles, IServiceProvider services, JsonUtil json)
    {
        var response = new TableResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            response.Table = Read(pmc, json);
            var list = ProStash.List(sessionId, profiles, services);
            var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            dynamic? helper = itemHelperType == null ? null : services.GetService(itemHelperType);
            foreach (var entry in list.Items.Where(x => x.Box == null))
            {
                bool fits;
                try
                {
                    fits = helper != null && (bool)helper.IsOfBaseclasses(new MongoId(entry.Tpl), Wanted);
                }
                catch
                {
                    fits = false;
                }

                if (fits)
                {
                    response.Stash.Add(entry);
                }
            }

            ProLog.Trace("weapontable/info " + response.Table.Count + " items on the table, " + response.Stash.Count + " in the stash on offer");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("weapon table", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>A stash item (or carried items) goes onto the table.</summary>
    public static TableResponse Put(MongoId sessionId, TableRequest request, ProfileHelper profiles, JsonUtil json)
    {
        var response = new TableResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No inventory";
                return response;
            }

            var table = Read(pmc, json);
            var known = new HashSet<string>(table.Select(x => x.Id.ToString()));
            List<Item> moved;
            if (request.Items is { Count: > 0 })
            {
                moved = request.Items.Where(x => !known.Contains(x.Id.ToString())).ToList();
                var ids = new HashSet<string>(moved.Select(x => x.Id.ToString()));
                moved = moved.Select(x => IsRoot(x, ids) ? x with { ParentId = null, SlotId = null, Location = null } : x).ToList();
            }
            else
            {
                var (root, ids) = ProStash.Tree(pmc, request.Id);
                if (root == null)
                {
                    response.Error = "That item is not in the stash";
                    return response;
                }

                moved = pmc.Inventory.Items.Where(x => ids.Contains(x.Id.ToString()))
                    .GroupBy(x => x.Id.ToString()).Select(g => g.First())
                    .Select(x => x.Id == root.Id ? x with { ParentId = null, SlotId = null, Location = null } : x)
                    .ToList();
                pmc.Inventory.Items.RemoveAll(x => ids.Contains(x.Id.ToString()));
            }

            // a weapon (or part) that was folded away goes onto the table unfolded, so stocks and the like can be worked on
            var unfolded = 0;
            foreach (var item in moved)
            {
                if (item.Upd?.Foldable?.Folded == true)
                {
                    item.Upd.Foldable.Folded = false;
                    unfolded++;
                }
            }

            table.AddRange(moved);
            Write(pmc, table, json);
            ProLog.Info("Put " + moved.Count + " item(s) on the weapon table" + (unfolded > 0 ? ", " + unfolded + " unfolded." : "."));
            response.Table = table;
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("weapon table", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>An item of the table goes back into the stash (the mail when there is no room).</summary>
    public static TableResponse Take(MongoId sessionId, TableRequest request, ProfileHelper profiles, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, ItemEventRouterResponse output, JsonUtil json)
    {
        var response = new TableResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No inventory";
                return response;
            }

            var table = Read(pmc, json);
            var group = Below(table, request.Id);
            if (group.Count == 0)
            {
                response.Error = "That item is not on the table";
                return response;
            }

            response.Where = ProStash.Put(sessionId, pmc, group, services, mail, output);
            if (response.Where == "none")
            {
                response.Error = "There is no room for it";
                return response;
            }

            var ids = new HashSet<string>(group.Select(x => x.Id.ToString()));
            table.RemoveAll(x => ids.Contains(x.Id.ToString()));
            Write(pmc, table, json);
            response.Table = table;
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("weapon table", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>The weapon builds screen has changed the table (parts moved, weapons assembled): the client reports it as it is.</summary>
    public static TableResponse Save(MongoId sessionId, TableRequest request, ProfileHelper profiles, JsonUtil json)
    {
        var response = new TableResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            var items = (request.Items ?? []).GroupBy(x => x.Id.ToString()).Select(g => g.FirstOrDefault(x => x.ParentId != null) ?? g.First()).ToList(); // the same id twice: the one that sits in something (an attached part) wins over a loose copy
            var ids = new HashSet<string>(items.Select(x => x.Id.ToString()));
            items = items.Select(x => IsRoot(x, ids) ? x with { ParentId = null, SlotId = null, Location = null } : x).ToList();
            Write(pmc, items, json);
            ProLog.Info("Saved the weapon table: " + items.Count + " item(s).");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("weapon table", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
