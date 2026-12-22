using System;
using System.Linq;
using BepInEx.Bootstrap;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Professional;

/// <summary>
/// The start screen (author 2026-11-25): a black screen that covers everything from the very start of the game (this plugin is loaded before the game's own screens),
/// with the title, a START button with a checkbox for autostart (the raid starts in the background and the briefing takes the screen over) and a SETTINGS button that opens the Configuration Manager (F12) on top
/// of it; closing the settings leaves the black screen as it was. While it is shown the clicks do not reach the game: its event system is switched off.
/// </summary>
internal static class StartScreen
{
    private static EventSystem _switchedOff;
    private static bool _settingsOpen;
    private static object _manager;
    private static bool _firstDraw;

    private static bool _visible;

    /// <summary>Our start menu is up: it replaces the main menu of the game, always (author 2026-12-05: no original menu).</summary>
    internal static bool Visible { get => _visible; private set => _visible = value; }

    /// <summary>START was pressed (or the autostart timer ran out): the raid is being started in the background, the briefing takes the screen over.</summary>
    internal static bool Go { get; private set; }

    private const float TimerSeconds = 10f;

    /// <summary>The raid was left through a quest exit (the player confirmed it): back at the menu the next raid starts by itself after a short wait (author 2026-11-27).</summary>
    internal static bool ContinueAfterRaid;
    private static float _timerAt, _goAt;
    private static bool _firstStart = true;

    /// <summary>Seconds left on the autostart timer, 0 when it does not run.</summary>
    internal static int TimerLeft => _timerAt > 0f ? Mathf.Max(0, Mathf.CeilToInt(_timerAt - Time.unscaledTime)) : 0;

    /// <summary>START of the game's menu: our start menu.</summary>
    internal static void Open()
    {
        Go = false;
        _timerAt = 0f;
        _firstStart = true; // the autostart counts from here
        Visible = true;
        Plugin.Log("TEST start screen: opened from the game's menu - ok.");
    }

    /// <summary>BACK: the game's menu again.</summary>
    internal static void Back()
    {
        Visible = false;
        Go = false;
        _timerAt = 0f;
        Restore();
    }

    /// <summary>START (or the timer): the raid is started in the background through the original menu, which the player never sees.</summary>
    internal static void Press(string how)
    {
        if (!StartMenu.Ready && !DirectStart.StrayWaiting)
        {
            return;
        }

        Go = true;
        SoftcoreWeight.Reset();
        Plugin.PushRules();
        _goAt = Time.unscaledTime;
        _timerAt = 0f;
        Plugin.Log("TEST start screen: START pressed (" + how + "), the raid starts in the background - ok.");
        DirectStart.StartNow();
    }

    /// <summary>The briefing has the screen: this one steps aside.</summary>
    internal static void Hide()
    {
        Visible = false;
        Go = false; // START is used up: left set, the menu after the raid started the next one by itself (author 2026-12-06)
        Restore();
        Plugin.Log("Start screen: the briefing has taken over.");
    }

    /// <summary>The main menu of the game shows: it is seen as it is; only after a quest exit our start menu comes by itself to go on (author 2026-11-27).</summary>
    internal static void OnMenuShown()
    {
        SoftcoreWeight.Reset(); // the settings are established at once (a new character has new templates), and the server learns them
        Plugin.PushRules();
        if (!Visible)
        {
            Go = false; // the menu shows without our start menu: nothing is to start by itself
        }

        if (ContinueAfterRaid && Plugin.StartAutostart)
        {
            Open();
            _firstStart = false;
            _timerAt = Time.unscaledTime + 3f;
            Plugin.Log("TEST quest exit: the next raid starts by itself in 3 s - ok.");
        }

        ContinueAfterRaid = false;
    }

    /// <summary>Called every frame while the screen is shown: the autostart timer, the briefing taking over, and the way out when the start does not work.</summary>
    private static float _syncAt;
    private static bool _synced;

    // once at the start, before a raid is started: the server sets the hideout of Profi to our door (the call of the door list does it)
    private static async void SyncHideout()
    {
        _synced = true;
        try
        {
            if (await DoorBinds.Load() == null)
            {
                _synced = false; // the server is not there yet
            }
        }
        catch (Exception)
        {
            _synced = false;
        }
    }

    internal static void Tick()
    {
        if (!_synced && Time.unscaledTime > _syncAt)
        {
            _syncAt = Time.unscaledTime + 5f;
            SyncHideout();
        }

        if (Go)
        {
            if (TransitNotice.Active)
            {
                Hide();
            }
            else if (Time.unscaledTime - _goAt > 60f && !Plugin.IsInRaid())
            {
                Go = false;
                Plugin.Log("Start screen: the raid did not start within 60 s, the buttons are back.");
                NotificationGate.Warn("The raid could not be started.");
            }

            return;
        }

        if (_firstStart && _timerAt <= 0f && Plugin.StartAutostart && !_settingsOpen)
        {
            _firstStart = false;
            _timerAt = Time.unscaledTime + TimerSeconds;
        }

        if (_timerAt > 0f)
        {
            if (!Plugin.StartAutostart)
            {
                _timerAt = 0f; // the box was unchecked
            }
            else if (Time.unscaledTime >= _timerAt)
            {
                Press("autostart");
            }
        }
    }

    // the game does not get the clicks while the screen is there
    internal static void Block()
    {
        var current = EventSystem.current;
        if (current != null && current.enabled)
        {
            current.enabled = false;
            _switchedOff = current;
        }
    }

    /// <summary>The screen is not drawn (any more): the game gets its clicks back. Switched off in the settings while it was shown, the game's menu stayed dead (2026-11-29).</summary>
    internal static void Release() => Restore();

    private static void Restore()
    {
        if (_switchedOff != null)
        {
            _switchedOff.enabled = true;
            _switchedOff = null;
        }
    }

    /// <summary>The Configuration Manager was opened from here and is still open: the black screen is not drawn (and the game gets no clicks all the same).</summary>
    internal static bool SettingsOpen()
    {
        if (!_settingsOpen)
        {
            return false;
        }

        try
        {
            var open = (bool?)_manager?.GetType().GetProperty("DisplayingWindow")?.GetValue(_manager) ?? false;
            if (open)
            {
                Block();
                return true;
            }
        }
        catch (Exception)
        {
            // taken as closed
        }

        _settingsOpen = false;
        return false;
    }

    internal static void NoteFirstDraw()
    {
        if (!_firstDraw)
        {
            _firstDraw = true;
            Plugin.Log("Start screen: first drawn.");
        }
    }

    private static float _exitAt;

    // the look of the game's own menu and our panels: a dark tile of the paper colour with a little alpha, light text in the game's font, gold when pointed at
    internal static readonly Color Ink = new Color32(231, 229, 212, 255);
    internal static readonly Color Gold = new Color32(197, 160, 72, 255);
    private static GUIStyle _button;
    private static Texture2D _rest, _hot, _down;

    internal static Font GameFont() => MessagesPanel.LegacyFont();

    private static Font _symbolFont;
    private static bool _symbolSearched;
    private const string Symbols = "\u2665\u2615\u273B"; // heart, hot beverage (coffee), teardrop-spoked asterisk (the shape of the Claude mark)

    /// <summary>
    /// A font that has the symbols of the credit (a heart, a cup of coffee, the starburst of Claude): the game's font when it has them, else a font of the system (Segoe UI Symbol, Arial
    /// Unicode, Segoe UI); null when none has them all. Unity has no emoji (no colour glyphs in its text), so the symbols are the monochrome signs of a font, coloured with rich text.
    /// </summary>
    internal static Font SymbolFont(Font game, int size)
    {
        if (game != null && Symbols.All(game.HasCharacter))
        {
            return game;
        }

        if (!_symbolSearched)
        {
            _symbolSearched = true;
            foreach (var name in new[] { "Segoe UI Symbol", "Arial Unicode MS", "Segoe UI Emoji", "Segoe UI" })
            {
                try
                {
                    var font = Font.CreateDynamicFontFromOSFont(name, size);
                    font.RequestCharactersInTexture(Symbols, size);
                    if (Symbols.All(font.HasCharacter))
                    {
                        _symbolFont = font;
                        Plugin.Log("Start screen: the symbols of the credit are drawn with the system font " + name + ".");
                        break;
                    }
                }
                catch (Exception)
                {
                    // the next one
                }
            }

            if (_symbolFont == null)
            {
                Plugin.Log("Start screen: no font has the heart, the coffee and the Claude sign together, the credit stays plain.");
            }
        }

        return _symbolFont;
    }

    internal static bool EggLogged;

    private static Texture2D _wink;

    /// <summary>The winking face U+1F609 as a picture, drawn by code (no font draws emoji in Unity text): a yellow disc, one round eye, one closed eye, a smile.</summary>
    internal static Texture2D WinkFace()
    {
        if (_wink != null)
        {
            return _wink;
        }

        const int n = 128;
        var pixels = new Color32[n * n];
        var yellow = new Color32(255, 204, 51, 255);
        var rim = new Color32(214, 150, 20, 255);
        var ink = new Color32(70, 45, 15, 255);
        for (var py = 0; py < n; py++)
        {
            for (var px = 0; px < n; px++)
            {
                float x = (px + 0.5f) / n * 2f - 1f, y = (py + 0.5f) / n * 2f - 1f; // -1..1, y up
                var d = Mathf.Sqrt(x * x + y * y);
                var c = new Color32(0, 0, 0, 0);
                if (d <= 0.97f)
                {
                    c = d > 0.88f ? rim : yellow;
                    var eye = Mathf.Sqrt((x + 0.34f) * (x + 0.34f) + (y - 0.22f) * (y - 0.22f)) < 0.11f; // open eye
                    var wink = Mathf.Abs(x - 0.34f) < 0.2f && Mathf.Abs(y - 0.22f - 0.05f * (1f - Mathf.Pow((x - 0.34f) / 0.2f, 2f))) < 0.045f; // closed eye: a small arch
                    var m = Mathf.Sqrt(x * x + (y - 0.1f) * (y - 0.1f)); // smile: the lower arc of a circle
                    var smile = y < 0.0f && Mathf.Abs(m - 0.52f) < 0.055f && Mathf.Abs(x) < 0.5f;
                    if (eye || wink || smile)
                    {
                        c = ink;
                    }
                }

                pixels[py * n + px] = c;
            }
        }

        _wink = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
        _wink.SetPixels32(pixels);
        _wink.Apply();
        return _wink;
    }

    private const string KofiUrl = "https://ko-fi.com/fireworx";
    private static Texture2D _kofi;
    private static bool _kofiTried;

    /// <summary>The Ko-fi logo (embedded in the plugin, 55 x 40); null when it could not be read.</summary>
    private static Texture2D Kofi()
    {
        if (!_kofiTried)
        {
            _kofiTried = true;
            try
            {
                using (var stream = typeof(StartScreen).Assembly.GetManifestResourceStream("kofi.png"))
                using (var memory = new System.IO.MemoryStream())
                {
                    stream.CopyTo(memory);
                    var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
                    if (texture.LoadImage(memory.ToArray()))
                    {
                        _kofi = texture;
                    }
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Start screen: the Ko-fi logo could not be read: " + e.Message);
            }
        }

        return _kofi;
    }

    /// <summary>Opens the Ko-fi page in the browser (the logo and the easter egg of the title).</summary>
    internal static void OpenKofi(string from)
    {
        Plugin.Log("Start screen: " + from + " was clicked, " + KofiUrl + " opens in the browser.");
        Application.OpenURL(KofiUrl);
    }

    /// <summary>The Ko-fi logo as a link: it opens the page in the browser.</summary>
    private static void KofiLogo(Rect rect)
    {
        var hover = rect.Contains(Event.current.mousePosition);
        var previous = GUI.color;
        GUI.color = hover ? Color.white : new Color(1f, 1f, 1f, 0.8f);
        GUI.DrawTexture(rect, _kofi, ScaleMode.ScaleToFit, true);
        GUI.color = previous;
        if (GUI.Button(rect, GUIContent.none, GUIStyle.none))
        {
            Plugin.Log("Start screen: the Ko-fi logo was clicked, " + KofiUrl + " opens in the browser.");
            Application.OpenURL(KofiUrl);
        }
    }

    /// <summary>
    /// The credits at the bottom (author 2026-11-26): right "made with [Ko-fi logo]  Claude sign  heart  FireWorx", left "you like it? give me a [Ko-fi logo]"; the logo is a link to the Ko-fi page.
    /// The Claude sign and the heart are signs of a font when one has them (see <see cref="SymbolFont"/>), else plain words.
    /// </summary>
    internal static void Credit(int h, int w, Font font)
    {
        var size = Mathf.Max(11, h / 70);
        var symbolFont = SymbolFont(font, size);
        var style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft, fontSize = size, font = symbolFont ?? font, richText = true, wordWrap = false, normal = { textColor = new Color32(231, 229, 212, 120) } };
        var rowH = Mathf.Max(24f, h / 36f);
        var y = h - Mathf.Max(30f, h / 30f);
        var margin = Mathf.Max(16f, w / 100f);
        var logo = Kofi();
        var logoH = rowH * 0.95f;
        var logoW = logo == null ? 0f : logoH * logo.width / logo.height;
        var gap = 6f;

        // right: made with [logo] [spark] [heart] FireWorx. Every part is its own box on one centre line (author 2026-11-26: the signs stood at different heights in one rich text line);
        // the spark (the Claude sign) and the heart are pictures drawn by code, so they sit exactly in the middle of the line and need no font.
        var before = "made with" + (logo == null ? " Coffee, Claude and <3 FireWorx" : "");
        var name = logo == null ? "" : "FireWorx";
        var signH = logoH * 0.95f;
        var wBefore = style.CalcSize(new GUIContent(before)).x;
        var wName = logo == null ? 0f : style.CalcSize(new GUIContent(name)).x;
        var total = wBefore + (logo == null ? 0f : gap + logoW + gap + signH + gap + signH + gap + wName);
        var x = w - margin - total;
        var centre = y + rowH / 2f;
        GUI.Label(new Rect(x, y, wBefore + 4f, rowH), before, style);
        if (logo != null)
        {
            var at = x + wBefore + gap;
            KofiLogo(new Rect(at, centre - logoH / 2f, logoW, logoH));
            at += logoW + gap;
            var previous = GUI.color;
            GUI.color = Color.white;
            GUI.DrawTexture(new Rect(at, centre - signH / 2f, signH, signH), Spark(), ScaleMode.ScaleToFit, true);
            at += signH + gap;
            GUI.DrawTexture(new Rect(at, centre - signH / 2f, signH, signH), Heart(), ScaleMode.ScaleToFit, true);
            at += signH + gap;
            GUI.color = previous;
            GUI.Label(new Rect(at, y, wName + 4f, rowH), name, style);
            // left: you like it? give me a [logo]
            var ask = "you like it? give me a";
            var wAsk = style.CalcSize(new GUIContent(ask)).x;
            GUI.Label(new Rect(margin, y, wAsk + 4f, rowH), ask, style);
            KofiLogo(new Rect(margin + wAsk + gap, y + (rowH - logoH) / 2f, logoW, logoH));
        }
    }

    private static Texture2D _heart, _spark;

    /// <summary>A red heart as a picture (the curve (x^2+y^2-1)^3 - x^2 y^3 = 0), drawn by code.</summary>
    internal static Texture2D Heart()
    {
        if (_heart != null)
        {
            return _heart;
        }

        const int n = 128;
        var pixels = new Color32[n * n];
        for (var py = 0; py < n; py++)
        {
            for (var px = 0; px < n; px++)
            {
                float x = ((px + 0.5f) / n * 2f - 1f) * 1.35f, y = ((py + 0.5f) / n * 2f - 1f) * 1.35f + 0.12f;
                var f = Mathf.Pow(x * x + y * y - 1f, 3f) - x * x * y * y * y;
                pixels[py * n + px] = f <= 0f ? new Color32(255, 42, 42, 255) : new Color32(0, 0, 0, 0);
            }
        }

        _heart = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
        _heart.SetPixels32(pixels);
        _heart.Apply();
        return _heart;
    }

    /// <summary>The spark of the Claude sign as a picture: eight thin tapering rays from a small hub, orange, drawn by code.</summary>
    internal static Texture2D Spark()
    {
        if (_spark != null)
        {
            return _spark;
        }

        const int n = 128;
        var pixels = new Color32[n * n];
        var orange = new Color32(217, 119, 87, 255);
        for (var py = 0; py < n; py++)
        {
            for (var px = 0; px < n; px++)
            {
                float x = (px + 0.5f) / n * 2f - 1f, y = (py + 0.5f) / n * 2f - 1f;
                var inside = Mathf.Sqrt(x * x + y * y) < 0.16f;
                for (var k = 0; k < 8 && !inside; k++)
                {
                    var a = k * Mathf.PI / 4f;
                    float along = x * Mathf.Cos(a) + y * Mathf.Sin(a), across = Mathf.Abs(-x * Mathf.Sin(a) + y * Mathf.Cos(a));
                    inside = along > 0f && along < 0.97f && across < 0.1f * (1f - 0.55f * along / 0.97f);
                }

                pixels[py * n + px] = inside ? orange : new Color32(0, 0, 0, 0);
            }
        }

        _spark = new Texture2D(n, n, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear };
        _spark.SetPixels32(pixels);
        _spark.Apply();
        return _spark;
    }

    private static Texture2D Tile(Color color)
    {
        var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
        texture.SetPixel(0, 0, color);
        texture.Apply();
        return texture;
    }

    internal static GUIStyle ButtonStyle(int size)
    {
        if (_button == null)
        {
            _rest = Tile(new Color32(44, 44, 42, 255));
            _hot = Tile(new Color32(68, 66, 56, 255));
            _down = Tile(new Color32(197, 160, 72, 255));
            _button = new GUIStyle(GUI.skin.button) { fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, border = new RectOffset(0, 0, 0, 0) };
            _button.normal.background = _rest;
            _button.hover.background = _hot;
            _button.active.background = _down;
            _button.focused.background = _rest;
            _button.normal.textColor = Ink;
            _button.hover.textColor = Gold;
            _button.active.textColor = new Color32(20, 20, 20, 255);
            _button.focused.textColor = Ink;
        }

        _button.fontSize = size;
        _button.font = GameFont(); // null until the game has loaded its font: the standard one
        return _button;
    }

    /// <summary>EXIT: the game is closed. Should it still be running a few seconds later (the early quit of this game can hang), the process ends itself.</summary>
    internal static void Exit()
    {
        Plugin.Log("Start screen: EXIT pressed, the game is closed.");
        _exitAt = Time.unscaledTime;
        Application.Quit();
        System.Threading.Tasks.Task.Delay(6000).ContinueWith(_ =>
        {
            try
            {
                Plugin.Log("Start screen: the game did not close by itself, the process ends.");
                System.Diagnostics.Process.GetCurrentProcess().Kill();
            }
            catch (Exception)
            {
                // nothing more to do
            }
        });
    }

    private static bool _gameSettings, _gameSettingsSeen;
    private static float _gameSettingsAt;
    private static int _gameSettingsFrame = -1;
    private static bool _gameSettingsActive;

    /// <summary>Opens the settings of the game itself (author 2026-11-26): the same as its settings button in the bottom bar; the black screen steps aside while they are open.</summary>
    internal static void OpenGameSettings()
    {
        try
        {
            var bar = UnityEngine.Object.FindObjectOfType<EFT.UI.MenuTaskBar>(true);
            if (bar == null || bar._toggleButtons == null || !bar._toggleButtons.TryGetValue(EFT.UI.EMenuType.Settings, out var toggle) || toggle == null)
            {
                Plugin.Log("Start screen: the settings button of the game was not found.");
                return;
            }

            _timerAt = 0f; // the settings stop the timer
            _firstStart = false;
            _gameSettings = true;
            _gameSettingsSeen = false;
            _gameSettingsAt = Time.unscaledTime;
            toggle.isOn = true; // its listener opens the screen, as a click on the button does
            Plugin.Log("Start screen: the settings of the game were opened.");
        }
        catch (Exception e)
        {
            _gameSettings = false;
            Plugin.LogError("Start screen: the settings of the game could not be opened: " + e.Message);
        }
    }

    /// <summary>Closes the settings of the game again (the same toggle of the bottom bar that opened them).</summary>
    internal static void CloseGameSettings()
    {
        try
        {
            var bar = UnityEngine.Object.FindObjectOfType<EFT.UI.MenuTaskBar>(true);
            if (bar != null && bar._toggleButtons != null && bar._toggleButtons.TryGetValue(EFT.UI.EMenuType.Settings, out var toggle) && toggle != null)
            {
                toggle.isOn = false;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Start screen: the settings of the game could not be closed: " + e.Message);
        }

        _gameSettings = false;
    }

    /// <summary>The settings screen of the game is open (opened from here): the black screen is not drawn and the game gets its clicks.</summary>
    internal static bool GameSettingsOpen()
    {
        if (!_gameSettings)
        {
            return false;
        }

        if (_gameSettingsFrame != Time.frameCount)
        {
            _gameSettingsFrame = Time.frameCount;
            var screen = UnityEngine.Object.FindObjectOfType<EFT.UI.Settings.SettingsScreen>();
            _gameSettingsActive = screen != null && screen.gameObject.activeInHierarchy;
        }

        if (_gameSettingsActive)
        {
            _gameSettingsSeen = true;
        }

        if (_gameSettingsActive || (!_gameSettingsSeen && Time.unscaledTime < _gameSettingsAt + 4f))
        {
            Restore();
            return true;
        }

        _gameSettings = false;
        return false;
    }

    /// <summary>Opens our own settings window (author 2026-11-26, IDEAS 7); the black screen steps aside while it is open.</summary>
    internal static void OpenModSettings()
    {
        _timerAt = 0f; // the settings stop the timer
        _firstStart = false;
        _modSettings = true;
        ModSettings.Open();
    }

    private static bool _modSettings;

    internal static bool ModSettingsOpen()
    {
        if (!_modSettings)
        {
            return false;
        }

        if (!ModSettings.Visible)
        {
            _modSettings = false;
            return false;
        }

        Restore(); // our window is made of the same interface as the game: it needs the clicks
        return true;
    }

    internal static void OpenSettings()
    {
        try
        {
            var info = Chainloader.PluginInfos.Values.FirstOrDefault(i => i.Metadata.GUID == "com.bepis.bepinex.configurationmanager")
                       ?? Chainloader.PluginInfos.Values.FirstOrDefault(i => i.Instance != null && i.Instance.GetType().Name == "ConfigurationManager");
            var property = info?.Instance?.GetType().GetProperty("DisplayingWindow");
            if (property == null)
            {
                Plugin.Log("Start screen: the Configuration Manager was not found (press F12 to open it).");
                return;
            }

            property.SetValue(info.Instance, true);
            _timerAt = 0f; // the settings stop the timer
            _firstStart = false;
            _manager = info.Instance;
            _settingsOpen = true; // the black screen steps aside while the Configuration Manager is open and comes back when it is closed
            Plugin.Log("Start screen: the settings were opened.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Start screen settings: " + e.Message);
        }
    }
}

internal static class StartScreenGui
{
    /// <summary>Drawn from the OnGUI of the plugin (the way the other full-screen overlays are).</summary>
    // the words behind the letters of PROFESSIONAL as a running line (author 2026-11-26): as wide as the old line "Persistence Realism Openworld Fidelity Immersion", the words run through from the right to the left
    private const string TickerWords = "Persistence Realism Openworld Fidelity Essential Story Survival Immersion Overwhelming Narcotic Agony Lethal";
    private const string TickerGap = "     \u00B7     ";

    private static float _tickerAt;
    private static int _tickerFrame;

    private static void Ticker(Rect row, GUIStyle style)
    {
        var width = style.CalcSize(new GUIContent("Persistence Realism Openworld Fidelity Immersion")).x;
        var left = new GUIStyle(style) { alignment = TextAnchor.MiddleLeft, wordWrap = false };
        var text = TickerWords + TickerGap;
        var length = left.CalcSize(new GUIContent(text)).x;
        var window = new Rect((row.width - width) / 2f, row.y, width, row.height);
        // the game loads behind this screen and stands still for seconds: the line moves on by at most a thirtieth of a second per frame, so it does not jump (author 2026-11-29), on whole pixels
        if (Time.frameCount != _tickerFrame)
        {
            _tickerFrame = Time.frameCount;
            _tickerAt = (_tickerAt + Mathf.Min(Time.unscaledDeltaTime, 1f / 30f) * Mathf.Max(40f, Screen.height / 20f)) % length;
        }

        var offset = Mathf.Round(_tickerAt);
        GUI.BeginGroup(window);
        GUI.Label(new Rect(-offset, 0f, length + 40f, row.height), text, left);
        GUI.Label(new Rect(length - offset, 0f, length + 40f, row.height), text, left);
        GUI.EndGroup();
    }
    private static bool _understood;
    private static bool _overlapsOpen;
    private static Vector2 _overlapsScroll;

    /// <summary>
    /// The places of the game that another mod changes too (author 2026-12-22), over the start screen: the method, the other mod and its kind of patch, why PRO is there.
    /// CLOSE goes back; START stays as it was.
    /// </summary>
    private static void Overlaps(int w, int h, Font font, GUIStyle button, System.Collections.Generic.List<string> lines)
    {
        var previous = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.85f);
        GUI.DrawTexture(new Rect(0f, 0f, w, h), Texture2D.whiteTexture);
        var width = Mathf.Min(w * 0.8f, h * 1.5f);
        var line = Mathf.Max(22f, h * 0.03f);
        var height = Mathf.Min(h * 0.85f, line * (lines.Count * 3.4f + 7f));
        var box = new Rect((w - width) / 2f, (h - height) / 2f, width, height);
        GUI.color = new Color32(22, 22, 20, 255);
        GUI.DrawTexture(box, Texture2D.whiteTexture);
        GUI.color = StartScreen.Gold;
        GUI.DrawTexture(new Rect(box.x, box.y, box.width, 3f), Texture2D.whiteTexture);
        GUI.color = Color.white;

        var title = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, font = font, fontSize = Mathf.Max(18, h / 36), normal = { textColor = new Color32(230, 170, 80, 255) } };
        var text = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperLeft, wordWrap = true, font = font, fontSize = Mathf.Max(13, h / 58), normal = { textColor = StartScreen.Ink } };
        var bold = new GUIStyle(text) { fontStyle = FontStyle.Bold, normal = { textColor = StartScreen.Gold } };
        var y = box.y + line * 0.6f;
        GUI.Label(new Rect(box.x, y, width, line * 1.4f), "ALSO CHANGED BY OTHER MODS", title);
        y += line * 1.6f;
        GUI.Label(new Rect(box.x + 24f, y, width - 48f, line * 1.6f), "Two mods on one place need not clash. If something acts strangely there, try without the other mod.", text);
        y += line * 1.8f;

        var inner = width - 72f;
        var view = new Rect(box.x + 24f, y, width - 48f, box.yMax - line * 2.4f - y);
        var entries = lines.Select(PatchOverlap.Split).ToList();
        var content = entries.Count * line * 3.4f;
        _overlapsScroll = GUI.BeginScrollView(view, _overlapsScroll, new Rect(0f, 0f, inner, content));
        var ey = 0f;
        foreach (var e in entries)
        {
            GUI.Label(new Rect(0f, ey, inner, line), e.Place, bold);
            GUI.Label(new Rect(16f, ey + line, inner - 16f, line), "Also: " + e.Others, text);
            GUI.Label(new Rect(16f, ey + line * 2f, inner - 16f, line * 1.3f), "PRO: " + (e.Why.Length > 0 ? e.Why : "-"), text);
            ey += line * 3.4f;
        }

        GUI.EndScrollView();

        var bw = Mathf.Max(220f, w * 0.12f);
        if (GUI.Button(new Rect(box.x + (width - bw) / 2f, box.yMax - line * 2f, bw, line * 1.5f), "CLOSE", button))
        {
            _overlapsOpen = false;
        }

        GUI.color = previous;
    }

    /// <summary>The window over the start screen (drawn instead of its buttons, so nothing behind it can be clicked).</summary>
    private static void Warning(int w, int h, Font font, GUIStyle button, System.Collections.Generic.List<string> mods)
    {
        var previous = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, 0.85f);
        GUI.DrawTexture(new Rect(0f, 0f, w, h), Texture2D.whiteTexture);
        var width = Mathf.Min(w * 0.7f, h * 1.2f);
        var line = Mathf.Max(24f, h * 0.036f);
        var height = line * (mods.Count + 7);
        var box = new Rect((w - width) / 2f, (h - height) / 2f, width, height);
        GUI.color = new Color32(22, 22, 20, 255);
        GUI.DrawTexture(box, Texture2D.whiteTexture);
        GUI.color = StartScreen.Gold;
        GUI.DrawTexture(new Rect(box.x, box.y, box.width, 3f), Texture2D.whiteTexture);
        GUI.color = Color.white;

        var title = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold, font = font, fontSize = Mathf.Max(18, h / 36), normal = { textColor = new Color32(230, 90, 75, 255) } };
        var text = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = true, font = font, fontSize = Mathf.Max(14, h / 52), normal = { textColor = StartScreen.Ink } };
        var y = box.y + line * 0.8f;
        GUI.Label(new Rect(box.x, y, width, line * 1.4f), "INCOMPATIBLE MODS", title);
        y += line * 1.8f;
        GUI.Label(new Rect(box.x + 20f, y, width - 40f, line), "These mods do not work with PROFESSIONAL:", text);
        y += line * 1.3f;
        foreach (var mod in mods)
        {
            GUI.Label(new Rect(box.x + 20f, y, width - 40f, line), mod, new GUIStyle(text) { fontStyle = FontStyle.Bold });
            y += line;
        }

        GUI.Label(new Rect(box.x + 20f, y + line * 0.3f, width - 40f, line), "They may cause trouble. Remove them, or play on at your own risk.", text);
        var bw = Mathf.Max(260f, w * 0.14f);
        if (GUI.Button(new Rect(box.x + (width - bw) / 2f, box.yMax - line * 2f, bw, line * 1.5f), "UNDERSTOOD", button))
        {
            _understood = true;
            Plugin.Log("TEST incompatible: the warning was confirmed - ok.");
        }

        GUI.color = previous;
    }

    internal static void Draw()
    {
        if (!StartScreen.Visible)
        {
            StartScreen.Release();
            return;
        }

        if (Plugin.IsInRaid() && !StartScreen.Go)
        {
            StartScreen.Hide();
            return;
        }

        if (TransitNotice.Active)
        {
            StartScreen.Hide(); // the briefing has the screen, however the raid was started (author 2026-12-14: our menu showed through its loading part)
            return;
        }

        StartScreen.Tick();
        if (!StartScreen.Visible || StartScreen.SettingsOpen() || StartScreen.GameSettingsOpen() || StartScreen.ModSettingsOpen())
        {
            return;
        }

        StartScreen.Block();
        StartScreen.NoteFirstDraw();
        var previous = GUI.color;
        GUI.color = Color.black;
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
        GUI.color = Color.white;
        if (StartScreen.Go)
        {
            GUI.color = previous; // START pressed (author 2026-12-14): the menu goes away at once, only black until the briefing takes over (a stop after 60 s brings it back)
            return;
        }


        var h = Screen.height;
        var w = Screen.width;
        var font = StartScreen.GameFont();
        var small = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(14, h / 48), font = font, normal = { textColor = new Color32(231, 229, 212, 190) } };
        var big = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(28, h / 14), fontStyle = FontStyle.Bold, font = font, normal = { textColor = StartScreen.Gold } };
        var mid = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(20, h / 28), fontStyle = FontStyle.Bold, font = font, normal = { textColor = StartScreen.Ink } };

        var y = h * 0.14f;
        GUI.Label(new Rect(0f, y, w, h * 0.08f), "WELCOME", mid);
        y += h * 0.07f;
        GUI.Label(new Rect(0f, y, w, h * 0.06f), "TO", small);
        y += h * 0.06f;
        // an easter egg (author 2026-11-26): the mouse on the word TUSHONKA turns it into T*rk*v ;-)
        {
            const string prefix = "ESCAPE FROM ";
            var lineRect = new Rect(0f, y, w, h * 0.12f);
            var full = big.CalcSize(new GUIContent(prefix + "TUSHONKA"));
            var before = big.CalcSize(new GUIContent(prefix + "|")).x - big.CalcSize(new GUIContent("|")).x;
            var word = big.CalcSize(new GUIContent("TUSHONKA"));
            var left = (w - full.x) / 2f;
            var wordRect = new Rect(left + before, y + (lineRect.height - full.y) / 2f, word.x, full.y);
            if (wordRect.Contains(Event.current.mousePosition))
            {
                var leftStyle = new GUIStyle(big) { alignment = TextAnchor.MiddleLeft };
                const string turk = "T*rk*v ";

                GUI.Label(new Rect(left, y, w, lineRect.height), prefix + turk, leftStyle);
                // no font of the game or the system draws it (Unity's text has no emoji): the face is drawn as a picture
                var faceSize = full.y * 0.8f;
                var faceX = left + big.CalcSize(new GUIContent(prefix + turk + "|")).x - big.CalcSize(new GUIContent("|")).x;
                GUI.DrawTexture(new Rect(faceX, y + (lineRect.height - faceSize) / 2f, faceSize, faceSize), StartScreen.WinkFace(), ScaleMode.ScaleToFit, true);
                if (GUI.Button(wordRect, GUIContent.none, GUIStyle.none))
                {
                    StartScreen.OpenKofi("the easter egg of the title");
                }

                if (!StartScreen.EggLogged)
                {
                    StartScreen.EggLogged = true;
                    Plugin.Log("TEST start screen: the easter egg of the title was shown - ok.");
                }
            }
            else
            {
                GUI.Label(lineRect, prefix + "TUSHONKA", big);
            }
        }

        y += h * 0.17f;
        GUI.Label(new Rect(0f, y, w, h * 0.09f), "P\u00B7R\u00B7O\u00B7F\u00B7E\u00B7S\u00B7S\u00B7I\u00B7O\u00B7N\u00B7A\u00B7L", big);
        y += h * 0.09f;
        Ticker(new Rect(0f, y, w, h * 0.06f), small);

        var button = StartScreen.ButtonStyle(Mathf.Max(18, h / 32));
        var bw = Mathf.Max(260f, w * 0.16f);
        var bh = Mathf.Max(52f, h * 0.065f);
        var x = (w - bw) / 2f;
        y = h * 0.58f;
        if (StartScreen.Go)
        {
            GUI.Label(new Rect(0f, y, w, bh), "STARTING THE RAID ...", mid);
            if (GUI.Button(new Rect(x, y + bh + 16f, bw, bh), "EXIT", button))
            {
                StartScreen.Exit();
            }

            StartScreen.Credit(h, w, font);
            GUI.color = previous;
            return;
        }

        // incompatible mods (author 2026-11-29): a window over the screen names them; after UNDERSTOOD the screen is there again, START works (2026-12-22), a red line stays
        var blocked = Incompatible.All;
        if (blocked.Count > 0 && !_understood)
        {
            Warning(w, h, font, button, blocked);
            GUI.color = previous;
            return;
        }

        // the places other mods change too: the window is drawn instead of the buttons, so nothing behind it can be clicked
        if (_overlapsOpen)
        {
            Overlaps(w, h, font, button, PatchOverlap.All);
            GUI.color = previous;
            return;
        }

        // the maps are needed (author 2026-12-01: DynamicMaps; 5.0: the maps shipped with PRO, DynamicMaps is gone): without them no world map and no transit editor; a warning, START stays on
        if (!WorldMap.Available)
        {
#if SPT5
            const string noMaps = "The maps of PROFESSIONAL are missing (folder maps of the mod): no world map, no raid map, no transit editor. Install the mod again.";
#else
            const string noMaps = "DynamicMaps is not installed. It is needed: no world map, no transit editor, no markers on the raid map.";
#endif
            GUI.Label(new Rect(0f, h - Mathf.Max(90f, h / 10f), w, Mathf.Max(48f, h / 18f)), noMaps,
                new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, wordWrap = true, fontSize = Mathf.Max(14, h / 50), font = font, normal = { textColor = new Color32(255, 120, 90, 255) } });
        }

        if (GUI.Button(new Rect(x, y, bw, bh), "START", button))
        {
            StartScreen.Press("button");
        }

        // incompatible mods after UNDERSTOOD (author 2026-12-22: START is not locked, the hint is enough)
        if (blocked.Count > 0)
        {
            GUI.Label(new Rect(0f, h - Mathf.Max(64f, h / 15f) - Mathf.Max(30f, h / 32f), w, Mathf.Max(28f, h / 34f)), blocked.Count + " incompatible mod(s) installed - they may cause trouble",
                new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(12, h / 60), font = font, normal = { textColor = new Color32(255, 120, 90, 255) } });
        }
        if (GUI.Button(new Rect(x, y + bh + 16f, bw, bh), "MOD SETTINGS", button))
        {
            StartScreen.OpenModSettings();
        }

        if (GUI.Button(new Rect(x, y + (bh + 16f) * 2f, bw, bh), "BACK", button))
        {
            StartScreen.Back();
        }

        if (GUI.Button(new Rect(x, y + (bh + 16f) * 3f, bw, bh), "EXIT", button))
        {
            StartScreen.Exit();
        }

        var check = new GUIStyle(GUI.skin.toggle) { fontSize = Mathf.Max(14, h / 50), font = StartScreen.GameFont(), normal = { textColor = StartScreen.Ink }, onNormal = { textColor = StartScreen.Ink }, hover = { textColor = StartScreen.Gold }, onHover = { textColor = StartScreen.Gold } };
        var auto = GUI.Toggle(new Rect(x + bw + 18f, y + bh * 0.2f, bw, bh * 0.6f), Plugin.StartAutostart, "  Autostart" + (StartScreen.TimerLeft > 0 ? " (" + StartScreen.TimerLeft + " s)" : ""), check);
        if (auto != Plugin.StartAutostart)
        {
            Plugin.SetStartAutostart(auto);
        }

        // places of the game that another mod changes too (author 2026-12-22): a hint, START stays on
        var overlaps = PatchOverlap.All;
        if (overlaps.Count > 0)
        {
            var hint = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight, wordWrap = false, fontSize = Mathf.Max(12, h / 60), font = font, normal = { textColor = new Color32(230, 170, 80, 255) } };
            var row = new Rect(0f, h - Mathf.Max(64f, h / 15f), w, Mathf.Max(28f, h / 34f));
            var detailsStyle = new GUIStyle(button) { fontSize = hint.fontSize, padding = new RectOffset(10, 10, 2, 2) };
            var dw = detailsStyle.CalcSize(new GUIContent("DETAILS")).x + 8f;
            GUI.Label(new Rect(0f, row.y, w / 2f + w * 0.18f, row.height), overlaps.Count + " place(s) of the game are also changed by another mod", hint);
            if (GUI.Button(new Rect(w / 2f + w * 0.18f + 12f, row.y, dw, row.height), "DETAILS", detailsStyle))
            {
                _overlapsOpen = true;
                Plugin.Log("TEST patch overlap: the window was opened with " + overlaps.Count + " place(s) - ok.");
            }
        }

        // at the very bottom: the versions (SPT and the rest as the menu writes them, and ours; before the menu has made its label only ours)
        var version = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(11, h / 70), font = font, normal = { textColor = new Color32(231, 229, 212, 120) } };
        GUI.Label(new Rect(0f, h - Mathf.Max(30f, h / 30f), w, Mathf.Max(24f, h / 36f)), VersionLabel.Current ?? VersionLabel.Own, version);
        StartScreen.Credit(h, w, font);

        GUI.color = previous;
    }
}