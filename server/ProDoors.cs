using System.Text.Json;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

/// <summary>A locked door the player has looked at: shown on the map of DynamicMaps from then on (author 2026-11-25: kept on the server, per profile).</summary>
public sealed class KnownDoor
{
    public string Map { get; set; } = "";
    public string Key { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

public sealed class DoorsRequest : IRequestData
{
    /// <summary>Doors to add (the file of an older version is sent that way too); null or empty: only the list is asked for.</summary>
    public List<KnownDoor>? Add { get; set; }
}

public sealed class DoorsResponse : ProResponse
{
    public List<KnownDoor> Doors { get; set; } = [];
}

public static class ProDoors
{
    private static string FileOf(string profile) => System.IO.Path.Combine(ProLog.Folder, "knowndoors", profile + ".json");

    /// <summary>The doors the profile has seen.</summary>
    internal static List<KnownDoor> Known(string profile) => Read(profile);

    private static List<KnownDoor> Read(string profile)
    {
        try
        {
            var file = FileOf(profile);
            return File.Exists(file) ? JsonSerializer.Deserialize<List<KnownDoor>>(File.ReadAllText(file)) ?? [] : [];
        }
        catch (Exception e)
        {
            ProLog.Error("doors read", e);
            return [];
        }
    }

    /// <summary>The known doors of the profile; the doors in the request are added first (a door within 2 m of a known one with the same key counts as the same).</summary>
    public static DoorsResponse Handle(MongoId sessionId, DoorsRequest request)
    {
        var response = new DoorsResponse();
        try
        {
            var profile = sessionId.ToString();
            var doors = Read(profile);
            var changed = false;
            foreach (var add in request.Add ?? [])
            {
                if (string.IsNullOrWhiteSpace(add.Map) || string.IsNullOrWhiteSpace(add.Key))
                {
                    continue;
                }

                var same = doors.FirstOrDefault(d => d.Map == add.Map && d.Key == add.Key && (d.X - add.X) * (d.X - add.X) + (d.Z - add.Z) * (d.Z - add.Z) < 4f);
                if (same == null)
                {
                    doors.Add(add);
                    changed = true;
                }
                else if (same.Y == 0f && add.Y != 0f)
                {
                    same.Y = add.Y; // a door of the first version gets its height
                    changed = true;
                }
            }

            if (changed)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FileOf(profile))!);
                File.WriteAllText(FileOf(profile), JsonSerializer.Serialize(doors));
                ProLog.Info("Doors: " + doors.Count + " known door(s) kept for the map.");
            }

            response.Doors = doors;
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("doors", e);
        }

        return response;
    }
}