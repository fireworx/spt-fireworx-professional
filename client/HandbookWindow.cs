using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The handbook of the game in the menu "Anywhere" (author 2026-11-28): the categories on the left (with their path), the items of a category on the right with picture, name and the handbook
/// price (also per cell of the stash); the text filter looks through the names and prices, the first entry holds all items, the second the items on the wishlist. Each item has a button WISHLIST or UNWISH
/// (the wishlist of the game: the loot markers mark it and the loot of it is more likely when a map is made); a wished item says "wishlisted" in its line, so the filter finds it too. The data
/// (categories, items, prices) are the handbook of the server, the names and pictures the game's own. The items are made once (a few frames), then kept.
/// </summary>
internal static class HandbookWindow
{
    private sealed class Entry
    {
        public string Id, Parent, Name, PriceText;
        public Item Item;
        public bool CanWish;
    }

    private static List<Entry> _entries;
    private static Dictionary<string, (string Parent, int Order)> _categories;
    private static bool _loading;

    internal static Task Open()
    {
        if (_entries != null)
        {
            Show();
            return Task.CompletedTask;
        }

        if (!_loading && Plugin.Instance != null)
        {
            _loading = true;
            Plugin.Instance.StartCoroutine(Build());
        }

        return Task.CompletedTask;
    }

    private static async void Show()
    {
        await StockWindow.Load(); // the items say how many are kept
        MessagesPanel.Open("HANDBOOK", "CATEGORIES", "", Groups(), () => Task.FromResult(Groups()), false);
    }

    private static WishlistManager Manager() => GamePlayerOwner.MyPlayer?.Profile?.WishlistManager;

    private static bool Wished(WishlistManager manager, string id)
    {
        try
        {
            return manager != null && manager.IsInWishlist(id, false, out _);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool SafeExamined(Profile profile, Item item)
    {
        try
        {
            return profile.Examined(item);
        }
        catch (Exception)
        {
            return false;
        }
    }

    // ---- the places and the bosses (author 2026-11-29): from the boss spawns of the maps of the server ----
    private sealed class Boss
    {
        public string Role, Escort, Amount;
        public double Chance;
    }

    private static List<(string Key, List<Boss> Bosses)> _world = new List<(string, List<Boss>)>();

    private static string RoleName(string role) => HideoutBuild.Localized(role, role);

    // with the setting Handbook Shows Only Known: the map you stand on and the maps you have been on
    private static bool KnownMap(string key) => !Plugin.HandbookOnlyKnown || string.Equals(key, FastTravel.CurrentMap(), StringComparison.OrdinalIgnoreCase) || Discovery.KnowsMap(key);

    private static string EscortText(Boss boss) => string.IsNullOrEmpty(boss.Escort) ? "no escort" : "escort: " + (string.IsNullOrEmpty(boss.Amount) ? "" : boss.Amount + " x ") + RoleName(boss.Escort);

    private static IEnumerable<MessagesPanel.Group> WorldGroups()
    {
        var maps = _world.Where(m => KnownMap(m.Key)).OrderBy(m => FastTravel.MapName(m.Key)).ToList();
        foreach (var map in maps)
        {
            var group = new MessagesPanel.Group { Name = "LOCATIONS > " + FastTravel.MapName(map.Key), Key = "loc:" + map.Key };
            var traders = string.Join(", ", Discovery.TradersOn(map.Key).Select(ZoneService.TraderName));
            if (traders.Length > 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "Traders: " + traders, Good = true });
            }

            var ways = FastTravel.ServerPoints.Where(p => string.Equals(p.From, map.Key, StringComparison.OrdinalIgnoreCase) && p.HasArrival).Select(p => FastTravel.MapName(p.To)).Distinct().OrderBy(n => n).ToList();
            if (ways.Count > 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "Ways from here: " + string.Join(", ", ways), Good = true });
            }

            foreach (var boss in map.Bosses.OrderByDescending(b => b.Chance))
            {
                group.Rows.Add(new MessagesPanel.Row { Label = RoleName(boss.Role) + "   " + Math.Round(boss.Chance) + " %", Note = EscortText(boss), Good = true });
            }

            if (group.Rows.Count == 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "Nothing is known about this place yet.", Good = false });
            }

            yield return group;
        }

        foreach (var byBoss in maps.SelectMany(m => m.Bosses.Select(b => (Map: m.Key, Boss: b))).GroupBy(x => x.Boss.Role).OrderBy(g => RoleName(g.Key)))
        {
            var group = new MessagesPanel.Group { Name = "BOSSES > " + RoleName(byBoss.Key), Key = "boss:" + byBoss.Key };
            foreach (var spawn in byBoss.OrderByDescending(x => x.Boss.Chance))
            {
                group.Rows.Add(new MessagesPanel.Row { Label = FastTravel.MapName(spawn.Map) + "   " + Math.Round(spawn.Boss.Chance) + " %", Note = EscortText(spawn.Boss), Good = true });
            }

            yield return group;
        }
    }

    private static string NameOf(string id)
    {
        var text = id.Localized();
        return string.IsNullOrEmpty(text) || text == id ? null : text;
    }

    private static string PathOf(string id)
    {
        var parts = new List<string>();
        for (var i = 0; i < 8 && !string.IsNullOrEmpty(id) && _categories.ContainsKey(id); i++)
        {
            parts.Insert(0, NameOf(id) ?? "Other"); // a category the game has no name for
            id = _categories[id].Parent;
        }

        return string.Join(" > ", parts);
    }

    private static List<MessagesPanel.Group> Groups()
    {
        var manager = Manager();
        // the setting Handbook Shows Only Known (immersion, off by default): only what the profile has examined
        IEnumerable<Entry> source = _entries;
        if (Plugin.HandbookOnlyKnown)
        {
            var profile = GamePlayerOwner.MyPlayer?.Profile;
            source = _entries.Where(e => profile != null && SafeExamined(profile, e.Item)).ToList();
        }

        var wished = new HashSet<string>(source.Where(e => e.CanWish && Wished(manager, e.Id)).Select(e => e.Id));
        MessagesPanel.Row RowOf(Entry e)
        {
            var on = wished.Contains(e.Id);
            StockWindow.Kept.TryGetValue(e.Id, out var keep);
            var row = new MessagesPanel.Row { Item = e.Item, Label = e.Name, Note = e.PriceText + (on ? "   ★ wishlisted" : "") + (keep > 0 ? "   keep " + keep : ""), Good = true };
            if (e.CanWish)
            {
                row.Verb = on ? "UNWISH" : "WISHLIST";
                row.NoBulk = true;
                row.Act = () => Toggle(e, !on);
                row.Verb2 = "KEEP +1"; // how many of it are wanted in the stash (author 2026-11-29); less: Stock to keep
                row.Act2 = () => StockWindow.Change(e.Id, 1);
            }

            if (Plugin.DebugMenuEnabled)
            {
                // debug: GIVE mails the item as a message (ammo 100, money 100 000), next to the other buttons (author 2026-12-11)
                row.Buttons = new List<(string, Func<Task<bool>>)>();
                if (row.Act != null)
                {
                    row.Buttons.Add((row.Verb, row.Act));
                    row.Buttons.Add((row.Verb2, row.Act2));
                }

                row.Buttons.Add(("GIVE", () => Give(e)));
            }

            return row;
        }

        var groups = new List<MessagesPanel.Group>
        {
            new MessagesPanel.Group { Name = "ALL ITEMS", Key = "all", NoNameMatch = true, Rows = source.OrderBy(e => e.Name).Select(RowOf).ToList() },
            new MessagesPanel.Group { Name = "WISHLISTED", Key = "wished", NoNameMatch = true, Rows = source.Where(e => wished.Contains(e.Id)).OrderBy(e => e.Name).Select(RowOf).ToList() },
        };
        groups.AddRange(WorldGroups());
        foreach (var byCategory in source.Where(e => _categories.ContainsKey(e.Parent)).GroupBy(e => e.Parent).OrderBy(g => PathOf(g.Key)))
        {
            groups.Add(new MessagesPanel.Group { Name = PathOf(byCategory.Key), Key = byCategory.Key, Rows = byCategory.OrderBy(e => e.Name).Select(RowOf).ToList() });
        }

        return groups;
    }

    /// <summary>Puts the item on or off the wishlist: the server changes the profile, the manager of the game here follows (as the automatic wishlist does).</summary>
    private static async Task<bool> Give(Entry entry)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/give", JsonConvert.SerializeObject(new { Tpl = entry.Id }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Handbook give of " + entry.Id + " failed: " + reply["Error"]);
                NotificationGate.Warn("Could not give " + entry.Name + ": " + reply["Error"]);
                return false;
            }

            Plugin.Log("TEST handbook give: " + entry.Name + " (" + entry.Id + ") asked - ok.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Handbook give of " + entry.Id + " failed: " + e);
            NotificationGate.Warn("Could not give " + entry.Name + ", see log.");
            return false;
        }
    }

    private static async Task<bool> Toggle(Entry entry, bool on)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/wishlist/set", JsonConvert.SerializeObject(new { Tpl = entry.Id, On = on, Group = (int)EWishlistGroup.Other }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("The wishlist could not be changed: " + (string)reply["Error"]);
                return false;
            }

            var manager = Manager();
            if (manager != null)
            {
                MongoID id = entry.Id;
                if (on)
                {
                    manager.AddToWishlist(id, EWishlistGroup.Other, false);
                }
                else
                {
                    manager.RemoveFromWishlist(id, false);
                }
            }

            NotificationGate.Message(on
                ? entry.Name + " is on your wishlist: the loot markers mark it, and it is more likely in the loot of a map."
                : entry.Name + " is off your wishlist.");
            Plugin.Log("TEST handbook wishlist: " + entry.Name + (on ? " put on" : " taken off") + " the wishlist - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Handbook wishlist: " + e.Message);
            NotificationGate.Warn("The wishlist could not be changed, see the log.");
        }

        return false;
    }

    private static IEnumerator Build()
    {
        NotificationGate.Message("Reading the handbook ...");
        JObject reply = null;
        var asked = RequestHandler.PostJsonAsync("/pro/handbook/list", "{}");
        while (!asked.IsCompleted)
        {
            yield return null;
        }

        try
        {
            reply = JObject.Parse(asked.Result);
        }
        catch (Exception e)
        {
            Plugin.LogError("Handbook: " + e.Message);
        }

        if (reply == null || !((bool?)reply["Ok"] ?? false))
        {
            NotificationGate.Warn("The handbook could not be read: " + (string)reply?["Error"]);
            _loading = false;
            yield break;
        }

        _categories = new Dictionary<string, (string Parent, int Order)>();
        foreach (var c in reply["Categories"] as JArray ?? new JArray())
        {
            _categories[(string)c["Id"]] = ((string)c["Parent"] ?? "", (int?)c["Order"] ?? 100);
        }

        var entries = new List<Entry>();
        var factory = Singleton<ItemFactory>.Instance;
        var manager = Manager();
        var raw = (reply["Items"] as JArray ?? new JArray()).ToList();
        var made = 0;
        foreach (var i in raw)
        {
            var id = (string)i["Id"];
            Item item = null;
            try
            {
                item = ItemTile.FromTpl(id);
            }
            catch (Exception)
            {
                // a template that cannot be made is left out
            }

            if (item != null)
            {
                var name = item.Name.Localized();
                if (string.IsNullOrEmpty(name) || name == item.Name)
                {
                    name = item.ShortName.Localized();
                }

                var cells = 1;
                try
                {
                    var size = item.CalculateCellSize();
                    cells = Math.Max(1, size.X * size.Y);
                }
                catch (Exception)
                {
                    // the size of one cell
                }

                var price = (long?)i["Price"] ?? 0L;
                var canWish = false;
                try
                {
                    MongoID mongo = id;
                    canWish = manager != null && manager.IsAvailableForWishlist(mongo); // money and quest items cannot be wished
                }
                catch (Exception)
                {
                    // no button for it
                }

                entries.Add(new Entry
                {
                    Id = id, Parent = (string)i["Parent"] ?? "", Name = name, Item = item, CanWish = canWish,
                    PriceText = price <= 0 ? "no price" : price.ToString("N0") + " RUB" + (cells > 1 ? "   (" + (price / cells).ToString("N0") + " per cell, " + cells + " cells)" : ""),
                });
            }

            if (++made % 80 == 0)
            {
                yield return null; // a few frames, the game keeps running
            }
        }

        // the maps and their bosses
        var askedWorld = RequestHandler.PostJsonAsync("/pro/handbook/world", "{}");
        while (!askedWorld.IsCompleted)
        {
            yield return null;
        }

        try
        {
            var world = JObject.Parse(askedWorld.Result);
            if ((bool?)world["Ok"] ?? false)
            {
                _world = (world["Maps"] as JArray ?? new JArray()).Select(m => ((string)m["Key"], (m["Bosses"] as JArray ?? new JArray()).Select(b => new Boss
                {
                    Role = (string)b["Role"], Chance = (double?)b["Chance"] ?? 0d, Escort = (string)b["Escort"] ?? "", Amount = (string)b["EscortAmount"] ?? "",
                }).ToList())).ToList();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Handbook (places and bosses): " + e.Message);
        }

        _entries = entries;
        _loading = false;
        Plugin.Log("TEST handbook: " + entries.Count + " item(s) made - ok.");
        Show();
    }
}
