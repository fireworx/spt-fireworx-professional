using System;
using Comfort.Common;
using EFT;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// "Exit and save" at a trader's door (author 2026-11-26): the place in front of the door goes to the server shortly before the extraction (an exit at the hideout clears it); at the start of the
/// next raid the server gives it back once and the player is put there.
/// </summary>
internal static class ResumePoint
{
    private static GameWorld _world;
    private static float _since;
    private static bool _done;

    /// <summary>Tells the server where the player goes on next time (a door), or clears it (null: an exit at the hideout).</summary>
    internal static async void Send(DoorBinds.Bound door)
    {
        try
        {
            var body = door == null
                ? new JObject { ["Map"] = "" }
                : new JObject { ["Map"] = door.Map, ["X"] = door.Front.x, ["Y"] = door.Front.y, ["Z"] = door.Front.z };
            await RequestHandler.PostJsonAsync("/pro/exitpoint/set", body.ToString(Newtonsoft.Json.Formatting.None));
            Plugin.Log("Exit point: " + (door == null ? "cleared (exit at the hideout)." : "set in front of " + door.Title + " on " + door.Map + "."));
        }
        catch (Exception e)
        {
            Plugin.LogError("Exit point: " + e.Message);
        }
    }

    internal static void Tick()
    {
        var world = Singleton<GameWorld>.Instance;
        if (world == null || !Plugin.IsInRaid())
        {
            _world = null;
            return;
        }

        if (world != _world)
        {
            _world = world;
            _since = Time.unscaledTime;
            _done = false;
        }

        var player = world.MainPlayer;
        var started = Singleton<AbstractGame>.Instance?.Status == GameStatus.Started;
        if (_done || player == null || !started || TransitNotice.Active || Time.unscaledTime - _since < 4f)
        {
            return;
        }

        _done = true;
        Take(player);
    }

    private static async void Take(Player player)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/exitpoint/take", "{}"));
            if (!((bool?)reply["Has"] ?? false))
            {
                return;
            }

            var map = (string)reply["Map"];
            if (map != FastTravel.CurrentMap())
            {
                Plugin.Log("Exit point: the place is on " + map + ", this raid is on " + FastTravel.CurrentMap() + " - not used.");
                return;
            }

            var position = new Vector3((float)reply["X"], (float)reply["Y"], (float)reply["Z"]);
            player.Teleport(position + new Vector3(0f, 0.2f, 0f));
            Plugin.Log("TEST exit point: the player goes on at the door where he saved, " + Vector3.Distance(player.Position, position).ToString("0.0") + " m from the place - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Exit point: " + e.Message);
        }
    }
}
