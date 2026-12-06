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
        Briefing.Prepare(map);
    }

    internal static void Tick()
    {
        if (_map == null)
        {
            return;
        }

        if (Time.unscaledTime - _since > 300f)
        {
            _map = null;
            return;
        }

        // the briefing stays until the game itself is running (the second phase of the deploy is the loading of the raid, the world exists long before that)
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        var started = Singleton<EFT.AbstractGame>.Instance?.Status == EFT.GameStatus.Started;
        if (Time.unscaledTime - _since < 5f || player == null || !Plugin.IsInRaid() || FastTravel.CurrentMap() != _map || !started)
        {
            _arrivedAt = 0f;
            return;
        }

        if (_arrivedAt == 0f)
        {
            _arrivedAt = Time.unscaledTime;
        }

        if (Time.unscaledTime - _arrivedAt >= 2f)
        {
            Plugin.Log("TEST briefing: ended " + Math.Round(Time.unscaledTime - _since) + " s after its start, the raid is running - ok.");
            _map = null;
        }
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
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture); // the background does not matter (author 2026-11-24)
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
        GUI.color = new Color(0.12f, 0.12f, 0.11f, 1f);
        GUI.DrawTexture(new Rect(boxLeft, boxTop, boxWidth, boxHeight), Texture2D.whiteTexture);
        GUI.color = new Color(0.77f, 0.63f, 0.28f, 0.5f);
        GUI.DrawTexture(new Rect(boxLeft, boxTop, boxWidth, 2f), Texture2D.whiteTexture);
        GUI.color = Color.white;
        var boxY = boxTop + size * 0.4f;
        foreach (var text in Briefing.LoadingLines())
        {
            var header = text.StartsWith("# ");
            GUI.Label(new Rect(boxLeft + size * 0.6f, boxY, boxWidth - size * 1.2f, size * 1.9f), header ? text.Substring(2) : text, header ? head : line);
            boxY += step;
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

                GUI.Label(new Rect(x, sy, widths[c] + size, size * 1.9f), header ? text.Substring(2) : text, header ? head : line);
                sy += size * 1.7f;
            }

            x += Mathf.Max(widths[c], size * 6f) + gap;
        }
        StartScreen.Credit(Screen.height, Screen.width, StartScreen.GameFont()); // the same credits as the start screen: you like it? at the left, made with at the right
        GUI.color = previous;
    }
}