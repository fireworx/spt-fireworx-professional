using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using BepInEx.Bootstrap;
using Comfort.Common;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// Automatic bot cap (author 2026-11-29): the most bots alive on a map that the frame rate allows. The frame rate below the target minus 10 percent for 3 seconds: the cap goes down by 1; at the target for some minutes with the cap used up: up by 1. It needs ABPS (places the bots, sets the cap at the raid
/// start) (ORBIT, which lets far bots sleep, helps but is not needed since 2026-12-05). The cap of the game (BotSpawner.MaxBots) is read at every spawn, so it can be changed in the running raid. Every change is also written into the setting
/// Half of the cap is for scavs, the rest (the odd one too) for PMCs (author 2026-11-29): the soft cap of ABPS is set while the raid runs, its settings file keeps its value.
/// 'Max Bots - map' of ABPS (author 2026-11-29), so it counts directly at the next raid. Raising it only counts at the next spawn, lowering it removes nobody.
/// Day and night cycle (author 2026-11-30): the cap of the moment follows the clock of the game, the full maximum at 12:00, nothing new at 0:00 (only a few so the map is not empty); it works without
/// the bot mods too (then the maximum is what the game set). Bosses are not held back. Not on Factory, Labs and the Labyrinth.
/// </summary>
internal static class BotCap
{
    private const string Abps = "com.acidphantasm.botplacementsystem";
    private const float Warmup = 180f;      // the first minutes of a raid load and spawn: not measured
    private const float Quiet = 60f;        // after a change: a lower cap removes nobody, so give it time before the next step

    private static BotsController _bots;
    private static string _map;
    private static int _cap;                 // 0 = not set by us yet; what counts now (the maximum, lowered by the cycle)
    private static int _max;                 // the daytime maximum: of the automatic cap, else of the game
    private static int _gameMax;             // what the game (and ABPS) had set for this raid
    private static float _cycleAt;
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
                var missing = new[] { Abps }.Where(g => !Chainloader.PluginInfos.ContainsKey(g)).ToList();
                _installed = missing.Count == 0;
                Plugin.Log(missing.Count == 0 ? "TEST bots: ABPS is installed - ok." : "Bot cap: off, not installed: " + string.Join(", ", missing) + ".");
            }

            return _installed.Value;
        }
    }

    // SPT 5.0: ABPS does not exist there, the automatic cap works on the cap of the game alone (only the scav share needs ABPS)
    private static bool On => Plugin.AutoBotCap;

    private static bool CycleMap(string location) => Maps.Contains(location) && location != "laboratory" && !location.StartsWith("factory4", StringComparison.Ordinal);

    private static bool Cycle => Plugin.BotDayNightCycle && _location != null && CycleMap(_location);

    /// <summary>The cycle holds the bots below the maximum right now.</summary>
    internal static bool Reducing => _bots != null && _cap > 0 && _cap < _max;

    private static float Hour()
    {
        var clock = Singleton<GameWorld>.Instance?.GameDateTime;
        return clock == null ? 12f : (float)clock.Calculate().TimeOfDay.TotalHours;
    }

    // 0:00 = 0, 12:00 = 1, straight up and down; never 0 as a cap, the game would take that as no limit
    private static int Effective()
    {
        if (!Cycle)
        {
            return _max;
        }

        var share = 1f - Mathf.Abs(Hour() - 12f) / 12f;
        return Mathf.Max(1, Mathf.Max(Mathf.Min(Plugin.BotNightMinimum, _max), Mathf.RoundToInt(_max * share)));
    }

    /// <summary>The raid has set its cap (ABPS has changed it before us): remember the controller and put in the value kept for the map.</summary>
    internal static void RaidSettings(BotsController bots)
    {
        RestoreSoftCap();
        _bots = bots;
        _map = null;
        _cap = 0;
        _max = 0;
        _location = null;
        _gameMax = 0;
        _startTried = false;
        BossesTold.Clear();
        Restart(Warmup);
    }

    private static bool _startTried;
    internal static readonly HashSet<WildSpawnType> BossesTold = new HashSet<WildSpawnType>();

    /// <summary>Before the game measures a spawn against its cap (the first time long before the raid counts as running).</summary>
    internal static void BeforeSpawnCheck(BotSpawner spawner)
    {
        if (_bots == null || spawner == null || !Il2.Same(_bots.BotSpawner, spawner) || _map != null)
        {
            return;
        }

        if (!_startTried)
        {
            AtStart();
        }
        else if (_cap > 0 && spawner.MaxBots != _cap)
        {
            Set(_cap); // set again by the game meanwhile
        }
    }

    // the cycle counts from the first spawns on: the starting bots of a night raid are held back too (the rest follows once the raid runs, see Start)
    private static void AtStart()
    {
        try
        {
            var location = Singleton<GameWorld>.Instance?.LocationId?.ToLowerInvariant();
            if (location == null || _bots.BotSpawner.MaxBots <= 0 || Singleton<GameWorld>.Instance.GameDateTime == null)
            {
                return; // too early, the next spawn check asks again
            }

            _startTried = true;
            if (!Plugin.BotDayNightCycle || !CycleMap(location))
            {
                Plugin.Log("TEST bot cycle: not on at the start (" + location + ") - ok.");
                return;
            }

            _location = location;
            _gameMax = _bots.BotSpawner.MaxBots;
            _max = On ? Clamp(location, Load().TryGetValue(location, out var kept) ? kept : StartCap) : _gameMax;
            if (_max > 0)
            {
                Set(Effective());
                Plugin.Log("TEST bot cycle: at the start " + Hour().ToString("0.0") + " h, cap " + _cap + " of " + _max + " - ok.");
            }
        }
        catch (Exception e)
        {
            _startTried = true;
            Plugin.LogError("Bot cycle at the start: " + e.Message);
        }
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

        if (_bots.BotSpawner == null)
        {
            return;
        }

        if (!On && !Plugin.BotDayNightCycle)
        {
            RestoreSoftCap();
            if (_map != null && _gameMax > 0)
            {
                Set(_gameMax); // switched off in the raid: the game's own again
                _map = null;
            }

            return;
        }

        try
        {
            if (_map == null)
            {
                Start();
                return;
            }

            if (Time.unscaledTime >= _cycleAt)
            {
                _cycleAt = Time.unscaledTime + 10f;
                Follow();
            }

            if (_bots.BotSpawner.MaxBots != _cap)
            {
                Set(_cap);
            }

            if (Installed && Time.unscaledTime >= _shareAt)
            {
                _shareAt = Time.unscaledTime + 5f;
                HoldScavShare();
            }

            if (!On)
            {
                return; // only the cycle: nothing is measured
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
        if (_gameMax <= 0)
        {
            _gameMax = _bots.BotSpawner.MaxBots; // what the game (and ABPS) has set for this raid
        }

        _cap = 0;
        _max = On ? Clamp(_location, Load().TryGetValue(_location, out var kept) ? kept : StartCap) : _gameMax;
        if (_max <= 0)
        {
            Plugin.Log("TEST bots: " + map + " has no bot cap of its own, left alone - ok.");
            _bots = null;
            return;
        }

        Follow();
        if (On)
        {
            WriteAbps(_max);
        }

        Plugin.Log("TEST bots: " + map + " starts with a cap of " + _cap + " of " + _max + " (the raid had " + _gameMax + "), day and night cycle " + (Cycle ? "on" : "off") + ", automatic " + (On ? "on, target " + Plugin.BotTargetFps + " fps" : "off") + " - ok.");
    }

    /// <summary>The cap of the moment from the maximum and the clock.</summary>
    private static void Follow()
    {
        var now = Effective();
        if (now == _cap)
        {
            return;
        }

        var before = _cap;
        Set(now);
        if (Cycle && before > 0)
        {
            Plugin.Log("TEST bot cycle: " + Hour().ToString("0.0") + " h, cap " + before + " -> " + now + " of " + _max + " - ok.");
        }
    }

    /// <summary>Writes the cap into the setting of ABPS for the map (its range is 1 to 50), so the next raid starts with it.</summary>
    private static void WriteAbps(int cap)
    {
        if (!Installed)
        {
            return; // without ABPS the cap counts for this raid only (BotSpawner.MaxBots), there is no setting file to keep it in
        }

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

        var config = (Chainloader.PluginInfos[Abps].Instance as BepInEx.Unity.IL2CPP.BasePlugin)?.Config;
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

    private static System.Reflection.FieldInfo SoftCapField => !Chainloader.PluginInfos.TryGetValue(Abps, out var abps) ? null : abps.Instance?.GetType().GetField("SoftCap", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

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
        if (!Installed)
        {
            return; // the server writes the starting bots into the settings of ABPS: without that mod there is nothing to tell
        }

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
            var reply = await ProServer.Ask("/pro/botcap", body);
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

    private static void Set(int cap)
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
        var up = median >= target * 0.98f && _peak >= _max - 1; // against the maximum, so at night (cycle) it never goes up; 0.98: a frame limit at the target never reads quite as high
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

        var before = _max;
        if (step != 0)
        {
            // down: below what is alive now, else a lower cap changes nothing (author 2026-11-29); while the cycle holds the bots back the alive ones say nothing about the maximum
            _max = Clamp(_location, step < 0 && _cap >= _max ? Mathf.Min(_max, alive) + step : _max + step);
            Follow();
            _quietUntil = Time.unscaledTime + Quiet;
        }

        if (_max != before)
        {
            WriteAbps(_max);
            Save(_location, _max);
            NotificationGate.Message("Bot cap " + (_max > before ? "up" : "down") + ": " + before + " -> " + _max + " (" + median.ToString("0") + " fps)");
        }

        Plugin.Log("TEST bots: " + _map + " " + why + "; median " + median.ToString("0") + " fps (1% low " + low.ToString("0") + "); bots " + alive + " (peak " + _peak + "), alive " + ai.Count
                   + ", awake " + awake + ", asleep " + (ai.Count - awake) + ", scavs " + scavs + ", pmcs " + pmcs + ", bosses and others " + (ai.Count - scavs - pmcs) + "; maximum " + before + " -> " + _max + ", now " + _cap + " - ok.");
        Restart(0f);
    }
}

/// <summary>While the cycle holds the bots back, a boss still comes: its wave is not measured against the cap. PMCs and scavs are (SPT spawns PMCs as boss waves).</summary>
internal class BotBossNightPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotBossSpawn), "Spawn");

    [PatchPrefix]
    private static void Prefix(BotBossSpawn __instance, BossLocationSpawn wave)
    {
        try
        {
            BotCap.BeforeSpawnCheck(__instance._spawner); // SPT 5.0: no field injection (____spawner) on interop types
            if (wave == null || !BotCap.Reducing)
            {
                return;
            }

            var type = wave.BossType;
            if (type == WildSpawnType.pmcUSEC || type == WildSpawnType.pmcBEAR || type == WildSpawnType.assault || type == WildSpawnType.marksman)
            {
                return;
            }

            wave.IgnoreMaxBots = true;
            if (BotCap.BossesTold.Add(type))
            {
                Plugin.Log("TEST bot cycle: boss " + type + " comes although the cap is lowered - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Bot cycle: boss: " + e.Message);
        }
    }
}

internal class BotSpawnCheckPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotSpawner), nameof(BotSpawner.CheckOnMax));

    [PatchPrefix]
    private static void Prefix(BotSpawner __instance) => BotCap.BeforeSpawnCheck(__instance);
}

internal class BotCapSettingsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotsController), nameof(BotsController.SetSettings));

    [PatchPostfix]
    [HarmonyPriority(Priority.Last)]
    private static void Postfix(BotsController __instance) => BotCap.RaidSettings(__instance);
}
