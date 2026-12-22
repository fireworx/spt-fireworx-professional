using System;
using System.Reflection;
using EFT.UI;
using EFT.UI.Matchmaker;
using SPTushonka.Reflection.Patching;
using TMPro;
using UnityEngine;

namespace Professional.Core.Patches;

// Nicked from https://github.com/dwesterwick/SPTHardcoreRules <3
internal class MatchMakerSideSelectionScreenPatch : ModulePatch
{
    private const string BlockMessage = "Disabled (PROFESSIONAL)";

    protected override MethodBase GetTargetMethod()
    {
        return typeof(MatchMakerSideSelectionScreen).GetMethod(nameof(MatchMakerSideSelectionScreen.Update),
            BindingFlags.Public | BindingFlags.Instance);
    }

    [PatchPostfix]
    protected static void PatchPostfix(MatchMakerSideSelectionScreen __instance)
    {
        // SPT 5.0: no field injection (____savagesButton) on interop types ("No such field defined"), the fields are properties of the screen
        var savagesButton = __instance._savagesButton;
        var blockMessage = __instance._savageBlockMessage;
        var blocker = __instance._savageBlocker;
        var modelView = __instance._savageModelView;
        savagesButton?.GameObject?.SetActive(false);
        modelView?.GameObject?.SetActive(false);
        if (blockMessage != null)
        {
            blockMessage.gameObject.SetActive(true);
            if (!string.Equals(blockMessage.text, BlockMessage, StringComparison.Ordinal))
            {
                blockMessage.SetText(BlockMessage);
            }
        }

        if (blocker != null)
        {
            blocker.alpha = 0.3f;
        }
    }
}