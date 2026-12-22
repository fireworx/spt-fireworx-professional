using System.Reflection;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Helpers.InRaid;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Services.InRaid;

namespace Professional.Server;

/// <summary>
/// Softcore death (ImmersionDeath in the config): the end of a raid in which the player died keeps everything that was carried,
/// the way it was, and puts health, energy and water back to full. Where the player goes next is Profi's own setting
/// (always the hideout).
/// </summary>
public static class ProSoftcore
{
    /// <summary>Set while the raid end of a dead player is processed with the softcore rules (the raid end runs on one thread).</summary>
    [ThreadStatic]
    public static bool Active;

    /// <summary>What the game client reported (BepInEx setting "Lose Gear On Death"); null until it did, then the server config counts.</summary>
    public static bool? LoseGear;

    public static bool Enabled => LoseGear.HasValue ? !LoseGear.Value : ProRules.Config.ImmersionDeath;
}

public sealed class SoftcoreRaidEndPatch : AbstractPatch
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
    [HarmonyPriority(Priority.First)]
    public static void Prefix(bool isDead, ref bool isSurvived, EndLocalRaidRequestData request)
    {
        ProSoftcore.Active = false;
        if (!isDead || !ProSoftcore.Enabled)
        {
            return;
        }

        ProSoftcore.Active = true;
        // counted as a survived raid for the items: found-in-raid status stays
        isSurvived = true;
        // the insurance must not hand out what was never lost
        try
        {
            if (request.LostInsuredItems is System.Collections.IList lost)
            {
                lost.Clear();
            }
        }
        catch (Exception)
        {
            // read only: then the insurance may send copies
        }

        ProLog.Info("Immersion death: the gear is kept, health goes back to full.");
    }

    [PatchPostfix]
    [HarmonyPriority(Priority.Last)]
    public static void Postfix(SptProfile fullServerProfile)
    {
        if (!ProSoftcore.Active)
        {
            return;
        }

        ProSoftcore.Active = false;
        try
        {
            var health = fullServerProfile.CharacterData?.PmcData?.Health;
            if (health == null)
            {
                return;
            }

            if (health.BodyParts != null)
            {
                foreach (var part in health.BodyParts.Values)
                {
                    if (part.Health?.Maximum != null)
                    {
                        part.Health.Current = part.Health.Maximum.Value;
                    }

                    part.Effects?.Clear();
                }
            }

            if (health.Energy?.Maximum != null)
            {
                health.Energy.Current = health.Energy.Maximum.Value;
            }

            if (health.Hydration?.Maximum != null)
            {
                health.Hydration.Current = health.Hydration.Maximum.Value;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("softcore death health", e);
        }
    }

    [PatchFinalizer]
    public static Exception? Finalizer(Exception? __exception)
    {
        ProSoftcore.Active = false;
        return __exception;
    }
}

/// <summary>On a softcore death the raid end must not delete the gear.</summary>
public sealed class SoftcoreKeepGearPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(InRaidHelper).GetMethod("DeleteInventory")!;
    }

    [PatchPrefix]
    public static bool Prefix()
    {
        return !ProSoftcore.Active;
    }
}

/// <summary>With the normal loss on death, the special slots and the secure container stay untouched.</summary>
public sealed class SoftcoreKeepSlotsPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(InRaidHelper).GetMethod("GetInventoryItemsLostOnDeath", BindingFlags.Instance | BindingFlags.NonPublic)!;
    }

    [PatchPostfix]
    public static void Postfix(PmcData pmcProfile, ref IEnumerable<Item> __result)
    {
        if (!ProRules.Config.KeepSpecialSlotsOnDeath)
        {
            return;
        }

        var equipment = pmcProfile.Inventory?.Equipment;
        __result = __result.Where(item =>
            !(item.ParentId == equipment
              && item.SlotId != null
              && (item.SlotId.StartsWith("SpecialSlot", StringComparison.OrdinalIgnoreCase) || item.SlotId == "SecuredContainer"))).ToList();
    }
}

/// <summary>Turns the softcore patches on once the server has started (only if the config asks for it).</summary>
[Injectable(TypePriority = 100000)]
public class ProSoftcoreStart : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            // always on: each raid end asks ProSoftcore.Enabled, which the client can change with its setting
            new SoftcoreRaidEndPatch().Enable();
            new QuestKeepRaidEndPatch().Enable(); // quests handed in during the raid stay handed in
            new LanguageLocalePatch().Enable(); // the names PRO sends are in the game's language
            new SkillBankRaidEndPatch().Enable();
            new InsuranceOffPatch().Enable();
            new SoftcoreKeepGearPatch().Enable();
            new SoftcoreKeepSlotsPatch().Enable();
        }
        catch (Exception e)
        {
            ProLog.Error("softcore death start", e);
        }

        return Task.CompletedTask;
    }
}

public sealed class SoftcoreModeRequest : IRequestData
{
    public bool LoseGear { get; set; } = true;
}
