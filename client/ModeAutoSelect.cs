#if SPT5
using System;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using CharacterSelectionResult = EFT.UI.CharacterSelectionScreen.CharacterSelectionResult;
using ScreenController = EFT.UI.CharacterSelectionScreen.CharacterSelectionScreenController;

namespace Professional;

/// <summary>
/// SPT 5.0 (author 2026-12-22, replaces the search for a PVE button once a second): the game starts with a screen where profile and mode are chosen and only PvE can be taken.
/// The game asks TarkovApplication.ShowCharacterSelectionScreen for the choice and waits for it; the answer is given at once (PvE with its profile, as SELECT or CREATE would),
/// so the screen never shows. A new profile still goes to the character creation. Without a PvE slot that can be taken the screen shows as the game has it.
/// </summary>
internal static class ModeAutoSelect
{
    internal static CharacterSelectionProfileData PveSlot(CharacterSelectionDataResponse data)
    {
        if (data == null || !data.ContainsKey(EGameMode.Pve))
        {
            return null;
        }

        var pve = data[EGameMode.Pve];
        if (pve == null || pve.IsLocked || pve.IsAvailableForPurchase)
        {
            return null;
        }

        return pve.IsSelectable || pve.IsEmpty ? pve : null;
    }

    internal static MethodBase Method(Type type, string name, int count) => AccessTools.GetDeclaredMethods(type).FirstOrDefault(m => m.Name == name && m.GetParameters().Length == count);
}

/// <summary>The choice is answered before the screen shows.</summary>
internal sealed class ModeSkipPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => ModeAutoSelect.Method(typeof(TarkovApplication), nameof(TarkovApplication.ShowCharacterSelectionScreen), 7);

    [PatchPrefix]
    private static bool Prefix(CharacterSelectionDataResponse data, ref Il2CppSystem.Threading.Tasks.Task<CharacterSelectionResult> __result)
    {
        try
        {
            var pve = ModeAutoSelect.PveSlot(data);
            if (pve == null)
            {
                Plugin.Log("Mode select: no PvE slot to take, the screen shows as the game has it.");
                return true;
            }

            var done = new Il2CppSystem.Threading.Tasks.TaskCompletionSource<CharacterSelectionResult>();
            done.SetResult(new CharacterSelectionResult(EGameMode.Pve, pve, false));
            __result = done.Task;
            Plugin.Log("TEST mode select: the profile and mode screen was skipped, PvE " + (pve.IsEmpty ? "(new profile, to the character creation)" : "(" + pve.Nickname + ", level " + pve.Level + ")") + " - ok.");
            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Mode select: could not skip the screen, it shows: " + e.Message);
            return true;
        }
    }
}

/// <summary>Only if the screen shows after all: PvE is chosen on it.</summary>
internal sealed class ModeScreenShowPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => ModeAutoSelect.Method(typeof(CharacterSelectionScreen), nameof(CharacterSelectionScreen.Show), 1);

    [PatchPostfix]
    private static void Postfix(ScreenController controller)
    {
        try
        {
            if (controller == null || !controller.AwaitingSelection)
            {
                return;
            }

            var pve = ModeAutoSelect.PveSlot(controller.Data);
            if (pve != null)
            {
                controller.Submit(EGameMode.Pve, pve);
                Plugin.Log("TEST mode select: the screen showed, PvE was chosen on it - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Mode select: " + e.Message);
        }
    }
}
#endif
