using System;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// The small weapon builder (author 2026-12-11: "the ugly popup when I click a weapon of an enemy or of my inventory/stash"): a click on a weapon opens the inspect window with the
/// builder in it, the picture, the slots as tiles and the parts that fit the chosen slot as a grid, the same as the builder tab. It uses the state of the builder (the plan of the weapon), so the
/// builder tab shows the same plan afterwards. VALUES in the header shows the old list of values and parts.
/// </summary>
public static partial class VStash
{
    private static bool _inspectValues;

    /// <summary>An item the builder can change: it has slots for parts (a weapon, a helmet, an armour, a rig with plates, a part with slots of its own); the gear itself is not one.</summary>
    internal static bool BuilderFits(Item item) => item is CompoundItem holder && !(item is InventoryEquipment) && holder.Slots != null && holder.Slots.Length > 0;

    /// <summary>The builder of the weapon in the inspect window (called by BuildInspect).</summary>
    private static void BuilderMobile(RectTransform content, CompoundItem weapon)
    {
        try
        {
            if (_bWeaponId != weapon.Id)
            {
                SelectWeapon(MobileWeapon(weapon));
            }
            else if (!Il2.Same(_bReal, weapon))
            {
                _bReal = weapon; // the window was loaded again: the object of the weapon is another one, the plan stays
                RebuildVirtual();
            }

            BuilderWeaponView(content, MobileWeapon(weapon), true);
        }
        catch (Exception e)
        {
            Plugin.LogError("Small weapon builder: " + e);
            MessagesPanel.Text(content, "The builder could not be shown, see the log.", 18f, Dim, false);
        }
    }

    /// <summary>Where the weapon is: worn (in the hands or on the sling, shut in a raid), carried, in the stash or elsewhere (a body, a container).</summary>
    private static BWeapon MobileWeapon(CompoundItem weapon)
    {
        var equipment = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var worn = equipment != null && weapon.CurrentAddress is SlotItemAddress slot && Il2.Same(slot.Container?.ParentItem, equipment);
        var carried = !worn && equipment != null && LiesIn(weapon, equipment);
        var stash = !worn && !carried && _stash != null && LiesIn(weapon, _stash);
        return new BWeapon { Item = weapon, Where = worn ? "worn" : carried ? "inventory" : stash ? "stash" : "loot", Locked = worn };
    }
}
