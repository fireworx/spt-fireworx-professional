using System.Reflection;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

/// <summary>
/// The weather of the next raid in the briefing (author 2026-12-03): the briefing asks the server for the weather, the server generates it with the game's own weather
/// controller and keeps it, and the raid then gets exactly this weather (the patch of <c>GenerateLocal</c> hands out the kept weather once). The last weather is saved
/// to weather.json in the data folder of the mod.
/// </summary>
public static class ProWeather
{
    internal static object? Pending;
    internal static string Last = "";

    private static double Num(object? source, string name)
    {
        var value = source?.GetType().GetProperty(name)?.GetValue(source);
        return value == null ? 0 : Convert.ToDouble(value, System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Generates the weather of the next raid, keeps it for the raid and describes it in one line.</summary>
    public static string Describe(MongoId sessionId, IServiceProvider services)
    {
        Pending = null;
        var controller = services.GetService(typeof(WeatherController));
        var data = controller?.GetType().GetMethod("GenerateLocal")?.Invoke(controller, [sessionId]);
        var list = data?.GetType().GetProperty("Weather")?.GetValue(data) as System.Collections.IEnumerable;
        var weather = list?.Cast<object>().FirstOrDefault();
        if (data == null || weather == null)
        {
            return "";
        }

        Pending = data;
        var cloud = Num(weather, "Cloud");
        var fog = Num(weather, "Fog");
        var rainKind = Num(weather, "Rain");
        var rain = Num(weather, "RainIntensity");
        var wind = Num(weather, "WindSpeed");
        var temperature = Num(weather, "Temperature");
        var parts = new List<string>
        {
            Math.Round(temperature) + " °C",
            cloud < -0.4 ? "clear sky" : cloud < 0.4 ? "partly cloudy" : "overcast",
        };
        if (rainKind >= 2 || rain > 0.05)
        {
            parts.Add(rain > 0.6 ? "heavy rain" : rain > 0.25 ? "rain" : "light rain");
        }

        if (fog > 0.05)
        {
            parts.Add("heavy fog");
        }
        else if (fog > 0.01)
        {
            parts.Add("light fog");
        }

        parts.Add(wind >= 3 ? "strong wind" : wind >= 2 ? "windy" : wind >= 1 ? "light wind" : "calm");
        Last = string.Join(", ", parts);
        try
        {
            File.WriteAllText(System.IO.Path.Combine(ProLog.Folder, "weather.json"), "{\"Weather\":\"" + Last + "\",\"Cloud\":" + cloud.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ",\"Fog\":" + fog.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"Rain\":" + rain.ToString(System.Globalization.CultureInfo.InvariantCulture)
                + ",\"Wind\":" + wind.ToString(System.Globalization.CultureInfo.InvariantCulture) + ",\"Temperature\":" + temperature.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}");
        }
        catch (Exception e)
        {
            ProLog.Error("weather save", e);
        }

        ProLog.Info("TEST weather: " + Last + " (kept for the raid) - ok.");
        return Last;
    }
}

public sealed class WeatherKeepPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(WeatherController), "GenerateLocal");

    [PatchPrefix]
    public static bool Prefix(ref object __result)
    {
        if (ProWeather.Pending is { } kept)
        {
            __result = kept;
            ProWeather.Pending = null;
            ProLog.Info("TEST weather: the raid got the weather of the briefing - ok.");
            return false;
        }

        return true;
    }
}

[Injectable(TypePriority = 100004)]
public class ProWeatherStart : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            new WeatherKeepPatch().Enable();
        }
        catch (Exception e)
        {
            ProLog.Error("weather patch", e);
        }

        return Task.CompletedTask;
    }
}
