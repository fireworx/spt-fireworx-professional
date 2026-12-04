using System;
using System.Threading.Tasks;
using EFT;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Asks the server when SPT last wrote the profile to disk and shows "Profile saved" (bottom right)
/// once, after a raid was left, when that time moves on. The first answer is only the starting point.
/// </summary>
public static class SaveWatch
{
    private static float _next;
    private static long _last;
    private static bool _asking;

    private static bool _inRaid;
    private static float _armedUntil;

    public static void Tick()
    {
        // the message is for leaving the raid: when the raid is gone, SPT writes the profile, and that is what is announced
        var inRaid = Comfort.Common.Singleton<GameWorld>.Instantiated;
        if (_inRaid && !inRaid)
        {
            _armedUntil = Time.unscaledTime + 120f;
            _next = 0f;
        }

        _inRaid = inRaid;

        if (_asking || Time.unscaledTime < _next)
        {
            return;
        }

        // slowly while nothing is expected (only to know the starting point), quickly after leaving a raid
        _next = Time.unscaledTime + (Time.unscaledTime < _armedUntil ? 2f : 30f);
        Ask();
    }

    /// <summary>An exit from a hideout or trader zone: only "Inventory saved" is shown, not the message of SPT's profile save as well.</summary>
    internal static bool QuietAfterZoneExit;

    private static async void Ask()
    {
        _asking = true;
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/savewatch", "{}"));
            var time = (long?)reply["Time"] ?? 0;
            if (time > 0)
            {
                if (_last > 0 && time != _last && Time.unscaledTime < _armedUntil)
                {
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

                _last = time;
            }
        }
        catch (Exception)
        {
            // the server is busy or gone: next time
        }
        finally
        {
            _asking = false;
        }
    }
}
