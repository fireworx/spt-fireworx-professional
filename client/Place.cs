using System;
using System.Collections.Generic;
using System.Linq;

namespace Professional;

/// <summary>
/// Where the player is, for everything that asks (author 2026-12-13: "a global would help: leave hideout = raid, enter trader = trader, leave trader = raid, the same for V-Ex"). Set when a zone
/// is entered or left (<see cref="ZoneProtect"/> and <see cref="VexPoints"/> tell it); the inventory key only reads it. Out of a raid it is <see cref="Kind.Menu"/>.
/// </summary>
internal static class Place
{
    internal enum Kind
    {
        Menu,
        Raid,
        Hideout,
        Trader,
        Vex,
    }

    internal static Kind Current { get; private set; } = Kind.Menu;

    /// <summary>The traders of the zone while <see cref="Current"/> is Trader.</summary>
    internal static IReadOnlyList<string> Traders { get; private set; } = Array.Empty<string>();

    /// <summary>The stash is within reach: out of a raid, in the hideout zone, at a trader.</summary>
    internal static bool StashHere => Current == Kind.Menu || Current == Kind.Hideout || Current == Kind.Trader;

    private static bool _hideout, _trader, _vex, _raid;

    internal static void Zones(bool raid, bool hideout, bool trader, List<string> traders)
    {
        _raid = raid;
        _hideout = raid && hideout;
        _trader = raid && !hideout && trader;
        Traders = _trader && traders != null ? traders.ToList() : (IReadOnlyList<string>)Array.Empty<string>();
        Decide();
    }

    internal static void InVex(bool inside)
    {
        _vex = inside;
        Decide();
    }

    private static void Decide()
    {
        var now = !_raid ? Kind.Menu : _hideout ? Kind.Hideout : _trader ? Kind.Trader : _vex ? Kind.Vex : Kind.Raid;
        if (now == Current)
        {
            return;
        }

        Plugin.Log("TEST place: " + Current + " -> " + now + (now == Kind.Trader ? " (" + string.Join(", ", Traders.Select(ZoneService.TraderName)) + ")" : "") + " - ok.");
        Current = now;
    }
}
