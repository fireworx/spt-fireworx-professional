using System;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;

namespace Professional;

/// <summary>
/// No 3D character on the deploy screens (author 2026-11-24: the figure that can be turned, shown at the raid start and at a transit). The character view is a performance eater, so
/// it is not loaded at all (author 2026-11-26: it should do nothing when it is not drawn): <c>PlayerModelView.Show</c> of the screens "Matchmaker Time Has Come" and "MatchMaker
/// AcceptScreen" returns at once without building the model, the poser, the weapon and the camera. The view only says "loading complete" so the screens do not wait for it; the callback
/// that would turn the figure (the rotator) is not called. Earlier the view was shrunk to scale zero, which made the IK solver send "Look rotation viewing vector is zero" without end.
/// The inventory and the other places with a character are not touched.
/// </summary>
internal static class NoDeployCharacter
{
    private static int _skipped;

    public static void Install()
    {
        var harmony = new Harmony("pro.nodeploycharacter");
        var target = typeof(PlayerModelView).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly)
            .FirstOrDefault(m => m.Name == "Show" && m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType.Name == "PlayerVisualRepresentation");
        if (target == null)
        {
            Plugin.Log("Deploy screens: PlayerModelView.Show(PlayerVisualRepresentation) not found, the 3D character stays as the game has it.");
            return;
        }

        harmony.Patch(target, prefix: new HarmonyMethod(typeof(NoDeployCharacter), nameof(Skip)));
        Plugin.Log("Deploy screens: the 3D character is not loaded (PlayerModelView.Show skipped on the deploy screens).");
    }

    #if SPT5
        private static bool Skip(PlayerModelView __instance, ref Il2CppSystem.Threading.Tasks.Task __result)
        {
            if (!SkipCore(__instance))
            {
                __result = Il2.Completed<bool>(true); // Task<object> cannot exist in IL2CPP (TypeLoadException in the log)
                return false;
            }

            return true;
        }
#else
        private static bool Skip(PlayerModelView __instance, ref Task __result)
        {
            if (!SkipCore(__instance))
            {
                __result = Task.CompletedTask;
                return false;
            }

            return true;
        }
#endif

        private static bool SkipCore(PlayerModelView __instance)
        {
            try
            {
                if (__instance == null || (__instance.GetComponentInParent<MatchmakerTimeHasCome>(true) == null && __instance.GetComponentInParent<MatchMakerAcceptScreen>(true) == null))
                {
                    return true;
                }

                __instance.LoadingComplete = true;
                _skipped++;
                if (_skipped == 1 || _skipped % 20 == 0)
                {
                    Plugin.Log("TEST deploy character: the 3D character of the deploy screen was not loaded (" + _skipped + "x) - ok.");
                }

                return false;
            }
            catch (Exception e)
            {
                Plugin.Trace("Deploy character skipping failed: " + e.Message);
                return true;
            }
        }
}