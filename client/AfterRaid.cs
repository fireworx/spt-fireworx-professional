using System;
using System.Collections;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.UI.SessionEnd;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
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
        // 5.0: Init is built into its callers; the static Execute (called once by the game) makes the operation and gives it back
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SessionResultShowOperation), nameof(SessionResultShowOperation.Execute));

        [PatchPostfix]
        private static void Postfix(SessionResultShowOperation __result)
        {
            if (!Plugin.SkipResultScreens)
            {
                return;
            }

            _operation = __result;
        }
    }

    internal sealed class ExitStatusPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => typeof(SessionResultExitStatus).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .FirstOrDefault(m => m.Name == "Show" && m.GetParameters().Length == 1);

        [PatchPostfix]
        private static void Postfix(SessionResultExitStatus __instance)
        {
            if (Plugin.SkipResultScreens) // the operation may come after the screen (Execute shows it before it returns): Leave looks two frames later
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
