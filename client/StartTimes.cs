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

    internal static void Mark(string what)
    {
        var now = Time.realtimeSinceStartup;
        var since = (float)(DateTime.Now - Process.GetCurrentProcess().StartTime).TotalSeconds;
        var line = "TEST start: " + what + " at " + since.ToString("0.0") + " s after the process start, unity clock " + now.ToString("0.0") + " s (+" + (now - _last).ToString("0.0") + " s since the last mark).";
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
