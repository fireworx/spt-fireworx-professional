using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Bootstrap;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;

namespace Professional;

/// <summary>
/// Mods that do not work together with this one (author 2026-11-29): client plugins are looked for here, server mods are asked from the server. While one is installed the start screen names it
/// in a window and a red line (since 2026-12-22 START works, the hint is enough). Nothing of the other mod is touched.
/// </summary>
internal static class Incompatible
{
    // part of the plugin id, name or file name -> what is shown
    private static readonly (string Key, string Text)[] Plugins =
    {
        ("raidsettingsskipper", "RaidSettingsSkipper: this mod skips the raid settings itself"),
        ("simplecrosshair", "SimpleCrosshair: this mod draws its own crosshair"),
    };

    private static List<string> _client;
    private static List<string> _server = new List<string>();
    private static bool _asked;

    internal static bool Any => All.Count > 0;

    internal static List<string> All
    {
        get
        {
            Check();
            return _client.Concat(_server).ToList();
        }
    }

    private static void Check()
    {
        if (_client == null)
        {
            _client = new List<string>();
            foreach (var info in Chainloader.PluginInfos.Values)
            {
                var text = (info.Metadata.GUID + " " + info.Metadata.Name + " " + Path.GetFileName(info.Location)).ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "");
                _client.AddRange(Plugins.Where(p => text.Contains(p.Key)).Select(p => p.Text));
            }

            if (_client.Count > 0)
            {
                Plugin.Log("TEST incompatible: " + string.Join("; ", _client) + " - ok.");
            }
        }

        if (!_asked)
        {
            _asked = true;
            Ask();
        }
    }

    private static async void Ask()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/incompatible");
            // once at the start of the game: a raid that never ended gives back to the stash what left it (author 2026-11-30)
            var ledger = await ProServer.Ask("/pro/raidledger/start");
            if (((int?)ledger["Restored"] ?? 0) > 0)
            {
                Plugin.Log("TEST raid ledger: " + ledger["Restored"] + " thing(s) of the unfinished raid are back in the stash - ok.");
                NotificationGate.Message("The last raid never ended: " + ledger["Restored"] + " item(s) you took out of the stash in it are back there.");
            }

            _server = (reply["Mods"] as JArray ?? new JArray()).Select(m => (string)m).ToList();
            PatchOverlap.Server = (reply["Overlaps"] as JArray ?? new JArray()).Select(m => "server: " + (string)m).ToList();
            foreach (var line in PatchOverlap.Server)
            {
                Plugin.Log("TEST patch overlap: " + line);
            }
            if (_server.Count > 0)
            {
                Plugin.Log("TEST incompatible: the server has " + string.Join("; ", _server) + " - ok.");
            }
        }
        catch (Exception e)
        {
            _asked = false; // the server is not there yet: asked again
            Plugin.Log("Incompatible mods: the server could not be asked: " + e.Message);
        }
    }
}
