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
/// The circle of cultists from inside a raid: items from the stash are laid into the circle, the sacrifice is started (the server
/// decides the reward and its time like the hideout), and the finished reward is collected into the stash.
/// </summary>
public static class CultistCircle
{
    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("CIRCLE OF CULTISTS", "STATIONS", "ADD", groups, Load, false);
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
            Plugin.LogError("Cultist circle: no item for " + tpl + ": " + e.Message);
            return null;
        }
    }

    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            if (GamePlayerOwner.MyPlayer == null)
            {
                return null;
            }

            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/cultist/info", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Cultist circle failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the circle of cultists.");
                return null;
            }

            var level = (int?)reply["Level"] ?? 0;
            var state = (string)reply["State"] ?? "idle";
            var left = (int?)reply["Left"] ?? 0;
            var value = (double?)reply["Value"] ?? 0;
            var circle = reply["Circle"] as JArray ?? new JArray();
            var group = new MessagesPanel.Group { Key = "circle", Name = "Circle of cultists" + (level > 0 ? "  LV " + level : "") };
            if (level <= 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "The circle of cultists is not built in your hideout yet.", Good = false });
                return new List<MessagesPanel.Group> { group };
            }

            if (state == "running")
            {
                var cultistSince = UnityEngine.Time.realtimeSinceStartup;
                var cultistLeft = left;
                group.Rows.Add(new MessagesPanel.Row { Label = "The sacrifice is being answered: " + RealTime.Countdown(RealTime.LeftNow(cultistLeft, cultistSince)), LiveLeft = () => RealTime.LeftNow(cultistLeft, cultistSince), Live = () => "The sacrifice is being answered: " + RealTime.Countdown(RealTime.LeftNow(cultistLeft, cultistSince)), Good = false });
                return new List<MessagesPanel.Group> { group };
            }

            if (state == "ready")
            {
                group.Rows.Add(new MessagesPanel.Row
                {
                    Label = "The reward is ready: " + circle.Count + (circle.Count == 1 ? " item" : " items"),
                    Verb = "COLLECT",
                    NoBulk = true,
                    Act = Collect
                });
                foreach (var entry in circle)
                {
                    var tpl = (string)entry["Tpl"];
                    var item = Make(tpl);
                    var count = (int)entry["Count"];
                    group.Rows.Add(new MessagesPanel.Row { Item = item, Label = (item != null ? item.ShortName.Localized() : tpl) + (count > 1 ? "  x" + count : ""), NoBulk = true });
                }

                return new List<MessagesPanel.Group> { group };
            }

            // idle: what lies in the circle, and the stash to take more from
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = circle.Count == 0 ? "Nothing lies in the circle. Pick items from the stash." : circle.Count + (circle.Count == 1 ? " item" : " items") + " in the circle, worth about " + ((long)value).ToString("N0") + " roubles",
                Good = circle.Count > 0,
                NoBulk = true
            });
            if (circle.Count > 0)
            {
                group.Action = Start;
                group.ActionLabel = "SACRIFICE";
            }

            foreach (var entry in circle)
            {
                var tpl = (string)entry["Tpl"];
                var id = (string)entry["Id"];
                var item = Make(tpl);
                var count = (int)entry["Count"];
                var name = item != null ? item.ShortName.Localized() : tpl;
                group.Rows.Add(new MessagesPanel.Row
                {
                    Item = item,
                    Label = name + (count > 1 ? "  x" + count : "") + "  (in the circle)",
                    Verb = "TAKE BACK",
                    NoBulk = true,
                    Act = () => Back(id, name)
                });
            }

            var stash = new MessagesPanel.Group { Key = "stash", Name = "Stash" };
            var list = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/stash/list", "{}"));
            foreach (var entry in list["Items"] as JArray ?? new JArray())
            {
                var tpl = (string)entry["Tpl"];
                var id = (string)entry["Id"];
                var item = Make(tpl);
                if (item == null)
                {
                    continue;
                }

                var count = (int)entry["Count"];
                if (count > 1)
                {
                    item.StackObjectsCount = count;
                }

                var name = item.ShortName.Localized();
                var inside = (int)entry["Inside"];
                var cur = (double?)entry["Cur"];
                var label = name + (count > 1 ? "  x" + count : "") + (cur.HasValue ? ItemFill.Text(item, cur.Value) : ItemFill.Text(item)) + (inside > 0 ? "  (+" + inside + " parts/contents)" : "");
                var box = (string)entry["Box"];
                stash.Rows.Add(new MessagesPanel.Row
                {
                    Item = item,
                    Label = label,
                    Note = !string.IsNullOrEmpty(box) ? "in " + box : (string)entry["Tag"],
                    Verb = "ADD",
                    NoBulk = true,
                    Act = () => Put(id, name)
                });
            }

            if (stash.Rows.Count == 0)
            {
                stash.Rows.Add(new MessagesPanel.Row { Label = "The stash is empty." });
            }

            return new List<MessagesPanel.Group> { group, stash };
        }
        catch (Exception e)
        {
            Plugin.LogError("Reading the circle of cultists failed: " + e);
            NotificationGate.Warn("Could not read the circle of cultists, see log.");
            return null;
        }
    }

    private static async Task<bool> Post(string route, object body, string failed)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/cultist/" + route, JsonConvert.SerializeObject(body)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Cultist circle " + route + " failed: " + reply["Error"]);
                NotificationGate.Warn(failed + ": " + reply["Error"]);
                return false;
            }

            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Cultist circle " + route + " failed: " + e);
            NotificationGate.Warn(failed + ", see log.");
            return false;
        }
    }

    private static Task<bool> Put(string id, string name) => Post("put", new { Id = id }, "Could not put " + name + " into the circle");

    private static Task<bool> Back(string id, string name) => Post("return", new { Id = id }, "Could not take " + name + " back");

    private static async Task<bool> Start()
    {
        if (!await Post("start", new { }, "Could not start the sacrifice"))
        {
            return false;
        }

        Plugin.Log("Cultist circle: sacrifice started.");
        NotificationGate.Message("The circle of cultists answers. Come back here to collect the reward.");
        return true;
    }

    private static async Task<bool> Collect()
    {
        if (!await Post("collect", new { }, "Could not collect the reward"))
        {
            return false;
        }

        Plugin.Log("Cultist circle: reward collected into the stash.");
        NotificationGate.Message("The reward is in your stash. Use Open stash to take it.");
        return true;
    }
}
