using System;

namespace Professional;

/// <summary>
/// "(realtime ...)" behind every countdown that runs on raid time (author 2026-12-04): the hideout, the world hours and everything on the world clock run by the factor of Raid Time Speed, so a time on the screen is
/// the time of the game; this says how long it is in real play. Nothing is added when the factor is 1.
/// </summary>
internal static class RealTime
{
    internal static string Format(double realSeconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(1, realSeconds));
        return span.TotalHours >= 1 ? (int)span.TotalHours + "h " + span.Minutes + "m" : span.Minutes + "m " + span.Seconds + "s";
    }

    /// <summary>The game seconds left now: in a raid they run by the factor (the hideout runs on raid time), outside they stand still.</summary>
    internal static int LeftNow(int seconds, float since) => Plugin.IsInRaid() ? Math.Max(0, seconds - (int)((UnityEngine.Time.realtimeSinceStartup - since) * Math.Max(1, Plugin.RaidTimeFactor))) : seconds;

    /// <summary>The countdown as real play time with the game time behind it: "1h 18m left  (game time 5h 12m)"; at factor 1 just the time.</summary>
    internal static string Countdown(int gameLeft)
    {
        var factor = Math.Max(1, Plugin.RaidTimeFactor);
        return factor > 1 ? Format(gameLeft / (double)factor) + " left  (game time " + Format(gameLeft) + ")" : Format(gameLeft) + " left";
    }

    /// <summary>"  (realtime 18m 20s)" for this many seconds of game time, or nothing.</summary>
    internal static string Note(double gameSeconds)
    {
        var factor = Math.Max(1, Plugin.RaidTimeFactor);
        return gameSeconds > 0 && factor > 1 ? "  (realtime " + Format(gameSeconds / factor) + ")" : "";
    }
}
