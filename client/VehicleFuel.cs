using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// Fuel from the cars standing around: use the silicone tube from a quick slot next to a car (needs a silicone tube and a fuel tank with room
/// in what you carry). It runs for as many seconds as units are taken, the car holds a random small amount, and the fuel goes
/// into the tanks one after the other until the car is empty or the tanks are full. Cars are found by their door handles
/// (CarLock_Hand), the amount left is remembered for the raid.
/// </summary>
public static class VehicleFuel
{
    private const string Tube = "5d1b39a386f774252339976f";
    private static readonly string[] Tanks = ["5d1b371186f774253763a656", "5d1b36a186f7742523398433"]; // Expeditionary, Metal fuel tank
    private const float Reach = 3.5f;
    private const double Budget = 3.0; // ms of a frame for the search of the cars

    private sealed class Car
    {
        public Transform Root;
        public float Fuel;
        public string Key;
    }

    /// <summary>The fuel the cars had left at the end of the last raid on this map (kept by the server, like the loot): by the name and place of the car.</summary>
    private static readonly Dictionary<string, float> Remembered = new();
    private static bool _rememberedLoaded;
    private static float _rememberDeadline;

    /// <summary>Military vehicles hold more fuel than cars, construction vehicles and barrels too (by parts of their names, settings in the section Fuel).</summary>
    private static float FactorOf(string name)
    {
        bool Has(string words) => words.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Any(w => name.IndexOf(w.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
        if (Has(Plugin.SiphonMilitaryWords))
        {
            return Plugin.SiphonMilitaryFactor;
        }

        return Has(Plugin.SiphonHeavyWords) ? Plugin.SiphonHeavyFactor : 1f;
    }

    private static string KeyOf(Transform root) => root.name + "@" + Mathf.Round(root.position.x) + "," + Mathf.Round(root.position.z);

    /// <summary>The state of the cars for the server: those met in this raid, and those remembered from before that were not met.</summary>
    internal static Newtonsoft.Json.Linq.JArray Snapshot()
    {
        var all = new Dictionary<string, float>(Remembered);
        foreach (var car in Cars.Values)
        {
            if (!string.IsNullOrEmpty(car.Key))
            {
                all[car.Key] = car.Fuel;
            }
        }

        var list = new Newtonsoft.Json.Linq.JArray();
        foreach (var pair in all)
        {
            list.Add(new Newtonsoft.Json.Linq.JObject { ["Key"] = pair.Key, ["Fuel"] = pair.Value });
        }

        return list;
    }

    /// <summary>The kept state of the cars of this map arrived (the cars are created from it from now on).</summary>
    /// <summary>Every car of the raid gets a new amount the next time it is looked at, also the emptied ones (rolling loot).</summary>
    internal static void Renew()
    {
        Plugin.Log("TEST fuel: " + Cars.Count + " car(s) looked at and " + Remembered.Count + " kept amount(s) are rolled anew - ok.");
        Cars.Clear();
        Remembered.Clear();
    }

    internal static void Remember(Newtonsoft.Json.Linq.JArray cars)
    {
        Remembered.Clear();
        foreach (var car in cars ?? new Newtonsoft.Json.Linq.JArray())
        {
            Remembered[(string)car["Key"]] = (float)car["Fuel"];
        }

        _rememberedLoaded = true;
        Plugin.Log("Siphon: " + Remembered.Count + " car(s) with a kept amount of fuel.");
    }

    // what has been given to the tanks during this hold of the key, second by second (see Tick)
    private static int _given;
    private static float _filled;
    private static Car _active;

    private static readonly Dictionary<int, Car> Cars = new();
    private sealed class Spot
    {
        public Transform Root;
        public Bounds Box;
    }

    private static List<Spot> _spots;
    private static bool _searching;
    private static GameWorld _world;
    private static Car _near;
    private static float _nextLook;
    private static float _held;
    private static float _span;
    private static bool _busy;
    private static string _hint = "";
    private static Texture2D _white;

    /// <summary>
    /// The time to hold the key: the time (seconds per unit times the amount) times the 'Repair objective Time Multiplier' of the Plant Time Modifier mod
    /// (when it is installed, enabled and the option is on), so the time is set in one place like the game's repair actions.
    /// </summary>
    private static float Scaled(float seconds)
    {
        if (!Plugin.SiphonUsesPlantTime)
        {
            return seconds;
        }

        try
        {
            var info = Chainloader.PluginInfos.FirstOrDefault(p => p.Key.Equals("com.utjan.PlantTimeModifier", StringComparison.OrdinalIgnoreCase)).Value;
            var config = (info?.Instance as BepInEx.Unity.IL2CPP.BasePlugin)?.Config;
            if (config != null)
            {
                if (config.TryGetEntry<bool>(new BepInEx.Configuration.ConfigDefinition("Main Settings", "Enable Mod"), out var enabled) && !enabled.Value)
                {
                    return seconds;
                }

                if (config.TryGetEntry<float>(new BepInEx.Configuration.ConfigDefinition("Main Settings", "Repair objective Time Multiplier"), out var factor))
                {
                    return Mathf.Max(0.05f, seconds * factor.Value);
                }
            }
        }
        catch (Exception)
        {
            // without the other mod the plain time is used
        }

        return seconds;
    }

    private static bool _requested;
    private static float _unit, _nextCheck;

    /// <summary>
    /// The silicone tube used from a quick slot (author 2026-12-13: "I can bind the tube to a quick slot ... when I use the key on a car it should check that, reduced to that"): the siphon starts at the car
    /// looked at, or stops when it runs. Called by the quick slot patch; true = it was the tube, the game does nothing more with the key.
    /// </summary>
    internal static bool QuickSlot(Item item)
    {
        if (item == null || item.TemplateId.ToString() != Tube)
        {
            return false;
        }

        Request("the quick slot (game)");
        return true;
    }

    private static float _lastRequest;
    private static string _how = "";

    /// <summary>One press, however it came (the game's quick slot call and the key read here can both see the same press).</summary>
    private static void Request(string how)
    {
        if (Time.unscaledTime - _lastRequest < 0.4f)
        {
            return;
        }

        _lastRequest = Time.unscaledTime;
        _requested = true;
        _how = how;
        Plugin.Log("TEST siphon key: the tube was pressed (" + how + ") - ok.");
    }

    private static readonly (KeyCode Key, EBoundItem Slot)[] SlotKeys =
    {
        (KeyCode.Alpha4, EBoundItem.Item4), (KeyCode.Alpha5, EBoundItem.Item5), (KeyCode.Alpha6, EBoundItem.Item6), (KeyCode.Alpha7, EBoundItem.Item7),
        (KeyCode.Alpha8, EBoundItem.Item8), (KeyCode.Alpha9, EBoundItem.Item9), (KeyCode.Alpha0, EBoundItem.Item10),
    };

    /// <summary>A quick slot key pressed this frame that holds the tube (the game may not call its quick slot use for an item that is not used in the hands).</summary>
    private static bool TubeKey(Player player)
    {
        if (!Input.anyKeyDown)
        {
            return false;
        }

        foreach (var (key, slot) in SlotKeys)
        {
            if (Input.GetKeyDown(key))
            {
                var item = player.InventoryController?.Inventory?.FastAccess?.GetBoundItem(slot);
                return item != null && item.TemplateId.ToString() == Tube;
            }
        }

        return false;
    }

    /// <summary>
    /// Nothing is looked at while no siphon runs (author 2026-12-13: lag): the cars, the tube and the tanks are checked only when the quick slot of the tube is pressed. Then it runs by itself
    /// (no holding) until the car is empty, the tanks are full, you walk away or press again.
    /// </summary>
    public static void Tick()
    {
        var world = Singleton<GameWorld>.Instance;
        var player = world?.MainPlayer;
        if (!Plugin.SiphonEnabled || player == null || !Plugin.IsInRaid() || MessagesPanel.IsOpen)
        {
            Stop(false);
            _requested = false;
            _hint = "";
            return;
        }

        if (world != _world)
        {
            // a new raid: everything is forgotten
            _world = world;
            _spots = null;
            _searching = false;
            Cars.Clear();
            Remembered.Clear();
            _rememberedLoaded = false;
            _rememberDeadline = Time.time + 12f;
            Stop(false);
        }

        if (_spots == null)
        {
            Nearest(player); // starts the search of the cars a bit after the raid start, nothing else
        }

        // only the quick slot of the tube (author 2026-12-13: "without F, it runs over the quick slot")
        if (Cursor.lockState == CursorLockMode.Locked && TubeKey(player))
        {
            Request("the quick slot of the tube");
        }

        var pressed = _requested;
        _requested = false;
        if (_active == null)
        {
            _hint = "";
            if (!pressed || _busy)
            {
                return;
            }

            // the tube is pressed on purpose (no hint any more): the car need not be looked at straight, and when there is none it says so
            var car = Nearest(player, false);
            if (car == null)
            {
                var why = _spots == null ? "the cars of the map are still being searched" : !_rememberedLoaded && Time.time < _rememberDeadline ? "the kept fuel of the cars has not come yet" : "no car within " + Reach + " m";
                NotificationGate.Warn(_spots == null || (!_rememberedLoaded && Time.time < _rememberDeadline) ? "The cars are not ready yet, try again in a few seconds." : "No car close enough to siphon.");
                Plugin.Log("TEST siphon: pressed by " + _how + ", nothing started: " + why + " (" + (_spots?.Count ?? 0) + " car(s) on the map).");
                return;
            }

            if (car.Fuel <= 0.001f)
            {
                NotificationGate.Warn("This car has no fuel.");
                return;
            }

            if (!CanStart(player))
            {
                return;
            }

            // the carried tanks and the time are looked up once per siphon (author 2026-12-13: looking through all carried items for every unit made the siphoning lag)
            _tanks = Room(LocalTrade.CarriedItems(player)).Select(x => (x.Item, (ResourceComponent)x.Resource)).ToList();
            _unit = Mathf.Max(0.05f, Scaled(Plugin.SiphonSeconds));
            _span = Mathf.Max(0.3f, Mathf.Min(car.Fuel, _tanks.Sum(t => t.Tank.MaxResource - t.Tank.Value)) * _unit);
            _active = car;
            _near = car;
            _held = 0f;
            _nextCheck = Time.time + 0.5f;
            Plugin.Log("TEST siphon: started by " + _how + " at " + car.Root.name + " (" + Math.Round(car.Fuel, 1) + " units, " + _tanks.Count + " tank(s) with room, " + Math.Round(_span, 1) + " s) - ok.");
            return;
        }

        // running: pressed again, or walked away from the car - it stops, what was given stays
        if (pressed)
        {
            Stop(false);
            _hint = "";
            return;
        }

        if (Time.time >= _nextCheck)
        {
            _nextCheck = Time.time + 0.5f;
            if (_active.Root == null || Vector3.Distance(player.Transform.position, _active.Root.position) > Reach + 4f)
            {
                Stop(false);
                _hint = "";
                return;
            }
        }

        _held += Time.deltaTime;
        _hint = "Siphoning... (the tube's quick slot again to stop)";
        // every unit of time passed gives one unit of fuel to the tanks at once (author 2026-11-24): stopping early does not waste the time
        var due = Mathf.FloorToInt(_held / _unit);
        while (_given < due && _active.Fuel > 0.001f)
        {
            var got = Transfer(_active, 1f);
            if (got <= 0f)
            {
                break;
            }

            _given++;
            _filled += got;
        }

        if (_held >= _span)
        {
            var car = _active;
            _filled += Transfer(car, car.Fuel); // the rest of the unit that was not given yet
            var filled = _filled;
            _filled = 0f; // reported here, not again by Stop
            Stop(false);
            _hint = "";
            Report(car, filled);
        }
    }

    private static GUIStyle _hintStyle;

    public static void Draw()
    {
        if (string.IsNullOrEmpty(_hint))
        {
            return;
        }

        var width = 320f;
        var x = (Screen.width - width) / 2f;
        var y = Screen.height * 0.72f;
        // made once (author 2026-12-13: a new style in every OnGUI call while the hint was shown, the garbage of it held the game for half a second every few seconds)
        var style = _hintStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 18, fontStyle = FontStyle.Bold };
        GUI.color = Color.black;
        GUI.Label(new Rect(x + 1, y + 1, width, 28), _hint, style);
        GUI.color = Color.white;
        GUI.Label(new Rect(x, y, width, 28), _hint, style);
        if (_held > 0f)
        {
            _white ??= Texture2D.whiteTexture;
            GUI.color = new Color(0f, 0f, 0f, 0.6f);
            GUI.DrawTexture(new Rect(x, y + 30, width, 8), _white);
            GUI.color = new Color(0.9f, 0.75f, 0.2f, 0.95f);
            GUI.DrawTexture(new Rect(x, y + 30, width * Mathf.Clamp01(_held / _span), 8), _white);
            GUI.color = Color.white;
        }
    }

    /// <summary>
    /// The cars of the map: everything under VEHICLE/OFF (the drivable ones), plus cars found by their door handles
    /// (CarLock_Hand) or their body (car_housing_lod0, the wrecks). Each with the box of its parts.
    /// </summary>
    private static System.Collections.IEnumerator FindSpots(GameWorld world)
    {
        var roots = new Dictionary<int, Transform>();
        // the scenes are walked from their roots over many frames (author 2026-12-14: one search of every object of the scene held the game for 0.19 s at raid start)
        var walk = new Stack<Transform>();
        for (var n = 0; n < UnityEngine.SceneManagement.SceneManager.sceneCount; n++)
        {
            var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(n);
            if (scene.isLoaded)
            {
                foreach (var go in scene.GetRootGameObjects())
                {
                    if (go != null)
                    {
                        walk.Push(go.transform);
                    }
                }
            }
        }

        yield return null;
        var slice = System.Diagnostics.Stopwatch.StartNew();
        var frames = 1;
        while (walk.Count > 0)
        {
            if (slice.Elapsed.TotalMilliseconds > Budget)
            {
                yield return null;
                frames++;
                slice.Restart();
                if (!Il2.Same(world, _world))
                {
                    yield break;
                }
            }

            var t = walk.Pop();
            if (t == null)
            {
                continue;
            }

            for (var c = t.childCount - 1; c >= 0; c--)
            {
                walk.Push(t.GetChild(c));
            }

            Transform root = null;
            if (t.name == "CarLock_Hand")
            {
                root = t.parent?.parent;
            }
            else if (t.name == "car_housing_lod0")
            {
                root = t.parent;
            }
            else if (t.parent != null && t.parent.name == "OFF" && t.parent.parent != null && t.parent.parent.name == "VEHICLE")
            {
                root = t;
            }

            // no safe, locker or other container is a car (found 2026-11-24: a gun safe was siphoned: its lock handle is named like a car's)
            if (root != null && (root.GetComponentInChildren<LootableContainer>(true) != null || root.GetComponentInParent<LootableContainer>() != null
                || root.name.IndexOf("safe", StringComparison.OrdinalIgnoreCase) >= 0 || root.name.StartsWith("scontainer", StringComparison.OrdinalIgnoreCase)))
            {
                root = null;
            }

            if (root != null)
            {
                roots[root.GetInstanceID()] = root;
            }
        }

        var list = new List<Spot>();
        foreach (var root in roots.Values)
        {
            if (slice.Elapsed.TotalMilliseconds > Budget)
            {
                yield return null;
                frames++;
                slice.Restart();
                if (!Il2.Same(world, _world))
                {
                    yield break;
                }
            }

            if (root == null)
            {
                continue;
            }

            var box = new Bounds(root.position, Vector3.one);
            var first = true;
            foreach (var renderer in root.GetComponentsInChildren<Renderer>(true))
            {
                if (first)
                {
                    box = renderer.bounds;
                    first = false;
                }
                else
                {
                    box.Encapsulate(renderer.bounds);
                }
            }

            list.Add(new Spot { Root = root, Box = box });
        }

        if (Il2.Same(world, _world))
        {
            _spots = list;
            Plugin.Log("Siphon: " + list.Count + " car(s) found on this map (spread over " + frames + " frames).");
        }
    }

    private static Car Nearest(Player player, bool looked = true)
    {
        if (_spots == null)
        {
            // the cars are searched a bit after the raid start and over many frames (author 2026-12-05: it held the game for up to 0.8 s)
            if (!_searching && Time.time >= _rememberDeadline - 6f && Plugin.Instance != null)
            {
                _searching = true;
                Plugin.Instance.StartCoroutine(FindSpots(_world));
            }

            return null;
        }

        if (!_rememberedLoaded && Time.time < _rememberDeadline)
        {
            return null; // the kept amounts of fuel have not come yet: no car is made up before
        }

        var origin = player.Transform.position;
        var camera = Camera.main != null ? Camera.main.transform : null;
        Spot best = null;
        var bestDistance = Reach;
        foreach (var spot in _spots)
        {
            if (spot.Root == null || !spot.Root.gameObject.activeInHierarchy)
            {
                continue;
            }

            var near = spot.Box.ClosestPoint(origin);
            var distance = Vector3.Distance(near, origin);
            if (distance >= bestDistance)
            {
                continue;
            }

            // only a car that is looked at, so F next to something else is left alone
            if (looked && camera != null)
            {
                var toNear = (near - camera.position).normalized;
                var toCenter = (spot.Box.center - camera.position).normalized;
                if (Vector3.Dot(camera.forward, toNear) < 0.5f && Vector3.Dot(camera.forward, toCenter) < 0.7f)
                {
                    continue;
                }
            }

            bestDistance = distance;
            best = spot;
        }

        if (best == null)
        {
            return null;
        }

        var root = best.Root;
        var id = root.GetInstanceID();
        if (!Cars.TryGetValue(id, out var car))
        {
            var min = Mathf.Min(Plugin.SiphonMin, Plugin.SiphonMax);
            var max = Mathf.Max(Plugin.SiphonMin, Plugin.SiphonMax);
            // some cars simply have nothing left
            var none = UnityEngine.Random.value * 100f < Plugin.SiphonEmptyChance;
            var key = KeyOf(root);
            car = new Car { Root = root, Key = key, Fuel = Remembered.TryGetValue(key, out var kept) ? kept : none ? 0 : UnityEngine.Random.Range(min, max + 1) * FactorOf(root.name) };
            Cars[id] = car;
            Plugin.Trace("Siphon: " + root.name + " holds " + car.Fuel + " units.");
        }

        return car;
    }

    private static bool CanStart(Player player)
    {
        var items = LocalTrade.CarriedItems(player);
        if (!items.Any(i => i.TemplateId.ToString() == Tube))
        {
            NotificationGate.Warn("You need a silicone tube.");
            return false;
        }

        if (!Room(items).Any())
        {
            NotificationGate.Warn("You need a fuel tank with room left.");
            return false;
        }

        return true;
    }

    /// <summary>The carried fuel tanks that are not full, the fullest one first.</summary>
    private static List<(Item Item, object Resource, float Free)> Room(IEnumerable<Item> items)
    {
        var list = new List<(Item, object, float)>();
        foreach (var item in items)
        {
            if (!Tanks.Contains(item.TemplateId.ToString()))
            {
                continue;
            }

            var resource = item.Comp<ResourceComponent>();
            if (resource == null)
            {
                continue;
            }

            var free = resource.MaxResource - resource.Value;
            if (free > 0.01f)
            {
                list.Add((item, resource, free));
            }
        }

        return list.OrderBy(x => x.Item3).ToList();
    }

    /// <summary>Gives up to this much fuel from the car to the tanks that have room, one after the other. Returns what went in.</summary>
    private static List<(Item Item, ResourceComponent Tank)> _tanks = new();

    private static float Transfer(Car car, float amount)
    {
        var filled = 0f;
        try
        {
            foreach (var (item, component) in _tanks)
            {
                if (car.Fuel <= 0.001f || amount - filled <= 0.0001f)
                {
                    break;
                }

                var free = component.MaxResource - component.Value;
                if (free <= 0.01f || item.CurrentAddress == null)
                {
                    continue;
                }

                var add = Mathf.Min(free, car.Fuel, amount - filled);
                component.Value += add;
                car.Fuel -= add;
                filled += add;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Siphon failed: " + e);
        }

        return filled;
    }

    private static void Report(Car car, float filled)
    {
        if (filled <= 0f)
        {
            NotificationGate.Warn("The fuel tanks are full.");
            return;
        }

        Plugin.Log("Siphoned " + Math.Round(filled, 2) + " units from " + car.Root.name + ", " + Math.Round(car.Fuel, 2) + " left in the car.");
        NotificationGate.Message("Siphoned " + Math.Round(filled, 1) + " units of fuel" + (car.Fuel > 0.01f ? " (the car still has some)." : " (the car is empty)."));
    }
    private static void Stop(bool unused)
    {
        // let go early: what was given second by second stays in the tanks and is reported
        if (_filled > 0f && _active != null)
        {
            Report(_active, _filled);
        }

        _held = 0f;
        _given = 0;
        _filled = 0f;
        _active = null;
    }
}
