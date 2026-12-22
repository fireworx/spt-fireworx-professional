using System.Reflection;
using Diz.LanguageExtensions;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// Modding in a raid is free (author 2026-11-28: "Cannot attach while in raid" had to go). The game refuses to move a mod in a raid when its template is not raid moddable (NotRaidModdableError) or
/// the slot is a vital part (CannotModifyVitalInRaidError), and the armor slots have a check of their own (CanAcceptRaid). Mod.CanBeMoved, the flag Mod.RaidModdable and the slot checks say yes.
/// What is needed to modify (the Leatherman and the lube, the stash zones) stays as Raid Modify has it.
/// </summary>
internal sealed class RaidModMovePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Mod), nameof(Mod.CanBeMoved));

    [PatchPrefix]
    private static bool Prefix(ref Option<bool> __result)
    {
        __result = true;
        return false;
    }
}

internal sealed class RaidModdableFlagPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.PropertyGetter(typeof(Mod), nameof(Mod.RaidModdable));

    [PatchPostfix]
    private static void Postfix(ref bool __result) => __result = true;
}

internal sealed class RaidSlotAcceptPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(Slot), nameof(Slot.CanAcceptRaid));

    [PatchPrefix]
    private static bool Prefix(ref bool __result, out InventoryError error)
    {
        error = null;
        __result = true;
        return false;
    }
}

/// <summary>
/// Some items may not leave their slot during a raid (the multitool in a special slot: \"Cannot move item ... during the raid from slot SpecialSlot1\"). The hideout and the zones of the traders count as a raid for the game, but there the stash
/// and the gear are free (author 2026-12-02): the rule only holds in a real raid.
/// </summary>
internal sealed class RaidSlotRemovePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(CantRemoveFromSlotsDuringRaidComponent), nameof(CantRemoveFromSlotsDuringRaidComponent.CanRemoveFromSlotDuringRaid));

    [PatchPostfix]
    private static void Postfix(ref bool __result)
    {
        if (!__result && VStash.StashReachable())
        {
            __result = true;
        }
    }
}

internal sealed class RaidArmorSlotAcceptPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(AccessTools.TypeByName("ArmorSlot"), "CanAcceptRaid");

    [PatchPrefix]
    private static bool Prefix(ref bool __result, out InventoryError error)
    {
        error = null;
        __result = true;
        return false;
    }
}

/// <summary>
/// The check of every move in the game (<c>ItemManipulator.MovePathCheck</c>) asks <c>Mod.RaidModdable</c> and the vital slots itself in a raid and answers "Cannot attach while in raid"
/// (NotRaidModdableError) or CannotModifyVitalInRaidError (author 2026-11-28: the message came back; the small getter of the flag is built into this method, so the patch of the getter does
/// not reach it). Whatever it says about these two errors is taken back.
/// </summary>
internal sealed class RaidMovePathCheckPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemManipulator), "MovePathCheck");

    [PatchPostfix]
    private static void Postfix(ref Option<None> __result)
    {
        try
        {
            if (__result.Failed && (__result.Error is NotRaidModdableError || __result.Error is CannotModifyVitalInRaidError))
            {
                __result = None._;
            }
        }
        catch (System.Exception e)
        {
            Plugin.Trace("Move path check: " + e.Message);
        }
    }
}