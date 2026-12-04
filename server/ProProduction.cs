using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

/// <summary>
/// The productions of the hideout (crafts in progress, the scav case, the cultist circle, the endless ones of the water collector and the bitcoin farm) kept by this mod in a file of its own
/// (production\{profile}.json beside the DLL) and no longer in <c>Hideout.Production</c> of the profile (author 2026-12-02: "alles virtuell", also so that the game's own hideout does not announce finished crafts).
/// Like the stations: the first time a profile is seen the productions of the profile are taken over, then the profile's list stays empty. It is put into the profile only while the mod's routes run and
/// while SPT's hideout update runs (the code of SPT and of the mod reads and writes it there), and taken out again afterwards (the file is written when it changed).
/// </summary>
public static class ProProduction
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, Dictionary<MongoId, Production?>> Maps = new();
    private static readonly Dictionary<string, int> Depth = new();
    private static readonly Dictionary<string, string> Written = new();

    public static JsonUtil? Json;

    private static string IdOf(PmcData pmc) => ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown";

    private static string FileOf(string id) => System.IO.Path.Combine(ProLog.Folder, "production", id + ".json");

    private static Dictionary<MongoId, Production?> Load(PmcData pmc, string id)
    {
        if (Maps.TryGetValue(id, out var cached))
        {
            return cached;
        }

        var file = FileOf(id);
        Dictionary<MongoId, Production?>? map = null;
        try
        {
            if (Json != null && File.Exists(file))
            {
                map = Json.Deserialize<Dictionary<MongoId, Production?>>(File.ReadAllText(file));
            }
        }
        catch (Exception e)
        {
            ProLog.Error("production: reading " + file, e);
        }

        if (map == null)
        {
            // migration: what the profile has now becomes the file of this mod
            map = new Dictionary<MongoId, Production?>(pmc.Hideout?.Production ?? new Dictionary<MongoId, Production?>());
            Maps[id] = map;
            Save(id, map);
            ProLog.Info("TEST production: " + map.Count + " production(s) of the hideout were taken over into " + file + " - ok.");
        }

        Maps[id] = map;
        return map;
    }

    private static void Save(string id, Dictionary<MongoId, Production?> map)
    {
        if (Json == null)
        {
            return;
        }

        try
        {
            var file = FileOf(id);
            var text = Json.Serialize(map) ?? "{}";
            if (Written.TryGetValue(file, out var last) && last == text && File.Exists(file))
            {
                return;
            }

            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, text);
            Written[file] = text;
        }
        catch (Exception e)
        {
            ProLog.Error("production: writing", e);
        }
    }

    /// <summary>The productions are put into the profile (nested calls count; only the last Detach takes them out again).</summary>
    public static void Attach(PmcData pmc)
    {
        if (pmc.Hideout == null || Json == null)
        {
            return;
        }

        lock (Gate)
        {
            var id = IdOf(pmc);
            var map = Load(pmc, id);
            Depth[id] = Depth.TryGetValue(id, out var depth) ? depth + 1 : 1;
            pmc.Hideout.Production = map;
        }
    }

    public static void Detach(PmcData pmc)
    {
        if (pmc.Hideout == null || Json == null)
        {
            return;
        }

        lock (Gate)
        {
            var id = IdOf(pmc);
            if (!Maps.TryGetValue(id, out var map))
            {
                return;
            }

            var depth = (Depth.TryGetValue(id, out var d) ? d : 1) - 1;
            Depth[id] = Math.Max(0, depth);
            if (depth > 0)
            {
                return; // an outer call still works with them
            }

            // what the profile holds now is the truth (SPT may have replaced the dictionary): take it, write the file, empty the profile
            if (pmc.Hideout.Production != null && !ReferenceEquals(pmc.Hideout.Production, map))
            {
                map.Clear();
                foreach (var pair in pmc.Hideout.Production)
                {
                    map[pair.Key] = pair.Value;
                }
            }

            Save(id, map);
            pmc.Hideout.Production = new Dictionary<MongoId, Production?>();
        }
    }

    /// <summary>The routes of the mod run with the productions in the profile.</summary>
    public static List<RouteAction> Wrap(ProfileHelper profiles, IEnumerable<RouteAction> routes)
    {
        var result = new List<RouteAction>();
        foreach (var route in routes)
        {
            if (!route.url.StartsWith("/pro/", StringComparison.Ordinal))
            {
                result.Add(route);
                continue;
            }

            var inner = route.action;
            result.Add(new RouteAction(route.url, (url, info, session, body, token) =>
            {
                var pmc = profiles.GetPmcProfile(session);
                if (pmc?.Hideout == null)
                {
                    return inner(url, info, session, body, token);
                }

                Attach(pmc);
                try
                {
                    var done = inner(url, info, session, body, token);
                    if (!done.IsCompleted)
                    {
                        done.AsTask().GetAwaiter().GetResult(); // the handlers of the mod answer at once; this only guards the Detach
                    }

                    return done;
                }
                finally
                {
                    Detach(pmc);
                }
            }, route.bodyType));
        }

        return result;
    }
}
