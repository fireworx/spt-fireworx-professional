using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;

namespace Professional;

/// <summary>
/// A virtual repair station for the carried weapons, armor, rigs, helmets and their plates. At a hideout zone the repair kits
/// in the inventory are used up (the most used kit first), at a trader zone it is paid in roubles. A repair always goes to the
/// full original durability, with no loss of the maximum, which the game normally never allows.
/// Everything is read and set by name from the item's components, so a different game version only loses the repair, never the game.
/// </summary>
public static class RepairStation
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    private const string Roubles = "5449016a4bdc2d6f028b456f";

    private sealed class Part
    {
        public Item Item;
        public object Component;
        public double Current;
        public double Max;
        public double Full;
        public double Missing => Math.Max(0, Full - Current);
    }

    private sealed class Kit
    {
        public Item Item;
        public object Component;
        public double Resource;
        public double MaxResource;
        public bool ForWeapons;
        public double Ratio => MaxResource > 0 ? Resource / MaxResource : 1;
    }

    private static bool _shop;
    private static readonly HashSet<string> Logged = new HashSet<string>();

    /// <summary>Opens the repair station: with kits at a hideout zone, paid with roubles at a trader zone.</summary>
    public static async void Open(bool shop)
    {
        _shop = shop;
        var groups = await Load();
        if (groups != null)
        {
            MessagesPanel.Open(shop ? "REPAIR SHOP" : "REPAIR STATION", "WHAT", "REPAIR", groups, Load, false);
        }
    }

    // ---------------------------------------------------------------- reading and setting by name

    private static object Member(object target, string name)
    {
        var property = FindProperty(target.GetType(), name);
        return property != null ? property.GetValue(target, null) : target.GetType().GetField(name, Any)?.GetValue(target);
    }

    /// <summary>A property by name; when a subclass hides one of its parent (same name twice) the most derived one wins.</summary>
    private static PropertyInfo FindProperty(Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            foreach (var property in t.GetProperties(Any | BindingFlags.DeclaredOnly))
            {
                if (property.Name == name && property.GetIndexParameters().Length == 0)
                {
                    return property;
                }
            }
        }

        return null;
    }

    private static bool Number(object target, string name, out double value)
    {
        value = 0;
        try
        {
            var raw = target == null ? null : Member(target, name);
            if (raw == null || raw is string || raw is bool)
            {
                return false;
            }

            value = Convert.ToDouble(raw);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SetNumber(object target, string name, double value)
    {
        try
        {
            var type = target.GetType();
            var property = FindProperty(type, name);
            if (property != null && property.CanWrite)
            {
                property.SetValue(target, Convert.ChangeType(value, property.PropertyType), null);
                return true;
            }

            var field = type.GetField(name, Any) ?? type.GetField("_" + name, Any) ?? type.GetField("<" + name + ">k__BackingField", Any);
            if (field != null)
            {
                field.SetValue(target, Convert.ChangeType(value, field.FieldType));
                return true;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Repair: could not set " + name + ": " + e.Message);
        }

        return false;
    }

    private static IEnumerable<object> Components(Item item)
    {
        return (Member(item, "Components") as IEnumerable ?? new object[0]).Cast<object>().Where(c => c != null);
    }

    private static Part PartOf(Item item)
    {
        foreach (var component in Components(item))
        {
            if (component.GetType().Name.IndexOf("Repairable", StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            if (!Number(component, "Durability", out var current) || !Number(component, "MaxDurability", out var max))
            {
                continue;
            }

            if (!Number(component, "TemplateDurability", out var full) && !Number(Member(item, "Template"), "MaxDurability", out full))
            {
                full = max;
            }

            if (full < max)
            {
                full = max;
            }

            return new Part { Item = item, Component = component, Current = current, Max = max, Full = full };
        }

        return null;
    }

    private static bool IsWeapon(Item item) => item is EFT.InventoryLogic.Weapon;

    private static Kit KitOf(Item item)
    {
        foreach (var component in Components(item))
        {
            if (component.GetType().Name.IndexOf("RepairKit", StringComparison.OrdinalIgnoreCase) < 0)
            {
                continue;
            }

            if (!Number(component, "Resource", out var resource))
            {
                continue;
            }

            Number(Member(item, "Template"), "MaxRepairResource", out var max);
            var name = (item.ShortName.Localized() + " " + (item.TemplateId + " Name").Localized() + " " + item.TemplateId).ToLowerInvariant();
            var forWeapons = name.Contains("weapon") || name.Contains("waffe") || name.Contains("gun");
            if (Logged.Add("kit " + item.TemplateId))
            {
                Plugin.Log("Repair kit " + item.TemplateId + " (" + item.ShortName.Localized() + ") " + component.GetType().Name + ": resource " + resource + "/" + max + ", for " + (forWeapons ? "weapons" : "armor")
                           + "; template members: " + string.Join(",", Member(item, "Template")?.GetType().GetMembers(Any).Select(m => m.Name).Distinct().Where(n => n.IndexOf("Repair", StringComparison.OrdinalIgnoreCase) >= 0).ToArray() ?? new string[0]));
            }

            return new Kit { Item = item, Component = component, Resource = resource, MaxResource = max > 0 ? max : Math.Max(resource, 1), ForWeapons = forWeapons };
        }

        return null;
    }

    // ---------------------------------------------------------------- the window

    private static readonly Dictionary<string, double> Prices = new Dictionary<string, double>();

    private static double Price(Item item)
    {
        if (Prices.TryGetValue(item.TemplateId.ToString(), out var known) && known > 0)
        {
            return known;
        }

        Number(Member(item, "Template"), "CreditsPrice", out var price);
        return price;
    }

    /// <summary>The handbook prices come from the server; ask once per kind of item.</summary>
    private static async Task LoadPrices(IEnumerable<Item> items)
    {
        foreach (var tpl in items.Select(x => x.TemplateId.ToString()).Distinct().Where(x => !Prices.ContainsKey(x)).ToList())
        {
            try
            {
                var reply = Newtonsoft.Json.Linq.JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/repair/price", "{\"Tpl\":\"" + tpl + "\"}"));
                Prices[tpl] = (bool?)reply["Ok"] == true ? (double)reply["Price"] : 0;
                if (Prices[tpl] <= 0)
                {
                    Plugin.LogError("Repair price for " + tpl + ": none (" + reply["Error"] + ")");
                }
            }
            catch (Exception e)
            {
                Prices[tpl] = 0;
                Plugin.LogError("Repair price for " + tpl + " failed: " + e.Message);
            }
        }
    }

    private static string NameOf(Item item)
    {
        var name = item.ShortName.Localized();
        if (string.IsNullOrWhiteSpace(name) || name == item.TemplateId + " ShortName")
        {
            name = (item.TemplateId + " Name").Localized();
        }

        return string.IsNullOrWhiteSpace(name) ? item.TemplateId.ToString() : name;
    }

    private static int Cost(Part part)
    {
        var tmax = Math.Max(1, part.Full);
        var price = Price(part.Item);
        return (int)Math.Max(1, Math.Ceiling(price * (part.Missing / tmax) * Plugin.RepairPriceFactor));
    }

    private static List<Part> Damaged(Player player)
    {
        var parts = new List<Part>();
        foreach (var item in LocalTrade.CarriedItems(player))
        {
            var part = PartOf(item);
            if (part != null && part.Missing > 0.05)
            {
                parts.Add(part);
            }
        }

        return parts;
    }

    // a check of the headwear and body armor that are carried (author 2026-11-28: a helmet was not offered): every item with an armor or visor part is written to the log with its parts, its durability and
    // whether the list offers it, so it can be seen why one is left out
    private static void ArmorCheck(Player player, List<Part> offered)
    {
        try
        {
            var lines = 0;
            foreach (var item in LocalTrade.CarriedItems(player))
            {
                var names = Components(item).Select(c => c.GetType().Name).ToList();
                var worn = item.Parent?.Container?.ID ?? "";
                var wornGear = worn == "Headwear" || worn == "FaceCover" || worn == "ArmorVest" || worn == "Eyewear" || worn == "Earpiece" || worn == "TacticalVest";
                if (!wornGear && !names.Any(n => n.IndexOf("Armor", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("FaceShield", StringComparison.OrdinalIgnoreCase) >= 0 || n.IndexOf("Helmet", StringComparison.OrdinalIgnoreCase) >= 0))
                {
                    continue;
                }

                var part = PartOf(item);
                var shown = offered.Any(p => ReferenceEquals(p.Item, item));
                string reading;
                if (part != null)
                {
                    reading = "durability " + part.Current.ToString("0.#") + "/" + part.Max.ToString("0.#") + " (full " + part.Full.ToString("0.#") + ", missing " + part.Missing.ToString("0.#") + ")";
                }
                else
                {
                    reading = "no repairable part with durability";
                }

                var slot = item.Parent?.Container?.ID;
                Plugin.Log("Repair check: " + NameOf(item) + " (" + item.TemplateId + ", in " + slot + ") parts [" + string.Join(",", names) + "] " + reading + " -> " + (shown ? "offered" : part != null && part.Missing <= 0.05 ? "not offered: full" : "NOT offered"));
                if (++lines >= 40)
                {
                    break;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Repair check: " + e.Message);
        }
    }

    private static async Task<List<MessagesPanel.Group>> Load()
    {
        await Task.Yield();
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return null;
        }

        try
        {
            var weapons = new MessagesPanel.Group { Name = "Weapons", Key = "1" };
            var armor = new MessagesPanel.Group { Name = "Armor and plates", Key = "2" };
            var damaged = Damaged(player);
            ArmorCheck(player, damaged);
            if (_shop)
            {
                await LoadPrices(damaged.Select(x => x.Item));
            }

            foreach (var part in damaged.OrderBy(x => NameOf(x.Item)))
            {
                var p = part;
                var weapon = IsWeapon(p.Item);
                var parent = p.Item.Parent?.Container?.ParentItem;
                var row = new MessagesPanel.Row
                {
                    Item = p.Item,
                    Label = NameOf(p.Item) + "   " + p.Current.ToString("0.#") + " / " + p.Full.ToString("0.#"),
                    Note = parent != null && !weapon ? "in " + parent.ShortName.Localized() : null,
                    Verb = _shop ? "PAY " + Cost(p).ToString("N0") + " RUB" : "USE KIT",
                    NoBulk = false,
                    Act = () => RepairOne(p.Item, weapon),
                };
                (weapon ? weapons : armor).Rows.Add(row);
            }

            var groups = new List<MessagesPanel.Group>();
            foreach (var group in new[] { weapons, armor })
            {
                if (group.Rows.Count > 0)
                {
                    var rows = group.Rows.ToList();
                    group.Name = group.Name + "  (" + rows.Count + ")";
                    group.ActionLabel = "REPAIR ALL";
                    group.Action = async () => await RepairAll(rows);
                    groups.Add(group);
                }
            }

            if (groups.Count == 0)
            {
                groups.Add(new MessagesPanel.Group { Name = "Nothing to repair", Rows = { new MessagesPanel.Row { Label = "Everything you carry is in full condition." } } });
            }

            return groups;
        }
        catch (Exception e)
        {
            Plugin.LogError("Repair list failed: " + e);
            NotificationGate.Warn("Could not read the damaged items, see log.");
            return null;
        }
    }

    /// <summary>For the bar in the inventory at a trader: how many carried things are damaged and what repairing them all costs.</summary>
    internal static async Task<(int Count, long Price)> ShopSummary()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return (0, 0);
        }

        _shop = true;
        var damaged = Damaged(player);
        await LoadPrices(damaged.Select(x => x.Item));
        return (damaged.Count, damaged.Sum(p => (long)Cost(p)));
    }

    /// <summary>The button REPAIR ALL in the inventory at a trader: everything carried that is damaged, paid in roubles.</summary>
    internal static async Task<bool> ShopRepairAll()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return false;
        }

        _shop = true;
        var damaged = Damaged(player).OrderBy(x => NameOf(x.Item)).ToList();
        await LoadPrices(damaged.Select(x => x.Item));
        var done = 0;
        foreach (var part in damaged)
        {
            if (!await RepairOne(part.Item, IsWeapon(part.Item)))
            {
                break;
            }

            done++;
        }

        Plugin.Log("Repair shop: " + done + " of " + damaged.Count + " item(s) repaired from the inventory.");
        return done == damaged.Count;
    }

    private static async Task<bool> RepairAll(List<MessagesPanel.Row> rows)
    {
        var done = 0;
        foreach (var row in rows)
        {
            if (!await row.Act())
            {
                break;
            }

            done++;
        }

        return done == rows.Count;
    }

    // ---------------------------------------------------------------- repairing

    private static List<Part> PartsOf(Item root)
    {
        // the item itself and what sits in its slots (plates, soft armor), through the slots only
        var parts = new List<Part>();
        void Walk(Item item)
        {
            var part = PartOf(item);
            if (part != null && part.Missing > 0.05)
            {
                parts.Add(part);
            }

            if (item is CompoundItem compound && compound.Slots != null)
            {
                foreach (var slot in compound.Slots)
                {
                    if (slot.ContainedItem != null)
                    {
                        Walk(slot.ContainedItem);
                    }
                }
            }
        }

        Walk(root);
        return parts;
    }

    private static async Task<bool> RepairOne(Item item, bool weapon)
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return false;
        }

        try
        {
            var parts = PartsOf(item);
            if (parts.Count == 0)
            {
                return true;
            }

            var name = NameOf(item);
            if (_shop)
            {
                var cost = parts.Sum(Cost);
                if (!await Pay(player, cost))
                {
                    NotificationGate.Warn("Not enough roubles for " + name + " (" + cost.ToString("N0") + ").");
                    return false;
                }

                foreach (var part in parts)
                {
                    Restore(part);
                }

                NotificationGate.Message("Repaired " + name + " for " + cost.ToString("N0") + " roubles.");
                Plugin.Log("Repair shop: " + name + " repaired for " + cost + " roubles.");
                return true;
            }

            var missing = parts.Sum(x => x.Missing);
            var used = await UseKits(player, parts, weapon);
            if (used <= 0)
            {
                NotificationGate.Warn("No " + (weapon ? "weapon" : "armor") + " repair kit in your inventory or stash.");
                return false;
            }

            NotificationGate.Message(used + 0.01 >= missing ? "Repaired " + name + "." : "Repaired " + name + " as far as the kits reached.");
            return used + 0.01 >= missing;
        }
        catch (Exception e)
        {
            Plugin.LogError("Repair failed: " + e);
            NotificationGate.Warn("Could not repair, see log.");
            return false;
        }
    }

    // the views of the item and of what it sits in (a plate in a helmet: the helmet shows the sum, 180/180) are told that the values changed (author 2026-11-28: the display was not updated after a repair)
    private static void Refresh(Part part)
    {
        try
        {
            var item = part.Item;
            for (var depth = 0; item != null && depth < 6; depth++)
            {
                item.RaiseRefreshEvent(false, false);
                item = item.Parent?.Container?.ParentItem;
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Repair refresh: " + e.Message);
        }
    }

    private static void Restore(Part part)
    {
        SetNumber(part.Component, "MaxDurability", part.Full);
        SetNumber(part.Component, "Durability", part.Full);
        part.Current = part.Max = part.Full;
        Refresh(part);
    }

    private sealed class StashKit
    {
        public string Id;
        public double Resource;
        public double Max;
        public double Ratio => Max > 0 ? Resource / Max : 1;
    }

    private static readonly string[] WeaponKits = { "5910968f86f77425cf569c32" };
    private static readonly string[] ArmorKits = { "591094e086f7747caa7bb2ef" };

    private static async Task<List<StashKit>> StashKits(bool weapon)
    {
        var list = new List<StashKit>();
        try
        {
            var reply = Newtonsoft.Json.Linq.JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/repair/kits", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Repair kits in the stash: " + reply["Error"]);
                return list;
            }

            var wanted = weapon ? WeaponKits : ArmorKits;
            foreach (var entry in reply["Items"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
            {
                if (wanted.Contains((string)entry["Tpl"]))
                {
                    list.Add(new StashKit { Id = (string)entry["Id"], Resource = (double)entry["Resource"], Max = (double)entry["Max"] });
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Repair kits in the stash failed: " + e.Message);
        }

        return list;
    }

    private static async Task<bool> UseStashKit(StashKit kit, double left)
    {
        try
        {
            var body = Newtonsoft.Json.JsonConvert.SerializeObject(new { kit.Id, Resource = left });
            var reply = Newtonsoft.Json.Linq.JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/repair/usekit", body));
            return (bool?)reply["Ok"] ?? false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Repair kit in the stash failed: " + e.Message);
            return false;
        }
    }

    private static void Gain(Part part, double gained, bool done)
    {
        if (done)
        {
            Restore(part);
            return;
        }

        SetNumber(part.Component, "MaxDurability", part.Full);
        SetNumber(part.Component, "Durability", Math.Min(part.Full, part.Current + gained));
        part.Current += gained;
        part.Max = part.Full;
        Refresh(part);
    }

    /// <summary>
    /// Repairs the parts with the kits: first the ones in the inventory, then the ones in the stash, each time the most used kit first.
    /// Returns the durability points that were restored.
    /// </summary>
    private static async Task<double> UseKits(Player player, List<Part> parts, bool weapon)
    {
        var restored = 0.0;
        var unit = Math.Max(0.01, Plugin.KitDurabilityPerUnit);
        List<StashKit> stash = null;
        foreach (var part in parts)
        {
            while (part.Missing > 0.05)
            {
                var need = part.Missing / unit;
                var kit = LocalTrade.CarriedItems(player).Select(KitOf).Where(k => k != null && k.ForWeapons == weapon && k.Resource > 0.001)
                    .OrderBy(k => k.Ratio).ThenBy(k => k.Resource).FirstOrDefault();
                if (kit != null)
                {
                    var use = Math.Min(need, kit.Resource);
                    SetNumber(kit.Component, "Resource", Math.Max(0, kit.Resource - use));
                    Gain(part, use * unit, use >= need - 0.0001);
                    restored += use * unit;
                    if (kit.Resource - use <= 0.001)
                    {
                        await LocalTrade.Take(player, kit.Item, 1); // an empty kit is gone
                    }

                    continue;
                }

                stash ??= await StashKits(weapon);
                var spare = stash.Where(k => k.Resource > 0.001).OrderBy(k => k.Ratio).ThenBy(k => k.Resource).FirstOrDefault();
                if (spare == null)
                {
                    return restored;
                }

                var take = Math.Min(need, spare.Resource);
                var left = Math.Max(0, spare.Resource - take);
                if (!await UseStashKit(spare, left))
                {
                    return restored;
                }

                spare.Resource = left;
                Gain(part, take * unit, take >= need - 0.0001);
                restored += take * unit;
            }
        }

        return restored;
    }

    /// <summary>Takes roubles out of the carried stacks.</summary>
    private static async Task<bool> Pay(Player player, int amount)
    {
        var stacks = LocalTrade.CarriedItems(player).Where(i => i.TemplateId == Roubles).OrderBy(i => i.StackObjectsCount).ToList();
        if (stacks.Sum(s => (long)s.StackObjectsCount) < amount)
        {
            return false;
        }

        var left = amount;
        foreach (var stack in stacks)
        {
            if (left <= 0)
            {
                break;
            }

            var take = Math.Min(left, stack.StackObjectsCount);
            if (!await LocalTrade.Take(player, stack, take))
            {
                return false;
            }

            left -= take;
        }

        return true;
    }
}
