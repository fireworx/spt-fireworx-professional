using System;
using System.Linq;
using SPTarkov.Server.Core.Models.Eft.Common;

namespace Professional.Server;

/// <summary>
/// The raid has no time limit (20000 minutes), and the bot mods fill the whole of it with waves: about 50,000 per map, 200 MB of map data that the game needed a minute and a half and many GB to
/// read at every start (found 2026-12-06). Only the waves of the first hours go to the game.
/// </summary>
public static class ProWaveTrim
{
    private const int Seconds = 4 * 3600;
    private static bool _told;

    public static LocationBase Trim(LocationBase location)
    {
        var waves = location?.BossLocationSpawn;
        if (waves == null || waves.Count < 200)
        {
            return location!;
        }

        var kept = waves.Where(w => (w.Time ?? 0) <= Seconds).ToList();
        if (kept.Count == waves.Count)
        {
            return location!;
        }

        if (!_told)
        {
            _told = true;
            ProLog.Info("TEST waves: " + location!.Id + " had " + waves.Count + " boss and PMC waves, " + kept.Count + " of the first 4 hours go to the game - ok.");
        }

        return location! with { BossLocationSpawn = kept };
    }
}
