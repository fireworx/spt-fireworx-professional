using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The hideout as a submenu (author 2026-11-27, TODO 20): one overview of the stations as tiles (6 x 5; shows whether a station is on, crafting, ready or can be upgraded), and a small menu for each station
/// (upgrade with hideout in progress, wishlist, fill and fuel, craft, rest, gym, ...). Stations whose conditions are not met yet are not shown. The two weapon racks are one tile, the gear rack is one tile.
/// The windows behind the buttons are the existing ones, filtered to the station (<see cref="Only"/>).
/// </summary>
internal static class HideoutHub
{
    private const string CanvasName = "FireWorxHideoutHub";
    private static GameObject _canvas;
    private static RectTransform _body;
    private static TextMeshProUGUI _title;
    private static Tile _station;
    private static Tile _returnTo;
    private static bool _returnHub;
    private static bool _sawOpen;
    private static float _returnAfter;
    private static Dictionary<int, AreaState> _states = new Dictionary<int, AreaState>();
    private static bool _powered;

    /// <summary>The windows behind the buttons show only these stations (null = all); set before one is opened.</summary>
    internal static HashSet<int> Only;

    internal static bool Visible => _canvas != null;

    private static bool _embedded;

    /// <summary>Escape in the tab: back from the menu of a station to the tiles (true), otherwise the window around closes.</summary>
    internal static bool Back()
    {
        if (_canvas == null || !_embedded || _station == null)
        {
            return false;
        }

        _station = null;
        ShowHub();
        return true;
    }

    /// <summary>Shown as a part of another window (the HIDEOUT tab of the PRO window).</summary>
    internal static bool Embedded => _canvas != null && _embedded;

    private sealed class Tile
    {
        public string Title;
        public int[] Areas;
    }

    private sealed class AreaState
    {
        public int Level;
        public bool Maxed, Wish, ItemsMet, OthersMet, NeedsPower, Active, Known;
        public int Running, Ready, RunningLeft = -1;
        /// <summary>When the times of Crafts were read (Time.realtimeSinceStartup): the countdown runs from there.</summary>
        public float Fetched;
        public List<string> Effects = new List<string>();
        public List<(string Tpl, int Count, int Stash)> Costs = new List<(string, int, int)>();
        public List<(string Text, bool Met)> OtherTexts = new List<(string, bool)>();
        public List<(string Product, int Count, int Left)> Crafts = new List<(string, int, int)>();
        /// <summary>The lines of the bottom left corner of the tile: Left >= 0 counts down, the text then stands before the time.</summary>
        public List<(string Text, Color Ink, int Left)> Corner = new List<(string, Color, int)>();
    }

    private static readonly Tile[] Tiles =
    {
        new Tile { Areas = new[] { 0 } }, new Tile { Areas = new[] { 1 } }, new Tile { Areas = new[] { 2 } }, new Tile { Areas = new[] { 3 } }, new Tile { Areas = new[] { 4 } }, new Tile { Areas = new[] { 5 } },
        new Tile { Areas = new[] { 6 } }, new Tile { Areas = new[] { 7 } }, new Tile { Areas = new[] { 8 } }, new Tile { Areas = new[] { 9 } }, new Tile { Areas = new[] { 10 } }, new Tile { Areas = new[] { 11 } },
        new Tile { Areas = new[] { 12 } }, new Tile { Areas = new[] { 13 } }, new Tile { Areas = new[] { 14 } }, new Tile { Areas = new[] { 15 } }, new Tile { Areas = new[] { 16 } }, new Tile { Areas = new[] { 17 } },
        new Tile { Areas = new[] { 18 } }, new Tile { Areas = new[] { 19 } }, new Tile { Areas = new[] { 20 } }, new Tile { Areas = new[] { 22 } }, new Tile { Areas = new[] { 23 } },
        new Tile { Title = "Weapon rack", Areas = new[] { 24 } }, new Tile { Title = "Weapon rack 2", Areas = new[] { 25 } }, new Tile { Title = "Gear rack", Areas = new[] { 26 } }, new Tile { Areas = new[] { 27 } },
    };

    private static string NameOf(Tile tile) => tile.Title ?? HideoutBuild.AreaName(tile.Areas[0]);

    private static AreaState State(int area) => _states.TryGetValue(area, out var s) ? s : new AreaState();

    internal static async void Open()
    {
        if (_canvas != null)
        {
            return;
        }

        try
        {
            if (!await Refresh())
            {
                return;
            }

            Build();
            ShowHub();
            MenuStack.Push("hideout menu", RefreshView);
            MessagesPanel.LockInput(true);
            Plugin.Log("TEST hideout hub: " + Visible_Tiles().Count + " of " + Tiles.Length + " station tile(s) shown - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub: " + e);
            NotificationGate.Warn("The hideout menu could not be opened, see log.");
            Close();
        }
    }

    /// <summary>The hub inside a place of another window: the tiles of the stations and their menus fill it, no window of its own.</summary>
    internal static async void OpenEmbedded(RectTransform host)
    {
        if (_canvas != null)
        {
            return;
        }

        _embedded = true;
        try
        {
            if (!await Refresh() || host == null)
            {
                _embedded = false;
                return;
            }

            var root = MessagesPanel.Node(host, "hideout hub");
            MessagesPanel.Stretch(root);
            MessagesPanel.Vertical(root, 0f, new RectOffset(0, 0, 0, 0));
            _canvas = root.gameObject;
            _title = MessagesPanel.Text(root, "", 12f, MessagesPanel.Ink, true);
            _title.enabled = false; // the window around has the title
            _body = MessagesPanel.Node(root, "body");
            MessagesPanel.Flexible(_body.gameObject, 1f, 1f);
            _station = null;
            ShowHub();
            if (_reopen != null && Time.unscaledTime - _reopenAt < 2f)
            {
                // the window around was built again (a move, the stash read again): the station and its entry stay open (author 2026-12-12: the gear rack jumped back to the hub)
                var tile = _reopen;
                var label = _reopenLabel;
                _reopen = null;
                ShowStation(tile);
                var entry = label == null || label == _selectedLabel ? null : EntriesOf(tile).FirstOrDefault(e => e.Label == label && e.Open != null);
                if (entry != null)
                {
                    Choose(entry, _buttons);
                    BuildLeft(tile);
                }

                Plugin.Log("TEST hideout hub: " + NameOf(tile) + (label != null ? " / " + label : "") + " open again after the window was built again - ok.");
            }

            _reopen = null;
            MenuStack.Push("hideout menu", RefreshView); // the station page in the tab follows changes too (the generator switched, fuel put in or out)
            Plugin.Log("TEST hideout hub: " + Visible_Tiles().Count + " of " + Tiles.Length + " station tile(s) shown in the tab - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub (in the tab): " + e);
            Close();
        }
    }

    private static Tile _reopen;
    private static string _reopenLabel;
    private static float _reopenAt = -100f;

    internal static void Close()
    {
        if (_canvas == null)
        {
            _embedded = false;
            return;
        }

        var embedded = _embedded;
        _embedded = false;
        if (embedded && _station != null)
        {
            _reopen = _station; // taken up again when the tab is built again at once
            _reopenLabel = _selectedLabel;
            _reopenAt = Time.unscaledTime;
        }

        MessagesPanel.EndEmbed();
        if (!embedded)
        {
            MenuStack.Pop("hideout menu");
        }

        UnityEngine.Object.Destroy(_canvas);
        _canvas = null;
        if (!embedded)
        {
            MessagesPanel.LockInput(false);
        }
    }

    internal static void Tick()
    {
        if (_canvas != null)
        {
            if (_embedded)
            {
                return; // a part of another window: that one takes the keys
            }

            if (Input.GetKeyDown(KeyCode.Escape))
            {
                MessagesPanel.EscapeFrame = Time.frameCount;
                if (_station != null)
                {
                    _station = null;
                    ShowHub();
                }
                else
                {
                    Close();
                }
            }

            return;
        }

        // a window opened from a station menu was closed: back to that menu
        if (_returnTo != null || _returnHub)
        {
            if (MessagesPanel.IsOpen)
            {
                _sawOpen = true; // the window is up (it loads first); back only after it was shown and closed
                return;
            }

            if (!(_sawOpen || Time.unscaledTime > _returnAfter + 6f))
            {
                return; // still loading (or it never opened: after 6 s the menu is back anyway)
            }

            var back = _returnTo;
            _returnTo = null;
            _returnHub = false;
            Reopen(back);
        }
    }

    private static async void Reopen(Tile station)
    {
        try
        {
            if (!await Refresh())
            {
                return;
            }

            Build();
            if (station != null)
            {
                ShowStation(station);
            }
            else
            {
                ShowHub();
            }

            MenuStack.Push("hideout menu", RefreshView);
            MessagesPanel.LockInput(true);
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub: back: " + e.Message);
        }
    }

    // ---- data

    private static async Task<bool> Refresh()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return false;
        }

        var states = new Dictionary<int, AreaState>();
        var list = await ProServer.Ask("/pro/hideout/list");
        if (!((bool?)list["Ok"] ?? false))
        {
            Plugin.LogError("Hideout hub: the list failed: " + list["Error"]);
            NotificationGate.Warn("Could not read the hideout.");
            return false;
        }

        var carried = HideoutBuild.Carried(player);
        foreach (var entry in list["Areas"] as JArray ?? new JArray())
        {
            var area = (int)entry["Area"];
            var state = new AreaState { Known = true, Level = (int)entry["Level"], Maxed = (bool?)entry["Maxed"] ?? false, Wish = (bool?)entry["Wish"] ?? false };
            state.ItemsMet = true;
            foreach (var cost in entry["Items"] as JArray ?? new JArray())
            {
                state.Costs.Add(((string)cost["Tpl"], (int)cost["Count"], (int?)cost["Stash"] ?? 0));
                carried.TryGetValue((string)cost["Tpl"], out var have);
                state.ItemsMet &= have + ((int?)cost["Stash"] ?? 0) >= (int)cost["Count"];
            }

            state.OthersMet = (entry["Others"] as JArray ?? new JArray()).All(o => (bool?)o["Met"] ?? false);
            foreach (var other in entry["Others"] as JArray ?? new JArray())
            {
                var kind = (string)other["Kind"];
                var id = (string)other["Id"];
                var wanted = (int)other["Level"];
                var text = kind == "Area" ? HideoutBuild.AreaName(int.Parse(id)) + " level " + wanted
                    : kind == "Skill" ? HideoutBuild.Localized(id, id) + " skill level " + wanted
                    : HideoutBuild.Localized(id + " Nickname", id) + " loyalty level " + wanted;
                state.OtherTexts.Add((text, (bool?)other["Met"] ?? false));
            }

            foreach (var effect in entry["Effects"] as JArray ?? new JArray())
            {
                state.Effects.Add(StationsWindow.Bonus((string)effect["Type"], (string)effect["Skill"], (double)effect["Value"]));
            }

            states[area] = state;
        }

        try
        {
            var overview = await ProServer.Ask("/pro/station/overview");
            foreach (var entry in overview["Areas"] as JArray ?? new JArray())
            {
                if (states.TryGetValue((int)entry["Area"], out var state))
                {
                    state.NeedsPower = ((bool?)entry["NeedsPower"] ?? false) && (int)entry["Area"] != 24; // the weapon rack is marked as needing fuel in the table, but it has nothing to switch
                    state.Active = (bool?)entry["Active"] ?? true;
                }
            }

            var ready = await ProServer.Ask("/pro/hideout/ready");
            foreach (var craft in ready["Crafts"] as JArray ?? new JArray())
            {
                if (!states.TryGetValue((int)craft["Area"], out var state))
                {
                    continue;
                }

                var left = (int)craft["Left"];
                state.Fetched = Time.realtimeSinceStartup;
                state.Crafts.Add(((string)craft["Product"], (int?)craft["Count"] ?? 1, left));
                if (left > 0)
                {
                    state.Running++;
                    state.RunningLeft = state.RunningLeft < 0 ? left : Math.Min(state.RunningLeft, left);
                }
                else
                {
                    state.Ready++;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub: status: " + e.Message);
        }

        try
        {
            var generator = await ProServer.Ask("/pro/station/info", "{\"Area\":4}");
            _powered = ((bool?)generator["Active"] ?? false) && ((double?)generator["Seconds"] ?? 0d) > 0d;
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub: generator: " + e.Message);
        }

        await Corners(states);
        _states = states;
        return true;
    }

    private static string Span(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalDays >= 1 ? (int)span.TotalDays + "d " + span.Hours + "h" : span.TotalHours >= 1 ? (int)span.TotalHours + "h " + span.Minutes + "m" : span.Minutes + "m " + span.Seconds + "s";
    }

    /// <summary>
    /// The bottom left corner of the tiles (author 2026-11-29): what is in the generator, the water collector and the air filter and how long it lasts, the time of the scav case and the cultist
    /// circle or that something can be done there, the next training of the gym, and running or finished crafts.
    /// </summary>
    private static async Task Corners(Dictionary<int, AreaState> states)
    {
        foreach (var pair in states.Where(p => p.Value.Level > 0))
        {
            var area = pair.Key;
            var s = pair.Value;
            try
            {
                if (area == 20)
                {
                    // the bitcoin farm: the cards in it and when the next bitcoin is ready (or that one can be collected)
                    var coin = await ProServer.Ask("/pro/station/info", "{\"Area\":20}");
                    var cards = (coin["Slots"] as JArray ?? new JArray()).Count(x => !string.IsNullOrEmpty((string)x["Tpl"]));
                    var coinReady = (int?)coin["Ready"] ?? 0;
                    var coinNext = (int)((double?)coin["NextSeconds"] ?? 0d);
                    s.Corner.Add(cards == 0 ? ("!  NO CARDS", Red, -1) : ("CARDS " + cards, MessagesPanel.Ink, -1));
                    if (coinReady > 0)
                    {
                        s.Corner.Add(("COLLECT " + coinReady, Green, -1));
                    }
                    else if (cards > 0 && coinNext > 0)
                    {
                        s.Corner.Add(("NEXT IN", MessagesPanel.Gold, coinNext));
                    }
                }
                else if (area == 4 || area == 6 || area == 17)
                {
                    var info = await ProServer.Ask("/pro/station/info", "{\"Area\":" + area + "}");
                    var slots = info["Slots"] as JArray ?? new JArray();
                    var filled = slots.Count(x => !string.IsNullOrEmpty((string)x["Tpl"]) && ((double?)x["Value"] ?? 0d) > 0d);
                    var seconds = (double?)info["Seconds"] ?? 0d;
                    var what = area == 4 ? "FUEL" : "FILTERS";
                    s.Corner.Add(filled == 0 ? ("!  " + what + " EMPTY", Red, -1) : (what + " " + filled + "/" + slots.Count + "   " + Span(seconds), MessagesPanel.Ink, -1));
                    if (area == 6)
                    {
                        // the water collector: when the next pure water is ready, or that it can be collected (like the bitcoin farm)
                        var waterReady = (int?)info["Ready"] ?? 0;
                        var waterNext = (int)((double?)info["NextSeconds"] ?? 0d);
                        if (waterReady > 0)
                        {
                            s.Corner.Add(("COLLECT " + waterReady, Green, -1));
                        }
                        else if (filled > 0 && waterNext > 0)
                        {
                            s.Corner.Add(("NEXT IN", MessagesPanel.Gold, waterNext));
                        }
                    }
                }
                else if (area == 14)
                {
                    var running = (await ProServer.Ask("/pro/scavcase/list"))["Running"] as JObject;
                    var left = running != null && running.HasValues ? (int?)running["Left"] ?? 0 : -1;
                    s.Corner.Add(left > 0 ? ("BACK IN", MessagesPanel.Gold, left) : left == 0 ? ("COLLECT", Green, -1) : ("CAN BE SENT", MessagesPanel.Dim, -1));
                }
                else if (area == 27)
                {
                    var info = await ProServer.Ask("/pro/cultist/info");
                    var state = (string)info["State"] ?? "idle";
                    s.Corner.Add(state == "running" ? ("ANSWER IN", MessagesPanel.Gold, (int?)info["Left"] ?? 0) : state == "ready" ? ("COLLECT", Green, -1) : ("CAN BE USED", MessagesPanel.Dim, -1));
                }
                else if (area == 23)
                {
                    var hours = GymWindow.CooldownHours;
                    s.Corner.Add(hours > 0f ? ("AGAIN IN " + (Plugin.RaidTimeFactor > 1 ? RealTime.Format(hours * 3600d / Plugin.RaidTimeFactor) + " real" : GymWindow.Days(hours)), MessagesPanel.Dim, -1) : ("TRAINING POSSIBLE", Green, -1));
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Hideout hub: station " + area + ": " + e.Message);
            }

            // crafts of the other stations
            if (area != 14 && area != 27)
            {
                if (s.Ready > 0)
                {
                    s.Corner.Add(("COLLECT " + s.Ready, Green, -1));
                }

                if (s.Running > 0 && s.RunningLeft >= 0)
                {
                    s.Corner.Add(("CRAFTING", MessagesPanel.Gold, s.RunningLeft));
                }
            }
        }
    }

    private static List<Tile> Visible_Tiles() => Tiles.Where(t => t.Areas.Any(a => State(a).Known && (State(a).Level > 0 || State(a).OthersMet))).ToList();

    // ---- window

    private static void Build()
    {
        var stale = GameObject.Find(CanvasName);
        if (stale != null)
        {
            UnityEngine.Object.Destroy(stale);
        }

        _canvas = Ui.Canvas(CanvasName, 61);

        var veil = MessagesPanel.Node(_canvas.transform, "veil");
        MessagesPanel.Stretch(veil);
        veil.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.6f);

        var window = MessagesPanel.Node(_canvas.transform, "window");
        window.anchorMin = window.anchorMax = window.pivot = new Vector2(0.5f, 0.5f);
        window.sizeDelta = new Vector2(1800f, 930f);
        window.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 255);
        var edge = MessagesPanel.Node(window, "edge");
        edge.anchorMin = new Vector2(0f, 1f);
        edge.anchorMax = new Vector2(1f, 1f);
        edge.pivot = new Vector2(0.5f, 1f);
        edge.sizeDelta = new Vector2(0f, 3f);
        edge.gameObject.AddComponent<Image>().color = MessagesPanel.Gold;

        var column = MessagesPanel.Node(window, "column");
        MessagesPanel.Stretch(column);
        MessagesPanel.Vertical(column, 14f, new RectOffset(30, 30, 24, 22));

        var head = MessagesPanel.Node(column, "head");
        MessagesPanel.Horizontal(head, 16f);
        _title = MessagesPanel.Text(head, "HIDEOUT", 40f, MessagesPanel.Ink, true);
        _title.characterSpacing = 4f;
        _title.enableWordWrapping = false;
        MessagesPanel.Flexible(_title.gameObject, 1f, 0f);
        MessagesPanel.Button(head, "BACK  [ESC]", () =>
        {
            if (_station != null)
            {
                _station = null;
                ShowHub();
            }
            else
            {
                Close();
            }
        }, true, 190f, false);

        _body = MessagesPanel.Node(column, "body");
        MessagesPanel.Flexible(_body.gameObject, 1f, 1f);
        _station = null;
    }

    private static void ClearBody()
    {
        for (var i = _body.childCount - 1; i >= 0; i--)
        {
            var child = _body.GetChild(i).gameObject;
            child.SetActive(false);
            UnityEngine.Object.Destroy(child);
        }

        foreach (var old in _body.GetComponents<LayoutGroup>())
        {
            UnityEngine.Object.DestroyImmediate(old); // at once: with the old one still there no new layout can be added in the same frame (refresh broke 2026-11-29)
        }
    }

    private static void ShowHub()
    {
        MessagesPanel.EndEmbed();
        _station = null;
        ClearBody();
        _title.text = "HIDEOUT";
        var grid = _body.gameObject.AddComponent<GridLayoutGroup>();
        grid.cellSize = new Vector2(270f, 138f);
        grid.spacing = new Vector2(12f, 12f);
        grid.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        grid.constraintCount = 6;
        grid.childAlignment = TextAnchor.UpperLeft;
        foreach (var tile in Visible_Tiles())
        {
            AddTile(tile);
        }
    }

    private static readonly Color Green = new Color32(120, 205, 120, 255);
    private static readonly Color Red = new Color32(215, 85, 75, 255);

    private static void AddTile(Tile tile)
    {
        var states = tile.Areas.Select(State).ToList();
        var built = states.Any(s => s.Level > 0);
        var upgrade = states.Any(s => !s.Maxed && s.ItemsMet && s.OthersMet);
        var running = states.Sum(s => s.Running);
        var ready = states.Sum(s => s.Ready);
        var node = MessagesPanel.Node(_body, "tile " + NameOf(tile));
        var back = node.gameObject.AddComponent<Image>();
        var rest = upgrade ? new Color32(120, 205, 120, 40) : ready > 0 ? new Color32(197, 160, 72, 50) : new Color32(231, 229, 212, 22);
        back.color = rest;
        // the picture of the station behind the text (the game's own sprite; two stations of a tile show the first)
        var picture = StationPictures.Get(tile.Areas[0]);
        if (picture != null)
        {
            var back2 = MessagesPanel.Node(node, "picture");
            back2.anchorMin = Vector2.zero;
            back2.anchorMax = Vector2.one;
            back2.offsetMin = new Vector2(6f, 6f);
            back2.offsetMax = new Vector2(-6f, -6f);
            back2.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var art = back2.gameObject.AddComponent<Image>();
            art.sprite = picture;
            art.preserveAspect = true;
            art.color = new Color(1f, 1f, 1f, built ? 0.28f : 0.12f);
            art.raycastTarget = false;
        }

        MessagesPanel.Vertical(node, 2f, new RectOffset(14, 10, 10, 8));
        var name = MessagesPanel.Text(node, NameOf(tile), 22f, MessagesPanel.Ink, true);
        name.enableWordWrapping = false;
        name.overflowMode = TextOverflowModes.Ellipsis;
        var levels = tile.Areas.Length > 1
            ? string.Join(" / ", states.Select(s => s.Level.ToString()))
            : states[0].Maxed ? "MAX" : states[0].Level.ToString();
        MessagesPanel.Text(node, built ? "LV " + levels : "NOT BUILT", 18f, built ? MessagesPanel.Dim : MessagesPanel.Gold, false).enableWordWrapping = false;
        var lines = new List<(string Text, Color Ink)>();
        foreach (var s in states.Where(s => s.Level > 0 && s.NeedsPower))
        {
            lines.Add((PowerWord(s).ToUpperInvariant(), s.Active && _powered ? Green : Red));
        }

        if (upgrade)
        {
            lines.Add((built ? "UPGRADE POSSIBLE" : "CAN BE BUILT", Green));
        }

        foreach (var (text, ink) in lines.Take(3))
        {
            var line = MessagesPanel.Text(node, text, 17f, ink, true);
            line.enableWordWrapping = false;
        }

        var corner = states.SelectMany(s => s.Corner.Select(c => (c.Text, c.Ink, c.Left, Since: s.Fetched > 0f ? s.Fetched : Time.realtimeSinceStartup))).Take(2).ToList();
        if (corner.Count > 0)
        {
            var box = MessagesPanel.Node(node, "corner");
            box.anchorMin = Vector2.zero;
            box.anchorMax = new Vector2(1f, 0f);
            box.pivot = Vector2.zero;
            box.offsetMin = new Vector2(14f, 8f);
            box.offsetMax = new Vector2(-38f, 8f + corner.Count * 21f); // the arrow stands at the right
            box.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            MessagesPanel.Vertical(box, 0f, new RectOffset(0, 0, 0, 0));
            foreach (var (text, ink, left, since) in corner)
            {
                // what runs on raid time (crafts, the next bitcoin or water, the circle, the scav case) is shown as real play time on the tile (author 2026-12-04); fuel and filters are real time already
                var onGame = left >= 0 && Plugin.RaidTimeFactor > 1 && (text == "CRAFTING" || text == "NEXT IN" || text == "BACK IN" || text == "ANSWER IN");
                Func<int, string> show = seconds => onGame ? Span(seconds / (double)Math.Max(1, Plugin.RaidTimeFactor)) + " real" : Span(seconds);
                var line = MessagesPanel.Text(box, left >= 0 ? text + "  " + show(left) : text, 16f, ink, true);
                line.enableWordWrapping = false;
                line.overflowMode = TextOverflowModes.Ellipsis;
                if (left > 0)
                {
                    var rest0 = left;
                    var from = since;
                    var head = text;
                    Func<int> now = () => onGame ? RealTime.LeftNow(rest0, from) : LiveText.Left(rest0, from);
                    LiveText.On(line, () => head + "  " + show(now()), now, RefreshView);
                }
            }
        }

        // a gold star in the top right corner: the upgrade of this station is on the wishlist (author 2026-11-27)
        if (states.Any(s => !s.Maxed && s.Wish))
        {
            var star = MessagesPanel.Node(node, "wish star");
            star.anchorMin = star.anchorMax = star.pivot = new Vector2(1f, 1f);
            star.sizeDelta = new Vector2(26f, 26f);
            star.anchoredPosition = new Vector2(-8f, -8f);
            star.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var image = star.gameObject.AddComponent<Image>();
            image.sprite = StarSprite();
            image.color = MessagesPanel.Gold;
            image.raycastTarget = false;
        }

        // a green arrow in the bottom right corner: something for the next level can be handed in now (author 2026-11-29)
        var carriedNow = GamePlayerOwner.MyPlayer == null ? new Dictionary<string, int>() : HideoutBuild.Carried(GamePlayerOwner.MyPlayer);
        if (states.Any(s => !s.Maxed && CanTransfer(s, carriedNow)))
        {
            var arrow = MessagesPanel.Node(node, "transfer arrow");
            arrow.anchorMin = arrow.anchorMax = arrow.pivot = new Vector2(1f, 0f);
            arrow.sizeDelta = new Vector2(26f, 26f);
            arrow.anchoredPosition = new Vector2(-8f, 8f);
            arrow.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var up = arrow.gameObject.AddComponent<Image>();
            up.sprite = ArrowSprite();
            up.color = Green;
            up.raycastTarget = false;
        }

        var hit = node.gameObject.AddComponent<HubTile>();
        hit.Background = back;
        hit.Rest = rest;
        hit.Clicked = () => ShowStation(tile);
    }

    // the menu of a station (author 2026-11-27): the entries in a column on the left, the view of the entry under the pointer on the right (what it needs, gives, makes)
    private sealed class Entry
    {
        public string Label;
        public Action Run;
        /// <summary>A window of its own (MessagesPanel) that is shown in the right column instead of opening on its own; Only filters it to stations.</summary>
        public Action Open;
        public HashSet<int> Only;
        public Action<RectTransform> Preview;
        public bool Highlight;
        public Color? Tint;
    }

    private static RectTransform _preview;
    private static readonly Color Dimmed = new Color32(231, 229, 212, 150);

    private static Sprite _star;
    private static Sprite _arrow;

    /// <summary>TRANSFER ITEMS has something to hand in: a material the next level still needs, carried or in the stash (money is not handed in ahead).</summary>
    private static bool CanTransfer(AreaState s, Dictionary<string, int> carried) =>
        s.Costs.Any(x => x.Count > 0 && !HideoutBuild.IsMoney(x.Tpl) && ((carried.TryGetValue(x.Tpl, out var h) ? h : 0) + x.Stash) > 0);

    /// <summary>An arrow pointing up drawn into a small texture: a head and a shaft.</summary>
    private static Sprite ArrowSprite()
    {
        if (_arrow != null)
        {
            return _arrow;
        }

        const int size = 48;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, name = "pro arrow" };
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var middle = Mathf.Abs(x + 0.5f - size / 2f);
                var head = y >= 22 && y <= 46 && middle <= 46 - y;
                var shaft = y >= 2 && y < 22 && middle <= 9f;
                texture.SetPixel(x, y, head || shaft ? Color.white : new Color(1f, 1f, 1f, 0f));
            }
        }

        texture.Apply();
        _arrow = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
        return _arrow;
    }

    /// <summary>A five pointed star drawn into a small texture (the game font may not have the character).</summary>
    private static Sprite StarSprite()
    {
        if (_star != null)
        {
            return _star;
        }

        const int size = 48;
        var texture = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear, name = "pro star" };
        var points = new Vector2[10];
        for (var i = 0; i < 10; i++)
        {
            var angle = Mathf.PI / 2f + i * Mathf.PI / 5f;
            var radius = i % 2 == 0 ? size * 0.48f : size * 0.20f;
            points[i] = new Vector2(size / 2f + Mathf.Cos(angle) * radius, size / 2f + Mathf.Sin(angle) * radius);
        }

        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var inside = false;
                for (int i = 0, j = 9; i < 10; j = i++)
                {
                    if ((points[i].y > y) != (points[j].y > y) && x < (points[j].x - points[i].x) * (y - points[i].y) / (points[j].y - points[i].y) + points[i].x)
                    {
                        inside = !inside;
                    }
                }

                texture.SetPixel(x, y, inside ? Color.white : new Color(1f, 1f, 1f, 0f));
            }
        }

        texture.Apply();
        _star = Sprite.Create(texture, new Rect(0f, 0f, size, size), new Vector2(0.5f, 0.5f));
        return _star;
    }

    private static void ShowStation(Tile tile)
    {
        if (_body == null || _title == null)
        {
            return; // the hideout menu was closed while the server answered (wish, switch: a red NullReference in the log, 2026-12-12)
        }

        MessagesPanel.EndEmbed();
        _station = tile;
        ClearBody();
        _title.text = NameOf(tile).ToUpperInvariant();
        RectTransform row;
        if (_embedded)
        {
            // in the tab there is no head of the hub: a bar with BACK and the name of the station stands above the menu
            var wrap = MessagesPanel.Node(_body, "station wrap");
            MessagesPanel.Stretch(wrap);
            MessagesPanel.Vertical(wrap, 10f, new RectOffset(0, 0, 0, 0));
            var bar = MessagesPanel.Node(wrap, "back bar");
            MessagesPanel.Horizontal(bar, 16f);
            MessagesPanel.Button(bar, "BACK  [ESC]", () =>
            {
                _station = null;
                ShowHub();
            }, true, 190f, false);
            var name = MessagesPanel.Text(bar, NameOf(tile).ToUpperInvariant(), 30f, MessagesPanel.Gold, true);
            name.enableWordWrapping = false;
            row = MessagesPanel.Node(wrap, "station");
            MessagesPanel.Flexible(row.gameObject, 1f, 1f);
        }
        else
        {
            row = MessagesPanel.Node(_body, "station");
            MessagesPanel.Stretch(row);
        }

        MessagesPanel.Horizontal(row, 36f).childAlignment = TextAnchor.UpperLeft;

        var left = MessagesPanel.Node(row, "entries");
        MessagesPanel.Vertical(left, 10f, new RectOffset(0, 0, 8, 0));
        MessagesPanel.Fixed(left.gameObject, 560f);
        var right = MessagesPanel.Node(row, "view");
        MessagesPanel.Vertical(right, 8f, new RectOffset(0, 0, 8, 0));
        MessagesPanel.Flexible(right.gameObject, 1f, 1f);
        _preview = right;

        _leftNode = left;
        _buttons = new List<(Entry Entry, GameObject Holder)>();
        _selectedLabel = null;
        BuildLeft(tile);
        var entries = EntriesOf(tile);
        // the main function of the station is shown at once on the right (author 2026-11-28: no click on its entry)
        var main = entries.FirstOrDefault(e => e.Open != null);
        if (main != null)
        {
            Choose(main, _buttons);
            BuildLeft(tile); // the selected entry is marked now
        }
        else if (entries.Count > 0)
        {
            Show(entries[0]);
        }
    }

    private static RectTransform _leftNode;
    private static List<(Entry Entry, GameObject Holder)> _buttons = new List<(Entry, GameObject)>();
    private static string _selectedLabel;

    /// <summary>The left column of a station menu: its state and the entries. Built again when the data changed (the right column stays).</summary>
    private static void BuildLeft(Tile tile)
    {
        var left = _leftNode;
        for (var i = left.childCount - 1; i >= 0; i--)
        {
            var child = left.GetChild(i).gameObject;
            child.SetActive(false);
            UnityEngine.Object.Destroy(child);
        }

        _buttons = new List<(Entry Entry, GameObject Holder)>();
        var entries = EntriesOf(tile);
        foreach (var area in tile.Areas)
        {
            var s = State(area);
            var info = s.Level <= 0 ? "not built" : s.Maxed ? "level " + s.Level + " (highest)" : "level " + s.Level;
            if (s.Level > 0 && s.NeedsPower)
            {
                info += ", " + PowerWord(s);
            }

            var line = MessagesPanel.Text(left, (tile.Areas.Length > 1 ? HideoutBuild.AreaName(area) : NameOf(tile)) + ":  " + info, 22f, s.Level > 0 ? MessagesPanel.Ink : MessagesPanel.Gold, true);
            line.enableWordWrapping = false;
        }

        // a station with only one function does not need its button: that function is shown on the right anyway
        var single = entries.Count(x => x.Open != null) == 1 ? entries.First(x => x.Open != null) : null;
        foreach (var entry in entries)
        {
            var e = entry;
            if (Il2.Same(e, single))
            {
                continue;
            }

            MessagesPanel.Button(left, e.Label, () => Choose(e, _buttons), true, 560f, e.Highlight, e.Tint);
            var holder = left.GetChild(left.childCount - 1).gameObject;
            _buttons.Add((e, holder));
            if (_selectedLabel != null && e.Label == _selectedLabel && e.Open != null)
            {
                var back = new Color32(197, 160, 72, 70);
                holder.GetComponent<UnityEngine.UI.Image>().color = back;
                var component = holder.GetComponent<MessagesButton>();
                if (component != null)
                {
                    component.RestBack = back;
                }
            }
        }

        AddBuildBlock(left, tile);
    }

    /// <summary>The build side under the entries (author 2026-11-28): what the next level costs, what it needs and gives, always in view, with the button (no filter, it makes no sense there).</summary>
    private static void AddBuildBlock(RectTransform left, Tile tile)
    {
        var player = GamePlayerOwner.MyPlayer;
        var carried = player == null ? new Dictionary<string, int>() : HideoutBuild.Carried(player);
        foreach (var area in tile.Areas)
        {
            var s = State(area);
            if (!s.Known || s.Maxed)
            {
                continue;
            }

            var next = s.Level + 1;
            var spacer = MessagesPanel.Text(left, "", 8f, MessagesPanel.Dim, false);
            var title = MessagesPanel.Text(left, (s.Level == 0 ? "BUILD" : "UPGRADE TO LEVEL " + next) + (tile.Areas.Length > 1 ? "  " + HideoutBuild.AreaName(area) : ""), 22f, MessagesPanel.Gold, true);
            title.enableWordWrapping = false;
            foreach (var (tpl, count, stash) in s.Costs)
            {
                carried.TryGetValue(tpl, out var inHands);
                var have = inHands + stash;
                // the picture of the material and its numbers in one row
                var row = MessagesPanel.Node(left, "material");
                MessagesPanel.Horizontal(row, 12f).childAlignment = TextAnchor.MiddleLeft;
                row.gameObject.AddComponent<UnityEngine.UI.LayoutElement>().preferredHeight = 40f;
                EFT.InventoryLogic.Item picture = null;
                try
                {
                    picture = ItemTile.FromTpl(tpl);
                }
                catch (Exception)
                {
                    // no picture
                }

                MessagesPanel.Icon(row, picture, 36f);
                var line = MessagesPanel.Text(row, HideoutBuild.Localized(tpl + " ShortName", tpl) + "   " + have + " / " + count, 18f, have >= count ? Green : Red, false);
                line.enableWordWrapping = false;
            }

            foreach (var (text, met) in s.OtherTexts)
            {
                var line = MessagesPanel.Text(left, "  " + text + (met ? "" : "  (missing)"), 18f, met ? Green : Red, false);
                line.enableWordWrapping = false;
            }

            foreach (var effect in s.Effects.Take(5))
            {
                var line = MessagesPanel.Text(left, "  gives: " + effect, 17f, MessagesPanel.Dim, false);
                line.enableWordWrapping = false;
            }

            var costs = s.Costs;
            var number = area;
            var anyCarried = CanTransfer(s, carried);
            MessagesPanel.Button(left, "TRANSFER ITEMS", () => RunTransfer(number, tile, costs), anyCarried, 560f, false);
            MessagesPanel.Button(left, s.Level == 0 ? "BUILD" : "UPGRADE", () => RunBuild(number, tile, costs), s.ItemsMet && s.OthersMet, 560f, s.ItemsMet && s.OthersMet);
        }
    }

    private static async void RunTransfer(int area, Tile tile, List<(string Tpl, int Count, int Stash)> costs)
    {
        try
        {
            if (await HideoutBuild.TransferFromHub(area, tile.Areas.Length > 1 ? HideoutBuild.AreaName(area) : NameOf(tile), costs))
            {
                await Refresh();
                if (_canvas != null && _station != null)
                {
                    BuildLeft(tile);
                }

                MenuStack.Changed();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub: transfer: " + e.Message);
        }
    }

    private static async void RunBuild(int area, Tile tile, List<(string Tpl, int Count, int Stash)> costs)
    {
        try
        {
            if (await HideoutBuild.BuildFromHub(area, tile.Areas.Length > 1 ? HideoutBuild.AreaName(area) : NameOf(tile), costs))
            {
                await Refresh();
                if (_canvas != null && _station != null)
                {
                    BuildLeft(tile);
                }

                MenuStack.Changed();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub: build: " + e.Message);
        }
    }

    /// <summary>The menu stack: something changed on the server, the overview or the station menu is read again and built up to date.</summary>
    private static async void RefreshView()
    {
        try
        {
            if (_canvas == null || !await Refresh() || _canvas == null)
            {
                return;
            }

            if (_station != null && _leftNode != null)
            {
                BuildLeft(_station);
            }
            else if (_station == null)
            {
                ShowHub();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub: refresh: " + e);
        }
    }

    /// <summary>A click on an entry (author 2026-11-27: not the pointer): a window is shown in the right column, an action is done.</summary>
    private static void Choose(Entry entry, List<(Entry Entry, GameObject Holder)> buttons)
    {
        if (entry.Open == null)
        {
            entry.Run?.Invoke();
            return;
        }

        foreach (var (other, holder) in buttons.Where(b => b.Entry.Open != null))
        {
            var back = other == entry ? new Color32(197, 160, 72, 70) : new Color32(231, 229, 212, 28);
            var image = holder.GetComponent<Image>();
            var component = holder.GetComponent<MessagesButton>();
            if (image != null)
            {
                image.color = back;
            }

            if (component != null)
            {
                component.RestBack = back;
            }
        }

        _selectedLabel = entry.Label;
        MessagesPanel.Close();
        EmptyPreview();
        MessagesPanel.Host = _preview;
        Only = entry.Only;
        entry.Open();
    }

    private static void EmptyPreview()
    {
        for (var i = _preview.childCount - 1; i >= 0; i--)
        {
            var child = _preview.GetChild(i).gameObject;
            child.SetActive(false);
            UnityEngine.Object.Destroy(child);
        }
    }

    private static void Show(Entry entry)
    {
        if (_preview == null)
        {
            return;
        }

        for (var i = _preview.childCount - 1; i >= 0; i--)
        {
            var child = _preview.GetChild(i).gameObject;
            child.SetActive(false);
            UnityEngine.Object.Destroy(child);
        }

        MessagesPanel.Heading(_preview, entry.Label.ToUpperInvariant());
        entry.Preview?.Invoke(_preview);
    }

    private static string PowerWord(AreaState s) => !s.Active ? "switched off" : !_powered ? "no power" : "on";

    private static TextMeshProUGUI Line(RectTransform parent, string text, Color ink, float size = 20f)
    {
        var line = MessagesPanel.Text(parent, text, size, ink, false);
        line.enableWordWrapping = true;
        return line;
    }

    private static string ItemName(string tpl)
    {
        try
        {
            return ItemTile.FromTpl(tpl).ShortName.Localized();
        }
        catch (Exception)
        {
            return tpl;
        }
    }

    private static void UpgradeView(RectTransform view, int area, string name)
    {
        var s = State(area);
        if (s.Maxed)
        {
            Line(view, name + " is fully built.", Dimmed);
            return;
        }

        Line(view, "Level " + s.Level + "  ->  level " + (s.Level + 1), MessagesPanel.Ink, 22f);
        if (s.Costs.Count > 0)
        {
            MessagesPanel.Heading(view, "NEEDS");
            var carried = HideoutBuild.Carried(GamePlayerOwner.MyPlayer);
            foreach (var (tpl, count, stash) in s.Costs)
            {
                carried.TryGetValue(tpl, out var have);
                var met = have + stash >= count;
                Line(view, ItemName(tpl) + "    " + (have + stash) + " / " + count + (stash > 0 ? "   (" + have + " carried, " + stash + " stash)" : ""), met ? Green : Red);
            }
        }

        if (s.OtherTexts.Count > 0)
        {
            MessagesPanel.Heading(view, "REQUIRES");
            foreach (var (text, met) in s.OtherTexts)
            {
                Line(view, text + (met ? "" : "  (missing)"), met ? Green : Red);
            }
        }

        if (s.Effects.Count > 0)
        {
            MessagesPanel.Heading(view, "LEVEL " + (s.Level + 1) + " GIVES");
            foreach (var effect in s.Effects)
            {
                Line(view, effect, MessagesPanel.Ink);
            }
        }
    }

    private static void CraftView(RectTransform view, int area)
    {
        var s = State(area);
        if (s.Crafts.Count == 0)
        {
            Line(view, "Nothing is being made here.", Dimmed);
        }

        foreach (var (product, count, left) in s.Crafts)
        {
            var shown = ItemName(product) + (count > 1 ? "  x" + count : "");
            var fetched = s.Fetched;
            var rest = left;
            // a real countdown (author 2026-11-28): the seconds run while the window is open
            string Now()
            {
                var l = LiveText.Left(rest, fetched);
                return shown + "    " + (l > 0 ? "ready in " + (l >= 3600 ? l / 3600 + "h " + l % 3600 / 60 + "m" : l / 60 + "m " + l % 60 + "s") : "READY to collect");
            }

            LiveText.On(Line(view, Now(), left > 0 ? MessagesPanel.Gold : Green), Now, () => LiveText.Left(rest, fetched), RefreshView);
        }

        Line(view, "CRAFT shows the recipes of this station and takes the finished ones.", Dimmed, 18f);
    }

    private static List<Entry> EntriesOf(Tile tile)
    {
        var list = new List<Entry>();
        foreach (var area in tile.Areas)
        {
            var s = State(area);
            var name = tile.Areas.Length > 1 ? HideoutBuild.AreaName(area) : NameOf(tile);
            if (!s.Maxed)
            {
                var a = area;
                // (the build side is the block under the entries: material, requirements, effects, TRANSFER ITEMS and BUILD; the old entry with its window and filter is gone, author 2026-11-28)
                list.Add(new Entry
                {
                    Label = s.Wish ? "WISHLIST: ON  (switch off)" : "WISHLIST: OFF  (switch on)",
                    Run = () => ToggleWish(tile, a, !s.Wish),
                    Preview = v =>
                    {
                        Line(v, s.Wish ? "The materials of the next level of " + name + " are on your wishlist." : "The materials of " + name + " are left off your wishlist.", MessagesPanel.Ink);
                        Line(v, "Click to switch it.", Dimmed, 18f);
                    }
                });
            }

            if (s.Level > 0 && s.NeedsPower && area != 4)
            {
                var a = area;
                list.Add(new Entry
                {
                    Label = s.Active ? "SWITCH OFF" : "SWITCH ON",
                    Run = () => SwitchStation(tile, a, !s.Active),
                    Preview = v =>
                    {
                        Line(v, name + " uses power from the generator: " + PowerWord(s) + ".", s.Active && _powered ? Green : Red);
                        Line(v, "Switch it off to save fuel while you do not need it.", Dimmed, 18f);
                    }
                });
            }
        }

        list.AddRange(StationActions(tile));
        return list;
    }

    /// <summary>What a built station can do besides the upgrade: the existing windows, filtered to the station.</summary>
    private static List<Entry> StationActions(Tile tile)
    {
        var list = new List<Entry>();
        var areas = tile.Areas;
        bool Built(int a) => State(a).Level > 0;
        void Window(string label, Action open, int area, Action<RectTransform> preview, params int[] only) =>
            list.Add(new Entry { Label = label, Open = open, Only = new HashSet<int>(only), Preview = preview ?? (v => Line(v, "Click to show " + label.ToLowerInvariant() + " of " + HideoutBuild.AreaName(area) + ".", Dimmed)) });
        void Plain(string label, Action open, string text) =>
            list.Add(new Entry { Label = label, Open = open, Only = null, Preview = v => Line(v, text, Dimmed) });
        foreach (var a in areas.Where(Built))
        {
            var area = a;
            switch (a)
            {
                case 2: case 7: case 8: case 19:
#if !SPT5
                case 11:
#endif
                    Window("CRAFT", HideoutCraft.Open, area, v => CraftView(v, area), area);
                    break;
                case 6:
                    Window("CRAFT", HideoutCraft.Open, area, v => CraftView(v, area), area);
                    Window("FILTERS", StationsWindow.Open, area, null, area);
                    break;
                case 10:
                    Window("CRAFT", HideoutCraft.Open, area, v => CraftView(v, area), area);
                    Plain("REPAIR", () => RepairStation.Open(false), "Repairs weapons and armor with the repair kits you carry, or for roubles at the repair shop price.");
                    break;
                case 4:
                    Window("FUEL AND SWITCH", StationsWindow.Open, area, v => Line(v, _powered ? "The generator runs." : (State(4).Level > 0 ? "The generator is off or out of fuel." : ""), _powered ? Green : Red), area);
                    break;
                case 17:
                    Window("FILTERS", StationsWindow.Open, area, null, area);
                    break;
                case 20:
                    // the farm makes its coins by itself from the graphics cards: there is nothing to craft (author 2026-12-05)
                    Window("FARM", StationsWindow.Open, area, null, area);
                    break;
#if SPT5
                case 11:
                    // the Intelligence Center: its crafts, and the radio for the people of the story who are only reached over it (author 2026-12-12)
                    Window("CRAFT", HideoutCraft.Open, area, v => CraftView(v, area), area);
                    Plain("RADIO", RadioWindow.Open, "Talk over the radio with the people of the story you are in contact with: Mr. Kerman, Voevoda and others.");
                    break;
#endif
                case 9:
                    Plain("REST", RestWindow.Open, "Sleep until a time of day or for some hours. The clock jumps ahead, energy and hydration drop, the stations regenerate you.");
                    break;
                case 23:
                    Plain("GYM", GymWindow.Open, "Train Strength or Endurance for an hour; it costs energy and hydration and leaves sore muscles.");
                    break;
                case 14:
                    Plain("SCAV CASE", ScavCase.Open, "Hand in items and get the content of a scav case later.");
                    break;
                case 27:
                    Plain("CULTIST CIRCLE", CultistCircle.Open, "Sacrifice items to the circle and wait for what it returns.");
                    break;
                case 16:
                    Window("PLACE OF FAME", StandsWindow.Open, area, null, 16);
                    break;
                case 24:
                case 25:
                    break; // the racks: one entry below
                case 26:
                    Window("GEAR RACK", VStash.GearRackOpen, area, v => Line(v, "Your loadouts on the mannequins.", Dimmed), 26); // the loadouts as the inventory (author 2026-12-12)
                    break;
                case 3:
                    list.Add(new Entry { Label = "STASH", Run = () => OpenWindow(tile, null, () => { _ = StashScreen.TryShow(); }), Preview = v => Line(v, "Opens your stash.", Dimmed) });
                    Plain("SEARCH", StashSearch.Open, "Search the whole stash by name, kind (@weapons, @ammo, @meds), caliber or tag; several terms with commas.");
                    break;
            }
        }

        if ((areas.Contains(24) || areas.Contains(25)) && (Built(24) || Built(25)))
        {
            // WEAPON RACK 2 opens the same view as WEAPON RACK: both racks side by side (author 2026-12-12)
            Window("WEAPON RACK", VStash.WeaponRacksOpen, 24, v => Line(v, "Weapons on display on the racks.", Dimmed), areas.Where(Built).ToArray());
        }

        return list;
    }
    private static void OpenWindow(Tile from, HashSet<int> only, Action open)
    {
        Only = only;
        _returnTo = from;
        _sawOpen = false;
        _returnAfter = Time.unscaledTime + 0.7f;
        Close();
        open();
    }

    private static async void ToggleWish(Tile tile, int area, bool on)
    {
        if (await HideoutBuild.SetWish(area, on))
        {
            await Refresh();
            ShowStation(tile);
        }
    }

    private static async void SwitchStation(Tile tile, int area, bool on)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/station/switch", JsonConvert.SerializeObject(new { Area = area, On = on }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Could not switch the station: " + reply["Error"]);
                return;
            }

            NotificationGate.Message(HideoutBuild.AreaName(area) + " is " + (on ? "on." : "off."));
            StationLevels.Invalidate();
            await Refresh();
            if (_canvas != null)
            {
                ShowStation(tile);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout hub: switching: " + e.Message);
        }
    }

    // ---- filters for the windows behind the buttons

    /// <summary>Keeps the groups of the stations in <see cref="Only"/> (all when it is null); areaOf gives the station of a group or null (the group is dropped then).</summary>
    internal static List<MessagesPanel.Group> Filter(List<MessagesPanel.Group> groups, Func<MessagesPanel.Group, int?> areaOf)
    {
        if (groups == null)
        {
            return null;
        }

        return groups.Where(g =>
        {
            var area = areaOf(g);
            return Only == null ? area != null || g.Key != "overview" : area != null && Only.Contains(area.Value);
        }).ToList();
    }
}

/// <summary>A tile of the overview: lights up under the pointer, a click opens the station.</summary>
internal sealed class HubTile : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
{
    public HubTile(System.IntPtr pointer) : base(pointer)
    {
    }

    public Image Background;
    public Color Rest;
    public Action Clicked;

    public void OnPointerEnter(PointerEventData data) => Background.color = new Color(Mathf.Min(1f, Rest.r + 0.15f), Mathf.Min(1f, Rest.g + 0.15f), Mathf.Min(1f, Rest.b + 0.15f), Mathf.Min(1f, Rest.a + 0.18f));

    public void OnPointerExit(PointerEventData data) => Background.color = Rest;

    public void OnPointerClick(PointerEventData data) => Clicked?.Invoke();
}

/// <summary>Tells the station menu which entry the pointer is over.</summary>
internal sealed class HubHover : MonoBehaviour, IPointerEnterHandler
{
    public HubHover(System.IntPtr pointer) : base(pointer)
    {
    }

    public Action Entered;

    public void OnPointerEnter(PointerEventData data) => Entered?.Invoke();
}
