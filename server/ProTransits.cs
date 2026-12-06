using System.Text.Json;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using Professional.Server.Core.Config;
using Professional.Server.Core.Services;
using Professional.Shared.Data;
using Professional.Shared.Definitions;
using Professional.Shared.Enums;
using Professional.Shared.Models;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace Professional.Server;

/// <summary>A change to the transits of the mod, kept in transits.json: a new transit, a moved one (same id), or a deleted one.</summary>
/// <summary>An item a way asks for (author 2026-11-26: the transit editor sets what is needed to use a way): the player must carry <see cref="Count"/> of the item with this template.</summary>
public sealed class TransitNeed
{
    public string Tpl { get; set; } = "";
    public int Count { get; set; } = 1;
}

public sealed class TransitNeedsRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Id { get; set; } = "";
    public List<TransitNeed> Needs { get; set; } = [];
}

public sealed class TransitChange
{
    public string Id { get; set; } = "";
    /// <summary>The map the transit leaves from, as a raid name (Customs, Woods, ...).</summary>
    public string Map { get; set; } = "";
    public string Dest { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    /// <summary>The way back is expected (a transit on the destination map to here).</summary>
    public bool TwoWay { get; set; }
    public bool Deleted { get; set; }
    /// <summary>The zone's width and depth in metres, 0 = the usual.</summary>
    public float Size { get; set; }
    /// <summary>What the way needs (items to carry); null = as the shipped data (nothing), an empty list = nothing.</summary>
    public List<TransitNeed>? Needs { get; set; }
    /// <summary>The arrival of this way alone (author 2026-12-05: several ways between the same two maps, each with its own end); null = the arrival of the pair of maps.</summary>
    public ArrivalPlace? Arrival { get; set; }
}

public sealed class ArrivalPlace
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    /// <summary>The way ends at a random player spawn point of the map.</summary>
    public bool Random { get; set; }
}

/// <summary>Where the player arrives on the destination map when he comes from another map.</summary>
public sealed class ArrivalChange
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    /// <summary>The place follows the departure of the transit back (set when that is placed); an arrival set by hand is not Auto and stays.</summary>
    public bool Auto { get; set; }
    /// <summary>Random arrival (author 2026-11-26): no place is forced, the game puts the player on one of the player spawn points of the map (a different one each time).</summary>
    public bool Random { get; set; }
}

/// <summary>A transit point without a way (author 2026-11-29): kept when its transit is deleted, so that it can be linked again.</summary>
public sealed class TransitSpot
{
    public string Id { get; set; } = "";
    /// <summary>The short name of the map (customs, woods ...).</summary>
    public string Map { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    public float Size { get; set; }
}

/// <summary>The editor's point request: no id = a new free point; the id of a free point or of a transit = its zone gets this size.</summary>
public sealed class TransitPointRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Id { get; set; } = "";
    public string Map { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    public float Size { get; set; }
}

public sealed class TransitFile
{
    public List<TransitSpot> Spots { get; set; } = [];
    public List<TransitChange> Transits { get; set; } = [];
    public List<ArrivalChange> Arrivals { get; set; } = [];
}

public sealed class TransitInfo
{
    public string Id { get; set; } = "";
    public string Map { get; set; } = "";
    public string Dest { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    public float Size { get; set; }
    /// <summary>Changed or made by an admin (not only the shipped data).</summary>
    public bool Own { get; set; }
    public bool TwoWay { get; set; }
    /// <summary>There is an arrival point on the destination map for the way from here.</summary>
    public bool HasArrival { get; set; }
    /// <summary>The way ends at a random player spawn point of the map (no place of its own).</summary>
    public bool Random { get; set; }
    /// <summary>There is a transit on the destination map back to this map.</summary>
    public bool HasReturn { get; set; }
    /// <summary>Where the way ends on the destination map (with HasArrival).</summary>
    public float AX { get; set; }
    public float AY { get; set; }
    public float AZ { get; set; }
    /// <summary>The items the way needs.</summary>
    public List<TransitNeed> Needs { get; set; } = [];
}

public sealed class TransitLink
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
}

public sealed class TransitLinksResponse
{
    public bool Ok { get; set; }
    /// <summary>The ways that exist now, one per transit (from the map it leaves to the map it leads to).</summary>
    public List<TransitLink> Links { get; set; } = [];
    /// <summary>Ways of the shipped data that were deleted and have no transit any more.</summary>
    public List<TransitLink> Removed { get; set; } = [];
    /// <summary>The transit points with their places (the departure on the map it leaves, the arrival on the map it leads to), for the world map.</summary>
    public List<TransitInfo> Points { get; set; } = [];
}

public sealed class TransitSetRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>Empty: a new transit; else the transit to move.</summary>
    public string Id { get; set; } = "";
    /// <summary>The end of this way; null keeps what it has.</summary>
    public ArrivalPlace? Arrival { get; set; }
    public string Map { get; set; } = "";
    public string Dest { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    public bool TwoWay { get; set; }
}

public sealed class TransitDeleteRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>A transit (its point stays as a free one), or a free point (id starting with SPOT_).</summary>
    public string Id { get; set; } = "";
    /// <summary>Remove the point as well: the transit is deleted and no free point stays.</summary>
    public bool WithPoint { get; set; }
}

public sealed class TransitArrivalRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
    public bool Random { get; set; }
}

public sealed class TransitResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
    public List<TransitInfo> Transits { get; set; } = [];
    public List<TransitSpot> Spots { get; set; } = [];
}

/// <summary>After the exfils are in place: the changes of the admins are applied to the shipped transits.</summary>
[Injectable(TypePriority = OnLoadOrder.PostLoad + 150)]
public sealed class ProTransitsLoader : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        ProTransits.ApplyAll();
        return Task.CompletedTask;
    }
}

/// <summary>
/// Transits that an admin can move, delete and make (OFFEN 7, author 2026-11-26, notes/PLAN-Transits.md): the shipped transits (config/exfils) stay as they are, the changes are kept in
/// transits.json next to the server mod for the whole server and applied at the start and at once at run time. The position of the admin and his direction give the place.
/// </summary>
public sealed class SpawnPointInfo
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
}

public sealed class SpawnPointsResponse
{
    public bool Ok { get; set; }
    /// <summary>The player spawn points (PMC) of each map, by the add-on's short name of the map (customs, woods, laboratory ...).</summary>
    public Dictionary<string, List<SpawnPointInfo>> Maps { get; set; } = new();
    public string? Error { get; set; }
}
public static class ProTransits
{
    private static readonly object FileLock = new();
    private static string FilePath => System.IO.Path.Combine(ProLog.Folder, "transits.json");

    private static TransitFile Read()
    {
        lock (FileLock)
        {
            try
            {
                if (!File.Exists(FilePath))
                {
                    ProDefaults.Restore("network_default.json", FilePath);
                }

                return File.Exists(FilePath) ? JsonSerializer.Deserialize<TransitFile>(File.ReadAllText(FilePath)) ?? new TransitFile() : new TransitFile();
            }
            catch (Exception e)
            {
                ProLog.Error("transits read", e);
                return new TransitFile();
            }
        }
    }

    private static void Write(TransitFile data)
    {
        lock (FileLock)
        {
            File.WriteAllText(FilePath, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    /// <summary>The raid of a short map name (customs, woods, ...) or of a raid name.</summary>
    private static RaidLocation RaidOf(string map)
    {
        var location = ProDoorBinds.LocationOf(map);
        var raid = ProLocations.NormaliseMapName(location ?? map);
        // Factory is two maps (day and night): its short name belongs to the day map, the night map gets the same transits (Variants)
        return raid == RaidLocation.Nil && string.Equals(map, "factory", StringComparison.OrdinalIgnoreCase) ? RaidLocation.FactoryDay : raid;
    }

    private static IEnumerable<RaidLocation> Variants(RaidLocation raid) =>
        raid == RaidLocation.FactoryDay || raid == RaidLocation.FactoryNight ? new[] { RaidLocation.FactoryDay, RaidLocation.FactoryNight } : new[] { raid };

    private static string KeyOf(RaidLocation raid) => ProDebugTravel.KeyOf(raid) ?? raid.ToString();

    public static void ApplyAll()
    {
        try
        {
            var data = Read();
            AddShipped(data);
            foreach (var change in data.Transits)
            {
                ApplyTransit(change);
            }

            foreach (var arrival in data.Arrivals)
            {
                ApplyArrival(arrival);
            }

            ProLog.Info("Transits: " + data.Transits.Count + " change(s) and " + data.Arrivals.Count + " arrival(s) of the admins applied.");
            ProHideoutExits.ApplyAll(); // after the arrivals of the admins: the native exits lead to the hideout door
        }
        catch (Exception e)
        {
            ProLog.Error("transits apply", e);
        }
    }

    /// <summary>
    /// Transits that an update ships in the default network reach a server that has its own copy of it (author 2026-11-29): those whose id the copy does not have are added. What was changed
    /// or deleted stays as it is (a deleted one is kept in the copy, marked as deleted, so it does not come back).
    /// </summary>
    private static void AddShipped(TransitFile data)
    {
        try
        {
            var shipped = ProDefaults.Path("network_default.json");
            if (shipped == null)
            {
                return;
            }

            var have = new HashSet<string>(data.Transits.Select(t => t.Id), StringComparer.OrdinalIgnoreCase);
            var added = (JsonSerializer.Deserialize<TransitFile>(File.ReadAllText(shipped))?.Transits ?? []).Where(t => !have.Contains(t.Id)).ToList();
            if (added.Count == 0)
            {
                return;
            }

            data.Transits.AddRange(added);
            Write(data);
            ProLog.Info("TEST network update: " + added.Count + " transit(s) of the shipped network added (" + string.Join(", ", added.Select(t => t.Map + " > " + t.Dest)) + ") - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("network update", e);
        }
    }

    internal static void ApplyTransitChange(TransitChange change) => ApplyTransit(change);
    internal static void ApplyArrivalChange(ArrivalChange arrival) => ApplyArrival(arrival);

    internal static void RemoveTransitOn(RaidLocation raid, string id)
    {
        if (ExfilsConfig.Maps.TryGetValue(raid, out var entry))
        {
            entry.Transits.RemoveAll(x => string.Equals(x.Identifier, id, StringComparison.OrdinalIgnoreCase));
        }

        ExfilService.RemoveCustomExfil(raid, id);
    }

    /// <summary>The ways that have an arrival of their own, by their id.</summary>
    internal static readonly Dictionary<string, ArrivalPlace> OwnArrivals = new(StringComparer.OrdinalIgnoreCase);

    private static void ApplyTransit(TransitChange change)
    {
        if (change.Deleted || change.Arrival == null)
        {
            OwnArrivals.Remove(change.Id);
        }
        else
        {
            OwnArrivals[change.Id] = change.Arrival;
        }

        foreach (var raid in Variants(ProLocations.NormaliseMapName(change.Map)))
        {
            ApplyTransitOn(raid, change);
        }
    }

    private static void ApplyTransitOn(RaidLocation raid, TransitChange change)
    {
        if (raid == RaidLocation.Nil || !ExfilsConfig.Maps.TryGetValue(raid, out var entry))
        {
            return;
        }

        entry.Transits.RemoveAll(t => string.Equals(t.Identifier, change.Id, StringComparison.OrdinalIgnoreCase));
        if (change.Deleted)
        {
            ExfilService.RemoveCustomExfil(raid, change.Id);
            return;
        }

        var shipped = ShippedCopy(raid, change.Id);
        var exfil = shipped ?? new CustomExfil { Identifier = change.Id, IsTransit = true, Description = "Transit to " + Friendly(change.Dest), ExfiltrationTime = 15f };
        exfil.IsTransit = true;
        // the game's name of the location (bigmap, RezervBase, TarkovStreets ...), as the shipped transits have it: the short name ("Reserve", "Customs") does not resolve and the transit was dropped at the start
        var destRaid = ProLocations.NormaliseMapName(change.Dest);
        exfil.DestinationLocation = destRaid != RaidLocation.Nil && ProLocations.InverseLookupTable.TryGetValue(destRaid, out var dbNames) && dbNames.Count > 0 ? dbNames[0] : change.Dest;
        exfil.Description = "Transit to " + Friendly(change.Dest);
        if (change.Needs != null)
        {
            exfil.Requirements = change.Needs.Where(n => !string.IsNullOrWhiteSpace(n.Tpl))
                .Select(n => new CustomExtractRequirementDefinition { Type = CustomExfilRequirementType.HasItem, Id = n.Tpl, Count = Math.Max(1, n.Count) }).ToList();
        }

        exfil.X = change.X;
        exfil.Y = change.Y;
        exfil.Z = change.Z;
        exfil.RotationY = change.R;
        if (change.Size > 0f)
        {
            exfil.Size = change.Size;
        }

        entry.Transits.Add(exfil);
        ExfilService.AddCustomExfils(raid, [exfil], []);
    }

    // the shipped definition of a transit (its time, its template and so on) is kept when only the place changes
    private static readonly Dictionary<string, CustomExfil> Shipped = new(StringComparer.OrdinalIgnoreCase);

    private static CustomExfil? ShippedCopy(RaidLocation raid, string id)
    {
        if (ExfilsConfig.Maps.TryGetValue(raid, out var entry))
        {
            var found = entry.Transits.FirstOrDefault(t => string.Equals(t.Identifier, id, StringComparison.OrdinalIgnoreCase));
            if (found != null)
            {
                Shipped[id] = found;
            }
        }

        return Shipped.TryGetValue(id, out var original)
            ? new CustomExfil
            {
                Identifier = original.Identifier, DisplayName = original.DisplayName, IsTransit = true, TemplateTransitId = original.TemplateTransitId, TransitPointId = original.TransitPointId,
                DestinationLocation = original.DestinationLocation, AccessKeysSourceLocation = original.AccessKeysSourceLocation, Description = original.Description, Side = original.Side,
                ExfiltrationTime = original.ExfiltrationTime, ActivateAfterSeconds = original.ActivateAfterSeconds, IsActive = original.IsActive, Events = original.Events,
                HideIfNoKey = original.HideIfNoKey, Requirements = original.Requirements, Size = original.Size,
            }
            : null;
    }

    private static void ApplyArrival(ArrivalChange arrival)
    {
        var from = ProLocations.NormaliseMapName(arrival.From);
        var to = ProLocations.NormaliseMapName(arrival.To);
        if (from != RaidLocation.Nil && to != RaidLocation.Nil)
        {
            foreach (var f in Variants(from))
            {
                foreach (var t in Variants(to))
                {
                    if (arrival.Random)
                    {
                        StaticTransitionsConfig.SetRandom(f, t);
                    }
                    else
                    {
                        StaticTransitionsConfig.SetSpawn(f, t, new ManualSpawnPoint { X = arrival.X, Y = arrival.Y, Z = arrival.Z, Rotation = arrival.R });
                    }
                }
            }
        }
    }

    /// <summary>The name of a map as the player knows it (Factory, Ground Zero, Streets of Tarkov ...), for the description of a transit.</summary>
    private static string Friendly(string dest)
    {
        var raid = ProLocations.NormaliseMapName(dest);
        return raid switch
        {
            RaidLocation.FactoryDay or RaidLocation.FactoryNight => "Factory",
            RaidLocation.GroundZero => "Ground Zero",
            RaidLocation.Streets => "Streets of Tarkov",
            RaidLocation.Nil => dest,
            _ => raid.ToString()
        };
    }

    private static List<TransitInfo> Infos(TransitFile data)
    {
        var all = new List<TransitInfo>();
        foreach (var pair in ExfilsConfig.Maps)
        {
            if (pair.Key == RaidLocation.FactoryNight)
            {
                continue; // the same transits as the day map
            }

            foreach (var transit in pair.Value.Transits)
            {
                var dest = ProLocations.NormaliseMapName(transit.DestinationLocation);
                var change = data.Transits.FirstOrDefault(c => string.Equals(c.Id, transit.Identifier, StringComparison.OrdinalIgnoreCase));
                all.Add(new TransitInfo
                {
                    Id = transit.Identifier,
                    Map = KeyOf(pair.Key),
                    Dest = KeyOf(dest),
                    X = transit.X,
                    Y = transit.Y,
                    Z = transit.Z,
                    R = transit.RotationY,
                    Size = transit.Size,
                    Own = change != null,
                    TwoWay = change?.TwoWay ?? false,
                    HasArrival = StaticTransitionsConfig.GetSpawn(pair.Key, dest) != null || StaticTransitionsConfig.IsRandom(pair.Key, dest),
                    Random = StaticTransitionsConfig.IsRandom(pair.Key, dest),
                    Needs = transit.Requirements.Where(r => r.Type == CustomExfilRequirementType.HasItem).Select(r => new TransitNeed { Tpl = r.Id, Count = r.Count }).ToList(),
                });
                var spawn = StaticTransitionsConfig.GetSpawn(pair.Key, dest);
                if (OwnArrivals.TryGetValue(transit.Identifier, out var own))
                {
                    all[^1].HasArrival = true;
                    all[^1].Random = own.Random;
                    (all[^1].AX, all[^1].AY, all[^1].AZ) = own.Random ? (0f, 0f, 0f) : (own.X, own.Y, own.Z);
                }
                else if (spawn != null)
                {
                    all[^1].AX = (float)spawn.X;
                    all[^1].AY = (float)spawn.Y;
                    all[^1].AZ = (float)spawn.Z;
                }
                else if (!string.IsNullOrEmpty(transit.ConnectedIdentifier))
                {
                    // a shipped transit ends at the exit of the other map it is connected to (no place of its own): that is its end (a point that the game sends to a connected exit worked and was
                    // taken for one without an end, author 2026-11-28: the transit to Streets under the bridge did nothing)
                    var connected = ExfilService.GetCustomExfils(dest).FirstOrDefault(x => x.Identifier == transit.ConnectedIdentifier);
                    if (connected != null)
                    {
                        all[^1].HasArrival = true;
                        all[^1].AX = connected.X;
                        all[^1].AY = connected.Y;
                        all[^1].AZ = connected.Z;
                    }
                }
            }
        }

        foreach (var info in all)
        {
            info.HasReturn = all.Any(o => o.Map == info.Dest && o.Dest == info.Map);
        }

        return all;
    }

    /// <summary>The ways between the maps (for the fast travel of every player, not only admins).</summary>
    /// <summary>The official player spawn points of the maps (author 2026-11-26): a map nothing leads to can be entered at one of them, set as the arrival of a way in the debug mode of the world map.</summary>
    public static SpawnPointsResponse Spawns()
    {
        var response = new SpawnPointsResponse();
        try
        {
            var table = ReflectionUtil.GetService<LocationTable>();
            foreach (var raid in Enum.GetValues<RaidLocation>())
            {
                if (raid == RaidLocation.Nil || raid == RaidLocation.FactoryNight)
                {
                    continue;
                }

                var location = table == null ? null : ExfilService.LocationOfRaid(table, raid);
                var list = location?.Base?.SpawnPointParams?
                    .Where(sp => sp.Position != null
                                 && (sp.Categories?.Any(c => string.Equals(c, "Player", StringComparison.OrdinalIgnoreCase)) ?? false)
                                 && (sp.Sides?.Any(s => string.Equals(s, "All", StringComparison.OrdinalIgnoreCase) || string.Equals(s, "Pmc", StringComparison.OrdinalIgnoreCase)) ?? false))
                    .Select(sp => new SpawnPointInfo { X = sp.Position!.Value.X, Y = sp.Position!.Value.Y, Z = sp.Position!.Value.Z, R = (float)(sp.Rotation ?? 0) })
                    .ToList();
                if (list != null && list.Count > 0)
                {
                    response.Maps[KeyOf(raid)] = list;
                }
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("transit spawns", e);
            response.Error = e.Message;
        }

        return response;
    }
    /// <summary>A way counts for the players only when it has both ends, the point where it starts and the place where it ends (author 2026-11-28); the points without an arrival stay in Points for the debug map.</summary>
    public static TransitLinksResponse Links()
    {
        var data = Read();
        var active = Infos(data);
        var response = new TransitLinksResponse { Ok = true, Links = active.Where(t => t.HasArrival).Select(t => new TransitLink { From = t.Map, To = t.Dest }).Distinct().ToList(), Points = active };
        foreach (var change in data.Transits.Where(c => c.Deleted))
        {
            var from = KeyOf(ProLocations.NormaliseMapName(change.Map));
            var to = KeyOf(ProLocations.NormaliseMapName(change.Dest));
            if (!active.Any(t => t.Map == from && t.Dest == to))
            {
                response.Removed.Add(new TransitLink { From = from, To = to });
            }
        }

        return response;
    }

    public static TransitResponse List(MongoId sessionId, ProfileHelper profiles)
    {
        if (!ProAdmin.Allowed(sessionId, profiles))
        {
            return new TransitResponse { Error = "not allowed" };
        }

        var data = Read();
        return new TransitResponse { Ok = true, Transits = Infos(data), Spots = data.Spots };
    }

    public static TransitResponse Set(MongoId sessionId, TransitSetRequest request, ProfileHelper profiles)
    {
        var response = new TransitResponse();
        try
        {
            if (!ProAdmin.Allowed(sessionId, profiles))
            {
                response.Error = "Only an admin may change transits (Admins in pro.json).";
                return response;
            }

            var from = RaidOf(request.Map);
            var to = RaidOf(request.Dest);
            if (from == RaidLocation.Nil || to == RaidLocation.Nil || from == to)
            {
                response.Error = "The map and the destination must be two different maps.";
                return response;
            }

            var data = Read();
            var id = string.IsNullOrEmpty(request.Id) ? "PRO_CT_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant() : request.Id;
            var existing = data.Transits.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));
            if (existing == null)
            {
                existing = new TransitChange { Id = id };
                data.Transits.Add(existing);
            }

            existing.Map = from.ToString();
            existing.Dest = to.ToString();
            existing.X = request.X;
            existing.Y = request.Y;
            existing.Z = request.Z;
            existing.R = request.R;
            existing.TwoWay = request.TwoWay;
            existing.Deleted = false;
            if (request.Arrival != null)
            {
                existing.Arrival = request.Arrival; // not given (MOVE): the way keeps the end it has
            }
            if (existing.Size <= 0f)
            {
                // made from a free point: its zone keeps that point's size
                var spot = data.Spots.FirstOrDefault(p => p.Map == KeyOf(from) && Math.Abs(p.X - request.X) < 3f && Math.Abs(p.Z - request.Z) < 3f);
                existing.Size = spot?.Size ?? 0f;
            }

            ApplyTransit(existing);

            // a pair places its points: the departure of the one is the arrival of the other (unless that arrival was set by hand or comes with the shipped data)
            var partner = ExfilsConfig.Maps.TryGetValue(to, out var toEntry) ? toEntry.Transits.FirstOrDefault(t => ProLocations.NormaliseMapName(t.DestinationLocation) == from) : null;
            if (existing.Arrival == null)
            {
            AutoArrival(data, from, to, partner == null ? null : new ArrivalChange { X = partner.X, Y = partner.Y, Z = partner.Z, R = partner.RotationY });
            AutoArrival(data, to, from, new ArrivalChange { X = request.X, Y = request.Y, Z = request.Z, R = request.R });
            }
            Write(data);
            ProLog.Info("TEST transit: " + (string.IsNullOrEmpty(request.Id) ? "made" : "moved") + " " + id + " " + from + " -> " + to + (request.TwoWay ? " (two ways)" : " (one way)") + " by " + sessionId + " - ok.");
            response.Ok = true;
            response.Transits = Infos(data);
            response.Message = id;
        }
        catch (Exception e)
        {
            ProLog.Error("transit set", e);
            response.Error = (e.InnerException ?? e).Message;
        }

        return response;
    }

    public static TransitResponse Point(MongoId sessionId, TransitPointRequest request, ProfileHelper profiles)
    {
        var response = new TransitResponse();
        try
        {
            if (!ProAdmin.Allowed(sessionId, profiles))
            {
                response.Error = "Only an admin may change transits (Admins in pro.json).";
                return response;
            }

            var size = Math.Clamp(request.Size, 1f, 10f);
            var data = Read();
            if (string.IsNullOrEmpty(request.Id))
            {
                var raid = RaidOf(request.Map);
                if (raid == RaidLocation.Nil)
                {
                    response.Error = "This map has no transits.";
                    return response;
                }

                data.Spots.Add(new TransitSpot { Id = "SPOT_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), Map = KeyOf(raid), X = request.X, Y = request.Y, Z = request.Z, R = request.R, Size = size });
            }
            else if (data.Spots.FirstOrDefault(p => p.Id == request.Id) is { } spot)
            {
                spot.Size = size;
            }
            else
            {
                var raid = ExfilsConfig.Maps.FirstOrDefault(p => p.Value.Transits.Any(t => string.Equals(t.Identifier, request.Id, StringComparison.OrdinalIgnoreCase))).Key;
                if (raid == RaidLocation.Nil)
                {
                    response.Error = "No such transit.";
                    return response;
                }

                var change = data.Transits.FirstOrDefault(c => string.Equals(c.Id, request.Id, StringComparison.OrdinalIgnoreCase));
                if (change == null)
                {
                    // a shipped one that was never changed: the change says where it is, else it would be put to the middle of the map
                    var now = ExfilsConfig.Maps[raid].Transits.First(t => string.Equals(t.Identifier, request.Id, StringComparison.OrdinalIgnoreCase));
                    change = new TransitChange { Id = request.Id, Map = raid.ToString(), Dest = ProLocations.NormaliseMapName(now.DestinationLocation).ToString(), X = now.X, Y = now.Y, Z = now.Z, R = now.RotationY };
                    data.Transits.Add(change);
                }

                change.Size = size;
                ApplyTransit(change);
            }

            Write(data);
            ProLog.Info("TEST transit: " + (string.IsNullOrEmpty(request.Id) ? "free point added" : "size of " + request.Id) + " " + size + " m - ok.");
            response.Ok = true;
            response.Transits = Infos(data);
            response.Spots = data.Spots;
        }
        catch (Exception e)
        {
            ProLog.Error("transit point", e);
            response.Error = (e.InnerException ?? e).Message;
        }

        return response;
    }

    // sets the arrival for the way from -> to to the given place, only when none was set by hand and the shipped data has none
    private static void AutoArrival(TransitFile data, RaidLocation from, RaidLocation to, ArrivalChange? place)
    {
        if (place == null)
        {
            return;
        }

        var current = data.Arrivals.FirstOrDefault(a => ProLocations.NormaliseMapName(a.From) == from && ProLocations.NormaliseMapName(a.To) == to);
        if (current != null && !current.Auto)
        {
            return;
        }

        if (current == null && (StaticTransitionsConfig.GetSpawn(from, to) != null || StaticTransitionsConfig.IsRandom(from, to)))
        {
            return; // the shipped data has it
        }

        if (current == null)
        {
            current = new ArrivalChange { From = from.ToString(), To = to.ToString(), Auto = true };
            data.Arrivals.Add(current);
        }

        current.X = place.X;
        current.Y = place.Y;
        current.Z = place.Z;
        current.R = place.R;
        ApplyArrival(current);
    }

    /// <summary>The items a way needs (set in the transit editor): saved in the change of the transit and applied to it at once; an empty list takes the need away.</summary>
    public static TransitResponse Needs(MongoId sessionId, TransitNeedsRequest request, ProfileHelper profiles)
    {
        var response = new TransitResponse();
        try
        {
            if (!ProAdmin.Allowed(sessionId, profiles))
            {
                response.Error = "Only an admin may change transits (Admins in pro.json).";
                return response;
            }

            var raid = ExfilsConfig.Maps.FirstOrDefault(p => p.Value.Transits.Any(t => string.Equals(t.Identifier, request.Id, StringComparison.OrdinalIgnoreCase))).Key;
            if (raid == RaidLocation.Nil)
            {
                response.Error = "No such transit.";
                return response;
            }

            var data = Read();
            var exfil = ExfilsConfig.Maps[raid].Transits.First(t => string.Equals(t.Identifier, request.Id, StringComparison.OrdinalIgnoreCase));
            var change = data.Transits.FirstOrDefault(c => string.Equals(c.Id, request.Id, StringComparison.OrdinalIgnoreCase));
            if (change == null)
            {
                // a shipped transit: a change that keeps its place and only adds the need
                change = new TransitChange
                {
                    Id = request.Id, Map = raid.ToString(), Dest = ProLocations.NormaliseMapName(exfil.DestinationLocation).ToString(),
                    X = exfil.X, Y = exfil.Y, Z = exfil.Z, R = exfil.RotationY,
                };
                data.Transits.Add(change);
            }

            change.Needs = request.Needs.Where(n => !string.IsNullOrWhiteSpace(n.Tpl)).Select(n => new TransitNeed { Tpl = n.Tpl, Count = Math.Max(1, n.Count) }).ToList();
            ApplyTransit(change);
            Write(data);
            ProLog.Info("TEST transit: needs of " + request.Id + " on " + raid + " set to " + (change.Needs.Count == 0 ? "nothing" : string.Join(", ", change.Needs.Select(n => n.Count + " x " + n.Tpl))) + " by " + sessionId + " - ok.");
            response.Ok = true;
            response.Transits = Infos(data);
        }
        catch (Exception e)
        {
            ProLog.Error("transit needs", e);
            response.Error = (e.InnerException ?? e).Message;
        }

        return response;
    }

    public static TransitResponse ResetNetwork(MongoId sessionId, ProfileHelper profiles)
    {
        var response = new TransitResponse();
        try
        {
            if (!ProAdmin.Allowed(sessionId, profiles))
            {
                response.Error = "Only an admin may reset the network (Admins in pro.json).";
                return response;
            }

            lock (FileLock)
            {
                if (!ProDefaults.Restore("network_default.json", FilePath))
                {
                    Write(new TransitFile());
                }
            }

            var doors = ProDoorBinds.ResetTraders();
            response.Ok = true;
            response.Message = "The default network is back: " + Read().Transits.Count(t => !t.Deleted) + " transit(s) and " + doors + " door(s) with traders. It takes effect when the server starts the next time.";
            ProLog.Info("TEST network reset: transits.json and the trader doors are the shipped default again by " + sessionId + " - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("network reset", e);
            response.Error = "The reset failed (see the server log).";
        }

        return response;
    }

    public static TransitResponse Delete(MongoId sessionId, TransitDeleteRequest request, ProfileHelper profiles)
    {
        var response = new TransitResponse();
        try
        {
            if (!ProAdmin.Allowed(sessionId, profiles))
            {
                response.Error = "Only an admin may change transits (Admins in pro.json).";
                return response;
            }

            if (request.Id.StartsWith("SPOT_", StringComparison.Ordinal))
            {
                var kept = Read();
                kept.Spots.RemoveAll(p => p.Id == request.Id);
                Write(kept);
                ProLog.Info("TEST transit: free point " + request.Id + " removed - ok.");
                response.Ok = true;
                response.Transits = Infos(kept);
                response.Spots = kept.Spots;
                return response;
            }

            var raid = ExfilsConfig.Maps.FirstOrDefault(p => p.Value.Transits.Any(t => string.Equals(t.Identifier, request.Id, StringComparison.OrdinalIgnoreCase))).Key;
            if (raid == RaidLocation.Nil)
            {
                response.Error = "No such transit.";
                return response;
            }

            var data = Read();
            var existing = data.Transits.FirstOrDefault(c => string.Equals(c.Id, request.Id, StringComparison.OrdinalIgnoreCase));
            var shippedOnly = existing == null;
            var removed = ExfilsConfig.Maps[raid].Transits.First(t => string.Equals(t.Identifier, request.Id, StringComparison.OrdinalIgnoreCase));
            var change = existing ?? new TransitChange { Id = request.Id, Map = raid.ToString(), Dest = ProLocations.NormaliseMapName(removed.DestinationLocation).ToString() };
            change.Deleted = true;
            if (existing == null)
            {
                data.Transits.Add(change);
            }

            ApplyTransit(change);
            // the place of the transit: kept as a free point, or taken away with it
            var map = KeyOf(raid);
            bool Here(TransitSpot p) => p.Map == map && Math.Abs(p.X - removed.X) < 3f && Math.Abs(p.Z - removed.Z) < 3f;
            if (request.WithPoint)
            {
                data.Spots.RemoveAll(Here);
            }
            else if ((removed.X != 0f || removed.Z != 0f) && !data.Spots.Any(Here))
            {
                data.Spots.Add(new TransitSpot { Id = "SPOT_" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant(), Map = map, X = removed.X, Y = removed.Y, Z = removed.Z, R = removed.RotationY, Size = removed.Size });
            }

            Write(data);
            response.Spots = data.Spots;
            ProLog.Info("TEST transit: " + (request.WithPoint ? "point and way " : "way (the point stays) ") + "deleted " + request.Id + " on " + raid + (shippedOnly ? " (a shipped one)" : "") + " by " + sessionId + " - ok.");
            response.Ok = true;
            response.Transits = Infos(data);
        }
        catch (Exception e)
        {
            ProLog.Error("transit delete", e);
            response.Error = (e.InnerException ?? e).Message;
        }

        return response;
    }

    public static TransitResponse Arrival(MongoId sessionId, TransitArrivalRequest request, ProfileHelper profiles)
    {
        var response = new TransitResponse();
        try
        {
            if (!ProAdmin.Allowed(sessionId, profiles))
            {
                response.Error = "Only an admin may change transits (Admins in pro.json).";
                return response;
            }

            var from = RaidOf(request.From);
            var to = RaidOf(request.To);
            if (from == RaidLocation.Nil || to == RaidLocation.Nil || from == to)
            {
                response.Error = "The two maps must be different maps.";
                return response;
            }

            var data = Read();
            var arrival = data.Arrivals.FirstOrDefault(a => ProLocations.NormaliseMapName(a.From) == from && ProLocations.NormaliseMapName(a.To) == to);
            if (arrival == null)
            {
                arrival = new ArrivalChange { From = from.ToString(), To = to.ToString() };
                data.Arrivals.Add(arrival);
            }

            arrival.X = request.X;
            arrival.Y = request.Y;
            arrival.Z = request.Z;
            arrival.R = request.R;
            arrival.Random = request.Random;
            arrival.Auto = false;
            ApplyArrival(arrival);
            Write(data);
            ProLog.Info("TEST transit: arrival from " + from + " to " + to + " set by " + sessionId + " - ok.");
            response.Ok = true;
            response.Transits = Infos(data);
        }
        catch (Exception e)
        {
            ProLog.Error("transit arrival", e);
            response.Error = (e.InnerException ?? e).Message;
        }

        return response;
    }
}