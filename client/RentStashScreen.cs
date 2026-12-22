using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using JsonType;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>A 10x10 grid that takes nothing while it is blocked (the rental ran out or there is none): every move into it is refused with the game's own red feedback.</summary>
internal sealed class RentGrid : CornucopiaGrid
{
    public bool Blocked;

    public RentGrid(string id, int width, int height, bool canStretch, ItemFilter[] filters, CompoundItem parent)
        : base(id, width, height, canStretch, filters, parent)
    {
    }

    public override bool CheckCompatibility(Item item) => !Blocked && base.CheckCompatibility(item);
}

/// <summary>
/// The rented stash of a trader in the raid's inventory screen: at a trader's zone the key that opens the inventory (Tab) shows his stash next to
/// the gear (decided by the author 2026-11-23, like the stash in the hideout zone). While it is rented you can put things in and take them out;
/// when the 7 days run out you have 7 more days to take things out or to rent again (full access again), nothing can be put in; after that the
/// contents are deleted (server). A trader that was never rented shows an empty stash that takes nothing; a trader who does not offer one (loyalty
/// level below 2) shows the normal inventory. Rented and renewed at the trader's crate (menu "Rented stash"). The list of what is stored is
/// the server's (<c>rentstash/info</c>), what the screen holds when it closes goes back as a whole (<c>rentstash/save</c>).
/// </summary>
internal static class RentStashScreen
{
    private const string Route = "/pro/rentstash/";

    public static bool Active { get; private set; }

    private static string _trader;
    private static string _state = "none";
    private static long _until, _deletes, _price;
    private static long _gameNow; // the game clock of the server at the last answer: the rent counts on raid time, not on the clock of the machine
    private static Stash _stash;
    private static RentGrid _grid;
    private static bool _renting;

    /// <summary>The rented stash of the open inventory at a trader (null when none is loaded): the message window offers it as a target (author 2026-11-26).</summary>
    internal static Stash Stash => _stash;
    internal static ItemController Controller;
    internal static string State => _state;

    /// <summary>One line about the rented stash for the message window.</summary>
    internal static string StatusLine() => StateText(_state, _until, _deletes, ZoneService.TraderName(_trader));

    /// <summary>Sends the content of the rented stash to the server now (the inventory does it when it closes; the message window does it before the messages give an item up).</summary>
    internal static async Task<bool> SaveNow()
    {
        var stash = _stash;
        if (stash == null || _state == "none")
        {
            return true;
        }

        try
        {
            var items = stash.Grid.Items.GroupBy(i => i.Id).Select(g => g.First()).ToArray();
            var flat = JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(items).ToJson());
            await Post("save", new JObject { ["Items"] = flat });
            Plugin.Log("Rented stash saved for the message window (" + items.Length + " item(s)).");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Saving the rented stash for the message window failed: " + e.Message);
            return false;
        }
    }

    /// <summary>The rented stash is loaded (by the TRADER tab of the PRO window or by the game's screen).</summary>
    internal static bool Loaded => _stash != null;

    /// <summary>Items can be put into the rented stash (it is rented and not run out).</summary>
    internal static bool CanPutIn => _stash != null && _state == "active";

    internal static string StateName => _state;

    internal static long RentPrice => _price;

    /// <summary>Lets go of the loaded stash (the window of the PRO window closed it).</summary>
    internal static void Unload()
    {
        if (!Active)
        {
            _stash = null;
            _grid = null;
        }
    }

    /// <summary>
    /// Loads the rented stash of a trader into game objects without any screen (author 2026-12-02: the TRADER tab of the PRO window shows it): the same data and the same objects as the game's screen of it uses,
    /// the window draws the grid and the moves go through the controller of the stash.
    /// </summary>
    internal static async Task<bool> LoadOnly(string traderId)
    {
        if (Active)
        {
            return false;
        }

        var player = GamePlayerOwner.MyPlayer;
        if (player == null || string.IsNullOrEmpty(traderId))
        {
            return false;
        }

        try
        {
            _trader = traderId;
            var reply = await Post("info", null);
            var state = (string)reply["State"] ?? "none";
            _gameNow = (long?)reply["Now"] ?? _gameNow;
            var stash = Singleton<ItemFactory>.Instance.CreateFakeStash();
            var grid = new RentGrid(Guid.NewGuid().ToString(), 10, 10, false, new ItemFilter[0], stash);
            stash.Grids[0] = grid;
            Controller = new ItemController(stash, player.ProfileId, player.Profile.Nickname);
            var seen = new System.Collections.Generic.HashSet<string>();
            var flat = new JArray((reply["Items"] as JArray ?? new JArray()).Where(t => seen.Add((string)t["_id"])));
            if (flat.Count > 0)
            {
                var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(flat.ToString().ParseJsonTo<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<FlatItem>>(), true);
                foreach (var (token, _) in WeaponTable.Roots(flat))
                {
                    if (tree.Items == null || !tree.Items.TryGetValue((string)token["_id"], out var root) || root == null)
                    {
                        continue;
                    }

                    foreach (var part in root.GetAllItems())
                    {
                        part.PinLockState = EItemPinLockState.Free;
                    }

                    stash.Grid.AddAnywhere(root, EErrorHandlingType.Ignore);
                }
            }

            grid.Blocked = state != "active";
            _state = state;
            _until = (long?)reply["Until"] ?? 0;
            _deletes = (long?)reply["Deletes"] ?? 0;
            _price = Plugin.StashRentPrice(TraderLevel.Of(player, traderId)) ?? 0;
            _grid = grid;
            _stash = stash;
            Plugin.Log("TEST trader tab: the rented stash of " + ZoneService.TraderName(traderId) + " is loaded (" + state + ", " + stash.Grid.Items.Count() + " item(s)) - ok.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("The rented stash for the trader tab: " + e.Message);
            _stash = null;
            return false;
        }
    }

    /// <summary>Rents the loaded stash again (the button of the trader tab).</summary>
    internal static async Task<bool> RentFromTab()
    {
        if (_renting || _stash == null || _price <= 0)
        {
            return false;
        }

        _renting = true;
        try
        {
            if (!await RentStash.RentAt(_trader, _price))
            {
                return false;
            }

            var reply = await Post("info", null);
            _state = (string)reply["State"] ?? "active";
            _until = (long?)reply["Until"] ?? 0;
            _gameNow = (long?)reply["Now"] ?? _gameNow;
            _deletes = (long?)reply["Deletes"] ?? 0;
            if (_grid != null)
            {
                _grid.Blocked = _state != "active";
            }

            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Rented stash: renting from the tab failed: " + e.Message);
            return false;
        }
        finally
        {
            _renting = false;
        }
    }

    /// <summary>Opens the inventory with the trader's rented stash; false when it did not open (then the normal inventory is shown).</summary>
    internal static async Task<bool> TryShow(string traderId)
    {
        if (Active || StashScreen.Active)
        {
            return false;
        }

        Active = true;
        StashScreen.Held = true;
        var opened = false;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null || string.IsNullOrEmpty(traderId))
            {
                return false;
            }

            _trader = traderId;
            var reply = await Post("info", null);
            var state = (string)reply["State"] ?? "none";
            var until = (long?)reply["Until"] ?? 0;
            var deletes = (long?)reply["Deletes"] ?? 0;
            _gameNow = (long?)reply["Now"] ?? _gameNow;
            if (state == "none" && Plugin.StashRentPrice(TraderLevel.Of(player, traderId)) == null)
            {
                // no stash yet (loyalty level): the panel still shows, blocked, because the trader's buttons (messages, repair, fast travel, delivery) sit in it
                Plugin.Log("Rented stash: " + ZoneService.TraderName(traderId) + " does not offer a stash yet (loyalty level); the panel shows with his buttons.");
            }

            var stash = Singleton<ItemFactory>.Instance.CreateFakeStash();
            var grid = new RentGrid(Guid.NewGuid().ToString(), 10, 10, false, new ItemFilter[0], stash);
            stash.Grids[0] = grid;
            Controller = new ItemController(stash, player.ProfileId, player.Profile.Nickname);
            var flatToken = reply["Items"] as JArray ?? new JArray();
            // the same item twice (the same id) ends the opening with an exception: a file that holds it is healed here
            var seenIds = new System.Collections.Generic.HashSet<string>();
            var doubles = flatToken.Count;
            flatToken = new JArray(flatToken.Where(t => seenIds.Add((string)t["_id"])));
            if (flatToken.Count != doubles)
            {
                Plugin.Log("TEST rented stash: " + (doubles - flatToken.Count) + " double item(s) of the stored stash were left out - ok.");
            }

            if (flatToken.Count > 0)
            {
                var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(flatToken.ToString().ParseJsonTo<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<FlatItem>>(), true);
                foreach (var (token, _) in WeaponTable.Roots(flatToken))
                {
                    if (tree.Items == null || !tree.Items.TryGetValue((string)token["_id"], out var root) || root == null)
                    {
                        continue;
                    }

                    foreach (var part in root.GetAllItems())
                    {
                        part.PinLockState = EItemPinLockState.Free;
                    }

                    var added = stash.Grid.AddAnywhere(root, EErrorHandlingType.Ignore);
                    if (added.Failed)
                    {
                        Plugin.LogError("Rented stash: no room for " + root.TemplateId + ": " + added.Error);
                    }
                }
            }

            grid.Blocked = state != "active"; // after the items are laid in: blocked means nothing new goes in
            _state = state;
            _until = until;
            _deletes = deletes;
            _price = Plugin.StashRentPrice(TraderLevel.Of(player, traderId)) ?? 0;
            _grid = grid;
            _stash = stash;
            StatsGuard.Begin(player.Profile);
            opened = true;

            var owner = player.GetComponent<GamePlayerOwner>() ?? UnityEngine.Object.FindObjectOfType<GamePlayerOwner>();
            var method = owner?.GetType().GetMethod("ShowInventoryScreenLoot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null)
            {
                Plugin.LogError("Rented stash: ShowInventoryScreenLoot not found.");
                StatsGuard.End();
                _stash = null;
                opened = false;
                return false;
            }

            Action closed = Closed;
            method.Invoke(owner, new object[] { stash, closed, false });
            Plugin.Log("Rented stash of " + ZoneService.TraderName(traderId) + " opened (" + state + ", " + stash.Grid.Items.Count() + " item(s)).");
            Plugin.Instance.StartCoroutine(BuildBar());
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Rented stash failed: " + e);
            if (opened)
            {
                StatsGuard.End();
            }

            _stash = null;
            opened = false;
            return false;
        }
        finally
        {
            if (!opened)
            {
                Active = false;
                StashScreen.Release();
            }
        }
    }

    private static string StateText(string state, long until, long deletes, string trader)
    {
        var now = _gameNow > 0 ? _gameNow : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        switch (state)
        {
            case "active":
                return trader + "'s rented stash: " + Span(until - now) + " left" + RealTime.Note(until - now) + ".";
            case "grace":
                return trader + "'s rented stash ran out: take things out within " + Span(deletes - now) + " or rent it again (full access). Nothing can be put in.";
            default:
                return trader + "'s stash is not rented: nothing can be put in. Rent it at the trader's menu.";
        }
    }

    internal static string Span(long seconds)
    {
        if (seconds <= 0)
        {
            return "0 h";
        }

        return seconds >= 86400 ? seconds / 86400 + " d " + seconds % 86400 / 3600 + " h" : seconds / 3600 + " h";
    }

    private static async void Closed()
    {
        var stash = _stash;
        if (stash == null)
        {
            Active = false;
            StashScreen.Release();
            return;
        }

        try
        {
            StatsGuard.Revert();
            if (_state != "none")
            {
                var items = stash.Grid.Items.GroupBy(i => i.Id).Select(g => g.First()).ToArray(); // an item the grid lists twice is saved once
                var flat = JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(items).ToJson());
                await Post("save", new JObject { ["Items"] = flat });
                Plugin.Log("Rented stash saved (" + items.Length + " item(s)" + (items.Length != stash.Grid.Items.Count() ? ", " + (stash.Grid.Items.Count() - items.Length) + " double(s) left out" : "") + ").");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Saving the rented stash failed: " + e.Message);
            NotificationGate.Warn("The rented stash could not be saved: " + e.Message);
        }
        finally
        {
            StatsGuard.End();
            if (_bar != null)
            {
                UnityEngine.Object.Destroy(_bar);
                _bar = null;
            }

            if (_bedBar != null)
            {
                UnityEngine.Object.Destroy(_bedBar);
                _bedBar = null;
            }

            if (_actionsBar != null)
            {
                UnityEngine.Object.Destroy(_actionsBar);
                _actionsBar = null;
            }

            _stash = null;
            _grid = null;
            Active = false;
            StashScreen.Release();
        }
    }

    // ---------------------------------------------------------------- the bar with the status and the button to rent

    private static GameObject _bar;
    private static TextMeshProUGUI _label, _buttonLabel;
    private static Button _button;

    private static IEnumerator BuildBar()
    {
        SimpleStashPanel panel = null;
        var deadline = Time.realtimeSinceStartup + 3f;
        while (Time.realtimeSinceStartup < deadline && _stash != null)
        {
            panel = PanelLocator.Find();
            if (panel != null)
            {
                break;
            }

            yield return null;
        }

        if (panel == null || _stash == null)
        {
            Plugin.Log("Rented stash: the stash panel of the inventory was not found, no rent bar.");
            yield break;
        }

        yield return null; // the panel lays itself out first
        try
        {
            if (_bar != null)
            {
                UnityEngine.Object.Destroy(_bar);
            }

            var font = panel._containerName;
            _bar = Il2.Go("ProRentBar", typeof(RectTransform));
            var rect = (RectTransform)_bar.transform;
            rect.SetParent(panel.transform, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(0f, 44f);
            _bar.AddComponent<Image>().color = new Color(0.07f, 0.08f, 0.08f, 0.97f);

            _label = NewText("Status", rect, font, 14f, new Color32(231, 229, 212, 255), TextAlignmentOptions.MidlineLeft);
            var labelRect = (RectTransform)_label.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.offsetMin = new Vector2(10f, 2f);
            labelRect.offsetMax = new Vector2(-220f, -2f);
            _label.enableWordWrapping = true;
            _label.raycastTarget = false;

            var buttonObject = Il2.Go("Rent", typeof(RectTransform));
            var buttonRect = (RectTransform)buttonObject.transform;
            buttonRect.SetParent(rect, false);
            buttonRect.anchorMin = new Vector2(1f, 0f);
            buttonRect.anchorMax = new Vector2(1f, 1f);
            buttonRect.pivot = new Vector2(1f, 0.5f);
            buttonRect.offsetMin = new Vector2(-210f, 6f);
            buttonRect.offsetMax = new Vector2(-6f, -6f);
            var image = buttonObject.AddComponent<Image>();
            image.color = new Color32(197, 160, 72, 255);
            _button = buttonObject.AddComponent<Button>();
            _button.targetGraphic = image;
            _button.onClick.AddListener(() => _ = RentNow());
            _buttonLabel = NewText("Label", buttonRect, font, 13f, new Color32(20, 20, 20, 255), TextAlignmentOptions.Center);
            var buttonLabelRect = (RectTransform)_buttonLabel.transform;
            buttonLabelRect.anchorMin = Vector2.zero;
            buttonLabelRect.anchorMax = Vector2.one;
            buttonLabelRect.offsetMin = Vector2.zero;
            buttonLabelRect.offsetMax = Vector2.zero;
            _buttonLabel.raycastTarget = false;

            rect.SetAsLastSibling();
            RefreshBar();
            BuildBedBar(panel, font);
            BuildActionsBar(panel, font);
            Plugin.Log("Rented stash: rent bar built over " + panel.name + " (" + ((RectTransform)panel.transform).rect.size + ").");
        }
        catch (Exception e)
        {
            Plugin.LogError("Rented stash: building the rent bar failed: " + e);
        }
    }

    // ---------------------------------------------------------------- the bar with the bed of the trader (sleeping)

    private static GameObject _bedBar;
    private static TextMeshProUGUI _bedLabel;
    private static long? _bedRate;
    private static double _sleepHours = 4;
    private static bool _sleeping;
    private static readonly List<(Button Button, TextMeshProUGUI Label, Func<double> Hours, Func<string> Title, bool Sleeps)> BedButtons =
        new List<(Button, TextMeshProUGUI, Func<double>, Func<string>, bool)>();

    private static void BuildBedBar(SimpleStashPanel panel, TextMeshProUGUI font)
    {
        BedButtons.Clear();
        var player = GamePlayerOwner.MyPlayer;
        _bedRate = player == null ? null : Plugin.BedPrice(TraderLevel.Of(player, _trader));
        if (_bedRate == null)
        {
            return; // no bed at this trader (yet)
        }

        if (_bedBar != null)
        {
            UnityEngine.Object.Destroy(_bedBar);
        }

        _bedBar = Il2.Go("ProBedBar", typeof(RectTransform));
        var rect = (RectTransform)_bedBar.transform;
        rect.SetParent(panel.transform, false);
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = Vector2.zero;
        rect.sizeDelta = new Vector2(0f, 78f);
        _bedBar.AddComponent<Image>().color = new Color(0.07f, 0.08f, 0.08f, 0.97f);

        _bedLabel = NewText("Status", rect, font, 13f, new Color32(231, 229, 212, 255), TextAlignmentOptions.MidlineLeft);
        var labelRect = (RectTransform)_bedLabel.transform;
        labelRect.anchorMin = new Vector2(0f, 0.5f);
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(10f, 0f);
        labelRect.offsetMax = new Vector2(-10f, -2f);
        _bedLabel.enableWordWrapping = true;
        _bedLabel.raycastTarget = false;

        var row = Il2.Go("Buttons", typeof(RectTransform));
        var rowRect = (RectTransform)row.transform;
        rowRect.SetParent(rect, false);
        rowRect.anchorMin = Vector2.zero;
        rowRect.anchorMax = new Vector2(1f, 0.5f);
        rowRect.offsetMin = new Vector2(6f, 4f);
        rowRect.offsetMax = new Vector2(-6f, -2f);
        var layout = row.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 6f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = true;

        void Add(Func<string> title, Func<double> hours, Action click, bool sleeps, float weight)
        {
            var go = Il2.Go("Button", typeof(RectTransform));
            go.transform.SetParent(rowRect, false);
            var image = go.AddComponent<Image>();
            image.color = new Color32(197, 160, 72, 255);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() => click());
            var element = go.AddComponent<LayoutElement>();
            element.flexibleWidth = weight;
            var label = NewText("Label", (RectTransform)go.transform, font, 12f, new Color32(20, 20, 20, 255), TextAlignmentOptions.Center);
            var labelBox = (RectTransform)label.transform;
            labelBox.anchorMin = Vector2.zero;
            labelBox.anchorMax = Vector2.one;
            labelBox.offsetMin = Vector2.zero;
            labelBox.offsetMax = Vector2.zero;
            label.raycastTarget = false;
            BedButtons.Add((button, label, hours, title, sleeps));
        }

        Add(() => "UNTIL 07:00", () => HoursToClock(7), () => _ = SleepNow(HoursToClock(7)), true, 2f);
        Add(() => "UNTIL 22:00", () => HoursToClock(22), () => _ = SleepNow(HoursToClock(22)), true, 2f);
        Add(() => "-1 H", () => 0, () => { _sleepHours = Math.Max(1, _sleepHours - 1); RefreshBed(); }, false, 1f);
        Add(() => "SLEEP " + _sleepHours + " H", () => _sleepHours, () => _ = SleepNow(_sleepHours), true, 2f);
        Add(() => "+1 H", () => 0, () => { _sleepHours = Math.Min(12, _sleepHours + 1); RefreshBed(); }, false, 1f);
        rect.SetAsLastSibling();
        RefreshBed();
    }

    /// <summary>Hours of sleep until the next time of day, or 0 when the clock of the raid is not there.</summary>
    private static double HoursToClock(int hour)
    {
        var now = RaidClock.Now();
        return now.HasValue ? RestWindow.HoursUntil(now.Value, hour) : 0;
    }

    private static long BedCost(double hours) => _bedRate == null ? 0 : (long)Math.Round(hours * _bedRate.Value);

    private static void RefreshBed()
    {
        if (_bedBar == null || _bedLabel == null)
        {
            return;
        }

        var player = GamePlayerOwner.MyPlayer;
        var money = player == null ? 0 : FastTravel.CarriedRoubles(player);
        var now = RaidClock.Now();
        var energy = player == null ? null : RestWindow.Need(player, "Energy");
        var hydration = player == null ? null : RestWindow.Need(player, "Hydration");
        _bedLabel.text = "Bed: " + RentStash.Money(_bedRate ?? 0) + " roubles per hour (you carry " + RentStash.Money(money) + "). Time " + (now.HasValue ? now.Value.ToString("HH:mm") : "?")
            + ", energy " + (energy.HasValue ? Math.Round(energy.Value.Current) + "/" + Math.Round(energy.Value.Max) : "?")
            + ", hydration " + (hydration.HasValue ? Math.Round(hydration.Value.Current) + "/" + Math.Round(hydration.Value.Max) : "?") + ".";
        foreach (var (button, label, hours, title, sleeps) in BedButtons)
        {
            if (button == null || label == null)
            {
                continue;
            }

            if (!sleeps)
            {
                label.text = title();
                button.interactable = !_sleeping;
                continue;
            }

            var needed = hours();
            var cost = BedCost(needed);
            label.text = _sleeping ? "..." : title() + "\n" + RentStash.Money(cost) + " roubles";
            button.interactable = !_sleeping && needed > 0 && money >= cost;
        }
    }

    private static async Task SleepNow(double hours)
    {
        if (_sleeping || hours <= 0 || _stash == null)
        {
            return;
        }

        _sleeping = true;
        RefreshBed();
        try
        {
            if (await RestWindow.SleepAt(_trader, hours))
            {
                // the hours slept moved the end of the rental closer: the state of the stash may have changed
                var reply = await Post("info", null);
                _state = (string)reply["State"] ?? _state;
                _until = (long?)reply["Until"] ?? _until;
                _gameNow = (long?)reply["Now"] ?? _gameNow;
                _deletes = (long?)reply["Deletes"] ?? _deletes;
                if (_grid != null)
                {
                    _grid.Blocked = _state != "active";
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Rented stash: sleeping from the bar failed: " + e.Message);
        }
        finally
        {
            _sleeping = false;
            RefreshBed();
            RefreshBar();
            _ = RefreshActionsAsync();
        }
    }
    // ---------------------------------------------------------------- the bar with the trader's other buttons

    private static GameObject _actionsBar;
    private static TextMeshProUGUI _repairLabel;
    private static Button _repairButton, _stashDeliveryButton;
    private static bool _repairing;
    private static int _damaged;
    private static long _repairPrice;

    /// <summary>The trader whose rented stash is open (or was opened last).</summary>
    internal static string TraderId => _trader;

    /// <summary>The item lies in the rented stash that is open right now (a few steps up through its parents).</summary>
    internal static bool Holds(Item item)
    {
        var stash = _stash;
        var current = item;
        for (var steps = 0; stash != null && current != null && steps < 40; steps++)
        {
            if (Il2.Same(current, stash))
            {
                return true;
            }

            current = current.Parent?.Container?.ParentItem;
        }

        return false;
    }
    /// <summary>The items in the open stash (roots), for the delivery service from the trader's stash; nothing when the stash cannot be taken from.</summary>
    internal static List<(Item Item, string Container)> StashItems()
    {
        var list = new List<(Item, string)>();
        if (_stash != null && _state != "none")
        {
            foreach (var item in _stash.Grid.Items.ToList())
            {
                if (!LocalTrade.HasThingsInside(item))
                {
                    list.Add((item, "Trader stash"));
                }
            }
        }

        return list;
    }

    /// <summary>Takes a root item out of the open stash (the delivery sends it on).</summary>
    internal static async Task<bool> DiscardFromStash(Item item)
    {
        var controller = _stash?.Owner as ItemController;
        if (controller == null)
        {
            return false;
        }

        return await ItemMove.Discard(item, controller, "Rented stash");
    }

    /// <summary>A delivery that could not be sent: the item goes back into the stash.</summary>
    internal static Task<bool> PutBackIntoStash(Item item)
    {
        if (_stash == null)
        {
            return Task.FromResult(false);
        }

        var added = _stash.Grid.AddAnywhere(item, EErrorHandlingType.Ignore);
        return Task.FromResult(!added.Failed);
    }

    private static void BuildActionsBar(SimpleStashPanel panel, TextMeshProUGUI font)
    {
        if (_actionsBar != null)
        {
            UnityEngine.Object.Destroy(_actionsBar);
        }

        _actionsBar = Il2.Go("ProActionsBar", typeof(RectTransform));
        var rect = (RectTransform)_actionsBar.transform;
        rect.SetParent(panel.transform, false);
        rect.anchorMin = new Vector2(0f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(0.5f, 0f);
        rect.anchoredPosition = new Vector2(0f, _bedBar != null ? 78f : 0f);
        rect.sizeDelta = new Vector2(0f, 46f);
        _actionsBar.AddComponent<Image>().color = new Color(0.07f, 0.08f, 0.08f, 0.97f);
        var layout = _actionsBar.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = 5f;
        layout.padding = new RectOffset(6, 6, 4, 4);
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = true;

        Button Add(string text, Action click, out TextMeshProUGUI label)
        {
            var go = Il2.Go("Button", typeof(RectTransform));
            go.transform.SetParent(rect, false);
            var image = go.AddComponent<Image>();
            image.color = new Color32(197, 160, 72, 255);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() => click());
            label = NewText("Label", (RectTransform)go.transform, font, 11f, new Color32(20, 20, 20, 255), TextAlignmentOptions.Center);
            var box = (RectTransform)label.transform;
            box.anchorMin = Vector2.zero;
            box.anchorMax = Vector2.one;
            box.offsetMin = new Vector2(2f, 0f);
            box.offsetMax = new Vector2(-2f, 0f);
            label.raycastTarget = false;
            label.text = text;
            return button;
        }

        Add("MESSAGES", () => ZoneService.ShowMessages(), out _);
        if (Plugin.FastTravelEnabled)
        {
            Add("FAST\nTRAVEL", () => FastTravel.Open(), out _);
        }

        if (Plugin.DeliveryEnabled)
        {
            Add("DELIVER FROM\nINVENTORY", () => Delivery.Open(_trader, false), out _);
            _stashDeliveryButton = Add("DELIVER FROM\nSTASH", () => Delivery.Open(_trader, true), out _);
        }

        _repairButton = Add("REPAIR ALL", () => _ = RepairNow(), out _repairLabel);
        Add("REPAIR\nSHOP", () => RepairStation.Open(true), out _);
        rect.SetAsLastSibling();
        _ = RefreshActionsAsync();
    }

    /// <summary>The repair button shows how many carried things are damaged and what repairing them costs.</summary>
    private static async Task RefreshActionsAsync()
    {
        try
        {
            var summary = await RepairStation.ShopSummary();
            _damaged = summary.Count;
            _repairPrice = summary.Price;
        }
        catch (Exception e)
        {
            Plugin.LogError("Rented stash: reading the repair prices failed: " + e.Message);
        }

        if (_actionsBar == null || _repairLabel == null)
        {
            return;
        }

        var player = GamePlayerOwner.MyPlayer;
        var money = player == null ? 0 : FastTravel.CarriedRoubles(player);
        _repairLabel.text = _repairing ? "..." : _damaged == 0 ? "REPAIR ALL\nnothing damaged" : "REPAIR ALL\n" + _damaged + " item(s), " + RentStash.Money(_repairPrice);
        _repairButton.interactable = !_repairing && _damaged > 0 && money >= _repairPrice;
        if (_stashDeliveryButton != null)
        {
            _stashDeliveryButton.interactable = _state != "none" && _stash != null && _stash.Grid.Items.Any();
        }
    }

    private static async Task RepairNow()
    {
        if (_repairing)
        {
            return;
        }

        _repairing = true;
        await RefreshActionsAsync();
        try
        {
            await RepairStation.ShopRepairAll();
        }
        catch (Exception e)
        {
            Plugin.LogError("Rented stash: repairing from the bar failed: " + e.Message);
        }
        finally
        {
            _repairing = false;
            await RefreshActionsAsync();
            RefreshBed();
            RefreshBar();
        }
    }
    private static TextMeshProUGUI NewText(string name, RectTransform parent, TextMeshProUGUI font, float size, Color color, TextAlignmentOptions alignment)
    {
        var go = Il2.Go(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        var text = go.AddComponent<TextMeshProUGUI>();
        if (font != null)
        {
            text.font = font.font;
            text.fontSharedMaterial = font.fontSharedMaterial;
        }

        text.fontSize = size;
        text.color = color;
        text.alignment = alignment;
        return text;
    }

    private static void RefreshBar()
    {
        if (_bar == null || _label == null)
        {
            return;
        }

        var trader = ZoneService.TraderName(_trader);
        var now = _gameNow > 0 ? _gameNow : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var player = GamePlayerOwner.MyPlayer;
        var money = player == null ? 0 : FastTravel.CarriedRoubles(player);
        switch (_state)
        {
            case "active":
                _label.text = trader + ": rented, " + Span(_until - now) + " left" + RealTime.Note(_until - now) + ".";
                break;
            case "grace":
                _label.text = trader + ": the rental ran out. Take things out within " + Span(_deletes - now) + " or rent again. Nothing can be put in.";
                break;
            default:
                _label.text = _price > 0 ? trader + ": not rented. Nothing can be put in." : trader + ": no stash yet (from loyalty level 2). Nothing can be put in.";
                break;
        }

        var action = _state == "active" ? "EXTEND 7 DAYS" : _state == "grace" ? "RENT AGAIN 7 DAYS" : "RENT 7 DAYS";
        _buttonLabel.text = _renting ? "..." : _price > 0 ? action + "\n" + RentStash.Money(_price) + " roubles" : "NOT OFFERED";
        _button.interactable = !_renting && _price > 0 && money >= _price;
        if (_price > 0 && money < _price)
        {
            _label.text += " (you carry " + RentStash.Money(money) + " of " + RentStash.Money(_price) + " roubles)";
        }
    }

    private static async Task RentNow()
    {
        if (_renting || _stash == null || _price <= 0)
        {
            return;
        }

        _renting = true;
        RefreshBar();
        try
        {
            if (!await RentStash.RentAt(_trader, _price))
            {
                return;
            }

            var reply = await Post("info", null);
            _state = (string)reply["State"] ?? "active";
            _until = (long?)reply["Until"] ?? 0;
            _gameNow = (long?)reply["Now"] ?? _gameNow;
            _deletes = (long?)reply["Deletes"] ?? 0;
            if (_grid != null)
            {
                _grid.Blocked = _state != "active"; // items can be put in again
            }

            Plugin.Log("Rented stash of " + ZoneService.TraderName(_trader) + " rented from the bar (" + _state + ").");
            _ = RefreshActionsAsync();
        }
        catch (Exception e)
        {
            Plugin.LogError("Rented stash: renting from the bar failed: " + e.Message);
        }
        finally
        {
            _renting = false;
            RefreshBar();
        }
    }
    private static async Task<JObject> Post(string route, JObject body)
    {
        body = body ?? new JObject();
        body["TraderId"] = _trader;
        var reply = await ProServer.Ask(Route + route, body.ToString(Formatting.None));
        if (!((bool?)reply["Ok"] ?? false))
        {
            throw new Exception((string)reply["Error"] ?? "no reply");
        }

        return reply;
    }
}
