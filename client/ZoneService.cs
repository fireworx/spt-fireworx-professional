using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using HarmonyLib;
using EFT;
using EFT.Achievements;
using EFT.Quests;
using EFT.UI;
using EFT.UI.Insurance;
using EFT.UI.Screens;
using SPTushonka.Reflection.Utils;
using UnityEngine.SceneManagement;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.Interactive;
using UnityEngine;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;

namespace Professional;

/// <summary>
/// Trader exfils no longer start an extraction. Standing inside the zone shows an
/// interaction prompt instead ("Open &lt;trader&gt;"), the raid keeps running.
/// </summary>
public static class ZoneService
{
    // identifier prefix the server gives hideout exfils (HideoutService.HideoutIdPrefix)
    private const string HideoutIdPrefix = "PRO_HO_";

    private enum ZoneKind
    {
        None,
        Trader,
        Hideout
    }

    private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static ExfiltrationPoint _currentPoint;
    private static ZoneKind _currentKind;
    private static List<string> _currentTraderIds;

    // set while we deliberately let the vanilla extraction start ("Exit and save")
    private static ExfiltrationPoint _allowExtractPoint;

    // the interaction object we put into the owner's AvailableInteractionState
    private static object _promptValue;
    private static float _nextPromptRefresh;

    public static bool IsInTraderZone => _currentPoint != null;

    /// <summary>
    /// Called from the exfil trigger-enter prefix. Returns true if the original method must be skipped
    /// (i.e. no extraction countdown should start).
    /// </summary>
    public static bool TryEnter(ExfiltrationPoint point, Collider collider)
    {
        if (Plugin.IsHeadless() || point == null || collider == null)
        {
            return false;
        }

        var gameWorld = Singleton<GameWorld>.Instance;
        var player = gameWorld?.GetPlayerByCollider(collider);
        var mainPlayer = gameWorld?.MainPlayer;
        if (player == null || mainPlayer == null || !Il2.Same(player, mainPlayer))
        {
            return false;
        }

        // the player picked "Exit and save": let the vanilla extraction start
        if (Il2.Same(_allowExtractPoint, point))
        {
            return false;
        }

        Classify(point, out var kind, out var traderIds);
        if (kind == ZoneKind.None)
        {
            // a quest exit (kept as a real extraction, the quest counts it): walking in does not start the countdown by itself, a question comes first (author 2026-11-27)
            if (Professional.Core.Services.ExfilService.IsQuestNativeExfil(point.Settings))
            {
                AskQuestExit(point, collider);
                return true;
            }

            return false;
        }

        // a trader or hideout point is used at its door; walking in only keeps the extraction from starting
        return true;
    }

    /// <summary>
    /// 5.0: the game reports a player in an exit by OnPlayerEnter (the interface trigger of 4.x is not called on the interop type). A trader or hideout point, or a quest exit, does not start its
    /// countdown by walking in (author 2026-12-11: the hideout point counted 20 s at once since it has entry points); only "Exit" in the menu does, with the time of the setting.
    /// </summary>
    public static bool TryEnterPlayer(ExfiltrationPoint point, Player player)
    {
        if (point == null || player == null || !Il2.Same(player, Singleton<GameWorld>.Instance?.MainPlayer) || Il2.Same(_allowExtractPoint, point))
        {
            return false;
        }

        var skip = TryEnter(point, PlayerCollider(null));
        if (skip && _enterLogged++ < 5)
        {
            Plugin.Log("TEST exit guard: walking into " + point.name + " starts no countdown (use the menu) - ok.");
        }

        return skip;
    }

    private static int _enterLogged;
    private static int _blockLogged;

    /// <summary>
    /// 5.0 (author 2026-12-11: the countdown still started by walking in, at the traders too, although OnPlayerEnter is held back): a trader, hideout or quest exit gets into Countdown only
    /// when our menu asked for it. Used by the guards on Proceed and on the status of the exit; <paramref name="way"/> tells in the log which way the game took.
    /// </summary>
    internal static bool BlockCountdown(ExfiltrationPoint point, Player player, string way)
    {
        if (Plugin.IsHeadless() || point == null || Il2.Same(_allowExtractPoint, point))
        {
            return false;
        }

        var main = Singleton<GameWorld>.Instance?.MainPlayer;
        if (main == null || (player != null && !Il2.Same(player, main)))
        {
            return false;
        }

        Classify(point, out var kind, out _);
        if (kind == ZoneKind.None && !Professional.Core.Services.ExfilService.IsQuestNativeExfil(point.Settings))
        {
            return false;
        }

        if (_blockLogged++ < 8)
        {
            Plugin.Log("TEST exit guard: " + way + " would start the countdown of " + point.name + " - held back (only Exit in the menu starts it) - ok.");
        }

        return true;
    }

    private static bool _viaCrate;

    private static void EnterZone(ExfiltrationPoint point, ZoneKind kind, List<string> traderIds, bool viaCrate)
    {
        if (!Il2.Same(_currentPoint, point))
        {
            _promptValue = null; // different zone -> rebuild the prompt
        }

        if (!Il2.Same(_currentPoint, point))
        {
            _promptBroken = false;
        }

        _currentPoint = point;
        _viaCrate = viaCrate;
        _currentKind = kind;
        _currentTraderIds = traderIds;
        if (kind == ZoneKind.Trader && traderIds != null)
        {
            // the traders of this zone are known from now on
            var map = FastTravel.CurrentMap();
            var met = traderIds.ToList();
            _ = Discovery.Note(map, met);
        }
        else if (kind == ZoneKind.Hideout)
        {
            _ = Discovery.Note(FastTravel.CurrentMap(), new[] { Discovery.HideoutId });
        }

        _nextPromptRefresh = 0f;
        ApplyPrompt(force: true);
    }

    /// <summary>True for a hideout point (Profi's hideout exfil), when the hideout zone menu is on.</summary>
    internal static bool IsHideoutPoint(ExfiltrationPoint point)
    {
        if (point == null)
        {
            return false;
        }

        Classify(point, out var kind, out _);
        return kind == ZoneKind.Hideout;
    }

    private static void Classify(ExfiltrationPoint point, out ZoneKind kind, out List<string> traderIds)
    {
        kind = ZoneKind.None;
        traderIds = null;
        if (ZoneLookup.TryGetTraderExfil(point.Settings, out traderIds))
        {
            kind = ZoneKind.Trader;
        }
        else if (ZoneLookup.TryGetCustomExfil(point.Settings, out var definition) &&
                 definition.Identifier != null &&
                 definition.Identifier.StartsWith(HideoutIdPrefix, StringComparison.OrdinalIgnoreCase))
        {
            kind = ZoneKind.Hideout;
        }
    }

    /// <summary>Called from Plugin.Update: keeps the prompt alive while the game rewrites the interaction state.</summary>
    private static bool _scenePreloaded;

    public static void Tick()
    {
        MessagesPanel.Tick();
        MessagesWindow.Tick();
        UiFixesGuard.Tick();
        ModSettings.Tick();
        HideoutRegen.Tick();
        HideoutHub.Tick();
        XpWatch.Tick();
        if (_unityLogUntil > 0f && Time.realtimeSinceStartup > _unityLogUntil)
        {
            _unityLogUntil = 0f;
            Application.logMessageReceived -= OnUnityLog;
        }

        // the menu UI scene (trader screens, weapon builds) is loaded once per raid, at its start (author 2026-11-28: without it the offers of the traders were missing on the left of the trader screen and the
        // first opening hung; the preload was taken out earlier and is put back)
        var inRaid = Plugin.IsInRaid() && Singleton<GameWorld>.Instance?.MainPlayer != null;
        if (!inRaid)
        {
            _scenePreloaded = false;
        }
        else if (!_scenePreloaded && !MonoBehaviourSingleton<MenuUI>.Instantiated)
        {
            // the trader screens live in the menu scene: load it once per raid, like InRaidTraders does
            _scenePreloaded = true;
            Plugin.Log("Preloading the menu UI scene.");
            TryLoadMenuUiScene();
        }
        DoorInteraction.Tick();
        MessagesPanel.BackHandler = DebugTravel.Active ? DebugTravel.Close : PocketMenu.TabOpen ? null : Plugin.ZoneMenuWindow && _currentPoint != null ? BackToMenu : null;
        if (_currentPoint == null)
        {
            return;
        }

        if (!Plugin.IsInRaid() || Singleton<GameWorld>.Instance?.MainPlayer == null)
        {
            Leave();
            return;
        }

        if (Time.unscaledTime < _nextPromptRefresh)
        {
            return;
        }

        _nextPromptRefresh = Time.unscaledTime + 0.1f;
        ApplyPrompt(force: false);
    }

    // ------------------------------------------------------------------------------------------
    // Moves the game's interaction prompt lower on the screen while a zone prompt is shown.
    // ------------------------------------------------------------------------------------------
    private static RectTransform _promptRect;
    private static Vector2 _promptBase, _promptWritten;
    private static bool _promptMoved;
    private static float _nextPromptSearch;
    private static bool _promptCandidatesLogged;

    private static RectTransform FindPromptRect()
    {
        // only the three types of the prompt are looked for (author 2026-11-28, perf check: the search over all MonoBehaviours took 150 ms and came every 3 seconds in a zone)
        RectTransform found = null;
        foreach (var type in new[] { typeof(EFT.UI.InteractionButtonsContainer), typeof(EFT.UI.ActionPanel), typeof(EFT.Hideout.InteractionPanel) })
        {
            foreach (var behaviour in Resources.FindObjectsOfTypeAll(Il2.Of(type)))
            {
                var component = behaviour as Component;
                if (component == null || !component.gameObject.activeInHierarchy)
                {
                    continue;
                }

                found = component.transform as RectTransform;
                break;
            }

            if (found != null)
            {
                break;
            }
        }

        if (!_promptCandidatesLogged)
        {
            _promptCandidatesLogged = true;
            Plugin.Trace("Prompt: " + (found == null ? "not found" : found.name));
        }

        return found;
    }

    private static void LowerPrompt()
    {
        var offset = Plugin.PromptOffset;
        var active = _promptValue != null && _currentKind != ZoneKind.None && offset != 0f;
        if (_promptRect != null && (!active || !_promptRect.gameObject.activeInHierarchy))
        {
            if (_promptMoved)
            {
                _promptRect.anchoredPosition = _promptBase; // back to where the game keeps it
            }

            _promptMoved = false;
            if (!_promptRect.gameObject.activeInHierarchy)
            {
                _promptRect = null; // gone: searched again next time; while it only is inactive it is kept (the search is expensive)
            }

            return;
        }

        if (!active)
        {
            return;
        }

        if (_promptRect == null)
        {
            if (Time.unscaledTime < _nextPromptSearch)
            {
                return;
            }

            _nextPromptSearch = Time.unscaledTime + 10f;
            _promptRect = FindPromptRect();
            _promptMoved = false;
            if (_promptRect == null)
            {
                return;
            }
        }

        var current = _promptRect.anchoredPosition;
        if (!_promptMoved || (current - _promptWritten).sqrMagnitude > 0.01f)
        {
            _promptBase = current; // the game moved it (or we have not touched it yet)
        }

        _promptWritten = _promptBase + new Vector2(0f, -offset);
        _promptRect.anchoredPosition = _promptWritten;
        _promptMoved = true;
    }

    private static float _questAskUntil;

    /// <summary>The player walked into a quest exit: ask before the extraction starts; after it the next raid starts by itself (StartScreen.ContinueAfterRaid).</summary>
    private static void AskQuestExit(ExfiltrationPoint point, Collider collider)
    {
        if (Time.unscaledTime < _questAskUntil || MessagesPanel.IsOpen)
        {
            return;
        }

        _questAskUntil = Time.unscaledTime + 3f;
        var name = point.Settings?.Name ?? "exit";
        Plugin.Log("TEST quest exit: asked before extracting at " + name + " - ok.");
        ConfirmExit(point, collider, "EXTRACT?", "Yes, extract at " + name + "   (Y / J / Enter)", true);
    }

    /// <summary>"Exit and save" asks first: Y, J or Enter confirm, N or Escape go back.</summary>
    private static void ConfirmExit(ExfiltrationPoint point, Collider collider, string title = "EXIT AND SAVE?", string yesLabel = "Yes, exit and save   (Y / J / Enter)", bool continueAfter = false)
    {
        MessagesPanel.Close();
        var group = new MessagesPanel.Group { Name = "Exit", Key = "confirm" };
        group.Rows.Add(new MessagesPanel.Row
        {
            Label = yesLabel,
            Verb = "YES",
            NoBulk = true,
            Act = () =>
            {
                MessagesPanel.Close();
                StartScreen.ContinueAfterRaid = continueAfter;
                LeaveRaid(point, collider);
                return System.Threading.Tasks.Task.FromResult(false);
            },
        });
        group.Rows.Add(new MessagesPanel.Row
        {
            Label = "No, stay   (N / Esc)",
            Verb = "NO",
            NoBulk = true,
            Act = () =>
            {
                BackToMenu();
                return System.Threading.Tasks.Task.FromResult(false);
            },
        });
        MessagesPanel.TileColumns = 3;
        MessagesPanel.Open(title, "MENU", "OK", new List<MessagesPanel.Group> { group }, null, false, null, null, true);
        MessagesPanel.ConfirmYes = () =>
        {
            MessagesPanel.Close();
            StartScreen.ContinueAfterRaid = continueAfter;
            LeaveRaid(point, collider);
        };
        MessagesPanel.ConfirmNo = BackToMenu;
    }

    /// <summary>"Exit and save" at a trader's door: the first press arms it, the second one within 6 seconds leaves the raid at once, the next raid goes on at the door (author 2026-11-28).</summary>
    internal static void ExitAtDoorArmed(DoorBinds.Bound door)
    {
        if (Time.unscaledTime - _exitArmedAt >= 6f)
        {
            _exitArmedAt = Time.unscaledTime;
            NotificationGate.Warn("Press Exit and save once more within 6 seconds to leave the raid.");
            return;
        }

        _exitArmedAt = -100f;
        var point = NearestExitPoint();
        var collider = PlayerCollider();
        if (point == null || collider == null)
        {
            NotificationGate.Warn("Exit and save is not possible here (no exit point on this map).");
            return;
        }

        MessagesPanel.Close();
        _resumeDoor = door;
        StartScreen.ContinueAfterRaid = false;
        Plugin.Log("TEST exit and save: left the raid straight from the door of a trader - ok.");
        LeaveRaid(point, collider);
    }
    private static float _exitArmedAt = -100f;

    /// <summary>The first press arms the exit (a note says so), the second one within 6 seconds leaves the raid (author 2026-11-28: the same two presses as the emergency exit of the mod menu).</summary>
    private static void ExitArmed(ExfiltrationPoint point, Collider collider)
    {
        if (Time.unscaledTime - _exitArmedAt < 6f)
        {
            _exitArmedAt = -100f;
            ExitNow(point, collider);
            return;
        }

        _exitArmedAt = Time.unscaledTime;
        NotificationGate.Warn("Press Exit and save once more within 6 seconds to leave the raid.");
    }

    /// <summary>The exit of the window at a trader (author 2026-12-03: saving at a trader must not end in the hideout): the place where the player stands is the place of the next raid, like at the door of a trader; null when no trader is here.</summary>
    internal static System.Action ExitAtTrader()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null || !TraderZoneAt(player, out var traders) || traders == null || !traders.Any())
        {
            return null;
        }

        return () =>
        {
            var now = GamePlayerOwner.MyPlayer;
            var spot = now != null ? now.Position : player.Position; // where the player stands at the second press
            ExitAtDoorArmed(new DoorBinds.Bound { Map = FastTravel.CurrentMap(), Title = TraderName(traders.First()), Middle = spot, Front = spot });
        };
    }

    /// <summary>"Exit and save" from the hideout menu: the raid is left at once, without the page that asks again (author 2026-11-28).</summary>
    private static void ExitNow(ExfiltrationPoint point, Collider collider)
    {
        MessagesPanel.Close();
        _resumeDoor = null; // the next raid goes on at the hideout
        StartScreen.ContinueAfterRaid = false;
        Plugin.Log("TEST exit and save: left the raid straight from the hideout menu - ok.");
        LeaveRaid(point, collider);
    }

    /// <summary>From a sub window (craft, stash, ...) back to the picture menu of the zone.</summary>
    private static void BackToMenu()
    {
        _resumeDoor = null;
        MessagesPanel.Close();
        OpenZoneMenu();
    }

    private static string _leftText;
    private static float _leftUntil;

    /// <summary>The info at the bottom right: the zone that was entered with the key for the menu, or that it was left.</summary>
    private static GUIStyle _hintStyle;

    public static void DrawHint()
    {
        string text = null;
        if (_currentPoint != null && !MessagesPanel.IsOpen)
        {
            var name = _currentKind == ZoneKind.Hideout ? "Hideout" : "Trader";
            text = _viaCrate ? name : name + " zone entered";
        }
        else if (_currentPoint == null && Time.unscaledTime < _leftUntil)
        {
            text = _leftText;
        }

        if (text == null)
        {
            return;
        }

        var width = 520f;
        var rect = new Rect(Screen.width - width - 24f, Screen.height - 64f, width, 30f);
        var style = _hintStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleRight, fontSize = 18, fontStyle = FontStyle.Bold }; // made once, not in every OnGUI call
        GUI.color = Color.black;
        GUI.Label(new Rect(rect.x + 1, rect.y + 1, rect.width, rect.height), text, style);
        GUI.color = Color.white;
        GUI.Label(rect, text, style);
    }

    /// <summary>The menu of the zone in the same window as the other lists, with the mouse.</summary>
    private static async void OpenZoneMenu()
    {
        var actions = ZoneActions();
        var stationFrames = actions.Any(x => x.Label == "Stations") ? await StationsWindow.Frames() : null;
        var group = new MessagesPanel.Group { Name = _currentKind == ZoneKind.Hideout ? "Hideout" : "Trader", Key = "menu" };
        foreach (var (label, action) in actions)
        {
            var run = action;
            if (label.Length == 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Blank = true, Label = "", NoBulk = true });
                continue;
            }

            Item letterItem = null;
            group.Rows.Add(new MessagesPanel.Row
            {
                Item = label.StartsWith("Repair", StringComparison.Ordinal) ? MenuItem("591094e086f7747caa7bb2ef") : label == "Read messages" ? (InfoTemplate("Diary") is string diary ? (letterItem = MenuItem(diary)) : null) : label == "Build hideout" ? (InfoTemplate("Manual") is string manual ? MenuItem(manual) : MenuPicture(label)) : label == "Fast travel" ? MenuItem("62a0a124de7ac81993580542") : label == "Stations" && StationsPictures() != null ? null : TraderByLabel.ContainsKey(label) ? null : MenuPicture(label),
                Item2 = label.StartsWith("Repair", StringComparison.Ordinal) ? MenuItem("5910968f86f77425cf569c32") : label == "Cases" ? MenuItem("5798a2832459774b53341029") : null, // Cases: key tool and a plan map, one above the other on a diagonal
                Quad = label == "Stations" ? StationsPictures() : null,
                QuadFrames = label == "Stations" ? stationFrames : null,
                Letter = label == "Read messages" && letterItem == null,
                Map = false,
                Portrait = PortraitFor(label),
                Arrow = label == "Open stash" ? true : label == "Stash items" ? false : (bool?)null,
                Label = label,
                Verb = "OPEN",
                NoBulk = true,
                Act = () =>
                {
                    MessagesPanel.Close();
                    run();
                    return System.Threading.Tasks.Task.FromResult(false);
                },
            });
        }

        MessagesPanel.TileColumns = 4; // test: four columns (it was 3, or 4 with Fence)
        MessagesPanel.Open(group.Name.ToUpperInvariant() + " ZONE", "MENU", "OPEN", new List<MessagesPanel.Group> { group }, null, false, null, null, true);
    }

    // the pictures of the menu: items of the game that stand for the entries (an unknown one is just left out)
    private static readonly (string Word, string Tpl)[] Pictures =
    [
        ("Build", "5c06779c86f77426e00dd782"), // wires
        ("Craft", "590c2e1186f77425357b6124"), // toolset
        ("Repair", "5910968f86f77425cf569c32"), // weapon repair kit
        ("Stash items", "5b7c710788a4506dec015957"), // lucky scav junk box, arrow down
        ("Open stash", "5b7c710788a4506dec015957"), // lucky scav junk box, arrow up
        ("stash", "590c60fc86f77412b13fddcf"), // documents case
        ("Scav case", "5b7c710788a4506dec015957"), // lucky scav junk box
        ("Cultist circle", "5fc64ea372b0dd78d51159dc"), // cultist knife
        ("Stands", "59f32c3b86f77472a31742f0"), // BEAR dog tag
        ("Stations", "5d1b36a186f7742523398433"), // metal fuel tank
        ("Rest", "5448fee04bdc2dbc018b4567"), // water bottle
        ("Bed", "5448fee04bdc2dbc018b4567"), // water bottle
        ("Cases", "59fafd4b86f7745ca07e1232"), // keytool
        ("Key ring", "59fafd4b86f7745ca07e1232"), // keytool
        ("Quests", "590c60fc86f77412b13fddcf"),
        ("Exit", "544fb45d4bdc2dee738b4568"), // Salewa
        ("Fast travel", "5d1b371186f774253763a656"),
        ("Delivery", "5696686a4bdc2da3298b456a"), // dollars
        ("Open", "5449016a4bdc2d6f028b456f"),
    ];

    private static readonly Dictionary<string, string> TraderMoney = new Dictionary<string, string>
    {
        ["5935c25fb3acc3127c3d8cd9"] = "5696686a4bdc2da3298b456a", // Peacekeeper: dollars
        ["58330581ace78e27b8b10cee"] = "569668774bdc2da2298b4568", // Skier: euros
    };

    private static readonly Dictionary<string, string> TraderLabels = new Dictionary<string, string>();

    private static Item MenuItem(string tpl)
    {
        try
        {
            return ItemTile.FromTpl(tpl);
        }
        catch (Exception e)
        {
            Plugin.LogError("Zone menu: no picture for " + tpl + ": " + e.Message);
            return null;
        }
    }

    // trader portraits, the same pictures as on the trader screen; found by name because the type names change between versions
    private static readonly Dictionary<string, string> TraderByLabel = new Dictionary<string, string>();
    private static readonly Dictionary<string, object> PortraitJobs = new Dictionary<string, object>();
    private static Dictionary<string, string> TraderAvatars;
    private static readonly Dictionary<string, float> PortraitRetry = new Dictionary<string, float>();

    private static Func<Sprite> PortraitFor(string label)
    {
        if (!TraderByLabel.TryGetValue(label, out var id))
        {
            return null;
        }

        return () => PortraitSprite(id);
    }

    internal static Sprite PortraitSprite(string id)
    {
        try
        {
            // a destroyed picture or a loading that gave nothing is tried again, the latter after half a minute
            if (PortraitJobs.TryGetValue(id, out var old) && (old is Sprite gone && gone == null || old == null && Time.unscaledTime >= (PortraitRetry.TryGetValue(id, out var when) ? when : 0f)))
            {
                PortraitJobs.Remove(id);
            }

            if (!PortraitJobs.TryGetValue(id, out var job))
            {
                PortraitRetry[id] = Time.unscaledTime + 5f;
                job = StartPortrait(id);
                PortraitJobs[id] = job;
            }

            if (job is Sprite sprite)
            {
                return sprite;
            }

            if (job != null && job.GetType().GetProperty("IsCompleted")?.GetValue(job) is true)
            {
                var result = job.GetType().GetProperty("Result")?.GetValue(job) as Sprite;
                PortraitJobs[id] = result;
                return result;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Trader portrait: " + e.Message);
            PortraitJobs[id] = null;
        }

        return null;
    }

    /// <summary>The portrait from the server: the picture the trader screen itself uses (/files/trader/avatar/ID).</summary>
    private static System.Threading.Tasks.Task _avatarList;

    private static async System.Threading.Tasks.Task ReadAvatars()
    {
        var reply = Newtonsoft.Json.Linq.JObject.Parse(await RequestHandler.GetJsonAsync("/client/trading/api/traderSettings"));
        var found = new Dictionary<string, string>();
        foreach (var entry in reply["data"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
        {
            var key = (string)entry["_id"];
            var avatar = (string)entry["avatar"];
            if (!string.IsNullOrEmpty(key) && !string.IsNullOrEmpty(avatar))
            {
                found[key] = avatar;
            }
        }

        TraderAvatars = found;
    }

    private static async System.Threading.Tasks.Task<Sprite> LoadPortrait(string id)
    {
        var paths = new List<string>();
        try
        {
            // the server knows the file of each trader (vanilla ones are named after the trader, not the id); every picture waits for the same list (asked for at the same moment, the second one saw an
            // empty list, found no file and stayed black, author 2026-12-05)
            await (_avatarList ??= ReadAvatars());
        }
        catch (Exception e)
        {
            _avatarList = null; // asked for again the next time
            Plugin.Trace("Trader portrait: could not read the trader settings: " + e.Message);
        }

        try
        {
            Plugin.Trace("Trader portrait: the server names " + (TraderAvatars != null && TraderAvatars.TryGetValue(id, out var shown) ? shown : "no avatar") + " for " + id
                + " (" + TraderAvatars?.Count + " traders with an avatar).");
            if (TraderAvatars != null && TraderAvatars.TryGetValue(id, out var known))
            {
                var full = known.StartsWith("/") ? known : "/" + known;
                var dot = full.LastIndexOf('.');
#if SPT5
                // SPT 5.0 keeps the pictures as png while the trader data still names a jpg: the png is asked for first (every miss is a red NotFound in the log, 2026-12-12)
                if (dot > full.LastIndexOf('/'))
                {
                    paths.Add(full.Substring(0, dot) + ".png");
                }

                paths.Add(full);
#else
                paths.Add(full);
                if (dot > full.LastIndexOf('/'))
                {
                    paths.Add(full.Substring(0, dot)); // the game asks for it without the ending
                    paths.Add(full.Substring(0, dot) + ".png");
                }
#endif
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Trader portrait: could not read the trader settings: " + e.Message);
        }

#if SPT5
        paths.Add("/files/trader/avatar/" + id + ".png");
#else
        paths.Add("/files/trader/avatar/" + id + ".jpg");
#endif
        foreach (var path in paths.Distinct())
        {
            try
            {
                var bytes = await RequestHandler.GetDataAsync(path);
                if (bytes == null || bytes.Length < 100)
                {
                    continue;
                }

                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                // read directly (2026-12-12: the call by reflection with a byte array finds nothing under IL2CPP, every portrait from the server "could not be read")
                if (texture.LoadImage(bytes))
                {
                    // kept out of the clean-up of unused assets (memory cleaners destroyed the portraits and the rows stayed black, author 2026-12-05)
                    texture.hideFlags = HideFlags.HideAndDontSave;
                    var made = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f));
                    made.hideFlags = HideFlags.HideAndDontSave;
                    return made;
                }

                Plugin.Trace("Trader portrait: " + path + " is not a picture the game can read (" + bytes.Length + " bytes).");
            }
            catch (Exception e)
            {
                Plugin.Trace("Trader portrait from the server (" + path + "): " + e.Message);
            }
        }

        return null;
    }

    private static object StartPortrait(string id) => LoadPortrait(id);

    private static readonly Dictionary<string, string> FoundTemplates = new Dictionary<string, string>();

    /// <summary>The template of an info item (Diary, Manual, ...) found by its short name among all templates of the game; null if there is none.</summary>
    private static string InfoTemplate(string shortName)
    {
        if (FoundTemplates.TryGetValue(shortName, out var known))
        {
            return known;
        }

        FoundTemplates[shortName] = null;
        try
        {
            const string infoClass = "5448ecbe4bdc2d60728b4568";
            var factory = Singleton<ItemFactory>.Instance;
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            var sources = factory.GetType().GetProperties(flags).Select(p => p.GetIndexParameters().Length == 0 ? p.GetValue(factory) : null)
                .Concat(factory.GetType().GetFields(flags).Select(f => f.GetValue(factory)));
            var found = new List<(string Id, bool Info)>();
            foreach (var source in sources.OfType<IDictionary>())
            {
                foreach (var template in source.Values)
                {
                    var type = template?.GetType();
                    var id = (type?.GetProperty("_id", flags) ?? type?.GetProperty("Id", flags))?.GetValue(template)?.ToString();
                    if (string.IsNullOrEmpty(id) || !string.Equals((id + " ShortName").Localized(), shortName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var parent = (type.GetProperty("_parent", flags) ?? type.GetProperty("ParentId", flags))?.GetValue(template)?.ToString();
                    found.Add((id, parent == infoClass));
                }
            }

            var pick = found.Where(x => x.Info).Select(x => x.Id).FirstOrDefault() ?? found.Select(x => x.Id).FirstOrDefault();
            FoundTemplates[shortName] = pick;
            Plugin.Log("Menu picture: " + shortName + " -> " + (pick ?? "not found") + " (" + found.Count + " candidates: " + string.Join(", ", found.Select(x => x.Id)) + ").");
            return pick;
        }
        catch (Exception e)
        {
            Plugin.LogError("Menu picture for " + shortName + ": " + e.Message);
        }

        return null;
    }

    /// <summary>Stations: a motor, the metal fuel tank, a water filter and a bitcoin, two by two; null if one of them is not found.</summary>
    private static Item[] StationsPictures()
    {
        var motor = InfoTemplate("Motor");
        var filter = InfoTemplate("WFilter");
        var bitcoin = InfoTemplate("0.2BTC");
        if (motor == null || filter == null || bitcoin == null)
        {
            return null;
        }

        var items = new[] { MenuItem(motor), MenuItem("5d1b36a186f7742523398433"), MenuItem(filter), MenuItem(bitcoin) };
        return items.Any(x => x == null) ? null : items;
    }

    private static Item MenuPicture(string label)
    {
        try
        {
            if (TraderLabels.TryGetValue(label, out var money))
            {
                return ItemTile.FromTpl(money);
            }

            foreach (var (word, tpl) in Pictures)
            {
                if (label.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return ItemTile.FromTpl(tpl);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Zone menu: no picture for " + label + ": " + e.Message);
        }

        return null;
    }

    private static void Leave(bool quiet = false)
    {
        if (_currentPoint != null && !quiet)
        {
            _leftText = (_currentKind == ZoneKind.Hideout ? "Hideout" : "Trader") + " zone left";
            _leftUntil = Time.unscaledTime + 3f;
        }

        ClearPrompt();
        TakeBackStash();
        _currentPoint = null;
        _viaCrate = false;
        _currentKind = ZoneKind.None;
        _currentTraderIds = null;
        _promptValue = null;
        _promptBroken = false;
        MessagesPanel.Close();
    }

    // "Read messages": opens the messages window.
    internal static async void ShowMessages()
    {
        // the window with three columns (TODO 17, notes/PLAN-Nachrichten.md); the old list was removed on 2026-11-27 (commit before: see notes/fallback/README.md)
        MessagesWindow.Open();
    }

    // ------------------------------------------------------------------------------------------
    // Step 4: open the trader screen in raid.
    // ------------------------------------------------------------------------------------------
    private static Inventory _stashLent;

    private static void TakeBackStash()
    {
        if (_stashLent == null)
        {
            return;
        }

        try
        {
            _stashLent.Stash = null;
            Plugin.Log("Took the lent stash back.");
        }
        catch (Exception ex)
        {
            Plugin.LogError("Could not take back the lent stash: " + ex.Message);
        }

        _stashLent = null;
    }

    private static bool _traderScreenOpen;
    private static string _openTraderId = "";
    private static bool _buildsOpen; // the weapon builds screen
    private static bool _openingBuilds;
    private static EditBuildScreen.EditBuildScreenController _buildsController;
    private static EFT.UI.WeaponModding.WeaponModdingScreen.WeaponModdingScreenController _moddingController;
    private static bool _modding; // the screen that is open (or about to open) is the modding screen (Modify), not the builds screen
    private static bool _buildsPatched;

    // the screen checks every item with code made for the menu; an item it cannot judge is simply left out of the parts list
    private static Exception BuildsAcceptableFailed(Exception __exception, ref bool __result)
    {
        if (__exception != null && _buildsOpen)
        {
            __result = false;
            return null;
        }

        return __exception;
    }

    private static void PatchBuilds()
    {
        if (_buildsPatched)
        {
            return;
        }

        _buildsPatched = true;
        var method = typeof(EditBuildScreen).GetMethod("IsAcceptableItem", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        if (method == null)
        {
            Plugin.LogError("Weapon builds: IsAcceptableItem not found.");
            return;
        }

        new Harmony("pro.builds").Patch(method, finalizer: new HarmonyMethod(typeof(ZoneService), nameof(BuildsAcceptableFailed)));
        Plugin.Log("Weapon builds: item check guarded.");
    }

    private static float _buildsLogUntil;
    private static bool _buildsLogHooked;

    // Unity's own errors (an exception while the screen opens is swallowed by the game and shows up only there)
    private static void BuildsUnityLog(string condition, string stackTrace, LogType type)
    {
        if (Time.realtimeSinceStartup < _buildsLogUntil && (type == LogType.Error || type == LogType.Exception || type == LogType.Assert))
        {
            Plugin.LogError("[Unity " + type + "] " + condition + "\n" + stackTrace);
        }
    }
    private sealed class RaisedCanvas
    {
        public Canvas Canvas;
        public bool Override;
        public int Order;
        /// <summary>The sorting order it gets while the trader screen is open (500; the game's windows get more).</summary>
        public int Level = 500;
    }

    private static readonly List<RaisedCanvas> _raised = new List<RaisedCanvas>();
    private static bool _menuRaised;
    private static int _openFrames;

    /// <summary>
    /// The raid's HUD is drawn over the trader screen. While the screen is open its canvases are put in
    /// front of everything, and the HUD of HUD mods (HudBreakout, see <see cref="HudGuard"/>) is switched off.
    /// </summary>
    private static void RaiseMenu(bool on)
    {
        try
        {
            if (on)
            {
                if (!_menuRaised)
                {
                    var ui = MonoBehaviourSingleton<MenuUI>.Instantiated ? MonoBehaviourSingleton<MenuUI>.Instance : null;
                    var start = ui?.TraderScreensGroup != null ? ui.TraderScreensGroup.transform : ui?.transform;
                    if (_buildsOpen)
                    {
                        start = BuildsScreenTransform() ?? start; // the builds screen sits in its own canvas
                    }

                    if (start == null)
                    {
                        return;
                    }

                    _raised.Clear();
                    foreach (var canvas in start.GetComponentsInParent<Canvas>(true))
                    {
                        _raised.Add(new RaisedCanvas { Canvas = canvas, Override = canvas.overrideSorting, Order = canvas.sortingOrder });
                    }

                    // the game's own dialogs (confirmations, hand-in windows) sit in the canvas of the item UI: above the screen
                    var windows = EFT.UI.ItemUiContext.Instance;
                    if (windows != null)
                    {
                        foreach (var canvas in windows.GetComponentsInParent<Canvas>(true))
                        {
                            var known = _raised.FirstOrDefault(r => r.Canvas == canvas);
                            if (known != null)
                            {
                                known.Level = 600;
                            }
                            else
                            {
                                _raised.Add(new RaisedCanvas { Canvas = canvas, Override = canvas.overrideSorting, Order = canvas.sortingOrder, Level = 600 });
                            }
                        }
                    }

                    _menuRaised = true;
                    Plugin.Log("Trader screen: raising " + string.Join(", ", _raised.Select(r =>
                        r.Canvas.name + " (order " + r.Order + ", " + r.Canvas.renderMode + ", override " + r.Override + ")").ToArray()));
                }

                foreach (var raised in _raised)
                {
                    if (raised.Canvas != null)
                    {
                        raised.Canvas.overrideSorting = true;
                        raised.Canvas.sortingOrder = raised.Level;
                    }
                }

                HudGuard.Hide();
            }
            else if (_menuRaised)
            {
                _menuRaised = false;
                HudGuard.Restore();
                foreach (var raised in _raised)
                {
                    if (raised.Canvas != null)
                    {
                        raised.Canvas.overrideSorting = raised.Override;
                        raised.Canvas.sortingOrder = raised.Order;
                    }
                }

                _raised.Clear();
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError("RaiseMenu: " + ex.Message);
            _menuRaised = false;
            HudGuard.Restore();
        }
    }

    /// <summary>
    /// While our trader screen is open: keep the mouse cursor visible and free (the raid hides and locks it).
    /// Called from Plugin.LateUpdate.
    /// </summary>
    public static void LateTick()
    {
        StatsGuard.Tick();
        FreeMouse();
#if SPT5
        GameCursor();
#endif
        LowerPrompt();

        if (!_traderScreenOpen && !_buildsOpen)
        {
            RaiseMenu(false);
            return;
        }

        RaiseMenu(true);
        if (_buildsOpen)
        {
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
            return;
        }

        var group = MonoBehaviourSingleton<MenuUI>.Instantiated
            ? MonoBehaviourSingleton<MenuUI>.Instance.TraderScreensGroup
            : null;
        _openFrames++;
        if (_openFrames > 10 && (group == null || !group.gameObject.activeInHierarchy))
        {
            _traderScreenOpen = false;
            _openFrames = 0;
            _unityLogUntil = Time.realtimeSinceStartup + 5f;
            return;
        }

        Cursor.visible = true;
        Cursor.lockState = CursorLockMode.None;
    }

#if SPT5
    private static bool _cursorShown;

    /// <summary>
    /// The game's own mouse pointer over our windows (author 2026-12-11: on the raid map no pointer was seen). In a raid the game sets its pointer to "Invisible" (a clear picture), so a pointer
    /// switched on by us stayed unseen; while one of our windows is open the game's normal pointer is set, when they are closed the clear one again (if the game has not set another meanwhile).
    /// </summary>
    private static void GameCursor()
    {
        try
        {
            var ours = PointerWindowOpen() || _traderScreenOpen || _buildsOpen;
            // the game's pointer class is only touched in a raid with one of our windows open (author 2026-12-11: read in every frame from the start, it crashed the game while it was
            // still loading - a static of the game read before the game has set it up is a crash, not an exception)
            if (!(ours && Plugin.IsInRaid()) && !_cursorShown)
            {
                return;
            }

            var current = EFT.UI.CursorSwitcher._currentCursor;
            if (ours && current == EFT.UI.ECursorType.Invisible)
            {
                EFT.UI.CursorSwitcher.SetCursor(EFT.UI.ECursorType.Idle);
                if (!_cursorShown)
                {
                    Plugin.Log("TEST game cursor: the game's pointer was invisible, set to its normal pointer while our window is open - ok.");
                }

                _cursorShown = true;
            }
            else if (!ours && _cursorShown)
            {
                _cursorShown = false;
                if (current == EFT.UI.ECursorType.Idle && Plugin.IsInRaid())
                {
                    EFT.UI.CursorSwitcher.SetCursor(EFT.UI.ECursorType.Invisible);
                }

                Plugin.Log("TEST game cursor: our window closed, the pointer is " + (Plugin.IsInRaid() ? "clear again" : "left as it is") + " - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Game cursor: " + e.Message);
        }
    }
#endif

    /// <summary>One of our windows that wants the mouse pointer is open: all but the raid map (author 2026-12-14: "mauszeiger sperren", the mouse stays with the game there).</summary>
    internal static bool PointerWindowOpen() => VStash.IsOpen || MessagesPanel.IsOpen || MessagesWindow.Visible || ModSettings.Visible || HideoutHub.Visible || ModHelp.IsOpen;

    /// <summary>One of our own windows is open (the stash window, a panel, the messages, the settings, the hideout, the help, the raid map).</summary>
    internal static bool OurWindowOpen() => VStash.IsOpen || MessagesPanel.IsOpen || MessagesWindow.Visible || ModSettings.Visible || HideoutHub.Visible || ModHelp.IsOpen
#if SPT5
        || RaidMap.IsOpen
#endif
        ;

    /// <summary>
    /// Every frame: while one of our windows is open the mouse pointer is shown and free (the raid hides and locks it again and again). The one place for it (author 2026-12-11:
    /// each window did this itself, the raid map was missing for a while).
    /// </summary>
    private static void FreeMouse()
    {
        if (PointerWindowOpen())
        {
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }
    }

    private static bool _openingTrader;
    private static float _unityLogUntil;

    private static void OnUnityLog(string condition, string stackTrace, LogType type)
    {
        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
        {
            Plugin.LogError("[Unity " + type + "] " + condition + "\n" + stackTrace);
        }
    }


    private static void OpenTrader(string traderId)
    {
        if (_openingTrader)
        {
            return;
        }

        Plugin.Instance.StartCoroutine(OpenTraderRoutine(traderId));
    }

    private static IEnumerator OpenTraderRoutine(string traderId)
    {
        _openingTrader = true;
        try
        {
            // 1. The trader screens live in the menu UI scene, which is not loaded in a raid.
            if (!MonoBehaviourSingleton<MenuUI>.Instantiated)
            {
                // already requested at raid start? then only wait, do not load a second copy
                if (!_scenePreloaded)
                {
                    _scenePreloaded = true;
                    if (!TryLoadMenuUiScene())
                    {
                        NotificationGate.Warn("Could not load the trader UI.");
                        yield break;
                    }
                }

                var deadline = Time.realtimeSinceStartup + 30f;
                while (!MonoBehaviourSingleton<MenuUI>.Instantiated && Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                }

                if (!MonoBehaviourSingleton<MenuUI>.Instantiated)
                {
                    var loaded = new List<string>();
                    for (var i = 0; i < SceneManager.sceneCount; i++)
                    {
                        loaded.Add(SceneManager.GetSceneAt(i).name);
                    }

                    Plugin.LogError("MenuUI did not appear after loading the menu UI scene. Loaded scenes: " +
                                    string.Join(", ", loaded) + "; MenuUI objects: " +
                                    Resources.FindObjectsOfTypeAll<MenuUI>().Length);
                    NotificationGate.Warn("Could not load the trader UI.");
                    yield break;
                }

                // let the screens register themselves
                yield return null;
            }

            // BepInEx does not mirror Unity's own log here, so forward errors while the screen opens
            if (Plugin.DebugUnityErrors)
            {
                Application.logMessageReceived -= OnUnityLog;
                Application.logMessageReceived += OnUnityLog;
                _unityLogUntil = Time.realtimeSinceStartup + 15f;
            }

            UnlockTrader(traderId);
            ShowTraderScreen(traderId);

            for (var i = 0; i < 5; i++)
            {
                yield return null;
            }

            _traderScreenOpen = true;
            _openTraderId = traderId;
            _openFrames = 0;
            if (Plugin.DebugUnityErrors)
            {
                _unityLogUntil = Time.realtimeSinceStartup + 900f; // keep forwarding errors while the screen is open
            }

            try
            {
                var group = MonoBehaviourSingleton<MenuUI>.Instance?.TraderScreensGroup;
                Plugin.Log("Trader screen state: group=" + (group == null ? "null" : group.name) +
                           ", activeSelf=" + (group != null && group.gameObject.activeSelf) +
                           ", activeInHierarchy=" + (group != null && group.gameObject.activeInHierarchy));
            }
            catch (Exception ex)
            {
                Plugin.LogError("Trader screen diagnostics failed: " + ex.Message);
            }
        }
        finally
        {
            _openingTrader = false;
        }
    }

    private class UnlockResponse
    {
        public bool Ok { get; set; }
        public string Error { get; set; }
    }

    /// <summary>
    /// Profi disables every trader in a raid except the exit's own one. Ask our server mod to enable
    /// this trader in the profile, then mirror it on the client-side trader object.
    /// </summary>
    private static void UnlockTrader(string traderId)
    {
        try
        {
            var json = RequestHandler.PostJson("/pro/unlock",
                JsonConvert.SerializeObject(new { TraderId = traderId }));
            var resp = JsonConvert.DeserializeObject<UnlockResponse>(json);
            if (resp == null || !resp.Ok)
            {
                Plugin.LogError($"Trader unlock refused: {resp?.Error}");
                return;
            }

            var session = ClientAppUtils.GetClientApp()?.Session;
            var trader = session?.Traders?.FirstOrDefault(t => t != null && t.Id == traderId);
            var info = trader?.Info;
            if (info == null)
            {
                return;
            }

            info.SetDisabled(false);

            foreach (var name in new[] { "Unlocked" })
            {
                var member = FindMember(info.GetType(), name);
                if (member != null && MemberType(member) == typeof(bool))
                {
                    SetValue(member, info, true);
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Trader unlock failed: {ex}");
        }
    }

    private static void ShowTraderScreen(string traderId)
    {
        try
        {
            var mainPlayer = Singleton<GameWorld>.Instance?.MainPlayer;
            var session = ClientAppUtils.GetClientApp()?.Session;
            if (mainPlayer == null || session == null)
            {
                NotificationGate.Warn("Trader screen: no player or session.");
                return;
            }

            var traders = session.Traders?.Where(t => t != null && t.Info != null).ToList();
            var trader = traders?.FirstOrDefault(t => string.Equals(t.Id, traderId, StringComparison.Ordinal));
            if (trader == null)
            {
                Plugin.LogError($"Trader {traderId} not found in the session.");
                NotificationGate.Warn($"{TraderName(traderId)} is not available.");
                return;
            }

            if (!trader.Info.Available)
            {
                NotificationGate.Warn(
                    $"{TraderName(traderId)} is not unlocked yet.");
                return;
            }

            // The trade screen is built around one stash grid. In a raid there is none, so lend it a stand-in
            // whose grid lists what the player carries; trades are settled locally (see LocalTrade).
            StatsGuard.Begin(mainPlayer.Profile); // before the stand-in stash lists anything
            NotificationGate.Open(3f);
            var inventory = mainPlayer.Profile.Inventory;
            var lentStash = false;
            if (inventory.Stash == null)
            {
                inventory.Stash = LocalTrade.BuildPackStash(mainPlayer);
                lentStash = true;
            }

            LocalTrade.Active = true;

            // Profi keeps traders disabled in a raid; standing at the trader counts, so enable while open.
            var wasDisabled = false;
            if (trader.Info != null)
            {
                wasDisabled = trader.Info.Disabled;
                trader.Info.SetDisabled(false);
            }

            var shownTraders = traders.Where(t => Il2.Same(t, trader)).ToList();
            var controller = new TraderScreensGroup.TraderScreenController(
                trader,
                Il2.ToList(shownTraders),
                mainPlayer.Profile,
                mainPlayer.InventoryController,
                mainPlayer.HealthController,
                FindByType<QuestController>(mainPlayer, session),
                FindByType<AchievementsController>(mainPlayer, session),
                session);
            controller.OnClose += () =>
            {
                LocalTrade.Active = false;
                StatsGuard.End();
                LocalTrade.ForgetPackView();
                if (lentStash)
                {
                    inventory.Stash = null; // keep stash items out of the end-of-raid save
                }

                if (trader.Info != null && wasDisabled)
                {
                    trader.Info.SetDisabled(true);
                }

                Plugin.Log("Closed trader screen.");
            };
            controller.ShowScreen(EScreenState.Queued);
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Failed to open the trader screen: {ex}");
            NotificationGate.Warn("Could not open the trader screen.");
        }
    }


    /// <summary>
    /// The weapon builds screen of the game (the BUILDS button of the main menu), from inside a raid. It needs the workbench
    /// (level 1) and, like the trade screen, the menu UI scene and a stash to look at (a stand-in listing what you carry).
    /// </summary>
    internal static async System.Threading.Tasks.Task<bool> WorkbenchBuilt()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/station/overview");
            var built = (reply["Areas"] as JArray ?? new JArray()).Any(x => (int)x["Area"] == 10 && (int)x["Level"] >= 1);
            if (!built)
            {
                NotificationGate.Warn("The weapon table needs the workbench (level 1) in your hideout.");
            }

            return built;
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builds: could not read the workbench: " + e.Message);
            NotificationGate.Warn("Could not read the workbench, see log.");
            return false;
        }
    }

    private static readonly List<Camera> _pausedCameras = new List<Camera>();
    private static GameObject _blankCamera;
    private static readonly List<(Canvas Canvas, int Order, bool Override)> _raisedBuilds = new List<(Canvas, int, bool)>();

    /// <summary>The builds screen draws above everything else (HUD mods bring their own canvases): its canvas and the root one get a very high sorting order.</summary>
    /// <summary>The screen object of what is open: the builds screen or the modding screen (Modify).</summary>
    private static Component ActiveScreenComponent()
    {
        var found = _modding
            ? System.Linq.Enumerable.Cast<Component>(Resources.FindObjectsOfTypeAll<EFT.UI.WeaponModding.WeaponModdingScreen>())
            : System.Linq.Enumerable.Cast<Component>(Resources.FindObjectsOfTypeAll<EditBuildScreen>());
        return found.FirstOrDefault(x => x != null && x.gameObject.scene.IsValid());
    }

    private static void RaiseBuildsCanvas()
    {
        try
        {
            var screen = ActiveScreenComponent();
            if (screen == null)
            {
                return;
            }

            foreach (var canvas in screen.GetComponentsInParent<Canvas>(true).Distinct().ToList())
            {
                _raisedBuilds.Add((canvas, canvas.sortingOrder, canvas.overrideSorting));
                if (canvas.isRootCanvas || canvas.overrideSorting)
                {
                    canvas.sortingOrder = 32000;
                }
            }

            Plugin.Log("Weapon builds: the screen is drawn above other canvases (order 32000).");
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builds: raising the canvas failed: " + e.Message);
        }
    }

    private static void LowerBuildsCanvas()
    {
        foreach (var (canvas, order, over) in _raisedBuilds)
        {
            if (canvas != null)
            {
                canvas.sortingOrder = order;
                canvas.overrideSorting = over;
            }
        }

        _raisedBuilds.Clear();
    }

    /// <summary>
    /// While the builds screen is open the raid is not drawn: the cameras of the raid scene are switched off (the persistent cameras of the game, which also draw the
    /// weapon preview of the screen, stay), a plain black camera clears the picture. The list of cameras goes to the log, to find out where the
    /// turned background comes from.
    /// </summary>
    private static void PauseWorld()
    {
        try
        {
            foreach (var cam in Camera.allCameras)
            {
                Plugin.Log("  camera " + cam.name + " scene " + cam.gameObject.scene.name + ", depth " + cam.depth + ", target " + (cam.targetTexture != null) + ", rotation " + cam.transform.eulerAngles);
            }

            if (!Plugin.PauseWorldWhileBuilding.Value)
            {
                return;
            }


            foreach (var cam in Camera.allCameras.ToList())
            {
                if (cam == null || !cam.enabled || cam.targetTexture != null || cam.gameObject.scene.name == "MenuUIScene" || cam.gameObject.scene.name == "DontDestroyOnLoad" || cam.name.IndexOf("Weapon", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                cam.enabled = false;
                _pausedCameras.Add(cam);
            }

            if (_pausedCameras.Count > 0 && _blankCamera == null)
            {
                _blankCamera = new GameObject("ProBlankCamera");
                var blank = _blankCamera.AddComponent<Camera>();
                blank.clearFlags = CameraClearFlags.SolidColor;
                blank.backgroundColor = Color.black;
                blank.cullingMask = 0;
                blank.depth = -100f;
            }

            Plugin.Log("Weapon builds: " + _pausedCameras.Count + " raid camera(s) switched off.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builds: pausing the raid view failed: " + e.Message);
        }
    }

    private static void ResumeWorld()
    {
        LowerBuildsCanvas();
        try
        {
            foreach (var cam in _pausedCameras)
            {
                if (cam != null)
                {
                    cam.enabled = true;
                }
            }

            _pausedCameras.Clear();
            if (_blankCamera != null)
            {
                UnityEngine.Object.Destroy(_blankCamera);
                _blankCamera = null;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builds: resuming the raid view failed: " + e.Message);
        }
    }

    private static EFT.InventoryLogic.Stash _tableStash;

    // the real stash as the source of parts while Modify or Edit Build is open in the hideout zone (StashScreen.OpenForParts); null elsewhere or when it could not be loaded
    private static EFT.InventoryLogic.Stash _partsStash;

    /// <summary>The weapon builds screen (Edit Build) is open outside the hideout zone: its parts for "assemble" are the loose mods you carry (see RaidModify.CarriedPartsPost).</summary>
    internal static bool BuildsUseCarriedParts => _buildsOpen && !_modding && _partsStash == null;

    private static void ReleaseParts(EFT.InventoryLogic.Item carried = null)
    {
        var stash = _partsStash;
        _partsStash = null;
        if (stash != null)
        {
            _ = StashScreen.CloseParts(stash, carried);
        }
    }

    /// <summary>The player stands in a hideout zone.</summary>
    internal static bool InHideoutZone => _currentPoint != null && _currentKind == ZoneKind.Hideout;

    /// <summary>The player stands at a hideout or trader point (in its zone or at its crate).</summary>
    internal static bool InAnyZone => _currentPoint != null;
    /// <summary>
    /// The player stands inside the zone of a hideout point (the exfil's collider). Asked on demand (when the inventory opens), not followed by
    /// triggers, so it is right after a teleport or when the hideout point was moved (Ctrl+P) too.
    /// </summary>
    /// <summary>The player stands inside the zone of a trader's point (the exfil's collider): the traders of that point. Asked on demand, like the hideout zone.</summary>
    private static float _traderAtTime = -100f;
    private static Vector3 _traderAtPos;
    private static bool _traderAtResult;
    private static List<string> _traderAtIds;
    private static object _traderAtPlayer;

    /// <summary>
    /// Where the player stands is looked at at most five times a second and only again when he moved (author 2026-12-03: "the zone should notice when someone comes in, not be asked all the time"):
    /// the window, the exit button, the sync and the markers all ask, and each question went through the doors and the exit points.
    /// </summary>
    internal static bool TraderZoneAt(Player player, out List<string> traderIds)
    {
        if (player != null && Il2.Same(player, _traderAtPlayer) && Time.unscaledTime - _traderAtTime < 0.2f && (player.Position - _traderAtPos).sqrMagnitude < 0.25f)
        {
            traderIds = _traderAtIds;
            return _traderAtResult;
        }

        var result = TraderZoneAtNow(player, out traderIds);
        _traderAtPlayer = player;
        _traderAtTime = Time.unscaledTime;
        _traderAtPos = player != null ? player.Position : Vector3.zero;
        _traderAtResult = result;
        _traderAtIds = traderIds;
        return result;
    }

    private static bool TraderZoneAtNow(Player player, out List<string> traderIds)
    {
        traderIds = null;
        if (player == null)
        {
            return false;
        }

        // the traders bound to a door close by (client/DoorInteraction.cs) count like the zone of a trader point
        var atDoor = DoorInteraction.TradersNear(player);
        if (atDoor != null && atDoor.Count > 0)
        {
            traderIds = atDoor;
            return true;
        }

        try
        {
            var position = player.Position;
            foreach (var point in AllExitPoints())
            {
                if (point == null || !ZoneLookup.TryGetTraderExfil(point.Settings, out var ids) || ids == null || ids.Count == 0)
                {
                    continue;
                }

                var zone = point.GetComponent<Collider>();
                if (zone == null)
                {
                    continue;
                }

                bool inside;
                try
                {
                    inside = Vector3.Distance(zone.ClosestPoint(position), position) < 0.05f;
                }
                catch (Exception)
                {
                    inside = zone.bounds.Contains(position);
                }

                if (inside)
                {
                    traderIds = ids;
                    return true;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Trader zone check failed: " + e.Message);
        }

        return false;
    }
    private static bool _zoneLogged;

    /// <summary>Half the side of the square (in metres) around the middle of the hideout point in which the player counts as "in the hideout zone".</summary>
    private const float HideoutHalfSide = 2.25f;

    private static List<ExfiltrationPoint> _hideoutPoints;
    private static object _hideoutPointsWorld;

    /// <summary>
    /// The hideout points of the map, looked up once per raid (FindObjectsOfType over the whole scene took about a quarter of a second each time the inventory
    /// opened outside a zone, author 2026-11-24: the inventory lags).
    /// </summary>
    private static float _hideoutPointsRetry;

    private static float _hideoutPointsBuilt;

    /// <summary>The exits of the raid changed (a live update): the hideout points are looked for again (author 2026-11-28: the list stayed empty, the hideout menu had no Exit and save).</summary>
    internal static void InvalidateHideoutPoints()
    {
        _hideoutPoints = null;
        _allPoints = null;
    }

    /// <summary>The raid is over: what was remembered of its exit points, its zones and its player is let go.</summary>
    internal static void ResetWorldCaches()
    {
        _hideoutPoints = null;
        _hideoutPointsWorld = null;
        _allPoints = null;
        _allPointsWorld = null;
        _traderAtPlayer = null;
        _traderAtIds = null;
        _hideoutAtPlayer = null;
        _currentPoint = null;
    }

    private static List<ExfiltrationPoint> _allPoints;
    private static object _allPointsWorld;
    private static float _allPointsRetry;

    /// <summary>
    /// All exit points of the map, looked up once per raid: the search over the whole scene took 250 to 800 ms and ran at every opening of the window (the trader zone check asks for it many times).
    /// One search for both lists (author 2026-12-14: the hideout points had a search of their own, and a destroyed point made a new search of the whole scene every 5 s; now it is
    /// only taken out of the list). Searched again only while the list is empty, in the first 40 seconds of the raid and at most every 5 seconds.
    /// </summary>
    internal static List<ExfiltrationPoint> AllExitPoints()
    {
        var world = Singleton<GameWorld>.Instantiated ? (object)Singleton<GameWorld>.Instance : null;
        var stale = _allPoints == null || !Il2.Same(world, _allPointsWorld);
        if (stale)
        {
            _hideoutPointsBuilt = Time.unscaledTime;
        }

        var retry = !stale && Time.unscaledTime > _allPointsRetry && Time.unscaledTime - _hideoutPointsBuilt < 40f && _allPoints.Count == 0; // the game makes all exits at once: once there are some, a map without a hideout point has none (author 2026-12-14: on Woods a search every 5 s for 40 s)
        if (stale || retry)
        {
            _allPointsRetry = Time.unscaledTime + 5f;
            _allPoints = UnityEngine.Object.FindObjectsOfType<ExfiltrationPoint>().Where(p => p != null).ToList();
            _allPointsWorld = world;
            _hideoutPoints = null;
        }
        else if (_allPoints.Any(p => p == null))
        {
            _allPoints.RemoveAll(p => p == null);
            _hideoutPoints = null;
        }

        return _allPoints;
    }

    private static List<ExfiltrationPoint> HideoutPoints()
    {
        var all = AllExitPoints();
        if (_hideoutPoints == null || _hideoutPoints.Any(p => p == null))
        {
            _hideoutPoints = all.Where(p => p != null && IsHideoutPoint(p)).ToList();
        }

        return _hideoutPoints;
    }

    private static ExfiltrationPoint NearestHideoutPoint()
    {
        var position = GamePlayerOwner.MyPlayer?.Position ?? Vector3.zero;
        return HideoutPoints().Where(p => p != null).OrderBy(p => Vector3.Distance(p.transform.position, position)).FirstOrDefault();
    }

    /// <summary>The collider the game knows the main player by (the extraction of the hideout point needs it).</summary>
    private static Collider PlayerCollider()
    {
        var world = Singleton<GameWorld>.Instance;
        var player = world?.MainPlayer;
        return world == null || player == null ? null : world.PlayersColliders.FirstOrDefault(pair => Il2.Same(pair.Value, player)).Key;
    }

    /// <summary>The player stands in a hideout or a trader zone (what the quest data needs to be asked for again, author 2026-12-03: "the quest sync is enough in the zones").</summary>
    internal static bool InZoneNow(Player player) => PlayerInHideoutZone(player) || TraderZoneAt(player, out _);

    private static float _hideoutAtTime = -100f;
    private static Vector3 _hideoutAtPos;
    private static bool _hideoutAtResult;
    private static object _hideoutAtPlayer;

    /// <summary>Like TraderZoneAt: looked at at most five times a second, and again when the player moved.</summary>
    internal static bool PlayerInHideoutZone(Player player)
    {
        if (player != null && Il2.Same(player, _hideoutAtPlayer) && Time.unscaledTime - _hideoutAtTime < 0.2f && (player.Position - _hideoutAtPos).sqrMagnitude < 0.25f)
        {
            return _hideoutAtResult;
        }

        var result = PlayerInHideoutZoneNow(player);
        _hideoutAtPlayer = player;
        _hideoutAtTime = Time.unscaledTime;
        _hideoutAtPos = player != null ? player.Position : Vector3.zero;
        _hideoutAtResult = result;
        return result;
    }

    private static bool PlayerInHideoutZoneNow(Player player)
    {
        if (player == null)
        {
            return false;
        }

        if (DoorInteraction.NearHideoutDoor(player))
        {
            return true; // the hideout is bound to a door and the player stands at it
        }

        try
        {
            var position = player.Position;
            foreach (var point in HideoutPoints())
            {
                if (point == null)
                {
                    continue;
                }

                var zone = point.GetComponent<Collider>();
                if (zone == null)
                {
                    continue;
                }

                if (!_zoneLogged)
                {
                    _zoneLogged = true;
                    Plugin.Log("Hideout zone: point " + point.Settings?.Name + " at " + point.transform.position + ", collider " + zone.GetType().Name + ", bounds " + zone.bounds.size + ", the player is " + Vector3.Distance(zone.ClosestPoint(position), position).ToString("0.0") + " m from it.");
                }

                bool inside;
                try
                {
                    inside = Vector3.Distance(zone.ClosestPoint(position), position) < 0.05f; // the exfil's box, rotation included
                    if (inside && zone is BoxCollider box)
                    {
                        // the exfil's box (Profi, about 6.8 m) is larger than wanted: only the middle part counts (author 2026-11-23: "a bit too big")
                        var offset = Vector3.Scale(box.transform.InverseTransformPoint(position) - box.center, box.transform.lossyScale);
                        inside = Mathf.Abs(offset.x) <= HideoutHalfSide && Mathf.Abs(offset.z) <= HideoutHalfSide;
                    }
                }
                catch (Exception)
                {
                    inside = zone.bounds.Contains(position); // a collider without ClosestPoint
                }

                if (inside)
                {
                    return true;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout zone check failed: " + e.Message);
        }

        return false;
    }

    /// <summary>Modify for a weapon that is carried (from the inventory menu in a hideout zone).</summary>
    internal static void OpenModify(EFT.InventoryLogic.Item weapon)
    {
        OpenBuilds(null, true, weapon);
    }

    private static EFT.InventoryLogic.Item _buildsCarried;

    private static EFT.InventoryLogic.Item _buildsBody;

    /// <summary>Opens the weapon builds screen; with a weapon of the table it starts on that weapon (like Edit build in the inventory).</summary>
    internal static async void OpenBuilds(string weaponId = null, bool modding = false, EFT.InventoryLogic.Item carried = null)
    {
        if (_openingBuilds || _buildsOpen)
        {
            return;
        }

        var player = GamePlayerOwner.MyPlayer;
        if (player == null || !await WorkbenchBuilt())
        {
            return;
        }

        // in the hideout zone the real stash is the parts store of Modify and Edit Build, anywhere else only what you carry counts (the
        // screens get an empty stand-in for the stash of the profile; decided by the author 2026-11-24)
        _partsStash = PlayerInHideoutZone(player) ? await StashScreen.OpenForParts() : null;
        _tableStash = _partsStash ?? WeaponTable.EmptyStash(player);
        if (_tableStash == null)
        {
            ReleaseParts();
            return;
        }

        Plugin.Log("Weapon builds: parts from " + (_partsStash != null ? "the stash (hideout zone)" : "what you carry") + ".");
        _modding = modding;
        _buildsCarried = carried;
        _buildsBody = carried ?? (string.IsNullOrEmpty(weaponId) ? null : _tableStash.Grid.Items.FirstOrDefault(x => x.Id.ToString() == weaponId));
        Plugin.Instance.StartCoroutine(OpenBuildsRoutine());
    }

    private static IEnumerator OpenBuildsRoutine()
    {
        _openingBuilds = true;
        try
        {
            if (!MonoBehaviourSingleton<MenuUI>.Instantiated)
            {
                if (!_scenePreloaded)
                {
                    _scenePreloaded = true;
                    if (!TryLoadMenuUiScene())
                    {
                        NotificationGate.Warn("Could not load the menu UI.");
                        ReleaseParts();
                        yield break;
                    }
                }

                var deadline = Time.realtimeSinceStartup + 30f;
                while (!MonoBehaviourSingleton<MenuUI>.Instantiated && Time.realtimeSinceStartup < deadline)
                {
                    yield return null;
                }

                if (!MonoBehaviourSingleton<MenuUI>.Instantiated)
                {
                    NotificationGate.Warn("Could not load the menu UI.");
                    ReleaseParts();
                    yield break;
                }

                yield return null; // let the screens register themselves
            }

            ShowBuildsScreen();
            for (var i = 0; i < 8; i++)
            {
                yield return null;
            }

            LogBuildsScreen();
            ForceBuildsScreen();
            if (_buildsOpen)
            {
                RaiseBuildsCanvas();
                PauseWorld();
            }
        }
        finally
        {
            _openingBuilds = false;
        }
    }

    /// <summary>What a weapon holds right now (for the log: did a part really get attached?) and what else lies on the table.</summary>
    private static void LogWeaponTree(string when, EFT.InventoryLogic.Item weapon)
    {
        try
        {
            var parts = weapon == null ? new List<EFT.InventoryLogic.Item>() : weapon.GetAllItems().Where(x => x != weapon).ToList();
            Plugin.Log("Weapon modding: " + when + ", the weapon holds " + parts.Count + " part(s): " + string.Join(", ", parts.Select(x => x.ShortName.Localized() + (x.CurrentAddress != null ? " [" + x.CurrentAddress.GetType().Name + "]" : ""))));
            var loose = _tableStash?.Grid?.Items?.Where(x => x != weapon).ToList();
            if (loose != null)
            {
                Plugin.Log("Weapon modding: on the table besides it: " + string.Join(", ", loose.Select(x => x.ShortName.Localized() + " (" + x.GetAllItems().Count() + ")")));
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon modding: listing the weapon failed: " + e.Message);
        }
    }

    private static object FindMember(object source, string name)
    {
        var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        for (var type = source?.GetType(); type != null; type = type.BaseType)
        {
            var property = type.GetProperty(name, flags | BindingFlags.DeclaredOnly);
            if (property != null && property.GetIndexParameters().Length == 0)
            {
                return property.GetValue(source, null);
            }

            var field = type.GetField(name, flags | BindingFlags.DeclaredOnly);
            if (field != null)
            {
                return field.GetValue(source);
            }
        }

        return null;
    }

    /// <summary>Adds a handler to the OnClose of a screen controller (an event or an Action field, found by name).</summary>
    private static void HookClose(object controller, Action handler)
    {
        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        for (var type = controller.GetType(); type != null; type = type.BaseType)
        {
            var ev = type.GetEvent("OnClose", flags | BindingFlags.DeclaredOnly);
            if (ev != null)
            {
                ev.AddEventHandler(controller, Delegate.CreateDelegate(ev.EventHandlerType, handler.Target, handler.Method));
                return;
            }

            var field = type.GetField("OnClose", flags | BindingFlags.DeclaredOnly);
            if (field != null && field.FieldType == typeof(Action))
            {
                field.SetValue(controller, (Action)field.GetValue(controller) + handler);
                return;
            }
        }

        Plugin.LogError("Weapon modding: OnClose not found on the controller.");
    }

    private static void ShowBuildsScreen()
    {
        try
        {
            var mainPlayer = Singleton<GameWorld>.Instance?.MainPlayer;
            var session = ClientAppUtils.GetClientApp()?.Session;
            if (mainPlayer == null || session == null)
            {
                NotificationGate.Warn("Weapon builds: no player or session.");
                return;
            }

            // the screen reads the stash of the profile (parts you own); in a raid there is none, so lend the list of what you carry
            NotificationGate.Open(3f);
            PatchBuilds();
            var lent = new List<EFT.InventoryLogic.Inventory>();
            foreach (var inventory in new[] { mainPlayer.Profile.Inventory, session.Profile?.Inventory }.Where(x => x != null).Distinct())
            {
                if (inventory.HideoutAreaStashes == null)
                {
                    // the screen walks this list; an empty one of the field's own type
                    var field = typeof(EFT.InventoryLogic.Inventory).GetField("HideoutAreaStashes");
                    field.SetValue(inventory, Activator.CreateInstance(field.FieldType));
                }

                if (inventory.Stash == null)
                {
                    inventory.Stash = _tableStash;
                    lent.Add(inventory);
                }
            }

            void Closed()
            {
                if (_modding)
                {
                    LogWeaponTree("when the modding screen closed", _buildsBody);
                }

                _buildsOpen = false;
                foreach (var inventory in lent)
                {
                    inventory.Stash = null; // keep the stand-in out of the end-of-raid save
                }

                ResumeWorld();
                var carried = _buildsCarried;
                _buildsCarried = null;
                _tableStash = null;
                _buildsController = null;
                _moddingController = null;
                _modding = false;
                Plugin.Log("Closed the weapon builds screen.");
                ReleaseParts(carried);
            }

            if (_modding)
            {
                // Modify: the same screen the inventory opens from the context menu (ItemUiContext.ModWeapon), made here because the game refuses it in a raid
                var context = EFT.UI.ItemUiContext.Instance;
                var collections = FindMember(context, "PlayerCollections");
                var constructor = typeof(EFT.UI.WeaponModding.WeaponModdingScreen.WeaponModdingScreenController).GetConstructors(AnyInstance).FirstOrDefault(c => c.GetParameters().Length == 3);
                if (_buildsBody == null || collections == null || constructor == null)
                {
                    Plugin.LogError("Weapon modding: weapon " + (_buildsBody != null) + ", PlayerCollections " + (collections != null) + ", constructor " + (constructor != null) + ".");
                    NotificationGate.Warn("Could not open Modify, see log.");
                    ReleaseParts();
                    _buildsOpen = false;
                    ResumeWorld();
                    _modding = false;
                    return;
                }

                LogWeaponTree("when the modding screen opened", _buildsBody);
                // the screen offers the parts of these containers: the stash (hideout zone) or an empty stand-in first, then what the game would pass (the carried gear)
                // outside the hideout zone the empty stand-in is NOT offered: a part taken off the weapon would land in it and be gone when the screen closes
                // (found 2026-11-24: parts did not arrive in the backpack); the carried gear is where they go
                var offered = new List<EFT.InventoryLogic.CompoundItem>();
                if (_partsStash != null)
                {
                    offered.Add(_tableStash);
                }

                if (collections is System.Collections.IEnumerable original)
                {
                    foreach (var entry in original)
                    {
                        if (entry is EFT.InventoryLogic.CompoundItem compound && compound != null && !offered.Contains(compound))
                        {
                            offered.Add(compound);
                        }
                    }
                }

                Plugin.Log("Weapon modding: the screen offers parts from " + offered.Count + " container(s): " + (_partsStash != null ? "the stash, " + (offered.Count - 1) + " other(s)" : "the carried gear only (" + offered.Count + ")") + ".");
                var modding = (EFT.UI.WeaponModding.WeaponModdingScreen.WeaponModdingScreenController)constructor.Invoke(new object[] { _buildsBody, mainPlayer.InventoryController, offered.ToArray() });
                HookClose(modding, Closed);
                _moddingController = modding;
                _buildsOpen = true;
                _buildsLogUntil = Time.realtimeSinceStartup + 60f;
                if (!_buildsLogHooked)
                {
                    _buildsLogHooked = true;
                    Application.logMessageReceived += BuildsUnityLog;
                }

                modding.ShowScreen(EScreenState.Queued);
                Plugin.Log("Weapon modding screen opened (Modify).");
                return;
            }

            var controller = new EditBuildScreen.EditBuildScreenController(_buildsBody, mainPlayer.InventoryController, session);
            controller.OnClose += Closed;
            _buildsController = controller;
            _buildsOpen = true;
            if (!_buildsLogHooked)
            {
                _buildsLogHooked = true;
                Application.logMessageReceived += BuildsUnityLog;
            }

            _buildsLogUntil = Time.realtimeSinceStartup + 60f;
            controller.ShowScreen(EScreenState.Queued);
            Plugin.Log("Weapon builds screen opened (workbench built).");
        }
        catch (Exception ex)
        {
            _buildsOpen = false;
            ReleaseParts();
            ResumeWorld();
            Plugin.LogError("Failed to open the weapon builds screen: " + ex);
            NotificationGate.Warn("Could not open the weapon builds, see log.");
        }
    }


    /// <summary>The queue did not show the screen: switch it on by hand and show it, so a failure of Show lands in the log with its reason.</summary>
    private static void ForceBuildsScreen()
    {
        try
        {
            if (!_buildsOpen || _buildsController == null || _modding)
            {
                return;
            }

            var screen = Resources.FindObjectsOfTypeAll<EditBuildScreen>().FirstOrDefault(x => x != null && x.gameObject.scene.IsValid());
            if (screen == null || screen.gameObject.activeInHierarchy)
            {
                return;
            }

            Plugin.Log("Weapon builds: the screen stayed off, switching it on by hand.");
            for (var t = screen.transform; t != null; t = t.parent)
            {
                t.gameObject.SetActive(true);
            }

            try
            {
                screen.Show(_buildsController);
                Plugin.Log("Weapon builds: Show finished.");
            }
            catch (Exception ex)
            {
                Plugin.LogError("Weapon builds: Show failed: " + ex);
            }

            LogBuildsScreen();
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builds: forcing the screen failed: " + e);
        }
    }

    private static Transform BuildsScreenTransform()
    {
        var screen = ActiveScreenComponent();
        return screen == null ? null : screen.transform;
    }

    /// <summary>Where the builds screen sits and whether it is shown (for the log, to find out why it is not visible).</summary>
    private static void LogBuildsScreen()
    {
        try
        {
            var found = (_modding
                ? System.Linq.Enumerable.Cast<Component>(Resources.FindObjectsOfTypeAll<EFT.UI.WeaponModding.WeaponModdingScreen>())
                : System.Linq.Enumerable.Cast<Component>(Resources.FindObjectsOfTypeAll<EditBuildScreen>())).ToArray();
            Plugin.Log("Weapon builds: " + found.Length + (_modding ? " WeaponModdingScreen" : " EditBuildScreen") + " object(s).");
            foreach (var screen in found)
            {
                var path = new List<string>();
                for (var t = screen.transform; t != null; t = t.parent)
                {
                    path.Add(t.name + (t.gameObject.activeSelf ? "" : "(off)"));
                }

                path.Reverse();
                Plugin.Log("  " + string.Join("/", path) + "  activeInHierarchy=" + screen.gameObject.activeInHierarchy + ", scene valid=" + screen.gameObject.scene.IsValid());
                foreach (var canvas in screen.GetComponentsInParent<Canvas>(true))
                {
                    Plugin.Log("  canvas " + canvas.name + ": " + canvas.renderMode + ", order " + canvas.sortingOrder + ", override " + canvas.overrideSorting + ", enabled " + canvas.enabled + ", active " + canvas.gameObject.activeInHierarchy);
                }

                foreach (var group in screen.GetComponentsInParent<CanvasGroup>(true))
                {
                    Plugin.Log("  canvas group " + group.name + ": alpha " + group.alpha + ", interactable " + group.interactable + ", blocks " + group.blocksRaycasts);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Weapon builds diagnostics failed: " + e.Message);
        }
    }

    private static T FindByType<T>(params object[] sources) where T : class
    {
        foreach (var source in sources)
        {
            if (source == null)
            {
                continue;
            }

            for (var type = source.GetType(); type != null; type = type.BaseType)
            {
                foreach (var prop in type.GetProperties(AnyInstance | BindingFlags.DeclaredOnly))
                {
                    if (prop.GetIndexParameters().Length == 0 && typeof(T).IsAssignableFrom(prop.PropertyType))
                    {
                        try
                        {
                            if (prop.GetValue(source, null) is T value)
                            {
                                return value;
                            }
                        }
                        catch
                        {
                            // ignore getters that throw
                        }
                    }
                }

                foreach (var field in type.GetFields(AnyInstance | BindingFlags.DeclaredOnly))
                {
                    if (typeof(T).IsAssignableFrom(field.FieldType) && field.GetValue(source) is T value)
                    {
                        return value;
                    }
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Loads the menu UI scene additively, the same thing InRaidTraders does with the obfuscated
    /// class that holds the scene key. Found by name through reflection so it survives renames.
    /// </summary>
    // The class holding the assets manager is obfuscated and renamed between builds: find it by shape.
    private static object FindAssetsManager()
    {
        const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var type in typeof(MenuUI).Assembly.GetTypes())
        {
            try
            {
                var member = (MemberInfo)type.GetProperty("Manager", flags) ?? type.GetField("Manager", flags);
                if (member == null)
                {
                    continue;
                }

                var value = member is PropertyInfo p ? p.GetValue(null, null) : ((FieldInfo)member).GetValue(null);
                if (value != null && value.GetType().GetMethods(AnyInstance).Any(m => m.Name == "LoadScene"))
                {
                    return value;
                }
            }
            catch
            {
                // ignore types whose static init or getter throws
            }
        }

        return null;
    }

    /// <summary>Reads 'path' / 'rcid' from the (obfuscated) ResourceKey; falls back to parsing ToString().</summary>
    private static string KeyPart(object key, string name)
    {
        var member = FindMember(key.GetType(), name);
        if (member != null && MemberType(member) == typeof(string))
        {
            return (string)GetValue(member, key);
        }

        var match = System.Text.RegularExpressions.Regex.Match(key.ToString(), name + "='([^']*)'");
        return match.Success ? match.Groups[1].Value : key.ToString();
    }

    private static bool TryLoadMenuUiScene()
    {
        try
        {
            object sceneKey = null;
            foreach (var type in typeof(MenuUI).Assembly.GetTypes())
            {
                var member = (MemberInfo)type.GetField("MenuUIScene", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                             ?? type.GetProperty("MenuUIScene", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
                if (member == null)
                {
                    continue;
                }

                sceneKey = member is FieldInfo f ? f.GetValue(null) : ((PropertyInfo)member).GetValue(null, null);
                if (sceneKey != null)
                {
                    break;
                }
            }

            if (sceneKey == null)
            {
                Plugin.LogError("Could not find the 'MenuUIScene' key in Assembly-CSharp.");
                return false;
            }

            var manager = FindAssetsManager();
            if (manager == null)
            {
                Plugin.LogError("Could not find the assets manager (static 'Manager' with LoadScene).");
                return false;
            }

            var candidates = manager.GetType().GetMethods(AnyInstance)
                .Where(m => m.Name == "LoadScene" &&
                            m.GetParameters().Any(x => x.ParameterType == typeof(LoadSceneMode)))
                .ToList();

            foreach (var load in candidates)
            {
                var parameters = load.GetParameters();
                var args = new object[parameters.Length];
                var keyPlaced = false;
                var stringIndex = 0;
                for (var i = 0; i < parameters.Length; i++)
                {
                    var type = parameters[i].ParameterType;
                    if (type == typeof(LoadSceneMode))
                    {
                        args[i] = LoadSceneMode.Additive;
                    }
                    else if (!keyPlaced && type.IsInstanceOfType(sceneKey))
                    {
                        args[i] = sceneKey;
                        keyPlaced = true;
                    }
                    else if (type == typeof(string))
                    {
                        // LoadScene(string path, string rcid, ...): take both from the resource key
                        args[i] = KeyPart(sceneKey, stringIndex == 0 ? "path" : "rcid");
                        stringIndex++;
                        keyPlaced = true;
                    }
                    else if (type == typeof(bool))
                    {
                        args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : true;
                    }
                    else if (type.IsValueType && !parameters[i].HasDefaultValue)
                    {
                        args[i] = Activator.CreateInstance(type);
                    }
                    else
                    {
                        args[i] = parameters[i].HasDefaultValue ? parameters[i].DefaultValue : null;
                    }
                }

                if (!keyPlaced)
                {
                    continue;
                }

                Plugin.Log("LoadScene args: " + string.Join(", ", args.Select(x => x == null ? "null" : x.ToString())));
                Plugin.Log("LoadScene via " + load.ReturnType.Name + " " + load.Name + "(" +
                           string.Join(", ", parameters.Select(x => x.ParameterType.Name)) + ") key=" + sceneKey);
                var result = load.Invoke(manager, args);
                if (result is System.Threading.Tasks.Task task)
                {
                    task.ContinueWith(t =>
                    {
                        if (t.IsFaulted)
                        {
                            Plugin.LogError("LoadScene task failed: " + t.Exception);
                        }
                        else
                        {
                            Plugin.Log("LoadScene task finished: " + t.Status);
                        }
                    });
                }

                return true;
            }

            Plugin.LogError("No usable LoadScene overload. sceneKey type: " + sceneKey.GetType().FullName +
                            " (" + sceneKey + "); manager type: " + manager.GetType().FullName +
                            "; LoadScene-like methods: " + string.Join(" | ",
                                manager.GetType().GetMethods(AnyInstance)
                                    .Where(m => m.Name.IndexOf("Scene", StringComparison.OrdinalIgnoreCase) >= 0)
                                    .Select(m => m.ReturnType.Name + " " + m.Name + "(" + string.Join(", ",
                                        m.GetParameters().Select(x => x.ParameterType.Name + " " + x.Name)) + ")")));
            return false;
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Failed to load the menu UI scene: {ex}");
            return false;
        }
    }

    // ------------------------------------------------------------------------------------------
    // Hideout zone menu
    // ------------------------------------------------------------------------------------------
    private static object Member(object target, string name)
    {
        var type = target.GetType();
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (property != null)
        {
            return property.GetValue(property.GetIndexParameters().Length == 0 ? target : null, null);
        }

        return type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);
    }

    private static bool SetNumber(object target, string name, float value)
    {
        var type = target.GetType();
        var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (property != null && property.CanWrite)
        {
            property.SetValue(target, Convert.ChangeType(value, property.PropertyType), null);
            return true;
        }

        var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (field != null)
        {
            field.SetValue(target, Convert.ChangeType(value, field.FieldType));
            return true;
        }

        return false;
    }

    /// <summary>The configured countdown for leaving through the hideout exfil.</summary>
    private static void ApplyExtractionTime(ExfiltrationPoint point)
    {
        try
        {
            var settings = Member(point, "Settings");
            if (settings == null)
            {
                return;
            }

            var seconds = Plugin.ExtractionTime;
            var before = Member(settings, "ExfiltrationTime");
            var ok = SetNumber(settings, "ExfiltrationTime", seconds);
            SetNumber(settings, "ExfiltrationTimePVE", seconds);
            Plugin.Trace("Extraction time: " + before + " -> " + seconds + (ok ? "" : " (could not be set)"));
        }
        catch (Exception ex)
        {
            Plugin.LogError("Could not set the extraction time: " + ex.Message);
        }
    }

    /// <summary>True when the exit point lists the player among those who stand in it (a collection of players on the point).</summary>
    private static bool? PlayerRegistered(ExfiltrationPoint point, Player player)
    {
        bool? known = null;
        foreach (var member in point.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            var type = member.FieldType;
            if (!type.IsGenericType || !typeof(IEnumerable).IsAssignableFrom(type) ||
                !type.GetGenericArguments().Any(t => typeof(Player).IsAssignableFrom(t)))
            {
                continue;
            }

            known = false;
            if (member.GetValue(point) is IEnumerable list && list.Cast<object>().Any(x => Il2.Same(x, player)))
            {
                return true;
            }
        }

        return known;
    }

    /// <summary>
    /// The collider the exit point must be given: one the game maps to the player (OnTriggerEnter looks the player up by it and does
    /// nothing when that fails). The remembered collider is used when it is still right, otherwise one of the player's own.
    /// </summary>
    private static Collider PlayerCollider(Collider remembered)
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            var player = world?.MainPlayer;
            if (world == null || player == null)
            {
                return remembered;
            }

            if (remembered != null && Il2.Same(world.GetPlayerByCollider(remembered), player))
            {
                return remembered;
            }

            foreach (var candidate in player.GetComponentsInChildren<Collider>(true))
            {
                if (candidate != null && Il2.Same(world.GetPlayerByCollider(candidate), player))
                {
                    Plugin.Log("Leave raid: the remembered collider no longer belongs to the player, using " + candidate.name + ".");
                    return candidate;
                }
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError("Could not look for the player's collider: " + ex.Message);
        }

        return remembered;
    }

    /// <summary>One log line with every condition the exit point checks before it takes the player in.</summary>
    private static string WhyNot(ExfiltrationPoint point, Collider collider, Player player)
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            var mapped = world?.GetPlayerByCollider(collider);
            return "collider maps to " + (mapped == null ? "nobody" : Il2.Same(mapped, player) ? "the player" : "another player")
                + ", BtrState=" + player.BtrState + ", InfiltrationMatch=" + point.InfiltrationMatch(player)
                + " (entry point '" + player.Profile?.Info?.EntryPoint + "', eligible: " + string.Join("/", point.EligibleEntryPoints) + ")"
                + ", Entered=" + point.Entered.Count + ", enabled=" + point.enabled + ", active=" + point.gameObject.activeInHierarchy
                + ", status=" + point.Status + ", " + PatchOwners();
        }
        catch (Exception ex)
        {
            return "could not read the conditions: " + ex.Message;
        }
    }

    /// <summary>Which mods have patched the exit point's enter method (one of them may be holding the exit back).</summary>
    private static string PatchOwners()
    {
        try
        {
            var method = typeof(ExfiltrationPoint).GetMethod("IPhysicsTrigger.OnTriggerEnter", BindingFlags.Instance | BindingFlags.NonPublic);
            var info = method == null ? null : HarmonyLib.Harmony.GetPatchInfo(method);
            if (info == null)
            {
                return "no patches on OnTriggerEnter";
            }

            string Owners(System.Collections.Generic.IEnumerable<HarmonyLib.Patch> list) => string.Join("+", list.Select(x => x.owner + ":" + x.PatchMethod.DeclaringType?.Name + "." + x.PatchMethod.Name));
            return "patches: prefix[" + Owners(info.Prefixes) + "] postfix[" + Owners(info.Postfixes) + "] transpiler[" + Owners(info.Transpilers) + "]";
        }
        catch (Exception ex)
        {
            return "patches unreadable: " + ex.Message;
        }
    }

    /// <summary>When the game's own trigger does nothing, the player is taken in the way the trigger would do it.</summary>
    private static void ForceEnter(ExfiltrationPoint point, Player player)
    {
        try
        {
            if (point.Entered.Contains(player))
            {
                return;
            }

            point.Entered.Add(player);
            point.Proceed(player);
            Plugin.Log("Leave raid: the player was taken into the exit directly (status " + point.Status + ").");
        }
        catch (Exception ex)
        {
            Plugin.LogError("Direct entry into the exit failed: " + ex);
        }
    }

    private static bool InvokeEnter(ExfiltrationPoint point, Collider collider)
    {
#if SPT5
        // SPT 5.0 (IL2CPP): the trigger of the exit point ends in OnPlayerEnter(Player), it is called straight (the old interface method is not reliable on the interop type)
        var entering = Singleton<GameWorld>.Instance?.MainPlayer;
        if (entering == null)
        {
            return false;
        }

        // the exit may still be waiting (Pending) or closed: it is opened for this extraction, the way the game does it when it is due
        if (point.Status != EFT.Interactive.EExfiltrationStatus.RegularMode)
        {
            Plugin.Log("Leave raid: the exit was " + point.Status + ".");
            if (point.Status == EFT.Interactive.EExfiltrationStatus.Pending || point.Status == EFT.Interactive.EExfiltrationStatus.AwaitsManualActivation || point.Status == EFT.Interactive.EExfiltrationStatus.Hidden)
            {
                point.Enable(); // the exit is opened the way the game opens it when it is due (ExternalSetStatus alone was reset to Pending at once)
                Plugin.Log("Leave raid: the exit was enabled, now " + point.Status + ".");
            }

            if (point.Status != EFT.Interactive.EExfiltrationStatus.RegularMode)
            {
                point.SetStatusLogged(EFT.Interactive.EExfiltrationStatus.RegularMode);
                Plugin.Log("Leave raid: the exit was set to RegularMode, now " + point.Status + ".");
            }
        }

        _allowExtractPoint = point;
        try
        {
            point.OnPlayerEnter(entering);
            Plugin.Log("Leave raid: OnPlayerEnter called, the exit is " + point.Status + ".");
            if (point.Status != EFT.Interactive.EExfiltrationStatus.Countdown)
            {
                // the entry alone started nothing (in 5.0 the manual flag left the exit in RegularMode, without a countdown): the normal call starts it
                point.Proceed(entering);
                Plugin.Log("Leave raid: Proceed called, the exit is " + point.Status + ".");
            }

            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Failed to start the extraction at the hideout exfil: {ex}");
            return false;
        }
        finally
        {
            _allowExtractPoint = null;
        }
#endif
        collider = PlayerCollider(collider);
        var method = typeof(ExfiltrationPoint).GetMethod(
            "IPhysicsTrigger.OnTriggerEnter",
            BindingFlags.Instance | BindingFlags.NonPublic);
        if (method == null)
        {
            Plugin.LogError("Could not find ExfiltrationPoint.IPhysicsTrigger.OnTriggerEnter.");
            return false;
        }

        _allowExtractPoint = point;
        try
        {
            // goes through our prefix, which lets it pass because of _allowExtractPoint
            method.Invoke(point, new object[] { collider });
            return true;
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Failed to start the extraction at the hideout exfil: {ex}");
            return false;
        }
        finally
        {
            _allowExtractPoint = null;
        }
    }

    /// <summary>The first try is sometimes ignored by the exit point (Profi has not released it yet): try again while the player is not registered.</summary>
    private static IEnumerator RetryLeave(ExfiltrationPoint point, Collider collider, Player player)
    {
        for (var attempt = 1; attempt <= 6; attempt++)
        {
            yield return new WaitForSeconds(attempt == 1 ? 0.4f : 1.2f);
            if (point == null || collider == null || player == null || !Plugin.IsInRaid())
            {
                yield break;
            }

            var registered = PlayerRegistered(point, player);
            Plugin.Trace("Leave raid check " + attempt + ": status=" + Member(point, "Status") + ", registered=" + (registered.HasValue ? registered.ToString() : "unknown"));
            if (registered != false)
            {
                yield break; // started, or not detectable: do not trigger it twice
            }

            Plugin.Log("Leave raid: the exit did not start, trying again (" + WhyNot(point, collider, player) + ").");
            ApplyExtractionTime(point);
            InvokeEnter(point, collider);
            if (attempt >= 2 && PlayerRegistered(point, player) == false)
            {
                ForceEnter(point, player);
            }
        }
    }

    /// <summary>
    /// A map whose only exit is hidden (the Labyrinth, author 2026-11-29): the player is in the exit but no countdown runs and the raid goes on. When the raid is still running after the exit's
    /// own countdown and some more, it is ended as survived, the way the exit would have done it.
    /// </summary>
    private static IEnumerator EndIfStillThere(ExfiltrationPoint point, Player player, GameWorld world)
    {
        yield return new WaitForSeconds(Plugin.ExtractionTime + 5f);
        try
        {
#if SPT5
            // SPT 5.0: "as" does not cast an interop object (the raid was never ended here, the player had to quit the game)
            var game = (Singleton<AbstractGame>.Instance as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<LocalGame>();
#else
            var game = Singleton<AbstractGame>.Instance as LocalGame;
#endif
            if (game == null || player == null || !Il2.Same(Singleton<GameWorld>.Instance, world) || !Il2.RaidRunning(game.Status) || player.HealthController?.IsAlive != true)
            {
                Plugin.Trace("Exit and save: the raid is not ended directly (game " + (game != null) + ", status " + game?.Status + ").");
                yield break;
            }

            var name = point != null ? point.Settings?.Name : null;
            Plugin.Log("TEST exit and save: the exit did not end the raid, it is ended directly (exit " + name + ") - ok.");
            game.Stop(player.ProfileId, ExitStatus.Survived, name);
        }
        catch (Exception e)
        {
            Plugin.LogError("Exit and save: ending the raid directly failed: " + e);
        }
    }

    private static DoorBinds.Bound _resumeDoor;

    /// <summary>The emergency way out of the mod settings: leaves the raid from where the player stands, the next raid goes on at the hideout.</summary>
    internal static void EmergencyExit()
    {
        var point = _currentPoint ?? NearestHideoutPoint() ?? NearestExitPoint();
        var collider = PlayerCollider();
        if (point == null || collider == null || !Plugin.IsInRaid())
        {
            NotificationGate.Warn("Exit and save is not possible here (not in a raid, or no exit point on this map).");
            return;
        }

        Plugin.Log("Emergency exit and save requested from the mod settings.");
        ExitNow(point, collider);
    }

    /// <summary>"Exit and save" at a trader's door: the extraction runs at the nearest exit point of the map, the next raid goes on at the door.</summary>
    internal static void ConfirmExitAtDoor(DoorBinds.Bound door)
    {
        var point = NearestExitPoint();
        var collider = PlayerCollider();
        if (point == null || collider == null)
        {
            NotificationGate.Warn("Exit and save is not possible here (no exit point on this map).");
            return;
        }

        _resumeDoor = door;
        ConfirmExit(point, collider);
    }

    /// <summary>The nearest exit point of this map that the mod knows (a trader's or the hideout's), else the nearest of any kind.</summary>
    private static ExfiltrationPoint NearestExitPoint()
    {
        var position = GamePlayerOwner.MyPlayer?.Position ?? Vector3.zero;
        var all = AllExitPoints().Where(p => p != null).OrderBy(p => Vector3.Distance(p.transform.position, position)).ToList();
        return all.FirstOrDefault(p => { Classify(p, out var kind, out _); return kind != ZoneKind.None; }) ?? all.FirstOrDefault();
    }

    private static void LeaveRaid(ExfiltrationPoint point, Collider collider)
    {
        ResumePoint.Send(_resumeDoor); // a door: the next raid goes on there; none: the hideout
        if (_resumeDoor != null && point != null)
        {
            // the exit point can be far from the door: it is moved to the player for the extraction (the raid ends with it)
            var at = Singleton<GameWorld>.Instance?.MainPlayer;
            if (at != null)
            {
                point.transform.SetPositionAndRotation(at.Position, point.transform.rotation);
                Physics.SyncTransforms();
            }
        }

        _resumeDoor = null;
        Plugin.Log($"Leave raid requested (point={(point == null ? "null" : point.name)}, collider={(collider == null ? "null" : collider.name)})");
        if (point == null || collider == null)
        {
            NotificationGate.Warn("Could not start the extraction (zone lost).");
            return;
        }

        ClearPrompt();
        ApplyExtractionTime(point);
        Plugin.Trace("Leave raid: status=" + Member(point, "Status"));
        var started = InvokeEnter(point, collider);
        if (started)
        {
            Plugin.Log("Leave raid: extraction trigger invoked.");
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player != null && Plugin.Instance != null)
            {
                Plugin.Instance.StartCoroutine(RetryLeave(point, collider, player));
                Plugin.Instance.StartCoroutine(EndIfStillThere(point, player, Singleton<GameWorld>.Instance));
            }
        }
        else
        {
            NotificationGate.Warn("Could not start the extraction.");
        }

        Leave();
    }

    private const string FenceId = "579dc571d53a0658a154fbec";

    internal static string TraderName(string traderId)
    {
        try
        {
            var name = (traderId + " Nickname").Localized();
            if (!string.IsNullOrWhiteSpace(name) && !string.Equals(name, traderId + " Nickname"))
            {
                return name;
            }
        }
        catch
        {
            // fall through
        }

        return traderId;
    }

    // ------------------------------------------------------------------------------------------
    // Interaction prompt. The concrete EFT types (ActionsReturnClass etc.) are renamed between EFT
    // versions, so everything is built through reflection from the bindable's own value type.
    // ------------------------------------------------------------------------------------------
    private static GamePlayerOwner ResolveOwner()
    {
        var mainPlayer = Singleton<GameWorld>.Instance?.MainPlayer;
        return mainPlayer == null ? null : mainPlayer.gameObject.GetComponent<GamePlayerOwner>();
    }

    private static bool _promptBroken;

    /// <summary>
    /// BindableState.Value has no getter, so the current value is read from a backing field of the same type
    /// when there is one. Returns false when it cannot be read.
    /// </summary>
    private static bool TryGetCurrent(object bindable, Type valueType, out object current)
    {
        current = null;
        for (var t = bindable.GetType(); t != null; t = t.BaseType)
        {
            foreach (var field in t.GetFields(AnyInstance | BindingFlags.DeclaredOnly))
            {
                if (field.FieldType == valueType)
                {
                    current = field.GetValue(bindable);
                    return true;
                }
            }

            foreach (var prop in t.GetProperties(AnyInstance | BindingFlags.DeclaredOnly))
            {
                if (prop.PropertyType == valueType && prop.GetIndexParameters().Length == 0 &&
                    prop.GetGetMethod(true) != null)
                {
                    current = prop.GetGetMethod(true).Invoke(bindable, null);
                    return true;
                }
            }
        }

        return false;
    }

    private static void ApplyPrompt(bool force)
    {
        // the zone menu window replaces the prompt in zones; at a trader crate the prompt is shown anyway (it is what you look at)
        if (!Plugin.ShowZonePrompt || _promptBroken || (Plugin.ZoneMenuWindow && !_viaCrate))
        {
            return;
        }

        try
        {
            var owner = ResolveOwner();
            var bindable = owner?.AvailableInteractionState;
            if (bindable == null || _currentKind == ZoneKind.None)
            {
                return;
            }

            var valueMember = FindMember(bindable.GetType(), "Value");
            if (valueMember == null)
            {
                return;
            }

            _promptValue ??= BuildPrompt(valueMember);
            if (_promptValue == null)
            {
                _promptBroken = true;
                return;
            }

            if (TryGetCurrent(bindable, MemberType(valueMember), out var current))
            {
                if (!force && Il2.Same(current, _promptValue))
                {
                    return;
                }
            }
            else if (!force)
            {
                // cannot compare: just set it again (same reference is a no-op for most bindables)
                SetValue(valueMember, bindable, _promptValue);
                return;
            }

            // null first so subscribers see a change
            SetValue(valueMember, bindable, null);
            SetValue(valueMember, bindable, _promptValue);
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Failed to show interaction prompt: {ex}");
            _promptBroken = true; // do not spam; the zone itself stays valid so the actions keep working
        }
    }

    private static void ClearPrompt()
    {
        if (_promptValue == null)
        {
            return;
        }

        try
        {
            var bindable = ResolveOwner()?.AvailableInteractionState;
            var valueMember = bindable == null ? null : FindMember(bindable.GetType(), "Value");
            if (valueMember == null)
            {
                return;
            }

            if (!TryGetCurrent(bindable, MemberType(valueMember), out var current) ||
                Il2.Same(current, _promptValue))
            {
                SetValue(valueMember, bindable, null);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError($"Failed to clear interaction prompt: {ex}");
        }
    }

    /// <summary>The entries of the zone menu (hideout or trader zone), as the label and what it does.</summary>
    private static List<(string Label, System.Action Action)> ZoneActions()
    {
        var list = new List<(string Label, System.Action Action)>();
        void Add(string label, System.Action action) => list.Add((label, action));

        if (_currentKind == ZoneKind.Hideout)
        {
            return HideoutEntries();
        }
        if (_currentTraderIds != null)
        {
            foreach (var traderId in _currentTraderIds)
            {
                var id = traderId;
                Add(TraderName(id), () => OpenTrader(id));
                TraderByLabel[TraderName(id)] = id;
                TraderLabels[TraderName(id)] = TraderMoney.TryGetValue(id, out var coin) ? coin : "5449016a4bdc2d6f028b456f";
            }
            // messages, repair, fast travel and delivery are buttons in the inventory next to the trader's stash (RentStashScreen)
        }

        return list;
    }

    /// <summary>The hideout menu, the right column of the pocket menu tab (only in a hideout zone): what the old hideout menu had, without the stash entries (the stash is in the inventory) and without quests and cases (left column).</summary>
    internal static List<(string Label, System.Action Action)> HideoutEntries()
    {
        var list = new List<(string Label, System.Action Action)>();
        void Add(string label, System.Action action) => list.Add((label, action));
        // at the door of the hideout there is no zone entered by walking and no crate: the hideout point of the map and the collider of the player are taken (found 2026-11-25: Exit and save
        // was missing in the hideout menu at the door of the hideout)
        var leavePoint = _currentPoint ?? NearestHideoutPoint() ?? NearestExitPoint(); // never without (author 2026-11-28: the button was missing)
        var leaveCollider = PlayerCollider();
        // the hideout is one submenu now (author 2026-11-27): the tiles of the stations with their own menus (client/HideoutHub.cs); only the entries that are not a station stay here
        Add("Hideout", HideoutHub.Open);
        Add("Messages", ShowMessages);
        Add("Stash search", StashSearch.Open);
        Add("Look", LookWindow.Open);

        if (leavePoint != null)
        {
            Add("Exit and save", () => ExitArmed(leavePoint, leaveCollider)); // two presses, then straight out without the page that asks again (author 2026-11-28)
        }

        return list;
    }

    // ------------------------------------------------------------------------------------------
    // The prompt at a door a trader or the hideout is bound to (client/DoorInteraction.cs): the same kind of prompt as at a crate, with entries of its own.
    // ------------------------------------------------------------------------------------------
    private static object _doorPromptValue;
    private static string _doorPromptKey;
    private static bool _doorPromptBroken;

    /// <summary>The trader screen is open (asked by the door interaction, which keeps the player invisible and immortal while a menu is open).</summary>
    internal static bool TraderScreenOpen => _traderScreenOpen;

    /// <summary>Opens the screen of a trader (from the prompt at a door).</summary>
    internal static void OpenTraderAtDoor(string traderId) => OpenTrader(traderId);

    internal static void ShowDoorPrompt(string key, List<(string Label, System.Action Action)> entries)
    {
        if (!Plugin.ShowZonePrompt)
        {
            ClearDoorPrompt(); // the tab of the PRO window has the entries (setting Show Zone Prompt At Crosshair)
            return;
        }

        if (_doorPromptBroken)
        {
            return;
        }

        try
        {
            var bindable = ResolveOwner()?.AvailableInteractionState;
            var valueMember = bindable == null ? null : FindMember(bindable.GetType(), "Value");
            if (valueMember == null)
            {
                return;
            }

            if (_doorPromptValue == null || _doorPromptKey != key)
            {
                _doorPromptValue = BuildPromptFor(valueMember, entries);
                _doorPromptKey = key;
            }

            if (_doorPromptValue == null)
            {
                _doorPromptBroken = true;
                return;
            }

            if (TryGetCurrent(bindable, MemberType(valueMember), out var current) && Il2.Same(current, _doorPromptValue))
            {
                return;
            }

            SetValue(valueMember, bindable, null);
            SetValue(valueMember, bindable, _doorPromptValue);
        }
        catch (Exception ex)
        {
            Plugin.LogError("Failed to show the door prompt: " + ex);
            _doorPromptBroken = true;
        }
    }

    internal static void ClearDoorPrompt()
    {
        if (_doorPromptValue == null)
        {
            return;
        }

        try
        {
            var bindable = ResolveOwner()?.AvailableInteractionState;
            var valueMember = bindable == null ? null : FindMember(bindable.GetType(), "Value");
            if (valueMember != null && (!TryGetCurrent(bindable, MemberType(valueMember), out var current) || Il2.Same(current, _doorPromptValue)))
            {
                SetValue(valueMember, bindable, null);
            }
        }
        catch (Exception ex)
        {
            Plugin.LogError("Failed to clear the door prompt: " + ex);
        }

        _doorPromptValue = null;
        _doorPromptKey = null;
    }

    private static object BuildPromptFor(MemberInfo valueMember, List<(string Label, System.Action Action)> entries)
    {
        var valueType = MemberType(valueMember);
        var prompt = Activator.CreateInstance(valueType);
        var actionsMember = FindMember(valueType, "Actions");
        var actions = actionsMember == null ? null : GetValue(actionsMember, prompt) as IList;
        var elementType = actions != null && actions.GetType().IsGenericType ? actions.GetType().GetGenericArguments()[0] : null;
        if (elementType == null)
        {
            Plugin.LogError("The door prompt could not be built (the action list of the interaction type was not found).");
            return null;
        }

        foreach (var (label, action) in entries.Where(x => x.Label.Length > 0))
        {
            var element = Activator.CreateInstance(elementType);
            SetNamed(element, "Name", label);
            SetNamed(element, "Action", action);
            SetNamed(element, "Disabled", false);
            actions.Add(element);
        }

        return prompt;
    }

    private static object BuildPrompt(MemberInfo valueMember)
    {
        var valueType = MemberType(valueMember);
        var prompt = Activator.CreateInstance(valueType);

        var actionsMember = FindMember(valueType, "Actions");
        if (actionsMember == null)
        {
            Plugin.LogError($"Interaction type {valueType.FullName} has no 'Actions' member.");
            return null;
        }

        var actions = GetValue(actionsMember, prompt) as IList;
        if (actions == null)
        {
            Plugin.LogError("Interaction 'Actions' is not an initialised list.");
            return null;
        }

        var elementType = actions.GetType().IsGenericType
            ? actions.GetType().GetGenericArguments()[0]
            : null;
        if (elementType == null)
        {
            Plugin.LogError("Could not resolve the interaction action element type.");
            return null;
        }

        // at a crate with the menu window: one entry that opens the window (the window has all entries)
        // (a trader's crate: his screen opens directly, the trader's other buttons are in the inventory)
        var entries = Plugin.ZoneMenuWindow && _viaCrate
            ? (_currentKind == ZoneKind.Hideout
                ? new List<(string Label, System.Action Action)>() // the hideout crate offers nothing: the hideout menu is on the pocket menu tab (author 2026-11-24)
                : ZoneActions().Select(x => (Label: "Open " + x.Label, Action: x.Action)).ToList())
            : ZoneActions();
        foreach (var (label, action) in entries.Where(x => x.Label.Length > 0))
        {
            var element = Activator.CreateInstance(elementType);
            SetNamed(element, "Name", label);
            SetNamed(element, "Action", action);
            SetNamed(element, "Disabled", false);
            actions.Add(element);
        }

        return prompt;
    }

    private static void SetNamed(object target, string name, object value)
    {
        var member = FindMember(target.GetType(), name);
        if (member == null)
        {
            Plugin.LogError($"{target.GetType().FullName} has no '{name}' member.");
            return;
        }

        SetValue(member, target, value);
    }

    private static MemberInfo FindMember(Type type, string name)
    {
        for (var t = type; t != null; t = t.BaseType)
        {
            var prop = t.GetProperty(name, AnyInstance | BindingFlags.DeclaredOnly);
            if (prop != null)
            {
                return prop;
            }

            var field = t.GetField(name, AnyInstance | BindingFlags.DeclaredOnly);
            if (field != null)
            {
                return field;
            }
        }

        return null;
    }

    private static Type MemberType(MemberInfo member)
    {
        return member is PropertyInfo p ? p.PropertyType : ((FieldInfo)member).FieldType;
    }

    private static object GetValue(MemberInfo member, object target)
    {
        if (member is PropertyInfo p)
        {
            var getter = p.GetGetMethod(true);
            if (getter == null)
            {
                throw new InvalidOperationException($"{p.DeclaringType?.FullName}.{p.Name} has no getter.");
            }

            return getter.Invoke(target, null);
        }

        return ((FieldInfo)member).GetValue(target);
    }

    private static void SetValue(MemberInfo member, object target, object value)
    {
        if (member is PropertyInfo p)
        {
            var setter = p.GetSetMethod(true);
            if (setter == null)
            {
                throw new InvalidOperationException($"{p.DeclaringType?.FullName}.{p.Name} has no setter.");
            }

            setter.Invoke(target, new[] { value });
        }
        else
        {
            ((FieldInfo)member).SetValue(target, value);
        }
    }
}
