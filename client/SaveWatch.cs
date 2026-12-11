using System;
using System.Threading.Tasks;
using EFT;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Shows "Profile saved" (bottom right) once, after a raid was left, when the server tells over the websocket that SPT wrote the profile file (no asking).
/// </summary>
public static class SaveWatch
{
    private static volatile bool _saved;
    private static bool _inRaid, _hooked;
    private static float _armedUntil;

    public static void Tick()
    {
        if (!_hooked)
        {
            _hooked = true;
            ServerPush.On("profile-saved", () => _saved = true); // the server watches the profile file and tells at once
        }

        // the message is for leaving the raid: when the raid is gone, SPT writes the profile, and that is what is announced
        var inRaid = Comfort.Common.Singleton<GameWorld>.Instantiated;
        if (_inRaid && !inRaid)
        {
            _armedUntil = Time.unscaledTime + 120f;
            _saved = false;
        }

        _inRaid = inRaid;

        if (!_saved)
        {
            return;
        }

        _saved = false;
        if (Time.unscaledTime >= _armedUntil)
        {
            return;
        }

        _armedUntil = 0f;
        if (QuietAfterZoneExit)
        {
            QuietAfterZoneExit = false; // after an exit from a zone the message "Inventory saved" is enough (author 2026-12-03)
        }
        else
        {
            NotificationGate.Message("Profile saved by SPT, all went OK");
        }

        Plugin.Log("Save watch: SPT saved the profile after the raid.");
    }

    /// <summary>An exit from a hideout or trader zone: only "Inventory saved" is shown, not the message of SPT's profile save as well.</summary>
    internal static bool QuietAfterZoneExit;
}
