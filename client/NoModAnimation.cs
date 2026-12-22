using System;
using System.Linq;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// No weapon animation while modifying the weapon in the hands (author 2026-11-28: the hands play attaching and taking off a part). In the game a mod operation of the firearm controller
/// (<c>AddModOperation</c>, <c>RemoveModOperation</c>) starts the animation (<c>FirearmsAnimator.SetupMod</c>) and ends when the animation calls <c>OnModChanged</c>; <c>FastForward</c>
/// ends it at once. A postfix after <c>Start</c> does that. Only for the own player in a raid, where modding is the free Modify of the add-on (the game does not allow it in a raid otherwise).
/// </summary>
internal static class ModAnimation
{
    /// <summary>The Start(item, slot, callback) of the operation itself. A search by name only found the Start() of the base class of all firearm operations: every reload, draw and idle was ended at
    /// once (found 2026-11-28 in the log: "Idling", "SpawnOperation", "Remove" were skipped), the likely reason why the weapon hung.</summary>
    internal static MethodBase StartOf(Type operation) =>
        operation.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).FirstOrDefault(m => m.Name == "Start" && m.GetParameters().Length == 3);

    internal static void Skip(object operation)
    {
        try
        {
            if (!Plugin.NoModAnimation || !Plugin.IsInRaid() || operation == null)
            {
                return;
            }

            var type = operation.GetType();
            if (type.Name != "AddModOperation" && type.Name != "RemoveModOperation")
            {
                return; // only the two operations of a part
            }

            var player = (type.GetProperty("Player", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(operation)
                          ?? type.GetField("Player", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(operation)) as Player;
            if (player == null || !player.IsYourPlayer)
            {
                return;
            }

            var stateOf = type.GetProperty("State", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var before = stateOf?.GetValue(operation);
            type.GetMethod("FastForward", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.Invoke(operation, null);
            Plugin.Log("TEST mod animation: the animation of attaching or taking off a part was skipped (" + type.Name + ", state " + before + " -> " + stateOf?.GetValue(operation) + ") - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Mod animation: " + e.Message);
        }
    }
}

internal sealed class NoAddModAnimationPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        var controller = AccessTools.Inner(typeof(Player), "FirearmController");
        var operation = controller == null ? null : AccessTools.Inner(controller, "AddModOperation");
        return operation == null ? null : ModAnimation.StartOf(operation);
    }

    [PatchPostfix]
    private static void Postfix(object __instance) => ModAnimation.Skip(__instance);
}

internal sealed class NoRemoveModAnimationPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        var controller = AccessTools.Inner(typeof(Player), "FirearmController");
        var operation = controller == null ? null : AccessTools.Inner(controller, "RemoveModOperation");
        return operation == null ? null : ModAnimation.StartOf(operation);
    }

    [PatchPostfix]
    private static void Postfix(object __instance) => ModAnimation.Skip(__instance);
}

/// <summary>
/// The animator itself is not told to play the modding animation (author 2026-11-28: with only the fast forward the hands still played it and the weapon hung): <c>FirearmsAnimator.SetupMod(true)</c>
/// is skipped for the local raid; the operation is ended at once by <see cref="ModAnimation"/>.
/// </summary>
internal sealed class NoSetupModAnimatorPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(FirearmsAnimator), "SetupMod");

    [PatchPrefix]
    private static bool Prefix(bool modSet) => !(modSet && Plugin.NoModAnimation && Plugin.IsInRaid());
}