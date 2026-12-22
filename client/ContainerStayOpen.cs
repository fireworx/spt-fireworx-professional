using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using EFT.Interactive;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// An opened container stays open (author 2026-12-13: "metal cabinets open their drawers and then you have to close them; the animation may play, but on close it should open directly instead of closing first,
/// so it stays open"): the game offers only "Close" on a container whose door or drawers are open; it becomes "Search", so the key opens the loot again and the drawers stay open. The actions of a container and a
/// body are written to the log once per object, to see the steps the game offers.
/// </summary>
internal class ContainerStayOpenPatch : ModulePatch
{
    private static readonly HashSet<string> Told = new HashSet<string>();

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InteractionContextHelper), "GetAvailableActions", new[] { typeof(GamePlayerOwner), typeof(IInteractive) });

    [PatchPostfix]
    private static void Postfix(GamePlayerOwner __0, IInteractive __1, AvailableInteractionState __result)
    {
        try
        {
            var actions = __result?.Actions;
            var obj = __1 as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase;
            if (actions == null || obj == null)
            {
                return;
            }

            var container = obj.TryCast<LootableContainer>();
            if (container == null)
            {
                var corpse = obj.TryCast<Corpse>();
                if (corpse != null)
                {
                    Tell("body " + corpse.name, corpse.ItemId ?? corpse.name, actions, "");
                }

                return;
            }

            var state = container.DoorState;
            Tell("container " + container.name, container.Id ?? container.name, actions, " (" + state + ")");
            var owner = __0;
            var player = owner?.Player;
            if (state != EDoorState.Open || player == null || owner == null)
            {
                return;
            }

            // the game offers only "Close" on an open container; it becomes "Search", which runs the game's own opening of the loot (as DrakiaXYZ SearchOpenContainers, MIT, did it for 4.x)
            InteractionAction close = null;
            for (var i = 0; i < actions.Count; i++)
            {
                if (actions[i] != null && (actions[i].Name ?? "").IndexOf("close", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    close = actions[i];
                    break;
                }
            }

            var target = container;
            var distance = UnityEngine.Vector3.Distance(player.Transform.position, container.transform.position);
            var search = close ?? new InteractionAction();
            search.Name = "Search";
            search.Disabled = false;
            search.Action = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => Search(owner, target, distance)));
            if (close == null)
            {
                actions.Insert(0, search);
            }

            __result.SelectedAction = search;
            if (Told.Add(container.Id + "search"))
            {
                Plugin.Log("TEST container stays open: " + container.name + " (id " + container.Id + ") is open, " + (close != null ? "Close became Search" : "Search added") + ", the key opens the loot - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Container stays open: " + e.Message);
        }
    }

    /// <summary>The game's opening of a container without moving its door: the interaction Open, then the callback that shows the loot.</summary>
    private static void Search(GamePlayerOwner owner, LootableContainer container, float distance)
    {
        try
        {
            var player = owner.Player;
            player.ExecuteInteraction(container, new InteractionResult(EInteractionType.Open));
            player.SetCallbackForInteraction(Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action<Il2CppSystem.Action>>(new Action<Il2CppSystem.Action>(callback => InteractionContextHelper.OnContainerOpen(owner, callback, container, distance))));
            player.TryInteractionCallback(container);
            Plugin.Log("TEST container stays open: " + container.name + " searched again, the drawers stay open - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Container stays open: " + e.Message);
        }
    }

    private static void Tell(string what, string id, Il2CppSystem.Collections.Generic.List<InteractionAction> actions, string extra)
    {
        if (Told.Count > 400 || !Told.Add(id + "#" + actions.Count))
        {
            return;
        }

        var names = new List<string>();
        for (var i = 0; i < actions.Count; i++)
        {
            names.Add(actions[i]?.Name ?? "?");
        }

        Plugin.Log("TEST interaction steps: " + what + extra + " offers " + string.Join(", ", names) + ".");
    }
}
