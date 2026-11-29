using System;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// Moving while eating and healing (author 2026-11-28): while the player eats or drinks he may walk at most at the share of the walking speed set in "Eating Speed" (default 75 %), while he treats
/// himself at most at the share of "Healing Speed" (default 50 %); no sprinting in both. It counts while the item is in the hands as a meal or a medical item (the game's own use) and while the waiting
/// time of the instant use runs (<see cref="SoftcoreWait"/>). The limit is the game's own speed limit of a cause that is hardly used (Swamp), taken off again afterwards.
/// </summary>
internal static class UseSpeed
{
    private static Player _player;
    private static float _limit;
    private static bool _on;
    private static float _logged;

    // 1 = no limit; which one counts: the item that is used now
    private static float Wanted(Player player)
    {
        Item item = null;
        if (SoftcoreWait.Busy)
        {
            item = SoftcoreWait.CurrentItem;
        }
        else
        {
            var hands = player.HandsController;
            var name = hands?.GetType().Name ?? "";
            if (hands != null && (name.IndexOf("Meds", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("UsableItem", StringComparison.OrdinalIgnoreCase) >= 0))
            {
                item = hands.Item;
            }
        }

        if (item is FoodDrink)
        {
            return Mathf.Clamp(Plugin.EatSpeedPercent, 10, 100) / 100f;
        }

        if (item is Meds)
        {
            return Mathf.Clamp(Plugin.HealSpeedPercent, 10, 100) / 100f;
        }

        return 1f;
    }

    internal static void Tick()
    {
        try
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null || !Plugin.IsInRaid() || player.MovementContext == null || player.HealthController == null || !player.HealthController.IsAlive)
            {
                Release();
                return;
            }

            if (!ReferenceEquals(player, _player))
            {
                Release();
                _player = player;
            }

            var wanted = Wanted(player);
            if (wanted >= 0.999f)
            {
                Release();
                return;
            }

            if (!_on || Math.Abs(wanted - _limit) > 0.001f)
            {
                player.RemoveStateSpeedLimit(Player.ESpeedLimit.Swamp);
                player.AddStateSpeedLimit(wanted, Player.ESpeedLimit.Swamp);
                _limit = wanted;
                _on = true;
                if (Time.unscaledTime - _logged > 10f)
                {
                    _logged = Time.unscaledTime;
                    Plugin.Log("TEST use speed: walking limited to " + Mathf.RoundToInt(wanted * 100f) + " % while using an item, no sprinting - ok.");
                }
            }

            player.MovementContext.EnableSprint(false);
        }
        catch (Exception e)
        {
            Plugin.Trace("Use speed: " + e.Message);
        }
    }

    private static void Release()
    {
        if (!_on)
        {
            return;
        }

        _on = false;
        try
        {
            var player = _player;
            if (player != null && player.MovementContext != null)
            {
                player.RemoveStateSpeedLimit(Player.ESpeedLimit.Swamp);
                // nothing more: EnableSprint(true) STARTS the sprint (Physical.Sprint(true)), the player ran after eating although he had walked (author 2026-11-28); EnableSprint(false)
                // only stopped a sprint, there is no lock to take off
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Use speed (release): " + e.Message);
        }
    }
}
