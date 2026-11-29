using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Utils;
using Professional.Shared.Data;
using Professional.Shared.Enums;
using Professional.Shared.Models;
using Professional.Server.Core.Config;
using Professional.Server.Core.Models;
using Professional.Server.Core.Services;
using Professional.Shared.Definitions;
using Professional.Server.Core.State;

namespace Professional.Server.Core.Routes;

[Injectable]
public class ProRouter(
    JsonUtil jsonUtil) : StaticRouter(jsonUtil, [
    new RouteAction(
        "/pro/sync/state",
        (_, info, sessionID, _, _) =>
        {
            return ValueTask.FromResult<object>(
                jsonUtil.Serialize(HandleSyncStateRoute(sessionID, info as SyncStateServerRequest)) ??
                throw new NullReferenceException("Could not serialize sync response"));
        },
        typeof(SyncStateServerRequest)
    ),
    new RouteAction<GetExfilDataServerRequest>(
        "/pro/sync/exfils",
        (_, payload, sessionID, _, _) =>
        {
            return ValueTask.FromResult(jsonUtil.Serialize(HandleSyncExfilRoute(sessionID, payload)) ??
                                        throw new NullReferenceException("Could not serialize sync response"));
        }
    ),
])
{
    private static SyncStateResponse HandleSyncStateRoute(MongoId sessionId, SyncStateServerRequest? payload)
    {
        var response = new SyncStateResponse
        {
            CurrentMap = ""
        };

        if (payload?.InRaid == false)
        {
            RaidRuntimeState.Left(sessionId);
        }

        if (!ProService.ShouldApplyProfiRules(sessionId))
        {
            response.CustomExfils = ExfilService.BuildCustomExfilSnapshot();

            if (ProService.IsHeadlessSession(sessionId))
            {
                response.QuestExfils = BuildHeadlessQuestExfilUnion(sessionId);
            }

            return response;
        }

        var pmc = ProService.GetPmcProfile(sessionId);
        if (pmc == null || pmc.CharacterData?.PmcData == null)
        {
            ProLogger.Error($"PMC data is null {sessionId}");
            response.CustomExfils = ExfilService.BuildCustomExfilSnapshot();
            return response;
        }

        var pmcData = pmc.CharacterData.PmcData;
        StateService.WithState(sessionId, state =>
        {
            // load their hideout first time
            if (ExfilService.AddHideoutExfil(pmcData, state))
            {
                ExfilService.BuildCustomExfilSnapshot(true);
            }

            response.CustomExfils = ExfilService.BuildCustomExfilSnapshot();
            response.QuestExfils = QuestService.BuildExfilList(state);
            response.CurrentMap = ProService.GetCurrentRaidId(sessionId, state);
            response.NewCharacter = string.IsNullOrEmpty(state.CurrentMap);
            response.RaidFirItems = state.RaidFirItems != null
                ? new HashSet<string>(state.RaidFirItems)
                : new HashSet<string>();
        });

        return response;
    }

    private static Dictionary<string, List<string>> BuildHeadlessQuestExfilUnion(MongoId headlessSessionId)
    {
        var members = FikaAdapter.GetHeadlessMatchMemberSessionIds(headlessSessionId);
        if (members == null || members.Count == 0)
        {
            var requester = FikaAdapter.GetRaidOwnerSessionId(headlessSessionId);
            members = requester == headlessSessionId
                ? Array.Empty<MongoId>()
                : new[] { requester };
        }

        var questIds = new HashSet<string>();
        foreach (var member in members)
        {
            if (member == headlessSessionId)
            {
                continue;
            }

            // skips headless entries, unknown ids (scav-side fika player ids) and missing profiles.
            if (!ProService.ShouldApplyProfiRules(member))
            {
                continue;
            }

            var memberQuestIds = StateService.WithState(member, state => state.QuestExfils.ToList());
            questIds.UnionWith(memberQuestIds);
        }

        return QuestService.BuildExfilList(questIds);
    }

    private static SyncExfilResponse HandleSyncExfilRoute(MongoId _, GetExfilDataServerRequest payload)
    {
        var (version, snapshot) = ExfilService.GetSnapshotWithVersion();
        var response = new SyncExfilResponse
        {
            Version = version,
        };

        if (payload.Version != version)
        {
            response.CustomExfils = snapshot;
        }

        return response;
    }
}