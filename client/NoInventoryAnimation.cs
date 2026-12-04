using System;
using System.Linq;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>
/// No weapon animation when the inventory opens or closes (author 2026-11-24: the character raises the weapon on opening and lowers it on closing; no setting for
/// it). The game plays it through <c>ObjectInHandsAnimator.SetInventory</c> (called by the idle state of the firearm, knife, grenade and usable item controllers from
/// <c>SetInventoryOpened</c>); the call is skipped, so the hands stay as they are.
/// </summary>
internal class NoInventoryAnimationPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ObjectInHandsAnimator), "SetInventory");
    }

    private static float _logged;

    [PatchPrefix]
    private static bool Prefix()
    {
        if (!Plugin.IsInRaid() || !Plugin.NoInventoryWeaponAnimation)
        {
            return true;
        }

        if (UnityEngine.Time.unscaledTime - _logged > 30f)
        {
            _logged = UnityEngine.Time.unscaledTime;
            Plugin.Log("TEST inventory animation: the weapon animation on opening/closing was skipped - ok.");
        }

        return false;
    }
}
/// <summary>
/// With the inventory open the weapon cannot fire (instead of the animation and its waiting time): <c>FirearmController.SetTriggerPressed</c> does nothing while
/// <c>Player.IsInventoryOpened</c>. Closing the inventory frees the weapon at once.
/// </summary>
internal class NoFireInInventoryPatch : ModulePatch
{
    private static FieldInfo _player;

    protected override MethodBase GetTargetMethod()
    {
        var type = AccessTools.Inner(typeof(Player), "FirearmController") ?? throw new Exception("Player.FirearmController not found");
        _player = AccessTools.Field(type, "_player") ?? throw new Exception("FirearmController._player not found");
        return AccessTools.Method(type, "SetTriggerPressed");
    }

    private static float _loggedParts;
    private static PropertyInfo _weapon;

    /// <summary>The names of the parts the weapon of the controller lacks: its vital parts (slots that are required) and the slots of the grip and the stock; empty when it is complete.</summary>
    private static string MissingParts(object controller)
    {
        try
        {
            _weapon = _weapon ?? controller.GetType().GetProperty("Weapon", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (!(_weapon?.GetValue(controller) is EFT.InventoryLogic.Weapon weapon))
            {
                return "";
            }

            return MissingPartsOf(weapon);
        }
        catch (Exception e)
        {
            Plugin.Trace("Missing parts: " + e.Message);
            return "";
        }
    }

    /// <summary>A slot whose part the weapon cannot do without: a required slot, the grip and the stock.</summary>
    internal static bool IsVitalSlot(EFT.InventoryLogic.Slot slot)
    {
        var id = slot?.ID ?? "";
        return slot != null && (slot.Required || id.StartsWith("mod_stock", StringComparison.OrdinalIgnoreCase) || id.StartsWith("mod_pistol_grip", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The names of the vital parts a weapon lacks; empty when it is complete.</summary>
    internal static string MissingPartsOf(EFT.InventoryLogic.Weapon weapon)
    {
        var names = new System.Collections.Generic.List<string>();
        foreach (var slot in weapon.AllSlots)
        {
            if (slot.ContainedItem != null || !IsVitalSlot(slot))
            {
                continue;
            }

            var id = slot.ID ?? "";
            names.Add(id.StartsWith("mod_", StringComparison.OrdinalIgnoreCase) ? id.Substring(4).Replace("_", " ") : id);
        }

        return string.Join(", ", names.Distinct());
    }

    private static float _logged, _loggedHeal;

    [PatchPrefix]
    private static bool Prefix(object __instance, bool pressed)
    {
        // no shot while a treatment is under way (author 2026-11-25); the cancel key (Heal Cancel Key, R) stops it
        if (pressed && SoftcoreWait.Busy && _player.GetValue(__instance) is Player healing && healing.IsYourPlayer)
        {
            if (UnityEngine.Time.unscaledTime - _loggedHeal > 30f)
            {
                _loggedHeal = UnityEngine.Time.unscaledTime;
                Plugin.Log("TEST no fire while healing: the trigger was blocked during the treatment - ok.");
            }

            return false;
        }

        // a weapon with parts missing does not fire (author 2026-11-28: with the free Modify in a raid it fired without grip and stock): the vital parts of the game and the grip and the stock
        if (pressed && Plugin.NeedAllParts && _player.GetValue(__instance) is Player owner && owner.IsYourPlayer && MissingParts(__instance) is string missing && missing.Length > 0)
        {
            if (UnityEngine.Time.unscaledTime - _loggedParts > 4f)
            {
                _loggedParts = UnityEngine.Time.unscaledTime;
                NotificationGate.Warn("The weapon cannot fire, it is missing: " + missing + ".");
                Plugin.Log("TEST no fire without parts: the trigger was blocked, missing " + missing + " - ok.");
            }

            return false;
        }

        if (!Plugin.NoInventoryWeaponAnimation || !(pressed && _player.GetValue(__instance) is Player player && player.IsInventoryOpened))
        {
            return true;
        }

        if (UnityEngine.Time.unscaledTime - _logged > 30f)
        {
            _logged = UnityEngine.Time.unscaledTime;
            Plugin.Log("TEST no fire in inventory: the trigger was blocked with the inventory open - ok.");
        }

        return false;
    }
}

/// <summary>
/// For the problem "weapon in the slot cannot be selected, the hands are empty" (author 2026-11-24): the state of the hands is written to the log whenever the
/// inventory of the local player opens or closes, so that a CHECK can see whether the hands are empty or hold a weapon.
/// </summary>
internal class InventoryHandsLogPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player), "SetInventoryOpened", new[] { typeof(bool) });
    }

    // empty hands hold a placeholder item whose name is not translated ("ShortName")
    private static string HeldName(EFT.InventoryLogic.Item item)
    {
        var name = item?.ShortName.Localized();
        return string.IsNullOrWhiteSpace(name) || name.Trim() == "ShortName" ? "nothing" : name;
    }

    [PatchPostfix]
    private static void Postfix(Player __instance, bool opened)
    {
        try
        {
            if (__instance == null || !__instance.IsYourPlayer)
            {
                return;
            }

            var hands = __instance.HandsController;
            var item = hands?.Item;
            Plugin.Log("TEST inventory hands: " + (opened ? "opened" : "closed") + ", hands " + (hands == null ? "none" : hands.GetType().Name) + ", holds " + HeldName(item) + ", animator " + (hands?.FirearmsAnimator == null ? "none" : "there") + ", switch " + (Plugin.NoInventoryWeaponAnimation ? "on" : "off") + ".");
        }
        catch (Exception e)
        {
            Plugin.Trace("Inventory hands log failed: " + e.Message);
        }
    }
}
