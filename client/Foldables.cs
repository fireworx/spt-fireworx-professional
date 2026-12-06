using System;
using System.Linq;
using System.Reflection;
using EFT.InventoryLogic;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>
/// Foldable backpacks, vests and headphones (author 2026-12-02, own code instead of the mod Foldables): the server marks the templates foldable and gives the width that goes away (SizeReduceRight, which the
/// game applies itself); the height that goes away is worked out here from the same table, so that a folded bag is smaller in the grid than an unfolded one.
/// </summary>
internal static class Foldables
{
    private const string Backpack = "5448e53e4bdc2d60728b4567", Vest = "5448e5284bdc2dc7728b4568", Headphones = "5645bcb74bdc2ded0b8b4578";

    /// <summary>The size of a folded item (the same table as in the server: server/ProFoldables.cs).</summary>
    internal static (int Width, int Height) Folded(int width, int height, int cells)
    {
        if (cells <= 0)
        {
            return (Math.Min(width, 1), Math.Min(height, 2));
        }

        var foldedWidth = cells <= 16 ? 1 : 2;
        var foldedHeight = Math.Max(1, Math.Min(4, (cells + 11) / 12));
        return (Math.Min(width, foldedWidth), Math.Min(height, foldedHeight));
    }

    /// <summary>A bag, vest or headphones that the game treats as foldable.</summary>
    internal static bool IsFoldableKind(Item item, out int heightReduce)
    {
        heightReduce = 0;
        try
        {
            var parent = item.Template.ParentId.ToString();
            if (parent != Backpack && parent != Vest && parent != Headphones)
            {
                return false;
            }

            var cells = parent == Headphones || !(item is CompoundItem compound) ? 0 : (compound.Grids ?? new Grid[0]).Sum(g => g.GridWidth * g.GridHeight);
            var folded = Folded(item.Width, item.Height, cells);
            heightReduce = Math.Max(0, item.Height - folded.Height);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>A bag that is folded now.</summary>
    internal static bool IsFolded(Item item)
    {
        var component = item?.GetItemComponent<FoldableComponent>();
        return component != null && component.Folded && IsFoldableKind(item, out _);
    }

    /// <summary>Does a container hold anything (a bag with something in it cannot be folded, author 2026-12-02: empty it first)?</summary>
    internal static bool HoldsItems(Item item)
    {
        return item is CompoundItem compound && compound.Grids != null && compound.Grids.Any(g => g.Items.Any());
    }
}

/// <summary>The height of a folded bag: the game takes the width off itself (SizeReduceRight of the template), this takes the height off.</summary>
internal sealed class FoldedHeightPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(CompoundItem), nameof(CompoundItem.CalculateExtraSize));

    [PatchPostfix]
    private static void Postfix(CompoundItem __instance, FoldableComponent overrideFoldable, bool overrideValue, ref ExtraSize __result)
    {
        try
        {
            var component = __instance.GetItemComponent<FoldableComponent>();
            if (component == null)
            {
                return;
            }

            var folded = ReferenceEquals(component, overrideFoldable) ? overrideValue : component.Folded;
            if (folded && Foldables.IsFoldableKind(__instance, out var reduce) && reduce > 0)
            {
                __result.ForcedDown -= reduce;
            }
        }
        catch (Exception)
        {
            // the size stays as the game worked it out
        }
    }
}

/// <summary>The template of the foldable component of a bag: no slot that holds the folded part, and the width that goes away.</summary>
internal sealed class BagFoldTemplate : IFoldableComponentTemplate
{
    public BagFoldTemplate(int reduceRight) => SizeReduceRight = reduceRight;

    public string FoldedSlot => null;

    public int SizeReduceRight { get; }
}

/// <summary>
/// The game gives only weapons and parts a foldable component (the class of a backpack has none): a backpack, a vest without slots and headphones get one when the item is made (what the mod Foldables did with
/// classes of its own). The same rule as in the server (server/ProFoldables.cs): the folded size comes from the same table. The saved state (upd Foldable) is read into it like for a weapon.
/// </summary>
internal sealed class FoldableComponentPatch : ModulePatch
{
    private static readonly System.Collections.Generic.Dictionary<string, int> Decided = new System.Collections.Generic.Dictionary<string, int>(); // template id -> width that goes away, -1 not foldable

    protected override MethodBase GetTargetMethod() => AccessTools.Constructor(typeof(Item), new[] { typeof(string), typeof(ItemTemplate) });

    [PatchPostfix]
    private static void Postfix(Item __instance, ItemTemplate template)
    {
        try
        {
            var key = template._id;
            if (!Decided.TryGetValue(key, out var reduce))
            {
                reduce = Work(template);
                Decided[key] = reduce;
            }

            if (reduce >= 0 && __instance.GetItemComponent<FoldableComponent>() == null)
            {
                __instance.Components.Add(new FoldableComponent(__instance, new BagFoldTemplate(reduce)));
            }
        }
        catch (Exception)
        {
            // an item without the component
        }
    }

    private static int Work(ItemTemplate template)
    {
        var parent = template.ParentId?.ToString();
        if (parent != "5448e53e4bdc2d60728b4567" && parent != "5448e5284bdc2dc7728b4568" && parent != "5645bcb74bdc2ded0b8b4578")
        {
            return -1;
        }

        if (template._id == "56e294cdd2720b603a8b4575")
        {
            return -1; // the dev backpack
        }

        var compound = template as CompoundItemTemplate;
        if (parent == "5448e5284bdc2dc7728b4568" && compound != null && compound.Slots != null && compound.Slots.Length > 0)
        {
            return -1; // vests with plates and the like do not fold
        }

        var cells = parent == "5645bcb74bdc2ded0b8b4578" || compound?.Grids == null ? 0 : compound.Grids.Sum(g => g.GridHeight * g.GridWidth);
        var folded = Foldables.Folded(template.Width, template.Height, cells);
        if (folded.Width >= template.Width && folded.Height >= template.Height)
        {
            return -1;
        }

        return template.Width - folded.Width;
    }
}

/// <summary>
/// The game writes the state of a component only for item classes that have it of their own: a folded bag, vest or headset was never saved and came unfolded into the next raid (author
/// 2026-12-05). It is written into the saved item here, the same way a weapon's is.
/// </summary>
internal sealed class FoldedSavePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EFT.ItemDeserializer), nameof(EFT.ItemDeserializer.GetItemProperties));

    [PatchPostfix]
    private static void Postfix(Item item, System.Collections.Generic.Dictionary<string, object> __result)
    {
        if (__result != null && Foldables.IsFolded(item))
        {
            __result["Foldable"] = new System.Collections.Generic.Dictionary<string, object> { { "Folded", true } };
        }
    }
}

/// <summary>The other way round: the saved state is read into the component of the loaded item.</summary>
internal sealed class FoldedLoadPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(EFT.ItemDeserializer), "CreateItem", new[] { typeof(Item), typeof(UnparsedData) });

    [PatchPostfix]
    private static void Postfix(Item item, UnparsedData properties)
    {
        try
        {
            if (!Foldables.IsFoldableKind(item, out _) || !(properties?.JToken is Newtonsoft.Json.Linq.JObject saved) || !(saved["Foldable"] is Newtonsoft.Json.Linq.JObject foldable))
            {
                return;
            }

            var component = item.GetItemComponent<FoldableComponent>();
            if (component != null)
            {
                component.Folded = (bool?)foldable["Folded"] ?? false;
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Fold load: " + e.Message);
        }
    }
}
