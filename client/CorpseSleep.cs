using System;
using UnityEngine;

namespace Professional;

/// <summary>
/// The dead fall as ragdolls and are frozen only once their parts move with less than the corpse sleep energy of the game's hard settings (author 2026-12-14: "die leichen wackeln
/// ewig rum bis sie gefreezed werden, vllt können wir dieses freezen beschleunigen"); the game has 0.01. With the setting on (BSG-SHiT, on by default) it is 0.05 in the raid, so a
/// body that only trembles on the ground counts as still; off, the game's own value again.
/// </summary>
internal static class CorpseSleep
{
    private const float Energy = 0.05f;
    private static float _game = -1f;
    private static bool _inRaid;

    internal static void Tick()
    {
        var inRaid = Plugin.IsInRaid();
        if (inRaid == _inRaid)
        {
            return;
        }

        _inRaid = inRaid;
        if (inRaid)
        {
            Apply();
        }
    }

    /// <summary>Sets the threshold by the setting (at raid start and when the setting is changed).</summary>
    internal static void Apply()
    {
        try
        {
            var settings = EFTHardSettings.Instance;
            if (settings == null)
            {
                return;
            }

            if (_game < 0f)
            {
                _game = settings.CorpseEnergyToSleep;
            }

            var want = Plugin.CorpsesFreezeSooner ? Mathf.Max(_game, Energy) : _game;
            if (Mathf.Approximately(settings.CorpseEnergyToSleep, want))
            {
                return;
            }

            settings.CorpseEnergyToSleep = want;
            Plugin.Log("TEST corpse sleep: the energy a body freezes below is " + want + " (game " + _game + ", setting " + (Plugin.CorpsesFreezeSooner ? "on" : "off") + ").");
        }
        catch (Exception e)
        {
            Plugin.Trace("Corpse sleep: " + e.Message);
        }
    }
}
