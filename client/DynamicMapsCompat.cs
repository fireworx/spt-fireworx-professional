using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace Professional;

/// <summary>
/// Optional help for the DynamicMaps mod (acidphantasm): its locked door markers turn green when the player carries the matching key, which a
/// key in the key ring never does (it is not in the inventory). When that mod is loaded, the doors of the keys in the ring are painted green
/// after it has set its own colors (opening the map, an item moving in or out, a map change) and whenever the ring changes. Everything goes
/// through reflection, so nothing happens and nothing breaks when the mod is not there or looks different.
/// </summary>
public static class DynamicMapsCompat
{

    private static bool _ruleDone;
    private static int _ruleTries;
    private static float _ruleNext;

    /// <summary>
    /// Sets the DynamicMaps rule "Require a map in your inventory" to true (config "General" - "Force Map Requirement"): the map is a thing
    /// the player has to carry. Found by name in the mod's own config, so nothing happens when the mod is missing or names it differently.
    /// </summary>
    private static void ForceMapRule()
    {
        if (_ruleDone || !Plugin.ForceMapRequirement || Time.unscaledTime < _ruleNext)
        {
            return;
        }

        _ruleNext = Time.unscaledTime + 5f;
        if (++_ruleTries > 12)
        {
            _ruleDone = true;
            return;
        }

        try
        {
            var plugin = BepInEx.Bootstrap.Chainloader.PluginInfos.Values
                .FirstOrDefault(p => (p.Metadata.GUID ?? "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0
                                     || (p.Metadata.Name ?? "").Replace(" ", "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0);
            var config = plugin?.Instance?.Config;
            if (config == null)
            {
                return;
            }

            _ruleDone = true;
            foreach (var definition in config.Keys)
            {
                var text = (definition.Section + " " + definition.Key).ToLowerInvariant();
                if (!text.Contains("inventory") || !text.Contains("map"))
                {
                    continue;
                }

                var entry = config[definition];
                if (entry.SettingType != typeof(bool))
                {
                    continue;
                }

                if (!(bool)entry.BoxedValue)
                {
                    entry.BoxedValue = true;
                    Plugin.Log("DynamicMaps: \"" + definition.Key + "\" set to true.");
                }
                else
                {
                    Plugin.Trace("DynamicMaps: \"" + definition.Key + "\" is already true.");
                }

                return;
            }

            Plugin.Log("DynamicMaps found, but no setting about a map in the inventory (" + string.Join(", ", config.Keys.Select(k => k.Key)) + ").");
        }
        catch (Exception e)
        {
            _ruleDone = true;
            Plugin.LogError("DynamicMaps setting could not be changed: " + e.Message);
        }
    }

    private static bool _transitPatched, _transitGaveUp;
    private static int _transitTries;
    private static float _transitNext;
    private static FieldInfo _parameters, _location, _id;

    /// <summary>DynamicMaps draws a marker for every transit of the map; with the setting on, only the transits the player has used are drawn.</summary>
    private static void HookTransitMarkers()
    {
        if (_transitPatched || _transitGaveUp || Time.unscaledTime < _transitNext)
        {
            return;
        }

        _transitNext = Time.unscaledTime + 5f;
        if (++_transitTries > 24)
        {
            _transitGaveUp = true;
            return;
        }

        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a =>
                {
                    try
                    {
                        return a.GetType("DynamicMaps.DynamicMarkers.TransitMarkerProvider", false);
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                })
                .FirstOrDefault(t => t != null);
            var method = type?.GetMethod("TryAddMarker", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (method == null)
            {
                return;
            }

            _transitPatched = true;
            var harmony = new Harmony("pro.dynamicmaps.transits");
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(DynamicMapsCompat), nameof(TransitPrefix)));
            var show = type.GetMethod("OnShowInRaid", BindingFlags.Instance | BindingFlags.Public);
            if (show != null)
            {
                harmony.Patch(show, prefix: new HarmonyMethod(typeof(DynamicMapsCompat), nameof(ShowTransitsPrefix)));
            }
            Plugin.Log("DynamicMaps found: its own transit points are switched off, the transit markers of its map data are drawn (only the ways you know).");
        }
        catch (Exception e)
        {
            _transitGaveUp = true;
            Plugin.LogError("DynamicMaps transit markers could not be hooked: " + e.Message);
        }
    }

    /// <summary>
    /// DynamicMaps builds its extract and transit markers only on the first showing of the map in a raid (while its list is empty), so a trader met or a way used
    /// later would show only in the next raid. When the known ones changed, the provider is emptied before it shows itself again, and it builds its markers anew
    /// (through our filters). Set from <see cref="Discovery"/>.
    /// </summary>
    internal static bool TradersChanged, TransitsChanged;

    public static void ShowTradersPrefix(object __instance, object map)
    {
        Rebuild(__instance, map, ref TradersChanged);
    }

    public static void ShowTransitsPrefix(object __instance, object map)
    {
        Rebuild(__instance, map, ref TransitsChanged);
    }

    private static void Rebuild(object provider, object map, ref bool changed)
    {
        if (!changed)
        {
            return;
        }

        changed = false;
        try
        {
            provider.GetType().GetMethod("OnRaidEnd")?.Invoke(provider, new[] { map });
            Plugin.Log("DynamicMaps: " + provider.GetType().Name + " rebuilds its markers (a trader or way became known).");
        }
        catch (Exception e)
        {
            Plugin.LogError("DynamicMaps rebuild failed: " + e.Message);
        }
    }

    private static bool _traderPatched, _traderGaveUp;
    private static int _traderTries;
    private static float _traderNext;

    /// <summary>The trader zones are exfils of the Profi mod, so DynamicMaps draws them as extract markers; with the setting on, only the zones of traders you have met are drawn.</summary>
    private static void HookTraderMarkers()
    {
        if (_traderPatched || _traderGaveUp || Time.unscaledTime < _traderNext)
        {
            return;
        }

        _traderNext = Time.unscaledTime + 5f;
        if (++_traderTries > 24)
        {
            _traderGaveUp = true;
            return;
        }

        try
        {
            var type = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a =>
                {
                    try
                    {
                        return a.GetType("DynamicMaps.DynamicMarkers.ExtractMarkerProvider", false);
                    }
                    catch (Exception)
                    {
                        return null;
                    }
                })
                .FirstOrDefault(t => t != null);
            var method = type?.GetMethod("TryAddMarker", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            if (method == null)
            {
                return;
            }

            _traderPatched = true;
            var harmony = new Harmony("pro.dynamicmaps.traders");
            harmony.Patch(method, prefix: new HarmonyMethod(typeof(DynamicMapsCompat), nameof(TraderPrefix)));
            var show = type.GetMethod("OnShowInRaid", BindingFlags.Instance | BindingFlags.Public);
            if (show != null)
            {
                harmony.Patch(show, prefix: new HarmonyMethod(typeof(DynamicMapsCompat), nameof(ShowTradersPrefix)));
            }
            Plugin.Log("DynamicMaps found: the old trader points and the hideout point get no marker, the doors are drawn by the add-on.");
        }
        catch (Exception e)
        {
            _traderGaveUp = true;
            Plugin.LogError("DynamicMaps trader markers could not be hooked: " + e.Message);
        }
    }

    /// <summary>False: this exfil is a trader zone and none of its traders has been met, so it gets no marker.</summary>
    public static bool TraderPrefix(EFT.Interactive.ExfiltrationPoint extract)
    {
        try
        {
            // the old trader points and the hideout point get no marker of the map mod: the hideout and the traders are drawn at their doors (see ProMarkerProvider)
            if (extract == null)
            {
                return true;
            }

            if (ZoneService.IsHideoutPoint(extract))
            {
                return false;
            }

            return !(ZoneLookup.TryGetTraderExfil(extract.Settings, out var traders) && traders != null);
        }
        catch (Exception e)
        {
            Plugin.Trace("Trader marker check failed: " + e.Message);
            return true;
        }
    }

    /// <summary>False: its provider makes no marker for the transit points of the raid; the transit markers of its map data are drawn instead (author 2026-11-26).</summary>
    public static bool TransitPrefix(EFT.Interactive.TransitPoint point)
    {
        return false;
    }

    /// <summary>Called every frame: the hooks that look for the mod's classes for a while after the start, then stop.</summary>
    public static void Tick()
    {
        ForceMapRule();
        HookTransitMarkers();
        HookTraderMarkers();
        ForceDoorsOff();
        ForceBackpackOff();
        ForceCorpsesOff();
    }

    private static bool _backpackDone;
    private static int _backpackTries;
    private static float _backpackNext;

    /// <summary>With Manual Mark Your Loot on, the DynamicMaps setting "Show Dropped Backpack In Raid" is forced off (it shows the dropped backpacks of the player by itself).</summary>
    private static void ForceBackpackOff()
    {
        if (_backpackDone || !Plugin.ManualMarkLoot || Time.unscaledTime < _backpackNext)
        {
            return;
        }

        _backpackNext = Time.unscaledTime + 5f;
        if (++_backpackTries > 12)
        {
            _backpackDone = true;
            return;
        }

        try
        {
            var plugin = BepInEx.Bootstrap.Chainloader.PluginInfos.Values
                .FirstOrDefault(p => (p.Metadata.GUID ?? "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0
                                     || (p.Metadata.Name ?? "").Replace(" ", "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0);
            var config = plugin?.Instance?.Config;
            if (config == null)
            {
                return;
            }

            _backpackDone = true;
            foreach (var definition in config.Keys)
            {
                var text = (definition.Section + " " + definition.Key).ToLowerInvariant();
                if (!text.Contains("dropped") || !text.Contains("backpack"))
                {
                    continue;
                }

                var entry = config[definition];
                if (entry.SettingType == typeof(bool))
                {
                    if ((bool)entry.BoxedValue)
                    {
                        entry.BoxedValue = false;
                    }

                    Plugin.Log("TEST manual loot: DynamicMaps \"" + definition.Key + "\" is off, the loot is marked by hand - ok.");
                }

                return;
            }

            Plugin.Log("Manual Mark Your Loot: DynamicMaps has no setting about dropped backpacks (" + string.Join(", ", config.Keys.Select(k => k.Key).Take(40)) + ").");
        }
        catch (Exception e)
        {
            _backpackDone = true;
            Plugin.LogError("DynamicMaps backpack setting could not be changed: " + e.Message);
        }
    }

    private static bool _ownCorpsesOff;

    /// <summary>The own kills are drawn by the add-on (gold while not searched): DynamicMaps' marker for them is switched off, once our map provider is drawing.</summary>
    internal static void ForceOwnCorpsesOff()
    {
        if (_ownCorpsesOff)
        {
            return;
        }

        _ownCorpsesOff = true;
        try
        {
            var plugin = BepInEx.Bootstrap.Chainloader.PluginInfos.Values
                .FirstOrDefault(p => (p.Metadata.GUID ?? "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0
                                     || (p.Metadata.Name ?? "").Replace(" ", "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0);
            var config = plugin?.Instance?.Config;
            var changed = 0;
            foreach (var definition in config?.Keys.Where(d => d.Key == "Show Player-killed Corpses In Raid").ToList() ?? new System.Collections.Generic.List<BepInEx.Configuration.ConfigDefinition>())
            {
                config[definition].BoxedValue = false;
                changed++;
            }

            Plugin.Log("TEST map bodies: " + changed + " own-kill setting(s) of DynamicMaps off - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("DynamicMaps own-kill setting could not be changed: " + e.Message);
        }
    }

    private static bool? _corpsesHidden;
    private static float _corpsesNext;

    /// <summary>With Map Hides Stranger Bodies on, DynamicMaps does not show corpses the player did not kill (others, bosses, friendly kills); turned off again they are shown again.</summary>
    private static void ForceCorpsesOff()
    {
        var hide = Plugin.HideStrangerBodies;
        if (_corpsesHidden == hide || Time.unscaledTime < _corpsesNext)
        {
            return;
        }

        _corpsesNext = Time.unscaledTime + 5f;
        try
        {
            var plugin = BepInEx.Bootstrap.Chainloader.PluginInfos.Values
                .FirstOrDefault(p => (p.Metadata.GUID ?? "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0
                                     || (p.Metadata.Name ?? "").Replace(" ", "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0);
            var config = plugin?.Instance?.Config;
            if (config == null)
            {
                return;
            }

            if (!hide && _corpsesHidden == null)
            {
                _corpsesHidden = false; // off from the start: DynamicMaps stays as the player has it
                return;
            }

            var changed = 0;
            foreach (var definition in config.Keys.ToList())
            {
                if (definition.Key != "Show Other Corpses In Raid" && definition.Key != "Show Boss Corpses In Raid" && definition.Key != "Show Friendly-killed Corpses In Raid")
                {
                    continue;
                }

                config[definition].BoxedValue = !hide;
                changed++;
            }

            _corpsesHidden = hide;
            Plugin.Log("TEST map bodies: " + changed + " corpse setting(s) of DynamicMaps " + (hide ? "off" : "on") + " - ok.");
        }
        catch (Exception e)
        {
            _corpsesNext = Time.unscaledTime + 60f;
            Plugin.LogError("DynamicMaps corpse settings could not be changed: " + e.Message);
        }
    }

    // ------------------------------------------------------------ locked doors on the map: we draw them ourselves (author 2026-11-25: not to work against DynamicMaps again and again)
    //
    // DynamicMaps' own locked door markers come from its map data; with the setting Hide Unknown Doors On Map on, they are taken away when they are made
    // (DynamicMapsMarkers) and its setting "Show Locked Door Status" is forced off. The doors the player has looked at are drawn by our own marker provider
    // (red without the key, green with it), so a change of the floor or a new showing of the map cannot bring the other doors back.

    private static bool _doorsOffDone;
    private static int _doorsOffTries;
    private static float _doorsOffNext;

    private static void ForceDoorsOff()
    {
        if (_doorsOffDone || !Plugin.HideUnknownDoors || Time.unscaledTime < _doorsOffNext)
        {
            return;
        }

        _doorsOffNext = Time.unscaledTime + 5f;
        if (++_doorsOffTries > 12)
        {
            _doorsOffDone = true;
            return;
        }

        try
        {
            var plugin = BepInEx.Bootstrap.Chainloader.PluginInfos.Values
                .FirstOrDefault(p => (p.Metadata.GUID ?? "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0
                                     || (p.Metadata.Name ?? "").Replace(" ", "").IndexOf("dynamicmaps", StringComparison.OrdinalIgnoreCase) >= 0);
            var config = plugin?.Instance?.Config;
            if (config == null)
            {
                return;
            }

            _doorsOffDone = true;
            foreach (var definition in config.Keys)
            {
                var text = (definition.Section + " " + definition.Key).ToLowerInvariant();
                if (!text.Contains("locked") || !text.Contains("door"))
                {
                    continue;
                }

                var entry = config[definition];
                if (entry.SettingType == typeof(bool) && (bool)entry.BoxedValue)
                {
                    entry.BoxedValue = false;
                    Plugin.Log("DynamicMaps: \"" + definition.Key + "\" set to false (the locked doors are drawn by the add-on).");
                }

                return;
            }
        }
        catch (Exception e)
        {
            _doorsOffDone = true;
            Plugin.LogError("DynamicMaps door setting could not be changed: " + e.Message);
        }
    }

    private static readonly List<(string Map, string Key, float X, float Y, float Z)> KnownDoors = new List<(string, string, float, float, float)>();
    private static bool _doorsLoaded, _doorsLoading;

    /// <summary>The doors of the map that were looked at changed (the marker provider draws them again).</summary>
    internal static event Action DoorsChanged;

    /// <summary>The file of the first version (client side); its doors are sent to the server once, then it is renamed.</summary>
    private static string OldDoorFile => System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "FireWorx-PRO.doors.txt");

    private static float Num(string text) => float.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0f;

    private static Newtonsoft.Json.Linq.JObject DoorJson(string map, string key, float x, float y, float z)
    {
        return new Newtonsoft.Json.Linq.JObject { ["Map"] = map, ["Key"] = key, ["X"] = x, ["Y"] = y, ["Z"] = z };
    }

    /// <summary>Asks the server for the known doors, once (the doors of an old local file go up with it); the map is drawn again when the answer is there.</summary>
    private static async void LoadDoors()
    {
        if (_doorsLoaded || _doorsLoading)
        {
            return;
        }

        _doorsLoading = true;
        try
        {
            var add = new Newtonsoft.Json.Linq.JArray();
            if (System.IO.File.Exists(OldDoorFile))
            {
                foreach (var line in System.IO.File.ReadAllLines(OldDoorFile))
                {
                    var part = line.Split('|');
                    if (part.Length >= 4)
                    {
                        // map|key|x|z[|y]: a line of the first version has no height
                        add.Add(DoorJson(part[0], part[1], Num(part[2]), part.Length >= 5 ? Num(part[4]) : 0f, Num(part[3])));
                    }
                }
            }

            var reply = Newtonsoft.Json.Linq.JObject.Parse(await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/doors", new Newtonsoft.Json.Linq.JObject { ["Add"] = add }.ToString(Newtonsoft.Json.Formatting.None)));
            KnownDoors.Clear();
            foreach (var door in reply["Doors"] as Newtonsoft.Json.Linq.JArray ?? new Newtonsoft.Json.Linq.JArray())
            {
                KnownDoors.Add(((string)door["Map"], (string)door["Key"], (float)door["X"], (float)door["Y"], (float)door["Z"]));
            }

            _doorsLoaded = true;
            if (add.Count > 0)
            {
                System.IO.File.Move(OldDoorFile, OldDoorFile + ".moved-to-server");
                Plugin.Log("Known doors: " + add.Count + " door(s) of the old local file were sent to the server; the file was renamed.");
            }

            Plugin.Log("Known doors: " + KnownDoors.Count + " door(s) read from the server.");
            DoorsChanged?.Invoke();
        }
        catch (Exception e)
        {
            Plugin.LogError("Known doors could not be read from the server: " + e.Message);
        }
        finally
        {
            _doorsLoading = false;
        }
    }

    /// <summary>A door that needs a key was looked at: it shows on the map from now on (kept on the server; a door within 2 m of a known one counts as the same).</summary>
    internal static void DoorKnown(string key, Vector3 world)
    {
        LoadDoors();
        if (!_doorsLoaded)
        {
            return; // the list is not there yet; the door is told when it is looked at again
        }

        var map = FastTravel.CurrentMap();
        for (var i = 0; i < KnownDoors.Count; i++)
        {
            var door = KnownDoors[i];
            if (door.Map == map && door.Key == key && (door.X - world.x) * (door.X - world.x) + (door.Z - world.z) * (door.Z - world.z) < 4f)
            {
                if (door.Y == 0f && world.y != 0f)
                {
                    KnownDoors[i] = (door.Map, door.Key, door.X, world.y, door.Z); // a door of the first version gets its height
                    Tell(map, key, world);
                    DoorsChanged?.Invoke();
                }

                return;
            }
        }

        KnownDoors.Add((map, key, world.x, world.y, world.z));
        Tell(map, key, world);
        DoorsChanged?.Invoke();
    }

    private static async void Tell(string map, string key, Vector3 world)
    {
        try
        {
            await SPT.Common.Http.RequestHandler.PostJsonAsync("/pro/doors", new Newtonsoft.Json.Linq.JObject { ["Add"] = new Newtonsoft.Json.Linq.JArray { DoorJson(map, key, world.x, world.y, world.z) } }.ToString(Newtonsoft.Json.Formatting.None));
        }
        catch (Exception e)
        {
            Plugin.LogError("A known door could not be sent to the server: " + e.Message);
        }
    }
    /// <summary>The key ring changed: the doors are drawn again (green for a key that is in the ring now).</summary>
    internal static void RingChanged() => DoorsChanged?.Invoke();

    /// <summary>The doors of this map the player has looked at (key template id and the position in the world).</summary>
    internal static List<(string Key, Vector3 World)> DoorsOf(string map)
    {
        LoadDoors();
        return KnownDoors.Where(d => d.Map == map).Select(d => (d.Key, new Vector3(d.X, d.Y, d.Z))).ToList();
    }
}