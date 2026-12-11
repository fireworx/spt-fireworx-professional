using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// Loot that stays (TODO 8, decided by the author 2026-11-24), the client's part: when the raid ends or a transit starts (<c>LocalGame.Stop</c>) the loose items and the
/// containers of the world are sent to the server in the format of the loot list the client gets at the start of a raid (Id, Position, Rotation, Items as a flat
/// list, Root, IsContainer, useGravity, randomRotation). The server keeps them for 24 hours of raid time and, when a raid starts on the map, hands them back instead
/// of generating the map anew (<c>server/ProPersistentLoot.cs</c>). Not included (a first step): the bodies of dead bots.
/// </summary>
internal class PersistentLootPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(LocalGame), "Stop");
    }

    [PatchPrefix]
    private static void Prefix(string profileId, ExitStatus exitStatus)
    {
        PersistentLoot.Save(exitStatus);
    }
}

/// <summary>
/// A body that is set into the world from the kept loot loads the head and body bundles of its customization. The game does this with the assembly type "Online", which
/// does not know the bundles in a local raid ("... wild_head_1.bundle is not loaded. You should load it first.", CHECK 2026-11-24 18:02, the bodies did not appear). Here the
/// same loading with the type "Local", the way items are loaded in a local raid.
/// </summary>
internal class CorpseResourcesPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Corpse), "LoadCustomizationResources");
    }

    [PatchPrefix]
    private static bool Prefix(List<string> customizationsData, ref System.Threading.Tasks.Task __result)
    {
        __result = Load(customizationsData);
        return false;
    }

    private static readonly List<object> Retained = new List<object>();

    private static async System.Threading.Tasks.Task Load(List<string> customizationsData)
    {
        try
        {
            var solver = Singleton<CustomizationSolver>.Instance;
            var factory = Singleton<ObjectsFactory>.Instance;
            if (solver == null || factory == null)
            {
                Plugin.LogError("Corpse: the customization solver " + (solver == null ? "is missing" : "is there") + ", the objects factory " + (factory == null ? "is missing" : "is there") + ".");
                return;
            }

            var resources = customizationsData.Select(x => solver.GetBundle(x)).ToArray();
            Plugin.Log("Corpse: loading " + resources.Length + " body bundle(s): " + string.Join(", ", resources.Select(r => r == null ? "null" : r.path)));
            // the body bundles are no items: the pool route (ConvertResourceInfo) has nothing for them (NullReferenceException, CHECK 18:32) and the "Online" route of the game
            // does not find them loaded. They are only retained and loaded, what the pool route does first for every bundle.
            var assets = Singleton<Diz.Resources.IEasyAssets>.Instance;
            if (assets == null)
            {
                Plugin.LogError("Corpse: the asset loader (IEasyAssets) is missing.");
                return;
            }

            var paths = resources.Where(r => r != null).Select(r => r.path).Distinct().ToList();
            var task = EasyAssetsExtensions.RetainSeparateTask(assets, paths, null, System.Threading.CancellationToken.None);
            await task;
            var container = task.Result;
            await container.LoadingJob;
            Retained.Add(container);        }        catch (Exception e)
        {
            Plugin.LogError("Corpse: loading the body resources failed: " + e);
        }
    }
}

/// <summary>The bots the player shot (their profile ids), kept in a file so that the bodies stay marked in later raids.</summary>
internal static class Kills
{
    private static HashSet<string> _mine;

    private static string File => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "FireWorx-PRO.kills.txt");

    internal static HashSet<string> Mine
    {
        get
        {
            if (_mine == null)
            {
                try
                {
                    _mine = System.IO.File.Exists(File) ? new HashSet<string>(System.IO.File.ReadAllLines(File)) : new HashSet<string>();
                }
                catch (Exception)
                {
                    _mine = new HashSet<string>();
                }
            }

            return _mine;
        }
    }

    /// <summary>The bots of this raid that were snipers (Scav marksmen on the roofs): their bodies are not kept (author 2026-11-24).</summary>
    internal static readonly HashSet<string> Snipers = new HashSet<string>();

    internal static void Add(string profileId)
    {
        if (string.IsNullOrEmpty(profileId) || !Mine.Add(profileId))
        {
            return;
        }

        try
        {
            System.IO.File.AppendAllText(File, profileId + "\n");
        }
        catch (Exception)
        {
            // only the marking is lost
        }
    }
}

/// <summary>A bot that dies with the player as its last aggressor is one the player shot.</summary>
internal class PersistentKillPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player), "OnDead");
    }

    [PatchPostfix]
    private static void Postfix(Player __instance)
    {
        try
        {
            // Player.LastAggressor is not public
            if (__instance != null && !__instance.IsYourPlayer && __instance.Profile?.Info?.Settings?.Role == WildSpawnType.marksman)
            {
                Kills.Snipers.Add(__instance.ProfileId);
            }

            var aggressor = AccessTools.Field(typeof(Player), "LastAggressor")?.GetValue(__instance) as IPlayer;
            if (__instance != null && !__instance.IsYourPlayer && aggressor != null && aggressor.IsYourPlayer)
            {
                Kills.Add(__instance.ProfileId);
            }
        }
        catch (Exception)
        {
            // only the marking is lost
        }
    }
}

internal static class PersistentLoot
{
    private static GameWorld _savedFor;
    private static GameWorld _doorsFor;
    private static float _doorsAt;

    /// <summary>Once per raid, a few seconds after the player stands there: the kept door states of the map are put on the doors.</summary>
    internal static void Tick()
    {
        var world = Singleton<GameWorld>.Instance;
        if (Plugin.FikaHere || world == null || world.MainPlayer == null || ReferenceEquals(_doorsFor, world))
        {
            return; // with Fika only the host knows the whole world: nothing is kept for now
        }

        if (_doorsAt == 0f || !ReferenceEquals(_doorsWorld, world))
        {
            _doorsWorld = world;
            _doorsAt = Time.unscaledTime + 4f;
            return;
        }

        if (Time.unscaledTime < _doorsAt)
        {
            return;
        }

        _doorsFor = world;
        try
        {
            var map = world.LocationId?.ToLowerInvariant();
            if (string.IsNullOrEmpty(map))
            {
                return;
            }

            var reply = JObject.Parse(RequestHandler.PostJson("/pro/persistentloot/doors", new JObject { ["Map"] = map }.ToString(Newtonsoft.Json.Formatting.None)));
            VehicleFuel.Remember(reply["Cars"] as JArray);
            ProMarkers.Load(reply);
            var kept = (reply["Doors"] as JArray ?? new JArray()).ToDictionary(d => (string)d["Id"], d => d);
            if (kept.Count == 0)
            {
                return;
            }

            var set = 0;
            foreach (var (door, doorId) in Interactives())
            {
                if (!kept.TryGetValue(doorId, out var saved))
                {
                    continue;
                }

                var state = (EDoorState)(int)saved["State"];
                if (door.DoorState == state)
                {
                    continue;
                }

                door.SetInitialSyncState(new WorldInteractiveObject.InteractiveObjectStatusInfo(doorId, state, (float)saved["Angle"]));
                set++;
            }

            Plugin.Log("Persistent loot: " + set + " of " + kept.Count + " kept door state(s) of " + map + " put on the doors.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Persistent loot: setting the doors failed: " + e);
        }
    }

    private static GameWorld _doorsWorld;

    /// <summary>The doors and the lockable containers (safes) of the map with their ids: their state (open, shut, locked) is kept (author 2026-11-24, containers too).</summary>
    private static IEnumerable<(WorldInteractiveObject Object, string Id)> Interactives()
    {
        foreach (var door in UnityEngine.Object.FindObjectsOfType<Door>())
        {
            if (door != null && !string.IsNullOrEmpty(door.Id))
            {
                yield return (door, door.Id);
            }
        }

        foreach (var container in UnityEngine.Object.FindObjectsOfType<LootableContainer>())
        {
            if (container != null && !string.IsNullOrEmpty(container.Id))
            {
                yield return (container, container.Id);
            }
        }
    }

    private static JObject Vector(Vector3 v) => new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };

    /// <summary>
    /// An item that lies loose on the ground must not be inside a body or a container as well (found 2026-11-24: the weapon of a boss lay next to his body and in it again).
    /// The loose one stays; the item and what hangs on it are taken out of the other entries.
    /// </summary>
    private static void RemoveDoubles(JArray loot)
    {
        var loose = new HashSet<string>();
        foreach (JObject entry in loot)
        {
            if ((bool?)entry["IsContainer"] == true || entry["ProCorpse"] != null)
            {
                continue;
            }

            foreach (var item in entry["Items"] as JArray ?? new JArray())
            {
                loose.Add((string)item["_id"]);
            }
        }

        var removed = 0;
        foreach (JObject entry in loot)
        {
            if (!((bool?)entry["IsContainer"] == true || entry["ProCorpse"] != null))
            {
                continue;
            }

            var items = entry["Items"] as JArray ?? new JArray();
            var gone = new HashSet<string>(items.Select(i => (string)i["_id"]).Where(loose.Contains));
            for (var grew = true; grew && gone.Count > 0;)
            {
                grew = false;
                foreach (var item in items)
                {
                    var parent = (string)item["parentId"];
                    if (parent != null && gone.Contains(parent) && gone.Add((string)item["_id"]))
                    {
                        grew = true;
                    }
                }
            }

            if (gone.Count > 0)
            {
                foreach (var item in items.Where(i => gone.Contains((string)i["_id"])).ToList())
                {
                    item.Remove();
                    removed++;
                }
            }
        }

        if (removed > 0)
        {
            Plugin.Log("Persistent loot: " + removed + " item(s) lay loose and inside a body or container as well, taken out of the body or container.");
        }
    }

    internal static void Save(ExitStatus status)
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            if (Plugin.FikaHere || world == null || world.MainPlayer == null || ReferenceEquals(_savedFor, world))
            {
                return; // no raid, or this raid was sent already (Stop can be called twice), or Fika is there
            }

            _savedFor = world;
            var map = world.LocationId?.ToLowerInvariant();
            if (string.IsNullOrEmpty(map))
            {
                return;
            }

            var factory = Singleton<ItemFactory>.Instance;
            var loot = new JArray();
            var loose = 0;
            var containers = 0;
            // what the game has switched off by distance is not found in the scene, but it is still in the world: taken from the game's own list (2026-11-30: some 20 loose items were missing in what was kept)
            var hidden = new System.Collections.Generic.List<LootItem>();
            var known = world.LootItems?._iteration;
            for (var i = 0; known != null && i < known.Count; i++)
            {
                if (known[i] is LootItem l && l != null && !(l is Corpse) && l.Item != null && !l.gameObject.activeInHierarchy)
                {
                    hidden.Add(l);
                }
            }

            foreach (var item in UnityEngine.Object.FindObjectsOfType<LootItem>().Concat(hidden))
            {
                if (item == null || item.Item == null || item.GetType().Name.IndexOf("Corpse", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                var entry = new JObject
                {
                    ["Id"] = !string.IsNullOrEmpty(item.StaticId) ? item.StaticId : !string.IsNullOrEmpty(item.ItemId) ? item.ItemId : item.Item.Id.ToString(), // never empty: the game reads Id.Contains(..) when it restores loot
                    ["Position"] = Vector(item.transform.position),
                    ["Rotation"] = Vector(item.transform.eulerAngles),
                    ["Items"] = JArray.Parse(factory.TreeToFlatItems(new[] { item.Item }).ToJson()),
                    ["Root"] = item.Item.Id.ToString(),
                    ["IsContainer"] = false,
                    ["useGravity"] = true,
                    ["randomRotation"] = false,
                    ["IsAlwaysSpawn"] = false,
                    ["ProWhite"] = RollingLoot.Passing(item), // seen and unmarked: goes after some hours
                };
                // the empty ids of the array are left out (found 2026-11-24: an entry "" made the client refuse the whole loot list at the next raid start)
                var profiles = item.ValidProfiles?.Select(p => p.ToString()).Where(s => !string.IsNullOrEmpty(s)).ToList();
                if (profiles != null && profiles.Count > 0)
                {
                    entry["ValidProfiles"] = new JArray(profiles);
                }

                loot.Add(entry);
                loose++;
            }

            // finding aid: does the game hide loot at the end of the raid, so that it is missing in what is kept?
            var registry = world.LootItems?._iteration;
            if (registry != null)
            {
                var all = new System.Collections.Generic.List<LootItem>();
                for (var i = 0; i < registry.Count; i++)
                {
                    if (registry[i] is LootItem l && l != null && !(l is Corpse) && l.Item != null)
                    {
                        all.Add(l);
                    }
                }

                Plugin.Log("TEST persistent loot count: " + loose + " loose saved (" + hidden.Count + " of them switched off), the game knows " + all.Count + " - ok.");
            }

            foreach (var container in UnityEngine.Object.FindObjectsOfType<LootableContainer>(true))
            {
                var root = container?.ItemOwner?.RootItem;
                if (container == null || root == null || string.IsNullOrEmpty(container.Id) || container.GetType().Name.IndexOf("Corpse", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    continue;
                }

                loot.Add(new JObject
                {
                    ["Id"] = container.Id,
                    ["Position"] = Vector(container.transform.position),
                    ["Rotation"] = Vector(container.transform.eulerAngles),
                    ["Items"] = JArray.Parse(factory.TreeToFlatItems(new[] { root }).ToJson()),
                    ["Root"] = root.Id.ToString(),
                    ["IsContainer"] = true,
                    ["useGravity"] = false,
                    ["randomRotation"] = false,
                    ["IsAlwaysSpawn"] = false,
                });
                containers++;
            }

            // the bodies of dead bots: all the player shot, plus the 15 nearest others (the server applies the limit of its setting); first the ones the player shot
            var corpses = 0;
            var me = world.MainPlayer.Position;
            var bodies = UnityEngine.Object.FindObjectsOfType<Corpse>(true).Where(c => c != null && !RollingLoot.IsRemoved(c.gameObject) && c.Item != null && c.Customization != null && !Kills.Snipers.Contains(c.PlayerProfileID)).OrderBy(c => Vector3.Distance(c.transform.position, me)).ToList();
            foreach (var corpse in bodies.Where(c => Kills.Mine.Contains(c.PlayerProfileID)).Concat(bodies.Where(c => !Kills.Mine.Contains(c.PlayerProfileID))))
            {
                var customization = new JObject();
                foreach (var part in corpse.Customization)
                {
                    customization[part.Key.ToString()] = part.Value.ToString();
                }

                var bones = new JArray();
                foreach (var bone in corpse.TransformSyncs ?? new JsonType.TransformSync[0])
                {
                    bones.Add(new JObject
                    {
                        ["Position"] = Vector(bone.Position),
                        ["Rotation"] = new JObject { ["x"] = bone.Rotation.x, ["y"] = bone.Rotation.y, ["z"] = bone.Rotation.z, ["w"] = bone.Rotation.w },
                    });
                }

                loot.Add(new JObject
                {
                    ["Id"] = corpse.ItemId,
                    ["Position"] = Vector(corpse.transform.position),
                    ["Rotation"] = Vector(corpse.transform.eulerAngles),
                    ["Items"] = JArray.Parse(factory.TreeToFlatItems(new[] { corpse.Item }).ToJson()),
                    ["Root"] = corpse.Item.Id.ToString(),
                    ["IsContainer"] = false,
                    ["useGravity"] = false,
                    ["randomRotation"] = false,
                    ["Customization"] = customization,
                    ["Side"] = corpse.Side.ToString(),
                    ["Bones"] = bones,
                    ["CorpseProfileID"] = corpse.PlayerProfileID,
                    ["IsZombieCorpse"] = corpse.IsZombieCorpse,
                    ["ProCorpse"] = true,
                    ["ProMine"] = Kills.Mine.Contains(corpse.PlayerProfileID),
                    // searched and not marked: such a body of your own goes after some hours (rolling loot, author 2026-11-30)
                    ["ProSearched"] = SeenStore.Has("body:" + corpse.PlayerProfileID),
                    ["ProMarked"] = ProMarkers.User.Any(m => m.IsLoot && Vector3.Distance(m.Position, corpse.transform.position) <= ProMarkers.BodyReach),
                });
                corpses++;
            }

            // the doors: open, shut or locked, with the angle
            var doors = new JArray();
            foreach (var (door, doorId) in Interactives())
            {
                var info = door.GetStatusInfo(true);
                var state = (int)info.State;
                if ((state & (int)(EDoorState.Locked | EDoorState.Shut | EDoorState.Open)) == 0)
                {
                    continue;
                }

                doors.Add(new JObject { ["Id"] = doorId, ["State"] = state & (int)(EDoorState.Locked | EDoorState.Shut | EDoorState.Open), ["Angle"] = info.Angle,
                    ["KeyDoor"] = door is Door && !string.IsNullOrEmpty(door.KeyId), ["Locked"] = (state & (int)EDoorState.Locked) != 0 });
            }

            RemoveDoubles(loot);

            var clock = world.GameDateTime;
            var hours = clock == null ? 0d : Math.Max(0d, (clock.Calculate() - clock.StatedGameDateTime).TotalHours);
            var body = new JObject { ["Map"] = map, ["ElapsedHours"] = hours, ["Loot"] = loot, ["Doors"] = doors, ["Cars"] = VehicleFuel.Snapshot(), ["Markers"] = ProMarkers.Snapshot() }.ToString(Newtonsoft.Json.Formatting.None);
            var reply = RequestHandler.PostJson("/pro/persistentloot/save", body);
            BotPersistence.Save();
            Plugin.Log("Persistent loot: " + loose + " loose item(s), " + containers + " container(s) and " + corpses + " bot bodies and " + doors.Count + " door(s) and containers of " + map + " sent (" + (body.Length / 1024) + " KB, " + Math.Round(hours, 2) + " raid hours, " + status + "): " + (reply ?? "").Substring(0, Math.Min(80, (reply ?? "").Length)));
        }
        catch (Exception e)
        {
            Plugin.LogError("Persistent loot: sending the loot failed: " + e);
        }
    }
}