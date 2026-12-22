using System.Text.Json;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class VexPoint
{
    public string Map { get; set; } = "";
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

public sealed class VexFile
{
    /// <summary>Points set by hand in the debug menu.</summary>
    public List<VexPoint> Points { get; set; } = [];

    /// <summary>The points the mod lays at the vehicle exits by itself that were deleted, as "map|exit name".</summary>
    public List<string> Off { get; set; } = [];

    /// <summary>The points at the vehicle exits as a client found them in the scene (author 2026-12-13): the world map and the transit editor show them for every map.</summary>
    public List<VexPoint> Seen { get; set; } = [];
}

public sealed class VexRequest : IRequestData
{
    /// <summary>add (a point by hand), delete (one by hand), off (a point at an exit is deleted), on (it comes back).</summary>
    public string Kind { get; set; } = "";
    public string Map { get; set; } = "";
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }

    /// <summary>Kind seen: the exit points of the map as found in the scene.</summary>
    public List<VexPoint> List { get; set; } = [];
}

public sealed class VexResponse : ProResponse
{
    public List<VexPoint> Points { get; set; } = [];
    public List<string> Off { get; set; } = [];
    public List<VexPoint> Seen { get; set; } = [];
    public bool Admin { get; set; }
}

/// <summary>
/// The V-Ex points (author 2026-12-13): a zone of 2 x 2 m at the vehicle exit of every map but Terminal, with fast travel and delivery, found by walking into it and then on the map. The
/// client lays them at the exits it finds in the scene; here only what the debug menu changed is kept, for the whole server: points set by hand and the exit points that were deleted.
/// </summary>
public static class ProVexPoints
{
    private static string FilePath => System.IO.Path.Combine(ProLog.Folder, "vexpoints.json");
    private static readonly object FileLock = new();

    private static VexFile Read()
    {
        lock (FileLock)
        {
            try
            {
                return File.Exists(FilePath) ? JsonSerializer.Deserialize<VexFile>(File.ReadAllText(FilePath)) ?? new VexFile() : new VexFile();
            }
            catch (Exception e)
            {
                ProLog.Error("vex points read", e);
                return new VexFile();
            }
        }
    }

    private static void Write(VexFile data)
    {
        lock (FileLock)
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static VexResponse Reply(VexFile data, bool admin) => new() { Ok = true, Points = data.Points, Off = data.Off, Seen = data.Seen, Admin = admin };

    public static VexResponse Info(MongoId sessionId, ProfileHelper profiles)
    {
        try
        {
            return Reply(Read(), ProAdmin.Allowed(sessionId, profiles));
        }
        catch (Exception e)
        {
            return new VexResponse().Failed("vex points info", e);
        }
    }

    private static VexResponse Seen(MongoId sessionId, VexRequest request, ProfileHelper profiles)
    {
        var map = (request.Map ?? "").Trim().ToLowerInvariant();
        if (map.Length == 0)
        {
            return new VexResponse { Error = "Map is needed" };
        }

        var data = Read();
        data.Seen.RemoveAll(p => p.Map == map);
        foreach (var p in request.List ?? [])
        {
            if (!string.IsNullOrWhiteSpace(p.Key))
            {
                data.Seen.Add(new VexPoint { Map = map, Key = p.Key, Title = p.Title ?? "", X = p.X, Y = p.Y, Z = p.Z });
            }
        }

        Write(data);
        ProLog.Info("TEST vex points seen: " + map + " has " + data.Seen.Count(p => p.Map == map) + " exit point(s), " + data.Seen.Count + " on all maps - ok.");
        return Reply(data, ProAdmin.Allowed(sessionId, profiles));
    }

    public static VexResponse Set(MongoId sessionId, VexRequest request, ProfileHelper profiles)
    {
        try
        {
            if (request.Kind == "seen")
            {
                return Seen(sessionId, request, profiles); // what the scene has: every player may tell it
            }

            if (!ProAdmin.Allowed(sessionId, profiles))
            {
                return new VexResponse { Error = "Only an admin may change the V-Ex points (Admins in pro.json)." };
            }

            var map = (request.Map ?? "").Trim().ToLowerInvariant();
            var key = (request.Key ?? "").Trim();
            if (map.Length == 0 || key.Length == 0)
            {
                return new VexResponse { Error = "Map and key are needed" };
            }

            var data = Read();
            switch (request.Kind)
            {
                case "add":
                    data.Points.RemoveAll(p => p.Map == map && p.Key == key);
                    data.Points.Add(new VexPoint { Map = map, Key = key, Title = request.Title ?? "", X = request.X, Y = request.Y, Z = request.Z });
                    break;
                case "delete":
                    data.Points.RemoveAll(p => p.Map == map && p.Key == key);
                    break;
                case "off":
                    if (!data.Off.Contains(map + "|" + key))
                    {
                        data.Off.Add(map + "|" + key);
                    }

                    break;
                case "on":
                    data.Off.Remove(map + "|" + key);
                    break;
                default:
                    return new VexResponse { Error = "Unknown kind " + request.Kind };
            }

            Write(data);
            ProLog.Info("TEST vex point: " + request.Kind + " " + key + " on " + map + " (" + data.Points.Count + " set by hand, " + data.Off.Count + " exit point(s) deleted) - ok.");
            return Reply(data, true);
        }
        catch (Exception e)
        {
            return new VexResponse().Failed("vex points set", e);
        }
    }
}
