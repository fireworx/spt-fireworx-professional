using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

public sealed class LiveSyncRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>The absolute experience of the client's profile.</summary>
    public double Experience { get; set; }
    /// <summary>The progress of each skill (id -> points).</summary>
    public Dictionary<string, double> Skills { get; set; } = new();
}

/// <summary>
/// Live sync of experience, level and skills (TODO 23, author 2026-11-27): the client sends its values in a raid, the server writes them into its profile (never lower than it has), so
/// traders, quests and the hideout see the new level during the raid. At the end of the raid SPT writes the client's values anyway, nothing is counted twice.
/// </summary>
public static class ProLiveSync
{
    private static DateTime _lastLogged = DateTime.MinValue;

    public static string Apply(MongoId sessionId, LiveSyncRequest request, ProfileHelper profiles, IServiceProvider services)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Info == null)
            {
                return "{\"ok\":false}";
            }

            var before = pmc.Info.Experience ?? 0;
            var levelBefore = pmc.Info.Level ?? 0;
            if (request.Experience > before)
            {
                pmc.Info.Experience = (int)request.Experience;
                var dbType = typeof(SPTarkov.Server.Core.Models.Utils.IRequestData).Assembly.GetTypes().FirstOrDefault(x => x.Name == "DatabaseService" && x.IsClass);
                dynamic? database = dbType == null ? null : services.GetService(dbType);
                var table = database?.GetGlobals().Configuration.Exp.Level.ExperienceTable;
                if (table != null)
                {
                    ProfileExtensions.CalculateLevel(pmc, table);
                }
            }

            var skills = 0;
            foreach (var skill in pmc.Skills?.Common ?? [])
            {
                if (request.Skills.TryGetValue(skill.Id.ToString(), out var points) && points > skill.Progress)
                {
                    skill.Progress = points;
                    skills++;
                }
            }

            // a line only when the experience changed, or at most once a minute for skills alone (the sync runs every few seconds in a raid)
            if (pmc.Info.Experience != before || (skills > 0 && DateTime.Now - _lastLogged > TimeSpan.FromSeconds(60)))
            {
                _lastLogged = DateTime.Now;
                ProLog.Info("TEST live sync: experience " + before + " -> " + pmc.Info.Experience + " (level " + levelBefore + " -> " + pmc.Info.Level + "), " + skills + " skill(s) raised - ok.");
            }

            return "{\"ok\":true}";
        }
        catch (Exception e)
        {
            ProLog.Error("live sync", e);
            return "{\"ok\":false}";
        }
    }
}
