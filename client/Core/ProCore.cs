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
        new CustomExfilPlacementPatch().Enable();
        new BoardKillPatch().Enable();
        new TransitNeedsPatch().Enable();
        new CustomExfilCleanupPatch().Enable();
        new CustomTransitRetryPatch().Enable();
        new ExfiltrationPointOnTriggerEnterPatch().Enable();
        new ExfiltrationPointOnTriggerExitPatch().Enable();
        new SpawnSystemSelectSpawnPointPatch().Enable();
        new ActiveHealthControllerPatch().Enable();
        new KeepFirStatusPatch().Enable();

        TryEnableAbpsCompatibilityPatches();

        new MenuShowPatch().Enable();
        new TryGetLocationByIdPatch().Enable();

        if (IsHeadless())
        {
            Log($"Loaded in headless mode");
            return;
        }

        new MatchMakerSideSelectionScreenPatch().Enable();
        new BlockTraderMailClaimAllPatch().Enable();
        new BlockTraderMailClaimGetPatch().Enable();
        new SkipInsuranceFlowPatch().Enable();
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
            new ABPSPmcDistancePatch().Enable();
            new ABPSScavDistancePatch().Enable();
        }
        catch (Exception ex)
        {
            LogError(
                $"Failed to enable ABPS compatibility patches, your ABPS version is not supported - Skipping - failed patch: {ex.Message}");
        }
    }
}
