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

    /// <summary>The templates that the quests in progress ask for (hand in, find): what is on the wishlist and also needed by a quest gets twice the boost (author 2026-12-03: 10 instead of 5); null outside a generation.</summary>
    public static HashSet<string>? QuestNeeded;

    public static SPTarkov.Server.Core.Helpers.Quest.QuestHelper? Quests;

    /// <summary>All keys and keycards of the game (the mechanical keys and the keycards, not the quest ones): they are put into every container that can hold a key (KeysInLoot, adapted 2026-12-03).</summary>
    public static List<MongoId> AllKeys = [];

    public static HashSet<string> KeySet = [];

    public static bool IsKeyTemplate(string tpl) => KeySet.Contains(tpl);

    public static bool Wants(string? tpl) => tpl != null && Wishlist != null && Wishlist.Contains(tpl);

    /// <summary>The factor for one item of the wishlist: doubled while a quest in progress needs it.</summary>
    public static double FactorFor(string? tpl) => QuestNeeded != null && tpl != null && QuestNeeded.Contains(tpl) ? Factor * 2.0 : Factor;

    public static int Touched;
    public static int KeysAdded;
}

public sealed class LootBoostStartPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), "GenerateLocationAndLoot");

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    public static void Prefix(MongoId sessionId)
    {
        ProGameClock.RaidStarted(sessionId.ToString());
        ProLootBoost.Wishlist = null;
        ProLootBoost.QuestNeeded = null;
        ProLootBoost.Touched = 0;
        ProLootBoost.KeysAdded = 0;
        try
        {
            if (ProLootBoost.Profiles == null)
            {
                return;
            }

            // keys are put into the containers whatever the wishlist says, so the generation is looked at in any case
            var pmc = ProLootBoost.Profiles.GetPmcProfile(sessionId);
            var wish = pmc?.WishList;
            if (ProLootBoost.Factor > 1.0 && wish != null && wish.Count > 0)
            {
                ProLootBoost.Wishlist = new HashSet<string>(wish.Keys.Select(k => k.ToString()));
                if (pmc != null && ProLootBoost.Quests != null)
                {
                    ProLootBoost.QuestNeeded = ProNeeds.QuestItemTemplates(sessionId, pmc, ProLootBoost.Quests);
                }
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
            ProLog.Info("Loot of " + name + ": the wishlist (" + ProLootBoost.Wishlist.Count + " item(s), " + (ProLootBoost.QuestNeeded?.Count ?? 0) + " needed by a quest, twice the boost) raised the weight of " + ProLootBoost.Touched + " loot entries by " + ProLootBoost.Factor + ".");
        }

        if (ProLootBoost.KeysAdded > 0)
        {
            ProLog.Info("Loot of " + name + ": " + ProLootBoost.KeysAdded + " key entries were added to the containers (every key can be found on every map).");
        }

        ProLootBoost.Wishlist = null;
        ProLootBoost.QuestNeeded = null;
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
                    distribution.RelativeProbability = distribution.RelativeProbability.GetValueOrDefault() * ProLootBoost.FactorFor(tpl);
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
        var list = (List<ProbabilityObject<MongoId, float?>>)(object)__result;
        if (ProLootBoost.Wishlist != null)
        {
            foreach (var entry in list)
            {
                if (ProLootBoost.Wants(entry.Key.ToString()))
                {
                    entry.RelativeProbability = (float?)(entry.RelativeProbability.GetValueOrDefault() * ProLootBoost.FactorFor(entry.Key.ToString()));
                    ProLootBoost.Touched++;
                }
            }
        }

        // every key can be found on every map (author 2026-12-03, after KeysInLoot): a container that can hold a key at all gets the keys it lacks, each as likely as the rarest key it has
        if (ProLootBoost.AllKeys.Count > 0)
        {
            var present = new HashSet<string>(list.Select(e => e.Key.ToString()));
            var keyWeights = list.Where(e => ProLootBoost.IsKeyTemplate(e.Key.ToString()) && e.RelativeProbability.GetValueOrDefault() > 0d).Select(e => e.RelativeProbability.GetValueOrDefault()).ToList();
            if (keyWeights.Count > 0)
            {
                var weight = Math.Max(1d, keyWeights.Min());
                foreach (var key in ProLootBoost.AllKeys)
                {
                    if (!present.Contains(key.ToString()))
                    {
                        list.Add(new ProbabilityObject<MongoId, float?>(key, weight, null));
                        ProLootBoost.KeysAdded++;
                    }
                }
            }
        }
    }
}

/// <summary>Takes the profile helper and turns the loot patches on once the server has started.</summary>
[Injectable(TypePriority = 100000)]
public class ProLootBoostStart(ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, IServiceProvider services, SPTarkov.Server.Core.Services.Items.ItemFilterService itemFilter) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ProLootBoost.Profiles = profiles;
            ProLootBoost.Quests = quests;
            // the mechanical keys and the keycards that may lie in loot
            ProLootBoost.AllKeys = ProKeys.AllKeyTemplates(services).Select(t => new MongoId(t)).Where(id => !itemFilter.IsLootableItemBlacklisted(id)).ToList();
            ProLootBoost.KeySet = new HashSet<string>(ProLootBoost.AllKeys.Select(k => k.ToString()));
            ProLog.Info("Loot: " + ProLootBoost.AllKeys.Count + " keys and keycards are put into every container that can hold a key.");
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