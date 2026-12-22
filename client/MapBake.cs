using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EFT;
using EFT.Interactive;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Professional;

#if MAPBAKE
/// <summary>
/// The view from above of a map for the transit editor and the world map (author 2026-12-14: "ja für den transiteditor ... nur von oben"; the old SCAN and BAKE are gone:
/// "das alte scannen und baken kann doch raus"). RAYS in the mod settings (Z Debug, MAP BAKE): from the main menu it starts a raid on that map without bots and bosses at noon
/// in clear weather, in a raid on that map it starts at once. One ray straight down for every half metre, drawn as the live map draws it (LiveMap.TopPixel): the colour of what
/// is hit, light from its slope, dark edges where the height jumps, minefields and sniper zones reddish. What lies behind the invisible walls of the edge of the map (where one
/// can not go) stays transparent, the red zones stay (author 2026-12-14). The picture goes to maps/game/&lt;map&gt;/ with its small, grey and flat copies and map.json.
/// </summary>
internal static class MapBake
{
    /// <summary>The map key waiting for its drawing (set by RAYS, cleared when it is done).</summary>
    internal static string Pending;

    internal static bool Running { get; private set; }

    /// <summary>In the bake raid (or a bake in a raid): no markers of the mod are drawn.</summary>
    internal static bool InRaid => Running || _bakeRaid && Plugin.IsInRaid();

    /// <summary>The raid being made is the bake raid (asked from the menu, not over yet).</summary>
    internal static bool BakeRaid => _bakeRaid;

    internal static string Folder => Path.Combine(ProMaps.Folder, "game");

    private static float _readyAt;
    private static bool _stop;
    private static bool _alive;
    private static bool _bakeRaid, _seenRaid;
    private static GameObject _cover;
    private static TMPro.TextMeshProUGUI _coverText;
    private static string _title = "";

    /// <summary>The bake raid has no bots: the waves and bosses of the location are emptied before the raid is made (the client takes them from the map list of the menu, not from the server's answer).</summary>
    internal static void NoBots(JsonType.LocationSettings.Location location)
    {
        if (!_bakeRaid || location == null)
        {
            return;
        }

        location.waves = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<WildSpawnWave>(0);
        location.BossLocationSpawn = new Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BossLocationSpawn>(0);
        Plugin.Log("TEST map bake: " + location.Id + " has no bot waves and no bosses.");
    }

    /// <summary>The server is told the bake raid (no persistence, all loot containers) or its end (empty list).</summary>
    private static async void Tell(List<string> maps)
    {
        try
        {
            await ProServer.Ask("/pro/mapbake/raid", Newtonsoft.Json.JsonConvert.SerializeObject(new { Maps = maps }));
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake: the server could not be told: " + e.Message);
        }
    }

    /// <summary>RAYS of the mod settings.</summary>
    internal static void Request(string key)
    {
        var map = ProMaps.Get(key);
        if (map == null || Running)
        {
            return;
        }

        if (Plugin.IsInRaid())
        {
            if (FastTravel.CurrentMap() != map.Key)
            {
                NotificationGate.Message("Map bake: you are on another map. Leave the raid and press RAYS in the main menu.");
                return;
            }

            Pending = map.Key;
            _readyAt = Time.realtimeSinceStartup + 1f;
            ModSettings.Close();
            Plugin.Log("TEST map bake: " + map.Name + " RAYS asked in its raid, it starts now.");
            return;
        }

        Pending = map.Key;
        _readyAt = 0f;
        _bakeRaid = true;
        _seenRaid = false;
        Tell(map.Locations);
        ModSettings.Close();
        Plugin.Log("TEST map bake: " + map.Name + " RAYS asked in the menu, a raid without bots is started.");
        NotificationGate.Message("Map bake: a raid on " + map.Name + " without bots starts; the drawing begins when you are in.");
        DirectStart.StartNow();
    }

    /// <summary>The raid settings of the bake raid: no bots, no bosses, noon, clear weather.</summary>
    internal static void Apply(RaidSettings settings)
    {
        if (Pending == null || settings == null)
        {
            return;
        }

        try
        {
            var waves = settings.WavesSettings;
            waves.BotAmount = EFT.Bots.EBotAmount.NoBots;
            waves.IsBosses = false;
            settings.WavesSettings = waves;
            var bots = settings.BotSettings;
            if (bots != null)
            {
                bots.BotAmount = EFT.Bots.EBotAmount.NoBots;
                settings.BotSettings = bots;
            }

            var weather = settings.TimeAndWeatherSettings;
            weather.IsRandomTime = false;
            weather.IsRandomWeather = false;
            weather.HourOfDay = 12;
            weather.CloudinessType = EFT.Weather.ECloudinessType.Clear;
            weather.RainType = EFT.Weather.ERainType.NoRain;
            weather.FogType = EFT.Weather.EFogType.NoFog;
            settings.TimeAndWeatherSettings = weather;
            Plugin.Log("TEST map bake: the raid settings say no bots, no bosses, 12:00, clear.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake: the raid settings: " + e.Message);
        }
    }

    /// <summary>The location the bake raid picks on the map selection (null: no bake pending).</summary>
    internal static JsonType.LocationSettings.Location Pick(IEftSession session)
    {
        if (Pending == null)
        {
            return null;
        }

        var locations = session?.LocationSettings?.locations;
        if (locations == null)
        {
            return null;
        }

        JsonType.LocationSettings.Location found = null;
        foreach (var pair in locations)
        {
            var location = pair.Value;
            if (location != null && ProMaps.Get(location.Id)?.Key == Pending && (found == null || found.Locked && !location.Locked))
            {
                found = location;
            }
        }

        return found;
    }

    internal static void Tick()
    {
        // the bake raid is over (back in the menu): the server keeps and loads again
        if (_bakeRaid)
        {
            if (Plugin.IsInRaid())
            {
                _seenRaid = true;
            }
            else if (_seenRaid)
            {
                _bakeRaid = _seenRaid = false;
                Pending = null;
                Tell(new List<string>());
                Plugin.Log("TEST map bake: the bake raid is over, persistence on again.");
            }
        }

        if (Running)
        {
            // while it runs nothing takes the mouse or the keys (author 2026-12-14), only Shift + F5 stops it
            Cursor.lockState = CursorLockMode.Locked;
            Cursor.visible = false;
            if (Input.GetKeyDown(KeyCode.F5) && (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift)) && !_stop)
            {
                _stop = true;
                Plugin.Log("TEST map bake: stopped with Shift + F5.");
                Say("Stopping ...");
                if (!_alive)
                {
                    Finish(); // nothing runs any more: free at once
                }
            }

            return;
        }

        if (Pending == null)
        {
            Auto();
            return;
        }

        var player = GamePlayerOwner.MyPlayer;
        if (player == null || !Plugin.IsInRaid())
        {
            return;
        }

        if (FastTravel.CurrentMap() != Pending)
        {
            Plugin.Log("TEST map bake: the raid is on " + FastTravel.CurrentMap() + ", not on " + Pending + " - the bake is dropped.");
            NotificationGate.Message("Map bake: this raid is not on the map to bake; dropped.");
            Pending = null;
            return;
        }

        if (_readyAt <= 0f)
        {
            _readyAt = Time.realtimeSinceStartup + 8f; // the scene settles after the raid came up
            return;
        }

        if (Time.realtimeSinceStartup < _readyAt)
        {
            return;
        }

        Running = true;
        Plugin.Instance?.StartCoroutine(RaysRaid(ProMaps.Get(Pending), player.Position));
    }

    private static object _checked;
    private static float _checkAt;

    /// <summary>
    /// Entering a map without a drawing, or one that changed, draws it at once (author 2026-12-14: "wenn ich die karte betrete und es gibt keinen bake automatisch erzeugen,
    /// kannst du auf die karte einen hash machen? das er dann erneut scannt? und die kartendaten aus allen profilen löscht?"). The hash is made of the game version, the scenes
    /// of the map and its terrains; a changed map also deletes what the live map drew of it in every profile.
    /// </summary>
    private static void Auto()
    {
        var world = Comfort.Common.Singleton<GameWorld>.Instance;
        if (world == null || !Plugin.IsInRaid() || GamePlayerOwner.MyPlayer == null)
        {
            _checkAt = 0f;
            return;
        }

        if (Il2.Same(world, _checked))
        {
            return;
        }

        if (_checkAt <= 0f)
        {
            _checkAt = Time.realtimeSinceStartup + 8f; // the scene settles first
            return;
        }

        if (Time.realtimeSinceStartup < _checkAt)
        {
            return;
        }

        _checked = world;
        _checkAt = 0f;
        try
        {
            var map = ProMaps.Get(FastTravel.CurrentMap());
            if (map == null)
            {
                return;
            }

            var hash = SceneHash(map);
            var file = Path.Combine(Folder, map.Locations[0], "map.json");
            var json = File.Exists(file) ? JObject.Parse(File.ReadAllText(file)) : null;
            var had = (string)json?["Version"];
            if (had == null && json?["Hash"] != null)
            {
                // drawn with the old hash (scenes and terrains in it): the drawing stays and takes the new one
                json["Hash"] = hash;
                json["Version"] = hash;
                File.WriteAllText(file, json.ToString());
                Plugin.Log("TEST map bake: " + map.Name + " has a drawing with the old hash, it keeps it and takes the new one (" + hash + ") - no RAYS.");
                return;
            }

            var floors = File.Exists(Path.Combine(Folder, map.Locations[0], LiveMap.FloorsFile)) && File.Exists(Path.Combine(Folder, map.Locations[0], LiveMap.ShapeFile));
            if (had == hash && floors)
            {
                Plugin.Log("TEST map bake: " + map.Name + " is drawn and unchanged (hash " + hash + ").");
                return;
            }

            if (had == hash)
            {
                Plugin.Log("TEST map bake: " + map.Name + " has no floors or shape yet (inside or outside, the fog), RAYS starts by itself.");
                NotificationGate.Message("Map bake: " + map.Name + " gets its floors, it is drawn now.");
                Pending = map.Key;
                _readyAt = Time.realtimeSinceStartup + 1f;
                return;
            }

            var changed = had != null; // the live drawing goes only when the new miniature differs (RaysRaid)
            Plugin.Log("TEST map bake: " + map.Name + (changed ? " changed (hash " + had + " -> " + hash + ")" : File.Exists(file) ? " has an old drawing without hash" : " has no drawing") + ", RAYS starts by itself.");
            NotificationGate.Message("Map bake: " + map.Name + (changed ? " changed" : " is not drawn yet") + ", it is drawn now.");
            Pending = map.Key;
            _readyAt = Time.realtimeSinceStartup + 1f;
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake: the check of the map: " + e.Message);
        }
    }

    /// <summary>
    /// The hash of a map: the game version and the map (author 2026-12-14: "warum baked der jetzt schon wieder?"). The scenes and terrains loaded were in it, but the game streams them in
    /// by where the player is, so the same map gave another hash in the next raid; a change of the map comes with a new game version.
    /// </summary>
    private static string SceneHash(ProMaps.Map map)
    {
        using var sha = System.Security.Cryptography.SHA1.Create();
        var bytes = sha.ComputeHash(System.Text.Encoding.UTF8.GetBytes(Application.version + "|" + map.Key));
        return BitConverter.ToString(bytes, 0, 8).Replace("-", "").ToLowerInvariant();
    }

    /// <summary>The maps under a roof: drawn from under the ceiling of the floor the player stands on.</summary>
    private static readonly HashSet<string> Indoor = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "factory", "laboratory", "labyrinth" };

    private static IEnumerator RaysRaid(ProMaps.Map map, Vector3 feet)
    {
        var standing = new Vector2(feet.x, feet.z);
        var inside = Indoor.Contains(map.Key);
        _alive = true;
        _stop = false;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _title = map.Name;
        Cover(true);
        Say("reading the map ...");
        yield return null;
        var key = map.Locations[0];
        var folder = Path.Combine(Folder, key);
        Vector2 min, max;
        List<Vector2[]> borders;
        try
        {
            (min, max, borders) = Area(map);
            LiveMap.PrepareBake();
            Hide();
            var old = Path.Combine(folder, "map.json");
            _oldSmallHash = File.Exists(old) ? (string)JObject.Parse(File.ReadAllText(old))["SmallHash"] : null;
            _smallHash = null;
            Clear(folder);
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake rays: " + e);
            Finish();
            yield break;
        }

        // half a metre a pixel on every map (author 2026-12-14: no limit of 6 M rays any more, the big maps were coarser)
        var ppm = 2f;
        var w = Mathf.CeilToInt((max.x - min.x) * ppm);
        var h = Mathf.CeilToInt((max.y - min.y) * ppm);
        var step = 1f / ppm;
        var pixels = new Color32[w * h];
        var heights = new float[w * h];
        var water = new bool[w * h];
        var floorCount = new byte[w * h]; // every floor and roof over each other, for inside or outside in the raid (author 2026-12-14: "alle etagen einsammeln")
        var floorY = new List<short>(w * h * 2);
        var slice = System.Diagnostics.Stopwatch.StartNew();
        for (var y = 0; y < h && !_stop; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var at = min + new Vector2((x + 0.5f) * step, (y + 0.5f) * step);
                if (inside ? !LiveMap.UnderRoofPixel(at, feet.y, out pixels[i], out heights[i]) : !LiveMap.TopPixel(at, out pixels[i], out heights[i]))
                {
                    pixels[i] = new Color32(0, 0, 0, 0); // nothing under the ray (under a roof: outside the building): transparent
                }
                else if (!inside)
                {
                    water[i] = LiveMap.LastWasWater;
                }

                floorCount[i] = (byte)LiveMap.Surfaces(at, floorY);
            }

            if (slice.ElapsedMilliseconds > 25)
            {
                Say("rays - " + (y * 100 / h) + " %");
                yield return null;
                slice.Restart();
            }
        }

        if (_stop)
        {
            Finish();
            yield break;
        }

        Say("floors ...");
        yield return null;
        try
        {
            var file = Path.Combine(folder, LiveMap.FloorsFile);
            Directory.CreateDirectory(folder);
            using (var stream = new System.IO.Compression.GZipStream(File.Create(file), System.IO.Compression.CompressionLevel.Optimal))
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(w);
                writer.Write(h);
                writer.Write(min.x);
                writer.Write(min.y);
                writer.Write(step);
                writer.Write(floorCount);
                foreach (var y in floorY)
                {
                    writer.Write(y);
                }
            }

            Plugin.Log("TEST map bake: " + floorY.Count + " floor(s) and roof(s) over each other saved (" + (new FileInfo(file).Length / 1024) + " KB), for inside or outside in the raid.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake rays: the floors could not be saved: " + e.Message);
        }

        floorCount = null;
        floorY = null;
        Say("lines ...");
        yield return null;
        var reach = Reachable(min, max, borders, standing);
        var hidden = 0;
        var drawnAll = w * h; // before the cut: the share behind the edge is of this
        var walkable = new bool[w * h]; // the picture is cut to these: water and zones beyond them go (author 2026-12-14: "da hätte er doch schneiden können")
        var edged = (Color32[])pixels.Clone();
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                var i = y * w + x;
                var at = min + new Vector2((x + 0.5f) * step, (y + 0.5f) * step);
                if (reach != null && !reach.Can(at) && !LiveMap.InZone(at) && !water[i]) // water stays too (author 2026-12-14: "in den bakes blenden wir leider das wasser aus")
                {
                    edged[i] = new Color32(0, 0, 0, 0); // behind the edge of the map: transparent, the red zones stay (author 2026-12-14)
                    hidden++;
                    continue;
                }

                walkable[i] = reach == null || reach.Can(at);

                var here = heights[i];
                if (float.IsNaN(here))
                {
                    continue;
                }

                // dark edges on the higher side where the height jumps (walls, roof edges), as on the live map
                foreach (var n in new[] { y * w + Math.Max(0, x - 1), y * w + Math.Min(w - 1, x + 1), Math.Max(0, y - 1) * w + x, Math.Min(h - 1, y + 1) * w + x })
                {
                    if (!float.IsNaN(heights[n]) && here - heights[n] > 1.2f)
                    {
                        edged[i] = LiveMap.EdgeColour(pixels[i]);
                        break;
                    }
                }
            }

            if (slice.ElapsedMilliseconds > 25)
            {
                yield return null;
                slice.Restart();
            }
        }

        pixels = edged;
        edged = null;
        heights = null;
        water = null;

        // cut to what is drawn (author 2026-12-14: "abschneiden da wo keine karte ist und nicht betretbar aussen rum"), two pixels of room
        int cx0 = w, cy0 = h, cx1 = -1, cy1 = -1;
        for (var y = 0; y < h; y++)
        {
            for (var x = 0; x < w; x++)
            {
                if (pixels[y * w + x].a > 0 && walkable[y * w + x])
                {
                    cx0 = Math.Min(cx0, x);
                    cx1 = Math.Max(cx1, x);
                    cy0 = Math.Min(cy0, y);
                    cy1 = Math.Max(cy1, y);
                }
            }
        }

        if (cx1 >= 0)
        {
            cx0 = Math.Max(0, cx0 - 2);
            cy0 = Math.Max(0, cy0 - 2);
            cx1 = Math.Min(w - 1, cx1 + 2);
            cy1 = Math.Min(h - 1, cy1 + 2);
            var cw = cx1 - cx0 + 1;
            var ch = cy1 - cy0 + 1;
            var cut = new Color32[cw * ch];
            for (var y = 0; y < ch; y++)
            {
                Array.Copy(pixels, (y + cy0) * w + cx0, cut, y * cw, cw);
            }

            walkable = null;

            Plugin.Log("TEST map bake: cut from " + w + " x " + h + " to " + cw + " x " + ch + " (what is drawn).");
            var origin = min;
            min = origin + new Vector2(cx0 * step, cy0 * step);
            max = origin + new Vector2((cx1 + 1) * step, (cy1 + 1) * step);
            pixels = cut;
            w = cw;
            h = ch;
        }
        else
        {
            max = min + new Vector2(w * step, h * step); // the picture's own size
        }
        Say("saving ...");
        yield return null;
        JArray markers;
        try
        {
            markers = Markers();
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake rays: the markers: " + e.Message);
            markers = new JArray();
        }

        try
        {
            // the shape of the map (where the picture is not transparent), for the fog of the raid map read beside the game (author 2026-12-14)
            var bits = new byte[(w * h + 7) / 8];
            for (var i = 0; i < w * h; i++)
            {
                if (pixels[i].a > 0)
                {
                    bits[i >> 3] |= (byte)(1 << (i & 7));
                }
            }

            using var stream = new System.IO.Compression.GZipStream(File.Create(Path.Combine(folder, LiveMap.ShapeFile)), System.IO.Compression.CompressionLevel.Optimal);
            using var writer = new BinaryWriter(stream);
            writer.Write(w);
            writer.Write(h);
            writer.Write(min.x);
            writer.Write(min.y);
            writer.Write(max.x);
            writer.Write(max.y);
            writer.Write(bits);
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake rays: the shape could not be saved: " + e.Message);
        }

        var layers = new JArray();
        SaveDrawn(map, folder, "Ground Floor", "Ground_Floor.png", 0, null, pixels, w, h, min, max, new List<(Vector3, Vector3)> { (new Vector3(min.x, min.y, -100f), new Vector3(max.x, max.y, 100f)) }, layers, true, key);
        pixels = null;
        try
        {
            var json = new JObject
            {
                ["Rotation"] = map.Rotation,
                ["Bounds"] = new JObject { ["Min"] = Xy(min), ["Max"] = Xy(max) },
                ["DefaultLevel"] = 0,
                ["BakedBy"] = "FireWorx",
                ["Hash"] = SceneHash(map),
                ["Version"] = SceneHash(map),
                ["SmallHash"] = _smallHash,
                ["Layers"] = layers,
                ["Markers"] = markers,
            };
            File.WriteAllText(Path.Combine(folder, "map.json"), json.ToString());
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake rays: map.json could not be written: " + e.Message);
        }

        // the live drawings of all profiles go only when the miniature changed (author 2026-12-14: "wenn der hash der miniatur sich ändert, löscht er die profildaten")
        if (_oldSmallHash != null && _smallHash != null && _oldSmallHash != _smallHash)
        {
            LiveMap.ForgetMap(map.Key);
            Plugin.Log("TEST map bake: " + map.Name + " looks different (miniature " + _oldSmallHash + " -> " + _smallHash + "), the live map of all profiles is deleted.");
        }
        else
        {
            Plugin.Log("TEST map bake: " + map.Name + " miniature " + (_oldSmallHash == null ? "new (" + _smallHash + ")" : "unchanged (" + _smallHash + ")") + ", the live maps stay.");
        }

        FreeMemory();
        Finish();
        ProMaps.Reload();
        LiveMap.BakeChanged();
        RaidMap.Reset();
        Plugin.Log("TEST map bake rays: " + map.Name + " drawn by " + (w * h) + " rays (" + w + " x " + h + ", " + ppm.ToString("0.00") + " pixel a metre, " + (inside ? "under the roof at " + feet.y.ToString("0.0") + " m, " : "") + markers.Count + " marker(s), " + (hidden * 100L / Math.Max(1, drawnAll)) + " % behind the edge of the map transparent) in " + (watch.ElapsedMilliseconds / 1000) + " s, in " + folder + ".");
        NotificationGate.Message("Map bake: " + map.Name + " drawn by rays (" + (watch.ElapsedMilliseconds / 1000) + " s).");
    }

    /// <summary>
    /// The markers from the game itself (author 2026-12-14: "die marker und namen sind eigentlich aus dem original spiel"): the exits (secret ones apart), the transits, the
    /// switches and the doors with their key. Positions as map positions (x, z, height).
    /// </summary>
    private static JArray Markers()
    {
        var list = new JArray();
        void Add(string text, string category, string item, Vector3 world)
        {
            var marker = new JObject { ["Text"] = text, ["Category"] = category, ["Position"] = new JObject { ["x"] = Math.Round(world.x, 2), ["y"] = Math.Round(world.z, 2), ["z"] = Math.Round(world.y, 2) } };
            if (item != null)
            {
                marker["Item"] = item;
            }

            list.Add(marker);
        }

        foreach (var exit in UnityEngine.Object.FindObjectsOfType<ExfiltrationPoint>(true))
        {
            var name = exit?.Settings?.Name;
            if (string.IsNullOrEmpty(name))
            {
                continue;
            }

            var secret = exit.TryCast<EFT.Interactive.SecretExfiltrations.SecretExfiltrationPoint>() != null;
            Add(name.Localized() + (secret ? " (Secret)" : ""), secret ? "Secret" : "Extract", null, exit.transform.position);
        }

        foreach (var transit in UnityEngine.Object.FindObjectsOfType<TransitPoint>(true))
        {
            var target = transit?.parameters == null ? null : FastTravel.Key(transit.parameters.location);
            if (!string.IsNullOrEmpty(target))
            {
                Add("Transit to " + FastTravel.MapName(target), "Transit", null, transit.transform.position);
            }
        }

        foreach (var button in UnityEngine.Object.FindObjectsOfType<Switch>(true))
        {
            if (button != null)
            {
                Add(button.name, "Switch", null, button.transform.position);
            }
        }

        foreach (var door in UnityEngine.Object.FindObjectsOfType<Door>(true))
        {
            if (door != null && !string.IsNullOrEmpty(door.KeyId))
            {
                Add(door.name, "LockedDoor", door.KeyId, door.transform.position);
            }
        }

        Plugin.Log("TEST map bake: " + list.Count + " marker(s) read from the game (exits, transits, switches, doors with a key).");
        return list;
    }

    /// <summary>The old pictures of the map go first (the floors and the scan of the old bake, author 2026-12-14).</summary>
    private static void Clear(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var file in Directory.GetFiles(folder))
        {
            File.Delete(file);
        }

        foreach (var sub in Directory.GetDirectories(folder))
        {
            Directory.Delete(sub, true);
        }
    }

    /// <summary>The area of the map from the invisible walls of its edge (layer LevelBorder), and those walls from above as turned boxes.</summary>
    private static (Vector2 Min, Vector2 Max, List<Vector2[]> Borders) Area(ProMaps.Map map)
    {
        var min = new Vector2(float.MaxValue, float.MaxValue);
        var max = new Vector2(float.MinValue, float.MinValue);
        var borders = new List<Vector2[]>();
        var layer = LayerMask.NameToLayer("LevelBorder");
        if (layer >= 0)
        {
            foreach (var collider in UnityEngine.Object.FindObjectsOfType<Collider>())
            {
                try
                {
                    if (collider == null || collider.gameObject.layer != layer)
                    {
                        continue;
                    }

                    var b = collider.bounds;
                    min = Vector2.Min(min, new Vector2(b.min.x, b.min.z));
                    max = Vector2.Max(max, new Vector2(b.max.x, b.max.z));
                    var t = collider.transform;
                    Vector3 centre, size;
                    var box = collider.TryCast<BoxCollider>();
                    var mesh = box == null ? collider.TryCast<MeshCollider>() : null;
                    if (box != null)
                    {
                        centre = box.center;
                        size = box.size;
                    }
                    else if (mesh != null && mesh.sharedMesh != null)
                    {
                        centre = mesh.sharedMesh.bounds.center;
                        size = mesh.sharedMesh.bounds.size;
                    }
                    else
                    {
                        continue;
                    }

                    var half = size / 2f;
                    borders.Add(new[] { new Vector3(-half.x, 0f, -half.z), new Vector3(half.x, 0f, -half.z), new Vector3(half.x, 0f, half.z), new Vector3(-half.x, 0f, half.z) }
                        .Select(c => t.TransformPoint(centre + c)).Select(p => new Vector2(p.x, p.z)).ToArray());
                }
                catch (Exception)
                {
                }
            }
        }

        if (borders.Count == 0 || (max - min).x > 4000f || (max - min).y > 4000f)
        {
            min = new Vector2(float.MaxValue, float.MaxValue);
            max = new Vector2(float.MinValue, float.MinValue);
            foreach (var terrain in Terrain.activeTerrains)
            {
                if (terrain != null && terrain.terrainData != null)
                {
                    var at = terrain.transform.position;
                    var size = terrain.terrainData.size;
                    min = Vector2.Min(min, new Vector2(at.x, at.z));
                    max = Vector2.Max(max, new Vector2(at.x + size.x, at.z + size.z));
                }
            }

            if (min.x > max.x || (max - min).x > 4000f || (max - min).y > 4000f)
            {
                min = map.Min;
                max = map.Max;
            }
        }

        Plugin.Log("TEST map bake: the area " + Mathf.RoundToInt(min.x) + "," + Mathf.RoundToInt(min.y) + " to " + Mathf.RoundToInt(max.x) + "," + Mathf.RoundToInt(max.y) + " (" + borders.Count + " level border(s)).");
        return (min - new Vector2(10f, 10f), max + new Vector2(10f, 10f), borders);
    }

    private sealed class Reach
    {
        public Vector2 Min;
        public int W, H;
        public bool[] Cells;

        public bool Can(Vector2 at)
        {
            var x = Mathf.FloorToInt(at.x - Min.x);
            var y = Mathf.FloorToInt(at.y - Min.y);
            return x >= 0 && y >= 0 && x < W && y < H && Cells[y * W + x];
        }
    }

    /// <summary>
    /// The places one can reach (author 2026-12-14): from where the player stood, every metre not behind an invisible wall of the edge of the map. Null when the walls
    /// leave less than 15 % (then they did not close).
    /// </summary>
    private static Reach Reachable(Vector2 min, Vector2 max, List<Vector2[]> borders, Vector2 standing)
    {
        // a box over the whole map is the bounds of a mesh around everything, not a wall
        var walls = borders.Where(c => Mathf.Min((c[1] - c[0]).magnitude, (c[2] - c[1]).magnitude) <= 100f).ToList();
        if (walls.Count == 0)
        {
            return null;
        }

        var w = Mathf.CeilToInt(max.x - min.x);
        var h = Mathf.CeilToInt(max.y - min.y);
        var blocked = new bool[w * h];
        foreach (var corners in walls)
        {
            // a little bigger on both sides: a thin wall still closes between the metres
            var u = (corners[1] - corners[0]).normalized * 1.1f;
            var v = (corners[3] - corners[0]).normalized * 1.1f;
            var grown = new[] { corners[0] - u - v, corners[1] + u - v, corners[2] + u + v, corners[3] - u + v };
            var x0 = Math.Max(0, Mathf.FloorToInt(grown.Min(c => c.x) - min.x));
            var x1 = Math.Min(w - 1, Mathf.CeilToInt(grown.Max(c => c.x) - min.x));
            var y0 = Math.Max(0, Mathf.FloorToInt(grown.Min(c => c.y) - min.y));
            var y1 = Math.Min(h - 1, Mathf.CeilToInt(grown.Max(c => c.y) - min.y));
            for (var y = y0; y <= y1; y++)
            {
                for (var x = x0; x <= x1; x++)
                {
                    if (InQuad(grown, min.x + x + 0.5f, min.y + y + 0.5f))
                    {
                        blocked[y * w + x] = true;
                    }
                }
            }
        }

        var sx = Mathf.Clamp(Mathf.FloorToInt(standing.x - min.x), 0, w - 1);
        var sy = Mathf.Clamp(Mathf.FloorToInt(standing.y - min.y), 0, h - 1);
        var cells = new bool[blocked.Length];
        var queue = new Queue<int>();
        var start = sy * w + sx;
        blocked[start] = false;
        cells[start] = true;
        queue.Enqueue(start);
        var count = 0;
        while (queue.Count > 0)
        {
            var q = queue.Dequeue();
            count++;
            int qx = q % w;
            foreach (var nb in new[] { q - 1, q + 1, q - w, q + w })
            {
                if (nb >= 0 && nb < cells.Length && (nb == q - 1 ? qx > 0 : nb == q + 1 ? qx < w - 1 : true) && !cells[nb] && !blocked[nb])
                {
                    cells[nb] = true;
                    queue.Enqueue(nb);
                }
            }
        }

        // what the walls close in on every side (buildings with invisible walls round their roofs) belongs to the map too (author 2026-12-14: "schwarze dächer"): only what is
        // connected to the outer edge of the area stays out
        var outer = new bool[cells.Length];
        var edge = new Queue<int>();
        for (var x = 0; x < w; x++)
        {
            foreach (var e in new[] { x, (h - 1) * w + x })
            {
                if (!cells[e] && !outer[e])
                {
                    outer[e] = true;
                    edge.Enqueue(e);
                }
            }
        }

        for (var y = 0; y < h; y++)
        {
            foreach (var e in new[] { y * w, y * w + w - 1 })
            {
                if (!cells[e] && !outer[e])
                {
                    outer[e] = true;
                    edge.Enqueue(e);
                }
            }
        }

        while (edge.Count > 0)
        {
            var q = edge.Dequeue();
            int qx = q % w;
            foreach (var nb in new[] { q - 1, q + 1, q - w, q + w })
            {
                if (nb >= 0 && nb < cells.Length && (nb == q - 1 ? qx > 0 : nb == q + 1 ? qx < w - 1 : true) && !cells[nb] && !outer[nb])
                {
                    outer[nb] = true;
                    edge.Enqueue(nb);
                }
            }
        }

        var holes = 0;
        for (var i = 0; i < cells.Length; i++)
        {
            if (!cells[i] && !outer[i])
            {
                cells[i] = true;
                holes++;
                count++;
            }
        }

        var share = count * 100 / Math.Max(1, cells.Length);
        Plugin.Log("TEST map bake: " + share + " % of the map can be reached (" + walls.Count + " border wall(s), " + holes + " m2 closed in by walls added).");
        return share < 15 ? null : new Reach { Min = min, W = w, H = h, Cells = cells };
    }

    /// <summary>Whether a point lies in a quad (its corners in turn).</summary>
    private static bool InQuad(Vector2[] q, float x, float y)
    {
        var inside = false;
        for (int i = 0, j = q.Length - 1; i < q.Length; j = i++)
        {
            if ((q[i].y > y) != (q[j].y > y) && x < (q[j].x - q[i].x) * (y - q[i].y) / (q[j].y - q[i].y) + q[i].x)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    /// <summary>A drawn picture saved (the view from above, also small, grey and flat) and noted for map.json.</summary>
    private static void SaveDrawn(ProMaps.Map map, string folder, string name, string file, int level, string building, Color32[] pixels, int width, int height, Vector2 min, Vector2 max,
        List<(Vector3 Min, Vector3 Max)> boxes, JArray layers, bool main, string key)
    {
        Texture2D picture = null;
        try
        {
            picture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            picture.SetPixels32(pixels);
            picture.Apply(false);
            File.WriteAllBytes(Path.Combine(folder, file), picture.EncodeToPNG());
            string small = null;
            if (main)
            {
                var smallFile = file.Substring(0, file.Length - 4) + "_small.png";
                small = "game/" + key + "/" + smallFile;
                _smallHash = Small(picture, Path.Combine(folder, smallFile));
            }

            var layer = new JObject
            {
                ["Name"] = name,
                ["Level"] = level,
                ["Image"] = "game/" + key + "/" + file,
                ["Small"] = small,
                ["Aligned"] = true, // along the world: x to the right, z up
                ["ImageBounds"] = new JObject { ["Min"] = Xy(min), ["Max"] = Xy(max) },
                ["GameBounds"] = new JArray(boxes.Select(b => new JObject { ["Min"] = Xyz(b.Min), ["Max"] = Xyz(b.Max) })),
            };
            if (building != null)
            {
                layer["Building"] = building;
            }

            layers.Add(layer);
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake: " + name + " (" + file + ") could not be saved: " + e);
        }

        if (picture != null)
        {
            UnityEngine.Object.Destroy(picture);
        }
    }

    private static JObject Xy(Vector2 v) => new JObject { ["x"] = Math.Round(v.x, 2), ["y"] = Math.Round(v.y, 2) };

    private static JObject Xyz(Vector3 v) => new JObject { ["x"] = Math.Round(v.x, 2), ["y"] = Math.Round(v.y, 2), ["z"] = Math.Round(v.z, 2) };

    /// <summary>The small copies of the main floor for the world map: 1024 wide, and its grey and flat versions.</summary>
    private static string _oldSmallHash, _smallHash;

    /// <summary>The hash of the miniature, its colours a little coarse (a pixel that differs by a shade does not count).</summary>
    private static string PictureHash(Texture2D picture)
    {
        var pixels = picture.GetPixels32();
        var bytes = new byte[pixels.Length * 4];
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            bytes[i * 4] = (byte)(p.r >> 4);
            bytes[i * 4 + 1] = (byte)(p.g >> 4);
            bytes[i * 4 + 2] = (byte)(p.b >> 4);
            bytes[i * 4 + 3] = (byte)(p.a >> 4);
        }

        using var sha = System.Security.Cryptography.SHA1.Create();
        return BitConverter.ToString(sha.ComputeHash(bytes), 0, 8).Replace("-", "").ToLowerInvariant();
    }

    private static string Small(Texture2D picture, string path)
    {
        var width = 1024;
        var height = Mathf.Max(1, Mathf.RoundToInt(width * (float)picture.height / picture.width));
        var rt = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        var previous = RenderTexture.active;
        Graphics.Blit(picture, rt);
        RenderTexture.active = rt;
        var small = new Texture2D(width, height, TextureFormat.RGBA32, false);
        small.ReadPixels(new Rect(0f, 0f, width, height), 0, 0, false);
        small.Apply(false);
        var hash = PictureHash(small);
        RenderTexture.active = previous;
        RenderTexture.ReleaseTemporary(rt);
        File.WriteAllBytes(path, small.EncodeToPNG());
        UnityEngine.Object.Destroy(small);
        var stem = path.Substring(0, path.Length - 4);
        Grey(path, stem + "_grey.png", false);
        Grey(path, stem + "_flat.png", true);
        return hash;
    }

    /// <summary>The grey (or flat grey) copy of the small picture, as the world map shows the maps not seen yet (the same colours as WorldMapMaps).</summary>
    private static void Grey(string source, string target, bool flat)
    {
        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
        if (!texture.LoadImage(File.ReadAllBytes(source)))
        {
            UnityEngine.Object.Destroy(texture);
            return;
        }

        var pixels = texture.GetPixels32();
        for (var i = 0; i < pixels.Length; i++)
        {
            var p = pixels[i];
            if (flat)
            {
                pixels[i] = p.a > 8 ? new Color32(150, 150, 150, 255) : new Color32(0, 0, 0, 0);
                continue;
            }

            var lum = 0.299f * p.r + 0.587f * p.g + 0.114f * p.b;
            var g = (byte)Mathf.Clamp(38f + lum * 0.42f, 0f, 255f);
            pixels[i] = new Color32(g, g, g, p.a);
        }

        texture.SetPixels32(pixels);
        texture.Apply();
        File.WriteAllBytes(target, texture.EncodeToPNG());
        UnityEngine.Object.Destroy(texture);
    }

    /// <summary>Gives the memory of big arrays and textures no longer used back (between the steps of a bake).</summary>
    private static void FreeMemory()
    {
        try
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            Il2CppSystem.GC.Collect();
        }
        catch (Exception)
        {
        }
    }

    /// <summary>The colliders of loose loot, bodies and bots the rays could hit, switched off while it draws (author 2026-12-14: "kannst du losen loot skippen und bots und leichen?").</summary>
    private static readonly List<Collider> Hidden = new List<Collider>();

    private static void Hide()
    {
        Hidden.Clear();
        var mask = LiveMap.RayMask;
        void Off(Component holder)
        {
            if (holder == null)
            {
                return;
            }

            foreach (var collider in holder.GetComponentsInChildren<Collider>(false))
            {
                if (collider != null && collider.enabled && (mask & (1 << collider.gameObject.layer)) != 0 && collider.TryCast<CharacterController>() == null)
                {
                    collider.enabled = false;
                    Hidden.Add(collider);
                }
            }
        }

        var loot = 0;
        var players = 0;
        foreach (var item in UnityEngine.Object.FindObjectsOfType<EFT.Interactive.LootItem>()) // also the bodies
        {
            Off(item);
            loot++;
        }

        foreach (var player in UnityEngine.Object.FindObjectsOfType<Player>())
        {
            Off(player);
            players++;
        }

        // the cars of the vehicle exits (V-Ex, author 2026-12-14: "kannst du die v-ex auslassen im ray"): what belongs to an exit that wants money, and near it what is named
        // like a car
        var cars = new HashSet<string>();
        var carName = new System.Text.RegularExpressions.Regex("car|vehicle|vex|exfil|extract|lada|niva|uaz|truck|van", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        foreach (var exit in UnityEngine.Object.FindObjectsOfType<ExfiltrationPoint>(true))
        {
            if (exit == null || exit.Requirements == null || !exit.Requirements.Any(r => r != null && r.Requirement == ERequirementState.TransferItem))
            {
                continue;
            }

            var before = Hidden.Count;
            Off(exit);
            foreach (var collider in Physics.OverlapSphere(exit.transform.position, 15f, mask, QueryTriggerInteraction.Ignore))
            {
                if (collider == null || !collider.enabled)
                {
                    continue;
                }

                var named = false;
                var t = collider.transform;
                for (var up = 0; up < 6 && t != null && !named; up++, t = t.parent)
                {
                    named = carName.IsMatch(t.name);
                }

                if (named)
                {
                    collider.enabled = false;
                    Hidden.Add(collider);
                    cars.Add(collider.transform.root.name);
                }
            }

            Plugin.Log("TEST map bake: V-Ex " + exit.Settings?.Name + ": " + (Hidden.Count - before) + " collider(s) off.");
        }

        if (cars.Count > 0)
        {
            Plugin.Log("TEST map bake: V-Ex objects left out: " + string.Join(", ", cars) + ".");
        }

        // the BTR (Streets, Woods; author 2026-12-14: "btr raus"): everything named like it
        var btr = 0;
        foreach (var collider in UnityEngine.Object.FindObjectsOfType<Collider>())
        {
            if (collider == null || !collider.enabled || (mask & (1 << collider.gameObject.layer)) == 0 || collider.TryCast<CharacterController>() != null)
            {
                continue;
            }

            var t = collider.transform;
            var named = false;
            for (var up = 0; up < 8 && t != null && !named; up++, t = t.parent)
            {
                named = t.name.IndexOf("btr", StringComparison.OrdinalIgnoreCase) >= 0;
            }

            if (named)
            {
                collider.enabled = false;
                Hidden.Add(collider);
                btr++;
            }
        }

        Plugin.Log("TEST map bake: BTR left out (" + btr + " collider(s) off).");

        // every open door shut while it draws (author 2026-12-14: "alle türen schliessen"), put back after
        Doors.Clear();
        foreach (var door in UnityEngine.Object.FindObjectsOfType<Door>())
        {
            try
            {
                if (door == null || string.IsNullOrEmpty(door.Id) || door.DoorState != EDoorState.Open)
                {
                    continue;
                }

                var info = door.GetStatusInfo(true);
                Doors.Add((door, (EDoorState)info.State, info.Angle));
                door.SetInitialSyncState(new WorldInteractiveObject.InteractiveObjectStatusInfo(door.Id, EDoorState.Shut, door.CloseAngle));
            }
            catch (Exception)
            {
            }
        }

        Plugin.Log("TEST map bake: " + loot + " loose loot item(s) and bodies, " + players + " player(s) and bot(s) skipped (" + Hidden.Count + " collider(s) off), " + Doors.Count + " open door(s) shut.");
    }

    private static readonly List<(Door Door, EDoorState State, float Angle)> Doors = new List<(Door, EDoorState, float)>();

    private static void Finish()
    {
        foreach (var collider in Hidden)
        {
            Safe(() =>
            {
                if (collider != null)
                {
                    collider.enabled = true;
                }
            });
        }

        Hidden.Clear();
        foreach (var (door, state, angle) in Doors)
        {
            Safe(() =>
            {
                if (door != null)
                {
                    door.SetInitialSyncState(new WorldInteractiveObject.InteractiveObjectStatusInfo(door.Id, state, angle)); // opened again as they were
                }
            });
        }

        Doors.Clear();
        Pending = null;
        Running = false;
        _alive = false;
        _stop = false;
        Safe(() => Cover(false));
    }

    private static void Safe(Action step)
    {
        try
        {
            step();
        }
        catch (Exception e)
        {
            Plugin.LogError("Map bake: putting back: " + e.Message);
        }
    }

    /// <summary>The screen while it bakes: a cover over everything that takes every click, with what it does and how to stop it.</summary>
    private static void Cover(bool on)
    {
        if (!on)
        {
            if (_cover != null)
            {
                UnityEngine.Object.Destroy(_cover);
            }

            _cover = null;
            _coverText = null;
            MessagesPanel.LockInput(false);
            return;
        }

        MessagesPanel.LockInput(true);
        if (_cover != null)
        {
            return;
        }

        _cover = Il2.Go("PRO map bake cover", typeof(Canvas), typeof(UnityEngine.UI.GraphicRaycaster));
        UnityEngine.Object.DontDestroyOnLoad(_cover);
        var canvas = _cover.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 32760;
        var back = Il2.Go("back", typeof(RectTransform), typeof(UnityEngine.UI.Image));
        back.transform.SetParent(_cover.transform, false);
        var rect = (RectTransform)back.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        var image = back.GetComponent<UnityEngine.UI.Image>();
        image.color = new Color(0f, 0f, 0f, 0f); // not darkened (author 2026-12-14), it only takes the clicks
        image.raycastTarget = true;
        _coverText = MessagesPanel.Text(rect, "", 30f, MessagesPanel.Ink, true);
        _coverText.alignment = TMPro.TextAlignmentOptions.Center;
        var words = _coverText.rectTransform;
        words.anchorMin = new Vector2(0f, 0.82f); // a band at the top, the screen stays free
        words.anchorMax = new Vector2(1f, 0.97f);
        words.offsetMin = words.offsetMax = Vector2.zero;
    }

    private static void Say(string what)
    {
        if (_coverText != null)
        {
            _coverText.text = "MAP BAKE - " + _title + "\n" + what + "\nMouse and keys are locked while it runs. Shift + F5 stops it."; // no rich text tags: the text shows them as they are
        }
    }
}

/// <summary>The bake raid has no bots at all: the bot controller of the game is made switched off (author 2026-12-14: scavs still came without waves).</summary>
internal sealed class MapBakeBotsPatch : SPTushonka.Reflection.Patching.ModulePatch
{
    protected override System.Reflection.MethodBase GetTargetMethod() => HarmonyLib.AccessTools.Method(typeof(BotsController), nameof(BotsController.Init));

    [SPTushonka.Reflection.Patching.PatchPrefix]
    private static void Prefix(ref bool botEnable)
    {
        if (MapBake.BakeRaid && botEnable)
        {
            botEnable = false;
            Plugin.Log("TEST map bake: the bots of the raid are switched off.");
        }
    }
}

#else

/// <summary>
/// The releases ship no map baker (author 2026-12-14: "in kommenden releases wird der mapbaker nicht enthalten sein"): only the baked pictures in maps/game are used.
/// The baker is in builds with -p:MapBake=true.
/// </summary>
internal static class MapBake
{
    internal static string Pending => null;
    internal static bool Running => false;
    internal static bool InRaid => false;
    internal static bool BakeRaid => false;
    internal static string Folder => Path.Combine(ProMaps.Folder, "game");

    internal static void NoBots(JsonType.LocationSettings.Location location)
    {
    }

    internal static void Apply(RaidSettings settings)
    {
    }

    internal static JsonType.LocationSettings.Location Pick(IEftSession session) => null;

    internal static void Tick()
    {
    }
}
#endif
