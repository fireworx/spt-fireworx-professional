using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;

namespace Professional;

/// <summary>
/// The stash search (TODO 21, author 2026-11-27): the whole stash of the server as a list with the filter of the panel; several terms separated by commas (any of them), "@" terms for a kind of item
/// (@weapons, @ammo, @medical, ...), the caliber, the name you gave an item (its tag) and the box it lies in. Items can be taken into the carried inventory from the list. Built from the old stash window
/// (commit 2305f59) and the idea of the mod StashSearch (MIT, ArchangelWTF / CJ-SPT).
/// </summary>
public static class StashSearch
{
    private const int MaxRows = 400;

    public static async void Open()
    {
        var groups = await Load();
        if (groups != null)
        {
            MessagesPanel.Open("STASH SEARCH", "CATEGORY", "TAKE", groups, Load, true);
            Plugin.Log("TEST stash search: " + groups.Sum(g => g.Rows.Count) / 2 + " item line(s) listed - ok.");
        }
    }

    private static string Localized(string key, string fallback)
    {
        var text = key.Localized();
        return string.IsNullOrEmpty(text) || text == key ? fallback : text;
    }

    private static object Read(object source, string name)
    {
        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var type = source?.GetType();
        return type?.GetProperty(name, flags)?.GetValue(source) ?? type?.GetField(name, flags)?.GetValue(source);
    }
    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/stash/list");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Stash list failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the stash.");
                return null;
            }

            var factory = Singleton<ItemFactory>.Instance;
            var byCategory = new SortedDictionary<string, List<(string Name, MessagesPanel.Row Row)>>();

            // the same item (same kind, place, tag and fill) is one line with its number
            var lines = new List<(string Key, List<JToken> Entries)>();
            var index = new Dictionary<string, List<JToken>>();
            foreach (var entry in reply["Items"] as JArray ?? new JArray())
            {
                var key = (int)entry["Inside"] > 0
                    ? (string)entry["Id"]
                    : (string)entry["Tpl"] + "|" + (string)entry["Box"] + "|" + (string)entry["Tag"] + "|" + (entry["Cur"] == null || entry["Cur"].Type == JTokenType.Null ? "" : Math.Round((double)entry["Cur"], 1).ToString());
                if (!index.TryGetValue(key, out var group))
                {
                    index[key] = group = new List<JToken>();
                    lines.Add((key, group));
                }

                group.Add(entry);
            }

            foreach (var (_, entries) in lines)
            {
                var entry = entries[0];
                var tpl = (string)entry["Tpl"];
                Item item;
                try
                {
                    item = ItemTile.FromTpl(tpl);
                }
                catch (Exception e)
                {
                    Plugin.LogError("Stash: no item for " + tpl + ": " + e.Message);
                    continue;
                }

                var count = (int)entry["Count"];
                var total = entries.Sum(x => (int)x["Count"]);
                var inside = (int)entry["Inside"];
                if (count > 1)
                {
                    item.StackObjectsCount = count;
                }

                var name = item.ShortName.Localized();
                var cur = (double?)entry["Cur"];
                var label = name + (total > 1 ? "  x" + total : "") + (cur.HasValue ? ItemFill.Text(item, cur.Value) : ItemFill.Text(item)) + (inside > 0 ? "  (+" + inside + " parts/contents)" : "");
                var ids = entries.Select(x => (string)x["Id"]).ToList();
                var box = (string)entry["Box"];
                var tagName = (string)entry["Tag"];
                var row = new MessagesPanel.Row
                {
                    Item = item,
                    Label = label,
                    Note = tagName,
                };
                string parent = null;
                var parentId = item.Template?.ParentId;
                if (parentId != null && parentId.HasValue)
                {
                    parent = parentId.Value.ToString();
                }

                var plain = string.IsNullOrEmpty(parent) ? "Other" : Localized(parent + " Name", "Other");
                var simple = Simple((string)entry["Path"], plain);
                row.Note = Terms(item, entry, simple, box, tagName);
                var category = simple;
                if (ids.Count == 1)
                {
                    var id = ids[0];
                    row.Act = () => StashWindow.TakeOne(id, name);
                }
                else if (simple == "Food and cooking" || simple == "Medical")
                {
                    // single things: take 1, 2, 5 or 10 of them
                    row.Act = () => TakeMany(ids, name);
                    row.Buttons = new List<(string, Func<Task<bool>>)>();
                    foreach (var n in new[] { 1, 2, 5, 10 })
                    {
                        if (n < ids.Count)
                        {
                            var take = ids.Take(n).ToList();
                            row.Buttons.Add((n.ToString(), () => TakeMany(take, name)));
                        }
                    }

                    row.Buttons.Add(("ALL", () => TakeMany(ids, name)));
                }
                else
                {
                    var first = ids[0];
                    row.Verb2 = simple == "Ammo" ? "TAKE STACK" : "TAKE ONE";
                    row.Act2 = () => StashWindow.TakeOne(first, name);
                    row.Verb = "TAKE ALL";
                    row.Act = () => TakeMany(ids, name);
                }

                if (!byCategory.TryGetValue(category, out var list))
                {
                    byCategory[category] = list = new List<(string, MessagesPanel.Row)>();
                }

                list.Add((name, row));
            }

            var groups = new List<MessagesPanel.Group>();
            foreach (var pair in byCategory.OrderBy(x => SimpleOrder(x.Key)))
            {
                var group = new MessagesPanel.Group { Name = pair.Key + "  (" + pair.Value.Count + ")", Key = pair.Key };
                foreach (var entry in pair.Value.OrderBy(x => x.Row.Note ?? "").ThenBy(x => x.Name).Take(MaxRows))
                {
                    group.Rows.Add(entry.Row);
                }

                if (pair.Value.Count > MaxRows)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "... and " + (pair.Value.Count - MaxRows) + " more not shown" });
                }

                groups.Add(group);
            }

            if (groups.Count > 0)
            {
                // "All" at the top: a search finds an item in every category, and the filter jumps to it
                var all = new MessagesPanel.Group { Key = "~all", NoNameMatch = true };
                foreach (var entry in byCategory.Values.SelectMany(x => x).OrderBy(x => x.Row.Note ?? "").ThenBy(x => x.Name))
                {
                    all.Rows.Add(entry.Row);
                }

                all.Name = "All  (" + all.Rows.Count + ")";
                groups.Insert(0, all);
            }

            if (groups.Count == 0)
            {
                groups.Add(new MessagesPanel.Group { Name = "Empty", Rows = { new MessagesPanel.Row { Label = "The stash is empty." } } });
            }

            return groups;
        }
        catch (Exception e)
        {
            Plugin.LogError("Reading the stash failed: " + e);
            NotificationGate.Warn("Could not read the stash, see log.");
            return null;
        }
    }

    /// <summary>Asks the server to lay the loose items of the stash into the boxes.</summary>

    private static async Task<bool> TakeMany(List<string> ids, string name)
    {
        var taken = 0;
        foreach (var id in ids)
        {
            if (!await StashWindow.TakeOne(id, name, true))
            {
                break;
            }

            taken++;
        }

        if (taken > 0)
        {
            NotificationGate.Message("Took " + taken + " x " + name + ".");
        }

        return taken == ids.Count;
    }

    // The twelve groups of the simple view, in this order; the first group with a matching word wins. A word of up to four letters must
    // be a whole name, a longer one may be part of it. The names are the game's internal class names (from the server) and, when the
    // server sent none, the category name of the item.
    private static readonly string[][] SimpleGroups =
    [
        ["Containers and cases", "container", "case", "junkbox", "pouch"],
        ["Weapon parts", "mod", "magazine", "flashhider", "muzzle", "sight", "scope", "stock", "handguard", "grip", "receiver", "barrel", "bipod", "mount", "silencer", "suppressor", "gasblock", "foregrip", "device", "chargehandle", "launcher"],
        ["Weapons", "weapon", "rifle", "sniper", "smg", "pistol", "shotgun", "machinegun", "marksman", "carbine", "revolver", "knife", "melee"],
        ["Ammo", "ammo", "bullet", "cartridge", "ammobox"],
        ["Medical", "meds", "medkit", "medicine", "medical", "drug", "stim", "stimulator", "injector", "painkiller", "bandage", "surgical", "splint"],
        ["Food and cooking", "food", "drink", "household", "water", "beverage"],
        ["Building materials", "buildingmaterial", "electronics", "energy", "flammable", "tool", "lubricant", "battery"],
        ["Valuables and money", "jewelry", "valuable", "money", "currency"],
        ["Keys and info", "key", "keycard", "mechanicalkey", "info"],
        ["Armor and gear", "armor", "armored", "chestrig", "vest", "backpack", "headwear", "helmet", "eyewear", "facecover", "headphones", "armband", "visor", "equipment", "special"],
        ["Barter items", "barteritem", "barter", "other"],
    ];

    private const string OtherGroup = "Other";

    private static readonly HashSet<string> Unsorted = new HashSet<string>();

    /// <summary>The group of the simple view for an item from the internal names of its base classes and its category name.</summary>
    private static string Simple(string path, string plain)
    {
        var names = (path ?? "").Split('/').Append(plain ?? "").Select(x => new string(x.Where(char.IsLetter).ToArray()).ToLowerInvariant()).Where(x => x.Length > 0).ToList();
        foreach (var group in SimpleGroups)
        {
            for (var i = 1; i < group.Length; i++)
            {
                var word = group[i];
                if (names.Any(n => n == word || (word.Length > 4 && n.Contains(word))))
                {
                    return group[0];
                }
            }
        }

        if (Unsorted.Add((path ?? "") + "|" + plain))
        {
            Plugin.Log("Stash: no simple group for " + (string.IsNullOrEmpty(path) ? "(no path)" : path) + " / " + plain + ", listed as Other.");
        }

        return OtherGroup;
    }

    private static int SimpleOrder(string name)
    {
        var i = Array.FindIndex(SimpleGroups, g => g[0] == name);
        return i < 0 ? SimpleGroups.Length : i;
    }

    /// <summary>What the search finds besides the name: the kind (@term), the full name, the caliber, the tag and the box.</summary>
    private static string Terms(Item item, JToken entry, string simple, string box, string tag)
    {
        var parts = new List<string> { "@" + simple.Split(' ')[0].ToLowerInvariant() };
        var caliber = Read(item.Template, "Caliber")?.ToString();
        if (!string.IsNullOrEmpty(caliber))
        {
            parts.Add(caliber.Replace("Caliber", ""));
        }

        var full = item.Name.Localized();
        if (!string.IsNullOrEmpty(full) && full != item.ShortName.Localized())
        {
            parts.Add(full);
        }

        if (!string.IsNullOrEmpty(tag))
        {
            parts.Add("tag: " + tag);
        }

        if (!string.IsNullOrEmpty(box))
        {
            parts.Add("in " + box);
        }

        return string.Join("  ", parts);
    }
}