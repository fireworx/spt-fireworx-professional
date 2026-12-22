using SPTarkov.Server.Core.Models.Common;
using Professional.Shared.Data;
using Professional.Shared.Enums;

namespace Professional.Server;

public sealed class DebugTravelEntry
{
    /// <summary>"trader" (an exfil of a trader), "door" (the place in front of a door a trader is bound to) or "hideout".</summary>
    public string Kind { get; set; } = "";
    /// <summary>The add-on's short map name (customs, woods, ...), as the client's fast travel knows it.</summary>
    public string Map { get; set; } = "";
    /// <summary>Identifier of Profi's exfil at the point (trader exfil or PRO_HO_..). A transit that reports it as its exit name makes Profi spawn there.</summary>
    public string Id { get; set; } = "";
    public List<string> TraderIds { get; set; } = [];
    public bool HasPos { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
}

public sealed class DebugTravelResponse : ProResponse
{
    public List<DebugTravelEntry> Entries { get; set; } = [];
}

/// <summary>
/// Debug fast travel: lists every trader point and the player's hideout point (from Profi's public API, read only). Profi's state is not
/// written: the client travels by a transit that reports the point's identifier as the exit name, and Profi's own spawn logic
/// (StaticMapTransitions.GetSpawnLocation) puts the player at that exfil on the target map.
/// </summary>
public static class ProDebugTravel
{
    internal static string? KeyOf(RaidLocation raid) => MapKey(raid);

    private static string? MapKey(RaidLocation raid) => raid switch
    {
        RaidLocation.FactoryDay or RaidLocation.FactoryNight => "factory",
        RaidLocation.GroundZero => "groundzero",
        RaidLocation.Streets => "streets",
        RaidLocation.Customs => "customs",
        RaidLocation.Woods => "woods",
        RaidLocation.Interchange => "interchange",
        RaidLocation.Lighthouse => "lighthouse",
        RaidLocation.Reserve => "reserve",
        RaidLocation.Labs => "laboratory",
        RaidLocation.Shoreline => "shoreline",
        _ => null // labs and the labyrinth cannot be reached by the add-on's fast travel
    };

    public static DebugTravelResponse List(MongoId sessionId)
    {
        try
        {
            var response = new DebugTravelResponse { Ok = true };
            // a trader bound to a door or point of the mod on a map is listed there only (author 2026-12-13: Skier showed twice, its old exit and its point)
            var doors = ProDoorBinds.DoorsOf(sessionId).ToList();
            var bound = new HashSet<string>(doors.SelectMany(d => d.Entries.Where(e => e != "hideout").Select(e => d.Map + "|" + e)), StringComparer.OrdinalIgnoreCase);
            foreach (var group in Core.Services.HideoutService.GetTraderLocations()
                         .Where(t => !string.IsNullOrWhiteSpace(t.ExfilIdentifier) && !string.IsNullOrWhiteSpace(t.TraderId))
                         .GroupBy(t => (t.Raid, Id: t.ExfilIdentifier)))
            {
                var map = MapKey(group.Key.Raid);
                if (map == null)
                {
                    continue;
                }

                var entry = new DebugTravelEntry { Kind = "trader", Map = map, Id = group.Key.Id, TraderIds = group.Select(t => t.TraderId).Distinct().Where(t => !bound.Contains(map + "|" + t)).ToList() };
                if (entry.TraderIds.Count == 0)
                {
                    continue;
                }

                var exfil = Core.Services.ExfilService.GetCustomExfils(group.Key.Raid).FirstOrDefault(e => string.Equals(e.Identifier, group.Key.Id, StringComparison.OrdinalIgnoreCase));
                if (exfil != null)
                {
                    entry.HasPos = true;
                    entry.X = exfil.X;
                    entry.Y = exfil.Y;
                    entry.Z = exfil.Z;
                    entry.R = exfil.RotationY;
                }

                response.Entries.Add(entry);
            }

            // the doors the traders are bound to (author 2026-11-25): the place in front of the door; the hideout door is the hideout entry below
            // the doors are deprecated (author 2026-12-13): they stay until every point is set; a trader that has a point on the map is not listed at its door too
            var pointed = new HashSet<string>(doors.Where(d => d.Key.StartsWith("spot:", StringComparison.Ordinal)).SelectMany(d => d.Entries.Select(e => d.Map + "|" + e)), StringComparer.OrdinalIgnoreCase);
            foreach (var door in doors)
            {
                var spot = door.Key.StartsWith("spot:", StringComparison.Ordinal);
                var traders = door.Entries.Where(e => e != "hideout" && (spot || !pointed.Contains(door.Map + "|" + e))).ToList();
                if (traders.Count == 0)
                {
                    continue;
                }

                response.Entries.Add(new DebugTravelEntry { Kind = "door", Map = door.Map, Id = door.Key, TraderIds = traders, HasPos = true, X = door.Front.X, Y = door.Front.Y, Z = door.Front.Z });
            }

            var hideout = Core.Services.StateService.GetState(((object)sessionId).ToString() ?? "")?.HideoutState;
            if (hideout != null && !string.IsNullOrEmpty(hideout.Id))
            {
                var map = MapKey(ProLocations.NormaliseMapName(hideout.Map));
                if (map != null)
                {
                    response.Entries.Add(new DebugTravelEntry
                    {
                        Kind = "hideout",
                        Map = map,
                        Id = "PRO_HO_" + hideout.Id,
                        HasPos = hideout.X.HasValue && hideout.Z.HasValue,
                        X = hideout.X.GetValueOrDefault(),
                        Y = hideout.Y.GetValueOrDefault(),
                        Z = hideout.Z.GetValueOrDefault(),
                        R = hideout.R.GetValueOrDefault(),
                    });
                }
            }

            ProLog.Info("Debug travel: " + response.Entries.Count(e => e.Kind == "trader") + " trader point(s), hideout " + (response.Entries.Any(e => e.Kind == "hideout") ? "listed" : "not set") + ".");
            return response;
        }
        catch (Exception e)
        {
            ProLog.Error("debug travel list", e);
            return new DebugTravelResponse { Error = e.Message };
        }
    }

    /// <summary>What Profi's state says (a line for the log: after a debug travel it shows whether the exit name arrived as the last exit).</summary>
    public static string StateLine(MongoId sessionId)
    {
        try
        {
            var state = Core.Services.StateService.GetState(((object)sessionId).ToString() ?? "");
            if (state == null)
            {
                return "Profi state: none";
            }

            var transit = state.TransitState;
            return "Profi state: current map " + state.CurrentMap + ", last exit " + state.LastExit
                + (transit == null ? ", no transit" : ", transit " + transit.FromMap + " -> " + transit.ToMap + " via " + transit.ExitName);
        }
        catch (Exception e)
        {
            return "Profi state: unreadable (" + e.Message + ")";
        }
    }
}
