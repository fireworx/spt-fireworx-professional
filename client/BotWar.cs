#if SPT5 // SPT 5.0 port: 5.0 API (see notes/PORT-SPT5.md)
using System;
using System.Collections.Generic;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// Everyone fights everyone (author 2026-11-29): the game lets bot factions fight each other only, scavs and bosses are friends and PMCs of one side are enemies by chance. With the setting every bot is
/// the enemy of every other bot; only the members of one group are not. A group is what spawned together (a boss with followers, a squad); the game would also put bots that spawned alone into the group
/// of their zone, that is not done here. The player is left as the game has him.
/// </summary>
internal static class BotWar
{
    // SPT 5.0: the own groups per spawn (GroupPatch of 4.x) are not ported: the game's groups stay, every other group is the enemy. A table keyed by game objects would not work here anyway
    // (every access gives a new interop wrapper, see Il2.Same).

    internal static bool On => Plugin.EveryoneFights;

    /// <summary>Figures that do not fight: the BTR gunner, Santa and the event priests.</summary>
    private static bool Peaceful(WildSpawnType role)
    {
        var name = role.ToString();
        return name == "shooterBTR" || name == "gifter" || name.IndexOf("Priest", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("Event", StringComparison.OrdinalIgnoreCase) >= 0
            || name.StartsWith("peaceful", StringComparison.OrdinalIgnoreCase);
    }

    private static int _logged;

    /// <summary>5.0: how a bot group stands to another bot is decided by the hostility service (a chain of rules: default, backend, revenge, free for all ...).
    /// Its answer about another bot (not the player, that is the other overload) becomes Enemy unless the bot is of the same group or one of the two is peaceful.</summary>
    internal class EnemyPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotHostilityService), nameof(BotHostilityService.EvaluateHostility), new[] { typeof(BotGroupInnerHostilityData), typeof(BotHostilityData) });

        [PatchPostfix]
        private static void Postfix(BotGroupInnerHostilityData botGroupInnerHostilityData, BotHostilityData botHostilityData, ref HostilityEvaluationResult __result)
        {
            try
            {
                if (!On || botGroupInnerHostilityData == null || botHostilityData == null || __result == null)
                {
                    return;
                }

                var before = __result.Hostility;
                if (before == BotHostilityStatus.Enemy || before == BotHostilityStatus.DeadTarget || Peaceful(botHostilityData.Role) || Peaceful(botGroupInnerHostilityData.InitialBotRole))
                {
                    return;
                }

                var group = botGroupInnerHostilityData.OwnedGroup?.TryCast<BotsGroup>();
                var other = botHostilityData._owner?.TryCast<BotOwner>();
                if (group == null || other == null || Il2.Same(other.BotsGroup, group))
                {
                    return;
                }

                __result = new HostilityEvaluationResult(BotHostilityStatus.Enemy, "PRO everyone fights");
                if (_logged++ < 20)
                {
                    Plugin.Log("TEST bot war: " + botGroupInnerHostilityData.InitialBotRole + " group sees " + botHostilityData.Role + " as an enemy (the game said " + before + ") - ok.");
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot war: " + e.Message);
            }
        }
    }

    /// <summary>A bot joins a group: whatever was noted about it as an enemy before it was a member is taken back.</summary>
    internal class MemberPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.AddMember), new[] { typeof(BotOwner), typeof(bool) }); // 5.0: AddMember(BotOwner) is inlined into this one (Il2CppInterop warning)

        [PatchPostfix]
        private static void Postfix(BotsGroup __instance, BotOwner member)
        {
            try
            {
                if (!On || member == null)
                {
                    return;
                }

                // 5.0 has no RemoveEnemy: RemoveInfo forgets what the group noted about the player (enemy or neutral). The member itself stays in the group
                // (2026-12-10: the first port called RemoveMember and threw every such bot out of its own group).
                var player = member.GetPlayer;
                if (player != null && (__instance.Enemies.ContainsKey(player) || __instance.Neutrals.ContainsKey(player)))
                {
                    __instance.RemoveInfo(player);
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot war (member): " + e.Message);
            }
        }
    }
}
#else // SPT 4.0
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// Everyone fights everyone (author 2026-11-29): the game lets bot factions fight each other only, scavs and bosses are friends and PMCs of one side are enemies by chance. With the setting every bot is
/// the enemy of every other bot; only the members of one group are not. A group is what spawned together (a boss with followers, a squad); the game would also put bots that spawned alone into the group
/// of their zone, that is not done here. The player is left as the game has him.
/// </summary>
internal static class BotWar
{
    /// <summary>The groups of what spawned together, by the data of that spawn.</summary>
    private static readonly ConditionalWeakTable<object, BotsGroup> Squads = new ConditionalWeakTable<object, BotsGroup>();
    private static int _logged, _pmcLogged;

    private static bool IsPmc(WildSpawnType role) => role == WildSpawnType.pmcBEAR || role == WildSpawnType.pmcUSEC;

    internal static bool On => Plugin.EveryoneFights;

    /// <summary>Figures that do not fight: the BTR gunner, Santa and the event priests.</summary>
    private static bool Peaceful(WildSpawnType role)
    {
        var name = role.ToString();
        return name == "shooterBTR" || name == "gifter" || name.IndexOf("Priest", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("Event", StringComparison.OrdinalIgnoreCase) >= 0
            || name.StartsWith("peaceful", StringComparison.OrdinalIgnoreCase);
    }

    internal class EnemyPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.IsPlayerEnemy));

        [PatchPostfix]
        private static void Postfix(BotsGroup __instance, IPlayer player, ref bool __result)
        {
            try
            {
                if (__result || !On || player == null || !player.IsAI)
                {
                    return;
                }

                var other = player.AIData?.BotOwner;
                if (other == null || Il2.Same(other.BotsGroup, __instance) || Peaceful(other.Profile.Info.Settings.Role) || Peaceful(__instance.InitialBotType))
                {
                    return;
                }

                __result = true;
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot war: " + e.Message);
            }
        }
    }

    /// <summary>A bot joins a group: whatever was noted about it as an enemy before it was a member is taken back.</summary>
    internal class MemberPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.AddMember), new[] { typeof(BotOwner) });

        [PatchPostfix]
        private static void Postfix(BotsGroup __instance, BotOwner member)
        {
            try
            {
                if (!On || member == null)
                {
                    return;
                }

                var player = member.GetPlayer;
                if (player != null && (__instance.Enemies.ContainsKey(player) || __instance.Neutrals.ContainsKey(player)))
                {
                    __instance.RemoveEnemy(player);
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot war (member): " + e.Message);
            }
        }
    }

    /// <summary>Bots that did not spawn together get groups of their own instead of the common group of the zone.</summary>
    internal class GroupPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotSpawner), nameof(BotSpawner.GetGroupAndSetEnemies));

        /// <summary>What became of each PMC, written down whatever way its group was found (none of them was seen on our way before).</summary>
        [PatchPostfix]
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(BotOwner bot, BotsGroup __result)
        {
            try
            {
                if (!On || bot == null || !IsPmc(bot.Profile.Info.Settings.Role) || _pmcLogged++ >= 60)
                {
                    return;
                }

                var data = bot.SpawnProfileData;
                var parameters = data?.SpawnParams;
                var own = __result != null && data != null && (Squads.TryGetValue((object)parameters ?? data, out var group) && Il2.Same(group, __result));
                Plugin.Log("TEST bot war: pmc " + bot.Profile.Info.Settings.Role + " in group " + (__result?.Id.ToString() ?? "none") + " (" + (own ? "of its spawn" : "NOT ours") + "; members before " + (__result?.MembersCount ?? 0)
                           + ", spawn data " + (data == null ? "none" : data.GetHashCode().ToString()) + ", parameters " + (parameters == null ? "none" : parameters.GetHashCode().ToString())
                           + ", squad " + (parameters?.ShallBeGroup == null ? "none" : parameters.ShallBeGroup.StartCount.ToString()) + ") - " + (own ? "ok." : "check."));
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot war (pmc log): " + e.Message);
            }
        }

        [PatchPrefix]
        private static bool Prefix(BotSpawner __instance, BotOwner bot, BotZone zone, ref BotsGroup __result)
        {
            try
            {
                if (!On || bot == null)
                {
                    return true;
                }

                var role = bot.Profile.Info.Settings.Role;
                // the game counts PMCs as bosses and followers and puts one that comes alone into the boss group of its zone. Leader and escorts of one spawn share the spawn parameters.
                // without spawn parameters (not a boss wave: none was seen for the PMCs of ABPS, 2026-11-29) what comes in one spawn is the group
                var pmc = IsPmc(role);
                var spawn = pmc ? (object)bot.SpawnProfileData?.SpawnParams ?? bot.SpawnProfileData : bot.SpawnProfileData;
                if (spawn == null || !pmc && (role.IsBoss() || role.IsFollower() || Peaceful(role)))
                {
                    return true; // a boss and the followers are one group already
                }

                if (Squads.TryGetValue(spawn, out var group) && !group.Locked && group.BotZone == zone)
                {
                    __instance.SetBotAsEnemy(bot);
                    __result = group;
                    return false;
                }

                var enemies = new List<BotOwner>();
                foreach (var other in __instance.GetBotEnemiesList(bot))
                {
                    if (other != null && other != bot)
                    {
                        enemies.Add(other);
                    }
                }

                __instance.SetBotAsEnemy(bot);
                group = new BotsGroup(zone, __instance.BotGame, bot, enemies, __instance._deadBodiesController, __instance._allPlayers, pmc);
                var squad = bot.SpawnProfileData.SpawnParams?.ShallBeGroup;
                if (squad != null)
                {
                    group.TargetMembersCount = squad.StartCount;
                }

                __instance.Groups.AddNoKey(group, zone);
                Squads.Remove(spawn);
                Squads.Add(spawn, group);
                __result = group;
                if (!pmc && _logged++ < 40)
                {
                    Plugin.Log("TEST bot war: own group for " + role + " (" + (squad != null ? "squad of " + squad.StartCount : "no squad") + "), " + enemies.Count + " other bot(s) there - ok.");
                }

                return false;
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot war (group): " + e);
                return true;
            }
        }
    }
}
#endif
