using System;
using System.Reflection;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using Comfort.Common;
using EFT;
using EFT.UI;
using EFT.UI.BattleTimer;
using UnityEngine;

namespace Professional;

/// <summary>
/// The raid is planned for one hour and made 24 hours long once it runs (author 2026-12-06): the bot mods fill the planned time with waves (with an endless plan there were 50,000 per map,
/// 200 MB of map data at every start), so they plan one hour, and one may stay a day.
/// </summary>
internal static class RaidLength
{
    private static readonly TimeSpan Long = TimeSpan.FromHours(24);
    private static AbstractGame _done;
    private static float _next;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 2f;
        try
        {
            var game = Singleton<AbstractGame>.Instance;
            if (game == null || Il2.Same(game, _done) || !Il2.RaidRunning(game.Status) || !Plugin.IsInRaid() || game.GameTimer == null)
            {
                return;
            }

            _done = game;
            var before = game.GameTimer.SessionTime;
            game.GameTimer.ChangeSessionTime(new Il2CppSystem.TimeSpan(Long.Ticks));
            // the countdown on screen was given its end at the start and does not ask again
            var end = game.GameTimer.EscapeDateTime;
            var shown = 0;
            foreach (var panel in Resources.FindObjectsOfTypeAll<ExtractionTimersPanel>())
            {
                if (end.HasValue && panel._mainTimerPanel != null && panel.gameObject.scene.IsValid())
                {
                    panel._mainTimerPanel.Show(end.Value, new Il2CppSystem.Text.StringBuilder(), EMainTimerState.FindEp);
                    shown++;
                }
            }

            Plugin.Log("TEST raid length: end at " + (end.HasValue ? end.Value.ToString("o") : "unknown") + ", " + shown + " countdown(s) on screen set anew.");
            Plugin.Log("TEST raid length: from " + (before.HasValue ? Math.Round(before.Value.TotalMinutes) + " min" : "unset") + " to " + Long.TotalHours + " h - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Raid length: " + e);
        }
    }
}

/// <summary>A countdown that is set later (the panel shows for the first time after the raid was made longer) gets the long time too.</summary>
internal sealed class RaidLengthShownPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ExtractionTimersPanel), nameof(ExtractionTimersPanel.SetTime));

    [PatchPrefix]
    private static void Prefix(ref float seconds)
    {
        if (Plugin.IsInRaid())
        {
            seconds = Math.Max(seconds, (float)TimeSpan.FromHours(24).TotalSeconds);
        }
    }
}
