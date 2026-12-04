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
/// The black board (author 2026-11-27): the own repeatable quests, in the menu of the inventory tab. Each known trader of the game has his quests; the first is always a kill quest, the others
/// can be a kill quest or a barter quest (hand in an item of high or low value). A quest taken cannot be given back.
/// </summary>
public static class BoardWindow
{
    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("BLACK BOARD", "STATIONS", "TAKE", groups, Load, false);
    }

    private static string Money(long value, string currency = null) =>
        value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture).Replace(',', ' ') + (currency == "5696686a4bdc2d3d1d8b4569" ? " USD" : currency == "569668774bdc2dda2d8b4568" ? " EUR" : " RUB");

    private static double _hours;

    private static string BossName(string role) => HideoutBuild.Localized(role, role);

    // a picture for a kill quest: the dog tag of the side, for scavs their backpack (author 2026-11-28: the rows had an empty picture)
    private static Item KillPicture(string target) => MakeItem(target == "usec" ? "59f32c3b86f77472a31742f0" : target == "bear" ? "59f32bb586f774757e1e8442" : "56e335e4d2720b6c058b456d");

    private static string Target(string target) => target == "usec" ? "USEC" : target == "bear" ? "BEAR" : "Scavs";

    private static Item MakeItem(string tpl)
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

    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/board/list", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Board failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the black board.");
                return null;
            }

            _hours = (double?)reply["Hours"] ?? 0d;
            var groups = new List<MessagesPanel.Group>();
            foreach (var byTrader in (reply["Slots"] as JArray ?? new JArray()).GroupBy(s => (string)s["Trader"]))
            {
                var group = new MessagesPanel.Group { Key = "board" + byTrader.Key, Name = HideoutBuild.Localized(byTrader.Key + " Nickname", byTrader.Key) };
                foreach (var slot in byTrader)
                {
                    AddSlot(group, slot, byTrader.Key, (int)slot["Index"]);
                }

                groups.Add(group);
            }

            if (groups.Count == 0)
            {
                var none = new MessagesPanel.Group { Key = "boardnone", Name = "No traders" };
                none.Rows.Add(new MessagesPanel.Row { Label = "You have not met a trader yet. Visit the traders to get their quests." });
                groups.Add(none);
            }

            return groups;
        }
        catch (Exception e)
        {
            Plugin.LogError("Board failed: " + e.Message);
            return null;
        }
    }

    private static void AddSlot(MessagesPanel.Group group, JToken slot, string trader, int index)
    {
        // one heading per quest slot (author 2026-11-28: the choices of a slot looked like several quests)
        var choices = (slot["Offers"] as JArray)?.Count ?? 0;
        var taken = slot["Active"] != null && slot["Active"].Type != JTokenType.Null;
        group.Rows.Add(new MessagesPanel.Row
        {
            Label = (index == 100 ? "BOSS QUEST" : "QUEST " + (index + 1)) + (taken ? "  (taken)" : choices > 1 ? "  (pick one of " + choices + ")" : ""),
            Good = false, NoBulk = true,
        });

        var active = slot["Active"];
        if (active != null && active.Type != JTokenType.Null)
        {
            var kind = (string)active["Kind"];
            var reward = (long)active["Reward"];
            if (kind == "boss")
            {
                group.Rows.Add(new MessagesPanel.Row
                {
                    Label = "Kill the boss " + BossName((string)active["Target"]) + " on " + (string)active["Map"] + "   (" + Money(reward, (string)active["Currency"]) + ")",
                    Verb = "ACTIVE", Good = true, NoBulk = true,
                });
            }
            else if (kind == "kill")
            {
                var count = (int)active["Count"];
                var progress = Math.Min((int)slot["Progress"], count);
                group.Rows.Add(new MessagesPanel.Row
                {
                    Item = KillPicture((string)active["Target"]),
                    Label = "Kill " + count + " " + Target((string)active["Target"]) + "   " + progress + " / " + count + "   (" + Money(reward) + ")",
                    Verb = "ACTIVE", Good = true, NoBulk = true,
                });
            }
            else
            {
                var tpl = (string)active["Tpl"];
                var item = MakeItem(tpl);
                group.Rows.Add(new MessagesPanel.Row
                {
                    Item = item,
                    Label = "Hand in " + (item != null ? item.ShortName.Localized() : tpl) + "   (" + Money(reward) + ")",
                    Good = true, NoBulk = true,
                    // HAND IN only from the inventory at a trader, or at the stash of a trader (author 2026-11-28); PACK (stash into the inventory) only at the hideout
                    Buttons = HideoutHere()
                        ? new List<(string, Func<Task<bool>>)>
                        {
                            ("PACK", () => StashWindow.Pack(tpl, (int)active["Count"], item != null ? item.ShortName.Localized() : tpl)),
                            ("HAND IN", () => HandIn(tpl, (int)active["Count"], trader, index, item != null ? item.ShortName.Localized() : tpl)),
                        }
                        : new List<(string, Func<Task<bool>>)>
                        {
                            ("HAND IN", () => HandIn(tpl, (int)active["Count"], trader, index, item != null ? item.ShortName.Localized() : tpl)),
                        },
                });
            }

            return;
        }

        var offers = slot["Offers"] as JArray ?? new JArray();
        if (offers.Count == 0)
        {
            var wait = Math.Max(0d, (double)slot["ReadyAt"] - _hours);
            group.Rows.Add(new MessagesPanel.Row { Label = "Next quest in " + (wait >= 1d ? Math.Ceiling(wait) + " h" : "under 1 h") + " (raid time)" + RealTime.Note(wait * 3600d), Verb = "WAIT", Good = false, NoBulk = true });
            return;
        }

        for (var i = 0; i < offers.Count; i++)
        {
            var offer = offers[i];
            var kind = (string)offer["Kind"];
            var reward = (long)offer["Reward"];
            var number = i;
            string label;
            Item item = null;
            if (kind == "boss")
            {
                label = "Boss: " + BossName((string)offer["Target"]) + " on " + (string)offer["Map"] + "   (" + Money(reward, (string)offer["Currency"]) + ")";
            }
            else if (kind == "kill")
            {
                label = "Kill " + (int)offer["Count"] + " " + Target((string)offer["Target"]) + "   (" + Money(reward) + ")";
                item = KillPicture((string)offer["Target"]);
            }
            else
            {
                var tpl = (string)offer["Tpl"];
                item = MakeItem(tpl);
                label = (kind == "high" ? "Bring a dear item: " : "Bring a cheap item: ") + (item != null ? item.ShortName.Localized() : tpl) + "   (" + Money(reward) + ")";
            }

            group.Rows.Add(new MessagesPanel.Row { Item = item, Label = label, Verb = "TAKE", Good = true, NoBulk = true, Act = () => Post("/pro/board/accept", trader, index, number) });
        }
    }

    /// <summary>
    /// The hand-in of a barter quest (author 2026-11-28): only out of the inventory the player carries while he is at a trader (his door or zone), or out of the rented stash of a trader while
    /// its screen is open; never straight out of the stash of the hideout. The items are taken out here, the server pays.
    /// </summary>
    /// <summary>The player stands at his hideout (its zone or its door): PACK is offered.</summary>
    private static bool HideoutHere()
    {
        var player = GamePlayerOwner.MyPlayer;
        return player != null && (ZoneService.InHideoutZone || ZoneService.PlayerInHideoutZone(player));
    }

    private static async Task<bool> HandIn(string tpl, int count, string trader, int index, string name)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return false;
            }

            if (RentStashScreen.Active && !string.IsNullOrEmpty(RentStashScreen.TraderId))
            {
                return await PostTurnIn(trader, index, "rent", RentStashScreen.TraderId);
            }

            var atTrader = DoorInteraction.TradersNear(player) != null || ZoneService.TraderZoneAt(player, out _);
            if (!atTrader)
            {
                NotificationGate.Warn("Hand it in from your inventory at a trader, or at the stash of a trader.");
                return false;
            }

            var stacks = LocalTrade.CarriedItems(player).Where(i => i.TemplateId.ToString() == tpl).ToList();
            if (stacks.Sum(i => i.StackObjectsCount) < count)
            {
                NotificationGate.Warn("You do not carry " + count + " x " + name + ".");
                return false;
            }

            var left = count;
            foreach (var stack in stacks)
            {
                if (left <= 0)
                {
                    break;
                }

                var take = Math.Min(left, stack.StackObjectsCount);
                if (!await LocalTrade.TakeForServer(player, stack, take))
                {
                    NotificationGate.Warn("Could not take " + name + " out of your inventory.");
                    return false;
                }

                left -= take;
            }

            return await PostTurnIn(trader, index, "carried", "");
        }
        catch (Exception e)
        {
            Plugin.LogError("Board hand-in failed: " + e);
            NotificationGate.Warn("The hand-in failed, see the log.");
            return false;
        }
    }

    private static async Task<bool> PostTurnIn(string trader, int index, string source, string stash)
    {
        var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/board/turnin", JsonConvert.SerializeObject(new { Trader = trader, Index = index, Offer = 0, Source = source, Stash = stash })));
        if (!((bool?)reply["Ok"] ?? false))
        {
            NotificationGate.Warn((string)reply["Error"] ?? "Not possible.");
            return false;
        }

        NotificationGate.Message((string)reply["Message"] ?? "Done.");
        return true;
    }
    private static async Task<bool> Post(string route, string trader, int index, int offer)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync(route, JsonConvert.SerializeObject(new { Trader = trader, Index = index, Offer = offer })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "Not possible.");
                return false;
            }

            NotificationGate.Message((string)reply["Message"] ?? "Done.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Board action failed: " + e.Message);
            return false;
        }
    }
}
