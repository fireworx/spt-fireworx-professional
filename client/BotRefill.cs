using System;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace Professional;

/// <summary>
/// Keep The Raid Full (author 2026-12-05): while fewer bots are alive than the cap that counts now (our cap, the day and night cycle included), a new one comes every so often, in a zone away from the player. Scavs and PMCs.
/// </summary>
internal static class BotRefill
{
    private const float Every = 45f, Away = 120f;
    private static float _next;
    private static GameWorld _world;
    private static bool _busy;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 5f;
        var world = Singleton<GameWorld>.Instance;
        if (!Plugin.KeepRaidFull || _busy || world == null || !Plugin.IsInRaid())
        {
            return;
        }

        if (!ReferenceEquals(world, _world))
        {
            _world = world;
            _next = Time.unscaledTime + 120f; // the waves of the start come first
            return;
        }

        try
        {
            var spawner = (Singleton<IBotGame>.Instance)?.BotsController?.BotSpawner;
            var me = world.MainPlayer;
            if (spawner == null || me == null || spawner.MaxBots <= 0 || spawner.AllBotsWithLoaded >= spawner.MaxBots)
            {
                return;
            }

            _next = Time.unscaledTime + Every;
            Spawn(spawner, me);
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 120f;
            Plugin.LogError("Keep the raid full: " + e.Message);
        }
    }

    private static async void Spawn(BotSpawner spawner, Player me)
    {
        _busy = true;
        try
        {
            var zones = LocationScene.GetAllObjects<BotZone>().Where(z => z != null && Vector3.Distance(z.transform.position, me.Position) >= Away).ToList();
            if (zones.Count == 0)
            {
                return;
            }

            var zone = zones[UnityEngine.Random.Range(0, zones.Count)];
            var roll = UnityEngine.Random.value;
            var role = roll < 0.2f ? WildSpawnType.pmcBEAR : roll < 0.4f ? WildSpawnType.pmcUSEC : WildSpawnType.assault;
            var creator = (IBotCreator)Traverse.Create(spawner).Field("_botCreator").GetValue();
            var data = await BotCreationData.Create(new GetProfileDataParams(EPlayerSide.Savage, role, BotDifficulty.normal, 5f, null), creator, 1, spawner);
            spawner.TryToSpawnInZoneInner(zone, data, 1, false, true, null, true);
            Plugin.Log("TEST keep raid full: " + spawner.AllBotsWithLoaded + " of " + spawner.MaxBots + " alive, one " + role + " is coming in " + zone.name + " (" + Mathf.RoundToInt(Vector3.Distance(zone.transform.position, me.Position)) + " m away).");
        }
        catch (Exception e)
        {
            Plugin.LogError("Keep the raid full: the bot did not come: " + e.Message);
        }
        finally
        {
            _busy = false;
        }
    }
}
