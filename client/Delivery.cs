using System;
using System.Collections.Generic;
using System.Globalization;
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
/// Delivery service at the traders: pick carried items, pay (grid cells of the picked items x rubles per slot) and the trader
/// sends them to the hideout as a message with the items attached, to be taken there.
/// </summary>
internal static class Delivery
{
    private static readonly List<Item> Outbox = new List<Item>();
    private static string _trader;
    private static bool _busy;
    private static bool _fromStash; // the items come from the trader's rented stash that is open in the inventory, not from what is carried

    private static int Cells(Item item)
    {
        return Math.Max(1, item.Template.Width * item.Template.Height);
    }

    private static string Name(Item item)
    {
        return item.ShortName.Localized() + (item.StackObjectsCount > 1 ? " x" + item.StackObjectsCount : "");
    }

    // ---- the parcel in the inventory tab (author 2026-12-13: the carried items in a grid beside the inventory instead of the list) ----

    /// <summary>A delivery of carried items is open: the inventory tab shows the parcel on the right.</summary>
    internal static bool Active { get; private set; }
    internal static string Trader => _trader;
    internal static IEnumerable<Item> Items => Outbox;
    internal static int Count => Outbox.Count;
    internal static int CellsOf(Item item) => Cells(item);
    internal static int TotalCells => Outbox.Sum(Cells);
    internal static long Price => (long)TotalCells * Plugin.RublesPerSlot;
    internal static bool Holds(string id) => Active && Outbox.Any(o => o != null && o.Id == id);

    /// <summary>Carried and sendable, not yet in the parcel (a container with something in it goes whole).</summary>
    internal static bool CanAdd(Item item)
    {
        var player = GamePlayerOwner.MyPlayer;
        return player != null && !Outbox.Any(o => Il2.Same(o, item)) && LocalTrade.SendableItems(player).Any(c => Il2.Same(c.Item, item));
    }

    internal static void Add(Item item)
    {
        if (item != null && CanAdd(item))
        {
            Outbox.Add(item);
            Plugin.Log("TEST delivery parcel: " + Name(item) + " added (" + Outbox.Count + " item(s), " + TotalCells + " slots) - ok.");
            VStash.DeliveryChanged();
        }
    }

    internal static void Remove(Item item)
    {
        if (Outbox.RemoveAll(o => Il2.Same(o, item)) > 0)
        {
            VStash.DeliveryChanged();
        }
    }

    internal static void Clear()
    {
        Outbox.Clear();
        VStash.DeliveryChanged();
    }

    internal static void Close()
    {
        Active = false;
        Outbox.Clear();
        VStash.DeliveryChanged();
    }

    /// <summary>What is not carried any more leaves the parcel (dropped, moved into the stash).</summary>
    internal static void Prune(Player player)
    {
        if (player == null || Outbox.Count == 0)
        {
            return;
        }

        var carried = LocalTrade.SendableItems(player);
        Outbox.RemoveAll(o => !carried.Any(c => Il2.Same(c.Item, o)));
    }

    internal static async Task SendNow()
    {
        if (await Send())
        {
            Active = false;
        }

        VStash.DeliveryChanged();
    }

    public static async void Open(string traderId, bool fromStash = false)
    {
        await Discovery.Load();
        var hideouts = Discovery.HideoutMaps.ToList();
        if (hideouts.Count > 0 && !FastTravel.Reaches(hideouts))
        {
            NotificationGate.Warn("The trader cannot deliver: the way to your hideout over the transits you have used is not known.");
            return;
        }

        _trader = traderId;
        _fromStash = fromStash;
        Outbox.Clear();
        if (!fromStash)
        {
            // the carried items: the parcel beside the inventory (the trader stash keeps its list, it is not in the inventory)
            Active = true;
            Plugin.Log("TEST delivery parcel: opened for " + traderId + " in the inventory tab - ok.");
            VStash.ShowDelivery();
            return;
        }

        Active = false;
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("DELIVERY SERVICE", _fromStash ? "TRADER STASH" : "CARRIED IN", "ADD", groups, Load, false);
    }

    private static Task<List<MessagesPanel.Group>> Load()
    {
        var player = GamePlayerOwner.MyPlayer;
        var groups = new List<MessagesPanel.Group>();
        if (player == null)
        {
            return Task.FromResult(groups);
        }

        var carried = _fromStash ? RentStashScreen.StashItems() : LocalTrade.SendableItems(player);
        Outbox.RemoveAll(o => !carried.Any(c => c.Item == o));
        var cells = Outbox.Sum(Cells);
        var price = (long)cells * Plugin.RublesPerSlot;
        var money = FastTravel.CarriedRoubles(player);
        var enough = money >= price;

        var box = new MessagesPanel.Group { Name = "Delivery (" + Outbox.Count + ")", Key = "0" };
        box.Rows.Add(new MessagesPanel.Row
        {
            Label = cells + " slots x " + Plugin.RublesPerSlot.ToString("N0", CultureInfo.InvariantCulture) + " = "
                + price.ToString("N0", CultureInfo.InvariantCulture) + " roubles   (you carry " + money.ToString("N0", CultureInfo.InvariantCulture) + ")",
            Good = enough
        });
        foreach (var item in Outbox.ToList())
        {
            var it = item;
            box.Rows.Add(new MessagesPanel.Row
            {
                Item = it, Label = Name(it) + "   " + Cells(it) + (Cells(it) == 1 ? " slot" : " slots"), Verb = "REMOVE", NoBulk = true,
                Act = () => { Outbox.Remove(it); return Task.FromResult(true); }
            });
        }

        box.ActionLabel = "SEND";
        box.ActionEnabled = Outbox.Count > 0 && enough;
        box.Action = Send;
        groups.Add(box);

        foreach (var (item, container) in carried.Where(c => !Outbox.Contains(c.Item)))
        {
            var group = groups.FirstOrDefault(g => g.Name == container);
            if (group == null)
            {
                group = new MessagesPanel.Group { Name = container };
                groups.Add(group);
            }

            var it = item;
            group.Rows.Add(new MessagesPanel.Row
            {
                Item = it, Label = Name(it) + ItemFill.Text(it) + "   " + Cells(it) + (Cells(it) == 1 ? " slot" : " slots"), NoBulk = true,
                Act = () => { Outbox.Add(it); return Task.FromResult(true); }
            });
        }

        return Task.FromResult(groups);
    }

    private static Task<bool> TakeOut(Player player, Item item) => _fromStash ? RentStashScreen.DiscardFromStash(item) : LocalTrade.TakeForServer(player, item, item.StackObjectsCount, true);

    private static Task<bool> PutBack(Player player, Item item) => _fromStash ? RentStashScreen.PutBackIntoStash(item) : LocalTrade.Give(player, item);

    private static async Task<bool> Send()
    {
        if (_busy || Outbox.Count == 0)
        {
            return false;
        }

        _busy = true;
        var guarded = false;
        var taken = new List<Item>();
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var price = (long)Outbox.Sum(Cells) * Plugin.RublesPerSlot;
            if (player == null || FastTravel.CarriedRoubles(player) < price)
            {
                NotificationGate.Warn("Not enough roubles carried.");
                return false;
            }

            StatsGuard.Begin(player.Profile);
            guarded = true;

            var flat = new JArray();
            foreach (var item in Outbox)
            {
                foreach (var part in JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(new[] { item }).ToJson()))
                {
                    flat.Add(part);
                }
            }

            foreach (var item in Outbox.ToList())
            {
                if (!await TakeOut(player, item))
                {
                    foreach (var back in taken) await PutBack(player, back);
                    NotificationGate.Warn("Could not take " + Name(item) + " out of your inventory.");
                    return false;
                }

                taken.Add(item);
            }

            var body = new JObject { ["Items"] = flat, ["TraderId"] = _trader };
            var reply = await ProServer.Ask("/pro/mail/send", body.ToString(Formatting.None));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Delivery failed: " + reply["Error"]);
                foreach (var back in taken) await PutBack(player, back);
                NotificationGate.Warn("The delivery could not be sent.");
                return false;
            }

            if (!await FastTravel.Pay(player, price))
            {
                Plugin.LogError("Delivery sent but the roubles could not be taken (" + price + ").");
            }

            Plugin.Log("Delivery sent: " + taken.Count + " item(s), " + price + " roubles.");
            Outbox.Clear();
            NotificationGate.Message(_trader == "vex" ? "Delivery sent. The message \"V-Ex Delivery\" with your items waits at the hideout." : "Delivery sent. The trader's message with your items waits at the hideout.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Delivery failed: " + e);
            NotificationGate.Warn("Delivery failed, see log.");
            return false;
        }
        finally
        {
            if (guarded)
            {
                StatsGuard.Revert();
                StatsGuard.End();
            }

            _busy = false;
        }
    }
}
