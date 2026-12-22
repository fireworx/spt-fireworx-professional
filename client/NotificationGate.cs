using System;
using System.Linq;
using System.Reflection;
using EFT.Communications;
using HarmonyLib;
using UnityEngine;

namespace Professional;

/// <summary>
/// The experience and skill pop-ups in the bottom right that the trade operations cause are hidden:
/// while a trader screen of this addon is open and a short window after a trade operation is running,
/// game notifications are dropped. Outside the trader screen nothing is touched.
/// The addon's own messages go through Warn/Message and are always shown.
/// </summary>
public static class NotificationGate
{
    private static float _until;
    private static bool _own;

    // while one of our trader screens or the stash screen is open (and shortly after something was counted): everywhere else the game's pop-ups stay untouched
    public static bool Suppressing => !_own && (LocalTrade.Active || Time.unscaledTime < _until || StashScreen.Quiet);

    /// <summary>Drop game notifications for the next few seconds.</summary>
    public static void Open(float seconds)
    {
        _until = Math.Max(_until, Time.unscaledTime + seconds);
    }

    public static void Warn(string text) => Toasts.Add(text, true);

    public static void Message(string text) => Toasts.Add(text, false);

    /// <summary>A notice of a quest: it stays 15 seconds (author 2026-12-05).</summary>
    public static void Quest(string text) => Toasts.Add(text, false, 15f);

    public static void Install()
    {
        try
        {
            var harmony = new Harmony("dev.local.pro.notifications");
            var prefix = new HarmonyMethod(typeof(NotificationGate).GetMethod(nameof(Prefix),
                BindingFlags.Static | BindingFlags.NonPublic));
            var patched = 0;
            foreach (var method in typeof(NotificationManager)
                         .GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)
                         .Where(m => m.Name.StartsWith("Display", StringComparison.Ordinal) && !m.IsGenericMethod
                                     && m.Name != "DisplaySingletonNotification")) // 5.0: built into the other Display methods (no caller of its own), those are patched
            {
                try
                {
                    harmony.Patch(method, prefix: prefix);
                    patched++;
                }
                catch (Exception ex)
                {
                    Plugin.LogError("Could not patch " + method.Name + ": " + ex.Message);
                }
            }

            Plugin.Log("NotificationGate: patched " + patched + " notification method(s).");
        }
        catch (Exception ex)
        {
            Plugin.LogError("NotificationGate.Install: " + ex);
        }
    }

    private static bool Prefix(MethodBase __originalMethod, object[] __args)
    {
        if (Suppressing)
        {
            return false;
        }

        // the text notifications of the game are shown in our list (they lay on top of each other); the others (with a picture of their own) stay
        var name = __originalMethod.Name;
        if ((name == "DisplayMessageNotification" || name == "DisplayWarningNotification") && __args != null && __args.Length > 0 && __args[0] is string text)
        {
            Toasts.Add(text, name == "DisplayWarningNotification");
            return false;
        }

        return true;
    }
}
