using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class GymResponse
{
    public bool Ok { get; set; }
    public int Level { get; set; }
    public string? Error { get; set; }
    /// <summary>Game hours left until the next training / until the sore muscles are over (kept per profile).</summary>
    public double Cooldown { get; set; }
    public double Sore { get; set; }
}

public sealed class GymStateRequest : IRequestData
{
    public double Cooldown { get; set; }
    public double Sore { get; set; }
}

/// <summary>
/// The gym (hideout area 23): a training is one hour. Here the server only checks that the gym is built and lets the hideout
/// run for that hour; the skill points, the cost and the muscle soreness are applied by the client, because the client profile
/// is saved back at the end of the raid and would overwrite skill points set here.
/// </summary>
public static class ProGym
{
    private const int Gym = 23;

    private static string StateFile(string id) => System.IO.Path.Combine(ProLog.Folder, "gym", id + ".json");

    private static void Load(GymResponse response, string id)
    {
        try
        {
            var file = StateFile(id);
            if (File.Exists(file))
            {
                var state = System.Text.Json.JsonSerializer.Deserialize<GymStateRequest>(File.ReadAllText(file));
                response.Cooldown = state?.Cooldown ?? 0;
                response.Sore = state?.Sore ?? 0;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("gym state read", e);
        }
    }

    /// <summary>The client counts the hours down with the clock of the raid and reports the state here.</summary>
    public static GymResponse SetState(MongoId sessionId, GymStateRequest request, ProfileHelper profiles)
    {
        var response = new GymResponse();
        var pmc = profiles.GetPmcProfile(sessionId);
        if (pmc == null)
        {
            response.Error = "No profile";
            return response;
        }

        try
        {
            var file = StateFile((ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown"));
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            response.Cooldown = Math.Max(0, request.Cooldown);
            response.Sore = Math.Max(0, request.Sore);
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(new GymStateRequest { Cooldown = response.Cooldown, Sore = response.Sore }));
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("gym state write", e);
            response.Error = e.Message;
        }

        return response;
    }

    public static GymResponse Info(MongoId sessionId, ProfileHelper profiles)
    {
        var response = new GymResponse();
        var pmc = profiles.GetPmcProfile(sessionId);
        response.Level = pmc?.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == Gym)?.Level ?? 0;
        response.Ok = pmc != null;
        if (pmc != null)
        {
            Load(response, (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown"));
        }

        return response;
    }

    public static GymResponse Train(MongoId sessionId, ProfileHelper profiles, IServiceProvider services)
    {
        var response = new GymResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Hideout == null)
            {
                response.Error = "No profile";
                return response;
            }

            response.Level = pmc.Hideout.Areas?.FirstOrDefault(a => (int)a.Type == Gym)?.Level ?? 0;
            if (response.Level <= 0)
            {
                response.Error = "The gym is not built";
                return response;
            }

            var moved = ProRest.Advance(sessionId, pmc, 1.0, services);
            ProLog.Info("Gym training (level " + response.Level + "): one hour passed, " + moved + " production start time(s) moved back.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("gym", e);
            response.Error = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
        }

        return response;
    }
}
