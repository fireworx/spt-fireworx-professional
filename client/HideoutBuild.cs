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
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Building hideout stations from inside a raid. The window lists every station with what its next level
/// needs and what you carry and have in the stash; the materials are taken from the carried inventory
/// first, the rest out of the stash by the server, which also raises the level (and checks other stations, skills and trader levels).
/// </summary>
public static class HideoutBuild
{
    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("HIDEOUT", "STATIONS", "", groups, Load);
    }

    /// <summary>Roubles, dollars, euros: money is only spent when the level is built, never handed in ahead.</summary>
    private static readonly string[] Money = ["5449016a4bdc2d6f028b456f", "5696686a4bdc2da3298b456a", "569668774bdc2da2298b4568"];

    internal static string Localized(string key, string fallback)
    {
        var text = key.Localized();
        return string.IsNullOrEmpty(text) || text == key ? fallback : text;
    }

    internal static string AreaName(int area)
    {
        return area == 25 ? "Weapon rack 2" : Localized("hideout_area_" + area + "_name", "Station " + area);
    }

    internal static Dictionary<string, int> Carried(Player player)
    {
        var counts = new Dictionary<string, int>();
        foreach (var (item, _) in LocalTrade.SendableItems(player))
        {
            if (LocalTrade.HoldsThings(item))
            {
                continue; // a filled box is never material
            }

            counts[item.TemplateId] = counts.TryGetValue(item.TemplateId, out var have) ? have + item.StackObjectsCount : item.StackObjectsCount;
        }

        return counts;
    }

    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return null;
            }

            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/hideout/list", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Hideout list failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the hideout.");
                return null;
            }

            var carried = Carried(player);
            var factory = Singleton<ItemFactory>.Instance;
            var ranked = new List<(int Rank, string Name, MessagesPanel.Group Group)>();
            foreach (var entry in (reply["Areas"] as JArray ?? new JArray()).OrderBy(x => (int)x["Area"]))
            {
                var area = (int)entry["Area"];
                var level = (int)entry["Level"];
                var maxed = (bool?)entry["Maxed"] ?? false;
                var name = AreaName(area);
                var group = new MessagesPanel.Group
                {
                    Key = area.ToString(),
                    Name = name + (maxed ? "  MAX" : "  LV " + level)
                };
                var wish = (bool?)entry["Wish"] ?? false;

                if (maxed)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = name + " is fully built." });
                    group.Tint = new Color32(231, 229, 212, 110);
                    ranked.Add((3, name, group));
                    continue;
                }

                var allMet = true;
                var costs = new List<(string Tpl, int Count, int Stash)>();
                // the wishlist switch of a station is an entry of the station menu (HideoutHub), not a line here (it was there twice)
                foreach (var cost in entry["Items"] as JArray ?? new JArray())
                {
                    var tpl = (string)cost["Tpl"];
                    var need = (int)cost["Count"];
                    carried.TryGetValue(tpl, out var have);
                    var stash = (int?)cost["Stash"] ?? 0;
                    var good = have + stash >= need;
                    allMet &= good;
                    costs.Add((tpl, need, stash));
                    Item item = null;
                    try
                    {
                        item = factory.CreateItem(MongoID.Generate(), tpl, null);
                    }
                    catch (Exception e)
                    {
                        Plugin.LogError("Hideout: no item for " + tpl + ": " + e.Message);
                    }

                    var label = (item != null ? item.ShortName.Localized() : tpl) + "   " + (have + stash) + " / " + need
                        + (stash > 0 ? "   (" + have + " carried, " + stash + " stash)" : "");
                    group.Rows.Add(new MessagesPanel.Row { Item = item, Label = label, Good = good });
                }

                foreach (var other in entry["Others"] as JArray ?? new JArray())
                {
                    var met = (bool?)other["Met"] ?? false;
                    allMet &= met;
                    var kind = (string)other["Kind"];
                    var id = (string)other["Id"];
                    var wanted = (int)other["Level"];
                    string label;
                    if (kind == "Area")
                    {
                        label = AreaName(int.Parse(id)) + " level " + wanted;
                    }
                    else if (kind == "Skill")
                    {
                        label = Localized(id, id) + " skill level " + wanted;
                    }
                    else
                    {
                        label = Localized(id + " Nickname", id) + " loyalty level " + wanted;
                    }

                    group.Rows.Add(new MessagesPanel.Row { Label = label + (met ? "" : "  (missing)"), Good = met });
                }

                if (group.Rows.Count == 0)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "Needs nothing." });
                }

                foreach (var effect in entry["Effects"] as JArray ?? new JArray())
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "    Level " + (level + 1) + " gives: " + StationsWindow.Bonus((string)effect["Type"], (string)effect["Skill"], (double)effect["Value"]), Good = true, Note = "Effects" });
                }

                var a = area;
                var n = name;
                var c = costs;
                group.ActionLabel = level == 0 ? "BUILD" : "UPGRADE";
                group.ActionEnabled = allMet;
                group.Action = () => Build(a, n, c);
                // hand in what is carried ahead of time; always shown, greyed out when nothing carried is needed
                group.Action2Label = "TRANSFER ITEMS";
                group.Action2Enabled = costs.Any(x => !Money.Contains(x.Tpl) && ((carried.TryGetValue(x.Tpl, out var h) ? h : 0) + x.Stash) > 0);
                group.Action2 = () => Transfer(a, n, c);
                if (allMet)
                {
                    group.Tint = new Color32(120, 205, 120, 255); // can be built now
                }

                ranked.Add((allMet ? 0 : wish ? 1 : 2, name, group));
            }

            // buildable now first, then the ones on the wishlist, then the rest, then the finished ones; each alphabetical
            var ordered = ranked.OrderBy(x => x.Rank).ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase).Select(x => x.Group).ToList();
            return HideoutHub.Filter(ordered, g => int.TryParse(g.Key, out var number) ? number : (int?)null);
        }
        catch (Exception e)
        {
            Plugin.LogError("Reading the hideout failed: " + e);
            NotificationGate.Warn("Could not read the hideout, see log.");
            return null;
        }
    }

    /// <summary>
    /// Hands in everything that is carried (then from the stash) and still needed for the next level (up to the amount missing); the server remembers it
    /// as paid, so the rest can be brought later and the carried items are safe from a death.
    /// </summary>
    private static async Task<bool> Transfer(int area, string name, List<(string Tpl, int Count, int Stash)> costs)
    {
        var guarded = false;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return false;
            }

            StatsGuard.Begin(player.Profile);
            guarded = true;

            var stock = LocalTrade.SendableItems(player).Select(x => x.Item).Where(x => !LocalTrade.HoldsThings(x)).ToList();
            var given = new List<object>();
            var fromStash = new List<object>();
            foreach (var (tpl, count, stash) in costs)
            {
                if (Money.Contains(tpl))
                {
                    continue;
                }

                // first what is carried, then the rest out of the stash
                var left = Math.Min(count, stock.Where(x => x.TemplateId == tpl).Sum(x => x.StackObjectsCount));
                var total = left;
                foreach (var item in stock.Where(x => x.TemplateId == tpl).ToList())
                {
                    if (left <= 0)
                    {
                        break;
                    }

                    var take = Math.Min(left, item.StackObjectsCount);
                    if (!await LocalTrade.TakeForServer(player, item, take))
                    {
                        NotificationGate.Warn("Could not hand over the material for " + name + ".");
                        break;
                    }

                    left -= take;
                }

                var done = total - left;
                if (done > 0)
                {
                    given.Add(new { Tpl = tpl, Count = done });
                }

                var more = Math.Min(count - done, stash);
                if (more > 0)
                {
                    fromStash.Add(new { Tpl = tpl, Count = more });
                }
            }

            if (given.Count == 0 && fromStash.Count == 0)
            {
                NotificationGate.Warn("Nothing that " + name + " needs.");
                return false;
            }

            var body = JsonConvert.SerializeObject(new { Area = area, Carried = given, Take = fromStash });
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/hideout/contribute", body));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Handing in for " + name + " failed on the server: " + reply["Error"] + " (material was already taken)");
                NotificationGate.Warn("Could not hand in for " + name + ": " + reply["Error"]);
                return false;
            }

            Plugin.Log("Hideout: handed in material for " + name + ": " + given.Count + " carried kind(s), " + fromStash.Count + " from the stash.");
            NotificationGate.Message("Material handed in for " + name + ".");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Handing in failed: " + e);
            NotificationGate.Warn("Could not hand in, see log.");
            return false;
        }
        finally
        {
            if (guarded)
            {
                StatsGuard.Revert();
                StatsGuard.End();
            }
        }
    }

    /// <summary>Puts the materials of a station on or off the wishlist (author 2026-11-27) and brings the wishlist up to date.</summary>
    internal static async Task<bool> SetWish(int area, bool on)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/wishstation/set", JsonConvert.SerializeObject(new { Area = area, On = on })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Wishlist of a station failed: " + reply["Error"]);
                NotificationGate.Warn("Could not change the wishlist: " + reply["Error"]);
                return false;
            }

            Plugin.Log("TEST station wishlist: " + AreaName(area) + " is " + (on ? "on" : "off") + " the wishlist - ok.");
            NotificationGate.Message(AreaName(area) + (on ? " is on the wishlist." : " is off the wishlist."));
            _ = WishlistSync.Run(false);
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Wishlist of a station failed: " + e.Message);
            return false;
        }
    }

    /// <summary>The build of a station from the hideout menu (the block under the entries).</summary>
    internal static Task<bool> BuildFromHub(int area, string name, List<(string Tpl, int Count, int Stash)> costs) => Build(area, name, costs);

    internal static bool IsMoney(string tpl) => Money.Contains(tpl);

    /// <summary>TRANSFER ITEMS from the hideout menu (the block under the entries).</summary>
    internal static Task<bool> TransferFromHub(int area, string name, List<(string Tpl, int Count, int Stash)> costs) => Transfer(area, name, costs);

    private static bool _building;

    private static async Task<bool> Build(int area, string name, List<(string Tpl, int Count, int Stash)> costs)
    {
        // a second press while the first is still running would take the material twice (author 2026-11-28: it did not seem to go through, so it was pressed again)
        if (_building)
        {
            NotificationGate.Warn("Still building - wait a moment.");
            return false;
        }

        _building = true;
        NotificationGate.Message("Building " + name + " ..."); // at once: the work takes a moment (handing over the material, the server)
        var guarded = false;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return false;
            }

            StatsGuard.Begin(player.Profile);
            guarded = true;

            // materials first: out of what is carried, the rest is taken from the stash by the server
            var stock = LocalTrade.SendableItems(player).Select(x => x.Item).Where(x => !LocalTrade.HoldsThings(x)).ToList(); // filled boxes are never material
            var fromStash = new List<object>();
            var plan = new List<(string Tpl, int Carried)>();
            foreach (var (tpl, count, stash) in costs)
            {
                var carried = Math.Min(count, stock.Where(x => x.TemplateId == tpl).Sum(x => x.StackObjectsCount));
                if (carried + stash < count)
                {
                    NotificationGate.Warn("Not enough material for " + name + ".");
                    return false;
                }

                plan.Add((tpl, carried));
                if (count > carried)
                {
                    fromStash.Add(new { Tpl = tpl, Count = count - carried });
                }
            }

            Plugin.Trace("Build " + name + ": " + string.Join(", ", costs.Select((c, i) => c.Count + " x " + c.Tpl + " (carried " + plan[i].Carried + ", stash " + c.Stash + ")")));
            foreach (var (tpl, carried) in plan)
            {
                var left = carried;
                foreach (var item in stock.Where(x => x.TemplateId == tpl).ToList())
                {
                    if (left <= 0)
                    {
                        break;
                    }

                    var take = Math.Min(left, item.StackObjectsCount);
                    if (!await LocalTrade.TakeForServer(player, item, take))
                    {
                        NotificationGate.Warn("Could not hand over the material for " + name + ".");
                        return false;
                    }

                    left -= take;
                }
            }

            var body = JsonConvert.SerializeObject(new { Area = area, Take = fromStash });
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/hideout/build", body));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Building " + name + " failed on the server: " + reply["Error"] + " (material was already taken)");
                NotificationGate.Warn("Could not build " + name + ": " + reply["Error"]);
                return false;
            }

            SkillSync.Apply(reply);
            StationLevels.Invalidate();
            Plugin.Log("Hideout: built " + name + ".");
            NotificationGate.Message(name + " built.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Building failed: " + e);
            NotificationGate.Warn("Could not build, see log.");
            return false;
        }
        finally
        {
            _building = false;
            if (guarded)
            {
                StatsGuard.Revert();
                StatsGuard.End();
            }
        }
    }
}
