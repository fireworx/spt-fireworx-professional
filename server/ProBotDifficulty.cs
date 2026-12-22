using SPTarkov.Server.Core.Models.Eft.Common;

namespace Professional.Server;

/// <summary>
/// Immersion setting Bot Difficulty (author 2026-12-11). The PVE mode has no raid settings screen, so the waves of the raid the server sends get the difficulty of the setting: the game then
/// asks for bots of that difficulty and finds them. (2026-12-11: changing the difficulty of the bots the game asked for broke the start of the raid - the game looks the made bots up by the
/// difficulty it asked for and found none.) Bosses and their followers keep their own; the PMCs, raiders and rogues of the boss list follow the setting.
/// </summary>
internal static class ProBotDifficulty
{
    internal static string Name(int level) => level switch { 0 => "easy", 2 => "hard", 3 => "impossible", _ => "normal" };

    private static bool Boss(string? name) => name != null && (name.StartsWith("boss", StringComparison.OrdinalIgnoreCase) || name.StartsWith("follower", StringComparison.OrdinalIgnoreCase));

    internal static void Apply(LocationBase location)
    {
        try
        {
            var wanted = Name(ProRules.BotDifficulty);
            var waves = 0;
            foreach (var wave in location.Waves ?? [])
            {
                if (wave == null || Boss(wave.WildSpawnType.ToString()))
                {
                    continue;
                }

                wave.BotPreset = wanted;
                waves++;
            }

            var groups = 0;
            foreach (var spawn in location.BossLocationSpawn ?? [])
            {
                if (spawn == null || Boss(spawn.BossName))
                {
                    continue;
                }

                spawn.BossDifficulty = wanted;
                if (!Boss(spawn.BossEscortType))
                {
                    spawn.BossEscortDifficulty = wanted;
                }

                groups++;
            }

            ProLog.Info("TEST bot difficulty: " + waves + " wave(s) and " + groups + " group spawn(s) (PMCs, raiders, rogues) of the raid set to " + wanted + "; bosses keep theirs.");
        }
        catch (Exception e)
        {
            ProLog.Error("bot difficulty", e);
        }
    }
}
