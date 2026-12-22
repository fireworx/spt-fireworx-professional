using System;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The setting Messages Never Expire goes to the server (it makes the messages with items, author 2026-11-25): once at the start, then every minute (the server forgets it
/// when it is restarted).
/// </summary>
internal static class MailKeepSync
{
    private static float _next = 5f;
    private static bool _hooked, _again;

    /// <summary>Sent once when the server is reachable and then only when the setting is changed (no timer): the sending waits and repeats only while the server is not there yet.</summary>
    internal static void Tick()
    {
        if (!_hooked)
        {
            if (Plugin.Instance == null)
            {
                return;
            }

            _hooked = true;
            _again = true;
            Plugin.Instance.Config.SettingChanged += (_, args) =>
            {
                if (args.ChangedSetting.Definition.Key == "Messages Never Expire")
                {
                    _again = true;
                    _next = 0f;
                }
            };
        }

        if (!_again || Time.unscaledTime < _next)
        {
            return;
        }

        try
        {
            RequestHandler.PostJson("/pro/settings/mail", "{\"Forever\":" + (Plugin.MessagesNeverExpire ? "true" : "false") + "}");
            _again = false;
        }
        catch (Exception)
        {
            _next = Time.unscaledTime + 15f; // the server is not there yet
        }
    }
}
