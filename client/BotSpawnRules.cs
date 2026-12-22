#if SPT5 // SPT 5.0: spawn rules of the bots (the 4.x branch has its own ways)
using System;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Game.Spawning;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// How bots spawn (author 2026-12-10): BEARs and USECs alone, a group only by chance (PMC Group Chance, default 10 percent) of 2 up to PMC Group Max (2 to 4, default 2);
/// scavs alone; no bot closer to the player than Spawn Distance From Player (default 80 m); bosses and their followers stay as the game has them.
/// The PMCs of 5.0 come as boss entries of the map (pmcBEAR/pmcUSEC with BossEscortAmount): the number of their escorts is rolled here before the raid is made.
/// </summary>
internal static class BotSpawnRules
{
    private static readonly System.Random Dice = new System.Random();
    private static int _groupLogged, _distanceLogged;
    private static bool _distanceSeen;

    private static bool IsPmc(string name) => string.Equals(name, "pmcBEAR", StringComparison.OrdinalIgnoreCase) || string.Equals(name, "pmcUSEC", StringComparison.OrdinalIgnoreCase);

    private static bool IsPmc(WildSpawnType role) => role == WildSpawnType.pmcBEAR || role == WildSpawnType.pmcUSEC;

    /// <summary>The escorts of every PMC entry of the map: none, or (by chance) 1 up to max - 1.</summary>
    internal static void RollPmcGroups(JsonType.LocationSettings.Location location)
    {
        var spawns = location?.BossLocationSpawn;
        if (spawns == null)
        {
            return;
        }

        int alone = 0, groups = 0, men = 0;
        for (var i = 0; i < spawns.Length; i++)
        {
            var spawn = spawns[i];
            if (spawn == null || !IsPmc(spawn.BossName))
            {
                continue;
            }

            var escorts = Dice.Next(100) < Plugin.PmcGroupChance ? Dice.Next(1, Math.Max(2, Plugin.PmcGroupMax)) : 0;
            spawn.BossEscortType = spawn.BossName;
            spawn.BossEscortAmount = escorts.ToString();
            spawn.EscortCount = escorts;
            spawn.Supports = null;
            if (escorts == 0)
            {
                alone++;
            }
            else
            {
                groups++;
            }

            men += escorts + 1;
        }

        Plugin.Log("TEST spawn rules: " + location.Id + ": " + alone + " PMC(s) alone, " + groups + " PMC group(s), " + men + " PMC(s) in all (chance " + Plugin.PmcGroupChance + " %, max " + Plugin.PmcGroupMax + ") - ok.");
    }

    /// <summary>Scavs always alone (author 2026-12-10): a wave of 1 to N scavs spawns them as one group, so it becomes N waves of one scav each
    /// (the first min of them sure, the others 0 or 1), about as many scavs as before, each in a group of its own.</summary>
    internal static void SplitScavWaves(JsonType.LocationSettings.Location location)
    {
        var waves = location?.waves;
        if (waves == null || waves.Length == 0)
        {
            return;
        }

        var list = new System.Collections.Generic.List<WildSpawnWave>();
        var split = 0;
        for (var i = 0; i < waves.Length; i++)
        {
            var wave = waves[i];
            if (wave == null)
            {
                continue;
            }

            if (wave.BotSide != EPlayerSide.Savage || wave.isPlayers || wave.slots_max <= 1)
            {
                list.Add(wave);
                continue;
            }

            var min = Math.Max(0, Math.Min(wave.slots_min, wave.slots_max));
            var max = wave.slots_max;
            for (var n = 0; n < max; n++)
            {
                var one = n == 0 ? wave : wave.Copy();
                one.slots_max = 1;
                one.slots_min = n < min ? 1 : 0;
                list.Add(one);
            }

            split++;
        }

        if (split == 0)
        {
            return;
        }

        var array = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<WildSpawnWave>(list.Count);
        for (var i = 0; i < list.Count; i++)
        {
            array[i] = list[i];
        }

        location.waves = array;
        Plugin.Log("TEST spawn rules: " + location.Id + ": " + split + " scav wave(s) split into single scavs, " + waves.Length + " -> " + list.Count + " wave(s) - ok.");
    }

    /// <summary>Maps whose bosses are part of a scripted scenario: left as the game has them.</summary>
    private static readonly string[] Scripted = { "icebreaker", "labyrinth", "terminal", "laboratory_dark", "sandbox_start", "_event" };

    /// <summary>The week of the world (author 2026-12-10: on our raid time, every 7 days of it the boss changes): day 1 to 7 is week 0. The day comes from the server's world hours
    /// (raid time and sleep, the same clock as the seasons, route briefing); without it the real week is used.</summary>
    private static int WorldWeek()
    {
        try
        {
            var info = Newtonsoft.Json.Linq.JObject.Parse(SPTushonka.Common.Http.RequestHandler.PostJson("/pro/briefing", "{}"));
            var day = (int?)info["Day"] ?? (int?)info["day"];
            if (day != null && day.Value >= 1)
            {
                return (day.Value - 1) / 7;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Spawn rules (world day): " + e.Message);
        }

        return (int)((DateTime.Today - new DateTime(2026, 1, 5)).TotalDays / 7);
    }

    /// <summary>The boss of the week of a map: the same for the whole week of the world and per map.</summary>
    private static string WeeklyPick(string map, int week, System.Collections.Generic.List<string> bosses)
    {
        unchecked
        {
            var seed = week * 1009 + 17;
            foreach (var c in map.ToLowerInvariant())
            {
                seed = seed * 31 + c;
            }

            return bosses[new System.Random(seed).Next(bosses.Count)];
        }
    }

    /// <summary>One boss per map and week of the world (author 2026-12-10, every 7 days of raid time): it spawns for sure, the other bosses of the map do not. Cultists, rogues, raiders and the like are no bosses and stay.</summary>
    internal static void WeeklyBoss(JsonType.LocationSettings.Location location)
    {
        var spawns = location?.BossLocationSpawn;
        var map = location?.Id ?? "";
        if (!Plugin.WeeklyBossPerMap || spawns == null || Scripted.Any(s => map.IndexOf(s, StringComparison.OrdinalIgnoreCase) >= 0))
        {
            return;
        }

        bool IsBossName(string name) => name != null && name.StartsWith("boss", StringComparison.OrdinalIgnoreCase);
        // Kaban's snipers belong to Kaban
        string Owner(string name) => string.Equals(name, "bossBoarSniper", StringComparison.OrdinalIgnoreCase) ? "bossBoar" : name;

        var bosses = new System.Collections.Generic.List<string>();
        for (var i = 0; i < spawns.Length; i++)
        {
            var name = spawns[i]?.BossName;
            if (IsBossName(name) && !bosses.Contains(Owner(name)))
            {
                bosses.Add(Owner(name));
            }
        }

        if (bosses.Count == 0)
        {
            return;
        }

        var week = WorldWeek();
        var pick = WeeklyPick(map, week, bosses);
        for (var i = 0; i < spawns.Length; i++)
        {
            var spawn = spawns[i];
            if (spawn == null || !IsBossName(spawn.BossName))
            {
                continue;
            }

            // the game rolls the chance once into ShallSpawn: both are set, whenever that roll is made
            var chosen = string.Equals(Owner(spawn.BossName), pick, StringComparison.OrdinalIgnoreCase);
            spawn.BossChance = chosen ? 100f : 0f;
            spawn.ShallSpawn = chosen;
        }

        Plugin.Log("TEST spawn rules: boss of week " + (week + 1) + " of the world on " + map + ": " + pick + " (of " + string.Join(", ", bosses) + "), the others do not spawn - ok.");
    }

    /// <summary>The spawn points that are too close to the player are taken out (not for bosses and followers).</summary>
    internal static void KeepAway(BotCreationData data, Il2CppSystem.Collections.Generic.List<ISpawnPoint> points)
    {
        var distance = Plugin.SpawnDistance;
        if (distance <= 0 || points == null || points.Count == 0 || !Plugin.IsInRaid())
        {
            return;
        }

        var role = data?.Profiles != null && data.Profiles.Count > 0 ? data.Profiles[0]?.Info?.Settings?.Role : null;
        if (role == null || role.Value.IsBoss() || role.Value.IsFollower())
        {
            return;
        }

        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null)
        {
            return;
        }

        var at = player.Position;
        var limit = distance * distance;
        var before = points.Count;
        if (!_distanceSeen)
        {
            _distanceSeen = true;
            Plugin.Log("TEST spawn rules: spawn distance " + distance + " m is checked (first: " + role + ", " + before + " point(s)) - ok.");
        }

        for (var i = points.Count - 1; i >= 0; i--)
        {
            var point = points[i];
            if (point != null && (point.Position - at).sqrMagnitude < limit)
            {
                points.RemoveAt(i);
            }
        }

        if (points.Count < before && _distanceLogged++ < 20)
        {
            Plugin.Log("TEST spawn rules: " + role + ": " + (before - points.Count) + " of " + before + " spawn point(s) closer than " + distance + " m to the player taken out - ok.");
        }
    }

    /// <summary>Which group a new bot gets (diagnosis for the next step, scavs in groups of their own).</summary>
    internal static void LogGroup(BotOwner bot, BotsGroup group)
    {
        if (_groupLogged >= 40 || bot == null)
        {
            return;
        }

        _groupLogged++;
        Plugin.Log("TEST spawn rules: " + bot.Profile?.Info?.Settings?.Role + " in group " + (group == null ? "none" : group.Id + " (" + group.MembersCount + " member(s), first " + group.InitialBotType + ")")
                   + " in zone " + (bot.BotsGroup?.BotZone?.NameZone ?? "?") + ".");
    }

    internal static void ResetLog()
    {
        _groupLogged = 0;
        _distanceLogged = 0;
        _distanceSeen = false;
    }
}

/// <summary>The PMC entries of the map are rolled before the raid is made (the same place SPT changes the profile for the final mission).</summary>
internal sealed class PmcGroupsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocalGame), nameof(LocalGame.Create));

    [PatchPrefix]
    private static void Prefix(JsonType.LocationSettings.Location location)
    {
        try
        {
            BotSpawnRules.ResetLog();
            if (MapBake.BakeRaid)
            {
                MapBake.NoBots(location);
                return;
            }

            BotSpawnRules.RollPmcGroups(location);
            BotSpawnRules.WeeklyBoss(location);
            BotSpawnRules.SplitScavWaves(location);
        }
        catch (Exception e)
        {
            Plugin.LogError("Spawn rules (PMC groups): " + e.Message);
        }
    }
}

/// <summary>Spawn points near the player are taken out: the call through the interface (always reached) and the public one.</summary>
internal sealed class SpawnDistanceInterfacePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.GetDeclaredMethods(typeof(SpawnSystem)).Find(m => m.Name.EndsWith("ISpawnSystem.SelectAISpawnPoints", StringComparison.Ordinal));

    [PatchPostfix]
    private static void Postfix(BotCreationData profileData, Il2CppSystem.Collections.Generic.List<ISpawnPoint> __result)
    {
        try
        {
            BotSpawnRules.KeepAway(profileData, __result);
        }
        catch (Exception e)
        {
            Plugin.LogError("Spawn rules (distance): " + e.Message);
        }
    }
}

internal sealed class SpawnDistancePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SpawnSystem), nameof(SpawnSystem.SelectAISpawnPoints));

    [PatchPostfix]
    private static void Postfix(BotCreationData profileData, Il2CppSystem.Collections.Generic.List<ISpawnPoint> __result)
    {
        try
        {
            BotSpawnRules.KeepAway(profileData, __result);
        }
        catch (Exception e)
        {
            Plugin.LogError("Spawn rules (distance): " + e.Message);
        }
    }
}

internal sealed class SpawnGroupLogPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotSpawner), nameof(BotSpawner.GetGroupAndSetEnemies));

    [PatchPostfix]
    private static void Postfix(BotOwner bot, BotsGroup __result)
    {
        try
        {
            BotSpawnRules.LogGroup(bot, __result);
        }
        catch (Exception e)
        {
            Plugin.LogError("Spawn rules (group log): " + e.Message);
        }
    }
}
#endif
