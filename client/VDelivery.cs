using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The delivery in the inventory tab (author 2026-12-13: "the ugly list: on the left the inventory, on the right a grid, below it the payment"): while a delivery is open the right column of the
/// tab shows the parcel as a grid, the price and SEND; items go into it with DELIVER in the right click menu of the own inventory, a click on a tile of the parcel takes it out again. What lies
/// in the parcel or on the trading table to be sold is dimmed in the inventory, so you see it is already on its way.
/// </summary>
public static partial class VStash
{
    private const int ParcelColumns = 10;
    private const int ParcelRows = 12;

    /// <summary>The right click menu of an own item while a delivery is open: DELIVER (into the parcel).</summary>
    internal static void DeliveryMenu(Action<string, Func<Task<bool>>> add, Item item)
    {
        if (!Delivery.Active || item == null || !Delivery.CanAdd(item))
        {
            return;
        }

        add("DELIVER", () => { Delivery.Add(item); return Task.FromResult(true); });
    }

    /// <summary>The delivery is shown: the inventory tab with the parcel in the right column.</summary>
    internal static void ShowDelivery()
    {
        if (_canvas == null)
        {
            return;
        }

        if (_tab != 0)
        {
            SelectTab(0);
            return;
        }

        DeliveryChanged();
    }

    /// <summary>The parcel changed: the right column is built again, the inventory is dimmed anew.</summary>
    internal static void DeliveryChanged()
    {
        if (_canvas == null || _tab != 0 || _lootColumn == null)
        {
            Redraw();
            return;
        }

        ClearPart("loot");
        BuildPart("loot");
        ApplyPending();
    }

    /// <summary>The parcel, its price and SEND.</summary>
    /// <summary>The V-Ex point the player stands in: its entries (fast travel, delivery) as buttons above the note of the right column.</summary>
    private static void VexPanel(RectTransform column)
    {
        var point = VexPoints.Inside;
        var entries = VexPoints.Entries();
        MessagesPanel.Text(column, "V-EX POINT " + point.Title.ToUpperInvariant(), 26f, MessagesPanel.Gold, true);
        if (entries.Count == 0)
        {
            MessagesPanel.Text(column, "Fast travel and delivery are off in the mod settings.", 20f, new Color32(231, 229, 212, 110), false);
            return;
        }

        var row = MessagesPanel.Node(column, "vex buttons");
        MessagesPanel.Horizontal(row, 10f);
        foreach (var entry in entries)
        {
            var e = entry;
            MessagesPanel.Button(row, e.Label.Replace(" (V-Ex)", "").ToUpperInvariant(), () =>
            {
                if (e.Label.StartsWith("Fast travel", StringComparison.Ordinal))
                {
                    // the travel map is drawn inside the window (TOOLS tab): the game's inventory screen it opened on is not there any more
                    _toolSel = e.Label;
                    SelectTab(Array.FindIndex(Tabs, x => x.Name == "TOOLS"));
                    Plugin.Log("TEST vex fast travel: the travel map opens in the TOOLS tab - ok.");
                    return;
                }

                PocketMenu.RunFromTab(e);
            }, true, 280f, false);
        }

        Plugin.Log("TEST vex panel: " + point.Title + " with " + string.Join(", ", entries.Select(x => x.Label)) + " on the right of the inventory - ok.");
    }

    private static RectTransform _parcel;

    /// <summary>True while the parcel is shown (a delivery open in the INVENTORY tab, nothing looted).</summary>
    private static bool ParcelShown => Delivery.Active && _canvas != null && _tab == 0 && !(_mode == Mode.Loot && _loot != null) && _parcel != null;

    /// <summary>The pointer is over the parcel (a tile let go there goes into it).</summary>
    internal static bool ParcelAt(Vector2 pointer) => ParcelShown && RectTransformUtility.RectangleContainsScreenPoint(_parcel, pointer, null);

    /// <summary>
    /// Ctrl + click or a drop on the parcel while a delivery is open (author 2026-12-13): the item goes into the parcel; true when the delivery took the click
    /// (it said "no room" before: the quick move looked for a free place in a container).
    /// </summary>
    internal static bool IntoParcel(Item item, string how)
    {
        if (!ParcelShown || item == null)
        {
            return false;
        }

        if (Delivery.Holds(item.Id))
        {
            NotificationGate.Message(item.ShortName.Localized() + " is in the parcel already.");
            return true;
        }

        if (!Delivery.CanAdd(item))
        {
            Plugin.Log("TEST delivery parcel: " + item.ShortName.Localized() + " refused (" + how + "): not sendable (worn, in your hands, a secured container or not carried).");
            NotificationGate.Warn(item.ShortName.Localized() + " can not be sent.");
            return true;
        }

        Delivery.Add(item);
        Plugin.Log("TEST delivery parcel: " + item.ShortName.Localized() + " in by " + how + " - ok.");
        return true;
    }

    private static void DeliveryPanel(RectTransform column)
    {
        var player = GamePlayerOwner.MyPlayer;
        Delivery.Prune(player);
        MessagesPanel.Text(column, "DELIVERY" + (Delivery.Trader == "vex" ? " (V-Ex)" : "") + "  -  " + Delivery.Count + " item(s)", 22f, MessagesPanel.Gold, true);
        var hint = MessagesPanel.Text(column, "Ctrl + click an item of your inventory, drag it here or right click: DELIVER. A click on an item of the parcel takes it out again.", 15f, Dim, false);
        hint.enableWordWrapping = true;

        // the parcel as a grid: the items packed row by row as they are big
        var cell = CellSize;
        var placed = Pack(Delivery.Items, out var rows);
        var grid = MessagesPanel.Node(column, "parcel");
        _parcel = grid;
        var size = grid.gameObject.AddComponent<LayoutElement>();
        size.minWidth = size.preferredWidth = ParcelColumns * cell + 4f;
        var shown = Math.Max(ParcelRows, rows); // four times the cells it had (author 2026-12-13): 10 x 12
        size.minHeight = size.preferredHeight = shown * cell + 4f;
        grid.gameObject.AddComponent<Image>().color = new Color32(20, 22, 20, 235);
        for (var y = 0; y < shown; y++)
        {
            for (var x = 0; x < ParcelColumns; x++)
            {
                var slot = MessagesPanel.Node(grid, "cell");
                Place(slot, x, y, 1, 1, cell);
                slot.gameObject.AddComponent<Image>().color = new Color32(44, 46, 42, 255);
            }
        }

        foreach (var (item, x, y, w, h) in placed)
        {
            var tile = MessagesPanel.Node(grid, "parcel item");
            Place(tile, x, y, w, h, cell);
            tile.gameObject.AddComponent<Image>().color = new Color32(60, 62, 52, 255);
            var picture = MessagesPanel.Node(tile, "picture");
            picture.anchorMin = Vector2.zero;
            picture.anchorMax = Vector2.one;
            picture.offsetMin = new Vector2(2f, 2f);
            picture.offsetMax = new Vector2(-2f, -2f);
            ItemTile.Picture(picture, item);
            var take = item;
            tile.gameObject.AddComponent<VStashOfferClick>().Run = () => Delivery.Remove(take);
            ItemTile.Hover(tile.gameObject, item, "Click: out of the parcel");
        }

        // the payment
        var cells = Delivery.TotalCells;
        var price = Delivery.Price;
        var money = player != null ? FastTravel.CarriedRoubles(player) : 0;
        var enough = money >= price;
        var pay = MessagesPanel.Text(column, cells + " slots x " + Plugin.RublesPerSlot.ToString("N0", CultureInfo.InvariantCulture) + " = " + price.ToString("N0", CultureInfo.InvariantCulture)
            + " roubles   (you carry " + money.ToString("N0", CultureInfo.InvariantCulture) + ")", 18f, enough ? MessagesPanel.Gold : new Color32(240, 130, 120, 255), true);
        pay.enableWordWrapping = true;
        var buttons = MessagesPanel.Node(column, "delivery buttons");
        MessagesPanel.Horizontal(buttons, 10f);
        MessagesPanel.Button(buttons, "SEND", () => _ = Delivery.SendNow(), Delivery.Count > 0 && enough, 140f, false);
        MessagesPanel.Button(buttons, "CLEAR", () => Delivery.Clear(), Delivery.Count > 0, 120f, false);
        MessagesPanel.Button(buttons, "CLOSE", () => Delivery.Close(), true, 120f, false);
    }

    private static void Place(RectTransform node, int x, int y, int w, int h, float cell)
    {
        node.anchorMin = node.anchorMax = node.pivot = new Vector2(0f, 1f);
        node.sizeDelta = new Vector2(w * cell - 2f, h * cell - 2f);
        node.anchoredPosition = new Vector2(2f + x * cell + 1f, -(2f + y * cell + 1f));
    }

    /// <summary>First fit, row by row, in a grid of <see cref="ParcelColumns"/> columns; an item wider than that keeps the full width.</summary>
    private static List<(Item Item, int X, int Y, int W, int H)> Pack(IEnumerable<Item> items, out int rows)
    {
        var used = new List<bool[]>();
        var placed = new List<(Item, int, int, int, int)>();
        foreach (var item in items.OrderByDescending(i => Delivery.CellsOf(i)))
        {
            var cells = item.CalculateCellSize();
            var w = Math.Min(ParcelColumns, Math.Max(1, cells.X));
            var h = Math.Max(1, cells.Y);
            for (var y = 0; ; y++)
            {
                var spot = -1;
                for (var x = 0; x + w <= ParcelColumns && spot < 0; x++)
                {
                    var free = true;
                    for (var dy = 0; dy < h && free; dy++)
                    {
                        while (used.Count <= y + dy)
                        {
                            used.Add(new bool[ParcelColumns]);
                        }

                        for (var dx = 0; dx < w && free; dx++)
                        {
                            free = !used[y + dy][x + dx];
                        }
                    }

                    if (free)
                    {
                        spot = x;
                    }
                }

                if (spot < 0)
                {
                    continue;
                }

                for (var dy = 0; dy < h; dy++)
                {
                    for (var dx = 0; dx < w; dx++)
                    {
                        used[y + dy][spot + dx] = true;
                    }
                }

                placed.Add((item, spot, y, w, h));
                break;
            }
        }

        rows = used.Count;
        return placed;
    }

    /// <summary>What lies in the parcel or on the trading table to be sold is dimmed in the inventory (author 2026-12-13); the search of the stash dims its own way.</summary>
    internal static void ApplyPending()
    {
        foreach (var box in AllBoxes)
        {
            if (box == null || box.Home == null)
            {
                continue;
            }

            var pending = Pending(box.Id);
            var group = box.gameObject.GetComponent<CanvasGroup>();
            if (pending)
            {
                (group ?? box.gameObject.AddComponent<CanvasGroup>()).alpha = 0.35f;
            }
            else if (group != null && group.alpha < 0.99f && Math.Abs(group.alpha - 0.35f) < 0.01f)
            {
                group.alpha = 1f; // taken back (the filter of the stash uses another dimming)
            }
        }
    }

    private static bool Pending(string id) => !string.IsNullOrEmpty(id) && (Delivery.Holds(id) || SellTable.Any(s => s.Item != null && s.Item.Id == id));
}
