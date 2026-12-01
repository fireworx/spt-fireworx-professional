using System;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// The god mode of the debug key F1 (author 2026-11-26; only with Debug Menu, so for admins): invisible to the bots and immortal (the ghost mode of the debug menu, <see cref="DebugGhost"/>, kept on) and
/// unlimited ammo in the weapon in the hands: its magazine is topped up four times a second. Off with the key again; it ends with the raid.
/// </summary>
internal static class DebugCheat
{
    internal static bool On { get; private set; }

    private static float _ammo, _groups;

    internal static void Tick()
    {
        if (!Plugin.DebugMenuEnabled)
        {
            if (On)
            {
                Stop();
            }

            return;
        }

        var inRaid = Plugin.IsInRaid();
        if (On && !inRaid)
        {
            Stop();
            return;
        }

        if (inRaid && Plugin.CheatKey.IsDown())
        {
            if (On)
            {
                Stop();
            }
            else
            {
                Start();
            }

            return;
        }

        if (!On)
        {
            return;
        }

        if (Time.unscaledTime > _groups)
        {
            _groups = Time.unscaledTime + 3f;
            DebugGhost.Refresh();
        }

        if (Time.unscaledTime > _ammo)
        {
            _ammo = Time.unscaledTime + 0.25f;
            TopUp();
        }
    }

    private static void Start()
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null)
        {
            return;
        }

        On = true;
        DebugGhost.Keep = true;
        DebugGhost.Begin(player);
        NotificationGate.Message("Debug god mode ON: invisible, immortal, unlimited ammo, no hunger or thirst.");
        Plugin.Log("TEST debug god mode: on (" + DebugGhost.Report + ") - ok.");
    }

    private static void Stop()
    {
        On = false;
        DebugGhost.Keep = false;
        DebugGhost.End(true);
        NotificationGate.Message("Debug god mode OFF.");
        Plugin.Log("Debug god mode: off.");
    }

    /// <summary>The magazine of the weapon in the hands is made full again (the stack of its first cartridge grows to the size of the magazine).</summary>
    private static void TopUp()
    {
        try
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player?.HandsController?.Item is Weapon weapon)
            {
                var magazine = weapon.GetCurrentMagazine();
                if (magazine == null || magazine.Count >= magazine.MaxCount)
                {
                    return;
                }

                var ammo = magazine.Cartridges?.Items?.FirstOrDefault() as Ammo;
                if (ammo != null)
                {
                    ammo.StackObjectsCount = Math.Min(ammo.StackObjectsCount + (magazine.MaxCount - magazine.Count), ammo.StackMaxSize);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Debug god mode (ammo): " + e.Message);
        }
    }
}