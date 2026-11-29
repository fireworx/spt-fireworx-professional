using System.Collections;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

public sealed class RegenResponse
{
    public bool Ok { get; set; }
    /// <summary>Per hour of game time, summed over all built stations (HealthRegeneration, EnergyRegeneration, HydrationRegeneration of the profile).</summary>
    public double Health { get; set; }
    public double Energy { get; set; }
    public double Hydration { get; set; }
}

/// <summary>The regeneration the stations of the hideout give (TODO 19): the bonuses of the profile, summed per type. A sum below zero counts as zero.</summary>
public sealed class PowerRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>Real seconds the player stayed in the hideout (or hours slept times 3600) since the last report.</summary>
    public double Seconds { get; set; }
}

public static class ProRegen
{
    /// <summary>Health and energy per hour the bed (rest space) gives from level 1 (the table gives its regeneration from level 2: 5).</summary>
    public const double BaseRegeneration = 2.5;

    /// <summary>The stations ran for a while (author 2026-11-28): while a station that needs power is on, the generator uses fuel for it; the new rates (a dry generator gives no bonus) come back.</summary>
    public static RegenResponse Drain(MongoId sessionId, PowerRequest request, ProfileHelper profiles, SPTarkov.Server.Core.Models.Spt.Tables.HideoutTable table, IServiceProvider services)
    {
        // no own fuel drain: the server of the game already uses the generator fuel by time stamps (HideoutHelper.UpdatePlayerHideout); an own drain doubled it (seen in the log 2026-11-28: 0.086 per 30 s against our 0.04). The route only brings the new rates now.
        return Rates(sessionId, profiles, table, services);
    }

    public static RegenResponse Rates(MongoId sessionId, ProfileHelper profiles, SPTarkov.Server.Core.Models.Spt.Tables.HideoutTable table, IServiceProvider services)
    {
        var response = new RegenResponse();
        var pmc = profiles.GetPmcProfile(sessionId);
        if (pmc == null)
        {
            return response;
        }

        double health = 0, energy = 0, hydration = 0;
        // the bonuses of the stations (author 2026-11-27): a station that needs power gives its bonuses only while it is switched on and the generator runs (on and with fuel)
        var generator = ProGenerator.Info(sessionId, new StationRequest { Area = 4 }, profiles, table, services);
        var powered = generator.Active && generator.Seconds > 0;
        var overview = ProGenerator.Overview(sessionId, profiles, table);
        var off = new List<string>();
        foreach (var station in overview.Areas)
        {
            if (station.NeedsPower && station.Area != 4 && station.Area != 24 && !(station.Active && powered))
            {
                off.Add(station.Name);
                continue;
            }

            double stationHealth = 0, stationEnergy = 0;
            foreach (var bonus in station.Bonuses)
            {
                switch (bonus.Type)
                {
                    case "HealthRegeneration": health += bonus.Value; stationHealth += bonus.Value; break;
                    case "EnergyRegeneration": energy += bonus.Value; stationEnergy += bonus.Value; break;
                    case "HydrationRegeneration": hydration += bonus.Value; break;
                }
            }

            // the bed gives a base regeneration from its first level on (author 2026-11-28): at least this much, whatever its level adds
            if (station.Area == 9)
            {
                health += Math.Max(0d, BaseRegeneration - stationHealth);
                energy += Math.Max(0d, BaseRegeneration - stationEnergy);
            }
        }

        if (off.Count > 0)
        {
            ProLog.Trace("hideout/regen: no bonus from " + string.Join(", ", off) + " (switched off or no power)");
        }

        response.Health = Math.Max(0d, health);
        response.Energy = Math.Max(0d, energy);
        response.Hydration = Math.Max(0d, hydration);
        response.Ok = true;
        ProLog.Trace("hideout/regen health " + response.Health + ", energy " + response.Energy + ", hydration " + response.Hydration + " per hour");
        return response;
    }
}
