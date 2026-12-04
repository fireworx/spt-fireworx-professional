using System;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// The add-on's own crosshair (author 2026-11-25, replaces the SimpleCrosshair mod): four short bars around the middle of the screen, drawn with the values the author used
/// (colour E6E6E6BF, size 15, fade 0.1 s). Not shown while the cursor is free (every menu, the inventory), while a treatment waits, while the weapon is
/// reloaded, aiming down the sights, sprinting, crawling, at a door action or when something can be used (a door, loot), free looking, and when the hands hold
/// no weapon, knife or grenade.
/// </summary>
internal static class Crosshair
{
    private static readonly Color Tint = new Color(0.902f, 0.902f, 0.902f, 0.749f);
    private const float Size = 15f;
    private const float Fade = 0.1f;

    private static float _alpha;
    private static bool _shown;
    private static string _reason = "";
    private static float _logged;

    /// <summary>Why the crosshair is hidden now, or null when it is shown.</summary>
    private static string HiddenBecause()
    {
        if (!Plugin.ShowCrosshair)
        {
            return "setting off";
        }

        if (!Plugin.IsInRaid())
        {
            return "no raid";
        }

        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null || player.HealthController == null || !player.HealthController.IsAlive)
        {
            return "no player";
        }

        if (VStash.IsOpen || MessagesPanel.IsOpen || MessagesWindow.Visible || HideoutHub.Visible || ModSettings.Visible)
        {
            return "window";
        }

        if (Cursor.visible)
        {
            return "menu";
        }

        if (player.IsInventoryOpened)
        {
            return "inventory";
        }

        if (SoftcoreWait.Busy)
        {
            return "healing";
        }

        var hands = player.HandsController;
        if (hands == null || !(hands is Player.FirearmController || hands is Player.BaseKnifeController || hands is Player.BaseGrenadeHandsController))
        {
            return "hands";
        }

        if (hands is Player.FirearmController firearm && firearm.IsInReloadOperation())
        {
            return "reload";
        }

        if (hands.IsAiming)
        {
            return "aiming";
        }

        var state = player.CurrentManagedState?.Name;
        if (state == EPlayerState.Sprint || state == EPlayerState.ProneMove || state == EPlayerState.BreachDoor)
        {
            return "movement";
        }

        if (player.InteractableObject != null)
        {
            return "interaction";
        }

        if (player.MouseLookControl)
        {
            return "free look";
        }

        return null;
    }

    public static void Tick()
    {
        try
        {
            var why = HiddenBecause();
            var show = why == null;
            _alpha = Mathf.MoveTowards(_alpha, show ? 1f : 0f, Time.unscaledDeltaTime / Fade);
            if (show != _shown)
            {
                _shown = show;
                _reason = why ?? "";
                if (Time.unscaledTime - _logged > 20f)
                {
                    _logged = Time.unscaledTime;
                    Plugin.Log("TEST crosshair: " + (show ? "shown" : "hidden (" + why + ")") + " - ok.");
                }
            }
        }
        catch (Exception)
        {
            _alpha = 0f;
        }
    }

    public static void Draw()
    {
        if (_alpha <= 0.01f || Event.current.type != EventType.Repaint)
        {
            return;
        }

        var scale = Screen.height / 1080f;
        var size = Size * scale;
        var arm = Mathf.Max(3f, size * 0.34f);
        var thick = Mathf.Max(2f, size * 0.12f);
        var gap = Mathf.Max(2f, size * 0.16f);
        var cx = Screen.width / 2f;
        var cy = Screen.height / 2f;

        var previous = GUI.color;
        var depth = GUI.depth;
        GUI.depth = 0;
        Bar(cx - thick / 2f, cy - gap - arm, thick, arm); // top
        Bar(cx - thick / 2f, cy + gap, thick, arm); // bottom
        Bar(cx - gap - arm, cy - thick / 2f, arm, thick); // left
        Bar(cx + gap, cy - thick / 2f, arm, thick); // right
        GUI.color = previous;
        GUI.depth = depth;
    }

    private static void Bar(float x, float y, float w, float h)
    {
        // a thin dark outline under the light bar keeps it readable on any ground
        GUI.color = new Color(0f, 0f, 0f, 0.55f * _alpha);
        GUI.DrawTexture(new Rect(x - 1f, y - 1f, w + 2f, h + 2f), Texture2D.whiteTexture);
        GUI.color = new Color(Tint.r, Tint.g, Tint.b, Tint.a * _alpha);
        GUI.DrawTexture(new Rect(x, y, w, h), Texture2D.whiteTexture);
    }
}