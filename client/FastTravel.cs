using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// Fast travel service at the traders: lists the maps with the number of transits it takes to get there from the current
/// map, the price and the time, and checks whether the carried roubles cover it. The price is
/// (grid cells of the tactical vest + the backpack) x rubles per cell x number of transits; every transit takes a set
/// number of hours on the raid clock. The map network, the price and the hours are set in the BepInEx menu.
/// </summary>
internal static class FastTravel
{
    private const string Roubles = "5449016a4bdc2d6f028b456f";

    private static readonly Dictionary<string, string> Names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["lighthouse"] = "Lighthouse", ["shoreline"] = "Shoreline", ["reserve"] = "Reserve", ["woods"] = "Woods",
        ["customs"] = "Customs", ["factory"] = "Factory", ["interchange"] = "Interchange", ["streets"] = "Streets of Tarkov",
        ["groundzero"] = "Ground Zero", ["laboratory"] = "Labs", ["labyrinth"] = "Labyrinth"
    };

    /// <summary>The game's location ids -> the names used in the map network.</summary>
    /// <summary>True while the add-on itself calls the game's transit method (that is no used transit point).</summary>
    internal static bool Teleporting;

    internal static string CurrentMap() => Key(Singleton<GameWorld>.Instance?.LocationId);

    internal static string Key(string locationId)
    {
        var id = (locationId ?? "").ToLowerInvariant();
        if (id.StartsWith("factory4")) return "factory";
        if (id.StartsWith("sandbox")) return "groundzero";
        switch (id)
        {
            case "bigmap": return "customs";
            case "rezervbase": return "reserve";
            case "tarkovstreets": return "streets";
            default: return id;
        }
    }

    // the ways of the server (author 2026-11-26): the transits of the admins make new links, a deleted way is taken off; ways are one-way unless both directions exist
    private static readonly HashSet<(string From, string To)> ServerLinks = new HashSet<(string, string)>();
    private static readonly HashSet<(string From, string To)> ServerRemoved = new HashSet<(string, string)>();

    /// <summary>A transit point of the server: the place where it leaves (X, Y, Z) and where the way ends on the other map (AX, AY, AZ) when there is a place.</summary>
    internal sealed class ServerPoint
    {
        public string From, To, Id;
        public Vector3 Position, Arrival;
        public bool HasArrival, Random;
    }

    internal static readonly List<ServerPoint> ServerPoints = new List<ServerPoint>();
    private static UnityEngine.Object _linksWorld;
    private static float _linksNext;

    internal static async System.Threading.Tasks.Task LoadServerLinks()
    {
        try
        {
            var reply = Newtonsoft.Json.Linq.JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/transit/links", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            ServerLinks.Clear();
            ServerRemoved.Clear();
            ServerPoints.Clear();
            foreach (var p in reply["Points"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
            {
                ServerPoints.Add(new ServerPoint
                {
                    Id = (string)p["Id"], From = (string)p["Map"], To = (string)p["Dest"], HasArrival = (bool?)p["HasArrival"] ?? false, Random = (bool?)p["Random"] ?? false,
                    Position = new Vector3((float?)p["X"] ?? 0f, (float?)p["Y"] ?? 0f, (float?)p["Z"] ?? 0f),
                    Arrival = new Vector3((float?)p["AX"] ?? 0f, (float?)p["AY"] ?? 0f, (float?)p["AZ"] ?? 0f),
                });
            }

            foreach (var l in reply["Links"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
            {
                ServerLinks.Add(((string)l["From"], (string)l["To"]));
            }

            foreach (var l in reply["Removed"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
            {
                ServerRemoved.Add(((string)l["From"], (string)l["To"]));
            }

            Plugin.Log("TEST fast travel links: " + ServerLinks.Count + " way(s) from the server, " + ServerRemoved.Count + " taken off - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Fast travel links: " + e.Message);
        }
    }

    /// <summary>Asks the server for the ways when a raid begins and every 5 minutes.</summary>
    internal static void Tick()
    {
        var world = Singleton<GameWorld>.Instance;
        if (world != null && !ReferenceEquals(world, _linksWorld)) // only at the start of a raid (author 2026-11-28: the network is fixed for a raid)
        {
            _linksWorld = world;
            _linksNext = Time.unscaledTime + 300f;
            _ = LoadServerLinks();
        }
    }

    /// <summary>The network of the ways: the transits of the server (the shipped ones and those of the admins), one way each, a way back only where a transit goes back (author 2026-11-26: the old network setting is gone).</summary>
    private static Dictionary<string, HashSet<string>> Network()
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        void Link(string a, string b)
        {
            if (!map.TryGetValue(a, out var set)) map[a] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            set.Add(b);
        }

        foreach (var (from, to) in ServerLinks)
        {
            Link(from, to); // one way: only the direction of the transit
        }

        foreach (var (from, to) in ServerRemoved)
        {
            if (map.TryGetValue(from, out var set))
            {
                set.Remove(to);
            }
        }

        return map;
    }

    /// <summary>All map keys of the network, for the debug menu.</summary>
    // the known maps and every map a transit of the server starts or ends on (a map from a mod too, author 2026-11-28)
    internal static IEnumerable<string> MapKeys() => Names.Keys.Concat(ServerPoints.SelectMany(p => new[] { p.From, p.To })).Concat(ServerLinks.SelectMany(l => new[] { l.From, l.To })).Where(k => !string.IsNullOrEmpty(k)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>Every transit between two maps once (a|b sorted), for the debug menu.</summary>
    internal static List<(string A, string B)> LinkPairs()
    {
        var result = new List<(string, string)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Network())
        {
            foreach (var other in pair.Value)
            {
                var a = string.CompareOrdinal(pair.Key.ToLowerInvariant(), other.ToLowerInvariant()) < 0 ? pair.Key.ToLowerInvariant() : other.ToLowerInvariant();
                var b = a == pair.Key.ToLowerInvariant() ? other.ToLowerInvariant() : pair.Key.ToLowerInvariant();
                if (seen.Add(a + "|" + b))
                {
                    result.Add((a, b));
                }
            }
        }

        return result.OrderBy(p => p.Item1).ThenBy(p => p.Item2).ToList();
    }

    /// <summary>The two maps are joined by a transit in the network.</summary>
    internal static bool Linked(string a, string b) => Network().TryGetValue(a, out var set) && set.Contains(b);

    /// <summary>The network the player knows: only maps he has been on, only transits he has used.</summary>
    private static Dictionary<string, HashSet<string>> KnownNetwork(string here)
    {
        var known = new HashSet<string>(Discovery.KnownMaps, StringComparer.OrdinalIgnoreCase) { here };
        return Network()
            .Where(p => known.Contains(p.Key))
            .ToDictionary(p => p.Key, p => new HashSet<string>(p.Value.Where(o => known.Contains(o) && Discovery.KnowsLink(p.Key, o)), StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>True when one of the maps can be reached from here over used transits (or here is one of them).</summary>
    internal static bool Reaches(IEnumerable<string> targets)
    {
        var here = CurrentMap();
        var distances = Distances(here, KnownNetwork(here));
        return targets.Any(t => distances.ContainsKey(t));
    }

    /// <summary>Fewest transits from the map to every other map.</summary>
    private static Dictionary<string, int> Distances(string start, Dictionary<string, HashSet<string>> network)
    {
        var result = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [start] = 0 };
        var queue = new Queue<string>();
        queue.Enqueue(start);
        while (queue.Count > 0)
        {
            var map = queue.Dequeue();
            if (!network.TryGetValue(map, out var next))
            {
                continue;
            }

            foreach (var other in next)
            {
                if (!result.ContainsKey(other))
                {
                    result[other] = result[map] + 1;
                    queue.Enqueue(other);
                }
            }
        }

        return result;
    }

    /// <summary>Grid cells of the tactical vest and the backpack the player wears.</summary>
    private static (int Vest, int Backpack) Slots(Player player)
    {
        int Cells(EquipmentSlot slot)
        {
            var item = player.Profile.Inventory.Equipment.GetSlot(slot)?.ContainedItem as CompoundItem;
            return item?.Grids == null ? 0 : item.Grids.Sum(g => g.GridWidth * g.GridHeight);
        }

        return (Cells(EquipmentSlot.TacticalVest), Cells(EquipmentSlot.Backpack));
    }

    internal static int CarriedRoubles(Player player)
    {
        return LocalTrade.CarriedItems(player).Where(x => x.TemplateId == Roubles).Sum(x => x.StackObjectsCount);
    }

    private static bool _viewOnly;

    /// <summary>The price of one transit: the cells of the vest and the backpack worn times the roubles per slot.</summary>
    internal static long PerTransit()
    {
        var player = GamePlayerOwner.MyPlayer;
        var (vest, backpack) = player == null ? (0, 0) : Slots(player);
        return (long)(vest + backpack) * Plugin.RublesPerSlot;
    }

    /// <summary>The key item a map needs to go there (author 2026-11-26: Labs and the Labyrinth need their key items, as in the game: the TerraGroup keycard and the key of the Labyrinth); null for the others.</summary>
    internal static string KeyNeeded(string target)
    {
        switch (target)
        {
            case "labyrinth": return "679b9819a2f2dd4da9023512";
            default: return null;
        }
    }

    /// <summary>True when the player carries the item (any container he wears or holds).</summary>
    internal static bool Carries(Player player, string tpl) => player != null && LocalTrade.CarriedItems(player).Any(x => x.TemplateId == tpl);

    internal static string ItemName(string tpl)
    {
        try
        {
            var item = Singleton<EFT.ItemFactory>.Instance.CreateItem(EFT.MongoID.Generate(), tpl, null);
            return EFT.LocalizationExtensions.Localized(item.ShortName);
        }
        catch (Exception)
        {
            return "key item";
        }
    }

    /// <summary>The transit of the route chosen on the world map: pays for its transits and goes straight to the end of it.</summary>
    internal static Task<bool> TravelRoute(string target, int jumps, long price) => Travel(target, jumps, price);

    public static async void Open()
    {
        // at a trader (author 2026-11-26): the world map with the route to click, when DynamicMaps and the inventory screen are there
        var screen = PanelLocator.Screen;
        if (WorldMap.Available && screen != null && Discovery.KnownMaps != null)
        {
            WorldMap.OpenTravel(screen, screen.GetComponentInChildren<TMPro.TMP_Text>(true));
            return;
        }

        _viewOnly = false;
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("FAST TRAVEL", "MAPS", "TRAVEL", groups, Load, false);
    }

    /// <summary>The map alone (pocket menu): what the player has found, no prices and no travelling.</summary>
    public static async void OpenMap()
    {
        _viewOnly = true;
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("MAP", "MAP", "", groups, Load, false);
    }

    /// <summary>The traders the player has met on a map, as a new line of the tile's text.</summary>
    private static string MetTraders(string map)
    {
        var names = Discovery.TradersOn(map).Select(ZoneService.TraderName).ToList();
        return names.Count == 0 ? "" : "\n" + string.Join(", ", names);
    }

    /// <summary>Parses "map:row,column/row,column;map:..." (field of 5 rows 0 to 4 and 4 columns 0 to 3, counted from 0). A zone may cover several cells.</summary>
    internal static Dictionary<string, List<(int Row, int Col)>> Layout()
    {
        var result = new Dictionary<string, List<(int, int)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var part in (Plugin.MapLayout ?? "").Split(new[] { ';', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var halves = part.Split(':');
            if (halves.Length != 2)
            {
                continue;
            }

            var cells = new List<(int, int)>();
            foreach (var cell in halves[1].Split('/'))
            {
                var rc = cell.Split(',');
                if (rc.Length == 2 && int.TryParse(rc[0].Trim(), out var row) && int.TryParse(rc[1].Trim(), out var col)
                    && row >= 0 && row < MessagesPanel.BoardRows && col >= 0 && col < MessagesPanel.BoardCols)
                {
                    cells.Add((row, col));
                }
            }

            if (cells.Count > 0)
            {
                result[halves[0].Trim()] = cells;
            }
        }

        return result;
    }

    private static async Task<List<MessagesPanel.Group>> Load()
    {
        var player = GamePlayerOwner.MyPlayer;
        var here = Key(Singleton<GameWorld>.Instance?.LocationId);
        await Discovery.Note(here);
        // only the maps the player has been on exist for him
        var known = new HashSet<string>(Discovery.KnownMaps, StringComparer.OrdinalIgnoreCase) { here };
        var network = KnownNetwork(here);
        var (vest, backpack) = player == null ? (0, 0) : Slots(player);
        var slots = vest + backpack;
        var perTransit = (long)slots * Plugin.RublesPerSlot;
        var money = player == null ? 0 : CarriedRoubles(player);
        Plugin.Trace("Fast travel price: " + slots + " slots x " + Plugin.RublesPerSlot + " roubles.");

        var info = new MessagesPanel.Group { Name = "Price", Key = "0" };
        info.Rows.Add(new MessagesPanel.Row
        {
            Label = "You carry " + slots + " slots (vest " + vest + ", backpack " + backpack + "). One transit costs "
                + perTransit.ToString("N0", CultureInfo.InvariantCulture) + " roubles (" + Plugin.RublesPerSlot.ToString("N0", CultureInfo.InvariantCulture)
                + " per slot) and takes " + Plugin.HoursPerTransit.ToString("0.#", CultureInfo.InvariantCulture) + " h."
        });
        info.Rows.Add(new MessagesPanel.Row { Label = "Roubles you carry: " + money.ToString("N0", CultureInfo.InvariantCulture) });

        var groups = new List<MessagesPanel.Group> { info };
        var distances = Distances(here, network);
        var board = new MessagesPanel.Group { Name = "Map", Key = "m", Tiles = new List<MessagesPanel.Tile>() };
        var red = new Color32(229, 115, 115, 255);
        var named = new HashSet<string>(Discovery.NamedMaps, StringComparer.OrdinalIgnoreCase) { here };
        foreach (var pair in Layout().Where(p => named.Contains(p.Key)))
        {
            var key = pair.Key;
            var name = Names.TryGetValue(key, out var shown) ? shown : key;
            var tile = new MessagesPanel.Tile { Id = key, Title = name, Cells = pair.Value };
            if (string.Equals(key, here, StringComparison.OrdinalIgnoreCase))
            {
                tile.Sub = "YOU ARE HERE" + MetTraders(key);
                tile.Frame = new Color32(197, 160, 72, 255);
            }
            else if (!known.Contains(key))
            {
                // the name is known from a transit zone, but nobody has been there
                tile.Sub = "not visited yet";
                tile.Tint = new Color32(231, 229, 212, 90);
            }
            else if (_viewOnly)
            {
                tile.Sub = MetTraders(key).TrimStart('\n');
            }
            else if (distances.TryGetValue(key, out var jumps))
            {
                var price = perTransit * jumps;
                tile.Sub = jumps + (jumps == 1 ? " transit" : " transits") + "\n" + price.ToString("N0", CultureInfo.InvariantCulture) + " roubles" + MetTraders(key);
                if (money >= price)
                {
                    tile.Act = () => Travel(key, jumps, price);
                }
                else
                {
                    tile.Tint = red;
                }
            }
            else
            {
                tile.Sub = "no transit" + MetTraders(key);
                tile.Tint = new Color32(231, 229, 212, 90);
            }

            board.Tiles.Add(tile);
        }

        // unknown maps: an empty tile with a grey dashed outline, nothing written on it
        foreach (var pair in Layout().Where(p => !named.Contains(p.Key)))
        {
            board.Tiles.Add(new MessagesPanel.Tile { Id = pair.Key, Title = "", Cells = pair.Value, Dashed = true });
        }

        // green: both maps visited and the way known (travel works); red: the way is known from a transit zone, the map behind it not visited yet
        var green = new Color32(129, 199, 132, 255);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in Network())
        {
            foreach (var to in source.Value)
            {
                if (!named.Contains(source.Key) || !named.Contains(to)
                    || !seen.Add(string.CompareOrdinal(source.Key, to) < 0 ? source.Key + "|" + to : to + "|" + source.Key))
                {
                    continue;
                }

                if (!Discovery.KnowsLink(source.Key, to))
                {
                    // a way exists, nobody has seen its transit yet: dashed; yellow when both maps are visited (reached another way), else weak grey
                    var both = known.Contains(source.Key) && known.Contains(to);
                    board.Links.Add(new MessagesPanel.Link { A = source.Key, B = to, Dashed = true, Tint = both ? new Color32(255, 213, 79, 200) : new Color32(231, 229, 212, 60) });
                    continue;
                }

                var visited = known.Contains(source.Key) && known.Contains(to);
                board.Links.Add(new MessagesPanel.Link
                {
                    A = source.Key, B = to,
                    Tint = visited ? green : red,
                    Hot = string.Equals(source.Key, here, StringComparison.OrdinalIgnoreCase) || string.Equals(to, here, StringComparison.OrdinalIgnoreCase)
                });
            }
        }

        if (_viewOnly)
        {
            return new List<MessagesPanel.Group> { board };
        }

        groups.Insert(0, board);
        if (!network.ContainsKey(here))
        {
            groups.Add(new MessagesPanel.Group
            {
                Name = "Destinations", Key = "1",
                Rows = { new MessagesPanel.Row { Label = "This map (" + here + ") is not part of the transit network.", Good = false } }
            });
            return groups;
        }

        var destinations = new MessagesPanel.Group { Name = "Destinations", Key = "1" };
        foreach (var pair in Distances(here, network).Where(p => p.Value > 0).OrderBy(p => p.Value).ThenBy(p => p.Key))
        {
            var jumps = pair.Value;
            var price = perTransit * jumps;
            var hours = jumps * Plugin.HoursPerTransit;
            var name = Names.TryGetValue(pair.Key, out var shown) ? shown : pair.Key;
            var affordable = money >= price;
            var target = pair.Key;
            destinations.Rows.Add(new MessagesPanel.Row
            {
                Label = name + "   " + jumps + (jumps == 1 ? " transit" : " transits") + ", " + hours.ToString("0.#", CultureInfo.InvariantCulture) + " h, "
                    + price.ToString("N0", CultureInfo.InvariantCulture) + " roubles" + (affordable ? "" : "   (not enough roubles)"),
                Good = affordable,
                Act = affordable ? () => Travel(target, jumps, price) : (Func<Task<bool>>)null
            });
        }

        groups.Add(destinations);
        return groups;
    }

    private static readonly Dictionary<string, string> LocationIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["lighthouse"] = "Lighthouse", ["shoreline"] = "Shoreline", ["reserve"] = "RezervBase", ["woods"] = "Woods",
        ["customs"] = "bigmap", ["factory"] = "factory4_day", ["interchange"] = "Interchange", ["streets"] = "TarkovStreets",
        ["groundzero"] = "Sandbox_high"
    };

    private const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static FieldInfo FindField(Type type, string name)
    {
        for (; type != null; type = type.BaseType)
        {
            var f = type.GetField(name, All | BindingFlags.DeclaredOnly);
            if (f != null) return f;
        }

        return null;
    }

    /// <summary>Takes the roubles from the carried stacks; returns false (and gives nothing back needed) when it fails.</summary>
    internal static async Task<bool> Pay(Player player, long price)
    {
        var left = price;
        foreach (var stack in LocalTrade.CarriedItems(player).Where(x => x.TemplateId == Roubles).ToList())
        {
            if (left <= 0) break;
            var take = (int)Math.Min(left, stack.StackObjectsCount);
            if (!await LocalTrade.Take(player, stack, take)) return false;
            left -= take;
        }

        return left <= 0;
    }

    /// <summary>Starts the transit straight to the target map. The roubles are only taken once the transit is on its way.</summary>
    /// <summary>
    /// Debug travel: a free transit to the map that reports <paramref name="exitName"/> (the identifier of a trader or hideout exfil on the
    /// target map) as its exit name. Profi's server takes it as the last exit and spawns the player at that exfil.
    /// </summary>
    internal static Task<bool> TravelTo(string target, string exitName) => Travel(target, 0, 0, exitName);

    /// <summary>Factory by the time of the raid clock (author 2026-11-24): night from 21:00 to 05:59, day from 06:00 to 20:59.</summary>
    internal static string FactoryByTime()
    {
        int? hour = null;
        try
        {
            var clock = Singleton<GameWorld>.Instance?.GameDateTime;
            if (clock != null)
            {
                hour = clock.Calculate().Hour;
            }
        }
        catch (Exception)
        {
            // no raid clock: the saved time of the last raid
        }

        hour ??= RaidClock.Saved;
        var night = hour.HasValue && (hour.Value >= 21 || hour.Value < 6);
        Plugin.Log("Fast travel: Factory at " + (hour.HasValue ? hour.Value + ":xx" : "an unknown time") + " is the " + (night ? "night" : "day") + " map.");
        return night ? "factory4_night" : "factory4_day";
    }

    internal static string MapName(string key) => Names.TryGetValue(key ?? "", out var name) ? name : key;

    /// <summary>The transit; while it runs a note on the screen tells where it goes (<see cref="TransitNotice"/>).</summary>
    private static async Task<bool> Travel(string target, int jumps, long price, string exitName = null)
    {
        var started = await TravelCore(target, jumps, price, exitName);
        if (started)
        {
            TransitNotice.Start(target);
        }

        return started;
    }

    private static async Task<bool> TravelCore(string target, int jumps, long price, string exitName = null)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                NotificationGate.Warn("Fast travel is not possible right now.");
                return false;
            }

            if (!LocationIds.TryGetValue(target, out var locationId))
            {
                locationId = target; // a map that is not in the list (from a mod): its key is the location id
            }

            if (CarriedRoubles(player) < price)
            {
                NotificationGate.Warn("Not enough roubles carried.");
                return false;
            }

            // Labs cannot be reached by the fast travel at the trader (author 2026-11-26): only through its transit points, which need the keycard
            if (target == "laboratory" && price > 0)
            {
                NotificationGate.Warn("Labs can only be reached through a transit point (it needs the keycard).");
                return false;
            }

            // the Labyrinth: the key item is needed (not for the debug travel, which has no price)
            var key = price > 0 ? KeyNeeded(target) : null;
            if (key != null && !Carries(player, key))
            {
                NotificationGate.Warn("You need the " + ItemName(key) + " to go to " + MapName(target) + ".");
                return false;
            }

            if (target == "factory")
            {
                locationId = FactoryByTime(); // Factory has a day and a night map: the time of the raid clock picks one
            }

            // an existing transit point of this map gives the controller; without one a bare point is made
            var points = UnityEngine.Object.FindObjectsOfType<EFT.Interactive.TransitPoint>();
            Plugin.Log("Fast travel: " + points.Length + " transit points in the scene.");
            var point = points.FirstOrDefault();
            object controller = point == null ? null : FindField(typeof(EFT.Interactive.TransitPoint), "_controller")?.GetValue(point);
            if (controller == null)
            {
                var world = Singleton<GameWorld>.Instance;
                for (var type = world?.GetType(); type != null && controller == null; type = type.BaseType)
                {
                    foreach (var f in type.GetFields(All | BindingFlags.DeclaredOnly))
                    {
                        if (typeof(TransitController).IsAssignableFrom(f.FieldType)) { controller = f.GetValue(world); if (controller != null) break; }
                    }

                    foreach (var pr in type.GetProperties(All | BindingFlags.DeclaredOnly))
                    {
                        if (pr.GetIndexParameters().Length == 0 && typeof(TransitController).IsAssignableFrom(pr.PropertyType))
                        {
                            try { controller = pr.GetValue(world, null); } catch { }
                            if (controller != null) break;
                        }
                    }
                }
            }

            var method = controller?.GetType().GetMethod("Transit", All);
            if (controller == null || method == null)
            {
                Plugin.Log("Fast travel: no transit controller found on this map.");
                NotificationGate.Warn("Fast travel is not available on this map. Nothing was charged.");
                return false;
            }

            var fakeObject = (GameObject)null;
            var parametersField = FindField(typeof(EFT.Interactive.TransitPoint), "parameters");
            if (point == null)
            {
                fakeObject = new GameObject("ProFastTravel");
                fakeObject.SetActive(false);
                point = fakeObject.AddComponent<EFT.Interactive.TransitPoint>();
                var made = Activator.CreateInstance(parametersField.FieldType);
                parametersField.SetValue(point, made);
                SetMember(made, "id", 9999);
                SetMember(made, "active", true);
                SetMember(made, "name", "Fast travel");
                SetMember(made, "target", ""); // no location: the access check finds none and asks for no key
            }

            var parameters = parametersField.GetValue(point);
            var locationField = parameters.GetType().GetField("location", All);
            var oldLocation = locationField.GetValue(parameters);
            var nameField = parameters.GetType().GetField("name", All);
            var oldName = nameField?.GetValue(parameters);
            if (exitName != null && nameField == null)
            {
                Plugin.Log("Fast travel: the transit point has no name field, the exit name " + exitName + " cannot be reported.");
            }

            var keysType = method.GetParameters()[3].ParameterType;
            var keys = Activator.CreateInstance(keysType);

            Plugin.Log("Fast travel to " + target + " (" + locationId + "), " + jumps + " transits, " + price + " roubles: starting.");
            if (!await Pay(player, price))
            {
                NotificationGate.Warn("Could not take the roubles. Fast travel was cancelled.");
                return false;
            }

            RaidClock.Advance(jumps * Plugin.HoursPerTransit);
            try
            {
                Teleporting = true;
                locationField.SetValue(parameters, locationId);
                if (exitName != null && nameField != null)
                {
                    nameField.SetValue(parameters, exitName); // the game reports it as the exit name of the raid end
                    Plugin.Log("Fast travel: exit name " + exitName + " (point was called " + oldName + ").");
                }

                // the game looks the point up by its id in the controller's list: a bare point (a map without any transit point, the Labyrinth) has to be in it
                if (fakeObject != null && controller is TransitController known)
                {
                    known.pointsById[9999] = point;
                }

                method.Invoke(controller, new object[] { point, 1, Guid.NewGuid().ToString("N"), keys, player });
            }
            finally
            {
                Teleporting = false;
                locationField.SetValue(parameters, oldLocation);
                if (exitName != null && nameField != null)
                {
                    nameField.SetValue(parameters, oldName);
                }

                if (fakeObject != null && controller is TransitController used)
                {
                    used.pointsById.Remove(9999);
                }

                if (fakeObject != null) UnityEngine.Object.Destroy(fakeObject);
            }

            Plugin.Log("Fast travel: transit to " + target + " started.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Fast travel failed: " + (e.InnerException ?? e));
            NotificationGate.Warn("Fast travel failed (see the log).");
            return false;
        }
    }

    private static void SetMember(object target, string name, object value)
    {
        target.GetType().GetField(name, All)?.SetValue(target, value);
    }
}
