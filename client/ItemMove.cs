using System;
using System.Threading;
using System.Threading.Tasks;
using Diz.LanguageExtensions;
using EFT.InventoryLogic;

namespace Professional;

/// <summary>
/// The one way PRO applies an item operation (discard, split, add, move) to a controller. Before, every place built the
/// operation, raised the events and logged on its own, each a little different. Here: failure is logged the same way, the
/// events come in the same order, and two operations never run into each other across the await.
/// </summary>
internal static class ItemMove
{
    private static readonly SemaphoreSlim Gate = new SemaphoreSlim(1, 1);

    /// <summary>Applies an operation that was built with simulate = false. False and a log line when it failed.</summary>
    internal static async Task<bool> Apply<T>(OperationResult<T> result, ItemController controller, string what) where T : IOperationResult
    {
        if (controller == null)
        {
            Plugin.LogError(what + ": no controller.");
            return false;
        }

        if (result.Failed)
        {
            Plugin.LogError(what + " failed: " + result.Error);
            return false;
        }

        await Gate.WaitAsync();
        try
        {
            result.Value.RaiseEvents(controller, CommandStatus.Begin);
            result.Value.RaiseEvents(controller, CommandStatus.Succeed);
            StashScreen.Touch();
            await Task.Yield();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError(what + ": the events failed: " + e.Message);
            return false;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>Like <see cref="Apply{T}"/> for the menu patches that cannot await: same log, same event order, returns at once.</summary>
    internal static bool ApplyNow<T>(OperationResult<T> result, ItemController controller, string what, out string error) where T : IOperationResult
    {
        error = null;
        if (controller == null)
        {
            error = "no controller";
            Plugin.LogError(what + ": no controller.");
            return false;
        }

        if (result.Failed)
        {
            error = result.Error.ToString();
            Plugin.LogError(what + " failed: " + error);
            return false;
        }

        try
        {
            result.Value.RaiseEvents(controller, CommandStatus.Begin);
            result.Value.RaiseEvents(controller, CommandStatus.Succeed);
            StashScreen.Touch();
            return true;
        }
        catch (Exception e)
        {
            error = e.Message;
            Plugin.LogError(what + ": the events failed: " + e.Message);
            return false;
        }
    }

    /// <summary>Throws an item on the ground and waits until <paramref name="gone"/> says it has left; once more when the game was busy.</summary>
    internal static async Task<bool> Throw(InventoryController controller, Item item, Func<bool> gone, int waitMs = 800)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            controller.TryThrowItem(item);
            for (var waited = 0; waited < waitMs; waited += 50)
            {
                await Task.Delay(50); // looks every 50 ms: the window does not wait the whole time when the item is gone at once
                if (gone())
                {
                    return true;
                }
            }
        }

        return false;
    }

    /// <summary>The operation was built with simulate = true: would it work? (nothing is changed)</summary>
    internal static bool Works<T>(OperationResult<T> trial) where T : IOperationResult => trial.Succeeded;

    /// <summary>Takes a whole root item out of the stash (what a delivery or an unpacked container needs).</summary>
    internal static Task<bool> Discard(Item item, ItemController controller, string where)
    {
        if (controller == null || item == null)
        {
            return Task.FromResult(false);
        }

        return Apply(ItemManipulator.Discard(item, controller, false), controller, where + ": taking " + item.TemplateId + " out");
    }
}
