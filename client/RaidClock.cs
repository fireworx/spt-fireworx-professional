using System;
using System.Globalization;
using System.IO;
using System.Reflection;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// Keeps the time of day of the raid: while you are in a raid its hour is noted, and written down when you leave the raid, and the next raid starts at that hour
/// (random time is switched off for it). The hour is kept in BepInEx\config\FireWorx-PRO.raidtime.txt.
/// </summary>
internal static class RaidClock
{
    private static int? _saved;
    public static int SavedMinute;
    private static bool _loaded;
    private static float _next;
    private static bool _hold;

    private static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, "FireWorx-PRO.raidtime.txt");

    public static int? Saved
    {
        get
        {
            if (!_loaded)
            {
                _loaded = true;
                try
                {
                    if (File.Exists(FilePath))
                    {
                        var parts = File.ReadAllText(FilePath).Trim().Split(':');
                        if (int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hour))
                        {
                            _saved = Math.Max(0, Math.Min(23, hour));
                            if (parts.Length > 1 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minute))
                            {
                                SavedMinute = Math.Max(0, Math.Min(59, minute));
                            }
                        }
                    }
                }
                catch (Exception e)
                {
                    Plugin.LogError("Could not read the saved raid time: " + e.Message);
                }
            }

            return _saved;
        }
    }

    /// <summary>The clock of the game that holds it (the running raid): on 5.0 the interop property, before that the private field.</summary>
    internal static GameDateTime FindClock(object game)
    {
        if (game == null)
        {
            return null;
        }

#if SPT5
        // SPT 5.0: fields of game classes are properties of the interop types; the clock of the raid is on the game and on the world
        var local = (game as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<BaseLocalGame<EftGamePlayerOwner>>();
        return local?.GameDateTime ?? Singleton<GameWorld>.Instance?.GameDateTime;
#else
        FieldInfo field = null;
        for (var type = game.GetType(); type != null && field == null; type = type.BaseType)
        {
            field = type.GetField("_gameDateTime", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly);
        }

        return field?.GetValue(game) as GameDateTime;
#endif
    }

    /// <summary>The hour on the clock of the raid that is running, or null.</summary>
    private static DateTime? CurrentTime()
    {
        var clock = FindClock(Singleton<AbstractGame>.Instance);
        var calculated = clock?.Calculate();
        return calculated.HasValue ? new DateTime(calculated.Value.Ticks) : (DateTime?)null;
    }

    /// <summary>Game seconds per real second of the running raid, or null.</summary>
    public static float? Factor()
    {
        var clock = FindClock(Singleton<AbstractGame>.Instance);
        return clock == null ? (float?)null : clock.TimeFactor;
    }

    /// <summary>The time on the clock of the raid that is running, or null.</summary>
    public static DateTime? Now() => CurrentTime();

    /// <summary>The speed of the running raid's clock changes at once (author 2026-12-13: Raid Time Speed changed in a raid did nothing); the time of day stays where it is.</summary>
    public static bool SetSpeed(float speed)
    {
        try
        {
            if (!Plugin.IsInRaid() || Plugin.IsHideout())
            {
                return false;
            }

            var clock = FindClock(Singleton<AbstractGame>.Instance);
            if (clock == null || Math.Abs(clock.TimeFactor - speed) < 0.01f)
            {
                return false;
            }

            var before = clock.TimeFactor;
            clock.Reset(clock.RealDateTime(), clock.Calculate(), speed, true);
            Plugin.Log("TEST raid time speed: changed in the raid, " + before + " -> " + clock.TimeFactor + "x, the clock stays at " + clock.Calculate().ToString("HH:mm") + " - ok.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Raid clock speed: " + (e.InnerException ?? e).Message);
            return false;
        }
    }

    /// <summary>Lets the clock of the running raid jump ahead by this many hours (sleeping). False when there is no clock.</summary>
    public static bool Skip(double hours)
    {
        var clock = FindClock(Singleton<AbstractGame>.Instance);
        if (clock == null)
        {
            return false;
        }

        clock.ResetForce(clock.Calculate().AddHours(hours));
        return true;
    }

    private static int? _pendingHour;
    private static int _pendingMinute;

    private static void Write(int hour, int minute)
    {
        if (hour == Saved && minute == SavedMinute)
        {
            return;
        }

        _saved = hour;
        SavedMinute = minute;
        File.WriteAllText(FilePath, hour.ToString(CultureInfo.InvariantCulture) + ":" + minute.ToString("00", CultureInfo.InvariantCulture));
        Plugin.Log("Raid time " + hour + ":" + minute.ToString("00") + " saved (raid left).");
    }

    /// <summary>
    /// Called every frame: while a raid is running the clock is only noted in memory (every few seconds); it is written to the file
    /// once, when the raid is left (extraction, death, exit).
    /// </summary>
    public static void Tick()
    {
        if (!Plugin.KeepRaidTime)
        {
            return;
        }

        if (!Plugin.IsInRaid())
        {
            if (_pendingHour != null)
            {
                try
                {
                    Write(_pendingHour.Value, _pendingMinute);
                }
                catch (Exception e)
                {
                    Plugin.LogError("Could not save the raid time: " + e.Message);
                }

                _pendingHour = null;
            }

            return;
        }

        if (_hold || Time.realtimeSinceStartup < _next)
        {
            return;
        }

        _next = Time.realtimeSinceStartup + 2f;
        try
        {
            var now = CurrentTime();
            if (now != null)
            {
                _pendingHour = now.Value.Hour;
                _pendingMinute = now.Value.Minute;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Could not read the raid time: " + e.Message);
        }
    }

    /// <summary>Moves the saved time of day forward (fast travel): current world time + hours; it is kept until the next raid starts.</summary>
    public static void Advance(float hours)
    {
        try
        {
            var now = CurrentTime();
            if (now == null)
            {
                return;
            }

            var target = now.Value.AddHours(hours);
            _loaded = true;
            _saved = target.Hour;
            SavedMinute = target.Minute;
            _hold = true;
            _pendingHour = null;
            File.WriteAllText(FilePath, target.Hour.ToString(CultureInfo.InvariantCulture) + ":" + target.Minute.ToString("00", CultureInfo.InvariantCulture));
            Plugin.Log("Raid time moved forward by " + hours.ToString("0.#", CultureInfo.InvariantCulture) + " h to " + target.Hour + ":" + target.Minute.ToString("00") + ".");
        }
        catch (Exception e)
        {
            Plugin.LogError("Could not move the raid time: " + e.Message);
        }
    }

    /// <summary>Starts the next raid at the saved hour.</summary>
    public static void Apply(RaidSettings settings)
    {
        _hold = false;
        if (!Plugin.KeepRaidTime || Saved == null || settings == null)
        {
            return;
        }

        var weather = settings.TimeAndWeatherSettings;
        weather.IsRandomTime = false;
        weather.HourOfDay = Saved.Value;
        settings.TimeAndWeatherSettings = weather;
        Plugin.Log("The raid starts at " + Saved.Value + ":" + SavedMinute.ToString("00") + " (time of the last raid).");
    }
}

/// <summary>
/// The raid's own clock is set when the weather is initialised (the same place the "ImmersiveRaidTime" mod uses):
/// right after it the game clock is moved to the saved time of day, keeping its speed.
/// </summary>
internal sealed class RaidClockInitPatch : SPTushonka.Reflection.Patching.ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return HarmonyLib.AccessTools.Method(typeof(BaseLocalGame<EftGamePlayerOwner>), "InitWeather");
    }

    [SPTushonka.Reflection.Patching.PatchPostfix]
    private static void Postfix(object __instance)
    {
        try
        {
            var keep = Plugin.KeepRaidTime && RaidClock.Saved != null;
            var speed = (float)Plugin.RaidTimeFactor;

            // the game's hideout has a clock of its own; it is not a raid
            if (__instance.GetType().Name.IndexOf("Hideout", StringComparison.OrdinalIgnoreCase) >= 0 || Plugin.IsHideout())
            {
                Plugin.Log("Raid clock: the hideout is not a raid, its clock stays.");
                return;
            }

            var clock = RaidClock.FindClock(__instance);
            if (clock == null)
            {
                Plugin.Log("Raid clock: the game clock was not found.");
                return;
            }

            var current = clock.Calculate();
            if (!keep && Math.Abs(clock.TimeFactor - speed) < 0.01f)
            {
                return;
            }

            // the speed of the raid clock is the setting Raid Time Speed (author 2026-11-25), the saved time of day is kept when that is on
            var target = keep ? current.Date.Add(new Il2CppSystem.TimeSpan(RaidClock.Saved.Value, RaidClock.SavedMinute, 0)) : current;
            var before = clock.TimeFactor;
            clock.Reset(clock.RealDateTime(), target, speed, true);
            Plugin.Log("Raid clock: " + current.ToString("HH:mm") + " -> " + clock.Calculate().ToString("HH:mm") + (keep ? " (time of the last raid)" : "") + ", speed " + before + " -> " + speed + "x.");
            Plugin.Log("TEST raid time speed: the raid clock runs at " + speed + "x real time - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Raid clock patch failed: " + (e.InnerException ?? e).Message);
        }
    }
}
