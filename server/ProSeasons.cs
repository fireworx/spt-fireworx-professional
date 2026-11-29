using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;

namespace Professional.Server;

/// <summary>
/// The seasons rotate with the raid time (author 2026-11-25, idea from the mod spt_season_rotator, MIT, which rotates by real days): every 7 days of raid time
/// (168 hours: the game hours of the raids plus the hours slept) the next season, spring, summer, autumn, winter, then from the beginning. The season is set as the
/// override season of the server's weather settings (<c>WeatherConfig.OverrideSeason</c>) at the start of the server, when the world time changes and at the start of a raid.
/// </summary>
[Injectable(TypePriority = 100003)]
public class ProSeasons(WeatherConfig weatherConfig) : IOnLoad
{
    private const double HoursPerSeason = 7 * 24;
    private static readonly Season[] Cycle = [Season.SPRING, Season.SUMMER, Season.AUTUMN, Season.WINTER];
    private static WeatherConfig? _config;
    private static Season? _last;

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        _config = weatherConfig;
        try
        {
            // the world time of the profile that was played last
            var root = System.IO.Path.Combine(ProLog.Folder, "persistentloot");
            var file = Directory.Exists(root)
                ? Directory.GetFiles(root, "world.json", SearchOption.AllDirectories).OrderByDescending(f => new FileInfo(f).LastWriteTime).FirstOrDefault()
                : null;
            var hours = file != null && double.TryParse(File.ReadAllText(file).Trim(), System.Globalization.CultureInfo.InvariantCulture, out var h) ? h : 0;
            Apply(hours);
        }
        catch (Exception e)
        {
            ProLog.Error("seasons", e);
        }

        return Task.CompletedTask;
    }

    private static string Title(Season season) => season.ToString().Substring(0, 1) + season.ToString().Substring(1).ToLowerInvariant();

    /// <summary>The season of a world time, the next one and the hours of raid time until it (for the briefing).</summary>
    public static (string Season, string Next, double HoursToNext) Describe(double worldHours)
    {
        var hours = Math.Max(0, worldHours);
        var index = (int)(hours / HoursPerSeason) % Cycle.Length;
        return (Title(Cycle[index]), Title(Cycle[(index + 1) % Cycle.Length]), HoursPerSeason - hours % HoursPerSeason);
    }

    /// <summary>The season of this world time is set; a change is written to the log.</summary>
    public static void Apply(double worldHours)
    {
        try
        {
            if (_config == null)
            {
                return;
            }

            var index = (int)(Math.Max(0, worldHours) / HoursPerSeason) % Cycle.Length;
            var season = Cycle[index];
            _config.OverrideSeason = season;
            if (_last != season)
            {
                _last = season;
                ProLog.Info("TEST seasons: " + season + " (day " + (int)(worldHours / 24) + " of the world, " + Math.Round(HoursPerSeason - worldHours % HoursPerSeason, 1) + " hours of raid time to the next season) - ok.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("seasons apply", e);
        }
    }
}