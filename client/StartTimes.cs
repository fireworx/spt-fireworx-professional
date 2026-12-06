using System;
using System.Diagnostics;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// Where the minutes of a start go (author 2026-12-02: three minutes from the game start to the raid): marks with the time since the start of the game
/// (the log line "TEST start: ... at N s (+M s)"), so the parts the game needs can be told from what this mod adds.
/// </summary>
public static class StartTimes
{
    private static float _last;
    private static bool _firstUpdate, _menu, _player, _raid;
    private static float _playerAt;
    private static bool _logReady;
    private static readonly System.Collections.Generic.List<string> Pending = new System.Collections.Generic.List<string>();

    /// <summary>What the game holds in memory right now, for the log (author 2026-12-06: 18 GB before the map is there; the lines show at which step it grows).</summary>
    internal static string Memory()
    {
        try
        {
            // asked from Windows: the Process class of this runtime answers 0 (found in the log 2026-12-06)
            var counters = new Counters { cb = (uint)System.Runtime.InteropServices.Marshal.SizeOf(typeof(Counters)) };
            if (!GetProcessMemoryInfo(GetCurrentProcess(), out counters, counters.cb))
            {
                return "";
            }

            const double Gb = 1073741824.0;
            return " [memory " + (counters.WorkingSetSize.ToUInt64() / Gb).ToString("0.0") + " GB in use, " + (counters.PagefileUsage.ToUInt64() / Gb).ToString("0.0") + " GB committed, "
                   + (GC.GetTotalMemory(false) / Gb).ToString("0.0") + " GB script objects, " + (UnityEngine.Profiling.Profiler.GetTotalAllocatedMemoryLong() / Gb).ToString("0.0") + " GB engine]";
        }
        catch (Exception)
        {
            return "";
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Counters
    {
        public uint cb, PageFaultCount;
        public UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage;
    }

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    private static extern bool GetProcessMemoryInfo(IntPtr process, out Counters counters, uint size);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    private static float _memoryAt;

    /// <summary>Once a minute a line with the memory, so growth over a session can be seen.</summary>
    internal static void MemoryTick()
    {
        if (Time.realtimeSinceStartup < _memoryAt)
        {
            return;
        }

        _memoryAt = Time.realtimeSinceStartup + 60f;
        if (_logReady)
        {
            Plugin.Log("TEST memory: " + (Singleton<GameWorld>.Instance != null ? "in " + Singleton<GameWorld>.Instance.LocationId : "in the menu") + Memory());
        }
    }

    internal static void Mark(string what)
    {
        var now = Time.realtimeSinceStartup;
        var since = (float)(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
        var line = "TEST start: " + what + " at " + since.ToString("0.0") + " s after the process start, unity clock " + now.ToString("0.0") + " s (+" + (now - _last).ToString("0.0") + " s since the last mark)." + Memory();
        _last = now;
        if (!_logReady)
        {
            Pending.Add(line); // the log is not open yet while the plugin loads
            return;
        }

        Plugin.Log(line);
    }

    /// <summary>
    /// The client log is on: the server's log is switched on too, as soon as the main menu is there (before, only the trader map of a zone did it, so a session in the menu left the server log off,
    /// found 2026-12-02 when a lost vest could not be followed). The answer says where the server writes.
    /// </summary>
    private static void ServerLogOn()
    {
        if (!Plugin.FileLogEnabled)
        {
            return;
        }

        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var answer = SPT.Common.Http.RequestHandler.PostJson("/pro/log", "{}");
                Plugin.Log("Server log: " + answer);
            }
            catch (Exception e)
            {
                Plugin.LogError("Could not switch the server log on: " + e.Message);
            }
        });
    }

    internal static void Tick()
    {
        if (!_logReady)
        {
            _logReady = true;
            foreach (var line in Pending)
            {
                Plugin.Log(line);
            }

            Pending.Clear();
            var plugins = BepInEx.Bootstrap.Chainloader.PluginInfos.Count;
            Plugin.Log("TEST start: " + plugins + " BepInEx plugin(s) are loaded.");
        }

        if (!_firstUpdate)
        {
            _firstUpdate = true;
            Mark("first update");
        }

        if (!_menu && Singleton<GameWorld>.Instance == null && Time.realtimeSinceStartup > 5f && GamePlayerOwner.MyPlayer == null && SPT.Reflection.Utils.ClientAppUtils.GetClientApp()?.Session?.Profile != null)
        {
            _menu = true;
            Mark("main menu with a profile");
            ServerLogOn();
        }

        if (!_player && GamePlayerOwner.MyPlayer != null)
        {
            _player = true;
            _playerAt = Time.realtimeSinceStartup;
            Mark("the character exists in the world");
        }

        if (_player && !_raid && Time.realtimeSinceStartup - _playerAt > 20f)
        {
            _raid = true;
            Mark("20 s after the character exists (the raid is running)");
        }
    }
}
