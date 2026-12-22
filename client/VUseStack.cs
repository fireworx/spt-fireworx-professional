using System;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;

namespace Professional;

/// <summary>
/// Stacks of uses (author 2026-12-11): food, drinks, meds and fuel merged onto one of the same kind keep all their uses, also above the maximum (120/40 shows x3). TAKE ONE OUT makes a new item of the
/// same kind with the full amount (40/40) next to it and takes that from the stack; what is less than a full one comes out as it is.
/// </summary>
public static partial class VStash
{
    private static Task<bool> TakeOneUse(Item stack) => TakeUses(stack, 1, null);

    /// <summary>A stack of uses gives one full one away (into a station slot): its uses go down by one full one. False when it is no stack of uses.</summary>
    internal static bool TakeOneFull(Item item, out float full)
    {
        full = 0f;
        if (!UsesOf(item, out var get, out var set, out var max) || max <= 0f || get() <= max + 0.001f)
        {
            return false;
        }

        set(get() - max);
        NoteUseStack(item);
        full = max;
        return true;
    }

    /// <summary>What TakeOneFull took goes back (the station did not take it).</summary>
    internal static void GiveBackFull(Item item, float amount)
    {
        if (UsesOf(item, out var get, out var set, out _))
        {
            set(get() + amount);
            NoteUseStack(item);
        }
    }

    /// <summary>How many full ones a stack of uses holds (the last may be part full): 0 when the item has no uses or is not above its maximum.</summary>
    internal static int FullOnes(Item item)
    {
        if (!UsesOf(item, out var get, out _, out var max) || max <= 0f || get() <= max + 0.001f)
        {
            return 0;
        }

        return UnityEngine.Mathf.CeilToInt(get() / max - 0.001f);
    }

    /// <summary>Takes this many full ones out of a stack of uses into a new item: at the given place (Shift + drag), else near the stack. It is a stack itself when more than one.</summary>
    private static async Task<bool> TakeUses(Item stack, int count, ItemAddress at)
    {
        if (_busy || !UsesOf(stack, out var get, out var set, out var max) || get() <= max + 0.001f)
        {
            return false;
        }

        var amount = Math.Min(count * max, get() - max); // something stays in the stack

        Item fresh;
        try
        {
            fresh = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), stack.TemplateId.ToString(), null);
        }
        catch (Exception e)
        {
            Plugin.LogError("Take one out: the new item: " + e.Message);
            return false;
        }

        if (fresh == null || !UsesOf(fresh, out _, out var freshSet, out _))
        {
            return false;
        }

        freshSet(amount);
        var to = at ?? PlaceNear(fresh, stack.CurrentAddress as GridItemAddress);
        if (to == null)
        {
            NotificationGate.Warn("There is no room for it.");
            return false;
        }

        var controller = ControllerFor(stack, to);
        if (!await ItemMove.Apply(ItemManipulator.Add(fresh, to, controller, false), controller, "Take one out"))
        {
            NotificationGate.Warn("It could not be taken out.");
            return false;
        }

        set(get() - amount);
        NoteUseStack(stack);
        SearchPace.Prime(fresh); // a new item in a raid is known to the player's search
        Plugin.Log("TEST use stack: " + count + " x " + stack.ShortName.Localized() + " (" + Math.Round(amount) + "/" + Math.Round(max) + ") taken out" + (at != null ? " where it was dropped" : "") + ", " + Math.Round(get()) + " left in the stack - ok.");
        await SyncStash();
        RedrawItems();
        return true;
    }

    /// <summary>A free place for a new item: where the stack lies, then the other grids of the window, then the carried gear.</summary>
    private static ItemAddress PlaceNear(Item item, GridItemAddress home)
    {
        var grids = new[] { home?.Grid }.Where(g => g != null).Concat(OtherGrids()).Concat(CarriedGrids());
        foreach (var grid in grids)
        {
            var spot = grid.FindFreeSpace(item);
            if (spot != null)
            {
                return grid.CreateItemAddress(spot);
            }
        }

        return null;
    }
}
