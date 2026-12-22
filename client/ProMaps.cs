using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The maps of PRO (folder maps next to the plugin): maps.json with the names, bounds and fixed markers, and the view from above drawn by the map bake (RAYS) in
/// maps/game/&lt;map&gt;/ (author 2026-12-14: the outside pictures are gone; a map not drawn yet is a grey square). Positions in the map data are "map positions": x and z of the
/// world as x and y, the height last (like DynamicMaps). Used by the world map and the raid map; no living bots or players are ever drawn on these pictures (licence).
/// </summary>
internal static class ProMaps
{
    internal sealed class Layer
    {
        public string Name;
        public int Level;
        public string Image, Small;
        public string Building; // a floor of one building only (MapBake), null = the whole map
        public bool Aligned; // drawn along the world (RAYS: x to the right, z up), not turned like the old pictures
        public Vector2 Min, Max;
        public List<(Vector3 Min, Vector3 Max)> Bounds = new List<(Vector3, Vector3)>();

        /// <summary>The volume of the smallest box of this floor around the map position, or -1 when none holds it.</summary>
        public float Holds(Vector3 map)
        {
            var best = -1f;
            foreach (var (min, max) in Bounds)
            {
                if (map.x > min.x && map.x < max.x && map.y > min.y && map.y < max.y && map.z > min.z && map.z < max.z)
                {
                    var volume = (max.x - min.x) * (max.y - min.y) * (max.z - min.z);
                    best = best < 0f ? volume : Mathf.Min(best, volume);
                }
            }

            return best;
        }
    }

    internal sealed class Marker
    {
        public string Text, Category, Item;
        public Vector3 Map;

        /// <summary>The place in the world (x, height, z).</summary>
        public Vector3 World => new Vector3(Map.x, Map.z, Map.y);
    }

    internal sealed class Map
    {
        public string Key, Name;
        public List<string> Locations = new List<string>();
        public float Rotation;
        public Vector2 Min, Max;
        public int DefaultLevel;
        public List<Layer> Layers = new List<Layer>();
        public List<Marker> Markers = new List<Marker>();

        public IEnumerable<int> Levels => Layers.Select(l => l.Level).Distinct().OrderBy(l => l);

        /// <summary>The floor the world position lies on: the floor whose smallest box holds it (a room inside a building wins over the whole floor), else the default floor.</summary>
        public int LevelAt(Vector3 world) => LayerAt(world)?.Level ?? DefaultLevel;

        /// <summary>The layer whose smallest box holds the world position (null = none).</summary>
        public Layer LayerAt(Vector3 world)
        {
            var map = ToMap(world);
            var best = float.MaxValue;
            Layer found = null;
            foreach (var layer in Layers)
            {
                var volume = layer.Holds(map);
                if (volume >= 0f && volume < best)
                {
                    best = volume;
                    found = layer;
                }
            }

            return found;
        }

        /// <summary>The building the world position is in (MapBake), null = outside.</summary>
        public string BuildingAt(Vector3 world) => LayerAt(world)?.Building;
    }

    /// <summary>A plan map: the item type of the maps ("Map" in the game's item types).</summary>
    internal static bool IsMapItem(EFT.InventoryLogic.Item item)
    {
        try
        {
            return item.GetType().Name.IndexOf("Map", StringComparison.OrdinalIgnoreCase) >= 0
                   || (item.Template?.Parent != null && item.Template.Parent.ToString() == "567849dd4bdc2d150f8b456e");
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// The plan map items of each location (the map case that needed them went away, author 2026-12-14; the table still names the locations). EFT has six plan maps (Shoreline has two: the sanatorium plan counts inside the resort, the shoreline plan outside); the other six are made by the
    /// PRO server (ProMapItems, the template ids of DynamicMaps; Terminal and Icebreaker with ids of PRO).
    /// </summary>
    private static readonly Dictionary<string, string[]> MapItems = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["factory"] = new[] { "574eb85c245977648157eec3" },
        ["woods"] = new[] { "5900b89686f7744e704a8747" },
        ["customs"] = new[] { "5798a2832459774b53341029" },
        ["interchange"] = new[] { "5be4038986f774527d3fae60" },
        ["shoreline"] = new[] { "5a8036fb86f77407252ddc02" },
        ["sanatorium"] = new[] { "5a80a29286f7742b25692012" }, // the resort building of Shoreline (RaidMap): its own plan map counts inside
        ["reserve"] = new[] { "6738034a9713b5f42b4a8b78" },
        ["laboratory"] = new[] { "6738034e9d22459ad7cd1b81" },
        ["lighthouse"] = new[] { "6738035350b24a4ae4a57997" },
        ["streets"] = new[] { "673803448cb3819668d77b1b" },
        ["groundzero"] = new[] { "6738033eb7305d3bdafe9518" },
        ["labyrinth"] = new[] { "68f1ad32317cc52f4c0b6fae" },
        ["terminal"] = new[] { "b84ecb64ad6ce1775ee92e20" }, // made by the PRO server too (author 2026-12-12)
        ["icebreaker"] = new[] { "e1802f016f05347b92e3fe24" },
    };

    /// <summary>The plan map the PRO server clones its own plan maps from (the Woods plan, ProMapItems).</summary>
    internal const string MadeFrom = "5900b89686f7744e704a8747";

    private static readonly HashSet<string> Made = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "6738034a9713b5f42b4a8b78", "6738034e9d22459ad7cd1b81", "6738035350b24a4ae4a57997", "673803448cb3819668d77b1b", "6738033eb7305d3bdafe9518", "68f1ad32317cc52f4c0b6fae",
        "b84ecb64ad6ce1775ee92e20", "e1802f016f05347b92e3fe24",
    };

    /// <summary>A plan map the PRO server made (the game has no picture of it: the tiles show the picture of <see cref="MadeFrom"/>).</summary>
    internal static bool MadeByPro(string tpl) => tpl != null && Made.Contains(tpl);

    /// <summary>The template ids of the plan maps of a location (id or key), empty when there is none.</summary>
    internal static string[] MapItem(string location) => !string.IsNullOrEmpty(location) && MapItems.TryGetValue(Base(location), out var ids) ? ids : new string[0];

    /// <summary>The key of a location, a variant (laboratory_dark, factory_event, ...) taken as its main map.</summary>
    internal static string Base(string location)
    {
        var key = FastTravel.Key(location);
        if (_maps != null && _maps.ContainsKey(key) || MapItems.ContainsKey(key))
        {
            return key;
        }

        var cut = key.IndexOf('_');
        return cut > 0 ? FastTravel.Key(key.Substring(0, cut)) : key;
    }

    private static Dictionary<string, Map> _maps;
    private static readonly Dictionary<string, Texture2D> Textures = new Dictionary<string, Texture2D>(StringComparer.OrdinalIgnoreCase);

    internal static string Folder => Path.Combine(Path.GetDirectoryName(typeof(ProMaps).Assembly.Location) ?? BepInEx.Paths.PluginPath, "maps");

    /// <summary>World position (x, height, z) to the map position (x, z, height).</summary>
    internal static Vector3 ToMap(Vector3 world) => new Vector3(world.x, world.z, world.y);

    /// <summary>The map of a location id or a key of <see cref="FastTravel.Key"/>; null when PRO has none.</summary>
    internal static Map Get(string location)
    {
        if (_maps == null)
        {
            Load();
        }

        return !string.IsNullOrEmpty(location) && _maps.TryGetValue(Base(location), out var map) ? map : null;
    }

    internal static int Count
    {
        get
        {
            if (_maps == null)
            {
                Load();
            }

            return _maps.Count;
        }
    }

    private static void Load()
    {
        _maps = new Dictionary<string, Map>(StringComparer.OrdinalIgnoreCase);
        var file = Path.Combine(Folder, "maps.json");
        if (!File.Exists(file))
        {
            Plugin.LogError("Maps: " + file + " is missing, no map pictures.");
            return;
        }

        try
        {
            foreach (var m in (JArray)JObject.Parse(File.ReadAllText(file))["Maps"])
            {
                // maps.json has only the keys, the names and the turn of the view (author 2026-12-14: no outside map data); the area, the picture and the markers come from the
                // map bake (RAYS) of the map; not drawn yet: a grey square of 1 km
                var map = new Map
                {
                    Name = (string)m["Name"],
                    Rotation = (float?)m["Rotation"] ?? 180f,
                    Min = new Vector2(-500f, -500f),
                    Max = new Vector2(500f, 500f),
                    DefaultLevel = 0,
                };
                map.Locations.AddRange(((JArray)m["Keys"]).Select(k => (string)k));
                map.Key = FastTravel.Key(map.Locations[0]);
                var square = new Layer { Name = "Ground Floor", Level = 0, Min = map.Min, Max = map.Max };
                square.Bounds.Add((new Vector3(map.Min.x, map.Min.y, -100f), new Vector3(map.Max.x, map.Max.y, 100f)));
                map.Layers.Add(square);
                Baked(map); // the picture drawn by the map bake (RAYS); a map without one shows a grey square (author 2026-12-14)

                _maps[map.Key] = map;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Maps: " + file + " could not be read: " + e.Message);
        }

        Plugin.Log("Maps: " + _maps.Count + " map(s) read (" + string.Join(", ", _maps.Keys) + ").");
    }

    /// <summary>
    /// The floors found by the map bake itself (maps/game/&lt;map&gt;/map.json, author 2026-12-14: "die etagen solltest du doch selbst herausfinden können"): its layers, bounds and
    /// turn take the place of the drawn ones; names, keys and markers stay.
    /// </summary>
    private static void Baked(Map map)
    {
        var file = Path.Combine(MapBake.Folder, map.Locations[0], "map.json");
        if (!File.Exists(file))
        {
            return;
        }

        try
        {
            var m = JObject.Parse(File.ReadAllText(file));
            var layers = new List<Layer>();
            foreach (var l in (JArray)m["Layers"])
            {
                var layer = new Layer { Name = (string)l["Name"], Level = (int)l["Level"], Image = (string)l["Image"], Small = (string)l["Small"], Building = (string)l["Building"], Aligned = (bool?)l["Aligned"] ?? m["Hash"] != null, /* a RAYS map.json (it has a hash) is along the world */ Min = V2(l["ImageBounds"]["Min"]), Max = V2(l["ImageBounds"]["Max"]) };
                foreach (var b in (JArray)l["GameBounds"] ?? new JArray())
                {
                    layer.Bounds.Add((V3(b["Min"]), V3(b["Max"])));
                }

                layers.Add(layer);
            }

            if (layers.Count == 0)
            {
                return;
            }

            map.Layers = layers;
            map.Rotation = (float)m["Rotation"];
            map.Min = V2(m["Bounds"]["Min"]);
            map.Max = V2(m["Bounds"]["Max"]);
            map.DefaultLevel = (int)m["DefaultLevel"];
            if (m["Markers"] is JArray markers)
            {
                // the markers read from the game by the bake (author 2026-12-14)
                map.Markers.Clear();
                foreach (var k in markers)
                {
                    map.Markers.Add(new Marker { Text = (string)k["Text"], Category = (string)k["Category"], Item = (string)k["Item"], Map = V3(k["Position"]) });
                }
            }

            Plugin.Log("TEST maps: " + map.Key + " uses its baked floors (" + layers.Count(l => l.Building == null) + " whole map layer(s), " + layers.Where(l => l.Building != null).Select(l => l.Building).Distinct().Count() + " building(s) with " + layers.Count(l => l.Building != null) + " floor(s)).");
        }
        catch (Exception e)
        {
            Plugin.LogError("Maps: " + file + " could not be read: " + e.Message);
        }
    }

    /// <summary>Reads the maps again (after a bake).</summary>
    internal static void Reload()
    {
        Forget();
        _maps = null;
    }

    private static Vector2 V2(JToken t) => new Vector2((float)t["x"], (float)t["y"]);

    private static Vector3 V3(JToken t) => new Vector3((float)t["x"], (float)t["y"], (float)t["z"]);

    /// <summary>The picture of a file of the map folder, loaded once (null when it is missing or not readable).</summary>
    internal static Texture2D Texture(string relative)
    {
        if (string.IsNullOrEmpty(relative))
        {
            return null;
        }

        if (Textures.TryGetValue(relative, out var known) && known != null)
        {
            return known;
        }

        var path = Path.Combine(Folder, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
        {
            Plugin.Log("Maps: the picture " + path + " is not drawn yet.");
            return null;
        }

        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Trilinear, anisoLevel = 4 };
        if (!UnityEngine.ImageConversion.LoadImage(texture, File.ReadAllBytes(path), true)) // not readable: no second copy in memory (author 2026-12-14)
        {
            Plugin.LogError("Maps: the picture " + path + " could not be read.");
            UnityEngine.Object.Destroy(texture);
            return null;
        }

        Textures[relative] = texture;
        return texture;
    }

    /// <summary>Lets go of every picture read (after a bake: the new pictures are read on the next use).</summary>
    internal static void Forget()
    {
        foreach (var texture in Textures.Values)
        {
            if (texture != null)
            {
                UnityEngine.Object.Destroy(texture);
            }
        }

        Textures.Clear();
    }

    /// <summary>Lets go of the big floor pictures (the small world map copies stay): called when the raid map is closed for good (end of the raid).</summary>
    internal static void ReleaseBig()
    {
        foreach (var key in Textures.Keys.Where(k => !k.Contains("_small")).ToList())
        {
            if (Textures[key] != null)
            {
                UnityEngine.Object.Destroy(Textures[key]);
            }

            Textures.Remove(key);
        }
    }

    /// <summary>
    /// A floor picture under the parent, placed in map positions (the parent is the map root, turned by the rotation of the map; the picture is turned back, like DynamicMaps).
    /// variant: "" the full picture, "small", "small_grey" or "small_flat" (the copies of the main floor for the world map).
    /// </summary>
    internal static Image AddLayer(Transform parent, Map map, Layer layer, string variant = "")
    {
        var file = string.IsNullOrEmpty(variant) ? layer.Image : layer.Small == null ? null : layer.Small.Substring(0, layer.Small.Length - 4) + variant.Substring(5) + ".png";
        var texture = Texture(file ?? layer.Image);
        var grey = texture == null;
        if (grey)
        {
            // not drawn yet (no RAYS of the map): a grey square over the area of the map (author 2026-12-14: "ein graues viereck überall hin wo noch nicht gescannt wurde"); a grey picture, so the tints of the maps still work
            if (_notDrawn == null)
            {
                _notDrawn = new Texture2D(1, 1, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
                _notDrawn.SetPixel(0, 0, NotDrawn);
                _notDrawn.Apply(false);
            }

            texture = _notDrawn;
            Plugin.Log("TEST maps: " + map.Key + " has no picture yet, a grey square is shown.");
        }

        var go = Il2.Go("Floor " + layer.Name, typeof(RectTransform), typeof(Image));
        go.transform.SetParent(parent, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        // a RAYS picture lies along the world like the map root (author 2026-12-14: it showed turned by the rotation of the map, beside its fog); the old ones were drawn turned
        rect.sizeDelta = layer.Aligned ? layer.Max - layer.Min : Rotated(layer.Max - layer.Min, -map.Rotation);
        rect.anchoredPosition = (layer.Min + layer.Max) / 2f;
        rect.localRotation = layer.Aligned ? Quaternion.identity : Quaternion.Euler(0f, 0f, -map.Rotation);
        var image = go.GetComponent<Image>();
        image.sprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height), new Vector2(0.5f, 0.5f), 100f);
        image.preserveAspect = false;
        image.raycastTarget = false;
        return image;
    }

    /// <summary>The grey of a map not drawn yet.</summary>
    private static readonly Color NotDrawn = new Color(0.36f, 0.36f, 0.36f, 1f);

    private static Texture2D _notDrawn;

    /// <summary>The size of a rectangle turned by the angle (the box around it), as DynamicMaps' GetRotatedRectangle.</summary>
    internal static Vector2 Rotated(Vector2 size, float degrees)
    {
        var r = degrees * Mathf.Deg2Rad;
        var s = Mathf.Abs(Mathf.Sin(r));
        var c = Mathf.Abs(Mathf.Cos(r));
        return new Vector2(size.y * s + size.x * c, size.y * c + size.x * s);
    }

    /// <summary>A vector turned by the angle (counter-clockwise).</summary>
    internal static Vector2 Turn(Vector2 v, float degrees)
    {
        var r = degrees * Mathf.Deg2Rad;
        var s = Mathf.Sin(r);
        var c = Mathf.Cos(r);
        return new Vector2(v.x * c - v.y * s, v.x * s + v.y * c);
    }
}
