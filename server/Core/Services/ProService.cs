using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Inventory;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Servers;
using Professional.Shared.Data;
using Professional.Server.Core.Config;
using Professional.Shared.Enums;
using Professional.Shared.Definitions;
using Professional.Server.Core.State;

namespace Professional.Server.Core.Services;

internal static class ProService
{
    /// <summary>
    /// The start of a new character (author 2026-11-25, no options): the raid is on Customs, in front of the bunker door where the hideout is by default (not at a trader: none is known yet).
    /// </summary>
    public static void ApplyFreshStart(ProSessionState state)
    {
        var hideout = Professional.Server.ProDoorBinds.DefaultHideoutState();
        state.HideoutState = hideout;
        state.CurrentMap = ProLocations.NormaliseMapName(hideout.Map).ToString();
        state.LastExit = $"{HideoutService.HideoutIdPrefix}{hideout.Id}";
        state.TransitState = null;
    }

    /// <summary>The smallest secured container (Alpha, 2 x 2): a new character keeps this one and nothing else.</summary>
    private const string SmallestSecureContainer = "544a11ac4bdc2d470e8b456a";

    public static SptProfile? GetPmcProfile(MongoId sessionId)
    {
        var server = ReflectionUtil.GetService<SaveServer>();
        if (server == null)
        {
            return null;
        }

        return server.GetProfile(sessionId);
    }

    public static void PersistProfileIfPossible(MongoId sessionId)
    {
        try
        {
            var server = ReflectionUtil.GetService<SaveServer>();
            if (server == null)
            {
                return;
            }

            using (ExecutionContext.SuppressFlow())
            {
                _ = Task.Run(async () =>
                {
                    try
                    {
                        await server.SaveProfileAsync(sessionId).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        ProLogger.Error($"PersistProfileIfPossible failed: {ex}");
                    }
                });
            }
        }
        catch (Exception ex)
        {
            ProLogger.Error($"PersistProfileIfPossible failed: {ex}");
        }
    }

    public static void WipeItems(MongoId sessionId, PmcData pmc, bool wipeEquipment = false, bool wipeStash = false,
        bool removeAllMoney = false)
    {
        var inventory = pmc.Inventory;
        if (inventory?.Items == null)
        {
            ProLogger.Error("WipeItems: inventory was null.");
            return;
        }

        var invHelper = ReflectionUtil.GetService<InventoryHelper>();
        if (invHelper == null)
        {
            ProLogger.Error("WipeItems: InventoryHelper not found");
            return;
        }

        var itemsById = inventory.Items.ToDictionary(x => (string)x.Id, x => x);
        var currencyIds = new HashSet<MongoId>
        {
            Currencies.Dollar,
            Currencies.Euro,
            Currencies.Ruble
        };

        var rootIdsToKeep = new HashSet<string>
        {
            inventory.Stash!,
            inventory.Equipment!,
            inventory.SortingTable!,
        };

        var idsToRemove = new HashSet<MongoId>();

        foreach (var item in inventory.Items)
        {
            var itemId = (string)item.Id;

            if (rootIdsToKeep.Contains(itemId))
            {
                continue;
            }

            if (string.Equals(item.SlotId, "Pockets", StringComparison.OrdinalIgnoreCase)
                || (wipeEquipment && item.ParentId == inventory.Equipment && string.Equals(item.SlotId, "SecuredContainer", StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            if (removeAllMoney && currencyIds.Contains(item.Template))
            {
                idsToRemove.Add(item.Id);
                continue;
            }

            if (wipeStash && IsUnderRoot(item, inventory.Stash!, itemsById))
            {
                idsToRemove.Add(item.Id);
                continue;
            }

            if (wipeEquipment && IsUnderRoot(item, inventory.Equipment!, itemsById))
            {
                idsToRemove.Add(item.Id);
            }
        }

        foreach (var id in idsToRemove)
        {
            invHelper.RemoveItem(pmc, id, sessionId);
        }

        if (wipeEquipment)
        {
            // what stays of the equipment: the smallest secured container, empty
            var container = inventory.Items.FirstOrDefault(x => x.ParentId == inventory.Equipment && string.Equals(x.SlotId, "SecuredContainer", StringComparison.OrdinalIgnoreCase));
            if (container == null)
            {
                inventory.Items.Add(new Item { Id = new MongoId(), Template = new MongoId(SmallestSecureContainer), ParentId = inventory.Equipment, SlotId = "SecuredContainer" });
            }
            else
            {
                container.Template = new MongoId(SmallestSecureContainer);
            }
        }
    }

    private static bool IsUnderRoot(Item item, string rootId, Dictionary<string, Item> itemsById)
    {
        var parentId = item.ParentId;

        while (!string.IsNullOrEmpty(parentId))
        {
            if (string.Equals(parentId, rootId, StringComparison.Ordinal))
            {
                return true;
            }

            if (!itemsById.TryGetValue(parentId, out var parent))
            {
                return false;
            }

            parentId = parent.ParentId;
        }

        return false;
    }

    public static bool ShouldApplyProfiRules(MongoId sessionId)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return false;
            }

            var pmc = GetPmcProfile(sessionId);
            if (pmc == null)
            {
                return false;
            }

            if (pmc.ProfileInfo == null)
            {
                return false;
            }

            return !(pmc.ProfileInfo.Username?.StartsWith("headless_") ?? false);
        }
        catch
        {
            return false;
        }
    }

    public static bool IsHeadlessSession(MongoId sessionId)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(sessionId))
            {
                return false;
            }

            var pmc = GetPmcProfile(sessionId);
            return pmc?.ProfileInfo?.Username?.StartsWith("headless_") ?? false;
        }
        catch
        {
            return false;
        }
    }


    public static string GetGroundZeroMapIdForSession(MongoId sessionId)
    {
        var hostSessionId = FikaAdapter.GetMatchHostSessionId(sessionId);
        try
        {
            var lvl = GetPmcProfile(hostSessionId)?.CharacterData?.PmcData?.Info?.Level ?? 1;
            return GetGroundZeroMapIdForLevel(lvl);
        }
        catch (Exception)
        {
            var lvl = GetPmcProfile(sessionId)?.CharacterData?.PmcData?.Info?.Level ?? 1;
            return GetGroundZeroMapIdForLevel(lvl);
        }
    }

    /// <summary>Ground Zero is always the "high" map (author 2026-11-26), whatever the level of the player (before: "Sandbox" up to the level cap of that map, 20).</summary>
    public static string GetGroundZeroMapIdForLevel(int playerLevel)
    {
        return "Sandbox_high";
    }

    public static string GetCurrentRaidId(MongoId sessionId, ProSessionState state)
    {
        if (string.IsNullOrEmpty(state.CurrentMap))
        {
            return "";
        }

        RaidLocation currentMap = ProLocations.NormaliseMapName(state.CurrentMap);
        if (currentMap == RaidLocation.Nil)
        {
            return "";
        }

        HashSet<string> allowedMapIds = new(StringComparer.OrdinalIgnoreCase);
        RaidLocation transitMap = ProLocations.NormaliseMapName(state.TransitState?.ToMap);
        if (transitMap != RaidLocation.Nil)
        {
            if (ProLocations.Locations.TryGetValue(transitMap, out var mapIds))
            {
                foreach (var mapId in mapIds)
                {
                    allowedMapIds.Add(mapId);
                }
            }
        }
        else
        {
            if (ProLocations.Locations.TryGetValue(currentMap, out var mapIds))
            {
                foreach (var mapId in mapIds)
                {
                    allowedMapIds.Add(mapId);
                }
            }
        }

        var effective = transitMap != RaidLocation.Nil ? transitMap : currentMap;
        if (effective == RaidLocation.GroundZero)
        {
            return GetGroundZeroMapIdForSession(sessionId);
        }

        return allowedMapIds.First();
    }

    public static bool IsInRaid(MongoId profileId)
    {
        if (RaidRuntimeState.IsInRaid(profileId))
        {
            return true;
        }

        var canonicalId = FikaAdapter.GetCanonicalSessionId(profileId);
        if (RaidRuntimeState.IsInRaid(canonicalId))
        {
            return true;
        }

        var ownerId = FikaAdapter.GetRaidOwnerSessionId(profileId);
        if (RaidRuntimeState.IsInRaid(ownerId))
        {
            return true;
        }

        return false;
    }
}