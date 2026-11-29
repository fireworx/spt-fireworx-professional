using System;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using BepInEx;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The version line of the own start screen: the version text of SPT with the name and version of this add-on behind it. The text of SPT is only read, never changed (the content
/// guidelines of sp-mod.com forbid changing the version watermark from SPT 4.1 on). It is found by its content ("SPT 4.1.6 - ..."), once.
/// </summary>
internal static class VersionLabel
{
    private static readonly Regex SptText = new Regex(@"SPT \d+\.\d+", RegexOptions.Compiled);
    private static float _next;
    private static TMP_Text _tmp;
    private static Text _legacy;

    /// <summary>The line for the start screen (SPT and ours), or null while the menu has not made the SPT text yet.</summary>
    internal static string Current
    {
        get
        {
            var spt = _tmp != null ? _tmp.text : _legacy != null ? _legacy.text : null;
            return spt == null ? null : spt + "  |  " + Own;
        }
    }

    /// <summary>The own part of the line: name and version of this add-on.</summary>
    internal static string Own => "PROFESSIONAL " + (typeof(Plugin).GetCustomAttribute<BepInPlugin>()?.Version?.ToString() ?? "");

    public static void Tick()
    {
        if (_tmp != null || _legacy != null || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 1f;
        try
        {
            _tmp = Resources.FindObjectsOfTypeAll<TMP_Text>().FirstOrDefault(t => t != null && t.gameObject.scene.IsValid() && t.text != null && SptText.IsMatch(t.text));
            if (_tmp == null)
            {
                _legacy = Resources.FindObjectsOfTypeAll<Text>().FirstOrDefault(t => t != null && t.gameObject.scene.IsValid() && t.text != null && SptText.IsMatch(t.text));
            }

            if (_tmp != null || _legacy != null)
            {
                Plugin.Log("Version label: found the SPT version text (" + (_tmp != null ? _tmp.name : _legacy.name) + "), it is only read.");
            }
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 30f;
            Plugin.LogError("Version label failed: " + e.Message);
        }
    }
}
