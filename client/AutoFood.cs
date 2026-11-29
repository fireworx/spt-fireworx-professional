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
    /// <summary>Never chosen by the auto food (author 2026-11-28): sugar and mayonnaise, they are for the crafts and the quests, not for eating.</summary>
    private static readonly System.Collections.Generic.HashSet<string> Never = new System.Collections.Generic.HashSet<string> { "59e3577886f774176a362503", "5bc9b156d4351e00367fbce9" };

    internal static FoodDrink Choose(Player player, Item trigger, out string reason, out string blocked)
    {
        reason = null;
        blocked = null;
        var health = player?.ActiveHealthController;
        if (health == null)
        {
            return null;
        }

        var energyMissing = health.Energy.Maximum > 0f ? (health.Energy.Maximum - health.Energy.Current) / health.Energy.Maximum : 0f;
        var waterMissing = health.Hydration.Maximum > 0f ? (health.Hydration.Maximum - health.Hydration.Current) / health.Hydration.Maximum : 0f;
        if (energyMissing <= 0.001f && waterMissing <= 0.001f)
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

    private static bool Gives(FoodDrink item, EHealthFactorType type)
    {
        var effects = item.HealthEffectsComponent?.HealthEffects;
        return effects != null && effects.TryGetValue(type, out var effect) && effect.Value > 0f;
    }
}
