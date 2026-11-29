using System.Collections;
using System.Reflection;
using System.Text.Json.Serialization;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class BotCapRequest : IRequestData
{
    /// <summary>The setting Auto Bot Cap of the client.</summary>
    public bool On { get; set; }
    /// <summary>The bot cap of each map (location id in lower case).</summary>
    public Dictionary<string, int>? Caps { get; set; }
}

public sealed class BotCapResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Auto Bot Cap, the server side (author 2026-11-29): half of the cap of a map are starting scavs, the rest starting PMCs. The values ABPS holds in memory are overwritten and ABPS is told
/// its settings changed (as its web page does when saving), so it builds the spawns anew; its settings file is not touched. With the setting off the values it had are put back.
/// </summary>
public static class ProBotCap
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, (int PmcMin, int PmcMax, int Scavs)> Original = new();
    private static string _last = "";

    public static BotCapResponse Apply(BotCapRequest request)
    {
        var response = new BotCapResponse();
        try
        {
            lock (Gate)
            {
                var caps = request.On ? request.Caps ?? new Dictionary<string, int>() : new Dictionary<string, int>();
                var signature = request.On + ";" + string.Join(",", caps.OrderBy(c => c.Key).Select(c => c.Key + "=" + c.Value));
                if (signature == _last || (!request.On && Original.Count == 0))
                {
                    response.Ok = true;
                    return response;
                }

                var type = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("BotPlacementSystemServer.Globals.ModConfig")).FirstOrDefault(t => t != null);
                var config = type?.GetProperty("Config", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
                var pmcLimits = Child(Child(Child(config, "pmcConfig"), "startingPMCs"), "mapLimits");
                var scavSpawns = Child(Child(Child(config, "scavConfig"), "startingScavs"), "maxBotSpawns");
                if (type == null || pmcLimits == null || scavSpawns == null)
                {
                    response.Error = "The settings of ABPS were not found.";
                    ProLog.Info("Bot cap: " + response.Error);
                    return response;
                }

                var lines = new List<string>();
                // the map lists of ABPS also have an access by map name (this[string]): not a property of a map
                foreach (var property in pmcLimits.GetType().GetProperties().Where(p => p.GetIndexParameters().Length == 0))
                {
                    var map = property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name;
                    var minMax = property.GetValue(pmcLimits);
                    var scav = map == null ? null : ByName(scavSpawns, map);
                    if (map == null || minMax == null || scav == null)
                    {
                        continue;
                    }

                    var min = minMax.GetType().GetProperty("Min")!;
                    var max = minMax.GetType().GetProperty("Max")!;
                    if (!Original.TryGetValue(map, out var was))
                    {
                        was = ((int)min.GetValue(minMax)!, (int)max.GetValue(minMax)!, (int)scav.GetValue(scavSpawns)!);
                        Original[map] = was;
                    }

                    var target = was;
                    // a map without starting PMCs or scavs (Labs, the Labyrinth) keeps that
                    if (caps.TryGetValue(map, out var cap) && cap > 0)
                    {
                        var scavs = cap / 2;
                        var pmcs = cap - scavs;
                        target = (was.PmcMax > 0 ? pmcs : was.PmcMin, was.PmcMax > 0 ? pmcs : was.PmcMax, was.Scavs > 0 ? scavs : 0);
                        lines.Add(map + " " + target.Scavs + " scavs / " + target.PmcMax + " pmcs");
                    }

                    min.SetValue(minMax, target.PmcMin);
                    max.SetValue(minMax, target.PmcMax);
                    property.SetValue(pmcLimits, minMax);
                    scav.SetValue(scavSpawns, target.Scavs);
                }

                // ABPS builds its spawns anew when told that the settings changed
                (type.GetField("ConfigChanged", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as Delegate)?.DynamicInvoke();
                _last = signature;
                ProLog.Info("TEST bot cap: " + (request.On ? "starting bots set: " + string.Join(", ", lines) : "the values of ABPS are back") + " - ok.");
                response.Ok = true;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("bot cap", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    private static PropertyInfo? ByName(object owner, string? json) =>
        owner.GetType().GetProperties().FirstOrDefault(p => p.GetIndexParameters().Length == 0 && p.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name == json);

    private static object? Child(object? owner, string json) => owner == null ? null : ByName(owner, json)?.GetValue(owner);
}
