#if SPT5
using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP.Configuration;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The map of the raid (5.0, no DynamicMaps): a window of its own with the map the player is on, nothing else (the world map with all that is known stays in the MAP tab of the PRO window).
/// Shown: the player (an arrow), the exits of the player, the transits he knows, the hideout and the traders he has met at their doors, the zones of the tracked quests, his loot and POI markers,
/// the bodies (his kills gold while not searched), airdrops and the locked doors he has looked at. Never living bots or other players (licence of the map pictures). The floor follows the height
/// of the player, or is changed with , and . (or the buttons). The key (setting "Maps" / "Raid Map Key", M) opens and closes it, Esc closes it. Only what the player has seen is shown, the rest
/// lies under fog (Fog, setting Map Fog; the map case went away, author 2026-12-14).
/// </summary>
internal static class RaidMap
{
    private const string CanvasName = "PRO raid map";
    private static ConfigEntry<KeyboardShortcut> _key;
    private static bool _wasInRaid;
    private static GameObject _canvas;

    private static ProMaps.Map _map;
    private static RectTransform _view, _grid, _root, _markers, _arrow;
    private static readonly List<(Image Image, int Level, bool Default, string Building)> Floors = new List<(Image, int, bool, string)>();
    private static readonly List<(RectTransform Rect, Vector3 World, Graphic[] Parts)> Marks = new List<(RectTransform, Vector3, Graphic[])>();
    private static TextMeshProUGUI _floorText;
    private static float _rootScale = 1f;
    private static int _level;
    private static string _building; // the building shown from inside (MapBake floors), null = the whole map
    private static bool _auto = true, _fitted, _follow = true;
    private static bool _live; // drawn live (LiveMap) instead of the baked pictures
    private static int? _inside; // live: the floor inside that is shown (height in half metres), null = outside
    private static Vector2 _fittedFor;
    private static int _fitLogged;
    private static bool _changed;
    private static int _logged, _keptLogged;

    private static readonly Color Gold = new Color(1f, 0.84f, 0f);
    private static readonly Color Turquoise = new Color(0.15f, 0.9f, 0.85f);
    private static readonly Color Exit = new Color(0.35f, 0.95f, 0.4f);
    private static readonly Color Orange = new Color(1f, 0.55f, 0.1f);

    /// <summary>The window is shown. Closed, it stays built and hidden for the rest of the raid (author 2026-12-11: keep the map in memory), with its zoom and position.</summary>
    internal static bool IsOpen => _canvas != null && _canvas.activeSelf;

    /// <summary>The hidden window holds a map (not the hint that the plan map is missing).</summary>
    private static bool _built;

    /// <summary>The part of the place whose plan map counts: on Shoreline the sanatorium (the resort building) has a plan map of its own (author 2026-12-11).</summary>
    private static string _area;
    private static float _areaAt;

    /// <summary>The resort of Shoreline (world x and z; the box of its upper floors in the map data), with a little height around it.</summary>
    private static bool InResort(Vector3 world) => world.x > -375f && world.x < -128f && world.z > -178f && world.z < -55f && world.y > -12f && world.y < 25f;

    private static string AreaOf(string key, Player player) => string.Equals(key, "shoreline", StringComparison.OrdinalIgnoreCase) && player != null && InResort(player.Position) ? "sanatorium" : key;

    /// <summary>Called every frame: the key opens and closes the map window in a raid, Esc closes it; it closes by itself when the raid ends or the player dies.</summary>
    internal static void Tick()
    {
        try
        {
            _key ??= Plugin.Instance.Config.Bind("Maps", "Raid Map Key", new KeyboardShortcut(KeyCode.M), "Opens the map of the raid (the place you are on, with your exits, traders, hideout, markers and quest zones) and closes it again. , and . change the floor.");
            BindWalk(); // in the mod settings from the start
            var inRaid = Plugin.IsInRaid();
            if (_wasInRaid && !inRaid)
            {
                Drop();
                ProMaps.ReleaseBig(); // the floor pictures of the raid are let go at its end
            }

            var started = inRaid && !_wasInRaid;
            _wasInRaid = inRaid;
            if (!inRaid)
            {
                return;
            }

            if (started)
            {
                Preload();
            }

            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (IsOpen)
            {
                if (player == null || !player.HealthController.IsAlive || Input.GetKeyDown(KeyCode.Escape) || Il2.Down(_key.Value) && !Typing())
                {
                    Close();
                }

                return;
            }

            if (!Il2.Down(_key.Value) || Typing() || player == null || !player.HealthController.IsAlive || VStash.IsOpen)
            {
                return;
            }

            Open();
        }
        catch (Exception e)
        {
            Plugin.LogError("Raid map key: " + e.Message);
        }
    }

    /// <summary>A text field has the keys (the chat, a search): the key is a letter then.</summary>
    private static bool Typing()
    {
        var selected = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
        return selected != null && (selected.GetComponent<TMP_InputField>() != null || selected.GetComponent<InputField>() != null);
    }

    private static void Open()
    {
        if (_canvas != null && _built)
        {
            // the kept map: shown again as it was left, the markers drawn anew
            QuestMarkers.CheckDone();
            _canvas.SetActive(true);
            _nextMarks = 0f;
            _changed = true;
            Hold(true);
            if (_keptLogged++ < 3)
            {
                Plugin.Log("TEST raid map kept: " + _area + " shown again from memory - ok.");
            }

            return;
        }

        Drop();
        _built = false;
        _canvas = Ui.Canvas(CanvasName, 62);
        var veil = MessagesPanel.Node(_canvas.transform, "veil");
        MessagesPanel.Stretch(veil);
        veil.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0f); // no dark backgrounds: the game is seen around the map (author 2026-12-14: "diesen hintergrund meine ich, weg damit")
        var window = MessagesPanel.Node(_canvas.transform, "window");
        window.anchorMin = Vector2.zero;
        window.anchorMax = Vector2.one;
        window.offsetMin = new Vector2(40f, 30f);
        window.offsetMax = new Vector2(-40f, -30f);
        window.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 0);
        var column = MessagesPanel.Node(window, "column");
        MessagesPanel.Stretch(column);
        MessagesPanel.Vertical(column, 10f, new RectOffset(24, 24, 16, 20));
        Build(column);
        Hold(true);
    }

    /// <summary>Closes the window: a built map is only hidden (kept for the next M), the hint is let go.</summary>
    internal static void Close()
    {
        if (!IsOpen)
        {
            return;
        }

        if (_built)
        {
            _canvas.SetActive(false);
            LiveMap.Save();
        }
        else
        {
            Drop();
        }

        Hold(false);
        Mouse(false);
    }

    /// <summary>New pictures (a map bake): the kept window is let go, the next M builds it with them.</summary>
    internal static void Reset() => Drop();

    /// <summary>Lets the window go for good (raid end, another part of the place).</summary>
    private static void Drop()
    {
        var wasOpen = IsOpen;
        if (_canvas != null)
        {
            UnityEngine.Object.Destroy(_canvas);
            _canvas = null;
        }

        _built = false;
        Forget();
        if (wasOpen)
        {
            Hold(false);
            Mouse(false);
        }
    }

    /// <summary>
    /// The floor pictures of the raid's map are read when the raid comes up (the loading screen still hitches anyway): read on the first M they took
    /// 1 s (five pictures of 4096 px unpacked at once, a hitch of 1384 ms on Customs, author 2026-12-13).
    /// </summary>
    private static void Preload()
    {
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var key = FastTravel.CurrentMap();
            var map = ProMaps.Get(key);
            if (map == null)
            {
                return;
            }

            var n = map.Layers.Count(layer => ProMaps.Texture(layer.Image) != null);
            Plugin.Log("TEST raid map preload: " + n + " floor picture(s) of " + key + " read at the start of the raid in " + watch.ElapsedMilliseconds + " ms - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Raid map preload: " + e.Message);
        }
    }

    /// <summary>
    /// The keys of the game while the map is open: with Raid Map Walk on only shooting, using, throwing, reloading and the wheel are held back, the player walks on
    /// (author 2026-12-14: "kriegen wir es hin, das ich mich trotz geöffneter karte bewegen kann"); off = all keys as before.
    /// </summary>
    private static bool _held, _heldAll;

    private static readonly EFT.InputSystem.ECommand[] Held =
    {
        EFT.InputSystem.ECommand.ToggleShooting, EFT.InputSystem.ECommand.EndShooting, EFT.InputSystem.ECommand.ToggleAlternativeShooting, EFT.InputSystem.ECommand.PressAlternativeShooting,
        EFT.InputSystem.ECommand.EndAlternativeShooting, EFT.InputSystem.ECommand.BeginInteracting, EFT.InputSystem.ECommand.EndInteracting, EFT.InputSystem.ECommand.BeginSpecialInteracting,
        EFT.InputSystem.ECommand.EndSpecialInteracting, EFT.InputSystem.ECommand.ScrollNext, EFT.InputSystem.ECommand.ScrollPrevious, EFT.InputSystem.ECommand.ThrowGrenade,
        EFT.InputSystem.ECommand.PressThrowGrenade, EFT.InputSystem.ECommand.QuickKnifeKick, EFT.InputSystem.ECommand.ToggleInventory, EFT.InputSystem.ECommand.ThrowItem,
        EFT.InputSystem.ECommand.TryHighThrow, EFT.InputSystem.ECommand.TryLowThrow, EFT.InputSystem.ECommand.ReloadWeapon, EFT.InputSystem.ECommand.QuickReloadWeapon,
    };

    private static ConfigEntry<bool> _walk;
    private static int _walkLogged;

    private static void BindWalk() =>
        _walk ??= Plugin.Instance.Config.Bind("Maps", "Raid Map Walk", true, "On = you can walk while the raid map is open (shooting, using, throwing, reloading and the wheel are held back). Off = the open map holds back every key.");

    private static void Hold(bool on)
    {
        BindWalk();
        if (on == _held)
        {
            return;
        }

        _held = on;
        if (on && !_walk.Value)
        {
            _heldAll = true;
            MessagesPanel.LockInput(true);
            return;
        }

        if (!on && _heldAll)
        {
            _heldAll = false;
            MessagesPanel.LockInput(false);
            return;
        }

        try
        {
            var list = new Il2CppSystem.Collections.Generic.List<EFT.InputSystem.ECommand>();
            foreach (var command in Held)
            {
                list.Add(command);
            }

            var commands = list.Cast<Il2CppSystem.Collections.Generic.IEnumerable<EFT.InputSystem.ECommand>>();
            if (on)
            {
                GamePlayerOwner.AddIgnoreInputCommands(commands);
            }
            else
            {
                GamePlayerOwner.RemoveIgnoreInputCommands(commands);
            }

            if (_walkLogged++ < 3)
            {
                Plugin.Log("TEST raid map walk: " + (on ? "the map is open, walking stays, shooting, using and the wheel are held back" : "the map is closed, every key again") + " - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Raid map walk: " + e.Message + " - every key is held back instead.");
            _heldAll = on;
            MessagesPanel.LockInput(on);
        }
    }

    private static void Mouse(bool on)
    {
        try
        {
            EFT.UI.UIEventSystem.Instance.SetTemporaryStatus(EFT.UI.UIEventSystem.EInputEnabler.Notes | EFT.UI.UIEventSystem.EInputEnabler.Console, on);
        }
        catch (Exception e)
        {
            Plugin.Trace("Raid map mouse: " + e.Message);
        }
    }


    private static void Build(RectTransform column)
    {
        Forget();
        QuestMarkers.CheckDone();
        var key = FastTravel.CurrentMap();
        _area = AreaOf(key, Singleton<GameWorld>.Instance?.MainPlayer);
        _areaAt = Time.unscaledTime + 0.5f;
        var resort = _area == "sanatorium";
        var head = MessagesPanel.Node(column, "map head");
        MessagesPanel.Horizontal(head, 10f);
        var title = MessagesPanel.Text(head, (resort ? FastTravel.MapName(key) + " - Sanatorium" : FastTravel.MapName(key)).ToUpperInvariant(), 26f, MessagesPanel.Gold, true);
        title.enableWordWrapping = false;
        _map = ProMaps.Get(key);
        if (_map == null)
        {
            MessagesPanel.Text(column, "There is no map picture of " + FastTravel.MapName(key) + ".", 26f, new Color32(231, 229, 212, 110), false);
            return;
        }

        _live = Plugin.LiveMapOn;
        var several = _live || _map.Levels.Count() > 1;
        _floorText = MessagesPanel.Text(head, "", 18f, MessagesPanel.Ink, false);
        _floorText.enableWordWrapping = false;
        MessagesPanel.Flexible(_floorText.gameObject, 1f, 0f);
        // no buttons: the mouse stays with the game (author 2026-12-14: "mauszeiger sperren, die pfeiltasten bewegen die karte, die maussteuerung oben fällt weg")
        var keys = MessagesPanel.Text(head, "arrows move   + - zoom   " + (several ? ", . floor   " : "") + "Backspace follows you   M closes", 15f, new Color32(231, 229, 212, 150), false);
        keys.enableWordWrapping = false;

        _view = MessagesPanel.Node(column, "raid map");
        MessagesPanel.Flexible(_view.gameObject, 1f, 1f);
        _view.gameObject.AddComponent<RectMask2D>();
        var back = _view.gameObject.AddComponent<Image>();
        back.color = new Color(0f, 0f, 0f, 0f); // still there to take the mouse (drag, wheel)
        _grid = MessagesPanel.Node(_view, "grid");
        MessagesPanel.Stretch(_grid);
        var zoom = _view.gameObject.AddComponent<MapZoom>();
        zoom.Grid = _grid;
        zoom.View = _view;
        zoom.NoDrag = true; // in the raid the mouse is not seen: the map is moved by the arrows only (author 2026-12-14)

        _root = MessagesPanel.Node(_grid, "map root");
        _root.anchorMin = _root.anchorMax = _root.pivot = new Vector2(0.5f, 0.5f);
        _root.sizeDelta = ProMaps.Rotated(_map.Max - _map.Min, _map.Rotation);
        _root.localRotation = Quaternion.Euler(0f, 0f, _map.Rotation);
        var floors = MessagesPanel.Node(_root, "floors");
        if (_live)
        {
            LiveMap.Attach(floors);
        }

        foreach (var layer in _live ? Enumerable.Empty<ProMaps.Layer>() : _map.Layers.OrderBy(l => l.Level))
        {
            var image = ProMaps.AddLayer(floors, _map, layer);
            if (image != null)
            {
                Floors.Add((image, layer.Level, layer.Level == _map.DefaultLevel && layer.Building == null, layer.Building));
            }
        }

        _markers = MessagesPanel.Node(_root, "markers");
        _arrow = Shape(_root, "player", Arrow(), Color.white, 26f, null).Rect;
        _arrow.sizeDelta = new Vector2(17f, 30f); // slim and pointed, the tip red (author 2026-12-13)
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        var holder = player != null ? _map.LayerAt(player.Position) : null;
        _level = holder?.Level ?? _map.DefaultLevel;
        _building = _live ? null : holder?.Building;
        _inside = _live ? LiveMap.PlayerInside : null;
        _auto = true;
        _follow = true;
        _fitted = false;
        _fittedFor = Vector2.zero;
        _view.gameObject.AddComponent<RaidMapLive>();
        ProMarkers.Changed += MarkersChanged;
        KnownDoors.Changed += MarkersChanged;
        QuestMarkers.Changed += MarkersChanged;
        MessagesPanel.Text(column, "wheel or + - zoom, arrows move, M or Esc closes", 13f, new Color32(231, 229, 212, 90), false);
        _built = true;
        Plugin.Log("TEST raid map: " + key + " shown (" + Floors.Count + " floor picture(s), live " + (_live ? "on" : "off") + ") - ok.");
    }

    private static void MarkersChanged() => _nextMarks = 0f;

    /// <summary>The view of a map was destroyed: only when it is the one shown now (a redraw of the window builds the new view before the old one is gone).</summary>
    internal static void Gone(GameObject view)
    {
        if (_view != null && view != null && _view.gameObject.Pointer != view.Pointer)
        {
            return;
        }

        Forget();
    }

    /// <summary>The tab was left or the window closed: nothing is held any more.</summary>
    internal static void Forget()
    {
        ProMarkers.Changed -= MarkersChanged;
        KnownDoors.Changed -= MarkersChanged;
        QuestMarkers.Changed -= MarkersChanged;
        _view = _grid = _root = _markers = _arrow = null;
        Floors.Clear();
        Marks.Clear();
        Made.Clear();
        LiveMap.Detach();
        _floorText = null;
    }

    private static void Step(int by)
    {
        if (_map == null)
        {
            return;
        }

        if (_live)
        {
            // live: outside, then the floors drawn inside near the player, low to high
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            var list = new List<int?> { null };
            if (player != null)
            {
                list.AddRange(LiveMap.FloorsNear(player.Position, 40f).Select(l => (int?)l));
            }

            var now = _inside == null ? 0 : list.Select((l, n) => (l, n)).Where(x => x.l != null).OrderBy(x => Math.Abs(x.l.Value - _inside.Value)).Select(x => x.n).FirstOrDefault();
            _inside = list[Mathf.Clamp(now + by, 0, list.Count - 1)];
            _auto = false;
            _nextLevel = 0f;
            _changed = true;
            return;
        }

        // in a building its own floors, outside the floors of the whole map
        var levels = _building != null ? _map.Layers.Where(l => l.Building == _building).Select(l => l.Level).Distinct().OrderBy(l => l).ToList() : _map.Levels.ToList();
        if (levels.Count == 0)
        {
            return;
        }

        var index = Mathf.Clamp(levels.IndexOf(_level) + by, 0, levels.Count - 1);
        _level = levels[index];
        _auto = false;
        _nextLevel = 0f; // the arrow is dimmed or bright again at once
        _changed = true;
    }

    // ------------------------------------------------------------------ every frame, while the map is shown

    private static float _nextMarks, _nextLevel, _factor = -1f;
    private static bool _arrowOwn = true;

    internal static void Live()
    {
        if (_view == null || _root == null || _map == null)
        {
            return;
        }

        // the map is fitted again whenever the size of the view changes (author 2026-12-11: it stayed tiny; the first frames give the size before the layout is done)
        var size = _view.rect.size;
        if (!_fitted || (size - _fittedFor).sqrMagnitude > 4f)
        {
            if (size.x < 10f || size.y < 10f)
            {
                return; // the layout is not done yet
            }

            _fittedFor = size;

            var turned = ProMaps.Rotated(_map.Max - _map.Min, _map.Rotation);
            _rootScale = Mathf.Min(size.x / Mathf.Max(turned.x, 1f), size.y / Mathf.Max(turned.y, 1f)) * 0.97f;
            _root.localScale = new Vector3(_rootScale, _rootScale, 1f);
            _root.anchoredPosition = -ProMaps.Turn((_map.Min + _map.Max) / 2f, _map.Rotation) * _rootScale;
            _fitted = true;
            _changed = true;
            _nextMarks = 0f;
            Center(true);
            if (_fitLogged++ < 6)
            {
                Plugin.Log("TEST raid map fit: view " + Mathf.RoundToInt(size.x) + " x " + Mathf.RoundToInt(size.y) + ", map scale " + _rootScale.ToString("0.000") + ", zoom " + MapZoom.Factor.ToString("0.00") + ", map height on screen " + Mathf.RoundToInt(ProMaps.Rotated(_map.Max - _map.Min, _map.Rotation).y * _rootScale * MapZoom.Factor) + ".");
            }
        }

        // , and . change the floor (author 2026-12-10); the arrows move the map, + and - zoom it, Backspace centres it and follows the player again (author 2026-12-14)
        if (!Typing())
        {
            if (Input.GetKeyDown(KeyCode.Comma))
            {
                Step(-1);
            }
            else if (Input.GetKeyDown(KeyCode.Period))
            {
                Step(1);
            }

            if (Input.GetKeyDown(KeyCode.Backspace))
            {
                _auto = true;
                _follow = true;
                _changed = true;
            }

            Keys();
        }

        if (_follow)
        {
            Center(false); // the player stays in the middle, the zoom is the one chosen (author 2026-12-14: "autozoom aus aber auf den spieler zentrieren")
        }

        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player != null)
        {
            var at = player.Position;
            _arrow.anchoredPosition = new Vector2(at.x, at.z);
            var yaw = Camera.main != null ? Camera.main.transform.eulerAngles.y : player.Transform.rotation.eulerAngles.y;
            _arrow.localRotation = Quaternion.Euler(0f, 0f, 180f - yaw); // the triangle points down; the map turns with its root
            if (Time.unscaledTime >= _nextLevel)
            {
                _nextLevel = Time.unscaledTime + 0.5f;
                if (_live)
                {
                    var now = LiveMap.PlayerInside;
                    if (_auto && now != _inside)
                    {
                            _inside = now;
                        _changed = true;
                    }

                    var mine = now == null ? _inside == null : _inside != null && Math.Abs(_inside.Value - now.Value) <= 3;
                    var liveImage = _arrow.GetComponent<Image>();
                    if (liveImage != null)
                    {
                        liveImage.color = mine ? Color.white : new Color(1f, 1f, 1f, 0.25f);
                    }

                    goto Drawn;
                }

                var holder = _map.LayerAt(at);
                var level = holder?.Level ?? _map.DefaultLevel;
                var building = holder?.Building;
                if (_auto && (level != _level || building != _building))
                {
                    if (building != _building)
                    {
                        Plugin.Log("TEST raid map: the player is " + (building != null ? "in building " + building + " (" + holder.Name + "), only it is shown from inside" : "outside, the whole map is shown") + " - ok.");
                    }

                    _level = level;
                    _building = building;
                    _changed = true;
                }

                // on a floor the player is not on, his arrow is dimmed (author 2026-12-11: so you see which floor you are really on)
                var own = level == _level && building == _building;
                var arrowImage = _arrow.GetComponent<Image>();
                if (arrowImage != null)
                {
                    arrowImage.color = own ? Color.white : new Color(1f, 1f, 1f, 0.25f); // the colours are in the picture (green, red tip)
                }

                var arrowOutline = _arrow.GetComponent<Outline>();
                if (arrowOutline != null)
                {
                    arrowOutline.effectColor = new Color(0f, 0f, 0f, own ? 0.9f : 0.2f);
                }

                if (own != _arrowOwn)
                {
                    _arrowOwn = own;
                    Plugin.Log("TEST raid map: the player is on floor " + level + ", floor " + _level + " is shown - the arrow is " + (own ? "bright" : "dimmed") + " - ok.");
                }
            }
        }

        Drawn:

        if (_changed)
        {
            _changed = false;
            ShowFloor();
            _nextMarks = 0f;
        }

        if (Time.unscaledTime >= _nextMarks)
        {
            _nextMarks = Time.unscaledTime + 2f; // bodies and markers of the raid change while the map is open; drawn anew every 2 s (only while it is shown)
            DrawMarks();
        }

        // markers and the arrow keep their size on the screen, whatever the zoom
        var factor = _rootScale * MapZoom.Factor;
        if (!Mathf.Approximately(factor, _factor))
        {
            _factor = factor;
            var inverse = 1f / Mathf.Max(factor, 0.0001f);
            _arrow.localScale = new Vector3(inverse, inverse, 1f);
            foreach (var (rect, _, _) in Marks)
            {
                if (rect != null)
                {
                    rect.localScale = new Vector3(inverse, inverse, 1f);
                }
            }
        }
    }

    /// <summary>The chosen floor on top, the floors below it darker (half per floor), the ones above hidden; the main floor stays as a faint outline when it is above (like DynamicMaps).</summary>
    private static void ShowFloor()
    {
        if (_live)
        {
            LiveMap.ShowInside(_inside);
            _nextMarks = 0f; // the markers of the floor shown are drawn full, the others faint
            if (_floorText != null)
            {
                _floorText.text = "   " + (_inside == null ? "Outside" : "Inside, the floor at " + (_inside.Value * 0.5f).ToString("0.0") + " m") + (_auto ? "  (follows you)" : "");
            }

            return;
        }

        foreach (var (image, level, main, building) in Floors)
        {
            if (image == null)
            {
                continue;
            }

            if (building != null || _building != null)
            {
                // the floors of one building (author 2026-12-14: in a building the map shows only that building from inside): its chosen floor on top, its lower ones darker,
                // the whole map faint around it; outside on another floor than the ground the chosen floor of every building
                bool shown;
                float c;
                if (_building != null)
                {
                    shown = building == _building ? level <= _level : main;
                    c = building == _building ? Mathf.Pow(0.5f, _level - level) : 0.3f;
                }
                else
                {
                    shown = level == _level && _level != _map.DefaultLevel;
                    c = 1f;
                }

                image.gameObject.SetActive(shown);
                image.color = new Color(c, c, c, building == null ? 0.6f : 1f);
                if (shown && building != null)
                {
                    image.transform.SetAsLastSibling(); // over the faint whole map, also a cellar or tunnel under the ground (the floors come in their order)
                }

                continue;
            }

            if (level <= _level)
            {
                var c = Mathf.Pow(0.5f, _level - level);
                image.gameObject.SetActive(true);
                image.color = new Color(c, c, c, 1f);
            }
            else
            {
                image.gameObject.SetActive(main);
                image.color = new Color(1f, 1f, 1f, 0.1f);
            }
        }

        if (_floorText != null)
        {
            var name = _map.Layers.FirstOrDefault(l => l.Level == _level)?.Name?.Replace('_', ' ') ?? _level.ToString();
            if (_building != null)
            {
                name = "Building " + _building.TrimStart('b') + " - " + (_map.Layers.FirstOrDefault(l => l.Building == _building && l.Level == _level)?.Name ?? name);
            }

            _floorText.text = "   " + name + (_auto ? "  (follows you)" : "");
        }
    }

    /// <summary>The arrows move the zoomed map (a screen height a second), + and - zoom it around the middle of the view.</summary>
    private static void Keys()
    {
        if (_grid == null || _view == null)
        {
            return;
        }

        var size = _view.rect.size;
        var scale = _grid.localScale.x;
        var zoom = (Input.GetKey(KeyCode.Equals) || Input.GetKey(KeyCode.Plus) || Input.GetKey(KeyCode.KeypadPlus) ? 1 : 0) - (Input.GetKey(KeyCode.Minus) || Input.GetKey(KeyCode.KeypadMinus) ? 1 : 0);
        if (zoom != 0)
        {
            var next = Mathf.Clamp(scale * Mathf.Pow(2f, zoom * Time.unscaledDeltaTime * 1.5f), 1f, 24f);
            _grid.anchoredPosition *= next / scale; // the middle of the view stays
            _grid.localScale = new Vector3(next, next, 1f);
            MapZoom.Factor = next;
            scale = next;
        }

        var move = new Vector2((Input.GetKey(KeyCode.RightArrow) ? 1 : 0) - (Input.GetKey(KeyCode.LeftArrow) ? 1 : 0), (Input.GetKey(KeyCode.UpArrow) ? 1 : 0) - (Input.GetKey(KeyCode.DownArrow) ? 1 : 0));
        if (move == Vector2.zero && zoom == 0)
        {
            return;
        }

        if (move != Vector2.zero)
        {
            _follow = false; // moved by hand the map stays there until Backspace
        }

        _grid.anchoredPosition -= move * size.y * Time.unscaledDeltaTime; // right shows what lies to the right
        var limit = new Vector2(size.x * (scale - 1f) / 2f, size.y * (scale - 1f) / 2f);
        var pos = _grid.anchoredPosition;
        _grid.anchoredPosition = new Vector2(Mathf.Clamp(pos.x, -limit.x, limit.x), Mathf.Clamp(pos.y, -limit.y, limit.y));
    }

    /// <summary>The zoom at which the map is as high as the view (author 2026-12-10); a map that is higher than wide is that already at 1.</summary>
    private static float FitZoom()
    {
        var turned = ProMaps.Rotated(_map.Max - _map.Min, _map.Rotation);
        return Mathf.Max(1f, _view.rect.size.y / Mathf.Max(turned.y * _rootScale, 1f));
    }

    /// <summary>The player in the middle as far as the map allows; <paramref name="fit"/> (only when the map is fitted to the view) also sets the zoom: the map as high as the view.</summary>
    private static void Center(bool fit)
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (_grid == null || _view == null || player == null || !_fitted)
        {
            return;
        }

        var zoom = fit ? FitZoom() : _grid.localScale.x;
        if (fit && _area == "sanatorium")
        {
            zoom = Mathf.Clamp(_view.rect.size.y / Mathf.Max(123f * _rootScale, 1f), zoom, 24f); // the sanatorium (123 m deep) fills the view
        }
        var at = player.Position;
        var spot = new Vector2(at.x, at.z);
        if (fit && _live && _inside != null)
        {
            zoom = Mathf.Clamp(_view.rect.size.y / Mathf.Max(70f * _rootScale, 1f), zoom, 24f); // inside: about 70 m around the player fill the view
        }

        if (fit && _building != null)
        {
            // in a building the map goes close to it (author 2026-12-14: "wenn ich in ein gebäude gehe, das er dann die karte dort ranzoomt"): the building fills most of the view
            var parts = _map.Layers.Where(l => l.Building == _building).ToList();
            if (parts.Count > 0)
            {
                var low = new Vector2(parts.Min(l => l.Min.x), parts.Min(l => l.Min.y));
                var high = new Vector2(parts.Max(l => l.Max.x), parts.Max(l => l.Max.y));
                var turned = ProMaps.Rotated(high - low, _map.Rotation);
                var view = _view.rect.size;
                zoom = Mathf.Clamp(Mathf.Min(view.x / Mathf.Max(turned.x * _rootScale, 1f), view.y / Mathf.Max(turned.y * _rootScale, 1f)) * 0.8f, zoom, 24f);
                spot = (low + high) / 2f;
            }
        }

        var p = _root.anchoredPosition + ProMaps.Turn(spot * _rootScale, _map.Rotation);
        _grid.localScale = new Vector3(zoom, zoom, 1f);
        MapZoom.Factor = zoom;
        var size = _view.rect.size;
        var limit = new Vector2(size.x * (zoom - 1f) / 2f, size.y * (zoom - 1f) / 2f);
        var pos = -p * zoom;
        _grid.anchoredPosition = new Vector2(Mathf.Clamp(pos.x, -limit.x, limit.x), Mathf.Clamp(pos.y, -limit.y, limit.y));
    }

    // ------------------------------------------------------------------ the markers

    private static Sprite _triangle, _square, _arrowSprite;

    /// <summary>The player arrow: a slim arrowhead pointing down (as the triangle, the rotation counts on it) with a notch at its back, green with a red tip.</summary>
    private static Sprite Arrow()
    {
        if (_arrowSprite == null)
        {
            const int w = 48, h = 84;
            var t = new Texture2D(w, h, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
            var green = new Color(0.3f, 1f, 0.45f, 1f);
            var red = new Color(1f, 0.15f, 0.12f, 1f);
            for (var y = 0; y < h; y++)
            {
                for (var x = 0; x < w; x++)
                {
                    // the tip at the bottom (y 0), the wings at the top corners, the back notched to 70 % in the middle
                    var dx = Math.Abs(x + 0.5f - w / 2f) / (w / 2f);
                    var fy = (y + 0.5f) / h;
                    var side = fy - dx;                         // > 0 inside the sides
                    var back = 1f - 0.3f * (1f - dx) - fy;      // > 0 below the notched back
                    var edge = Math.Min(side * h, back * h);    // distance to the border in pixels (about)
                    var alpha = Mathf.Clamp01(edge / 1.5f + 0.5f);
                    var c = fy < 0.32f ? red : green;
                    t.SetPixel(x, y, new Color(c.r, c.g, c.b, alpha));
                }
            }

            t.Apply();
            _arrowSprite = Sprite.Create(t, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 1f);
        }

        return _arrowSprite;
    }

    private static Sprite Triangle()
    {
        if (_triangle == null)
        {
            var t = QuestMarkers.Triangle;
            _triangle = Sprite.Create(t, new Rect(0f, 0f, t.width, t.height), new Vector2(0.5f, 0.5f), 1f);
        }

        return _triangle;
    }

    private static Sprite Square()
    {
        if (_square == null)
        {
            var t = new Texture2D(4, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            for (var y = 0; y < 4; y++)
            {
                for (var x = 0; x < 4; x++)
                {
                    t.SetPixel(x, y, Color.white);
                }
            }

            t.Apply();
            _square = Sprite.Create(t, new Rect(0f, 0f, 4f, 4f), new Vector2(0.5f, 0.5f), 1f);
        }

        return _square;
    }

    /// <summary>A shape (and a label under it) at a place of the map root; sizes in pixels of the screen (the node is scaled back by the zoom).</summary>
    private static (RectTransform Rect, Graphic[] Parts) Shape(RectTransform parent, string name, Sprite sprite, Color color, float pixels, string label)
    {
        var node = MessagesPanel.Node(parent, name);
        node.anchorMin = node.anchorMax = node.pivot = new Vector2(0.5f, 0.5f);
        node.sizeDelta = new Vector2(pixels, pixels);
        var image = node.gameObject.AddComponent<Image>();
        image.sprite = sprite;
        image.color = color;
        image.raycastTarget = false;
        var outline = node.gameObject.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
        outline.effectDistance = new Vector2(1.5f, 1.5f);
        if (string.IsNullOrEmpty(label))
        {
            return (node, new Graphic[] { image });
        }

        var text = MessagesPanel.Text(node, label, 13f, color, true);
        text.alignment = TextAlignmentOptions.Top;
        text.enableWordWrapping = false;
        text.outlineWidth = 0.25f;
        text.outlineColor = new Color32(0, 0, 0, 255);
        var rect = text.rectTransform;
        rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0f);
        rect.pivot = new Vector2(0.5f, 1f);
        rect.sizeDelta = new Vector2(320f, 24f);
        rect.anchoredPosition = new Vector2(0f, -2f);
        return (node, new Graphic[] { image, text });
    }

    /// <summary>Quest places and items closer than this (metres) are one marker.</summary>
    private const float SameSpot = 6f;

    /// <summary>
    /// Live: whether a marker (a door, a key, a quest place) is on the floor shown (author 2026-12-14: "er beachtet aktuell die höhendaten nicht, so das mir die darunter liegenden nicht
    /// gedimmt gezeigt werden"): inside the floor of the plan, outside the height of the player; a marker more than about a floor lower or higher is drawn faint.
    /// </summary>
    private static bool OnShownFloor(Vector3 world)
    {
        float floor;
        if (_inside != null)
        {
            floor = _inside.Value * 0.5f;
        }
        else
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null)
            {
                return true;
            }

            floor = player.Position.y;
        }

        var above = world.y - floor;
        return above >= -1.2f && above <= 2.6f;
    }

    /// <summary>
    /// What the markers are now (place, look, text, faint); they are made anew only when this changed (author 2026-12-14: "wenn die karte läuft drüber laggt es": every 2 s all markers
    /// with their texts were destroyed and made again).
    /// </summary>
    private static readonly List<(Vector3 World, Sprite Sprite, Color Color, float Pixels, string Label, bool Faint)> MarkSpecs = new List<(Vector3, Sprite, Color, float, string, bool)>();
    private static readonly List<(Vector3 World, Sprite Sprite, Color Color, float Pixels, string Label, bool Faint)> Made = new List<(Vector3, Sprite, Color, float, string, bool)>();

    private static void Mark(Vector3 world, Sprite sprite, Color color, float pixels, string label)
    {
        MarkSpecs.Add((world, sprite, color, pixels, label, _live ? !OnShownFloor(world) : _map.LevelAt(world) != _level));
    }

    private static bool SameMarks()
    {
        if (MarkSpecs.Count != Made.Count || Marks.Count != Made.Count || Marks.Any(m => m.Rect == null))
        {
            return false;
        }

        for (var i = 0; i < MarkSpecs.Count; i++)
        {
            var (a, b) = (MarkSpecs[i], Made[i]);
            if ((a.World - b.World).sqrMagnitude > 0.01f || a.Sprite != b.Sprite || a.Color != b.Color || a.Pixels != b.Pixels || a.Label != b.Label || a.Faint != b.Faint)
            {
                return false;
            }
        }

        return true;
    }

    private static void MakeMarks()
    {
        if (SameMarks())
        {
            return;
        }

        foreach (var (rect, _, _) in Marks)
        {
            if (rect != null)
            {
                UnityEngine.Object.Destroy(rect.gameObject);
            }
        }

        Marks.Clear();
        Made.Clear();
        foreach (var spec in MarkSpecs)
        {
            MakeMark(spec.World, spec.Sprite, spec.Color, spec.Pixels, spec.Label, spec.Faint);
            Made.Add(spec);
        }

        _factor = -1f; // the new ones get their size
    }

    private static void MakeMark(Vector3 world, Sprite sprite, Color color, float pixels, string label, bool faint)
    {
        var (rect, parts) = Shape(_markers, label ?? "mark", sprite, color, pixels, label);
        rect.anchoredPosition = new Vector2(world.x, world.z);
        rect.localRotation = Quaternion.Euler(0f, 0f, -_map.Rotation); // upright on the screen
        if (faint)
        {
            foreach (var part in parts)
            {
                part.color = new Color(part.color.r, part.color.g, part.color.b, part.color.a * 0.4f); // on another floor
            }
        }

        Marks.Add((rect, world, parts));
    }

    private static void DrawMarks()
    {
        MarkSpecs.Clear();
        var counts = new Dictionary<string, int>();
        void Count(string what) => counts[what] = counts.TryGetValue(what, out var n) ? n + 1 : 1;
        var dot = WorldMapMaps.DotSprite();
        var world = Singleton<GameWorld>.Instance;
        var player = world?.MainPlayer;
        if (player == null)
        {
            return;
        }

        // the exits of the player (the trader points and the hideout point of the mod are drawn at their doors below)
        Try("exits", () =>
        {
            foreach (var point in world.ExfiltrationController?.EligiblePoints(player.Profile) ?? new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<EFT.Interactive.ExfiltrationPoint>(0))
            {
                if (point == null || ZoneService.IsHideoutPoint(point) || ZoneLookup.TryGetTraderExfil(point.Settings, out var traders) && traders != null)
                {
                    continue;
                }

                var status = point.Status.ToString();
                if (status == "NotPresent" || status == "Hidden")
                {
                    continue;
                }

                var open = status == "RegularMode" || status == "Countdown" || status == "Pending";
                Mark(point.transform.position, Square(), open ? Exit : Color.yellow, 13f, point.Settings.Name.Localized() + (open ? "" : " (needs something)"));
                Count("exit");
            }
        });

        // the hideout and the traders at their doors: the hideout always, the traders you have met (setting Only Met Traders)
        Try("doors of the mod", () =>
        {
            foreach (var door in DoorInteraction.DoorsOnMap())
            {
                if (door.Entries.Contains(DoorBinds.Hideout))
                {
                    Mark(door.Spot, Square(), Gold, 15f, "Hideout");
                    Count("hideout");
                }

                var traders = door.Entries.Where(e => e != DoorBinds.Hideout && (!Plugin.OnlyMetTraders || Discovery.KnowsTrader(e))).Select(DoorInteraction.EntryName).ToList();
                if (traders.Count > 0)
                {
                    Mark(door.Spot, Square(), Color.cyan, 13f, string.Join(", ", traders));
                    Count("trader");
                }
            }
        });

        // the V-Ex points you have found (author 2026-12-13)
        Try("vex points", () =>
        {
            var here = FastTravel.CurrentMap();
            foreach (var point in VexPoints.Points.Where(p => Discovery.KnowsVex(here, p.Key)))
            {
                Mark(point.At, Square(), Color.magenta, 13f, "V-Ex " + point.Title + " (travel, delivery)");
                Count("vex");
            }
        });

        // the transits: the ways of PRO that start here, and the transits of the map data, only the ways you know (setting Only Used Transits On Map)
        Try("transits", () =>
        {
            var here = FastTravel.CurrentMap();
            var drawn = new List<(string To, Vector2 At)>();
            foreach (var point in FastTravel.ServerPoints.Where(p => string.Equals(p.From, here, StringComparison.OrdinalIgnoreCase)))
            {
                if (Plugin.OnlyUsedTransits && !Discovery.KnowsLink(point.From, point.To))
                {
                    continue;
                }

                Mark(point.Position, dot, Orange, 13f, "Transit to " + FastTravel.MapName(point.To));
                drawn.Add((point.To, new Vector2(point.Position.x, point.Position.z)));
                Count("transit");
            }

            foreach (var marker in _map.Markers.Where(m => m.Category == "Transit"))
            {
                var to = TransitTarget(marker.Text);
                if (to == null || Plugin.OnlyUsedTransits && !Discovery.KnowsLink(here, to) || drawn.Any(d => string.Equals(d.To, to, StringComparison.OrdinalIgnoreCase)))
                {
                    continue; // not known, or PRO has its own point of this way (it may have been moved)
                }

                Mark(marker.World, dot, Orange, 13f, marker.Text);
                Count("transit");
            }
        });

        // the zones of the tracked quests in progress and the items lying here that a quest wants found or that start one (author 2026-12-12);
        // what lies at the same spot (a zone to visit and to place in, an item in that zone) is one marker with all of it in its label (author 2026-12-13)
        Try("quest zones", () =>
        {
            var spots = new List<(Vector3 At, string Quest, string What)>();
            foreach (var (middle, kind, quest) in QuestMarkers.MapZones())
            {
                var hidden = quest != null && quest.StartsWith("Hidden quest -", StringComparison.Ordinal); // a hidden quest says its kind itself ("... 3/10 kills")
                spots.Add((middle, QuestOverview.Readable(quest), hidden ? null : kind));
                Count("quest");
            }

            if (QuestMarkers.Starters.Count > 0 || QuestMarkers.Finds.Count > 0)
            {
                foreach (var (at, name, find) in StarterItems())
                {
                    spots.Add((at, find ? "Quest" : "Starts a quest", (find ? "find " : "") + name));
                    Count(find ? "quest find" : "quest start");
                }
            }

            var groups = new List<List<(Vector3 At, string Quest, string What)>>();
            foreach (var spot in spots)
            {
                var near = groups.FirstOrDefault(g => g.Any(o => Vector3.Distance(o.At, spot.At) < SameSpot));
                if (near != null)
                {
                    near.Add(spot);
                }
                else
                {
                    groups.Add(new List<(Vector3, string, string)> { spot });
                }
            }

            var merged = 0;
            foreach (var group in groups)
            {
                var middle = group.Aggregate(Vector3.zero, (sum, o) => sum + o.At) / group.Count;
                // one line per quest: "Shipment Tracking (visit, place)"; a found item of no named quest: "Quest - find <item>"
                var label = string.Join(" / ", group.GroupBy(o => o.Quest).Select(q =>
                {
                    var whats = q.Select(o => o.What).Where(w => !string.IsNullOrEmpty(w)).Distinct().ToList();
                    return q.Key == "Quest" || q.Key == "Starts a quest" ? q.Key + " - " + string.Join(", ", whats) : q.Key + (whats.Count > 0 ? " (" + string.Join(", ", whats) + ")" : "");
                }));
                Mark(middle, Triangle(), Turquoise, 16f, label);
                merged += group.Count - 1;
            }

            if (merged > 0)
            {
                Plugin.Log("TEST raid map: " + spots.Count + " quest place(s) and item(s), " + merged + " at the same spot joined into " + groups.Count + " marker(s) - ok.");
            }
        });

        // the locked doors you have looked at: red without the key, green with it (on you or in the key ring)
        Try("locked doors", () =>
        {
            var owned = OwnedKeys(player);
            if (!Plugin.HideUnknownDoors)
            {
                // setting off: every locked door of the map data
                foreach (var door in _map.Markers.Where(m => m.Category == "LockedDoor" && !string.IsNullOrEmpty(m.Item)))
                {
                    var with = owned.Contains(door.Item);
                    Mark(door.World, Square(), with ? Color.green : Color.red, 9f, "Door - " + KeyName(door.Item));
                    Count("door");
                }

                return;
            }

            foreach (var (key, looked) in KnownDoors.Of(FastTravel.CurrentMap()))
            {
                // the door of the map data nearest to the one looked at (within 6 m) gives the place and the height
                var near = _map.Markers.Where(m => m.Category == "LockedDoor" && m.Item == key).OrderBy(m => (m.Map.x - looked.x) * (m.Map.x - looked.x) + (m.Map.y - looked.z) * (m.Map.y - looked.z)).FirstOrDefault();
                var at = near != null && (near.Map.x - looked.x) * (near.Map.x - looked.x) + (near.Map.y - looked.z) * (near.Map.y - looked.z) <= 36f ? near.World : looked;
                var has = owned.Contains(key);
                Mark(at, Square(), has ? Color.green : Color.red, 9f, "Door - " + KeyName(key));
                Count("door");
            }
        });

        // the bodies: your kills gold while not searched (red after), a Loot marker at a body makes it gold; bodies of others only when touched (setting Map Hides Stranger Bodies)
        Try("bodies", () =>
        {
            var lootMarkers = ProMarkers.User.Where(m => m.IsLoot).ToList();
            var corpses = UnityEngine.Object.FindObjectsOfType<EFT.Interactive.Corpse>().Where(c => c != null && !string.IsNullOrEmpty(c.PlayerProfileID)).ToList();
            var own = corpses.Where(c => Kills.Mine.Contains(c.PlayerProfileID)).ToList();
            var ownAt = own.Select(c => c.transform.position).ToList();
            var touched = corpses.Where(c => SeenStore.Has("body:" + c.PlayerProfileID)).Select(c => c.transform.position).ToList();
            var grey = new Color(0.55f, 0.55f, 0.55f);
            foreach (var body in own)
            {
                var at = body.transform.position;
                var marked = lootMarkers.Any(m => Vector3.Distance(m.Position, at) <= ProMarkers.BodyReach);
                var done = SeenStore.Has("body:" + body.PlayerProfileID);
                Mark(at, dot, marked || !done ? Gold : Color.red, 11f, null);
                Count("own body");
            }

            foreach (var at in touched.Where(p => !ownAt.Any(o => Vector3.Distance(o, p) <= ProMarkers.BodyReach) && !ProMarkers.Bodies.Any(b => Vector3.Distance(b.Position, p) <= ProMarkers.BodyReach)))
            {
                Mark(at, dot, grey, 9f, null);
                Count("searched body");
            }

            foreach (var (at, mine) in ProMarkers.Bodies)
            {
                if (ownAt.Any(o => Vector3.Distance(o, at) <= ProMarkers.BodyReach))
                {
                    continue;
                }

                var looted = lootMarkers.Any(m => Vector3.Distance(m.Position, at) <= ProMarkers.BodyReach);
                var searched = touched.Any(p => Vector3.Distance(p, at) <= ProMarkers.BodyReach);
                if (Plugin.HideStrangerBodies && !mine && !looted && !searched)
                {
                    continue;
                }

                Mark(at, dot, looted ? Gold : mine ? (searched ? Color.red : Gold) : searched ? grey : Color.white, 10f, null);
                Count("kept body");
            }
        });

        // your loot and POI markers, airdrops
        Try("markers", () =>
        {
            foreach (var marker in ProMarkers.User)
            {
                if (marker.IsLoot && ProMarkers.Bodies.Any(b => Vector3.Distance(b.Position, marker.Position) <= ProMarkers.BodyReach))
                {
                    continue; // drawn as the gold body
                }

                Mark(marker.Position, dot, marker.IsLoot ? Color.cyan : Color.yellow, 10f, null);
                Count(marker.IsLoot ? "loot" : "poi");
            }

            foreach (var crate in Airdrops.Landed)
            {
                Mark(crate, Square(), Color.white, 12f, "Airdrop");
                Count("airdrop");
            }
        });

        MakeMarks();

        // the player stays on top
        _arrow?.SetAsLastSibling();
        if (_logged++ < 3)
        {
            Plugin.Log("TEST raid map markers: " + (counts.Count == 0 ? "none" : string.Join(", ", counts.Select(c => c.Value + " " + c.Key))) + " on floor " + _level + " - ok.");
        }
    }

    private static readonly List<(EFT.Interactive.LootItem Loot, string Name)> Starters = new List<(EFT.Interactive.LootItem, string)>();

    private static bool Wanted(string tpl) => QuestMarkers.Starters.Contains(tpl) || QuestMarkers.Finds.Contains(tpl);
    private static string _startersKey;
    private static readonly Dictionary<int, bool> StarterShown = new Dictionary<int, bool>();
    private static float _startersAt = -999f;

    /// <summary>
    /// The loose items of the raid that start a quest not started yet (author 2026-12-12). Looking through every loose item of the scene took about 250 ms (the map stuttered every 2 s while it
    /// was open), so it is done again only when the wanted items or the map change, or after a minute; in between the found items are only checked (taken away, picked up).
    /// </summary>
    private static List<(Vector3 At, string Name, bool Find)> StarterItems()
    {
        var key = FastTravel.CurrentMap() + "|" + string.Join(",", QuestMarkers.Starters.OrderBy(t => t)) + "|" + string.Join(",", QuestMarkers.Finds.OrderBy(t => t));
        if (key != _startersKey) // the quest items lie from the start of the raid: the scene is looked through again only when the map or the wanted items change (author 2026-12-14: every minute it held the map)
        {
            _startersKey = key;
            _startersAt = Time.unscaledTime;
            Starters.Clear();
            StarterShown.Clear();
            // also the hidden ones (author 2026-12-13: the shipment lists of Shipment Tracking lay in the office but were not found): a quest item can wait inactive in the scene
            var all = UnityEngine.Object.FindObjectsOfType<EFT.Interactive.LootItem>(true);
            var questLoose = new List<string>();
            foreach (var loot in all)
            {
                var item = loot?.Item;
                if (item == null || loot is EFT.Interactive.Corpse)
                {
                    continue;
                }

                if (item.QuestItem)
                {
                    questLoose.Add(item.TemplateId + (loot.gameObject.activeInHierarchy ? "" : " (hidden)") + " at " + loot.transform.position.ToString("F0"));
                }

                if (!Wanted(item.TemplateId.ToString()))
                {
                    continue;
                }

                string name;
                try
                {
                    name = EFT.LocalizationExtensions.Localized(item.Name);
                }
                catch (Exception)
                {
                    name = item.TemplateId.ToString();
                }

                Starters.Add((loot, name));
                StarterShown[loot.GetInstanceID()] = loot.gameObject.activeInHierarchy;
            }

            Plugin.Log("TEST raid map: " + Starters.Count + " item(s) lying here that start a quest or a running quest wants found (" + QuestMarkers.Starters.Count + " start, " + QuestMarkers.Finds.Count + " find wanted), looked for once - ok.");
            Plugin.Log("TEST raid map: " + all.Length + " loose item(s) in the scene, quest items among them: " + (questLoose.Count == 0 ? "none" : string.Join("; ", questLoose)) + "; wanted to find: " + string.Join(", ", QuestMarkers.Finds) + ".");
        }

        var list = new List<(Vector3, string, bool)>();
        foreach (var (loot, name) in Starters)
        {
            try
            {
                var tpl = loot?.Item?.TemplateId.ToString();
                // a hidden one stays marked while it is hidden; one that was seen and is gone now (picked up) is not
                var shown = loot != null && loot.gameObject != null && (loot.gameObject.activeInHierarchy || !(StarterShown.TryGetValue(loot.GetInstanceID(), out var was) && was));
                if (shown && tpl != null && Wanted(tpl))
                {
                    list.Add((loot.transform.position, name, QuestMarkers.Finds.Contains(tpl)));
                }
            }
            catch (Exception)
            {
                // taken away meanwhile
            }
        }

        return list;
    }

    private static void Try(string what, Action draw)
    {
        try
        {
            draw();
        }
        catch (Exception e)
        {
            Plugin.Trace("Raid map " + what + ": " + e.Message);
        }
    }

    /// <summary>The map a transit marker of the map data leads to, from its text ("Transit to The Lab").</summary>
    private static string TransitTarget(string text)
    {
        var name = (text ?? "").Trim();
        if (name.StartsWith("Transit to ", StringComparison.OrdinalIgnoreCase))
        {
            name = name.Substring("Transit to ".Length).Trim();
        }

        if (name.Equals("The Lab", StringComparison.OrdinalIgnoreCase))
        {
            return "laboratory";
        }

        return FastTravel.MapKeys().FirstOrDefault(k => string.Equals(FastTravel.MapName(k), name, StringComparison.OrdinalIgnoreCase) || string.Equals(k, name, StringComparison.OrdinalIgnoreCase));
    }

    private static HashSet<string> OwnedKeys(Player player)
    {
        var owned = new HashSet<string>(Keyring.Tpls());
        try
        {
            foreach (var item in player.Profile.Inventory.Equipment.GetAllItems())
            {
                owned.Add(item.StringTemplateId);
            }
        }
        catch (Exception)
        {
            // the ring alone
        }

        return owned;
    }

    private static readonly Dictionary<string, string> KeyNames = new Dictionary<string, string>();

    private static string KeyName(string key)
    {
        if (KeyNames.TryGetValue(key, out var name))
        {
            return name;
        }

        try
        {
            name = (key + " ShortName").Localized();
        }
        catch (Exception)
        {
            name = "key";
        }

        return KeyNames[key] = name;
    }
}

/// <summary>Runs the raid map while it is shown (its view carries it, so it ends with the view).</summary>
internal sealed class RaidMapLive : MonoBehaviour
{
    public RaidMapLive(IntPtr pointer) : base(pointer)
    {
    }

    private void LateUpdate()
    {
        try
        {
            RaidMap.Live();
        }
        catch (Exception e)
        {
            Plugin.Trace("Raid map: " + e.Message);
        }
    }

    private void OnDestroy() => RaidMap.Gone(gameObject);
}
#endif
