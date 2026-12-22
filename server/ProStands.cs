using System.Collections;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Routers;

namespace Professional.Server;

public sealed class StandsRequest : IRequestData
{
    public int Area { get; set; }
    public string Slot { get; set; } = "";
    /// <summary>The stash item to put into the slot (put only).</summary>
    public string Id { get; set; } = "";
    /// <summary>info: what the player carries (id and template), to learn which of it a slot accepts.</summary>
    public List<StandItem>? Carried { get; set; }
    /// <summary>put: a carried item (with its parts), already taken out of the raid inventory by the client.</summary>
    public List<Item>? Items { get; set; }
    /// <summary>put into a grid: the cell chosen by drag and drop (top left of the item) and whether it is turned; without it the server finds a place. An item that is already in the grid is moved there.</summary>
    public int? X { get; set; }
    public int? Y { get; set; }
    public bool Vertical { get; set; }
    /// <summary>plan: the item that belongs into the slot of the gear rack (empty: the plan is forgotten) and how it is built (slot path to template).</summary>
    public string? PlanTpl { get; set; }
    public Dictionary<string, string>? Plan { get; set; }
}

/// <summary>A stand as a whole container for the client: the container item first, then everything below it.</summary>
public sealed class StandLoadArea
{
    public int Area { get; set; }
    public int Level { get; set; }
    public string Root { get; set; } = "";
    public List<Item> Items { get; set; } = [];
}

public sealed class StandsLoadResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<StandLoadArea> Areas { get; set; } = [];
    /// <summary>The plans of the gear rack by slot ("Stand1/Headwear").</summary>
    public Dictionary<string, LoadoutPlan> Plans { get; set; } = [];
}

/// <summary>What belongs into a slot of the gear rack: the item and its parts (slot path to template).</summary>
public sealed class LoadoutPlan
{
    public string Tpl { get; set; } = "";
    public Dictionary<string, string> Parts { get; set; } = [];
}

public sealed class StandItem
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public int Count { get; set; }
    public int Inside { get; set; }
    /// <summary>A dog tag: the level and name of the one it belonged to.</summary>
    public int Level { get; set; }
    public string? Nick { get; set; }
    /// <summary>The kind of container it lies in (a dog tag case), when it is not a direct item of the stash.</summary>
    public string? InTpl { get; set; }
    /// <summary>In the grid of a weapon rack: the place (cell from the top left) and whether it stands turned; -1 when it has no place.</summary>
    public int X { get; set; } = -1;
    public int Y { get; set; } = -1;
    public bool Vertical { get; set; }
    /// <summary>A weapon for the racks: the item with all its parts, so the client draws it as it is (author 2026-12-12: the racks as grids).</summary>
    public List<Item>? Flat { get; set; }
}

public sealed class StandSlot
{
    public string Name { get; set; } = "";
    /// <summary>A grid that holds several items (a weapon rack) instead of one slot.</summary>
    public bool Grid { get; set; }
    /// <summary>The size of the grid (cells across and down).</summary>
    public int CellsH { get; set; }
    public int CellsV { get; set; }
    /// <summary>Gear rack: what belongs into the slot, kept also when it is empty (author 2026-12-12).</summary>
    public string? PlanTpl { get; set; }
    public Dictionary<string, string>? Plan { get; set; }
    /// <summary>What is in it (a slot holds at most one).</summary>
    public List<StandItem> Held { get; set; } = [];
    /// <summary>The stash items this slot accepts (ids into the Items table of the response); only for empty slots.</summary>
    public List<string> Candidates { get; set; } = [];
    /// <summary>The carried items (ids from the request) this slot accepts; only for empty slots.</summary>
    public List<string> Fits { get; set; } = [];
}

public sealed class StandArea
{
    public int Area { get; set; }
    public int Level { get; set; }
    public string Container { get; set; } = "";
    public List<StandSlot> Slots { get; set; } = [];
}

public sealed class StandsResponse : ProResponse
{
    public List<StandArea> Areas { get; set; } = [];
    public Dictionary<string, StandItem> Items { get; set; } = [];
    public string? Where { get; set; }
}

/// <summary>
/// The weapon stands and the place of fame (trophies, dog tags) from inside a raid. Each is a container of the hideout with named
/// slots; what a slot accepts comes from the item database, and items move between the stash and the slots.
/// </summary>
public static class ProStands
{
    private static void Tag(StandItem entry, Item item)
    {
        var tag = item.Upd == null ? null : ProHideout.Prop(item.Upd, "Dogtag");
        if (tag == null)
        {
            return;
        }

        entry.Level = ProHideout.AsInt(ProHideout.Prop(tag, "Level"));
        entry.Nick = ProHideout.Prop(tag, "Nickname")?.ToString();
    }

    /// <summary>Weapon stand, second weapon stand, place of fame, equipment presets stand.</summary>
    private static readonly int[] Areas = [24, 25, 16, 26];

    private sealed class SlotDef
    {
        public string Name = "";
        public List<MongoId> Filter = [];
        /// <summary>A grid of the container (the item gets a place in it) instead of a slot.</summary>
        public bool Grid;
        public string Size = "";
        public int CellsH;
        public int CellsV;
    }

    /// <summary>Slots of a mannequin (equipment presets stand) that are not offered: they are not equipment you put on display.</summary>
    private static readonly HashSet<string> MannequinSkipped = ["Pockets", "SecuredContainer", "Dogtag", "Compass"];

    /// <summary>
    /// Where a slot of a stand lives. Normally the container itself holds the slot; on the equipment presets stand the container holds mannequins
    /// ("Stand1") and the slot name is "Stand1/Headwear": the holder is that mannequin item, the slot one of its equipment slots.
    /// </summary>
    private static (string? Id, string? Template, string Slot) HolderOf(PmcData pmc, int area, string container, string slotName)
    {
        var all = pmc.Inventory!.Items!;
        if (area == 26)
        {
            var cut = slotName.IndexOf('/');
            if (cut <= 0)
            {
                return (null, null, slotName);
            }

            var stand = slotName[..cut];
            var mannequin = all.FirstOrDefault(x => x.ParentId == container && x.SlotId == stand);
            return (mannequin?.Id.ToString(), mannequin?.Template.ToString(), slotName[(cut + 1)..]);
        }

        var item = all.FirstOrDefault(x => x.Id.ToString() == container);
        return (container, item?.Template.ToString(), slotName);
    }

    private static bool IsRack(int area) => area == 24 || area == 25;

    /// <summary>Areas whose items are sent with all their parts (drawn as they are).</summary>
    private static bool WithParts(int area) => area == 24 || area == 25 || area == 26;

    private static string PlansFile(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "stands", ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown", "loadouts.json");

    /// <summary>
    /// The plans of the gear rack by slot of a mannequin ("Stand1/Headwear"): which item belongs there and how it is built (stands\{profile}\loadouts.json).
    /// A plan stays when the slot is emptied (author 2026-12-12: after a death the loadout is completed from it).
    /// </summary>
    private static Dictionary<string, LoadoutPlan> LoadPlans(PmcData pmc)
    {
        try
        {
            var file = PlansFile(pmc);
            if (System.IO.File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, LoadoutPlan>>(System.IO.File.ReadAllText(file)) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Info("stands: the loadout plans could not be read: " + e.Message);
        }

        return [];
    }

    /// <summary>
    /// The weapon racks and the gear rack as whole containers (author 2026-12-12: virtual containers in the window like the stash, only changed places are drawn again):
    /// the client builds them as items of its own, moves go through its controller and the container goes back as a whole (Save).
    /// </summary>
    private const string DefaultInventory = "55d7217a4bdc2d86028b456d"; // the mannequin of the gear rack (55d720f2... is only its class)

    public static StandsLoadResponse LoadAll(MongoId sessionId, ProfileHelper profiles, HideoutTable table)
    {
        var response = new StandsLoadResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No profile";
                return response;
            }

            foreach (var area in new[] { 24, 25, 26 })
            {
                var level = pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == area)?.Level ?? 0;
                var container = ContainerOf(pmc, area, table);
                var root = container == null ? null : pmc.Inventory.Items.FirstOrDefault(x => x.Id.ToString() == container);
                if (level <= 0 || root == null)
                {
                    continue;
                }

                if (area == 26)
                {
                    // a mannequin per level (author 2026-12-12: the saves of 17:53 lost them, "ich habe kein gearrack"): a missing one is made again as the game makes it
                    for (var n = 1; n <= Math.Min(3, (int)level); n++)
                    {
                        var slot = "Stand" + n;
                        var there = pmc.Inventory.Items.FirstOrDefault(x => x.ParentId == container && x.SlotId == slot);
                        if (there != null && there.Template.ToString() == "55d720f24bdc2d88028b456d")
                        {
                            // made with the template of the class (a node, no slots) on 2026-12-12: it becomes the default inventory the stand takes
                            var fixedOne = there with { Template = new MongoId(DefaultInventory) };
                            pmc.Inventory.Items[pmc.Inventory.Items.IndexOf(there)] = fixedOne;
                            ProLog.Info("TEST gear rack: the mannequin " + slot + " had the template of its class, now the default inventory - ok.");
                            continue;
                        }

                        if (there != null)
                        {
                            continue;
                        }

                        var mannequin = new Item { Id = new MongoId(), Template = new MongoId(DefaultInventory), ParentId = container, SlotId = slot };
                        pmc.Inventory.Items.Add(mannequin);
                        pmc.Inventory.Items.Add(new Item { Id = new MongoId(), Template = new MongoId("65e080be269cbd5c5005e529"), ParentId = mannequin.Id.ToString(), SlotId = "Pockets" });
                        ProLog.Info("TEST gear rack: the mannequin " + slot + " was missing and is made again - ok.");
                    }
                }

                var tree = TreeOf(pmc, root);
                tree[0] = root with { ParentId = null, SlotId = null, Location = null };
                response.Areas.Add(new StandLoadArea { Area = area, Level = (int)level, Root = container!, Items = tree });
            }

            response.Plans = LoadPlans(pmc);
            ProLog.Info("stands load: " + string.Join(", ", response.Areas.Select(a => a.Area + " (" + (a.Items.Count - 1) + " item(s))")) + ", " + response.Plans.Count + " loadout plan(s).");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stands load", e);
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>
    /// What the client holds in a stand now, as a whole: everything that was below the container is replaced; an item that came from elsewhere (the stash, the gear) lives only here
    /// now (the stash sends its own change before, so nothing exists twice).
    /// </summary>
    public static StandsResponse Save(MongoId sessionId, StandsRequest request, ProfileHelper profiles, HideoutTable table)
    {
        var response = new StandsResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var container = pmc == null || !Areas.Contains(request.Area) || request.Area == 16 ? null : ContainerOf(pmc, request.Area, table);
            if (pmc?.Inventory?.Items == null || container == null || !pmc.Inventory.Items.Any(x => x.Id.ToString() == container))
            {
                response.Error = "That stand is not built";
                return response;
            }

            var incoming = (request.Items ?? []).Where(x => x.Id.ToString() != container).GroupBy(x => x.Id.ToString()).Select(g => g.First()).ToList();
            var sent = incoming.Count;
            var ids = incoming.Select(x => x.Id.ToString()).ToHashSet();
            var orphans = incoming.Where(x => x.ParentId != container && (x.ParentId == null || !ids.Contains(x.ParentId))).ToList();
            if (orphans.Count > 0)
            {
                ProLog.Info("stands save " + request.Area + ": " + orphans.Count + " item(s) without a parent in the stand left out.");
                var gone = new HashSet<string>();
                bool grew;
                foreach (var orphan in orphans)
                {
                    gone.Add(orphan.Id.ToString());
                }

                do
                {
                    grew = false;
                    foreach (var x in incoming)
                    {
                        if (x.ParentId != null && gone.Contains(x.ParentId) && gone.Add(x.Id.ToString()))
                        {
                            grew = true;
                        }
                    }
                } while (grew);

                incoming = incoming.Where(x => !gone.Contains(x.Id.ToString())).ToList();
                ids = incoming.Select(x => x.Id.ToString()).ToHashSet();
                if (sent > 0 && incoming.Count == 0)
                {
                    // nothing of it hangs in the stand: the stand is not emptied by that (2026-12-12: the mannequins of the gear rack were lost so)
                    ProLog.Info("stands save " + request.Area + ": all " + sent + " item(s) without a parent in the stand - nothing changed.");
                    response.Error = "The items do not hang in the stand";
                    return response;
                }
            }

            var below = new HashSet<string> { container };
            bool more;
            do
            {
                more = false;
                foreach (var x in pmc.Inventory.Items)
                {
                    if (x.ParentId != null && below.Contains(x.ParentId) && below.Add(x.Id.ToString()))
                    {
                        more = true;
                    }
                }
            } while (more);

            below.Remove(container);
            var before = below.Count;
            pmc.Inventory.Items.RemoveAll(x => below.Contains(x.Id.ToString()) || ids.Contains(x.Id.ToString()));
            pmc.Inventory.Items.AddRange(incoming);
            ProLog.Info("TEST stands save " + request.Area + ": " + before + " item(s) before, " + incoming.Count + " now - ok.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stands save", e);
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>Keeps the plan of a slot of the gear rack (the item and its parts) or forgets it (no template).</summary>
    public static StandsResponse Plan(MongoId sessionId, StandsRequest request, ProfileHelper profiles)
    {
        var response = new StandsResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || string.IsNullOrEmpty(request.Slot))
            {
                response.Error = "No profile or no slot";
                return response;
            }

            var plans = LoadPlans(pmc);
            if (string.IsNullOrEmpty(request.PlanTpl))
            {
                plans.Remove(request.Slot);
            }
            else
            {
                plans[request.Slot] = new LoadoutPlan { Tpl = request.PlanTpl, Parts = request.Plan ?? [] };
            }

            var file = PlansFile(pmc);
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            System.IO.File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(plans, new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
            ProLog.Info("stands: loadout plan of " + request.Slot + (string.IsNullOrEmpty(request.PlanTpl) ? " forgotten." : ": " + request.PlanTpl + " with " + (request.Plan?.Count ?? 0) + " part(s)."));
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stands plan", e);
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>The item and everything in it (parts, contents), as the profile holds them.</summary>
    private static List<Item> TreeOf(PmcData pmc, Item root)
    {
        var group = new List<Item> { root };
        var known = new HashSet<string> { root.Id.ToString() };
        for (var i = 0; i < group.Count; i++)
        {
            var parent = group[i].Id.ToString();
            foreach (var child in pmc.Inventory!.Items!.Where(x => x.ParentId == parent))
            {
                if (known.Add(child.Id.ToString()))
                {
                    group.Add(child);
                }
            }
        }

        return group;
    }

    /// <summary>The place of an item in a grid (read as it comes: a place, or the raw text of a loaded profile).</summary>
    private static void PlaceOf(StandItem entry, Item item)
    {
        try
        {
            var raw = item.Location?.Value;
            ItemLocation? where = raw as ItemLocation;
            if (where == null && raw is System.Text.Json.JsonElement element && element.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                where = System.Text.Json.JsonSerializer.Deserialize<ItemLocation>(element.GetRawText());
            }

            if (where != null)
            {
                entry.X = (int)(where.X ?? 0);
                entry.Y = (int)(where.Y ?? 0);
                entry.Vertical = where.R.ToString() == "Vertical";
            }
        }
        catch (Exception e)
        {
            ProLog.Info("stands: place of " + item.Id + " not read: " + e.Message);
        }
    }

    private static object? ItemHelper(IServiceProvider services)
    {
        var type = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
        return type == null ? null : services.GetService(type);
    }

    internal static readonly int[] StandAreas = Areas;

    internal static string? ContainerOf(PmcData pmc, int area, HideoutTable? table = null)
    {
        var stashes = pmc.Inventory?.HideoutAreaStashes;
        if (stashes != null && stashes.TryGetValue(area.ToString(), out var id))
        {
            return id.ToString();
        }

        // no entry in the profile: the container item of the station carries the id of the station in the database
        var db = table?.Areas?.FirstOrDefault(a => (int)a.Type == area);
        return db == null ? null : db.Id.ToString();
    }

    /// <summary>The slots of a container template: name and the filter (templates and base classes) of each.</summary>
    private static List<SlotDef> SlotsOf(object helperObject, string tpl)
    {
        dynamic helper = helperObject;
        var result = new List<SlotDef>();
        try
        {
            var found = helper.GetItem(new MongoId(tpl));
            if (!(bool)found.Key || found.Value == null)
            {
                return result;
            }

            var properties = ProHideout.Prop(found.Value, "Properties");
            foreach (var grid in ProHideout.Prop(properties, "Grids") as IEnumerable ?? Array.Empty<object>())
            {
                var gridFilters = new List<MongoId>();
                var props = ProHideout.Prop(grid, "Properties");
                foreach (var set in ProHideout.Prop(props, "Filters") as IEnumerable ?? Array.Empty<object>())
                {
                    foreach (var id in ProHideout.Prop(set, "Filter") as IEnumerable ?? Array.Empty<object>())
                    {
                        gridFilters.Add((MongoId)id);
                    }
                }

                result.Add(new SlotDef
                {
                    Name = ProHideout.Prop(grid, "Name")?.ToString() ?? "",
                    Filter = gridFilters,
                    Grid = true,
                    Size = ProHideout.Prop(props, "CellsH") + "x" + ProHideout.Prop(props, "CellsV"),
                    CellsH = ProHideout.AsInt(ProHideout.Prop(props, "CellsH")),
                    CellsV = ProHideout.AsInt(ProHideout.Prop(props, "CellsV"))
                });
            }

            IEnumerable? slots = ProHideout.Prop(properties, "Slots") as IEnumerable;
            foreach (var slot in slots ?? Array.Empty<object>())
            {
                var filters = new List<MongoId>();
                foreach (var set in ProHideout.Prop(ProHideout.Prop(slot, "Properties"), "Filters") as IEnumerable ?? Array.Empty<object>())
                {
                    foreach (var id in ProHideout.Prop(set, "Filter") as IEnumerable ?? Array.Empty<object>())
                    {
                        filters.Add((MongoId)id);
                    }
                }

                result.Add(new SlotDef { Name = ProHideout.Prop(slot, "Name")?.ToString() ?? "", Filter = filters });
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stands slots", e.InnerException ?? e);
        }

        return result;
    }

    private static bool Accepts(object helperObject, List<MongoId> filter, string tpl)
    {
        dynamic helper = helperObject;
        if (filter.Count == 0)
        {
            return true;
        }

        var id = new MongoId(tpl);
        foreach (var allowed in filter)
        {
            if (allowed == id || (bool)helper.IsOfBaseclass(id, allowed))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The item with this id if it lies anywhere in the stash (directly or inside other items).</summary>
    private static Item? InStash(PmcData pmc, string id)
    {
        var stash = pmc.Inventory?.Stash?.ToString();
        var all = pmc.Inventory?.Items ?? [];
        var item = all.FirstOrDefault(x => x.Id.ToString() == id);
        var current = item;
        for (var i = 0; i < 16 && current?.ParentId != null; i++)
        {
            if (current.ParentId == stash)
            {
                return item;
            }

            var parentId = current.ParentId;
            current = all.FirstOrDefault(x => x.Id.ToString() == parentId);
        }

        return null;
    }

    private static int CountBelow(PmcData pmc, string id)
    {
        var ids = new HashSet<string> { id };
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

        return ids.Count - 1;
    }

    public static StandsResponse Info(MongoId sessionId, ProfileHelper profiles, IServiceProvider services, HideoutTable table, StandsRequest? request = null)
    {
        var response = new StandsResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var helper = ItemHelper(services);
            if (pmc?.Inventory?.Items == null || helper == null)
            {
                response.Error = "No profile or no item helper";
                return response;
            }

            var stash = pmc.Inventory.Stash?.ToString();
            var all = pmc.Inventory.Items;
            var tag = ProRules.Config.KeepTag;
            // everything that lies in the stash, however deep (a dog tag in a dog tag case, a weapon in a box): what the slot filter accepts is offered
            var byId = new Dictionary<string, Item>();
            foreach (var item in all)
            {
                byId[item.Id.ToString()] = item;
            }

            var offer = new List<Item>();
            foreach (var item in all)
            {
                var current = item;
                for (var i = 0; i < 16 && current.ParentId != null; i++)
                {
                    if (current.ParentId == stash)
                    {
                        offer.Add(item);
                        break;
                    }

                    if (!byId.TryGetValue(current.ParentId, out var parent))
                    {
                        break;
                    }

                    current = parent;
                }
            }

            // the equipment stand also takes what stands in the weapon racks (a rack is a container of its own, a weapon in it is a direct child)
            var plans = LoadPlans(pmc);
            var rackItems = new List<Item>();
            foreach (var rackArea in new[] { 24, 25 })
            {
                var rack = ContainerOf(pmc, rackArea, table);
                if (rack != null)
                {
                    rackItems.AddRange(all.Where(x => x.ParentId == rack && x.SlotId != null));
                }
            }

            foreach (var area in Areas)
            {
                var level = pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == area)?.Level ?? 0;
                var container = ContainerOf(pmc, area, table);
                var containerItem = container == null ? null : all.FirstOrDefault(x => x.Id.ToString() == container);
                ProLog.Trace("stands area " + area + ": level " + level + ", stash entry " + (pmc.Inventory.HideoutAreaStashes?.ContainsKey(area.ToString()) ?? false) + ", container " + container + ", container item " + (containerItem == null ? "missing" : containerItem.Template.ToString()));
                if (level <= 0 || containerItem == null)
                {
                    continue;
                }

                var entry = new StandArea { Area = area, Level = level, Container = containerItem.Template.ToString() };
                // normally the container holds the slots; on the equipment presets stand each mannequin holds its own equipment slots
                var holders = new List<(string Id, string Tpl, string Prefix)>();
                if (area == 26)
                {
                    foreach (var mannequin in all.Where(x => x.ParentId == container && x.SlotId != null).OrderBy(x => x.SlotId))
                    {
                        ProLog.Trace("stands area 26: " + mannequin.SlotId + " = " + mannequin.Template + " (" + mannequin.Id + "), parts: " + string.Join(", ", all.Where(x => x.ParentId == mannequin.Id.ToString()).Select(x => x.SlotId + "=" + x.Template)));
                        holders.Add((mannequin.Id.ToString(), mannequin.Template.ToString(), mannequin.SlotId + "/"));
                    }
                }
                else
                {
                    holders.Add((container!, containerItem.Template.ToString(), ""));
                }

                foreach (var holder in holders)
                {
                    foreach (var def in SlotsOf(helper, holder.Tpl).Where(d => area != 26 || !MannequinSkipped.Contains(d.Name)))
                    {
                        var name = def.Name;
                        var filter = def.Filter;
                        var slot = new StandSlot { Name = holder.Prefix + name, Grid = def.Grid, CellsH = def.CellsH, CellsV = def.CellsV };
                        if (area == 26 && plans.TryGetValue(slot.Name, out var loadout))
                        {
                            slot.PlanTpl = loadout.Tpl;
                            slot.Plan = loadout.Parts;
                        }

                        ProLog.Trace("stands area " + area + " " + (def.Grid ? "grid " + slot.Name + " " + def.Size : "slot " + slot.Name) + ", filter entries " + filter.Count);
                        foreach (var held in all.Where(x => x.ParentId == holder.Id && x.SlotId == name))
                        {
                            var shown = new StandItem { Id = held.Id.ToString(), Tpl = held.Template.ToString(), Count = ProHideout.StackOf(held), Inside = CountBelow(pmc, held.Id.ToString()) };
                            Tag(shown, held);
                            if (IsRack(area))
                            {
                                PlaceOf(shown, held);
                            }

                            if (WithParts(area))
                            {
                                shown.Flat = TreeOf(pmc, held);
                            }

                            slot.Held.Add(shown);
                        }

                        if (def.Grid || slot.Held.Count == 0)
                        {
                            foreach (var item in (area == 26 ? offer.Concat(rackItems) : offer).Where(x => Accepts(helper, filter, x.Template.ToString())).Take(IsRack(area) ? 500 : area == 26 ? 300 : 80))
                            {
                                var id = item.Id.ToString();
                                slot.Candidates.Add(id);
                                if (!response.Items.ContainsKey(id))
                                {
                                    var offered = response.Items[id] = new StandItem
                                    {
                                        Id = id,
                                        Tpl = item.Template.ToString(),
                                        Count = ProHideout.StackOf(item),
                                        Inside = CountBelow(pmc, id),
                                        InTpl = item.ParentId != null && item.ParentId != stash && byId.TryGetValue(item.ParentId, out var holderItem) ? holderItem.Template.ToString() : null
                                    };
                                    Tag(offered, item);
                                }

                                if (WithParts(area) && response.Items[id].Flat == null)
                                {
                                    response.Items[id].Flat = TreeOf(pmc, item);
                                }
                            }

                            foreach (var carried in request?.Carried ?? [])
                            {
                                if (Accepts(helper, filter, carried.Tpl))
                                {
                                    slot.Fits.Add(carried.Id);
                                }
                            }
                        }

                        entry.Slots.Add(slot);
                    }
                }

                ProLog.Trace("stands area " + area + " level " + level + " container " + entry.Container + ": " + string.Join(", ", entry.Slots.Select(s => s.Name + (s.Held.Count > 0 ? "=" + string.Join("+", s.Held.Select(h => h.Tpl)) : "") + "(" + s.Candidates.Count + ")")));
                response.Areas.Add(entry);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stands", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    /// <summary>Puts the item at the cell of the request when all its cells are inside the grid and free (the item itself does not count); false when not.</summary>
    private static bool PlaceAt(PmcData pmc, IServiceProvider services, Item root, string holder, string slotName, SlotDef slot, StandsRequest request)
    {
        var inventoryType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "InventoryHelper" && t.IsClass);
        dynamic? inventory = inventoryType == null ? null : services.GetService(inventoryType);
        if (inventory == null)
        {
            return false;
        }

        var items = pmc.Inventory!.Items!;
        var others = items.Where(x => x.Id != root.Id).ToList();
        int[,] map = inventory.GetContainerMap(slot.CellsH, slot.CellsV, others, new MongoId(holder));
        (int, int) size = inventory.GetItemSize(root.Template, root.Id, items);
        var w = request.Vertical ? size.Item2 : size.Item1;
        var h = request.Vertical ? size.Item1 : size.Item2;
        var x0 = request.X!.Value;
        var y0 = request.Y!.Value;
        if (x0 < 0 || y0 < 0 || x0 + w > slot.CellsH || y0 + h > slot.CellsV)
        {
            return false;
        }

        for (var y = y0; y < y0 + h; y++)
        {
            for (var x = x0; x < x0 + w; x++)
            {
                if (map[y, x] != 0)
                {
                    return false;
                }
            }
        }

        var index = items.FindIndex(x => x.Id == root.Id);
        items[index] = root with { ParentId = holder, SlotId = slotName, Location = new ItemLocation { X = x0, Y = y0, R = request.Vertical ? ItemRotation.Vertical : ItemRotation.Horizontal, IsSearched = true } };
        return true;
    }

    private static void FameBonus(PmcData pmc, IServiceProvider services)
    {
        try
        {
            var type = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "HideoutHelper" && t.IsClass);
            var helper = type == null ? null : services.GetService(type);
            type?.GetMethod("ApplyPlaceOfFameDogtagBonus")?.Invoke(helper, [pmc]);
        }
        catch (Exception e)
        {
            ProLog.Info("place of fame bonus failed: " + (e.InnerException ?? e).Message);
        }
    }

    public static StandsResponse Put(MongoId sessionId, StandsRequest request, ProfileHelper profiles, IServiceProvider services, HideoutTable table)
    {
        var response = new StandsResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var helper = ItemHelper(services);
            var container = pmc == null || !Areas.Contains(request.Area) ? null : ContainerOf(pmc, request.Area, table);
            var containerItem = container == null ? null : pmc!.Inventory!.Items!.FirstOrDefault(x => x.Id.ToString() == container);
            if (pmc == null || helper == null || containerItem == null)
            {
                response.Error = "That stand is not built";
                return response;
            }

            var (holder, holderTemplate, slotName) = HolderOf(pmc, request.Area, container!, request.Slot);
            var slot = holder == null || holderTemplate == null ? null : SlotsOf(helper, holderTemplate).FirstOrDefault(s => s.Name == slotName);
            if (slot == null || (request.Area == 26 && MannequinSkipped.Contains(slotName)))
            {
                response.Error = "Unknown slot";
                return response;
            }

            if (slot.Grid && request.X != null && request.Y != null && (request.Items == null || request.Items.Count == 0))
            {
                // dragged within the rack or from the other rack: the weapon that is already in one gets its new place
                var racks = IsRack(request.Area) ? new HashSet<string?> { ContainerOf(pmc, 24, table), ContainerOf(pmc, 25, table) } : new HashSet<string?> { holder };
                var inGrid = pmc.Inventory!.Items!.FirstOrDefault(x => x.Id.ToString() == request.Id && x.ParentId != null && racks.Contains(x.ParentId) && x.SlotId == slotName);
                if (inGrid != null)
                {
                    if (!PlaceAt(pmc, services, inGrid, holder!, slotName, slot, request))
                    {
                        response.Error = "That place is not free";
                        return response;
                    }

                    ProLog.Info("Moved " + inGrid.Template + " in stand " + request.Area + " to " + request.X + "," + request.Y + (request.Vertical ? " turned" : "") + ".");
                    response.Ok = true;
                    return response;
                }
            }

            if (!slot.Grid && pmc.Inventory!.Items!.Any(x => x.ParentId == holder && x.SlotId == slotName))
            {
                response.Error = "The slot is not empty";
                return response;
            }

            List<string>? added = null;
            Item? root;
            if (request.Items is { Count: > 0 })
            {
                // a carried item: it joins the stash for a moment so the same placing code serves both
                var ids = request.Items.Select(x => x.Id.ToString()).ToHashSet();
                var top = request.Items.FirstOrDefault(x => string.IsNullOrEmpty(x.ParentId) || x.ParentId == "NULL_PARENT" || !ids.Contains(x.ParentId));
                if (top == null)
                {
                    response.Error = "No item sent";
                    return response;
                }

                added = ids.ToList();
                // the profile still holds the pre-raid copy of what the player took out of the pack: it must not exist twice
                pmc.Inventory!.Items!.RemoveAll(x => ids.Contains(x.Id.ToString()));
                foreach (var part in request.Items)
                {
                    pmc.Inventory!.Items!.Add(part.Id == top.Id ? part with { ParentId = pmc.Inventory.Stash.ToString(), SlotId = "hideout", Location = null } : part);
                }

                root = pmc.Inventory!.Items!.First(x => x.Id == top.Id);
                request.Id = root.Id.ToString();
            }
            else
            {
                root = InStash(pmc, request.Id);
                if (root == null && request.Area == 26)
                {
                    // a weapon that stands in one of the weapon racks
                    var racks = new HashSet<string?> { ContainerOf(pmc, 24, table), ContainerOf(pmc, 25, table) };
                    root = pmc.Inventory!.Items!.FirstOrDefault(x => x.Id.ToString() == request.Id && x.ParentId != null && racks.Contains(x.ParentId));
                }
            }

            if (root == null)
            {
                response.Error = "That item is not in the stash";
                return response;
            }

            void Undo()
            {
                if (added != null)
                {
                    pmc!.Inventory!.Items!.RemoveAll(x => added.Contains(x.Id.ToString()));
                }
            }

            if (!Accepts(helper, slot.Filter, root.Template.ToString()))
            {
                Undo();
                response.Error = "The slot does not take this item";
                return response;
            }

            if (slot.Grid && request.X != null && request.Y != null)
            {
                // dropped on a cell (author 2026-12-12: drag and drop): exactly there, or not at all
                if (!PlaceAt(pmc, services, root, holder!, slotName, slot, request))
                {
                    Undo();
                    response.Error = "That place is not free";
                    return response;
                }
            }
            else if (slot.Grid)
            {
                // a free place in the grid: the inventory helper finds it and writes it into the item
                var group = new List<Item> { root };
                var known = new HashSet<string> { root.Id.ToString() };
                for (var i = 0; i < group.Count; i++)
                {
                    foreach (var child in pmc.Inventory.Items.Where(x => x.ParentId == group[i].Id.ToString()))
                    {
                        if (known.Add(child.Id.ToString()))
                        {
                            group.Add(child);
                        }
                    }
                }

                var inventoryType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "InventoryHelper" && t.IsClass);
                dynamic? inventory = inventoryType == null ? null : services.GetService(inventoryType);
                if (inventory == null)
                {
                    Undo();
                    response.Error = "No inventory helper";
                    return response;
                }

                int[,] map = inventory.GetContainerMap(slot.CellsH, slot.CellsV, pmc.Inventory.Items, new MongoId(holder!));
                dynamic result = inventory.PlaceItemInContainer(map, group, holder, slotName);
                if (!((bool?)result.Success ?? false))
                {
                    Undo();
                    response.Error = "There is no room left for this item";
                    return response;
                }
            }
            else
            {
                var index = pmc.Inventory.Items.FindIndex(x => x.Id == root.Id);
                var stack = ProHideout.StackOf(root);
                if (stack > 1 && !pmc.Inventory.Items.Any(x => x.ParentId == root.Id.ToString()))
                {
                    // a slot holds one piece (author 2026-11-26: 13 trophies went in as one stack of 13, and the game could not read the profile): one piece goes in, the rest stays where it was
                    pmc.Inventory.Items[index] = root with { Upd = (root.Upd ?? new Upd()) with { StackObjectsCount = stack - 1 } };
                    pmc.Inventory.Items.Add(root with { Id = new MongoId(), ParentId = holder, SlotId = slotName, Location = null, Upd = (root.Upd ?? new Upd()) with { StackObjectsCount = 1 } });
                }
                else
                {
                    pmc.Inventory.Items[index] = root with { ParentId = holder, SlotId = slotName, Location = null };
                }
            }

            if (request.Area == 16)
            {
                FameBonus(pmc, services);
            }

            ProLog.Info("Put " + root.Template + " into slot " + request.Slot + " of stand " + request.Area + ".");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stands", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }

    public static StandsResponse Take(MongoId sessionId, StandsRequest request, ProfileHelper profiles, IServiceProvider services, HideoutTable table,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, EventOutputHolder outputs)
    {
        var response = new StandsResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var container = pmc == null || !Areas.Contains(request.Area) ? null : ContainerOf(pmc, request.Area, table);
            (string? Id, string? Template, string Slot) located = pmc == null || container == null ? (null, null, request.Slot) : HolderOf(pmc, request.Area, container, request.Slot);
            var holder = located.Id;
            var slotName = located.Slot;
            var root = holder == null ? null : pmc!.Inventory!.Items!.FirstOrDefault(x => x.ParentId == holder
                && (request.Id.Length > 0 ? x.Id.ToString() == request.Id : x.SlotId == slotName));
            if (pmc == null || root == null)
            {
                response.Error = "The slot is empty";
                return response;
            }

            var ids = new HashSet<string> { root.Id.ToString() };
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

            var moved = pmc.Inventory.Items.Where(x => ids.Contains(x.Id.ToString())).ToList();
            pmc.Inventory.Items.RemoveAll(x => ids.Contains(x.Id.ToString()));
            moved = moved.Select(x => x.Id == root.Id ? x with { ParentId = null, SlotId = null, Location = null } : x).ToList();
            response.Where = ProStash.Put(sessionId, pmc, moved, services, mail, outputs.GetOutput(sessionId));
            if (request.Area == 16)
            {
                FameBonus(pmc, services);
            }

            ProLog.Info("Took " + root.Template + " out of slot " + request.Slot + " of stand " + request.Area + " (" + response.Where + ").");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stands", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }
}
