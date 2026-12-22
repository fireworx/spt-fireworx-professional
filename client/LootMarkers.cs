using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

using Grid = EFT.InventoryLogic.Grid;

namespace Professional;

/// <summary>
/// Loot as small squares (author 2026-11-28, replaces the outlines of the fork of Breakout Outlines; written anew): bodies up to 40 m, containers up to 10 m, loose loot up to 5 m, only where the player
/// can see the place (a wall in the way hides it). Colours: yellow not searched, white searched, red a wishlist item (inside), turquoise a quest item. What the player searched is kept by the server per map
/// (<see cref="SeenStore"/>); a body counts as searched when something of its gear was searched, a loose item when the player pointed at it (that also gives the experience of the Search skill once).
/// </summary>
internal static class LootMarkers
{
    private const float BodyDistance = 40f, ContainerDistance = 10f, LooseDistance = 5f;
    private static readonly Color Yellow = new Color(1f, 0.85f, 0.1f), White = new Color(1f, 1f, 1f), Red = new Color(1f, 0.15f, 0.15f), Turquoise = new Color(0.15f, 0.9f, 0.85f);
    internal static Color QuestColour => Turquoise;

    internal static void QuestsChanged()
    {
        QuestState.Clear();
        LoadQuestTemplates();
    }

    private sealed class Mark
    {
        public int Id;
        public Vector3 Point;
        public Color Color;
        public float Limit;
        /// <summary>A quest item to pick up: an upside-down triangle, seen from farther away.</summary>
        public bool Triangle;
        public bool Bag; // marked with MARK LOOT: the golden backpack
    }

    private const float QuestItemDistance = 40f;

    private static GameWorld _world;
    // containers: found with a box around the player on the layer of the interactive things (as AmandsSense does it), kept for the raid; no search of the whole scene
    private static readonly Dictionary<int, LootableContainer> Found = new Dictionary<int, LootableContainer>();
    private static readonly Dictionary<int, LootableContainer> ByCollider = new Dictionary<int, LootableContainer>();
    private static readonly Collider[] Buffer = new Collider[256];
    private static int _interactiveMask = -1;
    private static bool _fallbackDone;
    private static float _foundLogged;
    private static readonly HashSet<Player> SeenPlayers = new HashSet<Player>();
    private static readonly HashSet<int> SearchedNow = new HashSet<int>();
    private static readonly Dictionary<int, (float At, bool Loot, bool Wish)> ContainerState = new Dictionary<int, (float, bool, bool)>();
    private static readonly Dictionary<int, Bounds> ContainerBounds = new Dictionary<int, Bounds>();
    private static readonly Dictionary<int, (float At, bool Blocked)> Sight = new Dictionary<int, (float, bool)>();
    private static List<Mark> _marks = new List<Mark>();

    /// <summary>Where the quest items to pick up are marked (the triangles): a quest zone around one of them shows no marker of its own (author 2026-12-13).</summary>
    internal static List<Vector3> QuestItemSpots() => _marks.Where(m => m.Triangle).Select(m => m.Point).ToList();
    private static float _scanAt, _pointAt, _questAt, _stateLogged = -100f, _errorLogged = -100f;
    private static HashSet<string> _questTemplates = new HashSet<string>();
    private static IPlayerSearchController _hooked;
    private static int _mask = -1;

    private static bool InRaid(out Player player)
    {
        player = null;
        var world = Singleton<GameWorld>.Instance;
        if (world == null || !Plugin.IsInRaid() || world.MainPlayer == null || !Il2.RaidRunning(Singleton<AbstractGame>.Instance?.Status ?? GameStatus.Stopped))
        {
            return false;
        }

        if (!Il2.Same(world, _world))
        {
            _world = world;
            Found.Clear();
            ByCollider.Clear();
            _fallbackDone = false;
            SeenPlayers.Clear();
            Bones.Clear();
            SearchedNow.Clear();
            Renewed.Clear();
            ContainerState.Clear();
            ContainerBounds.Clear();
            Sight.Clear();
            _marks = new List<Mark>();
            _hooked = null;
            _scanAt = _pointAt = _questAt = 0f;
        }

        player = world.MainPlayer;
        return true;
    }

    private static object _questWorld;

    internal static void Tick()
    {
        try
        {
            var inRaid = InRaid(out var player);
            if (Time.unscaledTime - _stateLogged > 30f && Plugin.IsInRaid())
            {
                // 2026-12-08: all loot markers were gone in a raid without any error, the state is written every 30 s in a raid
                _stateLogged = Time.unscaledTime;
                var w = Singleton<GameWorld>.Instance;
                Plugin.Log("TEST loot markers state: on " + Plugin.LootMarkersOn + ", raid " + inRaid + " (world " + (w != null) + ", player " + (w?.MainPlayer != null) + ", game " + Singleton<AbstractGame>.Instance?.Status
                           + "), containers found " + Found.Count + ", bodies seen " + SeenPlayers.Count + ", marks " + _marks.Count + ".");
            }

            if (!Plugin.LootMarkersOn || !inRaid)
            {
                if (_marks.Count > 0)
                {
                    _marks = new List<Mark>();
                }

                return;
            }

            SeenStore.Tick(_world);
            HookSearch(player);
            if (Time.unscaledTime >= _pointAt)
            {
                _pointAt = Time.unscaledTime + 0.1f;
                PointCheck(player);
            }

            // the quests are asked for at the start of a raid and then only in the zones (every 30 s there): the server rebuilds the whole list of needs each time
            var firstOfRaid = !Il2.Same(_questWorld, Comfort.Common.Singleton<EFT.GameWorld>.Instance);
            if (Time.unscaledTime >= _questAt && (firstOfRaid || ZoneService.InZoneNow(player)))
            {
                _questAt = Time.unscaledTime + 30f;
                _questWorld = Comfort.Common.Singleton<EFT.GameWorld>.Instance;
                LoadQuestTemplates();
            }

            if (Time.unscaledTime >= _scanAt)
            {
                _scanAt = Time.unscaledTime + 0.3f;
                Scan(player);
            }
        }
        catch (Exception e)
        {
            if (Time.unscaledTime - _errorLogged > 30f)
            {
                _errorLogged = Time.unscaledTime;
                Plugin.LogError("Loot markers: " + e);
            }
        }
    }

    // the templates the active quests want (hand in, leave, find): from the server's needs list
    private static async void LoadQuestTemplates()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/needs");
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            QuestStock.Read(reply);
            var set = new HashSet<string>();
            foreach (var entry in reply["Quests"] as JArray ?? new JArray())
            {
                set.Add((string)entry["Tpl"]);
            }

            foreach (var quest in reply["QuestList"] as JArray ?? new JArray())
            {
                foreach (var entry in quest["Items"] as JArray ?? new JArray())
                {
                    set.Add((string)entry["Tpl"]);
                    foreach (var other in entry["Any"] as JArray ?? new JArray())
                    {
                        set.Add((string)other);
                    }
                }
            }

            _questTemplates = set;
        }
        catch (Exception)
        {
            // the next try follows
        }
    }

    /// <summary>Rounds loaded in a magazine or a chamber (author 2026-12-13: a shotgun with wished flechettes in it showed red): only loose rounds and packs make a marker red.</summary>
    private static bool Loaded(Item item) => item is Ammo && !(item.CurrentAddress is GridItemAddress);

    private static bool Wished(Player player, string template)
    {
        var wishlist = player.Profile?.WishlistManager;
        return wishlist != null && wishlist.IsInWishlist(template, false, out _);
    }

    /// <summary>A wished item anywhere in there, also a part on a weapon or something in a pack on a body (author 2026-11-29); looked at every two seconds.</summary>
    private static bool WishedAnywhere(Player player, int key, Func<IEnumerable<Item>> items)
    {
        if (ContainerState.TryGetValue(key, out var state) && Time.unscaledTime - state.At <= 2f)
        {
            return state.Wish;
        }

        var wish = false;
        try
        {
            wish = items().Any(i => i != null && !Loaded(i) && Wished(player, i.TemplateId));
        }
        catch (Exception)
        {
            // set up just now
        }

        ContainerState[key] = (Time.unscaledTime, true, wish);
        return wish;
    }

    private static readonly Dictionary<int, (float At, Color? Tint)> QuestState = new Dictionary<int, (float, Color?)>();

    /// <summary>Something an active quest asks for is in there (author 2026-12-05: containers, bots and loose loot show the quest colour, it wins over the wishlist red); looked at every two seconds.</summary>
    private static Color? QuestTint(int key, Func<IEnumerable<Item>> items)
    {
        if (QuestState.TryGetValue(key, out var state) && Time.unscaledTime - state.At <= 2f)
        {
            return state.Tint;
        }

        Color? tint = null;
        try
        {
            // turquoise as soon as one thing is still to be collected, purple when there is enough of all of them already
            var wanted = items().Where(i => i != null && (i.QuestItem || _questTemplates.Contains(i.TemplateId))).ToList();
            if (wanted.Count > 0)
            {
                tint = wanted.All(i => !i.QuestItem && QuestStock.Has(i.TemplateId)) ? QuestStock.Enough : Turquoise;
            }
        }
        catch (Exception)
        {
            // set up just now
        }

        QuestState[key] = (Time.unscaledTime, tint);
        return tint;
    }

    private static IEnumerable<Item> Lootable(InventoryEquipment equipment) => Enum.GetValues(typeof(EquipmentSlot)).Cast<EquipmentSlot>()
        .SelectMany(s => equipment.GetSlot(s)?.ContainedItem?.GetAllItems() ?? Enumerable.Empty<Item>());

    /// <summary>The body carries something wished: every slot counts, everything can be looted (author 2026-12-11).</summary>
    private static bool WishOn(Player player, Player body)
    {
        return WishedAnywhere(player, body.GetInstanceID(), () =>
        {
            var equipment = body.Profile.Inventory.Equipment;
            return Enum.GetValues(typeof(EquipmentSlot)).Cast<EquipmentSlot>()
                .SelectMany(s => equipment.GetSlot(s)?.ContainedItem?.GetAllItems() ?? Enumerable.Empty<Item>());
        });
    }

    // finding aid (author 2026-11-30): what makes a marker red, once per thing
    private static readonly HashSet<int> RedTold = new HashSet<int>();

    private static void TellRedBody(Player player, Player body)
    {
        try
        {
            var equipment = body.Profile.Inventory.Equipment;
            var found = Enum.GetValues(typeof(EquipmentSlot)).Cast<EquipmentSlot>()
                .SelectMany(s => (equipment.GetSlot(s)?.ContainedItem?.GetAllItems() ?? Enumerable.Empty<Item>()).Where(i => i != null && !Loaded(i) && Wished(player, i.TemplateId)).Select(i => i.ShortName.Localized() + " in " + s))
                .Take(6);
            Plugin.Log("TEST red marker: body of " + body.Profile.Nickname + ": " + string.Join(", ", found) + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Red marker: " + e.Message);
        }
    }

    private static void TellRedLoose(Player player, Item item, Vector3 position)
    {
        try
        {
            var above = Physics.Raycast(position + Vector3.up * 1.5f, Vector3.down, out var hit, 3f, LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain")) ? hit.point.y - position.y : 0f;
            var wished = string.Join(", ", item.GetAllItems().Where(i => !Loaded(i) && Wished(player, i.TemplateId)).Select(i => i.ShortName.Localized()).Take(4));
            Plugin.Log("TEST red marker: loose " + item.ShortName.Localized() + " (wished: " + wished + "), first floor from above lies " + above.ToString("0.00") + " m over it" + (above > 0.3f ? " (under the floor or covered)" : "") + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Red marker: " + e.Message);
        }
    }

    /// <summary>A container got new things: it is yellow again.</summary>
    internal static void Refilled(LootableContainer c)
    {
        SeenStore.Forget(c.Id);
        if (c.ItemOwner?.RootItem != null)
        {
            SeenStore.Forget("searched:" + c.ItemOwner.RootItem.Id); // filled anew: it has to be searched again
        }

        SearchedNow.Remove(c.GetInstanceID());
        ContainerState.Remove(c.GetInstanceID());
        Renewed.Add(c.GetInstanceID());
    }

    private static readonly HashSet<int> Renewed = new HashSet<int>(); // filled up in this raid and not looked into since

    // the game searches a container only once in a raid: a filled one counts as seen again when it is opened (author 2026-11-30: it stayed yellow)
    internal static void Opened(Item root)
    {
        foreach (var c in Found.Values)
        {
            if (c != null && Il2.Same(c.ItemOwner?.RootItem, root) && Renewed.Remove(c.GetInstanceID()))
            {
                SeenStore.Add(c.Id);
                SearchedNow.Add(c.GetInstanceID());
                ContainerState.Remove(c.GetInstanceID());
                Plugin.Log("TEST loot markers: a filled up container was looked into, white again - ok.");
                return;
            }
        }
    }

    /// <summary>
    /// A container or a body is shown in the PRO window (author 2026-12-02: the markers did not turn white any more): the game's own inventory screen did the searching, our window does not, so the window says it
    /// itself: the container is searched, the body counts as searched.
    /// </summary>
    internal static void OpenedInWindow(EFT.InventoryLogic.CompoundItem root)
    {
        try
        {
            if (root == null || _world == null)
            {
                return;
            }

            Opened(root);
            foreach (var c in Found.Values)
            {
                if (c != null && Il2.Same(c.ItemOwner?.RootItem, root))
                {
                    SeenStore.Add(c.Id);
                    SearchedNow.Add(c.GetInstanceID());
                    Plugin.Log("TEST loot markers: container shown in the window, marked as searched - ok.");
                    return;
                }
            }

            foreach (var corpse in UnityEngine.Object.FindObjectsOfType<Corpse>())
            {
                if (corpse == null || string.IsNullOrEmpty(corpse.PlayerProfileID))
                {
                    continue;
                }

                if (Il2.Same(corpse.Item, root) || (corpse.Item != null && corpse.Item.Id == root.Id) || Il2.Same(corpse.ItemOwner?.RootItem, root) || (corpse.ItemOwner?.RootItem != null && corpse.ItemOwner.RootItem.Id == root.Id))
                {
                    MarkBody(corpse);
                    Plugin.Log("TEST loot markers: body shown in the window, marked as searched - ok.");
                    return;
                }
            }

            Plugin.Log("Loot markers: what the window shows (" + root.ShortName.Localized() + ") is neither a known container nor a body.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Loot markers: the window's search: " + e.Message);
        }
    }

    // the figure's own point stays where it died while the body falls and slides away from it (author 2026-12-01: the marker lay a metre beside the body): the marker sits on a bone of the body
    private static readonly Dictionary<int, Transform> Bones = new Dictionary<int, Transform>();

    private static Vector3 OnBody(GameObject body, Vector3 root)
    {
        var key = body.GetInstanceID();
        if (!Bones.TryGetValue(key, out var bone) || bone == null)
        {
            var all = body.GetComponentsInChildren<Transform>(true);
            bone = all.FirstOrDefault(t => t.name.EndsWith("HumanSpine2", StringComparison.OrdinalIgnoreCase))
                   ?? all.FirstOrDefault(t => t.name.EndsWith("HumanPelvis", StringComparison.OrdinalIgnoreCase));
            Bones[key] = bone;
            Plugin.Log("TEST body marker: " + (bone == null ? "no bone found, at the figure's point" : "on " + bone.name + ", " + Vector3.Distance(bone.position, root).ToString("0.0") + " m from the figure's point") + " - ok.");
        }

        // a bone far from the figure's point is not believed (a body that is not set up yet)
        return bone != null && Vector3.Distance(bone.position, root) < 6f ? bone.position + Vector3.up * 0.35f : root + Vector3.up * 0.6f;
    }

    private static void Scan(Player player)
    {
        var here = player.Position;
        var marks = new List<Mark>();
        var deadAt = new List<Vector3>();

        // bodies: every player of the raid ever seen (the live list drops some corpses after death)
        var registered = _world.RegisteredPlayers;
        if (registered != null)
        {
            foreach (var other in registered)
            {
                if (other is Player p && !Il2.Same(p, player))
                {
                    SeenPlayers.Add(p);
                }
            }
        }

        SeenPlayers.RemoveWhere(p => p == null);
        foreach (var p in SeenPlayers)
        {
            var health = p.HealthController;
            if (health == null || health.IsAlive || p.Transform == null || !p.gameObject.activeInHierarchy) // switched off: removed by the rolling loot
            {
                continue;
            }

            var position = p.Transform.position;
            deadAt.Add(position);
            if (Vector3.Distance(here, position) > BodyDistance)
            {
                continue;
            }

            if (WishOn(player, p) && RedTold.Add(p.GetInstanceID()))
            {
                TellRedBody(player, p);
            }

            marks.Add(new Mark { Id = p.GetInstanceID(), Bag = ProMarkers.OfTarget("b:" + p.Profile?.Inventory?.Equipment?.Id) != null, Point = OnBody(p.gameObject, position), Color = QuestTint(p.GetInstanceID(), () => Lootable(p.Profile.Inventory.Equipment)) ?? (WishOn(player, p) ? Red : SeenStore.Has("body:" + p.ProfileId) ? White : Yellow), Limit = BodyDistance });
        }

        // containers
        FindContainersNear(here);
        // the containers marked with MARK LOOT: by their id
        var marked = new HashSet<int>(Found.Values.Where(c => c != null && ProMarkers.OfTarget("c:" + c.Id) != null).Select(c => c.GetInstanceID()));
        DropGoneMarkers();

        foreach (var c in Found.Values)
        {
            if (c == null || !c.gameObject.activeInHierarchy)
            {
                continue;
            }

            var position = c.transform.position;
            if (Vector3.Distance(here, position) > ContainerDistance + 2f)
            {
                continue;
            }

            var key = c.GetInstanceID();
            if (!ContainerState.TryGetValue(key, out var state) || Time.unscaledTime - state.At > 2f)
            {
                state = (Time.unscaledTime, HasLoot(c), WishInside(player, c));
                ContainerState[key] = state;
            }

            if (!state.Loot && !marked.Contains(key))
            {
                continue; // an empty container gets no marker (a marked one keeps it)
            }

            if (!ContainerBounds.TryGetValue(key, out var bounds))
            {
                var collider = c.GetComponentInChildren<Collider>();
                bounds = collider != null ? collider.bounds : new Bounds(position, Vector3.one * 0.5f);
                ContainerBounds[key] = bounds;
            }

            var searched = SearchedNow.Contains(key) || SeenStore.Has(c.Id);
            marks.Add(new Mark { Id = key, Point = bounds.center, Bag = marked.Contains(key), Color = marked.Contains(key) ? Red : QuestTint(key, () => c.ItemOwner?.RootItem?.GetAllItems().Where(i => !Il2.Same(i, c.ItemOwner.RootItem)) ?? Enumerable.Empty<Item>()) ?? (state.Wish ? Red : searched ? White : Yellow), Limit = ContainerDistance });
        }

        // loose loot
        var registry = _world.LootItems;
        var list = registry != null ? registry._iteration : null;
        if (list != null)
        {
            for (var i = 0; i < list.Count; i++)
            {
                var li = list[i];
                if (li == null || li.gameObject == null || !li.gameObject.activeInHierarchy)
                {
                    continue;
                }

                var position = li.transform.position;
                var away = Vector3.Distance(here, position);
                if (away > Mathf.Max(QuestItemDistance, BodyDistance))
                {
                    continue;
                }

                Item item;
                try
                {
                    item = li.Item;
                }
                catch (Exception)
                {
                    continue;
                }

                if (item == null || li.transform.root.GetComponent<Player>() != null || NearBody(position, deadAt))
                {
                    continue; // worn or carried by someone, or lying on a body
                }

                // a body restored from an earlier raid has no dead player behind it: it is marked like any body, not as loose loot (author 2026-11-30: red for what is in its secure container)
                if (Il2.Body(li) is Corpse corpse)
                {
                    if (away <= BodyDistance)
                    {
                        var equipment = item as InventoryEquipment;
                        var wished = equipment != null && WishedAnywhere(player, li.GetInstanceID(), () => Enum.GetValues(typeof(EquipmentSlot)).Cast<EquipmentSlot>()
                            .SelectMany(s => equipment.GetSlot(s)?.ContainedItem?.GetAllItems() ?? Enumerable.Empty<Item>()));
                        marks.Add(new Mark { Id = li.GetInstanceID(), Bag = ProMarkers.OfTarget("b:" + equipment?.Id) != null, Point = OnBody(li.gameObject, position), Color = (equipment != null ? QuestTint(li.GetInstanceID(), () => Lootable(equipment)) : null) ?? (wished ? Red : SeenStore.Has("body:" + corpse.PlayerProfileID) ? White : Yellow), Limit = BodyDistance });
                    }

                    continue;
                }

                Color color;
                var questTint = QuestTint(li.GetInstanceID(), () => item.GetAllItems()); // also something wanted inside it
                var quest = questTint != null;
                if (!quest && away > LooseDistance)
                {
                    continue;
                }

                if (quest)
                {
                    // a quest item to pick up: an upside-down triangle, up to 40 m
                    marks.Add(new Mark { Id = li.GetInstanceID(), Point = position + Vector3.up * 0.25f, Color = questTint.Value, Limit = QuestItemDistance, Triangle = true });
                    continue;
                }

                if (WishedAnywhere(player, li.GetInstanceID(), () => item.GetAllItems())) // also a wished part on a weapon
                {
                    color = Red;
                    if (RedTold.Add(li.GetInstanceID()))
                    {
                        TellRedLoose(player, item, position);
                    }
                }
                else
                {
                    color = SeenStore.Has("item:" + item.Id) ? White : Yellow;
                }

                marks.Add(new Mark { Id = li.GetInstanceID(), Point = position + Vector3.up * 0.25f, Color = color, Limit = LooseDistance });
            }
        }

        _marks = marks;
    }

    private static void FindContainersNear(Vector3 here)
    {
        if (_interactiveMask == -1)
        {
            _interactiveMask = LayerMask.GetMask("Interactive");
        }

        if (_interactiveMask == 0)
        {
            // no such layer in this version of the game: the scene is searched once (the old way)
            if (!_fallbackDone)
            {
                _fallbackDone = true;
                foreach (var c in SceneObjects.Containers(false))
                {
                    Found[c.GetInstanceID()] = c;
                }
            }

            return;
        }

        // SPT 5.0 (IL2CPP): the NonAlloc variant fills a copy of the array, not ours (no container was found): the call that gives the array back is used
        var found = Physics.OverlapBox(here, Vector3.one * (ContainerDistance + 2f), Quaternion.identity, _interactiveMask, QueryTriggerInteraction.Collide);
        var hits = found == null ? 0 : found.Length;
        for (var i = 0; i < hits; i++)
        {
            var collider = found[i];
            if (collider == null)
            {
                continue;
            }

            var id = collider.GetInstanceID();
            if (!ByCollider.TryGetValue(id, out var container))
            {
                container = collider.GetComponentInParent<LootableContainer>();
                ByCollider[id] = container;
            }

            if (container != null)
            {
                Found[container.GetInstanceID()] = container;
            }
        }

        if (Found.Count > 0 && Time.unscaledTime - _foundLogged > 60f)
        {
            _foundLogged = Time.unscaledTime;
            Plugin.Log("TEST loot markers: " + Found.Count + " container(s) found so far around the player (box search on the interactive layer) - ok.");
        }
    }

    private static bool NearBody(Vector3 position, List<Vector3> bodies)
    {
        for (var i = 0; i < bodies.Count; i++)
        {
            if ((bodies[i] - position).sqrMagnitude < 1.15f * 1.15f)
            {
                return true;
            }
        }

        return false;
    }

    // a container with something in it: a small item anywhere, or a gun, armour, vest or bag that lies in a grid of the container itself (they are containers too, so the old test took a weapon box with
    // only guns in it for empty, found 2026-11-28 at two weapon boxes); the structural items in the slots of a container (a PC's inner case) do not count by themselves
    private static bool HasLoot(LootableContainer c)
    {
        try
        {
            var root = c.ItemOwner?.RootItem;
            if (root == null)
            {
                return false;
            }

            foreach (var item in root.GetAllItems())
            {
                if (Il2.Same(item, root))
                {
                    continue;
                }

                if (!(item is CompoundItem) || item.Parent?.Container is Grid)
                {
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // set up just now
        }

        return false;
    }

    private static bool WishInside(Player player, LootableContainer c)
    {
        try
        {
            var wishlist = player.Profile?.WishlistManager;
            var root = c.ItemOwner?.RootItem;
            if (wishlist == null || root == null)
            {
                return false;
            }

            foreach (var item in root.GetAllItems())
            {
                if (!Il2.Same(item, root) && wishlist.IsInWishlist(item.TemplateId, false, out _))
                {
                    return true;
                }
            }
        }
        catch (Exception)
        {
            // set up just now
        }

        return false;
    }

    // a loose item the player points at counts as searched and gives the Search experience once (the share of a second and a half of searching)
    private static int _lookedId;
    private static float _lookedAt;

    // what the player looks at, if it is a container: why it has a marker or has not (a diagnosis, once for each container and every 20 s)
    private static void LookDiag(Player player)
    {
        if (!(player.InteractableObject is LootableContainer lc))
        {
            return;
        }

        var id = lc.GetInstanceID();
        if (id == _lookedId && Time.unscaledTime - _lookedAt < 20f)
        {
            return;
        }

        _lookedId = id;
        _lookedAt = Time.unscaledTime;
        try
        {
            var colliders = lc.GetComponentsInChildren<Collider>(true);
            var first = colliders.Length > 0 ? colliders[0] : null;
            var root = lc.ItemOwner?.RootItem;
            var all = root == null ? 0 : root.GetAllItems().Count(i => !Il2.Same(i, root));
            var leaves = root == null ? 0 : root.GetAllItems().Count(i => !Il2.Same(i, root) && !(i is CompoundItem));
            var mark = _marks.FirstOrDefault(m => m.Id == id);
            Plugin.Log("Loot markers: looking at container " + lc.name + " (id " + lc.Id + ", layer " + LayerMask.LayerToName(lc.gameObject.layer) + "): found=" + Found.ContainsKey(id) + ", items " + all + " (loot " + leaves + "), marked=" + (mark != null)
                + ", colliders " + colliders.Length + (first != null ? " (first " + first.GetType().Name + ", layer " + LayerMask.LayerToName(first.gameObject.layer) + ", trigger " + first.isTrigger + ", centre " + first.bounds.center + ", size " + first.bounds.size + ")" : "")
                + ", distance " + Vector3.Distance(player.Position, lc.transform.position).ToString("0.0") + " m" + (mark != null ? ", point " + mark.Point : "") + ".");
        }
        catch (Exception e)
        {
            Plugin.Trace("Loot markers (look): " + e.Message);
        }
    }

    private static void PointCheck(Player player)
    {
        LookDiag(player);
        if (!(player.InteractableObject is LootItem loot) || loot.Item == null || Il2.IsBody(loot))
        {
            return;
        }

        var key = "item:" + loot.Item.Id;
        if (SeenStore.Has(key))
        {
            return;
        }

        SeenStore.Add(key);
        SearchXpPatch.Bypass = true;
        try
        {
            player.Skills?.SearchAction?.Complete(1.5f);
        }
        finally
        {
            SearchXpPatch.Bypass = false;
        }

        Plugin.Log("Loot markers: loose item searched by pointing: " + loot.Item.ShortName.Localized() + " (search experience given).");
    }

    // what the player searched (the game tells it): a container, or the gear of a body
    private static void HookSearch(Player player)
    {
        var controller = player.SearchController;
        if (controller == null || Il2.Same(controller, _hooked))
        {
            return;
        }

        if (_hooked != null)
        {
            _hooked.OnItemSearched -= Searched;
        }

        _hooked = controller;
        _hooked.OnItemSearched += Searched;
        Plugin.Log("Loot markers: the search of the game is watched.");
    }

    private static void Searched(SearchableItem item)
    {
        try
        {
            if (item == null || _world == null)
            {
                return;
            }

            foreach (var c in Found.Values)
            {
                if (c != null && Il2.Same(c.ItemOwner?.RootItem, item))
                {
                    SeenStore.Add(c.Id);
                    SearchedNow.Add(c.GetInstanceID());
                    return;
                }
            }

            // the gear of a body (vest, backpack, pockets): the body counts as searched
            var gear = item.GetRootItem();
            var player = _world.MainPlayer;
            Corpse nearest = null;
            var nearestSquare = 36f; // within 6 m of the player
            foreach (var corpse in UnityEngine.Object.FindObjectsOfType<Corpse>())
            {
                if (corpse == null || string.IsNullOrEmpty(corpse.PlayerProfileID))
                {
                    continue;
                }

                if ((corpse.Item != null && (Il2.Same(corpse.Item, gear) || corpse.Item.Id == gear?.Id))
                    || (corpse.ItemOwner?.RootItem != null && (Il2.Same(corpse.ItemOwner.RootItem, gear) || corpse.ItemOwner.RootItem.Id == gear?.Id)))
                {
                    MarkBody(corpse);
                    return;
                }

                var square = (corpse.transform.position - player.Position).sqrMagnitude;
                if (square < nearestSquare)
                {
                    nearestSquare = square;
                    nearest = corpse;
                }
            }

            if (nearest != null && !(gear != null && gear.Id == player.Profile?.Inventory?.Equipment?.Id))
            {
                MarkBody(nearest);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Loot markers: search: " + e.Message);
        }
    }

    private static void MarkBody(Corpse corpse)
    {
        var profileId = corpse.PlayerProfileID;
        if (!SeenStore.Has("body:" + profileId))
        {
            SeenStore.Add("body:" + profileId); // the map shows it from now on (setting Map Hides Strangers' Bodies)
            ProMarkers.Refreshed();
            Plugin.Log("Loot markers: body searched: " + profileId);
            RollingLoot.RememberBody(corpse);
        }
    }

    /// <summary>"c:" + id for a container, "b:" + equipment id for a body, null for anything else.</summary>
    internal static string TargetOf(Item loot, out Vector3 at)
    {
        at = Vector3.zero;
        if (loot == null)
        {
            return null;
        }

        if (loot is InventoryEquipment)
        {
            foreach (var body in Bodies())
            {
                if (body.Id == loot.Id)
                {
                    at = body.At;
                    return "b:" + loot.Id;
                }
            }

            return null;
        }

        var container = SceneObjects.Containers(false).FirstOrDefault(c => c.ItemOwner?.RootItem?.Id == loot.Id);
        if (container == null)
        {
            return null;
        }

        at = container.transform.position;
        return "c:" + container.Id;
    }

    // every body there is: the dead players of this raid and the restored ones, which lie as loot
    private static IEnumerable<(string Id, Vector3 At)> Bodies()
    {
        foreach (var p in SeenPlayers)
        {
            if (p != null && p.HealthController != null && !p.HealthController.IsAlive && p.Profile?.Inventory?.Equipment != null && !RollingLoot.IsRemoved(p.gameObject))
            {
                yield return (p.Profile.Inventory.Equipment.Id, p.Transform.position);
            }
        }

        var list = _world?.LootItems?._iteration;
        for (var i = 0; list != null && i < list.Count; i++)
        {
            if (Il2.Body(list[i]) is Corpse corpse && corpse != null && corpse.Item != null && !RollingLoot.IsRemoved(corpse.gameObject))
            {
                yield return (corpse.Item.Id, corpse.transform.position);
            }
        }
    }

    private static GameWorld _markWorld;
    private static float _markCheckAt;
    private static readonly Dictionary<ProMarkers.Marker, int> Missing = new Dictionary<ProMarkers.Marker, int>();

    // a marked body that is gone (cleaned up) takes its marker with it. Not in the first minutes: the kept bodies are still being laid down then
    private static void DropGoneMarkers()
    {
        if (!Il2.Same(_markWorld, _world))
        {
            _markWorld = _world;
            _markCheckAt = Time.unscaledTime + 90f;
            Missing.Clear();
        }

        if (Time.unscaledTime < _markCheckAt)
        {
            return;
        }

        _markCheckAt = Time.unscaledTime + 5f;
        var loot = ProMarkers.User.Where(m => m.IsLoot).ToList();
        if (loot.Count == 0)
        {
            return;
        }

        var bodies = Bodies().ToList();
        var changed = false;
        foreach (var marker in loot)
        {
            if (string.IsNullOrEmpty(marker.Target))
            {
                // a marker from before it had an id: it takes the body or container at its place, or it goes
                var body = bodies.Where(b => Vector3.Distance(b.At, marker.Position) <= ProMarkers.BodyReach).OrderBy(b => Vector3.Distance(b.At, marker.Position)).FirstOrDefault();
                var container = SceneObjects.Containers(false).Where(c => Vector3.Distance(c.transform.position, marker.Position) <= ProMarkers.BodyReach)
                    .OrderBy(c => Vector3.Distance(c.transform.position, marker.Position)).FirstOrDefault();
                marker.Target = body.Id != null ? "b:" + body.Id : container != null ? "c:" + container.Id : "";
                if (marker.Target == "")
                {
                    ProMarkers.User.Remove(marker);
                    Plugin.Log("TEST loot marker: a marker with no container or body at its place is removed.");
                }

                changed = true;
                continue;
            }

            if (!marker.Target.StartsWith("b:", StringComparison.Ordinal) || bodies.Any(b => "b:" + b.Id == marker.Target))
            {
                Missing.Remove(marker);
                continue;
            }

            Missing.TryGetValue(marker, out var times);
            Missing[marker] = times + 1;
            if (times >= 2)
            {
                ProMarkers.User.Remove(marker);
                Missing.Remove(marker);
                changed = true;
                Plugin.Log("TEST loot marker: the marked body is gone, its marker too.");
            }
        }

        if (changed)
        {
            ProMarkers.Refreshed();
        }
    }

    private static bool Blocked(int id, Vector3 from, Vector3 to) => SightCheck.Blocked("l:" + id, from, to);

    public static void Draw()
    {
        if (Event.current.type != EventType.Repaint || _marks.Count == 0 || !Plugin.LootMarkersOn || Cursor.visible)
        {
            return;
        }

        var player = _world?.MainPlayer;
        if (player == null || player.IsInventoryOpened || player.HealthController == null || !player.HealthController.IsAlive)
        {
            return;
        }

        var camera = Camera.main;
        if (camera == null)
        {
            return;
        }

        var size = 11f * Screen.height / 1080f;
        var previous = GUI.color;
        var from = camera.transform.position;
        var here = player.Position;
        foreach (var mark in _marks)
        {
            if (Vector3.Distance(here, mark.Point) > mark.Limit + 1f)
            {
                continue;
            }

            var screen = Il2.ToScreen(camera, mark.Point);
            if (screen.z <= 0f || screen.x < 0f || screen.x > Screen.width || screen.y < 0f || screen.y > Screen.height || Blocked(mark.Id, from, mark.Point))
            {
                continue;
            }

            if (mark.Bag && Backpack() != null)
            {
                var wide = size * 2.4f;
                GUI.color = new Color(1f, 0.78f, 0.2f);
                GUI.DrawTexture(new Rect(screen.x - wide / 2f, Screen.height - screen.y - wide / 2f, wide, wide), Backpack(), ScaleMode.ScaleToFit, true);
                continue;
            }

            QuestMarkers.DrawShape(screen.x, Screen.height - screen.y, mark.Triangle ? size * 1.2f : size, mark.Color, mark.Triangle);
        }

        GUI.color = previous;
    }

    /// <summary>A body with a Loot marker next to it (the same reach the map takes).</summary>
    private static bool MarkedBody(Vector3 body) => ProMarkers.User.Any(m => m.IsLoot && Vector3.Distance(m.Position, body) <= ProMarkers.BodyReach);

    private static Texture2D _backpack;
    private static bool _backpackTried;

    /// <summary>The backpack picture of the map mod (Dynamic Maps), the one the Loot markers of the map have; without it the marker stays a red shape.</summary>
    private static Texture2D Backpack()
    {
        if (_backpackTried)
        {
            return _backpack;
        }

        _backpackTried = true;
        try
        {
            var file = System.IO.Path.Combine(global::BepInEx.Paths.PluginPath, "mpstark-dynamicmaps", "Markers", "backpack.png");
            if (System.IO.File.Exists(file))
            {
                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (texture.LoadImage(System.IO.File.ReadAllBytes(file))) // directly: by reflection with a byte array nothing is found under IL2CPP
                {
                    texture.hideFlags = HideFlags.HideAndDontSave;
                    _backpack = texture;
                }
            }

            Plugin.Log("TEST loot marker backpack: " + (_backpack != null ? "picture read - ok." : "no picture, the marker stays red."));
        }
        catch (Exception e)
        {
            Plugin.Trace("Loot marker backpack: " + e.Message);
        }

        return _backpack;
    }
}

/// <summary>
/// What the player has searched stays known between raids (author 2026-11-27): the ids of the containers ("item:" + id for loose items, "body:" + profile id for bodies) are kept by the server of the mod per map and
/// per profile, as long as the kept loot of the map stays. At the start of a raid they are loaded, new ones are sent every few seconds.
/// </summary>
internal static class SeenStore
{
    private static readonly HashSet<string> Known = new HashSet<string>();
    private static readonly List<string> Pending = new List<string>();
    private static object _forWorld;
    private static string _map = "";
    private static float _next;

    public static bool Has(string id) => !string.IsNullOrEmpty(id) && Known.Contains(id);

    /// <summary>Not searched any more (new things in it).</summary>
    public static void Forget(string id)
    {
        if (!string.IsNullOrEmpty(id) && Known.Remove(id))
        {
            Pending.Remove(id);
            RequestHandler.PostJsonAsync("/pro/seen/remove", JsonConvert.SerializeObject(new { Map = _map, Ids = new[] { id } }));
        }
    }

    public static void Add(string id)
    {
        if (!string.IsNullOrEmpty(id) && Known.Add(id))
        {
            Pending.Add(id);
        }
    }

    public static void Tick(GameWorld world)
    {
        if (world == null || string.IsNullOrEmpty(world.LocationId))
        {
            return;
        }

        try
        {
            if (!Il2.Same(world, _forWorld))
            {
                _forWorld = world;
                _map = world.LocationId;
                Known.Clear();
                Pending.Clear();
                var reply = JObject.Parse(RequestHandler.PostJson("/pro/seen/get", JsonConvert.SerializeObject(new { Map = _map })));
                foreach (var id in reply["Ids"] as JArray ?? new JArray())
                {
                    Known.Add((string)id);
                }

                Plugin.Log("Loot markers: " + Known.Count + " searched container(s), item(s) and bod(ies) of " + _map + " known from earlier raids.");
            }

            if (Pending.Count > 0 && Time.unscaledTime >= _next)
            {
                _next = Time.unscaledTime + 5f;
                var ids = new List<string>(Pending);
                Pending.Clear();
                RequestHandler.PostJsonAsync("/pro/seen/add", JsonConvert.SerializeObject(new { Map = _map, Ids = ids }));
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Loot markers: searched list: " + e.Message);
        }
    }
}
