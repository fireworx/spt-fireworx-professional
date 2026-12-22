using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.AI;

namespace Professional;

/// <summary>
/// The aura (author 2026-12-13: "often the raid feels empty"): scavs and PMCs within the radius of the setting that patrol or loot get, every so many seconds, a place about 30 m from the player
/// as their walk goal (BotDriftGoalPatch bends the goal of their patrol or looting); they walk there with their own care and behaviour and fight as always. No search place of the group (it made
/// them stand still). Not in the hideout zone or the zone of a trader, not with Fika. Bosses, followers, marksmen and everything else are left alone.
/// </summary>
internal static class BotDrift
{
    private static readonly HashSet<WildSpawnType> Roles = new HashSet<WildSpawnType> { WildSpawnType.assault, WildSpawnType.assaultGroup, WildSpawnType.pmcBEAR, WildSpawnType.pmcUSEC };

    /// <summary>Closer than this they need no call: they are near already.</summary>
    private const float Near = 60f;

    private static readonly Dictionary<int, float> Called = new Dictionary<int, float>();

    /// <summary>The called bots with their distance at the call: 45 s later the log tells whether they came closer (author 2026-12-13: "I notice nothing of the bots coming").</summary>
    private static readonly List<(BotOwner Bot, string Name, float Away, float At, Vector3 Start)> Watch = new List<(BotOwner, string, float, float, Vector3)>();
    private static int _closer, _notCloser, _notTold;

    /// <summary>The called bots (by the native pointer of their player) with the place they walk to and until when.</summary>
    internal static readonly Dictionary<IntPtr, (BotOwner Bot, Vector3 Point, float Until)> Goals = new Dictionary<IntPtr, (BotOwner, Vector3, float)>();
    internal static int Redirected, WaysBent;

    /// <summary>The walk goal of a bot: food it goes for first (BotFoodSeek), else the place near the player.</summary>
    internal static bool GoalFor(IntPtr player, out (BotOwner Bot, Vector3 Point, float Until) goal)
    {
        if (BotFoodSeek.Goals.TryGetValue(player, out goal))
        {
            return true;
        }

        // a bot that is not well is not walked to you (author 2026-12-13): wounded, not fully healed, or hungry or thirsty under 30 %, it looks after itself first
        return Goals.TryGetValue(player, out goal) && !Wounded(goal.Bot);
    }

    private static readonly EBodyPart[] Parts = { EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg };

    /// <summary>Not well: bleeding, a fracture, a blacked-out part or hit points lost somewhere (below 95 %), or energy or water under 30 % (with Bot Hunger And Thirst on).</summary>
    internal static bool Wounded(BotOwner bot)
    {
        try
        {
            var health = bot?.GetPlayer?.ActiveHealthController;
            if (health == null)
            {
                return false;
            }

            if (Plugin.BotNeedsOn && ((health.Energy.Maximum > 0f && health.Energy.Current / health.Energy.Maximum < BotNeeds.Hungry) || (health.Hydration.Maximum > 0f && health.Hydration.Current / health.Hydration.Maximum < BotNeeds.Hungry)))
            {
                return true;
            }

            return Parts.Any(p =>
            {
                var hp = health.GetBodyPartHealth(p);
                return (hp.Maximum > 0f && hp.Current < hp.Maximum * 0.95f) || health.FindActiveEffect<EFT.HealthSystem.IHeavyBleeding>(p) != null || health.FindActiveEffect<EFT.HealthSystem.ILightBleeding>(p) != null || health.FindActiveEffect<EFT.HealthSystem.IFracture>(p) != null;
            });
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The layers of the brain in which the walk goal is bent: patrolling and looting (never fighting, healing, hiding).</summary>
    internal static bool Peaceful(BotOwner bot)
    {
        // no enemy of any kind (author 2026-12-13: "the bots come to me but do not attack each other any more"): a bot that knows of an enemy, is under fire or saw one in the last 30 s
        // follows its own fight; the PMC layer of SPT stays active while it hunts an enemy, so the layer alone is not enough
        var memory = bot?.Memory;
        if (memory == null || memory.GoalEnemy != null || memory.HaveEnemy || memory.IsUnderFire || !memory.IsPeace || (memory.LastEnemy != null && Time.time - memory.LastEnemyTimeSeen < 30f))
        {
            return false;
        }

        var layer = Layer(bot);
        // PmcBear / PmcUsec: the walking layer SPT gives the PMCs
        return layer.IndexOf("patrol", StringComparison.OrdinalIgnoreCase) >= 0 || layer.IndexOf("loot", StringComparison.OrdinalIgnoreCase) >= 0 || layer.StartsWith("Pmc", StringComparison.OrdinalIgnoreCase);
    }
    private static float _next, _toldAt;
    private static int _sent, _told;
    private static readonly System.Random Dice = new System.Random();

    internal static string Layer(BotOwner bot)
    {
        try
        {
            return bot?.Brain?.ActiveLayerName() ?? "?";
        }
        catch (Exception)
        {
            return "?";
        }
    }

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 5f;
        try
        {
            var me = GamePlayerOwner.MyPlayer;
            var list = Singleton<IBotGame>.Instance?.BotsController?.Bots;
            if (!Plugin.BotDriftOn || Plugin.FikaHere || me == null || list == null || !Plugin.IsInRaid())
            {
                Called.Clear();
                Watch.Clear();
                Goals.Clear();
                Redirected = WaysBent = 0;
                _told = 0;
                _closer = _notCloser = _notTold = 0;
                return;
            }

            if (ZoneService.InZoneNow(me))
            {
                return; // nobody is called to the hideout or a trader
            }

            foreach (var key in Goals.Keys.ToList())
            {
                var (bot, point, until) = Goals[key];
                var body = bot?.GetPlayer;
                if (body == null || !body.HealthController.IsAlive || Time.unscaledTime > until || Vector3.Distance(body.Transform.position, point) < 4f)
                {
                    Goals.Remove(key); // there, gone or the time is over: it goes on with its own ways
                }
            }

            var radius = Plugin.BotDriftRadius;
            var every = Plugin.BotDriftSeconds;
            var here = me.Transform.position;
            foreach (var owner in Il2.BotOwnersOf(list))
            {
                var player = owner?.GetPlayer;
                if (player == null || !player.HealthController.IsAlive || owner.Profile?.Info?.Settings == null || !Roles.Contains(owner.Profile.Info.Settings.Role) || owner.BotsGroup == null)
                {
                    continue;
                }

                if ((Called.TryGetValue(owner.Id, out var at) && Time.unscaledTime - at < every) || !Peaceful(owner) || Wounded(owner))
                {
                    continue; // fighting, or called a short while ago
                }

                var away = Vector3.Distance(player.Transform.position, here);
                if (away < Near || away > radius)
                {
                    continue;
                }

                // a place 27 to 33 m from the player on his side of the bot, on the walkable ground (author 2026-12-13: 20 to 45 m was too far to see them come, then 5 to 12 m; now "30m")
                var toBot = player.Transform.position - here;
                toBot.y = 0f;
                var angle = (float)(Dice.NextDouble() * 120.0 - 60.0);
                var side = Quaternion.Euler(0f, angle, 0f) * (toBot.sqrMagnitude > 0.01f ? toBot.normalized : Vector3.forward);
                var point = here + side * (27f + (float)Dice.NextDouble() * 6f);
                if (NavMesh.SamplePosition(point, out var hit, 8f, NavMesh.AllAreas))
                {
                    point = hit.position;
                }
                else if (NavMesh.SamplePosition(here, out var mine, 8f, NavMesh.AllAreas))
                {
                    point = mine.position;
                }

                // no search place any more (author 2026-12-13: a search place put the bots into "Simple Target Extended", where most of them stood still for minutes); only the walk goal
                // the walk goal (author 2026-12-13, way 2): while it patrols or loots, the place it walks to is this one (BotDriftGoalPatch), until it is there or the time is over
                Goals[player.Pointer] = (owner, point, Time.unscaledTime + Math.Max(60f, every * 2f));

                Watch.Add((owner, owner.Profile.Info.Nickname, away, Time.unscaledTime, player.Transform.position));
                Called[owner.Id] = Time.unscaledTime;
                _sent++;
                if (_told < 5)
                {
                    _told++;
                    Plugin.Log("TEST bot drift: " + owner.Profile.Info.Nickname + " (" + owner.Profile.Info.Settings.Role + ", " + Math.Round(away) + " m away) goes to look at a place " + Math.Round(Vector3.Distance(point, here)) + " m from you (walk goal set, doing " + Layer(owner) + ") - ok.");
                }
            }

            // 45 s after a call: closer or not
            for (var i = Watch.Count - 1; i >= 0; i--)
            {
                var (bot, name, before, at, start) = Watch[i];
                if (Time.unscaledTime - at < 45f)
                {
                    continue;
                }

                Watch.RemoveAt(i);
                var body = bot?.GetPlayer;
                if (body == null || !body.HealthController.IsAlive)
                {
                    continue;
                }

                var now = Vector3.Distance(body.Transform.position, me.Transform.position);
                if (before - now > 10f)
                {
                    _closer++;
                }
                else
                {
                    _notCloser++;
                }

                var came = before - now > 10f;
                if (!came && _notTold < 30)
                {
                    // why not (author 2026-12-13): was it there already, still on its way to the goal, stuck, or doing something else
                    _notTold++;
                    var goalLeft = Goals.TryGetValue(body.Pointer, out var g) ? Math.Round(Vector3.Distance(body.Transform.position, g.Point)) + " m from its goal (still walking to you)" : "no goal any more (reached or over)";
                    var moved = Math.Round(Vector3.Distance(body.Transform.position, start));
                    Plugin.Log("TEST bot drift not closer: " + name + " " + Math.Round(before) + " -> " + Math.Round(now) + " m from you, it moved " + moved + " m in 45 s, " + goalLeft + ", doing " + Layer(bot) + (bot.Memory?.GoalEnemy != null ? ", has an enemy" : "") + ".");
                }

                if (_closer + _notCloser <= 8)
                {
                    Plugin.Log("TEST bot drift follow: " + name + " was " + Math.Round(before) + " m away, 45 s later " + Math.Round(now) + " m (" + (before - now > 10f ? "came closer" : "did not come") + ", doing " + Layer(bot) + ").");
                }
            }

            if (Time.unscaledTime - _toldAt > 60f && _sent > 0)
            {
                Plugin.Log("TEST bot drift: " + _sent + " call(s) in the last minute (radius " + radius + " m, every " + every + " s per bot); since the raid began " + _closer + " came closer, " + _notCloser + " did not; " + Goals.Count + " walking to you now, " + Redirected + " walk(s) bent towards you, " + WaysBent + " route(s) laid anew - ok.");
                _sent = 0;
                _toldAt = Time.unscaledTime;
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot drift: " + e.Message);
        }
    }
}

/// <summary>The walk of a called bot (author 2026-12-13, way 2): when its patrol or its looting sends it somewhere, it goes to the place near the player instead; its own care, pace and fighting stay.</summary>
internal sealed class BotDriftGoalPatch : SPTushonka.Reflection.Patching.ModulePatch
{
    protected override System.Reflection.MethodBase GetTargetMethod() => HarmonyLib.AccessTools.Method(typeof(BotMover), "GoToPoint", new[] { typeof(Vector3), typeof(bool), typeof(float), typeof(bool), typeof(bool), typeof(bool), typeof(bool) });

    [SPTushonka.Reflection.Patching.PatchPrefix]
    private static void Prefix(BotMover __instance, ref Vector3 pos)
    {
        try
        {
            if ((BotDrift.Goals.Count == 0 && BotFoodSeek.Goals.Count == 0) || __instance == null)
            {
                return;
            }

            var player = __instance._player;
            if (player == null || !BotDrift.GoalFor(player.Pointer, out var goal) || !BotDrift.Peaceful(goal.Bot) || (pos - goal.Point).sqrMagnitude < 4f)
            {
                return;
            }

            pos = goal.Point;
            BotDrift.Redirected++;
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot drift goal: " + e.Message);
        }
    }
}

/// <summary>
/// The route of a called bot (author 2026-12-13: looting PMCs walked a route laid before and went away from the player): when the game gives the mover a whole way, a called bot gets the way
/// to its goal instead (the game's own path finding on the walkable ground).
/// </summary>
internal sealed class BotDriftWayPatch : SPTushonka.Reflection.Patching.ModulePatch
{
    protected override System.Reflection.MethodBase GetTargetMethod() => HarmonyLib.AccessTools.Method(typeof(BotMover), nameof(BotMover.GoToByWay));

    [SPTushonka.Reflection.Patching.PatchPrefix]
    private static void Prefix(BotMover __instance, ref Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppStructArray<Vector3> way)
    {
        try
        {
            if ((BotDrift.Goals.Count == 0 && BotFoodSeek.Goals.Count == 0) || __instance == null || way == null || way.Length == 0)
            {
                return;
            }

            var player = __instance._player;
            if (player == null || !BotDrift.GoalFor(player.Pointer, out var goal) || !BotDrift.Peaceful(goal.Bot) || (way[way.Length - 1] - goal.Point).sqrMagnitude < 16f)
            {
                return;
            }

            var path = new NavMeshPath();
            if (!NavMesh.CalculatePath(player.Transform.position, goal.Point, NavMesh.AllAreas, path) || path.status == NavMeshPathStatus.PathInvalid || path.corners == null || path.corners.Length < 2)
            {
                return;
            }

            way = path.corners;
            BotDrift.WaysBent++;
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot drift way: " + e.Message);
        }
    }
}
