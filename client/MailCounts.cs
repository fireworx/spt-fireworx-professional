using System;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using TMPro;
using UnityEngine;

namespace Professional;

/// <summary>The numbers of the messages for the PROFESSIONAL menu (author 2026-11-26): how many are unread and how many there are. Asked from the server when the menu opens; the message window keeps them right.</summary>
internal static class MailCounts
{
    internal static int Unread, Total, WithItems;
    private static bool _known;

    internal static string Text => !_known ? "" : (Unread > 0 ? Unread + " NEW / " : "") + Total + (WithItems > 0 ? "  [" + WithItems + " WITH ITEMS]" : "");

    // the labels of the menu buttons that show the numbers: they follow the numbers when a message was read or the window closed (author 2026-11-28: the menu did not update)
    private static readonly System.Collections.Generic.List<(TMP_Text Label, string Title)> Labels = new System.Collections.Generic.List<(TMP_Text, string)>();

    private static void UpdateLabels()
    {
        Labels.RemoveAll(l => l.Label == null);
        foreach (var (label, title) in Labels)
        {
            label.text = (title + (Text.Length > 0 ? "   " + Text : "")).ToUpperInvariant();
        }
    }

    /// <summary>Asks the server for the numbers again and puts them behind every bound label (called when a window closes).</summary>
    internal static async void Refresh()
    {
        if (!_known && Labels.Count == 0)
        {
            return;
        }

        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mail/count", "{}"));
            if ((bool?)reply["Ok"] ?? false)
            {
                Set(reply);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages count (refresh): " + e.Message);
        }
    }

    internal static void Set(JObject reply)
    {
        Unread = (int?)reply["UnreadTotal"] ?? 0;
        Total = (int?)reply["Total"] ?? 0;
        WithItems = (int?)reply["WithItems"] ?? 0;
        _known = true;
        UpdateLabels();
    }

    internal static void Read(int count)
    {
        Unread = Math.Max(0, Unread - count);
        UpdateLabels();
    }

    // a note on the screen for every message that comes in (author 2026-11-28): the server is asked for the numbers every 20 seconds in a raid; when there are more messages than before
    private static float _watchAt;
    private static int _lastTotal = -1, _lastItems;
    private static bool _watching;

    internal static void Tick()
    {
        if (_watching || Time.unscaledTime < _watchAt)
        {
            return;
        }

        _watchAt = Time.unscaledTime + 20f;
        if (!Plugin.IsInRaid())
        {
            _lastTotal = -1; // the first answer of the next raid is the new start
            return;
        }

        Watch();
    }

    private static async void Watch()
    {
        _watching = true;
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mail/count", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            var total = (int?)reply["Total"] ?? 0;
            var items = (int?)reply["WithItems"] ?? 0;
            if (_lastTotal >= 0 && total > _lastTotal)
            {
                var added = total - _lastTotal;
                NotificationGate.Message((added == 1 ? "New message" : added + " new messages") + (items > _lastItems ? " (with items)" : "") + ": see Messages in the hideout menu.");
                Plugin.Log("TEST message notice: " + added + " new message(s), " + items + " with items - ok.");
            }

            _lastTotal = total;
            _lastItems = items;
            Set(reply);
        }
        catch (Exception e)
        {
            Plugin.Trace("Messages watch: " + e.Message);
        }
        finally
        {
            _watching = false;
        }
    }
    /// <summary>Puts the numbers behind the text of the menu button now and once more when the server has answered.</summary>
    internal static async void Bind(TMP_Text label, string title)
    {
        if (label == null)
        {
            return;
        }

        Labels.RemoveAll(l => l.Label == null || l.Title == title);
        Labels.Add((label, title));
        label.text = (title + (Text.Length > 0 ? "   " + Text : "")).ToUpperInvariant();
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mail/count", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            Set(reply);
            if (label != null)
            {
                label.text = (title + "   " + Text).ToUpperInvariant();
                Plugin.Log("TEST messages count: " + Unread + " unread, " + Total + " in all, " + WithItems + " with items - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages count: " + e.Message);
        }
    }
}
