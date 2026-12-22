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
/// Shift + the key (author 2026-12-11): the same without the invisibility - immortal, unlimited ammo, no hunger or thirst, but the bots see and fight the player.
/// </summary>
internal static class DebugCheat
{
    internal static bool On { get; private set; }
    private static bool _byMenu;

    /// <summary>The god mode of Shift + the key: the bots see the player.</summary>
    internal static bool Visible { get; private set; }

    private static float _coeff = 1f;
    private static Player _visiblePlayer;

    private static float _ammo, _groups;

    internal static void Tick()
    {
        // the map bake protects every player (author 2026-12-22: the maps are drawn by themselves on the first visit, mouse and keys are locked meanwhile), with or without the debug menu
        var baking = MapBake.Running && Plugin.IsInRaid();
        if (!Plugin.DebugMenuEnabled && !baking && !(_byMenu && On))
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

        // a debug menu or the transit editor open: as Shift + F1 (invisible, immortal; author 2026-12-13), off again when they are closed - unless you switched it on yourself
        var menus = inRaid && (DebugMenu.Active || DebugTravel.Active || WorldMap.EditorOpen || MapBake.Running);
        if (menus && !On)
        {
            Start(false);
            _byMenu = true;
            Plugin.Log("TEST debug god mode: on while a debug menu is open (" + (DebugMenu.Active ? "debug menu" : DebugTravel.Active ? "debug travel" : MapBake.Running ? "map bake" : "transit editor") + ") - ok.");
        }
        else if (!menus && On && _byMenu)
        {
            _byMenu = false;
            Stop();
            return;
        }

        if (inRaid && Plugin.DebugMenuEnabled && Il2.Down(Plugin.CheatKey))
        {
            _byMenu = false; // switched by hand: it stays as you set it
            if (On)
            {
                Stop();
            }
            else
            {
                Start(!(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))); // F1 alone: seen by the bots, Shift + F1: hidden (author 2026-12-13, swapped)
            }

            return;
        }

        if (!On)
        {
            return;
        }

        if (!Visible && Time.unscaledTime > _groups)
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

    private static void Start(bool visible)
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null)
        {
            return;
        }

        On = true;
        Visible = visible;
        if (visible)
        {
            // immortal by the damage factor alone; the ghost mode (hidden from the bots) is not used
            try
            {
                var health = player.ActiveHealthController;
                _coeff = health.DamageCoeff > 0f ? health.DamageCoeff : 1f;
                health.SetDamageCoeff(0f);
                _visiblePlayer = player;
            }
            catch (Exception e)
            {
                Plugin.LogError("Debug god mode (visible, immortal): " + e.Message);
            }

            ZoneProtect.Sync(player); // the bots should see you: a ghost of the zone ends (author 2026-12-13)
            Toasts.Sticky("god", "Debug god mode ON (F1)\nImmortal, unlimited ammo, no hunger or thirst - the bots see you", () => On && Visible); // fixed while it is on (author 2026-12-13)
            Plugin.Log("TEST debug god mode: on, visible to the bots (damage factor 0, was " + _coeff + ") - ok.");
            return;
        }

        DebugGhost.Keep = true;
        DebugGhost.Begin(player);
        Toasts.Sticky("god", "Debug god mode ON (Shift + F1)\nInvisible, immortal, unlimited ammo, no hunger or thirst", () => On && !Visible); // fixed while it is on (author 2026-12-13)
        Plugin.Log("TEST debug god mode: on (" + DebugGhost.Report + ") - ok.");
    }

    private static void Stop()
    {
        On = false;
        if (Visible)
        {
            Visible = false;
            try
            {
                _visiblePlayer?.ActiveHealthController?.SetDamageCoeff(_coeff);
            }
            catch (Exception e)
            {
                Plugin.LogError("Debug god mode (visible, end): " + e.Message);
            }

            var was = _visiblePlayer;
            _visiblePlayer = null;
            ZoneProtect.Sync(was); // still in a zone: the ghost of the zone comes back (immortal, invisible)
            NotificationGate.Message("Debug god mode OFF.");
            Plugin.Log("Debug god mode: off, the damage factor is " + _coeff + " again.");
            return;
        }

        DebugGhost.Keep = false;
        DebugGhost.End(true);
        ZoneProtect.Sync(Singleton<GameWorld>.Instance?.MainPlayer); // still in a zone: the zone's ghost again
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