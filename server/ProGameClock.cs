using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

/// <summary>
/// The hideout runs on the time of the raids (author 2026-12-02, as agreed before: "Ingame-Zeit", not real time): crafts, the fuel and filters of the stations and the bitcoin farm advance by the hours
/// that were played in raids and the hours slept, and by nothing else. SPT's hideout update measures the time since its last run with the clock of the machine; here the last run is set back by exactly
/// the credited seconds before it runs, so it sees these seconds and no more (a pause of the game is a pause of the hideout). Around the update the tanks, filters and cards of the stations are put
/// into the real areas (SPT consumes them there) and taken out again (see <see cref="ProStations.Mirror"/>).
/// </summary>
public static class ProGameClock
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, double> Pending = new();
    internal static ProfileHelper? Profiles;

    private static string FileOf(string profile) => System.IO.Path.Combine(ProLog.Folder, "stations", profile + ".pending.txt");

    private static double Read(string profile)
    {
        if (Pending.TryGetValue(profile, out var known))
        {
            return known;
        }

        try
        {
            var file = FileOf(profile);
            known = File.Exists(file) && double.TryParse(File.ReadAllText(file).Trim(), System.Globalization.CultureInfo.InvariantCulture, out var read) ? read : 0;
        }
        catch (Exception)
        {
            known = 0;
        }

        Pending[profile] = known;
        return known;
    }

    private static void Write(string profile, double seconds)
    {
        try
        {
            var file = FileOf(profile);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        catch (Exception)
        {
            // the seconds stay in memory
        }
    }

    private static readonly Dictionary<string, double> Totals = new();

    private static string ClockFile(string profile) => System.IO.Path.Combine(ProLog.Folder, "stations", profile + ".clock.txt");

    /// <summary>
    /// The game clock of the profile in seconds, in the form of a time stamp: it starts at the real time of its first use (so time stamps made before stay right) and then moves only with the credited game
    /// seconds. The rented stashes count their days on it.
    /// </summary>
    public static long Total(string profile)
    {
        lock (Gate)
        {
            if (!Totals.TryGetValue(profile, out var total))
            {
                try
                {
                    var file = ClockFile(profile);
                    total = File.Exists(file) && double.TryParse(File.ReadAllText(file).Trim(), System.Globalization.CultureInfo.InvariantCulture, out var read) ? read : DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                    if (!File.Exists(file))
                    {
                        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                        File.WriteAllText(file, total.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    }
                }
                catch (Exception)
                {
                    total = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                }

                Totals[profile] = total;
            }

            return (long)total;
        }
    }

    // the running raid of a profile (author 2026-12-03): its start by the real clock and the game seconds credited to the hideout so far; the hideout runs on raid time = real time * the factor of the setting Raid Time Speed
    private static readonly Dictionary<string, (DateTime Start, double Live, double Slept)> Raids = new();

    /// <summary>The raid time speed of the client (1 = real time).</summary>
    public static double Factor { get; set; } = 7;

    /// <summary>A raid starts: its real start time is noted (a transit starts a new one).</summary>
    public static void RaidStarted(string profile)
    {
        lock (Gate)
        {
            Raids[profile] = (DateTime.UtcNow, 0, 0);
        }
    }

    /// <summary>
    /// The raid time that has passed since the start (real seconds * factor, at most two hours of real time) is credited to the hideout, as far as it was not yet: crafts advance while you stand in a
    /// zone of the raid, not only when the raid ends.
    /// </summary>
    public static void LiveCredit(string profile)
    {
        double due;
        lock (Gate)
        {
            if (!Raids.TryGetValue(profile, out var raid))
            {
                return;
            }

            var real = Math.Min((DateTime.UtcNow - raid.Start).TotalSeconds, 2 * 3600);
            due = real * Math.Max(1, Factor) - raid.Live;
            if (due < 1)
            {
                return;
            }

            Raids[profile] = (raid.Start, raid.Live + due, raid.Slept);
        }

        Credit(profile, due);
    }

    /// <summary>Hours were slept (or a transit skipped time) in the running raid: the clock of the raid jumps by them, so they are part of the raid hours of its end and must not be credited again there.</summary>
    public static void Slept(string profile, double seconds)
    {
        lock (Gate)
        {
            if (Raids.TryGetValue(profile, out var raid))
            {
                Raids[profile] = (raid.Start, raid.Live, raid.Slept + seconds);
            }
        }
    }

    /// <summary>The raid time of the running raid that the world clock has not got yet (real seconds * factor, credited live), in hours: the world hours of a profile are the stored ones plus these.</summary>
    public static double LiveHours(string profile)
    {
        lock (Gate)
        {
            return Raids.TryGetValue(profile, out var raid) ? raid.Live / 3600.0 : 0;
        }
    }

    /// <summary>The raid ends: what was credited live so far (the end credits only the rest of the raid hours).</summary>
    public static double RaidEnded(string profile)
    {
        lock (Gate)
        {
            var credited = Raids.TryGetValue(profile, out var raid) ? raid.Live + raid.Slept : 0;
            Raids.Remove(profile);
            return credited;
        }
    }

    /// <summary>Game time has passed (hours of a raid, hours slept): the next hideout update advances the hideout by it.</summary>
    public static void Credit(string profile, double seconds)
    {
        if (seconds <= 0)
        {
            return;
        }

        Total(profile); // started
        lock (Gate)
        {
            Totals[profile] += seconds;
            try
            {
                File.WriteAllText(ClockFile(profile), Totals[profile].ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception)
            {
                // kept in memory
            }

            var total = Read(profile) + seconds;
            Pending[profile] = total;
            Write(profile, total);
        }
    }

    /// <summary>The credited seconds that the next update gets (they are used up with it).</summary>
    internal static double Take(string profile)
    {
        lock (Gate)
        {
            var seconds = Read(profile);
            if (seconds > 0)
            {
                Pending[profile] = 0;
                Write(profile, 0);
            }

            return seconds;
        }
    }
}

/// <summary>Before SPT's hideout update: the last run is set back by the credited game seconds (otherwise it sees none) and the stations' slots are put into the real areas; after it they are taken out again.</summary>
public sealed class HideoutTickPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(HideoutHelper), "UpdatePlayerHideout");

    [PatchPrefix]
    public static void Prefix(MongoId sessionId)
    {
        try
        {
            var pmc = ProGameClock.Profiles?.GetPmcProfile(sessionId);
            if (pmc?.Hideout == null)
            {
                return;
            }

            var seconds = ProGameClock.Take(sessionId.ToString());
            pmc.Hideout.SptUpdateLastRunTimestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - (long)Math.Round(seconds);
            ProProduction.Attach(pmc); // the crafts and the endless productions are in the profile only while the update runs
            ProStations.Mirror(pmc, true);
        }
        catch (Exception e)
        {
            ProLog.Error("hideout tick (before)", e);
        }
    }

    [PatchPostfix]
    public static void Postfix(MongoId sessionId)
    {
        try
        {
            var pmc = ProGameClock.Profiles?.GetPmcProfile(sessionId);
            if (pmc?.Hideout != null)
            {
                ProStations.Mirror(pmc, false);
                ProProduction.Detach(pmc);
            }
        }
        catch (Exception e)
        {
            ProLog.Error("hideout tick (after)", e);
        }
    }
}
