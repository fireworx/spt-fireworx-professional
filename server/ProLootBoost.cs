using System.Reflection;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Services.InRaid;
using SPTarkov.Server.Core.Utils.Collections;

namespace Professional.Server;

/// <summary>
/// The wishlist raises the chances of loot (decided by the author 2026-11-24, replaces the PityLoot mod): while the loot of a map is generated, the spawn weight
/// of every item on the wishlist of the profile is multiplied by <see cref="ProRules.WishlistLootMultiplier"/>, for loose loot and for the loot of the
/// containers. Nothing is changed in the database or the profile: the weights are those of the generation of this one raid. The way follows what PityLoot
/// (MIT, EliteOneTube and Bakahashi) does with the wishlist; here without raid counters, quests, keys, bots and ammo.
/// </summary>
public static class ProLootBoost
{
    public static ProfileHelper? Profiles;

    /// <summary>The template ids of the wishlist of the player whose map is being generated; null outside a generation.</summary>
    public static HashSet<string>? Wishlist;

    public static double Factor => ProRules.Config.WishlistLootMultiplier;

    public static bool Wants(string? tpl) => tpl != null && Wishlist != null && Wishlist.Contains(tpl);

    public static int Touched;
}

public sealed class LootBoostStartPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), "GenerateLocationAndLoot");

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    public static void Prefix(MongoId sessionId)
    {
        ProLootBoost.Wishlist = null;
        ProLootBoost.Touched = 0;
        try
        {
            if (ProLootBoost.Factor <= 1.0 || ProLootBoost.Profiles == null)
            {
                return;
            }

            var wish = ProLootBoost.Profiles.GetPmcProfile(sessionId)?.WishList;
            if (wish != null && wish.Count > 0)
            {
                ProLootBoost.Wishlist = new HashSet<string>(wish.Keys.Select(k => k.ToString()));
            }
        }
        catch (Exception e)
        {
            ProLog.Error("loot boost start", e);
        }
    }

    [PatchPostfix]
    [HarmonyPriority(Priority.Last)]
    public static void Postfix(string name)
    {
        if (ProLootBoost.Wishlist != null)
        {
            ProLog.Info("Loot of " + name + ": the wishlist (" + ProLootBoost.Wishlist.Count + " item(s)) raised the weight of " + ProLootBoost.Touched + " loot entries by " + ProLootBoost.Factor + ".");
        }

        ProLootBoost.Wishlist = null;
    }
}

public sealed class LootBoostDynamicPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLootGenerator), "GenerateDynamicLoot");

    [PatchPrefix]
    public static void Prefix(LooseLoot dynamicLootDist)
    {
        if (ProLootBoost.Wishlist == null)
        {
            return;
        }

        foreach (var spawnpoint in dynamicLootDist.Spawnpoints ?? [])
        {
            var tplByKey = new Dictionary<string, string>();
            foreach (var item in spawnpoint.Template?.Items ?? [])
            {
                tplByKey.TryAdd(item.ComposedKey ?? item.Id.ToString(), item.Template.ToString());
            }

            foreach (var distribution in spawnpoint.ItemDistribution ?? [])
            {
                var key = distribution.ComposedKey?.Key;
                if (key != null && tplByKey.TryGetValue(key, out var tpl) && ProLootBoost.Wants(tpl))
                {
                    distribution.RelativeProbability = distribution.RelativeProbability.GetValueOrDefault() * ProLootBoost.Factor;
                    ProLootBoost.Touched++;
                }
            }
        }
    }
}

public sealed class LootBoostContainerPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLootGenerator), "GetPossibleLootItemsForContainer");

    [PatchPostfix]
    public static void Postfix(ProbabilityObjectArray<MongoId, float?> __result)
    {
        if (ProLootBoost.Wishlist == null)
        {
            return;
        }

        foreach (var entry in (List<ProbabilityObject<MongoId, float?>>)(object)__result)
        {
            if (ProLootBoost.Wants(entry.Key.ToString()))
            {
                entry.RelativeProbability = (float?)(entry.RelativeProbability.GetValueOrDefault() * ProLootBoost.Factor);
                ProLootBoost.Touched++;
            }
        }
    }
}

/// <summary>Takes the profile helper and turns the loot patches on once the server has started.</summary>
[Injectable(TypePriority = 100000)]
public class ProLootBoostStart(ProfileHelper profiles) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ProLootBoost.Profiles = profiles;
            new LootBoostStartPatch().Enable();
            new LootBoostDynamicPatch().Enable();
            new LootBoostContainerPatch().Enable();
            ProLog.Info("Loot: the wishlist raises the chance of its items by " + ProLootBoost.Factor + " (setting WishlistLootMultiplier, 1 or less is off).");
        }
        catch (Exception e)
        {
            ProLog.Error("loot boost start", e);
        }

        return Task.CompletedTask;
    }
}