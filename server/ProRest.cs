using System.Collections;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class RestRequest : IRequestData
{
    /// <summary>How many hours the player sleeps (1 to 24).</summary>
    public double Hours { get; set; }
    /// <summary>The bed of a trader (paid by the client): no rest space of the hideout needed.</summary>
    public bool Rented { get; set; }
}

public sealed class RestResponse
{
    public bool Ok { get; set; }
    public int Level { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// The rest space: sleeping lets time pass for the hideout. The productions, the fuel of the generator, the filters and the
/// farm go on for the hours slept: their start times and the time of the last hideout update are moved back by that many hours,
/// and the hideout is brought up to date at once.
/// </summary>
public static class ProRest
{
    private const int RestSpace = 9;

    public static RestResponse Info(MongoId sessionId, ProfileHelper profiles)
    {
        var response = new RestResponse();
        var pmc = profiles.GetPmcProfile(sessionId);
        response.Level = pmc?.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == RestSpace)?.Level ?? 0;
        response.Ok = pmc != null;
        return response;
    }

    /// <summary>Lets the hideout run for the given hours (used by sleeping and by the gym). Returns how many productions were moved.</summary>
    internal static int Advance(MongoId sessionId, SPTarkov.Server.Core.Models.Eft.Common.PmcData pmc, double hours, IServiceProvider services)
    {
        ProProduction.Attach(pmc);
        try
        {
            return AdvanceInner(sessionId, pmc, hours, services);
        }
        finally
        {
            ProProduction.Detach(pmc);
        }
    }

    private static int AdvanceInner(MongoId sessionId, SPTarkov.Server.Core.Models.Eft.Common.PmcData pmc, double hours, IServiceProvider services)
    {
        var seconds = (long)Math.Round(hours * 3600);
        var moved = 0;
        if (ProHideout.Prop(pmc.Hideout, "Production") is IDictionary dict)
        {
            foreach (DictionaryEntry pair in dict)
            {
                if (pair.Value == null)
                {
                    continue;
                }

                var start = Convert.ToInt64(ProHideout.Prop(pair.Value, "StartTimestamp") ?? 0L);
                if (start > 0)
                {
                    ProCraft.Set(pair.Value, "StartTimestamp", start - seconds);
                    moved++;
                }
            }
        }

        ProGameClock.Credit(sessionId.ToString(), seconds); // the hideout update below (and every later one) advances by exactly these game seconds
        ProGameClock.Slept(sessionId.ToString(), seconds); // in a raid the end of it must not credit them again
        ProCraft.RefreshHideout(sessionId, pmc, services);

        // (the rented stashes count on the game clock, which the credit above moved: nothing to shift)
        return moved;
    }

    public static RestResponse Sleep(MongoId sessionId, RestRequest request, ProfileHelper profiles, HideoutTable table, IServiceProvider services)
    {
        var response = new RestResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Hideout == null)
            {
                response.Error = "No profile";
                return response;
            }

            response.Level = pmc.Hideout.Areas?.FirstOrDefault(a => (int)a.Type == RestSpace)?.Level ?? 0;
            if (response.Level <= 0 && !request.Rented)
            {
                response.Error = "The rest space is not built";
                return response;
            }

            var hours = Math.Max(0.0, Math.Min(24.0, request.Hours));
            if (hours < 0.01)
            {
                response.Error = "No time to sleep";
                return response;
            }

            var moved = Advance(sessionId, pmc, hours, services);
            ProPersistentLoot.AddHours(sessionId.ToString(), (double)hours, false); // the loot ages with the hours slept (the hideout was advanced above)
            ProLog.Info("Slept " + hours + " hours: " + moved + " production start time(s) moved back, hideout update run for the slept time.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("rest", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }
}
