using System;
using System.Collections.Generic;
using System.Linq;

namespace Professional;

/// <summary>Switches the drag settings of UI Fixes off while one of our virtual stashes is on screen (messages window, rented trader stash, the stash in the raid) and puts them back afterwards (author 2026-11-26: they handle items in ways that do not fit virtual stashes and made the game throw). The general "Enable Multiselect" is left alone: its change handler needs the main menu and throws a NullReferenceException in a raid.</summary>
internal static class UiFixesGuard
{
    private static readonly string[] Keys = { "Enable Multiselect In Raid", "Enable Multiselect with Shift-Click", "Enable In-Place Item Swapping", "Reload Magazines In-Place", "Merge stacks on quick move", "Highlight Quick Move Target", "Highlight Quick Equip Target" };
    private static readonly Dictionary<BepInEx.Configuration.ConfigEntryBase, object> Saved = new Dictionary<BepInEx.Configuration.ConfigEntryBase, object>();

    private static bool _on;
    private static BepInEx.Configuration.ConfigFile _config;
    private static bool _savedFlag = true;

    internal static void Tick()
    {
        var wanted = MessagesWindow.Visible || RentStashScreen.Active || StashScreen.Active;
        if (wanted && !_on)
        {
            _on = true;
            Quiet();
        }
        else if (!wanted && _on)
        {
            _on = false;
            Restore();
        }
    }

    private static void Quiet()
    {
        try
        {
            if (!Chainloader.PluginInfos.TryGetValue("com.tyfon.uifixes", out var info) || info.Instance == null)
            {
                return;
            }

            var config = (info.Instance as BepInEx.Unity.IL2CPP.BasePlugin)?.Config;
            // the switch is for this session only: the file of UI Fixes must not get the false values (they stayed there when the game was closed with a virtual stash open, 2026-11-28 found: all seven false, drag and drop
            // for normal looting gone); so the config is not saved while the values are off
            _config = config;
            _savedFlag = config.SaveOnConfigSet;
            config.SaveOnConfigSet = false;
            foreach (var definition in config.Keys.ToList())
            {
                var entry = config[definition];
                if (Keys.Contains(definition.Key) && entry.SettingType == typeof(bool) && (bool)entry.BoxedValue)
                {
                    Saved[entry] = entry.BoxedValue;
                    entry.BoxedValue = false;
                }
            }

            Plugin.Log("TEST UI Fixes: drag settings switched off while a virtual stash is open (" + Saved.Count + " of " + Keys.Length + ") - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("UI Fixes settings: " + e.Message);
        }
    }

    private static void Restore()
    {
        try
        {
            foreach (var pair in Saved)
            {
                pair.Key.BoxedValue = pair.Value;
            }

            if (_config != null)
            {
                _config.SaveOnConfigSet = _savedFlag;
                _config = null;
            }

            Plugin.Log("TEST UI Fixes: drag settings put back - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Putting the UI Fixes settings back: " + e.Message);
        }

        Saved.Clear();
    }
}
