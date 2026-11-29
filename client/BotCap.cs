using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using Comfort.Common;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// Automatic bot cap (author 2026-11-29): the most bots alive on a map that the frame rate allows. The frame rate below the target minus 10 percent for 3 seconds: the cap goes down by 1; at the target for some minutes with the cap used up: up by 1. It needs ABPS (places the bots, sets the cap at the raid
/// start) and ORBIT (lets far bots sleep). The cap of the game (BotSpawner.MaxBots) is read at every spawn, so it can be changed in the running raid. Every change is also written into the setting
/// Half of the cap is for scavs, the rest (the odd one too) for PMCs (author 2026-11-29): the soft cap of ABPS is set while the raid runs, its settings file keeps its value.
/// 'Max Bots - map' of ABPS (author 2026-11-29), so it counts directly at the next raid. Raising it only counts at the next spawn, lowering it removes nobody.
/// </summary>
internal static class BotCap
{
    private const string Abps = "com.acidphantasm.botplacementsystem";
    private const string Orbit = "com.chazut.orbit";
    private const float Warmup = 180f;      // the first minutes of a raid load and spawn: not measured
    private const float Quiet = 60f;        // after a change: a lower cap removes nobody, so give it time before the next step

    private static BotsController _bots;
    private static string _map;
    private static int _cap;                 // 0 = not set by us yet
    private static float _startAt;
    private static float _sampled;
    private static int _peak;
    private static float _binTime, _below, _quietUntil;
    private static int _binFrames;
    private static readonly List<float> Frames = new List<float>(40000);
    private static bool? _installed;
    private static float _shareAt;
    private static float _tellAt;
    private static string _told;
    private static bool _telling;
    private const int StartCap = 10; // 5 scavs and 5 PMCs until the tracking says otherwise (author 2026-11-29)
    private static readonly string[] Maps = { "bigmap", "factory4_day", "factory4_night", "interchange", "laboratory", "lighthouse", "rezervbase", "shoreline", "tarkovstreets", "woods", "sandbox", "sandbox_high" };
    private static string _location;

    private static string FilePath => Path.Combine(global::BepInEx.Paths.ConfigPath, "FireWorx-PRO.botcap.txt");
    private static int? _softBefore;

    private static bool Installed
    {
        get
        {
            if (_installed == null)
            {
                var missing = new[] { Abps, Orbit }.Where(g => !Chainloader.PluginInfos.ContainsKey(g)).ToList();
                _installed = missing.Count == 0;
                Plugin.Log(missing.Count == 0 ? "TEST bots: ABPS and ORBIT are installed - ok." : "Bot cap: off, not installed: " + string.Join(", ", missing) + ".");
            }

            return _installed.Value;
        }
    }

    private static bool On => Plugin.AutoBotCap && Installed;

    /// <summary>The raid has set its cap (ABPS has changed it before us): remember the controller and put in the value kept for the map.</summary>
    internal static void RaidSettings(BotsController bots)
    {
        RestoreSoftCap();
        _bots = bots;
        _map = null;
        _cap = 0;
        Restart(Warmup);
    }

    private static void Restart(float wait)
    {
        _startAt = Time.unscaledTime + wait;
        _sampled = 0f;
        _peak = 0;
        Frames.Clear();
        ResetBin();
    }

    private static void ResetBin()
    {
        _binTime = 0f;
        _binFrames = 0;
        _below = 0f;
    }

    internal static void Tick()
    {
        TellServer();
        if (_bots == null)
        {
            return;
        }

        if (!Plugin.IsInRaid())
        {
            if (_map != null)
            {
                RestoreSoftCap();
                _bots = null; // the raid is over
            }

            return;
        }

        if (!On || _bots.BotSpawner == null)
        {
            RestoreSoftCap();
            return;
        }

        try
        {
            if (_map == null)
            {
                Start();
                return;
            }

            if (_bots.BotSpawner.MaxBots != _cap)
            {
                Apply(_cap);
            }

            if (Time.unscaledTime >= _shareAt)
            {
                _shareAt = Time.unscaledTime + 5f;
                HoldScavShare();
            }

            // only while playing: not in a menu or the inventory, not in another window
            if (Time.unscaledTime < _startAt || !Application.isFocused || Cursor.lockState != CursorLockMode.Locked)
            {
                ResetBin();
                return;
            }

            var dt = Time.unscaledDeltaTime;
            if (dt <= 0f || dt > 0.25f)
            {
                return; // a single hitch says nothing about the bots
            }

            Frames.Add(dt);
            _sampled += dt;
            if (Time.frameCount % 120 == 0)
            {
                _peak = Mathf.Max(_peak, _bots.BotSpawner.AllBotsWithLoaded);
            }

            // the frame rate second by second: below the floor long enough = one bot less
            _binTime += dt;
            _binFrames++;
            if (_binTime >= 1f)
            {
                var fps = _binFrames / _binTime;
                _below = fps < Floor(out _) ? _below + _binTime : 0f;
                _binTime = 0f;
                _binFrames = 0;
                if (_below >= Plugin.BotDropSeconds && Time.unscaledTime >= _quietUntil)
                {
                    Change(-1, "below " + Floor(out _).ToString("0") + " fps for " + _below.ToString("0") + " s (now " + fps.ToString("0") + ")");
                    return;
                }
            }

            if (_sampled >= Plugin.BotCheckMinutes * 60f)
            {
                Decide();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Bot cap: " + e.Message);
            _bots = null;
        }
    }

    private static void Start()
    {
        var map = FastTravel.CurrentMap();
        if (string.IsNullOrEmpty(map))
        {
            return;
        }

        _location = Singleton<GameWorld>.Instance?.LocationId?.ToLowerInvariant() ?? "";
        // the Labyrinth has neither scavs nor PMCs, only its own bots (author 2026-11-29): it is left as the game and ABPS have it
        if (!Maps.Contains(_location))
        {
            Plugin.Log("TEST bots: " + map + " is left alone (no scavs and no PMCs there) - ok.");
            _bots = null;
            return;
        }

        _map = map;
        var game = _bots.BotSpawner.MaxBots; // what ABPS has set for this raid: ours counts
        Apply(Clamp(_location, Load().TryGetValue(_location, out var kept) ? kept : StartCap));
        WriteAbps(_cap);
        Plugin.Log("TEST bots: " + map + " starts with a cap of " + _cap + " (the raid had " + game + "), target " + Plugin.BotTargetFps + " fps - ok.");
    }

    /// <summary>Writes the cap into the setting of ABPS for the map (its range is 1 to 50), so the next raid starts with it.</summary>
    private static void WriteAbps(int cap)
    {
        var location = Singleton<GameWorld>.Instance?.LocationId?.ToLowerInvariant();
        var name = location switch
        {
            "bigmap" => "Customs",
            "factory4_day" or "factory4_night" => "Factory",
            "interchange" => "Interchange",
            "laboratory" => "Labs",
            "lighthouse" => "Lighthouse",
            "rezervbase" => "Reserve",
            "sandbox" or "sandbox_high" => "Ground Zero",
            "shoreline" => "Shoreline",
            "tarkovstreets" => "Streets",
            "woods" => "Woods",
            "labyrinth" => "Labyrinth",
            _ => null,
        };

        var config = Chainloader.PluginInfos[Abps].Instance?.Config;
        var key = name == null || config == null ? null : config.Keys.FirstOrDefault(k => k.Key == "Max Bots - " + name);
        if (key == null)
        {
            Plugin.Log("Bot cap: no ABPS setting for the map " + location + ", the cap counts for this raid only.");
            return;
        }

        config[key].BoxedValue = Mathf.Clamp(cap, 1, 50);
        Plugin.Log("TEST bots: ABPS '" + key.Key + "' set to " + config[key].BoxedValue + " - ok.");
    }
    private static bool IsPmc(Player p) => p.Profile?.Info != null && p.Profile.Info.Side != EPlayerSide.Savage;

    private static bool IsScav(Player p)
    {
        var role = p.Profile?.Info?.Settings?.Role;
        return !IsPmc(p) && (role == WildSpawnType.assault || role == WildSpawnType.marksman || role == WildSpawnType.cursedAssault);
    }

    private static System.Reflection.FieldInfo SoftCapField => Chainloader.PluginInfos[Abps].Instance?.GetType().GetField("SoftCap", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

    /// <summary>
    /// ABPS lets further scavs spawn only while all bots together are below 'cap - soft cap'. The soft cap is set so that this limit is everybody who is not a scav plus half of the cap:
    /// scavs come up to half, the rest stays free for the PMCs.
    /// </summary>
    private static void HoldScavShare()
    {
        var field = SoftCapField;
        var ai = Singleton<GameWorld>.Instance?.AllAlivePlayersList?.Where(p => p != null && p.IsAI).ToList();
        if (field == null || ai == null)
        {
            return;
        }

        _softBefore ??= (int)field.GetValue(null);
        var others = Mathf.Max(0, _bots.BotSpawner.AllBotsWithLoaded - ai.Count(IsScav));
        var soft = Mathf.Max(0, _cap - (others + _cap / 2));
        if ((int)field.GetValue(null) != soft)
        {
            field.SetValue(null, soft);
        }
    }

    private static void RestoreSoftCap()
    {
        if (_softBefore.HasValue)
        {
            SoftCapField?.SetValue(null, _softBefore.Value);
            _softBefore = null;
        }
    }

    private static Dictionary<string, int> Load()
    {
        var caps = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        if (File.Exists(FilePath))
        {
            foreach (var parts in File.ReadAllLines(FilePath).Select(l => l.Split('=')))
            {
                if (parts.Length == 2 && int.TryParse(parts[1], out var cap))
                {
                    caps[parts[0]] = cap;
                }
            }
        }

        return caps;
    }

    private static void Save(string location, int cap)
    {
        var caps = Load();
        caps[location] = cap;
        File.WriteAllLines(FilePath, caps.Select(c => c.Key + "=" + c.Value));
    }

    /// <summary>The server sets the starting scavs and PMCs of each map from the caps: told when the setting or a cap changes.</summary>
    private static async void TellServer()
    {
        if (_telling || Time.unscaledTime < _tellAt)
        {
            return;
        }

        _tellAt = Time.unscaledTime + 10f;
        try
        {
            var on = On;
            var kept = Load();
            var caps = on ? Maps.ToDictionary(m => m, m => Clamp(m, kept.TryGetValue(m, out var c) ? c : StartCap)) : new Dictionary<string, int>();
            var body = Newtonsoft.Json.JsonConvert.SerializeObject(new { On = on, Caps = caps });
            if (body == _told || (!on && _told == null))
            {
                return;
            }

            _telling = true;
            var reply = Newtonsoft.Json.Linq.JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/botcap", body));
            if ((bool?)reply["Ok"] ?? false)
            {
                _told = body;
                Plugin.Log("TEST bots: the server has the starting bots of " + caps.Count + " map(s) - ok.");
            }
            else
            {
                Plugin.LogError("Bot cap: the server could not set the starting bots: " + reply["Error"]);
                _tellAt = Time.unscaledTime + 120f;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Bot cap: could not tell the server: " + e.Message);
            _tellAt = Time.unscaledTime + 120f;
        }
        finally
        {
            _telling = false;
        }
    }

    private const int FactoryMaximum = 12; // a small map (author 2026-11-29)

    private static int Clamp(string location, int cap)
    {
        var max = Mathf.Max(Plugin.BotCapMinimum, Plugin.BotCapMaximum);
        if (location != null && location.StartsWith("factory4", StringComparison.Ordinal))
        {
            max = Mathf.Min(max, FactoryMaximum);
        }

        return Mathf.Clamp(cap, Mathf.Min(Plugin.BotCapMinimum, max), max);
    }

    private static void Apply(int cap)
    {
        _cap = cap;
        _bots._maxCount = cap;
        _bots.BotSpawner.SetMaxBots(cap);
        _bots.ZonesLeaveController?.SetMaxBots(cap);
    }

    /// <summary>The frame rate below which a bot goes: the target minus the reserve. A frame limit or VSync below the target counts as the target.</summary>
    private static float Floor(out float target)
    {
        var limit = QualitySettings.vSyncCount > 0 ? Screen.currentResolution.refreshRate / QualitySettings.vSyncCount : Application.targetFrameRate;
        target = limit > 0 && limit < Plugin.BotTargetFps ? limit : Plugin.BotTargetFps;
        return target * (1f - Plugin.BotDropPercent / 100f);
    }

    /// <summary>The end of a measuring window: the target held and the cap used up = one bot more.</summary>
    private static void Decide()
    {
        Floor(out var target);
        var median = Median();
        _peak = Mathf.Max(_peak, _bots.BotSpawner.AllBotsWithLoaded);
        var up = median >= target * 0.98f && _peak >= _cap - 1; // 0.98: a frame limit at the target never reads quite as high
        Change(up ? 1 : 0, "window of " + Plugin.BotCheckMinutes + " min, target " + target.ToString("0") + " fps");
    }

    private static float Median()
    {
        if (Frames.Count == 0)
        {
            return 0f;
        }

        var sorted = Frames.OrderBy(f => f).ToList();
        return 1f / sorted[sorted.Count / 2];
    }

    /// <summary>Moves the cap by the step, keeps it for the map, writes the line of the measurement and starts the next window.</summary>
    private static void Change(int step, string why)
    {
        var median = Median();
        var sorted = Frames.OrderBy(f => f).ToList();
        var low = sorted.Count == 0 ? 0f : 1f / sorted[(int)((sorted.Count - 1) * 0.99f)];
        var alive = _bots.BotSpawner.AllBotsWithLoaded;
        _peak = Mathf.Max(_peak, alive);
        var ai = Singleton<GameWorld>.Instance?.AllAlivePlayersList?.Where(p => p != null && p.IsAI).ToList() ?? new List<Player>();
        var awake = ai.Count(p => p.gameObject.activeSelf);
        var scavs = ai.Count(IsScav);
        var pmcs = ai.Count(IsPmc);

        var before = _cap;
        if (step != 0)
        {
            // down: below what is alive now, else a lower cap changes nothing (author 2026-11-29)
            Apply(Clamp(_location, step < 0 ? Mathf.Min(_cap, alive) + step : _cap + step));
            _quietUntil = Time.unscaledTime + Quiet;
        }

        if (_cap != before)
        {
            WriteAbps(_cap);
            Save(_location, _cap);
            NotificationGate.Message("Bot cap " + (_cap > before ? "up" : "down") + ": " + before + " -> " + _cap + " (" + median.ToString("0") + " fps)");
        }

        Plugin.Log("TEST bots: " + _map + " " + why + "; median " + median.ToString("0") + " fps (1% low " + low.ToString("0") + "); bots " + alive + " (peak " + _peak + "), alive " + ai.Count
                   + ", awake " + awake + ", asleep " + (ai.Count - awake) + ", scavs " + scavs + ", pmcs " + pmcs + ", bosses and others " + (ai.Count - scavs - pmcs) + "; cap " + before + " -> " + _cap + " - ok.");
        Restart(0f);
    }
}

internal class BotCapSettingsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotsController), nameof(BotsController.SetSettings));

    [PatchPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(BotsController __instance) => BotCap.RaidSettings(__instance);
}
