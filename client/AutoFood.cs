using System.Linq;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;

namespace Professional;

/// <summary>
/// The eat key does the choosing, like the heal key (author 2026-11-28): any food or drink on a quick slot is the trigger. The need decides what is taken: the energy or the water that is
/// missing more (in relation to its maximum). Of the items that give it, those that are NOT on a quick slot come first, so the item on the slot (and its key) stays as long as possible; then
/// the emptiest one. When nothing else is there, the item of the slot is used.
/// </summary>
internal static class AutoFood
{
    /// <summary>
    /// Never chosen by the auto food (author 2026-11-28 and -29): sugar and mayonnaise (for crafts and quests), vodka (both bottles), whiskey, the Pevko beer and the Fierce Hatchling moonshine. Using one of them by hand in the inventory
    /// (use / use all) still takes exactly that one.
    /// </summary>
    private static readonly System.Collections.Generic.HashSet<string> Never = new System.Collections.Generic.HashSet<string> { "59e3577886f774176a362503", "5bc9b156d4351e00367fbce9", "5d40407c86f774318526545a", "614451b71e5874611e2c7ae5", "5d403f9186f7743cac3f229b", "62a09f32621468534a797acb", "5d1b376e86f774252519444e" };

    private static Item _keyItem;
    private static float _keyAt;

    /// <summary>A quick slot key was pressed: only then the auto food chooses (author 2026-11-29), an item used from the inventory is that item.</summary>
    internal static void KeyPressed(Item bound)
    {
        _keyItem = bound;
        _keyAt = UnityEngine.Time.unscaledTime;
    }

    /// <summary>One of the things the key never chooses, taken by hand: used as the player says, also when nothing is missing.</summary>
    internal static bool ByHand(Item item) => Never.Contains(item.TemplateId.ToString()) && !FromKey(item);

    internal static bool FromKey(Item item) => Il2.Same(item, _keyItem) && UnityEngine.Time.unscaledTime - _keyAt < 3f;

    internal static FoodDrink Choose(Player player, Item trigger, out string reason, out string blocked)
    {
        reason = null;
        blocked = null;
        var health = player?.ActiveHealthController;
        if (health == null)
        {
            return null;
        }

        // what is missing up to the limit of the setting (author 2026-11-30: above 80 % nothing more is eaten or drunk)
        var limit = Plugin.AutoFoodLimit / 100f;
        var energyMissing = health.Energy.Maximum > 0f ? limit - health.Energy.Current / health.Energy.Maximum : 0f;
        var waterMissing = health.Hydration.Maximum > 0f ? limit - health.Hydration.Current / health.Hydration.Maximum : 0f;
        if (energyMissing < Slack && waterMissing < Slack)
        {
            return null; // nothing is needed: the normal answer ("nothing to eat or drink") follows
        }

        var type = energyMissing >= waterMissing ? EHealthFactorType.Energy : EHealthFactorType.Hydration;
        var bound = player.InventoryController?.Inventory?.FastAccess?.BoundItems?.Values.Where(i => i != null).ToList() ?? new System.Collections.Generic.List<Item>();
        var items = player.Profile.Inventory.Equipment.GetAllItems().OfType<FoodDrink>()
            .Where(f => f.FoodDrinkComponent != null && f.FoodDrinkComponent.HpPercent > 0f && Gives(f, type) && !Never.Contains(f.TemplateId.ToString()))
            .ToList();
        if (items.Count == 0)
        {
            // nothing with you for the need that is bigger (author 2026-11-28: it ate although water was missing more and kept on eating): the item of the key is blocked when it does not give it either
            if (trigger is FoodDrink given && !Gives(given, type))
            {
                blocked = type == EHealthFactorType.Energy ? "No food with you for the energy that is missing." : "No drink with you: water is missing more than energy.";
            }

            return null;
        }

        var pick = items.OrderBy(f => bound.Contains(f) ? 1 : 0).ThenBy(f => f.FoodDrinkComponent.HpPercent).First();
        reason = type == EHealthFactorType.Energy ? "energy" : "water";
        return pick;
    }

    private const float Slack = 0.01f; // less than one percent below the limit is not worth a sip (author 2026-11-30)

    /// <summary>Energy and water are both at the limit of the eat key, or less than one percent below it.</summary>
    internal static bool Nearly(ActiveHealthController health)
    {
        var limit = Plugin.AutoFoodLimit / 100f;
        return (health.Energy.Maximum <= 0f || limit - health.Energy.Current / health.Energy.Maximum < Slack)
               && (health.Hydration.Maximum <= 0f || limit - health.Hydration.Current / health.Hydration.Maximum < Slack);
    }

    internal static string Status(ActiveHealthController health) =>
        "Energy " + UnityEngine.Mathf.RoundToInt(100f * health.Energy.Current / health.Energy.Maximum) + " %   Water " + UnityEngine.Mathf.RoundToInt(100f * health.Hydration.Current / health.Hydration.Maximum) + " %";

    /// <summary>Shows how full the body is a moment after something was eaten or drunk (author 2026-11-30).</summary>
    internal static async void ShowStatus(ActiveHealthController health)
    {
        try
        {
            await System.Threading.Tasks.Task.Delay(1500); // the item has taken effect by then
            NotificationGate.Message(Status(health));
            Plugin.Log("TEST auto food status: " + Status(health) + " - ok.");
        }
        catch (System.Exception e)
        {
            Plugin.LogError("Auto food status: " + e.Message);
        }
    }

    private static bool Gives(FoodDrink item, EHealthFactorType type)
    {
        var effects = item.HealthEffectsComponent?.HealthEffects;
        return effects != null && effects.TryGetValue(type, out var effect) && effect.Value > 0f;
    }
}

/// <summary>Notes which item a quick slot key is about to use.</summary>
internal class QuickSlotUsePatch : SPTushonka.Reflection.Patching.ModulePatch
{
    protected override System.Reflection.MethodBase GetTargetMethod() => HarmonyLib.AccessTools.Method(typeof(Player), nameof(Player.SetQuickSlotItem));

    [SPTushonka.Reflection.Patching.PatchPrefix]
    private static bool Prefix(Player __instance, EBoundItem quickSlot)
    {
        if (!__instance.IsYourPlayer)
        {
            return true;
        }

        var item = __instance.InventoryController.Inventory.FastAccess.GetBoundItem(quickSlot);
        if (VehicleFuel.QuickSlot(item))
        {
            return false; // the silicone tube: the siphon at the car looked at (author 2026-12-13)
        }

        AutoFood.KeyPressed(item);
        try
        {
            // a medical item bound from the backpack (author 2026-12-10: the Grizzly on a quick slot did nothing): the game does not take it into the hands from a place it calls unreachable,
            // so it is used the way USE of the window does it (PRO's own treatment runs from there)
            // medicine, and food and drink (author 2026-12-10: "food geht aus dem quickslot nicht")
            var usable = (EFT.InventoryLogic.Item)item?.TryCast<EFT.InventoryLogic.Meds>() ?? item?.TryCast<EFT.InventoryLogic.FoodDrink>();
            if (usable != null && !__instance.InventoryController.IsAtReachablePlace(usable) && EFT.UI.ItemUiContext.Instance != null)
            {
                EFT.UI.ItemUiContext.Instance.UseItem(usable);
                Plugin.Log("TEST quick slot use: " + usable.ShortName.Localized() + " from a place the game does not reach (backpack) is used through USE - ok.");
                return false;
            }
        }
        catch (System.Exception e)
        {
            Plugin.LogError("Quick slot use: " + e.Message);
        }

        return true;
    }
}
