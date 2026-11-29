using System;
using System.Reflection;
using System.Threading.Tasks;
using EFT.InventoryLogic;
using EFT.InventoryLogic.Operations;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>
/// The search time of containers and bodies as a setting (author 2026-11-25, Immersion Settings "Search Time", 0 to 100 percent of the game's time, 100 = as the game does it, 0 = at
/// once). The game searches in two waits (<c>ActiveSearchContentOperation</c>): 2 seconds until a container that was not searched before opens, then every unknown item
/// takes 1 or 2 seconds divided by the speed from the skills until it shows. With the setting below 100 both waits are replaced by the same ones scaled by the percentage.
/// </summary>
internal class SearchOpenPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ActiveSearchContentOperation), nameof(ActiveSearchContentOperation.Open));

    [PatchPrefix]
    private static bool Prefix(ActiveSearchContentOperation __instance, ref Task __result)
    {
        var percent = Plugin.SearchTimePercent;
        if (percent >= 100)
        {
            return true;
        }

        __result = SearchTime.Open(__instance, percent);
        return false;
    }
}

internal class SearchContentPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ActiveSearchContentOperation), nameof(ActiveSearchContentOperation.SearchContent));

    [PatchPrefix]
    private static bool Prefix(ActiveSearchContentOperation __instance, ref Task __result)
    {
        var percent = Plugin.SearchTimePercent;
        if (percent >= 100)
        {
            return true;
        }

        __result = SearchTime.Content(__instance, percent);
        return false;
    }
}

internal static class SearchTime
{
    private static float _logged;

    private static async Task Wait(ActiveSearchContentOperation op, float seconds)
    {
        try
        {
            await Task.Delay((int)(Math.Max(0f, seconds) * 1000f), op._cancellationToken.Token);
        }
        catch (TaskCanceledException)
        {
            // the search was stopped: Terminated tells it to the callers
        }
    }

    internal static async Task Open(ActiveSearchContentOperation op, int percent)
    {
        if (!op._firstSearch)
        {
            return;
        }

        if (!op.Instant)
        {
            await Wait(op, 2f * percent / 100f);
            if (op.Terminated)
            {
                return;
            }
        }

        op.SearchItem();
        Log(percent);
    }

    internal static async Task Content(ActiveSearchContentOperation op, int percent)
    {
        if (!op._searchController.ContainsUnknownItems(op.Item))
        {
            return;
        }

        var carried = op.Item.Parent.GetOwner().RootItem is InventoryEquipment;
        var skills = op._profile.SkillsInfo;
        var speed = carried ? 1f + skills.AttentionLootSpeedValue + skills.SearchBuffSpeedValue : 1f + skills.AttentionLootSpeedValue;
        while (op.TryFindUnknownItem(out _))
        {
            await Wait(op, (op.Instant ? 0f : UnityEngine.Random.Range(1, 3) / speed) * percent / 100f);
            if (op.Terminated)
            {
                return;
            }

            if (!op.TryFindUnknownItem(out var unknown))
            {
                break;
            }

            op.DiscoverItem(unknown);
        }

        op._searchController.OnItemFullySearched();
        Log(percent);
    }

    private static void Log(int percent)
    {
        if (UnityEngine.Time.unscaledTime - _logged > 20f)
        {
            _logged = UnityEngine.Time.unscaledTime;
            Plugin.Log("TEST search time: " + percent + " % of the game's time (the waits of the search were scaled) - ok.");
        }
    }
}