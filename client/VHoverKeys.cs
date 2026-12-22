using System;
using System.Threading.Tasks;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// The key F on the item under the mouse (author 2026-12-11): a foldable item is folded or unfolded, food and drink are eaten or drunk up to the limit of the setting Auto Food Limit (80 %), a medical item
/// heals (the add-on's own treatment picks the body part, as USE does). The key W puts the item on the wishlist or takes it off (author 2026-12-12).
/// </summary>
public static partial class VStash
{
    /// <summary>The game's amount dialog for food and drink is not shown (author 2026-12-11): our amount menu when the window is open, else eaten or drunk up to the limit at once.</summary>
    internal static void InsteadOfGameDialog(FoodDrink food)
    {
        if (_canvas != null && !_busy)
        {
            OpenUseAmount(food);
        }
        else
        {
            _ = EatToLimit(food);
        }
    }

    private static void HoverKeyTick()
    {
        var wish = Input.GetKeyDown(KeyCode.W);
        var keep = Input.GetKeyDown(KeyCode.T);
        if (_canvas == null || _busy || _menu != null || Dragging || HoverId == null || !(wish || keep || Input.GetKeyDown(KeyCode.F)) || Typing() || !Items.TryGetValue(HoverId, out var item) || item == null)
        {
            return;
        }

        if (keep)
        {
            if (InOwnStash(item))
            {
                _ = SetDontTouch(item, !DontTouchMarked(item)); // "don't touch" on and off (author 2026-12-12)
            }
            else
            {
                NotificationGate.Warn("Don't touch is for the items of your stash.");
                Plugin.Log("TEST hover key: T over " + item.ShortName.Localized() + ", which is not in the stash.");
            }

            return;
        }

        if (wish)
        {
            var on = !IsWished(item);
            Plugin.Log("TEST hover key: W " + (on ? "puts " : "takes ") + item.ShortName.Localized() + (on ? " on" : " off") + " the wishlist.");
            _ = WishByKey(item, on);
            return;
        }

        if (ItemManipulator.CanFold(item, out var foldable))
        {
            if (Foldables.IsFoldableKind(item, out _) && !foldable.Folded && Foldables.HoldsItems(item))
            {
                NotificationGate.Warn(item.ShortName.Localized() + " has something in it: empty it before it is folded.");
            }
            else if (Foldables.IsFoldableKind(item, out _) && !foldable.Folded && item.CurrentAddress is SlotItemAddress onBody && onBody.Container?.ParentItem is InventoryEquipment)
            {
                NotificationGate.Warn("Take " + item.ShortName.Localized() + " off to fold it: folding works in the stash and in the backpack.");
            }
            else
            {
                _ = ToggleFold(item, foldable);
            }
        }
        else if (item is FoodDrink food)
        {
            _ = EatToLimit(food);
        }
        else if (item is Meds meds)
        {
            Plugin.Log("TEST hover key: heal with " + meds.ShortName.Localized() + ".");
            _ = UseCarried(meds, () =>
            {
                if (!UseInHands(meds, null, 1f))
                {
                    EFT.UI.ItemUiContext.Instance.UseItem(meds);
                }
            });
        }
    }

    private static async Task WishByKey(Item item, bool on)
    {
        await SetWish(item, on, EFT.EWishlistGroup.Other); // the frames of all of this kind follow in place
    }

    /// <summary>A text field of the window has the keys (the search): the hover keys stay out of it.</summary>
    private static bool Typing()
    {
        var selected = UnityEngine.EventSystems.EventSystem.current?.currentSelectedGameObject;
        var field = selected == null ? null : selected.GetComponent<TMPro.TMP_InputField>();
        return field != null && field.isFocused;
    }

    /// <summary>Folds or unfolds the item (the menu entry FOLD / UNFOLD and the key F).</summary>
    private static async Task<bool> ToggleFold(Item item, FoldableComponent foldable)
    {
        var done = await Run("fold " + item.ShortName.Localized(), s => ItemManipulator.Fold(foldable, !foldable.Folded, s), ControllerFor(item, null));
        // the new size can arrive a moment after the operation: the whole window is drawn anew then (author 2026-12-05: the tile kept the old size)
        await Task.Delay(350);
        var size = item.CalculateCellSize();
        Plugin.Log("TEST fold redraw: " + item.ShortName.Localized() + " is " + size.X + "x" + size.Y + (foldable.Folded ? " folded" : " unfolded") + ".");
        RedrawItems(); // the tile of the new size: only its place is drawn again
        return done;
    }

    /// <summary>Eats or drinks this item up to the limit of the setting (Auto Food Limit): as much of it as brings energy or water to the limit, at least one bite; nothing when both are there.</summary>
    internal static async Task EatToLimit(FoodDrink food)
    {
        var health = GamePlayerOwner.MyPlayer?.ActiveHealthController;
        var maxResource = food.FoodDrinkComponent?.MaxResource ?? 0f;
        var left = (int)Math.Round(food.FoodDrinkComponent?.HpPercent ?? 0f);
        var effects = food.HealthEffectsComponent?.HealthEffects;
        if (health == null || maxResource <= 0f || left <= 0 || effects == null)
        {
            NotificationGate.Warn(left <= 0 ? "Nothing is left of it." : "It cannot be eaten or drunk here.");
            return;
        }

        var limit = Plugin.AutoFoodLimit / 100f;
        var units = 0f;
        foreach (var (type, current, maximum) in new[] { (EHealthFactorType.Energy, health.Energy.Current, health.Energy.Maximum), (EHealthFactorType.Hydration, health.Hydration.Current, health.Hydration.Maximum) })
        {
            if (effects.TryGetValue(type, out var effect) && effect.Value > 0f && maximum > 0f)
            {
                units = Math.Max(units, (maximum * limit - current) / (effect.Value / maxResource)); // what this item gives most of decides how much is taken
            }
        }

        var take = Math.Min(left, (int)Math.Ceiling(units));
        if (take <= 0)
        {
            NotificationGate.Message("Nothing needed up to the limit.   " + AutoFood.Status(health) + "   (limit " + Plugin.AutoFoodLimit + " %)");
            return;
        }

        Plugin.Log("TEST hover key: " + food.ShortName.Localized() + " " + take + " of " + left + " up to " + Plugin.AutoFoodLimit + " % - ok.");
        await UseCarried(food, () =>
        {
            if (!UseInHands(food, null, take / maxResource))
            {
                health.ApplyItem(food, EBodyPart.Common, take / maxResource);
            }
        });
        AutoFood.ShowStatus(health);
    }
}

/// <summary>The game's slider dialog for eating and drinking (ItemUiContext.ShowSplitMenuDialog) is replaced by ours (author 2026-12-11).</summary>
internal sealed class FoodDialogPatch : SPTushonka.Reflection.Patching.ModulePatch
{
    protected override System.Reflection.MethodBase GetTargetMethod() => HarmonyLib.AccessTools.Method(typeof(EFT.UI.ItemUiContext), nameof(EFT.UI.ItemUiContext.ShowSplitMenuDialog));

    [SPTushonka.Reflection.Patching.PatchPrefix]
    private static bool Prefix(FoodDrink foodDrink)
    {
        try
        {
            Plugin.Log("TEST food dialog: the game's amount dialog for " + foodDrink?.ShortName.Localized() + " is not shown, ours is used - ok.");
            if (foodDrink != null)
            {
                VStash.InsteadOfGameDialog(foodDrink);
            }

            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Food dialog: " + e.Message);
            return true;
        }
    }
}
