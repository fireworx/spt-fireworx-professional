#if !SPT5 // SPT 5.0 port: switched off until it is made for the new game (see notes/PORT-SPT5.md)
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional.Core.Patches;

public class SkipInsuranceFlowPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(MainMenuShowOperation), "method_51");
    }

    [PatchPrefix]
    public static bool Prefix(MainMenuShowOperation __instance)
    {
        __instance.method_52();
        return false;
    }
}
#endif
