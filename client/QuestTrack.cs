using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>TRACK per quest (author 2026-12-05): an untracked quest gives no markers, no notices and is left out of the needs list and the wishlist. The server keeps the list.</summary>
internal static class QuestTrack
{
    private static HashSet<string> _untracked = new HashSet<string>();
    private static float _at = -1000f;

    internal static bool Tracked(string questId)
    {
        if (Time.unscaledTime - _at > 120f)
        {
            _at = Time.unscaledTime;
            _ = Send("", true);
        }

        return !_untracked.Contains(questId);
    }

    private static async Task<bool> Send(string id, bool tracked)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/quests/track", new JObject { ["Id"] = id, ["Tracked"] = tracked }.ToString(Newtonsoft.Json.Formatting.None)));
            _untracked = new HashSet<string>((reply["Untracked"] as JArray ?? new JArray()).Select(t => (string)t));
            return (bool?)reply["Ok"] ?? false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Quest track: " + e.Message);
            return false;
        }
    }

    /// <summary>The button of the quest list: the markers, the needs and the wishlist follow at once. Always false: the line stays.</summary>
    internal static async Task<bool> Toggle(string questId, bool tracked)
    {
        if (await Send(questId, tracked))
        {
            VStash.QuestsChanged();
            LootMarkers.QuestsChanged();
            QuestMarkers.QuestsChanged();
            WishlistCompat.Request();
            NotificationGate.Message(tracked ? "The quest is tracked again." : "The quest is not tracked any more: no markers, not on the needs list or wishlist.");
        }

        return false;
    }
}
