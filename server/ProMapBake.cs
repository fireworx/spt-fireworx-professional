using System.Reflection;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Services.InRaid;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class MapBakeRequest : IRequestData
{
    /// <summary>The location ids of the map (bigmap; factory4_day and factory4_night), empty to end the bake raid.</summary>
    public List<string> Maps { get; set; } = [];
}

public sealed class MapBakeResponse : ProResponse
{
}

/// <summary>
/// The raid of the map bake (client MapBake, author 2026-12-14): nothing kept is loaded into it and nothing of it is kept (loot, doors, cars, bodies, bots), and every loot container
/// of the map stands (the random choice of containers is off for it), so the pictures show the map with all its containers.
/// </summary>
public static class ProMapBake
{
    private static readonly Dictionary<string, HashSet<string>> Raids = new();
    private static readonly HashSet<string> Started = new();

    /// <summary>A raid begins (before its loot): the bake mark holds for one raid only, a second raid after it (the client never said it was over) is a normal raid again.</summary>
    public static void Begin(MongoId sessionId, string? map)
    {
        var id = sessionId.ToString();
        if (!Raids.ContainsKey(id))
        {
            return;
        }

        if (Started.Contains(id))
        {
            Raids.Remove(id);
            Started.Remove(id);
            ProLog.Info("TEST map bake: a new raid after the bake raid, the bake mark is gone.");
            return;
        }

        if (Is(sessionId, map))
        {
            Started.Add(id);
        }
    }

    public static MapBakeResponse Set(MongoId sessionId, MapBakeRequest request)
    {
        var maps = (request.Maps ?? []).Where(m => !string.IsNullOrWhiteSpace(m)).Select(m => m.ToLowerInvariant()).ToHashSet();
        if (maps.Count == 0)
        {
            Raids.Remove(sessionId.ToString());
            Started.Remove(sessionId.ToString());
            ProLog.Info("TEST map bake: the bake raid is over, persistence works again.");
        }
        else
        {
            Raids[sessionId.ToString()] = maps;
            Started.Remove(sessionId.ToString());
            ProLog.Info("TEST map bake: the next raid on " + string.Join("/", maps) + " is a bake raid: no persistence, all loot containers.");
        }

        return new MapBakeResponse { Ok = true };
    }

    /// <summary>Is this raid (session, location id) the bake raid?</summary>
    public static bool Is(MongoId sessionId, string? map) =>
        map != null && Raids.TryGetValue(sessionId.ToString(), out var maps) && maps.Contains(map.ToLowerInvariant());

    /// <summary>Is any bake raid on this location id (the loot generator does not know the session)?</summary>
    public static bool Any(string? map) => map != null && Raids.Values.Any(m => m.Contains(map.ToLowerInvariant()));

    /// <summary>The session in a bake raid, for the save routes that only know the map name of the client.</summary>
    public static bool Active(MongoId sessionId) => Raids.ContainsKey(sessionId.ToString());
}

/// <summary>The bake raid has every loot container: the random choice of containers is off for its map.</summary>
public sealed class MapBakeContainersPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLootGenerator), "LocationRandomisationEnabled");

    [PatchPrefix]
    public static bool Prefix(string locationId, ref bool __result)
    {
        if (!ProMapBake.Any(locationId))
        {
            return true;
        }

        __result = false;
        ProLog.Info("TEST map bake: " + locationId + " gets all its loot containers (no random choice).");
        return false;
    }
}

/// <summary>The bake raid has no loose loot (the pictures show the map, not what lies on it).</summary>
public sealed class MapBakeLoosePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLootGenerator), "GenerateDynamicLoot");

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    public static bool Prefix(string locationName, ref List<SpawnpointTemplate> __result)
    {
        if (!ProMapBake.Any(locationName))
        {
            return true;
        }

        __result = [];
        ProLog.Info("TEST map bake: " + locationName + " gets no loose loot.");
        return false;
    }
}

/// <summary>The bake raid has every exit with its vehicle (the V-Ex car, the helicopter) and no boss or bot waves.</summary>
public sealed class MapBakeExitsPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), "GenerateLocationAndLoot");

    [PatchPostfix]
    [HarmonyPriority(Priority.Last)]
    public static void Postfix(MongoId sessionId, string name, LocationBase __result)
    {
        if (__result == null || !ProMapBake.Is(sessionId, name))
        {
            return;
        }

        try
        {
            var exits = 0;
            foreach (var exit in (__result.Exits ?? []).Concat(__result.SecretExits ?? []))
            {
                exit.Chance = 100;
                exit.ChancePVE = 100;
                exits++;
            }

            __result.BossLocationSpawn = [];
            __result.Waves = [];
            ProLog.Info("TEST map bake: " + name + " has all " + exits + " exits (V-Ex car, helicopter) and no boss or bot waves.");
        }
        catch (Exception e)
        {
            ProLog.Error("map bake exits", e);
        }
    }
}

[Injectable(TypePriority = 100000)]
public class ProMapBakeStart : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            new MapBakeContainersPatch().Enable();
            new MapBakeLoosePatch().Enable();
            new MapBakeExitsPatch().Enable();
        }
        catch (Exception e)
        {
            ProLog.Error("map bake start", e);
        }

        return Task.CompletedTask;
    }
}
