using System.Collections.Concurrent;
using System.Linq;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Extensions;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public class ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.fireworx.professional";
    public string Name { get; init; } = "PROFESSIONAL";
    public string Author { get; init; } = "FireWorx";
    public SemanticVersioning.Version Version { get; init; } = new("3.0.0");
    public SemanticVersioning.Range SptVersion { get; init; } = new(">=5.0.0-0");
    public bool HasPrepatcher { get; init; }
    public string? Url { get; init; }
    public string License { get; init; } = "MIT";
    public List<string>? Contributors { get; init; }
    public List<string>? Incompatibilities { get; init; }

    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; }
}

public sealed class UnlockRequest : IRequestData
{
    public string? TraderId { get; set; }
}

public sealed class UnlockResponse : ProResponse
{

}

/// <summary>
/// Extra routes for the trader-zone client addon. Only uses Profi's public API
/// (the services of the core), no core file is changed.
/// </summary>
[Injectable]
public class ProMainRouter(JsonUtil jsonUtil, ProfileHelper profileHelper, SPTarkov.Server.Core.Services.Commerce.MailSendService mailSend,
    SPTarkov.Server.Core.Helpers.Quest.QuestHelper questHelper,
    SPTarkov.Server.Core.Helpers.Quest.QuestRewardHelper questRewards,
    SPTarkov.Server.Core.Routers.EventOutputHolder outputs,
    SPTarkov.Server.Core.Utils.Cloners.ICloner cloner,
    TraderHelper traderHelper,
    HandbookHelper handbookHelper,
    SPTarkov.Server.Core.Controllers.HideoutController hideoutController,
    SPTarkov.Server.Core.Models.Spt.Tables.HideoutTable hideoutTable,
    SPTarkov.Server.Core.Models.Spt.Tables.TradersTable tradersTable,
    IServiceProvider services,
    SPTarkov.Server.Core.Controllers.InventoryController inventoryController,
    SPTarkov.Server.Core.Routers.EventOutputHolder outputHolder,
    SPTarkov.Server.Core.Helpers.Quest.QuestMessageHelper questMessages,
    SPTarkov.Server.Core.Servers.Ws.SptWebSocketConnectionHandler webSockets) : StaticRouter(jsonUtil, ProProduction.Wrap(profileHelper, ProMailStore.Wrap(profileHelper, services, ProStashStore.Wrap(profileHelper, services, hideoutTable, [
    // exfil identifier -> trader ids bound to it (trader_locations.json + other mods' AddTraderLocations)
    new RouteAction(
        "/pro/map",
        (_, _, sessionID, _, _) =>
        {
            if (ProLog.Enabled)
            {
                ProLog.Trace("raid start (map requested), " + ProHideout.Snapshot(profileHelper.GetPmcProfile(sessionID)) + "; " + ProDebugTravel.StateLine(sessionID));
            }

            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var loc in Core.Services.HideoutService.GetTraderLocations())
            {
                if (string.IsNullOrWhiteSpace(loc.ExfilIdentifier) || string.IsNullOrWhiteSpace(loc.TraderId))
                {
                    continue;
                }

                if (!map.TryGetValue(loc.ExfilIdentifier, out var list))
                {
                    map[loc.ExfilIdentifier] = list = new List<string>();
                }

                if (!list.Contains(loc.TraderId))
                {
                    list.Add(loc.TraderId);
                }
            }

            return ValueTask.FromResult<object>(jsonUtil.Serialize(map) ?? "{}");
        },
        typeof(UnlockRequest) // body is ignored
    ),
    // moving a character to a new version of the game (author 2026-12-11): export, the files to import, import (inside the stash store: the stash is attached)
    new RouteAction<TransferRequest>(
        "/pro/stash/transfer/export",
        (_, _, sessionID, _, _) => ValueTask.FromResult(jsonUtil.Serialize(ProTransfer.Export(sessionID, profileHelper, jsonUtil, (SPTarkov.Server.Core.Helpers.Items.ItemHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Items.ItemHelper))!, ProTransfer.ThisVersion)) ?? "{}")
    ),
    new RouteAction<TransferRequest>(
        "/pro/stash/transfer/info",
        (_, _, _, _, _) => ValueTask.FromResult(jsonUtil.Serialize(ProTransfer.Info()) ?? "{}")
    ),
    new RouteAction<TransferRequest>(
        "/pro/stash/transfer/import",
        (_, payload, sessionID, _, _) => ValueTask.FromResult(jsonUtil.Serialize(ProTransfer.Import(sessionID, payload, profileHelper, jsonUtil, (SPTarkov.Server.Core.Helpers.Items.ItemHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Items.ItemHelper))!, hideoutController, outputHolder, hideoutTable)) ?? "{}")
    ),
    // GIVE in the handbook (debug menu on): one item as a system message, ammo 100, money 100 000
    new RouteAction<GiveRequest>(
        "/pro/give",
        (_, payload, sessionID, _, _) => ValueTask.FromResult(jsonUtil.Serialize(ProGive.Run(sessionID, payload, services)) ?? "{}")
    ),
    // mails the plan maps made by PRO (ProMapItems) to the player as a system message (author 2026-12-11: spt give did not deliver them)
    new RouteAction(
        "/pro/maps/send",
        (_, _, sessionID, _, _) =>
        {
            var items = ProMapItems.Ids.Select(id => new Item { Id = new MongoId(), Template = id, Upd = new Upd { StackObjectsCount = 1 } }).ToList();
            mailSend.SendSystemMessageToPlayer(sessionID, "PRO: plan maps of Ground Zero, Streets, Reserve, Labs, Lighthouse and Labyrinth", items, 172800L);
            ProLog.Info("TEST plan maps sent: " + items.Count + " to " + sessionID);
            return ValueTask.FromResult<object>("{\"sent\":" + items.Count + "}");
        },
        typeof(UnlockRequest) // body is ignored
    ),
    // enable a trader for the running raid so its screen can be opened (Profi disables all but
    // the trader of the exit you used, and only re-enables at raid end)
    new RouteAction<UnlockRequest>(
        "/pro/unlock",
        (_, payload, sessionID, _, _) =>
        {
            var response = new UnlockResponse();
            var traderId = payload?.TraderId;

            if (string.IsNullOrWhiteSpace(traderId) ||
                !(Core.Services.HideoutService.GetTraderLocations().Any(t => string.Equals(t.TraderId, traderId, StringComparison.Ordinal))
                  || ProDoorBinds.DoorsOf(sessionID).Any(d => d.Entries.Contains(traderId))))
            {
                response.Error = "unknown trader";
            }
            else
            {
                var pmc = profileHelper.GetPmcProfile(sessionID);
                if (pmc?.TradersInfo != null && pmc.TradersInfo.TryGetValue(new MongoId(traderId), out var info))
                {
                    info.Disabled = false;
                    info.Unlocked = true;
                    response.Ok = true;
                }
                else
                {
                    response.Error = "trader not in profile";
                }
            }

            return ValueTask.FromResult(jsonUtil.Serialize(response) ?? "{}");
        }
    ),
    new RouteAction(
        "/pro/log",
        (_, _, _, _, _) =>
        {
            ProLog.FromClient = true;
            ProLog.Trace("log switched on by the client");
            return ValueTask.FromResult<object>(jsonUtil.Serialize(new { Folder = ProLog.Folder, File = ProLog.FileName }) ?? "{}");
        },
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/hideout/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProHideout.List(sessionID, profileHelper, hideoutTable)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<HideoutBuildRequest>(
        "/pro/hideout/build",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProHideout.Build(sessionID, payload, profileHelper, hideoutTable, hideoutController, outputHolder)) ?? "{}")
    ),
    new RouteAction<HideoutContributeRequest>(
        "/pro/hideout/contribute",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProHideout.Contribute(sessionID, payload, profileHelper, hideoutTable)) ?? "{}")
    ),
    new RouteAction(
        "/pro/needs",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProNeeds.Get(sessionID, profileHelper, hideoutTable, questHelper, jsonUtil, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<QuestTrackRequest>(
        "/pro/quests/track",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProQuestTrack.Set(sessionID, payload)) ?? "{}")
    ),
    new RouteAction(
        "/pro/questzones",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProNeeds.QuestZones(sessionID, profileHelper, questHelper, traderHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<WishlistSetRequest>(
        "/pro/wishlist/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProWishlist.Set(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction(
        "/pro/handbook/world",
        (_, _, _, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProHandbookWorld.World()) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/handbook/list",
        (_, _, _, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProHandbook.List()) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/settings/list",
        (_, _, _, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProSettingProfiles.List()) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<SettingProfileRequest>(
        "/pro/settings/save",
        (_, payload, _, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProSettingProfiles.SaveAndTell(payload, webSockets)) ?? "{}")
    ),
    new RouteAction<SettingProfileRequest>(
        "/pro/settings/load",
        (_, payload, _, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProSettingProfiles.Load(payload)) ?? "{}")
    ),
    new RouteAction<SettingProfileRequest>(
        "/pro/settings/delete",
        (_, payload, _, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProSettingProfiles.Delete(payload)) ?? "{}")
    ),
    new RouteAction(
        "/pro/loot/wipes",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProPersistentLoot.Wipes(sessionID)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<LootWipeRequest>(
        "/pro/loot/wipe",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProPersistentLoot.Wipe(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<WishCraftRequest>(
        "/pro/wishcraft/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProWishCraft.Set(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<WishStationRequest>(
        "/pro/wishstation/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProWishStation.Set(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction(
        "/pro/wishcraft/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProWishCraft.List(sessionID, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<BotKeepRequest>(
        "/pro/bots/save",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBotKeep.Save(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<BotKeepRequest>(
        "/pro/bots/load",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBotKeep.Load(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<WishlistSyncRequest>(
        "/pro/wishlist/sync",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProWishlist.Sync(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<KeysRequest>(
        "/pro/keys",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProKeys.Get(sessionID, payload, profileHelper, services, null)) ?? "{}")
    ),
    new RouteAction(
        "/pro/briefing",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProBriefing.Handle(sessionID, profileHelper, services, hideoutTable)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<UnpackRequest>(
        "/pro/unpack",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProUnpack.Run(sessionID, payload, profileHelper, inventoryController, outputHolder, mailSend)) ?? "{}")
    ),
    new RouteAction<MailKeepRequest>(
        "/pro/settings/mail",
        (_, payload, sessionID, _, _) =>
        {
            ProMailKeep.Set(sessionID.ToString(), payload.Forever);
            return ValueTask.FromResult("{}");
        }
    ),
    new RouteAction(
        "/pro/doorbind/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProDoorBinds.Info(sessionID, tradersTable, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<DoorBindRequest>(
        "/pro/doorbind/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProDoorBinds.Set(sessionID, payload, tradersTable, profileHelper)) ?? "{}")
    ),
    new RouteAction<HideoutMoveRequest>(
        "/pro/hideoutmove/try",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProHideoutMove.Try(sessionID, payload)) ?? "{}")
    ),
    new RouteAction(
        "/pro/builds/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProBuilds.List(sessionID, profileHelper, questHelper, jsonUtil)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<ExitPointRequest>(
        "/pro/exitpoint/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProExitPoint.Set(sessionID, payload)) ?? "{}")
    ),
    new RouteAction(
        "/pro/exitpoint/take",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProExitPoint.Take(sessionID)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<KeepRateRequest>(
        "/pro/keepcase/rate",
        (_, payload, sessionID, _, _) =>
        {
            ProKeepCase.SetRate(sessionID.ToString(), payload.Rate);
            return ValueTask.FromResult("{}");
        }
    ),
    new RouteAction(
        "/pro/keepcase/last",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProKeepCase.Last(sessionID.ToString())) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<DoorsRequest>(
        "/pro/doors",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProDoors.Handle(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<KeyDiscoverRequest>(
        "/pro/keys/discover",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProKeys.Discover(sessionID, payload)) ?? "{}")
    ),
    new RouteAction(
        "/pro/keyring/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProKeyring.List(sessionID, profileHelper, services, null)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<KeyringRequest>(
        "/pro/keyring/put",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProKeyring.Put(sessionID, payload, profileHelper, services, null)) ?? "{}")
    ),
    new RouteAction<KeyringRequest>(
        "/pro/keyring/take",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProKeyring.Take(sessionID, payload, profileHelper, services, null, mailSend, outputs)) ?? "{}")
    ),
    new RouteAction<KeyringRequest>(
        "/pro/keyring/use",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProKeyring.Use(sessionID, payload, profileHelper, services, null)) ?? "{}")
    ),
    new RouteAction(
        "/pro/hideout/recipes",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProCraft.List(sessionID, profileHelper, hideoutTable)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<CraftRequest>(
        "/pro/hideout/craft",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProCraft.Craft(sessionID, payload, profileHelper, hideoutTable, hideoutController, outputHolder)) ?? "{}")
    ),
    new RouteAction<PowerRequest>(
        "/pro/hideout/power",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRegen.Drain(sessionID, payload, profileHelper, hideoutTable, services)) ?? "{}")
    ),
    new RouteAction(
        "/pro/hideout/regen",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProRegen.Rates(sessionID, profileHelper, hideoutTable, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/rest/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProRest.Info(sessionID, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<RestRequest>(
        "/pro/rest/sleep",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRest.Sleep(sessionID, payload, profileHelper, hideoutTable, services)) ?? "{}")
    ),
    new RouteAction(
        "/pro/gym/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProGym.Info(sessionID, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<GymStateRequest>(
        "/pro/gym/state",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGym.SetState(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction(
        "/pro/gym/train",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProGym.Train(sessionID, profileHelper, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/scavcase/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProScav.List(sessionID, profileHelper, hideoutTable, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<CraftRequest>(
        "/pro/scavcase/start",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProScav.Start(sessionID, payload, profileHelper, hideoutTable, hideoutController, outputHolder)) ?? "{}")
    ),
    new RouteAction<CraftRequest>(
        "/pro/scavcase/collect",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProScav.Collect(sessionID, payload, profileHelper, hideoutController, outputHolder, services)) ?? "{}")
    ),
    new RouteAction(
        "/pro/cultist/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProCultist.Info(sessionID, profileHelper, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<StashTakeRequest>(
        "/pro/cultist/put",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProCultist.Put(sessionID, payload, profileHelper, services)) ?? "{}")
    ),
    new RouteAction<StashTakeRequest>(
        "/pro/cultist/return",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProCultist.Return(sessionID, payload, profileHelper, services, mailSend, outputHolder)) ?? "{}")
    ),
    new RouteAction(
        "/pro/cultist/start",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProCultist.Start(sessionID, profileHelper, hideoutController, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/cultist/collect",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProCultist.Collect(sessionID, profileHelper, services, mailSend, outputHolder)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<StandsRequest>(
        "/pro/stands/info",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStandStore.Around(sessionID, profileHelper, services, hideoutTable, () => ProStands.Info(sessionID, profileHelper, services, hideoutTable, payload))) ?? "{}")
    ),
    new RouteAction<StandsRequest>(
        "/pro/stands/put",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStandStore.Around(sessionID, profileHelper, services, hideoutTable, () => ProStands.Put(sessionID, payload, profileHelper, services, hideoutTable))) ?? "{}")
    ),
    new RouteAction<StandsRequest>(
        "/pro/stands/load",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStandStore.Around(sessionID, profileHelper, services, hideoutTable, () => ProStands.LoadAll(sessionID, profileHelper, hideoutTable))) ?? "{}")
    ),
    new RouteAction<StandsRequest>(
        "/pro/stands/save",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStandStore.Around(sessionID, profileHelper, services, hideoutTable, () => ProStands.Save(sessionID, payload, profileHelper, hideoutTable))) ?? "{}")
    ),
    new RouteAction<StandsRequest>(
        "/pro/stands/plan",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStands.Plan(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<StandsRequest>(
        "/pro/stands/take",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStandStore.Around(sessionID, profileHelper, services, hideoutTable, () => ProStands.Take(sessionID, payload, profileHelper, services, hideoutTable, mailSend, outputHolder))) ?? "{}")
    ),
    new RouteAction(
        "/pro/weapontable/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProWeaponTable.Info(sessionID, profileHelper, services, jsonUtil)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<TableRequest>(
        "/pro/weapontable/put",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProWeaponTable.Put(sessionID, payload, profileHelper, jsonUtil)) ?? "{}")
    ),
    new RouteAction<TableRequest>(
        "/pro/weapontable/take",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProWeaponTable.Take(sessionID, payload, profileHelper, services, mailSend, outputHolder.GetOutput(sessionID), jsonUtil)) ?? "{}")
    ),
    new RouteAction<TableRequest>(
        "/pro/weapontable/save",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProWeaponTable.Save(sessionID, payload, profileHelper, jsonUtil)) ?? "{}")
    ),
    new RouteAction(
        "/pro/stashfull/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProStashFull.Info(sessionID, profileHelper, services, mailSend, outputHolder.GetOutput(sessionID))) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/stashfull/rev",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProStashFull.Rev(sessionID, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<GearPinRequest>(
        "/pro/gear/pin",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGear.Pin(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<GearSyncRequest>(
        "/pro/gear/sync",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGear.Sync(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<GearMoveRequest>(
        "/pro/gear/move",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGear.Move(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<StashDeltaRequest>(
        "/pro/stashfull/delta",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStashFull.Delta(sessionID, payload, profileHelper, services, mailSend, outputHolder.GetOutput(sessionID))) ?? "{}")
    ),
    new RouteAction(
        "/pro/discovery/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProDiscovery.Info(sessionID, profileHelper, jsonUtil)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/transit/spawns",
        (_, _, _, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProTransits.Spawns()) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/transit/links",
        (_, _, _, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProTransits.Links()) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/transit/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProTransits.List(sessionID, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<TransitSetRequest>(
        "/pro/transit/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTransits.Set(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<TransitNeedsRequest>(
        "/pro/transit/needs",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTransits.Needs(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<TransitPointRequest>(
        "/pro/transit/point",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTransits.Point(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<TransitDeleteRequest>(
        "/pro/transit/delete",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTransits.Delete(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<TransitArrivalRequest>(
        "/pro/transit/arrival",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTransits.Arrival(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction(
        "/pro/network/reset",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProTransits.ResetNetwork(sessionID, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<StockRequest>(
        "/pro/stock/list",
        (_, _, sessionID, _, _) =>
        {
            ProStock.Services = services;
            return ValueTask.FromResult(jsonUtil.Serialize(ProStock.List(sessionID, profileHelper, hideoutTable)) ?? "{}");
        }
    ),
    new RouteAction<StockRequest>(
        "/pro/stock/set",
        (_, payload, sessionID, _, _) =>
        {
            ProStock.Services = services;
            return ValueTask.FromResult(jsonUtil.Serialize(ProStock.Set(sessionID, payload, profileHelper, hideoutTable)) ?? "{}");
        }
    ),
    new RouteAction<BackupRequest>(
        "/pro/incompatible", // asked once when the game starts
        (_, _, sessionID, _, _) =>
        {
            Core.Services.ProService.BackToHideoutAtStart(sessionID);
            return ValueTask.FromResult(jsonUtil.Serialize(new { Mods = ProIncompatible.Found(), Overlaps = ProPatchOverlap.Found() }) ?? "{}");
        }
    ),
    new RouteAction<BackupRequest>(
        "/pro/backups/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBackup.List(sessionID.ToString())) ?? "{}")
    ),
    new RouteAction<BackupRequest>(
        "/pro/backups/restore",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(ProAdmin.Allowed(sessionID, profileHelper) ? jsonUtil.Serialize(ProBackup.Order(sessionID.ToString(), payload)) ?? "{}" : "{\"Ok\":false,\"Error\":\"not allowed\"}")
    ),
    new RouteAction<BotCapRequest>(
        "/pro/botcap",
        (_, payload, _, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBotCap.Apply(payload)) ?? "{}")
    ),
    new RouteAction(
        "/pro/debug/allowed",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(new { Allowed = ProAdmin.Allowed(sessionID, profileHelper) }) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/debugtravel/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(ProAdmin.Allowed(sessionID, profileHelper)
                ? jsonUtil.Serialize(ProDebugTravel.List(sessionID)) ?? "{}"
                : "{\"Ok\":false,\"Error\":\"not allowed\"}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<DiscoveryDebugRequest>(
        "/pro/discovery/debug",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(ProAdmin.Allowed(sessionID, profileHelper)
                ? jsonUtil.Serialize(ProDiscovery.Debug(sessionID, payload, profileHelper, jsonUtil)) ?? "{}"
                : "{\"Ok\":false,\"Error\":\"not allowed\"}")
    ),
    new RouteAction<DiscoveryRequest>(
        "/pro/discovery/mark",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProDiscovery.Mark(sessionID, payload, profileHelper, jsonUtil)) ?? "{}")
    ),
    new RouteAction<RentRequest>(
        "/pro/rentstash/info",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRentStash.Info(sessionID, payload, profileHelper, jsonUtil)) ?? "{}")
    ),
    new RouteAction<RentRequest>(
        "/pro/rentstash/rent",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRentStash.Rent(sessionID, payload, profileHelper, jsonUtil)) ?? "{}")
    ),
    new RouteAction<RentRequest>(
        "/pro/rentstash/put",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRentStash.Put(sessionID, payload, profileHelper, jsonUtil)) ?? "{}")
    ),
    new RouteAction<RentRequest>(
        "/pro/rentstash/take",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRentStash.Take(sessionID, payload, profileHelper, jsonUtil)) ?? "{}")
    ),
    new RouteAction<RentRequest>(
        "/pro/rentstash/save",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRentStash.Save(sessionID, payload, profileHelper, jsonUtil)) ?? "{}")
    ),
    new RouteAction<FogRequest>(
        "/pro/fog/get",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProFog.Get(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<FogRequest>(
        "/pro/fog/forget",
        (_, payload, _, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProFog.Forget(payload)) ?? "{}")
    ),
    new RouteAction<FogRequest>(
        "/pro/fog/put",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProFog.Put(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<GunBuildRequest>(
        "/pro/gunbuild/list",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGunBuilds.List(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<GunBuildRequest>(
        "/pro/gunbuild/save",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGunBuilds.Save(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<GunBuildRequest>(
        "/pro/gunbuild/delete",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGunBuilds.Delete(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction(
        "/pro/hideout/ready",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProCraft.Ready(sessionID, profileHelper, hideoutTable, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<TraderListRequest>(
        "/pro/trader/list",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTrader.List(sessionID, payload, profileHelper, (SPTarkov.Server.Core.Helpers.Traders.TraderHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Traders.TraderHelper))!)) ?? "{}")
    ),
    new RouteAction<TraderAssortRequest>(
        "/pro/trader/assort",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTrader.Assort(sessionID, payload, profileHelper, (SPTarkov.Server.Core.Helpers.Traders.TraderAssortHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Traders.TraderAssortHelper))!)) ?? "{}")
    ),
    new RouteAction<TraderSellRequest>(
        "/pro/trader/sell",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTrader.Sell(sessionID, payload, profileHelper, traderHelper, handbookHelper, (SPTarkov.Server.Core.Helpers.Items.ItemHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Items.ItemHelper))!)) ?? "{}")
    ),
    new RouteAction<TraderBuyRequest>(
        "/pro/trader/buy",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTrader.Buy(sessionID, payload, profileHelper, traderHelper, (SPTarkov.Server.Core.Helpers.Traders.TraderAssortHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Traders.TraderAssortHelper))!, handbookHelper, (SPTarkov.Server.Core.Helpers.Items.ItemHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Items.ItemHelper))!)) ?? "{}")
    ),
    new RouteAction<TraderCheckRequest>(
        "/pro/trader/check",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProTraderCheck.Run(sessionID, payload, profileHelper, traderHelper, (SPTarkov.Server.Core.Helpers.Traders.TraderAssortHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Traders.TraderAssortHelper))!, handbookHelper, (SPTarkov.Server.Core.Helpers.Items.ItemHelper)services.GetService(typeof(SPTarkov.Server.Core.Helpers.Items.ItemHelper))!)) ?? "{}")
    ),
    new RouteAction<CraftRequest>(
        "/pro/hideout/cancel",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProCraft.Cancel(sessionID, payload, profileHelper, hideoutTable, outputHolder, mailSend, services)) ?? "{}")
    ),
    new RouteAction<CraftRequest>(
        "/pro/hideout/collect",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProCraft.Collect(sessionID, payload, profileHelper, hideoutTable, hideoutController, outputHolder, mailSend, services)) ?? "{}")
    ),
    new RouteAction(
        "/pro/stash/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProStash.List(sessionID, profileHelper, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<StashRescueRequest>(
        "/pro/stash/rescue",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(ProStash.Rescue(sessionID, payload, profileHelper, mailSend))
    ),
    new RouteAction(
        "/pro/stash/tidy",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProStash.Tidy(sessionID, profileHelper, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<LedgerRequest>(
        "/pro/raidledger/used",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRaidLedger.Used(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<LedgerRequest>(
        "/pro/raidledger/start",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRaidLedger.Start(sessionID, profileHelper, services, mailSend, outputHolder)) ?? "{}")
    ),
    new RouteAction<RollingRequest>(
        "/pro/rolling/pool",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProPersistentLoot.Rolling(sessionID, payload, services)) ?? "{}")
    ),
    new RouteAction<BodyItemsRequest>(
        "/pro/body/items",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProPersistentLoot.RememberBodyItems(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<LootKeepRequest>(
        "/pro/persistentloot/keep",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProPersistentLoot.Keep(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<LootDoorsRequest>(
        "/pro/persistentloot/doors",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProPersistentLoot.Doors(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<MapBakeRequest>(
        "/pro/mapbake/raid",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMapBake.Set(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<LootSaveRequest>(
        "/pro/persistentloot/save",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProPersistentLoot.Save(sessionID, payload)) ?? "{}")
    ),
    new RouteAction(
        "/pro/stash/compact",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProStash.Compact(sessionID, profileHelper, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction(
        "/pro/repair/kits",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProRepair.List(sessionID, profileHelper, services)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<SoftcoreModeRequest>(
        "/pro/softcore/mode",
        (_, payload, _, _, _) =>
        {
            if (ProSoftcore.LoseGear != payload.LoseGear)
            {
                ProLog.Info("Immersion death: the game says " + (payload.LoseGear ? "gear is lost on death." : "gear is kept on death."));
            }

            ProSoftcore.LoseGear = payload.LoseGear;
            return ValueTask.FromResult("{\"Ok\":true}");
        }
    ),
    new RouteAction<RepairPriceRequest>(
        "/pro/repair/price",
        (_, payload, _, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRepair.Price(payload, services)) ?? "{}")
    ),
    new RouteAction<RepairKitRequest>(
        "/pro/repair/usekit",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRepair.Use(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<StashTakeRequest>(
        "/pro/stash/take",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStash.Take(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<StashTakeRequest>(
        "/pro/stash/remove",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProStash.Remove(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<BoardRequest>(
        "/pro/board/list",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBoard.List(sessionID, profileHelper, jsonUtil, services, mailSend)) ?? "{}")
    ),
    new RouteAction<BoardRequest>(
        "/pro/board/kill",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBoard.Kill(sessionID, payload, profileHelper, services, mailSend)) ?? "{}")
    ),
    new RouteAction<BoardRequest>(
        "/pro/board/accept",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBoard.Accept(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<BoardRequest>(
        "/pro/board/turnin",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBoard.TurnIn(sessionID, payload, profileHelper, services, mailSend, jsonUtil)) ?? "{}")
    ),
    new RouteAction(
        "/pro/log/export",
        (_, _, _, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(new { Ok = true, Name = ProLog.FileName, Enabled = ProLog.Enabled, Text = ProLog.Tail(400000) }) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<LiveSyncRequest>(
        "/pro/live/sync",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(ProLiveSync.Apply(sessionID, payload, profileHelper, services))
    ),
    new RouteAction<DontTouchRequest>(
        "/pro/donttouch/get",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProDontTouch.Get(sessionID)) ?? "{}")
    ),
    new RouteAction<DontTouchRequest>(
        "/pro/donttouch/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProDontTouch.Set(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<SeenRequest>(
        "/pro/seen/get",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProSeen.Get(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<SeenRequest>(
        "/pro/seen/add",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProSeen.Add(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<SeenRequest>(
        "/pro/seen/remove",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProSeen.Remove(sessionID, payload)) ?? "{}")
    ),
    new RouteAction<ProposeRequest>(
        "/pro/builds/candidates",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBuildSolver.Candidates(sessionID, payload, profileHelper, questHelper, services)) ?? "{}")
    ),
    new RouteAction<WeaponWishRequest>(
        "/pro/builds/weaponwish",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBuildSolver.WishWeapon(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<ProposeRequest>(
        "/pro/builds/propose",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBuildSolver.Propose(sessionID, payload, profileHelper, questHelper, services)) ?? "{}")
    ),
    new RouteAction<StoreProposalRequest>(
        "/pro/builds/store",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBuildSolver.Store(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<ProposeRequest>(
        "/pro/builds/assemble",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProBuilds.Assemble(sessionID, payload, profileHelper, services, mailSend)) ?? "{}")
    ),
    new RouteAction<NativeExitsRequest>(
        "/pro/exits/report",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(ProHideoutExits.Report(payload))
    ),
    new RouteAction<RulesRequest>(
        "/pro/rules",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProRules.Apply(payload, hideoutTable)) ?? "{}")
    ),
    new RouteAction(
        "/pro/station/overview",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProGenerator.Overview(sessionID, profileHelper, hideoutTable)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<StationRequest>(
        "/pro/station/info",
        (_, payload, sessionID, _, _) =>
        {
            ProGenerator.TakeOutEmpty(sessionID, payload.Area, profileHelper, hideoutTable, services, mailSend, outputs.GetOutput(sessionID)); // empty tanks and filters go to the stash
            return ValueTask.FromResult(jsonUtil.Serialize(ProGenerator.Info(sessionID, payload, profileHelper, hideoutTable, services)) ?? "{}");
        }
    ),
    new RouteAction<CraftRequest>(
        "/pro/station/collect",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProCraft.Collect(sessionID, new CraftRequest { Recipe = string.IsNullOrEmpty(payload.Recipe) ? ProGenerator.BitcoinRecipe : payload.Recipe }, profileHelper, hideoutTable, hideoutController, outputHolder, mailSend, services)) ?? "{}")
    ),
    new RouteAction<GeneratorLoadRequest>(
        "/pro/generator/load",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGenerator.Load(sessionID, payload, profileHelper, hideoutTable)) ?? "{}")
    ),
    new RouteAction<GeneratorUnloadRequest>(
        "/pro/generator/unload",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGenerator.Unload(sessionID, payload, profileHelper, hideoutTable, services, mailSend, outputs.GetOutput(sessionID))) ?? "{}")
    ),
    new RouteAction<GeneratorToggleRequest>(
        "/pro/generator/toggle",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGenerator.Toggle(sessionID, payload, profileHelper, hideoutTable)) ?? "{}")
    ),
    new RouteAction(
        "/pro/look/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProLook.Info(sessionID, profileHelper, hideoutTable)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<LookSetRequest>(
        "/pro/look/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProLook.Set(sessionID, payload, profileHelper, hideoutTable, hideoutController)) ?? "{}")
    ),
    new RouteAction<StationSwitchRequest>(
        "/pro/station/switch",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProGenerator.Switch(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<TradeReport>(
        "/pro/trade",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.RecordTrade(sessionID, payload, profileHelper, traderHelper, handbookHelper)) ?? "{}")
    ),
    new RouteAction<QuestStartRequest>(
        "/pro/quest/started",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.QuestStarted(sessionID, payload, profileHelper, questHelper, questMessages, questRewards, outputs, mailSend)) ?? "{}")
    ),
    new RouteAction<QuestHandedRequest>(
        "/pro/quest/handed",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProQuestHanded.Run(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<QuestStartRequest>(
        "/pro/quest/rewards",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.QuestRewards(sessionID, payload, profileHelper, questHelper, cloner)) ?? "{}")
    ),
    new RouteAction(
        "/pro/quests/overview",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProQuests.Overview(sessionID, questHelper, profileHelper, traderHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<VexRequest>(
        "/pro/vex/info",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProVexPoints.Info(sessionID, profileHelper)) ?? "{}")
    ),
    new RouteAction<VexRequest>(
        "/pro/vex/set",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProVexPoints.Set(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<SendRequest>(
        "/pro/mail/send",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.Send(sessionID, payload, profileHelper, mailSend, services, outputs)) ?? "{}")
    ),
    new RouteAction<MailRequest>(
        "/pro/mail/list",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.List(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<MailRequest>(
        "/pro/mail/all",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.ListAll(sessionID, profileHelper)) ?? "{}")
    ),
    new RouteAction(
        "/pro/mail/count",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProMail.Count(sessionID, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<MailDeleteRequest>(
        "/pro/mail/read",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.MarkRead(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<MailDeleteRequest>(
        "/pro/mail/delete",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.DeleteDialog(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction(
        "/pro/mail/tidy",
        (_, _, sessionID, _, _) =>
            ValueTask.FromResult<object>(jsonUtil.Serialize(ProMail.TidyUp(sessionID, profileHelper)) ?? "{}"),
        typeof(UnlockRequest) // body is ignored
    ),
    new RouteAction<MailIdsRequest>(
        "/pro/mail/archive",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMailArchive.Archive(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<MailIdsRequest>(
        "/pro/mail/deletemessages",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMailArchive.Delete(sessionID, payload, profileHelper)) ?? "{}")
    ),
    new RouteAction<MailRequest>(
        "/pro/mail/takestash",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.TakeToStash(sessionID, payload, profileHelper, services, mailSend, outputHolder.GetOutput(sessionID))) ?? "{}")
    ),
    new RouteAction<MailRequest>(
        "/pro/mail/taken",
        (_, payload, sessionID, _, _) =>
            ValueTask.FromResult(jsonUtil.Serialize(ProMail.MarkTaken(sessionID, payload, profileHelper)) ?? "{}")
    ),
])))){
}

/// <summary>Asks about, or reports taking, items that wait in the player's mail.</summary>
public sealed class MailRequest : IRequestData
{
    public List<string>? RootIds { get; set; }
    /// <summary>What stays of an item of a message (stacks dragged out in part); 0 = nothing.</summary>
    public Dictionary<string, int>? Counts { get; set; }
}

/// <summary>Items the player sends to the hideout from inside a raid.</summary>
public sealed class SendRequest : IRequestData
{
    /// <summary>The items and everything in or on them; the top items have no parent.</summary>
    public List<Item> Items { get; set; } = [];

    /// <summary>Set for the trader's delivery service: the items come as this trader's message, never into the stash.</summary>
    public string? TraderId { get; set; }
}

public sealed class MoneyAmount
{
    public string Tpl { get; set; } = "";
    public double Count { get; set; }
}

/// <summary>Sent by the client after a trade at a trader in a raid settled.</summary>
public sealed class TradeReport : IRequestData
{
    public string TraderId { get; set; } = "";
    public List<MoneyAmount> Money { get; set; } = [];
}

public sealed class TradeReportResponse : ProResponse
{
    public double SalesSum { get; set; }
    public int LoyaltyLevel { get; set; }
}

public sealed class QuestStartRequest : IRequestData
{
    public string QuestId { get; set; } = "";
}

public sealed class QuestStartResponse : ProResponse
{
    public int Count { get; set; }
}

public sealed class MailParcel
{
    public string RootId { get; set; } = "";
    public List<Item> Items { get; set; } = [];
}

public sealed class MailMessage
{
    public string Id { get; set; } = "";
    /// <summary>In the archive of the mod (a message without items that was put away).</summary>
    public bool Archived { get; set; }
    public string DialogId { get; set; } = "";
    public string Text { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public long Time { get; set; }
    public List<MailParcel> Parcels { get; set; } = [];
}

public sealed class MailDeleteRequest : IRequestData
{
    public string DialogId { get; set; } = "";
}

public sealed class MailDeleteResponse : ProResponse
{
    public int Count { get; set; }
}

public sealed class MailListResponse : ProResponse
{
    public List<MailMessage> Messages { get; set; } = [];
    /// <summary>Unread messages per conversation (the game's own counter of a conversation).</summary>
    public Dictionary<string, int> Unread { get; set; } = new();
    /// <summary>Counts for the PROFESSIONAL menu: unread messages, all messages, messages that still hold items.</summary>
    public int UnreadTotal { get; set; }
    public int Total { get; set; }
    public int WithItems { get; set; }
    /// <summary>After sending items: "stash", "mail" or "both".</summary>
    public string? Where { get; set; }
}

/// <summary>
/// Mail attachments (quest rewards, insurance returns, ...) that the client can take into the inventory
/// during a raid. Adapted from ZeroMenuTime (https://github.com/r2rka1/ZeroMenuTime), MIT License,
/// Copyright (c) 2026 r2rka1.
/// </summary>
public static class ProMail
{
    /// <summary>The BTR driver's mail is what the "send items to hideout" delivery produces: not taken back in raid.</summary>
    private const string BtrDriver = "656f0f98d80a697f855d34b1";
    // (items the player sent to the hideout from a raid are mailed by this sender and can be fetched back in raid)

    private static IEnumerable<(string DialogId, Message Message)> PendingWithDialog(SptProfile? profile)
    {
        if (profile?.DialogueRecords == null)
        {
            yield break;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        foreach (var entry in profile.DialogueRecords)
        {
            if (entry.Value?.Messages == null)
            {
                continue;
            }

            foreach (var message in entry.Value.Messages)
            {
                if (message?.Items?.Data == null || message.Items.Data.Count == 0)
                {
                    continue;
                }

                if (message.DateTime.HasValue && message.MaxStorageTime.HasValue &&
                    message.DateTime + message.MaxStorageTime < now)
                {
                    continue;
                }

                yield return (entry.Key.ToString(), message);
            }
        }
    }

    /// <summary>The items that wait in the mail, per conversation (the sender), with their parts (for the build search).</summary>
    internal static List<(string Dialog, List<Item> Items)> PendingParcelItems(SptProfile? profile) =>
        PendingWithDialog(profile).Select(x => (x.DialogId, x.Message.Items!.Data!.ToList())).ToList();

    private static IEnumerable<Message> Pending(SptProfile? profile) => PendingWithDialog(profile).Select(x => x.Message);

    private static List<Item> WithChildren(Item root, List<Item> all)
    {
        var group = new List<Item> { root };
        var ids = new HashSet<string> { root.Id.ToString() };
        var added = true;
        while (added)
        {
            added = false;
            foreach (var item in all)
            {
                if (item.ParentId != null && ids.Contains(item.ParentId) && ids.Add(item.Id.ToString()))
                {
                    group.Add(item);
                    added = true;
                }
            }
        }

        return group;
    }

    private static List<Item> Roots(Message message)
    {
        var data = message.Items!.Data!;
        var ids = new HashSet<string>(data.Select(x => x.Id.ToString()));
        return data.Where(x => x.ParentId == null || !ids.Contains(x.ParentId)).ToList();
    }

    /// <summary>Adds the money that changed hands to the trader's sales total and levels the trader up (as ZeroMenuTime does).</summary>
    public static TradeReportResponse RecordTrade(MongoId sessionId, TradeReport report, ProfileHelper profiles,
        TraderHelper traders, HandbookHelper handbook)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            MongoId traderId = report.TraderId;
            if (pmc?.TradersInfo == null || !pmc.TradersInfo.TryGetValue(traderId, out var info))
            {
                return new TradeReportResponse { Error = "Unknown trader or profile" };
            }

            double roubles = 0;
            foreach (var money in report.Money)
            {
                if (money.Count > 0)
                {
                    roubles += handbook.InRoubles(money.Count, money.Tpl);
                }
            }

            var trader = traders.GetTrader(traderId, sessionId);
            var inTraderCurrency = trader?.Currency == null
                ? roubles
                : handbook.FromRoubles(roubles, trader.Currency.Value.GetCurrencyTpl());

            info.SalesSum = (long)((info.SalesSum ?? 0) + inTraderCurrency);
            traders.LevelUp(traderId, pmc);

            return new TradeReportResponse { Ok = true, SalesSum = info.SalesSum ?? 0, LoyaltyLevel = info.LoyaltyLevel ?? 1 };
        }
        catch (Exception e)
        {
            return new TradeReportResponse { Error = e.Message };
        }
    }

    private static readonly ConcurrentDictionary<string, HashSet<string>> Started = new();

    private static readonly ConcurrentDictionary<string, HashSet<string>> Rewarded = new();

    /// <summary>
    /// A quest handed in in a raid: the normal payout runs on a throwaway copy of the character. The reward mail it sends is real
    /// (the items arrive as the trader's message); experience and standing land on the copy and are dropped.
    /// Adapted from ZeroMenuTime (MIT, r2rka1).
    /// </summary>
    public static QuestStartResponse QuestRewards(MongoId sessionId, QuestStartRequest request, ProfileHelper profiles,
        SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, SPTarkov.Server.Core.Utils.Cloners.ICloner cloner)
    {
        var response = new QuestStartResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || string.IsNullOrEmpty(request.QuestId))
            {
                response.Error = "No profile or no quest";
                return response;
            }

            MongoId questId = request.QuestId;
            if (quests.GetQuestFromDb(questId, pmc) == null)
            {
                response.Error = "Unknown quest";
                return response;
            }

            // the server learns of the hand-in at once, not only when the profile of the raid arrives (author 2026-12-05: a finished quest still stood in the briefing); the raid end writes the same state again
            var finished = pmc.Quests?.FirstOrDefault(q => q.QId == questId);
            if (finished != null && finished.Status != SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.Success)
            {
                finished.Status = SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.Success;
                finished.StatusTimers ??= new Dictionary<SPTarkov.Server.Core.Models.Enums.QuestStatusEnum, double>();
                finished.StatusTimers[SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.Success] = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                ProLog.Info("TEST quest finished: " + request.QuestId + " is marked as done in the server's profile at once - ok.");
            }

            var done = Rewarded.GetOrAdd(sessionId.ToString(), _ => []);
            lock (done)
            {
                if (!done.Add(request.QuestId))
                {
                    response.Ok = true;
                    return response;
                }
            }

            var copy = cloner.Clone(pmc);
            quests.CompleteQuest(copy!, new SPTarkov.Server.Core.Models.Eft.Quests.CompleteQuestRequestData
            {
                Action = "CompleteQuest",
                QuestId = questId,
                RemoveExcessItems = false,
            }, sessionId);
            response.Count = 1;
            response.Ok = true;
            ProLog.Trace("quest/rewards " + request.QuestId + " paid through the trader's mail");
        }
        catch (Exception e)
        {
            response.Failed("mail", e);
        }

        return response;
    }

    /// <summary>
    /// A quest accepted in a raid only changes its status in the game, so its starting items and its
    /// message never came. They are made here and mailed by the quest's trader, as in the menu.
    /// Adapted from ZeroMenuTime (MIT, r2rka1).
    /// </summary>
    public static QuestStartResponse QuestStarted(MongoId sessionId, QuestStartRequest request, ProfileHelper profiles,
        SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests,
        SPTarkov.Server.Core.Helpers.Quest.QuestMessageHelper questMessages,
        SPTarkov.Server.Core.Helpers.Quest.QuestRewardHelper rewards,
        SPTarkov.Server.Core.Routers.EventOutputHolder outputs,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail)
    {
        var response = new QuestStartResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || string.IsNullOrEmpty(request.QuestId))
            {
                response.Error = "No profile or no quest";
                return response;
            }

            MongoId questId = request.QuestId;
            var quest = quests.GetQuestFromDb(questId, pmc);
            if (quest == null)
            {
                response.Error = "Unknown quest";
                return response;
            }

            // started from the menu before: the items were given then
            var known = pmc.Quests?.FirstOrDefault(x => x.QId == questId);
            if (known != null && known.Status != SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.AvailableForStart &&
                known.Status != SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.Locked)
            {
                response.Ok = true;
                return response;
            }

            // the quest is in progress for the server from now on (a quest accepted in a raid only reaches the server profile at the end of the raid): the needs overview and with it the wishlist see it at once
            var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (known == null)
            {
                pmc.Quests ??= [];
                pmc.Quests.Add(new SPTarkov.Server.Core.Models.Eft.Common.Tables.QuestStatus
                {
                    QId = questId,
                    StartTime = now,
                    Status = SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.Started,
                    StatusTimers = new Dictionary<SPTarkov.Server.Core.Models.Enums.QuestStatusEnum, double> { [SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.Started] = now },
                });
            }
            else
            {
                known.Status = SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.Started;
                known.StartTime = now;
            }

            var handed = Started.GetOrAdd(sessionId.ToString(), _ => []);
            lock (handed)
            {
                if (!handed.Add(request.QuestId))
                {
                    response.Ok = true;
                    return response;
                }
            }

            var output = outputs.GetOutput(sessionId);
            var items = rewards.ApplyQuestReward(pmc, questId, SPTarkov.Server.Core.Models.Enums.QuestStatusEnum.Started, sessionId, output).ToList();
            var ids = new HashSet<string>(items.Select(x => x.Id.ToString()));
            response.Count = items.Count(x => x.ParentId == null || !ids.Contains(x.ParentId));
            if (items.Count > 0)
            {
                var text = questMessages.GetMessageIdForQuestStart(quest);
                mail.SendLocalisedNpcMessageToPlayer(sessionId, quest.TraderId,
                    SPTarkov.Server.Core.Models.Enums.MessageType.QuestStart, text, items, ProMailKeep.Seconds(sessionId));
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("mail", e);
        }

        return response;
    }

    /// <summary>Delivered by the BTR driver (as the game's own delivery does), kept for a week.</summary>
    public static MailListResponse Send(MongoId sessionId, SendRequest request, ProfileHelper profiles,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, IServiceProvider services,
        SPTarkov.Server.Core.Routers.EventOutputHolder outputs)
    {
        var response = new MailListResponse();
        try
        {
            if (profiles.GetPmcProfile(sessionId) == null || request.Items == null || request.Items.Count == 0)
            {
                response.Error = "Nothing to send";
                return response;
            }

            if (!string.IsNullOrEmpty(request.TraderId))
            {
                // every item gets a fresh id (the carried originals may still be in the profile)
                var fresh = request.Items.ToDictionary(x => x.Id.ToString(), _ => new MongoId().ToString());
                var parcel = request.Items.Select(x =>
                {
                    var isRoot = x.ParentId == null || !fresh.ContainsKey(x.ParentId);
                    return x with
                    {
                        Id = new MongoId(fresh[x.Id.ToString()]),
                        ParentId = isRoot ? null : fresh[x.ParentId!],
                        SlotId = isRoot ? null : x.SlotId,
                        Location = isRoot ? null : x.Location
                    };
                }).ToList();
                if (request.TraderId == "vex")
                {
                    // at a V-Ex point there is no trader (author 2026-12-13): the parcel comes as a message of its own, as PRO GIVE does it
                    mail.SendSystemMessageToPlayer(sessionId, "V-Ex Delivery: your delivery from the raid.", parcel, ProMailKeep.Seconds(sessionId));
                    ProLog.Info("TEST vex delivery: " + parcel.Count + " item(s) sent as V-Ex Delivery - ok.");
                }
                else
                {
                    mail.SendDirectNpcMessageToPlayer(sessionId, request.TraderId,
                        SPTarkov.Server.Core.Models.Enums.MessageType.MessageWithItems,
                        "Your delivery from the raid.", parcel, ProMailKeep.Seconds(sessionId));
                }
                response.Where = "mail";
                response.Ok = true;
                return response;
            }

            response.Where = ProStash.Put(sessionId, profiles.GetPmcProfile(sessionId)!, request.Items, services, mail, outputs.GetOutput(sessionId));
            response.Ok = response.Where != "none";
            if (!response.Ok)
            {
                response.Error = "Nothing was stored";
            }
        }
        catch (Exception e)
        {
            response.Failed("mail", e);
        }

        return response;
    }

    public static MailListResponse List(MongoId sessionId, MailRequest request, ProfileHelper profiles)
    {
        var response = new MailListResponse();
        try
        {
            foreach (var (dialogId, message) in PendingWithDialog(profiles.GetFullProfile(sessionId)))
            {
                var entry = new MailMessage
                {
                    DialogId = dialogId,
                    Text = message.Text ?? "",
                    TemplateId = message.TemplateId ?? "",
                    Time = message.DateTime ?? 0
                };
                foreach (var root in Roots(message))
                {
                    var group = WithChildren(root, message.Items!.Data!);
                    // sent without its place in the mail, so the client can put it anywhere
                    group[0] = root with { ParentId = null, SlotId = null, Location = null };
                    entry.Parcels.Add(new MailParcel { RootId = root.Id.ToString(), Items = group });
                }

                response.Messages.Add(entry);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("mail", e);
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>All messages of the profile (new message window, author 2026-11-26, notes/PLAN-Nachrichten.md): every dialog with every message, with its text and, while it is still there, the items of it.</summary>
    public static MailListResponse ListAll(MongoId sessionId, ProfileHelper profiles)
    {
        var response = new MailListResponse();
        try
        {
            var profile = profiles.GetFullProfile(sessionId);
            var pending = PendingWithDialog(profile).Select(x => x.Message).ToList();
            var archiveId = ProMailArchive.ProfileId(sessionId, profiles);
            foreach (var entry in profile?.DialogueRecords ?? [])
            {
                foreach (var message in entry.Value?.Messages ?? [])
                {
                    if (message == null)
                    {
                        continue;
                    }

                    var mail = new MailMessage { Id = message.Id.ToString(), Archived = ProMailArchive.Contains(archiveId, message.Id.ToString()), DialogId = entry.Key.ToString(), Text = message.Text ?? "", TemplateId = message.TemplateId ?? "", Time = message.DateTime ?? 0 };
                    if (pending.Any(p => ReferenceEquals(p, message)))
                    {
                        foreach (var root in Roots(message))
                        {
                            var group = WithChildren(root, message.Items!.Data!);
                            group[0] = root with { ParentId = null, SlotId = null, Location = null };
                            mail.Parcels.Add(new MailParcel { RootId = root.Id.ToString(), Items = group });
                        }
                    }

                    response.Messages.Add(mail);
                }

                var unread = entry.Value?.New ?? 0;
                if (unread > 0)
                {
                    response.Unread[entry.Key.ToString()] = unread;
                }
            }

            Counts(response);
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("mail all", e);
            response.Error = e.Message;
        }

        return response;
    }

    private static void Counts(MailListResponse response)
    {
        response.UnreadTotal = response.Unread.Values.Sum();
        response.Total = response.Messages.Count;
        response.WithItems = response.Messages.Count(m => m.Parcels.Count > 0);
    }

    /// <summary>The numbers for the PROFESSIONAL menu (unread, all, with items), without the texts and items.</summary>
    public static MailListResponse Count(MongoId sessionId, ProfileHelper profiles)
    {
        var all = ListAll(sessionId, profiles);
        all.Messages = all.Messages.Select(m => new MailMessage { DialogId = m.DialogId, Parcels = m.Parcels.Count > 0 ? [new MailParcel()] : [] }).ToList();
        return all;
    }

    /// <summary>A conversation was read in the new window: the game's counter of its unread messages goes to zero.</summary>
    public static MailDeleteResponse MarkRead(MongoId sessionId, MailDeleteRequest request, ProfileHelper profiles)
    {
        var response = new MailDeleteResponse();
        try
        {
            var records = profiles.GetFullProfile(sessionId)?.DialogueRecords;
            var key = records?.Keys.FirstOrDefault(k => string.Equals(k.ToString(), request.DialogId, StringComparison.OrdinalIgnoreCase));
            if (records != null && key != null && records.TryGetValue(key.Value, out var dialogue) && dialogue != null)
            {
                dialogue.New = 0;
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("mail read", e);
            response.Error = e.Message;
        }

        return response;
    }

    private static bool HasItems(SPTarkov.Server.Core.Models.Eft.Profile.Dialogue? dialogue) =>
        dialogue?.Messages?.Any(m => m?.Items?.Data != null && m.Items.Data.Count > 0) ?? false;

    /// <summary>Deletes a whole conversation (new message window, author 2026-11-26): never one that still holds a message with items.</summary>
    public static MailDeleteResponse DeleteDialog(MongoId sessionId, MailDeleteRequest request, ProfileHelper profiles)
    {
        var response = new MailDeleteResponse();
        try
        {
            var records = profiles.GetFullProfile(sessionId)?.DialogueRecords;
            var key = records?.Keys.FirstOrDefault(k => string.Equals(k.ToString(), request.DialogId, StringComparison.OrdinalIgnoreCase));
            if (records == null || key == null || !records.TryGetValue(key.Value, out var dialogue))
            {
                response.Error = "No such conversation.";
                return response;
            }

            if (HasItems(dialogue))
            {
                response.Error = "The conversation still holds items and stays.";
                return response;
            }

            records.Remove(key.Value);
            response.Ok = true;
            response.Count = 1;
            ProLog.Info("TEST mail: conversation " + request.DialogId + " deleted - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("mail delete", e);
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>Tidy up: every conversation without items goes; the ones with items stay.</summary>
    public static MailDeleteResponse TidyUp(MongoId sessionId, ProfileHelper profiles)
    {
        var response = new MailDeleteResponse();
        try
        {
            var records = profiles.GetFullProfile(sessionId)?.DialogueRecords;
            if (records == null)
            {
                response.Ok = true;
                return response;
            }

            foreach (var key in records.Where(p => !HasItems(p.Value)).Select(p => p.Key).ToList())
            {
                records.Remove(key);
                response.Count++;
            }

            response.Ok = true;
            ProLog.Info("TEST mail: tidy up, " + response.Count + " conversation(s) without items deleted - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("mail tidy", e);
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>
    /// Takes the items of messages into the stash on the server (the PRO window has no grid of the message to drag from): the roots named by RootIds with everything on them are put into the stash (what does not
    /// fit stays in the message, so nothing is lost) and are gone from the message.
    /// </summary>
    public static MailListResponse TakeToStash(MongoId sessionId, MailRequest request, ProfileHelper profiles, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, SPTarkov.Server.Core.Models.Eft.ItemEvent.ItemEventRouterResponse output)
    {
        var response = new MailListResponse();
        try
        {
            var wanted = new HashSet<string>(request.RootIds ?? []);
            var profile = profiles.GetFullProfile(sessionId);
            var pmc = profiles.GetPmcProfile(sessionId);
            if (profile == null || pmc == null || wanted.Count == 0)
            {
                response.Error = "Nothing to take";
                return response;
            }

            var moved = 0;
            foreach (var message in Pending(profile).ToList())
            {
                var data = message.Items!.Data!;
                foreach (var root in Roots(message).Where(x => wanted.Contains(x.Id.ToString())).ToList())
                {
                    var family = WithChildren(root, data).ToList();
                    var copy = family.Select(x => ReferenceEquals(x, root) ? x with { ParentId = null, SlotId = null, Location = null } : x).ToList();
                    var where = ProStash.Put(sessionId, pmc, copy, services, mail, output);
                    if (where == "none")
                    {
                        continue; // no room anywhere: it stays in the message
                    }

                    var remove = new HashSet<string>(family.Select(x => x.Id.ToString()));
                    data.RemoveAll(x => remove.Contains(x.Id.ToString()));
                    moved++;
                    ProLog.Info("TEST mail: " + root.Template + " went from a message into the " + where + " - ok.");
                }

                if (data.Count == 0)
                {
                    message.RewardCollected = true;
                }
            }

            if (profile.DialogueRecords != null)
            {
                foreach (var entry in profile.DialogueRecords)
                {
                    if (entry.Value != null && !Pending(profile).Any(m => ReferenceEquals(entry.Value.Messages?.FirstOrDefault(x => ReferenceEquals(x, m)), m)))
                    {
                        entry.Value.AttachmentsNew = 0;
                    }
                }
            }

            response.Ok = moved > 0;
            response.WithItems = moved;
            if (moved == 0)
            {
                response.Error = "There is no room in the stash";
            }
        }
        catch (Exception e)
        {
            ProLog.Error("mail take", e);
            response.Error = e.Message;
        }

        return response;
    }

    public static MailListResponse MarkTaken(MongoId sessionId, MailRequest request, ProfileHelper profiles)
    {
        var response = new MailListResponse();
        try
        {
            var taken = new HashSet<string>(request.RootIds ?? []);
            var counts = request.Counts ?? new Dictionary<string, int>();
            taken.UnionWith(counts.Where(c => c.Value <= 0).Select(c => c.Key));
            var profile = profiles.GetFullProfile(sessionId);
            foreach (var message in Pending(profile).ToList())
            {
                var data = message.Items!.Data!;
                foreach (var root in Roots(message).Where(x => taken.Contains(x.Id.ToString())))
                {
                    var remove = new HashSet<string>(WithChildren(root, data).Select(x => x.Id.ToString()));
                    data.RemoveAll(x => remove.Contains(x.Id.ToString()));
                }

                foreach (var root in Roots(message).Where(x => counts.TryGetValue(x.Id.ToString(), out var count) && count > 0).ToList())
                {
                    root.Upd ??= new SPTarkov.Server.Core.Models.Eft.Common.Tables.Upd();
                    ProLog.Info("TEST mail: of " + root.Template + " " + counts[root.Id.ToString()] + " stay in the message - ok.");
                    root.Upd.StackObjectsCount = counts[root.Id.ToString()];
                }

                if (data.Count == 0)
                {
                    message.RewardCollected = true;
                }
            }

            // clear the "new attachments" marker on conversations with nothing left to collect
            if (profile?.DialogueRecords != null)
            {
                foreach (var entry in profile.DialogueRecords)
                {
                    if (entry.Value != null &&
                        !Pending(profile).Any(m => ReferenceEquals(entry.Value.Messages?.FirstOrDefault(x => ReferenceEquals(x, m)), m)))
                    {
                        entry.Value.AttachmentsNew = 0;
                    }
                }
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("mail", e);
            response.Error = e.Message;
        }

        return response;
    }
}
