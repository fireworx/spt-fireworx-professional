using System;
using System.Reflection;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// No insurance (author 2026-11-27, TODO 22): the "Insure" entry of the context menu is not offered and the insurance window does not open. The server does not process insurance either
/// (server/ProInsuranceOff.cs).
/// </summary>
internal sealed class InsuranceOffPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        var type = AccessTools.TypeByName("EFT.UI.BaseItemContextInteractions");
        return type == null ? null : AccessTools.Method(type, "IsActive", new[] { typeof(EItemInfoButton) });
    }

    [PatchPostfix]
    private static void Postfix(EItemInfoButton button, ref bool __result)
    {
        if (button == EItemInfoButton.Insure)
        {
            __result = false;
        }
    }
}

internal sealed class InsuranceWindowOffPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EFT.UI.ItemUiContext), "OpenInsuranceWindow");

    [PatchPrefix]
    private static bool Prefix() => false;
}