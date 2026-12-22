using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using EFT.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The world map (TODO 7, author 2026-11-26, notes/PLAN-Weltkarte.md; first version as a test, a button next to the PROFESSIONAL button): all maps on one screen, in the grid of the map menu
/// (<see cref="FastTravel.Layout"/>), drawn with the maps of DynamicMaps, by our rules (not known: an empty dashed tile; named but not visited: dark; visited: the map), with the transit points
/// that join the maps and the lines between the tiles.
/// </summary>
internal static class WorldMap
{
    private static GameObject _panel;
    private static readonly Color Green = new Color32(129, 199, 132, 255), Red = new Color32(229, 115, 115, 255), Gold = new Color32(197, 160, 72, 255);

    internal static bool Visible => _panel != null && _panel.activeSelf;

    /// <summary>The transit editor is shown.</summary>
    internal static bool EditorOpen => Visible && _panelDebug;

    /// <summary>The V-Ex dots of each map of the last build: the transit editor lays them over its own dots.</summary>
    private static readonly Dictionary<string, List<Image>> VexDots = new Dictionary<string, List<Image>>(StringComparer.OrdinalIgnoreCase);

    internal static void Remove()
    {
        if (_panel != null)
        {
            UnityEngine.Object.Destroy(_panel);
        }

        _panel = null;
        _host = null;
        ModHelp.Close();
    }

    /// <summary>The map is thrown away and made again in the same place: the window of the PRO tab (the host) stays (without it the new map had no place and DEBUG TRANSITS did not open there).</summary>
    private static void RemoveKeepHost()
    {
        var host = _host;
        Remove();
        _host = host;
    }

    internal static void Close()
    {
        if (_panel != null)
        {
            _panel.SetActive(false);
        }
    }

    private static bool _travel, _panelTravel, _building, _debug, _panelDebug;
    private static string _selA, _selB;
    private static int _selDir; // 0 = no direction chosen, 1 = A to B, 2 = B to A
    private static bool _spawnsAll;
    private static string _deleteAsked;
    private static float _deleteAt;
    private static int _buildId;
    private static InventoryScreen _lastScreen;
    private static RectTransform _host; // set when the map is a part of another window (the tab of the PRO window): it fills this place instead of lying over the inventory screen
    private static TMP_Text _lastFont;

    /// <summary>The maps in the map case changed: an open world map is made again at once, a closed one is thrown away so it is made again when it opens.</summary>
    internal static void Invalidate()
    {
        if (_panel == null || _building)
        {
            return;
        }

        if (Visible && _lastScreen != null)
        {
            var again = _panelTravel;
            MapZoom.KeepOnRebuild = true;
            Remove();
            _travel = again;
            Plugin.Instance.StartCoroutine(Build(_lastScreen, _lastFont));
        }
        else
        {
            Remove();
        }
    }

    /// <summary>
    /// Fast travel at a trader (author 2026-11-26): the world map opens with the place you stand on marked as the start; the ways are clicked one after another to the destination, the price and the time
    /// are shown for the route, a click on TRAVEL and then on CONFIRM starts the transit.
    /// </summary>
    /// <summary>The transit network for admins (author 2026-11-26): the ways as lines, a click on a line and then on its direction shows what the way has and lets the admin place its transit or its arrival.</summary>
    internal static async void OpenDebug(InventoryScreen screen, TMP_Text font)
    {
        PocketTabPatch.ClosePanel();
        RemoveKeepHost();
        try
        {
            await TransitEdit.Refresh();
            await TransitEdit.LoadSpawns();
        }
        catch (Exception e)
        {
            Plugin.LogError("World map debug: " + e.Message);
        }

        _travel = false;
        _debug = true;
        Plugin.Instance.StartCoroutine(Build(screen, font));
    }

    private static async System.Threading.Tasks.Task AfterEdit(InventoryScreen screen, TMP_Text font)
    {
        try
        {
            await TransitEdit.Refresh();
            await FastTravel.LoadServerLinks();
            await TransitEdit.LoadSpawns();
        }
        catch (Exception e)
        {
            Plugin.LogError("World map debug: " + e.Message);
        }

        MapZoom.KeepOnRebuild = true;
        RemoveKeepHost();
        _travel = false;
        _debug = true;
        Plugin.Instance.StartCoroutine(Build(screen, font));
    }

    /// <summary>The plain world map inside a place of another window (the MAP tab); no inventory screen is needed.</summary>
    internal static void OpenEmbedded(RectTransform host, TMP_Text font)
    {
        Remove();
        _host = host;
        _travel = false;
        _debug = false;
        Plugin.Instance.StartCoroutine(Build(null, font));
    }

    /// <summary>The map of the fast travel inside a place of another window (the SERVICES page of the TRADER tab); no inventory screen is needed.</summary>
    internal static void OpenTravelEmbedded(RectTransform host, TMP_Text font)
    {
        Remove();
        _host = host;
        _debug = false;
        _travel = true;
        Plugin.Instance.StartCoroutine(Build(null, font));
    }

    internal static void OpenTravel(InventoryScreen screen, TMP_Text font)
    {
        PocketTabPatch.ClosePanel();
        Remove();
        _debug = false;
        _travel = true;
        Plugin.Instance.StartCoroutine(Build(screen, font));
    }

    internal static void Toggle(InventoryScreen screen, TMP_Text font)
    {
        if (Visible)
        {
            Close();
            return;
        }

        PocketTabPatch.ClosePanel();
        if (_panel != null && (_panelTravel || _panelDebug))
        {
            Remove(); // the travel map and the debug map are not the plain one
        }

        _travel = false;
        _debug = false;
        if (_panel != null)
        {
            _panel.SetActive(true);
            _panel.transform.SetAsLastSibling();
            return;
        }

        Plugin.Instance.StartCoroutine(Build(screen, font));
    }

    private static RectTransform NewRect(string name, Transform parent)
    {
        var go = Il2.Go(name, typeof(RectTransform));
        go.transform.SetParent(parent, false);
        return (RectTransform)go.transform;
    }

    private static TextMeshProUGUI NewLabel(Transform parent, TMP_Text font, string text, float size, Color color, TextAlignmentOptions alignment)
    {
        var label = Il2.Go("Label", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
        label.transform.SetParent(parent, false);
        if (font != null)
        {
            label.font = font.font;
            label.fontSharedMaterial = font.fontSharedMaterial;
        }

        label.text = text;
        label.fontSize = size;
        label.color = color;
        label.alignment = alignment;
        label.raycastTarget = false;
        label.enableWordWrapping = true;
        return label;
    }

    private sealed class TileInfo
    {
        public string Key;
        public RectTransform Rect;
        public RectTransform Holder;
        public WorldMapMaps.Instance Map;
        public Vector2 Size;
        public Outline Outline;
    }

    private static bool? _available;

    /// <summary>True when DynamicMaps is installed: the world map is drawn with its maps; without it the pocket menu entry "World map" shows the old map instead.</summary>
#if SPT5
    internal static bool Available => _available ??= ProMaps.Count > 0; // 5.0: the maps shipped with PRO

    internal const string NoMapsText = "The maps of PROFESSIONAL are missing: no world map.";
#else
    internal static bool Available => _available ??= AppDomain.CurrentDomain.GetAssemblies().Any(a => a.GetName().Name == "DynamicMaps");

    internal const string NoMapsText = "DynamicMaps is not installed: no world map.";
#endif

    private static IEnumerator Build(InventoryScreen screen, TMP_Text font)
    {
        var myId = ++_buildId;
        var travel = _travel;
        var debug = _debug;
        // the traders at their doors (author 2026-12-04; setting Only Met Traders)
        var doorTask = DoorBinds.Load();
        for (var doorWait = 0; !doorTask.IsCompleted && doorWait < 120; doorWait++)
        {
            yield return null;
        }

        var doorState = doorTask.IsCompleted && doorTask.Result != null ? doorTask.Result : DoorBinds.Last;
        var vexTask = VexPoints.Load(); // the V-Ex points of every map (author 2026-12-13)
        for (var vexWait = 0; !vexTask.IsCompleted && vexWait < 120; vexWait++)
        {
            yield return null;
        }

        _panelTravel = travel;
        _panelDebug = debug;
        _building = true;
        _lastScreen = screen;
        _lastFont = font;
        var rect = NewRect("ProWorldMap", _host != null ? _host : screen.transform);
        _panel = rect.gameObject;
        rect.anchorMin = _host != null ? Vector2.zero : new Vector2(0.03f, 0.05f);
        rect.anchorMax = _host != null ? Vector2.one : new Vector2(0.97f, 0.95f);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        _panel.AddComponent<Image>().color = new Color(0.06f, 0.06f, 0.06f, 0.99f);
        _panel.transform.SetAsLastSibling();

        var title = NewLabel(rect, font, travel ? "FAST TRAVEL" : debug ? "TRANSIT NETWORK  (debug)" : "WORLD MAP", 26f, Gold, TextAlignmentOptions.TopLeft);
        title.rectTransform.anchorMin = new Vector2(0f, 0.93f);
        title.rectTransform.anchorMax = new Vector2(1f, 1f);
        title.rectTransform.offsetMin = new Vector2(24f, 0f);
        title.rectTransform.offsetMax = new Vector2(-24f, -10f);
        var hint = NewLabel(rect, font, travel ? "Click the ways one after another from your start to the destination. Escape closes." : debug ? "Click a way, then choose its direction. Escape closes." : "Escape closes", 16f, new Color(0.6f, 0.6f, 0.6f, 1f), TextAlignmentOptions.TopRight);
        hint.rectTransform.anchorMin = new Vector2(0f, 0.93f);
        hint.rectTransform.anchorMax = new Vector2(1f, 1f);
        hint.rectTransform.offsetMin = new Vector2(24f, 0f);
        hint.rectTransform.offsetMax = new Vector2(-24f, -14f);

        {
            var topic = travel ? "FAST TRAVEL" : debug ? "TRANSIT NETWORK" : "WORLD MAP";
            var x0 = travel ? 0.14f : debug ? 0.335f : 0.17f;
            var help = MakeButtonAt(rect, font, "?", x0, x0 + 0.025f, 0.935f, 0.99f);
            help.Button.onClick.AddListener(() => ModHelp.Show(topic));
        }

        if (Plugin.DebugMenuEnabled && !travel)
        {
            var toggle = MakeButtonAt(rect, font, debug ? "BACK TO MAP" : "TRANSIT EDITOR", 0.2f, 0.32f, 0.935f, 0.99f);
            toggle.Button.onClick.AddListener(() =>
            {
                if (debug)
                {
                    RemoveKeepHost();
                    _debug = false;
                    _travel = false;
                    Plugin.Instance.StartCoroutine(Build(screen, font));
                }
                else
                {
                    OpenDebug(screen, font);
                }
            });
        }

        var view = NewRect("Viewport", rect);
        view.anchorMin = new Vector2(0.01f, (travel || debug) ? 0.115f : 0.015f); // the travel map and the debug map have a bar at the bottom
        view.anchorMax = new Vector2(0.99f, 0.925f);
        view.offsetMin = view.offsetMax = Vector2.zero;
        view.gameObject.AddComponent<RectMask2D>();
        var grid = NewRect("Grid", view);
        grid.anchorMin = Vector2.zero;
        grid.anchorMax = Vector2.one;
        grid.offsetMin = grid.offsetMax = Vector2.zero;
        // wheel = zoom, middle mouse button = move: on the debug map since 2026-11-28, on every map since 2026-12-03
        var zoom = view.gameObject.AddComponent<MapZoom>();
        zoom.Grid = grid;
        zoom.View = view;
        yield return null;
        if (myId != _buildId || _panel == null)
        {
            yield break;
        }
        Canvas.ForceUpdateCanvases();
        zoom.RestoreIfAsked(); // after an edit of the network the view stays as it was
        var gridSize = grid.rect.size;
        var lines = NewRect("Lines", grid);
        lines.anchorMin = Vector2.zero;
        lines.anchorMax = Vector2.one;
        lines.offsetMin = lines.offsetMax = Vector2.zero;

        var hideRead = TransitEdit.LoadHideouts(); // where the hideout is on each map (ways that end there are not drawn on the normal map)
        var wait = Time.realtimeSinceStartup + 3f;
        while (!hideRead.IsCompleted && Time.realtimeSinceStartup < wait)
        {
            yield return null;
        if (myId != _buildId || _panel == null)
        {
            yield break;
        }
        }

        var here = FastTravel.CurrentMap();
        var known =new HashSet<string>(Discovery.KnownMaps, StringComparer.OrdinalIgnoreCase) { here };
        var named = new HashSet<string>(Discovery.NamedMaps, StringComparer.OrdinalIgnoreCase) { here };
        var layout = FastTravel.Layout();
        var tiles = new Dictionary<string, TileInfo>(StringComparer.OrdinalIgnoreCase);
        var useMaps = Available; // 5.0: the maps shipped with PRO; 4.x: DynamicMaps is there
        var rows = MessagesPanel.BoardRows;
        var cols = MessagesPanel.BoardCols;
        var built = 0;
        var fillers = new List<(RectTransform Rect, (int Row, int Col) Cell)>();
        foreach (var pair in layout)
        {
            var key = pair.Key;
            var cells = pair.Value;
            // a zone of several cells that is not a rectangle (Woods is an L) gets the biggest rectangle of its cells for the map and the text; the other cells are filled in with the same ground, so the
            // zone never covers the cell of another map
            var set = new HashSet<(int, int)>(cells.Select(c => (c.Row, c.Col)));
            var best = (R0: 0, R1: 0, C0: 0, C1: 0, Area: 0);
            foreach (var a in cells)
            {
                foreach (var b in cells)
                {
                    int ra = Math.Min(a.Row, b.Row), rb = Math.Max(a.Row, b.Row), ca = Math.Min(a.Col, b.Col), cb = Math.Max(a.Col, b.Col);
                    var full = true;
                    for (var rr = ra; rr <= rb && full; rr++)
                    {
                        for (var cc = ca; cc <= cb && full; cc++)
                        {
                            full = set.Contains((rr, cc));
                        }
                    }

                    var area = (rb - ra + 1) * (cb - ca + 1);
                    if (full && (area > best.Area || (area == best.Area && rb - ra > best.R1 - best.R0))) // of two rectangles of the same size the taller one (Woods: the two cells of column 0)
                    {
                        best = (ra, rb, ca, cb, area);
                    }
                }
            }

            var r0 = best.R0;
            var r1 = best.R1;
            var c0 = best.C0;
            var c1 = best.C1;
            var tile = NewRect("Tile " + key, grid);
            tile.anchorMin = new Vector2(c0 / (float)cols, 1f - (r1 + 1) / (float)rows);
            tile.anchorMax = new Vector2((c1 + 1) / (float)cols, 1f - r0 / (float)rows);
            tile.offsetMin = new Vector2(4f, 4f);
            tile.offsetMax = new Vector2(-4f, -4f);
            var size = new Vector2(gridSize.x * (c1 - c0 + 1) / cols - 8f, gridSize.y * (r1 - r0 + 1) / rows - 8f);
            var bg = tile.gameObject.AddComponent<Image>();
            bg.color = new Color32(14, 15, 15, 255);
            var outline = tile.gameObject.AddComponent<Outline>();
            outline.effectDistance = new Vector2(2f, 2f);
            outline.enabled = false; // no frame at all (author 2026-11-26); the map the player is on says YOU ARE HERE
            foreach (var extra in cells.Where(c => c.Row < r0 || c.Row > r1 || c.Col < c0 || c.Col > c1))
            {
                var filler = NewRect("Part " + key, grid);
                filler.anchorMin = new Vector2(extra.Col / (float)cols, 1f - (extra.Row + 1) / (float)rows);
                filler.anchorMax = new Vector2((extra.Col + 1) / (float)cols, 1f - extra.Row / (float)rows);
                filler.offsetMin = new Vector2(4f, 4f);
                filler.offsetMax = new Vector2(-4f, -4f);
                filler.gameObject.AddComponent<Image>().color = new Color32(14, 15, 15, 255);
                fillers.Add((filler, extra));
            }

            var info = new TileInfo { Key = key, Rect = tile, Size = size, Outline = outline };
            tiles[key] = info;

            Plugin.Log("World map: " + key + " named " + named.Contains(key) + ".");
            if (!debug && !named.Contains(key)) // the debug map shows everything (author 2026-11-28: an admin sees all); the map case went away (author 2026-12-14)
            {
                // unknown: the picture of the map coloured grey, nothing written on it (author 2026-11-26)
                outline.effectColor = new Color(1f, 1f, 1f, 0.18f);
                if (useMaps)
                {
                    var greyHolder = NewRect("Map", tile);
                    greyHolder.anchorMin = Vector2.zero;
                    greyHolder.anchorMax = Vector2.one;
                    greyHolder.offsetMin = greyHolder.offsetMax = Vector2.zero;
                    greyHolder.gameObject.AddComponent<RectMask2D>();
                    try
                    {
                        info.Map = WorldMapMaps.Build(greyHolder, key, size, 1f, true, !named.Contains(key)); // not known: the flat silhouette; known but its map is not in the case: the grey picture with its shapes
                    }
                    catch (Exception e)
                    {
                        Plugin.LogError("World map: the map of " + key + " could not be drawn: " + e.Message);
                    }

                    built++;
                    yield return null;
        if (myId != _buildId || _panel == null)
        {
            yield break;
        }
                }

                continue;
            }

            var isHere = string.Equals(key, here, StringComparison.OrdinalIgnoreCase);
            var visited = known.Contains(key);
            outline.effectColor = isHere ? Gold : visited ? new Color(1f, 1f, 1f, 0.45f) : new Color(1f, 1f, 1f, 0.2f);

            if (useMaps)
            {
                var holder = NewRect("Map", tile);
                holder.anchorMin = Vector2.zero;
                holder.anchorMax = Vector2.one;
                holder.offsetMin = holder.offsetMax = Vector2.zero;
                holder.gameObject.AddComponent<RectMask2D>();
                info.Holder = holder;
                try
                {
                    info.Map = WorldMapMaps.Build(holder, key, size, visited || debug ? 1f : 0.35f);
                }
                catch (Exception e)
                {
                    Plugin.LogError("World map: the map of " + key + " could not be drawn: " + e.Message);
                }

                if (doorState != null && info.Map != null)
                {
                    foreach (var door in doorState.Doors.Where(d => string.Equals(d.Map, key, StringComparison.OrdinalIgnoreCase)))
                    {
                        var names = door.Entries.Where(e => e != DoorBinds.Hideout && (debug || !Plugin.OnlyMetTraders || Discovery.KnowsTrader(e))).Select(doorState.NameOf).ToList(); // the Transit Editor (admin) shows every trader
                        if (names.Count == 0)
                        {
                            continue;
                        }

                        WorldMapMaps.AddDot(info.Map, door.Spot, new Color32(80, 200, 230, 255), 12f, out var traderDot);
                        var traderLabel = NewLabel(traderDot.transform, font, string.Join(", ", names), 11f, new Color(0.7f, 0.95f, 1f, 1f), TextAlignmentOptions.Left);
                        traderLabel.rectTransform.anchorMin = traderLabel.rectTransform.anchorMax = new Vector2(1f, 0.5f);
                        traderLabel.rectTransform.pivot = new Vector2(0f, 0.5f);
                        traderLabel.rectTransform.anchoredPosition = new Vector2(2f, 0f);
                        traderLabel.rectTransform.sizeDelta = new Vector2(200f, 16f);
                        traderLabel.enableWordWrapping = false;
                        traderLabel.raycastTarget = false;
                    }
                }

                // the V-Ex points (author 2026-12-13): magenta, the discovered ones; the transit editor shows them all
                if (info.Map != null)
                {
                    var vexShown = 0;
                    VexDots.Remove(key);
                    foreach (var vex in VexPoints.AllOn(key).Where(v => debug || Discovery.KnowsVex(key, v.Key)))
                    {
                        WorldMapMaps.AddDot(info.Map, vex.At, new Color32(230, 70, 230, 255), 12f, out var vexDot);
                        var vexLabel = NewLabel(vexDot.transform, font, "V-Ex " + vex.Title + (debug && !Discovery.KnowsVex(key, vex.Key) ? " (not found)" : ""), 11f, new Color(1f, 0.75f, 1f, 1f), TextAlignmentOptions.Left);
                        vexLabel.rectTransform.anchorMin = vexLabel.rectTransform.anchorMax = new Vector2(1f, 0.5f);
                        vexLabel.rectTransform.pivot = new Vector2(0f, 0.5f);
                        vexLabel.rectTransform.anchoredPosition = new Vector2(2f, 0f);
                        vexLabel.rectTransform.sizeDelta = new Vector2(200f, 16f);
                        vexLabel.enableWordWrapping = false;
                        vexLabel.raycastTarget = false;
                        vexShown++;
                        if (!VexDots.TryGetValue(key, out var vexList))
                        {
                            VexDots[key] = vexList = new List<Image>();
                        }

                        vexList.Add(vexDot);
                    }

                    if (vexShown > 0)
                    {
                        Plugin.Log("TEST world map vex: " + key + " shows " + vexShown + " V-Ex point(s)" + (debug ? " (transit editor, all)" : " (discovered)") + " - ok.");
                    }
                }

                built++;
                yield return null;
        if (myId != _buildId || _panel == null)
        {
            yield break;
        } // one map per frame: the svg of a map takes its time
            }

            var name = NewLabel(tile, font, FastTravel.MapName(key).ToUpperInvariant(), Mathf.Clamp(gridSize.y / rows / 11f, 13f, 22f), Color.white, TextAlignmentOptions.TopLeft);
            name.rectTransform.anchorMin = Vector2.zero;
            name.rectTransform.anchorMax = Vector2.one;
            name.rectTransform.offsetMin = new Vector2(8f, 6f);
            name.rectTransform.offsetMax = new Vector2(-8f, -6f);
            var sub = isHere ? (travel ? "START" : "YOU ARE HERE") : visited ? "" : "not visited yet";
            var traders = string.Join(", ", debug && doorState != null
                ? doorState.Doors.Where(d => string.Equals(d.Map, key, StringComparison.OrdinalIgnoreCase)).SelectMany(d => d.Entries).Where(e => e != DoorBinds.Hideout).Distinct().Select(doorState.NameOf)
                : Discovery.TradersOn(key).Select(ZoneService.TraderName));
            if (traders.Length > 0)
            {
                sub += (sub.Length > 0 ? "\n" : "") + traders;
            }

            if (sub.Length > 0)
            {
                var subLabel = NewLabel(tile, font, sub, Mathf.Clamp(gridSize.y / rows / 15f, 11f, 16f), isHere ? Gold : new Color(0.85f, 0.85f, 0.8f, 1f), TextAlignmentOptions.BottomLeft);
                subLabel.rectTransform.anchorMin = Vector2.zero;
                subLabel.rectTransform.anchorMax = Vector2.one;
                subLabel.rectTransform.offsetMin = new Vector2(8f, 6f);
                subLabel.rectTransform.offsetMax = new Vector2(-8f, -6f);
            }
        }

        // the ways: a line from the point where the way leaves to the point where it ends on the other map (green: both maps visited, red: the map behind it not visited);
        // a way without such points is a line from tile to tile (behind the tiles)
        var overlay = NewRect("Ways", grid);
        overlay.anchorMin = Vector2.zero;
        overlay.anchorMax = Vector2.one;
        overlay.offsetMin = overlay.offsetMax = Vector2.zero;
        var drawn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // the ways of the travel map: each can be clicked (a wider invisible strip over the line), recoloured by the route
        var wayLines = new Dictionary<string, List<(Image Image, RectTransform Rect, Color Base)>>(StringComparer.OrdinalIgnoreCase);
        var wayDots = new List<(Image Image, Color Base, string From, string To)>();
        var route = new List<string> { here };
        Action refresh = null;
        void RegisterDot(Image dot, Color baseColor, string from, string to)
        {
            // the dots of the ways only follow the route (the lines are the buttons)
            if (!travel || !known.Contains(from) || !known.Contains(to))
            {
                return;
            }

            wayDots.Add((dot, baseColor, from, to));
        }
        string PairKey(string x, string y) => string.CompareOrdinal(x, y) < 0 ? x + "|" + y : y + "|" + x;
        void Line(Transform parent, Vector2 p1, Vector2 p2, Color color, float thickness, string a = null, string b = null, bool click = true, Action onRight = null)
        {
            var line = NewRect("Line", parent);
            line.anchorMin = line.anchorMax = Vector2.zero;
            line.pivot = new Vector2(0f, 0.5f);
            line.anchoredPosition = p1;
            line.sizeDelta = new Vector2((p2 - p1).magnitude, thickness * LineScale);
            line.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(p2.y - p1.y, p2.x - p1.x) * Mathf.Rad2Deg);
            var image = line.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            if (debug && onRight != null)
            {
                // the debug map: a right click on a way deletes its transit (a second one confirms)
                var strip = NewRect("RightClick", line);
                strip.anchorMin = Vector2.zero;
                strip.anchorMax = Vector2.one;
                strip.offsetMin = new Vector2(0f, -10f);
                strip.offsetMax = new Vector2(0f, 10f);
                strip.gameObject.AddComponent<Image>().color = new Color(1f, 1f, 1f, 0f);
                strip.gameObject.AddComponent<RightClick>().Action = onRight;
            }

            if (travel && a != null && b != null && known.Contains(a) && known.Contains(b))
            {
                // only a way between two visited maps can be taken
                if (click)
                {
                    var hit = NewRect("Hit", line);
                    hit.anchorMin = Vector2.zero;
                    hit.anchorMax = Vector2.one;
                    hit.offsetMin = new Vector2(0f, -12f);
                    hit.offsetMax = new Vector2(0f, 12f);
                    var strip = hit.gameObject.AddComponent<Image>();
                    strip.color = new Color(1f, 1f, 1f, 0f);
                    var way = (a, b);
                    hit.gameObject.AddComponent<Button>().onClick.AddListener(() => OnWay(route, way.a, way.b, refresh));
                }

                var key = PairKey(a, b);
                if (!wayLines.TryGetValue(key, out var list))
                {
                    wayLines[key] = list = new List<(Image, RectTransform, Color)>();
                }

                list.Add((image, line, color));
            }
        }

        Vector2 InGrid(Vector3 world) => (Vector2)grid.InverseTransformPoint(world) + new Vector2(gridSize.x * grid.pivot.x, gridSize.y * grid.pivot.y);
        if (useMaps)
        {
            foreach (var point in FastTravel.ServerPoints)
            {
                if ((!debug && !Discovery.KnowsLink(point.From, point.To)) || !point.HasArrival || !tiles.TryGetValue(point.From, out var source) || !tiles.TryGetValue(point.To, out var target) || source.Map == null || target.Map == null)
                {
                    continue;
                }

                if (!debug && TransitEdit.EndsAtHideout(point.To, point.Arrival))
                {
                    continue; // a way into the hideout: no line on the normal map (author 2026-11-28), the debug map shows it
                }

                var color = known.Contains(point.From) && known.Contains(point.To) ? Green : Red;
                var p1 = InGrid(WorldMapMaps.AddDot(source.Map, point.Position, color, 11f, out var departure));
                Vector2 p2;
                if (point.Random)
                {
                    // a way to a random spawn point has no place of its own: the line ends at the red dot of the map (the middle of the map on the normal map)
                    var ta = target.Rect.anchorMin;
                    var tb = target.Rect.anchorMax;
                    p2 = debug ? new Vector2(ta.x * gridSize.x + 28f, tb.y * gridSize.y - 48f) : new Vector2((ta.x + tb.x) / 2f * gridSize.x, (ta.y + tb.y) / 2f * gridSize.y);
                }
                else
                {
                    p2 = InGrid(WorldMapMaps.AddDot(target.Map, point.Arrival, color, 7f));
                }

                var pf = point.From;
                var pt = point.To;
                var pp = point.Position;
                Line(overlay, p1, p2, new Color(color.r, color.g, color.b, 0.75f), 3f, point.From, point.To, true, () => DeleteWay(pf, pt, pp, screen, font));
                RegisterDot(departure, color, point.From, point.To);
                if (!debug && !travel && known.Contains(point.To))
                {
                    // the destination under the point of a way that was used (author 2026-11-28)
                    var mapScale = Mathf.Max(source.Map.Scale, 0.0001f);
                    var destination = NewLabel(departure.rectTransform, font, FastTravel.MapName(point.To), 11f / mapScale, Color.white, TextAlignmentOptions.Top);
                    destination.raycastTarget = false;
                    destination.enableWordWrapping = false;
                    // the markers of the map are turned by half a circle (the map data runs the other way): the text is turned back and hangs from the edge that is below on the screen
                    destination.rectTransform.anchorMin = destination.rectTransform.anchorMax = new Vector2(0.5f, 1f);
                    destination.rectTransform.pivot = new Vector2(0.5f, 1f);
                    destination.rectTransform.localScale = new Vector3(-1f, -1f, 1f); // the markers are turned by half a circle: both axes
                    destination.rectTransform.anchoredPosition = Vector2.zero;
                    destination.rectTransform.sizeDelta = new Vector2(160f / mapScale, 16f / mapScale);
                }

                drawn.Add(point.From + "|" + point.To);
            }

            foreach (var point in FastTravel.ServerPoints.Where(p => !p.HasArrival && (debug || Discovery.KnowsLink(p.From, p.To))))
            {
                if (tiles.TryGetValue(point.From, out var source) && source.Map != null)
                {
                    var plain = known.Contains(point.From) && known.Contains(point.To) ? Green : Red;
                    WorldMapMaps.AddDot(source.Map, point.Position, plain, 11f, out var lonely);
                    RegisterDot(lonely, plain, point.From, point.To);
                    if (debug)
                    {
                        var lf = point.From;
                        var lt = point.To;
                        var lp = point.Position;
                        lonely.raycastTarget = true;
                        lonely.gameObject.AddComponent<RightClick>().Action = () => DeleteWay(lf, lt, lp, screen, font);
                    }
                }
            }
        }

        foreach (var (a, b) in debug ? new List<(string A, string B)>() : FastTravel.LinkPairs()) // the debug map shows only ways with transit points (author 2026-11-26: the lines to the middle of the maps irritated)
        {
            if (drawn.Contains(a + "|" + b) || drawn.Contains(b + "|" + a) || !tiles.TryGetValue(a, out var ta) || !tiles.TryGetValue(b, out var tb) || !named.Contains(a) || !named.Contains(b) || (!debug && !Discovery.KnowsLink(a, b)))
            {
                continue;
            }

            var from = ta.Rect.anchorMin + (ta.Rect.anchorMax - ta.Rect.anchorMin) / 2f;
            var to = tb.Rect.anchorMin + (tb.Rect.anchorMax - tb.Rect.anchorMin) / 2f;
            // over the tiles, like the others (behind them only the short piece between two tiles was to be seen)
            var wayColor = debug ? new Color(1f, 0.835f, 0.31f, 1f) : known.Contains(a) && known.Contains(b) ? Green : Red; // debug: yellow = the way is in the network but has no transit point yet (the line goes to the middle of the maps)
            Line(overlay, new Vector2(from.x * gridSize.x, from.y * gridSize.y), new Vector2(to.x * gridSize.x, to.y * gridSize.y), new Color(wayColor.r, wayColor.g, wayColor.b, 0.6f), 3f, a, b);
        }

        if (debug)
        {
            BuildDebug(rect, font, tiles, screen);
        }

        if (travel)
        {
            BuildTravelBar(rect, font, route, wayLines, wayDots, tiles, here, Gold, r => refresh = r);
        }

        _building = false;
        Plugin.Log("TEST world map: " + tiles.Count + " tile(s), " + built + " map(s) drawn, " + FastTravel.ServerPoints.Count + " transit point(s) known to the server - ok.");
    }
    private static (string Map, Vector3 World, string Text, float Rot)? _pickA, _pickB;

    /// <summary>
    /// The transit network of the debug mode (author 2026-11-26): the transit points of the maps (the ones of the map data of DynamicMaps, "Transit to ...") are pressed one after the other, a point of
    /// one map and a point of another; then the direction is chosen: there (A to B), back (B to A) or both. The point of the first map becomes where its way leaves and where the way back arrives, the
    /// point of the other map the same the other way round (what the transits of the game do too).
    /// </summary>
    private static TransitEdit.Transit _moving;
    private static Vector3 _movingFrom;

    private static float Flat(Vector3 a, Vector3 b) => Vector2.Distance(new Vector2(a.x, a.z), new Vector2(b.x, b.z));

    private static void BuildDebug(RectTransform rect, TMP_Text font, Dictionary<string, TileInfo> tiles, InventoryScreen screen)
    {
        var all = TransitEdit.Cache ?? new List<TransitEdit.Transit>();
        var points = new List<(string Map, Vector3 World, string Text, Image Dot, Color Base)>();
        Action refresh = null;
        foreach (var tile in tiles.Values)
        {
            if (tile.Map == null)
            {
                continue;
            }

            var found = WorldMapMaps.TransitMarkers(tile.Key);
            // the departure points the server has that are not one of these yet (an admin made them)
            foreach (var sp in FastTravel.ServerPoints.Where(p => string.Equals(p.From, tile.Key, StringComparison.OrdinalIgnoreCase)))
            {
                if (!found.Any(m => Vector2.Distance(new Vector2(m.World.x, m.World.z), new Vector2(sp.Position.x, sp.Position.z)) < 12f))
                {
                    found.Add(("Transit to " + FastTravel.MapName(sp.To), sp.Position));
                }
            }

            // a map with no transit point at all (Labs, the Labyrinth ...): its player spawn points can be picked, to land on one of them
            List<(Vector3 Pos, float Rot)> spawn = null;
            // (the random spawn is gone from this map, author 2026-11-28: it is in the debug travel list, F3)

            // the exits of the map (V-Ex and so on, author 2026-11-28): green dots, a link makes a transit at the place of the exit; the exit itself stays (quest exits work as before)
            var exits = WorldMapMaps.ExitMarkers(tile.Key);
            foreach (var (text, world, rot, kind) in found.Select(m => (m.Text, m.World, 0f, 0)).Concat(exits.Select(m => ("Exit: " + m.Text, m.World, 0f, 2))).Concat((spawn ?? new List<(Vector3 Pos, float Rot)>()).Select(s => ("PMC spawn", s.Pos, s.Rot, 1))))
            {
                var isSpawn = kind == 1;
                var color = isSpawn ? new Color32(120, 220, 255, 255) : kind == 2 ? new Color32(60, 220, 90, 255) : new Color32(255, 255, 255, 255);
                WorldMapMaps.AddDot(tile.Map, world, color, isSpawn || kind == 2 ? 10f : 15f, out var dot); // the green exits at two thirds of the size (author 2026-11-28)
                // the exits of the game are not used any more except for quests (author 2026-12-03): they stay on the debug map as an aid (the green dots) but cannot be picked
                dot.raycastTarget = kind != 2;
                var entry = (tile.Key, world, text, rot);
                if (kind != 2)
                {
                    dot.gameObject.AddComponent<Button>().onClick.AddListener(() =>
                    {
                        // a point of the same map replaces the first one; a point of another map is the second
                        if (_pickA == null || _pickB != null || _pickA.Value.Map == entry.Item1)
                        {
                            _pickA = (entry.Item1, entry.Item2, entry.Item3, entry.Item4);
                            _pickB = null;
                        }
                        else
                        {
                            _pickB = (entry.Item1, entry.Item2, entry.Item3, entry.Item4);
                        }

                        refresh?.Invoke();
                    });
                }

                points.Add((tile.Key, world, text, dot, color));
                if (kind == 0)
                {
                    var dotMap = tile.Key;
                    var dotAt = world;
                    dot.gameObject.AddComponent<RightClick>().Action = () => DeletePoint(dotMap, dotAt, screen, font);
                }
            }

            // free points (their way was deleted): grey, picked like the others, a right click twice removes them
            foreach (var spot in TransitEdit.Spots.Where(p => string.Equals(p.Map, tile.Key, StringComparison.OrdinalIgnoreCase)
                         && !found.Any(m => Vector2.Distance(new Vector2(m.World.x, m.World.z), new Vector2(p.Position.x, p.Position.z)) < 3f)))
            {
                var color = new Color32(150, 150, 150, 255);
                WorldMapMaps.AddDot(tile.Map, spot.Position, color, 15f, out var dot);
                dot.raycastTarget = true;
                var entry = (tile.Key, spot.Position, "Free point", spot.Rot);
                dot.gameObject.AddComponent<Button>().onClick.AddListener(() =>
                {
                    if (_pickA == null || _pickB != null || _pickA.Value.Map == entry.Item1)
                    {
                        _pickA = (entry.Item1, entry.Item2, entry.Item3, entry.Item4);
                        _pickB = null;
                    }
                    else
                    {
                        _pickB = (entry.Item1, entry.Item2, entry.Item3, entry.Item4);
                    }

                    refresh?.Invoke();
                });
                var spotId = spot.Id;
                dot.gameObject.AddComponent<RightClick>().Action = () =>
                {
                    if (Asked(spotId, "Right-click again to remove this free point."))
                    {
                        TransitEdit.Delete(spotId, () => _ = AfterEdit(screen, _lastFont ?? font));
                    }
                };
                points.Add((tile.Key, spot.Position, "Free point", dot, color));
            }

            // the hideout of the map (author 2026-11-28): the second point of a way, which then is one way only and not drawn on the normal map
            if (tile.Map != null && TransitEdit.HideoutPos.TryGetValue(tile.Key, out var hideoutWorld))
            {
                WorldMapMaps.AddDot(tile.Map, hideoutWorld, new Color32(255, 150, 40, 255), 14f, out var hideoutDot);
                hideoutDot.raycastTarget = true;
                var hideKey = tile.Key;
                hideoutDot.gameObject.AddComponent<Button>().onClick.AddListener(() =>
                {
                    if (_pickA == null || _pickB != null || _pickA.Value.Map == hideKey)
                    {
                        NotificationGate.Message("Press a transit point first, then the hideout of another map.");
                        return;
                    }

                    _pickB = (hideKey, hideoutWorld, "Hideout", 0f);
                    refresh?.Invoke();
                });
                points.Add((tile.Key, hideoutWorld, "Hideout", hideoutDot, new Color(1f, 0.59f, 0.157f, 1f)));
            }

            // the V-Ex points over the exits of the editor (author 2026-12-13: the one at the car exit lay under its green dot)
            if (VexDots.TryGetValue(tile.Key, out var vexOnTop))
            {
                foreach (var vexDot in vexOnTop.Where(d => d != null))
                {
                    vexDot.transform.SetAsLastSibling();
                }
            }

            // the red dot under the name of the map (author 2026-11-28): a way that ends here lands on a random spawn point of the map, one way only
            var randomWorld = new Vector3(-99999f, -99999f, -99999f);
            var redGo = Il2.Go("RandomSpawnDot", typeof(RectTransform), typeof(Image));
            redGo.transform.SetParent(tile.Rect, false);
            var redRect = (RectTransform)redGo.transform;
            redRect.anchorMin = redRect.anchorMax = new Vector2(0f, 1f);
            redRect.pivot = new Vector2(0.5f, 0.5f);
            redRect.anchoredPosition = new Vector2(24f, -44f);
            redRect.sizeDelta = new Vector2(18f, 18f);
            var redDot = redGo.GetComponent<Image>();
            redDot.sprite = WorldMapMaps.DotSprite();
            redDot.color = Red;
            redDot.raycastTarget = true;
            var redKey = tile.Key;
            redGo.AddComponent<Button>().onClick.AddListener(() =>
            {
                if (_pickA == null || _pickB != null || _pickA.Value.Map == redKey)
                {
                    NotificationGate.Message("Press a transit point first, then the red dot of another map.");
                    return;
                }

                _pickB = (redKey, randomWorld, "Random spawn", 0f);
                refresh?.Invoke();
            });
            points.Add((tile.Key, randomWorld, "Random spawn", redDot, (Color)Red));
        }

        _ = KeepButtons(tiles, font);

        var bar = NewRect("DebugBar", rect);
        bar.anchorMin = new Vector2(0.01f, 0.012f);
        bar.anchorMax = new Vector2(0.99f, 0.105f);
        bar.offsetMin = bar.offsetMax = Vector2.zero;
        bar.gameObject.AddComponent<Image>().color = new Color(0.1f, 0.1f, 0.1f, 1f);
        var info = NewLabel(bar, font, "", 16f, Color.white, TextAlignmentOptions.MidlineLeft);
        info.rectTransform.anchorMin = Vector2.zero;
        info.rectTransform.anchorMax = new Vector2(0.42f, 1f);
        info.rectTransform.offsetMin = new Vector2(16f, 4f);
        info.rectTransform.offsetMax = new Vector2(-4f, -4f);
        var there = MakeButton(bar, font, "A > B", 0.43f, 0.53f);
        var back = MakeButton(bar, font, "B > A", 0.54f, 0.64f);
        var both = MakeButton(bar, font, "BOTH", 0.65f, 0.71f);
        var needs = MakeButton(bar, font, "NEEDS", 0.72f, 0.80f);
        var random = MakeButton(bar, font, "ONE WAY TO A RANDOM SPAWN", 0.43f, 0.70f);
        var clear = MakeButton(bar, font, "CLEAR", 0.91f, 0.99f);
        var reset = MakeButton(bar, font, "RESET TO DEFAULT", 0.81f, 0.99f);
        var apply = MakeButton(bar, font, "APPLY NOW", 0.69f, 0.80f);
        apply.Button.onClick.AddListener(() =>
        {
            Professional.Core.Services.RaidService.ReapplyTransits();
            NotificationGate.Message("Asking the server for the transits...");
        });
        var resetArmed = false;
        Action again = () => _ = AfterEdit(screen, _lastFont ?? font);

        refresh = () =>
        {
            foreach (var p in points)
            {
                var a = _pickA != null && _pickA.Value.Map == p.Map && _pickA.Value.World == p.World;
                var b = _pickB != null && _pickB.Value.Map == p.Map && _pickB.Value.World == p.World;
                p.Dot.color = a || b ? Gold : new Color(p.Base.r, p.Base.g, p.Base.b, _pickA != null && _pickB == null && _pickA.Value.Map == p.Map ? 0.45f : 0.9f);
                p.Dot.rectTransform.localScale = a || b ? new Vector3(1.5f, 1.5f, 1f) : Vector3.one;
            }

            foreach (var tile in tiles.Values)
            {
                if (tile.Outline != null)
                {
                    var on = (_pickA != null && _pickA.Value.Map == tile.Key) || (_pickB != null && _pickB.Value.Map == tile.Key);
                    tile.Outline.enabled = on;
                    if (on)
                    {
                        tile.Outline.effectColor = Gold;
                    }
                }
            }

            var ready = _pickA != null && _pickB != null;
            var randomB = ready && _pickB.Value.Text == "Random spawn";
            there.Button.gameObject.SetActive(ready && !randomB);
            var hideoutB = ready && _pickB.Value.Text == "Hideout"; // a way into the hideout is one way only
            back.Button.gameObject.SetActive(ready && !randomB && !hideoutB);
            both.Button.gameObject.SetActive(ready && !randomB && !hideoutB);
            needs.Button.gameObject.SetActive(ready); // a way to a random spawn can ask for items too (author 2026-11-29)
            random.Button.gameObject.SetActive(randomB);
            clear.Button.gameObject.SetActive(_pickA != null);
            reset.Button.gameObject.SetActive(_pickA == null); // nothing picked: the bar has room for the reset of the whole network
            apply.Button.gameObject.SetActive(_pickA == null && Plugin.IsInRaid());
            if (_pickA == null)
            {
                info.text = "Press a transit point (white, grey = free), then a point of another map. The green dots are the exits of the game, shown as an aid only. Right-click twice: a way = delete it, its point stays; a point = remove it.";
                return;
            }

            var nameA = FastTravel.MapName(_pickA.Value.Map);
            var saved = string.IsNullOrEmpty(TransitEdit.LastResult) ? "" : TransitEdit.LastResult + "\n";
            if (_pickB == null)
            {
                info.text = saved + nameA + ": " + _pickA.Value.Text + "\nNow press a point of another map.";
                return;
            }

            var mapA = _pickA.Value.Map;
            var mapB = _pickB.Value.Map;
            var nameB = FastTravel.MapName(mapB);
            var ab = TransitEdit.WayAt(mapA, mapB, _pickA.Value.World);
            var ba = TransitEdit.WayAt(mapB, mapA, _pickB.Value.World);
            if (_pickB.Value.Text == "Random spawn")
            {
                info.text = saved + nameA + " > " + nameB + ": the way ends at a random spawn point of " + nameB + " (one way). NEEDS makes the way (if missing) and sets what it asks for.";
            }
            else
            info.text = saved + nameA + "  <->  " + nameB + "\n" + nameA + " > " + nameB + ": " + (ab == null ? "no transit yet" : TransitEdit.Status(ab)) + "   |   " + nameB + " > " + nameA + ": " + (ba == null ? "no transit yet" : TransitEdit.Status(ba));
            there.Label.text = nameA + " > " + nameB;
            back.Label.text = nameB + " > " + nameA;
            there.Button.onClick.RemoveAllListeners();
            there.Button.onClick.AddListener(() => TransitEdit.Link(_pickA.Value.Map, _pickA.Value.World, _pickA.Value.Rot, _pickB.Value.Map, _pickB.Value.World, _pickB.Value.Rot, 1, again));
            back.Button.onClick.RemoveAllListeners();
            back.Button.onClick.AddListener(() => TransitEdit.Link(_pickA.Value.Map, _pickA.Value.World, _pickA.Value.Rot, _pickB.Value.Map, _pickB.Value.World, _pickB.Value.Rot, 2, again));
            needs.Button.onClick.RemoveAllListeners();
            needs.Button.onClick.AddListener(() => OpenNeeds(again));
            random.Button.onClick.RemoveAllListeners();
            random.Button.onClick.AddListener(() => TransitEdit.Link(_pickA.Value.Map, _pickA.Value.World, _pickA.Value.Rot, _pickB.Value.Map, _pickB.Value.World, _pickB.Value.Rot, 4, again));
            both.Button.onClick.RemoveAllListeners();
            both.Button.onClick.AddListener(() => TransitEdit.Link(_pickA.Value.Map, _pickA.Value.World, _pickA.Value.Rot, _pickB.Value.Map, _pickB.Value.World, _pickB.Value.Rot, 3, again));
        };

        // every way that starts at the picked point, one line each, also when they lie exactly on each other: MOVE (then press the point it shall start at) and DELETE
        var inner = refresh;
        RectTransform waysPanel = null;
        refresh = () =>
        {
            if (_moving != null && _pickA != null && string.Equals(_pickA.Value.Map, _moving.Map, StringComparison.OrdinalIgnoreCase) && Flat(_pickA.Value.World, _movingFrom) > 1f)
            {
                var way = _moving;
                _moving = null;
                TransitEdit.MoveTo(way.Id, way.Map, way.Dest, way.TwoWay, _pickA.Value.World, _pickA.Value.Rot, again);
            }

            inner();
            if (waysPanel != null)
            {
                UnityEngine.Object.Destroy(waysPanel.gameObject);
                waysPanel = null;
            }

            if (_pickA == null || _pickB != null)
            {
                return;
            }

            var here = all.Where(t => string.Equals(t.Map, _pickA.Value.Map, StringComparison.OrdinalIgnoreCase) && Flat(t.Position, _pickA.Value.World) < 8f).OrderBy(t => t.Dest).ToList();
            // and what ends here (a way of another map whose arrival is this point): shown too, else its line looks like one that starts here
            var coming = all.Where(t => string.Equals(t.Dest, _pickA.Value.Map, StringComparison.OrdinalIgnoreCase) && t.HasArrival && Flat(t.Arrival, _pickA.Value.World) < 8f).OrderBy(t => t.Map).ToList();
            var outgoing = here.Count;
            here.AddRange(coming);
            if (here.Count == 0)
            {
                return;
            }

            waysPanel = NewRect("WaysHere", rect);
            waysPanel.anchorMin = new Vector2(0.01f, 0.11f);
            waysPanel.anchorMax = new Vector2(0.43f, 0.11f + 0.045f * here.Count);
            waysPanel.offsetMin = waysPanel.offsetMax = Vector2.zero;
            waysPanel.gameObject.AddComponent<Image>().color = new Color(0.1f, 0.1f, 0.1f, 1f);
            for (var i = 0; i < here.Count; i++)
            {
                var way = here[i];
                var arrives = i >= outgoing;
                var line = NewRect("way", waysPanel);
                line.anchorMin = new Vector2(0f, 1f - (i + 1f) / here.Count);
                line.anchorMax = new Vector2(1f, 1f - (float)i / here.Count);
                line.offsetMin = line.offsetMax = Vector2.zero;
                var name = NewLabel(line, font, (arrives ? "ARRIVES here from " + FastTravel.MapName(way.Map) : "STARTS here to " + FastTravel.MapName(way.Dest)) + (way.TwoWay ? "  (two ways)" : "  (one way)") + (!arrives && _moving?.Id == way.Id ? "  - press the new point" : ""), 15f, arrives ? new Color(0.7f, 0.7f, 0.7f) : Color.white, TextAlignmentOptions.MidlineLeft);
                name.rectTransform.anchorMin = Vector2.zero;
                name.rectTransform.anchorMax = new Vector2(0.62f, 1f);
                name.rectTransform.offsetMin = new Vector2(12f, 0f);
                name.rectTransform.offsetMax = Vector2.zero;
                if (arrives)
                {
                    continue; // moved and deleted at the point it starts from
                }

                var move = MakeButton(line, font, _moving?.Id == way.Id ? "CANCEL" : "MOVE", 0.63f, 0.80f);
                move.Button.onClick.AddListener(() =>
                {
                    _moving = _moving?.Id == way.Id ? null : way;
                    _movingFrom = _pickA?.World ?? way.Position;
                    refresh?.Invoke();
                });
                var drop = MakeButton(line, font, "DELETE", 0.81f, 0.99f);
                drop.Button.onClick.AddListener(() =>
                {
                    if (Asked(way.Id, "Press DELETE again to delete the way to " + FastTravel.MapName(way.Dest) + "."))
                    {
                        _moving = null;
                        TransitEdit.Delete(way.Id, again);
                    }
                });
            }
        };

        reset.Button.onClick.AddListener(() =>
        {
            // two clicks: the first only asks, the second puts the shipped default network back (the changes of the editor are lost)
            if (!resetArmed)
            {
                resetArmed = true;
                reset.Label.text = "SURE? CLICK AGAIN";
                return;
            }

            resetArmed = false;
            reset.Label.text = "RESET TO DEFAULT";
            TransitEdit.ResetNetwork(() => refresh?.Invoke());
        });
        clear.Button.onClick.AddListener(() =>
        {
            _pickA = null;
            _pickB = null;
            TransitEdit.LastResult = null;
            refresh();
        });
        // the points lie above the lines of the ways: a line over a point caught the clicks meant for it (author 2026-12-06)
        var first = tiles.Values.Select(t => t.Rect).FirstOrDefault(r => r != null);
        if (first != null && first.parent is RectTransform grid)
        {
            Canvas.ForceUpdateCanvases();
            var top = NewRect("PointsOnTop", grid);
            top.anchorMin = Vector2.zero;
            top.anchorMax = Vector2.one;
            top.offsetMin = top.offsetMax = Vector2.zero;
            top.SetAsLastSibling();
            foreach (var p in points)
            {
                if (p.Dot != null)
                {
                    p.Dot.transform.SetParent(top, true);
                    // the dot was small by the scale of its map: that goes into its size, because choosing a point sets the scale back to one (the points were huge, 2026-12-06)
                    var dotRect = p.Dot.rectTransform;
                    var scale = Mathf.Abs(dotRect.localScale.x);
                    if (scale > 0.00001f)
                    {
                        dotRect.sizeDelta *= scale;
                        dotRect.localScale = Vector3.one;
                        var outline = p.Dot.GetComponent<Outline>();
                        if (outline != null)
                        {
                            outline.effectDistance *= scale;
                        }
                    }
                }
            }
        }
        refresh();
    }
    private static string _rightAsked;
    private static float _rightAt;

    /// <summary>
    /// NEEDS of the picked pair. A way that can only go one way (to a random spawn point or into the hideout) is made first when it is missing (author 2026-11-29: the button was there before
    /// the way, and the window said there is none). A pair of two points keeps to the ways it has: there the direction has to be chosen.
    /// </summary>
    private static void OpenNeeds(Action again)
    {
        if (_pickA == null || _pickB == null)
        {
            return;
        }

        var a = _pickA.Value;
        var b = _pickB.Value;
        var random = b.Text == "Random spawn";
        var missing = TransitEdit.WayAt(a.Map, b.Map, a.World) == null;
        if (!missing || !random && b.Text != "Hideout")
        {
            TransitNeedsMenu.Open(a.Map, b.Map, again, a.World, b.World);
            return;
        }

        TransitEdit.Link(a.Map, a.World, a.Rot, b.Map, b.World, b.Rot, random ? 4 : 1, async () =>
        {
            await TransitEdit.Load();
            again();
            TransitNeedsMenu.Open(a.Map, b.Map, again, a.World, b.World);
        });
    }

    /// <summary>Under each map of the transit network: is its loot kept from raid to raid (on by default; author 2026-11-29).</summary>
    private static async System.Threading.Tasks.Task KeepButtons(Dictionary<string, TileInfo> tiles, TMP_Text font)
    {
        try
        {
            async System.Threading.Tasks.Task<Newtonsoft.Json.Linq.JObject> Ask(string map, bool off) =>
                await ProServer.Ask("/pro/persistentloot/keep", Newtonsoft.Json.JsonConvert.SerializeObject(new { Map = map, Off = off }));

            var reply = await Ask("", false);
            if (!((bool?)reply["Ok"] ?? false) || !((bool?)reply["Enabled"] ?? false))
            {
                return; // the server keeps no loot at all
            }

            var switchedOff = new HashSet<string>((reply["Off"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).Select(x => (string)x), StringComparer.OrdinalIgnoreCase);
            foreach (var tile in tiles.Values)
            {
                if (tile.Rect == null)
                {
                    continue;
                }

                var key = tile.Key;
                var holder = NewRect("Keep", tile.Rect);
                holder.anchorMin = holder.anchorMax = new Vector2(1f, 0f);
                holder.pivot = new Vector2(1f, 0f);
                holder.anchoredPosition = new Vector2(-4f, 4f);
                holder.sizeDelta = new Vector2(150f, 22f);
                var button = MakeButton(holder, font, "", 0f, 1f);
                void Show() => button.Label.text = "PERSISTENCE " + (switchedOff.Contains(key) ? "OFF" : "ON");
                Show();
                button.Button.onClick.AddListener(async () =>
                {
                    var answer = await Ask(key, !switchedOff.Contains(key));
                    if (!((bool?)answer["Ok"] ?? false))
                    {
                        NotificationGate.Warn("Persistence: " + answer["Error"]);
                        return;
                    }

                    if (!switchedOff.Remove(key))
                    {
                        switchedOff.Add(key);
                    }

                    if (button.Label != null)
                    {
                        Show();
                    }

                    NotificationGate.Message(FastTravel.MapName(key) + ": persistence " + (switchedOff.Contains(key) ? "off, the map is generated anew every raid." : "on, its loot is kept."));
                });
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("World map: the persistence buttons: " + e.Message);
        }
    }

    /// <summary>True at the second right click on the same thing within 6 seconds, else the note asks for it.</summary>
    private static bool Asked(string what, string note)
    {
        if (_rightAsked == what && Time.unscaledTime - _rightAt < 6f)
        {
            _rightAsked = null;
            return true;
        }

        _rightAsked = what;
        _rightAt = Time.unscaledTime;
        NotificationGate.Message(note);
        return false;
    }

    /// <summary>A right click on a transit point of the debug map: its transit is deleted and the point does not stay (twice).</summary>
    private static void DeletePoint(string map, Vector3 position, InventoryScreen screen, TMP_Text font)
    {
        var transit = (TransitEdit.Cache ?? new List<TransitEdit.Transit>())
            .Where(t => string.Equals(t.Map, map, StringComparison.OrdinalIgnoreCase) && Vector2.Distance(new Vector2(t.Position.x, t.Position.z), new Vector2(position.x, position.z)) < 12f)
            .OrderBy(t => Vector3.Distance(t.Position, position))
            .FirstOrDefault();
        if (transit == null)
        {
            NotificationGate.Message("No transit of the mod at this point.");
            return;
        }

        if (Asked("point:" + transit.Id, "Right-click again to delete the transit to " + FastTravel.MapName(transit.Dest) + " with its point."))
        {
            TransitEdit.LastResult = "DELETED with its point: " + FastTravel.MapName(map) + " > " + FastTravel.MapName(transit.Dest);
            TransitEdit.Delete(transit.Id, () => _ = AfterEdit(screen, _lastFont ?? font), true);
        }
    }

    /// <summary>A right click on a way of the debug map: its transit is deleted, after a second right click (within 6 seconds). A way with a back transit has two lines, each is deleted alone.</summary>
    private static void DeleteWay(string from, string to, Vector3 position, InventoryScreen screen, TMP_Text font)
    {
        var transit = (TransitEdit.Cache ?? new List<TransitEdit.Transit>())
            .Where(t => string.Equals(t.Map, from, StringComparison.OrdinalIgnoreCase) && string.Equals(t.Dest, to, StringComparison.OrdinalIgnoreCase))
            .OrderBy(t => Vector3.Distance(t.Position, position))
            .FirstOrDefault();
        if (transit == null)
        {
            NotificationGate.Warn("No transit found for " + FastTravel.MapName(from) + " > " + FastTravel.MapName(to) + ".");
            return;
        }

        if (_rightAsked == transit.Id && Time.unscaledTime - _rightAt < 6f)
        {
            _rightAsked = null;
            TransitEdit.LastResult = "DELETED: " + FastTravel.MapName(from) + " > " + FastTravel.MapName(to);
            TransitEdit.Delete(transit.Id, () => _ = AfterEdit(screen, _lastFont ?? font));
            return;
        }

        _rightAsked = transit.Id;
        _rightAt = Time.unscaledTime;
        NotificationGate.Message("Right-click again to delete the transit " + FastTravel.MapName(from) + " > " + FastTravel.MapName(to) + ".");
    }

    private static bool _travelArmed;

    /// <summary>The lines of the ways are drawn at this share of their first thickness (75 % as a test, author 2026-11-26).</summary>
    private const float LineScale = 0.75f;

    private static string WayKey(string x, string y) => string.CompareOrdinal(x, y) < 0 ? x + "|" + y : y + "|" + x;

    /// <summary>A click on a way: it goes on from the end of the route, or takes the last step back; the confirmation is withdrawn.</summary>
    private static void OnWay(List<string> route, string a, string b, Action refresh)
    {
        var last = route[route.Count - 1];
        var other = a == last ? b : b == last ? a : null;
        if (other == "laboratory")
        {
            NotificationGate.Message("Labs can only be reached through a transit point, not by the fast travel.");
            return;
        }

        if (other == null)
        {
            NotificationGate.Message("Go on from " + FastTravel.MapName(last) + ".");
            return;
        }

        if (route.Count >= 2 && route[route.Count - 2] == other)
        {
            route.RemoveAt(route.Count - 1);
        }
        else if (!FastTravel.Linked(last, other))
        {
            // the direction: a one-way transit can only be taken the way it goes
            NotificationGate.Message("There is no way from " + FastTravel.MapName(last) + " to " + FastTravel.MapName(other) + " (the transit goes the other way only).");
            return;
        }
        else if (route.Contains(other))
        {
            NotificationGate.Message(FastTravel.MapName(other) + " is on the route already.");
            return;
        }
        else
        {
            route.Add(other);
        }

        _travelArmed = false;
        refresh?.Invoke();
    }

    private static (Button Button, TextMeshProUGUI Label, Image Image) MakeButton(Transform parent, TMP_Text font, string text, float x0, float x1) => MakeButtonAt(parent, font, text, x0, x1, 0.14f, 0.86f);

    private static (Button Button, TextMeshProUGUI Label, Image Image) MakeButtonAt(Transform parent, TMP_Text font, string text, float x0, float x1, float y0, float y1)
    {
        var rt = NewRect("Button " + text, parent);
        rt.anchorMin = new Vector2(x0, y0);
        rt.anchorMax = new Vector2(x1, y1);
        rt.offsetMin = rt.offsetMax = Vector2.zero;
        var image = rt.gameObject.AddComponent<Image>();
        image.color = Gold;
        var button = rt.gameObject.AddComponent<Button>();
        button.targetGraphic = image;
        var label = NewLabel(rt, font, text, 18f, new Color32(20, 20, 20, 255), TextAlignmentOptions.Center);
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = label.rectTransform.offsetMax = Vector2.zero;
        return (button, label, image);
    }

    /// <summary>The bar of the travel map: the route, the price and the time of it, BACK, RESET and TRAVEL (a second click on it confirms).</summary>
    private static void BuildTravelBar(RectTransform rect, TMP_Text font, List<string> route, Dictionary<string, List<(Image Image, RectTransform Rect, Color Base)>> wayLines,
        List<(Image Image, Color Base, string From, string To)> wayDots, Dictionary<string, TileInfo> tiles, string here, Color gold, Action<Action> setRefresh)
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        var player = EFT.GamePlayerOwner.MyPlayer;
        var perTransit = FastTravel.PerTransit();
        var money = player == null ? 0 : FastTravel.CarriedRoubles(player);
        _travelArmed = false;
        var bar = NewRect("TravelBar", rect);
        bar.anchorMin = new Vector2(0.01f, 0.012f);
        bar.anchorMax = new Vector2(0.99f, 0.105f);
        bar.offsetMin = bar.offsetMax = Vector2.zero;
        bar.gameObject.AddComponent<Image>().color = new Color(0.1f, 0.1f, 0.1f, 1f);
        var text = NewLabel(bar, font, "", 17f, Color.white, TextAlignmentOptions.MidlineLeft);
        text.rectTransform.anchorMin = Vector2.zero;
        text.rectTransform.anchorMax = new Vector2(0.6f, 1f);
        text.rectTransform.offsetMin = new Vector2(16f, 4f);
        text.rectTransform.offsetMax = new Vector2(-4f, -4f);
        var back = MakeButton(bar, font, "BACK", 0.62f, 0.72f);
        var reset = MakeButton(bar, font, "RESET", 0.73f, 0.83f);
        var go = MakeButton(bar, font, "TRAVEL", 0.84f, 0.99f);
        Action refresh = null;
        refresh = () =>
        {
            var n = route.Count - 1;
            var price = perTransit * n;
            var hours = n * Plugin.HoursPerTransit;
            var enough = money >= price;
            var neededKey = n > 0 ? FastTravel.KeyNeeded(route[route.Count - 1]) : null;
            var hasKey = neededKey == null || FastTravel.Carries(player, neededKey);
            if (!hasKey)
            {
                enough = false;
            }
            text.text = n == 0
                ? "START: " + FastTravel.MapName(here) + "   -   click a way to go on."
                : string.Join("  >  ", route.Select(FastTravel.MapName)) + "\n" + n + (n == 1 ? " transit" : " transits") + "   |   " + hours.ToString("0.#", inv) + " h   |   "
                  + price.ToString("N0", inv) + " roubles (you carry " + money.ToString("N0", inv) + ")" + (!hasKey ? "   -   NEEDS: " + FastTravel.ItemName(neededKey) : enough ? "" : "   -   NOT ENOUGH ROUBLES");
            back.Button.interactable = n > 0;
            reset.Button.interactable = n > 0;
            go.Button.interactable = n > 0 && enough;
            go.Label.text = _travelArmed ? "CONFIRM" : "TRAVEL";
            go.Image.color = _travelArmed ? new Color32(120, 200, 120, 255) : gold;
            var last = route[route.Count - 1];
            foreach (var pair in wayLines)
            {
                var parts = pair.Key.Split('|');
                var onRoute = false;
                for (var i = 0; i < route.Count - 1; i++)
                {
                    if (WayKey(route[i], route[i + 1]) == pair.Key)
                    {
                        onRoute = true;
                    }
                }

                var next = !onRoute && (parts[0] == last || parts[1] == last);
                foreach (var (image, line, baseColor) in pair.Value)
                {
                    var color = baseColor;
                    var thickness = 3f;
                    if (onRoute)
                    {
                        color = gold;
                        color.a = 1f;
                        thickness = 7f;
                    }
                    else if (next)
                    {
                        color.a = 1f;
                        thickness = 5f;
                    }
                    else
                    {
                        color.a = 0.25f;
                    }

                    image.color = color;
                    line.sizeDelta = new Vector2(line.sizeDelta.x, thickness * LineScale);
                }
            }

            foreach (var (dot, baseColor, from, to) in wayDots)
            {
                var key = WayKey(from, to);
                var onRoute = false;
                for (var i = 0; i < route.Count - 1; i++)
                {
                    if (WayKey(route[i], route[i + 1]) == key)
                    {
                        onRoute = true;
                    }
                }

                var color = baseColor;
                var scale = 1f;
                if (onRoute)
                {
                    color = gold;
                    scale = 1.1f;
                }
                else if (from == last)
                {
                    color.a = 1f;
                    scale = 1.35f; // the next steps: the transit points of the map the route ends on
                }
                else
                {
                    color.a = 0.3f;
                }

                dot.color = color;
                dot.rectTransform.localScale = new Vector3(scale, scale, 1f);
            }

            foreach (var tile in tiles.Values)
            {
                if (tile.Outline == null)
                {
                    continue;
                }

                var on = route.Contains(tile.Key);
                tile.Outline.enabled = on;
                if (on)
                {
                    tile.Outline.effectColor = tile.Key == last ? Color.white : gold;
                }
            }
        };

        IEnumerator Disarm()
        {
            yield return new WaitForSecondsRealtime(6f);
            if (_travelArmed)
            {
                _travelArmed = false;
                refresh();
            }
        }

        back.Button.onClick.AddListener(() =>
        {
            if (route.Count > 1)
            {
                route.RemoveAt(route.Count - 1);
            }

            _travelArmed = false;
            refresh();
        });
        reset.Button.onClick.AddListener(() =>
        {
            route.RemoveRange(1, route.Count - 1);
            _travelArmed = false;
            refresh();
        });
        go.Button.onClick.AddListener(async () =>
        {
            var n = route.Count - 1;
            if (n < 1)
            {
                return;
            }

            if (!_travelArmed)
            {
                _travelArmed = true;
                refresh();
                Plugin.Instance.StartCoroutine(Disarm());
                return;
            }

            var target = route[route.Count - 1];
            var price = perTransit * n;
            _travelArmed = false;
            Plugin.Log("Fast travel: route " + string.Join(" > ", route) + ", " + n + " transit(s), " + price + " roubles, confirmed.");
            var started = await FastTravel.TravelRoute(target, n, price);
            if (started)
            {
                Close();
            }
            else
            {
                refresh();
            }
        });
        setRefresh(refresh);
        refresh();
    }
}
/// <summary>A right click on a UI element (the Button of Unity only takes the left one).</summary>
internal sealed class RightClick : MonoBehaviour, IPointerClickHandler
{
    public RightClick(System.IntPtr pointer) : base(pointer)
    {
    }

    public Action Action;

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData.button == PointerEventData.InputButton.Right)
        {
            Action?.Invoke();
        }
    }
}

#if !NO_DYNAMICMAPS
/// <summary>The part that touches DynamicMaps (only used when its assembly is loaded).</summary>
internal static class WorldMapMaps
{
    internal sealed class Instance
    {
        public RectTransform Markers;
        public float Scale;
    }

    private static Dictionary<string, DynamicMaps.Data.MapDef> _defs;
    private static Sprite _dot;

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void LoadDefs()
    {
        _defs = new Dictionary<string, DynamicMaps.Data.MapDef>(StringComparer.OrdinalIgnoreCase);
        var dir = System.IO.Path.Combine(BepInEx.Paths.PluginPath, "mpstark-dynamicmaps", "Maps");
        if (!System.IO.Directory.Exists(dir))
        {
            var found = System.IO.Directory.GetDirectories(BepInEx.Paths.PluginPath, "Maps", System.IO.SearchOption.AllDirectories).FirstOrDefault(d => d.IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0);
            dir = found ?? dir;
        }

        foreach (var file in System.IO.Directory.Exists(dir) ? System.IO.Directory.GetFiles(dir, "*.jsonc", System.IO.SearchOption.AllDirectories) : new string[0])
        {
            try
            {
                var def = DynamicMaps.Data.MapDef.LoadFromPath(file);
                var name = def?.MapInternalNames?.FirstOrDefault();
                if (def == null || string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var key = FastTravel.Key(name);
                if (!_defs.ContainsKey(key))
                {
                    _defs[key] = def;
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("World map: " + file + " could not be read: " + e.Message);
            }
        }

        Plugin.Log("World map: " + _defs.Count + " map definition(s) of DynamicMaps read (" + string.Join(", ", _defs.Keys) + ").");
    }

    /// <summary>The map of this key in the holder (the layer of the default level, turned and sized like DynamicMaps does it, scaled to fill the holder); null when DynamicMaps has none.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static Instance Build(RectTransform holder, string key, Vector2 size, float alpha, bool grey = false, bool flat = false)
    {
        if (_defs == null)
        {
            LoadDefs();
        }

        if (!_defs.TryGetValue(key, out var def))
        {
            return null;
        }

        var rotation = def.CoordinateRotation;
        var bounds = def.Bounds.Max - def.Bounds.Min;
        var root = Il2.Go("MapRoot", typeof(RectTransform));
        root.transform.SetParent(holder, false);
        var rect = (RectTransform)root.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = DynamicMaps.Utils.MathUtils.GetRotatedRectangle(bounds, rotation);
        rect.localRotation = Quaternion.Euler(0f, 0f, rotation);

        var layers = Il2.Go("Layers", typeof(RectTransform));
        layers.transform.SetParent(root.transform, false);
        var markers = Il2.Go("Markers", typeof(RectTransform));
        markers.transform.SetParent(root.transform, false);
        var wanted = def.Layers.Values.Where(l => l.Level == def.DefaultLevel).ToList();
        if (wanted.Count == 0)
        {
            wanted = def.Layers.Values.Take(1).ToList();
        }

        foreach (var layer in def.Layers.Where(l => wanted.Contains(l.Value)))
        {
            // a picture of the layer that was made before is read at once; else it is made now from the svg (slow, once) and kept for the next time; an unknown map gets the grey copy of the picture
            var cached = CachePath(key, layer.Key);
            if (!System.IO.File.Exists(cached))
            {
                TryCache(layer.Value, cached);
            }

            var path = cached;
            if (grey && System.IO.File.Exists(cached))
            {
                path = cached.Substring(0, cached.Length - 4) + (flat ? "_flat.png" : "_grey.png");
                if (!System.IO.File.Exists(path) || System.IO.File.GetLastWriteTimeUtc(path) < System.IO.File.GetLastWriteTimeUtc(cached)) // a new bake makes the grey copy again
                {
                    MakeGrey(cached, path, flat);
                }
            }

            var use = layer.Value;
            if (System.IO.File.Exists(path))
            {
                use = new DynamicMaps.Data.MapLayerDef { Level = layer.Value.Level, ImagePath = path, TesselationIndex = layer.Value.TesselationIndex, ImageBounds = layer.Value.ImageBounds, GameBounds = layer.Value.GameBounds };
            }

            var created = DynamicMaps.UI.Components.MapLayer.Create(layers, layer.Key, use, -rotation);
            if (flat)
            {
                alpha *= GreyAlpha; // a map that is not known: only its silhouette, faint (author 2026-11-26, a test value)
            }
            else if (grey && path == cached)
            {
                alpha *= 0.45f; // no grey picture could be made: at least dim the svg
            }

            foreach (var graphic in created.GetComponentsInChildren<Graphic>(true))
            {
                graphic.color = new Color(graphic.color.r, graphic.color.g, graphic.color.b, graphic.color.a * alpha);
            }
        }

        // the picture fills the holder: the rectangle of the map, turned like the view of DynamicMaps, scaled to the size of the tile and centred on the middle of the map
        var lower = new Vector2(wanted.Min(l => l.ImageBounds.Min.x), wanted.Min(l => l.ImageBounds.Min.y));
        var upper = new Vector2(wanted.Max(l => l.ImageBounds.Max.x), wanted.Max(l => l.ImageBounds.Max.y));
        var extent = upper - lower;
        var radians = rotation * Mathf.Deg2Rad;
        var width = Mathf.Abs(extent.x * Mathf.Cos(radians)) + Mathf.Abs(extent.y * Mathf.Sin(radians));
        var height = Mathf.Abs(extent.x * Mathf.Sin(radians)) + Mathf.Abs(extent.y * Mathf.Cos(radians));
        var scale = Mathf.Min(size.x / Mathf.Max(width, 1f), size.y / Mathf.Max(height, 1f)) * 0.97f;
        rect.localScale = new Vector3(scale, scale, 1f);
        var middle = DynamicMaps.Utils.MathUtils.GetMidpoint(lower, upper);
        rect.anchoredPosition = -DynamicMaps.Utils.MathUtils.GetRotatedVector2(middle, rotation) * scale;
        return new Instance { Markers = (RectTransform)markers.transform, Scale = scale };
    }

    /// <summary>How strong the grey silhouette of an unknown map is drawn (25 % as a test, author 2026-11-26).</summary>
    private const float GreyAlpha = 0.25f;

    /// <summary>A grey copy of a picture: flat = the silhouette filled with one grey (the outline stays, the area inside is all the same grey; for maps that are not known yet), else a dark grey that keeps the shapes (known maps whose item is not in the case).</summary>
    private static void MakeGrey(string source, string target, bool flat)
    {
        try
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (!texture.LoadImage(System.IO.File.ReadAllBytes(source)))
            {
                return;
            }

            var pixels = texture.GetPixels32();
            for (var i = 0; i < pixels.Length; i++)
            {
                var p = pixels[i];
                if (flat)
                {
                    pixels[i] = p.a > 8 ? new Color32(150, 150, 150, 255) : new Color32(0, 0, 0, 0);
                    continue;
                }

                var lum = 0.299f * p.r + 0.587f * p.g + 0.114f * p.b;
                var g = (byte)Mathf.Clamp(38f + lum * 0.42f, 0f, 255f);
                pixels[i] = new Color32(g, g, g, p.a);
            }

            texture.SetPixels32(pixels);
            texture.Apply();
            System.IO.File.WriteAllBytes(target, texture.EncodeToPNG());
            UnityEngine.Object.Destroy(texture);
        }
        catch (Exception e)
        {
            Plugin.LogError("World map: the grey picture could not be made: " + e.Message);
        }
    }

    private static string CachePath(string key, string layer)
    {
        var safe = new string((key + "_" + layer).Select(c => char.IsLetterOrDigit(c) ? c : '_').ToArray());
        return System.IO.Path.Combine(BepInEx.Paths.CachePath, "FireWorx-PRO", "maps", safe + ".png");
    }

    /// <summary>
    /// Keeps the layer as a picture (author 2026-11-26: the svg maps take their time): the vector sprite of DynamicMaps is drawn into a texture (1024 wide) and saved as a png in the cache of BepInEx;
    /// when the drawing came out empty (no shader), nothing is kept. Delete the folder BepInEx/cache/FireWorx-PRO/maps to make the pictures anew.
    /// </summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void TryCache(DynamicMaps.Data.MapLayerDef def, string path)
    {
        try
        {
            var sprite = DynamicMaps.Utils.TextureUtils.GetOrLoadMapSprite(def);
            if (sprite == null)
            {
                return;
            }

            var size = def.ImageBounds.Max - def.ImageBounds.Min;
            var width = 1024;
            var height = Mathf.Clamp(Mathf.RoundToInt(width * size.y / Mathf.Max(size.x, 1f)), 64, 2048);
            var shader = Shader.Find("Unlit/Vector") ?? Shader.Find("Unlit/VectorGradient") ?? Shader.Find("UI/Default");
            if (shader == null)
            {
                Plugin.Log("World map: no vector shader to make the picture of " + def.ImagePath + ".");
                return;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var texture = RenderSprite(sprite, width, height, new Material(shader));
            if (texture == null)
            {
                return;
            }

            var opaque = texture.GetPixels32().Count(p => p.a > 8);
            if (opaque < width * height / 200)
            {
                Plugin.Log("World map: the picture of " + def.ImagePath + " came out empty (" + opaque + " pixels), not kept.");
                UnityEngine.Object.Destroy(texture);
                return;
            }

            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            System.IO.File.WriteAllBytes(path, texture.EncodeToPNG());
            UnityEngine.Object.Destroy(texture);
            Plugin.Log("World map: the picture of " + def.ImagePath + " kept (" + width + " x " + height + ", " + watch.ElapsedMilliseconds + " ms) in " + path + ".");
        }
        catch (Exception e)
        {
            Plugin.LogError("World map: the picture of " + def.ImagePath + " could not be kept: " + e);
        }
    }

    /// <summary>
    /// The sprite drawn into a texture, like VectorUtils.RenderSpriteToTexture2D but without its hidden shader (Hidden/VectorDemultiply is stripped from the game, its blit failed with a missing
    /// material): the sprite is drawn with the material given, the antialiasing is resolved with a plain blit, and the premultiplied colours are divided by the alpha on the CPU.
    /// </summary>
    private static Texture2D RenderSprite(Sprite sprite, int width, int height, Material mat)
    {
        var previous = RenderTexture.active;
        var desc = new RenderTextureDescriptor(width, height, RenderTextureFormat.ARGB32, 0) { msaaSamples = 4, sRGB = QualitySettings.activeColorSpace == ColorSpace.Linear };
        var multi = RenderTexture.GetTemporary(desc);
        RenderTexture.active = multi;
        GL.Clear(true, true, Color.clear);
        Unity.VectorGraphics.VectorUtils.RenderSprite(sprite, mat);
        desc.msaaSamples = 1;
        var plain = RenderTexture.GetTemporary(desc);
        Graphics.Blit(multi, plain);
        RenderTexture.ReleaseTemporary(multi);
        RenderTexture.active = plain;
        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        texture.ReadPixels(new Rect(0f, 0f, width, height), 0, 0);
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(plain);
        var pixels = texture.GetPixels32();
        for (var i = 0; i < pixels.Length; i++)
        {
            var a = pixels[i].a;
            if (a > 0 && a < 255)
            {
                pixels[i].r = (byte)Mathf.Min(255, pixels[i].r * 255 / a);
                pixels[i].g = (byte)Mathf.Min(255, pixels[i].g * 255 / a);
                pixels[i].b = (byte)Mathf.Min(255, pixels[i].b * 255 / a);
            }
        }

        texture.SetPixels32(pixels);
        texture.Apply();
        return texture;
    }

    internal static Sprite DotSprite() => Dot();

    private static Sprite Dot()
    {
        if (_dot != null)
        {
            return _dot;
        }

        const int n = 32;
        var texture = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f));
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(n / 2f - d)));
            }
        }

        texture.Apply();
        return _dot = Sprite.Create(texture, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 1f);
    }

    /// <summary>The transit markers of the map data of DynamicMaps ("Transit to ..."): the text and the place (world x, height, world z) of each.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static List<(string Text, Vector3 World)> TransitMarkers(string key)
    {
        if (_defs == null)
        {
            LoadDefs();
        }

        var result = new List<(string, Vector3)>();
        if (_defs.TryGetValue(key, out var def) && def.StaticMarkers != null)
        {
            foreach (var m in def.StaticMarkers.Where(m => m != null && m.Category == "Transit"))
            {
                result.Add((m.Text, new Vector3(m.Position.x, m.Position.z, m.Position.y))); // map data: x, z of the world and the height last
            }
        }

        return result;
    }

    /// <summary>The exits of the map data of DynamicMaps (the categories Extract and Secret): the text and the place of each, for the debug map.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    internal static List<(string Text, Vector3 World)> ExitMarkers(string key)
    {
        if (_defs == null)
        {
            LoadDefs();
        }

        var result = new List<(string, Vector3)>();
        if (_defs.TryGetValue(key, out var def) && def.StaticMarkers != null)
        {
            foreach (var m in def.StaticMarkers.Where(m => m != null && (m.Category == "Extract" || m.Category == "Secret")))
            {
                result.Add((m.Text, new Vector3(m.Position.x, m.Position.z, m.Position.y)));
            }
        }

        return result;
    }

    /// <summary>A round dot of the size (in pixels of the tile) at a world position (map coordinates x, z).</summary>
    internal static Vector3 AddDot(Instance map, Vector3 world, Color color, float pixels) => AddDot(map, world, color, pixels, out _);

    internal static Vector3 AddDot(Instance map, Vector3 world, Color color, float pixels, out Image dot)
    {
        var go = Il2.Go("Point", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(map.Markers, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(world.x, world.z);
        var side = pixels / Mathf.Max(map.Scale, 0.0001f);
        rect.sizeDelta = new Vector2(side, side);
        var image = go.GetComponent<Image>();
        image.sprite = Dot();
        image.color = color;
        image.raycastTarget = false;
        var outline = go.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
        outline.effectDistance = new Vector2(1.5f, 1.5f) / Mathf.Max(map.Scale, 0.0001f);
        go.AddComponent<DotKeepsSize>();
        dot = image;
        return rect.position;
    }
}
#else
/// <summary>SPT 5.0: the maps shipped with PRO (<see cref="ProMaps"/>, no DynamicMaps): the small copy of the main floor of each map, grey or as a silhouette when asked.</summary>
internal static class WorldMapMaps
{
    internal sealed class Instance
    {
        public RectTransform Markers;
        public float Scale;
    }

    private static Sprite _dot;

    /// <summary>The map of this key in the holder (the main floor, turned like the map is shown, scaled to fill the holder); null when PRO has no picture of it.</summary>
    internal static Instance Build(RectTransform holder, string key, Vector2 size, float alpha, bool grey = false, bool flat = false)
    {
        var def = ProMaps.Get(key);
        if (def == null)
        {
            return null;
        }

        var root = Il2.Go("MapRoot", typeof(RectTransform));
        root.transform.SetParent(holder, false);
        var rect = (RectTransform)root.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = ProMaps.Rotated(def.Max - def.Min, def.Rotation);
        rect.localRotation = Quaternion.Euler(0f, 0f, def.Rotation);
        var layers = Il2.Go("Layers", typeof(RectTransform));
        layers.transform.SetParent(root.transform, false);
        var markers = Il2.Go("Markers", typeof(RectTransform));
        markers.transform.SetParent(root.transform, false);
        var wanted = def.Layers.Where(l => l.Level == def.DefaultLevel && l.Building == null).ToList(); // not the floors of single buildings (MapBake)
        if (wanted.Count == 0)
        {
            wanted = def.Layers.Take(1).ToList();
        }

        if (flat)
        {
            alpha *= GreyAlpha; // a map that is not known: only its silhouette, faint
        }

        foreach (var layer in wanted)
        {
            var variant = flat ? "small_flat" : grey ? "small_grey" : "small";
            var image = ProMaps.AddLayer(layers.transform, def, layer, variant);
            if (image != null)
            {
                image.color = new Color(1f, 1f, 1f, alpha);
                if (!flat && layer.Aligned && layer.Small != null)
                {
                    Fogged(image, key, layer, layer.Small.Substring(0, layer.Small.Length - 4) + variant.Substring(5) + ".png");
                }
            }
        }

        // the picture fills the holder: the rectangle of the map, turned, scaled to the size of the tile and centred on the middle of the map
        var lower = new Vector2(wanted.Min(l => l.Min.x), wanted.Min(l => l.Min.y));
        var upper = new Vector2(wanted.Max(l => l.Max.x), wanted.Max(l => l.Max.y));
        var turned = ProMaps.Rotated(upper - lower, def.Rotation);
        var scale = Mathf.Min(size.x / Mathf.Max(turned.x, 1f), size.y / Mathf.Max(turned.y, 1f)) * 0.97f;
        rect.localScale = new Vector3(scale, scale, 1f);
        rect.anchoredPosition = -ProMaps.Turn((lower + upper) / 2f, def.Rotation) * scale;
        return new Instance { Markers = (RectTransform)markers.transform, Scale = scale };
    }

    /// <summary>How strong the grey silhouette of an unknown map is drawn.</summary>
    private const float GreyAlpha = 0.25f;

    /// <summary>The fogged pictures made, one a map and kind (the old one goes when a new one is made).</summary>
    private static readonly Dictionary<string, (LiveMap.SeenPlaces Seen, Texture2D Texture)> FoggedPictures = new Dictionary<string, (LiveMap.SeenPlaces, Texture2D)>(StringComparer.OrdinalIgnoreCase);

    private static readonly Color32 Fog = new Color32(10, 11, 12, 255);

    /// <summary>
    /// The bake of a map only where it was seen (author 2026-12-14: the world map showed the whole bake, "es soll immer den aktuellen stand anzeigen"): the rest of the map black like the
    /// fog of the raid map, around it transparent. The picture is put in when what was seen is known (the map of this raid at once, another one from the server).
    /// </summary>
    private static void Fogged(Image image, string key, ProMaps.Layer layer, string file)
    {
        var path = System.IO.Path.Combine(ProMaps.Folder, file);
        if (!System.IO.File.Exists(path))
        {
            return;
        }

        var wanted = image.color;
        image.color = new Color(wanted.r, wanted.g, wanted.b, 0f); // nothing of the whole bake shows before
        LiveMap.SeenOf(key, seen =>
        {
            if (image == null)
            {
                return;
            }

            try
            {
                var cacheKey = key + "|" + file;
                if (FoggedPictures.TryGetValue(cacheKey, out var made) && made.Seen == seen && made.Texture != null)
                {
                    image.sprite = Sprite.Create(made.Texture, new Rect(0f, 0f, made.Texture.width, made.Texture.height), new Vector2(0.5f, 0.5f), 100f); // nothing new seen: the same picture
                    image.color = wanted;
                    return;
                }

                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!texture.LoadImage(System.IO.File.ReadAllBytes(path)))
                {
                    UnityEngine.Object.Destroy(texture);
                    return;
                }

                var w = texture.width;
                var h = texture.height;
                var pixels = texture.GetPixels32();
                var size = layer.Max - layer.Min;
                var shown = 0;
                for (var y = 0; y < h; y++)
                {
                    for (var x = 0; x < w; x++)
                    {
                        var i = y * w + x;
                        if (pixels[i].a == 0)
                        {
                            continue;
                        }

                        var at = layer.Min + new Vector2((x + 0.5f) / w * size.x, (y + 0.5f) / h * size.y);
                        if (seen.At(at))
                        {
                            shown++;
                        }
                        else
                        {
                            pixels[i] = Fog;
                        }
                    }
                }

                texture.SetPixels32(pixels);
                texture.Apply(false, true);
                texture.hideFlags = HideFlags.HideAndDontSave;
                if (made.Texture != null)
                {
                    UnityEngine.Object.Destroy(made.Texture);
                }

                FoggedPictures[cacheKey] = (seen, texture);
                image.sprite = Sprite.Create(texture, new Rect(0f, 0f, w, h), new Vector2(0.5f, 0.5f), 100f);
                image.color = wanted;
                Plugin.Log("TEST world map: " + key + " shown as far as seen (" + (shown * 100L / Math.Max(1, w * h)) + " % of the picture), the rest under fog - ok.");
            }
            catch (Exception e)
            {
                Plugin.LogError("World map: the fogged picture of " + key + ": " + e.Message);
            }
        });
    }

    internal static Sprite DotSprite() => Dot();

    private static Sprite Dot()
    {
        if (_dot != null)
        {
            return _dot;
        }

        const int n = 32;
        var texture = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
        for (var y = 0; y < n; y++)
        {
            for (var x = 0; x < n; x++)
            {
                var d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(n / 2f, n / 2f));
                texture.SetPixel(x, y, new Color(1f, 1f, 1f, Mathf.Clamp01(n / 2f - d)));
            }
        }

        texture.Apply();
        return _dot = Sprite.Create(texture, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 1f);
    }

    /// <summary>The transit markers of the map data ("Transit to ..."): the text and the place (world x, height, world z) of each.</summary>
    internal static List<(string Text, Vector3 World)> TransitMarkers(string key) =>
        ProMaps.Get(key)?.Markers.Where(m => m.Category == "Transit").Select(m => (m.Text, m.World)).ToList() ?? new List<(string Text, Vector3 World)>();

    /// <summary>The exits of the map data (the categories Extract and Secret), for the debug map.</summary>
    internal static List<(string Text, Vector3 World)> ExitMarkers(string key) =>
        ProMaps.Get(key)?.Markers.Where(m => m.Category == "Extract" || m.Category == "Secret").Select(m => (m.Text, m.World)).ToList() ?? new List<(string Text, Vector3 World)>();

    /// <summary>A round dot of the size (in pixels of the tile) at a world position (map coordinates x, z).</summary>
    internal static Vector3 AddDot(Instance map, Vector3 world, Color color, float pixels) => AddDot(map, world, color, pixels, out _);

    internal static Vector3 AddDot(Instance map, Vector3 world, Color color, float pixels, out Image dot)
    {
        var go = Il2.Go("Point", typeof(RectTransform), typeof(Image));
        go.transform.SetParent(map.Markers, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.anchoredPosition = new Vector2(world.x, world.z);
        var side = pixels / Mathf.Max(map.Scale, 0.0001f);
        rect.sizeDelta = new Vector2(side, side);
        var image = go.GetComponent<Image>();
        image.sprite = Dot();
        image.color = color;
        image.raycastTarget = false;
        var outline = go.AddComponent<Outline>();
        outline.effectColor = new Color(0f, 0f, 0f, 0.9f);
        outline.effectDistance = new Vector2(1.5f, 1.5f) / Mathf.Max(map.Scale, 0.0001f);
        go.AddComponent<DotKeepsSize>();
        dot = image;
        return rect.position;
    }
}
#endif
