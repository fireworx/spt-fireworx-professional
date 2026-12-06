using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Game.Spawning;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using SPT.Reflection.Patching;
using UnityEngine;
using UnityEngine.AI;

namespace Professional;

/// <summary>
/// The same people again (author 2026-12-05): the PMCs and scavs that are alive when a raid ends are kept per map (the whole profile with what they wear and carry, and where they stood). At the next visit they are put into
/// the stock of bot profiles, so the normal waves take them first (caps and waves stay as they are), and each is moved to the spawn point nearest to its last place, not close to the player. A dead one is not kept.
/// Their health is full again.
/// </summary>
internal static class BotPersistence
{
    private const float AwayFromPlayer = 60f;

    private sealed class Kept
    {
        public Vector3 At;
        public string Profile;
    }

    private static readonly Dictionary<string, Kept> Waiting = new Dictionary<string, Kept>(); // loaded and not spawned yet, by profile id

    private static bool Wanted(Profile profile)
    {
        var role = profile?.Info?.Settings?.Role;
        return role == WildSpawnType.pmcBEAR || role == WildSpawnType.pmcUSEC || role == WildSpawnType.assault || role == WildSpawnType.marksman;
    }

    internal static ICollection<string> WaitingIds => Waiting.Keys.ToList();

    private static string Map() => Singleton<GameWorld>.Instance?.LocationId?.ToLowerInvariant();

    /// <summary>At the end of a raid (with the kept loot): the living ones and those that never got their turn.</summary>
    internal static void Save()
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            var map = Map();
            if (!Plugin.BotsPersist || world == null || string.IsNullOrEmpty(map))
            {
                return;
            }

            var bots = new JArray();
            var alive = 0;
            foreach (var player in world.AllAlivePlayersList.Where(p => p != null && p.IsAI && Wanted(p.Profile)).ToList())
            {
                try
                {
                    var at = player.Transform.position;
                    bots.Add(Entry(player.Profile.Id, at, new ProfileDescriptor(player.Profile, FullySearchedSearchController.Instance).ToJson()));
                    alive++;
                }
                catch (Exception e)
                {
                    Plugin.LogError("Bot persistence: " + player.Profile.Nickname + " could not be kept: " + e.Message);
                }
            }

            foreach (var pair in Waiting)
            {
                bots.Add(Entry(pair.Key, pair.Value.At, pair.Value.Profile));
            }

            var reply = RequestHandler.PostJson("/pro/bots/save", new JObject { ["Map"] = map, ["Bots"] = bots }.ToString(Newtonsoft.Json.Formatting.None));
            Plugin.Log("TEST bot persistence: " + alive + " living bot(s) and " + Waiting.Count + " waiting one(s) of " + map + " kept: " + reply);
            Waiting.Clear();
        }
        catch (Exception e)
        {
            Plugin.LogError("Bot persistence: saving failed: " + e);
        }
    }

    private static JObject Entry(string id, Vector3 at, string profile) => new JObject { ["Id"] = id, ["X"] = at.x, ["Y"] = at.y, ["Z"] = at.z, ["Profile"] = profile };

    private static List<Profile> Load()
    {
        Waiting.Clear();
        var result = new List<Profile>();
        var map = Map();
        if (!Plugin.BotsPersist || string.IsNullOrEmpty(map))
        {
            return result;
        }

        var reply = JObject.Parse(RequestHandler.PostJson("/pro/bots/load", new JObject { ["Map"] = map }.ToString(Newtonsoft.Json.Formatting.None)));
        foreach (var bot in reply["Bots"] as JArray ?? new JArray())
        {
            try
            {
                var json = (string)bot["Profile"];
                var profile = new Profile(json.ParseJsonTo<ProfileDescriptor>());
                result.Add(profile);
                Waiting[profile.Id] = new Kept { At = new Vector3((float)bot["X"], (float)bot["Y"], (float)bot["Z"]), Profile = json };
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot persistence: a kept bot could not be read: " + e.Message);
            }
        }

        Plugin.Log("TEST bot persistence: " + result.Count + " kept bot(s) of " + map + " are waiting for their turn.");
        return result;
    }

    /// <summary>After the profiles of the raid start: the kept ones go to the front of the stock, so a wave of their kind takes them first.</summary>
    internal class StockPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotProfileClient), "TryLoadBotsProfilesOnStart");

        [PatchPostfix]
        private static void Postfix(BotProfileClient __instance, ref System.Threading.Tasks.Task __result)
        {
            __result = Add(__instance, __result);
        }

        private static async System.Threading.Tasks.Task Add(BotProfileClient client, System.Threading.Tasks.Task before)
        {
            await before;
            Traverse.Create(client).Field("_startProfilesLoaded").SetValue(true); // also when no packet was asked for (0 % or all kept): the game would wait for the first one

            try
            {
                var kept = Load();
                if (Traverse.Create(client).Field("_simpleProfiles").GetValue() is List<Profile> stock)
                {
                    BotSpawnTell.Client = client;
                    stock.InsertRange(0, kept);
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot persistence: loading failed: " + e);
            }
        }
    }

    /// <summary>
    /// A bot of a kind is due: a waiting one of that kind takes the turn, whatever its difficulty (author 2026-12-05: only one or two came back per raid and the queue grew, because the game looks for role and difficulty).
    /// </summary>
    internal class TurnPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ABotProfileCreator), "GetNewProfile", new[] { typeof(BotCreationData), typeof(bool) });

        [PatchPrefix]
        private static bool Prefix(ABotProfileCreator __instance, BotCreationData data, bool withDelete, ref Profile __result)
        {
            try
            {
                if (Waiting.Count == 0 || data?._profileData == null || !data._profileData.TryGetRole(out var role, out _)
                    || !(Traverse.Create(__instance).Field("_simpleProfiles").GetValue() is List<Profile> stock))
                {
                    return true;
                }

                var kept = stock.FirstOrDefault(p => p != null && Waiting.ContainsKey(p.Id) && p.Info.Settings.Role == role);
                if (kept == null)
                {
                    return true;
                }

                if (withDelete)
                {
                    stock.Remove(kept);
                }

                __result = kept;
                return false;
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot persistence: choosing a waiting bot failed: " + e.Message);
                return true;
            }
        }
    }

    /// <summary>A kept one appears: it goes to the spawn point nearest to where it stood, unless that is close to the player.</summary>
    internal class PlacePatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(BotCreatorClient), "method_3");

        [PatchPostfix]
        private static void Postfix(BotOwner bot)
        {
            try
            {
                var player = bot?.GetPlayer;
                if (player == null || !Waiting.TryGetValue(player.Profile.Id, out var kept))
                {
                    return;
                }

                Waiting.Remove(player.Profile.Id);
                var me = Singleton<GameWorld>.Instance?.MainPlayer;
                var points = UnityEngine.Object.FindObjectsOfType<SpawnPointMarker>()
                    .Select(m => m.transform.position)
                    .Where(p => me == null || Vector3.Distance(p, me.Transform.position) >= AwayFromPlayer)
                    .OrderBy(p => Vector3.Distance(p, kept.At)).ToList();
                // only a point one can walk from to where the wave put the bot: a spawn point on a cut off piece of the navigation mesh left the bot standing and QuestingBots logging for ever (2026-12-06)
                var start = player.Transform.position;
                var path = new NavMeshPath();
                Vector3? free = null;
                foreach (var point in points.Take(12))
                {
                    if (NavMesh.SamplePosition(point, out var at, 3f, NavMesh.AllAreas) && NavMesh.SamplePosition(start, out var from, 3f, NavMesh.AllAreas)
                        && NavMesh.CalculatePath(at.position, from.position, NavMesh.AllAreas, path) && path.status == NavMeshPathStatus.PathComplete)
                    {
                        free = at.position;
                        break;
                    }
                }

                if (free.HasValue)
                {
                    var hit = free.Value;
                    player.Teleport(hit);
                    Plugin.Log("TEST bot persistence: " + player.Profile.Nickname + " is back, " + Mathf.RoundToInt(Vector3.Distance(hit, kept.At)) + " m from where it stood - ok.");
                }
                else
                {
                    Plugin.Log("TEST bot persistence: " + player.Profile.Nickname + " is back at the spawn of its wave (no free point near its last place).");
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Bot persistence: placing failed: " + e.Message);
            }
        }
    }
}
