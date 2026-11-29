using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class DiscoveryRequest : IRequestData
{
    /// <summary>The map the player stands on (the add-on's short name, e.g. "woods").</summary>
    public string? Map { get; set; }
    /// <summary>Traders the player has met on that map.</summary>
    public List<string>? Traders { get; set; }
    /// <summary>The map the player came from, when he used a transit to get here (the client checks that the two maps are linked).</summary>
    public string? From { get; set; }
    /// <summary>True when the player has just arrived on the map (it becomes the last map).</summary>
    public bool Arrive { get; set; }
    /// <summary>A transit point the player has just used, as "map:point id" (the map is the one he stands on).</summary>
    public string? Point { get; set; }
    /// <summary>The map that transit point leads to (the add-on's short name).</summary>
    public string? To { get; set; }
}

public sealed class DiscoveryDebugRequest : IRequestData
{
    /// <summary>"map", "link" ("a|b") or "trader".</summary>
    public string Kind { get; set; } = "";
    public string Id { get; set; } = "";
    /// <summary>The map of a trader that is switched on.</summary>
    public string Map { get; set; } = "";
    public bool On { get; set; }
}

public sealed class DiscoveryData
{
    /// <summary>Maps the player has been on.</summary>
    public List<string> Maps { get; set; } = [];
    /// <summary>Trader id -> the map where the player met the trader.</summary>
    public Dictionary<string, string> Traders { get; set; } = [];
    /// <summary>Maps whose name the player knows from a transit zone (not visited yet).</summary>
    public List<string> Seen { get; set; } = [];
    /// <summary>Transits that have been used, as "a|b" (names sorted).</summary>
    public List<string> Links { get; set; } = [];
    /// <summary>Transit points that have been used, as "map:point id".</summary>
    public List<string> Points { get; set; } = [];
    /// <summary>The map of the last raid.</summary>
    public string? Last { get; set; }
}

public sealed class DiscoveryResponse
{
    public bool Ok { get; set; }
    public List<string> Maps { get; set; } = [];
    public Dictionary<string, string> Traders { get; set; } = [];
    public List<string> Links { get; set; } = [];
    public List<string> Points { get; set; } = [];
    public List<string> Seen { get; set; } = [];
    public string? Last { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// What the player has discovered: the maps he has been on (they show on the fast travel map and can be travelled to) and the traders
/// he has met. Kept per profile in a file next to the other state of the add-on.
/// </summary>
public static class ProDiscovery
{
    private static string FileOf(SPTarkov.Server.Core.Models.Eft.Common.PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "discovery", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    /// <summary>The map the player starts on: known from the beginning (its transits and traders are not).</summary>
    private const string StartMap = "customs";

    private static DiscoveryData Read(SPTarkov.Server.Core.Models.Eft.Common.PmcData pmc, JsonUtil json)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                var saved = json.Deserialize<DiscoveryData>(File.ReadAllText(file)) ?? new DiscoveryData();
                if (!saved.Maps.Contains(StartMap))
                {
                    saved.Maps.Insert(0, StartMap);
                }

                return saved;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("discovery read", e);
        }

        return new DiscoveryData { Maps = [StartMap] };
    }

    /// <summary>The traders the player has met (no pseudo entries like the hideout).</summary>
    internal static List<string> KnownTraders(SPTarkov.Server.Core.Models.Eft.Common.PmcData pmc, JsonUtil json) => Read(pmc, json).Traders.Keys.ToList();

    private static DiscoveryResponse Reply(DiscoveryData data) => new() { Ok = true, Maps = data.Maps, Traders = data.Traders, Links = data.Links, Points = data.Points, Seen = data.Seen, Last = data.Last };

    public static DiscoveryResponse Info(MongoId sessionId, ProfileHelper profiles, JsonUtil json)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            ProProfileStamp.Check(pmc);
            return pmc == null ? new DiscoveryResponse { Error = "No profile" } : Reply(Read(pmc, json));
        }
        catch (Exception e)
        {
            ProLog.Error("discovery info", e);
            return new DiscoveryResponse { Error = e.Message };
        }
    }

    /// <summary>The debug menu (debug travel): a map, a transit between two maps or a trader is made known or unknown by hand, to test what depends on it.</summary>
    public static DiscoveryResponse Debug(MongoId sessionId, DiscoveryDebugRequest request, ProfileHelper profiles, JsonUtil json)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return new DiscoveryResponse { Error = "No profile" };
            }

            var data = Read(pmc, json);
            var id = (request.Id ?? "").Trim().ToLowerInvariant();
            switch ((request.Kind ?? "").ToLowerInvariant())
            {
                case "map":
                    if (request.On)
                    {
                        if (!data.Maps.Contains(id))
                        {
                            data.Maps.Add(id);
                        }
                    }
                    else
                    {
                        data.Maps.Remove(id);
                        data.Seen.Remove(id);
                    }

                    break;
                case "link":
                {
                    var halves = id.Split('|');
                    if (halves.Length != 2)
                    {
                        break;
                    }

                    var key = string.CompareOrdinal(halves[0], halves[1]) < 0 ? halves[0] + "|" + halves[1] : halves[1] + "|" + halves[0];
                    if (request.On)
                    {
                        if (!data.Links.Contains(key))
                        {
                            data.Links.Add(key);
                        }

                        foreach (var half in halves)
                        {
                            if (!data.Seen.Contains(half) && !data.Maps.Contains(half))
                            {
                                data.Seen.Add(half);
                            }
                        }
                    }
                    else
                    {
                        data.Links.Remove(key);
                        data.Points.RemoveAll(p => (p.StartsWith(halves[0] + ":", StringComparison.Ordinal) && p.EndsWith(">" + halves[1], StringComparison.Ordinal))
                            || (p.StartsWith(halves[1] + ":", StringComparison.Ordinal) && p.EndsWith(">" + halves[0], StringComparison.Ordinal)));
                    }

                    break;
                }
                case "trader":
                    if (request.On)
                    {
                        data.Traders[request.Id] = string.IsNullOrWhiteSpace(request.Map) ? StartMap : request.Map.Trim().ToLowerInvariant();
                    }
                    else
                    {
                        data.Traders.Remove(request.Id);
                    }

                    break;
            }

            var file = FileOf(pmc);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, json.Serialize(data) ?? "{}");
            ProLog.Info("Discovery (debug): " + request.Kind + " " + request.Id + " is " + (request.On ? "known" : "unknown") + " now.");
            return Reply(data);
        }
        catch (Exception e)
        {
            ProLog.Error("discovery debug", e);
            return new DiscoveryResponse { Error = e.Message };
        }
    }

    public static DiscoveryResponse Mark(MongoId sessionId, DiscoveryRequest request, ProfileHelper profiles, JsonUtil json)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return new DiscoveryResponse { Error = "No profile" };
            }

            ProProfileStamp.Check(pmc);
            var data = Read(pmc, json);
            var map = (request.Map ?? "").Trim().ToLowerInvariant();
            if (request.Arrive)
            {
                // what Profi's state says at the arrival (after a debug travel the last exit must be the point we sent)
                ProLog.Trace("arrived on " + map + ", " + ProDebugTravel.StateLine(sessionId));
            }

            var changed = false;
            if (map.Length > 0 && !data.Maps.Contains(map))
            {
                data.Maps.Add(map);
                changed = true;
            }

            var point = (request.Point ?? "").Trim().ToLowerInvariant();
            var to = (request.To ?? "").Trim().ToLowerInvariant();
            if (point.Length > 0 && !data.Points.Contains(point))
            {
                data.Points.Add(point);
                changed = true;
            }

            if (point.Length > 0 && map.Length > 0 && to.Length > 0 && to != map)
            {
                var used = string.CompareOrdinal(map, to) < 0 ? map + "|" + to : to + "|" + map;
                if (!data.Links.Contains(used))
                {
                    data.Links.Add(used);
                    changed = true;
                }

                // the name of the map behind the transit is known from now on (it has not been visited yet)
                if (!data.Seen.Contains(to))
                {
                    data.Seen.Add(to);
                    changed = true;
                }
            }

            var from = (request.From ?? "").Trim().ToLowerInvariant();
            if (request.Arrive && map.Length > 0)
            {
                if (from.Length > 0 && from != map)
                {
                    var link = string.CompareOrdinal(from, map) < 0 ? from + "|" + map : map + "|" + from;
                    if (!data.Links.Contains(link))
                    {
                        data.Links.Add(link);
                        changed = true;
                    }
                }

                if (data.Last != map)
                {
                    data.Last = map;
                    changed = true;
                }
            }

            foreach (var trader in request.Traders ?? [])
            {
                if (!string.IsNullOrWhiteSpace(trader) && !data.Traders.ContainsKey(trader))
                {
                    data.Traders[trader] = map;
                    changed = true;
                }
            }

            if (changed)
            {
                var file = FileOf(pmc);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                File.WriteAllText(file, json.Serialize(data) ?? "{}");
                ProLog.Info("Discovery: " + map + (point.Length > 0 ? " (used transit point " + point + " to " + to + ")" : "") + (from.Length > 0 ? " (transit from " + from + ")" : "") + ", traders " + string.Join(", ", request.Traders ?? []) + ".");
            }

            return Reply(data);
        }
        catch (Exception e)
        {
            ProLog.Error("discovery mark", e);
            return new DiscoveryResponse { Error = e.Message };
        }
    }
}
