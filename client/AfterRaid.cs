using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.UI.SessionEnd;
using HarmonyLib;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// The end of a raid goes straight to our main menu (author 2026-12-05): the result screens (exit status, kill list, statistics, experience) are not shown, the game's own way
/// "to the main menu" is taken as soon as the first of them comes, the game's menu shows as it is.
/// </summary>
internal static class AfterRaid
{
    private static SessionResultShowOperation _operation;

    internal sealed class OperationPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SessionResultShowOperation), nameof(SessionResultShowOperation.Init));

        [PatchPrefix]
        private static void Prefix(SessionResultShowOperation __instance)
        {
            if (!Plugin.SkipResultScreens)
            {
                return;
            }

            _operation = __instance;
        }
    }

    internal sealed class ExitStatusPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(SessionResultExitStatus).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .FirstOrDefault(m => m.Name == "Show" && m.GetParameters().Length == 1);

        [PatchPostfix]
        private static void Postfix(SessionResultExitStatus __instance)
        {
            if (Plugin.SkipResultScreens && _operation != null)
            {
                __instance.StartCoroutine(Leave());
            }
        }

        private static IEnumerator Leave()
        {
            yield return null;
            yield return null;
            var operation = _operation;
            _operation = null;
            try
            {
                if (operation != null)
                {
                    Plugin.Log("TEST after raid: the result screens are left out, to the main menu.");
                    operation.GoToMainMenu().HandleExceptions();
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("After raid: " + e);
            }
        }
    }
}
