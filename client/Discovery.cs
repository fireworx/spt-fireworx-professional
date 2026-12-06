using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// What the player has found out: the maps he has been on (only those show on the fast travel map and can be travelled to) and the
/// traders he has met (a trader is known from the first visit). Kept on the server per profile; this class holds a copy.
/// </summary>
internal static class Discovery
{
    private const string Route = "/pro/discovery/";

    private static readonly HashSet<string> Maps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<string, string> Traders = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Links = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Points = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> Hooked = new HashSet<string>();
    private static string _last;
    private static bool _loaded, _busy;
    private static string _lastMap;
    private static float _nextCheck;

    private static void Take(JObject reply)
    {
        var tradersBefore = string.Join(",", Traders.Keys.OrderBy(k => k));
        var pointsBefore = Points.Count;
        Maps.Clear();
        Traders.Clear();
        Links.Clear();
        Points.Clear();
        Seen.Clear();
        foreach (var name in (JArray)reply["Seen"] ?? new JArray())
        {
            Seen.Add((string)name);
        }

        foreach (var point in (JArray)reply["Points"] ?? new JArray())
        {
            Points.Add((string)point);
        }

        _last = (string)reply["Last"];
        foreach (var link in (JArray)reply["Links"] ?? new JArray())
        {
            Links.Add((string)link);
        }

        foreach (var map in (JArray)reply["Maps"] ?? new JArray())
        {
            Maps.Add((string)map);
        }

        foreach (var pair in (JObject)reply["Traders"] ?? new JObject())
        {
            Traders[pair.Key] = (string)pair.Value;
        }

        if (_loaded)
        {
            // a trader met or a way used: the map of DynamicMaps builds those markers anew when it shows itself the next time
            DynamicMapsCompat.TradersChanged |= tradersBefore != string.Join(",", Traders.Keys.OrderBy(k => k));
            DynamicMapsCompat.TransitsChanged |= pointsBefore != Points.Count;
            if (tradersBefore != string.Join(",", Traders.Keys.OrderBy(k => k)))
            {
                ProMarkers.RaiseChanged(); // the door of a trader met is drawn
            }
        }

        _loaded = true;
    }

    /// <summary>Asks the server once (again with force).</summary>
    public static async Task Load(bool force = false)
    {
        if (_loaded && !force)
        {
            return;
        }

        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync(Route + "info", "{}"));
            if ((bool?)reply["Ok"] ?? false)
            {
                Take(reply);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Discovery: could not ask the server: " + e.Message);
        }
    }

    public static bool KnowsMap(string key) => Maps.Contains(key);

    public static bool KnowsTrader(string id) => Traders.ContainsKey(id);

    public static IEnumerable<string> KnownMaps => Maps;

    /// <summary>Maps whose name is known (visited, or seen behind a transit zone).</summary>
    public static IEnumerable<string> NamedMaps => Maps.Union(Seen, StringComparer.OrdinalIgnoreCase);

    private static string LinkKey(string a, string b) => string.CompareOrdinal(a.ToLowerInvariant(), b.ToLowerInvariant()) < 0 ? a.ToLowerInvariant() + "|" + b.ToLowerInvariant() : b.ToLowerInvariant() + "|" + a.ToLowerInvariant();

    /// <summary>The transit between the two maps has been used.</summary>
    public static bool KnowsLink(string a, string b) => Links.Contains(LinkKey(a, b));

    /// <summary>This transit point of the map has been used (the id is the point's own number).</summary>
    public static bool KnowsPoint(string map, int id) => Points.Any(p => p.StartsWith(map.ToLowerInvariant() + ":" + id + ">", StringComparison.Ordinal));

    /// <summary>Some point of this map to that map has been used.</summary>
    public static bool KnowsAnyPointTo(string map, string to) => Points.Any(p => p.StartsWith(map.ToLowerInvariant() + ":", StringComparison.Ordinal) && p.EndsWith(">" + to.ToLowerInvariant(), StringComparison.Ordinal));

    /// <summary>True once the game's transit method is hooked: the link then comes from the used point and not from the arrival guess.</summary>
    public static bool PointsHooked => Hooked.Count > 0 || Entered;

    /// <summary>Maps where the player has entered a hideout zone (kept like a trader named "hideout").</summary>
    public const string HideoutId = "hideout";

    public static IEnumerable<string> HideoutMaps => Traders.Where(p => p.Key == HideoutId).Select(p => p.Value);

    /// <summary>Ids of the traders met on a map.</summary>
    public static IEnumerable<string> TradersOn(string map) => Traders.Where(p => p.Key != HideoutId && string.Equals(p.Value, map, StringComparison.OrdinalIgnoreCase)).Select(p => p.Key);

    /// <summary>The player stands on this map (and has met these traders): the server remembers it, once.</summary>
    public static async Task Note(string map, IEnumerable<string> traders = null)
    {
        if (string.IsNullOrEmpty(map))
        {
            return;
        }

        await Load();
        var list = (traders ?? Enumerable.Empty<string>()).Where(t => !string.IsNullOrEmpty(t) && !Traders.ContainsKey(t)).ToList();
        if (Maps.Contains(map) && list.Count == 0)
        {
            return;
        }

        try
        {
            var body = new JObject { ["Map"] = map, ["Traders"] = new JArray(list) };
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync(Route + "mark", body.ToString(Newtonsoft.Json.Formatting.None)));
            if ((bool?)reply["Ok"] ?? false)
            {
                Take(reply);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Discovery: could not tell the server: " + e.Message);
        }
    }

    /// <summary>Hooks the game's Transit method (the concrete controller of this raid) once per type: it is called when the player really takes a transit.</summary>
    private static void HookTransit()
    {
        try
        {
            var world = Comfort.Common.Singleton<EFT.GameWorld>.Instance;
            var controller = world?.TransitController;
            if (controller == null)
            {
                return;
            }

            if (!ReferenceEquals(_entered, controller))
            {
                // the zone of a transit point: stepping into it is enough to know the point and the name of the map behind it
                _entered = controller;
                controller.OnPlayerEnter += TransitEntered;
                Entered = true;
                Plugin.Log("Discovery: entering a transit zone is recorded.");
            }

            for (var type = controller.GetType(); type != null && type != typeof(object); type = type.BaseType)
            {
                var method = type.GetMethod("Transit", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
                if (method == null || type == typeof(TransitController))
                {
                    continue;
                }

                var key = type.FullName;
                if (Hooked.Add(key))
                {
                    new Harmony("pro.transit." + key).Patch(method, prefix: new HarmonyMethod(typeof(Discovery), nameof(TransitUsed)));
                    Plugin.Log("Discovery: the transit method " + key + ".Transit is hooked (used transit points are recorded).");
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Discovery: could not hook the transit method: " + e.Message);
        }
    }

    private static object _entered;
    private static bool Entered;

    private static void TransitEntered(EFT.Interactive.TransitPoint point, EFT.Player player)
    {
        Tell(point, player);
        Note(point, player);
    }

    private static object _toldPoint;
    private static float _toldAt;

    // stepping into a transit zone says where it leads (author 2026-12-05, always on)
    private static void Tell(EFT.Interactive.TransitPoint point, EFT.Player player)
    {
        try
        {
            if (FastTravel.Teleporting || point == null || player == null || !player.IsYourPlayer || (ReferenceEquals(point, _toldPoint) && UnityEngine.Time.unscaledTime < _toldAt + 5f))
            {
                return;
            }

            _toldPoint = point;
            _toldAt = UnityEngine.Time.unscaledTime;
            _parametersField = _parametersField ?? typeof(EFT.Interactive.TransitPoint).GetField("parameters", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var parameters = _parametersField?.GetValue(point);
            var target = FastTravel.Key(parameters?.GetType().GetField("location", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(parameters) as string);
            if (!string.IsNullOrEmpty(target))
            {
                NotificationGate.Message("Transit to " + FastTravel.MapName(target));
                Plugin.Log("TEST transit notice: Transit to " + target + " - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Transit notice: " + e.Message);
        }
    }

    private static FieldInfo _parametersField, _idField, _locationField;

    /// <summary>The player takes a transit point (not the add-on's own fast travel): the point and its way are remembered.</summary>
    public static void TransitUsed(object[] __args)
    {
        try
        {
            Note(__args != null && __args.Length > 0 ? __args[0] as EFT.Interactive.TransitPoint : null, __args != null && __args.Length > 4 ? __args[4] as EFT.Player : null);
            // the player really takes a transit point of the game: the briefing says "Travelling to <map>" (author 2026-11-28); without it the raid start screen would say "your hideout"
            var taken = __args != null && __args.Length > 0 ? __args[0] as EFT.Interactive.TransitPoint : null;
            var takenParameters = taken == null ? null : (_parametersField ?? (_parametersField = typeof(EFT.Interactive.TransitPoint).GetField("parameters", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)))?.GetValue(taken);
            var takenTarget = takenParameters == null ? null : FastTravel.Key((takenParameters.GetType().GetField("location", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(takenParameters)) as string);
            if (!FastTravel.Teleporting && !string.IsNullOrEmpty(takenTarget))
            {
                TransitNotice.Start(takenTarget);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Discovery: transit point could not be noted: " + e.Message);
        }
    }

    private static void Note(EFT.Interactive.TransitPoint point, EFT.Player player)
    {
        try
        {
            if (FastTravel.Teleporting || point == null || player == null || !player.IsYourPlayer)
            {
                return;
            }

            _parametersField = _parametersField ?? typeof(EFT.Interactive.TransitPoint).GetField("parameters", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var parameters = _parametersField?.GetValue(point);
            if (parameters == null)
            {
                return;
            }

            _idField = _idField ?? parameters.GetType().GetField("id", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            _locationField = _locationField ?? parameters.GetType().GetField("location", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            var id = _idField?.GetValue(parameters);
            var target = FastTravel.Key(_locationField?.GetValue(parameters) as string);
            var map = FastTravel.CurrentMap();
            if (id == null || string.IsNullOrEmpty(map) || string.IsNullOrEmpty(target))
            {
                return;
            }

            var entry = map.ToLowerInvariant() + ":" + id + ">" + target.ToLowerInvariant();
            if (!Points.Add(entry))
            {
                return;
            }

            var newLink = Links.Add(LinkKey(map, target));
            Seen.Add(target);
            Plugin.Log("Discovery: transit point " + entry + " to " + target + " found.");
            // a note on the screen for what is found (author 2026-11-28)
            NotificationGate.Message((newLink ? "New way discovered: " : "Transit point discovered: ") + FastTravel.MapName(target));
            Send(new JObject { ["Map"] = map, ["Point"] = entry, ["To"] = target, ["Traders"] = new JArray() });
        }
        catch (Exception e)
        {
            Plugin.LogError("Discovery: transit point could not be noted: " + e.Message);
        }
    }

    private static async void Send(JObject body)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync(Route + "mark", body.ToString(Newtonsoft.Json.Formatting.None)));
            if ((bool?)reply["Ok"] ?? false)
            {
                Take(reply);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Discovery: could not tell the server: " + e.Message);
        }
    }

    /// <summary>The player has arrived on the map: it is known, and when the last map was linked to it by a transit, that transit has been used.</summary>
    private static async Task Arrive(string map)
    {
        await Load();
        var from = !PointsHooked && !string.IsNullOrEmpty(_last) && !string.Equals(_last, map, StringComparison.OrdinalIgnoreCase) && FastTravel.Linked(_last, map) ? _last : null;
        if (string.Equals(_last, map, StringComparison.OrdinalIgnoreCase) && Maps.Contains(map))
        {
            return;
        }

        try
        {
            var body = new JObject { ["Map"] = map, ["From"] = from, ["Arrive"] = true, ["Traders"] = new JArray() };
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync(Route + "mark", body.ToString(Newtonsoft.Json.Formatting.None)));
            if ((bool?)reply["Ok"] ?? false)
            {
                Take(reply);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Discovery: could not tell the server: " + e.Message);
        }
    }

    /// <summary>Every 2 seconds in a raid: the map the player is on becomes known.</summary>
    public static async void Tick()
    {
        if (_busy || Time.unscaledTime < _nextCheck)
        {
            return;
        }

        _nextCheck = Time.unscaledTime + 2f;
        if (!Plugin.IsInRaid())
        {
            _lastMap = null;
            return;
        }

        HookTransit();

        var map = FastTravel.CurrentMap();
        if (string.IsNullOrEmpty(map) || map == _lastMap)
        {
            return;
        }

        _busy = true;
        try
        {
            await Arrive(map);
            _lastMap = map;
        }
        finally
        {
            _busy = false;
        }
    }
}
