using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Services.InRaid;
using Professional.Shared.Data;
using Professional.Shared.Enums;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using Professional.Server.Core.Config;
using Professional.Server.Core.Services;
using Professional.Shared.Definitions;
using Professional.Server.Core.State;

namespace Professional.Server.Core.Patches;

public sealed class RaidEndPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(LocationLifecycleService).GetMethod(
            "HandlePostRaidPmc",
            BindingFlags.Instance | BindingFlags.NonPublic,
            Type.DefaultBinder,
            [
                typeof(MongoId),
                typeof(SptProfile),
                typeof(PmcData),
                typeof(bool),
                typeof(bool),
                typeof(bool),
                typeof(EndLocalRaidRequestData),
                typeof(string)
            ],
            null
        )!;
    }

    [PatchPrefix]
    public static void Prefix(MongoId sessionId, SptProfile fullServerProfile, bool isDead, bool isTransfer,
        EndLocalRaidRequestData request, string locationName, out HashSet<string>? __state)
    {
        __state = null;
        Professional.Server.ProRaidLedger.Clear(sessionId.ToString()); // the raid ended: the profile has what was carried

        if (!isDead && ProService.ShouldApplyProfiRules(sessionId))
        {
            __state = StateService.WithState(sessionId, state =>
                state.RaidFirItems?.Count > 0
                    ? new HashSet<string>(state.RaidFirItems)
                    : null);
        }

        HandleRaidEnd(sessionId, fullServerProfile, isDead, isTransfer, request, locationName);
    }

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, SptProfile fullServerProfile, bool isDead, bool isTransfer,
        HashSet<string>? __state)
    {
        try
        {
            if (!ProService.ShouldApplyProfiRules(sessionId))
            {
                return;
            }

            StateService.WithState(sessionId, state =>
                HandleFirItems(sessionId, fullServerProfile, isDead, isTransfer, __state, state));
        }
        catch (Exception ex)
        {
            ProLogger.Error($"RaidEndPatch failed to handle fir items: {ex}");
        }
    }

    private static void HandleFirItems(MongoId sessionId, SptProfile fullServerProfile, bool isDead, bool isTransfer,
        HashSet<string>? __state, ProSessionState state)
    {
        var items = fullServerProfile.CharacterData?.PmcData?.Inventory?.Items;
        if (items == null)
        {
            return;
        }

        if (__state?.Count > 0 && !isDead)
        {
            foreach (var item in items)
            {
                if (__state.Contains(item.Id))
                {
                    item.Upd ??= new Upd();
                    item.Upd.SpawnedInSession = true;
                }
            }
        }

        var isOwnHideout = !string.IsNullOrEmpty(state.HideoutState?.Id) &&
                           state.LastExit == $"{HideoutService.HideoutIdPrefix}{state.HideoutState?.Id}";

        if ((isTransfer || !isOwnHideout) && !isDead)
        {
            var equipmentRootId = fullServerProfile.CharacterData?.PmcData?.Inventory?.Equipment?.ToString();
            var equippedIds = GetEquipmentIds(items, equipmentRootId);
            var firIds = new HashSet<string>();
            foreach (var item in items)
            {
                if (item.Upd?.SpawnedInSession == true && equippedIds.Contains(item.Id))
                {
                    firIds.Add(item.Id);
                }
            }

            state.RaidFirItems = firIds.Count > 0 ? firIds : null;
        }
        else
        {
            state.RaidFirItems = null;
        }

        StateService.SaveState(sessionId, state);
    }

    public static void HandleRaidEnd(MongoId sessionId, SptProfile profile, bool isDead, bool isTransfer,
        EndLocalRaidRequestData request, string locationName)
    {
        if (!ProService.ShouldApplyProfiRules(sessionId))
        {
            return;
        }

        StateService.WithState(sessionId, state =>
            HandleRaidEndLocked(sessionId, profile, isDead, isTransfer, request, locationName, state));
    }

    private static void HandleRaidEndLocked(MongoId sessionId, SptProfile profile, bool isDead, bool isTransfer,
        EndLocalRaidRequestData request, string locationName, ProSessionState state)
    {
        var locationMapE = ProLocations.NormaliseMapName(locationName);
        var locationMapStr = locationMapE.ToString();
        RaidRuntimeState.Left(sessionId);

        if (isDead)
        {
            state.Resume = null;
            // after a death the player wakes up at his hideout (author 2026-11-26: no options)
            var hideoutMap = ProLocations.NormaliseMapName(state.HideoutState?.Map);
            if (hideoutMap != RaidLocation.Nil)
            {
                state.CurrentMap = hideoutMap.ToString();
                state.LastExit = $"{HideoutService.HideoutIdPrefix}{state.HideoutState?.Id}";
                state.TransitState = null;
            }
            else
            {
                ProLogger.Warning($"Death: no valid hideout for {sessionId}; staying at {state.CurrentMap}.");
                MailerService.SendMail(sessionId, Messages.OnDeathHideoutFailed());
            }

            StateService.SaveState(sessionId, state);
            return;
        }

        // this is used to hopefully just ignore this map and its extracts/transits to make it semi compatible..
        // since labyrinth does not have any templates we can use, we handle labyrinth the same way.
        // (author 2026-11-26: the labyrinth is reached by debug travel now, so its raids end like the others: to the hideout, or on by a transit)
        if (string.Equals(locationName, "icebreaker", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        state.TransitState = null;
        state.CurrentMap = locationMapStr;
        state.LastExit = GetExtractIdentifier(request.Results?.ExitName, locationMapE, locationName);

        if (isTransfer)
        {
            state.TransitState = new TransitState
            {
                FromMap = locationMapStr,
                ToMap = ProLocations.NormaliseMapName(request.LocationTransit?.Location).ToString(),
                ExitName = state.LastExit
            };

            state.CurrentMap = state.TransitState.ToMap;
        }
        else
        {
            // "Exit and save" at a trader's door: the next raid goes on at that door (the client names the place shortly before; it is put there at the start)
            var resume = state.Resume;
            var resumeLocation = resume == null || DateTime.UtcNow - resume.SetAtUtc > Professional.Server.ProExitPoint.Valid ? null : Professional.Server.ProDoorBinds.LocationOf(resume.Map);
            var resumeMap = resumeLocation == null ? RaidLocation.Nil : ProLocations.NormaliseMapName(resumeLocation);
            if (resumeMap != RaidLocation.Nil)
            {
                state.CurrentMap = resumeMap.ToString();
                state.LastExit = HideoutService.TraderLocations.FirstOrDefault(x => x.Raid == resumeMap)?.ExfilIdentifier ?? "";
                state.TransitState = null;
                Professional.Server.ProLog.Info("TEST raid end: exit and save at a trader's door on " + state.CurrentMap + ", the next raid goes on there - ok.");
            }
            else if (ProLocations.NormaliseMapName(state.HideoutState?.Map) is var hideoutMap && hideoutMap != RaidLocation.Nil && !string.IsNullOrEmpty(state.HideoutState?.Id))
            {
                state.Resume = null;
                state.CurrentMap = hideoutMap.ToString();
                state.LastExit = $"{HideoutService.HideoutIdPrefix}{state.HideoutState!.Id}";
                state.TransitState = null;
                Professional.Server.ProLog.Info("TEST raid end: the extraction at " + (request.Results?.ExitName ?? "?") + " brings the player to his hideout on " + state.CurrentMap + " - ok.");
            }

            HideoutService.UpdateTraderAccess(profile.CharacterData!.PmcData!, state);
        }

        ProService.PersistProfileIfPossible(sessionId);
        StateService.SaveState(sessionId, state);
    }

    private static HashSet<string> GetEquipmentIds(List<Item> items, string? equipmentRootId)
    {
        var result = new HashSet<string>();
        if (string.IsNullOrEmpty(equipmentRootId))
        {
            return result;
        }

        var childrenByParent = new Dictionary<string, List<Item>>();
        foreach (var item in items)
        {
            var parentId = item.ParentId;
            if (string.IsNullOrEmpty(parentId))
            {
                continue;
            }

            if (!childrenByParent.TryGetValue(parentId, out var itemsList))
            {
                itemsList = new List<Item>();
                childrenByParent[parentId] = itemsList;
            }

            itemsList.Add(item);
        }

        var queue = new Queue<string>();
        queue.Enqueue(equipmentRootId);

        while (queue.Count > 0)
        {
            var parentId = queue.Dequeue();
            if (!childrenByParent.TryGetValue(parentId, out var children))
            {
                continue;
            }

            foreach (var child in children)
            {
                if (result.Add(child.Id))
                {
                    queue.Enqueue(child.Id);
                }
            }
        }

        return result;
    }

    public static string GetExtractIdentifier(string? exitName, RaidLocation raid, string mapName)
    {
        if (string.IsNullOrWhiteSpace(exitName))
        {
            return string.Empty;
        }

        // its a hideout, we need the ID
        if (exitName.IndexOf(HideoutService.HideoutNamePrefix, StringComparison.OrdinalIgnoreCase) == 0)
        {
            return ExfilService.FindHideoutExfilByDisplayName(raid, mapName, exitName)?.Identifier ?? string.Empty;
        }

        var match = ExfilService.FindCustomExfil(raid, mapName, exitName);
        return match?.Identifier ?? exitName;
    }
}