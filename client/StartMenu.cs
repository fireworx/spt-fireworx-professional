using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT.UI;
using UnityEngine;

namespace Professional;

/// <summary>
/// The game starts and ends a raid in its own menu, as it is (author 2026-12-06). Only this is changed there: the button ESCAPE FROM TARKOV reads START and opens our start menu
/// (<see cref="StartScreen"/>), the other buttons but EXIT are locked, and of the bar at the bottom only Settings works. In a raid the same screen is the pause menu: nothing is touched there.
/// </summary>
internal static class StartMenu
{
    /// <summary>The game's main menu, noted whenever it is shown.</summary>
    internal static MenuScreen Menu;

    private static MenuScreen _wired;
    private static float _next;
    private static bool _fikaTold;
    private static bool _modeHidden;
    private static readonly List<CanvasGroup> Locked = new List<CanvasGroup>();

    private static bool MenuThere => Menu != null && Menu.isActiveAndEnabled && !Plugin.IsInRaid();

    /// <summary>The raid may be started: the menu is there.</summary>
    internal static bool Ready => MenuThere && Menu._playButton != null;

    /// <summary>The game has just shown its menu, or a second has passed: its buttons are set up.</summary>
    internal static void Prepare(MenuScreen menu, bool shown = false)
    {
        try
        {
            if (menu == null || Plugin.IsInRaid() || Plugin.FikaHere)
            {
                return; // with Fika the main menu is the game's and Fika's, untouched
            }

            Menu = menu;
            // the game sets its own start on the button again each time the menu shows (5.0, author 2026-12-14: shown twice, the second time START ran the game's start behind ours): taken off at every show
            if (_wired != menu || shown)
            {
                var first = _wired != menu;
                _wired = menu;
                var click = menu._playButton.OnClick;
                click.RemoveAllListeners();
                var fixedOnes = click.GetPersistentEventCount();
                for (var i = 0; i < fixedOnes; i++)
                {
                    click.SetPersistentListenerState(i, UnityEngine.Events.UnityEventCallState.Off);
                }

                click.AddListener(StartScreen.Open);
                if (first)
                {
                    Plugin.Log("TEST start menu: START of the game's menu opens ours, its other buttons but EXIT are locked (" + fixedOnes + " fixed listener(s) switched off) - ok.");
                }
            }

            if (menu._playButton.HeaderText != "START")
            {
                menu._playButton.SetRawText("START", menu._playButton.HeaderSize);
            }

            foreach (var button in new[] { menu._playerButton, menu._tradeButton, menu._hideoutButton })
            {
                if (button != null && button.Interactable)
                {
                    button.Interactable = false;
                }
            }

            // the PvE Zone button (author 2026-12-22) would open the profile and mode screen again: hidden
            var mode = menu._changeGameModeButton;
            if (mode != null && mode.gameObject.activeSelf)
            {
                mode.gameObject.SetActive(false);
                if (!_modeHidden)
                {
                    _modeHidden = true;
                    Plugin.Log("TEST start menu: the PvE Zone button is hidden - ok.");
                }
            }

        }
        catch (Exception e)
        {
            Plugin.LogError("Start menu: " + e);
        }
    }

    /// <summary>Once a second: what the game has switched on again is locked again; in a raid the bar is given back.</summary>
    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 1f;
        try
        {
            if (Plugin.FikaHere)
            {
                LockBar(false);
                if (!_fikaTold)
                {
                    _fikaTold = true;
                    Plugin.Log("TEST fika: Fika is installed, the game's main menu and its raid start are left to Fika; direct start, kept loot, kept bots and Keep Raid Full are off - ok.");
                }

                return;
            }

            if (Plugin.IsInRaid())
            {
                LockBar(false);
                return;
            }

            var menu = MonoBehaviourSingleton<CommonUI>.Instance?.MenuScreen;
            if (menu != null && menu.isActiveAndEnabled)
            {
                Prepare(menu);
            }

            LockBar(true);
        }
        catch (Exception e)
        {
            Plugin.Trace("Start menu: " + e.Message);
        }
    }

    // outside a raid only Settings works in the bar at the bottom, the rest is greyed (author 2026-12-06)
    private static void LockBar(bool on)
    {
        if (!on)
        {
            foreach (var group in Locked)
            {
                if (group != null)
                {
                    group.alpha = 1f;
                    group.interactable = group.blocksRaycasts = true;
                }
            }

            Locked.Clear();
            return;
        }

        var bar = MonoBehaviourSingleton<PreloaderUI>.Instance?.MenuTaskBar; // the game keeps it at hand: a search of the scene cost 40 ms every second (2026-12-06)
        if (bar == null || bar._toggleButtons == null)
        {
            return;
        }

        foreach (var pair in bar._toggleButtons)
        {
            if (pair.Key == EMenuType.Settings || pair.Value == null)
            {
                continue;
            }

            var group = pair.Value.GetComponent<CanvasGroup>();
            if (group == null)
            {
                group = pair.Value.gameObject.AddComponent<CanvasGroup>();
            }

            group.alpha = 0.3f;
            group.interactable = group.blocksRaycasts = false;
            if (!Locked.Contains(group))
            {
                Locked.Add(group);
            }
        }
    }
}
