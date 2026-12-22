using System;
using System.Linq;
using System.Reflection;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using Professional.Shared.Definitions;

namespace Professional.Core.Patches;

/// <summary>
/// A way that needs items (set in the transit editor, author 2026-11-26): before the interaction of a transit point the player must carry each item the way asks for (<c>HasItem</c> of its requirements);
/// else a warning names the items and the interaction does not start. The costs and empty slots of the first version are not used (notes/fallback/TransitInteractionPatch.cs.txt).
/// </summary>
internal class TransitNeedsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ClientTransitController), nameof(ClientTransitController.ShowInteraction));
    }

    /// <summary>The names of the items this transit point still needs and the player does not carry (empty: nothing is missing or the point needs nothing).</summary>
    internal static System.Collections.Generic.List<string> Missing(int pointId, Player player)
    {
        try
        {
            if (player == null || !CustomExfilPlacementPatch.CustomTransitDefinitions.TryGetValue(pointId, out var definition) || definition.Requirements == null)
            {
                return new System.Collections.Generic.List<string>();
            }

            return definition.Requirements
                .Where(r => r.Type == CustomExfilRequirementType.HasItem && !string.IsNullOrEmpty(r.Id))
                .Where(r => player.InventoryController.Inventory.GetPlayerItems(EPlayerItems.Equipment).Count(x => x.TemplateId == r.Id) < Math.Max(1, r.Count))
                .Select(r => FastTravel.ItemName(r.Id))
                .ToList();
        }
        catch (Exception e)
        {
            Plugin.Trace("Transit needs: " + e.Message);
            return new System.Collections.Generic.List<string>();
        }
    }

    [PatchPrefix]
    private static bool Prefix(int pointId, Player player)
    {
        var missing = Missing(pointId, player);
        if (missing.Count == 0)
        {
            return true;
        }

        NotificationManager.DisplayWarningNotification("This way needs: " + string.Join(", ", missing));
        return false;
    }
}