using System;
using BepInEx.Bootstrap;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.Rendering;
using Professional.Core.Patches;
using Professional.Core.Services;
using Professional.Core.State;
using Professional.Shared;
using Professional.Shared.Models;

namespace Professional.Core;

/// <summary>
/// The core of PROFESSIONAL on the client (exfils and transits of the map, the trader screens, the spawn, the raid flow): a component that the plugin of the mod adds to its own object,
/// not a plugin of its own. Based on code under the MIT license (see LICENSE-MIT).
/// </summary>
public class ProCore : MonoBehaviour
{
    public ProCore(System.IntPtr pointer) : base(pointer)
    {
    }

    private static ManualLogSource _logger = BepInEx.Logging.Logger.CreateLogSource("PRO");
    public static ProState State { get; private set; } = new();

    public static void Log(string message)
    {
        _logger.LogInfo($"[PRO] {message}");
    }

    public static void LogError(string message)
    {
        _logger.LogError($"[PRO] {message}");
    }
    private void Awake()
    {
                State = new ProState();
        Professional.Plugin.EnablePatch(new CustomExfilPlacementPatch(), "CustomExfilPlacementPatch");
        Professional.Plugin.EnablePatch(new BoardKillPatch(), "BoardKillPatch");
        Professional.Plugin.EnablePatch(new TransitNeedsPatch(), "TransitNeedsPatch");
#if !SPT5
        Professional.Plugin.EnablePatch(new CustomExfilCleanupPatch(), "CustomExfilCleanupPatch");
#endif
        Professional.Plugin.EnablePatch(new CustomTransitRetryPatch(), "CustomTransitRetryPatch");
        Professional.Plugin.EnablePatch(new ExfiltrationPointOnTriggerEnterPatch(), "ExfiltrationPointOnTriggerEnterPatch");
        Professional.Plugin.EnablePatch(new ExfiltrationPointOnTriggerExitPatch(), "ExfiltrationPointOnTriggerExitPatch");
        Professional.Plugin.EnablePatch(new SpawnSystemSelectSpawnPointPatch(), "SpawnSystemSelectSpawnPointPatch");
        Professional.Plugin.EnablePatch(new ActiveHealthControllerPatch(), "ActiveHealthControllerPatch");
        Professional.Plugin.EnablePatch(new KeepFirStatusPatch(), "KeepFirStatusPatch");

        TryEnableAbpsCompatibilityPatches();

        Professional.Plugin.EnablePatch(new MenuShowPatch(), "MenuShowPatch");
        Professional.Plugin.EnablePatch(new TryGetLocationByIdPatch(), "TryGetLocationByIdPatch");

        if (IsHeadless())
        {
            Log($"Loaded in headless mode");
            return;
        }

        Professional.Plugin.EnablePatch(new MatchMakerSideSelectionScreenPatch(), "MatchMakerSideSelectionScreenPatch");
        Professional.Plugin.EnablePatch(new BlockTraderMailClaimAllPatch(), "BlockTraderMailClaimAllPatch");
        Professional.Plugin.EnablePatch(new BlockTraderMailClaimGetPatch(), "BlockTraderMailClaimGetPatch");
#if !SPT5
        Professional.Plugin.EnablePatch(new SkipInsuranceFlowPatch(), "SkipInsuranceFlowPatch");
#endif
        UIMessageService.Create(transform);
        Log("loaded");
    }

    private void Update()
    {
        RaidService.HandleExfilUpdatePolling();

        if (IsHeadless())
        {
            return;
        }

        ActiveHealthControllerPatch.UpdateFallDamageArming();
        ExfilService.ResolvePendingSpawnOverlapSuppression();
    }

    public static bool IsHeadless()
    {
        return Application.isBatchMode
               || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;
    }

    private static void TryEnableAbpsCompatibilityPatches()
    {
        if (!Chainloader.PluginInfos.ContainsKey("com.acidphantasm.botplacementsystem"))
        {
            return;
        }

        try
        {
            Professional.Plugin.EnablePatch(new ABPSPmcDistancePatch(), "ABPSPmcDistancePatch");
            Professional.Plugin.EnablePatch(new ABPSScavDistancePatch(), "ABPSScavDistancePatch");
        }
        catch (Exception ex)
        {
            LogError(
                $"Failed to enable ABPS compatibility patches, your ABPS version is not supported - Skipping - failed patch: {ex.Message}");
        }
    }
}
