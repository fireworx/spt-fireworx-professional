using System.Reflection;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class StashEntry
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public int Count { get; set; }
    /// <summary>How many items sit inside it (a case, a weapon's parts).</summary>
    public int Inside { get; set; }
    /// <summary>The current fill level (water left, medical uses, durability, bullets in a magazine), if it has one.</summary>
    public double? Cur { get; set; }
    /// <summary>The name the player gave this item in the game (the "Tag" of a case), if any.</summary>
    public string? Tag { get; set; }
    /// <summary>For an item inside a tagged box: that box's tag name.</summary>
    public string? Box { get; set; }
    /// <summary>The internal names of the item's base classes from the top down (Item/BarterItem/HouseholdGoods), for grouping in the window.</summary>
    public string? Path { get; set; }
}

public sealed class StashListResponse
{
    public bool Ok { get; set; }
    public List<StashEntry> Items { get; set; } = [];
    public string? Error { get; set; }
}

public sealed class StashTidyResponse
{
    public int Merged { get; set; }
    /// <summary>Stacks above their maximum (the stack setting was lowered) that were split into proper stacks: the new stacks.</summary>
    public int Split { get; set; }
    public bool Ok { get; set; }
    public int Moved { get; set; }
    public int Stayed { get; set; }
    public int Boxes { get; set; }
    public int Folded { get; set; }
    public string? Error { get; set; }
}

public sealed class StashBoxEntry
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public string? Tag { get; set; }
    public bool Box { get; set; }
    public int Inside { get; set; }
}

public sealed class StashTakeRequest : IRequestData
{
    public string Id { get; set; } = "";

    /// <summary>Only this many of a stack (0 = the whole item).</summary>
    public int Count { get; set; }
}

public sealed class StashTakeResponse
{
    public bool Ok { get; set; }
    /// <summary>The item and everything in or on it; the top item has no parent.</summary>
    public List<Item> Items { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>
/// Reading the stash from inside a raid and taking items out of it. A taken item leaves the stash and is
/// mailed (sender: the BTR driver) so the client can pick it up into the carried inventory.
/// </summary>
public sealed class StashRescueRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public List<string> Ids { get; set; } = [];
}

public static class ProStash
{
    private const string BtrDriver = "656f0f98d80a697f855d34b1";

    public static StashListResponse List(MongoId sessionId, ProfileHelper profiles, IServiceProvider services)
    {
        var response = new StashListResponse();
        try
        {
            var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            dynamic? helper = itemHelperType == null ? null : services.GetService(itemHelperType);
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No inventory";
                return response;
            }

            _templates ??= helper;
            var stash = pmc.Inventory.Stash?.ToString();
            var all = pmc.Inventory.Items;
            foreach (var item in all.Where(x => x.ParentId != null && x.ParentId == stash && x.SlotId == "hideout"))
            {
                response.Items.Add(new StashEntry
                {
                    Id = item.Id.ToString(),
                    Tpl = item.Template.ToString(),
                    Count = ProHideout.StackOf(item),
                    Inside = CountBelow(item.Id.ToString(), all),
                    Cur = Fill(item, all),
                    Tag = TagOf(item),
                    Path = PathOf(item.Template, helper),
                });

                // what lies in a container is listed too, so it can be searched and taken out one by one
                if (IsContainer(item))
                {
                    var boxId = item.Id.ToString();
                    foreach (var inner in all.Where(x => x.ParentId != null && x.ParentId == boxId))
                    {
                        response.Items.Add(new StashEntry
                        {
                            Id = inner.Id.ToString(),
                            Tpl = inner.Template.ToString(),
                            Count = ProHideout.StackOf(inner),
                            Inside = CountBelow(inner.Id.ToString(), all),
                            Cur = Fill(inner, all),
                            Box = TagOf(item),
                            Path = PathOf(inner.Template, helper),
                        });
                    }
                }
            }

            ProLog.Trace("stash/list " + response.Items.Count + " roots; " + ProHideout.Snapshot(pmc));
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stash", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    private static readonly Dictionary<string, string> Paths = new();

    /// <summary>The internal names of the base classes of a template from the top down; empty when unknown.</summary>
    private static string PathOf(MongoId template, dynamic? helper)
    {
        var key = template.ToString();
        if (Paths.TryGetValue(key, out var known))
        {
            return known;
        }

        var names = new List<string>();
        try
        {
            if (helper != null)
            {
                dynamic? node = helper.GetItem(template).Value;
                for (var i = 0; node != null && i < 12; i++)
                {
                    names.Insert(0, (string?)node.Name ?? "");
                    var parent = (MongoId)node.Parent;
                    if (parent.ToString() == "000000000000000000000000" || string.IsNullOrEmpty(parent.ToString()))
                    {
                        break;
                    }

                    node = helper.GetItem(parent).Value;
                }
            }
        }
        catch (Exception)
        {
            // unknown: no path, the window falls back to the plain category
        }

        return Paths[key] = string.Join("/", names);
    }

    internal static string? TagOf(Item item)
    {
        var name = item.Upd?.Tag?.Name;
        return string.IsNullOrWhiteSpace(name) ? null : name;
    }

    /// <summary>The item helper of the server, kept from the first call that has it (the templates tell what is a container).</summary>
    private static dynamic? _templates;

    private static readonly Dictionary<string, bool> ContainerKnown = new();

    /// <summary>An item with a grid that is no weapon, armor, rig, backpack or headwear: a case or box (see <see cref="NotBoxes"/>).</summary>
    internal static bool IsContainer(Item item)
    {
        var key = item.Template.ToString();
        if (ContainerKnown.TryGetValue(key, out var known))
        {
            return known;
        }

        var result = false;
        try
        {
            dynamic? helper = _templates;
            if (helper == null)
            {
                return false; // no helper yet: not remembered, asked again next time
            }

            dynamic template = helper.GetItem(item.Template).Value;
            var grids = template.Properties.Grids;
            result = grids != null && grids.Count > 0 && !(bool)helper.IsOfBaseclasses(item.Template, NotBoxes);
        }
        catch (Exception)
        {
            result = false;
        }

        ContainerKnown[key] = result;
        return result;
    }

    /// <summary>The item is pinned or locked in its place (right-click menu of the stash, also in the hideout): Sort and Tidy up leave it where it is.</summary>
    internal static bool IsFixed(Item item)
    {
        // the profile stores it as a number (0 free, 1 pinned, 2 locked: seen in the profile file 2026-11-24), the enum prints as a name
        var state = ProHideout.Prop(item.Upd, "PinLockState")?.ToString();
        return state != null && (state == "1" || state == "2" || state.Equals("Pinned", StringComparison.OrdinalIgnoreCase) || state.Equals("Locked", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The container carries the keep tag in its name (default "KEEP"): Tidy up and the boxes leave it alone.</summary>
    internal static bool IsKept(Item item, string? tag)
    {
        return !string.IsNullOrWhiteSpace(tag) && TagOf(item) is { } name && name.Contains(tag, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A box is a container of the stash that does not carry the keep tag: it takes what fits (since 2026-11-24 every container, before only the ones tagged "vbow").</summary>
    internal static bool IsBox(Item item, string? tag)
    {
        return IsContainer(item) && !IsKept(item, tag);
    }

    private static double? Number(object? target, string name)
    {
        var value = ProHideout.Prop(target, name);
        return value == null ? null : Convert.ToDouble(value);
    }

    /// <summary>The current fill level of an item: from its saved state, or the bullets in its magazine.</summary>
    internal static double? FillOf(Item item, List<Item> all) => Fill(item, all);

    private static double? Fill(Item item, List<Item> all)
    {
        var upd = item.Upd;
        var level = Number(ProHideout.Prop(upd, "MedKit"), "HpResource")
                    ?? Number(ProHideout.Prop(upd, "FoodDrink"), "HpPercent")
                    ?? Number(ProHideout.Prop(upd, "Resource"), "Value")
                    ?? Number(ProHideout.Prop(upd, "Repairable"), "Durability");
        if (level != null)
        {
            return level;
        }

        var bullets = all.Where(x => x.ParentId == item.Id.ToString() && x.SlotId == "cartridges").Sum(ProHideout.StackOf);
        return bullets > 0 ? bullets : null;
    }

    private static int CountBelow(string id, List<Item> all)
    {
        var seen = new HashSet<string> { id };
        var queue = new Queue<string>([id]);
        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            foreach (var child in all.Where(x => x.ParentId == current))
            {
                if (seen.Add(child.Id.ToString()))
                {
                    queue.Enqueue(child.Id.ToString());
                }
            }
        }

        return seen.Count - 1;
    }

    internal static (Item? Root, HashSet<string> Ids) Tree(PmcData? pmc, string id)
    {
        var items = pmc?.Inventory?.Items;
        var stash = pmc?.Inventory?.Stash?.ToString();
        var root = items?.FirstOrDefault(x => x.Id.ToString() == id && x.ParentId == stash && x.SlotId == "hideout");
        if (root == null && items != null)
        {
            // an item inside a container of the stash
            root = items.FirstOrDefault(x => x.Id.ToString() == id && x.ParentId != null
                && items.Any(b => b.Id.ToString() == x.ParentId && b.ParentId == stash && b.SlotId == "hideout" && IsContainer(b)));
        }

        var ids = new HashSet<string>();
        if (root == null || items == null)
        {
            return (null, ids);
        }

        ids.Add(root.Id.ToString());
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
        } while (grew);

        return (root, ids);
    }

    /// <summary>Hands out an item from the stash. It stays there until the client confirms with Remove.</summary>
    public static StashTakeResponse Take(MongoId sessionId, StashTakeRequest request, ProfileHelper profiles)
    {
        var response = new StashTakeResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var (root, ids) = Tree(pmc, request.Id);
            if (pmc?.Inventory?.Items == null || root == null)
            {
                response.Error = "That item is not in the stash";
                return response;
            }

            var part = request.Count > 0 && ids.Count == 1 && (root.Upd?.StackObjectsCount ?? 1) > request.Count;
            response.Items = pmc.Inventory.Items.Where(x => ids.Contains(x.Id.ToString()))
                .GroupBy(x => x.Id.ToString()).Select(g => g.First())
                .Select(x => x.Id == root.Id ? x with { ParentId = null, SlotId = null, Location = null, Upd = part ? new Upd { StackObjectsCount = request.Count, SpawnedInSession = root.Upd?.SpawnedInSession } : x.Upd } : x)
                .ToList();
            ProLog.Trace("stash/take " + root.Template + ": handed out " + response.Items.Count + " items (" + ids.Count + " ids)");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stash", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>The client has the item in its inventory now: it leaves the stash.</summary>
    public static StashTakeResponse Remove(MongoId sessionId, StashTakeRequest request, ProfileHelper profiles)
    {
        var response = new StashTakeResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var (root, ids) = Tree(pmc, request.Id);
            if (pmc?.Inventory?.Items == null || root == null)
            {
                response.Error = "That item is not in the stash";
                return response;
            }

            if (request.Count > 0 && ids.Count == 1 && (root.Upd?.StackObjectsCount ?? 1) > request.Count)
            {
                root.Upd!.StackObjectsCount = root.Upd.StackObjectsCount - request.Count;
                ProLog.Info("Took " + request.Count + " of " + root.Template + " out of the stash (stack stays).");
                response.Ok = true;
                return response;
            }

            ProLog.Trace("stash/remove " + root.Template + " (" + ids.Count + " ids) before: " + ProHideout.Snapshot(pmc));
            pmc.Inventory.Items.RemoveAll(x => ids.Contains(x.Id.ToString()));
            ProLog.Info("Took " + root.Template + " out of the stash (" + ids.Count + " items).");
            ProLog.Trace("stash/remove after: " + ProHideout.Snapshot(pmc));
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stash", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>
    /// Puts carried items into the stash (the hideout finds a free place for them). What does not fit is
    /// mailed instead. Returns "stash", "mail" or "both".
    /// </summary>
    public static string Put(MongoId sessionId, PmcData pmc, List<Item> items, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, ItemEventRouterResponse output)
    {
        // the inventory helper is looked up by name, so its exact namespace does not matter
        var helperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "InventoryHelper" && t.IsClass);
        var inventory = helperType == null ? null : services.GetService(helperType);
        if (inventory == null)
        {
            ProLog.Trace("send: no InventoryHelper found, mailing the items");
        }

        var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
        var itemHelper = itemHelperType == null ? null : services.GetService(itemHelperType);

        // An item id must exist once in the profile. Items that were carried from the start of the raid are still in
        // the profile's equipment under their id: give those a new id for the stash instead of dropping them.
        var present = new HashSet<string>((pmc.Inventory?.Items ?? []).Select(x => x.Id.ToString()));
        var seen = new HashSet<string>();
        var renamed = new Dictionary<string, string>();
        var distinct = new List<Item>();
        foreach (var item in items)
        {
            var id = item.Id.ToString();
            if (!seen.Add(id))
            {
                ProLog.Trace("send: item " + id + " (" + item.Template + ") came twice, the second one is left out");
                continue;
            }

            if (present.Contains(id))
            {
                renamed[id] = new MongoId().ToString();
            }

            distinct.Add(item);
        }

        if (renamed.Count > 0)
        {
            ProLog.Trace("send: " + renamed.Count + " item ids were already in the profile and got new ids");
        }

        items = distinct.Select(item =>
        {
            var id = item.Id.ToString();
            var parent = item.ParentId != null && renamed.TryGetValue(item.ParentId, out var movedParent) ? movedParent : item.ParentId;
            return renamed.TryGetValue(id, out var fresh)
                ? item with { Id = new MongoId(fresh), ParentId = parent }
                : parent != item.ParentId ? item with { ParentId = parent } : item;
        }).ToList();
        var all = items.ToDictionary(x => x.Id.ToString());
        var roots = items.Where(x => x.ParentId == null || !all.ContainsKey(x.ParentId)).ToList();
        var failed = new List<Item>();
        var placed = 0;
        foreach (var root in roots)
        {
            var group = new List<Item> { root };
            var ids = new HashSet<string> { root.Id.ToString() };
            for (var i = 0; i < group.Count; i++)
            {
                foreach (var child in items.Where(x => x.ParentId == group[i].Id.ToString()))
                {
                    if (ids.Add(child.Id.ToString()))
                    {
                        group.Add(child);
                    }
                }
            }

            var top = root with { ParentId = null, SlotId = null, Location = null };
            group[0] = top;
            if (inventory != null && TryBox(pmc, group, inventory, itemHelper))
            {
                placed++;
            }
            else if (inventory != null && TryGrid(pmc, group, inventory))
            {
                placed++;
            }
            else if (inventory != null && TryPlace(sessionId, pmc, group, inventory, output))
            {
                placed++;
            }
            else
            {
                failed.AddRange(group);
            }
        }

        ProLog.Trace("send: " + placed + " of " + roots.Count + " roots went into the stash; " + ProHideout.Snapshot(pmc));
        if (failed.Count > 0)
        {
            mail.SendDirectNpcMessageToPlayer(sessionId, BtrDriver,
                SPTarkov.Server.Core.Models.Enums.MessageType.MessageWithItems,
                "Your items from the raid (the stash had no room).", failed, ProMailKeep.Seconds(sessionId));
        }

        return roots.Count == 0 ? "none" : failed.Count == 0 ? "stash" : placed == 0 ? "mail" : "both";
    }

    /// <summary>
    /// Tries to lay an item (with its parts) into one of the boxes of the stash (items with the box tag in their name) whose
    /// first grid allows it and has a free place. Returns false when none takes it, then it goes into the stash itself.
    /// The helpers are used through their names, anything unexpected just means "not placed".
    /// </summary>
    private static bool TryBox(PmcData pmc, List<Item> group, object inventory, object? itemHelper, bool tidy = false)
    {
        try
        {
            var tag = ProRules.Config.KeepTag;
            var items = pmc.Inventory?.Items;
            var stash = pmc.Inventory?.Stash?.ToString();
            if (itemHelper == null || items == null)
            {
                return false;
            }

            _templates ??= itemHelper;
            dynamic inv = inventory;
            dynamic helper = itemHelper;
            var tpl = group[0].Template;
            // the boxes with the narrowest filters first, so a box that takes anything does not swallow what a special one is for
            var candidates = items.Where(b => b.ParentId != null && b.ParentId == stash && b.SlotId == "hideout" && IsBox(b, tag)).ToList();
            var order = new Dictionary<string, int>();
            foreach (var candidate in candidates)
            {
                order[candidate.Id.ToString()] = Breadth(candidate.Template, helper);
            }

            foreach (var box in candidates.OrderBy(b => order[b.Id.ToString()]).ToList())
            {
                dynamic template = helper.GetItem(box.Template).Value;
                dynamic grid = null!;
                foreach (var candidate in template.Properties.Grids)
                {
                    grid = candidate;
                    break;
                }

                if (grid == null || !GridAccepts(grid, tpl, helper))
                {
                    continue;
                }

                int horizontal = (int)grid.Properties.CellsH;
                int vertical = (int)grid.Properties.CellsV;
                int[,] map = inv.GetContainerMap(horizontal, vertical, items, box.Id);
                string slot = grid.Name;
                dynamic result = inv.PlaceItemInContainer(map, group, box.Id.ToString(), slot);
                if ((bool?)result.Success != true)
                {
                    continue;
                }

                if (!tidy)
                {
                    // items sent to the stash lose their found-in-raid mark like everything that is put there; tidying leaves it
                    foreach (var part in group)
                    {
                        part.Upd ??= new Upd();
                        part.Upd.SpawnedInSession = (bool)helper.IsOfBaseclass(part.Template, new MongoId("5485a8684bdc2da71d8b4567")) ? null : false;
                    }
                }

                items.AddRange(group);
                if (!tidy)
                {
                    ProLog.Info("Put " + tpl + " into the box \"" + TagOf(box) + "\" (" + box.Template + ", " + order[box.Id.ToString()] + " allowed kinds).");
                }

                return true;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stash box", e.InnerException ?? e);
        }

        return false;
    }

    private static readonly Dictionary<string, int> BreadthOf = new();

    /// <summary>How much a box's first grid allows: the number of allowed kinds over its filters, a large number when it allows everything.</summary>
    private static int Breadth(MongoId template, dynamic helper)
    {
        var key = template.ToString();
        if (BreadthOf.TryGetValue(key, out var known))
        {
            return known;
        }

        var breadth = 100000;
        try
        {
            dynamic item = helper.GetItem(template).Value;
            foreach (var grid in item.Properties.Grids)
            {
                var filters = grid.Properties.Filters;
                if (filters != null)
                {
                    var sum = 0;
                    foreach (var filter in filters)
                    {
                        List<MongoId> allow = ToList(filter.Filter);
                        if (allow.Count == 0)
                        {
                            sum = 100000;
                            break;
                        }

                        sum += allow.Count;
                    }

                    breadth = sum == 0 ? 100000 : sum;
                }

                break;
            }
        }
        catch (Exception)
        {
            // unknown: treated as wide
        }

        BreadthOf[key] = breadth;
        return breadth;
    }

    // weapons, armor, rigs, backpacks and headwear have grids too but are no boxes
    private static readonly MongoId[] NotBoxes =
    [
        new MongoId("5422acb9af1c889c16000029"), new MongoId("5448e54d4bdc2dcc718b4568"), new MongoId("5448e5284bdc2dcb718b4567"),
        new MongoId("5448e53e4bdc2d60728b4567"), new MongoId("5a341c4686f77469e155819e"), new MongoId("57bef4c42459772e8d35a53b"),
    ];

    /// <summary>Lays one loose stash item (with everything in or on it) into a fitting box. False when no box takes it.</summary>
    private static bool MoveToBox(PmcData pmc, Item root, object inventory, object itemHelper)
    {
        var items = pmc.Inventory!.Items!;
        var group = new List<Item> { root };
        var ids = new HashSet<string> { root.Id.ToString() };
        for (var i = 0; i < group.Count; i++)
        {
            foreach (var child in items.Where(x => x.ParentId == group[i].Id.ToString()).ToList())
            {
                if (ids.Add(child.Id.ToString()))
                {
                    group.Add(child);
                }
            }
        }

        // out of the stash first (its place becomes free), back if no box takes it
        items.RemoveAll(x => ids.Contains(x.Id.ToString()));
        var copy = group.Select((x, i) => i == 0 ? x with { ParentId = null, SlotId = null, Location = null } : x).ToList();
        if (TryBox(pmc, copy, inventory, itemHelper, true))
        {
            return true;
        }

        items.AddRange(group);
        return false;
    }

    /// <summary>Lays freshly arrived stash items (a collected craft) into the boxes, like Put does for sent items.</summary>
    public static int BoxNew(PmcData pmc, IEnumerable<Item> added, IServiceProvider services)
    {
        var moved = 0;
        try
        {
            var stash = pmc.Inventory?.Stash?.ToString();
            var tag = ProRules.Config.KeepTag;
            var helperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "InventoryHelper" && t.IsClass);
            var inventory = helperType == null ? null : services.GetService(helperType);
            var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            var itemHelper = itemHelperType == null ? null : services.GetService(itemHelperType);
            if (stash == null || inventory == null || itemHelper == null)
            {
                return 0;
            }

            _templates ??= itemHelper;
            foreach (var root in added.Where(x => x.ParentId == stash && x.SlotId == "hideout" && !IsBox(x, tag) && !IsKept(x, tag) && !IsFixed(x)).ToList())
            {
                if (MoveToBox(pmc, root, inventory, itemHelper))
                {
                    moved++;
                }
            }

            if (moved > 0)
            {
                ProLog.Info("A collected craft: " + moved + " item(s) went into boxes.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("box new", e);
        }

        return moved;
    }

    /// <summary>
    /// Tidy up: every loose item in the stash that fits into a box (any container without the keep tag, see TryBox) is laid into it. The rest stays where it is;
    /// what carries the keep tag in its name (default "KEEP") is not touched.
    /// </summary>
    public static StashTidyResponse Tidy(MongoId sessionId, ProfileHelper profiles, IServiceProvider services)
    {
        var response = new StashTidyResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            var stash = pmc?.Inventory?.Stash?.ToString();
            var tag = ProRules.Config.KeepTag;
            if (pmc == null || items == null || stash == null)
            {
                response.Error = "No inventory";
                return response;
            }

            var helperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "InventoryHelper" && t.IsClass);
            var inventory = helperType == null ? null : services.GetService(helperType);
            var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            var itemHelper = itemHelperType == null ? null : services.GetService(itemHelperType);
            if (inventory == null || itemHelper == null)
            {
                response.Error = "The inventory helpers were not found";
                return response;
            }

            _templates ??= itemHelper;
            var empty = items.Where(i => i.Upd?.StackObjectsCount != null && i.Upd.StackObjectsCount <= 0 && ProRepair.InStash(i, items, stash)).ToList();
            if (empty.Count > 0)
            {
                // a stack with the count 0 (a rouble item with 0 was seen, author 2026-11-27) is no item: it goes, with whatever sits in it
                var doomed = new HashSet<string>(empty.Select(e => e.Id.ToString()));
                bool grew;
                do
                {
                    grew = false;
                    foreach (var other in items)
                    {
                        if (other.ParentId != null && doomed.Contains(other.ParentId) && doomed.Add(other.Id.ToString()))
                        {
                            grew = true;
                        }
                    }
                }
                while (grew);
                items.RemoveAll(i => doomed.Contains(i.Id.ToString()));
                ProLog.Info("Tidy up: " + empty.Count + " empty stack(s) (count 0) removed.");
            }

            response.Split = SplitOversize(sessionId, pmc, items, stash, itemHelper, inventory);
            response.Merged = MergeConsumables(items, stash, itemHelper) + MergeStacks(items, stash, itemHelper);
            response.Folded = FoldAway(items, stash, itemHelper);
            response.Boxes = items.Count(b => b.ParentId == stash && b.SlotId == "hideout" && IsBox(b, tag));
            var kept = items.Count(b => b.ParentId == stash && b.SlotId == "hideout" && IsKept(b, tag));
            // loose = everything at the top of the stash that is no box and carries no keep tag
            foreach (var root in items.Where(x => x.ParentId == stash && x.SlotId == "hideout" && !IsBox(x, tag) && !IsKept(x, tag) && !IsFixed(x)).ToList())
            {
                if (MoveToBox(pmc, root, inventory, itemHelper))
                {
                    response.Moved++;
                }
                else
                {
                    response.Stayed++;
                }
            }

            ProLog.Info("Tidy up: " + response.Merged + " consumable(s)/stack(s) merged, " + response.Split + " new stack(s) from stacks above the maximum, " + response.Folded + " folded, " + response.Moved + " items went into " + response.Boxes + " box(es), " + response.Stayed + " stayed in the stash, " + kept + " item(s) tagged " + tag + " left alone.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stash tidy", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>
    /// "Sort stash" (author 2026-11-24, like the stash outside the raid): every item at the top of the stash is taken out and put back from the top left,
    /// in the order they lay (row by row), so the gaps close and everything is pushed up. Only the places change. Items that cannot be put back (should
    /// not happen) mean the profile is restored as it was.
    /// </summary>
    public static StashTidyResponse Compact(MongoId sessionId, ProfileHelper profiles, IServiceProvider services)
    {
        var response = new StashTidyResponse();
        List<Item>? items = null;
        List<Item>? backup = null;
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            items = pmc?.Inventory?.Items;
            var stash = pmc?.Inventory?.Stash?.ToString();
            if (pmc == null || items == null || stash == null)
            {
                response.Error = "No inventory";
                return response;
            }

            var helperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "InventoryHelper" && t.IsClass);
            dynamic? inv = helperType == null ? null : services.GetService(helperType);
            var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            dynamic? itemHelper = itemHelperType == null ? null : services.GetService(itemHelperType);
            var stashItem = items.FirstOrDefault(x => x.Id.ToString() == stash);
            if (inv == null || itemHelper == null || stashItem == null)
            {
                response.Error = "The inventory helpers or the stash were not found";
                return response;
            }

            dynamic template = itemHelper.GetItem(stashItem.Template).Value;
            dynamic grid = null!;
            foreach (var candidate in template.Properties.Grids)
            {
                grid = candidate;
                break;
            }

            int horizontal = (int)grid.Properties.CellsH;
            int vertical = (int)grid.Properties.CellsV;
            double Cell(Item item, string axis) => Number(item.Location, axis) ?? 0;
            // the order (author 2026-11-27, the stash was a mess): by group (as in the stash search: containers, weapon parts, weapons, ammo, medical, food, materials, valuables, keys, gear, barter),
            // then by kind (the base classes), then the same kind together, the fullest stack first; what was in the same place before only decides between equals
            var roots = items.Where(x => x.ParentId == stash && x.SlotId == "hideout" && !IsFixed(x))
                .OrderBy(x => SortRank(PathOf(x.Template, itemHelper)))
                .ThenBy(x => PathOf(x.Template, itemHelper))
                .ThenBy(x => x.Template.ToString())
                .ThenByDescending(x => x.Upd?.StackObjectsCount ?? 0)
                .ThenBy(x => Cell(x, "Y")).ThenBy(x => Cell(x, "X")).ToList();
            backup = items.ToList();
            var groups = new List<List<Item>>();
            var removed = new HashSet<string>();
            foreach (var root in roots)
            {
                var group = new List<Item> { root };
                for (var i = 0; i < group.Count; i++)
                {
                    foreach (var child in items.Where(x => x.ParentId == group[i].Id.ToString()).ToList())
                    {
                        if (removed.Add(child.Id.ToString()))
                        {
                            group.Add(child);
                        }
                    }
                }

                removed.Add(root.Id.ToString());
                groups.Add(group);
            }

            var before = roots.ToDictionary(x => x.Id.ToString(), x => (X: Cell(x, "X"), Y: Cell(x, "Y")));
            items.RemoveAll(x => removed.Contains(x.Id.ToString()));
            foreach (var group in groups)
            {
                var copy = group.Select((x, i) => i == 0 ? x with { ParentId = null, SlotId = null, Location = null } : x).ToList();
                int[,] map = inv.GetContainerMap(horizontal, vertical, items, stashItem.Id);
                dynamic placed = inv.PlaceItemInContainer(map, copy, stashItem.Id.ToString(), "hideout");
                if ((bool?)placed.Success != true)
                {
                    items.Clear();
                    items.AddRange(backup);
                    response.Error = "An item could not be put back (" + group[0].Template + "), nothing was changed";
                    ProLog.Info("Sort stash: " + response.Error + ".");
                    return response;
                }

                items.AddRange(copy);
                var now = copy[0];
                if (before.TryGetValue(now.Id.ToString(), out var was) && (Cell(now, "X") != was.X || Cell(now, "Y") != was.Y))
                {
                    response.Moved++;
                }
                else
                {
                    response.Stayed++;
                }
            }

            // the containers of the stash (cases with one grid): what lies in them is pushed up the same way (author 2026-11-24: sort works inside the boxes too)
            _templates ??= itemHelper;
            var inStash = new HashSet<string>(items.Where(x => x.ParentId == stash && x.SlotId == "hideout").Select(x => x.Id.ToString()));
            for (var grew = true; grew;)
            {
                grew = false;
                foreach (var item in items)
                {
                    if (item.ParentId != null && inStash.Contains(item.ParentId) && inStash.Add(item.Id.ToString()))
                    {
                        grew = true;
                    }
                }
            }

            var insideMoved = 0;
            var boxesSorted = 0;
            foreach (var box in items.Where(x => inStash.Contains(x.Id.ToString()) && IsContainer(x)).ToList())
            {
                dynamic boxTemplate = itemHelper.GetItem(box.Template).Value;
                var boxGrids = boxTemplate.Properties.Grids;
                if (boxGrids == null || boxGrids.Count != 1)
                {
                    continue; // several grids: which one an item lies in is not known to the map, left as it is
                }

                dynamic boxGrid = null!;
                foreach (var candidate in boxGrids)
                {
                    boxGrid = candidate;
                    break;
                }

                string boxSlot = boxGrid.Name;
                int boxH = (int)boxGrid.Properties.CellsH;
                int boxV = (int)boxGrid.Properties.CellsV;
                var boxId = box.Id.ToString();
                var contents = items.Where(x => x.ParentId == boxId && x.SlotId == boxSlot && !IsFixed(x)).OrderBy(x => Cell(x, "Y")).ThenBy(x => Cell(x, "X")).ToList();
                if (contents.Count == 0)
                {
                    continue;
                }

                var innerGroups = new List<List<Item>>();
                var innerRemoved = new HashSet<string>();
                foreach (var root in contents)
                {
                    var group = new List<Item> { root };
                    for (var i = 0; i < group.Count; i++)
                    {
                        foreach (var child in items.Where(x => x.ParentId == group[i].Id.ToString()).ToList())
                        {
                            if (innerRemoved.Add(child.Id.ToString()))
                            {
                                group.Add(child);
                            }
                        }
                    }

                    innerRemoved.Add(root.Id.ToString());
                    innerGroups.Add(group);
                }

                var innerBefore = contents.ToDictionary(x => x.Id.ToString(), x => (X: Cell(x, "X"), Y: Cell(x, "Y")));
                items.RemoveAll(x => innerRemoved.Contains(x.Id.ToString()));
                var addedIds = new List<string>();
                var moved = 0;
                var failed = false;
                foreach (var group in innerGroups)
                {
                    var copy = group.Select((x, i) => i == 0 ? x with { ParentId = null, SlotId = null, Location = null } : x).ToList();
                    int[,] map = inv.GetContainerMap(boxH, boxV, items, box.Id);
                    dynamic placed = inv.PlaceItemInContainer(map, copy, boxId, boxSlot);
                    if ((bool?)placed.Success != true)
                    {
                        // a tightly packed container may not take its items again in this order: this container is left as it was, the others go on
                        ProLog.Info("Sort stash: container " + box.Template + " left as it was (" + group[0].Template + " did not fit again in this order).");
                        failed = true;
                        break;
                    }

                    items.AddRange(copy);
                    addedIds.AddRange(copy.Select(x => x.Id.ToString()));
                    var inner = copy[0];
                    if (innerBefore.TryGetValue(inner.Id.ToString(), out var innerWas) && (Cell(inner, "X") != innerWas.X || Cell(inner, "Y") != innerWas.Y))
                    {
                        moved++;
                    }
                }

                if (failed)
                {
                    var back = new HashSet<string>(addedIds);
                    items.RemoveAll(x => back.Contains(x.Id.ToString()));
                    foreach (var group in innerGroups)
                    {
                        items.AddRange(group);
                    }

                    continue;
                }

                insideMoved += moved;
                boxesSorted++;
            }

            response.Moved += insideMoved;
            response.Boxes = boxesSorted;
            ProLog.Info("Sort stash: " + response.Moved + " of " + roots.Count + " items moved up, " + response.Stayed + " stayed where they were; inside " + boxesSorted + " container(s) " + insideMoved + " item(s) moved up.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            if (items != null && backup != null)
            {
                items.Clear();
                items.AddRange(backup);
            }

            ProLog.Error("stash compact (profile restored)", e.InnerException ?? e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    // folds in a slot (the stock) and nothing is in that slot
    private static bool Bare(Item item, List<Item> items, SPTarkov.Server.Core.Helpers.Items.ItemHelper itemHelper)
    {
        dynamic props = itemHelper.GetItem(item.Template).Value.Properties;
        string slot = props?.FoldedSlot?.ToString() ?? "";
        var id = item.Id.ToString();
        return slot.Length > 0 && !items.Any(other => other.ParentId == id && other.SlotId == slot);
    }

    /// <summary>Weapons that are marked folded without the part that folds are unfolded again; returns how many.</summary>
    internal static int UnfoldBare(List<Item> items, SPTarkov.Server.Core.Helpers.Items.ItemHelper itemHelper)
    {
        var count = 0;
        foreach (var item in items.Where(i => i.Upd?.Foldable?.Folded == true).ToList())
        {
            try
            {
                if (itemHelper.IsOfBaseclass(item.Template, BaseClasses.WEAPON) && Bare(item, items, itemHelper))
                {
                    item.Upd!.Foldable!.Folded = false;
                    count++;
                }
            }
            catch (Exception e)
            {
                ProLog.Error("unfold a bare weapon", e);
            }
        }

        if (count > 0)
        {
            ProLog.Info("TEST stash fold: " + count + " weapon(s) folded without their stock are unfolded again - ok.");
        }

        return count;
    }

    /// <summary>
    /// Folds what can be folded and is worth it: empty backpacks and vests (only those the Foldables mod made foldable)
    /// and weapons that the game lets fold. Returns how many were folded.
    /// </summary>
    /// <summary>True when the MergeConsumables mod (Lacyway) is loaded on the server.</summary>
    private static bool MergeConsumablesLoaded => AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "MergeConsumablesServer");

    /// <summary>
    /// With the MergeConsumables mod installed (author 2026-11-25): tidying up merges what that mod merges by drag and drop. Items of one kind in the stash with a limited
    /// number of uses (medical items: HpResource, food and drink: HpPercent) are poured together: the fullest partial item is filled from the emptiest ones until it is
    /// full, then the next; an item that is down to less than one use is removed. Returns how many items were used up that way.
    /// </summary>
    private static int MergeConsumables(List<Item> items, string stash, dynamic itemHelper)
    {
        if (!MergeConsumablesLoaded)
        {
            return 0;
        }

        var removed = 0;
        try
        {
            foreach (var group in items.Where(i => i.Upd != null && (i.Upd.MedKit != null || i.Upd.FoodDrink != null) && ProRepair.InStash(i, items, stash)).GroupBy(i => i.Template).ToList())
            {
                if (group.Count() < 2)
                {
                    continue;
                }

                dynamic props = itemHelper.GetItem(group.Key).Value.Properties;
                var meds = group.First().Upd!.MedKit != null;
                double max = meds ? (double)(props?.MaxHpResource ?? 0) : (double)(props?.MaxResource ?? 0);
                if (max <= 0)
                {
                    continue;
                }

                double Get(Item i) => meds ? i.Upd!.MedKit!.HpResource ?? max : i.Upd!.FoodDrink!.HpPercent ?? max;
                void Set(Item i, double v)
                {
                    if (meds)
                    {
                        i.Upd!.MedKit!.HpResource = v;
                    }
                    else
                    {
                        i.Upd!.FoodDrink!.HpPercent = v;
                    }
                }

                var partial = group.Where(i => Get(i) < max).OrderByDescending(Get).ToList();
                while (partial.Count >= 2)
                {
                    var target = partial[0];
                    var source = partial[partial.Count - 1];
                    var move = Math.Min(Get(source), max - Get(target));
                    if (move <= 0)
                    {
                        partial.RemoveAt(0);
                        continue;
                    }

                    Set(target, Get(target) + move);
                    Set(source, Get(source) - move);
                    if (Get(source) < 1d)
                    {
                        items.Remove(source);
                        partial.Remove(source);
                        removed++;
                    }

                    if (Get(target) >= max)
                    {
                        partial.Remove(target);
                    }
                    else
                    {
                        partial = partial.OrderByDescending(Get).ToList();
                    }
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("tidy merge consumables", e);
        }

        return removed;
    }

    private static readonly string[][] SortGroups =
    [
        ["container", "case", "junkbox", "pouch"],
        ["mod", "magazine", "flashhider", "muzzle", "sight", "scope", "stock", "handguard", "grip", "receiver", "barrel", "bipod", "mount", "silencer", "suppressor", "gasblock", "foregrip", "device", "chargehandle", "launcher"],
        ["weapon", "rifle", "sniper", "smg", "pistol", "shotgun", "machinegun", "marksman", "carbine", "revolver", "knife", "melee"],
        ["ammo", "bullet", "cartridge", "ammobox"],
        ["meds", "medkit", "medicine", "medical", "drug", "stim", "stimulator", "injector", "painkiller", "bandage", "surgical", "splint"],
        ["food", "drink", "household", "water", "beverage"],
        ["buildingmaterial", "electronics", "energy", "flammable", "tool", "lubricant", "battery"],
        ["jewelry", "valuable", "money", "currency"],
        ["key", "keycard", "mechanicalkey", "info"],
        ["armor", "armored", "chestrig", "vest", "backpack", "headwear", "helmet", "eyewear", "facecover", "headphones", "armband", "visor", "equipment", "special"],
        ["barteritem", "barter", "other"],
    ];

    /// <summary>The rank of the group of an item from the internal names of its base classes (the same groups as the stash search of the client).</summary>
    private static int SortRank(string path)
    {
        var names = (path ?? "").Split('/').Select(x => new string(x.Where(char.IsLetter).ToArray()).ToLowerInvariant()).Where(x => x.Length > 0).ToList();
        for (var g = 0; g < SortGroups.Length; g++)
        {
            foreach (var word in SortGroups[g])
            {
                if (names.Any(n => n == word || (word.Length > 4 && n.Contains(word))))
                {
                    return g;
                }
            }
        }

        return SortGroups.Length;
    }

    private const string AmmoBase = "5485a8684bdc2da71d8b4567";
    private const string BarterBase = "5448eb774bdc2d0a728b4567";
    private const string MoneyBase = "543be5dd4bdc2deb348b4569";
    private static readonly string[] FoodBases = ["5448e8d04bdc2ddf718b4569", "5448e8d64bdc2dce718b4568"];
    private static readonly string[] MedBases = ["5448f3ac4bdc2dce718b4569", "5448f3a14bdc2d27728b4569", "5448f3a64bdc2d60728b456a"];
    /// <summary>Roubles, dollars and euros stack up to this many (author 2026-11-27, set in the client for the game).</summary>
    public const double MoneyStackMax = 500000;

    /// <summary>
    /// Tidy up also merges stacks (author 2026-11-27): items of one kind that stack (ammunition, money, grenades ...) and lie loose in the stash or in a container of it are poured together up to the maximum
    /// stack size; for ammunition that is the original size times the Ammo Stack Multiplier of the client. Ammunition in magazines and weapons is left alone. Returns how many stacks were used up.
    /// </summary>
    /// <summary>The largest stack of an item kind: the database size, ammunition times the Ammo Stack Multiplier, barter items (database size 1) the Barter Stack Multiplier.</summary>
    private static double StackMax(dynamic itemHelper, MongoId template)
    {
        dynamic props = itemHelper.GetItem(template).Value.Properties;
        double max = Convert.ToDouble(props?.StackMaxSize ?? 1);
        if ((bool)itemHelper.IsOfBaseclass(template, new MongoId(AmmoBase)))
        {
            max *= Math.Max(1, ProRules.AmmoStacks);
        }
        else if ((bool)itemHelper.IsOfBaseclass(template, new MongoId(BarterBase)))
        {
            max = Math.Max(max, ProRules.BarterStacks);
        }
        else if ((bool)itemHelper.IsOfBaseclass(template, new MongoId(MoneyBase)))
        {
            max = MoneyStackMax;
        }
        else if (FoodBases.Any(b => (bool)itemHelper.IsOfBaseclass(template, new MongoId(b))))
        {
            // food and medicine stack only when used up in one go (no fill level)
            if (Convert.ToDouble(props?.MaxResource ?? 0) <= 1.01)
            {
                max = Math.Max(max, ProRules.FoodStacks);
            }
        }
        else if (MedBases.Any(b => (bool)itemHelper.IsOfBaseclass(template, new MongoId(b))))
        {
            if (Convert.ToDouble(props?.MaxHpResource ?? 0) <= 1.01)
            {
                max = Math.Max(max, ProRules.MedStacks);
            }
        }

        return max;
    }

    /// <summary>
    /// A player may lower the stack setting (Ammo or Barter Stack Multiplier) while stacks above the new maximum exist: the game takes such a stack as invalid. Tidy up splits it (author 2026-11-27): the stack keeps
    /// the maximum, the rest goes into new stacks that the hideout lays into the stash. Ammunition in magazines and weapons is left alone. Returns the number of new stacks.
    /// </summary>
    private static int SplitOversize(MongoId sessionId, PmcData pmc, List<Item> items, string stash, dynamic itemHelper, object inventory)
    {
        var created = 0;
        try
        {
            var byId = items.GroupBy(i => i.Id.ToString()).ToDictionary(g => g.Key, g => g.First());
            bool Loose(Item i)
            {
                if (i.ParentId == stash)
                {
                    return i.SlotId == "hideout";
                }

                if (i.ParentId == null || !byId.TryGetValue(i.ParentId, out var parent))
                {
                    return false;
                }

                try
                {
                    dynamic props = itemHelper.GetItem(parent.Template).Value.Properties;
                    return props != null && props.Grids != null && ((System.Collections.ICollection)props.Grids).Count > 0;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            // AddItemToStash writes into output.ProfileChanges[session]: an empty response made it throw (log 21:13)
            var output = new ItemEventRouterResponse { Warnings = [], ProfileChanges = new() { [sessionId] = new ProfileChange { Items = new ItemChanges { NewItems = [], ChangedItems = [], DeletedItems = [] } } } };
            foreach (var item in items.Where(i => i.Upd?.StackObjectsCount != null && i.Upd.StackObjectsCount > 1 && i.SlotId != "cartridges" && ProRepair.InStash(i, items, stash) && Loose(i)).ToList())
            {
                var max = StackMax(itemHelper, item.Template);
                var count = item.Upd!.StackObjectsCount!.Value;
                if (max < 1 || count <= max)
                {
                    continue;
                }

                item.Upd.StackObjectsCount = max;
                var rest = count - max;
                while (rest > 0)
                {
                    var chunk = Math.Min(max, rest);
                    var copy = new Item { Id = new MongoId(), Template = item.Template, Upd = new Upd { StackObjectsCount = chunk } };
                    if (TryPlace(sessionId, pmc, new List<Item> { copy }, inventory, output))
                    {
                        created++;
                    }
                    else
                    {
                        item.Upd.StackObjectsCount += chunk; // no room for the new stack: it stays in the old one
                        ProLog.Info("Tidy up: no room for a new stack of " + item.Template + ", " + chunk + " stay in the old stack.");
                    }

                    rest -= chunk;
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("tidy split stacks", e);
        }

        return created;
    }

    private static int MergeStacks(List<Item> items, string stash, dynamic itemHelper)
    {
        var removed = 0;
        try
        {
            var byId = items.GroupBy(i => i.Id.ToString()).ToDictionary(g => g.Key, g => g.First());
            bool InContainer(Item i)
            {
                if (i.ParentId == stash)
                {
                    return i.SlotId == "hideout";
                }

                if (i.ParentId == null || !byId.TryGetValue(i.ParentId, out var parent))
                {
                    return false;
                }

                dynamic props = itemHelper.GetItem(parent.Template).Value.Properties;
                try
                {
                    return props != null && props.Grids != null && ((System.Collections.ICollection)props.Grids).Count > 0;
                }
                catch (Exception)
                {
                    return false;
                }
            }

            // a single item has no stack count at all (nuts, bolts, screws ...): it counts as 1 once its kind stacks (author 2026-11-27)
            var candidates = items.Where(i => (i.Upd?.StackObjectsCount == null || i.Upd.StackObjectsCount > 0) && i.SlotId != "cartridges" && ProRepair.InStash(i, items, stash) && InContainer(i)).ToList();
            foreach (var group in candidates.GroupBy(i => (Tpl: i.Template, Sig: FillSignature(i))).ToList())
            {
                if (group.Count() < 2)
                {
                    continue;
                }

                double max = StackMax(itemHelper, group.Key.Tpl);

                if (max <= 1)
                {
                    continue;
                }

                foreach (var single in group.Where(i => i.Upd?.StackObjectsCount == null))
                {
                    single.Upd ??= new Upd();
                    single.Upd.StackObjectsCount = 1;
                }

                var stacks = group.OrderByDescending(i => i.Upd!.StackObjectsCount!.Value).ToList();
                int left = 0, right = stacks.Count - 1;
                while (left < right)
                {
                    var target = stacks[left];
                    var source = stacks[right];
                    var room = max - target.Upd!.StackObjectsCount!.Value;
                    if (room <= 0)
                    {
                        left++;
                        continue;
                    }

                    var take = Math.Min(room, source.Upd!.StackObjectsCount!.Value);
                    target.Upd.StackObjectsCount += take;
                    source.Upd.StackObjectsCount -= take;
                    if (source.Upd.StackObjectsCount <= 0)
                    {
                        items.Remove(source);
                        removed++;
                        right--;
                    }
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("tidy merge stacks", e);
        }

        return removed;
    }

    // items of one kind that differ in fill level (a fuel tank that is half full, medicine with fewer uses, a key with uses used up) are not poured into one stack: a stack has one value for all (author 2026-11-28: two full and one half full tank must not become three of one fill)
    private static string FillSignature(Item item)
    {
        var upd = item.Upd;
        if (upd == null)
        {
            return "";
        }

        var value = Number(ProHideout.Prop(upd, "Resource"), "Value") ?? Number(ProHideout.Prop(upd, "MedKit"), "HpResource") ?? Number(ProHideout.Prop(upd, "FoodDrink"), "HpPercent")
            ?? Number(ProHideout.Prop(upd, "Repairable"), "Durability") ?? Number(ProHideout.Prop(upd, "Key"), "NumberOfUsages");
        return value == null ? "" : Math.Round(value.Value, 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    private static int FoldAway(List<Item> items, string stash, dynamic itemHelper)
    {
        var folded = 0;
        var parents = new HashSet<string>(items.Where(x => x.ParentId != null).Select(x => x.ParentId!));
        foreach (var item in items.ToList())
        {
            try
            {
                if (item.Upd?.Foldable?.Folded == true || !ProRepair.InStash(item, items, stash))
                {
                    continue;
                }

                var tpl = item.Template;
                dynamic props = itemHelper.GetItem(tpl).Value.Properties;
                if (props == null || props.Foldable != true)
                {
                    continue;
                }

                bool weapon = itemHelper.IsOfBaseclass(tpl, BaseClasses.WEAPON);
                // a weapon whose folding part is not on it is not folded (author 2026-12-01: an AKS-74U without a stock was folded; no Unfold then, and no stock could be put on)
                if (weapon && Bare(item, items, itemHelper))
                {
                    continue;
                }

                if (!weapon)
                {
                    // a backpack or vest: only the ones the Foldables mod prepared, and only when nothing is inside
                    bool bag = itemHelper.IsOfBaseclass(tpl, BaseClasses.BACKPACK) || itemHelper.IsOfBaseclass(tpl, BaseClasses.VEST);
                    if (!bag || parents.Contains(item.Id.ToString()))
                    {
                        continue;
                    }

                    var extra = props.ExtensionData as IDictionary<string, object>;
                    if (extra == null || !extra.ContainsKey("SizeReduceDown"))
                    {
                        continue;
                    }
                }

                item.Upd ??= new Upd();
                item.Upd.Foldable = new UpdFoldable { Folded = true };
                folded++;
            }
            catch (Exception)
            {
                // an item that cannot be checked is left as it is
            }
        }

        return folded;
    }

    /// <summary>The item must match one of the filters of the grid (an empty list allows everything) and none of its excluded ones.</summary>
    private static bool GridAccepts(dynamic grid, MongoId tpl, dynamic helper)
    {
        var filters = grid.Properties.Filters;
        if (filters == null)
        {
            return true;
        }

        var any = false;
        var matched = false;
        foreach (var filter in filters)
        {
            any = true;
            List<MongoId> allow = ToList(filter.Filter);
            List<MongoId> deny = ToList(filter.ExcludedFilter);
            var allowed = allow.Count == 0 || allow.Contains(tpl) || (bool)helper.IsOfBaseclasses(tpl, allow);
            var denied = deny.Count > 0 && (deny.Contains(tpl) || (bool)helper.IsOfBaseclasses(tpl, deny));
            if (allowed && !denied)
            {
                matched = true;
                break;
            }
        }

        return !any || matched;
    }

    private static List<MongoId> ToList(dynamic source)
    {
        var list = new List<MongoId>();
        if (source == null)
        {
            return list;
        }

        foreach (MongoId id in source)
        {
            list.Add(id);
        }

        return list;
    }

    private static int _batchRow = -1;
    private static DateTime _batchTime;

    /// <summary>Lays an item (with its parts) into the free place of the stash grid itself, with the game's own size of it (author 2026-11-28: take all from a message found no room though the stash had plenty; the game's AddItemToStash said no).</summary>
    private static bool TryGrid(PmcData pmc, List<Item> group, object inventory)
    {
        try
        {
            var items = pmc.Inventory?.Items;
            var stash = pmc.Inventory?.Stash?.ToString();
            var stashItem = items?.FirstOrDefault(x => x.Id.ToString() == stash);
            if (items == null || stash == null || stashItem == null)
            {
                return false;
            }

            int columns = 10, rows = 30;
            if (_templates != null)
            {
                dynamic helper = _templates;
                dynamic template = helper.GetItem(stashItem.Template).Value;
                foreach (var candidate in template.Properties.Grids)
                {
                    columns = (int)candidate.Properties.CellsH;
                    rows = (int)candidate.Properties.CellsV;
                    break;
                }
            }

            dynamic inv = inventory;
            int[,] map = inv.GetContainerMap(columns, rows, items, stashItem.Id);

            // new items go to the end of the stash, below the last used row, with one free row between when there is room (author 2026-11-28: parts put away in a free gap were overlooked);
            // what comes in together stays together (a few seconds after the first one the same start row is used); no room down there: the first free place
            var last = -1;
            for (var y = 0; y < map.GetLength(0); y++)
            {
                for (var x = 0; x < map.GetLength(1); x++)
                {
                    if (map[y, x] != 0)
                    {
                        last = y;
                    }
                }
            }

            var sameBatch = _batchRow >= 0 && DateTime.UtcNow - _batchTime < TimeSpan.FromSeconds(5);
            var starts = sameBatch ? new[] { _batchRow } : new[] { last + 2, last + 1 };
            foreach (var start in starts)
            {
                if (start <= 0 || start >= rows)
                {
                    continue;
                }

                var masked = (int[,])map.Clone();
                for (var y = 0; y < start; y++)
                {
                    for (var x = 0; x < masked.GetLength(1); x++)
                    {
                        masked[y, x] = 1;
                    }
                }

                dynamic atEnd = inv.PlaceItemInContainer(masked, group, stash, "hideout");
                if ((bool?)atEnd.Success == true)
                {
                    if (!sameBatch)
                    {
                        _batchRow = start;
                    }

                    _batchTime = DateTime.UtcNow;
                    items.AddRange(group);
                    ProLog.Info("Put " + group[0].Template + " at the end of the stash, from row " + start + " (" + columns + "x" + rows + ").");
                    return true;
                }
            }

            dynamic result = inv.PlaceItemInContainer(map, group, stash, "hideout");
            if ((bool?)result.Success != true)
            {
                return false;
            }

            items.AddRange(group);
            ProLog.Info("Put " + group[0].Template + " into the stash (" + columns + "x" + rows + ").");
            return true;
        }
        catch (Exception e)
        {
            ProLog.Error("stash grid", e.InnerException ?? e);
            return false;
        }
    }

    /// <summary>
    /// Top items of the stash that have no place (a part taken off a weapon, saved without one) are laid into free room, so the stash screen of the client can build the stash (author 2026-11-28:
    /// three such items made loading the stash fail). Returns how many were placed.
    /// </summary>
    internal static int Settle(PmcData pmc, IServiceProvider services)
    {
        try
        {
            var items = pmc.Inventory?.Items;
            var stash = pmc.Inventory?.Stash?.ToString();
            if (items == null || stash == null)
            {
                return 0;
            }

            // two top items on the very same place (a barter at the mechanic put the toolset on (0,0), where another one lay: the client's stash build failed with "already in grid"; author 2026-11-28):
            // the later one loses its place and is laid into free room below
            var taken = new HashSet<(int, int)>();
            var cleared = 0;
            for (var i = 0; i < items.Count; i++)
            {
                var x = items[i];
                if (x.ParentId != stash || x.SlotId != "hideout" || x.Location is not ItemLocation where)
                {
                    continue;
                }

                if (!taken.Add(((int)(where.X ?? 0), (int)(where.Y ?? 0))))
                {
                    items[i] = x with { Location = null };
                    cleared++;
                }
            }

            if (cleared > 0)
            {
                ProLog.Info("Stash: " + cleared + " top item(s) lay on the same place as another one; they get a new place.");
            }

            var loose = items.Where(x => x.ParentId == stash && x.SlotId == "hideout" && x.Location == null).ToList();
            if (loose.Count == 0)
            {
                return 0;
            }

            var inventoryType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "InventoryHelper" && t.IsClass);
            var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            var inventory = inventoryType == null ? null : services.GetService(inventoryType);
            _templates ??= itemHelperType == null ? null : services.GetService(itemHelperType);
            if (inventory == null)
            {
                return 0;
            }

            var placed = 0;
            foreach (var root in loose)
            {
                var ids = new HashSet<string> { root.Id.ToString() };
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
                } while (grew);

                var rootId = root.Id.ToString();
                var below = items.Where(x => ids.Contains(x.Id.ToString()) && x.Id.ToString() != rootId).ToList();
                items.RemoveAll(x => ids.Contains(x.Id.ToString()));
                var group = new List<Item> { root with { ParentId = null, SlotId = null, Location = null } };
                group.AddRange(below);
                if (TryGrid(pmc, group, inventory))
                {
                    placed++;
                }
                else
                {
                    // no room: back as it was
                    items.Add(root);
                    items.AddRange(below);
                }
            }

            if (placed > 0)
            {
                ProLog.Info("Stash: " + placed + " top item(s) without a place were laid into free room.");
            }

            return placed;
        }
        catch (Exception e)
        {
            ProLog.Error("stash settle", e);
            return 0;
        }
    }

    /// <summary>
    /// The emergency exit of the stash (author 2026-11-28): top items the client could not place in its stash screen (two on one place, no room) are taken out of the stash and sent to the player as a
    /// message with the items, so nothing is lost and the stash opens again.
    /// </summary>
    public static string Rescue(MongoId sessionId, StashRescueRequest request, ProfileHelper profiles, SPTarkov.Server.Core.Services.Commerce.MailSendService mail)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            var stash = pmc?.Inventory?.Stash?.ToString();
            if (items == null || stash == null || request.Ids.Count == 0)
            {
                return "{\"ok\":false}";
            }

            var parcel = new List<Item>();
            var roots = 0;
            foreach (var id in request.Ids.Distinct())
            {
                var root = items.FirstOrDefault(x => x.Id.ToString() == id && x.ParentId == stash && x.SlotId == "hideout");
                if (root == null)
                {
                    continue;
                }

                var ids = new HashSet<string> { id };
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
                } while (grew);

                var group = items.Where(x => ids.Contains(x.Id.ToString())).ToList();
                items.RemoveAll(x => ids.Contains(x.Id.ToString()));
                parcel.AddRange(group.Select(x => x.Id.ToString() == id ? x with { ParentId = null, SlotId = null, Location = null } : x));
                roots++;
            }

            if (roots == 0)
            {
                return "{\"ok\":false}";
            }

            mail.SendDirectNpcMessageToPlayer(sessionId, BtrDriver, SPTarkov.Server.Core.Models.Enums.MessageType.MessageWithItems,
                "These items could not be shown in your stash (no place for them): take them from this message.", parcel, ProMailKeep.Seconds(sessionId));
            ProLog.Info("Stash rescue: " + roots + " top item(s) taken out of the stash and sent as a message.");
            return "{\"ok\":true,\"sent\":" + roots + "}";
        }
        catch (Exception e)
        {
            ProLog.Error("stash rescue", e);
            return "{\"ok\":false}";
        }
    }
    private static bool TryPlace(MongoId sessionId, PmcData pmc, List<Item> group, object inventory, ItemEventRouterResponse output)
    {
        try
        {
            var method = inventory.GetType().GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .Where(m => m.Name is "AddItemToStash" or "AddItemsToStash")
                .OrderBy(m => m.Name == "AddItemToStash" ? 0 : 1)
                .FirstOrDefault();
            if (method == null)
            {
                ProLog.Trace("send: no AddItemToStash on the inventory helper");
                return false;
            }

            var args = new List<object?>();
            foreach (var parameter in method.GetParameters())
            {
                var type = parameter.ParameterType;
                if (type == typeof(MongoId))
                {
                    args.Add(sessionId);
                }
                else if (type == typeof(PmcData))
                {
                    args.Add(pmc);
                }
                else if (type == typeof(ItemEventRouterResponse))
                {
                    args.Add(output);
                }
                else
                {
                    var request = Activator.CreateInstance(type)!;
                    // the request type has one of the two names (one item or several), the other one is not set and that is fine
                    ProCraft.Set(request, "ItemWithModsToAdd", group, true);
                    ProCraft.Set(request, "ItemsWithModsToAdd", new List<List<Item>> { group }, true);
                    ProCraft.Set(request, "FoundInRaid", false);
                    ProCraft.Set(request, "UseSortingTable", false);
                    args.Add(request);
                }
            }

            method.Invoke(inventory, args.ToArray());
            var root = group[0].Id.ToString();
            return pmc.Inventory?.Items?.Any(x => x.Id.ToString() == root && x.ParentId != null) ?? false;
        }
        catch (Exception e)
        {
            ProLog.Error("stash put", e.InnerException ?? e);
            return false;
        }
    }
}
