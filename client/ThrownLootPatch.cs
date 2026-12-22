using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>What the player throws on the ground has been seen: its loot marker is white, not yellow (author 2026-11-30). The rolling loot also keeps hold of it.</summary>
internal class ThrownLootPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GameWorld), nameof(GameWorld.ThrowItem),
        new[] { typeof(Item), typeof(IPlayer), typeof(Vector3), typeof(Quaternion), typeof(Vector3), typeof(Vector3), typeof(bool), typeof(bool), typeof(float) });

    [PatchPostfix]
    private static void Postfix(Item item, IPlayer player, LootItem __result)
    {
        try
        {
            var me = Singleton<GameWorld>.Instance?.MainPlayer;
            if (item == null || me == null || player == null || player.ProfileId != me.ProfileId)
            {
                return;
            }

            SeenStore.Add("item:" + item.Id);
            // lost by dying: stays (setting); thrown away by hand later: it is an ordinary thing again
            if (DeathRevive.Dropping.Remove(item.Id) && Plugin.DeathGearStays)
            {
                SeenStore.Add("keep:" + item.Id);
            }
            else
            {
                SeenStore.Forget("keep:" + item.Id);
            }

            if (__result != null)
            {
                RollingLoot.NoteThrown(__result);
            }

            Plugin.Log("TEST loot markers: thrown " + item.ShortName.Localized() + " counts as seen - ok.");
        }
        catch (System.Exception e)
        {
            Plugin.LogError("Loot markers: thrown item: " + e.Message);
        }
    }
}