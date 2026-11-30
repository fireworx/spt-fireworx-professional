using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;

namespace Professional.Server;

/// <summary>
/// Every container of a map stands in it (author 2026-11-30): the server's random choice of a part of them is switched off (in memory; no file of the server is changed). Counts when a map's loot is
/// generated; loot that is already kept keeps what it has.
/// </summary>
[Injectable(TypePriority = 100004)]
public class ProAllContainers(SPTarkov.Server.Core.Models.Spt.Config.LocationConfig locationConfig) : IOnLoad
{
    private static SPTarkov.Server.Core.Models.Spt.Config.LocationConfig? _config;
    private static Dictionary<string, double>? _loose, _static; // the server's own values (other mods' included)
    private static int _loosePercent = 50, _staticPercent = 50;

    /// <summary>The settings Loose and Container Loot Percent of the client: the server's loot multipliers times this (in memory).</summary>
    internal static void SetAmounts(int loose, int containers)
    {
        try
        {
            _loosePercent = Math.Clamp(loose, 10, 200);
            _staticPercent = Math.Clamp(containers, 10, 200);
            if (_config == null || _loose == null || _static == null)
            {
                return;
            }

            foreach (var pair in _loose)
            {
                _config.LooseLootMultiplier[pair.Key] = pair.Value * _loosePercent / 100d;
            }

            foreach (var pair in _static)
            {
                _config.StaticLootMultiplier[pair.Key] = pair.Value * _staticPercent / 100d;
            }

            ProLog.Info("TEST loot amount: loose " + _loosePercent + " %, containers " + _staticPercent + " % of the server's own - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("loot amount", e);
        }
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            _config = locationConfig;
            _loose = new Dictionary<string, double>(locationConfig.LooseLootMultiplier);
            _static = new Dictionary<string, double>(locationConfig.StaticLootMultiplier);
            SetAmounts(_loosePercent, _staticPercent);
            locationConfig.ContainerRandomisationSettings.Enabled = false;
            ProLog.Info("TEST containers: all containers of a map stand in it - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("all containers", e);
        }

        return Task.CompletedTask;
    }
}