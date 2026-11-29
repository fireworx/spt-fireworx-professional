using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Config;

namespace Professional.Server;

/// <summary>
/// Health, hunger and thirst go with the player from raid to raid: the server saves energy and hydration after a raid anyway, and with
/// the health setting "save.health" on it saves the body part health too (it would otherwise be full again at the next raid).
/// </summary>
[Injectable(TypePriority = 100002)]
public class ProVitals(IServiceProvider services) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var config = services.GetService(typeof(HealthConfig)) as HealthConfig;
            if (config?.Save != null)
            {
                config.Save.Health = true;
                ProLog.Info("Vitals: the body part health is saved after a raid (hunger and thirst are saved by the server).");
            }
            else
            {
                ProLog.Info("Vitals: the health config could not be injected (HealthConfig), the body part health is not saved.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("vitals", e);
        }

        return Task.CompletedTask;
    }
}
