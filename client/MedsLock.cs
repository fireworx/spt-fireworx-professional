using System;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// Using the CMS kit or the Surv12 field surgical kit (author 2026-11-28, setting "Block Movement While Surgery", off by default): while the kit is in use the player cannot move (the movement axes are
/// ignored); the game lets him walk meanwhile. Reads the state of the hands controller twice a second.
/// </summary>
internal static class MedsLock
{
    private const string Cms = "5d02778e86f774203e7dedbe";
    private const string Surv12 = "5d02797c86f774203f38e30a";

    private static bool _locked;
    private static float _next;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 0.2f;
        try
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null || player.MovementContext == null)
            {
                return;
            }

            var controller = player.HandsController;
            var item = controller?.Item;
            var surgical = item != null && (item.TemplateId == Cms || item.TemplateId == Surv12);
            var using_ = Plugin.BlockMovementDuringSurgery && surgical && controller.IsInInteraction();
            if (using_ && !_locked)
            {
                _locked = true;
                player.MovementContext.IsAxesIgnored = true;
                Plugin.Log("TEST meds lock: " + item.ShortName.Localized() + " in use, the movement is blocked - ok.");
            }
            else if (!using_ && _locked)
            {
                _locked = false;
                player.MovementContext.IsAxesIgnored = false;
                Plugin.Log("Meds lock: the use ended, the player can move again.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Meds lock: " + e.Message);
        }
    }
}
