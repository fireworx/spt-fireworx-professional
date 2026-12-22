using System.Diagnostics;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

/// <summary>
/// The virtual stash (TODO 21, notes/PLAN-Gridsystem.md): the stash of a profile is held by the server in memory (JSON file stash\{profile}\items.json behind it), not in the profile of the game. Around every
/// request that touches items the items are put below the stash container of the profile (Attach), the request works on the profile as always, and afterwards everything below the stash container is taken
/// out again (Detach). Between the requests the stash of the profile is empty and is the inbox: what the game or SPT delivers into it (purchases, rewards, raid end) is swept into the virtual stash with the next
/// request. The file is written when something changed: after a request that changes things (not a list/info request) and whenever the sweep found new items.
/// </summary>
public static class ProStashStore
{
    private static readonly object Gate = new();

    private sealed class State
    {
        public List<Item> Items = [];
        public HashSet<string> Ids = [];
    }

    private static readonly Dictionary<string, State> States = new();

    /// <summary>Set by a request that changed places of the stash without being a changing route (ProStash.Settle gave items a new place): the file is written at its end (author 2026-12-12).</summary>
    internal static bool Dirty;

    private static readonly string[] Prefixes =
    [
        "/pro/stash", "/pro/hideout/", "/pro/station/", "/pro/cultist/", "/pro/generator/", "/pro/gym/", "/pro/scavcase/", "/pro/stands/", "/pro/rest/", "/pro/repair/",
        "/pro/unpack", "/pro/weapontable/", "/pro/keyring/", "/pro/mapcase/", "/pro/builds/", "/pro/needs", "/pro/wishcraft/", "/pro/trade", "/pro/mail/", "/pro/rentstash/",
        "/pro/quest/rewards", "/pro/keys", "/pro/keepcase/", "/pro/raidledger/", "/pro/gear/",
    ];

    private static readonly HashSet<string> ReadOnly = ["list", "info", "overview", "ready", "recipes", "kits", "price", "count", "all", "regen", "needs", "state", "last", "rate", "keys", "discover", "read", "taken", "tidy", "delete", "send", "set", "sleep", "board", "kill", "accept", "export", "sync", "get", "add", "power", "candidates", "propose", "weaponwish"];

    private static bool Needs(string url) => url.StartsWith("/pro/", StringComparison.Ordinal) && !url.EndsWith("/regen", StringComparison.Ordinal) && Prefixes.Any(p => url.StartsWith(p, StringComparison.Ordinal));

    private static bool Changes(string url) => !ReadOnly.Contains(url[(url.LastIndexOf('/') + 1)..]);

    /// <summary>The routes of the mod; those that touch items run inside Around.</summary>
    public static List<RouteAction> Wrap(ProfileHelper profiles, IServiceProvider services, HideoutTable table, IEnumerable<RouteAction> routes)
    {
        var result = new List<RouteAction>();
        foreach (var route in routes)
        {
            if (!Needs(route.url))
            {
                result.Add(route);
                continue;
            }

            var inner = route.action;
            var mutating = Changes(route.url);
            result.Add(new RouteAction(route.url, (url, info, session, body, token) =>
            {
                var done = default(ValueTask<object>);
                Around(session, profiles, services, table, route.url, mutating, () =>
                {
                    done = inner(url, info, session, body, token);
                    if (!done.IsCompleted)
                    {
                        done.AsTask().GetAwaiter().GetResult(); // the handlers of the mod answer at once; this only guards the Detach
                    }

                    return true;
                });
                return done;
            }, route.bodyType));
        }

        return result;
    }

    private static string FileOf(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "stash", ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown", "items.json");

    private static T Around<T>(MongoId sessionId, ProfileHelper profiles, IServiceProvider services, HideoutTable table, string url, bool mutating, Func<T> work)
    {
        lock (Gate)
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var json = services.GetService(typeof(JsonUtil)) as JsonUtil;
            var stash = pmc?.Inventory?.Stash?.ToString();
            if (pmc?.Inventory?.Items == null || json == null || stash == null)
            {
                return work();
            }

            var id = ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown";
            var state = Load(id, pmc, json);
            var clock = Stopwatch.StartNew();
            Attach(pmc, state);
            var attached = clock.ElapsedMilliseconds;
            try
            {
                return work();
            }
            finally
            {
                Detach(pmc, stash, state, mutating, json, attached, clock, url);
            }
        }
    }

    private static State Load(string id, PmcData pmc, JsonUtil json)
    {
        if (States.TryGetValue(id, out var known))
        {
            return known;
        }

        var state = new State();
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                state.Items = json.Deserialize<StandData>(File.ReadAllText(file))?.Items ?? [];
                ProLog.Info("Virtual stash: " + state.Items.Count + " item(s) read from " + file + ".");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stash store load", e);
        }

        state.Ids = new HashSet<string>(state.Items.Select(i => i.Id.ToString()));
        States[id] = state;
        return state;
    }

    private static void Attach(PmcData pmc, State state)
    {
        var items = pmc.Inventory!.Items!;
        var have = new HashSet<string>(items.Select(i => i.Id.ToString()));
        foreach (var item in state.Items)
        {
            if (have.Add(item.Id.ToString()))
            {
                items.Add(item);
            }
        }
    }

    private static void Detach(PmcData pmc, string stash, State state, bool mutating, JsonUtil json, long attached, Stopwatch clock, string url)
    {
        try
        {
            var items = pmc.Inventory!.Items!;
            var children = items.Where(i => i.ParentId != null).ToLookup(i => i.ParentId!);
            var below = new List<Item>();
            var queue = new Queue<string>();
            queue.Enqueue(stash);
            while (queue.Count > 0)
            {
                foreach (var child in children[queue.Dequeue()])
                {
                    below.Add(child);
                    queue.Enqueue(child.Id.ToString());
                }
            }

            var ids = new HashSet<string>(below.Select(i => i.Id.ToString()));
            var swept = ids.Count(x => !state.Ids.Contains(x));
            var removed = state.Ids.Count(x => !ids.Contains(x));
            var first = !File.Exists(FileOf(pmc)) && below.Count > 0;
            if (first)
            {
                BackUp(pmc);
            }

            // every item that comes into the stash counts as found in raid (author 2026-11-27, to be safe for quests that ask for it)
            var marked = 0;
            foreach (var item in below)
            {
                if (item.Upd?.SpawnedInSession != true)
                {
                    item.Upd ??= new Upd();
                    item.Upd.SpawnedInSession = true;
                    marked++;
                }
            }

            if (marked > 0)
            {
                ProLog.Info("Virtual stash: " + marked + " item(s) marked as found in raid.");
            }

            state.Items = below;
            state.Ids = ids;
            items.RemoveAll(i => ids.Contains(i.Id.ToString()));
            var dirty = Dirty;
            Dirty = false;
            if (mutating || swept > 0 || removed > 0 || first || marked > 0 || dirty)
            {
                var file = FileOf(pmc);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                File.WriteAllText(file, json.Serialize(new StandData { Items = below }) ?? "{}");
                ProLog.Info("TEST virtual stash (" + url + "): " + below.Count + " item(s), " + swept + " swept in, " + removed + " gone, written (attach " + attached + " ms, all " + clock.ElapsedMilliseconds + " ms) - ok.");
            }
            else if (clock.ElapsedMilliseconds > 50)
            {
                ProLog.Info("Virtual stash: a read request took " + clock.ElapsedMilliseconds + " ms (" + below.Count + " items).");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stash store detach", e);
        }
    }

    /// <summary>The first time a profile's stash goes into the file: the profile file is copied once.</summary>
    private static void BackUp(PmcData pmc)
    {
        try
        {
            var id = ProHideout.Prop(pmc, "Id")?.ToString();
            var profile = System.IO.Path.Combine(AppContext.BaseDirectory, "user", "profiles", id + ".json");
            var folder = System.IO.Path.GetDirectoryName(FileOf(pmc))!;
            Directory.CreateDirectory(folder);
            if (File.Exists(profile))
            {
                File.Copy(profile, System.IO.Path.Combine(folder, "profile-before-stash-store.json"), true);
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stash store backup", e);
        }
    }
}
