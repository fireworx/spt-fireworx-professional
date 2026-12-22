using System;
using System.Reflection;
using EFT;
using Newtonsoft.Json;
using SPTushonka.Reflection.Patching;

namespace Professional.Core.Patches;

/// <summary>
/// The kills for the black board count live (author 2026-11-27): when the player kills someone, the role and the side of the victim go to the server at once, which counts them for the active kill
/// quests and pays a quest that is done by message.
/// </summary>
internal sealed class BoardKillPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(Player).GetMethod("OnBeenKilledByAggressor", BindingFlags.Instance | BindingFlags.Public);
    }

    [PatchPostfix]
    private static void Postfix(Player __instance, IPlayer aggressor)
    {
        try
        {
            if (aggressor == null || __instance == null || __instance.IsYourPlayer || aggressor.ProfileId != GamePlayerOwner.MyPlayer?.ProfileId)
            {
                return;
            }

            var info = __instance.Profile?.Info;
            var body = JsonConvert.SerializeObject(new { Role = info?.Settings?.Role.ToString() ?? "", Side = info?.Side.ToString() ?? "" });
            _ = SPTushonka.Common.Http.RequestHandler.PostJsonAsync("/pro/board/kill", body);
            Plugin.Log("Board: kill reported (" + info?.Side + ", " + info?.Settings?.Role + ").");
        }
        catch (Exception e)
        {
            Plugin.LogError("Board kill report failed: " + e.Message);
        }
    }
}
