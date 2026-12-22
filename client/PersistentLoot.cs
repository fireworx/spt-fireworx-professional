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
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Patching;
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
        var world = Singleton<GameWorld>.Instance;
        Plugin.Log("Persistent loot: the raid is being stopped (" + exitStatus + "), game world " + (world == null ? "gone" : "there") + ", player " + (world?.MainPlayer == null ? "gone" : "there") + ", map " + world?.LocationId + ".");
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
    private static bool Prefix(Il2CppSystem.Collections.Generic.List<string> customizationsData, ref Il2CppSystem.Threading.Tasks.Task __result)
    {
        var data = new List<string>();
        foreach (var s in customizationsData)
        {
            data.Add(s);
        }

        __result = Il2.BridgeTask(Load(data));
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
            var task = EasyAssetsExtensions.RetainSeparateTask(assets, Il2.ToList(paths), null, Il2CppSystem.Threading.CancellationToken.None);
            await task;
            var container = task.Result;
            await container.LoadingJob;
            Retained.Add(container);        }        catch (Exception e)
        {
            Plugin.LogError("Corpse: loading the body resources failed: " + e);
        }
    }
}

/// <summary>
/// What each kept body wore when it was saved, checked when the bodies are in the world again (author 2026-12-12: "die Leichen schmeissen beim Laden die Sachen ab, auch Weste, Rucksack"):
/// a slot that is empty now is named, with where its item lies (loose on the ground, in another body or container, gone).
/// </summary>
internal static class BodyCheck
{
    private static GameWorld _checked;

    private static string File(string map) => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "FireWorx-PRO.bodies." + map + ".json");

    internal static void Remember(string map, JArray loot)
    {
        try
        {
            var all = new JObject();
            foreach (var entry in loot.OfType<JObject>().Where(e => e["ProCorpse"] != null))
            {
                var root = (string)entry["Root"];
                var slots = new JObject();
                foreach (var item in entry["Items"] as JArray ?? new JArray())
                {
                    if ((string)item["parentId"] == root && (string)item["slotId"] != null && (string)item["slotId"] != "Dogtag" && (string)item["slotId"] != "Pockets" && (string)item["slotId"] != "SecuredContainer")
                    {
                        slots[(string)item["slotId"]] = new JArray((string)item["_id"], (string)item["_tpl"]);
                    }
                }

                all[(string)entry["CorpseProfileID"] ?? root] = new JObject { ["Slots"] = slots, ["Count"] = (entry["Items"] as JArray)?.Count ?? 0 };
            }

            System.IO.File.WriteAllText(File(map), all.ToString(Newtonsoft.Json.Formatting.None));
        }
        catch (Exception e)
        {
            Plugin.LogError("Body check: remembering the bodies failed: " + e.Message);
        }
    }

    /// <summary>Once per raid, when the loot is in the world.</summary>
    internal static void Check(GameWorld world)
    {
        if (world == null || Il2.Same(_checked, world))
        {
            return;
        }

        try
        {
            var map = world.LocationId?.ToLowerInvariant();
            if (string.IsNullOrEmpty(map) || !System.IO.File.Exists(File(map)))
            {
                return;
            }

            var kept = JObject.Parse(System.IO.File.ReadAllText(File(map)));
            var bodies = UnityEngine.Object.FindObjectsOfType<Corpse>(true).Where(c => c != null && c.Item != null && !string.IsNullOrEmpty(c.PlayerProfileID)).ToList();
            if (bodies.Count == 0)
            {
                return; // not in the world yet: again at the next noting
            }

            _checked = world;
            var found = 0;
            var whole = 0;
            var lost = new List<string>();
            foreach (var corpse in bodies)
            {
                if (!(kept[corpse.PlayerProfileID] is JObject was))
                {
                    continue;
                }

                found++;
                var now = new HashSet<string>(corpse.Item.GetAllItems().Select(i => i.Id.ToString()));
                var missing = new List<string>();
                foreach (var slot in (was["Slots"] as JObject ?? new JObject()).Properties())
                {
                    var id = (string)slot.Value[0];
                    if (now.Contains(id))
                    {
                        continue;
                    }

                    var where = "gone";
                    var there = world.FindItemById(id);
                    if (there != null && there.Succeeded && there.Value != null)
                    {
                        var parent = there.Value.Parent?.Container?.ParentItem;
                        where = parent == null ? "loose " + Mathf.RoundToInt(Vector3.Distance(corpse.transform.position, LooseAt(id) ?? corpse.transform.position)) + " m off" : "in " + parent.ShortName.Localized();
                    }

                    missing.Add(slot.Name + " " + ((string)slot.Value[1] + " ShortName").Localized() + " (" + where + ")");
                }

                if (missing.Count == 0)
                {
                    whole++;
                }
                else
                {
                    lost.Add(corpse.PlayerProfileID.Substring(Math.Max(0, corpse.PlayerProfileID.Length - 6)) + ": " + string.Join(", ", missing));
                }
            }

            Plugin.Log("TEST body check: " + found + " kept bod(ies) of " + map + " in the world, " + whole + " with all their gear" + (lost.Count > 0 ? ", " + lost.Count + " lost something - CHECK: " + string.Join(" | ", lost.Take(15)) : " - ok."));
        }
        catch (Exception e)
        {
            Plugin.LogError("Body check: " + e.Message);
        }
    }

    private static Vector3? LooseAt(string id)
    {
        foreach (var loose in UnityEngine.Object.FindObjectsOfType<LootItem>(true))
        {
            if (loose != null && loose.Item != null && loose.Item.Id.ToString() == id)
            {
                return loose.transform.position;
            }
        }

        return null;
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

            var aggressor = Acc.Of(typeof(Player), "LastAggressor")?.GetValue(__instance) as IPlayer;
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
        if (Plugin.FikaHere || world == null || world.MainPlayer == null || Il2.Same(_doorsFor, world))
        {
            return; // with Fika only the host knows the whole world: nothing is kept for now
        }

        if (_doorsAt == 0f || !Il2.Same(_doorsWorld, world))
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
        foreach (var door in SceneObjects.Doors(false))
        {
            if (door != null && !string.IsNullOrEmpty(door.Id))
            {
                yield return (door, door.Id);
            }
        }

        foreach (var container in SceneObjects.Containers(false))
        {
            if (container != null && !string.IsNullOrEmpty(container.Id))
            {
                yield return (container, container.Id);
            }
        }
    }

    /// <summary>
    /// A body is no loose item. SPT 5.0: "is Corpse" is never true on an interop object of the type LootItem, every body was kept as a loose item as well, and at the next raid its gear
    /// (the backpack) was taken out of the body and lay loose as "Default Inventory" (author 2026-12-08: "an Bots verschwinden die Rucksäcke").
    /// </summary>
    private static int _bodiesMissedByIs;

    private static bool IsBody(LootItem item)
    {
#if SPT5
        var body = Il2.IsBody(item);
        if (body && !(item is Corpse))
        {
            _bodiesMissedByIs++;
        }

        return body;
#else
        return item is Corpse || item.Item is EFT.InventoryLogic.InventoryEquipment;
#endif
    }

    private static JObject Vector(Vector3 v) => new JObject { ["x"] = v.x, ["y"] = v.y, ["z"] = v.z };

    /// <summary>
    /// An item that lies loose on the ground must not be inside a body or a container as well (found 2026-11-24: the weapon of a boss lay next to his body and in it again).
    /// The loose one stays; the item and what hangs on it are taken out of the other entries.
    /// </summary>
    private static void RemoveDoubles(JArray loot)
    {
        // a body keeps what it holds (author 2026-12-12: "die Leichen schmeissen beim Laden die Sachen ab"): the weapon of a dead bot is in the body and lies on the ground as the same item;
        // the loose one went and the body lost its weapon at every raid. Now the loose entry whose item is in a body goes.
        var inBodies = new HashSet<string>();
        foreach (JObject entry in loot)
        {
            if (entry["ProCorpse"] != null)
            {
                foreach (var item in entry["Items"] as JArray ?? new JArray())
                {
                    inBodies.Add((string)item["_id"]);
                }
            }
        }

        var keptInBody = new System.Collections.Generic.List<string>();
        foreach (var entry in loot.OfType<JObject>().Where(e => (bool?)e["IsContainer"] != true && e["ProCorpse"] == null && inBodies.Contains((string)e["Root"] ?? "")).ToList())
        {
            if (keptInBody.Count < 20)
            {
                var top = (entry["Items"] as JArray ?? new JArray()).FirstOrDefault(i => (string)i["_id"] == (string)entry["Root"]);
                keptInBody.Add(((string)top?["_tpl"] + " ShortName").Localized());
            }

            entry.Remove();
        }

        if (keptInBody.Count > 0)
        {
            Plugin.Log("TEST persistent loot: " + keptInBody.Count + " item(s) lay loose and in a body as well, the body keeps them: " + string.Join(", ", keptInBody) + " - ok.");
        }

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
        var tops = new System.Collections.Generic.List<string>();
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
                // what was taken out, by its top item and slot (2026-12-08: backpacks of bots seemed to go missing)
                foreach (var top in items.Where(i => gone.Contains((string)i["_id"]) && !gone.Contains((string)i["parentId"] ?? "")))
                {
                    if (tops.Count < 20)
                    {
                        tops.Add(((string)top["_tpl"] + " ShortName").Localized() + " in " + (string)top["slotId"]);
                    }
                }

                foreach (var item in items.Where(i => gone.Contains((string)i["_id"])).ToList())
                {
                    item.Remove();
                    removed++;
                }
            }
        }

        if (removed > 0)
        {
            Plugin.Log("Persistent loot: " + removed + " item(s) lay loose and inside a body or container as well, taken out of the body or container: " + string.Join(", ", tops) + ".");
        }
    }

    internal static void Save(ExitStatus status)
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            if (Plugin.FikaHere || world == null || world.MainPlayer == null || Il2.Same(_savedFor, world))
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
                if (known[i] is LootItem l && l != null && !IsBody(l) && l.Item != null && !l.gameObject.activeInHierarchy)
                {
                    hidden.Add(l);
                }
            }

            foreach (var item in UnityEngine.Object.FindObjectsOfType<LootItem>().Concat(hidden))
            {
                if (item == null || item.Item == null || IsBody(item))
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
                    if (registry[i] is LootItem l && l != null && !IsBody(l) && l.Item != null)
                    {
                        all.Add(l);
                    }
                }

                Plugin.Log("TEST persistent loot count: " + loose + " loose saved (" + hidden.Count + " of them switched off), the game knows " + all.Count + ", " + _bodiesMissedByIs + " body check(s) the plain type test would have missed - ok.");
                _bodiesMissedByIs = 0;
            }

            foreach (var container in SceneObjects.Containers(true))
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

            // the bodies of dead bots: all of them (author 2026-12-13: no limit, no distance); the server takes each away after Clean Up Hours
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
                    ["IsZombieCorpse"] = false, // SPT5 port: the flag is gone from the corpse class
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
            BodyCheck.Remember(map, loot);

            // SPT 5.0: the server's loot entry needs three more fields (IsAlwaysSpawn, IsGroupPosition, GroupPositions), else it refuses the whole list
            foreach (var entry in loot.OfType<JObject>())
            {
                entry["IsAlwaysSpawn"] ??= false;
                entry["IsGroupPosition"] ??= false;
                entry["GroupPositions"] ??= new JArray();
            }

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