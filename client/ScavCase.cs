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

namespace Professional;

/// <summary>
/// The scav case from inside a raid: pick a recipe, the items are paid from what you carry first and the rest from the stash,
/// the case runs in real time and its content is collected into the stash.
/// </summary>
public static class ScavCase
{
    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("SCAV CASE", "STATIONS", "START", groups, Load, false);
    }

    private static string Time(int seconds)
    {
        var span = TimeSpan.FromSeconds(seconds);
        return span.TotalHours >= 1 ? (int)span.TotalHours + "h " + span.Minutes + "m" : span.Minutes + "m " + span.Seconds + "s";
    }

    private static Item Make(string tpl)
    {
        try
        {
            return Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
        }
        catch (Exception e)
        {
            Plugin.LogError("Scav case: no item for " + tpl + ": " + e.Message);
            return null;
        }
    }

    private static string Name(Item item, string tpl)
    {
        return item != null ? item.ShortName.Localized() : tpl;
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

            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/scavcase/list", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Scav case list failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the scav case.");
                return null;
            }

            var level = (int?)reply["Level"] ?? 0;
            var group = new MessagesPanel.Group { Key = "scav", Name = "Scav case" + (level > 0 ? "  LV " + level : "") };
            if (level <= 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "The scav case is not built in your hideout yet.", Good = false });
                return new List<MessagesPanel.Group> { group };
            }

            var carried = new Dictionary<string, int>();
            foreach (var (item, _) in LocalTrade.SendableItems(player))
            {
                carried[item.TemplateId] = carried.TryGetValue(item.TemplateId, out var have) ? have + item.StackObjectsCount : item.StackObjectsCount;
            }

            var running = reply["Running"] as JObject;
            if (running != null && running.HasValues)
            {
                var recipeId = (string)running["Recipe"];
                var left = (int)running["Left"];
                var row = new MessagesPanel.Row
                {
                    Item = Make("5b7c710788a4506dec015957"),
                    Label = "Scav case" + (left > 0 ? "   " + RealTime.Countdown(left) : "   ready"),
                    Good = left == 0,
                    Verb = "COLLECT",
                    NoBulk = true
                };
                if (left == 0)
                {
                    row.Act = () => Collect(recipeId);
                }
                else
                {
                    // the countdown runs down live, in real play time (by the factor in a raid, like the crafts)
                    var scavSince = UnityEngine.Time.realtimeSinceStartup;
                    var scavLeft = left;
                    row.LiveLeft = () => RealTime.LeftNow(scavLeft, scavSince);
                    row.Live = () => RealTime.LeftNow(scavLeft, scavSince) > 0 ? "Scav case   " + RealTime.Countdown(RealTime.LeftNow(scavLeft, scavSince)) : "Scav case   ready";
                }

                group.Rows.Add(row);
                return new List<MessagesPanel.Group> { group };
            }

            var rows = new List<(bool Can, MessagesPanel.Row Row)>();
            foreach (var recipe in reply["Recipes"] as JArray ?? new JArray())
            {
                if ((recipe["Others"] as JArray ?? new JArray()).Any(o => !((bool?)o["Met"] ?? false)))
                {
                    continue;
                }

                var id = (string)recipe["Id"];
                var can = true;
                var needs = new List<string>();
                var plan = new List<(string Tpl, int Need, int Stash)>();
                Item picture = null;
                foreach (var cost in recipe["Items"] as JArray ?? new JArray())
                {
                    var tpl = (string)cost["Tpl"];
                    var need = (int)cost["Count"];
                    var stash = (int?)cost["Stash"] ?? 0;
                    carried.TryGetValue(tpl, out var have);
                    can &= have + stash >= need;
                    plan.Add((tpl, need, stash));
                    var item = Make(tpl);
                    picture ??= item;
                    needs.Add(Name(item, tpl) + " " + Math.Min(need, have + stash) + "/" + need);
                }

                var rewards = (string)recipe["Rewards"];
                var label = string.Join(", ", needs) + "   " + Time((int)recipe["Seconds"]) + RealTime.Note((int)recipe["Seconds"]) + (string.IsNullOrEmpty(rewards) ? "" : "\n" + rewards);
                var row = new MessagesPanel.Row { Item = picture, Label = label, Good = can };
                if (can)
                {
                    var rid = id;
                    var rplan = plan;
                    row.Act = () => Start(rid, rplan);
                }

                rows.Add((can, row));
            }

            foreach (var entry in rows.OrderByDescending(x => x.Can))
            {
                group.Rows.Add(entry.Row);
            }

            if (rows.Count == 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "No scav case recipe is available at your station level." });
            }

            return new List<MessagesPanel.Group> { group };
        }
        catch (Exception e)
        {
            Plugin.LogError("Reading the scav case failed: " + e);
            NotificationGate.Warn("Could not read the scav case, see log.");
            return null;
        }
    }

    private static async Task<bool> Start(string recipe, List<(string Tpl, int Need, int Stash)> plan)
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

            var stock = LocalTrade.SendableItems(player).Select(x => x.Item).Where(x => !LocalTrade.HoldsThings(x)).ToList(); // filled boxes are never material
            var fromStash = new List<object>();
            var pay = new List<(string Tpl, int Carried)>();
            foreach (var (tpl, need, stash) in plan)
            {
                var carried = Math.Min(need, stock.Where(x => x.TemplateId == tpl).Sum(x => x.StackObjectsCount));
                if (carried + stash < need)
                {
                    NotificationGate.Warn("Not enough items for the scav case.");
                    return false;
                }

                pay.Add((tpl, carried));
                if (need > carried)
                {
                    fromStash.Add(new { Tpl = tpl, Count = need - carried });
                }
            }

            foreach (var (tpl, carried) in pay)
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
                        NotificationGate.Warn("Could not hand over the items for the scav case.");
                        return false;
                    }

                    left -= take;
                }
            }

            var body = JsonConvert.SerializeObject(new { Recipe = recipe, Take = fromStash });
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/scavcase/start", body));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Scav case start failed on the server: " + reply["Error"] + " (carried items were already taken)");
                NotificationGate.Warn("Could not start the scav case: " + reply["Error"]);
                return false;
            }

            Plugin.Log("Scav case started.");
            NotificationGate.Message("The scav case is running. Collect it here when it is ready.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Starting the scav case failed: " + e);
            NotificationGate.Warn("Could not start the scav case, see log.");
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

    private static async Task<bool> Collect(string recipe)
    {
        try
        {
            var body = JsonConvert.SerializeObject(new { Recipe = recipe });
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/scavcase/collect", body));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Collecting the scav case failed: " + reply["Error"]);
                NotificationGate.Warn("Could not collect the scav case: " + reply["Error"]);
                return false;
            }

            Plugin.Log("Scav case collected into the stash.");
            NotificationGate.Message("The scav case content is in your stash. Use Open stash to take it.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Collecting the scav case failed: " + e);
            NotificationGate.Warn("Could not collect the scav case, see log.");
            return false;
        }
    }
}
