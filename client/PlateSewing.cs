using System;
using System.Linq;
using System.Reflection;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// Armor plates are put in and taken out only with a sewing kit (author 2026-12-13): every move of the game is checked (ItemManipulator.MovePathCheck, the window's moves and the game's own);
/// a plate that leaves or enters a slot of a vest, a rig or a helmet fails without a sewing kit in what you carry, in a raid outside the hideout and trader zones. Only your own moves,
/// not the bots'. The note is shown at most every 3 s (the window tries moves while dragging).
/// </summary>
internal static class PlateSewing
{
    private const string SewingKit = "61bf83814088ec1a363d7097";
    private static float _checkedAt = -10f, _toldAt = -10f;
    private static bool _has;

    internal static bool Blocked(Item item, ItemAddress to, ItemController controller)
    {
        if (item == null || item.TryCast<ArmorPlate>() == null)
        {
            return false;
        }

        var fromSlot = item.CurrentAddress is SlotItemAddress;
        var toSlot = to is SlotItemAddress;
        if (!fromSlot && !toSlot)
        {
            return false; // from grid to grid: no sewing
        }

        // only in a raid outside the zones (author 2026-12-13): in the hideout zone, at a trader and out of a raid the plates move freely
        var me = GamePlayerOwner.MyPlayer;
        if (me == null || !Plugin.IsInRaid() || ZoneProtect.InZone)
        {
            return false;
        }

        if (!Il2.Same(controller, me.InventoryController))
        {
            return false; // a bot's move
        }

        if (Time.unscaledTime - _checkedAt > 1f)
        {
            _checkedAt = Time.unscaledTime;
            _has = HasKit(me, controller);
        }

        if (_has)
        {
            return false;
        }

        if (Time.unscaledTime - _toldAt > 3f)
        {
            _toldAt = Time.unscaledTime;
            NotificationGate.Warn("You need a sewing kit to put armor plates in or take them out.");
            Plugin.Log("TEST plate sewing: " + item.ShortName.Localized() + " " + (fromSlot ? "out of" : "into") + " a plate slot held back, no sewing kit - ok.");
        }

        return true;
    }

    private static bool HasKit(Player me, ItemController controller)
    {
        try
        {
            return LocalTrade.CarriedItems(me).Any(i => i.TemplateId.ToString() == SewingKit);
        }
        catch (Exception e)
        {
            Plugin.Trace("Plate sewing: " + e.Message);
            return true; // not known: not held back
        }
    }
}

internal sealed class PlateSewingPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ItemManipulator), "MovePathCheck");

    [PatchPostfix]
    private static void Postfix(Item item, ItemAddress to, ItemController itemController, ref Option<None> __result)
    {
        try
        {
            if (__result.Succeeded && PlateSewing.Blocked(item, to, itemController))
            {
                __result = new Option<None>(new StringError("You need a sewing kit to put armor plates in or take them out."));
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Plate sewing check: " + e.Message);
        }
    }
}
