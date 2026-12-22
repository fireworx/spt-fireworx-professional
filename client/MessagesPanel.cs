// Window style adapted from ZeroMenuTime's hideout panel (https://github.com/r2rka1/ZeroMenuTime),
// MIT License, Copyright (c) 2026 r2rka1.
using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The "Read messages" window: senders on the left (what you sent to the hideout is one entry),
/// the items they hold on the right with the game's own item pictures. Items are taken one by one
/// or all at once into the carried inventory.
/// </summary>
public static class MessagesPanel
{
    private const string CanvasName = "Openworld messages panel";

    /// <summary>All text of the window is drawn at this share of its design size.</summary>
    private const float TextScale = 0.75f;

    internal static readonly Color Ink = new Color32(231, 229, 212, 255);
    internal static readonly Color Dim = new Color32(231, 229, 212, 140);
    internal static readonly Color Gold = new Color32(197, 160, 72, 255);

    /// <summary>One line in the window: an item and what pressing its button does.</summary>
    public sealed class Row
    {
        public EFT.InventoryLogic.Item Item;
        public string Label;
        /// <summary>A label that counts (a time that runs): asked four times a second while the window is open, instead of Label.</summary>
        public Func<string> Live;
        /// <summary>The seconds that are left of Live: when they run out the window reads its state again once.</summary>
        public Func<int> LiveLeft;
        public string Note;
        /// <summary>Button text of this line; the window's verb when empty.</summary>
        public string Verb;
        /// <summary>True keeps the line out of the "all" button (an unload next to loads, say).</summary>
        public bool NoBulk;
        public Func<System.Threading.Tasks.Task<bool>> Act;
        /// <summary>A second button next to the first (TAKE ONE and TAKE ALL).</summary>
        public Func<System.Threading.Tasks.Task<bool>> Act2;
        public string Verb2;
        /// <summary>Instead of Act2/Act: any number of buttons (TAKE 1, 2, 5, 10, ALL), left to right.</summary>
        public List<(string Verb, Func<System.Threading.Tasks.Task<bool>> Act)> Buttons;
        /// <summary>Tiles only: an arrow laid over the picture (true up, false down).</summary>
        public bool? Arrow;
        /// <summary>Tiles only: with it the picture is split by a diagonal, Item top left and this one bottom right.</summary>
        public EFT.InventoryLogic.Item Item2;
        /// <summary>Tiles only: a letter symbol instead of an item picture.</summary>
        public bool Letter;
        public bool Map;
        public Func<Sprite> Portrait;
        public bool Blank;
        /// <summary>A line that can be opened (READ / CLOSE): the builder draws its content under the line; DetailKey tells which line is open (it survives a reload of the list).</summary>
        public Action<RectTransform> Detail;
        public string DetailKey;
        public EFT.InventoryLogic.Item[] Quad;
        /// <summary>Quad only: a thin frame (green / red) around each of the four pictures; null entries have none.</summary>
        public Color?[] QuadFrames;
        /// <summary>A colour laid under the whole line (a quest that can be handed in: greenish).</summary>
        public Color? Back;
        /// <summary>False draws the line in red (a missing requirement). A line with no Act has no button.</summary>
        public bool Good = true;
    }

    /// <summary>One entry of the left column and the rows it holds.</summary>
    public sealed class Group
    {
        public string Name;
        /// <summary>Stays the same when the name changes (a station's level); the name is used when null.</summary>
        public string Key;
        public List<Row> Rows = new List<Row>();
        /// <summary>A button over the rows (BUILD).</summary>
        public Func<System.Threading.Tasks.Task<bool>> Action;
        public string ActionLabel;
        public bool ActionEnabled = true;
        /// <summary>An optional second button next to the first one.</summary>
        public Func<System.Threading.Tasks.Task<bool>> Action2;
        public string Action2Label;
        public bool Action2Enabled = true;
        /// <summary>The text filter does not look at the name of this group (the "All" entry).</summary>
        public bool NoNameMatch;
        /// <summary>A colour for its entry in the left column (e.g. green: can be built).</summary>
        public Color? Tint;
        /// <summary>A thin frame around its entry in the left column (e.g. green: all is well, red: something is missing).</summary>
        public Color? Frame;

        /// <summary>Set: the group is shown as a board of tiles joined by lines instead of rows.</summary>
        public List<Tile> Tiles;
        /// <summary>Set: the rows are drawn like a stash - each item picture as big as its cells, packed together, the name only on hover (the hand-in window, author 2026-12-11).</summary>
        public bool ItemGrid;
        public List<Link> Links = new List<Link>();

        public string Id => Key ?? Name;
    }

    /// <summary>A zone of a board: it covers one or more cells (Row 0 to 4 from the top, Column 0 to 3 from the left).</summary>
    public sealed class Tile
    {
        public string Id, Title, Sub;
        public List<(int Row, int Col)> Cells = new List<(int, int)>();
        public Color? Tint, Frame;
        public bool Dashed;
        public Func<System.Threading.Tasks.Task<bool>> Act;
    }

    /// <summary>A line between two tiles of a board (by Id).</summary>
    public sealed class Link
    {
        public string A, B;
        public bool Hot;
        public Color32? Tint;
        public bool Dashed;
    }

    private static GameObject _canvas;
    private static List<Group> _groups;
    private static string _selected, _title, _verb, _side;
    private static Func<System.Threading.Tasks.Task<List<Group>>> _reload;
    private static bool _busy;
    private static int _generation; // counts openings and closings: what an action started in a panel that is gone must not build it again
    private static TMP_FontAsset _font;
    private static string _filter = "";
    private const int RenderMax = 300;
    private static bool _refocus;

    private static bool Match(Row row)
    {
        if (string.IsNullOrEmpty(_filter))
        {
            return true;
        }

        // several terms separated by commas: any of them (author 2026-11-27, as in StashSearch)
        foreach (var raw in _filter.Split(','))
        {
            var term = raw.Trim();
            if (term.Length > 0 && ((row.Label ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0 || (row.Note ?? "").IndexOf(term, StringComparison.OrdinalIgnoreCase) >= 0))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Shown(Group group)
    {
        return string.IsNullOrEmpty(_filter)
               || (!group.NoNameMatch && (group.Name ?? "").IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0)
               || group.Rows.Any(Match);
    }

    /// <summary>The rows of a group that the text filter lets through (all of them if the group's name matches).</summary>
    private static IEnumerable<Row> Visible(Group group)
    {
        var nameMatches = !group.NoNameMatch && !string.IsNullOrEmpty(_filter) && (group.Name ?? "").IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0;
        return nameMatches ? group.Rows : group.Rows.Where(Match);
    }

    private static bool _all = true;
    private static bool _tiles;
    private static string _headerLabel2, _headerLabel3;
    private static Func<System.Threading.Tasks.Task<bool>> _headerAction3;
    private static Func<System.Threading.Tasks.Task<bool>> _headerAction2;
    private static string _headerLabel;
    private static Func<System.Threading.Tasks.Task<bool>> _headerAction;

    public static bool IsOpen => _canvas != null;

    /// <summary>Set after Open: a click on a group button asks the reload again and redraws only if the rows changed.</summary>
    public static bool AutoRefresh;
    private static string _signature;

    private static string Signature(List<Group> groups)
    {
        return groups == null ? "" : string.Join("|", groups.Select(g => g.Id + ":" + string.Join(",", g.Rows.Select(r => (r.Label ?? "") + (r.Note ?? "")))));
    }

    private static async void Refresh()
    {
        if (_busy || _reload == null)
        {
            return;
        }

        _busy = true;
        var panel = _generation;
        var changed = false;
        try
        {
            var fresh = await _reload();
            if (fresh != null && _canvas != null && Signature(fresh) != _signature)
            {
                _groups = fresh;
                changed = true;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages panel: refresh failed: " + e.Message);
        }

        _busy = false;
        if (changed && _canvas != null && panel == _generation)
        {
            Cleanup();
            Build();
        }
    }

    /// <summary>True for the picture menu of a zone (the only window with tiles).</summary>
    public static bool IsMainMenu => _canvas != null && _tiles;

    /// <summary>Escape in a window that is not the zone menu goes back with this instead of closing (null: closes).</summary>
    public static Action BackHandler;

    /// <summary>Set before Open: the panel is drawn inside this node (embedded in another window, as the hideout menu does) instead of in a window of its own. Stays until <see cref="EndEmbed"/>.</summary>
    internal static RectTransform Host;

    private static RectTransform _hostRect;

    internal static bool Embedded => _hostRect != null;

    /// <summary>The embedding is over: the panel closes and the next Open makes a window of its own again.</summary>
    internal static void EndEmbed()
    {
        Close();
        _hostRect = null;
        Host = null;
    }

    public static void Open(string title, string side, string verb, List<Group> groups,
        Func<System.Threading.Tasks.Task<List<Group>>> reload = null, bool all = true,
        string headerLabel = null, Func<System.Threading.Tasks.Task<bool>> headerAction = null, bool tiles = false,
        string headerLabel2 = null, Func<System.Threading.Tasks.Task<bool>> headerAction2 = null,
        string headerLabel3 = null, Func<System.Threading.Tasks.Task<bool>> headerAction3 = null)
    {
        _generation++;
        _openDetail = null;
        _headerLabel3 = headerLabel3;
        _headerAction3 = headerAction3;
        _tiles = tiles;
        _headerLabel2 = headerLabel2;
        _headerAction2 = headerAction2;
        _headerLabel = headerLabel;
        _headerAction = headerAction;
        _reload = reload;
        _all = all;
        _title = title;
        _side = side;
        _verb = verb;
        _groups = groups;
        _filter = "";
        _refocus = false;
        AutoRefresh = false;
        _selected = groups.Select(g => g.Id).FirstOrDefault();
        _busy = false;
        if (Host != null)
        {
            _hostRect = Host;
            Host = null;
        }

        Build();
        MenuStack.Push((Embedded ? "view " : "window ") + title, RefreshNow);
        if (!Embedded)
        {
            LockInput(true);
            Listen(true);
        }
    }

    /// <summary>The menu stack asks for an update: the list is read again (if it has a way to).</summary>
    internal static void RefreshNow()
    {
        if (_canvas != null && _reload != null)
        {
            Refresh();
        }
    }

    public static void Close()
    {
        _generation++;
        if (_canvas != null)
        {
            MenuStack.Pop((Embedded ? "view " : "window ") + _title);
            UnityEngine.Object.Destroy(_canvas);
            _canvas = null;
            // over our own window the mouse and the input stay as that window has them: given back here, nothing of it could be clicked any more (author 2026-12-05, Transit Editor after NEEDS)
            if (!Embedded && !VStash.IsOpen)
            {
                LockInput(false);
                Listen(false);
            }
        }

        _groups = null;
        _reload = null;
        AutoRefresh = false;
        ConfirmYes = null;
        ConfirmNo = null;
        MailCounts.Refresh(); // the counts of the menu behind (unread messages and so on) are asked again
    }

    /// <summary>A question window: Y, J or Enter answer yes, N or Escape answer no (set after Open, cleared on Close).</summary>
    public static Action ConfirmYes, ConfirmNo;

    /// <summary>Columns of the picture tiles.</summary>
    public static int TileColumns = 3;

    private static bool _ignoreLogged;

    /// <summary>
    /// Typing in the filter must not trigger the game's keys: every static "SetIgnoreInput..." switch of the player owner
    /// that takes one bool is set while the window is open (found by name, so a changed game version does not break the build).
    /// </summary>
    /// <summary>The game's keys and movement are ignored (or not) without a window.</summary>
    internal static void LockInput(bool on)
    {
        // both only with a character (see IgnoreGameInput); what was switched on is switched off again
        if (on ? GamePlayerOwner.MyPlayer != null : _dialogIgnored)
        {
            _dialogIgnored = on;
            GamePlayerOwner.SetIgnoreInputInNPCDialog(on);
        }

        IgnoreGameInput(on);
    }

    private static bool _inputIgnored, _dialogIgnored;

    internal static void IgnoreGameInput(bool on)
    {
        // in the main menu there is no character whose keys could be held back, and the switches then throw in every frame (456 errors while the mod settings were open, 2026-12-01)
        if (on ? GamePlayerOwner.MyPlayer == null : !_inputIgnored)
        {
            return;
        }

        _inputIgnored = on;
        try
        {
            foreach (var method in typeof(GamePlayerOwner).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static))
            {
                if (!method.Name.StartsWith("SetIgnoreInput", StringComparison.Ordinal) || method.Name == "SetIgnoreInputInNPCDialog")
                {
                    continue;
                }

                var parameters = method.GetParameters();
                if (parameters.Length == 1 && parameters[0].ParameterType == typeof(bool))
                {
                    method.Invoke(null, new object[] { on });
                    if (!_ignoreLogged)
                    {
                        Plugin.Log("Messages panel: also switching " + method.Name + ".");
                    }
                }
            }

            _ignoreLogged = true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages panel: could not switch the game's input: " + e.Message);
        }
    }

    private static void Listen(bool on)
    {
        try
        {
            UIEventSystem.Instance.SetTemporaryStatus(UIEventSystem.EInputEnabler.Notes | UIEventSystem.EInputEnabler.Console, on);
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages panel: could not switch the interface's mouse: " + e.Message);
        }
    }

    /// <summary>The frame in which a window of this panel answered Escape (the inventory must not close with it).</summary>
    public static int EscapeFrame;

    /// <summary>Every frame (Update): Escape closes.</summary>
    public static void Tick()
    {
        if (ModHelp.IsOpen)
        {
            return; // the help over the window takes Escape
        }

        if (_canvas == null || Embedded)
        {
            return; // an embedded panel is run by its host (Escape, input)
        }

        if (GamePlayerOwner.MyPlayer == null)
        {
            Close();
        }
        else if (ConfirmYes != null && (Input.GetKeyDown(KeyCode.Y) || Input.GetKeyDown(KeyCode.J) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)))
        {
            var yes = ConfirmYes;
            yes();
        }
        else if (ConfirmNo != null && (Input.GetKeyDown(KeyCode.N) || Input.GetKeyDown(KeyCode.Escape)))
        {
            EscapeFrame = Time.frameCount;
            var no = ConfirmNo;
            no();
        }
        else if (Input.GetKeyDown(KeyCode.Escape))
        {
            EscapeFrame = Time.frameCount;
            if (!_tiles && BackHandler != null)
            {
                BackHandler();
            }
            else
            {
                Close();
            }
        }
    }


    private static async void Do(Group group, Row row, Func<System.Threading.Tasks.Task<bool>> act = null)
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        var panel = _generation;
        try
        {
            if (await (act ?? row.Act)())
            {
                group.Rows.Remove(row);
            }
        }
        finally
        {
            await Finish(panel);
        }
    }

    private static async void DoGroupAction(Group group)
    {
        if (_busy || group.Action == null)
        {
            return;
        }

        _busy = true;
        var panel = _generation;
        try
        {
            await group.Action();
        }
        finally
        {
            await Finish(panel);
        }
    }

    private static async void DoAll()
    {
        if (_busy)
        {
            return;
        }

        _busy = true;
        var panel = _generation;
        try
        {
            var group = _groups.FirstOrDefault(g => g.Id == _selected);
            foreach (var row in group == null ? new Row[0] : Visible(group).Where(r => r.Act != null && !r.NoBulk).ToArray())
            {
                if (!await row.Act())
                {
                    return; // no room (or an error): the rest stays
                }

                group.Rows.Remove(row);
            }
        }
        finally
        {
            await Finish(panel);
        }
    }

    /// <summary>The drawn lines of the list (row to its line, its text and the note above it): an action may change or take out only its own line.</summary>
    private static readonly Dictionary<Row, (GameObject Line, TMP_Text Text, GameObject Note)> Drawn = new Dictionary<Row, (GameObject, TMP_Text, GameObject)>();
    private static bool _keep;

    /// <summary>Called from an action: the window is not built again after it (the action changed its line itself with <see cref="SetLabel"/> or <see cref="DropRow"/>; author 2026-12-13: deleting in the debug menu drew it all anew).</summary>
    internal static void KeepAsIs() => _keep = true;

    /// <summary>Changes the text of a drawn line in place.</summary>
    internal static void SetLabel(Row row, string label)
    {
        row.Label = label;
        if (Drawn.TryGetValue(row, out var drawn) && drawn.Text != null)
        {
            drawn.Text.text = label;
        }
    }

    /// <summary>Takes a line out of its list and off the window (its note too when no other line stands under it); the rest stays as it is.</summary>
    internal static void DropRow(Row row)
    {
        foreach (var group in _groups ?? new List<Group>())
        {
            group.Rows.Remove(row);
        }

        if (!Drawn.TryGetValue(row, out var drawn))
        {
            return;
        }

        Drawn.Remove(row);
        if (drawn.Line != null)
        {
            UnityEngine.Object.Destroy(drawn.Line);
        }

        if (drawn.Note != null && !Drawn.Values.Any(d => d.Note == drawn.Note))
        {
            UnityEngine.Object.Destroy(drawn.Note);
        }
    }

    private static async System.Threading.Tasks.Task Finish(int panel)
    {
        if (_keep)
        {
            _keep = false;
            _busy = false;
            MenuStack.Changed();
            return;
        }

        // the panel was closed or replaced while the action ran (sleeping draws the whole window anew, author 2026-12-05: afterwards nothing reacted): nothing is built again
        if (panel != _generation)
        {
            _busy = false;
            MenuStack.Changed();
            return;
        }

        try
        {
            if (_reload != null)
            {
                var fresh = await _reload();
                if (fresh != null)
                {
                    _groups = fresh;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages panel: reload failed: " + e.Message);
        }

        _busy = false;
        if (panel != _generation)
        {
            return;
        }

        Cleanup();
        Build();
        MenuStack.Changed(); // every action of a window may change what the menus behind it show (a station switched, the generator, a craft, a message ...)
    }

    private static void Cleanup()
    {
        if (_groups == null)
        {
            return;
        }

        if (_reload == null)
        {
            _groups.RemoveAll(g => g.Rows.Count == 0);
        }

        if (_selected == null || !_groups.Any(g => g.Id == _selected))
        {
            _selected = _groups.Select(g => g.Id).FirstOrDefault();
        }
    }

    // ---------------------------------------------------------------- building the window

    private static void Build()
    {
        if (_groups == null)
        {
            return;
        }

        _signature = Signature(_groups);

        var scrollPos = 1f;
        var leftPos = 1f;
        if (_canvas != null)
        {
            var olds = _canvas.GetComponentsInChildren<ScrollRect>();
            if (olds.Length > 0)
            {
                leftPos = olds[0].verticalNormalizedPosition;
                scrollPos = olds[olds.Length - 1].verticalNormalizedPosition;
            }

            UnityEngine.Object.Destroy(_canvas);
        }

        RectTransform column;
        if (Embedded)
        {
            var root = Node(_hostRect, "embedded panel");
            Stretch(root);
            _canvas = root.gameObject;
            column = root;
            Vertical(column, 12f, new RectOffset(0, 0, 0, 0));
        }
        else
        {
        var stale = GameObject.Find(CanvasName);
        if (stale != null)
        {
            UnityEngine.Object.Destroy(stale);
        }

        _canvas = Ui.Canvas(CanvasName, 75); // above our own window and the world map in it (the window of a way's needs lay behind the Transit Editor, 2026-12-05)

        var veil = Node(_canvas.transform, "veil");
        Stretch(veil);
        veil.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);

        var window = Node(_canvas.transform, "window");
        window.anchorMin = window.anchorMax = window.pivot = new Vector2(0.5f, 0.5f);
        window.sizeDelta = new Vector2(1180f, 760f);
        window.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 255); // fully opaque: the text of the pocket menu behind showed through at 245
        var edge = Node(window, "edge");
        edge.anchorMin = new Vector2(0f, 1f);
        edge.anchorMax = new Vector2(1f, 1f);
        edge.pivot = new Vector2(0.5f, 1f);
        edge.sizeDelta = new Vector2(0f, 3f);
        edge.gameObject.AddComponent<Image>().color = Gold;

        column = Node(window, "column");
        Stretch(column);
        Vertical(column, 18f, new RectOffset(36, 36, 30, 26));
        }

        var head = Node(column, "head");
        Horizontal(head, 16f);
        if (!Embedded)
        {
            var title = Text(head, _title, 40f, Ink, true);
            title.characterSpacing = 4f;
            title.enableWordWrapping = false;
            var helpHere = ModHelp.Has(_title);
            Flexible(title.gameObject, helpHere ? 0f : 1f, 0f);
            title.gameObject.GetComponent<LayoutElement>().minWidth = 40f * _title.Length * 0.7f + 20f;
            if (helpHere)
            {
                // the "?" next to the title: the explanation of this window (the handbook of the mod, author 2026-11-29)
                var shownTitle = _title;
                Button(head, "?", () => ModHelp.Show(shownTitle), true, 56f, false);
                var helpSpace = Node(head, "help space");
                Flexible(helpSpace.gameObject, 1f, 0f);
            }
        }
        else
        {
            var space = Node(head, "space");
            Flexible(space.gameObject, 1f, 0f);
        }
        if (_headerAction != null)
        {
            Button(head, _headerLabel, () => DoGroupAction(new Group { Action = _headerAction }), !_busy, 150f, false);
        }

        if (_headerAction3 != null)
        {
            Button(head, _headerLabel3, () => DoGroupAction(new Group { Action = _headerAction3 }), !_busy, 150f, false);
        }

        if (_headerAction2 != null)
        {
            Button(head, _headerLabel2, () => DoGroupAction(new Group { Action = _headerAction2 }), !_busy, 150f, false);
        }

        if (!_tiles)
        {
            Filter(head, 260f);
        }

        if (!Embedded)
        {
            Button(head, "CLOSE  [ESC]", Close, true, 190f, false);
        }

        var body = Node(column, "body");
        Horizontal(body, 34f).childAlignment = TextAnchor.UpperLeft;
        Flexible(body.gameObject, 1f, 1f);

        // left: the senders
        var left = Node(body, "left");
        Vertical(left, 8f, new RectOffset(0, 0, 0, 0));
        Fixed(left.gameObject, 330f);
        Heading(left, _side);
        _leftList = Scroll(left);
        left.gameObject.SetActive(!_tiles && !(Embedded && _groups.Count <= 1)); // pictures need no list of senders; an embedded panel with one group needs no list either

        // right: what they hold
        var right = Node(body, "right");
        Vertical(right, 10f, new RectOffset(0, 0, 0, 0));
        Flexible(right.gameObject, 1f, 1f);
        _top = Node(right, "top");
        Horizontal(_top, 12f);
        _content = Scroll(right);
        Fill();

        var scrolls = _canvas.GetComponentsInChildren<ScrollRect>();
        if (scrolls.Length > 0)
        {
            Canvas.ForceUpdateCanvases();
            scrolls[0].verticalNormalizedPosition = Mathf.Clamp01(leftPos);
            scrolls[scrolls.Length - 1].verticalNormalizedPosition = Mathf.Clamp01(scrollPos);
        }
    }

    private static RectTransform _leftList, _top, _content;

    private static void Clear(RectTransform rect)
    {
        for (var i = rect.childCount - 1; i >= 0; i--)
        {
            var child = rect.GetChild(i);
            child.SetParent(null, false);
            UnityEngine.Object.Destroy(child.gameObject);
        }
    }

    /// <summary>Fills the two lists. Typing in the filter only refills them, so the text box keeps its focus.</summary>
    private static string _openDetail;

    private static void Fill()
    {
        if (_groups == null || _leftList == null)
        {
            return;
        }

        Clear(_leftList);
        Clear(_top);
        Clear(_content);
        Drawn.Clear();

        if (!_groups.Any(g => g.Id == _selected && Shown(g)))
        {
            _selected = _groups.Where(Shown).Select(g => g.Id).FirstOrDefault() ?? _selected;
        }

        foreach (var group in _groups.Where(Shown))
        {
            var key = group.Id;
            Button(_leftList, group.Name.ToUpperInvariant() + (_reload == null ? "  " + Visible(group).Count() : ""), () =>
            {
                _selected = key;
                Build();
                if (AutoRefresh)
                {
                    Refresh();
                }
            }, true, 316f, key == _selected, group.Tint, group.Frame);
        }

        var mine = _groups.FirstOrDefault(g => g.Id == _selected && Shown(g));
        var heading = Text(_top, (mine?.Name ?? "").ToUpperInvariant(), 22f, Gold, true);
        heading.characterSpacing = 5f;
        Flexible(heading.gameObject, 1f, 0f);
        if (mine != null && mine.Action != null)
        {
            var g = mine;
            if (g.Action2 != null)
            {
                Button(_top, g.Action2Label, () => DoGroupAction(new Group { Action = g.Action2 }), g.Action2Enabled && !_busy, 180f, false);
            }

            Button(_top, g.ActionLabel, () => DoGroupAction(g), g.ActionEnabled && !_busy, 220f, false);
        }
        else if (_all && mine != null && Visible(mine).Count(r => r.Act != null && !r.NoBulk) > 1)
        {
            Button(_top, _verb + " ALL", DoAll, !_busy, 220f, false);
        }

        if (mine != null && mine.ItemGrid)
        {
            FillItemGrid(mine);
            return;
        }

        if (_tiles && mine != null)
        {
            FillTiles(mine);
            return;
        }

        if (mine != null && mine.Tiles != null)
        {
            DrawBoard(mine);
            return;
        }

        string lastNote = null;
        GameObject noteObject = null;
        if (mine != null)
        {
            foreach (var row in Visible(mine).Take(RenderMax))
            {
                if (!string.IsNullOrWhiteSpace(row.Note) && row.Note != lastNote)
                {
                    var noteText = Text(_content, row.Note, 15f, Dim, false);
                    noteText.fontStyle = FontStyles.Italic;
                    noteObject = noteText.gameObject;
                }
                else if (string.IsNullOrWhiteSpace(row.Note))
                {
                    noteObject = null;
                }

                lastNote = row.Note;
                var g = mine;
                var r = row;
                var line = Node(_content, "row");
                Horizontal(line, 14f);
                if (r.Back.HasValue)
                {
                    line.gameObject.AddComponent<Image>().color = r.Back.Value;
                }

                Icon(line, r.Item, 56f);
                if (r.Portrait != null)
                {
                    var face = Node((RectTransform)line.GetChild(line.childCount - 1), "portrait");
                    Stretch(face);
                    var faceImage = face.gameObject.AddComponent<Image>();
                    faceImage.raycastTarget = false;
                    faceImage.enabled = false;
                    face.gameObject.AddComponent<MessagesPortrait>().Set(faceImage, r.Portrait);
                }

                var rowText = Text(line, r.Label, 20f, r.Good ? Ink : new Color32(229, 115, 115, 255), false);
                Drawn[r] = (line.gameObject, rowText, noteObject);
                LiveText.On(rowText, r.Live, r.LiveLeft, r.LiveLeft == null ? (Action)null : RefreshNow);
                Flexible(rowText.gameObject, 1f, 0f);
                var detailOpen = r.Detail != null && r.DetailKey != null && _openDetail == r.DetailKey;
                if (r.Detail != null)
                {
                    Button(line, detailOpen ? "CLOSE" : "READ", () =>
                    {
                        _openDetail = detailOpen ? null : r.DetailKey;
                        Fill();
                    }, true, 110f, detailOpen);
                }

                if (r.Buttons != null)
                {
                    foreach (var (verb, act) in r.Buttons)
                    {
                        var run = act;
                        Button(line, verb, () => Do(g, r, run), !_busy, verb.Length > 3 ? 110f : 70f, false);
                    }
                }
                else if (r.Act2 != null)
                {
                    Button(line, r.Verb2, () => Do(g, r, r.Act2), !_busy, 150f, false);
                }

                if (r.Act != null && r.Buttons == null)
                {
                    Button(line, string.IsNullOrEmpty(r.Verb) ? _verb : r.Verb, () => Do(g, r), !_busy, r.Act2 != null ? 150f : 130f, false);
                }

                if (detailOpen)
                {
                    r.Detail(_content);
                }
            }

            var more = Visible(mine).Count() - RenderMax;
            if (more > 0)
            {
                Text(_content, "... and " + more + " more, narrow the filter to see them", 16f, Dim, false);
            }
        }
        else
        {
            Text(_content, "Nothing here.", 20f, Dim, false);
        }
    }

    public const int BoardRows = 5, BoardCols = 4;

    /// <summary>A simple map on a field of 5 rows and 4 columns: a zone fills its cells, lines join linked zones (hot ones in gold), a click on a zone runs its Act.</summary>
    private static void DrawBoard(Group group)
    {
        const float w = 740f, h = 540f, gap = 3f;
        var cw = w / BoardCols;
        var ch = h / BoardRows;
        var board = Node(_content, "board");
        var size = board.gameObject.AddComponent<LayoutElement>();
        size.preferredWidth = size.minWidth = w;
        size.preferredHeight = size.minHeight = h;
        board.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 10);

        Vector2 Centre(Tile t)
        {
            var row = (float)t.Cells.Average(c => c.Row) + 0.5f;
            var col = (float)t.Cells.Average(c => c.Col) + 0.5f;
            return new Vector2(col * cw, -row * ch);
        }

        void Bar(RectTransform parent, Color colour, Vector2 anchorMin, Vector2 anchorMax, Vector2 pivot, Vector2 thickness)
        {
            var bar = Node(parent, "frame");
            bar.anchorMin = anchorMin;
            bar.anchorMax = anchorMax;
            bar.pivot = pivot;
            bar.sizeDelta = thickness;
            bar.anchoredPosition = Vector2.zero;
            var image = bar.gameObject.AddComponent<Image>();
            image.color = colour;
            image.raycastTarget = false;
        }

        void Dashes(RectTransform parent, Color colour, bool horizontal, bool far)
        {
            // a row of short pieces along one edge of the cell (far = bottom / right edge)
            var length = horizontal ? parent.sizeDelta.x : parent.sizeDelta.y;
            for (var at = 0f; at < length; at += 14f)
            {
                var piece = Node(parent, "dash");
                piece.anchorMin = piece.anchorMax = new Vector2(0f, 1f);
                piece.pivot = new Vector2(0f, 1f);
                var run = Mathf.Min(8f, length - at);
                piece.sizeDelta = horizontal ? new Vector2(run, 2f) : new Vector2(2f, run);
                piece.anchoredPosition = horizontal
                    ? new Vector2(at, far ? -(parent.sizeDelta.y - 2f) : 0f)
                    : new Vector2(far ? parent.sizeDelta.x - 2f : 0f, -at);
                var image = piece.gameObject.AddComponent<Image>();
                image.color = colour;
                image.raycastTarget = false;
            }
        }

        foreach (var tile in group.Tiles)
        {
            var t = tile;
            if (t.Cells.Count == 0)
            {
                continue;
            }

            var centre = Centre(t);
            var labelCell = t.Cells.OrderBy(c => Mathf.Abs((c.Col + 0.5f) * cw - centre.x) + Mathf.Abs(-(c.Row + 0.5f) * ch - centre.y)).First();
            var enabled = t.Act != null;
            Color rest = t.Tint.HasValue ? new Color(t.Tint.Value.r, t.Tint.Value.g, t.Tint.Value.b, 0.25f) : new Color(28f / 255f, 28f / 255f, 26f / 255f, 1f);
            Color ink = t.Tint ?? Ink;
            foreach (var cell in t.Cells)
            {
                bool Same(int dr, int dc) => t.Cells.Contains((cell.Row + dr, cell.Col + dc));
                var holder = Node(board, "zone " + t.Id);
                holder.anchorMin = holder.anchorMax = new Vector2(0f, 1f);
                holder.pivot = new Vector2(0f, 1f);
                // no gap towards a cell of the same zone, so the zone reads as one piece
                var left = Same(0, -1) ? 0f : gap;
                var right = Same(0, 1) ? 0f : gap;
                var top = Same(-1, 0) ? 0f : gap;
                var bottom = Same(1, 0) ? 0f : gap;
                holder.anchoredPosition = new Vector2(cell.Col * cw + left, -(cell.Row * ch + top));
                holder.sizeDelta = new Vector2(cw - left - right, ch - top - bottom);
                var image = holder.gameObject.AddComponent<Image>();
                image.color = t.Dashed ? new Color(1f, 1f, 1f, 0f) : rest;
                if (t.Dashed)
                {
                    var grey = new Color(231f / 255f, 229f / 255f, 212f / 255f, 0.3f);
                    if (!Same(-1, 0)) Dashes(holder, grey, true, false);
                    if (!Same(1, 0)) Dashes(holder, grey, true, true);
                    if (!Same(0, -1)) Dashes(holder, grey, false, false);
                    if (!Same(0, 1)) Dashes(holder, grey, false, true);
                }

                if (t.Frame.HasValue)
                {
                    // frame only on the sides that face another zone
                    if (!Same(-1, 0)) Bar(holder, t.Frame.Value, new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, 2f));
                    if (!Same(1, 0)) Bar(holder, t.Frame.Value, new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, 2f));
                    if (!Same(0, -1)) Bar(holder, t.Frame.Value, new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(2f, 0f));
                    if (!Same(0, 1)) Bar(holder, t.Frame.Value, new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(2f, 0f));
                }

                var button = holder.gameObject.AddComponent<MessagesButton>();
                button.Background = image;
                button.Clicked = () => DoGroupAction(new Group { Action = t.Act });
                button.Usable = enabled;
                button.RestBack = rest;
                button.RestInk = ink;
                if (!string.IsNullOrEmpty(t.Title) && cell.Row == labelCell.Row && cell.Col == labelCell.Col)
                {
                    var label = Text(holder, t.Title + (string.IsNullOrEmpty(t.Sub) ? "" : "\n<size=70%>" + t.Sub + "</size>"), 18f, ink, true);
                    label.richText = true;
                    Stretch(label.rectTransform);
                    label.alignment = TextAlignmentOptions.Center;
                    label.enableWordWrapping = false;
                    label.overflowMode = TextOverflowModes.Ellipsis;
                    button.Label = label;
                }
            }
        }

        foreach (var link in group.Links)
        {
            var a = group.Tiles.FirstOrDefault(t => t.Id == link.A);
            var b = group.Tiles.FirstOrDefault(t => t.Id == link.B);
            if (a == null || b == null || a.Cells.Count == 0 || b.Cells.Count == 0)
            {
                continue;
            }

            var from = Centre(a);
            var to = Centre(b);
            var delta = to - from;
            var angle = Mathf.Atan2(delta.y, delta.x) * Mathf.Rad2Deg;
            Color color = link.Tint.HasValue ? (Color)link.Tint.Value : link.Hot ? (Color)new Color32(197, 160, 72, 220) : (Color)new Color32(231, 229, 212, 90);
            var thickness = link.Hot ? 4f : 2f;
            // a dashed line is a row of short pieces
            var dash = link.Dashed ? 8f : delta.magnitude;
            var step = link.Dashed ? 15f : delta.magnitude;
            var direction = delta.normalized;
            for (var at = 0f; at < delta.magnitude; at += step)
            {
                var length = Mathf.Min(dash, delta.magnitude - at);
                var line = Node(board, "link");
                line.anchorMin = line.anchorMax = new Vector2(0f, 1f);
                line.pivot = new Vector2(0.5f, 0.5f);
                line.sizeDelta = new Vector2(length, thickness);
                line.anchoredPosition = from + direction * (at + length / 2f);
                line.localRotation = Quaternion.Euler(0f, 0f, angle);
                var lineImage = line.gameObject.AddComponent<Image>();
                lineImage.color = color;
                lineImage.raycastTarget = false;
            }
        }
    }

    /// <summary>An arrow head (a chevron) made of two bars (no glyph needed), gold with a dark edge, laid over a picture.</summary>
    private static void Arrow(RectTransform parent, bool up)
    {
        var arrow = Node(parent, "arrow");
        arrow.anchorMin = arrow.anchorMax = arrow.pivot = new Vector2(0.5f, 0.5f);
        arrow.sizeDelta = new Vector2(60f, 60f);
        arrow.anchoredPosition = Vector2.zero;
        if (up)
        {
            arrow.localRotation = Quaternion.Euler(0f, 0f, 180f);
        }

        void Bar(float width, float length, Vector2 at, float angle, Color colour)
        {
            var bar = Node(arrow, "bar");
            bar.anchorMin = bar.anchorMax = bar.pivot = new Vector2(0.5f, 0.5f);
            bar.sizeDelta = new Vector2(width, length);
            bar.anchoredPosition = at;
            bar.localRotation = Quaternion.Euler(0f, 0f, angle);
            var image = bar.gameObject.AddComponent<Image>();
            image.color = colour;
            image.raycastTarget = false;
        }

        var dark = new Color(0f, 0f, 0f, 0.85f);
        foreach (var pass in new[] { 0, 1 })
        {
            var colour = pass == 0 ? dark : Gold;
            var grow = pass == 0 ? 8f : 0f;
            Bar(12f + grow, 30f + grow, new Vector2(-7f, 0f), 45f, colour);
            Bar(12f + grow, 30f + grow, new Vector2(7f, 0f), -45f, colour);
        }
    }

    /// <summary>Two pictures in one square, divided by a diagonal from bottom left to top right: the first top left, the second bottom right.</summary>
    private static void Split(RectTransform frame, EFT.InventoryLogic.Item first, EFT.InventoryLogic.Item second)
    {
        void Place(EFT.InventoryLogic.Item item, bool topLeft)
        {
            Icon(frame, item, 64f);
            var rect = (RectTransform)frame.GetChild(frame.childCount - 1);
            var corner = topLeft ? new Vector2(0f, 1f) : new Vector2(1f, 0f);
            rect.anchorMin = rect.anchorMax = rect.pivot = corner;
            rect.sizeDelta = new Vector2(64f, 64f);
            rect.anchoredPosition = topLeft ? new Vector2(2f, -2f) : new Vector2(-2f, 2f);
            var layout = rect.GetComponent<LayoutElement>();
            if (layout != null)
            {
                layout.ignoreLayout = true;
            }
            var back = rect.GetComponent<Image>();
            if (back != null)
            {
                back.color = Color.clear; // no dark square behind the picture
            }
        }

        var outer = frame.GetComponent<Image>();
        if (outer != null)
        {
            outer.color = Color.clear;
        }
        Place(first, true);
        Place(second, false);
    }

    /// <summary>Four pictures in a square, two by two (top left, top right, bottom left, bottom right).</summary>
    private static void Quad(RectTransform frame, EFT.InventoryLogic.Item[] items, Color?[] frames)
    {
        var outer = frame.GetComponent<Image>();
        if (outer != null)
        {
            outer.color = Color.clear;
        }

        const float size = 52f;
        for (var i = 0; i < 4 && i < items.Length; i++)
        {
            Icon(frame, items[i], size);
            var rect = (RectTransform)frame.GetChild(frame.childCount - 1);
            var right = i % 2 == 1;
            var down = i >= 2;
            var corner = new Vector2(right ? 1f : 0f, down ? 0f : 1f);
            rect.anchorMin = rect.anchorMax = rect.pivot = corner;
            rect.sizeDelta = new Vector2(size, size);
            rect.anchoredPosition = new Vector2(right ? -1f : 1f, down ? 1f : -1f);
            var layout = rect.GetComponent<LayoutElement>();
            if (layout != null)
            {
                layout.ignoreLayout = true;
            }

            var back = rect.GetComponent<Image>();
            if (back != null)
            {
                back.color = Color.clear;
            }

            if (frames != null && i < frames.Length && frames[i].HasValue)
            {
                Frame(rect, frames[i].Value);
            }
        }
    }

    /// <summary>A thin frame of four bars just inside a picture.</summary>
    private static void Frame(RectTransform parent, Color color)
    {
        const float width = 2f;
        for (var side = 0; side < 4; side++)
        {
            var bar = Node(parent, "frame");
            var image = bar.gameObject.AddComponent<Image>();
            image.color = color;
            image.raycastTarget = false;
            bar.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            var horizontal = side < 2;
            var start = side % 2 == 0;
            if (horizontal)
            {
                bar.anchorMin = new Vector2(0f, start ? 1f : 0f);
                bar.anchorMax = new Vector2(1f, start ? 1f : 0f);
                bar.pivot = new Vector2(0.5f, start ? 1f : 0f);
                bar.sizeDelta = new Vector2(0f, width);
            }
            else
            {
                bar.anchorMin = new Vector2(start ? 0f : 1f, 0f);
                bar.anchorMax = new Vector2(start ? 0f : 1f, 1f);
                bar.pivot = new Vector2(start ? 0f : 1f, 0.5f);
                bar.sizeDelta = new Vector2(width, 0f);
            }

            bar.anchoredPosition = Vector2.zero;
        }
    }

    /// <summary>A letter: a light envelope with the flap drawn as two dark bars.</summary>
    private static void Envelope(RectTransform parent)
    {
        var letter = Node(parent, "letter");
        letter.anchorMin = letter.anchorMax = letter.pivot = new Vector2(0.5f, 0.5f);
        letter.sizeDelta = new Vector2(80f, 56f);
        letter.anchoredPosition = Vector2.zero;
        void Part(Vector2 size, Vector2 at, float angle, Color colour)
        {
            var part = Node(letter, "part");
            part.anchorMin = part.anchorMax = part.pivot = new Vector2(0.5f, 0.5f);
            part.sizeDelta = size;
            part.anchoredPosition = at;
            part.localRotation = Quaternion.Euler(0f, 0f, angle);
            var image = part.gameObject.AddComponent<Image>();
            image.color = colour;
            image.raycastTarget = false;
        }

        Part(new Vector2(80f, 56f), Vector2.zero, 0f, Gold);
        Part(new Vector2(76f, 52f), Vector2.zero, 0f, new Color32(231, 229, 212, 255));
        var dark = new Color32(60, 55, 40, 255);
        Part(new Vector2(46f, 4f), new Vector2(-17f, 14f), -32f, dark);
        Part(new Vector2(46f, 4f), new Vector2(17f, 14f), 32f, dark);
    }

    /// <summary>A folded paper map with a route and a pin, drawn from plain bars.</summary>
    private static void MapSymbol(RectTransform parent)
    {
        var map = Node(parent, "map");
        map.anchorMin = map.anchorMax = map.pivot = new Vector2(0.5f, 0.5f);
        map.sizeDelta = new Vector2(90f, 64f);
        map.anchoredPosition = Vector2.zero;
        void Part(Vector2 size, Vector2 at, float angle, Color colour)
        {
            var part = Node(map, "part");
            part.anchorMin = part.anchorMax = part.pivot = new Vector2(0.5f, 0.5f);
            part.sizeDelta = size;
            part.anchoredPosition = at;
            part.localRotation = Quaternion.Euler(0f, 0f, angle);
            var image = part.gameObject.AddComponent<Image>();
            image.color = colour;
            image.raycastTarget = false;
        }

        var paper = new Color32(231, 229, 212, 255);
        var shade = new Color32(205, 202, 182, 255);
        var dark = new Color32(60, 55, 40, 255);
        var red = new Color32(196, 52, 40, 255);
        Part(new Vector2(90f, 64f), Vector2.zero, 0f, Gold);
        Part(new Vector2(30f, 60f), new Vector2(-29f, 0f), 0f, paper);
        Part(new Vector2(30f, 60f), new Vector2(1f, 0f), 0f, shade);
        Part(new Vector2(28f, 60f), new Vector2(30f, 0f), 0f, paper);
        // dashed route
        Part(new Vector2(12f, 3f), new Vector2(-34f, -16f), 25f, dark);
        Part(new Vector2(12f, 3f), new Vector2(-22f, -11f), 25f, dark);
        Part(new Vector2(12f, 3f), new Vector2(-8f, -9f), -20f, dark);
        Part(new Vector2(12f, 3f), new Vector2(4f, -13f), -20f, dark);
        // pin: a turned square with a dot
        Part(new Vector2(16f, 16f), new Vector2(24f, 8f), 45f, red);
        Part(new Vector2(6f, 6f), new Vector2(24f, 8f), 0f, paper);
    }

    /// <summary>The rows of a group as pictures with the text below, to click.</summary>
    private static void FillTiles(Group group)
    {
        var grid = Node(_content, "tiles");
        var layout = grid.gameObject.AddComponent<GridLayoutGroup>();
        layout.cellSize = new Vector2(210f, 190f);
        layout.spacing = new Vector2(16f, 16f);
        layout.constraint = GridLayoutGroup.Constraint.FixedColumnCount;
        layout.constraintCount = TileColumns;
        layout.childAlignment = TextAnchor.UpperLeft;
        foreach (var row in Visible(group))
        {
            var r = row;
            if (r.Blank)
            {
                Node(grid, "blank");
                continue;
            }

            var holder = Node(grid, "tile " + r.Label);
            var image = holder.gameObject.AddComponent<Image>();
            Color rest = r.Back ?? new Color32(231, 229, 212, 28); // a tile with its own back (e.g. picked in the hand-in window)
            image.color = rest;
            var stack = Vertical(holder, 8f, new RectOffset(10, 10, 12, 8));
            stack.childAlignment = TextAnchor.UpperCenter;
            var picture = Node(holder, "picture");
            var size = picture.gameObject.AddComponent<LayoutElement>();
            size.preferredHeight = size.minHeight = 110f;
            Icon(picture, r.Item2 != null ? null : r.Item, 104f);
            var frame = (RectTransform)picture.GetChild(0);
            frame.anchorMin = frame.anchorMax = frame.pivot = new Vector2(0.5f, 0.5f);
            frame.sizeDelta = new Vector2(104f, 104f);
            if (r.Item2 != null)
            {
                Split(frame, r.Item, r.Item2);
            }

            if (r.Quad != null)
            {
                Quad(frame, r.Quad, r.QuadFrames);
            }

            if (r.Arrow.HasValue)
            {
                Arrow(frame, r.Arrow.Value);
            }

            if (r.Letter)
            {
                Envelope(frame);
            }

            if (r.Map)
            {
                MapSymbol(frame);
            }

            if (r.Portrait != null)
            {
                var face = Node(frame, "portrait");
                Stretch(face);
                var faceImage = face.gameObject.AddComponent<Image>();
                faceImage.preserveAspect = false;
                faceImage.raycastTarget = false;
                faceImage.enabled = false;
                face.gameObject.AddComponent<MessagesPortrait>().Set(faceImage, r.Portrait);
            }

            var layoutOff = frame.GetComponent<LayoutElement>();
            if (layoutOff != null)
            {
                layoutOff.ignoreLayout = true;
            }

            var label = Text(holder, r.Label, 18f, Ink, true);
            label.alignment = TextAlignmentOptions.Center;
            label.enableWordWrapping = true;
            var button = holder.gameObject.AddComponent<MessagesButton>();
            button.Background = image;
            button.Label = label;
            button.Clicked = () => Do(group, r);
            button.Usable = !_busy && r.Act != null;
            button.RestBack = rest;
            button.RestInk = Ink;
        }
    }

    /// <summary>Rows as a stash: every item takes its own cells (its size in the game), packed left to right, top to bottom; Note stands small in the corner, Back colours the item, a click runs Act.</summary>
    private static void FillItemGrid(Group group)
    {
        const int columns = 14;
        var cell = VStash.CellSize;
        var rows = Visible(group).Where(r => r.Item != null).ToList();
        var taken = new List<bool[]>();
        bool Free(int x, int y, int w, int h)
        {
            if (x + w > columns)
            {
                return false;
            }

            for (var j = y; j < y + h; j++)
            {
                while (taken.Count <= j)
                {
                    taken.Add(new bool[columns]);
                }

                for (var i = x; i < x + w; i++)
                {
                    if (taken[j][i])
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        var places = new List<(Row Row, int X, int Y, int W, int H)>();
        foreach (var r in rows)
        {
            int w = 1, h = 1;
            try
            {
                var size = r.Item.CalculateCellSize();
                w = Math.Max(1, Math.Min(columns, size.X));
                h = Math.Max(1, Math.Min(8, size.Y));
            }
            catch (Exception)
            {
            }

            var placed = false;
            for (var y = 0; !placed; y++)
            {
                for (var x = 0; x + w <= columns && !placed; x++)
                {
                    if (Free(x, y, w, h))
                    {
                        for (var j = y; j < y + h; j++)
                        {
                            for (var i = x; i < x + w; i++)
                            {
                                taken[j][i] = true;
                            }
                        }

                        places.Add((r, x, y, w, h));
                        placed = true;
                    }
                }
            }
        }

        var field = Node(_content, "item grid");
        var fieldSize = field.gameObject.AddComponent<LayoutElement>();
        fieldSize.minWidth = fieldSize.preferredWidth = columns * cell;
        fieldSize.minHeight = fieldSize.preferredHeight = Math.Max(1, taken.Count) * cell;
        fieldSize.flexibleWidth = 0f;
        field.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 14);
        foreach (var (r, x, y, w, h) in places)
        {
            var row = r;
            // the item tile of every window (ItemTile): picture, marks and the hover; the note (what is carried or needed) is written over it, so no stack count of its own
            Color rest = row.Back ?? new Color32(0, 0, 0, 110);
            var holder = ItemTile.Make(field, row.Item, new Vector2(x * cell, -y * cell), new Vector2(w * cell - 1f, h * cell - 1f), 2f, rest, false, row.Label);
            var back = holder.GetComponent<Image>();
            var note = Text(holder, row.Note ?? "", 13f, Ink, true);
            note.alignment = TextAlignmentOptions.BottomRight;
            note.enableWordWrapping = false;
            note.raycastTarget = false;
            var noteRect = note.rectTransform;
            Stretch(noteRect);
            noteRect.offsetMin = new Vector2(2f, 1f);
            noteRect.offsetMax = new Vector2(-3f, -1f);
            var button = holder.gameObject.AddComponent<MessagesButton>();
            button.Background = back;
            button.Label = note;
            button.Clicked = () => Do(group, row);
            button.Usable = !_busy && row.Act != null;
            button.RestBack = rest;
            button.RestInk = Ink;
        }
    }

    // ---------------------------------------------------------------- small building blocks

    /// <summary>The font of the panels (Bender of the game) for the start screen, which draws with IMGUI: its source font file, or null while the game has not loaded it.</summary>
    internal static Font LegacyFont()
    {
        try
        {
            return Font()?.sourceFontFile;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static TMP_FontAsset Font()
    {
        if (_font == null)
        {
            TMP_FontAsset any = null;
            foreach (var font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
            {
                any = any ?? font;
                if (font.name.IndexOf("Bender", StringComparison.OrdinalIgnoreCase) >= 0 &&
                    font.name.IndexOf("Normal", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    _font = font;
                    break;
                }
            }

            _font = _font ?? any;
        }

        return _font;
    }

    internal static RectTransform Node(Transform parent, string name)
    {
        var go = Il2.Go(name, typeof(RectTransform));
        var rect = (RectTransform)go.transform;
        rect.SetParent(parent, false);
        return rect;
    }

    internal static void Stretch(RectTransform rect)
    {
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
    }

    internal static VerticalLayoutGroup Vertical(RectTransform rect, float spacing, RectOffset padding)
    {
        var layout = rect.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = spacing;
        layout.padding = padding;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        layout.childAlignment = TextAnchor.UpperLeft;
        return layout;
    }

    internal static HorizontalLayoutGroup Horizontal(RectTransform rect, float spacing)
    {
        var layout = rect.gameObject.AddComponent<HorizontalLayoutGroup>();
        layout.spacing = spacing;
        layout.childControlWidth = layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        layout.childAlignment = TextAnchor.MiddleLeft;
        return layout;
    }

    internal static void Flexible(GameObject go, float width, float height)
    {
        var element = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
        element.flexibleWidth = width;
        element.flexibleHeight = height;
    }

    internal static void Fixed(GameObject go, float width)
    {
        var element = go.GetComponent<LayoutElement>() ?? go.AddComponent<LayoutElement>();
        element.preferredWidth = element.minWidth = width;
        element.flexibleWidth = 0f;
    }

    internal static TextMeshProUGUI Text(RectTransform parent, string words, float size, Color colour, bool bold)
    {
        var rect = Node(parent, "text");
        var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
        var font = Font();
        if (font != null)
        {
            label.font = font;
        }

        label.text = words;
        label.fontSize = size * TextScale;
        label.color = colour;
        label.fontStyle = bold ? FontStyles.Bold : FontStyles.Normal;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.enableWordWrapping = true;
        label.richText = false;
        label.raycastTarget = false;
        return label;
    }

    internal static void Heading(RectTransform parent, string words)
    {
        var label = Text(parent, words, 17f, Gold, true);
        label.characterSpacing = 6f;
        var rule = Node(parent, "rule");
        rule.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 40);
        var element = rule.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = element.minHeight = 1f;
    }

    /// <summary>The game's own picture of the item, in a dark square. It fills in when the game has drawn it.</summary>
    internal static void Icon(RectTransform parent, EFT.InventoryLogic.Item item, float size)
    {
        var frame = Node(parent, "icon");
        frame.gameObject.AddComponent<Image>().color = new Color32(0, 0, 0, 120);
        var element = frame.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = element.minWidth = size;
        element.preferredHeight = element.minHeight = size;
        element.flexibleWidth = 0f;
        var picture = Node(frame, "picture");
        Stretch(picture);
        picture.offsetMin = new Vector2(3f, 3f);
        picture.offsetMax = new Vector2(-3f, -3f);
        ItemTile.Picture(picture, item);
        if (item == null)
        {
            return;
        }

        // Ctrl + click on the picture copies the template id of the item to the clipboard (author 2026-11-28)
        frame.gameObject.AddComponent<MessagesIconCopy>().Tpl = item.TemplateId.ToString();
        ItemTile.WishFrame(frame, item);
        ItemTile.Hover(frame.gameObject, item); // the one hover of every window: wishlist and quest as everywhere (author 2026-12-12)
    }

    /// <summary>A text box that filters the lists while you type.</summary>
    private static void Filter(RectTransform parent, float width)
    {
        var holder = Node(parent, "filter");
        var back = holder.gameObject.AddComponent<Image>();
        back.color = new Color32(231, 229, 212, 28);
        var element = holder.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = element.minWidth = width;
        element.preferredHeight = element.minHeight = 42f;
        element.flexibleWidth = 0f;
        var viewport = Node(holder, "viewport");
        Stretch(viewport);
        viewport.offsetMin = new Vector2(12f, 4f);
        viewport.offsetMax = new Vector2(-12f, -4f);
        viewport.gameObject.AddComponent<RectMask2D>();
        var text = Text(viewport, "", 18f, Ink, false);
        Stretch(text.rectTransform);
        text.enableWordWrapping = false;
        var hint = Text(viewport, "FILTER...", 18f, Dim, false);
        Stretch(hint.rectTransform);
        hint.enableWordWrapping = false;
        hint.fontStyle = FontStyles.Italic;
        var input = holder.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = viewport;
        input.textComponent = text;
        input.placeholder = hint;
        input.targetGraphic = back;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.onFocusSelectAll = false; // else the next key replaces everything typed so far
        input.text = _filter;
        input.onValueChanged.AddListener(value =>
        {
            var had = !string.IsNullOrEmpty(_filter);
            _filter = value ?? "";
            if (!had && !string.IsNullOrEmpty(_filter) && _groups != null && _groups.Any(g => g.NoNameMatch && Shown(g)))
            {
                _selected = _groups.First(g => g.NoNameMatch).Id; // a search starts in "All"
            }

            Fill();
        });
        if (_refocus)
        {
            _refocus = false;
            holder.gameObject.AddComponent<MessagesFocus>().Input = input;
        }
    }

    /// <summary>A list that scrolls. Gives back the place to put its entries.</summary>
    internal static RectTransform Scroll(RectTransform parent)
    {
        var scroll = Node(parent, "scroll");
        Flexible(scroll.gameObject, 1f, 1f);
        scroll.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.01f);
        var view = scroll.gameObject.AddComponent<ScrollRect>();
        var viewport = Node(scroll, "viewport");
        Stretch(viewport);
        viewport.gameObject.AddComponent<RectMask2D>();
        var content = Node(viewport, "content");
        content.anchorMin = new Vector2(0f, 1f);
        content.anchorMax = new Vector2(1f, 1f);
        content.pivot = new Vector2(0.5f, 1f);
        content.offsetMin = content.offsetMax = Vector2.zero;
        Vertical(content, 10f, new RectOffset(0, 8, 0, 0));
        var fitter = content.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        view.viewport = viewport;
        view.content = content;
        view.horizontal = false;
        view.vertical = true;
        view.movementType = ScrollRect.MovementType.Clamped;
        view.scrollSensitivity = 40f;

        // a slim scroll bar on the right edge (hidden while everything fits); the entries keep their 8 px of padding next to it
        var bar = Node(scroll, "scrollbar");
        bar.anchorMin = new Vector2(1f, 0f);
        bar.anchorMax = new Vector2(1f, 1f);
        bar.pivot = new Vector2(1f, 0.5f);
        bar.sizeDelta = new Vector2(8f, 0f);
        bar.anchoredPosition = Vector2.zero;
        bar.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 22);
        var area = Node(bar, "sliding area");
        Stretch(area);
        var handle = Node(area, "handle");
        handle.anchorMin = Vector2.zero;
        handle.anchorMax = Vector2.one;
        handle.offsetMin = handle.offsetMax = Vector2.zero; // a new node is 100 x 100: the bar sets the anchors, so the offsets must be zero
        handle.gameObject.AddComponent<Image>().color = new Color32(197, 160, 72, 200);
        var scrollbar = bar.gameObject.AddComponent<Scrollbar>();
        scrollbar.handleRect = handle;
        scrollbar.targetGraphic = handle.GetComponent<Image>();
        scrollbar.direction = Scrollbar.Direction.BottomToTop;
        view.verticalScrollbar = scrollbar;
        view.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
        return content;
    }

    internal static void Button(RectTransform parent, string words, Action onClick, bool enabled, float width, bool selected, Color? tint = null, Color? frame = null)
    {
        var holder = Node(parent, "button " + words);
        Color rest = selected ? new Color32(197, 160, 72, 70) : enabled ? new Color32(231, 229, 212, 28) : new Color32(231, 229, 212, 10);
        if (tint.HasValue && !selected)
        {
            rest = new Color(tint.Value.r, tint.Value.g, tint.Value.b, 0.22f);
        }
        var image = holder.gameObject.AddComponent<Image>();
        image.color = rest;
        if (frame.HasValue)
        {
            Frame(holder, frame.Value);
        }
        var element = holder.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = element.minWidth = width;
        element.preferredHeight = element.minHeight = 42f;
        element.flexibleWidth = 0f;
        Color restInk = selected ? Gold : enabled ? Ink : new Color32(231, 229, 212, 70);
        if (tint.HasValue && !selected)
        {
            restInk = tint.Value;
        }
        var label = Text(holder, words, 18f, restInk, true);
        Stretch(label.rectTransform);
        label.alignment = TextAlignmentOptions.Center;
        label.characterSpacing = 3f;
        label.enableWordWrapping = false;
        label.overflowMode = TextOverflowModes.Ellipsis;
        var button = holder.gameObject.AddComponent<MessagesButton>();
        button.Background = image;
        button.Label = label;
        button.Clicked = onClick;
        button.Usable = enabled;
        button.RestBack = rest;
        button.RestInk = restInk;
    }
}

/// <summary>Puts the cursor back into the filter box after the window was rebuilt for a keystroke.</summary>
public class MessagesFocus : MonoBehaviour
{
    public MessagesFocus(System.IntPtr pointer) : base(pointer)
    {
    }

    public TMP_InputField Input;

    private void Update()
    {
        if (Input != null)
        {
            Input.ActivateInputField();
            Input.MoveTextEnd(false);
        }

        Destroy(this);
    }
}

/// <summary>Shows an item's picture as soon as the game has drawn it.</summary>
public class MessagesPortrait : MonoBehaviour
{
    public MessagesPortrait(System.IntPtr pointer) : base(pointer)
    {
    }

    private Image _target;
    private Func<Sprite> _source;

    public void Set(Image target, Func<Sprite> source)
    {
        _target = target;
        _source = source;
    }

    private void Update()
    {
        if (_target == null || _source == null || _target.enabled)
        {
            return;
        }

        var sprite = _source();
        if (sprite != null)
        {
            _target.sprite = sprite;
            _target.enabled = true;
        }
    }
}

/// <summary>Ctrl + click on an item picture of a list copies its template id; any other click goes on to the row as before.</summary>
public class MessagesIconCopy : MonoBehaviour, IPointerClickHandler
{
    public MessagesIconCopy(System.IntPtr pointer) : base(pointer)
    {
    }

    public string Tpl;

    public void OnPointerClick(PointerEventData data)
    {
        if (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
        {
            GUIUtility.systemCopyBuffer = Tpl;
            NotificationGate.Message("Item id copied: " + Tpl);
            Plugin.Log("Item id copied to the clipboard: " + Tpl);
            return;
        }

        if (transform.parent != null)
        {
            ExecuteEvents.ExecuteHierarchy(transform.parent.gameObject, data, ExecuteEvents.pointerClickHandler);
        }
    }
}

public class MessagesIcon : MonoBehaviour
{
    public MessagesIcon(System.IntPtr pointer) : base(pointer)
    {
    }

    public ItemIcon Source;
    public Image Target;

    private bool _polled;

    private void Update()
    {
        if (!_polled && Source != null)
        {
            _polled = true;
        }

        if (Source != null && Target != null && Source.Sprite != null && Target.sprite != Source.Sprite)
        {
            Target.sprite = Source.Sprite;
            Target.enabled = true;
        }
    }
}

/// <summary>A button of the messages window.</summary>
public class MessagesButton : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler, IPointerClickHandler
{
    public MessagesButton(System.IntPtr pointer) : base(pointer)
    {
    }

    public Image Background;
    public TextMeshProUGUI Label;
    public Action Clicked;
    public bool Usable;
    public Color RestBack, RestInk;

    public void OnPointerEnter(PointerEventData data)
    {
        if (Usable)
        {
            Background.color = new Color32(231, 229, 212, 235);
            Label.color = new Color32(14, 14, 13, 255);
            Sound(EUISoundType.ButtonOver);
        }
    }

    public void OnPointerExit(PointerEventData data)
    {
        if (Usable)
        {
            Background.color = RestBack;
            Label.color = RestInk;
        }
    }

    public void OnPointerClick(PointerEventData data)
    {
        if (Usable && Clicked != null)
        {
            Sound(EUISoundType.ButtonClick);
            Clicked();
        }
    }

    private static void Sound(EUISoundType kind)
    {
        try
        {
            if (Singleton<GUISounds>.Instantiated)
            {
                Singleton<GUISounds>.Instance.PlayUISound(kind);
            }
        }
        catch (Exception)
        {
        }
    }
}
