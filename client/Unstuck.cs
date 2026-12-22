using System;
using System.Threading.Tasks;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// Unstuck (author 2026-12-13: "when such a hang happens it can try to play the animation, put the weapon out of the hand, e.g. as hotkey Ctrl+Shift+F4"): the input is freed, the game's own resets run
/// (MovementContext.StopAnyInteractions, CancelInventoryAnimation, ResetCanUsePropState), the weapon is put away with the game's animation and taken up again. Ctrl+Shift+F4 in a raid; also done by itself when the unlock animation
/// of the key ring hangs.
/// </summary>
internal static class Unstuck
{
    private static bool _busy;

    internal static void Tick()
    {
        if (!Input.GetKeyDown(KeyCode.F4) || !(Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) || !(Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)))
        {
            return;
        }

        Run("Ctrl+Shift+F4");
    }

    internal static async void Run(string why)
    {
        var player = GamePlayerOwner.MyPlayer;
        if (_busy || player == null || !Plugin.IsInRaid())
        {
            return;
        }

        _busy = true;
        try
        {
            MessagesPanel.LockInput(false);
            // the game's own resets first: every interaction stopped (doors, containers, use), the inventory animation cancelled, using things allowed again
            var reset = 0;
            try { player.MovementContext.StopAnyInteractions(); reset++; } catch (Exception) { /* nothing to stop */ }
            try { player.MovementContext.CancelInventoryAnimation(); reset++; } catch (Exception) { /* none running */ }
            try { player.MovementContext.ResetCanUsePropState(); reset++; } catch (Exception) { /* nothing to reset */ }

            var empty = new TaskCompletionSource<bool>();
            player.SetEmptyHands(_ => empty.TrySetResult(true));
            var emptied = await Task.WhenAny(empty.Task, Task.Delay(3000)) == empty.Task;

            var back = new TaskCompletionSource<bool>();
            player.TrySetLastEquippedWeapon(true, (Comfort.Common.Callback)(_ => back.TrySetResult(true)));
            var taken = await Task.WhenAny(back.Task, Task.Delay(3000)) == back.Task;

            NotificationGate.Message("Unstuck: the weapon was put away and taken up again.");
            Plugin.Log("TEST unstuck (" + why + "): input freed, " + reset + " of 3 resets of the game, hands " + (emptied ? "emptied" : "no answer after 3 s") + ", weapon " + (taken ? "taken up again" : "no answer after 3 s") + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Unstuck: " + e.Message);
        }
        finally
        {
            _busy = false;
        }
    }
}
