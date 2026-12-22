using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using JsonType;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The TRADER tab of the PRO window (author 2026-12-02). It stands where HIDEOUT stands and shows TRADER when the player is at a trader (HIDEOUT in the hideout zone). At a trader there is no main stash: only the
/// trader's rented stash and the own inventory. The layout (as the author described it): the trader and his assortment on the left (with the filter symbols of the categories at the right of the grid), the trading
/// table in the middle, the trader's stash on the right and the own inventory below it; the trader can be switched between TRADE and QUESTS.
/// Buying: a click on an offer puts it on the table, DEAL pays (money, or the items of a barter, or substitutes like Open Barters: items put on the barter with the right click) out of the inventory and the stash
/// of the trader and puts the goods into the inventory or into the stash of the trader. Selling: right click on an item of the inventory or of the stash of the trader, SELL. The server works the prices out, books
/// the sales, the stock and the limits and decides whether a payment is enough (routes /pro/trader/...).
/// </summary>
public static partial class VStash
{
    private static string _traderSel;
    private static int _traderPage; // 0 trade, 1 quests, 2 black board, 3 services, 4 talk
    private static string _traderFilter; // the top category of the handbook that is shown (null = all)
    private static bool _buyToStash; // the goods go into the stash of the trader (false: into the inventory first)
    private static bool _dealBusy;
    private static string _barterFor; // the offer on the table that gets the substitute items

    /// <summary>One entry of the trading table: an offer that is to be bought.</summary>
    private sealed class TableEntry
    {
        public string Offer, Tpl, Name;
        public int Count;
        public List<(string Tpl, double Count)> Price = new List<(string, double)>();
        public bool Barter => Price.Count > 0 && Price.All(p => CurrencySign(p.Tpl) == null);
        public string Problem;
        public double ShortBy;
    }

    private static readonly List<TableEntry> Table = new List<TableEntry>();
    private static readonly List<(Item Item, int Count)> SellTable = new List<(Item, int)>();
    private static readonly Dictionary<string, List<(Item Item, int Count)>> Offered = new Dictionary<string, List<(Item, int)>>(); // per offer: items that are put on its barter
    private static string _tableTrader;

    /// <summary>The player stands in the zone of a trader (and not in the hideout).</summary>
    internal static bool AtTrader()
    {
        var player = GamePlayerOwner.MyPlayer;
        return player != null && !InHideout() && ZoneService.TraderZoneAt(player, out var ids) && ids != null && ids.Count > 0;
    }

    private static string ZoneLabel() => AtTrader() ? "RELATIONS" : "HIDEOUT"; // not everybody there trades (author 2026-12-12)

    private static bool ZoneAvailable() => InHideout() || AtTrader();

    /// <summary>The trade page of the TRADER tab is shown and the rented stash of the trader is loaded: it is the other side of the inventory.</summary>
    private static bool RentOn() => _canvas != null && _tab == ZoneTabIndex && _traderPage == 0 && RentStashScreen.Loaded && AtTrader();

    private static bool StashHolds(Item item)
    {
        if (item?.CurrentAddress == null)
        {
            return false; // a picture made from a template (the WISH list, a build) lies nowhere: asking the game for its parent threw and stopped the drawing (2026-12-12)
        }

        try
        {
            return StashScreen.Holds(item) || (RentOn() && RentStashScreen.Holds(item));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void ZoneTab(RectTransform column)
    {
        if (AtTrader())
        {
            TraderTab(column);
        }
        else
        {
            HideoutTab(column);
        }
    }

    private static string CurrencySign(string tpl) => tpl == "5449016a4bdc2d6f028b456f" ? "RUB" : tpl == "5696686a4bdc2da3298b456a" ? "USD" : tpl == "569668774bdc2da2298b4568" ? "EUR" : null;

    private static void TraderTab(RectTransform column)
    {
        var top = MessagesPanel.Node(column, "trader top");
        MessagesPanel.Horizontal(top, 12f);
        var topSize = top.gameObject.AddComponent<LayoutElement>();
        topSize.minHeight = topSize.preferredHeight = 52f;
        var body = MessagesPanel.Node(column, "trader body");
        MessagesPanel.Horizontal(body, 18f);
        body.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        body.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = true;
        MessagesPanel.Flexible(body.gameObject, 1f, 1f);
        _ = ShowTraders(top, body);
    }

    private static async Task ShowTraders(RectTransform top, RectTransform body)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null || !ZoneService.TraderZoneAt(player, out var ids) || ids == null || ids.Count == 0)
            {
                return;
            }

            var list = JObject.Parse(await CachedPost("/pro/trader/list", Newtonsoft.Json.JsonConvert.SerializeObject(new { Traders = ids }), 60f));
            if (top == null || body == null)
            {
                return; // the tab was left meanwhile
            }

            var traders = (list["Traders"] as JArray ?? new JArray()).ToList();
            if (traders.Count == 0)
            {
                MessagesPanel.Text(body, "No trader here.", 22f, Dim, false);
                return;
            }

            if (_traderSel == null || !traders.Any(t => (string)t["Id"] == _traderSel))
            {
                _traderSel = (string)traders[0]["Id"];
            }

            if (_tableTrader != _traderSel)
            {
                Table.Clear(); // the table belongs to one trader
                SellTable.Clear();
                Offered.Clear();
                _tableTrader = _traderSel;
                _traderFilter = null;
                _barterFor = null;
            }

            var chosen = traders.First(t => (string)t["Id"] == _traderSel);
            foreach (var trader in traders)
            {
                var id = (string)trader["Id"];
                MessagesPanel.Button(top, ZoneService.TraderName(id).ToUpperInvariant(), () =>
                {
                    _traderSel = id;
                    _traderPage = 0;
                    Redraw();
                }, (bool?)trader["Unlocked"] ?? true, 190f, id == _traderSel);
            }

            // level, standing and sales, TRADE and QUESTS stand next to the traders (author 2026-12-02)
            var info = MessagesPanel.Text(top, "LV " + (int?)chosen["Level"] + "   standing " + ((double?)chosen["Standing"] ?? 0d).ToString("0.00") + "   sales " + ((double?)chosen["SalesSum"] ?? 0d).ToString("N0") + " " + (string)chosen["Currency"], 16f, Dim, false);
            info.enableWordWrapping = false;
            MessagesPanel.Button(top, "TRADE", () => { _traderPage = 0; Redraw(); }, true, 130f, _traderPage == 0);
            MessagesPanel.Button(top, "QUESTS", () => { _traderPage = 1; Redraw(); }, true, 130f, _traderPage == 1);
#if SPT5
            // the talk with the trader (quests of 1.3.5 ask for it), a page of the tab with the game's own talk logic; next to QUESTS (author 2026-12-11: no window of its own, the tab has the room)
            var talkTo = _traderSel;
            MessagesPanel.Button(top, "TALK", () => { _traderPage = 4; Redraw(); }, true, 120f, _traderPage == 4);
#endif
            MessagesPanel.Button(top, "BLACK BOARD", () => { _traderPage = 2; Redraw(); }, true, 190f, _traderPage == 2);
            MessagesPanel.Button(top, "SERVICES", () => { _traderPage = 3; Redraw(); }, true, 150f, _traderPage == 3);
            var gap = MessagesPanel.Node(top, "gap");
            MessagesPanel.Flexible(gap.gameObject, 1f, 0f);

#if SPT5
            if (_traderPage != 4)
            {
                VTalk.Stop(); // the talk ends when its page is left
            }
            else
            {
                Embed(body, () => VTalk.Open(talkTo));
                return;
            }
#endif
            if (_traderPage == 1)
            {
                await BuildQuests(body);
                return;
            }

            if (_traderPage == 2)
            {
                Embed(body, () => BoardWindow.Open()); // the black board (the repeatable quests of the traders) inside the tab
                return;
            }

            if (_traderPage == 3)
            {
                EntriesPage(body, TraderServices(), _serviceSel, label => _serviceSel = label); // the services of the trader: on the left the list, on the right the window
                return;
            }

            // the rented stash of the trader (once per trader; it is saved after every move)
            if (!RentStashScreen.Loaded || RentStashScreen.TraderId != _traderSel)
            {
                RentStashScreen.Unload();
                await RentStashScreen.LoadOnly(_traderSel);
                if (top == null || body == null)
                {
                    return;
                }

                Redraw(); // RentOn() holds now: the rented stash is the other side of the inventory
                return;
            }

            await BuildTrade(body, chosen);
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the trader tab: " + e);
        }
    }

    // ---------------------------------------------------------------- the trade page

    /// <summary>The trade page: the assortment (left), the trading table (middle), the stash of the trader with the own inventory below it (right).</summary>
    private static async Task BuildTrade(RectTransform body, JToken trader)
    {
        var left = MessagesPanel.Node(body, "assortment");
        MessagesPanel.Flexible(left.gameObject, 1.5f, 1f);
        MessagesPanel.Vertical(left, 6f, new RectOffset(0, 0, 0, 0));
        var middle = MessagesPanel.Node(body, "table");
        _tradeMiddle = middle;
        MessagesPanel.Flexible(middle.gameObject, 0.8f, 1f);
        MessagesPanel.Vertical(middle, 8f, new RectOffset(0, 0, 0, 0));
        var right = MessagesPanel.Node(body, "stash and inventory");
        MessagesPanel.Flexible(right.gameObject, 1.05f, 1f);
        MessagesPanel.Vertical(right, 8f, new RectOffset(0, 0, 0, 0));

        MessagesPanel.Text(left, "OFFERS", 20f, MessagesPanel.Gold, true);
        // as in the game's trader screen: the grid of the offers with the filter symbols in a column at its right
        var offerArea = MessagesPanel.Node(left, "offer area");
        MessagesPanel.Horizontal(offerArea, 6f);
        offerArea.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        offerArea.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = true;
        MessagesPanel.Flexible(offerArea.gameObject, 1f, 1f);
        var offers = MessagesPanel.Scroll(offerArea);
        var filters = MessagesPanel.Node(offerArea, "filters");
        MessagesPanel.Fixed(filters.gameObject, 50f);
        var wait = MessagesPanel.Text(offers, "Reading the offers ...", 20f, Dim, false);

        BuildStashSide(right);

        var assort = JObject.Parse(await CachedPost("/pro/trader/assort", Newtonsoft.Json.JsonConvert.SerializeObject(new { Trader = _traderSel }), 120f));
        if (offers == null)
        {
            return;
        }

        if (wait != null)
        {
            UnityEngine.Object.Destroy(wait.gameObject);
        }

        if (!((bool?)assort["Ok"] ?? false))
        {
            MessagesPanel.Text(offers, "The assortment could not be read: " + (string)assort["Error"], 20f, Dim, false);
            return;
        }

        // what cannot be bought at the level of the trader is not shown (author 2026-12-02)
        var all = (assort["Offers"] as JArray ?? new JArray()).Where(o => !((bool?)o["Locked"] ?? false)).ToList();

        // filter symbols in a column at the right of the grid (author 2026-12-02): the icons of the game's own item types (all, barter, gear, medical, weapons, parts, ammunition, keys, info ...); only the groups that the offers belong to
        string GroupOf(string tpl)
        {
            var type = ItemTypeOf(tpl);
            return type switch
            {
                EItemType.Weapon => "Weapons",
                EItemType.Mod or EItemType.Magazine => "Weapon parts",
                EItemType.Ammo or EItemType.Grenade => "Ammunition",
                EItemType.Armor or EItemType.Rig or EItemType.Backpack or EItemType.Goggles or EItemType.Equipment => "Gear",
                EItemType.Meds => "Medical",
                EItemType.Food => "Provisions",
                EItemType.Barter => "Barter",
                EItemType.Keys => "Keys",
                EItemType.Info => "Info",
                _ => "Special",
            };
        }

        var groupIcon = new Dictionary<string, EItemType>
        {
            ["Weapons"] = EItemType.Weapon, ["Weapon parts"] = EItemType.Mod, ["Ammunition"] = EItemType.Ammo, ["Gear"] = EItemType.Rig, ["Medical"] = EItemType.Meds,
            ["Provisions"] = EItemType.Food, ["Barter"] = EItemType.Barter, ["Keys"] = EItemType.Keys, ["Info"] = EItemType.Info, ["Special"] = EItemType.Special,
        };
        var groups = all.GroupBy(o => GroupOf((string)o["Tpl"])).OrderBy(g => groupIcon.Keys.ToList().IndexOf(g.Key)).ToList();
        if (groups.Count > 1)
        {
            var strip = MessagesPanel.Vertical(filters, 6f, new RectOffset(0, 0, 2, 0));
            strip.childAlignment = TextAnchor.UpperCenter;
            FilterSymbol(filters, null, "ALL  (" + all.Count + ")", null, _traderFilter == null);
            foreach (var group in groups)
            {
                FilterSymbol(filters, group.Key, group.Key + "  (" + group.Count() + ")", EFTHardSettings.Instance.StaticIcons.GetItemTypeIcon(groupIcon[group.Key]), _traderFilter == group.Key);
            }

            if (_traderFilter != null)
            {
                all = all.Where(o => GroupOf((string)o["Tpl"]) == _traderFilter).ToList();
            }
        }

        // the tiles have the size of the item in cells and lie without gaps: the big ones first, each on the first free place of a grid as wide as the column, the small ones fill what is left
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(body); // the widths of all three columns, not only of this one (the grid was cut off at the right)
        var viewportWidth = offers.parent != null ? ((RectTransform)offers.parent).rect.width : 0f;
        if (_viewportHint > 100f)
        {
            viewportWidth = _viewportHint; // the width found after the last drawing: at this point the layout is not final yet
        }

        var shelfCells = viewportWidth > 100f ? Math.Max(5, Math.Min(14, (int)Math.Floor((viewportWidth - 16f) / CellSize))) : 8;
        // the built grid is kept between two drawings of the window (hundreds of tiles cost half a second each time): the same offers, stock, filter and width take it again
        var offerKey = _traderSel + "|" + _traderFilter + "|" + shelfCells + "|" + string.Join(",", all.Select(o => (string)o["Id"] + ":" + (int?)o["Stock"] + ":" + (int?)o["BuyDone"]));
        if (_offerGrid != null && _offerKey == offerKey)
        {
            _offerGrid.SetParent(offers, false);
        }
        else
        {
            if (_offerGrid != null)
            {
                UnityEngine.Object.Destroy(_offerGrid.gameObject);
            }

            var fresh = MessagesPanel.Node(offers, "offer grid");
            BuildOfferGrid(fresh, all, shelfCells);
            _offerGrid = fresh;
            _offerKey = offerKey;
        }

        await BuildTable(middle);

        // the table and the right column may have changed the width of the offers: if the grid is now wider than its window, it is built once more with the real width
        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(body);
        var finalWidth = offers != null && offers.parent != null ? ((RectTransform)offers.parent).rect.width : 0f;
        if (finalWidth > 100f && _offerGrid.GetComponent<LayoutElement>().preferredWidth > finalWidth + 2f && _offerRetry < 2)
        {
            _offerRetry++;
            _viewportHint = finalWidth;
            Plugin.Log("Trader tab: the offer grid (" + _offerGrid.GetComponent<LayoutElement>().preferredWidth.ToString("0") + ") was wider than its window (" + finalWidth.ToString("0") + "), built again.");
            Redraw();
        }
        else
        {
            _offerRetry = 0;
        }
    }

    private static int _offerRetry;
    private static float _viewportHint;

    private static RectTransform _offerGrid;
    private static string _offerKey;
    private static GameObject _offerHolder;

    /// <summary>Takes the kept grid of the offers out of the window before it is destroyed.</summary>
    internal static void ParkOffers()
    {
        if (_offerGrid == null)
        {
            return;
        }

        if (_offerHolder == null)
        {
            _offerHolder = new GameObject("PRO offer holder");
            _offerHolder.SetActive(false);
            UnityEngine.Object.DontDestroyOnLoad(_offerHolder);
        }

        _offerGrid.SetParent(_offerHolder.transform, false);
    }

    private static void BuildOfferGrid(RectTransform grid, List<JToken> all, int shelfCells)
    {
        var taken = new List<bool[]>();
        bool Free(int cx, int cy, int cw, int ch)
        {
            for (var yy = cy; yy < cy + ch; yy++)
            {
                if (yy >= taken.Count)
                {
                    continue;
                }

                for (var xx = cx; xx < cx + cw; xx++)
                {
                    if (taken[yy][xx])
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        void Take(int cx, int cy, int cw, int ch)
        {
            while (taken.Count < cy + ch)
            {
                taken.Add(new bool[shelfCells]);
            }

            for (var yy = cy; yy < cy + ch; yy++)
            {
                for (var xx = cx; xx < cx + cw; xx++)
                {
                    taken[yy][xx] = true;
                }
            }
        }

        var sized = new List<(JToken Offer, Item Item, int W, int H)>();
        foreach (var offer in all)
        {
            var item = ItemTile.FromTpl((string)offer["Tpl"]);
            int sx = 1, sy = 1;
            if (item != null)
            {
                var size = item.CalculateCellSize();
                sx = size.X;
                sy = size.Y;
            }

            sized.Add((offer, item, Math.Min(shelfCells, Math.Max(1, sx)), Math.Max(1, sy)));
        }

        foreach (var entry in sized.OrderByDescending(e => e.W * e.H).ThenBy(e => (int?)e.Offer["Level"] ?? 1).ThenBy(e => (string)e.Offer["Tpl"]))
        {
            var placed = false;
            for (var cy = 0; !placed; cy++)
            {
                for (var cx = 0; cx + entry.W <= shelfCells && !placed; cx++)
                {
                    if (Free(cx, cy, entry.W, entry.H))
                    {
                        Take(cx, cy, entry.W, entry.H);
                        OfferTile(grid, entry.Offer, entry.Item, new Vector2(cx * CellSize, -cy * CellSize), entry.W * CellSize, entry.H * CellSize);
                        placed = true;
                    }
                }
            }
        }

        var shelf = grid.gameObject.AddComponent<LayoutElement>();
        shelf.minHeight = shelf.preferredHeight = taken.Count * CellSize + 8f;
        shelf.minWidth = shelf.preferredWidth = shelfCells * CellSize + 12f;

    }

    /// <summary>The right column: the rented stash of the trader (state, rent, grid) and under it the own inventory.</summary>
    private static bool _stashOpen; // the stash of the trader is folded in by default (author 2026-12-02)
    private static bool _inventoryOpen = true;

    /// <summary>A heading of the right column that folds its part in and out with a click.</summary>
    private static void FoldHeading(RectTransform parent, string title, bool open, Action toggle)
    {
        var heading = MessagesPanel.Text(parent, title + (open ? "   [-]" : "   [+]"), 20f, MessagesPanel.Gold, true);
        heading.raycastTarget = true;
        var click = heading.gameObject.AddComponent<VStashOfferClick>();
        click.Run = () =>
        {
            toggle();
            Redraw();
        };
        var hover = heading.gameObject.AddComponent<VStashOfferHover>();
        hover.Title = open ? "Click: fold in" : "Click: fold out";
    }

    /// <summary>The right column: the rented stash of the trader (state, rent, grid) and under it the own inventory; each part folds in and out by a click on its heading.</summary>
    private static void BuildStashSide(RectTransform right)
    {
        FoldHeading(right, "STASH OF " + ZoneService.TraderName(_traderSel).ToUpperInvariant(), _stashOpen, () => _stashOpen = !_stashOpen);
        if (_stashOpen)
        {
            var state = RentStashScreen.Loaded ? RentStashScreen.StatusLine() : "The stash of the trader could not be read.";
            var line = MessagesPanel.Text(right, state, 15f, Dim, false);
            line.enableWordWrapping = true;
            if (RentStashScreen.Loaded && RentStashScreen.StateName != "active" && RentStashScreen.RentPrice > 0)
            {
                MessagesPanel.Button(right, "RENT  " + RentStashScreen.RentPrice.ToString("N0") + " RUB", async () =>
                {
                    if (await RentStashScreen.RentFromTab())
                    {
                        Redraw();
                    }
                }, true, 260f, false);
            }

            if (RentStashScreen.Loaded)
            {
                var rented = MessagesPanel.Scroll(right);
                var field = GridBlock(rented, RentStashScreen.Stash.Grid.GridWidth, RentStashScreen.Stash.Grid.GridHeight, RentStashScreen.Stash.Grid, null);
                foreach (var item in RentStashScreen.Stash.Grid.Items.ToList())
                {
                    try
                    {
                        Draw(field, item);
                    }
                    catch (Exception e)
                    {
                        Plugin.LogError("Virtual stash: " + item.TemplateId + " of the trader stash not drawn: " + e.Message);
                    }
                }
            }
        }

        FoldHeading(right, "YOUR INVENTORY", _inventoryOpen, () => _inventoryOpen = !_inventoryOpen);
        if (!_inventoryOpen)
        {
            return;
        }

        var mine = MessagesPanel.Scroll(right);
        var gearNode = MessagesPanel.Node(mine, "gear");
        var containers = MessagesPanel.Node(mine, "containers");
        // the own part of the window: a changed slot builds only this inventory again, a moved item only its grids (author 2026-12-12: moving things here while trading built the whole right side again)
        _ownGear = gearNode;
        _ownArea = containers;
        _ownBody = null;
        _lootColumn = null;
        BuildOwn();
    }

    /// <summary>The trade page with the own inventory on the right is shown: a move there draws only the changed places.</summary>
    private static bool TradeBlocksOnly() => _tab == ZoneTabIndex && _traderPage == 0 && AtTrader() && _tradeMiddle != null && _ownGear != null && _ownArea != null;

    private static readonly Dictionary<string, EItemType> ItemTypes = new Dictionary<string, EItemType>();

    /// <summary>The kind of an item as the game's trader screen sorts it (EItemType: weapon, mod, ammo, rig, meds ...).</summary>
    private static EItemType ItemTypeOf(string tpl)
    {
        if (ItemTypes.TryGetValue(tpl, out var known))
        {
            return known;
        }

        var type = EItemType.None;
        try
        {
            var item = ItemTile.FromTpl(tpl);
            if (item != null)
            {
                type = EFT.UI.DragAndDrop.ItemViewFactory.GetItemType(item.GetIl2CppType());
            }
        }
        catch (Exception)
        {
            // the kind stays unknown
        }

        ItemTypes[tpl] = type;
        return type;
    }


    private static void SmallIcon(RectTransform row, Item item, float width, float height)
    {
        var icon = MessagesPanel.Node(row, "icon");
        var iconSize = icon.gameObject.AddComponent<LayoutElement>();
        iconSize.minWidth = iconSize.preferredWidth = width;
        iconSize.minHeight = iconSize.preferredHeight = height;
        if (item == null)
        {
            return;
        }

        ItemTile.Picture(icon, item);
    }

    private static string PriceText(IEnumerable<(string Tpl, double Count)> price, int times = 1)
    {
        var parts = new List<string>();
        foreach (var (paying, count) in price)
        {
            var sign = CurrencySign(paying);
            if (sign != null)
            {
                parts.Add((count * times).ToString("N0") + " " + sign);
                continue;
            }

            var barter = ItemTile.FromTpl(paying)?.ShortName.Localized() ?? paying;
            parts.Add((count * times).ToString("0.##") + " x " + barter);
        }

        return parts.Count > 0 ? string.Join("  +  ", parts) : "free";
    }

    /// <summary>A symbol of the filter row: the picture of an item of the category (a word for "all"); the hover label tells the category.</summary>
    private static void FilterSymbol(RectTransform row, string category, string title, Sprite icon, bool selected)
    {
        var tile = MessagesPanel.Node(row, "filter");
        var size = tile.gameObject.AddComponent<LayoutElement>();
        size.minWidth = size.preferredWidth = 46f;
        size.minHeight = size.preferredHeight = 46f;
        tile.gameObject.AddComponent<Image>().color = selected ? new Color32(120, 98, 44, 255) : new Color32(48, 47, 42, 255);
        if (icon != null)
        {
            var inner = MessagesPanel.Node(tile, "image");
            MessagesPanel.Stretch(inner);
            inner.offsetMin = new Vector2(4f, 4f);
            inner.offsetMax = new Vector2(-4f, -4f);
            var image = inner.gameObject.AddComponent<Image>();
            image.sprite = icon;
            image.preserveAspect = true;
            image.raycastTarget = false;
            image.color = selected ? Color.white : new Color(1f, 1f, 1f, 0.7f);
        }
        else
        {
            var text = Ui.Overlay(tile, "all", "ALL", 15f, MessagesPanel.Ink, TextAlignmentOptions.Center);
        }

        var hover = tile.gameObject.AddComponent<VStashOfferHover>();
        hover.Title = title;
        var click = tile.gameObject.AddComponent<VStashOfferClick>();
        click.Run = () =>
        {
            _traderFilter = category;
            Redraw();
        };
    }

    /// <summary>One offer as a tile in the size of the item: the picture on the colour of its value tier, the stock bottom right; a click puts it on the table; the hover label tells the name, what it does and what it costs.</summary>
    private static void OfferTile(RectTransform grid, JToken offer, Item item, Vector2 at, float width, float height)
    {
        var tpl = (string)offer["Tpl"];
        var price = (offer["Price"] as JArray ?? new JArray()).Select(p => ((string)p["Tpl"], (double?)p["Count"] ?? 0d)).ToList();
        var name = item != null ? item.Name.Localized() : tpl;
        var id = (string)offer["Id"];
        var unlimited = (bool?)offer["Unlimited"] ?? false;
        var buyMax = (int?)offer["BuyMax"] ?? 0;

        var extra = "Costs: " + PriceText(price) + (unlimited ? "" : "\nIn stock: " + (int?)offer["Stock"]) + (buyMax > 0 ? "\nBuy limit: " + (int?)offer["BuyDone"] + " / " + buyMax : "") + ((int?)offer["Parts"] > 0 ? "\nWith " + (int?)offer["Parts"] + " parts" : "") + "\nClick: put it on the table";
        // the item tile of every window (ItemTile): tier colour, picture, marks (armor, caliber, wishlist ...) and the hover; the stock is written instead of a stack count
        var tile = ItemTile.Make(grid, item, at, new Vector2(width, height), 5f, null, false, extra);

        if (!unlimited)
        {
            var label = Ui.Overlay(tile, "stock", "x" + (int?)offer["Stock"], 14f, MessagesPanel.Ink, TextAlignmentOptions.BottomRight, new Vector4(0f, 0f, 4f, 3f));
        }

        var click = tile.gameObject.AddComponent<VStashOfferClick>();
        click.Run = () =>
        {
            var have = Table.FirstOrDefault(t => t.Offer == id);
            if (have != null)
            {
                have.Count++;
            }
            else
            {
                Table.Add(new TableEntry { Offer = id, Tpl = tpl, Name = name, Count = 1, Price = price });
            }

            RedrawTable();
        };
    }

    // ---------------------------------------------------------------- the trading table

    private static IEnumerable<Item> OwnItems()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player != null)
        {
            foreach (var item in LocalTrade.CarriedAll(player))
            {
                yield return item;
            }
        }

        if (RentStashScreen.Loaded)
        {
            foreach (var item in RentStashScreen.Stash.GetAllItems().Where(i => !Il2.Same(i, RentStashScreen.Stash)).ToList())
            {
                yield return item;
            }
        }
    }

    /// <summary>The stacks of a kind that the player has (the inventory first, then the stash of the trader), without what is on the table to be sold and what the plan has used already.</summary>
    private static List<(Item Item, int Free)> StacksOf(string tpl, Dictionary<Item, int> used)
    {
        var list = new List<(Item, int)>();
        foreach (var item in OwnItems())
        {
            if (item.TemplateId.ToString() != tpl || LocalTrade.HoldsThings(item) || SellTable.Any(s => Il2.Same(s.Item, item)))
            {
                continue;
            }

            var free = item.StackObjectsCount - (used.TryGetValue(item, out var u) ? u : 0);
            if (free > 0)
            {
                list.Add((item, free));
            }
        }

        return list;
    }

    /// <summary>
    /// What to pay for an entry: the stacks that cover what the offer asks (money, the items of a barter), then what was put on its barter as substitutes. Missing is what could not be covered with the exact items.
    /// </summary>
    private static (List<(Item Item, int Count)> Take, List<JObject> Refs, List<string> Missing) PlanPayment(TableEntry entry, Dictionary<Item, int> used)
    {
        var take = new List<(Item, int)>();
        var refs = new List<JObject>();
        var missing = new List<string>();
        foreach (var (tpl, count) in entry.Price)
        {
            var need = (int)Math.Ceiling(count * entry.Count);
            var paid = 0;
            foreach (var (item, free) in StacksOf(tpl, used))
            {
                if (need <= 0)
                {
                    break;
                }

                var part = Math.Min(free, need);
                take.Add((item, part));
                used[item] = (used.TryGetValue(item, out var u) ? u : 0) + part;
                need -= part;
                paid += part;
            }

            if (paid > 0)
            {
                refs.Add(new JObject { ["Tpl"] = tpl, ["Count"] = paid });
            }

            if (need > 0)
            {
                missing.Add(need + " x " + (CurrencySign(tpl) ?? ItemTile.FromTpl(tpl)?.ShortName.Localized() ?? tpl));
            }
        }

        if (Offered.TryGetValue(entry.Offer, out var extras))
        {
            foreach (var (item, count) in extras.ToList())
            {
                if (item.CurrentAddress == null)
                {
                    continue;
                }

                var part = Math.Min(count, item.StackObjectsCount - (used.TryGetValue(item, out var u) ? u : 0));
                if (part <= 0)
                {
                    continue;
                }

                take.Add((item, part));
                used[item] = (used.TryGetValue(item, out var v) ? v : 0) + part;
                refs.Add(new JObject { ["Tpl"] = item.TemplateId.ToString(), ["Count"] = part });
            }
        }

        return (take, refs, missing);
    }

    private static async Task<JObject> PostTrader(string route, JObject body)
    {
        return await ProServer.Ask("/pro/trader/" + route, body.ToString(Newtonsoft.Json.Formatting.None));
    }

    private static RectTransform _tradeMiddle;

    /// <summary>Only the trading table is built again (a click on an offer, +, -, X, SELL ...): the offers on the left and the inventory on the right stay as they are.</summary>
    private static void RedrawTable()
    {
        ApplyPending(); // what lies on the table to be sold is dimmed in the inventory (author 2026-12-13)
        if (_tradeMiddle == null || _canvas == null || _tab != ZoneTabIndex || _traderPage != 0)
        {
            Redraw();
            return;
        }

        _ = RebuildTable();
    }

    private static async Task RebuildTable()
    {
        var middle = _tradeMiddle;
        try
        {
            for (var i = middle.childCount - 1; i >= 0; i--)
            {
                var gone = middle.GetChild(i).gameObject;
                gone.SetActive(false);
                UnityEngine.Object.Destroy(gone);
            }

            await BuildTable(middle);
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the trading table: " + e.Message);
        }
    }

    private static readonly Dictionary<string, (string Reply, float At)> TraderCache = new Dictionary<string, (string Reply, float At)>();

    /// <summary>What the server tells about traders and quests is kept for a while (the window is kept, author 2026-12-03); a deal, a quest and the like clear it.</summary>
    private static async Task<string> CachedPost(string route, string body, float seconds)
    {
        var key = route + body;
        if (TraderCache.TryGetValue(key, out var kept) && Time.unscaledTime - kept.At < seconds)
        {
            return kept.Reply;
        }

        var reply = await RequestHandler.PostJsonAsync(route, body);
        TraderCache[key] = (reply, Time.unscaledTime);
        return reply;
    }

    internal static void InvalidateTraderCache() => TraderCache.Clear();

    private static async Task BuildTable(RectTransform middle)
    {
        MessagesPanel.Text(middle, "TRADING TABLE", 20f, MessagesPanel.Gold, true);
        var entries = MessagesPanel.Scroll(middle);

        // the prices of what is to be sold, and whether the payment of each barter is enough (the server decides)
        JObject sold = null;
        if (SellTable.Count > 0)
        {
            try
            {
                sold = await PostTrader("sell", new JObject
                {
                    ["Trader"] = _traderSel,
                    ["Commit"] = false,
                    ["Items"] = new JArray(SellTable.Select(s => new JObject { ["Tpl"] = s.Item.TemplateId.ToString(), ["Count"] = s.Count, ["Id"] = s.Item.Id }))
                });
            }
            catch (Exception e)
            {
                Plugin.LogError("Virtual stash: the sell prices: " + e.Message);
            }
        }

        var used = new Dictionary<Item, int>();
        foreach (var entry in Table.ToList())
        {
            entry.Problem = null;
            var plan = PlanPayment(entry, used);
            if (entry.Barter)
            {
                try
                {
                    var check = await PostTrader("check", new JObject { ["Trader"] = _traderSel, ["Offer"] = entry.Offer, ["Count"] = entry.Count, ["Paid"] = new JArray(plan.Refs) });
                    entry.Problem = (string)check["Problem"] ?? ((bool?)check["Ok"] ?? false ? null : (string)check["Error"]);
                    entry.ShortBy = (double?)check["ShortBy"] ?? 0d;
                }
                catch (Exception e)
                {
                    entry.Problem = e.Message;
                }
            }
            else if (plan.Missing.Count > 0)
            {
                entry.Problem = "You do not have " + string.Join(", ", plan.Missing);
            }
        }

        if (entries == null)
        {
            return;
        }

        if (Table.Count == 0 && SellTable.Count == 0)
        {
            var hint = MessagesPanel.Text(entries, "BUY: click an offer on the left.\nSELL: right click an item of your inventory or of the stash of the trader, then SELL.\nBARTER with other items (Open Barters): right click an item, OFFER FOR the barter.", 16f, Dim, false);
            hint.enableWordWrapping = true;
        }

        foreach (var entry in Table.ToList())
        {
            var item = ItemTile.FromTpl(entry.Tpl);
            var row = MessagesPanel.Node(entries, "table entry");
            var rowSize = row.gameObject.AddComponent<LayoutElement>();
            rowSize.minHeight = rowSize.preferredHeight = entry.Problem != null || entry.Barter ? 82f : 62f;
            row.gameObject.AddComponent<Image>().color = entry.Problem != null ? new Color32(52, 34, 32, 255) : new Color32(38, 37, 32, 255);
            var layout = MessagesPanel.Horizontal(row, 8f);
            layout.padding = new RectOffset(8, 8, 3, 3);
            layout.childAlignment = TextAnchor.MiddleLeft;
            SmallIcon(row, item, 64f, 50f);
            var texts = MessagesPanel.Node(row, "texts");
            MessagesPanel.Vertical(texts, 1f, new RectOffset(0, 0, 0, 0));
            MessagesPanel.Flexible(texts.gameObject, 1f, 0f);
            var title = MessagesPanel.Text(texts, "BUY  " + entry.Name, 15f, MessagesPanel.Ink, true);
            title.enableWordWrapping = false;
            title.overflowMode = TextOverflowModes.Ellipsis;
            MessagesPanel.Text(texts, PriceText(entry.Price, entry.Count), 13f, MessagesPanel.Gold, false);
            if (entry.Barter)
            {
                List<(Item Item, int Count)> offered = Offered.TryGetValue(entry.Offer, out var extras) ? extras : new List<(Item Item, int Count)>();
                var selected = _barterFor == entry.Offer;
                if (offered.Count == 0)
                {
                    MessagesPanel.Text(texts, "substitutes: none (PICK, then click items)" + (selected ? "   <- selected" : ""), 12f, Dim, false);
                }
                else
                {
                    // the substitutes as chips: a click takes one back, Ctrl + click takes the item back altogether
                    var chips = MessagesPanel.Node(texts, "substitutes");
                    MessagesPanel.Horizontal(chips, 4f);
                    var chipsSize = chips.gameObject.AddComponent<LayoutElement>();
                    chipsSize.minHeight = chipsSize.preferredHeight = 24f;
                    foreach (var (offeredItem, offeredCount) in offered.ToList())
                    {
                        var chip = MessagesPanel.Node(chips, "chip");
                        chip.gameObject.AddComponent<Image>().color = new Color32(70, 66, 40, 255);
                        var chipSize = chip.gameObject.AddComponent<LayoutElement>();
                        chipSize.minWidth = chipSize.preferredWidth = 150f;
                        chipSize.minHeight = chipSize.preferredHeight = 22f;
                        var chipLabel = Ui.Overlay(chip, "text", offeredCount + " x " + offeredItem.ShortName.Localized(), 12f, MessagesPanel.Ink, TextAlignmentOptions.MidlineLeft, new Vector4(6f, 0f, 4f, 0f), false);
                        var offerId = entry.Offer;
                        var take = offeredItem;
                        var chipClick = chip.gameObject.AddComponent<VStashOfferClick>();
                        chipClick.Run = () => ReduceOffered(offerId, take, Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl));
                        ItemTile.Hover(chip.gameObject, offeredItem, "Click: one less\nCtrl + click: take it back");
                    }
                }
            }

            if (entry.Problem != null)
            {
                var problem = MessagesPanel.Text(texts, entry.Problem, 12f, new Color32(240, 130, 120, 255), false);
                problem.enableWordWrapping = false;
            }

            var shown = entry;
            if (entry.Barter)
            {
                if (entry.ShortBy > 0)
                {
                    // a barter can be paid with money instead: the roubles that are missing in value, taken from the inventory
                    var missing = entry.ShortBy;
                    MessagesPanel.Button(row, "PAY " + Math.Ceiling(missing).ToString("N0") + " RUB", () => PayBarterWithMoney(shown, missing), true, 190f, false);
                }

                MessagesPanel.Button(row, "PICK", () => { _barterFor = shown.Offer; RedrawTable(); }, true, 70f, _barterFor == entry.Offer);
            }

            MessagesPanel.Button(row, "-", () => { shown.Count--; if (shown.Count <= 0) { Table.Remove(shown); } RedrawTable(); }, true, 40f, false);
            MessagesPanel.Text(row, shown.Count.ToString(), 17f, MessagesPanel.Ink, true);
            MessagesPanel.Button(row, "+", () => { shown.Count++; RedrawTable(); }, true, 40f, false);
            MessagesPanel.Button(row, "X", () => { Table.Remove(shown); Offered.Remove(shown.Offer); RedrawTable(); }, true, 40f, false);
        }

        var prices = sold != null && ((bool?)sold["Ok"] ?? false) ? (sold["Prices"] as JArray ?? new JArray()).ToList() : new List<JToken>();
        foreach (var sale in SellTable.ToList())
        {
            var row = MessagesPanel.Node(entries, "table sale");
            var rowSize = row.gameObject.AddComponent<LayoutElement>();
            rowSize.minHeight = rowSize.preferredHeight = 62f;
            var priced = prices.FirstOrDefault(p => (string)p["Id"] == sale.Item.Id);
            var accepted = priced != null && ((bool?)priced["Accepted"] ?? false);
            row.gameObject.AddComponent<Image>().color = accepted ? new Color32(32, 44, 34, 255) : new Color32(52, 34, 32, 255);
            var layout = MessagesPanel.Horizontal(row, 8f);
            layout.padding = new RectOffset(8, 8, 3, 3);
            layout.childAlignment = TextAnchor.MiddleLeft;
            SmallIcon(row, sale.Item, 64f, 50f);
            var texts = MessagesPanel.Node(row, "texts");
            MessagesPanel.Vertical(texts, 1f, new RectOffset(0, 0, 0, 0));
            MessagesPanel.Flexible(texts.gameObject, 1f, 0f);
            var title = MessagesPanel.Text(texts, "SELL  " + sale.Item.ShortName.Localized() + (sale.Count > 1 ? "  x " + sale.Count : ""), 15f, MessagesPanel.Ink, true);
            title.enableWordWrapping = false;
            title.overflowMode = TextOverflowModes.Ellipsis;
            MessagesPanel.Text(texts, accepted ? ((double?)priced["Total"] ?? 0d).ToString("N0") + " " + (CurrencySign((string)sold["Currency"]) ?? "") : "the trader does not buy this", 13f, accepted ? MessagesPanel.Gold : new Color32(240, 130, 120, 255), false);
            var shown = sale;
            // a click on the line takes one back, Ctrl + click the whole line; the X takes it back too
            var saleClick = row.gameObject.AddComponent<VStashOfferClick>();
            saleClick.Run = () => ReduceSale(shown.Item, Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl));
            MessagesPanel.Button(row, "X", () => { SellTable.RemoveAll(s => Il2.Same(s.Item, shown.Item)); RedrawTable(); }, true, 40f, false);
        }

        // the sums
        var sums = new Dictionary<string, double>();
        foreach (var entry in Table)
        {
            foreach (var (tpl, count) in entry.Price)
            {
                sums[tpl] = (sums.TryGetValue(tpl, out var have) ? have : 0d) + count * entry.Count;
            }
        }

        var sellTotal = sold != null && ((bool?)sold["Ok"] ?? false) ? (double?)sold["Total"] ?? 0d : 0d;
        var sellCurrency = sold != null ? (string)sold["Currency"] : null;
        var totalLine = new List<string>();
        if (sums.Count > 0)
        {
            totalLine.Add("BUY  " + PriceText(sums.Select(p => (p.Key, p.Value))));
        }

        if (sellTotal > 0 && sellCurrency != null)
        {
            totalLine.Add("SELL  " + sellTotal.ToString("N0") + " " + (CurrencySign(sellCurrency) ?? ""));
        }

        // what is left to pay (or to get) when the sale and the purchase are in the same money
        if (sellTotal > 0 && sellCurrency != null && sums.TryGetValue(sellCurrency, out var boughtInThat))
        {
            var net = sellTotal - boughtInThat;
            totalLine.Add((net >= 0 ? "YOU GET  " : "YOU PAY  ") + Math.Abs(net).ToString("N0") + " " + (CurrencySign(sellCurrency) ?? ""));
        }

        var totals = MessagesPanel.Text(middle, string.Join("      ", totalLine), 17f, MessagesPanel.Gold, true);
        totals.enableWordWrapping = true;
        var options = MessagesPanel.Node(middle, "deal options");
        MessagesPanel.Horizontal(options, 8f);
        MessagesPanel.Button(options, _buyToStash ? "GOODS INTO: TRADER STASH" : "GOODS INTO: INVENTORY", () => { _buyToStash = !_buyToStash; RedrawTable(); }, true, 340f, false);
        var anyProblem = Table.Any(t => t.Problem != null) || (SellTable.Count > 0 && prices.Any(p => !((bool?)p["Accepted"] ?? false)));
        MessagesPanel.Button(middle, _dealBusy ? "..." : "DEAL", () => { _ = Deal(); }, (Table.Count > 0 || SellTable.Count > 0) && !anyProblem && !_dealBusy, 260f, false);
    }

    /// <summary>Puts roubles of the inventory on a barter as a substitute, as many as the missing value needs (money counts at its face value).</summary>
    private static void PayBarterWithMoney(TableEntry entry, double roubles)
    {
        const string RoubleTpl = "5449016a4bdc2d6f028b456f";
        if (!Offered.TryGetValue(entry.Offer, out var list))
        {
            Offered[entry.Offer] = list = new List<(Item Item, int Count)>();
        }

        var need = (int)Math.Ceiling(roubles);
        foreach (var item in OwnItems().Where(i => i.TemplateId.ToString() == RoubleTpl && !SellTable.Any(s => Il2.Same(s.Item, i))).ToList())
        {
            if (need <= 0)
            {
                break;
            }

            var already = list.FindIndex(o => Il2.Same(o.Item, item));
            var have = item.StackObjectsCount - (already >= 0 ? list[already].Count : 0);
            var take = Math.Min(have, need);
            if (take <= 0)
            {
                continue;
            }

            if (already >= 0)
            {
                list[already] = (item, list[already].Count + take);
            }
            else
            {
                list.Add((item, take));
            }

            need -= take;
        }

        if (need > 0)
        {
            NotificationGate.Warn("You do not carry enough roubles: " + need.ToString("N0") + " are still missing.");
        }

        RedrawTable();
    }

    /// <summary>The way back (author 2026-12-02): one click takes one of the item off the sale, Ctrl + click takes the whole line off.</summary>
    private static void ReduceSale(Item item, bool whole)
    {
        var at = SellTable.FindIndex(s => Il2.Same(s.Item, item));
        if (at < 0)
        {
            return;
        }

        if (whole || SellTable[at].Count <= 1)
        {
            SellTable.RemoveAt(at);
        }
        else
        {
            SellTable[at] = (item, SellTable[at].Count - 1);
        }

        RedrawTable();
    }

    /// <summary>The same for the substitutes of a barter.</summary>
    private static void ReduceOffered(string offer, Item item, bool whole)
    {
        if (!Offered.TryGetValue(offer, out var list))
        {
            return;
        }

        var at = list.FindIndex(o => Il2.Same(o.Item, item));
        if (at < 0)
        {
            return;
        }

        if (whole || list[at].Count <= 1)
        {
            list.RemoveAt(at);
        }
        else
        {
            list[at] = (item, list[at].Count - 1);
        }

        RedrawTable();
    }

    // ---------------------------------------------------------------- the deal

    /// <summary>Takes a number of an item away (a stack in part, or the item): in the inventory or in the stash of the trader, with the controller of the side it lies on.</summary>
    private static async Task<bool> TakeAny(Item item, int count)
    {
        var controller = ControllerFor(item, null);
        if (item.StackObjectsCount > count)
        {
            return await ItemMove.Apply(ItemManipulator.SplitToNowhere(item, count, controller, false), controller, "trade");
        }

        return await ItemMove.Apply(ItemManipulator.Discard(item, controller, false), controller, "trade");
    }

    /// <summary>A new item into the inventory (what the player carries), or into the stash of the trader: the order follows the setting of the table; false when there is no room anywhere.</summary>
    private static async Task<bool> PlaceNew(Player player, Item item)
    {
        if (!_buyToStash && await LocalTrade.Give(player, item))
        {
            return true;
        }

        if (RentStashScreen.CanPutIn && RentStashScreen.Stash.Grid.AddAnywhere(item, EErrorHandlingType.Ignore).Succeeded)
        {
            return true;
        }

        return _buyToStash && await LocalTrade.Give(player, item);
    }

    private static bool RoomForNew(Player player, Item item)
    {
        if (LocalTrade.RoomFor(player, item) != null)
        {
            return true;
        }

        return RentStashScreen.CanPutIn && RentStashScreen.Stash.Grid.FindFreeSpace(item) != null;
    }

    private static async Task Deal()
    {
        InvalidateTraderCache();
        var player = GamePlayerOwner.MyPlayer;
        if (_dealBusy || player == null || _busy)
        {
            return;
        }

        _dealBusy = true;
        try
        {
            // 1. sell: the server books it and says what the trader pays; the items go, the money comes
            if (SellTable.Count > 0)
            {
                // what is in the hands is put away first, with the game's own animation (author 2026-12-11: a sold weapon stayed in the hands and nothing else could be taken out after it)
                foreach (var (item, _) in SellTable.ToList())
                {
                    if (VStash.InHands(item) && !await VStash.ReleaseHands(item))
                    {
                        NotificationGate.Warn(item.ShortName.Localized() + " is still in your hands, it is not sold.");
                        return;
                    }
                }

                var sale = await PostTrader("sell", new JObject
                {
                    ["Trader"] = _traderSel,
                    ["Commit"] = true,
                    ["Items"] = new JArray(SellTable.Select(s => new JObject { ["Tpl"] = s.Item.TemplateId.ToString(), ["Count"] = s.Count, ["Id"] = s.Item.Id }))
                });
                if (!((bool?)sale["Ok"] ?? false))
                {
                    NotificationGate.Warn("The sale did not work: " + ((string)sale["Error"] ?? "no answer"));
                    return;
                }

                var sold = 0;
                foreach (var (item, count) in SellTable.ToList())
                {
                    var template = item.TemplateId.ToString();
                    if (await TakeAny(item, count))
                    {
                        sold++;
                        try
                        {
                            player.QuestController.IncreaseSellToTraderCounter(_traderSel, template, count); // "sell N of X to the trader" counts as in the game's own screen
                        }
                        catch (Exception e)
                        {
                            Plugin.LogError("Virtual stash: counting the sale for the quests: " + e.Message);
                        }
                    }
                }

                var total = (double?)sale["Total"] ?? 0d;
                var currency = (string)sale["Currency"];
                var left = (int)total;
                while (left > 0 && currency != null)
                {
                    var money = ItemTile.FromTpl(currency);
                    if (money == null)
                    {
                        break;
                    }

                    var part = Math.Min(Math.Max(1, money.StackMaxSize), left);
                    money.StackObjectsCount = part;
                    if (!await PlaceNew(player, money))
                    {
                        NotificationGate.Warn("No room for " + left.ToString("N0") + " of the money.");
                        break;
                    }

                    left -= part;
                }

                Plugin.Log("TEST trader: sold " + sold + " of " + SellTable.Count + " item(s) for " + total.ToString("N0") + " - ok.");
                SellTable.Clear();
            }

            // 2. buy: each entry on its own; the server decides whether the payment is enough and gives the goods
            var used = new Dictionary<Item, int>();
            foreach (var entry in Table.ToList())
            {
                var plan = PlanPayment(entry, used);
                if (!entry.Barter && plan.Missing.Count > 0)
                {
                    NotificationGate.Warn("You do not have " + string.Join(", ", plan.Missing) + ".");
                    break;
                }

                var sample = ItemTile.FromTpl(entry.Tpl);
                if (sample != null && !RoomForNew(player, sample))
                {
                    NotificationGate.Warn("There is no room for " + entry.Name + ".");
                    break;
                }

                var reply = await PostTrader("buy", new JObject { ["Trader"] = _traderSel, ["Offer"] = entry.Offer, ["Count"] = entry.Count, ["Paid"] = new JArray(plan.Refs) });
                if (!((bool?)reply["Ok"] ?? false))
                {
                    NotificationGate.Warn("Could not buy " + entry.Name + ": " + ((string)reply["Error"] ?? "no answer"));
                    break;
                }

                var paidOk = true;
                foreach (var (item, count) in plan.Take)
                {
                    paidOk &= await TakeAny(item, count);
                }

                if (!paidOk)
                {
                    Plugin.LogError("Trader: part of the payment for " + entry.Name + " could not be taken out of the inventory.");
                }

                var goods = reply["Goods"] as JArray ?? new JArray();
                var placed = 0;
                if (goods.Count > 0)
                {
                    var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(goods.ToString().ParseJsonTo<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<FlatItem>>(), true);
                    foreach (var (token, _) in WeaponTable.Roots(goods))
                    {
                        if (tree.Items != null && tree.Items.TryGetValue((string)token["_id"], out var root) && root != null && await PlaceNew(player, root))
                        {
                            placed++;
                        }
                    }
                }

                Plugin.Log("TEST trader: bought " + entry.Count + " x " + entry.Name + " (" + placed + " stack(s)/item(s) placed) - ok.");
                Table.Remove(entry);
                Offered.Remove(entry.Offer);
            }

            StatsGuard.Revert();
            await PushGear();
            if (RentStashScreen.Loaded)
            {
                await RentStashScreen.SaveNow();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the deal failed: " + e);
            NotificationGate.Warn("The deal failed, see the log.");
        }
        finally
        {
            _dealBusy = false;
            InvalidateTraderCache(); // stock, buy limits, standing and the levels have changed
            RedrawTable();
            RedrawItems(); // what was bought or sold: only the changed places
        }
    }

    /// <summary>
    /// At a trader: a click on an item of the inventory or of the stash of the trader puts one on the trading table, Ctrl + click the whole stack (author 2026-12-02). It goes to the barter that is picked
    /// (PICK) as a substitute, otherwise it is sold. False when the click is not for the table (not at a trader, an item with things inside).
    /// </summary>
    internal static bool TraderClick(Item item, bool whole)
    {
        if (!(_canvas != null && _tab == ZoneTabIndex && _traderPage == 0 && AtTrader()) || item == null || item.CurrentAddress == null || LocalTrade.HoldsThings(item))
        {
            return false;
        }

        var amount = whole ? Math.Max(1, item.StackObjectsCount) : 1;
        var barter = _barterFor == null ? null : Table.FirstOrDefault(t => t.Barter && t.Offer == _barterFor);
        if (barter != null)
        {
            if (!Offered.TryGetValue(barter.Offer, out var list))
            {
                Offered[barter.Offer] = list = new List<(Item Item, int Count)>();
            }

            var at = list.FindIndex(o => Il2.Same(o.Item, item));
            var now = at >= 0 ? list[at].Count : 0;
            var next = whole ? amount : Math.Min(item.StackObjectsCount, now + 1);
            if (at >= 0)
            {
                list[at] = (item, next);
            }
            else
            {
                list.Add((item, next));
            }
        }
        else
        {
            var at = SellTable.FindIndex(s => Il2.Same(s.Item, item));
            var now = at >= 0 ? SellTable[at].Count : 0;
            var next = whole ? amount : Math.Min(item.StackObjectsCount, now + 1);
            if (at >= 0)
            {
                SellTable[at] = (item, next);
            }
            else
            {
                SellTable.Add((item, next));
            }
        }

        RedrawTable();
        return true;
    }

    /// <summary>The right click menu of an item at a trader: SELL (and the substitute offer for a barter on the table).</summary>
    internal static void TraderMenu(Action<string, Func<Task<bool>>> add, Item item)
    {
        if (!(_canvas != null && _tab == ZoneTabIndex && _traderPage == 0 && AtTrader()) || item == null || item.CurrentAddress == null)
        {
            return;
        }

        if (!LocalTrade.HoldsThings(item) && !SellTable.Any(s => Il2.Same(s.Item, item)))
        {
            add("SELL" + (item.StackObjectsCount > 1 ? "  ALL (" + item.StackObjectsCount + ")" : ""), () => { SellTable.Add((item, item.StackObjectsCount)); RedrawTable(); return Task.FromResult(true); });
            if (item.StackObjectsCount > 1)
            {
                add("SELL ONE", () => { SellTable.Add((item, 1)); RedrawTable(); return Task.FromResult(true); });
            }
        }

        var target = Table.FirstOrDefault(t => t.Barter && (_barterFor == null || t.Offer == _barterFor)) ?? Table.FirstOrDefault(t => t.Barter);
        if (target != null && !LocalTrade.HoldsThings(item))
        {
            add("OFFER FOR  " + target.Name, () =>
            {
                if (!Offered.TryGetValue(target.Offer, out var list))
                {
                    Offered[target.Offer] = list = new List<(Item, int)>();
                }

                list.RemoveAll(o => Il2.Same(o.Item, item));
                list.Add((item, item.StackObjectsCount));
                RedrawTable();
                return Task.FromResult(true);
            });
        }
    }

    // ---------------------------------------------------------------- the quests of the trader

    private static async Task BuildQuests(RectTransform body)
    {
        var column = MessagesPanel.Node(body, "quests");
        MessagesPanel.Flexible(column.gameObject, 1f, 1f);
        MessagesPanel.Vertical(column, 8f, new RectOffset(0, 0, 4, 0));
        MessagesPanel.Text(column, "QUESTS OF " + ZoneService.TraderName(_traderSel).ToUpperInvariant(), 22f, MessagesPanel.Gold, true);
        var list = MessagesPanel.Scroll(column);
        var wait = MessagesPanel.Text(list, "Reading the quests ...", 20f, Dim, false);
        JObject reply;
        try
        {
            reply = JObject.Parse(await CachedPost("/pro/quests/overview", "{}", 30f));
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the quests of the trader: " + e.Message);
            return;
        }

        if (list == null)
        {
            return;
        }

        if (wait != null)
        {
            UnityEngine.Object.Destroy(wait.gameObject);
        }

        QuestOverview.NoteStoryObjectives(reply);
        var mine = (reply["Quests"] as JArray ?? new JArray()).Where(q => (string)q["TraderId"] == _traderSel).ToList();
        MergeGameStatus(mine, GamePlayerOwner.MyPlayer);
        mine = mine.OrderBy(q => (bool?)q["Story"] == true ? 0 : 1).ThenBy(q => (string)q["Status"]).ToList(); // the story chapters first (author 2026-12-12)
        // a quest the server offers whose start conditions are not met yet (a group of quests to finish first) is not to take (author 2026-12-12)
        _availableSeen = new HashSet<string>(mine.Where(q => (string)q["Status"] == "Available" && string.IsNullOrEmpty((string)q["Waits"])).Select(q => (string)q["Id"]));
#if SPT5
        // nothing to take, but the trader's talk deals with a quest of the player right now (the server knows it from the game's talk data): an indirect hint that a talk brings
        // something (author 2026-12-11); without it only the plain line stands
        var talkHas = (reply["TalkTraders"] as JArray)?.Any(t => (string)t == _traderSel) == true;
        // no new quest to take: what the next ones of the trader wait for - loyalty level (standing, money moved), player level (author 2026-12-12)
        var next = (reply["Next"] as JArray)?.FirstOrDefault(n => (string)n["TraderId"] == _traderSel);
        if (_availableSeen.Count == 0 && next != null)
        {
            var count = (int?)next["Count"] ?? 1;
            var waits = MessagesPanel.Text(list, "Next quest" + (count > 1 ? "s (" + count + ")" : "") + " of " + ZoneService.TraderName(_traderSel) + " need: " + (string)next["Text"], 18f, new Color32(240, 190, 90, 255), false);
            waits.enableWordWrapping = true;
            Plugin.Log("TEST trader quests: " + ZoneService.TraderName(_traderSel) + " has no new quest, the next need " + (string)next["Text"] + " - ok.");
        }
        if (_availableSeen.Count == 0 && !talkHas && mine.Count == 0)
        {
            MessagesPanel.Text(list, "No quests of this trader at the moment.", 20f, Dim, false);
            return;
        }

        if (_availableSeen.Count == 0 && talkHas)
        {
            var hint = MessagesPanel.Node(list, "talk hint");
            var hintLayout = MessagesPanel.Horizontal(hint, 12f);
            hintLayout.childAlignment = TextAnchor.MiddleLeft;
            var hintText = MessagesPanel.Text(hint, (mine.Count == 0 ? "No quests of this trader at the moment." : "No new quest to take at the moment.") + " Talk to " + ZoneService.TraderName(_traderSel) + " - maybe there is something for you.", 18f, Dim, false);
            MessagesPanel.Flexible(hintText.gameObject, 1f, 0f);
            var talkTo = _traderSel;
            MessagesPanel.Button(hint, "TALK", () => { _traderPage = 4; Redraw(); }, true, 120f, false);
        }

        if (mine.Count == 0)
        {
            return;
        }
#else
        if (mine.Count == 0)
        {
            MessagesPanel.Text(list, "No quests of this trader at the moment.", 20f, Dim, false);
            return;
        }
#endif

        var player = GamePlayerOwner.MyPlayer;
        foreach (var quest in mine)
        {
            var id = (string)quest["Id"];
            var status = (string)quest["Status"];
            var row = MessagesPanel.Node(list, "quest");
            row.gameObject.AddComponent<Image>().color = new Color32(38, 37, 32, 255);
            var rowSize = row.gameObject.AddComponent<LayoutElement>();
            rowSize.minHeight = rowSize.preferredHeight = 64f;
            var layout = MessagesPanel.Horizontal(row, 12f);
            layout.padding = new RectOffset(12, 12, 6, 6);
            layout.childAlignment = TextAnchor.MiddleLeft;
            var texts = MessagesPanel.Node(row, "texts");
            MessagesPanel.Vertical(texts, 2f, new RectOffset(0, 0, 0, 0));
            MessagesPanel.Flexible(texts.gameObject, 1f, 0f);
            var name = (id + " name").Localized();
            // as in Quests by map: progress in percent, greenish when it can be handed in, TRACK (author 2026-12-05)
            var tracked = (bool?)quest["Tracked"] ?? true;
            var (percent, ready) = status == "Available" ? (-1, false) : QuestOverview.Progress(id);
            if (ready || (bool?)quest["Ready"] == true)
            {
                row.gameObject.GetComponent<Image>().color = new Color32(45, 78, 42, 255);
            }

            var title = MessagesPanel.Text(texts, (string.IsNullOrEmpty(name) || name == id + " name" ? (string)quest["Name"] : name) + (percent < 0 ? "" : "   " + percent + " %") + (tracked ? "" : "   (not tracked)"), 18f, MessagesPanel.Ink, true);
            title.enableWordWrapping = false;
            title.overflowMode = TextOverflowModes.Ellipsis;
            var maps = (quest["Maps"] as JArray)?.Select(m => (string)m).ToList() ?? new List<string>();
            var consequences = QuestOverview.Consequences(quest);
            if (consequences.Length > 0)
            {
                // what it does to other quests, e.g. the same item wanted by several traders (author 2026-12-12)
                rowSize.minHeight = rowSize.preferredHeight = 84f;
            }

            var waitsFor = status == "Available" ? (string)quest["Waits"] ?? "" : "";
            MessagesPanel.Text(texts, ((bool?)quest["Story"] == true ? "MAIN STORY   " : "") + (status == "Available" ? (waitsFor.Length > 0 ? "needs " + waitsFor : "can be accepted") : "in progress") + (((int?)quest["MinLevel"] ?? 0) > 1 ? "   level " + (int?)quest["MinLevel"] : "") + (maps.Count > 0 ? "   " + string.Join(", ", maps.Select(QuestOverview.MapName).Distinct()) : ""), 14f, Dim, false);
            if (consequences.Length > 0)
            {
                var warn = MessagesPanel.Text(texts, consequences, 14f, new Color32(240, 150, 60, 255), false);
                warn.enableWordWrapping = false;
                warn.overflowMode = TextOverflowModes.Ellipsis;
            }

            var gameQuest = status == "Available" ? null : player?.QuestController?.Quests?.FirstOrDefault(q => q.Id == id);
            // you carry or have in the stash what an objective wants handed over: a hint on the bar, READ shows TURN IN (author 2026-12-12)
            var canTurnIn = TurnInReady(player, gameQuest);
            if (canTurnIn > 0)
            {
                var turnIn = MessagesPanel.Text(texts, "You can turn in now: " + canTurnIn + " objective(s) - open it", 14f, new Color32(120, 220, 110, 255), false);
                turnIn.enableWordWrapping = false;
                rowSize.minHeight = rowSize.preferredHeight = rowSize.preferredHeight + 18f;
                Plugin.Log("TEST trader quests: " + id + " can be turned in now (" + canTurnIn + " objective(s)) - ok.");
            }

            // a click on the bar opens or closes the quest as READ does (author 2026-12-12); the buttons keep their own clicks
            var rowOpen = _questOpen == id;
            row.gameObject.AddComponent<VStashOfferClick>().Run = () => { _questOpen = rowOpen ? null : id; Redraw(); };

            if (status == "Available" && waitsFor.Length == 0)
            {
                MessagesPanel.Button(row, "ACCEPT", () => AcceptQuest(player, id), true, 150f, false);
            }

            if (gameQuest != null && gameQuest.QuestStatus == EFT.Quests.EQuestStatus.AvailableForFinish)
            {
                MessagesPanel.Button(row, "COMPLETE", () => FinishQuestNow(player, gameQuest), true, 150f, true);
            }

            if (status != "Available")
            {
                MessagesPanel.Button(row, tracked ? "UNTRACK" : "TRACK", async () =>
                {
                    await QuestTrack.Toggle(id, !tracked);
                    InvalidateTraderCache();
                    Redraw();
                }, true, 140f, false);
            }

            // a click on the quest opens its content: the text, the objectives and the rewards
            var open = _questOpen == id;
            MessagesPanel.Button(row, open ? "CLOSE" : "READ", () => { _questOpen = open ? null : id; Redraw(); }, true, 110f, open);
            if (open)
            {
                QuestDetail(list, player, id);
            }
        }
    }

    private static string _questOpen;

    /// <summary>How many objectives of a started quest can be handed over now with what you have (the game's own search, as TURN IN in the quest).</summary>
    private static int TurnInReady(Player player, EFT.Quests.Quest quest)
    {
        if (player == null || quest == null || quest.QuestStatus != EFT.Quests.EQuestStatus.Started)
        {
            return 0;
        }

        var count = 0;
        try
        {
            foreach (var condition in quest.NecessaryConditions)
            {
                if (condition is EFT.Quests.ConditionItem handover && condition is EFT.Quests.IConditionHandoverItem && !quest.IsConditionDone(condition))
                {
                    var fitting = EFT.Quests.ConditionalController<EFT.Quests.Quest>.GetItemsForCondition(player.Profile.Inventory, handover, (EFT.InventoryLogic.EPlayerItems)15);
                    if (fitting != null && fitting.Length > 0)
                    {
                        count++;
                    }
                }
            }
        }
        catch (Exception)
        {
            // not known: no hint
        }

        return count;
    }
    private static HashSet<string> _availableSeen = new HashSet<string>();

    private static string TraderOfQuest(EFT.Quests.Quest quest)
    {
        var template = quest?.Template;
        if (template == null)
        {
            return null;
        }

        var type = template.GetType();
        var member = (object)type.GetField("TraderId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase) ?? type.GetProperty("TraderId", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.IgnoreCase);
        return (member as FieldInfo)?.GetValue(template)?.ToString() ?? (member as PropertyInfo)?.GetValue(template)?.ToString();
    }

    /// <summary>The server only learns a quest's new state when the profile is saved: what the game knows now (finished, started, newly available) wins over the server's list.</summary>
    private static void MergeGameStatus(List<JToken> mine, Player player)
    {
        try
        {
            var game = player?.QuestController?.Quests;
            if (game == null)
            {
                return;
            }

            foreach (var q in mine.ToList())
            {
                var gq = game.FirstOrDefault(x => x.Id == (string)q["Id"]);
                if (gq == null)
                {
                    continue;
                }

                var s = gq.QuestStatus;
                if (s == EFT.Quests.EQuestStatus.Started || s == EFT.Quests.EQuestStatus.AvailableForFinish)
                {
                    q["Status"] = "Active";
                }
                else if (s == EFT.Quests.EQuestStatus.Success || s == EFT.Quests.EQuestStatus.Fail || s == EFT.Quests.EQuestStatus.MarkedAsFailed || s == EFT.Quests.EQuestStatus.Expired)
                {
                    mine.Remove(q);
                }
            }

            foreach (var gq in game)
            {
                if (gq.QuestStatus == EFT.Quests.EQuestStatus.AvailableForStart && TraderOfQuest(gq) == _traderSel && !mine.Any(q => (string)q["Id"] == gq.Id))
                {
                    mine.Add(new JObject { ["Id"] = gq.Id, ["Name"] = gq.Template?.Name ?? gq.Id, ["TraderId"] = _traderSel, ["Status"] = "Available", ["MinLevel"] = 0, ["Maps"] = new JArray() });
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: merging the quest states: " + e.Message);
        }
    }

    /// <summary>After a quest is completed: looks which quests of the trader the game now has available and says how many new ones there are.</summary>
    private static async Task AnnounceNewQuests()
    {
        try
        {
            var before = _availableSeen ?? new HashSet<string>();
            await Task.Delay(800);
            await LoadNewQuests(GamePlayerOwner.MyPlayer);
            var fresh = (GamePlayerOwner.MyPlayer?.QuestController?.Quests ?? Enumerable.Empty<EFT.Quests.Quest>()).Where(q => q.QuestStatus == EFT.Quests.EQuestStatus.AvailableForStart && TraderOfQuest(q) == _traderSel && !before.Contains(q.Id)).ToList();
            Plugin.Log("TEST trader: after the quest " + fresh.Count + " new quest(s) available - ok.");
            if (fresh.Count > 0)
            {
                NotificationGate.Message(fresh.Count == 1 ? "1 new quest is available." : fresh.Count + " new quests are available.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: checking for new quests: " + e.Message);
        }
    }

    /// <summary>
    /// Quests the server has opened since the raid began (a follow-up after a hand-in here) are unknown to the running game: their templates are fetched and added to its quest book, the way
    /// the game does it when a profile change brings new quests (author 2026-12-05: "the quest is not known to the game yet").
    /// </summary>
    private static async Task LoadNewQuests(Player player)
    {
        try
        {
            var session = SPTushonka.Reflection.Utils.ClientAppUtils.GetClientApp()?.Session;
            var book = player?.QuestController?.Quests;
            if (session == null || book == null)
            {
                return;
            }

            var known = new HashSet<string>(book.Select(q => q.Id));
            var missing = (await session.RequestQuestsTemplates(true)).Where(t => !known.Contains(t.Id)).ToArray();
            if (missing.Length > 0)
            {
                book.AddTemplates(Il2.ToList(missing));
                Plugin.Log("TEST trader: " + missing.Length + " quest(s) new to the running game added to its quest book - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: loading new quests: " + e);
        }
    }

    private static readonly HashSet<string> _findTold = new HashSet<string>();

    /// <summary>How many an objective asks for and how far it is: "   3 / 10" (nothing when the objective has no number).</summary>
    private static string ObjectiveCount(EFT.Quests.Quest quest, EFT.Quests.Condition condition)
    {
        try
        {
            var member = (object)condition.GetType().GetField("value") ?? condition.GetType().GetProperty("value");
            double total = 0;
            if (member is FieldInfo field)
            {
                total = Convert.ToDouble(field.GetValue(condition));
            }
            else if (member is PropertyInfo property)
            {
                total = Convert.ToDouble(property.GetValue(condition));
            }

            if (total <= 0)
            {
                return "";
            }

            // an objective that is done stays done (author 2026-12-05: found items that lie in the mod's stash now showed as 0 / 2, the game counts what you carry)
            var listed = quest.CompletedConditions.Contains(condition); // the saved list; IsConditionDone looks at what is carried now
            if (condition is EFT.Quests.ConditionFindItem && _findTold.Add(condition.id.ToString()))
            {
                Plugin.Log("TEST quest find objective: " + quest.Template?.Name + " " + condition.id + ": in the done list " + listed + ", done by the game " + quest.IsConditionDone(condition)
                           + ", counter " + (quest.ProgressCheckers.TryGetValue(condition, out var seen) ? seen.CurrentValue : -1) + " of " + total + ", " + quest.CompletedConditions._backendData.Count + " entries in the done list.");
            }

            if (listed || quest.IsConditionDone(condition))
            {
                return "   <color=#4CD964>done  " + total.ToString("0.##") + " / " + total.ToString("0.##") + "</color>";
            }

            double current = 0;
            if (quest.ProgressCheckers != null && quest.ProgressCheckers.TryGetValue(condition, out var checker) && checker != null)
            {
                current = checker.CurrentValue;
            }

            return "   " + Math.Min(current, total).ToString("0.##") + " / " + total.ToString("0.##");
        }
        catch (Exception)
        {
            return "";
        }
    }

    /// <summary>The content of a quest as the game has it: the description text, the objectives and the rewards.</summary>
    /// <summary>The content of a quest for a window that only reads (Quests by map): the text, the objectives with their counts and the rewards; no hand-in button.</summary>
    internal static void BuildQuestDetail(RectTransform list, string questId) => QuestDetail(list, GamePlayerOwner.MyPlayer, questId, false);

    private static void QuestDetail(RectTransform list, Player player, string questId, bool actions = true)
    {
        var box = MessagesPanel.Node(list, "quest detail");
        box.gameObject.AddComponent<Image>().color = new Color32(30, 29, 26, 255);
        MessagesPanel.Vertical(box, 6f, new RectOffset(18, 18, 12, 14));
        try
        {
            var quest = player?.QuestController?.Quests?.FirstOrDefault(q => q.Id == questId);
            if (quest == null)
            {
                // no character (the main menu) or a quest the game has not made yet: at least the text of the quest
                var plain = (questId + " description").Localized();
                if (!string.IsNullOrWhiteSpace(plain) && plain != questId + " description")
                {
                    MessagesPanel.Text(box, plain, 17f, MessagesPanel.Ink, false).enableWordWrapping = true;
                }

                MessagesPanel.Text(box, "The objectives and rewards are shown once you are in the world.", 16f, Dim, false);
                return;
            }

            var description = quest.Description;
            if (!string.IsNullOrWhiteSpace(description))
            {
                var text = MessagesPanel.Text(box, description, 17f, MessagesPanel.Ink, false);
                text.enableWordWrapping = true;
            }

            MessagesPanel.Text(box, "OBJECTIVES", 18f, MessagesPanel.Gold, true);
            var any = false;
            foreach (var condition in quest.NecessaryConditions)
            {
                // an objective of a story chapter "finish step X" has no text in the game: what the step asks stands instead of its id (author 2026-12-12)
                var described = QuestOverview.StoryObjective(condition.id) ?? condition.FormattedDescription;
                var line = MessagesPanel.Text(box, "-  " + described + ObjectiveCount(quest, condition), 16f, MessagesPanel.Ink, false);
                line.enableWordWrapping = true;
                line.richText = true; // the green "done" (the text helper makes plain labels)
                any = true;
                if (condition is EFT.Quests.ConditionHandoverItem wanted && quest.QuestStatus == EFT.Quests.EQuestStatus.Started && !quest.IsConditionDone(condition) && wanted.target.Length > 0)
                {
                    var stock = wanted.target[0];
                    var have = MessagesPanel.Text(box, "    " + QuestStock.Line(stock) + (QuestStock.Has(stock) ? "   <color=#B866FF>enough</color>" : ""), 15f, MessagesPanel.Dim, false);
                    have.richText = true;
                }

                var gear = quest.QuestStatus == EFT.Quests.EQuestStatus.Started && !quest.IsConditionDone(condition) ? QuestGear.Status(player, condition) : null;
                if (gear != null)
                {
                    var status = MessagesPanel.Text(box, gear, 15f, MessagesPanel.Dim, false); // what of the demanded gear is on (author 2026-12-05)
                    status.enableWordWrapping = true;
                    status.richText = true;
                }
                // also the built weapons (Gunsmith): their objective hands items over too but is a kind of its own (author 2026-12-05)
                if (actions && condition is EFT.Quests.ConditionItem handover && condition is EFT.Quests.IConditionHandoverItem && quest.QuestStatus == EFT.Quests.EQuestStatus.Started && !quest.IsConditionDone(condition))
                {
                    var fitting = EFT.Quests.ConditionalController<EFT.Quests.Quest>.GetItemsForCondition(player.Profile.Inventory, handover, (EFT.InventoryLogic.EPlayerItems)15);
                    if (fitting != null && fitting.Length > 0)
                    {
                        var shown = quest;
                        MessagesPanel.Button(box, "TURN IN  (" + fitting.Length + " fitting)", () => TurnIn(player, shown, handover), true, 260f, false);
                    }
                }
            }

            if (!any)
            {
                MessagesPanel.Text(box, "none listed", 16f, Dim, false);
            }

            MessagesPanel.Text(box, "REWARDS", 18f, MessagesPanel.Gold, true);
            var rewards = new List<string>();
            if (quest.Rewards != null && quest.Rewards.TryGetValue(EFT.Quests.EQuestStatus.Success, out var success) && success != null)
            {
                foreach (var reward in success)
                {
                    var kind = reward.type.ToString();
                    if (kind == "Experience")
                    {
                        rewards.Add("+" + reward.value.ToString("N0") + " experience");
                    }
                    else if (kind == "TraderStanding")
                    {
                        var standingTrader = !string.IsNullOrEmpty(reward.traderId) ? reward.traderId : !string.IsNullOrEmpty(reward.target) ? reward.target : _traderSel;
                        rewards.Add("standing " + (reward.value >= 0 ? "+" : "") + reward.value.ToString("0.##") + " with " + ZoneService.TraderName(standingTrader));
                    }
                    else if (kind == "Item")
                    {
                        // SPT 5.0: the items are Il2Cpp objects, Newtonsoft loops on them (MongoID refers to itself): read typed
                        var root = reward.items != null && reward.items.Length > 0 ? reward.items[0] : null;
                        var tpl = root?._tpl.ToString();
                        var upd = root?.upd?.JToken?.ToString();
                        var count = upd != null && JObject.Parse(upd)["StackObjectsCount"] is JToken stack && (int?)stack > 0 ? (int)stack : 1;
                        rewards.Add(count + " x " + (tpl != null ? ItemTile.FromTpl(tpl)?.Name.Localized() ?? tpl : "item"));
                    }
                    else if (kind == "Skill")
                    {
                        rewards.Add("skill " + reward.target + " +" + reward.value.ToString("0.##"));
                    }
                    else if (kind == "TraderUnlock")
                    {
                        rewards.Add("unlocks the trader " + ZoneService.TraderName(reward.target));
                    }
                    else if (kind == "AssortmentUnlock")
                    {
                        rewards.Add("unlocks an offer of " + ZoneService.TraderName(reward.traderId));
                    }
                    else
                    {
                        rewards.Add(kind);
                    }
                }
            }

            if (rewards.Count == 0)
            {
                MessagesPanel.Text(box, "none listed", 16f, Dim, false);
            }

            foreach (var line in rewards)
            {
                MessagesPanel.Text(box, "-  " + line, 16f, MessagesPanel.Gold, false);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the content of the quest " + questId + ": " + e.Message);
            MessagesPanel.Text(box, "The content could not be read, see the log.", 17f, Dim, false);
        }
    }

    /// <summary>Hands in the items of an objective like the game's own button: quest items and money at once, everything else through the game's selection window.</summary>
    private static async void TurnIn(Player player, EFT.Quests.Quest quest, EFT.Quests.ConditionItem condition)
    {
        InvalidateTraderCache();
        try
        {
            var items = EFT.Quests.ConditionalController<EFT.Quests.Quest>.GetItemsForCondition(player.Profile.Inventory, condition, (EFT.InventoryLogic.EPlayerItems)15);
            if (items == null || items.Length == 0)
            {
                NotificationGate.Warn("Nothing fitting to hand in.");
                return;
            }

            if (!items.All(i => i.QuestItem || CurrencyUtil.IsCurrencyId(i.TemplateId)))
            {
                // own dialog (author 2026-12-11: on 5.0 the Accept button of the game's selection window never became active): the fitting items are picked up to the number still needed
                double current = 0;
                if (quest.ProgressCheckers != null && quest.ProgressCheckers.TryGetValue(condition, out var checker) && checker != null)
                {
                    current = checker.CurrentValue;
                }

                var needed = Math.Max(1, (int)Math.Ceiling(Convert.ToDouble(condition.value) - current));
                ShowHandIn(player, quest, condition, items.ToList(), needed);
                return;
            }

            if (items != null && items.Length > 0)
            {
                // 5.0: the last argument is "simulate" (true only tried it, the items stayed and nothing counted, author 2026-12-11)
                var given = player.QuestController.HandoverItem(quest, condition, Il2.ToList(items.Select(i => new EFT.InventoryLogic.ItemsCount(i, i.StackObjectsCount, 0))).Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<EFT.InventoryLogic.ItemsCount>>(), false);
                if (given.Failed)
                {
                    Plugin.LogError("Virtual stash: the game refused the hand-in: " + given.Error);
                    NotificationGate.Warn("The hand-in did not work: " + given.Error);
                    return;
                }

                Plugin.Log("TEST trader: quest " + quest.Id + " handed in " + items.Length + " item(s) from the trader tab - ok.");
            }

            Redraw();
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: handing in for the quest: " + e.Message);
            NotificationGate.Warn("The hand-in did not work, see the log.");
        }
    }

    // the own hand-in dialog (author 2026-12-11): the player picks the items himself; AUTO picks the most used ones first
    private static readonly List<string> HandInPicked = new List<string>();

    /// <summary>How full an item is (0 = used up .. 1 = full): resource, durability, uses, the stack - what is least full is handed in first by AUTO.</summary>
    private static float Fullness(EFT.InventoryLogic.Item item)
    {
        try
        {
            var fill = VStash.FillOf(item);
            if (fill.HasValue)
            {
                return fill.Value.Relative;
            }

            if (item.StackMaxSize > 1)
            {
                return (float)item.StackObjectsCount / item.StackMaxSize;
            }
        }
        catch (Exception)
        {
            // counts as full
        }

        return 1f;
    }

    /// <summary>The picked items in the order they were picked, each with what it gives towards the number needed.</summary>
    private static List<(EFT.InventoryLogic.Item Item, int Count)> HandInPlan(List<EFT.InventoryLogic.Item> items, int needed)
    {
        var plan = new List<(EFT.InventoryLogic.Item, int)>();
        var left = needed;
        foreach (var id in HandInPicked)
        {
            var item = items.FirstOrDefault(i => i.Id.ToString() == id);
            if (item == null || left <= 0)
            {
                continue;
            }

            var take = Math.Min(Math.Max(1, item.StackObjectsCount), left);
            plan.Add((item, take));
            left -= take;
        }

        return plan;
    }

#if SPT5
    /// <summary>END of the talk page: back to the quests of the trader (a quest the talk gave stands there now).</summary>
    internal static void TalkEnded()
    {
        _traderPage = 1;
        Redraw();
    }
#endif

    private static void ShowHandIn(Player player, EFT.Quests.Quest quest, EFT.Quests.ConditionItem condition, List<EFT.InventoryLogic.Item> items, int needed)
    {
        HandInPicked.Clear();
        var title = "Hand in for " + (quest.Template?.Name?.Localized() ?? quest.Id);
        // the same item wanted by several traders: handing it in here fails the others (author 2026-12-12)
        if (QuestOverview.ConsequencesById.TryGetValue(quest.Id, out var consequences) && consequences.Length > 0)
        {
            title += "   " + consequences;
            NotificationGate.Warn(consequences.Replace("(!) ", ""));
            Plugin.Log("TEST trader: hand-in window of " + quest.Id + " warns: " + consequences + " - ok.");
        }

        List<MessagesPanel.Group> Build()
        {
            var plan = HandInPlan(items, needed);
            var have = plan.Sum(p => p.Count);
            // a grid of pictures (author 2026-12-11: no list), a click picks or puts back; what the objective still needs and what is picked stands in the heading
            // drawn like a stash (author 2026-12-11: the tiles were far too big): each item in its own cells, the name on hover, the corner shows the count or the fill
            var group = new MessagesPanel.Group { Key = "handin", ItemGrid = true, Name = title + "   -   needed " + needed + ", picked " + have + (have >= needed ? "  (ready)" : "") };
            foreach (var item in items.OrderBy(Fullness))
            {
                var id = item.Id.ToString();
                var inPlan = plan.FirstOrDefault(p => p.Item.Id.ToString() == id);
                var picked = HandInPicked.Contains(id);
                var fill = VStash.FillOf(item);
                group.Rows.Add(new MessagesPanel.Row
                {
                    Item = item,
                    Label = item.ShortName.Localized() + (item.StackObjectsCount > 1 ? " x" + item.StackObjectsCount : "") + (fill.HasValue ? "  " + fill.Value.Text : "") + (item.MarkedAsSpawnedInSession ? "  FiR" : "")
                            + (picked ? "\nPICKED" + (inPlan.Item != null && inPlan.Count < item.StackObjectsCount ? " " + inPlan.Count + " of it" : "") : ""),
                    Note = (picked && inPlan.Item != null && inPlan.Count < item.StackObjectsCount ? inPlan.Count + "/" : "") + (item.StackObjectsCount > 1 ? item.StackObjectsCount.ToString() : fill.HasValue ? fill.Value.Text : ""),
                    Back = picked ? new Color32(90, 160, 90, 150) : (Color?)null,
                    Verb = picked ? "REMOVE" : "PICK",
                    NoBulk = true,
                    Good = picked,
                    Act = () =>
                    {
                        if (!HandInPicked.Remove(id))
                        {
                            HandInPicked.Add(id);
                        }

                        return System.Threading.Tasks.Task.FromResult(true);
                    }
                });
            }

            return new List<MessagesPanel.Group> { group };
        }

        System.Threading.Tasks.Task<bool> Auto()
        {
            HandInPicked.Clear();
            var left = needed;
            foreach (var item in items.OrderBy(Fullness))
            {
                if (left <= 0)
                {
                    break;
                }

                HandInPicked.Add(item.Id.ToString());
                left -= Math.Max(1, item.StackObjectsCount);
            }

            return System.Threading.Tasks.Task.FromResult(true);
        }

        System.Threading.Tasks.Task<bool> HandIn()
        {
            var plan = HandInPlan(items, needed);
            if (plan.Count == 0)
            {
                NotificationGate.Warn("Nothing picked.");
                return System.Threading.Tasks.Task.FromResult(false);
            }

            try
            {
                var have = plan.Sum(p => p.Count);
                // 5.0: the last argument is "simulate" (true only tried it, the items stayed and nothing counted, author 2026-12-11)
                var given = player.QuestController.HandoverItem(quest, condition, Il2.ToList(plan.Select(p => new EFT.InventoryLogic.ItemsCount(p.Item, p.Count, 0))).Cast<Il2CppSystem.Collections.Generic.IReadOnlyCollection<EFT.InventoryLogic.ItemsCount>>(), false);
                if (given.Failed)
                {
                    Plugin.LogError("Virtual stash: the game refused the hand-in: " + given.Error);
                    NotificationGate.Warn("The hand-in did not work: " + given.Error);
                    return System.Threading.Tasks.Task.FromResult(false);
                }

                Plugin.Log("TEST trader: quest " + quest.Id + " handed in " + have + " of " + needed + " with the own dialog (" + plan.Count + " item(s) picked) - ok.");
                if (Plugin.IsInRaid())
                {
                    // in a raid only the game's copy counts it: the server is told at once (quest list, NEEDS, trader tab; author 2026-12-12: First in Line)
                    var body = Newtonsoft.Json.JsonConvert.SerializeObject(new { QuestId = quest.Id.ToString(), ConditionId = condition.id.ToString(), Count = have, Needed = (int)condition.value });
                    _ = ProServer.Ask("/pro/quest/handed", body);
                }

                NotificationGate.Message("Handed in: " + have + " item(s).");
                MessagesPanel.Close();
                InvalidateTraderCache();
                Redraw();
                return System.Threading.Tasks.Task.FromResult(true);
            }
            catch (Exception e)
            {
                Plugin.LogError("Virtual stash: handing in with the own dialog: " + e.Message);
                NotificationGate.Warn("The hand-in did not work, see the log.");
                return System.Threading.Tasks.Task.FromResult(false);
            }
        }

        MessagesPanel.Open("HAND IN", "HAND IN", "PICK", Build(), () => System.Threading.Tasks.Task.FromResult(Build()), false, "AUTO", Auto, true, "HAND IN", HandIn);
    }

    /// <summary>Completes a quest whose objectives are all done (the mod's patch of FinishQuest then sends the reward items).</summary>
    private static async void FinishQuestNow(Player player, EFT.Quests.Quest quest)
    {
        InvalidateTraderCache();
        try
        {
            var result = await player.QuestController.FinishQuest(quest, true);
            if (result.Failed)
            {
                NotificationGate.Warn("The quest could not be completed.");
                return;
            }

            Plugin.Log("TEST trader: quest " + quest.Id + " completed from the trader tab - ok.");
            NotificationGate.Message("Quest completed.");
            await AnnounceNewQuests();
            Redraw();
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: completing the quest: " + e.Message);
            NotificationGate.Warn("The quest could not be completed, see the log.");
        }
    }

    /// <summary>Accepts a quest with the game's own quest controller (the mod's patch of AcceptQuest then asks the server for the starting items).</summary>
    private static async void AcceptQuest(Player player, string questId)
    {
        InvalidateTraderCache();
        try
        {
            var controller = player?.Profile != null ? player.QuestController : null;
            if (controller?.Quests != null && controller.Quests.All(q => q.Id != questId))
            {
                await LoadNewQuests(player);
            }

            var quest = controller?.Quests?.FirstOrDefault(q => q.Id == questId);
            if (controller == null || quest == null)
            {
                NotificationGate.Warn("The quest is not known to the game yet.");
                return;
            }

            // the server opened it (its earlier quest was handed in during this raid), the game's copy of the profile still has it locked (2026-12-12: "Incorrect quest status ... Locked"):
            // the tab offers only what the server lists as available, so the game's copy is brought up to it
            if (quest.QuestStatus == EFT.Quests.EQuestStatus.Locked)
            {
                quest.SetStatus(EFT.Quests.EQuestStatus.AvailableForStart, false, true);
                Plugin.Log("TEST trader: quest " + questId + " was locked in the game's copy, opened as the server has it - ok.");
            }

            var method = controller.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public).FirstOrDefault(m => m.Name == "AcceptQuest" && m.GetParameters().Length >= 1);
            if (method == null)
            {
                NotificationGate.Warn("The quest cannot be accepted from here.");
                return;
            }

            // SPT 5.0: the second parameter is "simulate" (the old game had "run the network transaction"): true would only play it through and the quest stayed unaccepted
            var parameters = method.GetParameters().Select((p, i) => i == 0 ? (object)quest : p.ParameterType == typeof(bool) ? !string.Equals(p.Name, "simulate", StringComparison.OrdinalIgnoreCase) : p.HasDefaultValue ? p.DefaultValue : null).ToArray();
            var answer = method.Invoke(controller, parameters);
            Plugin.Log("Trader tab: AcceptQuest(" + string.Join(", ", method.GetParameters().Select((p, i) => p.Name + "=" + (parameters[i] ?? "null"))) + ") called for " + questId + ".");
            if (answer is Il2CppSystem.Threading.Tasks.Task<Diz.LanguageExtensions.OperationResult<EFT.InventoryLogic.QuestAcceptResult>> task)
            {
                Il2.Then(task, result =>
                {
                    if (result.Failed)
                    {
                        Plugin.LogError("Trader tab: the game refused the quest " + questId + ": " + result.Error);
                        NotificationGate.Warn("The game did not accept the quest.");
                    }
                    else
                    {
                        Plugin.Log("TEST trader: quest " + questId + " accepted from the trader tab - ok.");
                        NotificationGate.Message("Quest accepted.");
                    }

                    Redraw();
                });
                return;
            }

            Plugin.Log("TEST trader: quest " + questId + " accepted from the trader tab - ok.");
            NotificationGate.Message("Quest accepted.");
            Redraw();
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: accepting the quest: " + e.Message);
            NotificationGate.Warn("The quest could not be accepted, see the log.");
        }
    }
}

public static partial class VStash
{
    private static string _toolSel;

    /// <summary>
    /// The tab REWORK (author 2026-12-02): everything of the old menus that is not a tab of its own yet - the lists of the old pocket menu (it lived in a tab of the game's inventory, which this window replaced) and the services of a trader: the entries on the left, the chosen window inside the tab on the right. The world map, the messages
    /// and the mod settings are tabs of their own and are left out.
    /// </summary>
    private static void ToolsTab(RectTransform column)
    {
        var body = MessagesPanel.Node(column, "tools body");
        MessagesPanel.Horizontal(body, 18f);
        body.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        body.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = true;
        MessagesPanel.Flexible(body.gameObject, 1f, 1f);
        List<PocketMenu.Entry> entries;
        try
        {
            // the services of a trader are not here: they have their own button SERVICES in the TRADER tab (author 2026-12-02)
            entries = PocketMenu.Entries().Where(e => e.Label != "World map" && e.Label != "Messages" && e.Label != "Mod settings" && !QuestLabels.Contains(e.Label)).ToList();
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the rework tab: " + e.Message);
            return;
        }

        EntriesPage(body, entries, _toolSel, label => _toolSel = label);
    }

    /// <summary>The entries that are about quests: they have a tab of their own (author 2026-12-03).</summary>
    private static readonly string[] QuestLabels = { "Quests by map", "Quests by person", "Black board", "Gunsmith Helper" };

    private static string _questSel;

    /// <summary>The tab QUESTS: everything around the quests in one place, the list on the left and the window of the chosen entry inside the tab on the right.</summary>
    private static void QuestsTab(RectTransform column)
    {
        QuestMarkers.CheckDone(); // the markers of objectives done in this raid go when the quests are looked at
        var body = MessagesPanel.Node(column, "quests body");
        MessagesPanel.Horizontal(body, 18f);
        body.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        body.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = true;
        MessagesPanel.Flexible(body.gameObject, 1f, 1f);
        List<PocketMenu.Entry> entries;
        try
        {
            entries = PocketMenu.Entries().Where(e => QuestLabels.Contains(e.Label)).ToList();
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the quests tab: " + e.Message);
            return;
        }

        if (_questSel == null)
        {
            _questSel = "Quests by map";
        }

        // what has been picked up for a quest lies in the game's own place for it, which no bag shows (author 2026-12-05)
        entries.Add(new PocketMenu.Entry { Label = QuestItemsLabel, Open = () => Task.CompletedTask });
        EntriesPage(body, entries, _questSel, label => _questSel = label);
    }

    private const string QuestItemsLabel = "Quest items";

    private static void QuestItemsPage(RectTransform body)
    {
        var column = MessagesPanel.Node(body, "quest items");
        MessagesPanel.Flexible(column.gameObject, 1f, 1f);
        MessagesPanel.Vertical(column, 8f, new RectOffset(0, 0, 4, 0));
        var profile = GamePlayerOwner.MyPlayer?.Profile ?? StashScreen.CurrentProfile;
        var grids = profile?.Inventory?.QuestRaidItems?.Grids;
        var count = grids?.Sum(g => g.Items.Count()) ?? 0;
        MessagesPanel.Text(column, "QUEST ITEMS (" + count + ")", 22f, MessagesPanel.Gold, true);
        if (count == 0)
        {
            MessagesPanel.Text(column, "Nothing picked up for a quest.", 20f, Dim, false);
            return;
        }

        var content = MessagesPanel.Scroll(column);
        foreach (var grid in grids.Where(g => g.Items.Any()))
        {
            // only as many rows as are used
            var rows = grid.Items.Max(i => grid.GetItemLocation(i).y + Math.Max(i.CalculateCellSize().X, i.CalculateCellSize().Y));
            var field = GridBlock(content, grid.GridWidth, Math.Min(grid.GridHeight, Math.Max(2, rows)), grid, null);
            foreach (var item in grid.Items.ToList())
            {
                try
                {
                    Draw(field, item);
                }
                catch (Exception e)
                {
                    Plugin.LogError("Virtual stash: quest item " + item.TemplateId + " not drawn: " + e.Message);
                }
            }
        }
    }

    private static string _serviceSel;

    /// <summary>What the bar of the trader's stash had (author 2026-12-02): fast travel, the delivery of items to the hideout, the repair shop and repair all.</summary>
    private static List<PocketMenu.Entry> TraderServices()
    {
        var list = new List<PocketMenu.Entry>();
        var trader = _traderSel;
        if (Plugin.FastTravelEnabled)
        {
            list.Add(new PocketMenu.Entry { Label = "Fast travel", Open = () => { FastTravel.Open(); return Task.CompletedTask; } });
        }

        if (Plugin.DeliveryEnabled)
        {
            list.Add(new PocketMenu.Entry { Label = "Deliver from inventory", Open = () => { Delivery.Open(trader, false); return Task.CompletedTask; } });
            list.Add(new PocketMenu.Entry { Label = "Deliver from trader stash", Open = () => { Delivery.Open(trader, true); return Task.CompletedTask; } });
        }

        list.Add(new PocketMenu.Entry { Label = "Repair shop", Open = () => { RepairStation.Open(true); return Task.CompletedTask; } });
        list.Add(new PocketMenu.Entry { Label = "Repair all", Direct = () => _ = RepairAllNow() });
        return list;
    }

    /// <summary>Repairs everything damaged that is carried, at the price of the shop (what REPAIR ALL of the old bar did).</summary>
    private static async Task RepairAllNow()
    {
        try
        {
            var summary = await RepairStation.ShopSummary();
            if (summary.Count == 0)
            {
                NotificationGate.Message("Nothing that you carry is damaged.");
                return;
            }

            await RepairStation.ShopRepairAll();
            RedrawItems();
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: repair all: " + e.Message);
            NotificationGate.Warn("Repairing failed, see the log.");
        }
    }

    /// <summary>A page of a list on the left and the window of the chosen entry inside the tab on the right (an entry with an action runs it at once).</summary>
    private static void EntriesPage(RectTransform body, List<PocketMenu.Entry> entries, string selected, Action<string> select)
    {
        var left = MessagesPanel.Node(body, "entries");
        MessagesPanel.Fixed(left.gameObject, 360f);
        MessagesPanel.Vertical(left, 6f, new RectOffset(0, 0, 4, 0));
        PocketMenu.Entry chosen = null;
        foreach (var entry in entries)
        {
            var shown = entry;
            if (entry.Label == selected && entry.Open != null)
            {
                chosen = entry;
            }

            MessagesPanel.Button(left, entry.Label.ToUpperInvariant(), () =>
            {
                if (shown.Direct != null)
                {
                    shown.Direct(); // an action (move the hideout to the door, repair all), no window
                    return;
                }

                select(shown.Label);
                Redraw();
            }, true, 350f, entry.Label == selected);
        }

        if (chosen == null)
        {
            var hint = MessagesPanel.Text(body, "Choose an entry on the left.", 22f, Dim, false);
            hint.margin = new Vector4(0f, 12f, 0f, 0f);
            return;
        }

        if (chosen.Label == QuestItemsLabel)
        {
            QuestItemsPage(body);
            return;
        }

        if (chosen.Label.StartsWith("Fast travel", StringComparison.Ordinal))
        {
            // the map of the fast travel needs no screen of the game: it is drawn inside the tab (as the MAP tab does it)
            var host = MessagesPanel.Node(body, "travel map");
            MessagesPanel.Flexible(host.gameObject, 1f, 1f);
            var font = MessagesPanel.Text(host, "", 12f, MessagesPanel.Ink, false);
            font.enabled = false; // only its font is lent to the map
            var wait = MessagesPanel.Text(host, "Reading the maps you know ...", 24f, Dim, false);
            _ = ShowTravelMap(host, font, wait);
            return;
        }

        Embed(body, () => _ = chosen.Open());
    }

    private static async Task ShowTravelMap(RectTransform host, TMP_Text font, TMP_Text wait)
    {
        try
        {
            if (!WorldMap.Available)
            {
                wait.text = "The world map needs DynamicMaps.";
                return;
            }

            await Discovery.Load();
            await FastTravel.LoadServerLinks();
            if (host == null)
            {
                return; // the page was left meanwhile
            }

            if (wait != null)
            {
                UnityEngine.Object.Destroy(wait.gameObject);
            }

            WorldMap.OpenTravelEmbedded(host, font);
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the map of the fast travel: " + e.Message);
        }
    }
}

/// <summary>The tile of an offer (or a filter symbol) tells the hover label of the PRO window what to show.</summary>
public class VStashOfferHover : MonoBehaviour, UnityEngine.EventSystems.IPointerEnterHandler, UnityEngine.EventSystems.IPointerExitHandler
{
    public VStashOfferHover(System.IntPtr pointer) : base(pointer)
    {
    }

    public Item Item;
    public string Extra;
    public string Title; // without an item (a filter symbol)

    public void OnPointerEnter(UnityEngine.EventSystems.PointerEventData data)
    {
        VStash.TipItem = Item;
        VStash.TipExtra = Extra;
        VStash.TipTitle = Item == null ? Title : null;
        if (Item != null)
        {
            VStash.HighlightItem(Item); // what the item fits on in your window glows green
        }
    }

    public void OnPointerExit(UnityEngine.EventSystems.PointerEventData data) => Clear();

    private void OnDisable() => Clear();

    private void Clear()
    {
        if (Item != null)
        {
            VStash.ClearHighlight();
        }

        if ((Item != null && Il2.Same(VStash.TipItem, Item)) || (Item == null && VStash.TipTitle == Title))
        {
            VStash.TipItem = null;
            VStash.TipExtra = null;
            VStash.TipTitle = null;
        }
    }
}

public class VStashOfferClick : MonoBehaviour, UnityEngine.EventSystems.IPointerClickHandler
{
    public VStashOfferClick(System.IntPtr pointer) : base(pointer)
    {
    }

    public Action Run;

    public void OnPointerClick(UnityEngine.EventSystems.PointerEventData data)
    {
        if (data.button == UnityEngine.EventSystems.PointerEventData.InputButton.Left)
        {
            Run?.Invoke();
        }
    }
}
