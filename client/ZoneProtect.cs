using System.Collections.Generic;
using System.Linq;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// In a hideout zone and in the zone of a trader the player is immortal, invisible to the bots and has no hunger and no thirst (author 2026-12-03). It is the ghost mode of the debug menu
/// (<see cref="DebugGhost"/>) switched on while he stands there and off when he leaves; hunger and thirst are stopped in Metabolism.
/// The ghost has one owner of its state (author 2026-12-13: Shift + F1 in the hideout and then the zone left mixed the modes up): <see cref="Sync"/> decides from the zone and the god mode of F1.
/// While the player stands in a zone a fixed notification says where he is.
/// </summary>
internal static class ZoneProtect
{
    internal static bool Active { get; private set; }

    /// <summary>In a hideout or trader zone now (also with Safe Zones off).</summary>
    internal static bool InZone { get; private set; }

    private static float _next;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 0.3f;
        var player = GamePlayerOwner.MyPlayer;
        var alive = Plugin.IsInRaid() && player != null && player.HealthController != null && player.HealthController.IsAlive;
        var hideout = alive && ZoneService.PlayerInHideoutZone(player);
        var traders = new List<string>();
        var trader = alive && !hideout && ZoneService.TraderZoneAt(player, out traders);
        InZone = hideout || trader;
        Place.Zones(Plugin.IsInRaid() && player != null, hideout, trader, traders);
        var want = Plugin.ZoneProtectOn && InZone;
        if (want != Active)
        {
            Active = want;
            Sync(player);
            Plugin.Log(want ? "TEST safe zone: in a zone, immortal, invisible, no hunger or thirst (" + DebugGhost.Report + ") - ok." : "TEST safe zone: left the zone, vulnerable again - ok.");
        }

        if (InZone)
        {
            var where = hideout ? "the hideout zone" : "the zone of " + string.Join(", ", (traders ?? new List<string>()).Select(ZoneService.TraderName).Where(n => !string.IsNullOrEmpty(n)).DefaultIfEmpty("a trader"));
            var safe = !Plugin.ZoneProtectOn ? "" : DebugCheat.On && DebugCheat.Visible ? "\nImmortal (god mode, the bots see you)" : "\nSafe: immortal, invisible to the bots, no hunger or thirst";
            Toasts.Sticky("zone", "You are in " + where + safe, () => InZone);
        }
    }

    /// <summary>
    /// The ghost (invisible and immortal) is on while the zone protects the player and the god mode of F1 does not want him seen, or while the hidden god mode is on; else it is off.
    /// Called when the zone or the god mode changes.
    /// </summary>
    internal static void Sync(Player player)
    {
        var seen = DebugCheat.On && DebugCheat.Visible;
        var want = (Active && !seen) || (DebugCheat.On && !DebugCheat.Visible);
        if (want && !DebugGhost.On && player != null)
        {
            DebugGhost.Keep = true;
            DebugGhost.Begin(player);
        }
        else if (!want && DebugGhost.On)
        {
            DebugGhost.Keep = false;
            DebugGhost.End(true);
        }
    }
}
