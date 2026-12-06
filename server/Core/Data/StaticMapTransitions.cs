using Professional.Shared.Data;
using Professional.Shared.Definitions;
using Professional.Shared.Enums;
using Professional.Shared.Models;
using Professional.Server.Core.Config;
using Professional.Server.Core.Services;

namespace Professional.Server.Core.Data;

public static class StaticMapTransitions
{
    public static ManualSpawnPoint? GetSpawnLocation(ProSessionState state, RaidLocation location)
    {
        if (location == RaidLocation.Nil)
        {
            return null;
        }

        // the debug travel "random spawn" (author 2026-11-28): no place is forced, the game picks a player spawn point
        if (string.Equals(state.TransitState?.ExitName, "debug-random", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        // the debug travel "arrival of a way" (author 2026-11-28): "debug-at:x;y;z;r" puts the player at that place
        var debugAt = state.TransitState?.ExitName;
        if (debugAt != null && debugAt.StartsWith("debug-at:", StringComparison.OrdinalIgnoreCase))
        {
            var parts = debugAt.Substring(9).Split(';');
            if (parts.Length == 4
                && float.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ax)
                && float.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ay)
                && float.TryParse(parts[2], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var az)
                && float.TryParse(parts[3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ar))
            {
                return new ManualSpawnPoint { X = ax, Y = ay, Z = az, Rotation = ar };
            }
        }

        // a way with an end of its own (Transit Editor) goes there, before everything about the pair of maps
        var way = state.TransitState;
        if (way?.ExitName != null && ProTransits.OwnArrivals.TryGetValue(way.ExitName, out var own) && ProLocations.NormaliseMapName(way.ToMap) == location)
        {
            ProLog.Info("TEST transit arrival: way " + way.ExitName + " ends at its own place" + (own.Random ? " (random spawn)" : "") + " on " + location + " - ok.");
            return own.Random ? null : new ManualSpawnPoint { X = own.X, Y = own.Y, Z = own.Z, Rotation = own.R };
        }

        // if we cannot map the exit directly to a spawn location, we fall back to the below switch.
        if (GetTransitSpecificSpawnLocation(state, location, out var customTransitSpawn))
        {
            return customTransitSpawn;
        }

        // if we cannot map the exit directly to a spawn location, we fall back to the below switch.
        if (GetNormalRaidLocation(state, location, out var customExitSpawn))
        {
            return customExitSpawn;
        }

        // if we cannot map the exit directly to a spawn location, we fall back to the below switch.
        if (GetHideoutLocation(state, location, out var customHideoutSpawn))
        {
            return customHideoutSpawn;
        }

        // Honestly, I made this as my first version of custom spawn points and it works well for
        // original transits, but if you have two transits going in the same direction, it falls apart.
        // So, leave this for original transits, and we only worry about mapping our custom transits.
        var transit = state.TransitState;
        if (transit == null)
        {
            return null;
        }

        var from = ProLocations.NormaliseMapName(transit.FromMap);
        var to = ProLocations.NormaliseMapName(transit.ToMap);

        if (from == RaidLocation.Nil || to == RaidLocation.Nil)
        {
            return null;
        }

        if (location != to)
        {
            return null;
        }

        return StaticTransitionsConfig.GetSpawn(from, to);
    }

    private static bool GetNormalRaidLocation(ProSessionState state, RaidLocation location,
        out ManualSpawnPoint? customExitSpawn)
    {
        customExitSpawn = null;
        var raid = ProLocations.NormaliseMapName(state.CurrentMap);
        var exitName = state.LastExit;

        if (location != raid || raid == RaidLocation.Nil || string.IsNullOrEmpty(exitName))
        {
            return false;
        }

        var exfil = ExfilService.GetCustomExfils(raid)
            .FirstOrDefault(x => x.Identifier == exitName);
        if (exfil == null)
        {
            return false;
        }

        customExitSpawn = new ManualSpawnPoint { X = exfil.X, Y = exfil.Y, Z = exfil.Z, Rotation = exfil.RotationY };
        return true;
    }

    private static bool GetHideoutLocation(ProSessionState state, RaidLocation location,
        out ManualSpawnPoint? customHideoutExitSpawn)
    {
        customHideoutExitSpawn = null;
        var raid = ProLocations.NormaliseMapName(state.CurrentMap);
        var exitName = state.LastExit;

        if (location != raid || raid == RaidLocation.Nil || string.IsNullOrEmpty(exitName))
        {
            return false;
        }

        var exfil = ExfilService.FindHideoutExfilByIdentifier(raid, exitName);
        if (exfil == null)
        {
            return false;
        }

        customHideoutExitSpawn = new ManualSpawnPoint
            { X = exfil.X, Y = exfil.Y, Z = exfil.Z, Rotation = exfil.RotationY };
        //ProLogger.Error($"forcing spawn at {customHideoutExitSpawn.X},{customHideoutExitSpawn.Y},{customHideoutExitSpawn.Z},R={customHideoutExitSpawn.Rotation}");
        return true;
    }

    private static bool GetTransitSpecificSpawnLocation(ProSessionState state, RaidLocation location,
        out ManualSpawnPoint? customTransitSpawn)
    {
        customTransitSpawn = null;
        if (state.TransitState == null)
        {
            return false;
        }

        var from = ProLocations.NormaliseMapName(state.TransitState?.FromMap);
        var to = ProLocations.NormaliseMapName(state.TransitState?.ToMap);
        var exitName = state.TransitState?.ExitName;

        if (location != to || to == RaidLocation.Nil || from == RaidLocation.Nil || string.IsNullOrEmpty(exitName))
        {
            return false;
        }

        var exfil = ExfilService.GetCustomExfils(from)
            .FirstOrDefault(x => x.Identifier == exitName);
        if (exfil == null)
        {
            return false;
        }

        if (string.IsNullOrEmpty(exfil.ConnectedIdentifier))
        {
            ProLogger.Error($"No ConnectedIdentifier on map {to}, exit {exfil.Identifier}");
            return false;
        }

        var position = ExfilService.GetCustomExfils(to)
            .FirstOrDefault(x => x.Identifier == exfil.ConnectedIdentifier);
        if (position == null)
        {
            ProLogger.Error($"No connected spawn found for {state.TransitState?.ExitName} on {to}");
            return false;
        }

        customTransitSpawn = new ManualSpawnPoint
            { X = position.X, Y = position.Y, Z = position.Z, Rotation = position.RotationY };
        return true;
    }
}