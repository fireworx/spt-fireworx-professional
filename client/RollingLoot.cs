using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using JsonType;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Rolling loot (author 2026-11-30, notes/PLAN-RollingLoot.md): in the running raid free loose loot places far from the player get new items from a fresh generation of the map, up to a share
/// of what a fresh map has. Nothing is ever taken away, so what the player laid down stays. Rooms behind doors with a key get new loot only when their door has been open long enough (the
/// server says which); that door is locked again first. Containers are not refilled yet.
/// </summary>
internal static class RollingLoot
{
    private const float RoomReach = 8f;     // loot this near to a door with a key counts as behind it (no better knowledge of rooms)
    private const float RoomHeight = 3f;
    private const float MarkerReach = 10f;  // around a Loot marker nothing is laid down
    private const int MostAtOnce = 400;      // one refill, laid down over many frames
    private const float PollSeconds = 120f;  // how often the server is asked whether something is due
    private const float FirstPollSeconds = 60f;

    private static GameWorld _world;
    private static float _next, _start;
    private static bool _busy;
    private static List<Door> _doors = new List<Door>();

    private static IEnumerable<LootItem> Registered(GameWorld world)
    {
        var list = world.LootItems?._iteration;
        for (var i = 0; list != null && i < list.Count; i++)
        {
            if (list[i] is LootItem item && item != null)
            {
                yield return item;
            }
        }
    }

    private const float DropReach = 3f; // how near to its body a thing must lie to go with it
    private static readonly List<LootItem> Thrown = new List<LootItem>(); // what the player threw in this raid

    internal static void NoteThrown(LootItem loot)
    {
        Thrown.RemoveAll(t => t == null);
        Thrown.Add(loot);
    }

    /// <summary>At the first search of a body: what it holds is told to the server, so that things thrown out of it can go with the body later (author 2026-11-30).</summary>
    internal static async void RememberBody(Corpse corpse)
    {
        try
        {
            var world = Singleton<GameWorld>.Instance;
            if (world == null || corpse.Item == null)
            {
                return;
            }

            var ids = corpse.Item.GetAllItems().Where(i => !ReferenceEquals(i, corpse.Item)).Select(i => (string)i.Id).ToList();
            var body = new JObject { ["Map"] = world.LocationId, ["Id"] = corpse.PlayerProfileID, ["Items"] = new JArray(ids) };
            await RequestHandler.PostJsonAsync("/pro/body/items", body.ToString(Newtonsoft.Json.Formatting.None));
        }
        catch (Exception e)
        {
            Plugin.LogError("Rolling loot: the things of a body could not be noted: " + e.Message);
        }
    }

    private static readonly List<GameObject> Removed = new List<GameObject>(); // the bodies taken out of this raid
    private static float _watchAt;

    // the game switches things on and off by distance: a removed body must not come back with that
    private static void KeepRemoved()
    {
        if (Removed.Count == 0 || Time.unscaledTime < _watchAt)
        {
            return;
        }

        _watchAt = Time.unscaledTime + 1f;
        Removed.RemoveAll(o => o == null);
        foreach (var body in Removed.Where(o => o.activeSelf))
        {
            body.SetActive(false);
            Plugin.Log("TEST rolling loot: a removed body was switched on again by the game, switched off - ok.");
        }
    }

    private static List<LootableContainer> Containers = new List<LootableContainer>();
    private static bool _filling;

    // once per raid: the containers, and what each holds before the player touches it; something else put in later makes it the player's
    private static void Watch(LootableContainer c)
    {
        var before = new HashSet<string>(c.ItemOwner.RootItem.GetAllItems().Select(i => (string)i.Id));
        c.ItemOwner.AddItemEvent += args =>
        {
            var me = Singleton<GameWorld>.Instance?.MainPlayer;
            if (!_filling && me != null && me.IsInventoryOpened && args.Item != null && !before.Contains(args.Item.Id))
            {
                SeenStore.Add("own:" + c.Id);
            }
        };
    }

    // each asked container is emptied and gets the content it has in the fresh map
    private static async Task Refill(GameWorld world, List<LootableContainer> asked, JArray fresh, List<Door> doors, HashSet<Door> locked)
    {
        if (asked.Count == 0 || fresh == null)
        {
            return;
        }

        var byId = fresh.OfType<JObject>().GroupBy(e => (string)e["Id"]).ToDictionary(g => g.Key, g => g.First());
        int filled = 0, items = 0;
        foreach (var c in asked)
        {
            if (filled >= MostAtOnce || !ReferenceEquals(world, Singleton<GameWorld>.Instance) || !Plugin.IsInRaid())
            {
                break;
            }

            await Task.Yield(); // one container a frame
            try
            {
                var at = c.transform.position;
                var room = doors.Where(d => Math.Abs(d.transform.position.y - at.y) <= RoomHeight && Vector2.Distance(new Vector2(d.transform.position.x, d.transform.position.z), new Vector2(at.x, at.z)) <= RoomReach).ToList();
                if (!byId.TryGetValue(c.Id, out var entry) || !(c.ItemOwner.RootItem is CompoundItem target) || (room.Count > 0 && !room.All(locked.Contains)))
                {
                    continue;
                }

                var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(entry["Items"].ToString().ParseJsonTo<FlatItem[]>(), true);
                if (tree.Items == null || !tree.Items.TryGetValue((string)entry["Root"], out var rootItem) || !(rootItem is CompoundItem source))
                {
                    continue;
                }

                var chosen = source.Grids.SelectMany(g => g.Items).ToList();
                var resources = chosen.SelectMany(i => i.GetAllItems()).SelectMany(x => x.Template.AllResources).ToArray();
                if (resources.Length > 0)
                {
                    await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local, resources, JobYieldPriority.General);
                }

                var added = 0;
                _filling = true;
                // emptied first (author 2026-11-30): what was left in it goes, the fresh content takes its place
                var emptied = 0;
                var kept = 0;
                foreach (var grid in target.Grids)
                {
                    foreach (var old in grid.Items.ToList())
                    {
                        if (WishKept(old))
                        {
                            kept++; // what is on the wishlist stays in the container (author 2026-12-03)
                            continue;
                        }

                        grid.Remove(old, false);
                        emptied++;
                    }
                }

                foreach (var item in chosen)
                {
                    var from = source.Grids.First(g => g.Items.Contains(item));
                    from.Remove(item, false);
                    if (target.Grids.Any(g => g.AddAnywhere(item, EErrorHandlingType.Ignore).Succeeded))
                    {
                        added++;
                    }
                }

                _filling = false;
                if (added > 0 || emptied > 0)
                {
                    LootMarkers.Refilled(c);
                    filled++;
                    items += added;
                }
            }
            catch (Exception e)
            {
                _filling = false;
                Plugin.Trace("Rolling loot: a container could not be filled: " + e.Message);
            }
        }

        Plugin.Log("TEST rolling loot: " + filled + " container(s) emptied and filled anew with " + items + " item(s) (" + asked.Count + " searched far away), " + _wishKept + " wished item(s) stayed - ok.");
    }

    private static int _wishKept;

    /// <summary>The item, or something in it, is on the wishlist: the renewal of the loot does not take it away.</summary>
    private static bool WishKept(Item item)
    {
        try
        {
            var manager = GamePlayerOwner.MyPlayer?.Profile?.WishlistManager;
            if (manager == null || item == null)
            {
                return false;
            }

            foreach (var part in item.GetAllItems())
            {
                if (manager.IsInWishlist(part.TemplateId.ToString(), false, out _))
                {
                    _wishKept++;
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // not wished
        }

        return false;
    }

    private static bool _setUp;
    private static float _setUpAt;

    internal static bool IsRemoved(GameObject body) => Removed.Contains(body);

    /// <summary>A loose thing that goes after some hours: seen (white), no quest item, not near a Loot marker (author 2026-11-30).</summary>
    internal static bool Passing(LootItem thing) => !(thing is Corpse) && thing.Item != null && !thing.Item.QuestItem && SeenStore.Has("item:" + thing.Item.Id) && !SeenStore.Has("keep:" + thing.Item.Id)
                                                  && !ProMarkers.User.Any(m => m.IsLoot && Vector3.Distance(m.Position, thing.transform.position) <= MarkerReach);

    // containers and doors once per raid, but not at its first moment: there the search found none (2026-11-30); the ones the game has switched off by distance count too
    private static void SetUp()
    {
        if (_setUp || _world == null || Time.unscaledTime < _setUpAt || !ReferenceEquals(_world, Singleton<GameWorld>.Instance) || !Plugin.IsInRaid())
        {
            return;
        }

        _setUpAt = Time.unscaledTime + 20f;
        if (Plugin.Instance != null)
        {
            Plugin.Instance.StartCoroutine(Note(_world));
        }
    }

    // the doors in one frame, the containers over the next ones (author 2026-12-05: it held the game for 0.3 s)
    private static System.Collections.IEnumerator Note(GameWorld world)
    {
        _doors = UnityEngine.Object.FindObjectsOfType<Door>(true).Where(d => d != null && !string.IsNullOrEmpty(d.KeyId)).ToList();
        yield return null;
        var found = UnityEngine.Object.FindObjectsOfType<LootableContainer>(true).Where(c => c != null && c.ItemOwner?.RootItem != null && !string.IsNullOrEmpty(c.Id)).ToList();
        var slice = System.Diagnostics.Stopwatch.StartNew();
        foreach (var container in found)
        {
            if (slice.Elapsed.TotalMilliseconds > 3.0)
            {
                yield return null;
                slice.Restart();
                if (!ReferenceEquals(world, _world))
                {
                    yield break;
                }
            }

            if (container != null)
            {
                Watch(container);
            }
        }

        if (ReferenceEquals(world, _world))
        {
            Containers = found;
            _setUp = Containers.Count > 0;
            Plugin.Log("TEST rolling loot: " + Containers.Count + " container(s) and " + _doors.Count + " door(s) with a key noted - ok.");
        }
    }

    internal static void Tick()
    {
        KeepRemoved();
        SetUp();
        if (_busy || Time.unscaledTime < _next)
        {
            return;
        }

        var world = Singleton<GameWorld>.Instance;
        if (world == null || !Plugin.IsInRaid() || !Plugin.RollingLootOn || string.Equals(world.LocationId, "hideout", StringComparison.OrdinalIgnoreCase))
        {
            _next = Time.unscaledTime + 5f;
            return;
        }

        if (!ReferenceEquals(world, _world))
        {
            _world = world;
            _start = Time.unscaledTime;
            _next = Time.unscaledTime + FirstPollSeconds;
            Removed.Clear();
            Thrown.Clear();
            Containers = new List<LootableContainer>();
            _doors = new List<Door>();
            _setUp = false;
            _setUpAt = Time.unscaledTime + 20f;
            return;
        }

        _next = Time.unscaledTime + PollSeconds;
        Roll(world);
    }

    private static async void Roll(GameWorld world)
    {
        _busy = true;
        try
        {
            var clock = world.GameDateTime;
            var hours = clock == null ? 0d : Math.Max(0d, (clock.Calculate() - clock.StatedGameDateTime).TotalHours);
            // bodies that were searched and have no Loot marker, shot by the player or not (author 2026-11-30): the server says which have lain long enough
            var searched = Registered(world).OfType<Corpse>()
                .Where(b => b.gameObject.activeInHierarchy && SeenStore.Has("body:" + b.PlayerProfileID)
                            && !ProMarkers.User.Any(m => m.IsLoot && Vector3.Distance(m.Position, b.transform.position) <= ProMarkers.BodyReach))
                .ToList();
            var ask = new JObject { ["Map"] = world.LocationId, ["RaidHours"] = hours, ["Searched"] = new JArray(searched.Select(b => b.PlayerProfileID)) };
            // the searched containers far away that hold nothing of the player: filled anew when their refill is due
            var due2 = world.MainPlayer != null
                ? Containers.Where(c => c != null && SeenStore.Has(c.Id) && !SeenStore.Has("own:" + c.Id) && Vector3.Distance(c.transform.position, world.MainPlayer.Position) > Plugin.RollingLootDistance).ToList()
                : new List<LootableContainer>();
            ask["Containers"] = new JArray(due2.Select(c => c.Id));
            ask["RefillHours"] = Plugin.LooseRefillHours;
            ask["ContainerHours"] = Plugin.ContainerRefillHours;
            var white = Registered(world).Where(Passing).ToList();
            ask["Loose"] = new JArray(white.Select(l => (string)l.Item.Id));
            var answer = await RequestHandler.PostJsonAsync("/pro/rolling/pool", ask.ToString(Newtonsoft.Json.Formatting.None));
            var reply = await Task.Run(() => JObject.Parse(answer)); // hundreds of places: not on the thread of the game
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Rolling loot: " + reply["Error"]);
                return;
            }

            var player = world.MainPlayer;
            if (player == null || !ReferenceEquals(world, Singleton<GameWorld>.Instance) || !Plugin.IsInRaid())
            {
                return;
            }

            if ((bool?)reply["Fuel"] ?? false)
            {
                VehicleFuel.Renew();
            }

            // seen things left lying whose time is over, only far from the player
            var old = new HashSet<string>((reply["LooseGone"] as JArray ?? new JArray()).Select(x => (string)x));
            var thrownAway = 0;
            foreach (var thing in white.Where(l => l != null && l.Item != null && old.Contains(l.Item.Id) && Passing(l) && !WishKept(l.Item) && Vector3.Distance(l.transform.position, player.Position) > Plugin.RollingLootDistance))
            {
                world.DestroyLoot(thing);
                thrownAway++;
            }

            if (old.Count > 0)
            {
                Plugin.Log("TEST rolling loot: " + thrownAway + " seen loose thing(s) removed in the raid (" + old.Count + " over their time) - ok.");
            }

            var here = player.Position;
            var far = (float)Plugin.RollingLootDistance;
            var refill = (bool?)reply["Refill"] ?? false;
            var containerRefill = (bool?)reply["ContainerRefill"] ?? false;
            var count = (int?)reply["Count"] ?? 0; // the loose places of the fresh map; 0 while no refill is due
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var due = new HashSet<string>((reply["Due"] as JArray ?? new JArray()).Select(x => (string)x));

            // doors with a key: the ones that are due are locked again, only far from the player; only then their room may get loot
            var doors = _doors.Where(d => d != null).ToList();
            var locked = new HashSet<Door>();
            foreach (var door in doors.Where(d => due.Contains(d.Id) && Vector3.Distance(d.transform.position, here) > far && d.DoorState != EDoorState.Locked))
            {
                door.SetInitialSyncState(new WorldInteractiveObject.InteractiveObjectStatusInfo(door.Id, EDoorState.Locked, door.CloseAngle));
                locked.Add(door);
            }

            // what lies loose: the game's own list of loot, without the bodies (a search of the whole scene found thousands of other things and cost a tenth of a second)
            var loose = Registered(world).Where(l => !(l is Corpse) && l.Item != null && l.gameObject.activeInHierarchy).Select(l => l.transform.position).ToList();
            var need = Math.Min(MostAtOnce, count * Plugin.RollingLootPercent / 100 - loose.Count);
            var markers = ProMarkers.User.Where(m => m.IsLoot).Select(m => m.Position).ToList();
            var random = new System.Random();
            var free = new List<JObject>();
            foreach (var entry in (reply["Loot"] as JArray ?? new JArray()).OfType<JObject>())
            {
                var at = Vector(entry["Position"]);
                if (Vector3.Distance(at, here) <= far || Occupied(loose, at) || markers.Any(m => Vector3.Distance(m, at) <= MarkerReach))
                {
                    continue;
                }

                var room = doors.Where(d => Math.Abs(d.transform.position.y - at.y) <= RoomHeight && Vector2.Distance(new Vector2(d.transform.position.x, d.transform.position.z), new Vector2(at.x, at.z)) <= RoomReach).ToList();
                if (room.Count > 0 && !room.All(locked.Contains))
                {
                    continue; // behind a door with a key: only right after that door was locked again
                }

                free.Add(entry);
            }

            // bodies whose time is over leave the raid, only far from the player (switched off, not destroyed: the game still knows the dead)
            var gone = new HashSet<string>((reply["Gone"] as JArray ?? new JArray()).Select(x => (string)x));
            var removed = 0;
            var drops = 0;
            foreach (var body in searched.Where(b => b != null && gone.Contains(b.PlayerProfileID) && !WishKept(b.Item) && Vector3.Distance(b.transform.position, here) > far))
            {
                ProMarkers.Bodies.RemoveAll(m => Vector3.Distance(m.Position, body.transform.position) <= ProMarkers.BodyReach);
                body.gameObject.SetActive(false);
                Removed.Add(body.gameObject);
                removed++;
                // what came out of this body and lies next to it goes with it
                var held = new HashSet<string>((reply["Dropped"]?[body.PlayerProfileID] as JArray ?? new JArray()).Select(x => (string)x));
                var matches = Registered(world).Concat(Thrown.Where(t => t != null)).Distinct().Where(l => !(l is Corpse) && l.Item != null && held.Contains(l.Item.Id) && !WishKept(l.Item)).ToList();
                foreach (var thing in matches.Where(l => Vector3.Distance(l.transform.position, body.transform.position) <= DropReach))
                {
                    world.DestroyLoot(thing); // really gone: a thing only switched off could be switched on again by the culling of the game
                    drops++;
                }

                Plugin.Log("TEST rolling loot: body held " + held.Count + " item(s), " + matches.Count + " of them lie loose" + (matches.Count > 0 ? " (distances " + string.Join(", ", matches.Take(8).Select(l => Vector3.Distance(l.transform.position, body.transform.position).ToString("0.0"))) + " m, active " + matches.Count(l => l.gameObject.activeInHierarchy) + ")" : "") + " - ok.");
            }

            if (removed > 0)
            {
                ProMarkers.Refreshed();
                Plugin.Log("TEST rolling loot: " + removed + " body(ies) removed in the raid (" + gone.Count + " over their time), " + drops + " loose thing(s) of theirs with them - ok.");
            }

            if (containerRefill)
            {
                Plugin.Log("TEST rolling loot: container refill, " + Containers.Count + " container(s) of the raid, " + due2.Count + " searched far away - ok.");
                await Refill(world, due2, reply["Containers"] as JArray, doors, locked);
            }

            // how much of it is wished: to see whether the wishlist boost of the generation is too strong (author 2026-11-30)
            var wishlist = player.Profile?.WishlistManager;
            bool Wished(JObject entry) => wishlist != null && (entry["Items"] as JArray ?? new JArray()).Any(i => wishlist.IsInWishlist((string)i["_tpl"], false, out _));
            var offered = (reply["Loot"] as JArray ?? new JArray()).OfType<JObject>().Count(Wished);
            var wished = 0;

            var spent = watch.ElapsedMilliseconds;
            var laid = 0;
            foreach (var entry in free.OrderBy(_ => random.Next()))
            {
                if (laid >= need || !ReferenceEquals(world, Singleton<GameWorld>.Instance) || !Plugin.IsInRaid())
                {
                    break;
                }

                var place = Vector(entry["Position"]);
                if (!Occupied(loose, place) && await Lay(world, entry))
                {
                    loose.Add(place); // two places of the fresh map can lie close together
                    laid++;
                    wished += Wished(entry) ? 1 : 0;
                    await Task.Yield(); // one a frame
                }
            }

            if (!refill)
            {
                return;
            }

            Plugin.Log("TEST rolling loot: " + laid + " item(s) laid down (loose " + loose.Count + " of " + count + " fresh, wanted " + Math.Max(0, need) + ", free places " + free.Count + "), " + locked.Count + " locked door(s) closed again, "
                       + due.Count + " due, wished: " + wished + " of the laid, " + offered + " of " + count + " places of the fresh map, " + Mathf.RoundToInt((Time.unscaledTime - _start) / 60f) + " min in the raid, " + spent + " ms to prepare - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Rolling loot: " + e);
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>Something lies there already: within 1.2 m on the floor plan and from 2 m below to 0.5 m above (what fell off a shelf still fills its place), so nothing piles up.</summary>
    private static bool Occupied(List<Vector3> loose, Vector3 at) =>
        loose.Any(p => at.y - p.y < 2f && p.y - at.y < 0.5f && (p.x - at.x) * (p.x - at.x) + (p.z - at.z) * (p.z - at.z) < 1.44f);

    private static Vector3 Vector(JToken v) => new Vector3((float?)v?["x"] ?? 0f, (float?)v?["y"] ?? 0f, (float?)v?["z"] ?? 0f);

    private static async Task<bool> Lay(GameWorld world, JObject entry)
    {
        try
        {
            var flat = entry["Items"].ToString().ParseJsonTo<FlatItem[]>();
            var root = (string)entry["Root"];
            var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(flat, true);
            if (tree.Items == null || !tree.Items.TryGetValue(root, out var item) || item == null)
            {
                return false;
            }

            var resources = item.GetAllItems().SelectMany(x => x.Template.AllResources).ToArray();
            if (resources.Length > 0)
            {
                await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local, resources, JobYieldPriority.General);
            }

            if (!ReferenceEquals(world, Singleton<GameWorld>.Instance))
            {
                return false;
            }

            world.SpawnLootItem(new JsonLootItem
            {
                Id = item.Id,
                Position = Vector(entry["Position"]),
                Rotation = Vector(entry["Rotation"]),
                Item = item,
                useGravity = (bool?)entry["useGravity"] ?? false,
                randomRotation = (bool?)entry["randomRotation"] ?? false,
            }, true);
            return true;
        }
        catch (Exception e)
        {
            Plugin.Trace("Rolling loot: one item could not be laid down: " + e.Message);
            return false;
        }
    }
}
