using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;

namespace Professional;

/// <summary>
/// The weapon racks and the gear rack as virtual containers of the window (author 2026-12-12: "the whole reload annoys me, it is the standard"): loaded once from the server
/// (<c>stands/load</c>) into items of the game with a controller of their own, like the rented stash. The window draws their grids and slots with its blocks, a move goes through the
/// controller and only the changed places are drawn again; after a move the changed stand goes back to the server as a whole (<c>stands/save</c>), after the stash sent its change.
/// </summary>
internal static class StandStore
{
    internal sealed class Stand
    {
        public int Area;
        public int Level;
        public CompoundItem Root;
        public ItemController Controller;
        public string Sent;
    }

    private static readonly Dictionary<int, Stand> Stands = new Dictionary<int, Stand>();

    /// <summary>The plans of the gear rack by slot ("Stand1/Headwear"): the template and the parts (slot path to template).</summary>
    internal static readonly Dictionary<string, (string Tpl, Dictionary<string, string> Parts)> Plans = new Dictionary<string, (string, Dictionary<string, string>)>();

    internal static bool Loaded => Stands.Count > 0 || _loadedEmpty;
    private static bool _loadedEmpty;

    internal static Stand Of(int area) => Stands.TryGetValue(area, out var stand) ? stand : null;

    internal static IEnumerable<Stand> All => Stands.Values.OrderBy(s => s.Area);

    /// <summary>Loads the stands (once; the window keeps them until it closes).</summary>
    internal static async Task<bool> Load()
    {
        if (Loaded)
        {
            return true;
        }

        var player = GamePlayerOwner.MyPlayer;
        var profile = StashScreen.CurrentProfile;
        if (profile == null)
        {
            return false;
        }

        try
        {
            var reply = await ProServer.Ask("/pro/stands/load", "{}");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Stands: loading failed: " + reply["Error"]);
                return false;
            }

            Stands.Clear();
            foreach (var area in reply["Areas"] as JArray ?? new JArray())
            {
                var number = (int)area["Area"];
                var rootId = (string)area["Root"];
                var flat = area["Items"] as JArray ?? new JArray();
                var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(flat.ToString(Formatting.None).ParseJsonTo<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<JsonType.FlatItem>>(), true);
                if (tree.Items == null || !tree.Items.TryGetValue(rootId, out var rootItem) || !(rootItem is CompoundItem root))
                {
                    Plugin.LogError("Stands: the container of area " + number + " could not be built.");
                    continue;
                }

                foreach (var part in root.GetAllItems())
                {
                    part.PinLockState = EItemPinLockState.Free;
                }

                var stand = new Stand
                {
                    Area = number,
                    Level = (int?)area["Level"] ?? 0,
                    Root = root,
                    Controller = new ItemController(root, profile.Id, profile.Nickname),
                };
                stand.Sent = Signature(stand);
                Stands[number] = stand;
            }

            Plans.Clear();
            foreach (var plan in (reply["Plans"] as JObject ?? new JObject()).Properties())
            {
                var parts = (plan.Value["Parts"] as JObject)?.Properties().ToDictionary(p => p.Name, p => (string)p.Value) ?? new Dictionary<string, string>();
                Plans[plan.Name] = ((string)plan.Value["Tpl"] ?? "", parts);
            }

            _loadedEmpty = Stands.Count == 0;
            Plugin.Log("TEST stands loaded as containers: " + string.Join(", ", Stands.Values.Select(s => s.Area + " (" + s.Root.GetAllItems().Count(i => !Il2.Same(i, s.Root)) + " item(s))")) + ", " + Plans.Count + " loadout plan(s) - ok.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stands: loading failed: " + e);
            Stands.Clear();
            return false;
        }
    }

    /// <summary>Everything below the container as flat items (what goes back to the server).</summary>
    private static JArray Flat(Stand stand)
    {
        // the whole tree from the container, the container left out: the top items keep their parent and place (flattening them alone made them roots without a parent,
        // the server dropped them as orphans and emptied the stand - the mannequins of the gear rack were lost so, 2026-12-12)
        var rootId = stand.Root.Id.ToString();
        var all = JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(new[] { (Item)stand.Root }).ToJson());
        return new JArray(all.Where(i => (string)i["_id"] != rootId));
    }

    private static string Signature(Stand stand)
    {
        try
        {
            return string.Join(";", stand.Root.GetAllItems().Where(i => !Il2.Same(i, stand.Root)).Select(i => i.Id + "@" + i.CurrentAddress?.Container?.ParentItem?.Id + "/" + i.CurrentAddress?.Container?.ID
                + (i.CurrentAddress is GridItemAddress g ? ":" + g.LocationInGrid.x + "," + g.LocationInGrid.y + "," + (int)g.LocationInGrid.r : "") + "x" + i.StackObjectsCount).OrderBy(s => s, StringComparer.Ordinal));
        }
        catch (Exception)
        {
            return "?";
        }
    }

    /// <summary>Sends every stand that changed since it was loaded or sent (after the stash sent its own change).</summary>
    internal static async Task SaveNow()
    {
        foreach (var stand in Stands.Values.ToList())
        {
            var now = Signature(stand);
            if (now == stand.Sent)
            {
                continue;
            }

            try
            {
                var items = Flat(stand);
                var reply = await ProServer.Ask("/pro/stands/save", new JObject { ["Area"] = stand.Area, ["Items"] = items }.ToString(Formatting.None));
                if ((bool?)reply["Ok"] ?? false)
                {
                    stand.Sent = now;
                    Plugin.Log("TEST stands saved: area " + stand.Area + " (" + items.Count + " item(s)) - ok.");
                }
                else
                {
                    Plugin.LogError("Stands: saving area " + stand.Area + " failed: " + reply["Error"]);
                    NotificationGate.Warn("The stand could not be saved: " + reply["Error"]);
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Stands: saving area " + stand.Area + " failed: " + e.Message);
            }
        }
    }

    /// <summary>The stand that holds the item (anywhere inside), null when none.</summary>
    internal static Stand Holder(Item item)
    {
        if (item == null || Stands.Count == 0)
        {
            return null;
        }

        var current = item;
        for (var i = 0; i < 40 && current != null; i++)
        {
            foreach (var stand in Stands.Values)
            {
                if (Il2.Same(current, stand.Root))
                {
                    return stand;
                }
            }

            current = current.CurrentAddress?.Container?.ParentItem;
        }

        return null;
    }

    internal static bool Holds(Item item) => Holder(item) != null;

    /// <summary>The window closed: the stands go back (if changed) and are let go.</summary>
    internal static async Task Unload()
    {
        if (!Loaded)
        {
            return;
        }

        await SaveNow();
        Stands.Clear();
        Plans.Clear();
        _loadedEmpty = false;
    }

    /// <summary>The slot of the gear rack an item stands in ("Stand1/Headwear"), null when it does not stand directly in one.</summary>
    internal static string GearSlotOf(Item item)
    {
        var gear = Of(26);
        if (item == null || gear == null || !(item.CurrentAddress is SlotItemAddress slot))
        {
            return null;
        }

        var mannequin = slot.Container?.ParentItem;
        if (mannequin == null || !(mannequin.CurrentAddress is SlotItemAddress stand) || !Il2.Same(stand.Container?.ParentItem, gear.Root))
        {
            return null;
        }

        return stand.Container.ID + "/" + slot.Container.ID;
    }

    /// <summary>Keeps the plan of a slot of the gear rack (no template: forgotten).</summary>
    internal static void SetPlan(string slot, string tpl, Dictionary<string, string> parts)
    {
        if (string.IsNullOrEmpty(tpl))
        {
            Plans.Remove(slot);
        }
        else
        {
            Plans[slot] = (tpl, parts ?? new Dictionary<string, string>());
        }

        _ = ProServer.Ask("/pro/stands/plan", JsonConvert.SerializeObject(new { Slot = slot, PlanTpl = tpl ?? "", Plan = parts ?? new Dictionary<string, string>() }));
    }
}
