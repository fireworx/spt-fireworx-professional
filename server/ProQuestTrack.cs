using System.Text.Json;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class QuestTrackRequest : IRequestData
{
    /// <summary>The quest to change; empty only asks for the list.</summary>
    public string Id { get; set; } = "";
    public bool Tracked { get; set; } = true;
}

public sealed class QuestTrackResponse
{
    public bool Ok { get; set; } = true;
    public List<string> Untracked { get; set; } = [];
}

/// <summary>
/// TRACK per quest (author 2026-12-05): an untracked quest gives no markers and its items are not in the needs list or on the wishlist. Kept per profile in questtrack\{profile}.json.
/// </summary>
public static class ProQuestTrack
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<string>> Lists = new();

    private static string FileOf(MongoId sessionId) => System.IO.Path.Combine(ProLog.Folder, "questtrack", sessionId + ".json");

    private static HashSet<string> Of(MongoId sessionId)
    {
        var key = sessionId.ToString();
        if (Lists.TryGetValue(key, out var known))
        {
            return known;
        }

        var set = new HashSet<string>();
        try
        {
            if (File.Exists(FileOf(sessionId)))
            {
                set = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(FileOf(sessionId))) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Error("quest track load", e);
        }

        return Lists[key] = set;
    }

    internal static bool Tracked(MongoId sessionId, string questId)
    {
        lock (Gate)
        {
            return !Of(sessionId).Contains(questId);
        }
    }

    public static QuestTrackResponse Set(MongoId sessionId, QuestTrackRequest request)
    {
        lock (Gate)
        {
            var set = Of(sessionId);
            try
            {
                if (request.Id.Length > 0 && (request.Tracked ? set.Remove(request.Id) : set.Add(request.Id)))
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FileOf(sessionId))!);
                    File.WriteAllText(FileOf(sessionId), JsonSerializer.Serialize(set));
                    ProLog.Info("TEST quest track: " + request.Id + (request.Tracked ? " is tracked again" : " is not tracked") + " (" + set.Count + " untracked) - ok.");
                }
            }
            catch (Exception e)
            {
                ProLog.Error("quest track", e);
                return new QuestTrackResponse { Ok = false, Untracked = set.ToList() };
            }

            return new QuestTrackResponse { Untracked = set.ToList() };
        }
    }
}
