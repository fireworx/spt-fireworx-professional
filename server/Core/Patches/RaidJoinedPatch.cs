using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using Professional.Shared.Data;
using Professional.Shared.Enums;
using Professional.Server.Core.Config;
using Professional.Server.Core.Services;
using Professional.Server.Core.State;

namespace Professional.Server.Core.Patches;

public sealed class RaidJoinPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(MatchController).GetMethod(nameof(MatchController.StartLocalRaidAsync))!;
    }

    [PatchPrefix]
    public static void Prefix(MongoId sessionId, StartLocalRaidRequestData request)
    {
        var serverOwnerSessionId = FikaAdapter.GetRaidOwnerSessionId(sessionId);
        HandleRaidEntry(serverOwnerSessionId, request);
    }

    public static void HandleRaidEntry(MongoId sessionId, StartLocalRaidRequestData request)
    {
        if (!ProService.ShouldApplyProfiRules(sessionId))
        {
            return;
        }

        var pmc = ProService.GetPmcProfile(sessionId);
        if (pmc?.CharacterData?.PmcData == null)
        {
            ProLogger.Error($"Raid-entry hook could not resolve PMC profile for {sessionId}.");
            return;
        }

        var mapName = request.Location;
        if (mapName == null)
        {
            ProLogger.Error($"Raid-entry error: request.Location is null");
            return;
        }

        var mapNameE = ProLocations.NormaliseMapName(mapName);

        // GroundZero fix
        if (mapNameE == RaidLocation.GroundZero)
        {
            var picked = ProService.GetGroundZeroMapIdForSession(sessionId);
            if (!string.Equals(mapName, picked, StringComparison.OrdinalIgnoreCase))
            {
                request.Location = picked;
            }
        }

        var (enabled, wasNewCharacter) = StateService.WithState(sessionId, state =>
        {
            if (string.IsNullOrEmpty(state.CurrentMap) && mapNameE != RaidLocation.Nil)
            {
                state.TransitState = null;
                state.CurrentMap = mapNameE.ToString();
                state.LastExit = "";
            }

            var wasNew = state.IsNewCharacter;
            state.IsNewCharacter = false;
            StateService.SaveState(sessionId, state);
            return (true, wasNew);
        });

        if (!enabled)
        {
            return;
        }

        RaidRuntimeState.Entered(sessionId);

        ProService.PersistProfileIfPossible(sessionId);
    }
}