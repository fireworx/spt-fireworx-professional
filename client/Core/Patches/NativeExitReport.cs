using System.Collections.Generic;
using Comfort.Common;
using EFT;
using Newtonsoft.Json;

namespace Professional.Core.Patches;

/// <summary>
/// The places of the native exits are reported to the server once per raid (author 2026-11-27): it makes a transit to the hideout of each (PRO_CT_HX_...). An exit a quest needs is
/// kept by the core as a native exit; its transit is then left out (QuestNeedsExit), so the quest counts and without a quest the transit applies.
/// </summary>
internal static class NativeExitReport
{
    public sealed class Item
    {
        public string Name;
        public float X, Y, Z, R;
    }

    private static object _reportedFor;

    public static void Send(List<Item> items)
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            if (world == null || items.Count == 0 || ReferenceEquals(_reportedFor, world))
            {
                return;
            }

            _reportedFor = world;
            var body = JsonConvert.SerializeObject(new { Map = world.LocationId, Exits = items });
            SPT.Common.Http.RequestHandler.PostJson("/pro/exits/report", body);
        }
        catch (System.Exception e)
        {
            Plugin.LogError("Could not report the native exits: " + e.Message);
        }
    }

    /// <summary>True for the transit to the hideout of an exit that a quest of the player needs on this map.</summary>
    /// <summary>The native exit of this name is kept for a quest of the map (author 2026-11-28: only such an exit gets a marker, the others only when they are linked to a transit).</summary>
    public static bool QuestKeepsExit(string exitName)
    {
        var locationId = Singleton<GameWorld>.Instance?.LocationId;
        if (string.IsNullOrWhiteSpace(exitName) || string.IsNullOrWhiteSpace(locationId) || !ProCore.State.QuestExfils.TryGetValue(locationId, out var kept) || kept == null)
        {
            return false;
        }

        var slug = System.Text.RegularExpressions.Regex.Replace(exitName.ToLowerInvariant(), "[^a-z0-9]+", "");
        foreach (var name in kept)
        {
            if (System.Text.RegularExpressions.Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "") == slug)
            {
                return true;
            }
        }

        return false;
    }

    public static bool QuestNeedsExit(string identifier)
    {
        const string prefix = "PRO_CT_HX_";
        if (identifier == null || !identifier.StartsWith(prefix, System.StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var locationId = Singleton<GameWorld>.Instance?.LocationId;
        if (string.IsNullOrWhiteSpace(locationId) || !ProCore.State.QuestExfils.TryGetValue(locationId, out var kept) || kept == null)
        {
            return false;
        }

        var slug = identifier.Substring(prefix.Length);
        foreach (var name in kept)
        {
            if (System.Text.RegularExpressions.Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "") == slug)
            {
                return true;
            }
        }

        return false;
    }
}
