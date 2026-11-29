using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Professional.Shared.Definitions;
using Professional.Shared.Enums;
using Professional.Shared.Models;

namespace Professional.Core.Services;

public static class CommunicationService
{
    public static void RefreshExfilStateBlocking()
    {
        try
        {
            var resp = Networking.ApiClient.SyncExfilDataBlocking(new GetExfilDataRequest
            {
                Version = ProCore.State.CustomExfilsCacheVersion,
            });

            ApplyExfilState(resp, applyToRaid: false);
        }
        catch (Exception ex)
        {
            ProCore.LogError($"Failed to synchronously sync PRO state: {ex}");
        }
    }

    public static async Task RefreshExfilState()
    {
        try
        {
            var resp = await Networking.ApiClient.SyncExfilData(new GetExfilDataRequest
            {
                Version = ProCore.State.CustomExfilsCacheVersion,
            });

            ApplyExfilState(resp, applyToRaid: true);
        }
        catch (Exception ex)
        {
            ProCore.LogError($"Failed to sync PRO state: {ex}");
        }
        finally
        {
            ProCore.State.IsRefreshing = false;
        }
    }

    private static void ApplyExfilState(SyncExfilResponse resp, bool applyToRaid)
    {
        if (resp == null)
        {
            return;
        }

        //ProCore.Log($"RefreshExfilState: version={resp.Version}");
        ProCore.State.CustomExfilsCacheVersion = resp.Version;

        if (resp.CustomExfils != null)
        {
            //ProCore.Log($"RefreshExfilState: updating exfils");
            ProCore.State.CustomExfils = WithMapKeysCaseInsensitive(resp.CustomExfils);

            if (applyToRaid)
            {
                RaidService.UpdateCurrentRaidExfils();
            }
        }
    }

    public static async Task RefreshProfiState()
    {
        try
        {
            var request = BuildSyncStateRequest();
            var resp = await Networking.ApiClient.SyncProfiState(request);
            _lastSentInRaid = request.InRaid;
            ApplyProfiState(resp);
        }
        catch (Exception ex)
        {
            ProCore.LogError($"Failed to sync PRO state: {ex}");
        }
        finally
        {
            ProCore.State.IsRefreshing = false;
        }
    }

    public static void RefreshProfiStateBlocking()
    {
        try
        {
            var request = BuildSyncStateRequest();
            var resp = Networking.ApiClient.SyncProfiStateBlocking(request);
            _lastSentInRaid = request.InRaid;
            ApplyProfiState(resp);
        }
        catch (Exception ex)
        {
            ProCore.LogError($"Failed to synchronously sync PRO state: {ex}");
        }
    }

    private static void ApplyProfiState(SyncStateResponse resp)
    {
        if (resp == null)
        {
            return;
        }

        // foreach (var raid in ProCore.State.CustomExfils)
        // {
        //     ProCore.Log($" === {raid.Key} ===");
        //     foreach (var map in raid.Value)
        //     {
        //         foreach (var exfil in map.Value)
        //         {
        //             var kind = exfil.IsTransit ? "Transit" : "Extract";
        //             var desc = exfil.IsTransit
        //                 ? $"{map.Key} To {exfil.DestinationLocation}"
        //                 : $" {exfil.DisplayName}";
        //             ProCore.Log($" => [{kind}] {exfil.Identifier} :: {desc}");
        //         }
        //     }
        // }

        if (resp.CustomExfils != null)
        {
            ProCore.State.CustomExfils = WithMapKeysCaseInsensitive(resp.CustomExfils);
        }

        if (resp.QuestExfils != null)
        {
            ProCore.State.QuestExfils =
                new Dictionary<string, List<string>>(resp.QuestExfils, StringComparer.OrdinalIgnoreCase);
        }

        if (resp.RaidFirItems != null)
        {
            ProCore.State.RaidFirItems = resp.RaidFirItems;
        }

        if (!ProCore.IsHeadless())
        {
            ProCore.State.CurrentMap = resp.CurrentMap;
            ProCore.State.LastRefreshUtc = DateTime.UtcNow;
            ProCore.State.NewCharacter = resp.NewCharacter;
        }
    }

    private static bool? _lastSentInRaid;

    public static bool HasUnsentInRaidStatus()
    {
        return _lastSentInRaid != RaidService.IsInRaid();
    }

    private static SyncStateRequest BuildSyncStateRequest()
    {
        return new SyncStateRequest
        {
            InRaid = RaidService.IsInRaid(),
        };
    }

    private static Dictionary<RaidLocation, Dictionary<string, List<CustomExfil>>> WithMapKeysCaseInsensitive(
        Dictionary<RaidLocation, Dictionary<string, List<CustomExfil>>> source)
    {
        var result = new Dictionary<RaidLocation, Dictionary<string, List<CustomExfil>>>(source.Count);
        foreach (var raid in source)
        {
            result[raid.Key] = raid.Value == null
                ? new Dictionary<string, List<CustomExfil>>(StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, List<CustomExfil>>(raid.Value, StringComparer.OrdinalIgnoreCase);
        }

        return result;
    }
}