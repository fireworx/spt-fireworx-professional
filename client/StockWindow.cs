using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;

namespace Professional;

/// <summary>
/// The stock to keep (author 2026-11-29): how many of an item the player wants in the stash, set with KEEP in the handbook or here. Only full ones count, variants do not count together. While some
/// are missing the item, the ingredients of the missing ones or both go on the wishlist (the automatic wishlist).
/// </summary>
internal static class StockWindow
{
    internal const string Hint = "Keep a stock: press KEEP at an item in the Handbook (menu Anywhere). What is missing in your stash, or its ingredients, goes on the wishlist by itself. The list is Stock to keep.";

    /// <summary>The list as the server gave it last: item to how many are kept (the handbook shows it).</summary>
    internal static readonly Dictionary<string, int> Kept = new Dictionary<string, int>();

    private static JArray _entries = new JArray();

    internal static async Task Open()
    {
        var groups = await Groups();
        if (groups != null)
        {
            MessagesPanel.Open("STOCK TO KEEP", "ITEMS", "", groups, Groups, false);
        }
    }

    internal static Task<bool> Load() => Post("/pro/stock/list", new { });

    /// <summary>One more or less to keep, another mode or recipe; the wishlist follows.</summary>
    internal static async Task<bool> Change(string tpl, int delta, string mode = "", string recipe = "")
    {
        if (await Post("/pro/stock/set", new { Tpl = tpl, Delta = delta, Mode = mode, Recipe = recipe }))
        {
            WishlistSync.Request();
        }

        return false; // the row stays, the window reads itself again
    }

    private static async Task<bool> Post(string route, object body)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync(route, JsonConvert.SerializeObject(body)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Stock: " + reply["Error"]);
                NotificationGate.Warn("Could not read or change the stock to keep.");
                return false;
            }

            _entries = reply["Entries"] as JArray ?? new JArray();
            Kept.Clear();
            foreach (var entry in _entries)
            {
                Kept[(string)entry["Tpl"]] = (int)entry["Keep"];
            }

            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stock: " + e.Message);
            NotificationGate.Warn("Could not read or change the stock to keep, see log.");
            return false;
        }
    }

    private static Item Make(string tpl)
    {
        try
        {
            return Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static string NameOf(Item item, string tpl) => item != null ? item.ShortName.Localized() : tpl;

    private static string ModeText(string mode) => mode == "both" ? "the item and its ingredients" : mode == "ingredients" ? "the ingredients" : "the item";

    private static async Task<List<MessagesPanel.Group>> Groups()
    {
        if (!await Load())
        {
            return null;
        }

        var all = new MessagesPanel.Group { Name = "ALL", Key = "all" };
        var groups = new List<MessagesPanel.Group> { all };
        foreach (var entry in _entries)
        {
            var tpl = (string)entry["Tpl"];
            var keep = (int)entry["Keep"];
            var have = (int?)entry["Have"] ?? 0;
            var mode = (string)entry["Mode"] ?? "item";
            var chosen = (string)entry["Recipe"] ?? "";
            var recipes = (entry["Recipes"] as JArray ?? new JArray()).ToList();
            var item = Make(tpl);
            var name = NameOf(item, tpl);

            all.Rows.Add(new MessagesPanel.Row
            {
                Item = item, Label = name + "   " + have + " / " + keep, Note = "wishlisted while missing: " + ModeText(mode), Good = have >= keep,
                Verb = "+1", Verb2 = "-1", NoBulk = true, Act = () => Change(tpl, 1), Act2 = () => Change(tpl, -1),
            });

            var group = new MessagesPanel.Group { Name = name + "  (" + have + "/" + keep + ")", Key = tpl };
            group.Rows.Add(new MessagesPanel.Row
            {
                Item = item, Label = "Keep " + keep + " in the stash, " + have + " full one(s) there", Good = have >= keep,
                Verb = "+1", Verb2 = "-1", NoBulk = true, Act = () => Change(tpl, 1), Act2 = () => Change(tpl, -1),
            });

            if (recipes.Count == 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "On the wishlist while missing: the item", Note = "no recipe of your stations makes it", Good = true });
            }
            else
            {
                var next = mode == "item" ? "ingredients" : mode == "ingredients" ? "both" : "item";
                group.Rows.Add(new MessagesPanel.Row { Label = "On the wishlist while missing: " + ModeText(mode), Note = "CHANGE: " + ModeText(next), Good = true, Verb = "CHANGE", NoBulk = true, Act = () => Change(tpl, 0, next) });

                var index = Math.Max(0, recipes.FindIndex(r => (string)r["Id"] == chosen));
                var recipe = recipes[index];
                var needs = string.Join(", ", (recipe["Items"] as JArray ?? new JArray()).Select(c => (int)c["Count"] + " x " + NameOf(Make((string)c["Tpl"]), (string)c["Tpl"])));
                var tools = string.Join(", ", (recipe["Tools"] as JArray ?? new JArray()).Select(c => NameOf(Make((string)c["Tpl"]), (string)c["Tpl"])));
                var row = new MessagesPanel.Row
                {
                    Label = "Recipe " + (index + 1) + " of " + recipes.Count + ": " + HideoutBuild.AreaName((int)recipe["Area"]) + ", makes " + (int)recipe["Count"],
                    Note = needs + (tools.Length > 0 ? "   tools: " + tools : ""), Good = true,
                };
                if (recipes.Count > 1)
                {
                    var other = (string)recipes[(index + 1) % recipes.Count]["Id"];
                    row.Verb = "OTHER";
                    row.NoBulk = true;
                    row.Act = () => Change(tpl, 0, "", other);
                }

                group.Rows.Add(row);
            }

            group.Rows.Add(new MessagesPanel.Row { Label = "Do not keep this item any more", Verb = "REMOVE", NoBulk = true, Act = () => Change(tpl, -keep) });
            groups.Add(group);
        }

        if (all.Rows.Count == 0)
        {
            all.Rows.Add(new MessagesPanel.Row { Label = "Nothing to keep yet. Press KEEP at an item in the Handbook (menu Anywhere)." });
        }

        return groups;
    }
}
