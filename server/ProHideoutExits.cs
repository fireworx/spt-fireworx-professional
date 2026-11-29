using System.Text.Json;
using System.Text.RegularExpressions;
using Professional.Server.Core.Config;
using Professional.Server.Core.Services;
using Professional.Shared.Data;
using Professional.Shared.Enums;
using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

public sealed class NativeExit
{
    public string Name { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
}

public sealed class NativeExitsRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>The location id of the raid (bigmap, woods ...).</summary>
    public string Map { get; set; } = "";
    public List<NativeExit> Exits { get; set; } = [];
}

public sealed class NativeExitsFile
{
    /// <summary>The native exits of each map the client reported (key: raid name).</summary>
    public Dictionary<string, List<NativeExit>> Maps { get; set; } = new();
    /// <summary>Where the hideout is: the map and the place in front of its door.</summary>
    public string HideoutMap { get; set; } = "";
    public float HX { get; set; }
    public float HY { get; set; }
    public float HZ { get; set; }
    public float HR { get; set; }
}

/// <summary>
/// Every native exit of a map that is no quest exit becomes a transit to the hideout (author 2026-11-27): the client reports the places of the native exits at a raid, the server keeps them
/// (native_exits.json) and makes a transit of each (PRO_CT_HX_...) whose destination is the map of the hideout, arriving in front of the hideout door. An exit on the map of the hideout
/// itself gets none. When a quest needs the native exit, the client puts the exit back and leaves the transit out (see CustomExfilPlacementPatch).
/// </summary>
public static class ProHideoutExits
{
    public const string Prefix = "PRO_CT_HX_";
    /// <summary>Off (author 2026-11-28): the native exits are no transits to the hideout on their own any more, only what the admin links in the debug map exists. The exits are still reported (the places are kept).</summary>
    private const bool AutoTransits = false;
    private static readonly object FileLock = new();
    private static readonly HashSet<string> Applied = new(StringComparer.OrdinalIgnoreCase);
    private static string FilePath => System.IO.Path.Combine(ProLog.Folder, "native_exits.json");

    public static string Slug(string name) => Regex.Replace((name ?? "").ToLowerInvariant(), "[^a-z0-9]+", "");

    private static NativeExitsFile Read()
    {
        lock (FileLock)
        {
            try
            {
                return File.Exists(FilePath) ? JsonSerializer.Deserialize<NativeExitsFile>(File.ReadAllText(FilePath)) ?? new NativeExitsFile() : new NativeExitsFile();
            }
            catch (Exception e)
            {
                ProLog.Error("native exits read", e);
                return new NativeExitsFile();
            }
        }
    }

    private static void Write(NativeExitsFile data)
    {
        lock (FileLock)
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    /// <summary>The hideout moved (or is known): its map and the place in front of the door; the transits follow.</summary>
    public static void SetHideout(string locationId, float x, float y, float z, float yaw)
    {
        try
        {
            var data = Read();
            var raid = ProLocations.NormaliseMapName(locationId);
            if (raid == RaidLocation.Nil)
            {
                return;
            }

            var same = data.HideoutMap == raid.ToString() && Math.Abs(data.HX - x) < 0.05f && Math.Abs(data.HY - y) < 0.05f && Math.Abs(data.HZ - z) < 0.05f;
            if (same)
            {
                return;
            }

            data.HideoutMap = raid.ToString();
            data.HX = x;
            data.HY = y;
            data.HZ = z;
            data.HR = yaw;
            Write(data);
            Rebuild(data);
        }
        catch (Exception e)
        {
            ProLog.Error("native exits hideout", e);
        }
    }

    public static string Report(NativeExitsRequest request)
    {
        try
        {
            var raid = ProLocations.NormaliseMapName(request.Map);
            if (raid == RaidLocation.Nil || request.Exits.Count == 0)
            {
                return "{\"ok\":false}";
            }

            var data = Read();
            var key = raid.ToString();
            var known = data.Maps.TryGetValue(key, out var list) ? list : (data.Maps[key] = []);
            var added = 0;
            foreach (var exit in request.Exits.Where(e => !string.IsNullOrWhiteSpace(e.Name)))
            {
                if (!known.Any(k => Slug(k.Name) == Slug(exit.Name)))
                {
                    known.Add(exit);
                    added++;
                }
            }

            if (added > 0)
            {
                if (string.IsNullOrEmpty(data.HideoutMap))
                {
                    var door = ProDoorBinds.DefaultHideoutState();
                    data.HideoutMap = ProLocations.NormaliseMapName(door.Map).ToString();
                    data.HX = door.X ?? 0f;
                    data.HY = door.Y ?? 0f;
                    data.HZ = door.Z ?? 0f;
                    data.HR = door.R ?? 0f;
                }

                Write(data);
                ProLog.Info("TEST native exits: " + added + " new native exit(s) of " + key + " reported (" + known.Count + " known), made into transits to the hideout on " + data.HideoutMap + " - ok.");
                Rebuild(data);
            }

            return "{\"ok\":true,\"added\":" + added + "}";
        }
        catch (Exception e)
        {
            ProLog.Error("native exits report", e);
            return "{\"ok\":false}";
        }
    }

    /// <summary>At the start: the transits of the exits known so far.</summary>
    public static void ApplyAll() => Rebuild(Read());

    private static IEnumerable<RaidLocation> Variants(RaidLocation raid) =>
        raid == RaidLocation.FactoryDay || raid == RaidLocation.FactoryNight ? new[] { RaidLocation.FactoryDay, RaidLocation.FactoryNight } : new[] { raid };

    private static void Rebuild(NativeExitsFile data)
    {
        try
        {
            var hideout = ProLocations.NormaliseMapName(data.HideoutMap);
            var hideoutVariants = hideout == RaidLocation.Nil ? new HashSet<RaidLocation>() : new HashSet<RaidLocation>(Variants(hideout));
            var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var count = 0;
            foreach (var pair in data.Maps)
            {
                var map = ProLocations.NormaliseMapName(pair.Key);
                if (map == RaidLocation.Nil || hideout == RaidLocation.Nil || hideoutVariants.Contains(map))
                {
                    continue;
                }

                foreach (var exit in AutoTransits ? pair.Value : new List<NativeExit>())
                {
                    var id = Prefix + Slug(exit.Name);
                    var change = new TransitChange { Id = id, Map = map.ToString(), Dest = hideout.ToString(), X = exit.X, Y = exit.Y, Z = exit.Z, R = exit.R };
                    ProTransits.ApplyTransitChange(change);
                    foreach (var variant in Variants(map))
                    {
                        wanted.Add(variant + "|" + id);
                    }

                    count++;
                }

                if (AutoTransits) ProTransits.ApplyArrivalChange(new ArrivalChange { From = map.ToString(), To = hideout.ToString(), X = data.HX, Y = data.HY, Z = data.HZ, R = data.HR });
            }

            // exits of a map that is the hideout map now (the hideout moved there): their transits go
            foreach (var old in Applied.Where(a => !wanted.Contains(a)).ToList())
            {
                var parts = old.Split('|');
                if (Enum.TryParse<RaidLocation>(parts[0], out var raid))
                {
                    ProTransits.RemoveTransitOn(raid, parts[1]);
                }
            }

            Applied.Clear();
            foreach (var w in wanted)
            {
                Applied.Add(w);
            }

            ProLog.Info("Native exits: " + count + " transit(s) to the hideout on " + data.HideoutMap + " in place.");
        }
        catch (Exception e)
        {
            ProLog.Error("native exits rebuild", e);
        }
    }
}
