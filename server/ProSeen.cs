using System.Text.Json;
using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

public sealed class SeenRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>The location id of the raid (bigmap, woods ...).</summary>
    public string Map { get; set; } = "";
    /// <summary>Containers and bodies the player searched (their ids in the game world).</summary>
    public List<string> Ids { get; set; } = [];
}

/// <summary>
/// What the player has searched (author 2026-11-27): the containers and bodies he looked into stay known between raids, as long as the kept loot of the map stays (the Outlines then do not mark
/// them again). When the map is generated anew (loot older than Loot Stays Hours, or Persistent Loot off) the list of that map is cleared. Kept per profile in seen/<profile>.json.
/// </summary>
public static class ProSeen
{
    private static readonly object Gate = new();

    private static string FileOf(string profile) => System.IO.Path.Combine(ProLog.Folder, "seen", profile + ".json");

    private static Dictionary<string, List<string>> Load(string profile)
    {
        try
        {
            var file = FileOf(profile);
            if (File.Exists(file))
            {
                return JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(file)) ?? new();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("seen read", e);
        }

        return new();
    }

    private static void Save(string profile, Dictionary<string, List<string>> data)
    {
        var file = FileOf(profile);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(data));
    }

    public static object Get(MongoId sessionId, SeenRequest request)
    {
        lock (Gate)
        {
            var data = Load(sessionId.ToString());
            return new { Ok = true, Ids = data.TryGetValue(request.Map.ToLowerInvariant(), out var ids) ? ids : new List<string>() };
        }
    }

    public static object Add(MongoId sessionId, SeenRequest request)
    {
        try
        {
            lock (Gate)
            {
                var profile = sessionId.ToString();
                var data = Load(profile);
                var key = request.Map.ToLowerInvariant();
                var list = data.TryGetValue(key, out var existing) ? existing : (data[key] = []);
                var added = request.Ids.Where(i => !string.IsNullOrEmpty(i) && !list.Contains(i)).ToList();
                list.AddRange(added);
                if (added.Count > 0)
                {
                    Save(profile, data);
                    ProLog.Trace("TEST seen: " + added.Count + " searched container(s) or body(ies) of " + key + " kept (" + list.Count + " in all) - ok.");
                }

                return new { Ok = true };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("seen add", e);
            return new { Ok = false };
        }
    }

    /// <summary>Containers that got new things are not searched any more.</summary>
    public static object Remove(MongoId sessionId, SeenRequest request)
    {
        try
        {
            lock (Gate)
            {
                var profile = sessionId.ToString();
                var data = Load(profile);
                if (data.TryGetValue(request.Map.ToLowerInvariant(), out var list) && list.RemoveAll(request.Ids.Contains) > 0)
                {
                    Save(profile, data);
                }

                return new { Ok = true };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("seen remove", e);
            return new { Ok = false };
        }
    }

    /// <summary>The map is generated anew: nothing on it is searched.</summary>
    /// <summary>Clears the searched things of every map whose name matches (the wipe of the kept loot of a map).</summary>
    public static void ClearWhere(string profile, Func<string, bool> match)
    {
        try
        {
            lock (Gate)
            {
                var data = Load(profile);
                var gone = data.Keys.Where(match).ToList();
                if (gone.Count > 0)
                {
                    foreach (var name in gone)
                    {
                        data.Remove(name);
                    }

                    Save(profile, data);
                    ProLog.Info("Seen: the searched things of " + string.Join(", ", gone) + " were cleared (wipe).");
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("seen clear", e);
        }
    }

    public static void Clear(string profile, string map)
    {
        try
        {
            lock (Gate)
            {
                var data = Load(profile);
                if (data.Remove(map.ToLowerInvariant()))
                {
                    Save(profile, data);
                    ProLog.Info("Seen: the searched containers of " + map + " were cleared (the map is generated anew).");
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("seen clear", e);
        }
    }
}
