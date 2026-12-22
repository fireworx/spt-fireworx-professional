using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Diz.LanguageExtensions;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.UI;
using Grid = EFT.InventoryLogic.Grid;

namespace Professional;

/// <summary>
/// Items lying in the world (author 2026-12-13): food, drinks and meds get USE under Take (eaten, drunk or used at once, no detour through the inventory screen), and Take of a stack first
/// fills the stacks of its kind that are carried ("not enough space" while the backpack had a stack of it with room). Every move is a move of the game (a network transaction of the player).
/// </summary>
public static partial class VStash
{
    private static bool _worldBusy;

    /// <summary>Called with the actions the game made for a loose item: Take is wrapped (stacks first), USE is added under it.</summary>
    internal static void WorldActions(Item item, Il2CppSystem.Collections.Generic.List<InteractionAction> actions)
    {
        var player = GamePlayerOwner.MyPlayer;
        if (item == null || actions == null || player == null || !Plugin.IsInRaid())
        {
            return;
        }

        var take = -1;
        for (var i = 0; i < actions.Count; i++)
        {
            if (actions[i] != null && string.Equals(actions[i].Name, "Take", StringComparison.OrdinalIgnoreCase))
            {
                take = i;
                break;
            }
        }

        if (take < 0)
        {
            return;
        }

        var original = actions[take].Action;
        if (Stacks(item))
        {
            Action stacked = () => TakeOntoStacks(item, original);
            actions[take].Action = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(stacked);
        }

        if (!Stacks(item) && UsesOf(item, out _, out _))
        {
            Action merged = () => TakeAndMerge(item, original);
            actions[take].Action = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(merged);
        }

        if (item is FoodDrink || item is Meds)
        {
            Action use = () => UseFromWorld(item);
            var entry = new InteractionAction { Name = "Use", Disabled = false, Action = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(use) };
            actions.Insert(take + 1, entry);
        }
    }

    /// <summary>The carried grids (backpack, rig, pockets) and the containers in them.</summary>
    private static List<Grid> WornGrids()
    {
        var grids = new List<Grid>();
        var equipment = GamePlayerOwner.MyPlayer?.InventoryController?.Inventory?.Equipment;
        foreach (var which in CarryOrder)
        {
            if (equipment?.GetSlot(which)?.ContainedItem is CompoundItem box && box.Grids != null)
            {
                grids.AddRange(box.Grids);
            }
        }

        return Deep(grids);
    }

    private static async Task<bool> RunWorld<T>(string what, OperationResult<T> trial) where T : IOperationResult
    {
        if (trial.Failed)
        {
            Plugin.Log("World item: " + what + " does not work: " + trial.Error);
            return false;
        }

        var controller = GamePlayerOwner.MyPlayer.InventoryController;
        var run = Il2.Await(controller.TryRunNetworkTransaction(trial));
        if (await Task.WhenAny(run, Task.Delay(10000)) != run || run.Result.Failed)
        {
            Plugin.Log("World item: " + what + " failed" + (run.IsCompleted ? ": " + run.Result.Error : " (no answer in 10 s)") + ".");
            return false;
        }

        return true;
    }

    /// <summary>Take of a stack: onto the carried stacks of its kind with room first, what is left the game takes as before.</summary>
    private static async void TakeOntoStacks(Item item, Il2CppSystem.Action original)
    {
        if (_worldBusy)
        {
            return;
        }

        _worldBusy = true;
        try
        {
            var controller = GamePlayerOwner.MyPlayer.InventoryController;
            var name = item.ShortName.Localized();
            var before = item.StackObjectsCount;
            for (var round = 0; round < 12 && item.CurrentAddress != null && item.StackObjectsCount > 0; round++)
            {
                var target = WornGrids().SelectMany(g => g.Items.ToList()).FirstOrDefault(t => !Il2.Same(t, item) && t.TemplateId == item.TemplateId && t.StackObjectsCount < t.StackMaxSize);
                if (target == null || !await RunWorld("stack " + name, ItemManipulator.TransferOrMerge(item, target, controller, true)))
                {
                    break;
                }
            }

            var left = item.CurrentAddress != null ? item.StackObjectsCount : 0;
            if (left < before)
            {
                Plugin.Log("TEST world take: " + name + ": " + (before - left) + " put onto the carried stacks of its kind, " + left + " left on the ground" + (left > 0 ? " (the game takes the rest)" : "") + " - ok.");
            }

            if (left > 0)
            {
                original?.Invoke();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("World take: " + e.Message);
            original?.Invoke();
        }
        finally
        {
            _worldBusy = false;
        }
    }

    /// <summary>Take of food, a drink, a med or fuel: the game takes it, then its uses go into the carried ones of its kind (author 2026-12-13).</summary>
    private static async void TakeAndMerge(Item item, Il2CppSystem.Action original)
    {
        original?.Invoke();
        try
        {
            var equipment = GamePlayerOwner.MyPlayer?.InventoryController?.Inventory?.Equipment;
            for (var waited = 0; waited < 4000; waited += 100)
            {
                await Task.Delay(100); // the game's take has its animation: the item arrives a moment later
                if (equipment != null && item.CurrentAddress != null && Il2.Same(item.GetRootItem(), equipment))
                {
                    break;
                }
            }

            if (equipment == null || item.CurrentAddress == null || !Il2.Same(item.GetRootItem(), equipment))
            {
                return; // not taken (no room, or something else came between)
            }

            var into = UsesIntoCarried(item, WornGrids());
            if (into > 0)
            {
                Plugin.Log("TEST world take merge: " + item.ShortName.Localized() + " went into " + into + " carried one(s) of its kind - ok.");
                await PushGear();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("World take merge: " + e.Message);
        }
    }

    /// <summary>USE on a loose food, drink or med: into the gear (a move of the game, needed for the hands and for the game's healing) and used at once, as much as fits for food.</summary>
    private static async void UseFromWorld(Item item)
    {
        if (_worldBusy)
        {
            return;
        }

        _worldBusy = true;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var controller = player.InventoryController;
            var name = item.ShortName.Localized();
            if (!HandsFree("using " + name))
            {
                return;
            }

            var picked = false;
            foreach (var grid in WornGrids())
            {
                var to = grid.FindLocationForItem(item);
                if (to != null && await RunWorld("take " + name + " to use it", ItemManipulator.Move(item, to, controller, true)))
                {
                    picked = true;
                    break;
                }
            }

            if (!picked)
            {
                NotificationGate.Warn("No room in your gear to use " + name + ".");
                return;
            }

            await Task.Delay(150);
            if (item is FoodDrink food)
            {
                var max = food.FoodDrinkComponent.MaxResource;
                var left = (int)Math.Round(food.FoodDrinkComponent.HpPercent);
                var units = ToMaxUnits(food, out _);
                if (units <= 0)
                {
                    units = left;
                }

                if (max <= 0 || units <= 0)
                {
                    NotificationGate.Warn("Nothing is left of it.");
                    return;
                }

                var amount = units / max;
                if (!UseInHands(food, null, amount))
                {
                    player.ActiveHealthController.ApplyItem(food, EBodyPart.Common, amount);
                }

                Plugin.Log("TEST world use: " + name + " taken from the ground and " + units + " of " + left + " eaten or drunk - ok.");
            }
            else if (item is Meds meds)
            {
                if (!UseInHands(meds, null, 1f))
                {
                    if (ItemUiContext.Instance != null)
                    {
                        ItemUiContext.Instance.UseItem(meds);
                    }
                    else
                    {
                        player.ActiveHealthController.ApplyItem(meds, EBodyPart.Common);
                    }
                }

                Plugin.Log("TEST world use: " + name + " taken from the ground and used - ok.");
            }

            await Task.Delay(900);
            await PushGear();
        }
        catch (Exception e)
        {
            Plugin.LogError("World use: " + e);
        }
        finally
        {
            _worldBusy = false;
        }
    }
}
