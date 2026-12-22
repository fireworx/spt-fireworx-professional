using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// A bot that dies keeps the weapon in its hands (author 2026-12-11: "the dropped weapons litter everything"): the game throws it to the ground through DropCurrentController; for a dead bot
/// that is left out and the game goes on as after the drop (its callback runs). The weapon stays in the body's slot and is looted from there.
/// </summary>
internal sealed class BotKeepWeaponPatch : ModulePatch
{
    private static int _logged;

    // ClientPlayer overrides the method of Player; the bots of a local raid are ClientPlayers (LocalPlayer), the patch sits on the override
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ClientPlayer), nameof(ClientPlayer.DropCurrentController));

    [PatchPrefix]
    private static bool Prefix(Player __instance, Il2CppSystem.Action __0) => Run(__instance, __0);

    internal static bool Run(Player __instance, Il2CppSystem.Action __0)
    {
        try
        {
            if (__instance == null || __instance.IsYourPlayer || __instance.HealthController == null || __instance.HealthController.IsAlive)
            {
                return true;
            }

            if (_logged++ < 5)
            {
                Plugin.Log("TEST bot keeps weapon: " + __instance.Profile?.Info?.Settings?.Role + " died, its weapon stays in its gear - ok.");
            }

            __0?.Invoke();
            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Bot keeps weapon: " + e.Message);
            return true;
        }
    }
}

/// <summary>The same on the method of Player, for a bot that is not a ClientPlayer (the override above stops before it reaches this one, the callback runs once).</summary>
internal sealed class BotKeepWeaponBasePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Player), nameof(Player.DropCurrentController));

    [PatchPrefix]
    private static bool Prefix(Player __instance, Il2CppSystem.Action __0) => BotKeepWeaponPatch.Run(__instance, __0);
}
