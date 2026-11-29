using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Services.Profile;
using Professional.Shared.Data;
using Professional.Server.Core.Config;
using Professional.Server.Core.Services;
using Professional.Server.Core.State;

namespace Professional.Server.Core.Patches;

public sealed class ProfileCreatePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(CreateProfileService).GetMethod(nameof(CreateProfileService.CreateProfile))!;
    }

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, ref ValueTask<string> __result)
    {
        __result = RunAfterCreate(__result, sessionId);
    }

    private static async ValueTask<string> RunAfterCreate(ValueTask<string> original, MongoId sessionId)
    {
        string profileId = await original.ConfigureAwait(false);
        CreateProfile(sessionId);
        return profileId;
    }

    public static void CreateProfile(MongoId sessionId)
    {
        if (!ProService.ShouldApplyProfiRules(sessionId))
        {
            return;
        }

        var pmc = ProService.GetPmcProfile(sessionId);
        if (pmc?.CharacterData?.PmcData == null)
        {
            ProLogger.Error($"BootstrapProfile did not modify profile for {sessionId}; PMC null {sessionId}");
            return;
        }

        StateService.WithState(sessionId, state =>
        {
            ProService.ApplyFreshStart(state);
            state.IsNewCharacter = true;
            StateService.SaveState(sessionId, state);
        });

        var changed = InitializeNewCharacter(sessionId, pmc);
        if (!changed)
        {
            StateService.WithState(sessionId, state =>
            {
                state.CurrentMap = "";
                state.LastExit = "";
                StateService.SaveState(sessionId, state);
            });
            ProLogger.Error(
                $"BootstrapProfile did not modify profile for {sessionId}; InitializeNewCharacter did not complete.");
            return;
        }

        var pmcData = pmc.CharacterData!.PmcData!;
        var kept = pmcData.Inventory?.Items?.Where(x => x.ParentId == pmcData.Inventory.Equipment).ToList() ?? [];
        Professional.Server.ProLog.Info("TEST fresh start: " + sessionId + " starts on " + StateService.GetState(sessionId).CurrentMap + " at the hideout door, the equipment holds " + kept.Count + " item(s) ("
            + string.Join(", ", kept.Select(x => x.SlotId + "=" + x.Template)) + "), the stash holds " + (pmcData.Inventory?.Items?.Count(x => x.SlotId == "hideout") ?? 0) + " item(s) - ok.");
        StateService.WithState(sessionId,
            state => HideoutService.UpdateTraderAccess(pmcData, state));
        ProService.PersistProfileIfPossible(sessionId);
        ProLogger.Success($"activated Profi profile for {sessionId}.");
    }

    private static bool InitializeNewCharacter(MongoId sessionId, SptProfile pmc)
    {
        if (pmc.CharacterData?.PmcData == null)
        {
            ProLogger.Error("InitializeNewCharacter: PmcData was null.");
            return false;
        }

        var inventory = pmc.CharacterData.PmcData.Inventory;
        if (inventory == null)
        {
            ProLogger.Error("InitializeNewCharacter: inventory was null.");
            return false;
        }

        var items = inventory.Items;
        if (items == null)
        {
            ProLogger.Error("InitializeNewCharacter: inventory items list was null.");
            return false;
        }

        RaidRuntimeState.Left(sessionId);
        ProService.WipeItems(sessionId, pmc.CharacterData.PmcData, true, true);
        return true;
    }
}