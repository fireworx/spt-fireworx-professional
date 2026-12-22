using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP.Configuration;
using EFT;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The settings of the add-on in the game (author 2026-11-26, IDEAS 7): every BepInEx setting of the plugin, grouped by section, with mouse clicks, switches and sliders instead of the cfg files.
/// It is built from the settings themselves (type, range, description, default), so a new setting shows up here without any extra code. Opened from the start screen (MOD SETTINGS)
/// and from the PROFESSIONAL tab ("Mod settings"). The file is written once, when the window closes.
/// </summary>
internal static class ModSettings
{
    private const string CanvasName = "FireWorxModSettings";

    private static GameObject _canvas;
    private static RectTransform _sections, _list;
    private static string _section;
    private static List<ConfigEntryBase> _entries;
    private static readonly Dictionary<BepInEx.Configuration.ConfigFile, bool> SaveOnSet = new Dictionary<BepInEx.Configuration.ConfigFile, bool>();
    private static readonly Dictionary<ConfigEntryBase, string> Prefixes = new Dictionary<ConfigEntryBase, string>();

    /// <summary>Other plugins whose settings are shown here too (their own cfg files stay as they are): guid and the prefix of their sections.</summary>
    private static readonly (string Guid, string Prefix)[] Others = new (string Guid, string Prefix)[0]; // the outlines were taken out (2026-11-28)

    private static string SectionOf(ConfigEntryBase e) => (Prefixes.TryGetValue(e, out var prefix) ? prefix : "") + e.Definition.Section;

    // ---- the groups of the window (author 2026-12-11: sorted by what a setting is about - the player, weapons, loot, the hideout ... - no "Immersion" heading any more). Only the window
    // groups so; the cfg file, the profiles and the host settings keep the sections of the cfg, so no value is lost.
    private static readonly string[] GroupOrder =
    {
        "Player", "Weapons", "Death", "Items And Stash", "Loot", "Hideout", "Traders And Quests", "Raid And Map", "Fast Travel", "Cars And Fuel", "Bots", "Start And Screen",
    };

    private static readonly Dictionary<string, string> GroupBySection = new Dictionary<string, string>
    {
        ["Safety Switches"] = "Player", ["Weapon builds"] = "Weapons", ["Stash Window"] = "Items And Stash", ["Repair"] = "Items And Stash", ["Loot Amount"] = "Loot", ["Rolling Loot"] = "Loot",
        ["Airdrops"] = "Loot", ["Bodies"] = "Loot", ["Hideout"] = "Hideout", ["Gym"] = "Hideout", ["Rest"] = "Hideout", ["Trader"] = "Traders And Quests", ["Traders"] = "Traders And Quests",
        ["Maps"] = "Raid And Map", ["Fast Travel"] = "Fast Travel", ["Fuel"] = "Cars And Fuel", ["Bots"] = "Bots", ["General"] = "Start And Screen",
    };

    private static readonly Dictionary<string, string> GroupByKey = new Dictionary<string, string>
    {
        ["Eating Speed"] = "Player", ["Healing Speed"] = "Player", ["Heal Time"] = "Player", ["Heal Cancel Key"] = "Player", ["Block Movement While Surgery"] = "Player", ["Fall Damage"] = "Player",
        ["Hunger And Thirst Drain"] = "Player", ["Stamina Drain"] = "Player", ["Weight Limit Multiplier"] = "Player", ["Weight Slowdown"] = "Player", ["Own Sounds Volume"] = "Player", ["World Sounds Volume"] = "Player", ["Wind Sounds Volume"] = "Player", ["Rain Sounds Volume"] = "Player", ["Movement Inertia"] = "Player",
        ["No Bush Slowdown"] = "Player", ["Instant Leaning"] = "Player", ["Search Time"] = "Player", ["Show Crosshair"] = "Player",
        ["Instant Aiming"] = "Weapons", ["Weapon Inertia Removal"] = "Weapons", ["Weapon Sway Removal"] = "Weapons", ["No Weapon Walk Bob"] = "Weapons", ["Magazine Load Time"] = "Weapons",
        ["No Modding Animation"] = "Weapons",
        ["Lose Backpack On Death"] = "Death", ["Defibrillator Used Up"] = "Death", ["Lose Headgear On Death"] = "Death", ["Lose Pockets On Death"] = "Death", ["Lose Vest On Death"] = "Death", ["Lose Weapons On Death"] = "Death",
        ["Gear Lost On Death Stays"] = "Death",
        ["Ammo Stack Multiplier"] = "Items And Stash", ["Barter Stack Multiplier"] = "Items And Stash", ["Food Stack Multiplier"] = "Items And Stash", ["Medical Stack Multiplier"] = "Items And Stash",
        ["Ammo Weight Percent"] = "Items And Stash", ["Key Uses"] = "Items And Stash", ["Keep Rate"] = "Items And Stash", ["Handbook Shows Only Known"] = "Items And Stash",
        ["Messages Never Expire"] = "Items And Stash", ["Auto Wishlist"] = "Items And Stash",
        ["Loot Markers"] = "Loot", ["Manual Mark Your Loot"] = "Loot", ["Loot Stays Hours"] = "Loot", ["Map Hides Stranger Bodies"] = "Loot",
        ["Craft Time Percent"] = "Hideout", ["Move Your Hideout"] = "Hideout", ["Hideout Marker"] = "Hideout", ["Skill Level Required"] = "Hideout", ["Trader Level Required"] = "Hideout",
        ["Trader Markers"] = "Traders And Quests", ["Trader Marker Distance"] = "Traders And Quests", ["Survive Counts At The Trader"] = "Traders And Quests", ["Quest Markers"] = "Traders And Quests",
        ["Quest Wait Times"] = "Traders And Quests", ["Hide Unknown Quests"] = "Traders And Quests",
        ["Raid Time Speed"] = "Raid And Map", ["Extraction Countdown"] = "Raid And Map", ["Transit Countdown"] = "Raid And Map", ["Transit Markers"] = "Raid And Map",
        ["Hide Unknown Doors On Map"] = "Raid And Map", ["Raid Map Walk"] = "Raid And Map", ["Keep Raid Time"] = "Raid And Map", ["Force Map Requirement"] = "Raid And Map", ["POI Notice Distance"] = "Raid And Map",
        ["Bot Difficulty"] = "Bots", ["Bot Hunger And Thirst"] = "Bots",
    };

    /// <summary>The group of the window a setting is shown in: by its name, else by its cfg section, else the cfg section itself (the Z sections stay as they are).</summary>
    private static string GroupOf(ConfigEntryBase e)
    {
        var section = SectionOf(e);
        if (section.StartsWith("Z ", StringComparison.Ordinal))
        {
            return section;
        }

        if (GroupByKey.TryGetValue(e.Definition.Key, out var byKey))
        {
            return byKey;
        }

        return GroupBySection.TryGetValue(e.Definition.Section, out var bySection) ? bySection : section;
    }

    private static int GroupRank(string group)
    {
        var at = Array.IndexOf(GroupOrder, group);
        return at >= 0 ? at : group.StartsWith("Z ", StringComparison.Ordinal) ? 1000 : 500;
    }
    private static ConfigEntryBase _capture;
    private static Action _captureDone;
    private static bool _inRaid;

    private static bool _embedded;

    /// <summary>The window of its own is open (a part inside another window does not count: that window takes the keys).</summary>
    internal static bool Visible => _canvas != null && !_embedded;

    /// <summary>Shown as a part of another window right now.</summary>
    internal static bool IsEmbedded => _canvas != null && _embedded;

    internal static void Open()
    {
        if (_canvas != null || Plugin.Instance == null)
        {
            return;
        }

        Prepare();
        Build();
        MenuStack.Push("mod settings", null);
        try
        {
            MessagesPanel.LockInput(true);
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: could not switch the game's input: " + e.Message);
        }

        Plugin.Log("TEST mod settings: window opened with " + _entries.Count + " settings in " + Sections().Count + " sections - ok.");
    }

    /// <summary>The settings as a part of another window (the SETTINGS tab of the PRO window): they fill the place; the file is written when it is closed.</summary>
    internal static void OpenEmbedded(RectTransform host)
    {
        if (_canvas != null || Plugin.Instance == null)
        {
            return;
        }

        Prepare();
        _embedded = true;
        var root = MessagesPanel.Node(host, "mod settings");
        MessagesPanel.Stretch(root);
        MessagesPanel.Vertical(root, 8f, new RectOffset(0, 0, 0, 0));
        _canvas = root.gameObject;
        BuildBody(root);
        Plugin.Log("TEST mod settings: shown in the tab with " + _entries.Count + " settings in " + Sections().Count + " sections - ok.");
    }

    private static void Prepare()
    {
        var config = Plugin.Instance.Config;
        _entries = config.Keys.Select(k => config[k]).Where(e => e.Description?.Tags == null || !e.Description.Tags.Contains("Hidden")).ToList();
        SaveOnSet.Clear();
        Prefixes.Clear();
        SaveOnSet[config] = config.SaveOnConfigSet;
        config.SaveOnConfigSet = false; // one write when the window closes, not one for every step of a slider
        foreach (var (guid, prefix) in Others)
        {
            if (Chainloader.PluginInfos.TryGetValue(guid, out var info) && info.Instance != null)
            {
                var other = (info.Instance as BepInEx.Unity.IL2CPP.BasePlugin)?.Config;
                SaveOnSet[other] = other.SaveOnConfigSet;
                other.SaveOnConfigSet = false;
                foreach (var key in other.Keys.ToList())
                {
                    var entry = other[key];
                    Prefixes[entry] = prefix;
                    _entries.Add(entry);
                }
            }
        }
        _inRaid = GamePlayerOwner.MyPlayer != null;
        _section ??= Sections().FirstOrDefault();
        if (_section == null || !Sections().Contains(_section))
        {
            _section = Sections().FirstOrDefault();
        }

    }

    internal static void Close()
    {
        if (_canvas == null)
        {
            return;
        }

        _capture = null;
        var wasEmbedded = _embedded;
        _embedded = false;
        if (!wasEmbedded)
        {
            MenuStack.Pop("mod settings");
        }

        UnityEngine.Object.Destroy(_canvas);
        _canvas = null;
        try
        {
            foreach (var pair in SaveOnSet)
            {
                pair.Key.SaveOnConfigSet = pair.Value;
                pair.Key.Save();
            }

            if (!wasEmbedded)
            {
                MessagesPanel.LockInput(false);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: closing: " + e.Message);
        }

        Plugin.Log("TEST mod settings: window closed, the settings were saved - ok.");
    }

    internal static void Tick()
    {
        if (_canvas == null || _embedded || ModHelp.IsOpen)
        {
            return; // the help over the window takes Escape (a part inside another window: that one does)
        }

        if (_capture != null)
        {
            Capture();
            return;
        }

        if (Input.GetKeyDown(KeyCode.Escape))
        {
            MessagesPanel.EscapeFrame = Time.frameCount; // the inventory behind must not close with it
            Close();
        }
    }


    // a section that shows no setting but information: when the kept loot of each map is wiped (author 2026-11-28)
    private const string PersistSection = "Z Persistent loot";
    private const string EmergencySection = "Z Emergency";
    private const string ProfilesSection = "Z Profiles";
    private const string TransferSection = "Z Transfer";

    private static List<string> Sections() => _entries.Select(GroupOf).Distinct().Concat(new[] { PersistSection, EmergencySection, ProfilesSection, TransferSection }).OrderBy(GroupRank).ToList();

    private static readonly Dictionary<string, string> MapTitles = new Dictionary<string, string>
    {
        ["bigmap"] = "Customs", ["factory4"] = "Factory", ["interchange"] = "Interchange", ["laboratory"] = "The Lab", ["labyrinth"] = "Labyrinth", ["lighthouse"] = "Lighthouse",
        ["rezervbase"] = "Reserve", ["sandbox"] = "Ground Zero", ["sandboxhigh"] = "Ground Zero (high level)", ["shoreline"] = "Shoreline", ["tarkovstreets"] = "Streets of Tarkov", ["woods"] = "Woods",
    };

    private static string Span(double hours)
    {
        var minutes = (int)Math.Round(Math.Abs(hours) * 60.0);
        return (minutes / 60) + " h " + (minutes % 60).ToString("00") + " min";
    }

    // ---- profiles of the settings (author 2026-11-28): all settings of this window under a name of one's own, kept on the server ----
    private static string _profileName = "";
    private static string _armedDelete;
    private static string _armedUpdate;

    private static string KeyOf(ConfigEntryBase entry) => SectionOf(entry) + "|" + entry.Definition.Key;

    // ---- settings of the host in a Fika group (author 2026-12-06, PLAN-FIKA step 2): what the host has set right now is sent to the server as the profile FIKA and put on the other players in memory only ----
    public const string FikaProfile = "FIKA";
    private static Dictionary<string, string> _forcedValues = new();
    private static readonly Dictionary<string, string> Originals = new();
    private static HashSet<string> _forced = new();
    private static string _lastReply = "";
    private static float _pushAt;
    private static volatile bool _fetchNow;
    private static bool _applying, _hooked;

    /// <summary>The host is the one whose game talks to a server on his own machine.</summary>
    private static bool IsHost()
    {
        var url = SPTushonka.Common.Http.RequestHandler.Host ?? "";
        return url.Contains("127.0.0.1") || url.Contains("localhost");
    }

    private static bool Shared(ConfigEntryBase entry) =>
        !(entry.Description?.Tags?.Contains("Hidden") ?? false) && entry.SettingType != typeof(KeyCode) && entry.SettingType != typeof(KeyboardShortcut) && !entry.Definition.Section.StartsWith("Z ", StringComparison.Ordinal);

    /// <summary>Every frame (cheap): the host sends its settings after a change, the others ask for them every few seconds.</summary>
    public static void FikaTick()
    {
        if (!Plugin.FikaHere || Plugin.Instance == null)
        {
            return;
        }

        if (!_hooked)
        {
            _hooked = true;
            var config = Plugin.Instance.Config;
            config.SettingChanged += (_, _) => { if (!_applying && IsHost()) _pushAt = Time.unscaledTime + 2f; };
            var harmony = new HarmonyLib.Harmony("com.fireworx.professional.fikasettings");
            harmony.Patch(typeof(ConfigFile).GetMethod("Save", Type.EmptyTypes),
                new HarmonyLib.HarmonyMethod(typeof(ModSettings), nameof(SavePrefix)), new HarmonyLib.HarmonyMethod(typeof(ModSettings), nameof(SavePostfix)));
            if (IsHost())
            {
                _pushAt = Time.unscaledTime + 5f;
            }
            else
            {
                _fetchNow = true; // once at the start; after that the server announces every change on the websocket
                ServerPush.On("fika-settings", () => _fetchNow = true);
            }
        }

        if (IsHost())
        {
            if (_pushAt > 0f && Time.unscaledTime >= _pushAt)
            {
                _pushAt = 0f;
                PushToServer();
            }

            return;
        }

        if (_fetchNow)
        {
            _fetchNow = false;
            Fetch();
        }
    }

    private static async void PushToServer()
    {
        try
        {
            var config = Plugin.Instance.Config;
            var values = new Dictionary<string, string>();
            foreach (var k in config.Keys.ToList())
            {
                if (Shared(config[k]))
                {
                    values[k.Section + "|" + k.Key] = config[k].GetSerializedValue();
                }
            }

            await SPTushonka.Common.Http.RequestHandler.PostJsonAsync("/pro/settings/save", Newtonsoft.Json.JsonConvert.SerializeObject(new { Name = FikaProfile, Values = values }));
            Plugin.Log("TEST fika settings: host sent " + values.Count + " settings as profile '" + FikaProfile + "' - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Fika settings: send failed: " + e.Message);
        }
    }

    private static async void Fetch()
    {
        try
        {
            var text = await SPTushonka.Common.Http.RequestHandler.PostJsonAsync("/pro/settings/load", Newtonsoft.Json.JsonConvert.SerializeObject(new { Name = FikaProfile }));
            if (text == _lastReply)
            {
                return;
            }

            var reply = Newtonsoft.Json.Linq.JObject.Parse(text);
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            _lastReply = text;
            var values = reply["Values"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
            _forcedValues = values.Properties().ToDictionary(p => p.Name, p => (string)p.Value);
            ApplyForced();
            Plugin.Log("TEST fika settings: " + _forced.Count + " settings of the host applied in memory, own config file untouched - ok.");
            if (_list != null)
            {
                FillList();
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Fika settings: fetch failed: " + e.Message);
        }
    }

    private static void ApplyForced()
    {
        _applying = true;
        try
        {
            var config = Plugin.Instance.Config;
            var forced = new HashSet<string>();
            foreach (var k in config.Keys.ToList())
            {
                var entry = config[k];
                var key = k.Section + "|" + k.Key;
                if (!_forcedValues.TryGetValue(key, out var value) || !Shared(entry))
                {
                    continue;
                }

                if (!Originals.ContainsKey(key))
                {
                    Originals[key] = entry.GetSerializedValue();
                }

                try
                {
                    entry.SetSerializedValue(value);
                    forced.Add(key);
                }
                catch (Exception e)
                {
                    Plugin.Trace("Fika settings: " + key + " could not be set: " + e.Message);
                }
            }

            _forced = forced;
        }
        finally
        {
            _applying = false;
        }
    }

    // the config file is written with the own values, never with the ones of the host
    private static void SavePrefix()
    {
        if (Originals.Count == 0)
        {
            return;
        }

        _applying = true;
        var config = Plugin.Instance.Config;
        foreach (var k in config.Keys.ToList())
        {
            if (Originals.TryGetValue(k.Section + "|" + k.Key, out var own))
            {
                config[k].SetSerializedValue(own);
            }
        }
    }

    private static void SavePostfix()
    {
        if (Originals.Count == 0)
        {
            return;
        }

        try
        {
            ApplyForced();
        }
        finally
        {
            _applying = false;
        }
    }

    private static bool IsForced(ConfigEntryBase entry) => _forced.Count > 0 && _forced.Contains(KeyOf(entry));

    private static void ProfileNameBox(RectTransform line)
    {
        var holder = MessagesPanel.Node(line, "profile name");
        var back = holder.gameObject.AddComponent<Image>();
        back.color = new Color32(231, 229, 212, 28);
        var element = holder.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = element.minWidth = 420f;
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
        var input = holder.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = viewport;
        input.textComponent = text;
        input.targetGraphic = back;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.onFocusSelectAll = false;
        input.characterLimit = 40;
        input.text = _profileName;
        input.onValueChanged.AddListener(value => _profileName = value ?? "");
    }

    private static async void FillProfiles()
    {
        var list = _list;
        MessagesPanel.Text(list, "Profiles of your settings, kept on the server under a name of your own. SAVE takes all settings of this window as they are now, LOAD sets them again (profiles marked PRESET come with the mod).", 17f, MessagesPanel.Dim, false);
        var nameLine = MessagesPanel.Node(list, "profile save");
        MessagesPanel.Horizontal(nameLine, 14f);
        ProfileNameBox(nameLine);
        MessagesPanel.Button(nameLine, "SAVE", () => SaveProfile(), true, 160f, false);
        var reading = MessagesPanel.Text(list, "Reading the profiles ...", 18f, MessagesPanel.Dim, false);
        try
        {
            var reply = await ProServer.Ask("/pro/settings/list");
            if (_list != list || _section != ProfilesSection)
            {
                return;
            }

            reading.text = "";
            var names = reply["Names"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray();
            if (names.Count == 0)
            {
                reading.text = "No profile yet.";
            }

            foreach (var entry in names)
            {
                var name = (string)entry["Name"];
                var shipped = (bool?)entry["Shipped"] ?? false;
                var line = MessagesPanel.Node(list, "profile " + name);
                MessagesPanel.Horizontal(line, 14f);
                var label = MessagesPanel.Text(line, name + (shipped ? "   (PRESET)" : ""), 20f, MessagesPanel.Ink, true);
                label.enableWordWrapping = false;
                MessagesPanel.Fixed(label.gameObject, 520f);
                MessagesPanel.Button(line, "LOAD", () => LoadProfile(name), true, 160f, false);
                if (!shipped)
                {
                    // UPDATE: the profile takes the settings as they are now (two presses, author 2026-11-29)
                    var armedUpdate = _armedUpdate == name;
                    MessagesPanel.Button(line, armedUpdate ? "SURE?" : "UPDATE", () =>
                    {
                        if (_armedUpdate != name)
                        {
                            _armedUpdate = name;
                            _armedDelete = null;
                            FillList();
                            return;
                        }

                        _armedUpdate = null;
                        SaveProfile(name);
                    }, true, 160f, armedUpdate);
                    var armed = _armedDelete == name;
                    MessagesPanel.Button(line, armed ? "SURE?" : "DELETE", () =>
                    {
                        if (_armedDelete != name)
                        {
                            _armedDelete = name;
                            FillList();
                            return;
                        }

                        _armedDelete = null;
                        DeleteProfile(name);
                    }, true, 160f, armed);
                }
            }
        }
        catch (Exception e)
        {
            if (reading != null && _list == list)
            {
                reading.text = "Could not read the profiles: " + e.Message;
            }
        }
    }

    private static void SaveProfile() => SaveProfile(_profileName);

    private static async void SaveProfile(string profileName)
    {
        try
        {
            var values = new Dictionary<string, string>();
            foreach (var entry in _entries)
            {
                values[KeyOf(entry)] = entry.GetSerializedValue();
            }

            var reply = await ProServer.Ask("/pro/settings/save", Newtonsoft.Json.JsonConvert.SerializeObject(new { Name = profileName, Values = values }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "The profile could not be saved.");
                return;
            }

            NotificationGate.Message("Profile '" + (profileName ?? "").Trim() + "' saved (" + values.Count + " settings).");
            Plugin.Log("TEST mod settings: profile '" + (profileName ?? "").Trim() + "' saved with " + values.Count + " settings - ok.");
            if (_section == ProfilesSection)
            {
                FillList();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: profile save failed: " + e.Message);
            NotificationGate.Warn("The profile could not be saved, see the log.");
        }
    }

    private static async void LoadProfile(string name)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/settings/load", Newtonsoft.Json.JsonConvert.SerializeObject(new { Name = name }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "The profile could not be loaded.");
                return;
            }

            var values = reply["Values"] as Newtonsoft.Json.Linq.JObject ?? new Newtonsoft.Json.Linq.JObject();
            var set = 0;
            foreach (var entry in _entries)
            {
                if (values.TryGetValue(KeyOf(entry), out var token))
                {
                    try
                    {
                        entry.SetSerializedValue((string)token);
                        set++;
                    }
                    catch (Exception e)
                    {
                        Plugin.Trace("Mod settings: " + KeyOf(entry) + " could not be set: " + e.Message);
                    }
                }
            }

            NotificationGate.Message("Profile '" + name + "' loaded (" + set + " settings).");
            Plugin.Log("TEST mod settings: profile '" + name + "' loaded, " + set + " of " + values.Count + " settings set - ok.");
            FillList();
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: profile load failed: " + e.Message);
            NotificationGate.Warn("The profile could not be loaded, see the log.");
        }
    }

    private static async void DeleteProfile(string name)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/settings/delete", Newtonsoft.Json.JsonConvert.SerializeObject(new { Name = name }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "The profile could not be deleted.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: profile delete failed: " + e.Message);
        }

        if (_section == ProfilesSection)
        {
            FillList();
        }
    }
    private static string _armedWipe;
    private static bool _armedExit, _armedMarkers;

    // an emergency way out (author 2026-11-28: the Exit and save button was missing in the hideout menu): the raid is left and saved from here, at the nearest exit point of the map; the next raid starts at the hideout
    private static void FillEmergency()
    {
        MessagesPanel.Text(_list, "If the Exit and save entry is missing in the hideout menu: leaves the raid and saves it from here (the nearest exit point of the map is used). The next raid starts at your hideout.", 17f, MessagesPanel.Dim, false);
        var line = MessagesPanel.Node(_list, "emergency exit");
        MessagesPanel.Horizontal(line, 14f);
        var label = MessagesPanel.Text(line, "Exit and save (emergency)", 20f, MessagesPanel.Ink, true);
        label.enableWordWrapping = false;
        MessagesPanel.Fixed(label.gameObject, 760f);
        MessagesPanel.Button(line, _armedExit ? "SURE?" : "EXIT AND SAVE", () =>
        {
            if (!_armedExit)
            {
                _armedExit = true;
                FillList();
                return;
            }

            _armedExit = false;
            Close();
            ZoneService.EmergencyExit();
        }, true, 200f, _armedExit);

        // all Loot markers of the map at once (author 2026-12-05); the markers of a map are only loaded in its raid
        var count = ProMarkers.User.Count(m => m.IsLoot);
        var there = Plugin.IsInRaid();
        var row = MessagesPanel.Node(_list, "loot markers");
        MessagesPanel.Horizontal(row, 14f);
        var text = MessagesPanel.Text(row, there ? "Delete all loot markers of this map (" + count + ")" : "Delete all loot markers of a map (only in its raid)", 20f, there ? MessagesPanel.Ink : MessagesPanel.Dim, there);
        text.enableWordWrapping = false;
        MessagesPanel.Fixed(text.gameObject, 760f);
        MessagesPanel.Button(row, _armedMarkers ? "SURE?" : "DELETE", () =>
        {
            if (!_armedMarkers)
            {
                _armedMarkers = true;
                FillList();
                return;
            }

            _armedMarkers = false;
            var gone = ProMarkers.User.RemoveAll(m => m.IsLoot);
            ProMarkers.Refreshed();
            Plugin.Log("TEST loot marker: " + gone + " loot marker(s) of the map deleted from the mod settings.");
            NotificationGate.Message(gone + " loot marker(s) deleted.");
            FillList();
        }, there && count > 0, 200f, _armedMarkers);
    }

    // one line of the kept loot: the text and a button WIPE (the first press arms it, the second one wipes: the kept loot of that map is gone and the next raid there generates it anew)
    private static void WipeRow(RectTransform list, string text, string key, bool kept)
    {
        var line = MessagesPanel.Node(list, "wipe " + key);
        MessagesPanel.Horizontal(line, 14f);
        var label = MessagesPanel.Text(line, text, 20f, kept ? MessagesPanel.Ink : MessagesPanel.Dim, kept);
        label.enableWordWrapping = false;
        MessagesPanel.Fixed(label.gameObject, 760f);
        var armed = _armedWipe == key;
        MessagesPanel.Button(line, armed ? "SURE?" : key == "all" ? "WIPE ALL" : "WIPE", () =>
        {
            if (_armedWipe != key)
            {
                _armedWipe = key;
                FillList();
                return;
            }

            _armedWipe = null;
            WipeNow(key);
        }, kept, 160f, armed);
    }

    private static async void WipeNow(string key)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/loot/wipe", Newtonsoft.Json.JsonConvert.SerializeObject(new { Map = key }));
            Plugin.Log("TEST mod settings: the kept loot of " + key + " was wiped on request - ok.");
            NotificationGate.Message(key == "all" ? "The kept loot of all maps is wiped." : "The kept loot of the map is wiped.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: wipe of the kept loot failed: " + e.Message);
            NotificationGate.Warn("Could not wipe the kept loot, see the log.");
        }

        if (_section == PersistSection)
        {
            FillList();
        }
    }

    // the kept loot per map: wiped when it is older than the setting Loot Stays Hours (raid hours of the profile, sleeping counts); the next raid on that map then generates it anew
    private static async void FillPersistence()
    {
        var list = _list;
        var line = MessagesPanel.Text(list, "Reading the kept loot ...", 18f, MessagesPanel.Dim, false);
        try
        {
            var reply = await ProServer.Ask("/pro/loot/wipes");
            if (_list != list || _section != PersistSection)
            {
                return;
            }

            Clear(list);
            if (!((bool?)reply["Ok"] ?? false))
            {
                MessagesPanel.Text(list, "Could not read the kept loot: " + (string)reply["Error"], 18f, MessagesPanel.Dim, false);
                return;
            }

            var limit = (double?)reply["Limit"] ?? 0;
            var enabled = (bool?)reply["Enabled"] ?? false;
            MessagesPanel.Text(list, enabled ? (Plugin.RollingLootOn ? "With Rolling Loot the loot of a map is kept for good (loose items, containers and car fuel renew by themselves); raid time of this profile now: " : "The loot of a map is kept for " + Span(limit) + " of raid time (the setting Loot Stays Hours); raid time of this profile now: ") + Span((double?)reply["Now"] ?? 0) + "." : "Persistent loot is switched off: every raid generates the map anew.", 17f, MessagesPanel.Dim, false);
            if (enabled && (reply["Maps"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).Any(m => (bool?)m["Kept"] ?? false))
            {
                WipeRow(list, "All maps", "all", true);
            }

            foreach (var entry in reply["Maps"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
            {
                var key = (string)entry["Map"];
                var kept = (bool?)entry["Kept"] ?? false;
                var text = (MapTitles.TryGetValue(key, out var title) ? title : key) + ":   "
                    + (!enabled ? "not kept" : kept && Plugin.RollingLootOn ? "kept for good (Rolling Loot), since " + Span((double?)entry["Age"] ?? 0) : kept ? "wiped in " + Span((double?)entry["Left"] ?? 0) + RealTime.Note(((double?)entry["Left"] ?? 0) * 3600) + "   (kept " + Span((double?)entry["Age"] ?? 0) + " ago)" : "no kept loot, the next raid generates the map");
                WipeRow(list, text, key, kept);
            }

            Plugin.Log("TEST mod settings: the kept loot of " + ((reply["Maps"] as Newtonsoft.Json.Linq.JArray)?.Count(m => (bool?)m["Kept"] ?? false) ?? 0) + " map(s) is shown - ok.");
        }
        catch (Exception e)
        {
            if (line != null && _list == list)
            {
                line.text = "Could not read the kept loot: " + e.Message;
            }
        }
    }

    private static string SectionName(string section) => (section.StartsWith("Z ", StringComparison.Ordinal) ? section.Substring(2) : section).ToUpperInvariant();

    private static void Build()
    {
        var stale = GameObject.Find(CanvasName);
        if (stale != null)
        {
            UnityEngine.Object.Destroy(stale);
        }

        _canvas = Ui.Canvas(CanvasName, 70);

        var veil = MessagesPanel.Node(_canvas.transform, "veil");
        MessagesPanel.Stretch(veil);
        veil.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 1f); // fully black: the menu of the game behind must not be seen (author 2026-11-28)

        var window = MessagesPanel.Node(_canvas.transform, "window");
        window.anchorMin = window.anchorMax = window.pivot = new Vector2(0.5f, 0.5f);
        window.sizeDelta = new Vector2(1700f, 980f);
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
        var title = MessagesPanel.Text(head, "MOD SETTINGS", 40f, MessagesPanel.Ink, true);
        title.characterSpacing = 4f;
        title.enableWordWrapping = false;
        MessagesPanel.Flexible(title.gameObject, 0f, 0f);
        MessagesPanel.Button(head, "?", () => ModHelp.Show("MOD SETTINGS"), true, 56f, false);
        var helpSpace = MessagesPanel.Node(head, "help space");
        MessagesPanel.Flexible(helpSpace.gameObject, 1f, 0f);
        // the wishlist updates itself (at a quest, a craft, a build, ...); this is only the fallback (author 2026-11-27)
        MessagesPanel.Button(head, "UPDATE WISHLIST", () => { _ = WishlistSync.Run(true); }, true, 260f, false);
        MessagesPanel.Button(head, "BUG REPORT", () => { BugReport.Create(); }, true, 220f, false); // the logs of this run in one zip, to attach to an issue on GitHub (author 2026-11-27)
        MessagesPanel.Button(head, "CLOSE  [ESC]", Close, true, 190f, false);

        BuildBody(column);
    }

    private static void BuildBody(RectTransform column)
    {
        var body = MessagesPanel.Node(column, "body");
        MessagesPanel.Horizontal(body, 28f).childAlignment = TextAnchor.UpperLeft;
        MessagesPanel.Flexible(body.gameObject, 1f, 1f);

        var left = MessagesPanel.Node(body, "left");
        MessagesPanel.Vertical(left, 8f, new RectOffset(0, 0, 0, 0));
        MessagesPanel.Fixed(left.gameObject, 300f);
        MessagesPanel.Heading(left, "SECTION");
        _sections = MessagesPanel.Scroll(left);

        var right = MessagesPanel.Node(body, "right");
        MessagesPanel.Vertical(right, 8f, new RectOffset(0, 0, 0, 0));
        MessagesPanel.Flexible(right.gameObject, 1f, 1f);
        MessagesPanel.Heading(right, "SETTINGS");
        _list = MessagesPanel.Scroll(right);

        FillSections();
        FillList();
    }

    private static void Clear(RectTransform rect)
    {
        for (var i = rect.childCount - 1; i >= 0; i--)
        {
            var child = rect.GetChild(i).gameObject;
            child.SetActive(false);
            UnityEngine.Object.Destroy(child);
        }
    }

    private static void FillSections()
    {
        Clear(_sections);
        foreach (var section in Sections())
        {
            var name = section;
            MessagesPanel.Button(_sections, SectionName(section), () =>
            {
                _section = name;
                FillSections();
                FillList();
            }, true, 270f, section == _section);
        }
    }

    private static void FillList()
    {
        Clear(_list);
        if (_section == PersistSection)
        {
            FillPersistence();
            return;
        }

        if (_section == EmergencySection)
        {
            FillEmergency();
            return;
        }

        if (_section == ProfilesSection)
        {
            FillProfiles();
            return;
        }

        if (_section == TransferSection)
        {
            FillTransfer();
            return;
        }

        foreach (var entry in _entries.Where(e => GroupOf(e) == _section))
        {
            Row(entry);
        }

#if MAPBAKE
        // the maps are not shipped (author 2026-12-22): every player draws them himself, so MAP BAKE stands under Raid And Map for everybody
        if (_section == "Raid And Map")
        {
            FillMapBake();
        }
#endif

        if (_section == "Z Debug" && DebugAccess.Allowed)
        {
            FillBackups();
        }
    }

#if MAPBAKE
    // the map pictures made from the game itself (author 2026-12-13): from the menu a raid without bots on that map, in its raid at once
    private static void FillMapBake()
    {
        var holder = MessagesPanel.Node(_list, "map bake");
        MessagesPanel.Vertical(holder, 6f, new RectOffset(0, 0, 14, 8));
        MessagesPanel.Heading(holder, "MAP BAKE");
        var inRaid = Plugin.IsInRaid();
        var here = inRaid ? FastTravel.CurrentMap() : null;
        MessagesPanel.Text(holder, "The maps are not shipped with the mod: a map is drawn by itself the first time you enter it (and again after a game update changed it). RAYS draws it again by hand. It draws the view from above of a map for the raid map, the transit editor and the world map, as the live map draws it (one ray every half metre; behind the edge of the map transparent, minefields and sniper zones reddish): from the main menu it starts a raid on that map without bots at noon, in a raid only the map you are on.", 17f, MessagesPanel.Dim, false);
        foreach (var key in new[] { "customs", "factory", "groundzero", "interchange", "laboratory", "labyrinth", "lighthouse", "reserve", "shoreline", "streets", "woods", "terminal", "icebreaker" })
        {
            var map = ProMaps.Get(key);
            if (map == null)
            {
                continue;
            }

            var baked = System.IO.File.Exists(System.IO.Path.Combine(MapBake.Folder, map.Locations[0], "map.json")); // the floors found by the bake
            var can = !MapBake.Running && (!inRaid || here == map.Key);
            var line = MessagesPanel.Node(holder, "bake " + map.Key);
            MessagesPanel.Horizontal(line, 14f);
            var label = MessagesPanel.Text(line, map.Name + (baked ? " (drawn)" : ""), 20f, can ? MessagesPanel.Ink : MessagesPanel.Dim, can);
            label.enableWordWrapping = false;
            MessagesPanel.Fixed(label.gameObject, 560f);
            var chosen = map.Key;
            MessagesPanel.Button(line, MapBake.Pending == map.Key ? "WAITING" : "RAYS", () => MapBake.Request(chosen), can, 200f, false);
        }
    }
#endif

    private static string _armedRestore, _armedImport, _transferNote;

    // moving the character to a new version of the game (author 2026-12-11): EXPORT here, IMPORT in the new version
    private static async void FillTransfer()
    {
        var list = _list;
        var holder = MessagesPanel.Node(list, "transfer");
        MessagesPanel.Vertical(holder, 8f, new RectOffset(0, 0, 6, 8));
        MessagesPanel.Heading(holder, "MOVE THE CHARACTER TO A NEW VERSION");
        MessagesPanel.Text(holder, "EXPORT writes the stash, the worn gear, the levels of the hideout with the materials already handed in for the next level, the key ring and the rented stashes into one file. "
            + "Copy that file into the folder 'import' of PRO in the new version and press IMPORT there: the stash, the gear, the key ring and the rented stashes are replaced by those of the file, "
            + "the hideout is built up to its levels (never down); handed-in materials count for the next level as far as the new version asks for them, the rest comes back by mail. Items the new version does not have are left out and listed; what was in or on them comes by mail. Everything is backed up first. Restart the game after an import.", 17f, MessagesPanel.Dim, false);
        if (!string.IsNullOrEmpty(_transferNote))
        {
            MessagesPanel.Text(holder, _transferNote, 17f, MessagesPanel.Gold, false);
        }

        var inRaid = Plugin.IsInRaid();
        var line = MessagesPanel.Node(holder, "export");
        MessagesPanel.Horizontal(line, 14f);
        MessagesPanel.Button(line, "EXPORT", () => Transfer("export", null), !inRaid, 200f, false);
        var info = MessagesPanel.Text(holder, inRaid ? "Not in a raid." : "Reading the import folder ...", 17f, MessagesPanel.Dim, false);
        if (inRaid)
        {
            return;
        }

        try
        {
            var reply = await ProServer.Ask("/pro/stash/transfer/info");
            if (_list != list || info == null)
            {
                return;
            }

            var files = (reply["Files"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).Select(f => (string)f).ToList();
            info.text = files.Count == 0 ? "No file to import in " + (string)reply["Folder"] + "." : "Files to import (from " + (string)reply["Folder"] + "):";
            foreach (var file in files)
            {
                var row = MessagesPanel.Node(holder, "import " + file);
                MessagesPanel.Horizontal(row, 14f);
                var label = MessagesPanel.Text(row, file, 18f, MessagesPanel.Ink, false);
                label.enableWordWrapping = false;
                MessagesPanel.Fixed(label.gameObject, 620f);
                var armed = _armedImport == file;
                MessagesPanel.Button(row, armed ? "SURE? REPLACES" : "IMPORT", () =>
                {
                    if (_armedImport != file)
                    {
                        _armedImport = file;
                        FillList();
                        return;
                    }

                    _armedImport = null;
                    Transfer("import", file);
                }, true, 240f, armed);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: transfer: " + e.Message);
            if (info != null)
            {
                info.text = "Could not read the import folder: " + e.Message;
            }
        }
    }

    private static async void Transfer(string what, string file)
    {
        try
        {
            NotificationGate.Message(what == "export" ? "Exporting ..." : "Importing " + file + " ...");
            var reply = await ProServer.Ask("/pro/stash/transfer/" + what, Newtonsoft.Json.JsonConvert.SerializeObject(new { File = file ?? "" }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                _transferNote = (what == "export" ? "Export failed: " : "Import failed: ") + (string)reply["Error"];
                NotificationGate.Warn(_transferNote);
            }
            else
            {
                var skipped = (reply["Skipped"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray()).Select(x => (string)x).ToList();
                _transferNote = what == "export"
                    ? "Written: " + (string)reply["File"] + " in " + (string)reply["Folder"] + " (" + (int)reply["Stash"] + " stash items, " + (int)reply["Equipment"] + " worn, " + (int)reply["Areas"] + " hideout areas, " + (int)reply["Paid"] + " stations with handed-in materials, " + (int)reply["Rent"] + " rented stashes)."
                    : "Imported " + (string)reply["File"] + ": " + (int)reply["Stash"] + " stash items, " + (int)reply["Equipment"] + " worn, " + (int)reply["Areas"] + " hideout areas built up, " + (int)reply["Paid"] + " stations with handed-in materials" + ((int)reply["Refunded"] > 0 ? " (" + (int)reply["Refunded"] + " items back by mail)" : "") + ", " + (int)reply["Keys"] + " keys, " + (int)reply["Maps"] + " maps, " + (int)reply["Rent"] + " rented stashes."
                      + (skipped.Count > 0 ? " Left out (not in this version): " + string.Join(", ", skipped) + "." : "")
                      + ((int?)reply["Rescued"] > 0 ? " What was in or on them (" + (int)reply["Rescued"] + " items) comes by mail." : "") + " Restart the game now.";
                NotificationGate.Message(what == "export" ? "Export written." : "Import done - restart the game.");
                Plugin.Log("TEST transfer " + what + ": " + _transferNote + " - ok.");
            }
        }
        catch (Exception e)
        {
            _transferNote = "Transfer failed: " + e.Message;
            Plugin.LogError("Mod settings: transfer " + what + ": " + e.Message);
        }

        if (_canvas != null && _section == TransferSection)
        {
            FillList();
        }
    }

    // the backups of the stash, written at every start of the server (author 2026-11-29): RESTORE (two presses) orders one, it is carried out at the next start
    private static async void FillBackups()
    {
        var list = _list;
        var holder = MessagesPanel.Node(list, "backups");
        MessagesPanel.Vertical(holder, 6f, new RectOffset(0, 0, 14, 8));
        MessagesPanel.Heading(holder, "STASH BACKUPS");
        var info = MessagesPanel.Text(holder, "Reading the backups ...", 17f, MessagesPanel.Dim, false);
        try
        {
            var reply = await ProServer.Ask("/pro/backups/list");
            if (_list != list || info == null)
            {
                return;
            }

            if (!((bool?)reply["Ok"] ?? false))
            {
                info.text = "Backups: " + (string)reply["Error"];
                return;
            }

            var pending = (string)reply["Pending"] ?? "";
            info.text = "Stash, rented stashes and key ring are copied at every start of the server (the last ten are kept). RESTORE brings one back at the next start; what was handed in since then comes back too."
                + (pending.Length > 0 ? "\nOrdered for the next start: " + pending + ". Restart the server." : "");
            foreach (var entry in reply["Backups"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
            {
                var name = (string)entry["Name"];
                var line = MessagesPanel.Node(holder, "backup " + name);
                MessagesPanel.Horizontal(line, 14f);
                var label = MessagesPanel.Text(line, name.Replace('_', ' ') + "   " + (int)entry["Items"] + " items in the stash", 19f, MessagesPanel.Ink, false);
                label.enableWordWrapping = false;
                MessagesPanel.Fixed(label.gameObject, 620f);
                if (name == pending)
                {
                    MessagesPanel.Button(line, "CANCEL", () => { _armedRestore = null; SendOrder(""); }, true, 200f, true);
                    continue;
                }

                var armed = _armedRestore == name;
                MessagesPanel.Button(line, armed ? "SURE?" : "RESTORE", () =>
                {
                    if (_armedRestore != name)
                    {
                        _armedRestore = name;
                        FillList();
                        return;
                    }

                    _armedRestore = null;
                    SendOrder(name);
                }, true, 200f, armed);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: backups: " + e.Message);
            if (info != null)
            {
                info.text = "Could not read the backups: " + e.Message;
            }
        }
    }

    private static async void SendOrder(string name)
    {
        try
        {
            await SPTushonka.Common.Http.RequestHandler.PostJsonAsync("/pro/backups/restore", Newtonsoft.Json.JsonConvert.SerializeObject(new { Name = name }));
            NotificationGate.Message(name.Length == 0 ? "The restore is cancelled." : "Restart the server to restore the backup.");
            Plugin.Log("TEST mod settings: backup '" + name + "' ordered - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: the restore could not be ordered: " + e.Message);
        }

        if (_canvas != null && _section == "Z Debug")
        {
            FillList();
        }
    }

    // one setting: its name, the control, a reset to the default; below it the description
    private static void Row(ConfigEntryBase entry)
    {
        var box = MessagesPanel.Node(_list, "setting " + entry.Definition.Key);
        MessagesPanel.Vertical(box, 2f, new RectOffset(0, 0, 4, 10));
        var line = MessagesPanel.Node(box, "line");
        MessagesPanel.Horizontal(line, 14f);
        var name = MessagesPanel.Text(line, entry.Definition.Key, 20f, MessagesPanel.Ink, true);
        name.enableWordWrapping = false;
        MessagesPanel.Fixed(name.gameObject, 430f);

        try
        {
            if (IsForced(entry))
            {
                MessagesPanel.Text(line, entry.GetSerializedValue() + "  (set by the host)", 18f, MessagesPanel.Dim, false);
            }
            else
            {
                Control(line, entry);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Mod settings: " + entry.Definition.Key + ": " + e.Message);
        }

        var changed = !Equals(entry.BoxedValue, entry.DefaultValue) && !IsForced(entry);
        MessagesPanel.Button(line, "RESET", () =>
        {
            entry.BoxedValue = entry.DefaultValue;
            FillList();
        }, changed, 110f, false);

        var description = entry.Description?.Description;
        if (!string.IsNullOrEmpty(description))
        {
            var text = MessagesPanel.Text(box, description, 15f, MessagesPanel.Dim, false);
            text.alignment = TextAlignmentOptions.TopLeft;
        }

        var rule = MessagesPanel.Node(box, "rule");
        rule.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 18);
        var element = rule.gameObject.AddComponent<LayoutElement>();
        element.preferredHeight = element.minHeight = 1f;
    }

    private static void Control(RectTransform line, ConfigEntryBase entry)
    {
        var type = entry.SettingType;
        if (type == typeof(bool))
        {
            var on = (bool)entry.BoxedValue;
            MessagesPanel.Button(line, on ? "ON" : "OFF", () =>
            {
                entry.BoxedValue = !(bool)entry.BoxedValue;
                FillList();
            }, true, 150f, on);
        }
        else if (type == typeof(int) || type == typeof(float) || type == typeof(double))
        {
            Number(line, entry);
        }
        else if (type == typeof(KeyCode) || type == typeof(KeyboardShortcut))
        {
            var label = type == typeof(KeyCode) ? entry.BoxedValue.ToString() : ((KeyboardShortcut)entry.BoxedValue).ToString();
            MessagesPanel.Button(line, label, () =>
            {
                _capture = entry;
                FillList();
            }, true, 300f, false, null, entry == _capture ? (Color?)MessagesPanel.Gold : null);
            if (_capture == entry)
            {
                var hint = MessagesPanel.Text(line, "PRESS A KEY  (DELETE = NONE, ESC = CANCEL)", 16f, MessagesPanel.Gold, true);
                hint.enableWordWrapping = false;
            }
        }
        else if (type.IsEnum)
        {
            Cycle(line, entry, Enum.GetValues(type).Cast<object>().ToArray());
        }
        else if (type == typeof(string))
        {
            var values = AcceptedList(entry);
            if (values != null)
            {
                Cycle(line, entry, values);
            }
            else
            {
                TextBox(line, entry);
            }
        }
        else
        {
            MessagesPanel.Text(line, entry.GetSerializedValue(), 18f, MessagesPanel.Dim, false);
        }
    }

    private static object[] AcceptedList(ConfigEntryBase entry)
    {
        var accepted = entry.Description?.AcceptableValues;
        var property = accepted?.GetType().GetProperty("AcceptableValues");
        return (property?.GetValue(accepted) as Array)?.Cast<object>().ToArray();
    }

    private static void Cycle(RectTransform line, ConfigEntryBase entry, object[] values)
    {
        var index = Array.IndexOf(values, entry.BoxedValue);
        MessagesPanel.Button(line, entry.BoxedValue?.ToString() ?? "", () =>
        {
            entry.BoxedValue = values[(Math.Max(index, -1) + 1) % values.Length];
            FillList();
        }, values.Length > 1, 300f, false);
    }

    private static void TextBox(RectTransform line, ConfigEntryBase entry)
    {
        var holder = MessagesPanel.Node(line, "text box");
        var back = holder.gameObject.AddComponent<Image>();
        back.color = new Color32(231, 229, 212, 28);
        var element = holder.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = element.minWidth = 420f;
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
        var input = holder.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = viewport;
        input.textComponent = text;
        input.targetGraphic = back;
        input.lineType = TMP_InputField.LineType.SingleLine;
        input.onFocusSelectAll = false;
        input.text = (string)entry.BoxedValue ?? "";
        input.onEndEdit.AddListener(value =>
        {
            entry.BoxedValue = value ?? "";
            FillList();
        });
    }

    private static bool Range(ConfigEntryBase entry, out double min, out double max)
    {
        min = max = 0d;
        var accepted = entry.Description?.AcceptableValues;
        if (accepted == null)
        {
            return false;
        }

        var low = accepted.GetType().GetProperty("MinValue")?.GetValue(accepted);
        var high = accepted.GetType().GetProperty("MaxValue")?.GetValue(accepted);
        if (low == null || high == null)
        {
            return false;
        }

        min = Convert.ToDouble(low);
        max = Convert.ToDouble(high);
        return max > min;
    }

    private static string Show(object value)
    {
        return value is float f ? f.ToString("0.###") : value is double d ? d.ToString("0.###") : value.ToString();
    }

    private static void SetNumber(ConfigEntryBase entry, double value)
    {
        if (entry.SettingType == typeof(int))
        {
            entry.BoxedValue = (int)Math.Round(value);
        }
        else if (entry.SettingType == typeof(float))
        {
            entry.BoxedValue = (float)Math.Round(value, 3);
        }
        else
        {
            entry.BoxedValue = Math.Round(value, 3);
        }
    }

    private static void Number(RectTransform line, ConfigEntryBase entry)
    {
        var whole = entry.SettingType == typeof(int);
        var current = Convert.ToDouble(entry.BoxedValue);
        if (Range(entry, out var min, out var max))
        {
            // a decimal setting with a wide range moves in whole steps (author 2026-11-27); a narrow one (a factor 0 to 5) keeps its fine steps
            whole = whole || max - min > 10d;
            var shown = MessagesPanel.Text(line, Show(entry.BoxedValue), 20f, MessagesPanel.Gold, true);
            shown.enableWordWrapping = false;
            shown.alignment = TextAlignmentOptions.MidlineRight;
            MessagesPanel.Fixed(shown.gameObject, 110f);
            Slider(line, min, max, whole, current, value =>
            {
                SetNumber(entry, value);
                shown.text = Show(entry.BoxedValue);
            });
            return;
        }

        // no range given: steps by the size of the number (a price of 100000 moves by 10000 and 1000)
        var magnitude = current == 0d ? 10d : Math.Pow(10d, Math.Floor(Math.Log10(Math.Abs(current))));
        var big = Math.Max(magnitude, whole ? 10d : 1d);
        var small = Math.Max(big / 10d, whole ? 1d : 0.1d);
        Action<double> step = delta =>
        {
            SetNumber(entry, current + delta);
            FillList();
        };
        MessagesPanel.Button(line, "-" + Show(big), () => step(-big), true, 90f, false);
        MessagesPanel.Button(line, "-" + Show(small), () => step(-small), true, 80f, false);
        var value2 = MessagesPanel.Text(line, Show(entry.BoxedValue), 20f, MessagesPanel.Gold, true);
        value2.enableWordWrapping = false;
        value2.alignment = TextAlignmentOptions.Center;
        MessagesPanel.Fixed(value2.gameObject, 120f);
        MessagesPanel.Button(line, "+" + Show(small), () => step(small), true, 80f, false);
        MessagesPanel.Button(line, "+" + Show(big), () => step(big), true, 90f, false);
    }

    private static void Slider(RectTransform line, double min, double max, bool whole, double value, Action<double> changed)
    {
        var holder = MessagesPanel.Node(line, "slider");
        var element = holder.gameObject.AddComponent<LayoutElement>();
        element.preferredWidth = element.minWidth = 420f;
        element.preferredHeight = element.minHeight = 34f;
        element.flexibleWidth = 0f;
        holder.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.01f); // the whole height takes the click
        var track = MessagesPanel.Node(holder, "track");
        track.anchorMin = new Vector2(0f, 0.5f);
        track.anchorMax = new Vector2(1f, 0.5f);
        track.offsetMin = new Vector2(0f, -4f);
        track.offsetMax = new Vector2(0f, 4f);
        var trackImage = track.gameObject.AddComponent<Image>();
        trackImage.color = new Color32(231, 229, 212, 40);
        var fillArea = MessagesPanel.Node(holder, "fill area");
        fillArea.anchorMin = new Vector2(0f, 0.5f);
        fillArea.anchorMax = new Vector2(1f, 0.5f);
        fillArea.offsetMin = new Vector2(0f, -4f);
        fillArea.offsetMax = new Vector2(0f, 4f);
        var fill = MessagesPanel.Node(fillArea, "fill");
        fill.anchorMin = Vector2.zero;
        fill.anchorMax = Vector2.one;
        fill.offsetMin = fill.offsetMax = Vector2.zero;
        var fillImage = fill.gameObject.AddComponent<Image>();
        fillImage.color = new Color32(197, 160, 72, 200);
        fillImage.raycastTarget = false;
        var handleArea = MessagesPanel.Node(holder, "handle area");
        MessagesPanel.Stretch(handleArea);
        handleArea.offsetMin = new Vector2(10f, 0f);
        handleArea.offsetMax = new Vector2(-10f, 0f);
        var handle = MessagesPanel.Node(handleArea, "handle");
        handle.anchorMin = new Vector2(0f, 0f);
        handle.anchorMax = new Vector2(0f, 1f);
        handle.sizeDelta = new Vector2(20f, 0f);
        var handleImage = handle.gameObject.AddComponent<Image>();
        handleImage.color = MessagesPanel.Ink;
        var slider = holder.gameObject.AddComponent<UnityEngine.UI.Slider>();
        slider.fillRect = fill;
        slider.handleRect = handle;
        slider.targetGraphic = handleImage;
        slider.direction = UnityEngine.UI.Slider.Direction.LeftToRight;
        slider.minValue = (float)min;
        slider.maxValue = (float)max;
        slider.wholeNumbers = whole;
        slider.SetValueWithoutNotify((float)Math.Min(max, Math.Max(min, value)));
        slider.onValueChanged.AddListener(v => changed(v));
    }

    // a key for a setting: the next key pressed (a shortcut: the keys held with it)
    private static readonly KeyCode[] Modifiers = { KeyCode.LeftControl, KeyCode.RightControl, KeyCode.LeftShift, KeyCode.RightShift, KeyCode.LeftAlt, KeyCode.RightAlt };

    private static void Capture()
    {
        var entry = _capture;
        if (Input.GetKeyDown(KeyCode.Escape))
        {
            _capture = null;
            MessagesPanel.EscapeFrame = Time.frameCount;
            FillList();
            return;
        }

        foreach (KeyCode key in Enum.GetValues(typeof(KeyCode)))
        {
            if (key >= KeyCode.Mouse0 && key <= KeyCode.Mouse6 || key == KeyCode.None || !Input.GetKeyDown(key))
            {
                continue;
            }

            if (entry.SettingType == typeof(KeyCode))
            {
                entry.BoxedValue = key == KeyCode.Delete ? KeyCode.None : key;
            }
            else
            {
                if (Modifiers.Contains(key))
                {
                    continue; // wait for the key itself
                }

                entry.BoxedValue = key == KeyCode.Delete ? KeyboardShortcut.Empty : new KeyboardShortcut(key, Modifiers.Where(Input.GetKey).ToArray());
            }

            _capture = null;
            FillList();
            return;
        }
    }
}
