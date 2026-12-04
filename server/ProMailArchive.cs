using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class MailIdsRequest : IRequestData
{
    public List<string> Ids { get; set; } = [];
    /// <summary>True takes the messages out of the archive again.</summary>
    public bool Undo { get; set; }
}

public sealed class MailIdsResponse
{
    public bool Ok { get; set; }
    public int Count { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// The archive of the messages (author 2026-12-02): a message without items can be put into the archive, out of the inbox; only in the archive it can be deleted. The archive is a list of message ids in a file of
/// the mod (mail\{profile}.archive.json), the messages themselves stay in the mail file.
/// </summary>
public static class ProMailArchive
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<string>> Cache = new();

    private static string FileOf(string profileId) => System.IO.Path.Combine(ProLog.Folder, "mail", profileId + ".archive.json");

    private static HashSet<string> Load(string profileId)
    {
        if (Cache.TryGetValue(profileId, out var known))
        {
            return known;
        }

        var set = new HashSet<string>();
        try
        {
            var file = FileOf(profileId);
            if (File.Exists(file))
            {
                set = System.Text.Json.JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(file)) ?? new HashSet<string>();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("mail archive: reading", e);
        }

        Cache[profileId] = set;
        return set;
    }

    private static void Save(string profileId, HashSet<string> set)
    {
        try
        {
            var file = FileOf(profileId);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(set));
        }
        catch (Exception e)
        {
            ProLog.Error("mail archive: writing", e);
        }
    }

    private static IEnumerable<SPTarkov.Server.Core.Models.Eft.Profile.Dialogue> Dialogues(SPTarkov.Server.Core.Models.Eft.Profile.SptProfile? profile)
    {
        if (profile?.DialogueRecords == null)
        {
            yield break;
        }

        foreach (var dialogue in profile.DialogueRecords.Values)
        {
            if (dialogue != null)
            {
                yield return dialogue;
            }
        }
    }

    private static string IdOf(MongoId sessionId, ProfileHelper profiles) => profiles.GetFullProfile(sessionId)?.ProfileInfo?.ProfileId?.ToString() ?? sessionId.ToString();

    public static bool Contains(string profileId, string messageId)
    {
        lock (Gate)
        {
            return Load(profileId).Contains(messageId);
        }
    }

    public static string ProfileId(MongoId sessionId, ProfileHelper profiles) => IdOf(sessionId, profiles);

    /// <summary>Puts messages without items into the archive (or takes them out again).</summary>
    public static MailIdsResponse Archive(MongoId sessionId, MailIdsRequest request, ProfileHelper profiles)
    {
        var response = new MailIdsResponse();
        try
        {
            var profile = profiles.GetFullProfile(sessionId);
            var id = IdOf(sessionId, profiles);
            var wanted = new HashSet<string>(request.Ids ?? []);
            lock (Gate)
            {
                var set = Load(id);
                foreach (var dialogue in Dialogues(profile))
                {
                    foreach (var message in dialogue?.Messages ?? [])
                    {
                        if (message == null || !wanted.Contains(message.Id.ToString()))
                        {
                            continue;
                        }

                        if (request.Undo)
                        {
                            if (set.Remove(message.Id.ToString()))
                            {
                                response.Count++;
                            }
                        }
                        else if ((message.Items?.Data?.Count ?? 0) == 0 && set.Add(message.Id.ToString()))
                        {
                            response.Count++;
                        }
                    }
                }

                Save(id, set);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("mail archive", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>Deletes messages that are in the archive (and have no items).</summary>
    public static MailIdsResponse Delete(MongoId sessionId, MailIdsRequest request, ProfileHelper profiles)
    {
        var response = new MailIdsResponse();
        try
        {
            var profile = profiles.GetFullProfile(sessionId);
            var id = IdOf(sessionId, profiles);
            var wanted = new HashSet<string>(request.Ids ?? []);
            lock (Gate)
            {
                var set = Load(id);
                foreach (var dialogue in Dialogues(profile))
                {
                    if (dialogue?.Messages == null)
                    {
                        continue;
                    }

                    var removed = dialogue.Messages.RemoveAll(m => m != null && wanted.Contains(m.Id.ToString()) && set.Contains(m.Id.ToString()) && (m.Items?.Data?.Count ?? 0) == 0);
                    response.Count += removed;
                }

                foreach (var gone in wanted)
                {
                    set.Remove(gone);
                }

                Save(id, set);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("mail delete messages", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
