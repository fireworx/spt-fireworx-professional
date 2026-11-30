using System;
using UnityEngine;

namespace Professional;

/// <summary>
/// While a menu of the mod covers the inventory screen (hideout menu, a list window, the messages), that screen is not drawn and takes no clicks (author 2026-11-29: items of the stash could be
/// touched behind the open hideout menu). It is looked at every frame whether such a menu is open, so the screen cannot stay hidden by mistake.
/// </summary>
internal static class InventoryBehind
{
    private static CanvasGroup _hidden;
    private static float _alpha;
    private static float _next;

    internal static void Tick()
    {
        var wanted = HideoutHub.Visible || (MessagesPanel.IsOpen && !MessagesPanel.Embedded) || MessagesWindow.Shown;
        if (!wanted)
        {
            if (_hidden != null)
            {
                _hidden.alpha = _alpha;
                _hidden.blocksRaycasts = true;
                _hidden.interactable = true;
                _hidden = null;
            }

            if (!MessagesPanel.IsOpen)
            {
                StashScreen.ReopenIfOutgrown();
            }

            return;
        }

        if (_hidden != null || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 0.25f; // looking for the screen costs a little: not every frame while there is none
        try
        {
            var screen = PanelLocator.Screen;
            if (screen == null || !screen.gameObject.activeInHierarchy)
            {
                return;
            }

            _hidden = screen.GetComponent<CanvasGroup>() ?? screen.gameObject.AddComponent<CanvasGroup>();
            _alpha = _hidden.alpha;
            _hidden.alpha = 0f;
            _hidden.blocksRaycasts = false;
            _hidden.interactable = false;
            Plugin.Log("TEST menu: the inventory screen behind the menu is not drawn and takes no clicks - ok.");
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 30f;
            Plugin.LogError("Hiding the inventory behind a menu: " + e.Message);
        }
    }
}
