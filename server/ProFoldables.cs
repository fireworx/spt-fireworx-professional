using System.Collections;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;

namespace Professional.Server;

/// <summary>
/// Foldable backpacks, vests without slots and headphones (author 2026-12-02, replaces the mod Foldables with code of our own): the item templates are marked foldable and carry how much smaller the item is when it is
/// folded (SizeReduceRight for the width; the client of this mod works the height out of the same table, see client/Foldables.cs). The rules for folding (only empty, not worn) are in the client window.
/// </summary>
public static class ProFoldTable
{
    /// <summary>The size of a folded item from its size and the number of cells of its grids (the same table is in the client).</summary>
    public static (int Width, int Height) Folded(int width, int height, int cells)
    {
        if (cells <= 0)
        {
            return (Math.Min(width, 1), Math.Min(height, 2)); // headphones and the like
        }

        var foldedWidth = cells <= 16 ? 1 : 2;
        var foldedHeight = Math.Clamp((cells + 11) / 12, 1, 4);
        return (Math.Min(width, foldedWidth), Math.Min(height, foldedHeight));
    }

    /// <summary>
    /// How many rows a folded bag, vest or headphones loses, by template (the client draws it so, client/Foldables.cs). The game of the server knows only the width (SizeReduceRight):
    /// it placed a folded bag with its whole height, so SORT left gaps the window does not show (author 2026-12-12: "warum sortiert der so?!").
    /// </summary>
    public static readonly Dictionary<string, int> HeightReduce = new();
}

/// <summary>The size the server works with for a folded bag: also its height goes down, as in the client (SORT, TIDY UP, putting items into the stash).</summary>
public sealed class FoldedHeightPatch : SPTarkov.Reflection.Patching.AbstractPatch
{
    protected override System.Reflection.MethodBase GetTargetMethod() =>
        HarmonyLib.AccessTools.Method(typeof(SPTarkov.Server.Core.Helpers.Profile.InventoryHelper), "GetSizeByInventoryItemHash");

    [SPTarkov.Reflection.Patching.PatchPostfix]
    public static void Postfix(SPTarkov.Server.Core.Models.Common.MongoId itemTpl, SPTarkov.Server.Core.Models.Common.MongoId itemId, SPTarkov.Server.Core.Helpers.Profile.InventoryItemHash inventoryItemHash, ref ValueTuple<int, int> __result)
    {
        try
        {
            if (!ProFoldTable.HeightReduce.TryGetValue(itemTpl.ToString(), out var reduce) || reduce <= 0 || inventoryItemHash?.ByItemId == null
                || !inventoryItemHash.ByItemId.TryGetValue(itemId, out var item) || item?.Upd?.Foldable?.Folded != true)
            {
                return;
            }

            __result = (__result.Item1, Math.Max(1, __result.Item2 - reduce));
        }
        catch (Exception)
        {
            // the size of the game stays
        }
    }
}

[Injectable(TypePriority = 100002)]
public class ProFoldables(SPTarkov.Server.Core.Models.Spt.Tables.TemplateTable templates) : IOnLoad
{
    private const string Backpack = "5448e53e4bdc2d60728b4567", Vest = "5448e5284bdc2dc7728b4568", Headphones = "5645bcb74bdc2ded0b8b4578", DevBackpack = "56e294cdd2720b603a8b4575";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            // the item table itself, as SPT's own services take it (author 2026-12-12: the lookup of a service by its name changed nothing on 5.0, the server sorted bottles and folded bags at full size)
            IDictionary? items = templates.Items;
            if (items == null || items.Count == 0)
            {
                ProLog.Info("Foldables: the item database was not found.");
                return Task.CompletedTask;
            }

            int backpacks = 0, vests = 0, headphones = 0, skipped = 0;
            foreach (var template in items.Values)
            {
                var parent = ProHideout.Prop(template, "Parent")?.ToString();
                if (parent != Backpack && parent != Vest && parent != Headphones)
                {
                    continue;
                }

                var id = ProHideout.Prop(template, "Id")?.ToString();
                var props = ProHideout.Prop(template, "Properties");
                if (props != null && id != null)
                {
                    // the height a folded one loses, for every bag, vest and headphones the game folds (its own foldables too): the client draws them so
                    var h0 = ProHideout.AsInt(ProHideout.Prop(props, "Height"));
                    var w0 = ProHideout.AsInt(ProHideout.Prop(props, "Width"));
                    var c0 = 0;
                    foreach (var grid in (ProHideout.Prop(props, "Grids") as IEnumerable)?.Cast<object>() ?? [])
                    {
                        var gridProps = ProHideout.Prop(grid, "Properties");
                        c0 += ProHideout.AsInt(ProHideout.Prop(gridProps, "CellsH")) * ProHideout.AsInt(ProHideout.Prop(gridProps, "CellsV"));
                    }

                    if (h0 > 0 && w0 > 0)
                    {
                        var down = h0 - ProFoldTable.Folded(w0, h0, parent == Headphones ? 0 : c0).Height;
                        if (down > 0)
                        {
                            ProFoldTable.HeightReduce[id] = down;
                        }
                    }
                }

                if (props == null || id == DevBackpack || ProHideout.Prop(props, "Foldable") is true)
                {
                    skipped++;
                    continue;
                }

                if (parent == Vest && ProHideout.Prop(props, "Slots") is ICollection slots && slots.Count > 0)
                {
                    continue; // armored rigs with plates and the like do not fold
                }

                var width = ProHideout.AsInt(ProHideout.Prop(props, "Width"));
                var height = ProHideout.AsInt(ProHideout.Prop(props, "Height"));
                var cells = 0;
                foreach (var grid in (ProHideout.Prop(props, "Grids") as IEnumerable)?.Cast<object>() ?? [])
                {
                    var gridProps = ProHideout.Prop(grid, "Properties");
                    cells += ProHideout.AsInt(ProHideout.Prop(gridProps, "CellsH")) * ProHideout.AsInt(ProHideout.Prop(gridProps, "CellsV"));
                }

                if (width <= 0 || height <= 0)
                {
                    continue;
                }

                var folded = ProFoldTable.Folded(width, height, parent == Headphones ? 0 : cells);
                if (folded.Width >= width && folded.Height >= height)
                {
                    continue; // nothing to gain
                }

                ProCraft.Set(props, "Foldable", true);
                ProCraft.Set(props, "SizeReduceRight", width - folded.Width);
                if (parent == Backpack)
                {
                    backpacks++;
                }
                else if (parent == Vest)
                {
                    vests++;
                }
                else
                {
                    headphones++;
                }
            }

            new FoldedHeightPatch().Enable();
            ProLog.Info("TEST foldables: " + backpacks + " backpack(s), " + vests + " vest(s) and " + headphones + " headphone(s) can be folded (" + skipped + " already foldable or left out); " + ProFoldTable.HeightReduce.Count + " lose height when folded, also on the server.");
        }
        catch (Exception e)
        {
            Console.WriteLine("[FireWorx-PRO] Foldables failed: " + e.Message);
        }

        return Task.CompletedTask;
    }
}
