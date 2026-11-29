using System.Reflection;
using System.Runtime.CompilerServices;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using Professional.Server.Core.Services;
using Professional.Shared.Definitions;

namespace Professional.Server.Core.Patches;

public sealed class ProfileBootstrapPatch : AbstractPatch
{
    private static readonly ConditionalWeakTable<PmcData, AppliedMemo> AppliedMemos = new();

    private sealed class AppliedMemo
    {
        public long StateVersion = -1;
    }

    protected override MethodBase GetTargetMethod()
    {
        return typeof(ProfileHelper).GetMethod(nameof(ProfileHelper.GetPmcProfile))!;
    }

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, ref PmcData? __result)
    {
        BootstrapProfile(sessionId, __result);
    }

    public static void BootstrapProfile(MongoId sessionId, PmcData? pmc)
    {
        try
        {
            if (pmc == null)
            {
                return;
            }

            if (AppliedMemos.TryGetValue(pmc, out var applied)
                && Volatile.Read(ref applied.StateVersion) == StateService.GetStateVersion(sessionId))
            {
                return;
            }

            if (!ProService.ShouldApplyProfiRules(sessionId))
            {
                return;
            }

            var entryVersion = StateService.GetStateVersion(sessionId);

            StateService.WithState(sessionId, state =>
            {
                if (state.Version != Professional.Shared.ProModInfo.Version)
                {
                    state.Version = Professional.Shared.ProModInfo.Version;
                    StateService.SaveState(sessionId, state);
                }
                pmc.Quests?.RemoveAll(q => QuestService.RemovedQuestIds.Contains(q.QId.ToString()));
                HideoutService.UpdateTraderAccess(pmc, state);
                ApplyRaidFirItems(pmc, state);
                Volatile.Write(ref AppliedMemos.GetOrCreateValue(pmc).StateVersion, entryVersion);
            });
        }
        catch (Exception ex)
        {
            ProLogger.Error($"Profile updating failed: {ex}");
        }
    }

    private static void ApplyRaidFirItems(PmcData pmc, ProSessionState state)
    {
        if (state.RaidFirItems is not { Count: > 0 })
        {
            return;
        }

        var items = pmc.Inventory?.Items;
        if (items == null)
        {
            return;
        }

        var firIds = new HashSet<string>(state.RaidFirItems);
        foreach (var item in items)
        {
            if (!firIds.Contains(item.Id))
            {
                continue;
            }

            item.Upd ??= new Upd();
            item.Upd.SpawnedInSession = true;
        }
    }
}