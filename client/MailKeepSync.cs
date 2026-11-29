using System;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The setting Messages Never Expire goes to the server (it makes the messages with items, author 2026-11-25): once at the start, then every minute (the server forgets it
/// when it is restarted).
/// </summary>
internal static class MailKeepSync
{
    private static float _next = 5f;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 60f;
        try
        {
            RequestHandler.PostJson("/pro/settings/mail", "{\"Forever\":" + (Plugin.MessagesNeverExpire ? "true" : "false") + "}");
        }
        catch (Exception)
        {
            _next = Time.unscaledTime + 15f; // the server is not there yet
        }
    }
}