using System;
using System.Reflection;
using EFT;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using Professional.Core.Services;
using Professional.Shared.Data;

namespace Professional.Core.Patches;

internal class MenuShowPatch : ModulePatch
{
    private static bool _headlessUpdated;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(
            typeof(MenuScreen),
            "Show",
            new[]
            {
                typeof(MatchmakerPlayersController),
                typeof(EFT.Expansions.ExpansionsPlayerInfo),
                typeof(GameModeDescriptor),
                typeof(Profile),
                typeof(EFT.SeasonalRewards.SeasonalRewardController)
            });
    }

    [PatchPostfix]
    private static void Postfix()
    {
        ForcedSpawnService.Clear();

        if (ProCore.IsHeadless())
        {
            if (!_headlessUpdated)
            {
                _headlessUpdated = true;
                _ = CommunicationService.RefreshProfiState();
            }

            return;
        }

        if (ProCore.State.IsRefreshing)
        {
            return;
        }

        if (!CommunicationService.HasUnsentInRaidStatus()
            && (DateTime.UtcNow - ProCore.State.LastRefreshUtc).TotalSeconds < 30)
        {
            return;
        }

        ProCore.State.IsRefreshing = true;
        _ = CommunicationService.RefreshProfiState();
    }
}