using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using HarmonyLib;
using JsonType;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// Skips the screen between holding the key in a transit zone and the start of the transit (author 2026-11-26: the screen where things can be sent to the hideout; its Back button starts the
/// transit); fixed, no setting. The game opens it in <c>ClientTransitController.OpenTransferItemsScreen</c> and, when it closes, calls <c>Player.TransitInteraction</c>; this does the second at once.
/// A transit point that has two or more transits (several transit points at the same place, made with the debug mode of the world map) asks first where to go: a menu with the maps (author 2026-11-26).
/// </summary>
internal sealed class SkipTransitTransferScreenPatch : ModulePatch
{
    private static FieldInfo _parameters, _id, _location;
    private const float SamePlace = 6f;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ClientTransitController), nameof(ClientTransitController.OpenTransferItemsScreen));
    }

    [PatchPrefix]
    private static bool Prefix(ClientTransitController __instance, Player player, int pointId, string keyId, EDateTime time)
    {
        if (player == null)
        {
            return true;
        }

        try
        {
            var choices = Choices(pointId);
            if (choices.Count >= 2)
            {
                Plugin.Log("Transit: the point " + pointId + " has " + choices.Count + " transits (" + string.Join(", ", choices.Select(c => c.Dest)) + "): the menu asks where to go.");
                Ask(__instance, player, keyId, time, choices);
                return false;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Transit choice failed: " + e.Message);
        }

        Plugin.Log("Transit: the screen to send things to the hideout is skipped, the transit starts (point " + pointId + ").");
        player.TransitInteraction(__instance, pointId, keyId, time);
        return false;
    }

    private static object ParametersOf(EFT.Interactive.TransitPoint point)
    {
        _parameters = _parameters ?? typeof(EFT.Interactive.TransitPoint).GetField("parameters", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        return _parameters?.GetValue(point);
    }

    /// <summary>The transit points at the place of the point the player used (within a few metres): one choice for each different map they lead to.</summary>
    private static List<(int Id, string Dest)> Choices(int pointId)
    {
        var result = new List<(int, string)>();
        var points = UnityEngine.Object.FindObjectsOfType<EFT.Interactive.TransitPoint>();
        EFT.Interactive.TransitPoint start = null;
        foreach (var p in points)
        {
            var parameters = ParametersOf(p);
            _id = _id ?? parameters?.GetType().GetField("id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_id?.GetValue(parameters) is int id && id == pointId)
            {
                start = p;
                break;
            }
        }

        if (start == null)
        {
            return result;
        }

        foreach (var p in points)
        {
            if (Vector3.Distance(p.transform.position, start.transform.position) > SamePlace)
            {
                continue;
            }

            var parameters = ParametersOf(p);
            _location = _location ?? parameters?.GetType().GetField("location", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (_id?.GetValue(parameters) is int id && _location?.GetValue(parameters) is string location)
            {
                var dest = FastTravel.Key(location);
                if (!string.IsNullOrEmpty(dest) && !result.Any(r => r.Item2 == dest))
                {
                    result.Add((id, dest));
                }
            }
        }

        return result;
    }

    private static void Ask(ClientTransitController controller, Player player, string keyId, EDateTime time, List<(int Id, string Dest)> choices)
    {
        var group = new MessagesPanel.Group { Key = "transit", Name = "Where to?" };
        foreach (var (id, dest) in choices.OrderBy(c => FastTravel.MapName(c.Dest)))
        {
            var pointId = id;
            var missing = Professional.Core.Patches.TransitNeedsPatch.Missing(pointId, player);
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = "To " + FastTravel.MapName(dest) + (missing.Count > 0 ? "   (needs: " + string.Join(", ", missing) + ")" : ""),
                Verb = "GO",
                NoBulk = true,
                Good = missing.Count == 0,
                // a way whose need is not met is shown but cannot be taken (the same check as at the interaction of its point)
                Act = missing.Count > 0 ? (System.Func<Task<bool>>)null : () =>
                {
                    MessagesPanel.Close();
                    Plugin.Log("Transit: chosen " + dest + " (point " + pointId + ").");
                    player.TransitInteraction(controller, pointId, keyId, time);
                    return Task.FromResult(false);
                },
            });
        }

        MessagesPanel.Open("TRANSIT", "TRANSIT", "GO", new List<MessagesPanel.Group> { group }, null, false);
    }
}