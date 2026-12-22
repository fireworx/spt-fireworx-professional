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
        SkipTutorial(sessionId, pmc);
        ProService.PersistProfileIfPossible(sessionId);
        ProLogger.Success($"activated Profi profile for {sessionId}.");
    }

    /// <summary>
    /// A new profile has the tutorial done (author 2026-12-11): the game does not start the tutorial raid, and the profile gets what SPT gives at its end (EndLocalRaidAsync, sandbox_start):
    /// the items of the tutorial count as found and its experience is added.
    /// </summary>
    private static void SkipTutorial(MongoId sessionId, SptProfile profile)
    {
        try
        {
            if (profile.SptData == null || profile.SptData.TutorialCompleted == true)
            {
                return;
            }

            profile.SptData.TutorialCompleted = true;
            var pmc = profile.CharacterData!.PmcData!;
            var helper = ReflectionUtil.GetService<SPTarkov.Server.Core.Helpers.Profile.ProfileHelper>();
            var config = ReflectionUtil.GetService<SPTarkov.Server.Core.Models.Spt.Config.InRaidConfig>();
            var found = 0;
            if (helper != null && config != null)
            {
                foreach (var key in helper.MarkCompletableItemsFound(pmc, config.TutorialCompletableItems).Keys)
                {
                    pmc.Encyclopedia ??= new Dictionary<MongoId, bool>();
                    pmc.Encyclopedia.TryAdd(key, false);
                    found++;
                }

                pmc.Info!.Experience = pmc.Info.Experience.GetValueOrDefault() + config.TutorialExperience;
                pmc.Info.Level = helper.GetLevelFromExperience(pmc.Info.Experience.Value);
            }

            Professional.Server.ProLog.Info("TEST tutorial: the new profile " + sessionId + " has the tutorial done (" + found + " item(s) found, experience " + pmc.Info?.Experience + ", level " + pmc.Info?.Level + ") - ok.");
        }
        catch (Exception e)
        {
            Professional.Server.ProLog.Error("skip tutorial", e);
        }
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