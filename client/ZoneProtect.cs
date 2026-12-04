using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// In a hideout zone and in the zone of a trader the player is immortal, invisible to the bots and has no hunger and no thirst (author 2026-12-03). It is the ghost mode of the debug menu
/// (<see cref="DebugGhost"/>) switched on while he stands there and off when he leaves; hunger and thirst are stopped in Metabolism.
/// </summary>
internal static class ZoneProtect
{
    internal static bool Active { get; private set; }

    private static float _next;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 0.3f;
        var player = GamePlayerOwner.MyPlayer;
        var want = Plugin.ZoneProtectOn && Plugin.IsInRaid() && player != null && player.HealthController != null && player.HealthController.IsAlive && ZoneService.InZoneNow(player);
        if (want && !Active)
        {
            Active = true;
            if (!DebugCheat.On)
            {
                DebugGhost.Keep = true;
                DebugGhost.Begin(player);
            }

            Plugin.Log("TEST safe zone: in a zone, immortal, invisible, no hunger or thirst (" + DebugGhost.Report + ") - ok.");
        }
        else if (!want && Active)
        {
            Active = false;
            if (!DebugCheat.On)
            {
                DebugGhost.Keep = false;
                DebugGhost.End(true);
            }

            Plugin.Log("TEST safe zone: left the zone, vulnerable again - ok.");
        }
    }
}
