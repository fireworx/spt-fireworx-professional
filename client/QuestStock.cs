using System;
using System.Collections.Generic;
using EFT;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Professional;

/// <summary>
/// How much of a quest item there is already (author 2026-12-05): what the accepted quests still want handed in, against what lies in the stash and what is carried. Enough of a kind = it is marked purple ("kept for a quest, no
/// need to collect more"), else turquoise ("still to collect").
/// </summary>
internal static class QuestStock
{
    internal static readonly Color Enough = new Color(0.72f, 0.4f, 1f);

    private static readonly Dictionary<string, (int Need, int Stash)> Wanted = new Dictionary<string, (int, int)>();
    private static Dictionary<string, int> _carried = new Dictionary<string, int>();
    private static float _carriedAt = -100f;

    /// <summary>The hand-overs of the needs list of the server.</summary>
    internal static void Read(JObject reply)
    {
        Wanted.Clear();
        foreach (var entry in reply["Quests"] as JArray ?? new JArray())
        {
            Wanted[(string)entry["Tpl"] ?? ""] = ((int?)entry["Count"] ?? 0, (int?)entry["Stash"] ?? 0);
        }
    }

    private static int Carried(string tpl)
    {
        if (Time.unscaledTime - _carriedAt > 3f)
        {
            _carriedAt = Time.unscaledTime;
            try
            {
                var player = GamePlayerOwner.MyPlayer;
                _carried = player == null ? new Dictionary<string, int>() : HideoutBuild.Carried(player);
            }
            catch (Exception e)
            {
                Plugin.Trace("Quest stock: " + e.Message);
            }
        }

        return _carried.TryGetValue(tpl, out var have) ? have : 0;
    }

    internal static bool Has(string tpl) => Wanted.TryGetValue(tpl, out var want) && want.Need > 0 && want.Stash + Carried(tpl) >= want.Need;

    /// <summary>"in your gear 1, stash 6" for the objective that hands this kind over.</summary>
    internal static string Line(string tpl)
    {
        var stash = Wanted.TryGetValue(tpl, out var want) ? want.Stash : 0;
        return "in your gear " + Carried(tpl) + ", stash " + stash;
    }
}
