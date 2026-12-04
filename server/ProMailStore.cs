using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

/// <summary>The saved messages of a profile (a file mail\{profile}.json beside the DLL).</summary>
public sealed class MailData
{
    public Dictionary<string, Dialogue> Dialogues { get; set; } = new();
}

/// <summary>
/// The messages, kept by the server in a file of its own (author 2026-12-02: "auch die Nachrichten komplett auf dem Server"). Around every request of the mail window the saved conversations are put
/// into the profile (Attach), the request works on the profile as always, and afterwards every conversation of the profile is taken out again into the file (Detach). Between the requests the profile
/// holds only what SPT delivered meanwhile (a trader's message, a reward): it is the inbox and is swept into the file with the next request. The first time a profile is seen, its messages are taken over
/// (migration: the file is written and read back before the profile is emptied).
/// </summary>
public static class ProMailStore
{
    private static readonly object Gate = new();

    internal static ProfileHelper? Profiles;
    internal static IServiceProvider? Services;
    private static readonly HashSet<string> Waiting = new();

    /// <summary>A message was sent to this profile: it is swept into the file in a moment.</summary>
    internal static void Schedule(MongoId sessionId)
    {
        var key = sessionId.ToString();
        lock (Waiting)
        {
            if (!Waiting.Add(key))
            {
                return; // a sweep is waiting already
            }
        }

        Task.Run(async () =>
        {
            await Task.Delay(1500);
            lock (Waiting)
            {
                Waiting.Remove(key);
            }

            try
            {
                if (Profiles != null && Services != null)
                {
                    Around(sessionId, Profiles, Services, "sweep", () => true);
                }
            }
            catch (Exception e)
            {
                ProLog.Error("mail sweep", e);
            }
        });
    }

    private static readonly string[] Prefixes = ["/pro/mail/", "/pro/builds/"]; // the builds list looks into the parcels of the messages
    private static readonly Dictionary<string, string> Written = new();

    /// <summary>The routes of the mod; those of the mail window run inside Around.</summary>
    public static List<RouteAction> Wrap(ProfileHelper profiles, IServiceProvider services, IEnumerable<RouteAction> routes)
    {
        var result = new List<RouteAction>();
        foreach (var route in routes)
        {
            if (!Prefixes.Any(p => route.url.StartsWith(p, StringComparison.Ordinal)))
            {
                result.Add(route);
                continue;
            }

            var inner = route.action;
            result.Add(new RouteAction(route.url, (url, info, session, body, token) =>
            {
                var done = default(ValueTask<object>);
                Around(session, profiles, services, route.url, () =>
                {
                    done = inner(url, info, session, body, token);
                    if (!done.IsCompleted)
                    {
                        done.AsTask().GetAwaiter().GetResult(); // the mail handlers answer at once; this only guards the Detach
                    }

                    return true;
                });
                return done;
            }, route.bodyType));
        }

        return result;
    }

    private static string FileOf(string profileId) => System.IO.Path.Combine(ProLog.Folder, "mail", profileId + ".json");

    private static void Around(MongoId sessionId, ProfileHelper profiles, IServiceProvider services, string url, Func<bool> work)
    {
        lock (Gate)
        {
            var profile = profiles.GetFullProfile(sessionId);
            var json = services.GetService(typeof(JsonUtil)) as JsonUtil;
            var id = profile?.ProfileInfo?.ProfileId?.ToString() ?? sessionId.ToString();
            if (profile == null || json == null)
            {
                work();
                return;
            }

            var data = Load(id, profile, json);
            Attach(profile, data);
            try
            {
                work();
            }
            finally
            {
                Detach(profile, id, data, json, url);
            }
        }
    }

    private static MailData Load(string id, SptProfile profile, JsonUtil json)
    {
        var file = FileOf(id);
        try
        {
            if (File.Exists(file))
            {
                return json.Deserialize<MailData>(File.ReadAllText(file)) ?? new MailData();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("mail: reading " + file, e);
        }

        // migration: the conversations of the profile become the file of this mod
        var data = new MailData();
        foreach (var entry in profile.DialogueRecords ?? new Dictionary<MongoId, Dialogue>())
        {
            if (entry.Value != null)
            {
                data.Dialogues[entry.Key.ToString()] = entry.Value;
            }
        }

        var saved = Write(file, data, json);
        var check = saved ? json.Deserialize<MailData>(File.ReadAllText(file)) : null;
        ProLog.Info("TEST mail: " + data.Dialogues.Count + " conversation(s) with " + data.Dialogues.Values.Sum(d => d.Messages?.Count ?? 0) + " message(s) were taken over into " + file + " (read back: " + (check?.Dialogues.Count ?? -1) + ") - ok.");
        return data;
    }

    /// <summary>Writes the file when its content changed; true when the file holds the data now (the profile may then let go of it).</summary>
    private static bool Write(string file, MailData data, JsonUtil json)
    {
        try
        {
            var text = json.Serialize(data) ?? "{}";
            if (Written.TryGetValue(file, out var last) && last == text && File.Exists(file))
            {
                return true;
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            var back = File.ReadAllText(file);
            if (back != text)
            {
                return false;
            }

            Written[file] = text;
            return true;
        }
        catch (Exception e)
        {
            ProLog.Error("mail: writing " + file, e);
            return false;
        }
    }

    /// <summary>The saved conversations go into the profile; where the profile has the same conversation already (SPT added a message meanwhile) the messages are joined.</summary>
    private static void Attach(SptProfile profile, MailData data)
    {
        profile.DialogueRecords ??= new Dictionary<MongoId, Dialogue>();
        foreach (var pair in data.Dialogues)
        {
            var key = new MongoId(pair.Key);
            if (!profile.DialogueRecords.TryGetValue(key, out var existing) || existing == null)
            {
                profile.DialogueRecords[key] = pair.Value;
                continue;
            }

            // the same conversation in both: the messages of the file first, then the new ones of the profile that the file does not know
            var known = new HashSet<string>((pair.Value.Messages ?? []).Select(m => m.Id.ToString()));
            var joined = new List<Message>(pair.Value.Messages ?? []);
            joined.AddRange((existing.Messages ?? []).Where(m => !known.Contains(m.Id.ToString())));
            pair.Value.Messages = joined;
            pair.Value.New = Math.Max(pair.Value.New ?? 0, existing.New ?? 0);
            pair.Value.AttachmentsNew = Math.Max(pair.Value.AttachmentsNew ?? 0, existing.AttachmentsNew ?? 0);
            profile.DialogueRecords[key] = pair.Value;
        }
    }

    /// <summary>Everything the profile holds goes into the file, and the profile holds nothing.</summary>
    private static void Detach(SptProfile profile, string id, MailData data, JsonUtil json, string url)
    {
        var records = profile.DialogueRecords;
        if (records == null)
        {
            return;
        }

        data.Dialogues.Clear();
        foreach (var entry in records)
        {
            if (entry.Value != null)
            {
                data.Dialogues[entry.Key.ToString()] = entry.Value;
            }
        }

        // the profile lets go of the conversations only when the file holds them (a failed write keeps them where they are)
        if (Write(FileOf(id), data, json))
        {
            records.Clear();
        }
    }
}

/// <summary>
/// New messages are taken in at once (author 2026-12-02): SPT sends every message through <c>MailSendService.SendMessageToPlayer</c>; a moment after it (SPT may still add to the conversation
/// in the same call) the profile is swept into the file, so a message never waits in the profile for the next request of the mail window.
/// </summary>
public sealed class MailSendSweepPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SPTarkov.Server.Core.Services.Commerce.MailSendService), "SendMessageToPlayer");

    [PatchPostfix]
    public static void Postfix(SPTarkov.Server.Core.Models.Spt.Dialog.SendMessageDetails messageDetails)
    {
        try
        {
            ProMailStore.Schedule(messageDetails.RecipientId);
        }
        catch (Exception e)
        {
            ProLog.Error("mail sweep", e);
        }
    }
}

/// <summary>Turns the sweep on once the server has started.</summary>
[SPTarkov.DI.Annotations.Injectable(TypePriority = 100000)]
public class ProMailStoreStart(ProfileHelper profiles, IServiceProvider services) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ProMailStore.Profiles = profiles;
            ProMailStore.Services = services;
            ProStations.Json = services.GetService(typeof(JsonUtil)) as JsonUtil;
            ProProduction.Json = ProStations.Json;
            ProGameClock.Profiles = profiles;
            new HideoutTickPatch().Enable();
            ProLog.Info("Hideout: the update of the hideout runs on raid time (credited by the hours of the raids and of sleeping).");
            new MailSendSweepPatch().Enable();
            ProLog.Info("Mail: new messages are taken into the file of the mod a moment after they are sent.");
        }
        catch (Exception e)
        {
            ProLog.Error("mail sweep start", e);
        }

        return Task.CompletedTask;
    }
}
