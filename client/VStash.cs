using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using Newtonsoft.Json.Linq;
using Diz.LanguageExtensions;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The virtual stash window (notes/PLAN-VirtuellerStash.md): the stash and what the player carries in one window of our own. The stash is loaded like a parts source
/// (<see cref="StashScreen.OpenForParts"/>): the items are objects of the game, but no screen of the game shows them. Every action is checked with the game's own
/// simulation, applied through <see cref="ItemMove"/>, sent to the server with <see cref="StashScreen.SyncNow"/>, and the window is drawn again.
/// Opened with Ctrl + F9 (Esc or CLOSE shuts it). Drag to move or stack, drag onto a case to put it in, R turns while dragging, right click for the menu.
/// </summary>
public static partial class VStash
{
    private const string CanvasName = "PRO virtual stash";
    private static BepInEx.Configuration.ConfigEntry<int> _cellSetting;

    /// <summary>The size of a cell in the window (setting "Stash Window" / "Cell Pixels").</summary>
    internal static float CellSize => _cellSetting != null ? _cellSetting.Value : 50f;

    private const int GearCells = 8;
    private static GameObject _canvas;
    private static RectTransform _menu;
    private static Stash _stash;
    private static bool _loading, _busy;

    private static BepInEx.Configuration.ConfigEntry<bool> _raidWindow;

    /// <summary>The inventory key and the loot screens of a raid open this window instead of the screens of the game (setting "Stash Window" / "Window In Raid"; off gives the game's own screens back).</summary>
    internal static bool RaidWindowOn
    {
        get
        {
            _raidWindow ??= Plugin.Instance.Config.Bind("Stash Window", "Window In Raid", true, "The inventory key and the loot screens (bodies, containers) in a raid open the PRO window instead of the screens of the game. Off: the game's own screens.");
            return _raidWindow.Value;
        }
    }

    /// <summary>An item that is in the hands (or part of what is in the hands): it must be put away first.</summary>
    /// <summary>A weapon (or what holds the item in the hands) is taken out of the hands by itself: the hands go empty, then the move goes on.</summary>
    internal static async Task<bool> ReleaseHands(Item item)
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return true;
        }

        if (!HandsFree("putting away " + item.ShortName.Localized()))
        {
            return false;
        }

        try
        {
            player.SetEmptyHands(_ => { }); // empty hands the game's own way: the weapon is put away with its animation
            for (var wait = 0; wait < 30 && InHands(item); wait++)
            {
                await Task.Delay(100);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the hands could not be emptied: " + e.Message);
        }

        var free = !InHands(item);
        Plugin.Log("TEST virtual stash: " + item.ShortName.Localized() + " taken out of the hands - " + (free ? "ok." : "it stayed."));
        return free;
    }

    /// <summary>
    /// The hands are busy (healing, eating, reloading, changing a part, taking out or putting away): the text for the notification, or null when they are free.
    /// What wants the hands then is not done and the window stays open (author 2026-12-11).
    /// </summary>
    internal static string HandsBusy()
    {
        try
        {
            var hands = GamePlayerOwner.MyPlayer?.HandsController;
            if (hands == null || !Plugin.IsInRaid())
            {
                return null;
            }

            if (hands.Item is Meds || hands.Item is FoodDrink)
            {
                return "Your hands are busy (" + hands.Item.ShortName.Localized() + ").";
            }

            if (!hands.CanRemove() || hands.IsInInteractionStrictCheck())
            {
                return "Your hands are busy right now.";
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Hands busy check: " + e.Message);
        }

        return null;
    }

    /// <summary>The check before something that needs the hands: false and a notification when they are busy.</summary>
    internal static bool HandsFree(string what)
    {
        var busy = HandsBusy();
        if (busy == null)
        {
            return true;
        }

        NotificationGate.Warn(busy);
        Plugin.Log("TEST hands busy: " + what + " not done, " + busy);
        return false;
    }

    internal static bool InHands(Item item)
    {
        try
        {
            var hands = GamePlayerOwner.MyPlayer?.HandsController?.Item;
            return hands != null && (ReferenceEquals(hands, item) || item.GetAllItems().Contains(hands));
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>What the right column shows: the stash (menu, hideout), what is looted (a body, a container in a raid) or nothing (the inventory key in a raid).</summary>
    private enum Mode { Stash, Loot, Plain }

    private static Mode _mode;
    private static int _openFrame;
    private static float _openedAt;
    private static CompoundItem _loot;
    private static Action _exitAction;

    /// <summary>The window is open and has something to draw.</summary>
    private static bool Alive => _canvas != null && (_stash != null || _mode != Mode.Stash);

    /// <summary>Sends what changed in the stash (nothing to send in a raid: the stash is not there).</summary>
    private static async Task SyncStash()
    {
        // only in the zones (hideout, trader) and in the main menu a change goes to the server at once; elsewhere (the loot of the world) it waits until the window closes - that took the lag away (author 2026-12-03)
        var player = GamePlayerOwner.MyPlayer;
        if (Plugin.IsInRaid() && player != null && !ZoneService.PlayerInHideoutZone(player) && !ZoneService.TraderZoneAt(player, out _))
        {
            return;
        }

        if (_stash != null)
        {
            await StashScreen.SyncNow(_stash);
        }

        await PushGear(); // the stash first (what left the gear is there then), then the worn gear
        if (RentOn())
        {
            await RentStashScreen.SaveNow(); // the rented stash of the trader
        }
    }

    private static string _gearSent;

    /// <summary>
    /// The worn gear goes to the server after every change in the hideout and in a raid (in the main menu every move goes to the server first anyway): a crash then loses nothing of what is carried.
    /// Only when it changed since the last time.
    /// </summary>
    internal static async Task PushGear()
    {
        try
        {
            var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
            if (equipment == null || GamePlayerOwner.MyPlayer == null)
            {
                return;
            }

            var flat = Singleton<ItemFactory>.Instance.TreeToFlatItems(new Item[] { equipment }).ToJson();
            if (flat == _gearSent)
            {
                return;
            }

            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/gear/sync", "{\"Items\":" + flat + "}"));
            if ((bool?)reply["Ok"] == true)
            {
                _gearSent = flat;
                Plugin.Log("TEST gear sync: the worn gear is on the server - ok.");
                WishCameIn(equipment);
            }
            else
            {
                Plugin.Log("Gear sync: the server refused: " + (string)reply["Error"]);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Gear sync failed: " + e.Message);
        }
    }

    /// <summary>The item lies in what is looted (a body, a container).</summary>
    private static bool InLoot(Item item)
    {
        if (_loot == null)
        {
            return false;
        }

        var current = item;
        for (var steps = 0; current != null && steps < 40; steps++)
        {
            if (ReferenceEquals(current, _loot))
            {
                return true;
            }

            current = current.CurrentAddress?.Container?.ParentItem;
        }

        return false;
    }

    /// <summary>The grids on the other side of the carried gear: the stash, or what is looted.</summary>
    private static List<Grid> OtherGrids()
    {
        if (RentOn())
        {
            return new List<Grid> { RentStashScreen.Stash.Grid }; // at a trader the other side is the rented stash
        }

        if (_stash != null)
        {
            return new List<Grid> { _stash.Grid };
        }

        var grids = new List<Grid>();
        if (_loot != null)
        {
            foreach (var part in _loot.GetAllItems().OfType<CompoundItem>())
            {
                // the secure container of a body is not shown and cannot be looted: nothing is put into it (an unloaded magazine went in there and was lost)
                if (part.Grids != null && !(part is Weapon) && !InSecureContainer(part))
                {
                    grids.AddRange(part.Grids);
                }
            }
        }

        return grids;
    }

    private static bool InSecureContainer(Item item)
    {
        var current = item;
        for (var steps = 0; current != null && steps < 40; steps++)
        {
            if (current.CurrentAddress is SlotItemAddress slotAddress && slotAddress.Container != null && slotAddress.Container.ID == "SecuredContainer")
            {
                return true;
            }

            current = current.CurrentAddress?.Container?.ParentItem;
        }

        return false;
    }

    internal static readonly List<VStashBlock> Blocks = new List<VStashBlock>();
    internal static readonly Dictionary<string, Item> Items = new Dictionary<string, Item>();

    internal static bool Busy => _busy;

    internal static bool IsOpen => _canvas != null || _loading;

    /// <summary>Every frame (LateUpdate): the raid keeps hiding the pointer, the window needs it.</summary>
    internal static void LateTick()
    {
        if (_canvas != null)
        {
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }
    }

    private static void Listen(bool on)
    {
        try
        {
            UIEventSystem.Instance.SetTemporaryStatus(on);
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: could not switch the interface's mouse: " + e.Message);
        }
    }

    internal static void Redraw()
    {
        // several calls in one frame draw the window once (it took up to half a second each time, author 2026-12-03: laggy)
        if (Alive)
        {
            _redrawPending = true;
        }
    }

    private static bool _redrawPending;
    private static GameObject _heldCanvas;

    /// <summary>The window is not taken down when it closes (author 2026-12-03): the shell stays in memory, hidden, with the kept grid of the trader offers; the next opening takes it again and builds only what is under the bar.</summary>
    private static void HoldCanvas()
    {
        if (_canvas == null)
        {
            return;
        }

        try
        {
            ParkOffers();
            if (_column != null)
            {
                for (var i = _column.childCount - 1; i >= 1; i--)
                {
                    var gone = _column.GetChild(i).gameObject;
                    gone.SetActive(false);
                    UnityEngine.Object.Destroy(gone);
                }
            }

            for (var i = _canvas.transform.childCount - 1; i >= 0; i--)
            {
                var overlay = _canvas.transform.GetChild(i).gameObject;
                if (overlay.name.StartsWith("box ", StringComparison.Ordinal) || overlay.name.StartsWith("inspect ", StringComparison.Ordinal) || overlay.name == "name tip" || overlay.name == "drop frame")
                {
                    overlay.SetActive(false);
                    UnityEngine.Object.Destroy(overlay);
                }
            }

            _tip = null;
            _frame = null;
            _canvas.SetActive(false);
            _heldCanvas = _canvas;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: keeping the window failed: " + e.Message);
            UnityEngine.Object.Destroy(_canvas);
        }

        _canvas = null;
    }
    private static RectTransform _column;
    private static string _headKey;

    /// <summary>What the bar of the window shows: when it is the same as at the last drawing, the bar stays.</summary>
    private static string HeadKey()
    {
        return _tab + "|" + _mode + "|" + SeeThrough + "|" + ZoneAvailable() + "|" + (Time.unscaledTime - _exitArmedAt < 6f) + "|" + string.Join(",", Tabs.Select(x => (x.Label?.Invoke() ?? x.Name) + ":" + x.Available()));
    }
    private static bool _itemsPending;

    /// <summary>After a change of items (a move, a stack, a load ...): only the grids whose content changed are drawn again, the window stays (author 2026-12-03: drawing all of it took half a second).</summary>
    private static void RedrawItems()
    {
        if (_canvas != null)
        {
            _itemsPending = true;
        }
    }

    /// <summary>What is in a grid or slot, as text: when it differs from the text at the last drawing, that place is drawn again.</summary>
    private static string ContentSig(VStashBlock block)
    {
        try
        {
            if (block.Grid != null)
            {
                return string.Join(";", block.Grid.Items.Select(i => ItemSig(i) + (i.CurrentAddress is GridItemAddress at ? "@" + at.LocationInGrid.x + "," + at.LocationInGrid.y + "," + (int)at.LocationInGrid.r : "") + (Unsearched(i) ? "?" : "")).OrderBy(s => s, StringComparer.Ordinal));
            }

            var item = block.Slot?.ContainedItem;
            return item == null ? "" : ItemSig(item);
        }
        catch (Exception)
        {
            return "?" + Time.frameCount; // never equal: it is drawn again
        }
    }

    private static string ItemSig(Item item)
    {
        var text = item.Id + "|" + item.StackObjectsCount + "|" + (int)item.PinLockState;
        // folded or unfolded (a stock, a bag): the size changes and the picture is another one (author 2026-12-05: it stayed the old one)
        var size = item.CalculateCellSize();
        text += "|" + size.X + "x" + size.Y + (ItemManipulator.CanFold(item, out var foldable) && foldable.Folded ? "f" : "");
        var fill = FillOf(item);
        if (fill != null)
        {
            text += "|" + fill.Value.Text;
        }

        if (item is Weapon weapon)
        {
            text += "|" + string.Join(",", weapon.GetAllItems().Select(i => i.Id + (i is Magazine m ? ":" + m.Count : "")));
        }

        return text;
    }

    /// <summary>Draws again the grids whose content changed. False when more than a grid changed (a slot, a container, an opened box ...): then the whole window is drawn.</summary>
    private static bool RefreshBlocks()
    {
        if (_tab != 0 || InspectIsOpen || _canvas == null)
        {
            return false;
        }

        var changed = new List<VStashBlock>();
        foreach (var block in Blocks)
        {
            if (block == null)
            {
                return false;
            }

            var now = ContentSig(block);
            if (now == block.Sig)
            {
                continue;
            }

            if (block.Grid == null)
            {
                return false; // a slot of the gear changed: its name and the containers around it change too
            }

            changed.Add(block);
        }

        // first everything that is gone from all changed places, then the drawing: an item that moved from one changed grid to the other keeps its entry (Ctrl + click did nothing after a move)
        foreach (var block in changed)
        {
            foreach (var box in block.GetComponentsInChildren<VStashBox>(true).Where(b => b != null && b.Home == block).ToList())
            {
                Items.Remove(box.Id);
                AllBoxes.Remove(box);
                box.gameObject.SetActive(false);
                UnityEngine.Object.Destroy(box.gameObject);
            }
        }

        foreach (var block in changed)
        {
            foreach (var inside in block.Grid.Items.ToList())
            {
                Draw(block, inside);
            }

            block.Sig = ContentSig(block);
        }

        if (OpenBoxes.Any(id => !Items.TryGetValue(id, out var open) || open.CurrentAddress == null))
        {
            return false; // an opened container left: its window goes
        }

        ApplyFilter();
        Plugin.Log("TEST window refreshed: " + changed.Count + " grid(s) drawn again instead of the whole window.");
        return true;
    }
    private static long _lastTabMs, _lastShellMs;

    /// <summary>A ring of dots that turns on the tile of an item (the magazine that is being loaded); the window is drawn anew when the process is done.</summary>
    private static void ShowSpinner(string id)
    {
        var tile = AllBoxes.FirstOrDefault(b => b != null && b.Id == id && !b.Handle);
        if (tile == null)
        {
            return;
        }

        var ring = MessagesPanel.Node((RectTransform)tile.transform, "spinner");
        ring.anchorMin = ring.anchorMax = ring.pivot = new Vector2(0.5f, 0.5f);
        ring.anchoredPosition = Vector2.zero;
        ring.sizeDelta = new Vector2(30f, 30f);
        var back = MessagesPanel.Node((RectTransform)tile.transform, "spinner back");
        back.anchorMin = Vector2.zero;
        back.anchorMax = Vector2.one;
        back.offsetMin = back.offsetMax = Vector2.zero;
        var veil = back.gameObject.AddComponent<Image>();
        veil.color = new Color32(0, 0, 0, 120);
        veil.raycastTarget = false;
        ring.SetAsLastSibling();
        for (var dot = 0; dot < 8; dot++)
        {
            var part = MessagesPanel.Node(ring, "dot");
            part.anchorMin = part.anchorMax = part.pivot = new Vector2(0.5f, 0.5f);
            var angle = dot * Mathf.PI / 4f;
            part.anchoredPosition = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * 11f;
            part.sizeDelta = new Vector2(5f, 5f);
            var image = part.gameObject.AddComponent<Image>();
            image.color = new Color(1f, 1f, 1f, 0.15f + 0.85f * dot / 7f);
            image.raycastTarget = false;
        }

        ring.gameObject.AddComponent<VStashSpin>();
    }

    /// <summary>The spinner on a tile, and a moment for the window to draw it before the work starts.</summary>
    private static async Task SpinNow(string id)
    {
        ShowSpinner(id);
        await Task.Delay(150);
    }

    private static bool _unlockedByUs;

    /// <summary>
    /// Loading ammunition is a timed process of the character's inventory controller (the spinner on the magazine); the game's inventory screen opens its gate ("next process") and our window has to do the same,
    /// otherwise every load is refused with "Next process is locked". The gate is closed again when the window is gone.
    /// </summary>
    private static void KeepProcessGate()
    {
        var controller = GamePlayerOwner.MyPlayer?.InventoryController as Player.PlayerInventoryController;
        if (controller == null)
        {
            return;
        }

        if (_canvas != null && controller._nextProcessLocked)
        {
            controller.SetNextProcessLocked(false);
            _unlockedByUs = true;
            Plugin.Log("Virtual stash: the gate for loading processes of the character is open.");
        }
        else if (_canvas == null && _unlockedByUs)
        {
            controller.SetNextProcessLocked(true);
            _unlockedByUs = false;
        }
    }

    private static readonly (KeyCode Key, EBoundItem Slot, string Name)[] BindKeys =
    {
        (KeyCode.Alpha4, EBoundItem.Item4, "4"), (KeyCode.Alpha5, EBoundItem.Item5, "5"), (KeyCode.Alpha6, EBoundItem.Item6, "6"), (KeyCode.Alpha7, EBoundItem.Item7, "7"),
        (KeyCode.Alpha8, EBoundItem.Item8, "8"), (KeyCode.Alpha9, EBoundItem.Item9, "9"), (KeyCode.Alpha0, EBoundItem.Item10, "0"),
    };

    /// <summary>Quick slots (author 2026-12-03): point at an item and press 4 to 9 or 0, the item is bound to that quick slot.</summary>
    private static void QuickBindTick()
    {
        if (_canvas == null || HoverId == null || Dragging || _menu != null || !Items.TryGetValue(HoverId, out var item) || item == null)
        {
            return;
        }

        foreach (var bind in BindKeys)
        {
            if (!Input.GetKeyDown(bind.Key))
            {
                continue;
            }

            var controller = PlayerController() as InventoryController;
            string error = null;
            if (controller == null || !ItemMove.ApplyNow(BindResult.Run(controller, item, bind.Slot, false), controller, "Quick slot " + bind.Name, out error))
            {
                NotificationGate.Warn("This item cannot be bound to a quick slot" + (string.IsNullOrEmpty(error) ? "." : " (" + error + ")."));
                return;
            }

            Plugin.Log("TEST quick slot: " + item.ShortName.Localized() + " bound to " + bind.Name + " - ok.");
            NotificationGate.Message(item.ShortName.Localized() + " is on quick slot " + bind.Name + ".");
            return;
        }
    }

    internal static void Tick()
    {
        KeepProcessGate();
        BodyTick();
        Builder3D.Tick();
        DropEmptied();
        SearchTick();
        LeftOpen();
        if (_redrawPending && Alive)
        {
            Build(false);
        }
        else if (_itemsPending && Alive)
        {
            _itemsPending = false;
            var refresh = System.Diagnostics.Stopwatch.StartNew();
            if (RefreshBlocks())
            {
                Plugin.Log("TEST window refreshed in " + refresh.ElapsedMilliseconds + " ms.");
            }
            else
            {
                Build(false);
            }
        }

        _redrawPending = false;
        _itemsPending = false;
        TipTick();
        QuickBindTick();
        // a click anywhere but on the menu closes it
        if (_menu != null && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1)) && !RectTransformUtility.RectangleContainsScreenPoint(_menu, Input.mousePosition, null))
        {
            CloseMenu();
        }

        if (_canvas != null && !_busy && _menu == null && !Dragging && HoverId != null && Input.GetKeyDown(KeyCode.Delete) && Items.TryGetValue(HoverId, out var doomed))
        {
            HoverId = null;
            _ = Discard(doomed);
        }

        if (_canvas != null && !ModSettings.Visible && Input.GetKeyDown(KeyCode.Escape))
        {
            if (_menu != null)
            {
                CloseMenu();
            }
            else if (InspectIsOpen)
            {
                CloseInspect(); // the inspect window goes first, then the opened containers
            }
            else if (OpenBoxes.Count > 0)
            {
                CloseBox(OpenBoxes[OpenBoxes.Count - 1]); // opened containers go first, the newest one first; Tab closes everything at once
            }
            else if (!HideoutHub.Back())
            {
                Close(); // Escape always closes the window (a station menu in the tab goes back first)
            }

            return;
        }

        // the key that opened the window is still down in the frame it opened in: it must not close it at once (found 2026-12-02, the window of a raid shut in the same frame)
        if (_canvas != null && (_mode != Mode.Stash || _exitAction != null) && Input.GetKeyDown(KeyCode.Tab) && _menu == null && Time.frameCount > _openFrame + 2 && Time.unscaledTime > _openedAt + 0.35f)
        {
            Close(); // the inventory key shuts the window of a raid again
            return;
        }

        if (_canvas == null && !_loading && Input.GetKeyDown(KeyCode.F9) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
        {
            Open();
        }
    }

    /// <summary>
    /// The inventory key and the loot screens of a raid (author 2026-12-02: a body or a container looks like the own inventory, on the right instead of the stash): the window of the game is not
    /// shown, this one is. <paramref name="loot"/> is the body or the container that is searched, null for the inventory alone.
    /// </summary>
    /// <summary>The tab where HIDEOUT or TRADER stands.</summary>
    internal static int ZoneTabIndex => Math.Max(0, Array.FindIndex(Tabs, t => t.Name == "HIDEOUT"));

    internal static void OpenRaid(Action exitAction, CompoundItem loot, int startTab = 0)
    {
        if (_canvas != null || _loading)
        {
            exitAction?.Invoke();
            return;
        }

        try
        {
            _cellSetting ??= Plugin.Instance.Config.Bind("Stash Window", "Cell Pixels", 50, new BepInEx.Configuration.ConfigDescription("The size of one cell of the stash window in pixels (at a screen of 1920 x 1080).", new BepInEx.Configuration.AcceptableValueRange<int>(30, 90)));
            _stash = null;
            _openFrame = Time.frameCount;
            _openedAt = Time.unscaledTime;
            _mode = loot != null ? Mode.Loot : Mode.Plain;
            _loot = loot;
            _exitAction = exitAction;
            _tab = startTab;
            MessagesPanel.LockInput(true);
            Listen(true);
            Build(true);
            LootMarkers.OpenedInWindow(loot);
            Plugin.Log("TEST virtual stash: opened in a raid (" + (loot != null ? "looting " + loot.ShortName.Localized() : "the inventory alone") + ").");
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash in a raid failed: " + e);
            var exit = _exitAction;
            _canvas = null;
            _mode = Mode.Stash;
            _exitAction = null;
            Listen(false);
            MessagesPanel.LockInput(false);
            exit?.Invoke();
        }
    }

    /// <summary>The inventory key in the hideout: the window with the stash, and what the game does when its inventory closes is done when this one closes.</summary>
    internal static void OpenFromGame(Action exitAction)
    {
        _pendingExit = exitAction;
        Open();
    }

    private static Action _pendingExit;

    /// <summary>
    /// The stash is within reach in the main menu, in the hideout (also where it lies inside a raid map: the player stands at its door) and in the zones of the traders; in a raid nowhere else.
    /// The zone the player stands in is asked by position here, the same way the inventory key asks it (the zone that was entered with its collider is not always set yet).
    /// </summary>
    internal static bool StashReachable()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null || !Plugin.IsInRaid())
        {
            return true;
        }

        // a raid starts in the hideout or at a trader: the stash is free from the start, until the player has gone away from where he started (the zones are asked only after that)
        var world = Singleton<GameWorld>.Instance;
        if (!ReferenceEquals(world, _startWorld))
        {
            _startWorld = world;
            _startAt = player.Transform.position;
            _startLeft = false;
        }

        if (!_startLeft && Vector3.Distance(player.Transform.position, _startAt) < 10f)
        {
            return true;
        }

        _startLeft = true;
        return ZoneService.InAnyZone || ZoneService.PlayerInHideoutZone(player) || ZoneService.TraderZoneAt(player, out _);
    }

    private static GameWorld _startWorld;
    private static Vector3 _startAt;
    private static bool _startLeft;

    private static async void Open()
    {
        _loading = true;
        try
        {
            if (StashScreen.Active)
            {
                NotificationGate.Warn("The stash screen of the inventory is open: close it first.");
                return;
            }

            // the stash is within reach in the main menu, in the hideout and in the zones of the traders, not in a raid
            if (!StashReachable())
            {
                NotificationGate.Warn("The stash is not within reach in a raid.");
                var refused = _pendingExit;
                _pendingExit = null;
                GamePlayerOwner.MyPlayer?.SetInventoryOpened(false);
                refused?.Invoke();
                return;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var stash = await StashScreen.OpenForParts();
            _openedIn = Singleton<GameWorld>.Instance;
            if (stash == null)
            {
                NotificationGate.Warn("The stash could not be opened, see log.");
                var failed = _pendingExit;
                _pendingExit = null;
                GamePlayerOwner.MyPlayer?.SetInventoryOpened(false);
                failed?.Invoke();
                return;
            }

            _cellSetting ??= Plugin.Instance.Config.Bind("Stash Window", "Cell Pixels", 50, new BepInEx.Configuration.ConfigDescription("The size of one cell of the stash window in pixels (at a screen of 1920 x 1080).", new BepInEx.Configuration.AcceptableValueRange<int>(30, 90)));
            _stash = stash;
            _mode = Mode.Stash;
            _loot = null;
            _exitAction = _pendingExit;
            _pendingExit = null;
            _tab = 0;
            await RefreshCases();
            BarAway(true);
            MessagesPanel.LockInput(true);
            Listen(GamePlayerOwner.MyPlayer != null);
            Build(true);
            Plugin.Log("TEST virtual stash: opened, " + stash.Grid.Items.Count() + " item(s) in the stash, " + watch.ElapsedMilliseconds + " ms.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash failed: " + e);
            Close();
        }
        finally
        {
            _loading = false;
        }
    }

    internal static async void Close() => await CloseAsync();

    internal static async Task CloseAsync()
    {
        if (_busy)
        {
            return;
        }

        await PushGear(); // what was done outside the window (eating, ...) is on the server too when it closes
        if (RentStashScreen.Loaded && !RentStashScreen.Active)
        {
            await RentStashScreen.SaveNow();
            RentStashScreen.Unload();
        }
        

        var stash = _stash;
        _stash = null;
        var raidMode = _mode != Mode.Stash;
        var exit = _exitAction;
        _exitAction = null;
        _loot = null;
        _mode = Mode.Stash;
        if (ModSettings.IsEmbedded)
        {
            ModSettings.Close();
        }

        if (HideoutHub.Embedded)
        {
            HideoutHub.Close();
        }

        if (MessagesPanel.Embedded)
        {
            MessagesPanel.EndEmbed(); // closes the panel of the stash search or the look
        }

        StopGameSettings();
        HoldCanvas();

        _menu = null;
        OpenBoxes.Clear();
        BoxAt.Clear();
        _inspectId = null;
        _pickKey = null;
        Blocks.Clear();
        Items.Clear();
        if (raidMode)
        {
            // the game's inventory screen was replaced by this window: what it does when it closes is done here (the inventory is no longer open, the callback of the game runs)
            Listen(false);
            _menuController = null;
            _mergeController = null;
            MessagesPanel.LockInput(false);
            try
            {
                GamePlayerOwner.MyPlayer?.SetInventoryOpened(false);
                exit?.Invoke();
            }
            catch (Exception e)
            {
                Plugin.LogError("Virtual stash: closing the inventory of the raid: " + e.Message);
            }

            return;
        }

        if (stash == null)
        {
            return;
        }

        try
        {
            await StashScreen.CloseParts(stash);
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: closing failed: " + e);
        }
        finally
        {
            BarAway(false);
            Listen(false);
            _menuController = null;
            _mergeController = null;
            MessagesPanel.LockInput(false);
            if (exit != null)
            {
                try
                {
                    GamePlayerOwner.MyPlayer?.SetInventoryOpened(false);
                    exit.Invoke();
                }
                catch (Exception e)
                {
                    Plugin.LogError("Virtual stash: closing the inventory of the game: " + e.Message);
                }
            }
        }
    }

    // ---- drawing

    private static void Build(bool first)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        BuildInner(first);
        if (watch.ElapsedMilliseconds >= 30)
        {
            Plugin.Log("TEST window drawn: tab " + Tabs[Math.Min(_tab, Tabs.Length - 1)].Name + " took " + watch.ElapsedMilliseconds + " ms (the shell " + _lastShellMs + " ms, the tab itself " + _lastTabMs + " ms, " + Items.Count + " item(s) drawn)" + (first ? " (first time)" : "") + ".");
        }
    }

    /// <summary>The bar with the tabs at the top of the window.</summary>
    private static void BuildHead(RectTransform column)
    {
        var head = MessagesPanel.Node(column, "head");
        if (SeeThrough)
        {
            head.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 255); // the bar stays solid over the screen of the game
        }

        MessagesPanel.Horizontal(head, 14f);
        var title = MessagesPanel.Text(head, "PRO", 32f, MessagesPanel.Gold, true);
        title.enableWordWrapping = false;
        // the tabs: more parts (hideout in a zone, traders, messages) are hung in here later, without a window of their own
        var inZone = ZoneAvailable();
        var tabWidth = inZone ? 106f : 124f; // room for the exit button and eleven tabs
        for (var i = 0; i < Tabs.Length; i++)
        {
            var index = i;
            MessagesPanel.Button(head, Tabs[i].Label?.Invoke() ?? Tabs[i].Name, () => SelectTab(index), Tabs[i].Available(), tabWidth, i == _tab);
        }

        if (inZone)
        {
            ExitAndSaveButton(head); // right next to SETTINGS, only in the hideout and at a trader
        }

        var space = MessagesPanel.Node(head, "space");
        MessagesPanel.Flexible(space.gameObject, 1f, 0f);
        MessagesPanel.Button(head, "CLOSE", Close, true, 130f, false);
    }

    private static void BuildInner(bool first)
    {
        var shellWatch = System.Diagnostics.Stopwatch.StartNew();
        _redrawPending = false;
        _itemsPending = false;
        if (ModSettings.IsEmbedded)
        {
            ModSettings.Close(); // writes the file; the part is built again with the tab
        }

        if (HideoutHub.Embedded)
        {
            HideoutHub.Close();
        }

        if (MessagesPanel.Embedded)
        {
            MessagesPanel.EndEmbed(); // closes the panel of the stash search or the look
        }

        if (_canvas == null && _heldCanvas != null)
        {
            _canvas = _heldCanvas; // the window kept from the last time
            _canvas.SetActive(true);
        }

        _heldCanvas = null;
        var positions = new List<float>();
        // the shell of the window (canvas, frame, bar with the tabs) is kept while the bar would look the same: only what is under the bar is built again (author 2026-12-03: "keep the menu in memory")
        var headKey = HeadKey();
        var reuse = _canvas != null && _column != null;
        var headChanged = reuse && _headKey != headKey;
        if (_canvas != null)
        {
            ParkOffers(); // the kept grid of the trader offers is not destroyed with the window
            positions = _canvas.GetComponentsInChildren<ScrollRect>().Select(s => s.verticalNormalizedPosition).ToList();
            if (!reuse)
            {
                UnityEngine.Object.Destroy(_canvas);
            }
        }

        if (reuse)
        {
            for (var i = _column.childCount - 1; i >= 1; i--)
            {
                var gone = _column.GetChild(i).gameObject;
                gone.SetActive(false);
                UnityEngine.Object.Destroy(gone);
            }

            for (var i = _canvas.transform.childCount - 1; i >= 0; i--)
            {
                var overlay = _canvas.transform.GetChild(i).gameObject;
                if (overlay.name.StartsWith("box ", StringComparison.Ordinal) || overlay.name.StartsWith("inspect ", StringComparison.Ordinal))
                {
                    overlay.SetActive(false);
                    UnityEngine.Object.Destroy(overlay);
                }
            }

            if (_menu != null)
            {
                UnityEngine.Object.Destroy(_menu.gameObject);
            }

            if (_frame != null)
            {
                UnityEngine.Object.Destroy(_frame.gameObject);
            }
        }

        _menu = null;
        _frame = null;
        Lit.Clear();
        Wished.Clear();
        Cases.Clear();
        Blocks.Clear();
        Items.Clear();
        AllBoxes.Clear();

        RectTransform column;
        if (reuse)
        {
            column = _column;
            if (headChanged)
            {
                // the bar looks different now (another tab, a zone entered ...): only the bar is built again, not the whole window
                if (column.childCount > 0)
                {
                    var oldHead = column.GetChild(0).gameObject;
                    oldHead.SetActive(false);
                    UnityEngine.Object.Destroy(oldHead);
                }

                BuildHead(column);
                column.GetChild(column.childCount - 1).SetSiblingIndex(0);
                _headKey = headKey;
            }
        }
        else
        {

        _canvas = new GameObject(CanvasName, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = _canvas.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 60;
        var scaler = _canvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 1f;

        var veil = MessagesPanel.Node(_canvas.transform, "veil");
        MessagesPanel.Stretch(veil);
        var veilImage = veil.gameObject.AddComponent<Image>();
        veilImage.color = SeeThrough ? new Color(0f, 0f, 0f, 0f) : new Color(0f, 0f, 0f, 0.55f);
        veilImage.raycastTarget = !SeeThrough;
        veil.gameObject.AddComponent<VStashVeil>();

        var window = MessagesPanel.Node(_canvas.transform, "window");
        window.anchorMin = Vector2.zero;
        window.anchorMax = Vector2.one;
        window.offsetMin = new Vector2(24f, 24f);
        window.offsetMax = new Vector2(-24f, -24f);
        var windowImage = window.gameObject.AddComponent<Image>();
        windowImage.color = SeeThrough ? new Color32(14, 14, 13, 0) : new Color32(14, 14, 13, 255);
        windowImage.raycastTarget = !SeeThrough;
        column = MessagesPanel.Node(window, "column");
        MessagesPanel.Stretch(column);
        MessagesPanel.Vertical(column, 12f, new RectOffset(30, 30, 20, 24));

        BuildHead(column);

        _column = column;
        _headKey = headKey;
        }

        _lastShellMs = shellWatch.ElapsedMilliseconds;
        var tabWatch = System.Diagnostics.Stopwatch.StartNew();
        Tabs[Math.Min(_tab, Tabs.Length - 1)].Build(column);
        _lastTabMs = tabWatch.ElapsedMilliseconds;
        if (_tab == 0)
        {
            BuildBoxes();
            BuildInspect();
        }

        foreach (var block in Blocks)
        {
            if (block != null)
            {
                block.Sig = ContentSig(block);
            }
        }

        if (!first && positions.Count > 0)
        {
            var holder = _canvas.AddComponent<VStashScrollBack>();
            holder.Positions = positions;
        }
    }

    private sealed class Tab
    {
        public string Name;
        /// <summary>The text on the button when it differs from the name (the tab where HIDEOUT or TRADER stands).</summary>
        public Func<string> Label;
        public Func<bool> Available;
        public Action<RectTransform> Build;
        /// <summary>A tab that is a window of its own: it does not switch, it closes this window and opens that one.</summary>
        public Action Launch;
    }

    private static int _tab;
    private static string _filter = "";

    private static readonly Tab[] Tabs =
    {
        new Tab { Name = "INVENTORY", Available = () => true, Build = InventoryTab },
        new Tab { Name = "BUILDER", Available = () => true, Build = BuilderTab }, // the weapon builder (author 2026-12-03)
        new Tab { Name = "MAP", Available = () => true, Build = MapTab },
        new Tab { Name = "HIDEOUT", Label = ZoneLabel, Available = ZoneAvailable, Build = ZoneTab }, // HIDEOUT in the hideout zone, TRADER at a trader (author 2026-12-02)
        new Tab { Name = "QUESTS", Available = () => true, Build = QuestsTab }, // everything around the quests (author 2026-12-03)
        new Tab { Name = "TOOLS", Available = () => true, Build = ToolsTab }, // the old menu entries that are not tabs of their own yet: the lists of the pocket menu and the services of a trader
        new Tab { Name = "MESSAGES", Available = () => true, Build = MessagesTab },
        new Tab { Name = "SEARCH", Available = () => _mode == Mode.Stash && (GamePlayerOwner.MyPlayer == null || InHideout()), Build = host => Embed(host, StashSearch.Open) },
        new Tab { Name = "LOOK", Available = () => _mode == Mode.Stash && (GamePlayerOwner.MyPlayer == null || InHideout()), Build = host => Embed(host, LookWindow.Open) },
        new Tab { Name = "SETTINGS", Available = () => true, Build = SettingsTab },
    };

    /// <summary>The hideout tab is there while the player stands in the zone of the hideout.</summary>
    private static bool InHideout()
    {
        var player = GamePlayerOwner.MyPlayer;
        return player != null && (ZoneService.InHideoutZone || ZoneService.PlayerInHideoutZone(player));
    }

    /// <summary>
    /// The menu of the hideout zone (the stations, messages, stash search, look, exit and save) as buttons in the tab: the window saves and closes, and the entry opens, as it did from the zone menu.
    /// </summary>
    private static float _exitArmedAt = -100f;

    /// <summary>EXIT AND SAVE in the bar of the window: the first press arms it (the window stays), the second one within 6 seconds closes the window and leaves the raid (the game's own two steps).</summary>
    private static void ExitAndSaveButton(RectTransform head)
    {
        if (ZoneService.HideoutEntries().FirstOrDefault(e => e.Label == "Exit and save").Action == null)
        {
            return;
        }

        // looked up at the click, not when the bar is drawn: the bar is kept (a trader, the place and the point of the exit can be others by then)
        Action run = () => (ZoneService.ExitAtTrader() ?? ZoneService.HideoutEntries().FirstOrDefault(e => e.Label == "Exit and save").Action)?.Invoke();
        var armed = Time.unscaledTime - _exitArmedAt < 6f;
        MessagesPanel.Button(head, armed ? "SURE? AGAIN" : "EXIT AND SAVE", async () =>
        {
            if (Time.unscaledTime - _exitArmedAt < 6f)
            {
                _exitArmedAt = -100f;
                await CloseAsync();
                run(); // the first press armed the exit in the game's own way, so this one leaves
                return;
            }

            _exitArmedAt = Time.unscaledTime; // the first press: the window stays, the button asks again
            run();
            Redraw();
        }, true, 190f, false);
    }

    private static void HideoutTab(RectTransform column)
    {
        // messages, stash search and look are tabs of their own; exit and save is a button in the bar of the window
        var host = MessagesPanel.Node(column, "hideout");
        MessagesPanel.Flexible(host.gameObject, 1f, 1f);
        HideoutHub.OpenEmbedded(host);
    }

    /// <summary>A window of the panel kind (stash search, look) inside the tab instead of a window of its own.</summary>
    private static void Embed(RectTransform column, Action open)
    {
        var host = MessagesPanel.Node(column, "embedded window");
        MessagesPanel.Flexible(host.gameObject, 1f, 1f);
        MessagesPanel.Host = host;
        open();
    }

    private static readonly Color Dim = new Color32(231, 229, 212, 110);

    /// <summary>The messages in the tab: what the traders and the game sent, newest first; the items of a message are taken into the stash with one click (on the server).</summary>
    private static void MessagesTab(RectTransform column)
    {
        var content = MessagesPanel.Scroll(column);
        var wait = MessagesPanel.Text(content, "Reading the messages ...", 24f, Dim, false);
        _ = ShowMessages(content, wait);
    }

    private static async Task ShowMessages(RectTransform content, TMP_Text wait)
    {
        JObject reply;
        try
        {
            reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/mail/all", "{}"));
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: reading the messages: " + e.Message);
            return;
        }

        if (content == null || _canvas == null)
        {
            return; // the tab was left meanwhile
        }

        if (wait != null)
        {
            UnityEngine.Object.Destroy(wait.gameObject);
        }

        var everything = (reply["Messages"] as JArray ?? new JArray()).OrderByDescending(m => (long?)m["Time"] ?? 0).ToList();
        var archivedCount = everything.Count(m => (bool?)m["Archived"] ?? false);
        var messages = everything.Where(m => ((bool?)m["Archived"] ?? false) == _mailArchive).Take(150).ToList();
        var canTake = _stash != null; // the items go into the stash: in the hideout and in the menu
        var withItems = messages.Where(m => (m["Parcels"] as JArray)?.Count > 0).ToList();
        var head = MessagesPanel.Node(content, "messages head");
        MessagesPanel.Horizontal(head, 14f);
        MessagesPanel.Button(head, "INBOX  " + (everything.Count - archivedCount), () => { _mailArchive = false; Redraw(); }, true, 170f, !_mailArchive);
        MessagesPanel.Button(head, "ARCHIVE  " + archivedCount, () => { _mailArchive = true; Redraw(); }, true, 190f, _mailArchive);
        MessagesPanel.Text(head, messages.Count + " messages, " + withItems.Count + " with items", 20f, Dim, false);
        var plain = messages.Where(m => !((m["Parcels"] as JArray)?.Count > 0)).Select(m => (string)m["Id"]).ToList();
        if (!_mailArchive && plain.Count > 0)
        {
            MessagesPanel.Button(head, "ARCHIVE ALL WITHOUT ITEMS", () => MailIds("/pro/mail/archive", plain, false), true, 330f, false);
        }
        else if (_mailArchive && plain.Count > 0)
        {
            MessagesPanel.Button(head, "DELETE ALL IN THE ARCHIVE", () =>
            {
                if (Time.unscaledTime - _mailDeleteArmedAt < 6f)
                {
                    _mailDeleteArmedAt = -100f;
                    MailIds("/pro/mail/deletemessages", plain, false);
                    return;
                }

                _mailDeleteArmedAt = Time.unscaledTime;
                NotificationGate.Warn("Press once more within 6 seconds to delete all " + plain.Count + " messages of the archive for good.");
            }, true, 380f, false);
        }
        if (withItems.Count > 0 && canTake)
        {
            var all = withItems.SelectMany(m => (m["Parcels"] as JArray).Select(p => (string)p["RootId"])).ToList();
            MessagesPanel.Button(head, "TAKE ALL", () => TakeFromMessages(all), true, 190f, false);
        }

        foreach (var message in messages)
        {
            var row = MessagesPanel.Node(content, "message");
            row.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 12);
            MessagesPanel.Vertical(row, 6f, new RectOffset(14, 14, 10, 10));
            var from = (string)message["DialogId"] ?? "";
            string name;
            try
            {
                name = ZoneService.TraderName(from);
            }
            catch (Exception)
            {
                name = from;
            }

            var when = DateTimeOffset.FromUnixTimeSeconds((long?)message["Time"] ?? 0).LocalDateTime.ToString("yyyy-MM-dd HH:mm");
            var title = MessagesPanel.Text(row, (string.IsNullOrEmpty(name) || name == from ? "System" : name) + "   " + when, 16f, MessagesPanel.Gold, true);
            title.enableWordWrapping = false;
            var text = (string)message["Text"];
            if (string.IsNullOrEmpty(text))
            {
                text = ((string)message["TemplateId"] ?? "").Localized();
            }

            var body = MessagesPanel.Text(row, text ?? "", 18f, MessagesPanel.Ink, false);
            body.enableWordWrapping = true;
            if (!(message["Parcels"] is JArray held && held.Count > 0))
            {
                // a message without items can be put into the archive; in the archive it can be deleted
                var messageId = (string)message["Id"];
                var buttons = MessagesPanel.Node(row, "message buttons");
                MessagesPanel.Horizontal(buttons, 8f);
                if (!_mailArchive)
                {
                    MessagesPanel.Button(buttons, "ARCHIVE", () => MailIds("/pro/mail/archive", new List<string> { messageId }, false), true, 150f, false);
                }
                else
                {
                    MessagesPanel.Button(buttons, "BACK TO INBOX", () => MailIds("/pro/mail/archive", new List<string> { messageId }, true), true, 200f, false);
                    MessagesPanel.Button(buttons, "DELETE", () => MailIds("/pro/mail/deletemessages", new List<string> { messageId }, false), true, 150f, false);
                }
            }

            if (message["Parcels"] is JArray parcels && parcels.Count > 0)
            {
                var items = MessagesPanel.Node(row, "items");
                MessagesPanel.Horizontal(items, 6f);
                // TAKE comes first, in front of the pictures (author 2026-12-05): always at the same place, however many there are
                if (canTake)
                {
                    var take = parcels.Select(p => (string)p["RootId"]).ToList();
                    MessagesPanel.Button(items, "TAKE", () => TakeFromMessages(take), true, 130f, false);
                }

                foreach (var parcel in parcels)
                {
                    var rootId = (string)parcel["RootId"];
                    var root = (parcel["Items"] as JArray)?.FirstOrDefault(i => (string)i["_id"] == rootId);
                    var tpl = (string)root?["_tpl"];
                    if (tpl == null)
                    {
                        continue;
                    }

                    var tile = MessagesPanel.Node(items, "tile");
                    MessagesPanel.Fixed(tile.gameObject, CellSize);
                    tile.gameObject.AddComponent<LayoutElement>().preferredHeight = CellSize;
                    tile.gameObject.AddComponent<Image>().color = new Color32(60, 58, 50, 255);
                    var picture = MessagesPanel.Node(tile, "picture");
                    MessagesPanel.Stretch(picture);
                    var image = picture.gameObject.AddComponent<Image>();
                    image.preserveAspect = true;
                    image.raycastTarget = false;
                    image.enabled = false;
                    var made = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
                    if (made != null)
                    {
                        var view = picture.gameObject.AddComponent<MessagesIcon>();
                        view.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(made);
                        view.Target = image;
                        // the attachments of a message show the wishlist like everywhere else, and the name under the mouse
                        var wished = IsWished(made);
                        if (wished)
                        {
                            AddFrame(tile, new Color32(80, 150, 255, 255), 2f, "wishlist frame", false);
                        }

                        var hover = tile.gameObject.AddComponent<VStashOfferHover>();
                        hover.Item = made;
                        hover.Extra = wished ? "On your wishlist" : null;
                    }

                    var count = (int?)root?["upd"]?["StackObjectsCount"] ?? 1;
                    if (count > 1)
                    {
                        var number = MessagesPanel.Node(tile, "count");
                        MessagesPanel.Stretch(number);
                        var label = number.gameObject.AddComponent<TextMeshProUGUI>();
                        label.text = count.ToString();
                        label.fontSize = 14f;
                        label.color = MessagesPanel.Ink;
                        label.alignment = TextAlignmentOptions.BottomRight;
                        label.raycastTarget = false;
                    }
                }
            }
        }
    }

    private static bool _mailArchive;
    private static float _mailDeleteArmedAt = -100f;

    /// <summary>Messages into the archive, out of it, or deleted (only archived ones); the tab is drawn anew.</summary>
    private static async void MailIds(string route, List<string> ids, bool undo)
    {
        try
        {
            var body = new JObject { ["Ids"] = new JArray(ids), ["Undo"] = undo };
            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync(route, body.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("That did not work: " + ((string)reply["Error"] ?? "no answer"));
                return;
            }

            Plugin.Log("TEST messages: " + route + " " + ((int?)reply["Count"] ?? 0) + " message(s) - ok.");
            Redraw();
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the archive of the messages: " + e.Message);
        }
    }

    /// <summary>The server puts the items of the messages into the stash (and keeps in the message what finds no room); the window reads the stash again and shows the messages anew.</summary>
    private static void TakeFromMessages(List<string> rootIds)
    {
        ServerAction(async () =>
        {
            try
            {
                var body = new JObject { ["RootIds"] = new JArray(rootIds) };
                var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/mail/takestash", body.ToString(Newtonsoft.Json.Formatting.None)));
                if (!((bool?)reply["Ok"] ?? false))
                {
                    NotificationGate.Warn("Could not take them: " + ((string)reply["Error"] ?? "no answer"));
                    return false;
                }

                NotificationGate.Message(((int?)reply["WithItems"] ?? 0) + " item(s) are in your stash.");
                return true;
            }
            catch (Exception e)
            {
                Plugin.LogError("Virtual stash: taking from the messages: " + e.Message);
                return false;
            }
        });
    }

    private static void SelectTab(int index)
    {
        if (index >= 0 && index < Tabs.Length && Tabs[index].Launch != null && Tabs[index].Available())
        {
            Tabs[index].Launch();
            return;
        }

        if (index == _tab || index < 0 || index >= Tabs.Length || !Tabs[index].Available())
        {
            return;
        }

        if (Tabs[_tab].Name == "SETTINGS")
        {
            StopGameSettings();
        }

        _tab = index;
        Redraw();
    }

    private static int _settingsSub; // 0 = the settings of this mod, 1 = the settings of the game
    private static bool _gameShown;

    /// <summary>True while the settings of the game are shown: our window is see-through there (only its bar is solid), the screen of the game lies behind it and gets the clicks.</summary>
    private static bool SeeThrough => _tab >= 0 && _tab < Tabs.Length && Tabs[_tab].Name == "SETTINGS" && _settingsSub == 1;

    private static void SubSettings(int index)
    {
        if (index == _settingsSub)
        {
            return;
        }

        _settingsSub = index;
        Redraw();
    }

    /// <summary>The settings in the tab: the ones of this mod inside the tab, the ones of the game behind the see-through window.</summary>
    private static void SettingsTab(RectTransform column)
    {
        var row = MessagesPanel.Node(column, "settings choice");
        MessagesPanel.Horizontal(row, 14f);
        MessagesPanel.Button(row, "MOD SETTINGS", () => SubSettings(0), true, 300f, _settingsSub == 0);
        if (Plugin.IsInRaid())
        {
            _settingsSub = 0; // in a raid the settings of the game are reached with Esc (author 2026-12-05)
        }
        else
        {
            MessagesPanel.Button(row, "GAME SETTINGS", () => SubSettings(1), true, 300f, _settingsSub == 1);
        }

        if (_settingsSub == 0)
        {
            StopGameSettings();
            var host = MessagesPanel.Node(column, "settings host");
            MessagesPanel.Flexible(host.gameObject, 1f, 1f);
            ModSettings.OpenEmbedded(host);
            return;
        }

        row.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 255);
        if (!_gameShown)
        {
            _gameShown = true;
            StartScreen.OpenGameSettings();
        }
    }

    private static void StopGameSettings()
    {
        if (_gameShown)
        {
            _gameShown = false;
            StartScreen.CloseGameSettings();
        }
    }

    private static CanvasGroup _bar;

    /// <summary>The bottom bar of the main menu is not needed while this window is open: it is made invisible and takes no clicks (and given back on closing).</summary>
    private static void BarAway(bool away)
    {
        try
        {
            if (away)
            {
                var bar = UnityEngine.Object.FindObjectOfType<MenuTaskBar>();
                if (bar == null)
                {
                    return;
                }

                _bar = bar.GetComponent<CanvasGroup>() ?? bar.gameObject.AddComponent<CanvasGroup>();
                _bar.alpha = 0f;
                _bar.blocksRaycasts = false;
            }
            else if (_bar != null)
            {
                _bar.alpha = 1f;
                _bar.blocksRaycasts = true;
                _bar = null;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the bottom bar: " + e.Message);
        }
    }

    /// <summary>The world map as a tab (it needs the maps of DynamicMaps and the discovered maps of the character).</summary>
    private static void MapTab(RectTransform column)
    {
        if (!WorldMap.Available || Discovery.KnownMaps == null)
        {
            MessagesPanel.Text(column, WorldMap.Available ? "The world map is not ready yet." : "The world map needs DynamicMaps.", 26f, new Color32(231, 229, 212, 110), false);
            return;
        }

        var host = MessagesPanel.Node(column, "map");
        MessagesPanel.Flexible(host.gameObject, 1f, 1f);
        var font = MessagesPanel.Text(host, "", 12f, MessagesPanel.Ink, false);
        font.enabled = false; // only its font is lent to the map
        var wait = MessagesPanel.Text(host, "Reading the maps you know ...", 24f, new Color32(231, 229, 212, 110), false);
        _ = ShowMap(host, font, wait);
    }

    /// <summary>
    /// Outside a raid nothing had read what the character has discovered, so every tile was grey and no connection was known: the known maps and the ways are asked of the server first, then the map is drawn.
    /// </summary>
    private static async Task ShowMap(RectTransform host, TMP_Text font, TMP_Text wait)
    {
        try
        {
            await Discovery.Load();
            await FastTravel.LoadServerLinks();
        }
        catch (Exception e)
        {
            Plugin.LogError("World map: reading the discovered maps failed: " + e.Message);
        }

        if (host == null || _canvas == null)
        {
            return; // the tab was left meanwhile
        }

        if (wait != null)
        {
            UnityEngine.Object.Destroy(wait.gameObject);
        }

        WorldMap.OpenEmbedded(host, font);
    }

    private static void Soon(RectTransform column)
    {
        MessagesPanel.Text(column, "This part follows.", 26f, new Color32(231, 229, 212, 110), false);
    }

    private const float AreaHeight = 900f; // the height of the lists in the units of the window (the canvas is 1080 high); below it they go on in the next column

    private static void InventoryTab(RectTransform column)
    {

        var body = MessagesPanel.Node(column, "body");
        MessagesPanel.Horizontal(body, 20f);
        body.GetComponent<HorizontalLayoutGroup>().childAlignment = TextAnchor.UpperLeft;
        body.GetComponent<HorizontalLayoutGroup>().childForceExpandHeight = true;
        MessagesPanel.Flexible(body.gameObject, 1f, 1f);

        // the gear and its containers: cut off at the bottom, continued in the next column to the right
        // the layout of the inventory of the game: the worn gear on the left, next to it the containers (rig, pockets, special slots, backpack, secure container)
        var gear = MessagesPanel.Node(body, "gear");
        MessagesPanel.Fixed(gear.gameObject, GearCells * CellSize + 40f);
        MessagesPanel.Flexible(gear.gameObject, 0f, 1f);
        gear.gameObject.AddComponent<RectMask2D>();
        // the containers one below the other, none moves next to another (a list that scrolls when it is longer than the screen)
        var scrollContent = MessagesPanel.Scroll(body);
        var area = MessagesPanel.Node(scrollContent, "containers");
        try
        {
            Carried(gear, area);
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the carried gear could not be shown: " + e);
        }

        // the containers are shown whole: what stands right of them (loot, stash) gets the rest (author 2026-12-05: the grids were cut off beside the loot)
        var wanted = area.GetComponent<LayoutElement>();
        var scroller = scrollContent.parent != null && scrollContent.parent.parent != null ? scrollContent.parent.parent.gameObject : null;
        if (wanted != null && scroller != null && scroller.transform.parent == body)
        {
            var size = scroller.GetComponent<LayoutElement>() ?? scroller.AddComponent<LayoutElement>();
            size.minWidth = wanted.minWidth + 16f;
            if (_mode != Mode.Stash)
            {
                // beside a searched container the containers take what they need and no more: the loot column gets all the rest (author 2026-12-05: an airdrop, 10 cells wide, was cut off beside empty room)
                size.preferredWidth = size.minWidth;
                size.flexibleWidth = 0f;
            }
        }

        if (_mode != Mode.Stash)
        {
            // a raid: what is searched on the right, or nothing
            var right = MessagesPanel.Node(body, "loot column");
            MessagesPanel.Flexible(right.gameObject, 1f, 1f);
            MessagesPanel.Vertical(right, 8f, new RectOffset(0, 0, 0, 0));
            MarkerButton(right);
            if (_mode == Mode.Loot && _loot != null)
            {
                LootPanel(right);
            }
            else
            {
                MessagesPanel.Text(right, "Nothing is opened. Press the inventory key again to close.", 22f, new Color32(231, 229, 212, 110), false);
            }

            return;
        }

        var width = _stash.Grid.GridWidth;
        var height = _stash.Grid.GridHeight;

        // the stash on the right with its own bar: search, sort, tidy up
        var stash = MessagesPanel.Node(body, "stash");
        MessagesPanel.Fixed(stash.gameObject, width * CellSize + 16f);
        MessagesPanel.Flexible(stash.gameObject, 0f, 1f);
        MessagesPanel.Vertical(stash, 8f, new RectOffset(0, 0, 0, 0));

        var bar = MessagesPanel.Node(stash, "toolbar");
        MessagesPanel.Horizontal(bar, 10f);
        SearchBox(bar, 230f);
        MessagesPanel.Button(bar, "SORT", () => ServerAction(StashWindow.Sort), true, 110f, false);
        MessagesPanel.Button(bar, "TIDY UP", () => ServerAction(StashWindow.Tidy), true, 140f, false);
        var count = MessagesPanel.Text(stash, "", 18f, new Color32(231, 229, 212, 140), false);
        count.name = "stash item count";
        count.enableWordWrapping = false;

        var content = MessagesPanel.Scroll(stash);
        var field = GridBlock(content, width, height, _stash.Grid, null);
        foreach (var item in _stash.Grid.Items.ToList())
        {
            try
            {
                Draw(field, item);
            }
            catch (Exception e)
            {
                Plugin.LogError("Virtual stash: " + item.TemplateId + " not drawn: " + e.Message);
            }
        }

        ApplyFilter();
    }

    /// <summary>The text box above the stash: what does not match is dimmed (the places stay).</summary>
    private static void SearchBox(RectTransform parent, float width)
    {
        var holder = MessagesPanel.Node(parent, "search");
        var back = holder.gameObject.AddComponent<Image>();
        back.color = new Color32(231, 229, 212, 28);
        var element = holder.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = element.minWidth = width;
        element.preferredHeight = element.minHeight = 42f;
        element.flexibleWidth = 0f;
        var viewport = MessagesPanel.Node(holder, "viewport");
        MessagesPanel.Stretch(viewport);
        viewport.offsetMin = new Vector2(12f, 4f);
        viewport.offsetMax = new Vector2(-12f, -4f);
        viewport.gameObject.AddComponent<RectMask2D>();
        var text = MessagesPanel.Text(viewport, "", 18f, MessagesPanel.Ink, false);
        MessagesPanel.Stretch(text.rectTransform);
        text.enableWordWrapping = false;
        var hint = MessagesPanel.Text(viewport, "SEARCH...", 18f, new Color32(231, 229, 212, 110), false);
        MessagesPanel.Stretch(hint.rectTransform);
        hint.enableWordWrapping = false;
        hint.fontStyle = FontStyles.Italic;
        var input = holder.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = viewport;
        input.textComponent = text;
        input.placeholder = hint;
        input.targetGraphic = back;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.onFocusSelectAll = false;
        input.text = _filter;
        input.onValueChanged.AddListener(value =>
        {
            _filter = value ?? "";
            ApplyFilter();
        });
    }

    internal static readonly List<VStashBox> AllBoxes = new List<VStashBox>();

    private static void ApplyFilter()
    {
        var words = (_filter ?? "").Trim().ToLowerInvariant().Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
        var hits = 0;
        foreach (var box in AllBoxes)
        {
            if (box == null || box.Home == null || box.Home.Grid != _stash?.Grid)
            {
                continue; // only the stash is searched
            }

            var match = words.All(w => box.Search.Contains(w));
            hits += match ? 1 : 0;
            var group = box.gameObject.GetComponent<CanvasGroup>() ?? box.gameObject.AddComponent<CanvasGroup>();
            group.alpha = match ? 1f : 0.18f;
        }

        var label = _canvas != null ? _canvas.GetComponentsInChildren<TextMeshProUGUI>(true).FirstOrDefault(x => x.name == "stash item count") : null;
        if (label != null)
        {
            label.text = words.Length == 0 ? _stash.Grid.Items.Count() + " items" : hits + " of " + _stash.Grid.Items.Count() + " items";
        }
    }

    /// <summary>An action of the server on the whole stash (sort, tidy up): what is changed here is sent first, the stash is read again afterwards.</summary>
    private static async void ServerAction(Func<Task<bool>> act)
    {
        if (_busy || _stash == null)
        {
            return;
        }

        _busy = true;
        try
        {
            await SyncStash();
            var old = _stash;
            await act();
            await StashScreen.CloseParts(old);
            var fresh = await StashScreen.OpenForParts();
            if (fresh == null)
            {
                NotificationGate.Warn("The stash could not be read again, closing.");
                _stash = null;
                if (_canvas != null)
                {
                    UnityEngine.Object.Destroy(_canvas);
                    _canvas = null;
                }

                BarAway(false);
                Listen(false);
                MessagesPanel.LockInput(false);
                return;
            }

            _stash = fresh;
            await RefreshCases(true); // the action may have changed the key ring or the map case
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the server action failed: " + e);
        }
        finally
        {
            _busy = false;
            if (Alive)
            {
                Build(false);
            }
        }
    }

    private static VStashBlock GridBlock(RectTransform parent, int width, int height, Grid grid, Slot slot)
    {
        var field = MessagesPanel.Node(parent, "grid");
        var size = field.gameObject.AddComponent<LayoutElement>();
        size.minWidth = size.preferredWidth = width * CellSize;
        size.minHeight = size.preferredHeight = height * CellSize;
        field.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 14);
        for (var x = 0; x <= width; x++)
        {
            Line(field, new Vector2(x * CellSize, 0f), new Vector2(1f, height * CellSize));
        }

        for (var y = 0; y <= height; y++)
        {
            Line(field, new Vector2(0f, y * CellSize), new Vector2(width * CellSize, 1f));
        }

        var block = field.gameObject.AddComponent<VStashBlock>();
        block.Grid = grid;
        block.Slot = slot;
        block.Width = width;
        block.Height = height;
        Blocks.Add(block);
        return block;
    }

    private static void Line(RectTransform field, Vector2 from, Vector2 size)
    {
        var line = MessagesPanel.Node(field, "line");
        line.anchorMin = line.anchorMax = line.pivot = new Vector2(0f, 1f);
        line.anchoredPosition = new Vector2(from.x, -from.y);
        line.sizeDelta = size;
        var image = line.gameObject.AddComponent<Image>();
        image.color = new Color32(231, 229, 212, 30);
        image.raycastTarget = false;
    }

    private sealed class Flow
    {
        public RectTransform Area;
        public float X, Y, ColumnWidth;
        public float MaxHeight = AreaHeight;

        /// <summary>Reserves a place of this size: below the last one, or at the top of the next column when it does not fit any more.</summary>
        public Vector2 Next(float width, float height)
        {
            if (Y > 0f && Y + height > MaxHeight)
            {
                X += ColumnWidth + 24f;
                Y = 0f;
                ColumnWidth = 0f;
            }

            var at = new Vector2(X, -Y);
            Y += height + 10f;
            ColumnWidth = Math.Max(ColumnWidth, width);
            return at;
        }
    }

    private static TextMeshProUGUI Heading(Flow flow, Vector2 at, string words, float width)
    {
        var label = MessagesPanel.Text(flow.Area, words, 18f, MessagesPanel.Gold, true);
        label.enableWordWrapping = false;
        label.overflowMode = TextOverflowModes.Ellipsis;
        var rect = label.rectTransform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = at;
        rect.sizeDelta = new Vector2(Math.Max(width, 60f), 24f);
        return label;
    }

    private static VStashBlock Place(Flow flow, Vector2 at, int w, int h, Grid grid, Slot slot)
    {
        var block = GridBlock(flow.Area, w, h, grid, slot);
        var rect = (RectTransform)block.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
        rect.anchoredPosition = at + new Vector2(0f, -26f);
        rect.sizeDelta = new Vector2(w * CellSize, h * CellSize);
        return block;
    }

    /// <summary>A slot of the gear: its place of at least dw x dh cells (a bigger item makes it bigger); the name above it is the name of the item when the slot is occupied and its own name when it is empty. Gives back the size in cells.</summary>
    private static (int W, int H) SlotBox(Flow flow, Vector2 at, Slot slot, string name, int dw, int dh, string fixedName = null, bool fit = true)
    {
        var item = slot?.ContainedItem;
        int w = dw, h = dh;
        // every worn piece fills the place of its slot: a long weapon is scaled into it (author 2026-12-04), a slim one (a shotgun of one row) no longer fills only the upper half (2026-12-05)
        fit = true;

        Heading(flow, at, (fixedName ?? (item != null ? item.ShortName.Localized() : name)).ToUpperInvariant(), w * CellSize);
        var cell = MessagesPanel.Node(flow.Area, "slot " + name);
        cell.anchorMin = cell.anchorMax = cell.pivot = new Vector2(0f, 1f);
        cell.anchoredPosition = at + new Vector2(0f, -26f);
        cell.sizeDelta = new Vector2(w * CellSize, h * CellSize);
        var block = cell.gameObject.AddComponent<VStashBlock>();
        block.Slot = slot;
        block.Width = w;
        block.Height = h;
        Blocks.Add(block);
        // an empty slot is a grey place, an occupied one has the faint ground of the items
        cell.gameObject.AddComponent<Image>().color = item == null ? Blocked(slot) ? new Color32(160, 62, 55, 120) : new Color32(110, 110, 108, 70) : new Color32(231, 229, 212, 14);
        if (item != null)
        {
            DrawAt(block, item, 0, 0, false, true, fit ? w : 0, fit ? h : 0);
        }

        return (w, h);
    }

    private static readonly float GridGap = 6f;

    /// <summary>The grids of a container side by side, in rows of at most this many cells; gives back the width and height used.</summary>
    private static Vector2 GridsAt(Flow flow, Vector2 origin, CompoundItem box, float maxWidth)
    {
        float x = 0f, y = 0f, rowHeight = 0f, usedWidth = 0f;
        foreach (var grid in box.Grids)
        {
            var w = grid.GridWidth * CellSize;
            var h = grid.GridHeight * CellSize;
            if (x > 0f && x + w > maxWidth)
            {
                x = 0f;
                y += rowHeight + GridGap;
                rowHeight = 0f;
            }

            var block = Place(flow, origin + new Vector2(x, -y), grid.GridWidth, grid.GridHeight, grid, null);
            // Place() leaves room for a heading above: lift it back here (the heading belongs to the whole container)
            ((RectTransform)block.transform).anchoredPosition += new Vector2(0f, 26f);
            foreach (var inside in grid.Items.ToList())
            {
                Draw(block, inside);
            }

            x += w + GridGap;
            rowHeight = Math.Max(rowHeight, h);
            usedWidth = Math.Max(usedWidth, x - GridGap);
        }

        return new Vector2(usedWidth, y + rowHeight);
    }

    /// <summary>A container as one unit: its name (the handle to drag it), the grids side by side in rows, its picture faint behind them.</summary>
    private static void ContainerUnit(Flow f, CompoundItem item, Vector2? place, bool picture = true)
    {
        const float maxGrids = 6f;
        // measure first (the place is reserved before anything is drawn)
        float x = 0f, rowY = 0f, rowH = 0f, usedW = 0f;
        foreach (var grid in item.Grids)
        {
            var w = grid.GridWidth * CellSize;
            if (x > 0f && x + w > maxGrids * CellSize)
            {
                x = 0f;
                rowY += rowH + GridGap;
                rowH = 0f;
            }

            x += w + GridGap;
            rowH = Math.Max(rowH, grid.GridHeight * CellSize);
            usedW = Math.Max(usedW, x - GridGap);
        }

        var gridsHeight = rowY + rowH;
        var at = place ?? f.Next(usedW, 26f + gridsHeight);
        var handleLabel = Heading(f, at, item.ShortName.Localized().ToUpperInvariant(), usedW);
        // the label is the handle of the container: it can be dragged and has the menu of the item
        Items[item.Id] = item;
        handleLabel.raycastTarget = true; // the text helper makes labels that take no clicks
        var handle = handleLabel.gameObject.AddComponent<VStashBox>();
        handle.Id = item.Id;
        handle.Handle = true;
        handle.Locked = item.PinLockState == EItemPinLockState.Locked;
        var gridsAt = at + new Vector2(0f, -26f);
        if (!picture)
        {
            GridsAt(f, gridsAt, item, maxGrids * CellSize); // a looted container: the grids only
            return;
        }

        var back = MessagesPanel.Node(f.Area, "container picture");
        back.anchorMin = back.anchorMax = back.pivot = new Vector2(0f, 1f);
        back.anchoredPosition = gridsAt;
        back.sizeDelta = new Vector2(usedW, gridsHeight);
        var backImage = back.gameObject.AddComponent<Image>();
        backImage.color = new Color(1f, 1f, 1f, 0.35f);
        backImage.preserveAspect = true;
        backImage.raycastTarget = false;
        backImage.enabled = false;
        var backView = back.gameObject.AddComponent<MessagesIcon>();
        backView.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(item);
        backView.Target = backImage;
        GridsAt(f, gridsAt, item, maxGrids * CellSize);
    }

    /// <summary>The right column in a raid: the body or the container that is searched, in the same look as the own gear: its slots, its containers with their grids.</summary>
    private static void LootPanel(RectTransform column)
    {
        if (_loot is InventoryEquipment body)
        {
            // a body: the same look as the own inventory, the gear in three columns, the containers below it
            var heading = MessagesPanel.Text(column, _loot.ShortName.Localized().ToUpperInvariant(), 24f, MessagesPanel.Gold, true);
            heading.enableWordWrapping = false;
            var scroll = MessagesPanel.Scroll(column);
            var gearNode = MessagesPanel.Node(scroll, "gear");
            var containers = MessagesPanel.Node(scroll, "containers");
            try
            {
                Carried(gearNode, containers, body);
                var gearHolder = gearNode.gameObject.GetComponent<LayoutElement>() ?? gearNode.gameObject.AddComponent<LayoutElement>();
                gearHolder.minHeight = gearHolder.preferredHeight = _gearHeight;
                gearHolder.minWidth = gearHolder.preferredWidth = GearCells * CellSize + 40f;
                return;
            }
            catch (Exception e)
            {
                Plugin.LogError("Virtual stash: the body could not be shown like the gear: " + e);
                UnityEngine.Object.Destroy(scroll.gameObject);
                UnityEngine.Object.Destroy(heading.gameObject);
            }
        }

        var title = MessagesPanel.Text(column, _loot.ShortName.Localized().ToUpperInvariant(), 24f, MessagesPanel.Gold, true);
        title.enableWordWrapping = false;
        var content = MessagesPanel.Scroll(column);
        var area = MessagesPanel.Node(content, "loot");
        var flow = new Flow { Area = area, X = 8f, MaxHeight = float.MaxValue };
        var root = _loot;
        if (root.Slots != null)
        {
            foreach (var slot in root.Slots)
            {
                var item = slot.ContainedItem;
                if (item == null)
                {
                    continue;
                }

                if (item is CompoundItem box && !(item is Weapon) && box.Grids != null && box.Grids.Length > 0)
                {
                    ContainerUnit(flow, box, null, false);
                }
                else
                {
                    var size = item.CalculateCellSize();
                    var weapon = item is Weapon;
                    var at = flow.Next(Math.Max(2, size.X) * CellSize, 26f + Math.Max(2, size.Y) * CellSize);
                    SlotBox(flow, at, slot, slot.ID, weapon ? 5 : 2, 2, null, !weapon);
                }
            }
        }

        if (!(root is Weapon) && root.Grids != null && root.Grids.Length > 0 && (root.Slots == null || root.Slots.Length == 0))
        {
            ContainerUnit(flow, root, null, false); // a box, a case, a cupboard: only grids
        }

        var holder = area.gameObject.GetComponent<LayoutElement>() ?? area.gameObject.AddComponent<LayoutElement>();
        holder.minHeight = holder.preferredHeight = flow.Y + 20f;
        holder.minWidth = holder.preferredWidth = flow.ColumnWidth + 24f;
    }

    /// <summary>The inventory of the game: the worn gear in three columns on the left, the containers one below the other next to it.</summary>
    private static float _gearHeight;

    private static void Carried(RectTransform gearArea, RectTransform containerArea, InventoryEquipment source = null)
    {
        var own = source == null; // the own gear, or the equipment of a body (the same look, without the secure container and the cases)
        var equipment = source ?? StashScreen.CurrentProfile?.Inventory?.Equipment;
        if (equipment == null)
        {
            MessagesPanel.Text(gearArea, "No character.", 22f, MessagesPanel.Ink, false);
            return;
        }

        Slot S(EquipmentSlot s) => equipment.GetSlot(s);

        // the worn gear: three columns of 2 cells, the guns across two of them
        var gear = new Flow { Area = gearArea };
        var colGap = 20f;
        float Col(int i) => 8f + (i == 0 ? 0f : i == 1 ? 2 * CellSize + colGap : 5 * CellSize + colGap); // the guns across the first two columns need five cells
        float y = 0f;
        var bandA = SlotBox(gear, new Vector2(Col(0), -y), S(EquipmentSlot.Earpiece), "Earpiece", 2, 2);
        SlotBox(gear, new Vector2(Col(1), -y), S(EquipmentSlot.Headwear), "Headwear", 2, 2);
        SlotBox(gear, new Vector2(Col(2), -y), S(EquipmentSlot.FaceCover), "Face cover", 2, 2);
        y += 26f + 2 * CellSize + 12f;
        var armband = SlotBox(gear, new Vector2(Col(0), -y), S(EquipmentSlot.ArmBand), "Armband", 2, 1);
        SlotBox(gear, new Vector2(Col(1), -y), S(EquipmentSlot.ArmorVest), "Body armor", 2, 2);
        SlotBox(gear, new Vector2(Col(2), -y), S(EquipmentSlot.Eyewear), "Eyewear", 2, 2);
        var dogtagY = y + 26f + armband.H * CellSize + 10f;
        var dog = SlotBox(gear, new Vector2(Col(0), -dogtagY), S(EquipmentSlot.Dogtag), "Tag", 1, 1, "Tag");
        if (own)
        {
            OwnLevel((RectTransform)Blocks[Blocks.Count - 1].transform);
        }
        y = Math.Max(y + 26f + 2 * CellSize, dogtagY + 26f + dog.H * CellSize) + 12f;
        var sling = SlotBox(gear, new Vector2(Col(0), -y), S(EquipmentSlot.FirstPrimaryWeapon), "On sling", 5, 2, null, false);
        SlotBox(gear, new Vector2(Col(2), -y), S(EquipmentSlot.Holster), "Holster", 2, 2);
        y += 26f + Math.Max(2, sling.H) * CellSize + 12f;
        var back = SlotBox(gear, new Vector2(Col(0), -y), S(EquipmentSlot.SecondPrimaryWeapon), "On back", 5, 2, null, false);
        var sheath = SlotBox(gear, new Vector2(Col(2), -y), S(EquipmentSlot.Scabbard), "Sheath", 2, 2);
        var secureAt = new Vector2(Col(2), -(y + 26f + sheath.H * CellSize + 12f)); // the secure container goes under the sheath
        if (own)
        {
            BodyPanel(gear, new Vector2(Col(0), -(y + 26f + Math.Max(2, back.H) * CellSize + 12f)), 5 * CellSize); // the empty place under the weapons: how the body is
        }
        _gearHeight = own ? -secureAt.y + 26f + 2 * CellSize + 12f + 70f : y + 26f + Math.Max(2, Math.Max(back.H, sheath.H)) * CellSize + 20f;

        // the containers: the slot box on the left, its grids to the right of it
        // left of the rig and the backpack a square of 4 x 4 cells with their picture, to take them by (author 2026-12-05); the whole column starts behind it
        var handle = 2f * CellSize + 14f;
        var flow = new Flow { Area = containerArea, X = 8f + handle, MaxHeight = float.MaxValue };
        void Container(EquipmentSlot which, string name, Flow into = null, Vector2? place = null)
        {
            var f = into ?? flow;
            var slot = S(which);
            var item = slot?.ContainedItem;
            if (item is CompoundItem box && box.Grids != null && box.Grids.Length > 0)
            {
                var square = place == null && (which == EquipmentSlot.TacticalVest || which == EquipmentSlot.Backpack);
                var top = f.Y;
                ContainerUnit(f, box, place, !square); // the picture is in the square, not once more behind the grids
                if (square)
                {
                    SlotBox(f, new Vector2(f.X - handle, -top), slot, name, 2, 2);
                    f.Y = Math.Max(f.Y, top + 26f + 2f * CellSize + 10f);
                }
            }
            else
            {
                var at = place ?? f.Next(2 * CellSize, 26f + 2 * CellSize);
                SlotBox(f, at, slot, name, 2, 2);
            }
        }

        try
        {
            if (own)
            {
                Container(EquipmentSlot.SecuredContainer, "Secure container", gear, secureAt);
                var secure = S(EquipmentSlot.SecuredContainer)?.ContainedItem as CompoundItem;
                var secureRows = secure?.Grids != null && secure.Grids.Length > 0 ? secure.Grids.Max(g => g.GridHeight) : 2;
                MoneyPanel(gear, secureAt + new Vector2(0f, -(26f + Math.Max(2, secureRows) * CellSize + 8f)), 5 * CellSize);
            }

            Container(EquipmentSlot.TacticalVest, "Tactical rig");
            // the pockets: no slot box, the cells in a row
            var pockets = S(EquipmentSlot.Pockets)?.ContainedItem as CompoundItem;
            if (pockets != null && pockets.Grids != null && pockets.Grids.Length > 0)
            {
                var width = pockets.Grids.Sum(g => g.GridWidth * CellSize + GridGap);
                var height = pockets.Grids.Max(g => g.GridHeight) * CellSize;
                var at = flow.Next(width, 26f + height);
                Heading(flow, at, "POCKETS", width);
                GridsAt(flow, at + new Vector2(0f, -26f), pockets, 100000f);
            }

            SpecialRow(flow, pockets, own);
            Container(EquipmentSlot.Backpack, "Backpack");
            var holder = containerArea.gameObject.GetComponent<LayoutElement>() ?? containerArea.gameObject.AddComponent<LayoutElement>();
            holder.minHeight = holder.preferredHeight = flow.Y + 20f;
            holder.minWidth = holder.preferredWidth = flow.X + flow.ColumnWidth + 16f;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the containers are not shown: " + e);
        }
    }

    private static readonly (EBodyPart Part, string Name)[] BodyParts = { (EBodyPart.Head, "Head"), (EBodyPart.Chest, "Chest"), (EBodyPart.Stomach, "Stomach"), (EBodyPart.LeftArm, "L arm"), (EBodyPart.RightArm, "R arm"), (EBodyPart.LeftLeg, "L leg"), (EBodyPart.RightLeg, "R leg") };
    private static readonly List<(RectTransform Row, TextMeshProUGUI Text, EBodyPart Part, string Name)> BodyRows = new List<(RectTransform, TextMeshProUGUI, EBodyPart, string)>();
    private static TextMeshProUGUI _bodyText;
    private static float _bodyAt;

    /// <summary>How the body is (author 2026-12-03): a row for each part with its hit points, fracture, bleedings and blacked-out state, then pain, energy and water; it follows while the window is open. A medical item dropped on a row is used on that part.</summary>
    private static void BodyPanel(Flow flow, Vector2 at, float width)
    {
        Heading(flow, at, "BODY", width);
        BodyRows.Clear();
        const float rowHeight = 22f;
        for (var i = 0; i < BodyParts.Length; i++)
        {
            var node = MessagesPanel.Node(flow.Area, "body " + BodyParts[i].Name);
            node.anchorMin = node.anchorMax = node.pivot = new Vector2(0f, 1f);
            node.anchoredPosition = at + new Vector2(0f, -28f - i * rowHeight);
            node.sizeDelta = new Vector2(width, rowHeight);
            node.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 10);
            var label = MessagesPanel.Node(node, "text");
            MessagesPanel.Stretch(label);
            var text = label.gameObject.AddComponent<TextMeshProUGUI>();
            text.fontSize = 17f;
            text.color = MessagesPanel.Ink;
            text.alignment = TextAlignmentOptions.MidlineLeft;
            text.margin = new Vector4(6f, 0f, 4f, 0f);
            text.enableWordWrapping = false;
            text.richText = true;
            text.raycastTarget = false;
            BodyRows.Add((node, text, BodyParts[i].Part, BodyParts[i].Name));
        }

        var rest = MessagesPanel.Node(flow.Area, "body rest");
        rest.anchorMin = rest.anchorMax = rest.pivot = new Vector2(0f, 1f);
        rest.anchoredPosition = at + new Vector2(0f, -28f - BodyParts.Length * rowHeight - 6f);
        rest.sizeDelta = new Vector2(width, 4 * rowHeight);
        _bodyText = rest.gameObject.AddComponent<TextMeshProUGUI>();
        _bodyText.fontSize = 17f;
        _bodyText.color = MessagesPanel.Ink;
        _bodyText.alignment = TextAlignmentOptions.TopLeft;
        _bodyText.margin = new Vector4(6f, 0f, 0f, 0f);
        _bodyText.enableWordWrapping = false;
        _bodyText.richText = true;
        _bodyText.raycastTarget = false;
        BodyRefresh();
    }

    private static TextMeshProUGUI _moneyText;
    private static float _moneyAt;
    private static long[] _moneyStash = new long[3];
    private static readonly string[] MoneyTpl = { "5449016a4bdc2d6f028b456f", "5696686a4bdc2da3298b456a", "569668774bdc2da2298b4568" };
    private static readonly string[] MoneySign = { "RUB", "USD", "EUR" };

    /// <summary>The money under the secure container (author 2026-12-04): roubles, dollars and euros, carried | in the stash.</summary>
    private static void MoneyPanel(Flow flow, Vector2 at, float width)
    {
        var node = MessagesPanel.Node(flow.Area, "money");
        node.anchorMin = node.anchorMax = node.pivot = new Vector2(0f, 1f);
        node.anchoredPosition = at;
        node.sizeDelta = new Vector2(width, 66f);
        _moneyText = node.gameObject.AddComponent<TextMeshProUGUI>();
        _moneyText.fontSize = 17f;
        _moneyText.color = MessagesPanel.Ink;
        _moneyText.alignment = TextAlignmentOptions.TopLeft;
        _moneyText.margin = new Vector4(6f, 0f, 0f, 0f);
        _moneyText.enableWordWrapping = false;
        _moneyText.richText = true;
        _moneyText.raycastTarget = false;
        _moneyAt = 0f;
        MoneyRefresh();
    }

    private static async void MoneyStashLoad()
    {
        try
        {
            var reply = Newtonsoft.Json.Linq.JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/stash/list", "{}"));
            var sums = new long[3];
            foreach (var e in reply["Items"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
            {
                var i = Array.IndexOf(MoneyTpl, (string)e["Tpl"]);
                if (i >= 0)
                {
                    sums[i] += (long?)e["Count"] ?? 1;
                }
            }

            _moneyStash = sums;
        }
        catch (Exception)
        {
        }
    }

    /// <summary>A number that is too wide is shortened: 342,868 stays, 1,250,000 becomes 1.25M, 3,460,200 3.46M, 123,456 123.5k.</summary>
    private static string Short(long n) => n >= 1000000 ? (n / 1000000d).ToString("0.##") + "M" : n >= 100000 ? (n / 1000d).ToString("0.#") + "k" : n.ToString("N0");

    private static void MoneyRefresh()
    {
        if (_moneyText == null)
        {
            return;
        }

        try
        {
            var carried = new long[3];
            var gear = GamePlayerOwner.MyPlayer?.Profile?.Inventory?.Equipment;
            if (gear != null)
            {
                foreach (var item in gear.GetAllItems())
                {
                    var i = Array.IndexOf(MoneyTpl, item.TemplateId.ToString());
                    if (i >= 0)
                    {
                        carried[i] += item.StackObjectsCount;
                    }
                }
            }

            var lines = new List<string> { "<color=#8a8a7e>MONEY  carried | stash</color>" };
            for (var i = 0; i < 3; i++)
            {
                lines.Add(MoneySign[i] + "  " + Short(carried[i]) + "  |  " + Short(_moneyStash[i]));
            }

            _moneyText.text = string.Join("\n", lines);
        }
        catch (Exception)
        {
        }
    }

    private static void BodyTick()
    {
        if (_moneyText != null && Time.unscaledTime >= _moneyAt)
        {
            _moneyAt = Time.unscaledTime + 3f;
            MoneyStashLoad();
            MoneyRefresh();
        }

        if (_bodyText != null && Time.unscaledTime >= _bodyAt)
        {
            _bodyAt = Time.unscaledTime + 1f;
            BodyRefresh();
        }
    }

    private static void BodyRefresh()
    {
        try
        {
            var health = GamePlayerOwner.MyPlayer?.ActiveHealthController;
            if (health == null)
            {
                _bodyText.text = "<color=#8a8a7e>no character</color>";
                return;
            }

            const string red = "#e06060", amber = "#d8a850";
            foreach (var row in BodyRows)
            {
                if (row.Text == null)
                {
                    continue;
                }

                var hp = health.GetBodyPartHealth(row.Part);
                var tags = new List<string>();
                if (health.IsBodyPartDestroyed(row.Part))
                {
                    tags.Add("<color=" + red + ">blacked out</color>");
                }

                if (health.FindActiveEffect<EFT.HealthSystem.IHeavyBleeding>(row.Part) != null)
                {
                    tags.Add("<color=" + red + ">heavy bleeding</color>");
                }

                if (health.FindActiveEffect<EFT.HealthSystem.ILightBleeding>(row.Part) != null)
                {
                    tags.Add("<color=" + amber + ">bleeding</color>");
                }

                if (health.FindActiveEffect<EFT.HealthSystem.IFracture>(row.Part) != null)
                {
                    tags.Add("<color=" + amber + ">fracture</color>");
                }

                var hurt = hp.Current < hp.Maximum - 0.5f;
                // in the hideout the buffs of the stations: the hit points of the hour go to the parts in order (the first hurt one gets them now), a blacked-out part comes back after the wait
                var buff = "";
                if (HideoutRegen.Shows)
                {
                    var firstHurt = HideoutRegen.HealOrderOf.FirstOrDefault(p => !health.IsBodyPartDestroyed(p) && health.GetBodyPartHealth(p).Current < health.GetBodyPartHealth(p).Maximum - 0.5f);
                    var firstBlack = HideoutRegen.BlackOrderOf.FirstOrDefault(p => health.IsBodyPartDestroyed(p));
                    if (hurt && row.Part == firstHurt && HideoutRegen.HealthPerHour > 0.01)
                    {
                        buff = "   <color=#70d080>+" + Math.Round(HideoutRegen.HealthPerHour, 1) + "/h</color>";
                    }
                    else if (hurt && !health.IsBodyPartDestroyed(row.Part) && HideoutRegen.HealthPerHour > 0.01)
                    {
                        buff = "   <color=#8a8a7e>next</color>";
                    }

                    if (health.IsBodyPartDestroyed(row.Part) && row.Part == firstBlack)
                    {
                        buff = "   <color=#70d080>back in " + Math.Round(HideoutRegen.BlackWaitLeft, 1) + " h</color>";
                    }
                }

                row.Text.text = (hurt ? "<color=" + amber + ">" : "") + row.Name + "  " + Mathf.RoundToInt(hp.Current) + "/" + Mathf.RoundToInt(hp.Maximum) + (hurt ? "</color>" : "") + (tags.Count > 0 ? "   " + string.Join(", ", tags) : "") + buff;
            }

            var lines = new List<string>();
            if (health.FindActiveEffect<EFT.HealthSystem.IPain>(EBodyPart.Common) != null)
            {
                lines.Add("<color=" + amber + ">Pain</color>");
            }

            var hungry = health.Energy.Current < health.Energy.Maximum * 0.3f;
            var thirsty = health.Hydration.Current < health.Hydration.Maximum * 0.3f;
            var energyBuff = HideoutRegen.Shows && HideoutRegen.EnergyPerHour > 0.01 ? "   <color=#70d080>+" + Math.Round(HideoutRegen.EnergyPerHour, 1) + "/h</color>" : "";
            var waterBuff = HideoutRegen.Shows && HideoutRegen.HydrationPerHour > 0.01 ? "   <color=#70d080>+" + Math.Round(HideoutRegen.HydrationPerHour, 1) + "/h</color>" : "";
            lines.Add((hungry ? "<color=" + red + ">" : "") + "Energy  " + Mathf.RoundToInt(health.Energy.Current) + "/" + Mathf.RoundToInt(health.Energy.Maximum) + (hungry ? "  hungry</color>" : "") + energyBuff);
            lines.Add((thirsty ? "<color=" + red + ">" : "") + "Water  " + Mathf.RoundToInt(health.Hydration.Current) + "/" + Mathf.RoundToInt(health.Hydration.Maximum) + (thirsty ? "  thirsty</color>" : "") + waterBuff);
            var carrier = GamePlayerOwner.MyPlayer;
            if (carrier?.Inventory != null)
            {
                var over = carrier.Physical != null && carrier.Physical.Overweight > 0.01f;
                lines.Add((over ? "<color=" + amber + ">" : "") + "Weight  " + carrier.Inventory.TotalWeight.Value.ToString("0.0") + (carrier.Physical != null ? " / " + carrier.Physical.BaseOverweightLimits.y.ToString("0") : "") + " kg" + (over ? "  overweight</color>" : ""));
            }

            if (ZoneProtect.Active)
            {
                lines.Add("<color=#70d080>Safe zone: immortal, invisible</color>");
            }
            _bodyText.text = string.Join("\n", lines);
        }
        catch (Exception e)
        {
            _bodyText.text = "<color=#8a8a7e>" + e.Message + "</color>";
        }
    }

    /// <summary>The body part whose row lies under this screen position (a medical item is dropped on it), or none.</summary>
    internal static EBodyPart? BodyPartAt(Vector2 screen)
    {
        foreach (var row in BodyRows)
        {
            if (row.Row != null && row.Row.gameObject.activeInHierarchy && RectTransformUtility.RectangleContainsScreenPoint(row.Row, screen, null))
            {
                return row.Part;
            }
        }

        return null;
    }

    /// <summary>A medical item dropped on a row of the body: the treatment is applied to that part (the game's own check says whether the item can be used there).</summary>
    internal static async void HealPart(Item item, EBodyPart part)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var health = player?.ActiveHealthController;
            if (!(item is Meds meds) || health == null)
            {
                Redraw();
                return;
            }

            if (!player.HealthController.CanApplyItem(meds, part))
            {
                NotificationGate.Warn(meds.ShortName.Localized() + " cannot be used on this part.");
                Redraw();
                return;
            }

            Plugin.Log("TEST body: " + meds.ShortName.Localized() + " dropped on " + part + " - used there.");
            await AfterUse(() =>
            {
                if (!UseInHands(meds, part, 1f))
                {
                    health.DoMedEffect(meds, part, 1f);
                }
            });
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: treating a body part: " + e.Message);
            Redraw();
        }
    }

    internal static readonly List<VStashCase> Cases = new List<VStashCase>();

    private static async Task RefreshCases(bool force = false)
    {
        try
        {
            // only the first time: later the server's lists change only through moves, the start of a raid and the case window, and these refresh them (author 2026-12-03: every opening lagged)
            if (force || !Keyring.Loaded)
            {
                await Keyring.Refresh();
            }

            if (force || !MapCase.Loaded)
            {
                await MapCase.Refresh();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: reading the cases failed: " + e.Message);
        }
    }

    private const string KeyToolTpl = "59fafd4b86f7745ca07e1232", DocumentsCaseTpl = "590c60fc86f77412b13fddcf";

    /// <summary>The special slots of the pockets as cells of 1 x 1, and next to them the key ring and the map case (our own containers, kept by the server) as two more cells of 1 x 1.</summary>
    private static void SpecialRow(Flow flow, Item pockets, bool cases = true)
    {
        var slots = (pockets as CompoundItem)?.Slots ?? new Slot[0];
        var count = slots.Length + (cases ? 2 : 0);
        var at = flow.Next(count * CellSize, 26f + CellSize);
        Heading(flow, at, "SPECIAL SLOTS", count * CellSize);
        for (var i = 0; i < slots.Length; i++)
        {
            var cell = MessagesPanel.Node(flow.Area, "special slot");
            cell.anchorMin = cell.anchorMax = cell.pivot = new Vector2(0f, 1f);
            cell.anchoredPosition = at + new Vector2(i * CellSize, -26f);
            cell.sizeDelta = new Vector2(CellSize, CellSize);
            cell.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 14);
            var block = cell.gameObject.AddComponent<VStashBlock>();
            block.Slot = slots[i];
            block.Width = block.Height = 1;
            Blocks.Add(block);
            if (slots[i].ContainedItem != null)
            {
                DrawAt(block, slots[i].ContainedItem, 0, 0, false, true, 1, 1);
            }
        }

        if (!cases)
        {
            return;
        }

        CaseTile(flow, at + new Vector2(slots.Length * CellSize, -26f), "key", KeyToolTpl, Keyring.Snapshot().Count);
        CaseTile(flow, at + new Vector2((slots.Length + 1) * CellSize, -26f), "map", DocumentsCaseTpl, MapCase.Snapshot().Count);
    }

    private static void CaseTile(Flow flow, Vector2 at, string kind, string lookTpl, int count)
    {
        var tile = MessagesPanel.Node(flow.Area, kind == "key" ? "key ring" : "map case");
        tile.anchorMin = tile.anchorMax = tile.pivot = new Vector2(0f, 1f);
        tile.anchoredPosition = at;
        tile.sizeDelta = new Vector2(CellSize, CellSize);
        tile.gameObject.AddComponent<Image>().color = new Color32(60, 58, 50, 255);
        var holder = tile.gameObject.AddComponent<VStashCase>();
        holder.Kind = kind;
        Cases.Add(holder);
        var picture = MessagesPanel.Node(tile, "picture");
        MessagesPanel.Stretch(picture);
        var image = picture.gameObject.AddComponent<Image>();
        image.preserveAspect = true;
        image.raycastTarget = false;
        image.enabled = false;
        var made = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), lookTpl, null);
        if (made != null)
        {
            var view = picture.gameObject.AddComponent<MessagesIcon>();
            view.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(made);
            view.Target = image;
        }

        var number = MessagesPanel.Node(tile, "count");
        MessagesPanel.Stretch(number);
        var text = number.gameObject.AddComponent<TextMeshProUGUI>();
        text.text = count.ToString();
        text.fontSize = 14f;
        text.color = MessagesPanel.Gold;
        text.alignment = TextAlignmentOptions.BottomRight;
        text.raycastTarget = false;
    }

    /// <summary>A click on the key ring or the map case: a small list of what is in it next to the tile; a click on one takes it out into the stash.</summary>
    internal static void OpenCase(VStashCase holder, Vector2 screen)
    {
        CloseMenu();
        if (_canvas == null || _busy)
        {
            return;
        }

        var tpls = holder.Kind == "key" ? Keyring.Snapshot().Select(s => s.Tpl).ToList() : MapCase.Snapshot();
        // about a square (100 keys are 10 x 10, not 5 x 20 that runs off the screen)
        var cols = Math.Max(5, (int)Math.Ceiling(Math.Sqrt(tpls.Count)));
        var rows = Math.Max(1, (tpls.Count + cols - 1) / cols);
        var popup = MessagesPanel.Node(_canvas.transform, "case list");
        _menu = popup;
        OnTop(popup);
        popup.anchorMin = popup.anchorMax = Vector2.zero;
        popup.pivot = new Vector2(0f, 1f);
        var root = (RectTransform)_canvas.transform;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, screen, null, out var local);
        var popupSize = new Vector2(cols * CellSize + 20f, 44f + rows * CellSize + 10f);
        popup.sizeDelta = popupSize;
        var wanted = local + root.rect.size * 0.5f;
        // the whole list stays on the screen (the corner is the top left one, counted from the bottom left of the window)
        popup.anchoredPosition = new Vector2(Mathf.Clamp(wanted.x, 10f, Mathf.Max(10f, root.rect.width - popupSize.x - 10f)), Mathf.Clamp(wanted.y, Mathf.Min(root.rect.height - 10f, popupSize.y + 10f), root.rect.height - 10f));
        popup.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 250);
        var title = MessagesPanel.Text(popup, (holder.Kind == "key" ? "KEY RING" : "MAP CASE") + "  (" + tpls.Count + ")  -  click to take out", 16f, MessagesPanel.Gold, true);
        title.enableWordWrapping = false;
        var titleRect = title.rectTransform;
        titleRect.anchorMin = titleRect.anchorMax = titleRect.pivot = new Vector2(0f, 1f);
        titleRect.anchoredPosition = new Vector2(10f, -8f);
        titleRect.sizeDelta = new Vector2(cols * CellSize, 28f);
        for (var i = 0; i < tpls.Count; i++)
        {
            var tile = MessagesPanel.Node(popup, "tile");
            tile.anchorMin = tile.anchorMax = tile.pivot = new Vector2(0f, 1f);
            tile.anchoredPosition = new Vector2(10f + i % cols * CellSize, -(44f + i / cols * CellSize));
            tile.sizeDelta = new Vector2(CellSize - 2f, CellSize - 2f);
            tile.gameObject.AddComponent<Image>().color = new Color32(60, 58, 50, 255);
            var click = tile.gameObject.AddComponent<VStashCaseTile>();
            click.Kind = holder.Kind;
            click.Tpl = tpls[i];
            var picture = MessagesPanel.Node(tile, "picture");
            MessagesPanel.Stretch(picture);
            var image = picture.gameObject.AddComponent<Image>();
            image.preserveAspect = true;
            image.raycastTarget = false;
            image.enabled = false;
            var made = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpls[i], null);
            if (made != null)
            {
                var view = picture.gameObject.AddComponent<MessagesIcon>();
                view.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(made);
                view.Target = image;
                // the name under the mouse, the label at the top left (a map: its name, a key: its map) and the uses left of a key at the bottom right
                var hover = tile.gameObject.AddComponent<VStashOfferHover>();
                hover.Item = made;
                var tileTag = TagOf(made);
                if (tileTag != null)
                {
                    var tagNode = MessagesPanel.Node(tile, "tag");
                    MessagesPanel.Stretch(tagNode);
                    var tagText = tagNode.gameObject.AddComponent<TextMeshProUGUI>();
                    tagText.text = tileTag;
                    tagText.fontSize = 11f;
                    tagText.color = MessagesPanel.Gold;
                    tagText.alignment = TextAlignmentOptions.TopLeft;
                    tagText.margin = new Vector4(3f, 2f, 0f, 0f);
                    tagText.enableWordWrapping = false;
                    tagText.overflowMode = TextOverflowModes.Ellipsis;
                    tagText.raycastTarget = false;
                }

                if (holder.Kind == "key" && Keyring.KeyOf(made) != null && !string.IsNullOrEmpty(made.ShortName.Localized()))
                {
                    // the short name of the key as the game writes it on the icon, bottom left
                    var nameNode = MessagesPanel.Node(tile, "short name");
                    MessagesPanel.Stretch(nameNode);
                    var nameText = nameNode.gameObject.AddComponent<TextMeshProUGUI>();
                    nameText.text = made.ShortName.Localized();
                    nameText.fontSize = 11f;
                    nameText.color = MessagesPanel.Ink;
                    nameText.alignment = TextAlignmentOptions.BottomLeft;
                    nameText.margin = new Vector4(3f, 0f, 0f, 3f);
                    nameText.enableWordWrapping = false;
                    nameText.overflowMode = TextOverflowModes.Ellipsis;
                    nameText.raycastTarget = false;
                }

                var component = Keyring.KeyOf(made);
                if (holder.Kind == "key" && component != null && component.Template.MaximumNumberOfUsage > 0)
                {
                    var used = Keyring.Snapshot().ElementAtOrDefault(i).Used;
                    var left = Math.Max(0, component.Template.MaximumNumberOfUsage - used);
                    var usesNode = MessagesPanel.Node(tile, "uses");
                    MessagesPanel.Stretch(usesNode);
                    var usesText = usesNode.gameObject.AddComponent<TextMeshProUGUI>();
                    usesText.text = left + "/" + component.Template.MaximumNumberOfUsage;
                    usesText.fontSize = 12f;
                    usesText.color = MessagesPanel.Ink;
                    usesText.alignment = TextAlignmentOptions.BottomRight;
                    usesText.margin = new Vector4(0f, 0f, 3f, 4f);
                    usesText.raycastTarget = false;
                }
            }
        }
    }

    internal static VStashCase CaseAt(Vector2 pointer)
    {
        foreach (var holder in Cases)
        {
            if (holder != null && RectTransformUtility.RectangleContainsScreenPoint((RectTransform)holder.transform, pointer, null))
            {
                return holder;
            }
        }

        return null;
    }

    private static bool BelongsTo(Item item, string kind) => kind == "key" ? Keyring.KeyOf(item) != null : MapCase.IsMapItem(item);

    internal static void ShowCaseFrame(Item item, VStashCase holder)
    {
        if (_frame == null)
        {
            _frame = MessagesPanel.Node(holder.transform, "drop frame");
            _frame.gameObject.AddComponent<Image>().raycastTarget = false;
        }

        _frame.gameObject.SetActive(true);
        _frame.SetParent(holder.transform, false);
        _frame.SetAsLastSibling();
        MessagesPanel.Stretch(_frame);
        _frame.GetComponent<Image>().color = BelongsTo(item, holder.Kind) ? new Color32(70, 200, 100, 110) : new Color32(220, 60, 60, 110);
    }

    /// <summary>An item was let go over the key ring or the map case: put in when it is a key or a map (a stash item by its id, a carried one through the player).</summary>
    internal static void PutIntoCase(Item item, VStashCase holder)
    {
        if (!BelongsTo(item, holder.Kind))
        {
            NotificationGate.Warn(holder.Kind == "key" ? "Only keys go into the key ring." : "Only maps go into the map case.");
            Redraw();
            return;
        }

        var tpl = item.TemplateId.ToString();
        var inStash = StashHolds(item);
        var player = GamePlayerOwner.MyPlayer;
        if (!inStash && player == null)
        {
            NotificationGate.Warn("A carried item can only be put in while you have a character in the world.");
            Redraw();
            return;
        }

        Func<Task<bool>> put = async () => holder.Kind == "key"
            ? await Keyring.PutIn(player, inStash ? null : item, inStash ? item.Id : null, tpl, Keyring.KeyOf(item)?.NumberOfUsages ?? 0)
            : await MapCase.PutIn(player, inStash ? null : item, inStash ? item.Id : null, tpl);
        if (_stash != null)
        {
            ServerAction(put);
            return;
        }

        PutIntoCaseCarried(put);
    }

    /// <summary>In the world there is no stash to read again (the window of a raid, the zone of a trader): the carried item goes into the case, the case is read again, the window is drawn anew. (Before, the drop did nothing there.)</summary>
    private static async void PutIntoCaseCarried(Func<Task<bool>> put)
    {
        if (_busy)
        {
            NotificationGate.Warn("One moment, saving.");
            Redraw();
            return;
        }

        _busy = true;
        try
        {
            await put();
            await RefreshCases(true);
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: putting an item into the case: " + e.Message);
        }
        finally
        {
            _busy = false;
            Redraw();
        }
    }

    internal static void TakeFromCase(string kind, string tpl)
    {
        ServerAction(() => kind == "key" ? Keyring.TakeOutKind(tpl) : MapCase.TakeOut(tpl));
    }

    private static void Draw(VStashBlock block, Item item)
    {
        if (item.CurrentAddress is not GridItemAddress address)
        {
            return;
        }

        var at = address.LocationInGrid;
        DrawAt(block, item, at.x, at.y, at.r == ItemRotation.Vertical, true);
    }

    /// <summary>The picture of an item lies flat; a turned item (its box is upright) gets the picture turned a quarter, as the game shows it.</summary>
    internal static void FitPicture(RectTransform box, bool rotated)
    {
        var picture = box.Find("picture") as RectTransform;
        if (picture == null)
        {
            return;
        }

        if (!rotated)
        {
            picture.localRotation = Quaternion.identity;
            MessagesPanel.Stretch(picture);
            return;
        }

        picture.anchorMin = picture.anchorMax = picture.pivot = new Vector2(0.5f, 0.5f);
        picture.anchoredPosition = Vector2.zero;
        picture.sizeDelta = new Vector2(box.sizeDelta.y, box.sizeDelta.x);
        picture.localRotation = Quaternion.Euler(0f, 0f, -90f);
    }

    /// <summary>A small padlock (locked) or pin (pinned) in the top left corner of an item, drawn from plain bars (author 2026-12-03).</summary>
    private static void PinLockBadge(RectTransform box, bool locked)
    {
        RectTransform Bar(RectTransform parent, float x, float y, float w, float h, Color color, float turn = 0f)
        {
            var bar = MessagesPanel.Node(parent, "badge");
            bar.anchorMin = bar.anchorMax = bar.pivot = new Vector2(0f, 1f);
            bar.anchoredPosition = new Vector2(x, -y);
            bar.sizeDelta = new Vector2(w, h);
            bar.localRotation = Quaternion.Euler(0f, 0f, turn);
            var image = bar.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            return bar;
        }

        var holder = MessagesPanel.Node(box, "pin lock badge");
        holder.anchorMin = holder.anchorMax = holder.pivot = new Vector2(0f, 1f);
        holder.anchoredPosition = new Vector2(3f, -3f);
        holder.sizeDelta = new Vector2(16f, 18f);
        var back = holder.gameObject.AddComponent<Image>();
        back.color = new Color32(10, 10, 9, 200);
        back.raycastTarget = false;
        var ink = (Color)MessagesPanel.Ink;
        if (locked)
        {
            Bar(holder, 3f, 1f, 2f, 7f, ink);   // the shackle: two posts and a bar
            Bar(holder, 11f, 1f, 2f, 7f, ink);
            Bar(holder, 3f, 1f, 10f, 2f, ink);
            Bar(holder, 2f, 8f, 12f, 8f, ink);  // the body
            Bar(holder, 7f, 10f, 2f, 4f, new Color32(10, 10, 9, 255)); // the keyhole
        }
        else
        {
            var gold = (Color)MessagesPanel.Gold;
            Bar(holder, 4f, 2f, 8f, 8f, gold, 45f); // the pin: a turned square with a point
            Bar(holder, 7f, 10f, 2f, 6f, gold);
        }
    }

    private static void DrawAt(VStashBlock block, Item item, int x, int y, bool rotated, bool movable, int forceW = 0, int forceH = 0)
    {
        var cells = item.CalculateCellSize();
        var w = rotated ? cells.Y : cells.X;
        var h = rotated ? cells.X : cells.Y;
        var baseW = cells.X;
        var baseH = cells.Y;
        if (forceW > 0)
        {
            // the picture is fitted into the place of a slot (the game scales the item to its slot): the box is the slot's, the item keeps its own size for the rules
            w = baseW = forceW;
            h = baseH = forceH;
        }

        if (Unsearched(item))
        {
            DrawUnknown(block, item, x, y, rotated);
            return;
        }

        Items[item.Id] = item;

        var box = MessagesPanel.Node(block.transform, item.ShortName.Localized());
        box.anchorMin = box.anchorMax = box.pivot = new Vector2(0f, 1f);
        box.anchoredPosition = new Vector2(x * CellSize + 1f, -(y * CellSize + 1f));
        box.sizeDelta = new Vector2(w * CellSize - 2f, h * CellSize - 2f);
        var locked = item.PinLockState == EItemPinLockState.Locked || Unlootable(item);
        box.gameObject.AddComponent<Image>().color = locked ? new Color32(80, 50, 46, 255) : item.PinLockState == EItemPinLockState.Pinned ? new Color32(70, 66, 40, 255) : TierColor(item) ?? new Color32(60, 58, 50, 255);
        if (movable)
        {
            var mover = box.gameObject.AddComponent<VStashBox>();
            mover.Id = item.Id;
            mover.Home = block;
            mover.BaseW = baseW;
            mover.BaseH = baseH;
            mover.X = x;
            mover.Y = y;
            mover.Rotated = rotated;
            mover.Locked = locked;
            mover.Search = ((item.Name.Localized() ?? "") + " " + (item.ShortName.Localized() ?? "") + " " + item.TemplateId).ToLowerInvariant();
            AllBoxes.Add(mover);
        }

        var picture = MessagesPanel.Node(box, "picture");
        FitPicture(box, forceW == 0 && rotated && cells.X != cells.Y); // a square item looks the same turned
        var image = picture.gameObject.AddComponent<Image>();
        image.preserveAspect = true;
        image.raycastTarget = false;
        image.enabled = false;
        var view = picture.gameObject.AddComponent<MessagesIcon>();
        view.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(item, 1, StaleIcons.Remove(item.Id)); // made anew after the hands worked on it
        view.Target = image;
        if (item.PinLockState != EItemPinLockState.Free)
        {
            PinLockBadge(box, item.PinLockState == EItemPinLockState.Locked);
        }

        if (item.StackObjectsCount > 1)
        {
            var count = MessagesPanel.Node(box, "count");
            MessagesPanel.Stretch(count);
            var text = count.gameObject.AddComponent<TextMeshProUGUI>();
            text.text = item.StackObjectsCount.ToString();
            text.fontSize = 14f;
            text.color = MessagesPanel.Ink;
            text.alignment = TextAlignmentOptions.BottomRight;
            text.raycastTarget = false;
        }

        // armor: its class bottom left, the condition as bar and percent, the single parts in the popup (author 2026-12-05)
        var armor = item is Weapon ? null : ArmorOf(item); // in containers and on the worn slots as well (author 2026-12-05: the helmet showed nothing)
        if (armor != null)
        {
            ClassLabel(box, armor.Value.Class);
        }

        var rig = armor != null && item is CompoundItem holds && holds.Grids != null && holds.Grids.Length > 0;
        if (armor != null && armor.Value.Percent >= 0)
        {
            ArmorCondition(box, armor.Value.Percent, rig);
        }

        var fill = armor != null && !rig ? null : FillOf(item); // a rig keeps how full it is
        if (fill != null)
        {
            // fill level / uses left: a small bar at the bottom and "now/max" at the bottom left
            var bar = MessagesPanel.Node(box, "fill bar");
            bar.anchorMin = new Vector2(0f, 0f);
            bar.anchorMax = new Vector2(Mathf.Clamp01(fill.Value.Relative), 0f);
            bar.pivot = new Vector2(0f, 0f);
            bar.offsetMin = Vector2.zero;
            bar.offsetMax = new Vector2(0f, 3f);
            var barImage = bar.gameObject.AddComponent<Image>();
            barImage.color = fill.Value.Relative > 0.5f ? new Color32(90, 200, 110, 230) : fill.Value.Relative > 0.2f ? new Color32(230, 190, 70, 230) : new Color32(220, 80, 70, 230);
            barImage.raycastTarget = false;
            var label = MessagesPanel.Node(box, "fill text");
            MessagesPanel.Stretch(label);
            var words = label.gameObject.AddComponent<TextMeshProUGUI>();
            words.text = fill.Value.Text;
            words.fontSize = 12f;
            words.color = MessagesPanel.Ink;
            var onRight = item is Magazine || IsGridContainer(item) || Keyring.KeyOf(item) != null; // the uses of a key bottom right as well (author 2026-12-03)
            words.alignment = onRight ? TextAlignmentOptions.BottomRight : item is Weapon ? TextAlignmentOptions.TopRight : TextAlignmentOptions.BottomLeft; // the caliber has the bottom left, the content of a magazine the bottom right
            words.margin = onRight ? new Vector4(0f, 0f, 3f, 4f) : item is Weapon ? new Vector4(0f, 3f, 3f, 0f) : new Vector4(2f, 0f, 0f, 4f);
            words.raycastTarget = false;
        }

        // a map shows its name top left, a key the map it belongs to in short form (CUS, SHO ...)
        var tag = TagOf(item);
        if (tag != null)
        {
            var tagNode = MessagesPanel.Node(box, "tag");
            MessagesPanel.Stretch(tagNode);
            var tagText = tagNode.gameObject.AddComponent<TextMeshProUGUI>();
            tagText.text = tag;
            tagText.fontSize = 11f;
            tagText.color = MessagesPanel.Gold;
            tagText.alignment = TextAlignmentOptions.TopLeft;
            tagText.margin = new Vector4(3f, 2f, 0f, 0f);
            tagText.enableWordWrapping = false;
            tagText.overflowMode = TextOverflowModes.Ellipsis;
            tagText.raycastTarget = false;
        }

        var dogParts = KeyDoors.TagParts(item);
        if (dogParts != null && !string.IsNullOrEmpty(dogParts.Value.Level))
        {
            var levelNode = MessagesPanel.Node(box, "dog tag level");
            MessagesPanel.Stretch(levelNode);
            var levelText = levelNode.gameObject.AddComponent<TextMeshProUGUI>();
            levelText.text = dogParts.Value.Level;
            levelText.fontSize = 13f;
            levelText.color = MessagesPanel.Ink;
            levelText.alignment = TextAlignmentOptions.BottomLeft;
            levelText.margin = new Vector4(3f, 0f, 0f, 3f);
            levelText.raycastTarget = false;
        }

        // the caliber (ammunition, weapons, magazines) bottom left, the content of the magazine in a weapon bottom right (33/50)
        var caliber = CaliberOf(item);
        if (caliber != null)
        {
            var calibre = MessagesPanel.Node(box, "caliber");
            MessagesPanel.Stretch(calibre);
            var label = calibre.gameObject.AddComponent<TextMeshProUGUI>();
            label.text = caliber;
            label.fontSize = 11f;
            label.color = new Color32(231, 229, 212, 190);
            label.alignment = TextAlignmentOptions.BottomLeft;
            label.margin = new Vector4(3f, 0f, 0f, 3f);
            label.enableWordWrapping = false;
            label.raycastTarget = false;
        }

        if (item is Weapon armedWeapon)
        {
            try
            {
                var inserted = armedWeapon.GetCurrentMagazine();
                if (inserted != null)
                {
                    var content = MessagesPanel.Node(box, "magazine content");
                    MessagesPanel.Stretch(content);
                    var contentText = content.gameObject.AddComponent<TextMeshProUGUI>();
                    contentText.text = inserted.Count + "/" + inserted.Cartridges.MaxCount;
                    contentText.fontSize = 13f;
                    contentText.color = MessagesPanel.Ink;
                    contentText.alignment = TextAlignmentOptions.BottomRight;
                    contentText.margin = new Vector4(0f, 0f, 4f, 3f);
                    contentText.raycastTarget = false;
                }
            }
            catch (Exception)
            {
                // no magazine content to show
            }
        }

        if (IsWished(item) && !QuestWants(item)) // wished and asked by a quest: the quest colour wins (author 2026-12-05)
        {
            AddFrame(box, new Color32(80, 150, 255, 255), 2f, "wishlist frame", false); // wished: a blue frame, everywhere (stash, gear, containers)
        }

        if (QuestWants(item))
        {
            QuestMark(box, item); // an active quest asks for it
        }

        // a weapon quest takes it as it is: the quest frame like every quest item (author 2026-12-05); no notice for a weapon that still lies on a body
        if (QuestNotify.HandInFor(item, !InLoot(item)) != null && !QuestWants(item))
        {
            QuestMark(box);
        }

        if (movable && item is AmmoBox emptyBox && emptyBox.Count == 0)
        {
            Emptied[item.Id] = item;
        }
    }

    // ---- frames: blue for the wishlist, a green shimmer for what fits the item that is hovered or dragged

    /// <summary>The fill level or the uses left of an item (magazine, meds, food, key, armor, weapon): the text "now/max" and the relative value.</summary>
    private static readonly Dictionary<string, string> CaliberNames = new Dictionary<string, string>
    {
        { "762x39", "7.62x39" }, { "762x51", "7.62x51" }, { "762x54R", "7.62x54R" }, { "762x25TT", "7.62x25" }, { "556x45NATO", "5.56x45" }, { "545x39", "5.45x39" },
        { "127x55", "12.7x55" }, { "68x51", "6.8x51" }, { "9x18PM", "9x18" }, { "9x19PARA", "9x19" }, { "9x21", "9x21" }, { "9x39", "9x39" }, { "366TKM", ".366" }, { "1143x23ACP", ".45 ACP" }, { "12g", "12 ga" }, { "20g", "20 ga" }, { "23x75", "23x75" }, { "40x46", "40x46" }, { "57x28", "5.7x28" }, { "46x30", "4.6x30" },
    };

    /// <summary>The caliber of ammunition, of a weapon and of a magazine (the one it holds; an empty magazine shows none), in the usual writing where it is known.</summary>
    private static string CaliberOf(Item item)
    {
        try
        {
            string raw = null;
            if (item is Ammo ammo)
            {
                raw = ammo.Caliber;
            }
            else if (item is Weapon weapon)
            {
                raw = weapon.AmmoCaliber;
            }
            else if (item is Magazine magazine)
            {
                raw = magazine.Cartridges.Items.OfType<Ammo>().FirstOrDefault()?.Caliber;
            }

            if (string.IsNullOrEmpty(raw))
            {
                return null;
            }

            return CaliberNames.TryGetValue(raw, out var pretty) ? pretty : raw;
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ---- the colour of the value tier (the scheme of the mod Item Valuation, author 2026-12-02): six tiers from poor to exceptional, by what the item is worth

    private static readonly Color32[] TierColours =
    {
        new Color32(0x40, 0x40, 0x40, 255), // bad
        new Color32(0xa3, 0xa3, 0xa3, 255), // poor
        new Color32(0x0c, 0x3b, 0x08, 255), // fair
        new Color32(0x08, 0x08, 0x3b, 255), // good
        new Color32(0x59, 0x0b, 0x5e, 255), // very good
        new Color32(0x5e, 0x47, 0x0b, 255), // exceptional
    };

    private static Dictionary<string, long> _prices;
    private static Dictionary<string, string> _itemCategory, _categoryParent; // the handbook: the category of an item, the parent of a category
    private static bool _pricesAsked;

    /// <summary>The handbook prices of the server, once (a few hundred kilobytes); the window is drawn anew when they are there.</summary>
    private static async void LoadPrices()
    {
        if (_pricesAsked)
        {
            return;
        }

        _pricesAsked = true;
        try
        {
            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/handbook/list", "{}"));
            var table = new Dictionary<string, long>();
            var categoryOf = new Dictionary<string, string>();
            foreach (var entry in reply["Items"] as JArray ?? new JArray())
            {
                table[(string)entry["Id"]] = (long?)entry["Price"] ?? 0L;
                categoryOf[(string)entry["Id"]] = (string)entry["Parent"] ?? "";
            }

            var parents = new Dictionary<string, string>();
            foreach (var entry in reply["Categories"] as JArray ?? new JArray())
            {
                parents[(string)entry["Id"]] = (string)entry["Parent"] ?? "";
            }

            _itemCategory = categoryOf;
            _categoryParent = parents;
            _prices = table;
            Plugin.Log("TEST virtual stash: " + table.Count + " handbook prices read for the colours of the value tiers - ok.");
            Redraw();
        }
        catch (Exception e)
        {
            _pricesAsked = false;
            Plugin.LogError("Virtual stash: the prices for the tier colours: " + e.Message);
        }
    }

    private static int Tier(double value, params double[] limits)
    {
        for (var i = 0; i < limits.Length; i++)
        {
            if (value < limits[i])
            {
                return i;
            }
        }

        return limits.Length;
    }

    private static int TierUpTo(double value, params double[] limits)
    {
        for (var i = 0; i < limits.Length; i++)
        {
            if (value <= limits[i])
            {
                return i;
            }
        }

        return limits.Length;
    }

    private static long PriceOf(Item item) => _prices != null && _prices.TryGetValue(item.TemplateId.ToString(), out var price) ? price : 0L;

    /// <summary>
    /// The tile colour of an item by its value (the thresholds of Item Valuation): ammunition by penetration, plates by class, weapons by the price of all their parts, keys by price and everything else by price per cell;
    /// money is black. Without the prices (not read yet) the tile keeps its plain colour.
    /// </summary>
    /// <summary>The tier colour at 75 % of its strength (author 2026-12-02): mixed with the plain colour of a tile.</summary>
    private static Color? TierColor(Item item)
    {
        var raw = TierColorRaw(item);
        return raw == null ? (Color?)null : Color.Lerp(new Color32(60, 58, 50, 255), raw.Value, 0.75f);
    }

    private static Color? TierColorRaw(Item item)
    {
        try
        {
            if (_prices == null)
            {
                LoadPrices();
                return null;
            }

            if (item is Ammo ammo)
            {
                return TierColours[TierUpTo(ammo.PenetrationPower, 15, 26, 35, 44, 54)];
            }

            var parent = item.Template.ParentId.ToString();
            var armor = item.GetItemComponent<ArmorComponent>();
            if (armor != null && parent == "644120aa86ffbe10ee032b6f")
            {
                return TierColours[TierUpTo(armor.ArmorClass, 1, 2, 3, 4, 5)]; // armor plates: the class of the plate
            }

            if (parent == "5449016a4bdc2d6f028b456f")
            {
                return new Color32(0x10, 0x10, 0x10, 255); // money
            }

            if (item is Weapon)
            {
                var total = item.GetAllItems().Sum(PriceOf);
                return TierColours[Tier(total, 20000, 40000, 60000, 80000, 100000)];
            }

            if (item.GetItemComponent<KeyComponent>() != null)
            {
                return TierColours[Tier(PriceOf(item), 10000, 20000, 30000, 50000, 75000)];
            }

            var cells = Math.Max(1, item.Width * item.Height);
            return TierColours[Tier(PriceOf(item) / (double)cells, 5000, 10000, 15000, 25000, 35000)];
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>Items that stack: everything with a stack size above 1, whatever class the game made of it (the stack size of barter items is raised by the setting, the power supply unit is no StackableItem).</summary>
    private static bool Stacks(Item item) => item != null && item.StackMaxSize > 1;

    /// <summary>The label at the top left of a map (its name) or a key (the short form of its map).</summary>
    internal static string TagOf(Item item)
    {
        try
        {
            if (item == null)
            {
                return null;
            }

            if (MapCase.IsMapItem(item))
            {
                return item.ShortName.Localized();
            }

            var dog = KeyDoors.TagParts(item);
            if (dog != null)
            {
                return string.IsNullOrEmpty(dog.Value.Side) ? null : dog.Value.Side;
            }

            if (Keyring.KeyOf(item) == null)
            {
                return null;
            }

            return Keyring.MapCodeOf(item.TemplateId.ToString());
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static bool IsGridContainer(Item item) => item is AmmoBox || item is CompoundItem c && !(item is Weapon) && c.Grids != null && c.Grids.Length > 0;

    private static readonly List<GameObject> TargetMarks = new List<GameObject>();

    /// <summary>When an item is lifted: every container and every stack that would take it gets a green cover at once (author 2026-12-03: not only when the item is held above it).</summary>
    internal static void MarkTargets(string id)
    {
        ClearTargets();
        try
        {
            if (!Items.TryGetValue(id, out var item) || item == null)
            {
                return;
            }

            if (item is Meds lifted)
            {
                var health = GamePlayerOwner.MyPlayer?.HealthController;
                foreach (var row in BodyRows)
                {
                    if (row.Row == null || health == null || !health.CanApplyItem(lifted, row.Part))
                    {
                        continue;
                    }

                    var cover = MessagesPanel.Node(row.Row, "target mark");
                    MessagesPanel.Stretch(cover);
                    var coverImage = cover.gameObject.AddComponent<Image>();
                    coverImage.color = new Color32(70, 200, 100, 95);
                    coverImage.raycastTarget = false;
                    TargetMarks.Add(cover.gameObject);
                }
            }

            foreach (var box in AllBoxes.ToList())
            {
                if (box == null || box.Handle || box.Id == id || !Items.TryGetValue(box.Id, out var target) || target == null || !CanTake(item, target))
                {
                    continue;
                }

                var mark = MessagesPanel.Node((RectTransform)box.transform, "target mark");
                MessagesPanel.Stretch(mark);
                var image = mark.gameObject.AddComponent<Image>();
                image.color = new Color32(70, 200, 100, 95);
                image.raycastTarget = false;
                TargetMarks.Add(mark.gameObject);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: marking the places for the item: " + e.Message);
        }
    }

    internal static void ClearTargets()
    {
        foreach (var mark in TargetMarks)
        {
            if (mark != null)
            {
                UnityEngine.Object.Destroy(mark);
            }
        }

        TargetMarks.Clear();
    }

    private static bool CanTake(Item item, Item target)
    {
        if (LiesIn(target, item) || LiesIn(item, target))
        {
            return false;
        }

        // stacks of the same kind, food and medicine of the same kind (the uses go together)
        if (Stacks(item) && Stacks(target) && item.TemplateId == target.TemplateId && target.StackObjectsCount < target.StackMaxSize)
        {
            return true;
        }

        if (UsesOf(item, out _, out _) && UsesOf(target, out _, out _) && SameKind(item, target))
        {
            return true;
        }

        // ammunition into a magazine or an ammunition box that takes it and has room
        if (item is Ammo)
        {
            if ((target as Magazine ?? Inner(target)) is Magazine magazine)
            {
                return magazine.Count < magazine.Cartridges.MaxCount && magazine.Cartridges.CheckCompatibility(item);
            }

            if (target is AmmoBox box)
            {
                return box.Count < box.MaxCount && box.Cartridges.CheckCompatibility(item);
            }
        }

        if (!(target is CompoundItem holder))
        {
            return false;
        }

        // a container takes it into a free place
        if (!(target is Weapon) && holder.Grids != null)
        {
            foreach (var grid in holder.Grids)
            {
                var place = grid.FindFreeSpace(item);
                if (place == null)
                {
                    continue;
                }

                var to = grid.CreateItemAddress(place);
                if (!ItemManipulator.Move(item, to, ControllerFor(item, to), true).Failed)
                {
                    return true;
                }
            }
        }

        // a part, a magazine or a sight that goes onto a weapon (or onto one of its parts), and a magazine that is swapped for the one in the weapon
        foreach (var part in holder.GetAllItems().OfType<CompoundItem>())
        {
            foreach (var slot in part.Slots)
            {
                var to = slot.CreateItemAddress();
                if (!ReferenceEquals(slot.ContainedItem, item) && !ItemManipulator.Move(item, to, ControllerFor(item, to), true).Failed)
                {
                    return true;
                }
            }
        }

        return item is Magazine && MagazineSwapPossible(item, holder);
    }

    private static (string Text, float Relative)? FillOf(Item item)
    {
        try
        {
            if (item is Magazine mag)
            {
                var max = mag.Cartridges.MaxCount;
                return max > 0 ? ($"{mag.Count}/{max}", (float)mag.Count / max) : ((string, float)?)null;
            }

            // a container that lies in a grid (junk box, case, wallet ...): the cells used of all (author 2026-12-03); not what is worn, so the places of the gear do not change when something moves in a bag
            if (item is CompoundItem container && !(item is Weapon) && container.Grids != null && container.Grids.Length > 0 && container.CurrentAddress is GridItemAddress)
            {
                var total = 0;
                var used = 0;
                foreach (var grid in container.Grids)
                {
                    total += grid.GridWidth * grid.GridHeight;
                    foreach (var inside in grid.Items)
                    {
                        var size = inside.CalculateCellSize();
                        used += size.X * size.Y;
                    }
                }

                return total > 0 ? ($"{used}/{total}", (float)used / total) : ((string, float)?)null;
            }

            // an ammunition box: the rounds in it of all it holds, like a magazine
            if (item is AmmoBox ammoBox)
            {
                var most = ammoBox.MaxCount;
                return most > 0 ? ($"{ammoBox.Count}/{most}", (float)ammoBox.Count / most) : ((string, float)?)null;
            }

            var meds = item.GetItemComponent<MedKitComponent>();
            if (meds != null && meds.MaxHpResource > 0)
            {
                return ($"{Math.Round(meds.HpResource)}/{meds.MaxHpResource}", meds.RelativeValue);
            }

            var food = item.GetItemComponent<FoodDrinkComponent>();
            if (food != null && food.MaxResource > 0)
            {
                return ($"{Math.Round(food.HpPercent)}/{Math.Round(food.MaxResource)}", food.RelativeValue);
            }

            var key = item.GetItemComponent<KeyComponent>();
            if (key != null && key.Template.MaximumNumberOfUsage > 0)
            {
                var left = key.Template.MaximumNumberOfUsage - key.NumberOfUsages;
                return ($"{left}/{key.Template.MaximumNumberOfUsage}", key.RelativeValue);
            }

            var resource = item.GetItemComponent<ResourceComponent>();
            if (resource != null && resource.MaxResource > 0)
            {
                return ($"{Math.Round(resource.Value)}/{Math.Round(resource.MaxResource)}", resource.RelativeValue);
            }

            var repair = item.GetItemComponent<RepairableComponent>();
            if (repair != null && repair.MaxDurability > 0 && repair.Durability < repair.MaxDurability - 0.05f)
            {
                return ($"{Math.Round(repair.Durability)}/{Math.Round(repair.MaxDurability)}", repair.RelativeValue); // only when worn down: a new item shows nothing
            }
        }
        catch (Exception)
        {
            // no fill level to show
        }

        return null;
    }

    private static readonly Dictionary<string, bool> Wished = new Dictionary<string, bool>();

    private static bool IsWished(Item item)
    {
        var tpl = item.TemplateId.ToString();
        if (Wished.TryGetValue(tpl, out var known))
        {
            return known;
        }

        var on = false;
        try
        {
            on = StashScreen.CurrentProfile?.WishlistManager?.IsInWishlist(tpl, false, out _) ?? false;
        }
        catch (Exception)
        {
            // not wished
        }

        Wished[tpl] = on;
        return on;
    }

    /// <summary>A frame of four edges inside a box (they take no clicks); with shimmer the edges and a faint fill pulse.</summary>
    private static List<Image> AddFrame(RectTransform box, Color color, float thickness, string name, bool shimmer)
    {
        var frame = MessagesPanel.Node(box, name);
        MessagesPanel.Stretch(frame);
        var parts = new List<Image>();
        Image Edge(Vector2 min, Vector2 max, Vector2 pivot, Vector2 size)
        {
            var edge = MessagesPanel.Node(frame, "edge");
            edge.anchorMin = min;
            edge.anchorMax = max;
            edge.pivot = pivot;
            edge.anchoredPosition = Vector2.zero;
            edge.sizeDelta = size;
            var image = edge.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            parts.Add(image);
            return image;
        }

        Edge(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, thickness));
        Edge(new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, thickness));
        Edge(new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(thickness, 0f));
        Edge(new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(thickness, 0f));
        if (shimmer)
        {
            var fill = MessagesPanel.Node(frame, "glow");
            MessagesPanel.Stretch(fill);
            var glow = fill.gameObject.AddComponent<Image>();
            glow.color = new Color(color.r, color.g, color.b, 0.15f);
            glow.raycastTarget = false;
            var pulse = frame.gameObject.AddComponent<VStashShimmer>();
            pulse.Edges = parts;
            pulse.Glow = glow;
        }

        return parts;
    }

    private static readonly List<GameObject> Lit = new List<GameObject>();
    internal static bool Dragging;

    internal static void ClearHighlight()
    {
        foreach (var frame in Lit)
        {
            if (frame != null)
            {
                UnityEngine.Object.Destroy(frame);
            }
        }

        Lit.Clear();
    }

    /// <summary>Does the item go on, into or onto the other one? (a part on a weapon or another part, a magazine in a weapon, ammunition in a magazine)</summary>
    /// <summary>For an item that lies in no container (an offer): the slots say whether it is compatible, the simulation of a move needs a place it comes from.</summary>
    private static bool AcceptsAny(Item source, Item target)
    {
        if (source.CurrentAddress != null)
        {
            return Accepts(source, target);
        }

        try
        {
            if (source is Ammo ammo)
            {
                return target is Magazine mag && mag.Count < mag.Cartridges.MaxCount && mag.Cartridges.CheckCompatibility(ammo);
            }

            return target is CompoundItem holder && holder.GetAllItems().OfType<CompoundItem>().Any(part => part.Slots.Any(slot => slot.ContainedItem == null && slot.CheckCompatibility(source)));
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string _fitsFor, _fitsText;

    /// <summary>Which of your weapons an attachment, a magazine or ammunition fits (author 2026-12-03); remembered for the item under the mouse.</summary>
    internal static string FitsText(Item item)
    {
        if (item == null || !(item is Mod || item is Magazine || item is Ammo))
        {
            return null;
        }

        var key = item.Id + "|" + Items.Count;
        if (_fitsFor == key)
        {
            return _fitsText;
        }

        _fitsFor = key;
        try
        {
            var names = new List<string>();
            foreach (var weapon in Items.Values.OfType<Weapon>().GroupBy(w => w.Id).Select(g => g.First()))
            {
                bool fits;
                if (item is Ammo)
                {
                    var caliber = CaliberOf(item);
                    fits = caliber != null && caliber == CaliberOf(weapon) || Inner(weapon)?.Cartridges.CheckCompatibility(item) == true
                           || weapon.Chambers != null && weapon.Chambers.Any(c => c.CheckCompatibility(item));
                }
                else
                {
                    fits = weapon.GetAllItems().OfType<CompoundItem>().Any(holder => holder.Slots.Any(slot => slot.CheckCompatibility(item)));
                }

                if (fits)
                {
                    names.Add(weapon.ShortName.Localized());
                }
            }

            _fitsText = names.Count == 0 ? "Fits none of your weapons" : "Fits: " + string.Join(", ", names.Distinct());
        }
        catch (Exception)
        {
            _fitsText = null;
        }

        return _fitsText;
    }

    private static bool Accepts(Item source, Item target)
    {
        try
        {
            if (source is Ammo ammo)
            {
                return (target as Magazine ?? Inner(target)) is Magazine mag && mag.Count < mag.Cartridges.MaxCount && mag.Cartridges.GetMaxAddCount(ammo).Succeeded;
            }

            if (!(target is CompoundItem holder))
            {
                return false;
            }

            foreach (var part in holder.GetAllItems().OfType<CompoundItem>())
            {
                foreach (var slot in part.Slots)
                {
                    if (slot.ContainedItem != null)
                    {
                        continue;
                    }

                    var address = slot.CreateItemAddress();
                    if (ItemManipulator.Move(source, address, ControllerFor(source, address), true).Succeeded)
                    {
                        return true;
                    }
                }
            }
        }
        catch (Exception)
        {
            // taken as not fitting
        }

        return false;
    }

    /// <summary>
    /// The item under the mouse or in the hand: everything it fits on gets a green frame with a shimmer (ammunition: the magazines, a magazine: the weapons, a part: the weapons and parts with a free slot for it);
    /// in the stash, in the gear and in the opened containers.
    /// </summary>
    internal static void Highlight(string id)
    {
        ClearHighlight();
        if (!Items.TryGetValue(id, out var source))
        {
            return;
        }

        HighlightItem(source, id);
    }

    /// <summary>The same for an item that is not drawn in the window (an offer of a trader, an attachment of a message): what it fits on gets the green frame.</summary>
    internal static void HighlightItem(Item source, string excludeId = null)
    {
        if (Dragging || _canvas == null)
        {
            return;
        }

        ClearHighlight();
        var id = excludeId ?? source.Id;
        if (!(source is Ammo || source is Magazine || source is Mod))
        {
            return; // only these can go onto another item
        }

        foreach (var box in AllBoxes)
        {
            if (box == null || box.Id == id || box.Handle || !Items.TryGetValue(box.Id, out var target))
            {
                continue;
            }

            if (source is Ammo ? !(target is Magazine) : source is Magazine ? !(target is Weapon) : !(target is Weapon || target is Mod))
            {
                continue;
            }

            if (AcceptsAny(source, target))
            {
                var parts = AddFrame((RectTransform)box.transform, new Color32(90, 225, 120, 255), 3f, "fits", true);
                if (parts.Count > 0)
                {
                    Lit.Add(parts[0].transform.parent.gameObject);
                }
            }
        }
    }

    // ---- actions

    private static ItemController _menuController;

    /// <summary>The player's controller in the raid or hideout; in the main menu a plain controller of the profile's inventory (the moves are applied here, the stash is sent by the sync).</summary>
    private static ItemController PlayerController()
    {
        var own = GamePlayerOwner.MyPlayer?.InventoryController;
        if (own != null)
        {
            return own;
        }

        var profile = StashScreen.CurrentProfile;
        return _menuController ??= new ItemController(profile.Inventory.Equipment, profile.Id, profile.Nickname);
    }

    /// <summary>The controller for an action: the stash's own when everything stays in the stash, the player's when the carried gear is touched.</summary>
    private static ItemController ControllerFor(Item item, ItemAddress to)
    {
        // the rented stash of a trader (the TRADER tab): its own controller while everything stays inside it
        if (RentOn() && RentStashScreen.Holds(item) && (to == null || to.Container?.ParentItem == null || RentStashScreen.Holds(to.Container.ParentItem)))
        {
            return RentStashScreen.Controller;
        }

        var inStash = StashHolds(item) && (to == null || to.Container?.ParentItem == null || StashHolds(to.Container.ParentItem) || ReferenceEquals(to.Container.ParentItem, _stash));
        return inStash ? StashScreen.Controller : PlayerController();
    }

    /// <summary>
    /// A move of an item. Inside the stash, or with a character in the world, it is the normal path (simulation, apply, send the stash). In the main menu a move that touches the worn gear goes to the server first
    /// (the server is the truth, author 2026-12-02: a rig put into the stash only in the game's copy was lost): the simulation here checks the geometry, the server makes the move on the profile and the stash,
    /// and only then the game's copy follows.
    /// </summary>
    /// <summary>Writes the target of a move into the request: the item the target belongs to, the slot or grid, the place in the grid (suffix "" for the first item, "2" for the second one of a swap).</summary>
    private static void Where(JObject body, string suffix, ItemAddress to)
    {
        body["ToId" + suffix] = to.Container?.ParentItem?.Id;
        body["Container" + suffix] = to.Container?.ID;
        if (to is GridItemAddress grid)
        {
            body["Location" + suffix] = new JObject { ["x"] = grid.LocationInGrid.x, ["y"] = grid.LocationInGrid.y, ["r"] = grid.LocationInGrid.r == ItemRotation.Vertical ? "Vertical" : "Horizontal" };
        }
    }

    /// <summary>A swap of two items (the one in the slot goes where the clicked one was). In the main menu both moves go to the server in one request, otherwise it is the normal path.</summary>
    private static async Task<bool> RunSwap(string what, Item item, ItemAddress to, Item occupant, ItemAddress from, ItemController controller)
    {
        var unusableItem = UnusableForWeaponSlot(item, to) ?? (occupant != null ? UnusableForWeaponSlot(occupant, from) : null);
        if (unusableItem != null)
        {
            NotificationGate.Warn("A weapon that " + unusableItem.Replace("is ", "is ") + " cannot be put into a weapon slot.");
            Redraw();
            return false;
        }

        if (_menuController == null || !ReferenceEquals(controller, _menuController))
        {
            if (OnHeldWeapon(item, to, controller) || OnHeldWeapon(occupant, from, controller))
            {
                return await RunInHands(what, s => ItemManipulator.Swap(item, to, occupant, from, controller, s), (InventoryController)controller);
            }

            return await Run(what, s => ItemManipulator.Swap(item, to, occupant, from, controller, s), controller);
        }

        if (_busy)
        {
            return false;
        }

        _busy = true;
        try
        {
            var trial = ItemManipulator.Swap(item, to, occupant, from, controller, true);
            if (trial.Failed)
            {
                NotificationGate.Warn(Why(trial.Error?.ToString()));
                return false;
            }

            await SyncStash();
            var body = new JObject { ["Item"] = item.Id, ["Item2"] = occupant.Id };
            Where(body, "", to);
            Where(body, "2", from);
            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/gear/move", body.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Virtual stash: the server refused " + what + ": " + reply["Error"]);
                NotificationGate.Warn("The server did not take it: " + reply["Error"]);
                return false;
            }

            if (!ItemMove.ApplyNow(ItemManipulator.Swap(item, to, occupant, from, controller, false), controller, "Virtual stash " + what, out var error))
            {
                NotificationGate.Warn("The server has it, but the window could not follow (" + error + "): open it again.");
                return false;
            }

            StashScreen.Rebase();
            Plugin.Log("TEST virtual stash: " + what + " - done on the server.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: " + what + " failed: " + e);
            return false;
        }
        finally
        {
            _busy = false;
            if (_canvas != null)
            {
                RedrawItems();
            }
        }
    }

    /// <summary>PIN / LOCK. In the stash, or with a character in the world, the game's operation; for what is worn in the main menu the server sets it (route /pro/gear/pin) and then the game's copy follows.</summary>
    private static async Task<bool> RunPin(Item item, EItemPinLockState next)
    {
        var controller = ControllerFor(item, null);
        if (_menuController == null || !ReferenceEquals(controller, _menuController))
        {
            return await Run("pin/lock " + item.ShortName.Localized(), s => ItemManipulator.SetPinLockState(PlayerController() as InventoryController, item, next, s), controller);
        }

        if (_busy)
        {
            return false;
        }

        _busy = true;
        try
        {
            var body = new JObject { ["Item"] = item.Id, ["State"] = (int)next };
            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/gear/pin", body.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("The server did not take it: " + reply["Error"]);
                return false;
            }

            item.PinLockState = next;
            Plugin.Log("TEST virtual stash: pin/lock " + item.ShortName.Localized() + " is now " + next + " - done on the server.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: pin/lock failed: " + e);
            return false;
        }
        finally
        {
            _busy = false;
            if (_canvas != null)
            {
                RedrawItems();
            }
        }
    }

    // ---- ammunition: load a magazine by dropping ammo on it, unload it from the menu

    /// <summary>The game's own operation (it moves and splits as it needs), then the stash is sent and the window drawn again.</summary>
    private static async Task<bool> RunTask(string what, Func<Task<IResult>> operation, ItemController controller, string spinOn = null)
    {
        if (_menuController != null && ReferenceEquals(controller, _menuController))
        {
            NotificationGate.Warn("Ammunition in the worn gear can only be handled while you are in the world.");
            Redraw();
            return false;
        }

        if (_busy)
        {
            return false;
        }

        _busy = true;
        try
        {
            if (spinOn != null)
            {
                ShowSpinner(spinOn); // the game loads the cartridges one by one: a spinner turns on the magazine meanwhile
            }

            var result = await operation();
            for (var attempt = 0; attempt < 4 && result != null && !result.Succeed && (result.Error?.ToString() ?? "").IndexOf("locked", StringComparison.OrdinalIgnoreCase) >= 0; attempt++)
            {
                await Task.Delay(400); // the game is still busy with the process before ("Next process is locked"): wait for it
                result = await operation();
            }

            if (result == null || !result.Succeed)
            {
                Plugin.Log("Virtual stash: " + what + " does not work: " + result?.Error);
                NotificationGate.Warn(Why(result?.Error?.ToString()));
                return false;
            }

            Plugin.Log("TEST virtual stash: " + what + " - done.");
            await SyncStash();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: " + what + " failed: " + e);
            return false;
        }
        finally
        {
            _busy = false;
            if (_canvas != null)
            {
                RedrawItems();
            }
        }
    }

    private static float Power(Ammo ammo)
    {
        try
        {
            var template = ammo.Template as AmmoTemplate;
            return template == null ? 0f : template.PenetrationPower * 1000f + template.Damage;
        }
        catch (Exception)
        {
            return 0f;
        }
    }

    /// <summary>All ammunition lying in the stash, in the boxes there and in the carried containers (not what is in a magazine or a weapon).</summary>
    private static List<Ammo> AmmoAround() => StacksAround().OfType<Ammo>().ToList();

    /// <summary>All stackable things lying in the stash (boxes included) and in the carried containers; the stash only where it is reachable.</summary>
    private static List<Item> StacksAround()
    {
        var found = new List<Item>();
        void Look(IEnumerable<Item> roots)
        {
            foreach (var root in roots)
            {
                foreach (var part in root.GetAllItems())
                {
                    if (Stacks(part) && part.CurrentAddress is GridItemAddress)
                    {
                        found.Add(part);
                    }
                }
            }
        }

        // the stash is reachable in the main menu, in the hideout and in the zones of the traders; anywhere else (a raid) only what is carried counts
        if (_stash != null && StashReachable())
        {
            Look(_stash.Grid.Items.ToList());
        }

        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        foreach (var which in CarryOrder)
        {
            if (equipment?.GetSlot(which)?.ContainedItem is CompoundItem box && box.Grids != null)
            {
                foreach (var grid in box.Grids)
                {
                    Look(grid.Items.ToList());
                }
            }
        }

        return found;
    }

    /// <summary>
    /// LOAD in the menu: the magazine is filled with the best ammunition that fits it (penetration first, then damage), from the stash, its boxes and the carried gear;
    /// a stack is used up before the next one is taken. Dropping a stack on the magazine by hand loads exactly that stack.
    /// </summary>
    private static async Task<bool> LoadBest(Magazine magazine)
    {
        var need = magazine.Cartridges.MaxCount - magazine.Count;
        if (need <= 0)
        {
            NotificationGate.Warn("The magazine is full.");
            return false;
        }

        if (!await HandsFor(magazine))
        {
            return false;
        }

        var candidates = AmmoAround()
            .Where(a => { try { return magazine.Cartridges.GetMaxAddCount(a).Succeeded; } catch (Exception) { return false; } })
            .OrderByDescending(Power).ThenBy(a => StashHolds(a) ? 0 : 1).ThenByDescending(a => a.StackObjectsCount).ToList(); // the best first; of the same kind the stash is used before the carried gear
        if (candidates.Count == 0)
        {
            NotificationGate.Warn("There is no ammunition for it.");
            return false;
        }

        var loaded = 0;
        foreach (var ammo in candidates)
        {
            if (need <= 0)
            {
                break;
            }

            var count = Math.Min(need, ammo.StackObjectsCount);
            var controller = ControllerFor(ammo, magazine.CurrentAddress);
            if (!await RunTask("load " + ammo.ShortName.Localized() + " into " + magazine.ShortName.Localized(), () => controller.LoadMagazine(ammo, magazine, count, true), controller, magazine.Id))
            {
                break;
            }

            loaded += count;
            need = magazine.Cartridges.MaxCount - magazine.Count;
        }

        if (loaded > 0 && need > 0)
        {
            NotificationGate.Message("Loaded " + loaded + ", the magazine is not full: no more ammunition of its kind.");
        }

        return loaded > 0;
    }

    /// <summary>
    /// TOP UP: the stack is filled up to its limit with other stacks of the same kind: the smaller ones first, the stash before the carried gear (where the stash is reachable).
    /// </summary>
    private static async Task<bool> TopUp(Item target)
    {
        var need = target.StackMaxSize - target.StackObjectsCount;
        if (need <= 0)
        {
            NotificationGate.Warn("The stack is full.");
            return false;
        }

        var sources = StacksAround().Where(s => !ReferenceEquals(s, target) && s.TemplateId == target.TemplateId && s.StackObjectsCount > 0)
            .OrderBy(s => StashHolds(s) ? 0 : 1).ThenBy(s => s.StackObjectsCount).ToList();
        if (sources.Count == 0)
        {
            NotificationGate.Warn("There is nothing of the same kind to add.");
            return false;
        }

        var before = target.StackObjectsCount;
        foreach (var source in sources)
        {
            var controller = ControllerFor(source, target.CurrentAddress);
            if (_menuController != null && ReferenceEquals(controller, _menuController))
            {
                continue; // worn gear in the main menu is not handled here
            }

            if (!await RunTask("top up " + target.ShortName.Localized(), () => Task.FromResult(MergeResult(ItemManipulator.TransferOrMerge(source, target, controller, false), controller)), controller))
            {
                break;
            }

            if (target.StackObjectsCount >= target.StackMaxSize)
            {
                break;
            }
        }

        if (target.StackObjectsCount == before)
        {
            NotificationGate.Warn("Nothing could be added.");
        }

        return target.StackObjectsCount > before;
    }

    /// <summary>Applies a merge that was built and gives the answer in the form of the game's results.</summary>
    private static IResult MergeResult(OperationResult<ITransferOrMergeResult> operation, ItemController controller)
    {
        if (operation.Failed)
        {
            return new FailedResult(operation.Error.ToString());
        }

        operation.Value.RaiseEvents(controller, CommandStatus.Begin);
        operation.Value.RaiseEvents(controller, CommandStatus.Succeed);
        return SuccessfulResult.New;
    }

    /// <summary>The cartridges of a magazine are put out as stacks: where the magazine lies, otherwise into the stash.</summary>
    private static async Task<bool> UnloadBox(AmmoBox box)
    {
        var stacks = box.Cartridges.Items.Reverse().ToList(); // only the top of the stack can be taken out (author 2026-12-05: "no room")
        if (stacks.Count == 0)
        {
            NotificationGate.Warn("The box is empty.");
            return false;
        }

        await SpinNow(box.Id);
        return await UnloadStacks(box, stacks);
    }

    /// <summary>The server unpacks the container (as in the game's stash: with the chance that the case stays); the stash is read again afterwards.</summary>
    private static async Task<bool> UnpackHere(Item container)
    {
        if (RentStashScreen.Holds(container))
        {
            var result = await ItemUiContext.Instance.UnpackItem(container); // the rented stash: the mod's own way (UnpackNoticePatch)
            Redraw();
            return result != null && result.Succeed;
        }

        ServerAction(async () =>
        {
            await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/keepcase/rate", "{\"Rate\":" + Plugin.KeepRatePercent + "}");
            var body = new JObject { ["Item"] = container.Id, ["ToStash"] = true };
            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/unpack", body.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Unpack failed: " + ((string)reply["Error"] ?? "no answer"));
                return false;
            }

            Plugin.Log("TEST unpack route: unpacked " + container.ShortName.Localized() + " in the stash window, " + (int?)reply["InStash"] + " item(s) in the stash, " + (int?)reply["Sent"] + " sent by mail - ok.");
            NotificationGate.Message((int?)reply["Sent"] > 0 ? "Unpacked. Some of it is waiting in your messages." : "Unpacked.");
            if ((bool?)reply["Has"] ?? false)
            {
                NotificationGate.Message(((bool?)reply["Kept"] ?? false) ? "You got the loot and kept the case." : "You got the loot, but cracked the case.");
            }

            return true;
        });
        return true;
    }

    private static async Task<bool> Unload(Magazine magazine)
    {
        // the magazine of the window may be a second copy of the one the character carries (same id): the carried one is the real one
        var carriedGear = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var real = carriedGear?.GetAllItems().OfType<Magazine>().FirstOrDefault(m => m.Id == magazine.Id);
        if (real != null && !ReferenceEquals(real, magazine))
        {
            Plugin.Log("Virtual stash: unload " + magazine.ShortName.Localized() + ": the window had a second copy of the magazine, the carried one is taken.");
            magazine = real;
        }

        var stacks = magazine.Cartridges.Items.Reverse().ToList(); // from the top
        if (stacks.Count == 0)
        {
            NotificationGate.Warn("The magazine is empty.");
            return false;
        }

        await SpinNow(magazine.Id); // the spinner turns on the magazine while the cartridges come out
        return await UnloadStacks(magazine, stacks);
    }

    /// <summary>
    /// RELOAD of a worn weapon: the next magazine with ammunition, in the order of the rig (top left to bottom right), then the backpack, then the pockets, goes into the weapon; the magazine that was in it takes the place
    /// of the new one (the same place in the rig), where it does not fit it goes to the rig, backpack, secure container in that order.
    /// </summary>
    private static async Task<bool> Reload(Weapon weapon)
    {
        var gear = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var real = gear?.GetAllItems().OfType<Weapon>().FirstOrDefault(w => w.Id == weapon.Id);
        if (real != null)
        {
            weapon = real;
        }

        var slot = weapon.GetAllItems().OfType<CompoundItem>().SelectMany(h => h.Slots).FirstOrDefault(sl => sl.ID == "mod_magazine");
        if (slot == null)
        {
            NotificationGate.Warn("This weapon has no magazine to change.");
            return false;
        }

        var old = slot.ContainedItem as Magazine;
        var reasons = new List<string>();
        await SpinNow(weapon.Id);
        var order = new[] { EquipmentSlot.TacticalVest, EquipmentSlot.Backpack, EquipmentSlot.Pockets };
        foreach (var which in order)
        {
            var bag = gear.GetSlot(which)?.ContainedItem as CompoundItem;
            if (bag?.Grids == null)
            {
                continue;
            }

            var found = bag.Grids.SelectMany(g => g.Items.OfType<Magazine>())
                .Where(m => m.Count > 0 && !ReferenceEquals(m, old) && m.CurrentAddress is GridItemAddress)
                .OrderBy(m => Array.IndexOf(bag.Grids, ((GridItemAddress)m.CurrentAddress).Grid)).ThenBy(m => ((GridItemAddress)m.CurrentAddress).LocationInGrid.y).ThenBy(m => ((GridItemAddress)m.CurrentAddress).LocationInGrid.x);
            foreach (var next in found)
            {
                var to = slot.CreateItemAddress();
                var controller = ControllerFor(next, to);
                if (old == null)
                {
                    if (ItemManipulator.Move(next, to, controller, true).Failed)
                    {
                        continue;
                    }

                    return await RunMove("reload " + weapon.ShortName.Localized() + " with " + next.ShortName.Localized(), next, to, controller);
                }

                var from = next.CurrentAddress;
                var tryResult = ItemManipulator.Swap(next, to, old, from, controller, true);
                if (tryResult.Succeeded)
                {
                    return await RunSwap("reload " + weapon.ShortName.Localized() + ": " + old.ShortName.Localized() + " for " + next.ShortName.Localized(), next, to, old, from, controller);
                }

                reasons.Add(next.ShortName.Localized() + " " + next.Count + "/" + next.Cartridges.MaxCount + ": " + tryResult.Error);
            }
        }

        Plugin.Log("Virtual stash: reload " + weapon.ShortName.Localized() + " found no magazine to swap in (the one in the weapon: " + (old != null ? old.ShortName.Localized() + " " + old.Count + "/" + old.Cartridges.MaxCount : "none") + "); tried: " + (reasons.Count == 0 ? "no magazine with ammunition in the rig, backpack or pockets" : string.Join(" | ", reasons)));

        NotificationGate.Warn("No magazine with ammunition that fits was found in the rig, backpack or pockets.");
        return false;
    }

    /// <summary>The magazine of a weapon comes out with its cartridges and lies on the side of the weapon (next to it, or in the gear / body / stash it belongs to).</summary>
    private static async Task<bool> TakeMagazine(Weapon weapon, Magazine magazine)
    {
        var carriedGear = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var realWeapon = carriedGear?.GetAllItems().OfType<Weapon>().FirstOrDefault(w => w.Id == weapon.Id);
        if (realWeapon != null)
        {
            weapon = realWeapon;
            magazine = weapon.GetAllItems().OfType<Magazine>().FirstOrDefault(m => m.Id == magazine.Id) ?? magazine;
        }

        await SpinNow(weapon.Id);
        return await UnloadStacks(weapon, new List<Item> { magazine });
    }

    /// <summary>The round in the chamber of a weapon is put out like the cartridges of a magazine.</summary>
    private static async Task<bool> UnloadChamber(Weapon weapon)
    {
        var carriedGear = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var real = carriedGear?.GetAllItems().OfType<Weapon>().FirstOrDefault(w => w.Id == weapon.Id);
        if (real != null)
        {
            weapon = real;
        }

        var rounds = weapon.Chambers.Select(c => c.ContainedItem).Where(i => i != null).ToList();
        if (rounds.Count == 0)
        {
            NotificationGate.Warn("There is no round in the chamber.");
            return false;
        }

        await SpinNow(weapon.Id);
        return await UnloadStacks(weapon, rounds);
    }

    /// <summary>The grids of the carried containers (backpack, rig, pockets), in the order of looting.</summary>
    private static List<Grid> CarriedGrids()
    {
        var result = new List<Grid>();
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        foreach (var which in CarryOrder)
        {
            if (equipment?.GetSlot(which)?.ContainedItem is CompoundItem bag && bag.Grids != null)
            {
                result.AddRange(bag.Grids);
            }
        }

        return result;
    }

    /// <summary>Puts an item into these grids: a stack first onto the stacks of its kind, then onto a free place that takes it. False when nothing went in.</summary>
    private static async Task<bool> TryPutInto(Item item, List<Grid> grids, string what)
    {
        if (Stacks(item))
        {
            await MergeOnto(item, grids, what);
            if (item.CurrentAddress == null || item.StackObjectsCount <= 0)
            {
                return true;
            }
        }

        foreach (var grid in grids)
        {
            var place = grid.FindFreeSpace(item);
            if (place == null)
            {
                continue;
            }

            var to = grid.CreateItemAddress(place);
            var controller = ControllerFor(item, to);
            if (ItemManipulator.Move(item, to, controller, true).Failed)
            {
                continue;
            }

            return await RunMove("quick move " + item.ShortName.Localized() + " " + what, item, to, controller);
        }

        return false;
    }

    /// <summary>The item lies in this container (somewhere deep in it).</summary>
    private static bool LiesIn(Item item, Item container)
    {
        var current = item.CurrentAddress?.Container?.ParentItem;
        for (var steps = 0; current != null && steps < 40; steps++)
        {
            if (ReferenceEquals(current, container))
            {
                return true;
            }

            current = current.CurrentAddress?.Container?.ParentItem;
        }

        return false;
    }

    /// <summary>Puts a stack onto the stacks of its kind that still have room in these grids, as far as it goes.</summary>
    private static async Task MergeOnto(Item item, List<Grid> grids, string what)
    {
        for (var round = 0; round < 12 && item.CurrentAddress != null && item.StackObjectsCount > 0; round++)
        {
            var target = Deep(grids).SelectMany(g => g.Items.ToList()).Where(x0 => Stacks(x0))
                .FirstOrDefault(x => !ReferenceEquals(x, item) && x.TemplateId == item.TemplateId && x.StackObjectsCount < x.StackMaxSize);
            if (target == null)
            {
                return;
            }

            var merger = ControllerFor(item, target.CurrentAddress);
            if (ItemManipulator.TransferOrMerge(item, target, merger, true).Failed)
            {
                return;
            }

            if (!await Run("stack " + item.ShortName.Localized() + " (" + what + ")", sim => ItemManipulator.TransferOrMerge(item, target, merger, sim), merger))
            {
                return;
            }
        }
    }

    private static async Task<bool> UnloadStacks(Item magazine, List<Item> stacks)
    {
        var grids = new List<Grid>();
        if (magazine.CurrentAddress is GridItemAddress here)
        {
            grids.Add(here.Grid);
        }
        else
        {
            // in a weapon: the ammunition goes to the side the weapon belongs to (a body's weapon into the body, the own one into the own gear, one in the stash into the stash)
            Item root = magazine;
            var seen = new HashSet<string> { root.Id };
            for (var step = 0; step < 40 && root.Parent?.Container?.ParentItem != null; step++)
            {
                var up = root.Parent.Container.ParentItem;
                if (!seen.Add(up.Id))
                {
                    break; // the chain loops (the game has such parents): never run around forever
                }

                root = up;
            }

            if (_loot != null && IsInLoot(root))
            {
                grids.AddRange(OtherGrids()); // a weapon of a body: the magazine and the rounds stay with the body (author 2026-12-03: unload into the bot)
            }
            else if (_stash != null && StashHolds(root))
            {
                grids.Add(_stash.Grid);
            }
            else
            {
                var worn = StashScreen.CurrentProfile?.Inventory?.Equipment;
                foreach (var which in MagazineOrder)
                {
                    if (worn?.GetSlot(which)?.ContainedItem is CompoundItem bag && bag.Grids != null)
                    {
                        grids.AddRange(bag.Grids);
                    }
                }
            }
        }

        grids.AddRange(OtherGrids());
        Plugin.Log("Virtual stash: unload " + magazine.ShortName.Localized() + ": " + grids.Count + " grid(s) to put the ammunition in.");
        var moved = 0;
        foreach (var stack in stacks)
        {
            // the unloaded ammunition first joins the stacks of its kind that have room (author 2026-12-03)
            if (Stacks(stack))
            {
                await MergeOnto(stack, grids, "unloaded");
                if (stack.CurrentAddress == null || stack.StackObjectsCount <= 0)
                {
                    moved++;
                    continue;
                }
            }

            var done = false;
            string why = null;
            for (var attempt = 0; attempt < 4 && !done; attempt++)
            {
                var locked = false;
                var tried = 0;
                foreach (var grid in grids)
                {
                    var place = grid.FindFreeSpace(stack);
                    if (place == null)
                    {
                        continue;
                    }

                    tried++;
                    var to = grid.CreateItemAddress(place);
                    var controller = ControllerFor(stack, to);
                    var trial = ItemManipulator.Move(stack, to, controller, true);
                    if (trial.Failed && (trial.Error?.ToString() ?? "").IndexOf("because it's not there", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        // the rounds belong to the other copy of the item graph (stash or gear): the controllers that own the rounds or the target are tried too (author 2026-12-03: unloading failed now and then)
                        foreach (var other in new ItemController[] { StashScreen.Controller, PlayerController(), stack.Owner as ItemController })
                        {
                            if (other == null || ReferenceEquals(other, controller))
                            {
                                continue;
                            }

                            var again = ItemManipulator.Move(stack, to, other, true);
                            if (!again.Failed)
                            {
                                Plugin.Log("Virtual stash: unload " + stack.ShortName.Localized() + ": the move works with the controller " + other.GetType().Name + " (not with " + controller.GetType().Name + ").");
                                controller = other;
                                trial = again;
                                break;
                            }
                        }
                    }

                    if (trial.Failed)
                    {
                        why = trial.Error?.ToString();
                        Plugin.Log("Virtual stash: unload " + stack.ShortName.Localized() + ": same slot object " + ReferenceEquals(stack.Parent?.Container?.ParentItem, magazine) + ", magazine of the slot is this one " + ReferenceEquals(stack.Parent?.Container?.ParentItem, magazine) + ", controller " + controller.GetType().Name + ".");
                        locked |= (why ?? "").IndexOf("locked", StringComparison.OrdinalIgnoreCase) >= 0;
                        continue;
                    }

                    if (await RunMove("unload " + stack.ShortName.Localized() + " from " + magazine.ShortName.Localized(), stack, to, controller))
                    {
                        moved++;
                        done = true;
                    }

                    break;
                }

                if (done || !locked)
                {
                    if (!done)
                    {
                        Plugin.Log("Virtual stash: unload " + stack.ShortName.Localized() + ": " + tried + " grid(s) had a free place, the last refusal: " + (why ?? "none") + ".");
                    }

                    break;
                }

                await Task.Delay(400); // the game is still busy with the process before ("Next process is locked")
            }

            if (!done && magazine is Magazine whole && (why ?? "").IndexOf("because it's not there", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                // the rounds do not move one by one (two copies of the item graph): the game's own unload of the magazine does it with its own bookkeeping
                foreach (var candidate in new ItemController[] { PlayerController(), StashScreen.Controller })
                {
                    if (!(candidate is InventoryController inventory))
                    {
                        continue;
                    }

                    try
                    {
                        var result = await inventory.UnloadMagazine(whole, true);
                        Plugin.Log("Virtual stash: unload " + stack.ShortName.Localized() + ": the game's own unload with " + candidate.GetType().Name + " " + (result != null && result.Succeed ? "worked" : "failed: " + result?.Error) + ".");
                        if (result != null && result.Succeed)
                        {
                            moved = stacks.Count;
                            done = true;
                            await Task.Delay(300);
                            Redraw();
                            break;
                        }
                    }
                    catch (Exception e)
                    {
                        Plugin.Log("Virtual stash: the game's own unload with " + candidate.GetType().Name + " threw: " + e.Message);
                    }
                }
            }

            if (!done)
            {
                break;
            }

            if (moved >= stacks.Count)
            {
                break;
            }
        }

        if (moved < stacks.Count)
        {
            NotificationGate.Warn(moved == 0 ? "There is no room for the ammunition." : "Not all ammunition found room.");
        }

        return moved > 0;
    }

    // ---- keys: Ctrl + click sends an item to the other side, Alt + click wears it

    /// <summary>Where a magazine (or what comes out of a weapon) goes first: the rig, then the backpack, then the secure container, then the pockets (author 2026-12-02).</summary>
    private static readonly EquipmentSlot[] MagazineOrder = { EquipmentSlot.TacticalVest, EquipmentSlot.Backpack, EquipmentSlot.SecuredContainer, EquipmentSlot.Pockets };

    private static readonly EquipmentSlot[] CarryOrder = { EquipmentSlot.Backpack, EquipmentSlot.TacticalVest, EquipmentSlot.Pockets };

    private static readonly EquipmentSlot[] WearOrder =
    {
        EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster, EquipmentSlot.Scabbard, EquipmentSlot.Headwear, EquipmentSlot.Earpiece,
        EquipmentSlot.FaceCover, EquipmentSlot.Eyewear, EquipmentSlot.ArmorVest, EquipmentSlot.TacticalVest, EquipmentSlot.Backpack, EquipmentSlot.ArmBand, EquipmentSlot.Dogtag,
        EquipmentSlot.SecuredContainer,
    };

    /// <summary>
    /// Ctrl + click: from a worn slot into the backpack, then where it fits (rig, pockets), at last into the stash; from a carried container into the stash; from the stash into
    /// the carried gear (backpack first).
    /// </summary>
    internal static async void QuickMove(Item item)
    {
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        if (_busy || !Alive || equipment == null)
        {
            return;
        }

        if (InHands(item) && !await ReleaseHands(item))
        {
            NotificationGate.Warn("It could not be taken out of your hands.");
            return;
        }

        if (item.QuestItem && await TakeQuestItem(item))
        {
            return;
        }

        // a container that is open in its own window takes what is Ctrl + clicked elsewhere (author 2026-12-03); the last one opened first
        var openBox = OpenBoxes.AsEnumerable().Reverse().Select(id => Items.TryGetValue(id, out var found) ? found as CompoundItem : null)
            .FirstOrDefault(b => b != null && b.Grids != null && b.Grids.Length > 0 && !ReferenceEquals(b, item) && !LiesIn(item, b) && !LiesIn(b, item));
        if (openBox != null && await TryPutInto(item, openBox.Grids.ToList(), "into " + openBox.ShortName.Localized()))
        {
            Plugin.Log("TEST virtual stash: quick move " + item.ShortName.Localized() + " into the open " + openBox.ShortName.Localized() + " - ok.");
            return;
        }

        var worn = ReferenceEquals(item.CurrentAddress?.Container?.ParentItem, equipment);
        var grids = new List<Grid>();
        // looting (author 2026-12-02): ammunition of a caliber that a worn weapon fires and grenades go into the rig first, the rest as before; and a stack joins the stacks of its kind that are carried already
        var rigFirst = (item is Ammo || item is ThrowWeap) && (StashHolds(item) || InLoot(item)) && (item is ThrowWeap || FiredByWornWeapon((Ammo)item, equipment));
        var order = rigFirst ? new[] { EquipmentSlot.TacticalVest, EquipmentSlot.Backpack, EquipmentSlot.Pockets } : CarryOrder;
        void Carried()
        {
            foreach (var which in order)
            {
                if (equipment.GetSlot(which)?.ContainedItem is CompoundItem box && box.Grids != null && !ReferenceEquals(box, item))
                {
                    grids.AddRange(box.Grids);
                }
            }
        }

        if (StashHolds(item) || InLoot(item))
        {
            Carried();
        }
        else if (worn)
        {
            Carried();
            grids.AddRange(OtherGrids());
        }
        else
        {
            grids.AddRange(OtherGrids());
        }

        // Ctrl+click: first onto the stacks of the same kind that have room, wherever the item comes from (author 2026-12-04: also from the gear to the stash)
        if (Stacks(item))
        {
            for (var round = 0; round < 12 && item.CurrentAddress != null && item.StackObjectsCount > 0; round++)
            {
                var target = Deep(grids).SelectMany(g => g.Items.ToList()).Where(x0 => Stacks(x0))
                    .FirstOrDefault(t => !ReferenceEquals(t, item) && t.TemplateId == item.TemplateId && t.StackObjectsCount < t.StackMaxSize);
                if (target == null)
                {
                    if (round == 0)
                    {
                        Plugin.Log("Virtual stash: " + item.ShortName.Localized() + " found no stack of its kind with room among the carried gear (" + grids.Count + " grid(s) searched) - it goes to a free place.");
                    }

                    break;
                }

                var merger = ControllerFor(item, target.CurrentAddress);
                if (ItemManipulator.TransferOrMerge(item, target, merger, true).Failed)
                {
                    break;
                }

                if (!await Run("stack " + item.ShortName.Localized() + " (looted)", sim => ItemManipulator.TransferOrMerge(item, target, merger, sim), merger))
                {
                    break;
                }
            }

            if (item.CurrentAddress == null || item.StackObjectsCount <= 0 || !Items.ContainsKey(item.Id) && !StashHolds(item) && !InLoot(item))
            {
                return; // all of it went onto stacks
            }
        }

        foreach (var grid in grids)
        {
            var place = grid.FindFreeSpace(item);
            if (place == null)
            {
                continue;
            }

            var to = grid.CreateItemAddress(place);
            var controller = ControllerFor(item, to);
            if (ItemManipulator.Move(item, to, controller, true).Failed)
            {
                continue;
            }

            await RunMove("quick move " + item.ShortName.Localized(), item, to, controller);
            return;
        }

        NotificationGate.Warn("There is no room for it.");
    }

    /// <summary>Does one of the worn weapons fire this ammunition (the caliber)?</summary>
    private static bool FiredByWornWeapon(Ammo ammo, InventoryEquipment equipment)
    {
        try
        {
            foreach (var which in new[] { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster })
            {
                if (equipment.GetSlot(which)?.ContainedItem is Weapon weapon && weapon.AmmoCaliber == ammo.Caliber)
                {
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // taken as not fired
        }

        return false;
    }

    /// <summary>Alt + click: an item from a container or the stash is worn; where the slot is taken the two swap, the old one goes to the place the clicked one came from.</summary>
    internal static async void Equip(Item item)
    {
        if (Foldables.IsFolded(item))
        {
            NotificationGate.Warn("Unfold " + item.ShortName.Localized() + " before it is worn.");
            return;
        }

        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        if (_busy || !Alive || equipment == null || ReferenceEquals(item.CurrentAddress?.Container?.ParentItem, equipment))
        {
            return; // nothing to do for what is worn already
        }

        if (InHands(item) && !await ReleaseHands(item))
        {
            NotificationGate.Warn("It could not be taken out of your hands.");
            return;
        }

        var from = item.CurrentAddress;
        foreach (var which in WearOrder)
        {
            var slot = equipment.GetSlot(which);
            if (slot == null)
            {
                continue;
            }

            var to = slot.CreateItemAddress();
            var controller = ControllerFor(item, to);
            var occupant = slot.ContainedItem;
            if (occupant == null)
            {
                if (ItemManipulator.Move(item, to, controller, true).Succeeded)
                {
                    await RunMove("wear " + item.ShortName.Localized(), item, to, controller);
                    return;
                }

                continue;
            }

            if (from != null && ItemManipulator.Swap(item, to, occupant, from, controller, true).Succeeded)
            {
                await RunSwap("swap " + item.ShortName.Localized() + " for " + occupant.ShortName.Localized(), item, to, occupant, from, controller);
                return;
            }
        }

        NotificationGate.Warn("It cannot be worn.");
    }

    /// <summary>
    /// A move of an item. Inside the stash, or with a character in the world, it is the normal path (simulation, apply, send the stash). In the main menu a move that touches the worn gear goes to the server first
    /// (the server is the truth): the simulation here checks the geometry, the server makes the move on the profile and the stash, and only then the game's copy follows.
    /// </summary>
    /// <summary>
    /// A weapon that cannot be used cannot be put into a weapon slot, the primary, the secondary or the holster (author 2026-12-03, replaces the switch Weapon Needs All Parts, which only stopped the
    /// shooting): a broken one (no durability left) and one that lacks a vital part, the grip or the stock. Gives the reason, or null when the weapon may go there.
    /// </summary>
    private static string UnusableForWeaponSlot(Item item, ItemAddress to)
    {
        try
        {
            if (!(item is Weapon weapon) || !(to is SlotItemAddress slotAddress) || !(slotAddress.Container?.ParentItem is InventoryEquipment))
            {
                return null;
            }

            var id = slotAddress.Container.ID;
            if (id != "FirstPrimaryWeapon" && id != "SecondPrimaryWeapon" && id != "Holster")
            {
                return null;
            }

            var repairable = item.GetItemComponent<RepairableComponent>();
            if (repairable != null && repairable.Durability <= 0.001f)
            {
                return "is broken: repair it first";
            }

            var missing = NoFireInInventoryPatch.MissingPartsOf(weapon);
            return missing.Length > 0 ? "is missing " + missing : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>A quest item goes into no bag, pocket or key ring: the game has its own place for it, and it goes there wherever it was meant to go (author 2026-12-05).</summary>
    private static async Task<bool> TakeQuestItem(Item item)
    {
        var quest = GamePlayerOwner.MyPlayer?.Profile?.Inventory?.QuestRaidItems;
        if (quest?.Grids == null || !Plugin.IsInRaid() || LiesIn(item, quest))
        {
            return false;
        }

        foreach (var grid in quest.Grids)
        {
            var place = grid.FindFreeSpace(item);
            if (place == null)
            {
                continue;
            }

            var to = grid.CreateItemAddress(place);
            var controller = ControllerFor(item, to);
            if (await Run("take the quest item " + item.ShortName.Localized(), s => ItemManipulator.Move(item, to, controller, s), controller))
            {
                NotificationGate.Message("Quest item taken: " + item.ShortName.Localized());
                return true;
            }
        }

        return false;
    }

    private static async Task<bool> RunMove(string what, Item item, ItemAddress to, ItemController controller)
    {
        if (item != null && item.QuestItem && await TakeQuestItem(item))
        {
            return true;
        }

        var unusable = UnusableForWeaponSlot(item, to);
        if (unusable != null)
        {
            NotificationGate.Warn(item.ShortName.Localized() + " " + unusable + ": it cannot be put into a weapon slot.");
            Redraw();
            return false;
        }

        if (_menuController == null || !ReferenceEquals(controller, _menuController))
        {
            if (OnHeldWeapon(item, to, controller))
            {
                return await RunInHands(what, s => ItemManipulator.Move(item, to, controller, s), (InventoryController)controller);
            }

            return await Run(what, s => ItemManipulator.Move(item, to, controller, s), controller);
        }

        if (_busy)
        {
            return false;
        }

        _busy = true;
        try
        {
            var trial = ItemManipulator.Move(item, to, controller, true);
            if (trial.Failed)
            {
                Plugin.Log("Virtual stash: " + what + " does not work: " + trial.Error);
                NotificationGate.Warn(Why(trial.Error?.ToString()));
                return false;
            }

            await SyncStash();
            var body = new JObject { ["Item"] = item.Id };
            Where(body, "", to);

            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/gear/move", body.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Virtual stash: the server refused " + what + ": " + reply["Error"]);
                NotificationGate.Warn("The server did not take it: " + reply["Error"]);
                return false;
            }

            // the server has it: the game's copy follows, and what the stash screen compares with is the new state (the move must not be sent a second time)
            if (!ItemMove.ApplyNow(ItemManipulator.Move(item, to, controller, false), controller, "Virtual stash " + what, out var error))
            {
                NotificationGate.Warn("The server has it, but the window could not follow (" + error + "): open it again.");
                return false;
            }

            StashScreen.Rebase();
            Plugin.Log("TEST virtual stash: " + what + " - done on the server.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: " + what + " failed: " + e);
            return false;
        }
        finally
        {
            _busy = false;
            if (_canvas != null)
            {
                RedrawItems();
            }
        }
    }

    /// <summary>Tries the operation in the simulation first and applies it when that works; the stash is sent and the window drawn again. False (nothing changed) when it does not work.</summary>
    /// <summary>What may not be taken from a body (the armband and the like): the game marks the item with an unlootable component for its slot.</summary>
    private static bool Unlootable(Item item)
    {
        try
        {
            var component = item.GetItemComponent<UnlootableComponent>();
            var container = item.Parent?.Container;
            return component != null && container != null && _loot != null && IsInLoot(item) && component.IsUnlootableFrom(container);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool IsInLoot(Item item) => _loot != null && _loot.GetAllItems().Any(i => ReferenceEquals(i, item));

    internal static string HoverId;

    /// <summary>DISCARD (key Delete, as in the game): the item is destroyed, with what it holds.</summary>
    internal static Task<bool> Discard(Item item)
    {
        if (item == null || item.PinLockState == EItemPinLockState.Locked)
        {
            NotificationGate.Warn("The item is locked.");
            return Task.FromResult(false);
        }

        var player = GamePlayerOwner.MyPlayer;
        if (player != null && Plugin.IsInRaid() && !StashHolds(item) && item.CurrentAddress != null)
        {
            // in a raid the item is thrown on the ground (also what lies on a body): the throw of the game, not the discard operation that destroyed it
            if (_busy)
            {
                return Task.FromResult(false);
            }

            return ThrowAway(player, item);
        }

        var controller = ControllerFor(item, null); // carried in a raid or the hideout: the player's controller throws it on the ground, in the stash it is destroyed
        return Run("discard " + item.ShortName.Localized(), s => ItemManipulator.Discard(item, controller, s), controller);
    }

    private static async Task<bool> ThrowAway(Player player, Item item)
    {
        _busy = true;
        try
        {
            var from = item.CurrentAddress;
            var gone = await ItemMove.Throw(player.InventoryController, item, () => !ReferenceEquals(item.CurrentAddress, from) || item.CurrentAddress == null);
            Plugin.Log("TEST virtual stash: throw " + item.ShortName.Localized() + " on the ground - " + (gone ? "done." : "it stayed."));
            if (gone)
            {
                await PushGear();
            }
            if (!gone)
            {
                NotificationGate.Warn("It could not be thrown away.");
            }

            return gone;
        }
        finally
        {
            _busy = false;
            if (_canvas != null)
            {
                RedrawItems();
            }
        }
    }

    /// <summary>The remaining uses of meds (hit points of the kit) or food and drink (the portion), with their maximum.</summary>
    private static bool UsesOf(Item item, out Func<float> get, out Action<float> set, out float max)
    {
        get = null;
        set = null;
        max = 0f;
        var meds = item.GetItemComponent<MedKitComponent>();
        if (meds != null && meds.MaxHpResource > 0)
        {
            var m = meds;
            get = () => m.HpResource;
            set = v => m.HpResource = v;
            max = m.MaxHpResource;
            return true;
        }

        var food = item.GetItemComponent<FoodDrinkComponent>();
        if (food != null && food.MaxResource > 0)
        {
            var f = food;
            get = () => f.HpPercent;
            set = v => f.HpPercent = v;
            max = f.MaxResource;
            return true;
        }

        var resource = item.GetItemComponent<ResourceComponent>(); // fuel (canisters), filters and the like
        if (resource != null && resource.MaxResource > 0)
        {
            var r = resource;
            get = () => r.Value;
            set = v => r.Value = v;
            max = r.MaxResource;
            return true;
        }

        return false;
    }

    private static bool UsesOf(Item item, out Func<float> get, out Action<float> set) => UsesOf(item, out get, out set, out _);

    private static readonly string[] FuelTanks = { "5d1b371186f774253763a656", "5d1b36a186f7742523398433" }; // Expeditionary and Metal fuel tank: two kinds that fill each other

    private static bool SameKind(Item a, Item b) => a.TemplateId == b.TemplateId || (FuelTanks.Contains(a.TemplateId.ToString()) && FuelTanks.Contains(b.TemplateId.ToString()));

    private static ItemController _mergeController;

    /// <summary>
    /// Own merge of consumables (author 2026-12-02, the idea of the mod Merge Consumables, own code): dropping meds, food or a drink on one of the same kind moves the remaining uses of the dropped one into the other
    /// up to its maximum; what is empty afterwards is destroyed. The window then sends the changed values (stash and worn gear) to the server as for any other change.
    /// </summary>
    private static async Task<bool> MergeUses(Item source, Item target)
    {
        if (_busy)
        {
            return false;
        }

        UsesOf(source, out var sourceGet, out var sourceSet, out _);
        UsesOf(target, out var targetGet, out var targetSet, out var max);
        var room = max - targetGet();
        var give = Math.Min(room, sourceGet());
        if (give <= 0.001f)
        {
            NotificationGate.Warn(room <= 0.001f ? target.ShortName.Localized() + " is full." : "Nothing is left to merge.");
            Redraw();
            return false;
        }

        _busy = true;
        try
        {
            await SpinNow(target.Id);
            targetSet(targetGet() + give);
            sourceSet(sourceGet() - give);
            Plugin.Log("TEST virtual stash: merge " + source.ShortName.Localized() + " into " + target.ShortName.Localized() + ": " + Math.Round(give, 1) + " use(s) moved, " + Math.Round(sourceGet(), 1) + " left in the first - done.");
            if (sourceGet() <= 0.001f)
            {
                var profile = StashScreen.CurrentProfile;
                var inStash = StashHolds(source);
                var controller = inStash ? StashScreen.Controller : (_mergeController ??= new ItemController(profile.Inventory.Equipment, profile.Id, profile.Nickname)); // a plain controller destroys, the character's would throw it on the ground
                var trial = ItemManipulator.Discard(source, controller, true);
                if (trial.Succeeded)
                {
                    ItemMove.ApplyNow(ItemManipulator.Discard(source, controller, false), controller, "Virtual stash merge: the empty one", out _);
                }
            }

            await SyncStash();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: merge failed: " + e);
            return false;
        }
        finally
        {
            _busy = false;
            if (_canvas != null)
            {
                RedrawItems();
            }
        }
    }

    /// <summary>Weapons modded in the hands: their picture is generated again at the next drawing (it stayed empty, author 2026-12-05).</summary>
    private static readonly HashSet<string> StaleIcons = new HashSet<string>();

    /// <summary>A part (not a round) goes on or off the weapon the player holds right now: the game plays that with the hands.</summary>
    private static bool OnHeldWeapon(Item item, ItemAddress to, ItemController controller)
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null || Plugin.NoModAnimation || _bApplying || !(item is Mod) || !ReferenceEquals(controller, player.InventoryController)
            || !(player.HandsController?.Item is Weapon held))
        {
            return false;
        }

        return Under(item.CurrentAddress?.Container?.ParentItem, held) || Under(to?.Container?.ParentItem, held);
    }

    private static bool Under(Item item, Item weapon)
    {
        for (var step = 0; item != null && step < 12; step++)
        {
            if (ReferenceEquals(item, weapon))
            {
                return true;
            }

            item = item.Parent?.Container?.ParentItem;
        }

        return false;
    }

    /// <summary>The operation goes through the game's own transaction, so the hands play it. The window is out of sight meanwhile and closes after it.</summary>
    private static async Task<bool> RunInHands<T>(string what, Func<bool, OperationResult<T>> make, InventoryController controller) where T : IOperationResult
    {
        if (_busy)
        {
            return false;
        }

        _busy = true;
        var done = false;
        try
        {
            if (!HandsFree(what))
            {
                return false;
            }

            var trial = make(true);
            if (trial.Failed)
            {
                Plugin.Log("Virtual stash: " + what + " does not work: " + trial.Error);
                NotificationGate.Warn(Why(trial.Error?.ToString()));
                return false;
            }

            // the window stays open (author 2026-12-11); the game lets the hands work only with its inventory closed
            GamePlayerOwner.MyPlayer?.SetInventoryOpened(false);
            Plugin.Log("TEST mod animation: " + what + " - the hands do it.");
            if (GamePlayerOwner.MyPlayer?.HandsController?.Item is Weapon held)
            {
                StaleIcons.Add(held.Id);
            }
            var run = controller.TryRunNetworkTransaction(trial);
            if (await Task.WhenAny(run, Task.Delay(20000)) != run)
            {
                Plugin.LogError("Virtual stash: " + what + ": the hands did not finish in 20 s.");
            }
            else if (run.Result.Failed)
            {
                NotificationGate.Warn("It did not work: " + run.Result.Error);
            }
            else
            {
                done = true;
                StashScreen.Touch();
                Plugin.Log("TEST mod animation: " + what + " - done.");
                await SyncStash();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: " + what + " failed: " + e);
        }
        finally
        {
            _busy = false;
        }

        Redraw();
        return done;
    }

    private static async Task<bool> Run<T>(string what, Func<bool, OperationResult<T>> make, ItemController controller) where T : IOperationResult
    {
        if (_busy)
        {
            return false;
        }

        if (_menuController != null && ReferenceEquals(controller, _menuController))
        {
            // in the main menu the worn gear is only a copy of the game: a move into or out of it would not reach the server's character (a rig put into the stash was lost that way, 2026-12-02)
            NotificationGate.Warn("Gear can only be moved while you are in the world.");
            Redraw();
            return false;
        }

        _busy = true;
        try
        {
            var trial = make(true);
            if (trial.Failed)
            {
                Plugin.Log("Virtual stash: " + what + " does not work: " + trial.Error);
                NotificationGate.Warn(Why(trial.Error?.ToString()));
                return false;
            }

            if (!ItemMove.ApplyNow(make(false), controller, "Virtual stash " + what, out var error))
            {
                NotificationGate.Warn("It did not work: " + error);
                return false;
            }

            Plugin.Log("TEST virtual stash: " + what + " - done.");
            await SyncStash();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: " + what + " failed: " + e);
            return false;
        }
        finally
        {
            _busy = false;
            if (_canvas != null)
            {
                RedrawItems();
            }
        }
    }

    /// <summary>The item was let go over a grid or slot at this cell.</summary>
    private static RectTransform _frame;

    /// <summary>The whole item lies inside the grid (the game's simulation does not refuse a place that is partly outside).</summary>
    private static bool InsideGrid(Grid grid, int cx, int cy, int w, int h) => cx >= 0 && cy >= 0 && cx + w <= grid.GridWidth && cy + h <= grid.GridHeight;

    internal static void HideFrame()
    {
        if (_frame != null)
        {
            _frame.gameObject.SetActive(false);
        }
    }

    /// <summary>Would the item go there? The simulation of the game answers, as it does for the real drop; nothing is changed.</summary>
    private static bool Fits(Item item, VStashBlock block, int cx, int cy, bool rotated, Item over, out int x, out int y, out int w, out int h)
    {
        var size = item.CalculateCellSize();
        w = rotated ? size.Y : size.X;
        h = rotated ? size.X : size.Y;
        x = cx;
        y = cy;
        try
        {
            if (block.Slot != null)
            {
                x = 0;
                y = 0;
                w = block.Width;
                h = block.Height;
                var taken = block.Slot.ContainedItem;
                if (taken == null || ReferenceEquals(taken, item))
                {
                    var slotAddress = block.Slot.CreateItemAddress();
                    return ItemManipulator.Move(item, slotAddress, ControllerFor(item, slotAddress), true).Succeeded;
                }

                // taken: a part goes onto the item in it, anything else swaps with it
                if (taken is CompoundItem holderItem)
                {
                    foreach (var part in holderItem.GetAllItems().OfType<CompoundItem>())
                    {
                        foreach (var inner in part.Slots)
                        {
                            var innerAddress = inner.CreateItemAddress();
                            if (ItemManipulator.Move(item, innerAddress, ControllerFor(item, innerAddress), true).Succeeded)
                            {
                                return true;
                            }
                        }
                    }
                }

                if (item is Magazine && taken is CompoundItem armedWeapon && MagazineSwapPossible(item, armedWeapon))
                {
                    return true; // a magazine on a weapon that has one: they swap
                }

                var own = block.Slot.CreateItemAddress();
                return item.CurrentAddress != null && ItemManipulator.Swap(item, own, taken, item.CurrentAddress, ControllerFor(item, own), true).Succeeded;
            }

            if (over != null)
            {
                if (over.CurrentAddress is GridItemAddress at)
                {
                    var target = over.CalculateCellSize();
                    var turned = at.LocationInGrid.r == ItemRotation.Vertical;
                    x = at.LocationInGrid.x;
                    y = at.LocationInGrid.y;
                    w = turned ? target.Y : target.X;
                    h = turned ? target.X : target.Y;
                }

                var controller = ControllerFor(item, over.CurrentAddress);
                if (item is Ammo && (over as Magazine ?? Inner(over)) is Magazine fillable)
                {
                    return fillable.Cartridges.MaxCount - fillable.Count > 0;
                }

                if (Stacks(item) && Stacks(over) && ItemManipulator.TransferOrMerge(item, over, controller, true).Succeeded)
                {
                    return true;
                }

                if (over is CompoundItem compound)
                {
                    if (compound.Grids != null)
                    {
                        foreach (var inside in compound.Grids)
                        {
                            var place = inside.FindFreeSpace(item);
                            if (place != null)
                            {
                                var to = inside.CreateItemAddress(place);
                                if (ItemManipulator.Move(item, to, ControllerFor(item, to), true).Succeeded)
                                {
                                    return true;
                                }
                            }
                        }
                    }

                    foreach (var holder in compound.GetAllItems().OfType<CompoundItem>())
                    {
                        foreach (var slot in holder.Slots)
                        {
                            var to = slot.CreateItemAddress();
                            if (ItemManipulator.Move(item, to, ControllerFor(item, to), true).Succeeded)
                            {
                                return true;
                            }
                        }
                    }

                    if (item is Magazine && MagazineSwapPossible(item, compound))
                    {
                        return true; // the magazine in the weapon is swapped for this one (green)
                    }
                }

                return false;
            }

            if (!InsideGrid(block.Grid, cx, cy, w, h))
            {
                return false; // the item hangs over the edge of the grid
            }

            var address = block.Grid.CreateItemAddress(new LocationInGrid(cx, cy, rotated ? ItemRotation.Vertical : ItemRotation.Horizontal));
            return ItemManipulator.Move(item, address, ControllerFor(item, address), true).Succeeded;
        }
        catch (Exception)
        {
            return false; // a place outside the grid and the like: does not fit
        }
    }

    /// <summary>Could the magazine take the place of the one in the weapon (the old one goes where the new one lay)?</summary>
    private static bool MagazineSwapPossible(Item magazine, CompoundItem weapon)
    {
        if (magazine.CurrentAddress == null)
        {
            return false;
        }

        foreach (var slot in weapon.GetAllItems().OfType<CompoundItem>().SelectMany(h => h.Slots))
        {
            if (slot.ContainedItem is Magazine old && !ReferenceEquals(old, magazine))
            {
                var at = slot.CreateItemAddress();
                if (ItemManipulator.Swap(magazine, at, old, magazine.CurrentAddress, ControllerFor(magazine, at), true).Succeeded)
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static void ShowFrame(Item item, VStashBlock block, int cx, int cy, bool rotated, Item over)
    {
        var ok = Fits(item, block, cx, cy, rotated, over, out var x, out var y, out var w, out var h);
        if (_frame == null)
        {
            _frame = MessagesPanel.Node(block.transform, "drop frame");
            var image = _frame.gameObject.AddComponent<Image>();
            image.raycastTarget = false;
        }

        _frame.gameObject.SetActive(true);
        _frame.SetParent(block.transform, false);
        _frame.SetAsLastSibling();
        _frame.anchorMin = _frame.anchorMax = _frame.pivot = new Vector2(0f, 1f);
        _frame.anchoredPosition = new Vector2(x * CellSize, -(y * CellSize));
        _frame.sizeDelta = new Vector2(w * CellSize, h * CellSize);
        _frame.GetComponent<Image>().color = ok ? new Color32(70, 200, 100, 110) : new Color32(220, 60, 60, 110);
    }

    internal static async Task<bool> Drop(Item item, VStashBlock block, int cx, int cy, bool rotated, bool split)
    {
        var rotation = rotated ? ItemRotation.Vertical : ItemRotation.Horizontal;
        if (InHands(item) && !await ReleaseHands(item))
        {
            NotificationGate.Warn("It could not be taken out of your hands.");
            Redraw();
            return false;
        }

        if (Foldables.IsFolded(item) && block.Slot?.ParentItem is InventoryEquipment)
        {
            NotificationGate.Warn("Unfold " + item.ShortName.Localized() + " before it is worn.");
            Redraw();
            return false;
        }

        var occupant = block.Slot?.ContainedItem;
        if (block.Slot != null && (occupant == null || ReferenceEquals(occupant, item)))
        {
            var to = block.Slot.CreateItemAddress();
            return await RunMove("move " + item.ShortName.Localized() + " to " + block.Slot.ID, item, to, ControllerFor(item, to));
        }

        // a slot that is taken counts as the item in it: a part dropped on a worn weapon is attached to it, otherwise the two swap
        var grid = block.Grid;
        var over = block.Slot != null ? occupant : cx >= 0 && cy >= 0 && cx < grid.GridWidth && cy < grid.GridHeight ? grid.GetItemAt(new LocationInGrid(cx, cy, ItemRotation.Horizontal)) : null;
        if (over != null && !ReferenceEquals(over, item))
        {
            // on another item: stack with it, or put it into it (a case, a bag)
            if (item is Ammo && Inner(over) is Magazine built)
            {
                over = built; // a pump or bolt gun is loaded directly (author 2026-12-05)
            }

            var controller = ControllerFor(item, over.CurrentAddress);
            if (item is Ammo ammo && over is Magazine magazine)
            {
                var room = Math.Min(ammo.StackObjectsCount, magazine.Cartridges.MaxCount - magazine.Count);
                if (room <= 0)
                {
                    NotificationGate.Warn("The magazine is full.");
                    Redraw();
                    return false;
                }

                if (!await HandsFor(magazine))
                {
                    Redraw();
                    return false;
                }

                return await RunTask("load " + ammo.ShortName.Localized() + " into " + magazine.ShortName.Localized(), () => controller.LoadMagazine(ammo, magazine, room, true), controller, magazine.Id);
            }

            if (UsesOf(item, out _, out _) && UsesOf(over, out _, out _) && SameKind(item, over))
            {
                return await MergeUses(item, over); // two of the same food, drink or meds: the uses go together
            }

            if (Stacks(item) && Stacks(over))
            {
                return await Run("stack " + item.ShortName.Localized(), s => ItemManipulator.TransferOrMerge(item, over, controller, s), controller);
            }

            if (over is CompoundItem compound && compound.Grids != null)
            {
                if (Stacks(item) && !split)
                {
                    await MergeOnto(item, compound.Grids.ToList(), "into the container");
                    if (item.CurrentAddress == null || item.StackObjectsCount <= 0)
                    {
                        RedrawItems();
                        return true;
                    }
                }

                foreach (var inside in compound.Grids)
                {
                    var place = inside.FindFreeSpace(item);
                    if (place == null)
                    {
                        continue;
                    }

                    var to = inside.CreateItemAddress(place);
                    var c = ControllerFor(item, to);
                    return await RunMove("put " + item.ShortName.Localized() + " into " + compound.ShortName.Localized(), item, to, c);
                }
            }

            // a magazine dropped on a weapon that has one: they swap, the old one goes where the new one came from (the same place in the rig)
            if (item is Magazine && over is CompoundItem armed && item.CurrentAddress != null)
            {
                foreach (var slot in armed.GetAllItems().OfType<CompoundItem>().SelectMany(h => h.Slots).ToList())
                {
                    if (!(slot.ContainedItem is Magazine old) || ReferenceEquals(old, item))
                    {
                        continue;
                    }

                    var slotAt = slot.CreateItemAddress();
                    var exchange = ControllerFor(item, slotAt);
                    if (ItemManipulator.Swap(item, slotAt, old, item.CurrentAddress, exchange, true).Succeeded)
                    {
                        await SpinNow(armed.Id);
                        return await RunSwap("swap magazine " + old.ShortName.Localized() + " for " + item.ShortName.Localized(), item, slotAt, old, item.CurrentAddress, exchange);
                    }
                }
            }

            // a part dropped on a weapon (or on a part of it) goes onto the first slot that takes it: the weapon is built up here
            if (over is CompoundItem weapon)
            {
                foreach (var holder in weapon.GetAllItems().OfType<CompoundItem>().ToList())
                {
                    foreach (var slot in holder.Slots)
                    {
                        var to = slot.CreateItemAddress();
                        var c = ControllerFor(item, to);
                        if (ItemManipulator.Move(item, to, c, true).Failed)
                        {
                            continue;
                        }

                        await SpinNow(over.Id);
                        return await RunMove("attach " + item.ShortName.Localized() + " to " + holder.ShortName.Localized(), item, to, c);
                    }
                }
            }

            if (block.Slot != null && item.CurrentAddress != null)
            {
                var slotAddress = block.Slot.CreateItemAddress();
                var swapper = ControllerFor(item, slotAddress);
                if (ItemManipulator.Swap(item, slotAddress, over, item.CurrentAddress, swapper, true).Succeeded)
                {
                    return await RunSwap("swap " + item.ShortName.Localized() + " for " + over.ShortName.Localized(), item, slotAddress, over, item.CurrentAddress, swapper);
                }
            }

            NotificationGate.Warn("It does not fit there.");
            Redraw(); // the item springs back to where it came from
            return false;
        }

        // loot dropped into the carried gear joins the stacks of its kind first (barter items, ammunition, money ...), what is left goes where it was dropped (author 2026-12-03)
        // a place that is chosen by hand is taken as it is: nothing is stacked there (author 2026-12-04); Ctrl+click and a drop onto a container stack

        var dropSize = item.CalculateCellSize();
        if (!InsideGrid(grid, cx, cy, rotated ? dropSize.Y : dropSize.X, rotated ? dropSize.X : dropSize.Y))
        {
            NotificationGate.Warn("It does not fit there.");
            Redraw(); // it hangs over the edge of the grid: back to where it came from
            return false;
        }

        var address = grid.CreateItemAddress(new LocationInGrid(cx, cy, rotation));
        var move = ControllerFor(item, address);
        if (split && item.StackObjectsCount > 1)
        {
            AskSplit(item, address);
            return true;
        }

        return await RunMove("move " + item.ShortName.Localized(), item, address, move);
    }

    // ---- menu

    private static Vector2 _menuScreen;

    /// <summary>The item is in the carried gear: one from the stash, from another container or from a body is put into the first free place there (author 2026-12-03: eating, drinking and healing must work from other containers and bodies too).</summary>
    private static async Task<bool> Carry(Item item)
    {
        if (!StashHolds(item) && !InLoot(item) && !RentStashScreen.Holds(item))
        {
            return true;
        }

        if (Stacks(item))
        {
            await MergeOnto(item, CarriedGrids().ToList(), "carried");
            if (item.CurrentAddress == null || item.StackObjectsCount <= 0)
            {
                return true;
            }
        }

        foreach (var grid in CarriedGrids())
        {
            var place = grid.FindFreeSpace(item);
            if (place == null)
            {
                continue;
            }

            var to = grid.CreateItemAddress(place);
            var controller = ControllerFor(item, to);
            if (ItemManipulator.Move(item, to, controller, true).Failed)
            {
                continue;
            }

            if (await RunMove("take " + item.ShortName.Localized() + " to use it", item, to, controller))
            {
                return true;
            }

            break;
        }

        NotificationGate.Warn("No room in your gear to use it from there.");
        return false;
    }

    /// <summary>First directly where the item lies (author 2026-12-05); when the game refuses that, it is put into the gear and used from there.</summary>
    private static async Task<bool> UseCarried(Item item, Action use)
    {
        var away = StashHolds(item) || InLoot(item) || RentStashScreen.Holds(item);
        var inStash = StashHolds(item);
        if (away && WantsHands(item))
        {
            // used with the hands: it has to be carried first
            return await Carry(item) && await AfterUse(use);
        }

        if (await AfterUse(use))
        {
            if (away)
            {
                Plugin.Log("TEST direct use: " + item.ShortName.Localized() + " used where it lies - ok.");
                if (inStash)
                {
                    await SyncStash();
                }
            }

            return true;
        }

        return away && await Carry(item) && await AfterUse(use);
    }

    /// <summary>In a raid without Instant Healing / Instant Eating the player uses meds, food and drink with the hands, as in the game.</summary>
    private static bool WantsHands(Item item) => (item is Meds || item is FoodDrink) && Plugin.IsInRaid() && !SoftcoreMeds.Wants(item) && GamePlayerOwner.MyPlayer != null;

    /// <summary>
    /// Meds, food or drink into the hands with the game's animation (author 2026-12-11: without the instant settings the player has to be seen healing, eating and drinking);
    /// the window stays open; with busy hands nothing is done and a notification tells it. False: not used this way (menu, instant setting on, or not something for the hands), the caller uses it directly.
    /// </summary>
    private static bool UseInHands(Item item, EBodyPart? part, float amount)
    {
        if (!WantsHands(item))
        {
            return false;
        }

        var player = GamePlayerOwner.MyPlayer;
        var variant = item.GetRandomAnimationVariant();
        if (!HandsFree("using " + item.ShortName.Localized()))
        {
            return true; // not done: the hands are busy (told), the window stays open
        }

        var name = item.ShortName.Localized();
        if (item is FoodDrink food)
        {
            player.SetInHands(food, amount, variant, r => Plugin.Log("TEST hands use: " + name + " eaten or drunk with the hands (" + (r.Failed ? "failed: " + r.Error : "animation") + ")."));
        }
        else if (item is Meds meds && part.HasValue && part.Value != EBodyPart.Common)
        {
            player.SetInHands(meds, part.Value, variant, r => Plugin.Log("TEST hands use: " + name + " used on " + part.Value + " with the hands (" + (r.Failed ? "failed: " + r.Error : "animation") + ")."));
        }
        else
        {
            player.TryProceed(item, r => Plugin.Log("TEST hands use: " + name + " used with the hands (" + (r.Failed ? "failed: " + r.Error : "animation") + ")."), true);
        }

        return true;
    }

    /// <summary>After eating or healing: a moment for the game to take effect, then the window is drawn anew (it stays open) and the gear goes to the server.</summary>
    private static async Task<bool> AfterUse(Action use)
    {
        try
        {
            use();
        }
        catch (Exception e)
        {
            var trace = (e.StackTrace ?? "").Split((char)10).Take(4).Select(l => l.Trim());
            Plugin.LogError("Virtual stash: using the item failed: " + e.Message + " at " + string.Join(" < ", trace));
            NotificationGate.Warn("It cannot be used from here (is it in your inventory?).");
            return false;
        }

        await Task.Delay(900);
        await PushGear();
        Redraw();
        return true;
    }

    /// <summary>The amount of a bite or a drink in a small menu of our own (the game's slider dialog is not used).</summary>
    private static void OpenUseAmount(FoodDrink food)
    {
        var maxResource = (int)food.FoodDrinkComponent.MaxResource;
        var left = (int)Math.Round(food.FoodDrinkComponent.HpPercent);
        if (maxResource <= 0 || left <= 0)
        {
            NotificationGate.Warn("Nothing is left of it.");
            return;
        }

        CloseMenu();
        if (_canvas == null || _busy)
        {
            return;
        }

        var menu = MessagesPanel.Node(_canvas.transform, "menu");
        _menu = menu;
        OnTop(menu);
        menu.anchorMin = menu.anchorMax = Vector2.zero;
        menu.pivot = new Vector2(0f, 1f);
        RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)_canvas.transform, _menuScreen, null, out var local);
        menu.anchoredPosition = local + ((RectTransform)_canvas.transform).rect.size * 0.5f;
        menu.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 250);
        MessagesPanel.Vertical(menu, 6f, new RectOffset(10, 10, 10, 10));
        menu.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        menu.sizeDelta = new Vector2(250f, 0f);
        var heading = MessagesPanel.Text(menu, "USE  " + food.ShortName.Localized().ToUpperInvariant() + "  (" + left + "/" + maxResource + ")", 18f, MessagesPanel.Gold, true);
        heading.enableWordWrapping = false;
        var options = new List<int>();
        foreach (var part in new[] { 0.25f, 0.5f, 0.75f })
        {
            var units = Math.Max(1, (int)Math.Round(left * part));
            if (units < left && !options.Contains(units))
            {
                options.Add(units);
            }
        }

        options.Add(left);

        // eat / drink to max: as much as fits until the energy or the water is full (nothing is wasted), at least one bite
        var toMax = 0;
        string toMaxLabel = null;
        try
        {
            var health = GamePlayerOwner.MyPlayer?.ActiveHealthController;
            var effects = food.HealthEffectsComponent?.HealthEffects;
            if (health != null && effects != null)
            {
                var limit = float.MaxValue;
                var gives = 0;
                foreach (var (type, current, maximum) in new[] { (EHealthFactorType.Energy, health.Energy.Current, health.Energy.Maximum), (EHealthFactorType.Hydration, health.Hydration.Current, health.Hydration.Maximum) })
                {
                    if (effects.TryGetValue(type, out var effect) && effect.Value > 0f && maximum > 0f)
                    {
                        gives++;
                        var perUnit = effect.Value / maxResource;
                        limit = Math.Min(limit, (maximum - current) / perUnit);
                        toMaxLabel = type == EHealthFactorType.Energy ? "EAT" : "DRINK";
                    }
                }

                if (gives > 1)
                {
                    toMaxLabel = "TO MAX";
                }
                else if (toMaxLabel != null)
                {
                    toMaxLabel += " TO MAX";
                }

                toMax = limit == float.MaxValue ? 0 : Math.Min(left, Math.Max(1, (int)Math.Floor(limit)));
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: eat or drink to max: " + e.Message);
        }

        if (toMax > 0 && toMaxLabel != null)
        {
            var maxUnits = toMax;
            MessagesPanel.Button(menu, toMaxLabel + " (" + maxUnits + ")", async () =>
            {
                CloseMenu();
                await UseCarried(food, () =>
                {
                    if (!UseInHands(food, null, (float)maxUnits / maxResource))
                    {
                        GamePlayerOwner.MyPlayer.ActiveHealthController.ApplyItem(food, EBodyPart.Common, (float)maxUnits / maxResource);
                    }
                });
            }, true, 230f, false);
        }

        foreach (var units in options)
        {
            var amount = units;
            MessagesPanel.Button(menu, units == left ? "ALL (" + units + ")" : units + " of " + left, async () =>
            {
                CloseMenu();
                await UseCarried(food, () =>
                {
                    if (!UseInHands(food, null, (float)amount / maxResource))
                    {
                        GamePlayerOwner.MyPlayer.ActiveHealthController.ApplyItem(food, EBodyPart.Common, (float)amount / maxResource);
                    }
                });
            }, true, 230f, false);
        }
            PlaceMenu(menu);
    }

    /// <summary>A menu stays on the screen: the layout is settled first, then the menu is moved up (or left) so that nothing of it is cut off at the edges.</summary>
    private static void PlaceMenu(RectTransform menu)
    {
        try
        {
            var root = (RectTransform)_canvas.transform;
            LayoutRebuilder.ForceRebuildLayoutImmediate(menu);
            var width = menu.rect.width;
            var height = menu.rect.height;
            var at = menu.anchoredPosition;
            at.x = Mathf.Clamp(at.x, 4f, Math.Max(4f, root.rect.width - width - 4f));
            at.y = Mathf.Clamp(at.y, Math.Min(root.rect.height - 4f, height + 4f), root.rect.height - 4f);
            menu.anchoredPosition = at;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: placing the menu: " + e.Message);
        }
    }

    internal static void OpenMenu(Item item, Vector2 screen)
    {
        _menuScreen = screen;
        CloseMenu();
        if (_canvas == null || _busy)
        {
            return;
        }

        var menu = MessagesPanel.Node(_canvas.transform, "menu");
        _menu = menu;
        OnTop(menu);
        menu.anchorMin = menu.anchorMax = Vector2.zero;
        menu.pivot = new Vector2(0f, 1f);
        RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)_canvas.transform, screen, null, out var local);
        var root = (RectTransform)_canvas.transform;
        menu.anchoredPosition = local + root.rect.size * 0.5f;
        menu.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 250);
        MessagesPanel.Vertical(menu, 6f, new RectOffset(10, 10, 10, 10));
        menu.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        menu.sizeDelta = new Vector2(250f, 0f); // the width is the menu's own (a layout element does not size a node that is not in a layout group)
        var name = MessagesPanel.Text(menu, item.ShortName.Localized(), 20f, MessagesPanel.Gold, true);
        name.enableWordWrapping = false;

        void Add(string label, Func<Task<bool>> act)
        {
            MessagesPanel.Button(menu, label, async () =>
            {
                CloseMenu();
                await act();
            }, true, 230f, false);
        }

        if (Stacks(item) && item.StackObjectsCount < item.StackMaxSize)
        {
            Add("TOP UP", () => TopUp(item));
        }

        // an ammunition box is emptied like a magazine (author 2026-12-03)
        if (item is AmmoBox ammoBox && ammoBox.Count > 0)
        {
            Add("UNLOAD", () => UnloadBox(ammoBox));
        }

        // a sealed container (weapon case ...) is unpacked where the mod can: in the stash and in the rented stash of a trader
        if (item.ItemInteractionButtons.Contains(EItemInfoButton.Unpack) && (StashHolds(item) || RentStashScreen.Holds(item)))
        {
            Add("UNPACK", () => UnpackHere(item));
        }

        // magazines are filled and emptied outside the weapon only (author 2026-12-02)
        if (item is Magazine fitted)
        {
            if (fitted.Count < fitted.Cartridges.MaxCount && fitted.CurrentAddress is GridItemAddress) // not in a weapon: there it is swapped for another magazine
            {
                Add("LOAD", () => LoadBest(fitted));
            }

            if (fitted.Count > 0)
            {
                Add("UNLOAD", () => Unload(fitted));
            }
        }

        // eat, drink, heal: the game's own interactions (needs a player, so in a raid or the hideout)
        if ((item is FoodDrink || item is Meds) && ItemUiContext.Instance != null && Singleton<GameWorld>.Instance?.MainPlayer != null)
        {
            var interactions = ItemUiContext.Instance.GetItemContextInteractions(new DefaultItemContext(item, EItemViewType.Inventory), null);
            // the game's own calls without its menus (the old amount dialog and the closing of everything are not wanted): meds go through the game's healing, food asks for the amount in our own menu
            if (item is FoodDrink foodItem)
            {
                var foodUse = interactions.IsInteractionAvailable(EItemInfoButton.Use);
                if (!foodUse.Succeed)
                {
                    Plugin.Log("Virtual stash: USE of " + foodItem.ShortName.Localized() + " was not offered by the game (" + foodUse.Error + "), it is offered anyway.");
                }

                Add("USE", () => { OpenUseAmount(foodItem); return Task.FromResult(true); }); // always: a right click on food must give a way to eat it (author 2026-12-03)

                if (interactions.IsInteractionAvailable(EItemInfoButton.UseAll).Succeed)
                {
                    Add("USE ALL", () => UseCarried(foodItem, () => ItemUiContext.Instance.UseAll(foodItem)));
                }
            }
            else if (item is Meds medsItem)
            {
                var medsUse = interactions.IsInteractionAvailable(EItemInfoButton.Use);
                if (!medsUse.Succeed)
                {
                    Plugin.Log("Virtual stash: USE of " + medsItem.ShortName.Localized() + " was not offered by the game (" + medsUse.Error + "), it is offered anyway.");
                }

                Add("USE", () => UseCarried(medsItem, () =>
                {
                    if (!UseInHands(medsItem, null, 1f))
                    {
                        ItemUiContext.Instance.UseItem(medsItem);
                    }
                }));

                if (interactions.IsInteractionAvailable(EItemInfoButton.HealAll).Succeed)
                {
                    Add("HEAL ALL", () => UseCarried(medsItem, () => ItemUiContext.Instance.HealAll(medsItem)));
                }
            }
        }

        TraderMenu((label, act) => Add(label, act), item); // SELL and OFFER FOR at a trader
        Add("INSPECT", () => { InspectOwn(item); return Task.FromResult(true); });
        Add(ReferenceEquals(ControllerFor(item, null), StashScreen.Controller) ? "DESTROY" : "DISCARD", () => Discard(item)); // the stash destroys, the carried gear throws on the ground

        var wishlist = StashScreen.CurrentProfile?.WishlistManager;
        if (wishlist != null && WishAvailable(wishlist, item))
        {
            Add("WISHLIST", () => { OpenWishMenu(item); return Task.FromResult(true); });
        }

        if (item is CompoundItem opener && !(item is Weapon) && opener.Grids != null && opener.Grids.Length > 0)
        {
            Add("OPEN", () => { OpenBox(item); return Task.FromResult(true); });
        }

        if (ItemManipulator.CanFold(item, out var foldable))
        {
            // a bag, vest or headphones (own foldables): only empty and not worn (author 2026-12-02)
            var wornBag = item.CurrentAddress is SlotItemAddress onBody && onBody.Container?.ParentItem is InventoryEquipment;
            if (Foldables.IsFoldableKind(item, out _) && !foldable.Folded && Foldables.HoldsItems(item))
            {
                Add("FOLD  (EMPTY IT FIRST)", () => { NotificationGate.Warn(item.ShortName.Localized() + " has something in it: empty it before it is folded."); return Task.FromResult(false); });
            }
            else if (Foldables.IsFoldableKind(item, out _) && !foldable.Folded && wornBag)
            {
                Add("FOLD  (TAKE IT OFF FIRST)", () => { NotificationGate.Warn("Take " + item.ShortName.Localized() + " off to fold it: folding works in the stash and in the backpack."); return Task.FromResult(false); });
            }
            else
            {
                Add(foldable.Folded ? "UNFOLD" : "FOLD", async () =>
                {
                    var done = await Run("fold " + item.ShortName.Localized(), s => ItemManipulator.Fold(foldable, !foldable.Folded, s), ControllerFor(item, null));
                    // the new size can arrive a moment after the operation: the whole window is drawn anew then (author 2026-12-05: the tile kept the old size)
                    await Task.Delay(350);
                    var size = item.CalculateCellSize();
                    Plugin.Log("TEST fold redraw: " + item.ShortName.Localized() + " is " + size.X + "x" + size.Y + (foldable.Folded ? " folded" : " unfolded") + ".");
                    Redraw();
                    return done;
                });
            }
        }

        if (Stacks(item) && item.StackObjectsCount > 1)
        {
            var half = item.StackObjectsCount / 2;
            Add("SPLIT HALF (" + half + ")", () => SplitOff(item, half));
            Add("SPLIT ONE", () => SplitOff(item, 1));
        }

        // the magazine sitting in a weapon is not a box of its own: unload it from the weapon's menu
        if (item is Weapon armed)
        {
            if (Inner(armed) is Magazine inner && inner.Count < inner.Cartridges.MaxCount)
            {
                Add("LOAD", () => LoadBest(inner)); // the built-in magazine of a pump or bolt gun
            }

            foreach (var inside in armed.GetAllItems().OfType<Magazine>().Where(m => m.Count > 0 && !ReferenceEquals(m, Inner(armed))).ToList()) // a built-in one stays in the weapon
            {
                Add("TAKE OUT MAGAZINE (" + inside.Count + ")", () => TakeMagazine(armed, inside));
            }

            if (armed.CurrentAddress is SlotItemAddress && StashScreen.CurrentProfile?.Inventory?.Equipment != null && GamePlayerOwner.MyPlayer != null)
            {
                if (Inner(armed) is Magazine tube)
                {
                    // a built-in magazine is filled, never changed (author 2026-12-05: RELOAD took the attachment out); its rounds come out with UNLOAD
                    if (tube.Count > 0)
                    {
                        Add("UNLOAD", async () => await HandsFor(tube) && await Unload(tube));
                    }
                }
                else
                {
                    Add("RELOAD", () => Reload(armed)); // the next magazine with ammunition of the rig, then the backpack
                }
            }

            if (armed.Chambers != null && armed.Chambers.Any(c => c.ContainedItem != null))
            {
                Add("UNLOAD CHAMBER", () => UnloadChamber(armed));
            }
        }

        if (item is Weapon weapon && weapon.Mods.Any() && weapon.CurrentAddress is GridItemAddress)
        {
            Add("DISASSEMBLE", () => Disassemble(weapon));
        }

        // pin and lock only where the stash is free: in the hideout zone (or in the main menu), not at a trader and not in the world (author 2026-12-03)
        var state = item.PinLockState;
        if (!Plugin.IsInRaid() || ZoneService.PlayerInHideoutZone(GamePlayerOwner.MyPlayer))
        {
            // as in the game: PIN and LOCK next to each other, UNPIN / UNLOCK to take it back
            if (state == EItemPinLockState.Free)
            {
                Add("PIN", () => RunPin(item, EItemPinLockState.Pinned));
                Add("LOCK", () => RunPin(item, EItemPinLockState.Locked));
            }
            else if (state == EItemPinLockState.Pinned)
            {
                Add("UNPIN", () => RunPin(item, EItemPinLockState.Free));
                Add("LOCK", () => RunPin(item, EItemPinLockState.Locked));
            }
            else
            {
                Add("UNLOCK", () => RunPin(item, EItemPinLockState.Free));
                Add("PIN", () => RunPin(item, EItemPinLockState.Pinned));
            }
        }
            PlaceMenu(menu);
    }

    // ---- opened containers (cases, boxes, bags): a small window of their own with their grids

    private static readonly List<string> OpenBoxes = new List<string>();
    private static readonly Dictionary<string, Vector2> BoxAt = new Dictionary<string, Vector2>();

    internal static void OpenBox(Item item, bool quiet = false)
    {
        if (_canvas == null || !(item is CompoundItem box) || box.Grids == null || box.Grids.Length == 0)
        {
            return;
        }

        if (OpenBoxes.Contains(item.Id))
        {
            if (!quiet)
            {
                NotificationGate.Warn(item.ShortName.Localized() + " is already open.");
            }

            return; // never twice
        }

        if (item.CurrentAddress is SlotItemAddress worn && worn.Container?.ParentItem is InventoryEquipment)
        {
            if (!quiet)
            {
                NotificationGate.Warn("The grids of " + item.ShortName.Localized() + " are already shown.");
            }

            return;
        }

        OpenBoxes.Add(item.Id);

        Plugin.Log("Virtual stash: open " + item.ShortName.Localized() + " (" + box.Grids.Length + " grid(s)).");
        Redraw();
    }

    internal static void CloseBox(string id)
    {
        OpenBoxes.Remove(id);
        BoxAt.Remove(id);
        Redraw();
    }

    internal static void MovedBox(string id, Vector2 at) => BoxAt[id] = at;

    private static void BuildBoxes()
    {
        var number = 0;
        foreach (var id in OpenBoxes.ToList())
        {
            if (!Items.TryGetValue(id, out var item) || !(item is CompoundItem box) || box.Grids == null || box.Grids.Length == 0)
            {
                Plugin.Log("Virtual stash: the opened container " + id + " is not shown any more (" + (Items.ContainsKey(id) ? "no grids" : "not drawn") + ").");
                OpenBoxes.Remove(id); // moved away, or no longer shown
                continue;
            }

            try
            {
                BoxPanel(box, number++);
            }
            catch (Exception e)
            {
                Plugin.LogError("Virtual stash: the window of " + id + " could not be built: " + e.Message);
            }
        }
    }

    private static void BoxPanel(CompoundItem box, int number)
    {
        var id = box.Id;
        var panel = MessagesPanel.Node(_canvas.transform, "box " + box.ShortName.Localized());
        panel.anchorMin = panel.anchorMax = new Vector2(0f, 1f);
        panel.pivot = new Vector2(0f, 1f);
        panel.anchoredPosition = BoxAt.TryGetValue(id, out var at) ? at : new Vector2(300f + 40f * number, -160f - 40f * number);
        var placeNear = !BoxAt.ContainsKey(id);
        panel.gameObject.AddComponent<Image>().color = new Color32(20, 20, 18, 252);
        var layer = panel.gameObject.AddComponent<Canvas>(); // a layer of its own above everything of the window
        layer.overrideSorting = true;
        layer.sortingOrder = (_canvas.GetComponent<Canvas>()?.sortingOrder ?? 0) + 5;
        panel.gameObject.AddComponent<GraphicRaycaster>();

        var header = MessagesPanel.Node(panel, "header");
        header.anchorMin = new Vector2(0f, 1f);
        header.anchorMax = new Vector2(1f, 1f);
        header.pivot = new Vector2(0.5f, 1f);
        header.sizeDelta = new Vector2(0f, 40f);
        header.gameObject.AddComponent<Image>().color = new Color32(40, 38, 32, 255);
        MessagesPanel.Horizontal(header, 8f);
        header.GetComponent<HorizontalLayoutGroup>().padding = new RectOffset(12, 6, 4, 4);
        var drag = header.gameObject.AddComponent<VStashPanelDrag>();
        drag.Panel = panel;
        drag.Id = id;
        var title = MessagesPanel.Text(header, box.ShortName.Localized().ToUpperInvariant(), 18f, MessagesPanel.Gold, true);
        title.enableWordWrapping = false;
        MessagesPanel.Flexible(title.gameObject, 1f, 0f);
        MessagesPanel.Button(header, "X", () => CloseBox(id), true, 50f, false);

        var area = MessagesPanel.Node(panel, "grids");
        area.anchorMin = area.anchorMax = new Vector2(0f, 1f);
        area.pivot = new Vector2(0f, 1f);
        area.anchoredPosition = new Vector2(0f, -40f);
        area.sizeDelta = new Vector2(100f, 100f);
        var flow = new Flow { Area = area, MaxHeight = float.MaxValue };
        var used = GridsAt(flow, new Vector2(12f, -12f), box, 12f * CellSize);
        var width = Math.Max(used.x + 24f, 220f);
        var height = 40f + used.y + 24f;
        panel.sizeDelta = new Vector2(width, height);
        area.sizeDelta = new Vector2(width, height - 40f);
        if (placeNear)
        {
            NearItem(panel, id, width, height);
        }
    }

    /// <summary>
    /// A container that is opened is anchored to its tile: below it, otherwise right, left or above, and never outside the screen. The layout is settled first (the tile lies in lists that are only
    /// arranged after drawing; without it the window came up far away from the tile).
    /// </summary>
    private static void NearItem(RectTransform panel, string id, float width, float height)
    {
        var source = AllBoxes.FirstOrDefault(b => b != null && b.Id == id && !b.Handle) ?? AllBoxes.FirstOrDefault(b => b != null && b.Id == id);
        var root = (RectTransform)_canvas.transform;
        if (source == null)
        {
            return;
        }

        Canvas.ForceUpdateCanvases();
        LayoutRebuilder.ForceRebuildLayoutImmediate(root);
        var corners = new Vector3[4];
        ((RectTransform)source.transform).GetWorldCorners(corners);
        var bottomLeft = root.InverseTransformPoint(corners[0]);
        var topRight = root.InverseTransformPoint(corners[2]);
        // to the coordinates of the panels: x from the left edge, y from the top edge (downwards negative)
        float X(float local) => local - root.rect.xMin;
        float Y(float local) => local - root.rect.yMax;
        var screenW = root.rect.width;
        var screenH = root.rect.height;
        var gap = 6f;
        var options = new[]
        {
            new Vector2(X(bottomLeft.x), Y(bottomLeft.y) - gap),                  // below the tile
            new Vector2(X(topRight.x) + gap, Y(topRight.y)),                      // right of it
            new Vector2(X(bottomLeft.x) - width - gap, Y(topRight.y)),            // left of it
            new Vector2(X(bottomLeft.x), Y(topRight.y) + height + gap),           // above it
        };
        var chosen = options[0];
        var found = false;
        foreach (var option in options)
        {
            if (option.x >= 0f && option.x + width <= screenW && option.y <= 0f && option.y - height >= -screenH)
            {
                chosen = option;
                found = true;
                break;
            }
        }

        if (!found)
        {
            chosen = new Vector2(Mathf.Clamp(chosen.x, 0f, Math.Max(0f, screenW - width)), Mathf.Clamp(chosen.y, -(screenH - height), 0f)); // anchored, but kept on the screen
        }

        panel.anchoredPosition = chosen;
        BoxAt[id] = chosen;
    }

    // ---- inspect: the window of the game with the data of the item (and its 3D view)

    /// <summary>The inspect window of the game. It lies in the layers of the game: it is lifted above our window so that it is seen.</summary>
    internal static void Inspect(Item item)
    {
        try
        {
            ItemUiContext.Instance.Inspect(new DefaultItemContext(item, EItemViewType.Inventory), null);
            if (Plugin.Instance != null)
            {
                Plugin.Instance.StartCoroutine(LiftInspect());
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the inspect window of the game: " + e.Message);
            NotificationGate.Warn("The inspect window could not be opened, see log.");
        }
    }

    private static IEnumerator LiftInspect()
    {
        for (var frame = 0; frame < 20; frame++)
        {
            yield return null;
            var window = UnityEngine.Object.FindObjectOfType<InfoWindow>();
            if (window == null || !window.gameObject.activeInHierarchy)
            {
                continue;
            }

            var canvas = window.GetComponent<Canvas>() ?? window.gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 300; // above our window (60) and below our notifications (400)
            if (window.GetComponent<GraphicRaycaster>() == null)
            {
                window.gameObject.AddComponent<GraphicRaycaster>();
            }

            yield break;
        }
    }

    // ---- wishlist: the same groups as the game offers (Quests, Hideout, Trading, Equipment, Other)

    private static bool WishAvailable(WishlistManager manager, Item item)
    {
        try
        {
            MongoID id = item.TemplateId;
            return manager.IsAvailableForWishlist(id);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The second step of the menu: the groups to put the item on the wishlist under, and taking it off when it is on.</summary>
    internal static void OpenWishMenu(Item item)
    {
        var manager = StashScreen.CurrentProfile?.WishlistManager;
        if (manager == null || _canvas == null)
        {
            return;
        }

        var on = false;
        try
        {
            on = manager.IsInWishlist(item.TemplateId.ToString(), false, out _);
        }
        catch (Exception)
        {
            // taken as not wished
        }

        CloseMenu();
        var menu = MessagesPanel.Node(_canvas.transform, "wishlist menu");
        _menu = menu;
        OnTop(menu);
        menu.anchorMin = menu.anchorMax = Vector2.zero;
        menu.pivot = new Vector2(0f, 1f);
        var root = (RectTransform)_canvas.transform;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, _menuScreen, null, out var local);
        menu.anchoredPosition = local + root.rect.size * 0.5f;
        menu.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 250);
        MessagesPanel.Vertical(menu, 6f, new RectOffset(10, 10, 10, 10));
        menu.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        menu.sizeDelta = new Vector2(270f, 0f);
        var title = MessagesPanel.Text(menu, on ? "ON THE WISHLIST" : "ADD TO WISHLIST", 18f, MessagesPanel.Gold, true);
        title.enableWordWrapping = false;

        void Group(string label, EWishlistGroup group)
        {
            MessagesPanel.Button(menu, label, async () =>
            {
                CloseMenu();
                await SetWish(item, true, group);
            }, true, 250f, false);
        }

        Group("QUESTS", EWishlistGroup.Quests);
        Group("HIDEOUT", EWishlistGroup.Hideout);
        Group("TRADING", EWishlistGroup.Trading);
        Group("EQUIPMENT", EWishlistGroup.Equipment);
        Group("OTHER", EWishlistGroup.Other);
        if (on)
        {
            MessagesPanel.Button(menu, "REMOVE FROM WISHLIST", async () =>
            {
                CloseMenu();
                await SetWish(item, false, EWishlistGroup.Other);
            }, true, 250f, false);
        }
            PlaceMenu(menu);
    }

    /// <summary>The server changes the profile (so the loot markers and the loot of the maps follow), the manager of the game here follows, as in the handbook window.</summary>
    private static async Task<bool> SetWish(Item item, bool on, EWishlistGroup group)
    {
        try
        {
            var tpl = item.TemplateId.ToString();
            var reply = JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/wishlist/set", Newtonsoft.Json.JsonConvert.SerializeObject(new { Tpl = tpl, On = on, Group = (int)group })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("The wishlist could not be changed: " + (string)reply["Error"]);
                return false;
            }

            var manager = StashScreen.CurrentProfile?.WishlistManager;
            if (manager != null)
            {
                MongoID id = tpl;
                if (on)
                {
                    manager.AddToWishlist(id, group, false);
                }
                else
                {
                    manager.RemoveFromWishlist(id, false);
                }
            }

            NotificationGate.Message(on ? item.ShortName.Localized() + " is on your wishlist (" + group + ")." : item.ShortName.Localized() + " is off your wishlist.");
            Plugin.Log("TEST virtual stash wishlist: " + item.ShortName.Localized() + (on ? " put on (" + group + ")" : " taken off") + " the wishlist - ok.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the wishlist: " + e.Message);
            return false;
        }
    }

    internal static void CloseMenu()
    {
        if (_menu != null)
        {
            UnityEngine.Object.Destroy(_menu.gameObject);
            _menu = null;
        }
    }

    private static async Task<bool> SplitOff(Item item, int count)
    {
        var home = item.CurrentAddress as GridItemAddress;
        var other = home?.Grid ?? OtherGrids().FirstOrDefault();
        var place = other?.FindFreeSpace(item);
        // the free place found in the own grid can be the cells of the stack itself (it is no free place for the half): then another container
        if (place != null && home != null && home.Grid == other && place.Equals(home.LocationInGrid))
        {
            place = null;
        }

        if (place == null)
        {
            foreach (var grid in OtherGrids().Where(g => g != home?.Grid))
            {
                var spot = grid.FindFreeSpace(item);
                if (spot != null)
                {
                    other = grid;
                    place = spot;
                    break;
                }
            }
        }

        // a full body or box has no cell for the half: it goes into the own gear (author 2026-12-05)
        if (place == null)
        {
            foreach (var grid in CarriedGrids().Where(g => g != home?.Grid))
            {
                var spot = grid.FindFreeSpace(item);
                if (spot != null)
                {
                    other = grid;
                    place = spot;
                    break;
                }
            }
        }

        if (place == null)
        {
            NotificationGate.Warn("There is no room for it.");
            return false;
        }

        var to = other.CreateItemAddress(place);
        var c = ControllerFor(item, to);
        return await Run("split " + item.ShortName.Localized(), s => ItemManipulator.SplitExact(item, count, to, c, c, s), c);
    }

    private static async Task<bool> Disassemble(Weapon weapon)
    {
        int moved = 0, left = 0;
        foreach (var mod in weapon.Mods.ToList())
        {
            // the parts go where the weapon lies (backpack, rig, stash); when that is full, into the stash
            var home = (weapon.CurrentAddress as GridItemAddress)?.Grid;
            var grid = home;
            var place = home?.FindFreeSpace(mod);
            if (place == null)
            {
                grid = OtherGrids().FirstOrDefault();
                place = grid?.FindFreeSpace(mod);
            }

            if (place == null)
            {
                left++;
                continue;
            }

            var to = grid.CreateItemAddress(place);
            var c = ControllerFor(mod, to);
            if (_menuController != null && ReferenceEquals(c, _menuController))
            {
                NotificationGate.Warn("Gear can only be taken apart while you are in the world.");
                break;
            }

            if (!ItemMove.ApplyNow(ItemManipulator.Move(mod, to, c, false), c, "Virtual stash disassemble", out _))
            {
                left++;
                continue;
            }

            moved++;
        }

        Plugin.Log("TEST virtual stash: disassemble " + weapon.ShortName.Localized() + ", " + moved + " part(s) taken off, " + left + " stayed on it - done.");
        if (left > 0)
        {
            NotificationGate.Message(moved + " part(s) taken off, " + left + " stayed on the weapon.");
        }

        await SyncStash();
        RedrawItems();

        return moved > 0;
    }
}

/// <summary>A grid or slot of the window: where an item can be put.</summary>
public class VStashBlock : MonoBehaviour
{
    public Grid Grid;
    public Slot Slot;
    public int Width, Height;

    /// <summary>What was drawn in this place (see VStash.ContentSig): the window draws only the places whose content changed.</summary>
    public string Sig;

    /// <summary>The cell under a screen position, or false when the position is outside.</summary>
    public bool Cell(Vector2 screen, out int cx, out int cy)
    {
        var rect = (RectTransform)transform;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, screen, null, out var local);
        var box = rect.rect;
        cx = Mathf.FloorToInt((local.x - box.xMin) / VStash.CellSize);
        cy = Mathf.FloorToInt((box.yMax - local.y) / VStash.CellSize);
        return box.Contains(local);
    }
}

/// <summary>The dark veil behind the window: a click on it closes the item menu.</summary>
public class VStashVeil : MonoBehaviour, IPointerClickHandler
{
    public void OnPointerClick(PointerEventData data) => VStash.CloseMenu();
}

/// <summary>Gives the lists their scroll positions back after the window was drawn again.</summary>
public class VStashScrollBack : MonoBehaviour
{
    public List<float> Positions;

    private IEnumerator Start()
    {
        yield return null;
        var scrolls = GetComponentsInChildren<ScrollRect>();
        for (var i = 0; i < scrolls.Length && i < Positions.Count; i++)
        {
            scrolls[i].verticalNormalizedPosition = Positions[i];
        }

        Destroy(this);
    }
}

/// <summary>One item of the window: drag to move, stack or put into a case (R turns, Shift splits one off); right click opens the menu.</summary>
public class VStashBox : MonoBehaviour, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerClickHandler, IPointerDownHandler, IPointerUpHandler, IPointerEnterHandler, IPointerExitHandler
{
    public void OnPointerEnter(PointerEventData data)
    {
        VStash.HoverId = Handle ? null : Id;
        if (!VStash.Dragging && !Handle && !VStash.Busy)
        {
            VStash.Highlight(Id);
        }
    }

    public void OnPointerExit(PointerEventData data)
    {
        if (VStash.HoverId == Id)
        {
            VStash.HoverId = null;
        }

        if (!VStash.Dragging)
        {
            VStash.ClearHighlight();
        }
    }

    public string Id;
    public VStashBlock Home;
    public int BaseW, BaseH, X, Y;
    public bool Rotated, Locked, Handle;
    public string Search = "";

    private Vector2 _grab, _startPos;
    private bool _dragging, _startRotated;

    private int W => Rotated ? BaseH : BaseW;
    private int H => Rotated ? BaseW : BaseH;

    public void OnPointerClick(PointerEventData data)
    {
        if (data.button == PointerEventData.InputButton.Right && !data.dragging && VStash.Items.TryGetValue(Id, out var item))
        {
            VStash.OpenMenu(item, data.position);
        }
        else if (data.button == PointerEventData.InputButton.Left && !data.dragging && !Handle && !(Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)) && VStash.Items.TryGetValue(Id, out var traded)
                 && VStash.TraderClick(traded, Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
        {
            // at a trader a click puts one of the item on the trading table, Ctrl + click the whole stack (selling, or the barter that is picked)
        }
        else if (data.button == PointerEventData.InputButton.Left && !data.dragging && !Handle && VStash.Items.TryGetValue(Id, out var keyed) && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)))
        {
            VStash.QuickMove(keyed); // Ctrl + click: to the other side
        }
        else if (data.button == PointerEventData.InputButton.Left && !data.dragging && !Handle && VStash.Items.TryGetValue(Id, out var worn) && (Input.GetKey(KeyCode.LeftAlt) || Input.GetKey(KeyCode.RightAlt)))
        {
            VStash.Equip(worn); // Alt + click: wear it (a swap where the slot is taken)
        }
        else if (data.button == PointerEventData.InputButton.Left && !data.dragging && !Handle && VStash.Items.TryGetValue(Id, out var single))
        {
            if (single is CompoundItem box && !(single is Weapon) && box.Grids != null && box.Grids.Length > 0 && (box.Slots == null || box.Slots.Length == 0))
            {
                VStash.OpenBox(single, true); // a container (wallet, case, bag): one click opens its grids; INSPECT is in its menu
            }
            else
            {
                VStash.InspectOwn(single); // everything else: one click opens the inspect window
            }
        }
    }

    private bool _down;

    public void OnPointerDown(PointerEventData data)
    {
        if (data.button == PointerEventData.InputButton.Left)
        {
            _down = true;
            _startRotated = Rotated;
        }
    }

    // pointing at the item with the left button held, R turns it (also without moving it); letting go puts it down turned
    private void Update()
    {
        if (Handle || (!_down && !_dragging) || Locked || BaseW == BaseH || !Input.GetKeyDown(KeyCode.R))
        {
            return;
        }

        Rotated = !Rotated;
        ((RectTransform)transform).sizeDelta = new Vector2(W * VStash.CellSize - 2f, H * VStash.CellSize - 2f);
        VStash.FitPicture((RectTransform)transform, Rotated && BaseW != BaseH);
    }

    public async void OnPointerUp(PointerEventData data)
    {
        if (data.button != PointerEventData.InputButton.Left || !_down)
        {
            return;
        }

        _down = false;
        if (_dragging || Rotated == _startRotated || !VStash.Items.TryGetValue(Id, out var item))
        {
            return;
        }

        await VStash.Drop(item, Home, X, Y, Rotated, false);
    }
    public void OnBeginDrag(PointerEventData data)
    {
        if (data.button != PointerEventData.InputButton.Left)
        {
            return;
        }

        VStash.CloseMenu();
        if (Locked || VStash.Busy)
        {
            NotificationGate.Warn(Locked ? "This item is locked in its place (or cannot be looted)." : "One moment, saving.");
            return;
        }

        _dragging = true;
        VStash.Dragging = true;
        VStash.Highlight(Id);
        VStash.MarkTargets(Id);
        _startRotated = Rotated;
        var rect = (RectTransform)transform;
        RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)rect.parent, data.position, null, out var local);
        _grab = local - rect.anchoredPosition;
        _startPos = rect.anchoredPosition;
        rect.SetAsLastSibling();
        var group = gameObject.GetComponent<CanvasGroup>() ?? gameObject.AddComponent<CanvasGroup>();
        group.blocksRaycasts = false;
    }

    public void OnDrag(PointerEventData data)
    {
        if (!_dragging)
        {
            return;
        }

        var rect = (RectTransform)transform;
        RectTransformUtility.ScreenPointToLocalPointInRectangle((RectTransform)rect.parent, data.position, null, out var local);
        rect.anchoredPosition = local - _grab;
        Preview(data);
    }

    public async void OnEndDrag(PointerEventData data)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        VStash.Dragging = false;
        VStash.ClearHighlight();
        VStash.ClearTargets();
        _down = false;
        var group = gameObject.GetComponent<CanvasGroup>();
        if (group != null)
        {
            group.blocksRaycasts = true;
        }

        var rect = (RectTransform)transform;
        var turned = Rotated;
        // the cell of the top left corner of the item: the position of the picture, not of the mouse
        var corner = RectTransformUtility.WorldToScreenPoint(null, rect.TransformPoint(new Vector3(rect.rect.xMin, rect.rect.yMax, 0f)));
        var split = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
        if (!VStash.Items.TryGetValue(Id, out var item))
        {
            VStash.Redraw();
            return;
        }

        VStash.HideFrame();
        if (item is Meds && VStash.BodyPartAt(data.position) is { } bodyPart)
        {
            VStash.HealPart(item, bodyPart);
            return;
        }

        var onCase = VStash.CaseAt(data.position);
        if (onCase != null)
        {
            VStash.PutIntoCase(item, onCase);
            return;
        }

        if (Locate(item, data.position, corner, out var block, out var cx, out var cy, out var overItem))
        {
            if (item is Ammo && overItem is Magazine)
            {
                rect.anchoredPosition = _startPos; // the picture of the ammunition goes back at once: the magazine is loaded under it (the spinner shows)
            }

            if (block == Home && cx == X && cy == Y && turned == _startRotated)
            {
                VStash.Redraw(); // not moved
                return;
            }

            await VStash.Drop(item, block, cx, cy, turned, split);
            return;
        }

        VStash.Redraw();
    }

    /// <summary>The block and cell the item would be put on: over an item the cell under the mouse decides (stack, put into, attach); on free ground the corner of the item.</summary>
    private bool Locate(Item item, Vector2 pointer, Vector2 corner, out VStashBlock found, out int cx, out int cy, out Item over)
    {
        over = null;
        for (var index = VStash.Blocks.Count - 1; index >= 0; index--)
        {
            var block = VStash.Blocks[index]; // the last ones lie on top (the windows of opened containers)
            if (block == null || !block.Cell(pointer, out var mx, out var my))
            {
                continue;
            }

            block.Cell(corner + new Vector2(VStash.CellSize * 0.5f, -VStash.CellSize * 0.5f), out cx, out cy);
            if (block.Grid != null && mx >= 0 && my >= 0 && mx < block.Grid.GridWidth && my < block.Grid.GridHeight && block.Grid.GetItemAt(new LocationInGrid(mx, my, ItemRotation.Horizontal)) is { } hit && !ReferenceEquals(hit, item))
            {
                over = hit;
                cx = mx;
                cy = my;
            }

            found = block;
            return true;
        }

        found = null;
        cx = cy = 0;
        return false;
    }

    private string _previewKey = "";

    /// <summary>While dragging: a frame on the place the item would go, green when it fits there and red when not.</summary>
    private void Preview(PointerEventData data)
    {
        if (!VStash.Items.TryGetValue(Id, out var item))
        {
            return;
        }

        var rect = (RectTransform)transform;
        var caseUnder = VStash.CaseAt(data.position);
        if (caseUnder != null)
        {
            VStash.ShowCaseFrame(item, caseUnder);
            _previewKey = "case";
            return;
        }

        var corner = RectTransformUtility.WorldToScreenPoint(null, rect.TransformPoint(new Vector3(rect.rect.xMin, rect.rect.yMax, 0f)));
        if (!Locate(item, data.position, corner, out var block, out var cx, out var cy, out var over))
        {
            VStash.HideFrame();
            _previewKey = "";
            return;
        }

        var key = block.GetInstanceID() + "|" + cx + "|" + cy + "|" + Rotated + "|" + (over?.Id ?? "");
        if (key == _previewKey)
        {
            return;
        }

        _previewKey = key;
        VStash.ShowFrame(item, block, cx, cy, Rotated, over);
        rect.SetAsLastSibling();
    }
}

/// <summary>The key ring or the map case in the window: what is dragged onto it is put in.</summary>
public class VStashCase : MonoBehaviour, IPointerClickHandler
{
    public string Kind;

    public void OnPointerClick(PointerEventData data)
    {
        if (data.button == PointerEventData.InputButton.Left && !data.dragging && !VStash.Busy)
        {
            VStash.OpenCase(this, data.position);
        }
    }
}

/// <summary>A key or a map in the key ring or the map case: a click takes it out into the stash.</summary>
public class VStashCaseTile : MonoBehaviour, IPointerClickHandler
{
    public string Kind, Tpl;

    public void OnPointerClick(PointerEventData data)
    {
        if (data.button == PointerEventData.InputButton.Left && !data.dragging && !VStash.Busy)
        {
            VStash.TakeFromCase(Kind, Tpl);
        }
    }
}

/// <summary>The header of the window of an opened container: drag it to move the window.</summary>
public class VStashPanelDrag : MonoBehaviour, IDragHandler, IEndDragHandler
{
    public RectTransform Panel;
    public string Id;

    public void OnDrag(PointerEventData data)
    {
        var canvas = Panel.GetComponentInParent<Canvas>();
        var scale = canvas != null ? Mathf.Max(0.01f, canvas.scaleFactor) : 1f;
        Panel.anchoredPosition += data.delta / scale;
        Panel.SetAsLastSibling();
    }

    public void OnEndDrag(PointerEventData data) => VStash.MovedBox(Id, Panel.anchoredPosition);
}

/// <summary>Turns the ring of the spinner.</summary>
public class VStashSpin : MonoBehaviour
{
    private void Update() => transform.Rotate(0f, 0f, -360f * Time.unscaledDeltaTime);
}

/// <summary>The pulse of a green frame: its edges and its faint fill swell and fade.</summary>
public class VStashShimmer : MonoBehaviour
{
    public List<Image> Edges;
    public Image Glow;

    private void Update()
    {
        var wave = 0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 5f);
        if (Edges != null)
        {
            foreach (var edge in Edges)
            {
                if (edge != null)
                {
                    var color = edge.color;
                    color.a = 0.45f + 0.55f * wave;
                    edge.color = color;
                }
            }
        }

        if (Glow != null)
        {
            var color = Glow.color;
            color.a = 0.05f + 0.22f * wave;
            Glow.color = color;
        }
    }
}
