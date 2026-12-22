using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;

namespace Professional;

/// <summary>
/// Modify and Edit Build in the inventory menu of a raid (decided by the author 2026-11-23). The game hides both entries in a raid (the
/// switcher of the context menu asks "Gameplay", which is "a raid is running"), ModWeapon refuses to open the screen there and
/// EditWeaponBuild has no handler. Here the entries are shown for these two buttons only, where the add-on allows it: in a hideout zone and
/// at a trader (the player stands at the crate), or anywhere when the player carries the two tools (Leatherman Multitool and #FireKlean gun
/// lube): with them parts that are otherwise locked can be changed wherever he is. The click opens the modding screen / the weapon builds
/// screen the way the weapon table does, with the weapon you carry (not equipped: that rule of the game stays). The weapon table's parts and
/// the stash's parts are offered to Modify too. Both screens need the workbench (level 1).
/// </summary>
public static class RaidModify
{
    [ThreadStatic]
    private static bool _askingModify;

    private static readonly HashSet<string> Reported = new HashSet<string>();

    public static void Install()
    {
        var harmony = new Harmony("pro.raidmodify");
        var switcher = typeof(ItemUiContext).Assembly.GetType("EFT.UI.ItemContextInteractionsSwitcher");
        if (switcher == null)
        {
            Plugin.LogError("Raid Modify: ItemContextInteractionsSwitcher not found.");
            return;
        }

        var isActive = AccessTools.Method(switcher, "IsActive", new[] { typeof(EItemInfoButton) });
        var gameplay = AccessTools.PropertyGetter(switcher, "Gameplay");
        var isInteractive = AccessTools.Method(switcher, "IsInteractive", new[] { typeof(EItemInfoButton) });
        var modWeapon = AccessTools.Method(typeof(ItemUiContext), "ModWeapon");
        var editBuild = AccessTools.Method(typeof(ItemUiContext), "EditWeaponBuild");
        if (isActive == null || gameplay == null || modWeapon == null)
        {
            Plugin.LogError("Raid Modify: IsActive " + (isActive != null) + ", Gameplay " + (gameplay != null) + ", ModWeapon " + (modWeapon != null) + ".");
            return;
        }

#if !SPT5
        harmony.Patch(isActive, prefix: new HarmonyMethod(typeof(RaidModify), nameof(AskPre)), finalizer: new HarmonyMethod(typeof(RaidModify), nameof(AskDone)));
        harmony.Patch(gameplay, postfix: new HarmonyMethod(typeof(RaidModify), nameof(GameplayPost)));
        harmony.Patch(modWeapon, prefix: new HarmonyMethod(typeof(RaidModify), nameof(ModPre)));
        if (editBuild != null)
        {
            harmony.Patch(editBuild, prefix: new HarmonyMethod(typeof(RaidModify), nameof(EditPre)));
        }
        else
        {
            Plugin.LogError("Raid Modify: EditWeaponBuild not found, Edit Build stays hidden in the raid.");
        }
#else
        // 5.0: Modify and Edit Build are done in our own window (VBuilder); the game's context menu is not used, and Gameplay, ModWeapon and EditWeaponBuild are built
        // into their callers (the patch audit named them), so these hooks are not set
        _ = editBuild;
#endif
        // pin and lock in the right-click menu of the stash in a hideout zone (author 2026-11-24): the game hides them in a raid and allows them only in the
        // profile's stash; the stash of the inventory here is a copy
        var allowed = AccessTools.Method(typeof(ItemManipulator), "IsPinLockStateAllowed");
        if (allowed != null)
        {
            harmony.Patch(allowed, postfix: new HarmonyMethod(typeof(RaidModify), nameof(PinLockAllowedPost)));
        }

        var setPinLock = AccessTools.Method(typeof(ItemUiContext), "SetPinLockState");
        if (setPinLock != null)
        {
            harmony.Patch(setPinLock, prefix: new HarmonyMethod(typeof(RaidModify), nameof(SetPinLockPre)));
        }

        var playerItems = AccessTools.Method(typeof(Inventory), "GetPlayerItems", new[] { typeof(EPlayerItems) });
        if (playerItems != null)
        {
            harmony.Patch(playerItems, postfix: new HarmonyMethod(typeof(RaidModify), nameof(CarriedPartsPost)));
        }

        if (isInteractive != null)
        {
            harmony.Patch(isInteractive, postfix: new HarmonyMethod(typeof(RaidModify), nameof(InteractivePost)));
            harmony.Patch(isInteractive, postfix: new HarmonyMethod(typeof(RaidModify), nameof(FoldInteractivePost)));
        }

        // disassemble in the stash (author 2026-12-01): the game offers it only for what its own inventory holds
        var disassemble = AccessTools.Method(typeof(ItemUiContext), "Disassemble", new[] { typeof(ItemContext) });
        if (disassemble != null)
        {
            harmony.Patch(disassemble, prefix: new HarmonyMethod(typeof(RaidModify), nameof(DisassemblePre)));
        }
        else
        {
            Plugin.LogError("Stash disassemble: ItemUiContext.Disassemble not found.");
        }

        // fold and unfold in the stash of the inventory (author 2026-12-01): as with pin and lock, the game would send it to the profile's inventory, which does not hold this stash
        var fold = AccessTools.Method(typeof(ItemUiContext), "FoldItem");
        if (fold != null)
        {
            harmony.Patch(fold, prefix: new HarmonyMethod(typeof(RaidModify), nameof(FoldPre)));
        }

        Plugin.Log("Raid Modify: Modify and Edit Build are offered in the inventory menu in a hideout zone, at a trader, and anywhere with the Leatherman Multitool and the #FireKlean gun lube.");
    }

    private static bool InRaid => Singleton<GameWorld>.Instance?.MainPlayer != null;

    /// <summary>Leatherman Multitool and #FireKlean gun lube (template ids of the game's database).</summary>
    private static readonly string[] ToolTemplates = { "544fb5454bdc2df8738b456a", "5bc9b355d4351e6d1509862a" };

    /// <summary>The player carries both tools (anywhere on him, the secure container included).</summary>
    internal static bool HasTools()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return false;
        }

        var carried = LocalTrade.CarriedItems(player);
        return ToolTemplates.All(tpl => carried.Any(item => item.TemplateId == tpl));
    }

    /// <summary>Modify and Edit Build are allowed here: in a hideout zone or at a trader, or anywhere with the two tools.</summary>
    private static bool Allowed => InRaid && (ZoneService.InAnyZone || ZoneService.PlayerInHideoutZone(GamePlayerOwner.MyPlayer) || HasTools());

    /// <summary>
    /// Where it is allowed, the answer of IsActive for these two buttons is given here (the game's answer is "no" as soon as a raid runs; the
    /// getter patch alone did not show the entries in the test of 2026-11-24, probably because the JIT inlined the tiny getter into IsActive).
    /// What is left of the game's own test is that the item has the button at all.
    /// </summary>
    private static bool IsPinLockButton(EItemInfoButton button) =>
        button == EItemInfoButton.SetPin || button == EItemInfoButton.SetLock || button == EItemInfoButton.SetUnPin || button == EItemInfoButton.SetUnLock;

    /// <summary>The place of an item of the open stash is allowed for pin and lock (the game asks the profile's stash, which does not exist in a raid).</summary>
    // SPT 5.0: the check answers a permission instead of a bool (ProhibitedAll, ChildrenAllowed, AllowedAll); the bool __result was the IL Compile Error of Raid Modify
    private static void PinLockAllowedPost(EItemPinLockState state, ItemAddress address, ref ItemManipulator.EPinLockPermission __result)
    {
        if (__result != ItemManipulator.EPinLockPermission.AllowedAll && state != EItemPinLockState.Free && address?.TryCast<GridItemAddress>() != null && StashScreen.Holds(address.Container?.ParentItem))
        {
            __result = ItemManipulator.EPinLockPermission.AllowedAll;
        }
    }

    /// <summary>Sets the state directly (the game would send it as a network transaction to the profile's inventory, which does not hold this stash).</summary>
    private static bool SetPinLockPre(ItemUiContext __instance, Item item, EItemPinLockState state, ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        try
        {
            if (!StashScreen.Holds(item))
            {
                return true;
            }

            var controller = Traverse.Create(__instance).Field("_inventoryController").GetValue<InventoryController>();
            if (!ItemMove.ApplyNow(ItemManipulator.SetPinLockState(controller, item, state, false), controller, "Stash pin/lock", out var error))
            {
                NotificationGate.Warn("Could not change it: " + error);
            }
            else
            {
                Plugin.Log("Stash: " + item.ShortName.Localized() + " is now " + state + ".");
            }

            __result = Il2.BridgeTask(System.Threading.Tasks.Task.CompletedTask);
            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash pin/lock failed: " + e.Message);
            return true;
        }
    }

    private static bool IsFoldButton(EItemInfoButton button) => button == EItemInfoButton.Fold || button == EItemInfoButton.Unfold;

    private static void FoldInteractivePost(object __instance, EItemInfoButton button, ref IResult __result)
    {
        try
        {
            if (button == EItemInfoButton.Disassemble && CanTakeApart(Traverse.Create(__instance).Field("_item").GetValue<Item>()))
            {
                __result = SuccessfulResult.New;
                return;
            }

            if (!IsFoldButton(button))
            {
                return;
            }

            var item = Traverse.Create(__instance).Field("_item").GetValue<Item>();
            if (item == null || !StashScreen.Holds(item) || !ItemManipulator.CanFold(item, out var foldable))
            {
                return;
            }

            var trial = ItemManipulator.Fold(foldable, !foldable.Folded, true);
            if (trial.Succeeded)
            {
                __result = SuccessfulResult.New;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash fold menu: " + e.Message);
        }
    }

    private static bool FoldPre(ItemUiContext __instance, Item item)
    {
        try
        {
            if (!StashScreen.Holds(item) || !ItemManipulator.CanFold(item, out var foldable))
            {
                return true;
            }

            var controller = Traverse.Create(__instance).Field("_itemController").GetValue<ItemController>()
                             ?? Traverse.Create(__instance).Field("_inventoryController").GetValue<InventoryController>();
            if (!ItemMove.ApplyNow(ItemManipulator.Fold(foldable, !foldable.Folded, false), controller, "Stash fold", out var error))
            {
                NotificationGate.Warn("Could not fold it: " + error);
            }
            else
            {
                Plugin.Log("TEST stash fold: " + item.ShortName.Localized() + " is now " + (foldable.Folded ? "folded" : "unfolded") + " - ok.");
            }

            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash fold failed: " + e.Message);
            return true;
        }
    }

    private static bool CanTakeApart(Item item) => item is Weapon weapon && StashScreen.Holds(item) && weapon.Mods.Any();

    // the parts go loose into the stash, one by one; what the game does not let off (or what finds no room) stays on the weapon
    private static bool DisassemblePre(ItemContext itemContext, ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        try
        {
            var item = itemContext?.Item;
            var stash = StashScreen.Shown;
            if (stash == null || !CanTakeApart(item))
            {
                return true;
            }

            int moved = 0, left = 0;
            foreach (var mod in ((Weapon)item).Mods.ToList())
            {
                var place = stash.Grid.FindFreeSpace(mod);
                if (place == null)
                {
                    left++;
                    continue;
                }

                if (!ItemMove.ApplyNow(ItemManipulator.Move(mod, stash.Grid.CreateItemAddress(place), StashScreen.Controller, false), StashScreen.Controller, "Stash disassemble", out _))
                {
                    left++;
                    continue;
                }

                moved++;
            }

            Plugin.Log("TEST stash disassemble: " + item.ShortName.Localized() + ", " + moved + " part(s) taken off, " + left + " stayed on it - ok.");
            if (left > 0)
            {
                NotificationGate.Message(moved + " part(s) taken off, " + left + " stayed on the weapon.");
            }

            __result = Il2.BridgeTask(System.Threading.Tasks.Task.CompletedTask);
            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash disassemble failed: " + e);
            return true;
        }
    }

    private static bool AskPre(object __instance, EItemInfoButton button, ref bool __result)
    {
        if (button == EItemInfoButton.Disassemble)
        {
            try
            {
                if (CanTakeApart(Traverse.Create(__instance).Field("_item").GetValue<Item>()))
                {
                    __result = true;
                    return false;
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Stash disassemble menu: " + e.Message);
            }
        }

        if (IsFoldButton(button))
        {
            try
            {
                var held = Traverse.Create(__instance).Field("_item").GetValue<Item>();
                if (held != null && StashScreen.Holds(held) && ItemManipulator.CanFold(held, out var part))
                {
                    __result = button == EItemInfoButton.Unfold ? part.Folded : !part.Folded;
                    return false;
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Stash fold menu: " + e.Message);
            }
        }

        if (IsPinLockButton(button))
        {
            try
            {
                var stashItem = Traverse.Create(__instance).Field("_item").GetValue<Item>();
                if (stashItem == null || !StashScreen.Holds(stashItem))
                {
                    return true;
                }

                // the game's own rules without "a raid is running": free -> pin or lock; pinned -> unpin or lock; locked -> unlock or pin
                __result = stashItem.ItemInteractionButtons.Contains(button) && stashItem.PinLockState switch
                {
                    EItemPinLockState.Free => button == EItemInfoButton.SetPin || button == EItemInfoButton.SetLock,
                    EItemPinLockState.Pinned => button == EItemInfoButton.SetUnPin || button == EItemInfoButton.SetLock,
                    EItemPinLockState.Locked => button == EItemInfoButton.SetUnLock || button == EItemInfoButton.SetPin,
                    _ => false,
                };
                return false;
            }
            catch (Exception e)
            {
                Plugin.LogError("Stash pin/lock menu failed: " + e.Message);
                return true;
            }
        }

        _askingModify = button == EItemInfoButton.Modding || button == EItemInfoButton.EditBuild;
        if (!_askingModify || !Allowed)
        {
            return true;
        }

        try
        {
            var item = Traverse.Create(__instance).Field("_item").GetValue<Item>();
            if (item == null)
            {
                return true;
            }

            __result = item.ItemInteractionButtons.Contains(button);
            if (Shown.Add(button + "|" + item.TemplateId))
            {
                Plugin.Log("Raid Modify: " + button + " for " + item.ShortName.Localized() + ": " + (__result ? "offered" : "not offered, the item does not have this button") + ".");
            }

            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Raid Modify: asking the buttons failed: " + e.Message);
            return true;
        }
    }

    private static readonly HashSet<string> Shown = new HashSet<string>();

    private static void AskDone()
    {
        _askingModify = false;
    }

    private static void GameplayPost(ref bool __result)
    {
        if (__result && _askingModify && Allowed)
        {
            __result = false;
        }
    }

    /// <summary>What the game says when Modify is greyed out in a zone (once per reason), to see what else blocks it.</summary>
    private static void InteractivePost(EItemInfoButton button, ref IResult __result)
    {
        try
        {
            if ((button != EItemInfoButton.Modding && button != EItemInfoButton.EditBuild) || !Allowed || __result == null || __result.GetType().Name != "FailedResult")
            {
                return;
            }

            var text = __result.ToString();
            var type = __result.GetType();
            var member = (object)type.GetProperty("Error") ?? type.GetField("Error");
            if (member is PropertyInfo property)
            {
                text = property.GetValue(__result, null)?.ToString() ?? text;
            }
            else if (member is FieldInfo field)
            {
                text = field.GetValue(__result)?.ToString() ?? text;
            }

            if (Reported.Add(text))
            {
                Plugin.Log("Raid Modify: " + button + " is not possible here: " + text);
            }
        }
        catch (Exception)
        {
            // diagnostics only
        }
    }

    /// <summary>
    /// Edit Build ("assemble") takes its parts from the stash of the profile only. Outside the hideout zone the stash is not offered (author
    /// 2026-11-24): the loose mods you carry (in backpack, vest, pockets, secure container) are added to that list instead. The screen then
    /// filters them with its own test (a mod that lies in a container, not equipped, not locked).
    /// </summary>
    private static void CarriedPartsPost(Inventory __instance, EPlayerItems itemsMask, ref IEnumerable<Item> __result)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (!ZoneService.BuildsUseCarriedParts || player == null || !Il2.Same(__instance, player.Profile.Inventory)
                || !itemsMask.HasFlag(EPlayerItems.Stash) || itemsMask.HasFlag(EPlayerItems.Equipment))
            {
                return;
            }

            var carried = __instance.Equipment.GetAllItems().Where(x => x is Mod && x.Parent?.Container?.ParentItem != null && x.Parent.Container.ParentItem.IsContainer).ToList();
            __result = (__result ?? Enumerable.Empty<Item>()).Concat(carried).ToList();
            if (Shown.Add("carried parts " + carried.Count))
            {
                Plugin.Log("Edit Build: " + carried.Count + " loose mod(s) you carry are offered as parts.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Edit Build: adding the carried parts failed: " + e.Message);
        }
    }

    private static bool ModPre(Item item)
    {
        if (!Allowed || item == null)
        {
            return true;
        }

        ZoneService.OpenModify(item);
        return false;
    }

    /// <summary>Edit Build for a weapon you carry: the weapon builds screen opens on it (the game has no handler for it in a raid).</summary>
    private static bool EditPre(Weapon weapon)
    {
        if (!Allowed || weapon == null)
        {
            return true;
        }

        ZoneService.OpenBuilds(null, false, weapon);
        return false;
    }
}
