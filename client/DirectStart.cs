#if SPT5 // SPT 5.0: "Escape from Tarkov" goes through side selection, map selection and READY by itself (the raid settings screens of 4.x are gone)
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// The "Escape from Tarkov" button of the main menu starts the raid at once (author 2026-12-10: "Escape from Tarkov -> side selection -> map -> READY should click itself"). The game still opens
/// the side selection and the map selection, they are passed on as soon as they show: PMC, the map that is selected (the last one) or the only open one, then READY. Only the first visit after the
/// main menu is passed on, so Back from the map selection stays a normal Back.
/// </summary>
internal static class DirectStart
{
    internal static bool Armed;
    internal static bool MapArmed;
    internal static bool AcceptArmed;
    internal static bool RaidPending;

    /// <summary>Our own click on Escape from Tarkov is under way (the patch on the menu's Click lets only this one through).</summary>
    internal static bool ClickingPlay;

    /// <summary>The game's own start ran past our START (author 2026-12-14): its side selection waits behind our start screen until START drives it.</summary>
    internal static MatchMakerSideSelectionScreen StraySide;
    internal static MatchMakerSideSelectionScreen.RaidSideSelectionScreenController StrayController;

    internal static bool StrayWaiting => StraySide != null && StraySide.isActiveAndEnabled && StrayController != null;

    internal static bool Enabled => Plugin.DirectStart;

    internal static void WatchSkipKey()
    {
    }

    /// <summary>START of the start screen: the steps are armed and Escape from Tarkov is clicked when the main menu is there.</summary>
    internal static void StartNow()
    {
        if (StrayWaiting)
        {
            MapArmed = true;
            Plugin.Log("Direct start: START drives the side selection that waited behind the start screen.");
            Plugin.Instance?.StartCoroutine(DirectStartSidePatch.Advance(StraySide, StrayController));
            StraySide = null;
            StrayController = null;
            return;
        }

        Armed = MapArmed = true;
        var screen = UnityEngine.Object.FindObjectOfType<MenuScreen>();
        if (screen != null && screen.isActiveAndEnabled)
        {
            Plugin.Instance?.StartCoroutine(Click(screen));
        }
    }

    internal static IEnumerator Click(MenuScreen screen)
    {
        yield return new WaitForSeconds(2f);
        try
        {
            if (screen == null || !screen.isActiveAndEnabled || screen._playButton == null || !screen._playButton.gameObject.activeSelf || !screen._playButton.Interactable
                || (screen._warningGameObject != null && screen._warningGameObject.activeSelf))
            {
                Plugin.Log("Direct start: the main menu cannot start a raid right now; no automatic click.");
                yield break;
            }

            Plugin.Log("Direct start: Escape from Tarkov is clicked.");
            ClickingPlay = true;
            try
            {
                screen.Click(EMenuType.Play);
            }
            finally
            {
                ClickingPlay = false;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Direct start (menu click): " + e);
        }
    }

    /// <summary>The open maps of the session (the game's dictionary is walked by hand, LINQ does not take Il2Cpp collections).</summary>
    internal static List<JsonType.LocationSettings.Location> OpenMaps(MatchMakerSelectionLocationScreen screen, IEftSession session)
    {
        var open = new List<JsonType.LocationSettings.Location>();
        var locations = session?.LocationSettings?.locations;
        if (locations == null)
        {
            return open;
        }

        foreach (var pair in locations)
        {
            var location = pair.Value;
            if (location != null && !location.Locked && screen.DisplayLocation(location))
            {
                open.Add(location);
            }
        }

        return open;
    }
}

internal sealed class DirectStartMenuPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MenuScreen), nameof(MenuScreen.Show), new[] { typeof(MenuScreen.MainMenuBaseScreenController) });

    [PatchPostfix]
    private static void Postfix(MenuScreen __instance)
    {
        DirectStart.AcceptArmed = false; // the menu shows: nothing of an earlier start is pending
        DirectStart.Armed = DirectStart.MapArmed = (DirectStart.Enabled && !StartScreen.Visible) || StartScreen.Go; // our start screen up: only its START starts
        if (DirectStart.Enabled)
        {
            Plugin.Log("Direct start: armed by the main menu.");
        }

        if (StartScreen.Go)
        {
            Plugin.Instance?.StartCoroutine(DirectStart.Click(__instance));
        }
    }
}

/// <summary>5.0: the main menu shows through the controller's ShowAction (a virtual call, which a patch always gets); neither Show overload of MenuScreen
/// was reached (author 2026-12-10: "armed: False" at the side selection), the controller calls them natively.</summary>
internal sealed class DirectStartMenuShowPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MenuScreen.MainMenuScreenController), nameof(MenuScreen.MainMenuScreenController.ShowAction), new[] { typeof(MenuScreen) });

    [PatchPostfix]
    private static void Postfix(MenuScreen screen)
    {
        var __instance = screen;
        if (!Plugin.IsInRaid())
        {
            StartMenu.Prepare(screen, true); // START opens our start screen, the rest is locked (author 2026-12-14)
            StartScreen.OnMenuShown(); // back from a raid: after a quest exit our start screen comes again
        }

        DirectStart.AcceptArmed = false;
        DirectStart.Armed = DirectStart.MapArmed = (DirectStart.Enabled && !StartScreen.Visible) || StartScreen.Go; // our start screen up: only its START starts
        if (DirectStart.Enabled)
        {
            Plugin.Log("Direct start: armed by the main menu.");
        }

        if (StartScreen.Go)
        {
            Plugin.Instance?.StartCoroutine(DirectStart.Click(__instance));
        }
    }
}

internal sealed class DirectStartSidePatch : ModulePatch
{
    private static float _lastPass = -1000f;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MatchMakerSideSelectionScreen), nameof(MatchMakerSideSelectionScreen.Show), new[] { typeof(MatchMakerSideSelectionScreen.RaidSideSelectionScreenController) });

    [PatchPostfix]
    private static void Postfix(MatchMakerSideSelectionScreen __instance, MatchMakerSideSelectionScreen.RaidSideSelectionScreenController controller)
    {
        // 5.0: no patch on the main menu is reached (author 2026-12-10: "armed: False" with the Show overloads and the controller's ShowAction); the side selection only
        // comes after "Escape from Tarkov", so it arms itself; Back from the map selection within 30 s of the last automatic pass stays a normal Back
        if (!DirectStart.Armed && DirectStart.Enabled && Time.realtimeSinceStartup - _lastPass > 30f)
        {
            DirectStart.Armed = true;
        }

        Plugin.Log("Direct start: side selection shown (armed: " + DirectStart.Armed + ").");
        if (StartScreen.Visible && !StartScreen.Go)
        {
            // it waits behind our start screen: START drives it, nothing goes on by itself
            DirectStart.Armed = false;
            DirectStart.StraySide = __instance;
            DirectStart.StrayController = controller;
            Plugin.Log("TEST start menu: the game's own start ran past START (the side selection came while our start screen was up) - it waits for START - NOT ok.");
            return;
        }

        if (!DirectStart.Armed)
        {
            return;
        }

        DirectStart.Armed = false;
        _lastPass = Time.realtimeSinceStartup;
        Plugin.Instance?.StartCoroutine(Advance(__instance, controller));
    }

    internal static IEnumerator Advance(MatchMakerSideSelectionScreen screen, MatchMakerSideSelectionScreen.RaidSideSelectionScreenController controller)
    {
        yield return null;
        yield return null;
        try
        {
            if (screen == null || !screen.isActiveAndEnabled)
            {
                yield break;
            }

            DirectStart.MapArmed = true;
            controller.UpdateSideSelection(ESideType.Pmc);
            controller.ShowNextScreen();
            Plugin.Log("Direct start: side selection passed (PMC).");
        }
        catch (Exception e)
        {
            DirectStart.MapArmed = false;
            Plugin.LogError("Direct start (side) failed: " + e);
        }
    }
}

internal sealed class DirectStartMapPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MatchMakerSelectionLocationScreen), nameof(MatchMakerSelectionLocationScreen.Show), new[] { typeof(MatchMakerSelectionLocationScreen.SelectionLocationScreenController) });

    [PatchPostfix]
    private static void Postfix(MatchMakerSelectionLocationScreen __instance, MatchMakerSelectionLocationScreen.SelectionLocationScreenController controller)
    {
        Plugin.Log("Direct start: map selection shown (armed: " + DirectStart.MapArmed + ").");
        if (!DirectStart.MapArmed)
        {
            return;
        }

        DirectStart.MapArmed = false;
        Plugin.Instance?.StartCoroutine(Advance(__instance, controller));
    }

    private static IEnumerator Advance(MatchMakerSelectionLocationScreen screen, MatchMakerSelectionLocationScreen.SelectionLocationScreenController controller)
    {
        // 5.0: the map selection is shown while the side selection is still up (author 2026-12-10: "map selection shown" came before "side selection passed"),
        // two frames later it was not active yet and the start stopped silently: it waits up to 5 s for the screen
        var until = Time.unscaledTime + 5f;
        yield return null;
        while (screen != null && !screen.isActiveAndEnabled && Time.unscaledTime < until)
        {
            yield return null;
        }

        yield return null;
        try
        {
            if (screen == null || !screen.isActiveAndEnabled)
            {
                Plugin.Log("Direct start: the map selection did not become active within 5 s; it stays for a click by hand.");
                yield break;
            }

            var open = DirectStart.OpenMaps(screen, controller.Session);
            var current = screen.SelectedLocation;
            JsonType.LocationSettings.Location pick = MapBake.Pick(controller.Session); // the bake raid goes to its map
            if (pick != null)
            {
                Plugin.Log("TEST map bake: the map selection takes " + pick.Id + (pick.Locked ? " (locked)" : "") + ".");
            }
            else if (current != null && open.Exists(l => l.Id == current.Id))
            {
                pick = current;
            }
            else if (open.Count == 1)
            {
                pick = open[0];
            }

            if (pick == null)
            {
                Plugin.Log("Direct start: " + open.Count + " maps are open and none is selected; the map selection stays.");
                yield break;
            }

            screen.OnLocationSelected(pick);
            var ready = screen._readyButton != null && screen._readyButton.gameObject.activeSelf;
            if (screen.SelectedLocation == null || !ready && (screen._acceptButton == null || !screen._acceptButton.gameObject.activeSelf))
            {
                Plugin.Log("Direct start: " + pick.Id + " cannot be started (level or lock); the map selection stays.");
                yield break;
            }

            DirectStart.RaidPending = true;
            DirectStart.AcceptArmed = true;
            Plugin.Log("TEST direct start: map " + screen.SelectedLocation.Id + " taken, " + (ready ? "ready" : "next") + " - ok.");
            TransitNotice.StartRaid(FastTravel.Key(screen.SelectedLocation.Id)); // the briefing covers the loading of the raid (5.0, author 2026-12-14: it came only with transits)
            if (ready)
            {
                controller.ShowReadyScreen();
            }
            else
            {
                controller.ShowNextScreen();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Direct start (map) failed: " + e);
        }
    }
}

/// <summary>The last step (the screen with the location and READY): READY is pressed as soon as the button works (it waits for the matching status).</summary>
internal sealed class DirectStartAcceptPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MatchMakerAcceptScreen), nameof(MatchMakerAcceptScreen.Show), new[] { typeof(MatchMakerAcceptScreen.MatchmakerAcceptScreenController) });

    [PatchPostfix]
    private static void Postfix(MatchMakerAcceptScreen __instance)
    {
        Plugin.Log("Direct start: the final screen was shown (armed: " + DirectStart.AcceptArmed + ").");
        if (!DirectStart.AcceptArmed)
        {
            return;
        }

        DirectStart.AcceptArmed = false;
        try
        {
            // 5.0 goes from the map straight to this screen (the pre-raid settings screen is not shown): the bake raid gets its settings here (author 2026-12-14: bots came)
            MapBake.Apply(__instance._raidSettings);
            MapBake.Apply(__instance._offlineRaidSettings);
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake: the raid settings on the final screen: " + e.Message);
        }

        Plugin.Instance?.StartCoroutine(Press(__instance));
    }

    private static IEnumerator Press(MatchMakerAcceptScreen screen)
    {
        var until = Time.unscaledTime + 20f;
        yield return null;
        while (screen != null && screen.isActiveAndEnabled && Time.unscaledTime < until)
        {
            var button = screen._acceptButton;
            if (button != null && button.gameObject.activeInHierarchy && button.Interactable)
            {
                yield return new WaitForSeconds(0.3f);
                try
                {
                    Plugin.Log("TEST direct start: READY on the final screen - ok.");
                    button.OnClick.Invoke();
                }
                catch (Exception e)
                {
                    Plugin.LogError("Direct start (final READY) failed: " + e);
                }

                yield break;
            }

            yield return null;
        }

        Plugin.Log("Direct start: the READY button of the final screen did not become usable within 20 s; press it by hand.");
    }
}

/// <summary>
/// 5.0: Escape from Tarkov of the game's menu opens our start screen (author 2026-12-14): taking the listeners off the button did not stop the game's own start (its click ran past START),
/// so the menu's Click itself is caught; only our own click (DirectStart.ClickingPlay) goes through.
/// </summary>
internal sealed class StartMenuClickPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(MenuScreen), nameof(MenuScreen.Click), new[] { typeof(EMenuType) });

    [PatchPrefix]
    private static bool Prefix(EMenuType __0)
    {
        if (__0 != EMenuType.Play || DirectStart.ClickingPlay || Plugin.FikaHere || Plugin.IsInRaid())
        {
            return true;
        }

        if (!StartScreen.Visible)
        {
            StartScreen.Open();
        }

        Plugin.Log("TEST start menu: the game's Escape from Tarkov was caught, our start screen opens instead - ok.");
        return false;
    }
}

#else // SPT 4.0
using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// The "Escape from Tarkov" button of the main menu starts the raid at once. The side selection and the map selection are still
/// opened by the game, but they are passed on as soon as they show: PMC, and the one map Profi leaves open (the map you
/// stand in). Only the first visit after the main menu is passed on, so Back from the map selection stays a normal Back.
/// </summary>
internal static class DirectStart
{
    /// <summary>4.x: the game's start never runs past ours (5.0 only).</summary>
    internal static bool StrayWaiting => false;

    internal static bool Armed;
    internal static bool MapArmed;
    internal static bool ReadyArmed;
    /// <summary>The final screen of the raid start (READY on the screen with the location) is clicked by itself once it is shown.</summary>
    internal static bool AcceptArmed;

    internal static bool Enabled => Plugin.DirectStart;

    private static bool _launchDone;
    /// <summary>A raid was started by Direct Start and the menu has not been back since.</summary>
    internal static bool RaidPending;

    // Esc held while the game starts (any time before the first automatic click): this one automatic start is left out
    private static bool _skipFirst;

    /// <summary>Called every frame from Plugin.Update, from the plugin's start on: notes Esc until the first automatic start was due.</summary>
    internal static void WatchSkipKey()
    {
        if (!_launchDone && !_skipFirst && Input.GetKey(KeyCode.Escape))
        {
            _skipFirst = true;
            Plugin.Log("Direct start: Esc held at the start, the automatic raid start is left out this time.");
        }
    }

    /// <summary>Auto Start Raid: click "Escape from Tarkov" when the main menu shows (in a raid the menu is the pause menu, with no such button).</summary>
    internal static void AutoClick(MenuScreen screen)
    {
        if (screen == null || !StartScreen.Go)
        {
            return;
        }

        screen.StartCoroutine(Click(screen));
    }

    /// <summary>START of the start screen: the menu steps are armed and, when the main menu is there already, its Escape from Tarkov button is clicked; otherwise the menu does it when it shows.</summary>
    internal static void StartNow()
    {
        try
        {
            Armed = true;
            MapArmed = true;
            ReadyArmed = true;
            var screen = UnityEngine.Object.FindObjectOfType<MenuScreen>();
            if (screen == null || !screen.isActiveAndEnabled)
            {
                Plugin.Log("Direct start: START pressed, the main menu is not there yet; the start follows when it shows.");
                return;
            }

            screen.StartCoroutine(Click(screen));
        }
        catch (Exception e)
        {
            Plugin.LogError("Direct start (START): " + e);
        }
    }

    private static IEnumerator Click(MenuScreen screen)
    {
        // a moment for the menu and Profi's own refresh to settle
        yield return new WaitForSeconds(2f);
        try
        {
            if (_skipFirst)
            {
                // only the first start is left out; "After every raid" goes on as usual after the next raid
                _skipFirst = false;
                _launchDone = true;
                RaidPending = false;
                Plugin.Log("Direct start: Auto Start Raid left out (Esc was held at the start); the main menu stays.");
                NotificationGate.Message("Auto start stopped");
                yield break;
            }

            if (screen == null || !screen.isActiveAndEnabled || screen._playButton == null
                || !screen._playButton.gameObject.activeSelf || !screen._playButton.Interactable
                || (screen._warningGameObject != null && screen._warningGameObject.activeSelf))
            {
                Plugin.Log("Direct start: the main menu cannot start a raid right now (in a raid, reconnect or group); no automatic click.");
                yield break;
            }

            _launchDone = true;
            RaidPending = false;
            Plugin.Log("Direct start: Auto Start Raid clicks Escape from Tarkov.");
            screen.Click(EMenuType.Play);
        }
        catch (Exception e)
        {
            Plugin.LogError("Auto start raid failed: " + e);
        }
    }
}

internal sealed class DirectStartMenuPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MenuScreen), "Show", new[] { typeof(Profile), typeof(MatchmakerPlayersController), typeof(ESessionMode) });
    }

    [PatchPostfix]
    private static void Postfix(MenuScreen __instance)
    {
        // the side selection may not be shown at all (PMC only): the map selection is armed as well
        if (!Plugin.IsInRaid())
        {
            StartMenu.Prepare(__instance);
            StartScreen.OnMenuShown(); // back from a raid: our start screen covers the menu again
        }

        DirectStart.AcceptArmed = false; // the menu shows: nothing of an earlier start is pending
        DirectStart.Armed = DirectStart.Enabled || StartScreen.Go;
        DirectStart.MapArmed = DirectStart.Enabled || StartScreen.Go;
        DirectStart.ReadyArmed = DirectStart.Enabled || StartScreen.Go;
        if (DirectStart.Enabled || StartScreen.Go)
        {
            Plugin.Log("Direct start: armed by the main menu.");
            DirectStart.AutoClick(__instance);
        }
    }
}

internal sealed class DirectStartSidePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MatchMakerSideSelectionScreen), "Show", new[] { typeof(MatchMakerSideSelectionScreen.RaidSideSelectionScreenController) });
    }

    [PatchPostfix]
    private static void Postfix(MatchMakerSideSelectionScreen __instance, MatchMakerSideSelectionScreen.RaidSideSelectionScreenController controller)
    {
        Plugin.Log("Direct start: side selection shown (armed: " + DirectStart.Armed + ").");
        if (!DirectStart.Armed)
        {
            return;
        }

        DirectStart.Armed = false;
        __instance.StartCoroutine(Advance(__instance, controller));
    }

    private static IEnumerator Advance(MatchMakerSideSelectionScreen screen, MatchMakerSideSelectionScreen.RaidSideSelectionScreenController controller)
    {
        yield return null;
        yield return null;
        try
        {
            if (screen == null || !screen.isActiveAndEnabled)
            {
                yield break;
            }

            DirectStart.MapArmed = true;
            controller.UpdateSideSelection(ESideType.Pmc);
            controller.ShowNextScreen();
            Plugin.Log("Direct start: side selection passed (PMC).");
        }
        catch (Exception e)
        {
            DirectStart.MapArmed = false;
            Plugin.LogError("Direct start (side) failed: " + e);
        }
    }
}

internal sealed class DirectStartMapPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MatchMakerSelectionLocationScreen), "Show", new[] { typeof(MatchMakerSelectionLocationScreen.SelectionLocationScreenController) });
    }

    [PatchPostfix]
    private static void Postfix(MatchMakerSelectionLocationScreen __instance, MatchMakerSelectionLocationScreen.SelectionLocationScreenController controller)
    {
        Plugin.Log("Direct start: map selection shown (armed: " + DirectStart.MapArmed + ").");
        if (!DirectStart.MapArmed)
        {
            return;
        }

        DirectStart.MapArmed = false;
        __instance.StartCoroutine(Advance(__instance, controller));
    }

    private static IEnumerator Advance(MatchMakerSelectionLocationScreen screen, MatchMakerSelectionLocationScreen.SelectionLocationScreenController controller)
    {
        yield return null;
        yield return null;
        try
        {
            if (screen == null || !screen.isActiveAndEnabled)
            {
                yield break;
            }

            var open = controller.Session.LocationSettings.locations.Values
                .Where(l => screen.DisplayLocation(l) && !l.Locked)
                .ToList();
            var current = screen.SelectedLocation;
            var pick = current != null && open.Any(l => l.Id == current.Id) ? current : open.Count == 1 ? open[0] : null;
            if (pick == null)
            {
                Plugin.Log("Direct start: " + open.Count + " maps are open (" + string.Join(", ", open.Select(l => l.Id)) + "), no single one to pick; the map selection stays.");
                yield break;
            }

            screen.OnLocationSelected(pick);
            if (screen.SelectedLocation == null || screen._acceptButton == null || !screen._acceptButton.gameObject.activeSelf)
            {
                Plugin.Log("Direct start: " + pick.Id + " cannot be accepted (level or lock); the map selection stays.");
                yield break;
            }

            // the READY button of the map selection (the one under location, ingame time and weather) goes on to the raid; the
            // accept button leads to the settings screens
            var ready = screen._readyButton != null && screen._readyButton.gameObject.activeSelf;
            DirectStart.RaidPending = true;
            DirectStart.AcceptArmed = true;
            Plugin.Log("Direct start: map " + screen.SelectedLocation.Id + " accepted, " + (ready ? "ready" : "next") + ".");
            if (ready)
            {
                controller.ShowReadyScreen();
            }
            else
            {
                controller.ShowNextScreen();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Direct start (map) failed: " + e);
        }
    }
}

internal sealed class DirectStartReadyPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MatchmakerOfflineRaidScreen), "Show", new[] { typeof(MatchmakerOfflineRaidScreen.OfflineRaidScreenController) });
    }

    [PatchPostfix]
    private static void Postfix(MatchmakerOfflineRaidScreen __instance)
    {
        Plugin.Log("Direct start: ready screen shown (armed: " + DirectStart.ReadyArmed + ").");
        if (!DirectStart.ReadyArmed)
        {
            return;
        }

        DirectStart.ReadyArmed = false;
        DirectStart.AcceptArmed = true;
        __instance.StartCoroutine(Advance(__instance));
    }

    private static IEnumerator Advance(MatchmakerOfflineRaidScreen screen)
    {
        yield return null;
        yield return null;
        try
        {
            if (screen == null || !screen.isActiveAndEnabled)
            {
                yield break;
            }

            if (screen._readyButton == null || !screen._readyButton.gameObject.activeSelf)
            {
                Plugin.Log("Direct start: the ready button is not available; the screen stays.");
                yield break;
            }

            Plugin.Log("Direct start: ready.");
            screen.OnReadyButtonClicked();
        }
        catch (Exception e)
        {
            Plugin.LogError("Direct start (ready) failed: " + e);
        }
    }
}

/// <summary>
/// The last step of the raid start (author 2026-11-26: it had to be pressed by hand): the screen with the location and the READY button (MatchMakerAcceptScreen). When Direct Start
/// brought the player here, READY is pressed by itself as soon as the button works (it waits for the matching status).
/// </summary>
internal sealed class DirectStartAcceptPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MatchMakerAcceptScreen), "Show", new[] { typeof(MatchMakerAcceptScreen.MatchmakerAcceptScreenController) });
    }

    [PatchPostfix]
    private static void Postfix(MatchMakerAcceptScreen __instance)
    {
        Plugin.Log("Direct start: the final screen was shown (armed: " + DirectStart.AcceptArmed + ").");
        if (!DirectStart.AcceptArmed)
        {
            return;
        }

        DirectStart.AcceptArmed = false;
        __instance.StartCoroutine(Press(__instance));
    }

    private static IEnumerator Press(MatchMakerAcceptScreen screen)
    {
        var until = Time.unscaledTime + 20f;
        yield return null;
        while (screen != null && screen.isActiveAndEnabled && Time.unscaledTime < until)
        {
            var button = screen._acceptButton;
            if (button != null && button.gameObject.activeInHierarchy && button.Interactable)
            {
                yield return new WaitForSeconds(0.3f);
                try
                {
                    Plugin.Log("Direct start: READY on the final screen.");
                    button.OnClick.Invoke();
                }
                catch (Exception e)
                {
                    Plugin.LogError("Direct start (final READY) failed: " + e);
                }

                yield break;
            }

            yield return null;
        }

        Plugin.Log("Direct start: the READY button of the final screen did not become usable within 20 s; press it by hand.");
    }
}

/// <summary>
/// Direct start without the screens (author 2026-12-05): "Escape from Tarkov" opens no side selection, map selection or ready screen. PMC and the open map are set and the game's own
/// "start matching" is called, which is all the last READY does. When anything does not fit, the screens come as before and are clicked through.
/// </summary>
internal sealed class DirectStartNoScreensPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MainMenuShowOperation), nameof(MainMenuShowOperation.method_44));
    }

    [PatchPrefix]
    private static bool Prefix(MainMenuShowOperation __instance)
    {
        if (!DirectStart.Armed || !Plugin.DirectStartNoScreens)
        {
            return true;
        }

        try
        {
            var settings = __instance.raidSettings_0;
            var all = __instance.iEftSession.LocationSettings.locations.Values.ToList();
            var open = all
                .Where(l => l.Enabled && !l.Locked && l.Id != "factory4_night" && l.Id != "Sandbox_high")
                .ToList();
            var current = settings.SelectedLocation;
            // the map selection lists one factory and one Ground Zero: the variant of the last raid counts as that one
            var listed = current?.Id == "factory4_night" ? "factory4_day" : current?.Id == "Sandbox_high" ? "Sandbox" : current?.Id;
            var pick = listed != null ? open.FirstOrDefault(l => l.Id == listed) : null;
            if (pick == null && open.Count == 1)
            {
                pick = open[0];
            }

            // Ground Zero is always the high one; factory goes by the time in the game (day or night map), as at a fast travel
            var variant = pick?.Id == "Sandbox" ? "Sandbox_high" : pick?.Id == "factory4_day" ? FastTravel.FactoryByTime() : null;
            if (variant != null)
            {
                pick = all.FirstOrDefault(l => l.Id == variant);
            }

            if (pick == null)
            {
                Plugin.Log("Direct start: no single map to take (" + open.Count + " open), the screens are clicked through.");
                return true;
            }

            if (pick.Id.StartsWith("factory4", StringComparison.Ordinal))
            {
                settings.SelectedDateTime = pick.Id == "factory4_night" ? JsonType.EDateTime.PAST : JsonType.EDateTime.CURR; // as the map selection does for the two
            }

            DirectStart.Armed = false;
            DirectStart.MapArmed = false;
            DirectStart.ReadyArmed = false;
            DirectStart.AcceptArmed = false;
            settings.Side = ESideType.Pmc;
            settings.SelectedLocation = pick;
            settings.KeyId = null;
            DirectStart.RaidPending = true;
            Plugin.Log("TEST direct start: no screens, PMC on " + pick.Id + ", matching starts.");
            __instance.method_27().HandleExceptions();
            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Direct start without screens failed, the screens are used: " + e);
            return true;
        }
    }
}
#endif
