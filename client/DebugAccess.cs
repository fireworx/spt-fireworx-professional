using System;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Whether this profile may use the debug mode (author 2026-11-26): the server says it (the list Admins in pro.json); the debug menu, the debug travel and the editing of the world
/// are there only when the server allows it, besides the settings of the cfg. Asked until the server answers, then every 5 minutes.
/// </summary>
internal static class DebugAccess
{
    private static float _next;
    private static bool _busy;

    internal static bool Allowed { get; private set; }

    internal static void Tick()
    {
        if (_busy || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 10f;
        Ask();
    }

    private static async void Ask()
    {
        _busy = true;
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/debug/allowed", "{}"));
            var allowed = (bool?)reply["Allowed"] ?? false;
            if (allowed != Allowed)
            {
                Plugin.Log("TEST debug access: the server " + (allowed ? "allows" : "does not allow") + " the debug mode for this profile - ok.");
            }

            Allowed = allowed;
            _next = float.MaxValue; // answered once per start: the admin list is a file of the server, no asking again
        }
        catch (Exception)
        {
            // the server is not there yet: asked again in 10 s
        }
        finally
        {
            _busy = false;
        }
    }
}
