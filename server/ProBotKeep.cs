using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class KeptBot
{
    public string Id { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    /// <summary>The profile as the client wrote it; the server does not read it.</summary>
    public string Profile { get; set; } = "";
}

public sealed class BotKeepRequest : IRequestData
{
    public string Map { get; set; } = "";
    public List<KeptBot> Bots { get; set; } = [];
}

public sealed class BotKeepResponse
{
    public bool Ok { get; set; } = true;
    public List<KeptBot> Bots { get; set; } = [];
}

/// <summary>The living bots of a map between the raids (author 2026-12-05), one file per profile and map beside the kept loot (a WIPE of the map removes it).</summary>
public static class ProBotKeep
{
    private const int Most = 40;

    private static string FilePath(MongoId sessionId, string map)
    {
        var safe = new string(map.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '_').ToArray());
        var folder = System.IO.Path.Combine(ProLog.Folder, "persistentloot", sessionId.ToString());
        Directory.CreateDirectory(folder);
        return System.IO.Path.Combine(folder, safe + ".bots.json");
    }

    public static BotKeepResponse Save(MongoId sessionId, BotKeepRequest request)
    {
        if (ProMapBake.Active(sessionId))
        {
            return new BotKeepResponse(); // the bake raid keeps nothing
        }

        try
        {
            var bots = (request.Bots ?? []).Where(b => b.Profile.Length > 0).Take(Most).ToList();
            File.WriteAllText(FilePath(sessionId, request.Map), System.Text.Json.JsonSerializer.Serialize(bots));
            ProLog.Info("TEST bot persistence: " + bots.Count + " bot(s) of " + request.Map + " kept.");
            return new BotKeepResponse();
        }
        catch (Exception e)
        {
            ProLog.Error("bot keep save", e);
            return new BotKeepResponse { Ok = false };
        }
    }

    public static BotKeepResponse Load(MongoId sessionId, BotKeepRequest request)
    {
        if (ProMapBake.Active(sessionId))
        {
            return new BotKeepResponse { Bots = [] }; // the bake raid has no bots
        }

        try
        {
            var file = FilePath(sessionId, request.Map);
            var bots = File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<List<KeptBot>>(File.ReadAllText(file)) ?? [] : [];
            return new BotKeepResponse { Bots = bots };
        }
        catch (Exception e)
        {
            ProLog.Error("bot keep load", e);
            return new BotKeepResponse { Ok = false };
        }
    }
}
