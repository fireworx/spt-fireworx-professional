using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// The experience of the Search skill does not shrink with our shorter search time (author 2026-11-28): the game gives factor times the seconds a search took; when the setting Search Time cuts the waits to
/// a share of the game's time, the seconds are made as long as they would have been (divided by the share), so containers and bodies give what they give in the game.
/// </summary>
internal sealed class SearchXpPatch : ModulePatch
{
    /// <summary>Set while the fixed experience of a loose item is given: it is not scaled.</summary>
    internal static bool Bypass;

    private static FieldInfo _start;
    private static bool _logged;

    protected override MethodBase GetTargetMethod()
    {
        var type = AccessTools.TypeByName("EFT.SkillManager+SkillAction");
        _start = type?.GetField("StartTime", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return type == null ? null : AccessTools.Method(type, "Complete");
    }

    [PatchPrefix]
    private static void Prefix(object __instance, ref float val)
    {
        try
        {
            var percent = Plugin.SearchTimePercent;
            if (Bypass || percent >= 100 || percent <= 0)
            {
                return;
            }

            var skills = GamePlayerOwner.MyPlayer?.Skills;
            if (skills == null || !ReferenceEquals(__instance, skills.SearchAction))
            {
                return;
            }

            var scale = 100f / percent;
            if (_start != null && _start.GetValue(__instance) is float start && start > 0f)
            {
                // the elapsed time (now minus the start) times the scale: the start is moved back
                _start.SetValue(__instance, Time.time - (Time.time - start) * scale);
            }
            else
            {
                val *= scale;
            }

            if (!_logged)
            {
                _logged = true;
                Plugin.Log("TEST search xp: the Search experience is not cut by the shorter search time (" + percent + " % -> x" + Math.Round(scale, 2) + ") - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Search xp patch: " + e.Message);
        }
    }
}
