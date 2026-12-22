using System;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// A note on the screen while a transit to another map is under way ("Transit to <map> ..." with moving dots), from the start of the transit until the player
/// stands on the target map (author 2026-11-24). Drawn with OnGUI over the game's own transit and loading screens, so it stays through the change of the raid.
/// </summary>
internal static class TransitNotice
{
    private static string _map;
    private static bool _raidStart;
    private static float _since, _arrivedAt;

    /// <summary>The briefing (transit or raid start) is on screen.</summary>
    internal static bool Active => _map != null;

    internal static void Start(string map)
    {
        _map = map;
        _raidStart = false;
        _since = Time.unscaledTime;
        _arrivedAt = 0f;
        _firstArrived = 0f;
        _waitTold = false;
        LoadingReset();
        Briefing.Prepare(map);
    }

    /// <summary>The raid start screen showed up: the same black screen with the brief of the map ("Deploying to ...").</summary>
    internal static void StartRaid(string map)
    {
        if (_map == map && Time.unscaledTime - _since < 300f)
        {
            return; // the screen was shown again, or a transit to this map is under way already: the briefing goes on
        }

        _map = map;
        _raidStart = true;
        _since = Time.unscaledTime;
        _arrivedAt = 0f;
        _firstArrived = 0f;
        _waitTold = false;
        LoadingReset();
        Briefing.Prepare(map);
    }

    private static bool _waitTold;
    private static float _firstArrived;

    /// <summary>The game's own raid start screen (with its loading part) is still on screen: the briefing must not end before it (author 2026-12-14: it ended 2 s after the
    /// character was there, the game's screen stayed and came out from under it).</summary>
    private static bool GameScreenUp()
    {
        try
        {
            var ui = MonoBehaviourSingleton<EFT.UI.MenuUI>.Instantiated ? MonoBehaviourSingleton<EFT.UI.MenuUI>.Instance : null;
            var screen = ui?.MatchmakerTimeHasCome;
            return screen != null && screen.gameObject.activeInHierarchy;
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static void Tick()
    {
        if (_map == null)
        {
            BlackAway();
            return;
        }

        if (Time.unscaledTime - _since > 300f)
        {
            _map = null;
            return;
        }

        // the briefing stays until the game itself is running (the second phase of the deploy is the loading of the raid, the world exists long before that)
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        var started = Il2.RaidRunning(Singleton<EFT.AbstractGame>.Instance?.Status ?? EFT.GameStatus.Stopped);
        if (Time.unscaledTime - _since < 5f || player == null || !Plugin.IsInRaid() || FastTravel.CurrentMap() != _map || !started)
        {
            _arrivedAt = 0f;
            return;
        }

        if (_arrivedAt == 0f)
        {
            _arrivedAt = Time.unscaledTime;
        }

        if (_firstArrived == 0f)
        {
            _firstArrived = Time.unscaledTime;
        }

        if (GameScreenUp() && Time.unscaledTime - _firstArrived < 30f) // at most 30 s: a screen left switched on in the raid must not hide it
        {
            if (!_waitTold)
            {
                _waitTold = true;
                Plugin.Log("TEST briefing: the raid runs, the game's loading screen is still up - the briefing stays until it is gone - ok.");
            }

            _arrivedAt = Time.unscaledTime; // counts from when the game's screen is gone
            return;
        }

        if (Time.unscaledTime - _arrivedAt >= 2f)
        {
            _waitTold = false;
            _firstArrived = 0f;
            Plugin.Log("TEST briefing: ended " + Math.Round(Time.unscaledTime - _since) + " s after its start, the raid is running - ok.");
            _map = null;
        }
    }

    // the game's own loading part (bar, phase, loading time) of its raid start screen: shown through the black briefing in place of ours (author 2026-12-14)
    private static EFT.UI.Matchmaker.MatchingProgressView _loading;
    private static bool _loadingTold;
    private static string _firstStatus, _gameStatus;
    private static bool _opened;

    /// <summary>A new briefing: the game's loading part is let through again only when it moves.</summary>
    private static void LoadingReset()
    {
        _firstStatus = null;
        _gameStatus = null;
        _opened = false;
        _loadingTold = false;
    }
    private static GameObject _black;

    /// <summary>A black plane right behind the game's loading part in its own interface: the picture of the loading screen does not show around the bar (author 2026-12-14).</summary>
    private static void BlackBehind()
    {
        if (_black != null || _loading == null)
        {
            return;
        }

        var parent = _loading.transform.parent;
        if (parent == null)
        {
            return;
        }

        var plane = MessagesPanel.Node(parent, "PRO briefing black");
        MessagesPanel.Stretch(plane);
        plane.offsetMin = new Vector2(-8000f, -8000f);
        plane.offsetMax = new Vector2(8000f, 8000f);
        var image = plane.gameObject.AddComponent<UnityEngine.UI.Image>();
        image.color = Color.black;
        image.raycastTarget = false;
        plane.gameObject.AddComponent<UnityEngine.UI.LayoutElement>().ignoreLayout = true; // a layout of the screen does not move its parts for it
        plane.SetSiblingIndex(_loading.transform.GetSiblingIndex()); // just before the loading part: drawn under it, over the rest
        _black = plane.gameObject;
    }

    private static void BlackAway()
    {
        if (_black != null)
        {
            UnityEngine.Object.Destroy(_black);
            _black = null;
        }
    }

    /// <summary>Where the game's loading part is on the screen (GUI coordinates), null when the game does not show it (then ours is drawn).</summary>
    private static Rect? GameLoading()
    {
        try
        {
            if (_loading == null)
            {
                var ui = MonoBehaviourSingleton<EFT.UI.MenuUI>.Instantiated ? MonoBehaviourSingleton<EFT.UI.MenuUI>.Instance : null;
                _loading = ui?.MatchmakerTimeHasCome?._matchingProgressView; // the game keeps it at hand: no search of the scene
            }

            if (_loading == null || !_loading.isActiveAndEnabled)
            {
                return null;
            }

            BlackBehind(); // already there when the part is let through: the bar comes on black

            // let through only when the loading moves (author 2026-12-14: at first the place showed the menu below, the game's part was not drawn yet): the percent or the time changed
            string stage = "", percent = "", time = "";
            try
            {
                stage = _loading._stageTitle?.text ?? "";
                percent = _loading._stageProgress?.text ?? "";
                time = _loading._loadingOverallTimeTitle?.text ?? "";
            }
            catch (Exception)
            {
            }

            stage = System.Text.RegularExpressions.Regex.Replace(stage, "<[^>]+>", "").Trim();
            _gameStatus = (stage.Length > 0 ? stage : "Loading") + (percent.Trim().Length > 0 ? "  " + percent.Trim() : "");
            var key = percent + "|" + time;
            if (_firstStatus == null)
            {
                _firstStatus = key;
            }

            if (!_opened)
            {
                if (key == _firstStatus || (percent.Length == 0 && time.Length == 0))
                {
                    return null;
                }

                _opened = true;
                Plugin.Log("TEST briefing: the game's loading moved (" + _gameStatus + ", " + time.Trim() + ") - its part is let through now - ok.");
            }

            var canvas = _loading.GetComponentInParent<Canvas>()?.rootCanvas;
#if SPT5
            var corners = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3>(4);
#else
            var corners = new Vector3[4];
#endif
            ((RectTransform)_loading.transform).GetWorldCorners(corners);
            var camera = canvas == null || canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : canvas.worldCamera;
            var low = RectTransformUtility.WorldToScreenPoint(camera, corners[0]);
            var high = RectTransformUtility.WorldToScreenPoint(camera, corners[2]);
            var rect = Rect.MinMaxRect(Mathf.Max(0f, low.x), Mathf.Max(0f, Screen.height - high.y), Mathf.Min(Screen.width, high.x), Mathf.Min(Screen.height, Screen.height - low.y));
            if (rect.width < 20f || rect.height < 10f || rect.height > Screen.height * 0.4f)
            {
                return null;
            }

            var pad = Mathf.Max(6f, Screen.height / 120f);
            rect = Rect.MinMaxRect(Mathf.Max(0f, rect.xMin - pad), Mathf.Max(0f, rect.yMin - pad), Mathf.Min(Screen.width, rect.xMax + pad), Mathf.Min(Screen.height, rect.yMax + pad));
            if (!_loadingTold)
            {
                _loadingTold = true;
                Plugin.Log("TEST briefing: the game's own loading part is shown in the briefing (" + Mathf.RoundToInt(rect.width) + " x " + Mathf.RoundToInt(rect.height) + " at " + Mathf.RoundToInt(rect.x) + ", " + Mathf.RoundToInt(rect.y) + ") - ok.");
            }

            return rect;
        }
        catch (Exception e)
        {
            Plugin.Trace("Briefing loading part: " + e.Message);
            return null;
        }
    }

    // a line too long for its column ends with ... (author 2026-12-14); the cut lines are kept, the briefing is drawn every frame
    private static readonly System.Collections.Generic.Dictionary<string, string> Cut = new System.Collections.Generic.Dictionary<string, string>();
    private static int _cutSize;

    private static string Fit(string text, GUIStyle style, float width)
    {
        if (style.fontSize != _cutSize || Cut.Count > 400)
        {
            Cut.Clear();
            _cutSize = style.fontSize;
        }

        var key = (style.fontStyle == FontStyle.Bold ? "b" : "n") + Mathf.RoundToInt(width) + "|" + text;
        if (Cut.TryGetValue(key, out var done))
        {
            return done;
        }

        var result = text;
        if (style.CalcSize(new GUIContent(text)).x > width)
        {
            var low = 0;
            var high = text.Length;
            while (low < high)
            {
                var mid = (low + high + 1) / 2;
                if (style.CalcSize(new GUIContent(text.Substring(0, mid).TrimEnd() + "...")).x <= width)
                {
                    low = mid;
                }
                else
                {
                    high = mid - 1;
                }
            }

            result = text.Substring(0, low).TrimEnd() + "...";
        }

        Cut[key] = result;
        return result;
    }

    /// <summary>All text of the briefing is drawn at this share of its first size (author 2026-11-26: smaller, the proportions stay; started with 80 percent).</summary>
    private const float TextScale = 0.8f;

    internal static void Draw()
    {
        if (_map == null)
        {
            return;
        }

        var previous = GUI.color;
        GUI.color = Color.black;
        var gameLoading = GameLoading();
        if (gameLoading is Rect hole)
        {
            // black around the game's loading part, which shows through
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, hole.yMin), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0f, hole.yMax, Screen.width, Screen.height - hole.yMax), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(0f, hole.yMin, hole.xMin, hole.height), Texture2D.whiteTexture);
            GUI.DrawTexture(new Rect(hole.xMax, hole.yMin, Screen.width - hole.xMax, hole.height), Texture2D.whiteTexture);
        }
        else
        {
            GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture); // the background does not matter (author 2026-11-24)
        }

        GUI.color = Color.white;
        var dots = new string('.', 1 + (int)(Time.unscaledTime * 2f) % 3);
        var title = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(16, Mathf.RoundToInt(Screen.height / 30f * TextScale)), fontStyle = FontStyle.Bold };
        var top = Screen.height * 0.18f;
        var label = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(11, Mathf.RoundToInt(Screen.height / 55f * TextScale)), fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.77f, 0.63f, 0.28f) } };
        GUI.Label(new Rect(0f, top - Screen.height / 20f, Screen.width, Screen.height / 20f), "BRIEFING", label);
        // the text stands still in the middle, the moving dots follow it (author 2026-11-29: they must not push it to the left)
        var heading = (DeathFade.Active ? "You went down - back to your hideout in " : _raidStart ? "Deploying to your hideout in " : "Travelling to ") + FastTravel.MapName(_map);
        var headingHeight = Mathf.Max(60f, Screen.height / 12f);
        GUI.Label(new Rect(0f, top, Screen.width, headingHeight), heading, title);
        var after = (Screen.width + title.CalcSize(new GUIContent(heading)).x) / 2f;
        GUI.Label(new Rect(after, top, Screen.width - after, headingHeight), dots, new GUIStyle(title) { alignment = TextAnchor.MiddleLeft, padding = new RectOffset(0, 0, title.padding.top, title.padding.bottom), margin = new RectOffset() });
        var size = Mathf.Max(13, Mathf.RoundToInt(Screen.height / 48f * TextScale));
        var head = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontSize = size, fontStyle = FontStyle.Bold, normal = { textColor = new Color(0.77f, 0.63f, 0.28f) } };
        var line = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontSize = size, normal = { textColor = new Color(0.88f, 0.88f, 0.85f) } };
        var centerHead = new GUIStyle(head) { alignment = TextAnchor.MiddleCenter };
        var centerLine = new GUIStyle(line) { alignment = TextAnchor.MiddleCenter };
        var y = top + Mathf.Max(60f, Screen.height / 12f) + size * 0.4f;
        if (DeathFade.Active && !string.IsNullOrEmpty(DeathRevive.LostNote))
        {
            GUI.Label(new Rect(Screen.width * 0.15f, y, Screen.width * 0.7f, size * 3.6f), DeathRevive.LostNote, new GUIStyle(centerLine) { wordWrap = true });
            y += size * 3.8f;
        }
        // the day and the time in the middle under the title
        foreach (var text in Briefing.DayLines)
        {
            var header = text.StartsWith("# ");
            GUI.Label(new Rect(0f, y, Screen.width, size * 1.9f), header ? text.Substring(2) : text, header ? centerHead : centerLine);
            y += size * 1.7f;
        }

        // the loading status sits at the bottom in the middle, in a box of a fixed height (the header and three phases), so nothing above it moves when phases come
        var step = size * 1.7f;
        var boxHeight = step * (1 + Briefing.VisiblePhases) + size * 0.8f;
        var boxWidth = Mathf.Min(Screen.width * 0.5f + size * 1.2f, size * 22f);
        var boxLeft = (Screen.width - boxWidth) / 2f;
        var boxTop = Screen.height - boxHeight - Mathf.Max(8f, Screen.height / 90f); // right at the bottom (author 2026-11-28); the credits sit in the corners at its sides
        if (gameLoading is Rect shown)
        {
            boxTop = shown.yMin; // the game's own loading part stands there: ours is not drawn, the columns end above it
        }
        else
        {
        GUI.color = new Color(0.12f, 0.12f, 0.11f, 1f);
        GUI.DrawTexture(new Rect(boxLeft, boxTop, boxWidth, boxHeight), Texture2D.whiteTexture);
        GUI.color = new Color(0.77f, 0.63f, 0.28f, 0.5f);
        GUI.DrawTexture(new Rect(boxLeft, boxTop, boxWidth, 2f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        var boxY = boxTop + size * 0.4f;
        var loadingLines = Briefing.LoadingLines();
        if (_gameStatus != null)
        {
            loadingLines = new List<string> { loadingLines[0], _gameStatus }; // the game's own phase and percent, read from its loading part
        }

        foreach (var text in loadingLines)
        {
            var header = text.StartsWith("# ");
            GUI.Label(new Rect(boxLeft + size * 0.6f, boxY, boxWidth - size * 1.2f, size * 1.9f), header ? text.Substring(2) : text, header ? head : line);
            boxY += step;
        }
        }

        // between them three columns (author 2026-11-28): left the quests of the map, in the middle everything else (station needs, traders, transits ...), right the black board
        var columns = new List<List<string>> { new List<string>(), new List<string>(), new List<string>() };
        var column = 0;
        foreach (var text in Briefing.Lines)
        {
            if (text.StartsWith("# "))
            {
                column = text.IndexOf("BLACK BOARD", StringComparison.OrdinalIgnoreCase) >= 0 ? 2 : text.IndexOf("QUEST", StringComparison.OrdinalIgnoreCase) >= 0 ? 0 : 1;
            }

            columns[column].Add(text);
        }

        const int MaxColumns = 3;
        var columnWidth = Screen.width * 0.27f;
        var gap = size * 3f;
        // the width of each column is what its text needs (the longest line), so the block is centered by what is seen
        var widths = new float[MaxColumns];
        for (var c = 0; c < MaxColumns; c++)
        {
            foreach (var text in columns[c])
            {
                var header = text.StartsWith("# ");
                var w = (header ? head : line).CalcSize(new GUIContent(header ? text.Substring(2) : text)).x + size;
                widths[c] = Mathf.Max(widths[c], Mathf.Min(w, columnWidth));
            }
        }

        var blockWidth = (MaxColumns - 1) * gap;
        for (var c = 0; c < MaxColumns; c++)
        {
            blockWidth += Mathf.Max(widths[c], size * 6f);
        }

        var startX = (Screen.width - blockWidth) / 2f;
        var rowY = y + size * 0.6f;
        var limit = boxTop - size;
        var x = startX;
        for (var c = 0; c < MaxColumns; c++)
        {
            var sy = rowY;
            foreach (var text in columns[c])
            {
                var header = text.StartsWith("# ");
                if (header && sy > rowY)
                {
                    sy += size * 0.8f;
                }

                if (sy + size * 1.9f > limit)
                {
                    break;
                }

                var style = header ? head : line;
                GUI.Label(new Rect(x, sy, widths[c] + size, size * 1.9f), Fit(header ? text.Substring(2) : text, style, widths[c]), style);
                sy += size * 1.7f;
            }

            x += Mathf.Max(widths[c], size * 6f) + gap;
        }
        StartScreen.Credit(Screen.height, Screen.width, StartScreen.GameFont()); // the same credits as the start screen: you like it? at the left, made with at the right
        GUI.color = previous;
    }
}