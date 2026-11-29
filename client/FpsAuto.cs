using System;
using EFT.UI;
using UnityEngine;

namespace Professional;

/// <summary>
/// Shows the frame counter of the game by itself (author 2026-11-28): what the console command "fps 1" does is sent to the console once when the game has built it (setting Show FPS Counter, default on),
/// again when the counter is found switched off (the game switches it off with some screens), at most three tries each ten seconds.
/// </summary>
internal static class FpsAuto
{
    private static float _next;
    private static int _tries;
    private static bool _done;

    internal static void Tick()
    {
        if (_done || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 5f;
        if (!Plugin.ShowFps)
        {
            return;
        }

        try
        {
            var ui = MonoBehaviourSingleton<PreloaderUI>.Instance;
            if (ui == null || ui.Console == null || ui.FPSCounter == null)
            {
                return;
            }

            if (ui.FPSCounter.gameObject.activeInHierarchy)
            {
                _done = true;
                Plugin.Log("TEST fps counter: the counter of the game is shown - ok.");
                return;
            }

            if (_tries >= 3)
            {
                _done = true;
                Plugin.Log("Fps counter: the console did not switch it on in 3 tries.");
                return;
            }

            _tries++;
            _next = Time.unscaledTime + 10f;
            // the console class also has a TryCommand for a type of another assembly that is not referenced: the text one is called by name
            ui.Console.GetType().GetMethod("TryCommand", new[] { typeof(string) })?.Invoke(ui.Console, new object[] { "fps 1" });
            Plugin.Log("Fps counter: the console command 'fps 1' was sent (try " + _tries + ").");
        }
        catch (Exception e)
        {
            Plugin.Trace("Fps counter: " + e.Message);
        }
    }
}
