#if SPT5
using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The live map (author 2026-12-14: "das er eine liveview von oben macht und diese speichert auch in den gebäuden"; the map case went away): the raid map is drawn as the player goes, from what
/// he sees. Outside: rays from his eyes all around (30 m, 360 rays; walls and hills stop them, a building is seen over its roof) give the places in sight, and each is drawn from above by a ray straight
/// down (the ground by its material, roofs lighter when higher, light from the slope, dark edges where the height jumps). Inside (a roof over him): the floor he stands on is drawn as a plan, rays
/// at the height of his eyes (30 m) find the walls (dark), a ray down at each place in between gives the floor. Drawn in tiles (outside 64 m at half a metre a pixel, inside 32 m at a quarter
/// metre, one set per floor height), kept per profile and map by the server (fog/&lt;profile&gt;/&lt;map&gt;). Setting Live Map off: the baked map as before.
/// </summary>
internal static class LiveMap
{
    private const int Size = 128;
    private const float OutPixel = 0.5f, InPixel = 0.125f, InCell = 0.25f;

    private sealed class Tile
    {
        public string Key;
        public bool Inside;
        public int Level, X, Z;
        public Texture2D Texture;
        public bool[] Drawn;
        public float[] Height;
        public bool Dirty, Changed;
        public RawImage View;

        public float Pixel => Inside ? InPixel : OutPixel;
        public Vector2 Min => new Vector2(X * Size * Pixel, Z * Size * Pixel);
    }

    private static readonly Dictionary<string, Tile> Tiles = new Dictionary<string, Tile>();
    private static readonly Dictionary<long, Tile> ByCell = new Dictionary<long, Tile>(); // the same tiles by number (no text made for each step of a ray)
    private static readonly Queue<(Vector2 At, float Ground)> Outside = new Queue<(Vector2, float)>();
    private static readonly Queue<(Vector2 At, int Level, float Floor)> Inside = new Queue<(Vector2, int, float)>();
    private static readonly HashSet<long> Queued = new HashSet<long>();
    private static readonly Dictionary<int, (bool Terrain, bool Tree, bool Water, BaseBallistic Ballistic)> Kinds = new Dictionary<int, (bool, bool, bool, BaseBallistic)>();
    private static readonly Vector3 Sun = new Vector3(-0.45f, 0.75f, 0.5f).normalized;
    private enum Plan : byte { Wall, Door, Window, Stair, Through }

    private static readonly Dictionary<int, Plan> Plans = new Dictionary<int, Plan>();
    private static readonly System.Text.RegularExpressions.Regex DoorName = new System.Text.RegularExpressions.Regex("(door|gate|hatch|двер)");
    private static readonly System.Text.RegularExpressions.Regex WindowName = new System.Text.RegularExpressions.Regex("(window|glass|окн|стекл)");
    private static readonly System.Text.RegularExpressions.Regex StairName = new System.Text.RegularExpressions.Regex("(stair|steps|ladder|ступен|лестниц)");
    private static readonly System.Text.RegularExpressions.Regex ThingName = new System.Text.RegularExpressions.Regex(
        "(^|[^a-z])(shelf|shelves|rack|cabinet|table|desk|chair|bed|sofa|couch|locker|fridge|stove|crate|barrel|pallet|trash|toilet|sink|bathtub|lamp|radiator|tv|monitor|computer|curtain|plant|mattress|drawer|safe|bench|furniture)([^a-z]|$)");
    private static readonly System.Text.RegularExpressions.Regex TreeName = new System.Text.RegularExpressions.Regex("(tree|pine|spruce|fir_|birch|oak|bush|shrub|foliage|leaves|crown|ель|сосн|берез|куст)");

    private static string _map;
    private static bool _wasInRaid, _dirty;
    private static float _next, _nextSave;
    private static int _mask = -1, _logged;
    private static RectTransform _outsideHolder, _insideHolder;
    private static int? _shownInside;

    /// <summary>The floor the player stands on inside (its height in half metres), null outside.</summary>
    internal static int? PlayerInside { get; private set; }

    internal static bool On => Plugin.LiveMapOn;

    // ------------------------------------------------------------------ every frame

    internal static void Tick()
    {
        try
        {
            var inRaid = Plugin.IsInRaid();
            if (_wasInRaid && !inRaid)
            {
                Save();
                Forget();
            }

            _wasInRaid = inRaid;
            if (!inRaid || !On)
            {
                return;
            }

            var key = FastTravel.CurrentMap();
            if (!string.Equals(key, _map, StringComparison.OrdinalIgnoreCase))
            {
                Save();
                Forget();
                _map = key;
                Load(key);
                ReadZones();
                _fog = Baked(key) != null;
                LoadFloors(key);
                if (_fog)
                {
                    StartFog(key);
                }
                Plugin.Log("TEST live map: " + key + (_fog ? " has a bake: outside only the fog goes where you look" : " has no bake: outside drawn live") + ".");
            }

            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player == null || !player.HealthController.IsAlive)
            {
                return;
            }

            // a quarter of the rays at a time (author 2026-12-14: "ab und zu ruckelts"): all of them every 0.25 s as before, but spread over four frames
            if (Time.unscaledTime >= _next)
            {
                _next = Time.unscaledTime + 0.0625f;
                Look(player, _slice);
                _slice = (_slice + 1) % 4;
            }

            Draw(1200);
            FogStep();
            SaveStep();
            if (_dirty && Time.unscaledTime >= _nextSave)
            {
                Save(false);
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Live map: " + e.Message);
        }
    }

    /// <summary>The layers the rays of the map hit.</summary>
    internal static int RayMask => Mask();

    private static int Mask()
    {
        if (_mask < 0)
        {
            _mask = 0;
            foreach (var name in new[] { "HighPolyCollider", "LowPolyCollider", "Terrain", "TerrainLowPoly", "Water" })
            {
                var n = LayerMask.NameToLayer(name);
                if (n >= 0)
                {
                    _mask |= 1 << n;
                }
            }

            if (_mask == 0)
            {
                _mask = ~(1 << 2);
            }
        }

        return _mask;
    }

    /// <summary>What is in sight now goes into the queues (places not drawn yet); the walls inside are drawn at once.</summary>
    private static int _slice;

    private static void Look(Player player, int part)
    {
        var note = _floorNote;
        if (note != null)
        {
            _floorNote = null;
            if (note.StartsWith("ERROR ", StringComparison.Ordinal))
            {
                Plugin.LogError(note.Substring(6));
            }
            else
            {
                Plugin.Log(note);
            }
        }

        var eye = Camera.main != null ? Camera.main.transform.position : player.Position + Vector3.up * 1.5f;
        var mask = Mask();
        int? inside = null;
        var floor = 0f;
        if (IndoorsSteady(eye, mask) && Physics.Raycast(eye, Vector3.down, out var under, 3f, mask, QueryTriggerInteraction.Ignore))
        {
            floor = under.point.y;
            inside = Mathf.RoundToInt(floor * 2f);
        }

        if (inside != PlayerInside && _logged < 12)
        {
            _logged++;
            Plugin.Log("TEST live map: the player is " + (inside != null ? "inside, on the floor at " + (inside.Value * 0.5f).ToString("0.0") + " m" : "outside") + " - ok.");
        }

        PlayerInside = inside;

        // only what is in front, as wide as the view (author 2026-12-14: "der soll doch nur nach vorne rayen dem blickwinkel breit, aber doch nicht hinter mir")
        var cam = Camera.main;
        var forward = cam != null ? cam.transform.forward : player.Transform.forward;
        var facing = Mathf.Atan2(forward.z, forward.x);
        var half = cam != null ? Mathf.Atan(Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad / 2f) * cam.aspect) : 50f * Mathf.Deg2Rad;
        if (inside == null)
        {
            // outside: the places in sight, drawn from above; past a building wall its roof is seen too
            var ground = player.Position.y;
            if (part == 0)
            {
                Around(eye, 1.5f, OutPixel, at => QueueOut(at, ground)); // where you stand
            }

            // 30 m, one ray a degree (author 2026-12-14: "draussen 30m dafür mehr rays"), half a metre apart at the end
            var outRays = Mathf.CeilToInt(half * 2f * Mathf.Rad2Deg);
            for (var r = part; r <= outRays; r += 4)
            {
                var angle = facing - half + r * Mathf.Deg2Rad;
                var direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                var reach = 30f;
                if (Physics.Raycast(eye, direction, out var hit, 30f, mask, QueryTriggerInteraction.Ignore))
                {
                    reach = hit.distance + (hit.collider != null && hit.collider.TryCast<TerrainCollider>() == null ? 14f : 1f);
                }

                for (var s = 0f; s <= reach; s += OutPixel)
                {
                    QueueOut(new Vector2(eye.x + direction.x * s, eye.z + direction.z * s), ground);
                }
            }

            return;
        }

        // inside: the walls where the rays at eye height end, the floor in between
        var level = inside.Value;
        if (part == 0)
        {
            Around(eye, 1.5f, InCell, at => QueueIn(at, level, floor));
        }

        var inRays = Mathf.CeilToInt(half * 2f * Mathf.Rad2Deg / 1.5f);
        for (var r = part; r <= inRays; r += 4)
        {
            var angle = facing - half + r * 1.5f * Mathf.Deg2Rad; // one ray each 1.5 degrees
            var direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
            // only walls, doors and windows stop the ray; furniture, boxes and small things are looked through (author 2026-12-14)
            var from = eye;
            var left = 15f; // 15 m inside (author 2026-12-14: "vllt sicht auf 15m")
            var reach = 15f;
            var stop = Plan.Through;
            var point = Vector3.zero;
            for (var tries = 0; tries < 12 && left > 0.05f && Physics.Raycast(from, direction, out var hit, left, mask, QueryTriggerInteraction.Ignore); tries++)
            {
                var kind = PlanOf(hit.collider);
                if (kind == Plan.Through || kind == Plan.Stair || kind == Plan.Door && IsOpenDoor(hit.collider)) // an open door is not drawn where it swung to (author 2026-12-14)
                {
                    var on = hit.distance + 0.05f;
                    from += direction * on;
                    left -= on;
                    continue;
                }

                stop = kind;
                point = hit.point;
                reach = Vector3.Distance(eye, hit.point);
                break;
            }

            for (var s = 0f; s < reach - InCell; s += InCell)
            {
                QueueIn(new Vector2(eye.x + direction.x * s, eye.z + direction.z * s), level, floor);
            }

            if (stop != Plan.Through && UnderRoof(point - direction * 0.3f))
            {
                PutWall(new Vector2(point.x, point.z), level, stop);
                PutWall(new Vector2(point.x + direction.x * InPixel, point.z + direction.z * InPixel), level, stop); // two pixels thick
            }
        }
    }

    private static void Around(Vector3 eye, float radius, float step, Action<Vector2> add)
    {
        for (var dz = -radius; dz <= radius; dz += step)
        {
            for (var dx = -radius; dx <= radius; dx += step)
            {
                if (dx * dx + dz * dz <= radius * radius)
                {
                    add(new Vector2(eye.x + dx, eye.z + dz));
                }
            }
        }
    }

    private static long Id(bool inside, int level, int px, int pz) => ((long)(inside ? 1 : 0) << 62) ^ ((long)(level & 0xFFF) << 48) ^ ((long)(px & 0xFFFFFF) << 24) ^ (pz & 0xFFFFFF);

    private static void QueueOut(Vector2 at, float ground)
    {
        var px = Mathf.FloorToInt(at.x / OutPixel);
        var pz = Mathf.FloorToInt(at.y / OutPixel);
        var tile = TileAt(false, 0, px, pz, false);
        if (tile != null && tile.Drawn[Index(tile, px, pz)])
        {
            return;
        }

        if (Queued.Add(Id(false, 0, px, pz)))
        {
            Outside.Enqueue((new Vector2((px + 0.5f) * OutPixel, (pz + 0.5f) * OutPixel), ground));
        }
    }

    private static void QueueIn(Vector2 at, int level, float floor)
    {
        var cx = Mathf.FloorToInt(at.x / InCell);
        var cz = Mathf.FloorToInt(at.y / InCell);
        var tile = TileAt(true, level, cx * 2, cz * 2, false);
        if (tile != null && tile.Drawn[Index(tile, cx * 2, cz * 2)])
        {
            return;
        }

        if (Queued.Add(Id(true, level, cx, cz)))
        {
            Inside.Enqueue((new Vector2((cx + 0.5f) * InCell, (cz + 0.5f) * InCell), level, floor));
        }
    }

    /// <summary>
    /// What is seen from above at one place inside, in its own colour (author 2026-12-14: "wenn er einfach die farbe setzt was er von oben sieht, der gegenstände"): furniture and boxes strong,
    /// the floor paler, higher a little lighter and lower a little darker; the tops of walls light, holes dark; doors, windows and things hanging from the ceiling are looked through.
    /// False when the colour of what was hit is still to be read (a later frame).
    /// </summary>
    private static bool FloorAt(Vector2 at, float floor, int mask, out Color32 c, out float y)
    {
        c = Void;
        y = float.NaN;
        var down = new Vector3(at.x, floor + 1.4f, at.y); // under low ceilings too (from 2.2 m it hit them from above: white)
        var length = 2.8f;
        for (var tries = 0; tries < 8 && length > 0.05f && Physics.Raycast(down, Vector3.down, out var hit, length, mask, QueryTriggerInteraction.Ignore); tries++)
        {
            var kind = PlanOf(hit.collider);
            var height = hit.point.y - floor;
            if (kind == Plan.Door || kind == Plan.Window || kind == Plan.Through && height > 1.9f)
            {
                var on = hit.distance + 0.05f;
                down += Vector3.down * on;
                length -= on;
                continue;
            }

            y = hit.point.y;
            if (kind == Plan.Wall && height > 1.5f)
            {
                c = PlanWall;
                return true;
            }

            if (!TryColour(hit.collider, out var real))
            {
                return false;
            }

            c = real.a > 0 ? Color32.Lerp(real, PlanFloor, kind == Plan.Through ? 0.15f : 0.55f) : PlanFloor;
            c = height >= 0f
                ? Color32.Lerp(c, new Color32(245, 245, 240, 255), Mathf.Clamp01(height / 2f) * 0.25f)
                : Color32.Lerp(c, Void, Mathf.Clamp01(-height / 2f) * 0.4f);
            return true;
        }

        return true;
    }

    private static int Index(Tile tile, int px, int pz) => (pz - tile.Z * Size) * Size + (px - tile.X * Size);

    private static Tile TileAt(bool inside, int level, int px, int pz, bool make)
    {
        var tx = Mathf.FloorToInt(px / (float)Size);
        var tz = Mathf.FloorToInt(pz / (float)Size);
        if (ByCell.TryGetValue(Id(inside, level, tx, tz), out var tile) || !make)
        {
            return tile;
        }

        return NewTile(inside ? "i_" + level + "_" + tx + "_" + tz : "o_" + tx + "_" + tz, inside, level, tx, tz, null);
    }

    private static Tile NewTile(string key, bool inside, int level, int tx, int tz, Texture2D texture)
    {
        var tile = new Tile { Key = key, Inside = inside, Level = level, X = tx, Z = tz, Drawn = new bool[Size * Size] };
        tile.Height = Enumerable.Repeat(float.NaN, Size * Size).ToArray();

        if (texture == null)
        {
            texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false);
            texture.SetPixels32(new Color32[Size * Size]);
            texture.Apply(false);
        }
        else
        {
            var pixels = texture.GetPixels32();
            for (var i = 0; i < Size * Size; i++)
            {
                tile.Drawn[i] = pixels[i].a > 0;
            }
        }

        texture.hideFlags = HideFlags.HideAndDontSave;
        texture.filterMode = inside ? FilterMode.Point : FilterMode.Bilinear;
        texture.wrapMode = TextureWrapMode.Clamp;
        tile.Texture = texture;
        Tiles[key] = tile;
        ByCell[Id(inside, level, tx, tz)] = tile;
        if (_outsideHolder != null)
        {
            ViewOf(tile);
        }

        return tile;
    }

    // ------------------------------------------------------------------ drawing

    private static readonly Color32 Grass = new Color32(122, 138, 86, 255), Soil = new Color32(138, 124, 94, 255), Gravel = new Color32(160, 150, 124, 255),
        Rock = new Color32(120, 118, 110, 255), Road = new Color32(78, 80, 84, 255), Concrete = new Color32(138, 138, 132, 255), TileFloor = new Color32(170, 168, 160, 255),
        Water = new Color32(74, 104, 128, 255), Metal = new Color32(112, 122, 132, 255), Wood = new Color32(136, 104, 72, 255), Tree = new Color32(58, 86, 48, 255),
        Wall = new Color32(30, 30, 32, 255), Void = new Color32(34, 34, 38, 255), FloorLight = new Color32(190, 184, 170, 255);

    // the plan inside, like the floors of the bake: grey floor, light walls, doors a brown stroke, windows blue, stairs yellow
    private static readonly Color32 PlanFloor = new Color32(96, 98, 104, 255), PlanWall = new Color32(214, 216, 220, 255), PlanDoor = new Color32(150, 100, 55, 255),
        PlanWindow = new Color32(90, 150, 210, 255), PlanStair = new Color32(232, 192, 36, 255);

    private static readonly Color32 Clear = new Color32(0, 0, 0, 0);
    private static readonly Color32 ZoneRed = new Color32(200, 40, 30, 255);

    // ------------------------------------------------------------------ the forbidden zones: minefields and sniper zones, as cells of a metre

    private static readonly HashSet<long> ZoneCells = new HashSet<long>();

    private static long ZoneKey(int x, int z) => ((long)x << 32) ^ (uint)z;

    /// <summary>A minefield or a sniper zone reddish (author 2026-12-14: "die verbotenen zone rötlich einfärben").</summary>
    private static Color32 ZoneTint(Vector2 at, Color32 c) => ZoneCells.Contains(ZoneKey(Mathf.FloorToInt(at.x), Mathf.FloorToInt(at.y))) ? Color32.Lerp(c, ZoneRed, 0.35f) : c;

    /// <summary>Whether a point lies in a minefield or a sniper zone (the bake keeps these places, author 2026-12-14: "rote bereiche bleiben").</summary>
    internal static bool InZone(Vector2 at) => ZoneCells.Contains(ZoneKey(Mathf.FloorToInt(at.x), Mathf.FloorToInt(at.y)));

    private static int _terrainMask = -1;

    /// <summary>The map bake (RAYS) draws the view from above the same way (author 2026-12-14: for the transit editor): the zones of the scene read first.</summary>
    internal static void PrepareBake()
    {
        ReadZones();
        _terrainMask = 0;
        foreach (var name in new[] { "Terrain", "TerrainLowPoly" })
        {
            var n = LayerMask.NameToLayer(name);
            if (n >= 0)
            {
                _terrainMask |= 1 << n;
            }
        }
    }

    /// <summary>One pixel of the view from above as the live map draws it (colour of what is hit, light from its slope, walls dark, zones reddish); false = nothing under it.</summary>
    internal static bool TopPixel(Vector2 at, out Color32 c, out float height)
    {
        c = Void;
        height = float.NaN;
        var from = new Vector3(at.x, 600f, at.y);
        if (!DownPastOpenDoors(from, Mask(), out var hit))
        {
            return false;
        }

        var ground = hit.point.y;
        if (_terrainMask > 0 && Physics.Raycast(from, Vector3.down, out var under, 1200f, _terrainMask, QueryTriggerInteraction.Ignore))
        {
            ground = under.point.y;
        }

        _reads = 0; // the bake waits for every colour
        Above(hit, ground, out c);
        LastWasWater = KindOf(hit.collider).Item3;
        var light = Mathf.Clamp(0.4f + 0.8f * Vector3.Dot(hit.normal, Sun), 0.5f, 1.25f);
        c = new Color32((byte)Mathf.Min(255f, c.r * light), (byte)Mathf.Min(255f, c.g * light), (byte)Mathf.Min(255f, c.b * light), 255);
        if (hit.normal.y < 0.35f)
        {
            c = Color32.Lerp(c, Wall, 0.7f);
        }

        c = ZoneTint(at, c);
        height = hit.point.y;
        return true;
    }

    /// <summary>The last pixel of TopPixel was water (the bake keeps water behind the edge of the map, author 2026-12-14).</summary>
    internal static bool LastWasWater { get; private set; }

    /// <summary>
    /// One pixel under the roof (author 2026-12-14: "bei factory labs labyrinth musst du eine unter dem dach ray benutzen"): the floor the player stands on, seen from just under
    /// its ceiling; something at hip height is a wall; false = no floor under it (outside the building).
    /// </summary>
    internal static bool UnderRoofPixel(Vector2 at, float floor, out Color32 c, out float height)
    {
        c = Void;
        height = float.NaN;
        if (Physics.CheckSphere(new Vector3(at.x, floor + 1.2f, at.y), 0.12f, Mask(), QueryTriggerInteraction.Ignore))
        {
            c = Wall;
            height = floor + 3f;
            return true;
        }

        if (!Physics.Raycast(new Vector3(at.x, floor + 2.2f, at.y), Vector3.down, out var hit, 8f, Mask(), QueryTriggerInteraction.Ignore))
        {
            return false;
        }

        _reads = 0; // the bake waits for every colour
        Above(hit, Mathf.Min(floor, hit.point.y), out c);
        var light = Mathf.Clamp(0.4f + 0.8f * Vector3.Dot(hit.normal, Sun), 0.5f, 1.25f);
        c = new Color32((byte)Mathf.Min(255f, c.r * light), (byte)Mathf.Min(255f, c.g * light), (byte)Mathf.Min(255f, c.b * light), 255);
        if (hit.normal.y < 0.35f)
        {
            c = Color32.Lerp(c, Wall, 0.7f);
        }

        c = ZoneTint(at, c);
        height = hit.point.y;
        return true;
    }

    internal static Color32 EdgeColour(Color32 c) => Color32.Lerp(c, Wall, 0.7f);

    private static void ReadZones()
    {
        ZoneCells.Clear();
        var boxes = 0;
        void Add(Component holder)
        {
            foreach (var collider in holder.GetComponentsInChildren<Collider>(true))
            {
                if (collider == null)
                {
                    continue;
                }

                Vector2[] corners;
                var box = collider.TryCast<BoxCollider>();
                if (box != null)
                {
                    var t = box.transform;
                    var h = box.size / 2f;
                    corners = new[] { new Vector3(-h.x, 0f, -h.z), new Vector3(h.x, 0f, -h.z), new Vector3(h.x, 0f, h.z), new Vector3(-h.x, 0f, h.z) }
                        .Select(c => t.TransformPoint(box.center + c)).Select(w => new Vector2(w.x, w.z)).ToArray();
                }
                else
                {
                    var b = collider.bounds;
                    corners = new[] { new Vector2(b.min.x, b.min.z), new Vector2(b.max.x, b.min.z), new Vector2(b.max.x, b.max.z), new Vector2(b.min.x, b.max.z) };
                }

                var x0 = Mathf.FloorToInt(corners.Min(c => c.x));
                var x1 = Mathf.CeilToInt(corners.Max(c => c.x));
                var z0 = Mathf.FloorToInt(corners.Min(c => c.y));
                var z1 = Mathf.CeilToInt(corners.Max(c => c.y));
                if ((long)(x1 - x0) * (z1 - z0) > 4000000L)
                {
                    continue; // not a zone of the map: a box around everything
                }

                for (var z = z0; z <= z1; z++)
                {
                    for (var x = x0; x <= x1; x++)
                    {
                        if (InQuad(corners, x + 0.5f, z + 0.5f))
                        {
                            ZoneCells.Add(ZoneKey(x, z));
                        }
                    }
                }

                boxes++;
            }
        }

        try
        {
            foreach (var mines in UnityEngine.Object.FindObjectsOfType<EFT.Interactive.Minefield>())
            {
                Add(mines);
            }

            foreach (var sniper in UnityEngine.Object.FindObjectsOfType<EFT.Interactive.BorderZone>())
            {
                Add(sniper);
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Live map zones: " + e.Message);
        }

        Plugin.Log("TEST live map: " + boxes + " minefield and sniper zone box(es), " + ZoneCells.Count + " m2 tinted red - ok.");
    }

    private static bool InQuad(Vector2[] q, float x, float z)
    {
        var sign = 0;
        for (var k = 0; k < 4; k++)
        {
            var a = q[k];
            var b = q[(k + 1) % 4];
            var cross = (b.x - a.x) * (z - a.y) - (b.y - a.y) * (x - a.x);
            if (Mathf.Abs(cross) < 1e-6f)
            {
                continue;
            }

            var now = cross > 0f ? 1 : -1;
            if (sign != 0 && now != sign)
            {
                return false;
            }

            sign = now;
        }

        return true;
    }

    /// <summary>A roof or a ceiling over the place (within 20 m).</summary>
    /// <summary>
    /// Whether the player is in a building (author 2026-12-14: outside the bake was not shown: trees, wires and eaves over the head made "inside", the fog outside never went; then on
    /// the catwalk of the big hall of the plant the high roof was too far and it was "outside"): a roof over the eye and four points 1.5 m around it (at least four of the five, within
    /// 30 m), and walls around (at least five of eight ways, within 30 m), never a tree, the ground or a small thing. Under eaves or a bridge the sides are open: outside.
    /// </summary>
    private static bool IndoorsAt(Vector3 eye, int mask)
    {
        var roofs = 0;
        foreach (var (dx, dz) in new[] { (0f, 0f), (1.5f, 0f), (-1.5f, 0f), (0f, 1.5f), (0f, -1.5f) })
        {
            var point = eye + new Vector3(dx, 0f, dz);
            var known = RoofInBake(point); // the floors of the bake: any height, no rays
            if (known ?? (Physics.Raycast(point, Vector3.up, out var hit, 30f, mask, QueryTriggerInteraction.Ignore) && Solid(hit.collider)))
            {
                roofs++;
            }
        }

        if (roofs < 4)
        {
            return false;
        }

        var walls = 0;
        for (var n = 0; n < 8; n++)
        {
            var angle = n * Mathf.PI / 4f;
            if (Physics.Raycast(eye, new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle)), out var hit, 30f, mask, QueryTriggerInteraction.Ignore) && Solid(hit.collider))
            {
                walls++;
            }
        }

        return walls >= 5;
    }

    // ------------------------------------------------------------------ the floors of the bake

    /// <summary>
    /// The floors of the bake (author 2026-12-14: "du könntest alle etagen einsammeln", only to know inside from outside): for every half metre the heights of all floors and roofs
    /// over each other, read from floors.bin next to the picture of the bake. A roof over the head at any height counts, so a high hall is inside too.
    /// </summary>
    private static byte[] _floorCount;
    private static short[] _floorY;
    private static int[] _floorRow;
    private static int _floorW, _floorH;
    private static Vector2 _floorMin;
    private static float _floorStep;

    internal const string FloorsFile = "floors.bin";

    private static int _floorLoad;
    private static volatile string _floorNote; // written in the game's thread (the log from the thread beside it is not safe)

    /// <summary>The floors are read beside the game (author 2026-12-14: reading them in the frame took half a second at raid start); until then inside is found by rays.</summary>
    private static void LoadFloors(string key)
    {
        _floorCount = null;
        _floorY = null;
        _floorRow = null;
        var load = ++_floorLoad;
        var layer = Baked(key);
        var file = layer == null ? null : System.IO.Path.Combine(ProMaps.Folder, System.IO.Path.GetDirectoryName(layer.Image) ?? "", FloorsFile);
        if (file == null || !System.IO.File.Exists(file))
        {
            Plugin.Log("TEST live map: " + key + " has no floors of a bake, inside is found by rays.");
            return;
        }

        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                using var stream = new System.IO.Compression.GZipStream(System.IO.File.OpenRead(file), System.IO.Compression.CompressionMode.Decompress);
                using var reader = new System.IO.BinaryReader(stream);
                var w = reader.ReadInt32();
                var h = reader.ReadInt32();
                var min = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                var step = reader.ReadSingle();
                var count = reader.ReadBytes(w * h);
                var rows = new int[h + 1];
                var total = 0;
                for (var y = 0; y < h; y++)
                {
                    rows[y] = total;
                    for (var x = 0; x < w; x++)
                    {
                        total += count[y * w + x];
                    }
                }

                rows[h] = total;
                var bytes = reader.ReadBytes(total * 2);
                var heights = new short[total];
                Buffer.BlockCopy(bytes, 0, heights, 0, bytes.Length);
                if (load != _floorLoad)
                {
                    return; // another map meanwhile
                }

                _floorW = w;
                _floorH = h;
                _floorMin = min;
                _floorStep = step;
                _floorY = heights;
                _floorRow = rows;
                _floorCount = count; // last: the look uses the floors once this is set
                _floorNote = ("TEST live map: " + key + " floors of the bake read beside the game in " + watch.ElapsedMilliseconds + " ms (" + w + " x " + h + ", " + total + " floor(s) and roof(s)), inside is found by them.");
            }
            catch (Exception e)
            {
                _floorNote = "ERROR Live map: the floors of the bake: " + e.Message;
            }
        });
    }

    /// <summary>A floor or roof of the bake higher than the eye over the place; null where the bake knows nothing (no floors, outside its area).</summary>
    private static bool? RoofInBake(Vector3 eye)
    {
        if (_floorCount == null)
        {
            return null;
        }

        var px = Mathf.FloorToInt((eye.x - _floorMin.x) / _floorStep);
        var pz = Mathf.FloorToInt((eye.z - _floorMin.y) / _floorStep);
        if (px < 0 || pz < 0 || px >= _floorW || pz >= _floorH)
        {
            return null;
        }

        var at = _floorRow[pz];
        for (var x = 0; x < px; x++)
        {
            at += _floorCount[pz * _floorW + x];
        }

        for (var n = 0; n < _floorCount[pz * _floorW + px]; n++)
        {
            var y = _floorY[at + n] * 0.25f;
            if (y > eye.y + 0.3f && y < eye.y + 60f)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>For the bake: the heights of every floor and roof under the place, from the top down (a ray down, again just under each one hit); small things and walls do not count.</summary>
    internal static int Surfaces(Vector2 at, List<short> into)
    {
        var from = new Vector3(at.x, 600f, at.y);
        var mask = Mask();
        var added = 0;
        var last = float.MaxValue;
        for (var k = 0; k < 24 && added < 12; k++)
        {
            if (!Physics.Raycast(from, Vector3.down, out var hit, 1300f, mask, QueryTriggerInteraction.Ignore) || hit.collider == null)
            {
                break;
            }

            var ground = hit.collider.TryCast<TerrainCollider>() != null;
            if ((ground || (hit.normal.y > 0.5f && Solid(hit.collider) && !(PlanOf(hit.collider) == Plan.Door && IsOpenDoor(hit.collider)))) && last - hit.point.y > 0.3f)
            {
                into.Add((short)Mathf.Clamp(Mathf.RoundToInt(hit.point.y * 4f), short.MinValue, short.MaxValue));
                last = hit.point.y;
                added++;
            }

            if (ground)
            {
                break;
            }

            from = hit.point + Vector3.down * 0.05f;
        }

        return added;
    }

    private static bool Solid(Collider collider) => collider != null && !KindOf(collider).Tree && collider.TryCast<TerrainCollider>() == null && PlanOf(collider) != Plan.Through;

    /// <summary>Inside and outside change only when the new state holds for half a second (on the edge it flickered several times a second).</summary>
    private static bool _indoors, _indoorsRaw;
    private static float _indoorsSince;

    private static bool IndoorsSteady(Vector3 eye, int mask)
    {
        var now = IndoorsAt(eye, mask);
        if (now != _indoorsRaw)
        {
            _indoorsRaw = now;
            _indoorsSince = Time.unscaledTime;
        }

        if (now != _indoors && Time.unscaledTime - _indoorsSince >= 0.5f)
        {
            _indoors = now;
        }

        return _indoors;
    }

    private static bool UnderRoof(Vector3 at) => Physics.Raycast(at, Vector3.up, 20f, Mask(), QueryTriggerInteraction.Ignore);

    private static bool Same(Color32 a, Color32 b) => a.r == b.r && a.g == b.g && a.b == b.b;

    /// <summary>What a collider is for the plan inside: a door, a window, stairs, a wall, or something to look through (furniture, boxes, loot, small things).</summary>
    private static readonly Dictionary<int, EFT.Interactive.Door> DoorsOf = new Dictionary<int, EFT.Interactive.Door>();

    /// <summary>
    /// A door that stands open (author 2026-12-14: "dann sollte er für die livekarte die beweglichen türen nicht einbeziehen"): the rays go past it, so the map shows the doorway
    /// and a door only where it is shut, never at the place it swung to.
    /// </summary>
    private static bool IsOpenDoor(Collider collider)
    {
        var id = collider.GetInstanceID();
        if (!DoorsOf.TryGetValue(id, out var door))
        {
            door = collider.GetComponentInParent<EFT.Interactive.Door>();
            DoorsOf[id] = door;
        }

        try
        {
            return door != null && door.DoorState != EFT.Interactive.EDoorState.Shut && door.DoorState != EFT.Interactive.EDoorState.Locked;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The first hit straight down that is not an open door.</summary>
    private static bool DownPastOpenDoors(Vector3 from, int mask, out RaycastHit hit)
    {
        var length = 1200f;
        for (var tries = 0; tries < 4; tries++)
        {
            if (!Physics.Raycast(from, Vector3.down, out hit, length, mask, QueryTriggerInteraction.Ignore))
            {
                return false;
            }

            if (PlanOf(hit.collider) != Plan.Door || !IsOpenDoor(hit.collider))
            {
                return true;
            }

            var on = hit.distance + 0.05f;
            from += Vector3.down * on;
            length -= on;
        }

        return Physics.Raycast(from, Vector3.down, out hit, length, mask, QueryTriggerInteraction.Ignore);
    }

    private static Plan PlanOf(Collider collider)
    {
        var id = collider.GetInstanceID();
        if (Plans.TryGetValue(id, out var plan))
        {
            return plan;
        }

        try
        {
            var name = (collider.transform.name + " " + (collider.transform.parent != null ? collider.transform.parent.name : "")).ToLowerInvariant();
            var ballistic = collider.GetComponent<BaseBallistic>() ?? collider.GetComponentInParent<BaseBallistic>();
            var sound = ballistic != null ? ballistic.SurfaceSound : BaseBallistic.ESurfaceSound.Concrete;
            var size = collider.bounds.size;
            if (collider.GetComponentInParent<EFT.Interactive.Door>() != null || DoorName.IsMatch(name))
            {
                plan = Plan.Door;
            }
            else if (sound == BaseBallistic.ESurfaceSound.Glass || sound == BaseBallistic.ESurfaceSound.WholeGlass || WindowName.IsMatch(name))
            {
                plan = Plan.Window;
            }
            else if (StairName.IsMatch(name))
            {
                plan = Plan.Stair;
            }
            else if (collider.GetComponentInParent<EFT.Interactive.LootableContainer>() != null || size.y < 1.8f && Mathf.Max(size.x, size.z) < 4f
                     || ThingName.IsMatch(name) && size.y < 3f && Mathf.Max(size.x, size.z) < 5f) // a name alone is not enough (walls are named "..._box", "..._light")
            {
                plan = Plan.Through;
            }
            else
            {
                plan = Plan.Wall;
            }
        }
        catch (Exception)
        {
            plan = Plan.Wall;
        }

        Plans[id] = plan;
        return plan;
    }

    /// <summary>Draws from the queues, at most so many rays this frame; the tiles that changed are sent to the picture once.</summary>
    private static readonly HashSet<Tile> Changed = new HashSet<Tile>();

    private static readonly System.Diagnostics.Stopwatch DrawWatch = new System.Diagnostics.Stopwatch();

    private static void Draw(int budget)
    {
        var mask = Mask();
        var changed = Changed; // kept, not made new every frame (less garbage to collect)
        changed.Clear();
        _reads = 0;
        DrawWatch.Restart(); // at most about 2 ms a frame (author 2026-12-14: "ab und zu ruckelts")
        while (budget > 0 && Inside.Count > 0 && DrawWatch.Elapsed.TotalMilliseconds < 2.0)
        {
            // one cell of 25 cm from the queue, drawn as 2 x 2 pixels of 12.5 cm (author 2026-12-14: stairs show by their edges at a finer grid, not by a colour)
            var (at, level, floor) = Inside.Dequeue();
            var cx = Mathf.FloorToInt(at.x / InCell);
            var cz = Mathf.FloorToInt(at.y / InCell);
            Queued.Remove(Id(true, level, cx, cz));
            var tile = TileAt(true, level, cx * 2, cz * 2, true);
            if (tile.Drawn[Index(tile, cx * 2, cz * 2)])
            {
                continue;
            }

            // only what lies under a roof (author 2026-12-14: through a window without glass the rays went outside and drew a dark disc and the fences as walls)
            budget--;
            if (!UnderRoof(new Vector3(at.x, floor + 1.4f, at.y)))
            {
                for (var sub = 0; sub < 4; sub++)
                {
                    Set(tile, Index(tile, cx * 2 + sub % 2, cz * 2 + sub / 2), Clear);
                }

                changed.Add(tile);
                continue;
            }

            var colours = new Color32[4];
            var heights = new float[4];
            var wait = false;
            for (var sub = 0; sub < 4 && !wait; sub++)
            {
                budget--;
                var spot = new Vector2((cx * 2 + sub % 2 + 0.5f) * InPixel, (cz * 2 + sub / 2 + 0.5f) * InPixel);
                wait = !FloorAt(spot, floor, mask, out colours[sub], out heights[sub]);
            }

            if (wait)
            {
                Queued.Add(Id(true, level, cx, cz));
                Inside.Enqueue((at, level, floor)); // its colour is read in a later frame
                break;
            }

            for (var sub = 0; sub < 4; sub++)
            {
                var px = cx * 2 + sub % 2;
                var pz = cz * 2 + sub / 2;
                var i = Index(tile, px, pz);
                var c = colours[sub];
                tile.Height[i] = heights[sub];
                if (!float.IsNaN(heights[sub]) && Jump(true, level, px, pz, heights[sub], 0.1f))
                {
                    c = Color32.Lerp(c, Wall, 0.55f); // the edge of a step, a landing, a stage
                }

                Set(tile, i, c);
            }

            changed.Add(tile);
        }

        while (budget-- > 0 && Outside.Count > 0 && DrawWatch.Elapsed.TotalMilliseconds < 2.0)
        {
            var (at, ground) = Outside.Dequeue();
            var px = Mathf.FloorToInt(at.x / OutPixel);
            var pz = Mathf.FloorToInt(at.y / OutPixel);
            Queued.Remove(Id(false, 0, px, pz));
            var tile = TileAt(false, 0, px, pz, true);
            var i = Index(tile, px, pz);
            if (tile.Drawn[i])
            {
                continue;
            }

            if (_fog)
            {
                // the bake is the picture: here only the fog goes (author 2026-12-14: "wir machen einen hochqualitativen bake, und im raid entfernen wir nur den fog")
                Set(tile, i, Seen);
                ClearFogAt(px, pz);
                changed.Add(tile);
                continue;
            }

            if (!DownPastOpenDoors(new Vector3(at.x, 600f, at.y), mask, out var hit))
            {
                Set(tile, i, Void);
                changed.Add(tile);
                continue;
            }

            if (!Above(hit, ground, out var c))
            {
                Queued.Add(Id(false, 0, px, pz));
                Outside.Enqueue((at, ground));
                break;
            }

            var light = Mathf.Clamp(0.4f + 0.8f * Vector3.Dot(hit.normal, Sun), 0.5f, 1.25f);
            c = new Color32((byte)Mathf.Min(255f, c.r * light), (byte)Mathf.Min(255f, c.g * light), (byte)Mathf.Min(255f, c.b * light), 255);
            var h = hit.point.y;
            tile.Height[i] = h;
            if (hit.normal.y < 0.35f || Jump(false, 0, px, pz, h, 1.2f))
            {
                c = Color32.Lerp(c, Wall, 0.7f);
            }

            Set(tile, i, c);
            changed.Add(tile);
        }

        foreach (var tile in changed)
        {
            tile.Texture.Apply(false);
        }

        foreach (var fog in FogChanged)
        {
            fog.Apply(false);
        }

        FogChanged.Clear();
        if (changed.Count > 0)
        {
            _dirty = true;
        }
    }

    // ------------------------------------------------------------------ the fog over the bake

    private static bool _fog;
    private static readonly Color32 Seen = new Color32(255, 255, 255, 255);
    private static readonly Color32 FogColour = new Color32(10, 11, 12, 255); // black, only over the map itself (author 2026-12-14: "der fog ist schwarz und hat den umriss schon")
    private static readonly Dictionary<long, Texture2D> Fog = new Dictionary<long, Texture2D>();
    private static readonly HashSet<Texture2D> FogChanged = new HashSet<Texture2D>();
    private static RectTransform _bakeHolder, _fogHolder;
    private static UnityEngine.UI.Image _bakeImage;

    /// <summary>The picture of the bake of a map (the view from above of the whole map), null without one.</summary>
    private static ProMaps.Layer Baked(string key)
    {
        var map = ProMaps.Get(key);
        return map?.Layers.FirstOrDefault(l => l.Building == null && l.Image != null && l.Image.StartsWith("game/", StringComparison.Ordinal) && ProMaps.Texture(l.Image) != null);
    }

    /// <summary>A place seen outside: its fog goes.</summary>
    private static void ClearFogAt(int px, int pz)
    {
        if (!Fog.TryGetValue(Id(false, 0, Mathf.FloorToInt(px / (float)Size), Mathf.FloorToInt(pz / (float)Size)), out var fog))
        {
            return;
        }

        var x = px - Mathf.FloorToInt(px / (float)Size) * Size;
        var z = pz - Mathf.FloorToInt(pz / (float)Size) * Size;
        fog.SetPixel(x, z, new Color32(0, 0, 0, 0));
        FogChanged.Add(fog);
    }

    /// <summary>
    /// The fog over the whole map, in the tiles of the outside (64 m), clear where something was seen; only over the map itself (where the bake is transparent there is no fog).
    /// Made at raid start, a few tiles a frame (author 2026-12-14: made when the raid map opened, it held the game for half a second): the shape of the map comes from shape.bin of
    /// the bake, read beside the game; a bake without it reads its picture once. The tiles drawn in earlier raids are waited for, so what was seen is clear at once.
    /// </summary>
    internal const string ShapeFile = "shape.bin";

    private static string _fogFor;
    private static bool _fogDone, _fogStarted;
    private static volatile bool _shapeReady;
    private static bool[] _shape;
    private static int _shapeW, _shapeH;
    private static Vector2 _shapeMin, _shapeMax;
    private static readonly Queue<(int X, int Z)> FogToMake = new Queue<(int, int)>();
    private static string _tilesLoadedFor;
    private static int _fogClear;

    private static void StartFog(string key)
    {
        ClearFog();
        _fogFor = key;
        _fogDone = false;
        _fogStarted = false;
        _fogClear = 0;
        FogToMake.Clear();
        _shape = null;
        _shapeReady = false;
        var bake = Baked(key);
        if (bake == null)
        {
            _fogFor = null;
            return;
        }

        var file = System.IO.Path.Combine(ProMaps.Folder, System.IO.Path.GetDirectoryName(bake.Image) ?? "", ShapeFile);
        System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                if (System.IO.File.Exists(file))
                {
                    using var stream = new System.IO.Compression.GZipStream(System.IO.File.OpenRead(file), System.IO.Compression.CompressionMode.Decompress);
                    using var reader = new System.IO.BinaryReader(stream);
                    var w = reader.ReadInt32();
                    var h = reader.ReadInt32();
                    var min = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    var max = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    var bits = reader.ReadBytes((w * h + 7) / 8);
                    var shape = new bool[w * h];
                    for (var i = 0; i < shape.Length; i++)
                    {
                        shape[i] = (bits[i >> 3] & (1 << (i & 7))) != 0;
                    }

                    _shapeW = w;
                    _shapeH = h;
                    _shapeMin = min;
                    _shapeMax = max;
                    _shape = shape;
                }
            }
            catch (Exception)
            {
                _shape = null;
            }

            _shapeReady = true;
        });
    }

    /// <summary>The shape from the picture of the bake (a bake without shape.bin): read once in the frame.</summary>
    private static void ShapeFromPicture(ProMaps.Layer bake)
    {
        try
        {
            var file = System.IO.Path.Combine(ProMaps.Folder, bake.Image.Replace('/', System.IO.Path.DirectorySeparatorChar));
            var read = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            if (System.IO.File.Exists(file) && read.LoadImage(System.IO.File.ReadAllBytes(file)))
            {
                var pixels = read.GetPixels32();
                var shape = new bool[pixels.Length];
                for (var i = 0; i < pixels.Length; i++)
                {
                    shape[i] = pixels[i].a > 0;
                }

                _shapeW = read.width;
                _shapeH = read.height;
                _shapeMin = bake.Min;
                _shapeMax = bake.Max;
                _shape = shape;
            }

            UnityEngine.Object.Destroy(read);
        }
        catch (Exception)
        {
            _shape = null;
        }
    }

    /// <summary>A few fog tiles a frame (2 ms), once the shape and the tiles of earlier raids are there.</summary>
    private static void FogStep()
    {
        if (_fogFor == null || _fogDone || !_shapeReady || !string.Equals(_tilesLoadedFor, _fogFor, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        var span = Size * OutPixel;
        if (!_fogStarted)
        {
            _fogStarted = true;
            var map = ProMaps.Get(_fogFor);
            var bake = Baked(_fogFor);
            if (map == null || bake == null)
            {
                _fogFor = null;
                return;
            }

            if (_shape == null)
            {
                ShapeFromPicture(bake);
                Plugin.Log("TEST live map: " + _fogFor + " has no shape of its bake, the picture was read for the fog.");
            }

            for (var tz = Mathf.FloorToInt(map.Min.y / span); tz <= Mathf.FloorToInt(map.Max.y / span); tz++)
            {
                for (var tx = Mathf.FloorToInt(map.Min.x / span); tx <= Mathf.FloorToInt(map.Max.x / span); tx++)
                {
                    FogToMake.Enqueue((tx, tz));
                }
            }

            return;
        }

        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (FogToMake.Count > 0 && watch.Elapsed.TotalMilliseconds < 2.0)
        {
            var (tx, tz) = FogToMake.Dequeue();
            MakeFogTile(tx, tz, span);
        }

        if (FogToMake.Count == 0)
        {
            _fogDone = true;
            _shape = null; // not needed any more
            if (_bakeHolder != null)
            {
                _bakeHolder.gameObject.SetActive(true);
            }

            Plugin.Log("TEST live map: fog over " + _fogFor + " in " + Fog.Count + " tile(s), " + (_fogClear / 4) + " m2 seen, made over several frames - ok.");
        }
    }

    private static void MakeFogTile(int tx, int tz, float span)
    {
        var pixels = new Color32[Size * Size];
        var any = false;
        var shape = _shape;
        for (var i = 0; i < pixels.Length; i++)
        {
            var on = true;
            if (shape != null)
            {
                var x = tx * span + (i % Size + 0.5f) * OutPixel;
                var z = tz * span + (i / Size + 0.5f) * OutPixel;
                var u = Mathf.FloorToInt((x - _shapeMin.x) / (_shapeMax.x - _shapeMin.x) * _shapeW);
                var v = Mathf.FloorToInt((z - _shapeMin.y) / (_shapeMax.y - _shapeMin.y) * _shapeH);
                on = u >= 0 && v >= 0 && u < _shapeW && v < _shapeH && shape[v * _shapeW + u];
            }

            if (on)
            {
                pixels[i] = FogColour;
                any = true;
            }
        }

        if (!any)
        {
            return; // no map in this tile: no fog at all
        }

        if (ByCell.TryGetValue(Id(false, 0, tx, tz), out var seen))
        {
            for (var i = 0; i < pixels.Length; i++)
            {
                if (seen.Drawn[i] && pixels[i].a > 0)
                {
                    pixels[i] = new Color32(0, 0, 0, 0);
                    _fogClear++;
                }
            }
        }

        var texture = new Texture2D(Size, Size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
        texture.SetPixels32(pixels);
        texture.Apply(false);
        Fog[Id(false, 0, tx, tz)] = texture;
        if (_fogHolder != null)
        {
            FogImage(tx, tz, texture);
        }
    }

    private static void FogImage(int tx, int tz, Texture2D texture)
    {
        var span = Size * OutPixel;
        var go = Il2.Go("fog " + tx + "_" + tz, typeof(RectTransform), typeof(RawImage));
        go.transform.SetParent(_fogHolder, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        rect.sizeDelta = new Vector2(span, span);
        rect.anchoredPosition = new Vector2(tx * span, tz * span) + new Vector2(span, span) / 2f;
        var image = go.GetComponent<RawImage>();
        image.texture = texture;
        image.raycastTarget = false;
    }

    /// <summary>A new bake of the map in this raid: the fog and the floors are made anew from it.</summary>
    internal static void BakeChanged()
    {
        if (_map == null)
        {
            return;
        }

        _fog = Baked(_map) != null;
        _floorCount = null;
        if (_fog)
        {
            LoadFloors(_map);
            StartFog(_map);
        }
    }

    private static void ClearFog()
    {
        foreach (var texture in Fog.Values)
        {
            if (texture != null)
            {
                UnityEngine.Object.Destroy(texture);
            }
        }

        Fog.Clear();
        FogChanged.Clear();
    }

    private static bool Jump(bool inside, int level, int px, int pz, float h, float limit)
    {
        foreach (var (dx, dz) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
        {
            var tile = TileAt(inside, level, px + dx, pz + dz, false);
            if (tile == null)
            {
                continue;
            }

            var other = tile.Height[Index(tile, px + dx, pz + dz)];
            if (!float.IsNaN(other) && (inside ? Mathf.Abs(h - other) : h - other) > limit) // inside the later of the two draws the edge
            {
                return true;
            }
        }

        return false;
    }

    private static void Set(Tile tile, int i, Color32 c)
    {
        if (c.a > 0 && ZoneCells.Count > 0)
        {
            c = ZoneTint(tile.Min + new Vector2((i % Size + 0.5f) * tile.Pixel, (i / Size + 0.5f) * tile.Pixel), c);
        }

        tile.Drawn[i] = true;
        tile.Dirty = true;
        tile.Texture.SetPixel(i % Size, i / Size, c);
    }

    private static void PutWall(Vector2 at, int level, Plan kind)
    {
        var px = Mathf.FloorToInt(at.x / InPixel);
        var pz = Mathf.FloorToInt(at.y / InPixel);
        var tile = TileAt(true, level, px, pz, true);
        var i = Index(tile, px, pz);
        var colour = kind == Plan.Door ? PlanDoor : kind == Plan.Window ? PlanWindow : PlanWall;
        if (tile.Drawn[i])
        {
            var was = (Color32)tile.Texture.GetPixel(i % Size, i / Size);
            if (was.r == colour.r && was.g == colour.g && was.b == colour.b || kind == Plan.Wall && (Same(was, PlanDoor) || Same(was, PlanWindow)))
            {
                return; // a door or a window stays (the wall around it hits the same pixel)
            }
        }

        Set(tile, i, colour);
        tile.Texture.Apply(false);
        _dirty = true;
    }

    private static (bool Terrain, bool Tree, bool Water, BaseBallistic Ballistic) KindOf(Collider collider)
    {
        var id = collider.GetInstanceID();
        if (Kinds.TryGetValue(id, out var kind))
        {
            return kind;
        }

        try
        {
            var terrain = collider.TryCast<TerrainCollider>() != null;
            var ballistic = collider.GetComponent<BaseBallistic>() ?? collider.GetComponentInParent<BaseBallistic>();
            var name = (collider.transform.name + " " + (collider.transform.parent != null ? collider.transform.parent.name : "")).ToLowerInvariant();
            var water = LayerMask.LayerToName(collider.gameObject.layer) == "Water" || name.Contains("water");
            kind = (terrain, !terrain && TreeName.IsMatch(name), water, ballistic);
        }
        catch (Exception)
        {
            kind = (false, false, false, null);
        }

        Kinds[id] = kind;
        return kind;
    }

    private static Color32 Of(BaseBallistic.ESurfaceSound sound)
    {
        switch (sound)
        {
            case BaseBallistic.ESurfaceSound.Grass: return Grass;
            case BaseBallistic.ESurfaceSound.Soil: return Soil;
            case BaseBallistic.ESurfaceSound.Gravel: return Gravel;
            case BaseBallistic.ESurfaceSound.Slate: return Rock;
            case BaseBallistic.ESurfaceSound.Asphalt: return Road;
            case BaseBallistic.ESurfaceSound.Tile: return TileFloor;
            case BaseBallistic.ESurfaceSound.Puddle:
            case BaseBallistic.ESurfaceSound.Swamp: return Water;
            case BaseBallistic.ESurfaceSound.Metal:
            case BaseBallistic.ESurfaceSound.MetalThin:
            case BaseBallistic.ESurfaceSound.GarbageMetal: return Metal;
            case BaseBallistic.ESurfaceSound.Wood:
            case BaseBallistic.ESurfaceSound.WoodThick:
            case BaseBallistic.ESurfaceSound.WoodThin: return Wood;
            case BaseBallistic.ESurfaceSound.Garbage: return Soil;
            default: return Concrete;
        }
    }

    /// <summary>What a ray from the sky hit: the ground by its material, water, a tree, a roof (lighter when higher over the ground the player stood on).</summary>
    private static bool Above(RaycastHit hit, float ground, out Color32 c)
    {
        var (terrain, tree, water, ballistic) = KindOf(hit.collider);
        if (water)
        {
            c = Water;
            return true;
        }

        if (tree)
        {
            c = Tree;
            return true;
        }

        try
        {
            c = ballistic == null ? Concrete : Of(terrain ? ballistic.GetSurfaceSound(hit.point) : ballistic.SurfaceSound);
        }
        catch (Exception)
        {
            c = terrain ? Grass : Concrete;
        }

        if (!terrain)
        {
            // roofs, vehicles, containers in their own colour (author 2026-12-14), lighter when higher
            if (!TryColour(hit.collider, out var real))
            {
                return false;
            }

            if (real.a > 0)
            {
                c = Color32.Lerp(real, c, 0.2f);
            }

            if (hit.point.y - ground > 2.5f)
            {
                c = Color32.Lerp(c, new Color32(235, 235, 235, 255), Mathf.Clamp01((hit.point.y - ground) / 25f) * 0.3f);
            }
        }

        return true;
    }

    // ------------------------------------------------------------------ the colours of the things (the textures read once on the graphics card, as in the bake)

    private static readonly Dictionary<int, Color32> Colours = new Dictionary<int, Color32>();
    private static readonly Dictionary<int, Color> Means = new Dictionary<int, Color>();
    private static RenderTexture _meanTarget;
    private static Texture2D _meanRead;
    private static int _reads;

    /// <summary>The mean colour of what a collider belongs to (its textures times their tint); false when textures still have to be read and this frame has read enough.</summary>
    private static bool TryColour(Collider collider, out Color32 colour)
    {
        var id = collider.GetInstanceID();
        if (Colours.TryGetValue(id, out colour))
        {
            return true;
        }

        var materials = new List<Material>();
        try
        {
            var renderers = new List<Renderer>();
            var own = collider.GetComponent<MeshRenderer>();
            if (own != null)
            {
                renderers.Add(own);
            }
            else if (collider.transform.parent != null)
            {
                foreach (var renderer in collider.transform.parent.GetComponentsInChildren<MeshRenderer>(false))
                {
                    renderers.Add(renderer);
                    if (renderers.Count >= 4)
                    {
                        break;
                    }
                }
            }

            foreach (var renderer in renderers)
            {
                foreach (var material in renderer.sharedMaterials)
                {
                    var shader = material != null && material.shader != null ? material.shader.name : "";
                    if (material != null && shader.IndexOf("Decal", StringComparison.OrdinalIgnoreCase) < 0 && shader.IndexOf("Glass", StringComparison.OrdinalIgnoreCase) < 0
                        && shader.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        materials.Add(material);
                    }
                }
            }

            var unread = materials.Where(m => m.HasProperty("_MainTex") && m.mainTexture != null && !Means.ContainsKey(m.mainTexture.GetInstanceID())).Select(m => m.mainTexture).Distinct().Count();
            if (unread > 0 && _reads + unread > 1 && _reads > 0) // one texture read a frame: each one waits for the graphics card
            {
                return false; // read in a later frame
            }

            float r = 0f, g = 0f, b = 0f;
            var n = 0;
            foreach (var material in materials)
            {
                var tint = material.HasProperty("_Color") ? material.color : Color.white;
                var mean = material.HasProperty("_MainTex") ? Mean(material.mainTexture) : new Color(0f, 0f, 0f, 0f);
                if (mean.a <= 0f)
                {
                    continue;
                }

                r += mean.r * tint.r;
                g += mean.g * tint.g;
                b += mean.b * tint.b;
                n++;
            }

            colour = n == 0 ? default : new Color32((byte)Mathf.Clamp(r / n * 255f, 0f, 255f), (byte)Mathf.Clamp(g / n * 255f, 0f, 255f), (byte)Mathf.Clamp(b / n * 255f, 0f, 255f), 255);
        }
        catch (Exception)
        {
            colour = default;
        }

        Colours[id] = colour;
        return true;
    }

    private static Color Mean(Texture texture)
    {
        if (texture == null)
        {
            return new Color(0f, 0f, 0f, 0f);
        }

        var id = texture.GetInstanceID();
        if (Means.TryGetValue(id, out var known))
        {
            return known;
        }

        _reads++;
        var mean = new Color(0f, 0f, 0f, 0f);
        var previous = RenderTexture.active;
        try
        {
            _meanTarget ??= new RenderTexture(32, 32, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { hideFlags = HideFlags.HideAndDontSave };
            _meanRead ??= new Texture2D(32, 32, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
            Graphics.Blit(texture, _meanTarget);
            RenderTexture.active = _meanTarget;
            _meanRead.ReadPixels(new Rect(0f, 0f, 32f, 32f), 0, 0, false);
            var pixels = _meanRead.GetPixels32();
            float r = 0f, g = 0f, b = 0f;
            foreach (var p in pixels)
            {
                r += p.r;
                g += p.g;
                b += p.b;
            }

            if (pixels.Length > 0)
            {
                mean = new Color(r / pixels.Length / 255f, g / pixels.Length / 255f, b / pixels.Length / 255f, 1f);
            }
        }
        catch (Exception)
        {
            // an unreadable texture: no colour of its own
        }
        finally
        {
            RenderTexture.active = previous;
        }

        Means[id] = mean;
        return mean;
    }

    /// <summary>A floor inside by its material, a little lighter than outside.</summary>
    private static Color32 Floor(RaycastHit hit)
    {
        var (_, _, water, ballistic) = KindOf(hit.collider);
        if (water)
        {
            return Water;
        }

        Color32 c;
        try
        {
            c = ballistic == null ? FloorLight : Of(ballistic.SurfaceSound);
        }
        catch (Exception)
        {
            c = FloorLight;
        }

        return Color32.Lerp(c, FloorLight, 0.45f);
    }

    // ------------------------------------------------------------------ the raid map

    /// <summary>The live tiles go under the map root of the raid map (world metres, turned with the map): the outside below, the floors inside above it.</summary>
    internal static void Attach(RectTransform root)
    {
        Detach();
        if (_map != null)
        {
            _fog = Baked(_map) != null; // a bake made in this raid counts at once
            if (_fog && _floorCount == null)
            {
                LoadFloors(_map);
            }

            if (_fog && !string.Equals(_fogFor, _map, StringComparison.OrdinalIgnoreCase))
            {
                StartFog(_map);
            }
        }

        _bakeHolder = MessagesPanel.Node(root, "live bake");
        _outsideHolder = MessagesPanel.Node(root, "live outside");
        _fogHolder = MessagesPanel.Node(root, "live fog");
        _insideHolder = MessagesPanel.Node(root, "live inside");
        foreach (var holder in new[] { _bakeHolder, _outsideHolder, _fogHolder, _insideHolder })
        {
            holder.anchorMin = holder.anchorMax = holder.pivot = new Vector2(0.5f, 0.5f);
            holder.sizeDelta = Vector2.zero;
            holder.anchoredPosition = Vector2.zero;
        }

        foreach (var tile in Tiles.Values)
        {
            ViewOf(tile);
        }

        var map = _map != null ? ProMaps.Get(_map) : null;
        var bake = _fog && _map != null ? Baked(_map) : null;
        if (bake != null)
        {
            _bakeImage = ProMaps.AddLayer(_bakeHolder, map, bake);
            _outsideHolder.gameObject.SetActive(false); // the marks of what was seen only make the fog
            foreach (var pair in Fog)
            {
                FogImage((int)((pair.Key >> 24) & 0xFFFFFF) << 8 >> 8, (int)(pair.Key & 0xFFFFFF) << 8 >> 8, pair.Value);
            }

            _bakeHolder.gameObject.SetActive(_fogDone); // the bake shows once its fog is complete
        }

        _shownInside = null;
        ShowInside(PlayerInside);
    }

    internal static void Detach()
    {
        foreach (var tile in Tiles.Values)
        {
            tile.View = null;
        }

        _bakeImage = null; // the fog tiles stay (made once per raid), their pictures go with the raid map
        _outsideHolder = _insideHolder = _bakeHolder = _fogHolder = null;
    }

    private static void ViewOf(Tile tile)
    {
        var go = Il2.Go("tile " + tile.Key, typeof(RectTransform), typeof(RawImage));
        go.transform.SetParent(tile.Inside ? _insideHolder : _outsideHolder, false);
        var rect = (RectTransform)go.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0.5f, 0.5f);
        var span = Size * tile.Pixel;
        rect.sizeDelta = new Vector2(span, span);
        rect.anchoredPosition = tile.Min + new Vector2(span, span) / 2f;
        var image = go.GetComponent<RawImage>();
        image.texture = tile.Texture;
        image.raycastTarget = false;
        tile.View = image;
        if (tile.Inside)
        {
            go.SetActive(_shownInside != null && Math.Abs(tile.Level - _shownInside.Value) <= 3);
        }
    }

    /// <summary>The plan of one floor inside (its height in half metres; the floors within 1.5 m of it), the outside darker under it; null = only the outside.</summary>
    internal static void ShowInside(int? level)
    {
        _shownInside = level;
        foreach (var tile in Tiles.Values)
        {
            if (tile.View == null)
            {
                continue;
            }

            if (tile.Inside)
            {
                tile.View.gameObject.SetActive(level != null && Math.Abs(tile.Level - level.Value) <= 3);
            }
            else
            {
                tile.View.color = level != null ? new Color(0.4f, 0.4f, 0.4f, 1f) : Color.white;
            }
        }

        if (_bakeImage != null)
        {
            _bakeImage.color = level != null ? new Color(0.4f, 0.4f, 0.4f, 1f) : Color.white; // the bake darker under the plan of a floor
        }
    }

    /// <summary>The floors drawn inside near a place (their heights in half metres), low to high.</summary>
    internal static List<int> FloorsNear(Vector3 at, float radius)
    {
        var levels = new SortedSet<int>();
        foreach (var tile in Tiles.Values.Where(t => t.Inside))
        {
            var span = Size * tile.Pixel;
            var middle = tile.Min + new Vector2(span, span) / 2f;
            if (Mathf.Abs(middle.x - at.x) < radius + span && Mathf.Abs(middle.y - at.z) < radius + span)
            {
                levels.Add(tile.Level);
            }
        }

        // floors closer than 1.5 m are one
        var list = new List<int>();
        foreach (var level in levels)
        {
            if (list.Count == 0 || level - list[list.Count - 1] > 3)
            {
                list.Add(level);
            }
        }

        return list;
    }

    // ------------------------------------------------------------------ the server

    private static int _generation;

    /// <summary>The map changed (map bake, its hash): what was drawn of it goes, here and in every profile on the server; the drawing starts new.</summary>
    internal static async void ForgetMap(string map)
    {
        if (string.Equals(map, _map, StringComparison.OrdinalIgnoreCase))
        {
            Forget();
            _map = map;
            _tilesLoadedFor = map; // nothing drawn any more: the fog of the new bake waits for no tiles
            ReadZones();
        }

        try
        {
            await ProServer.Ask("/pro/fog/forget", JsonConvert.SerializeObject(new { Map = map }));
            Plugin.Log("TEST live map: " + map + " changed, what was drawn of it is deleted in all profiles.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Live map: the old drawing of " + map + " could not be deleted: " + e.Message);
        }
    }

    private static async void Load(string map)
    {
        try
        {
            var generation = _generation;
            var reply = await ProServer.Ask("/pro/fog/get", JsonConvert.SerializeObject(new { Map = map }));
            if (!string.Equals(map, _map, StringComparison.OrdinalIgnoreCase) || generation != _generation)
            {
                return;
            }

            var read = 0;
            foreach (var pair in reply["Tiles"] as JObject ?? new JObject())
            {
                var parts = pair.Key.Split('_');
                var inside = parts[0] == "i";
                if (!inside && parts.Length != 3 || inside && parts.Length != 4 || Tiles.ContainsKey(pair.Key))
                {
                    continue; // drawn already in this raid before the answer came: kept as it is
                }

                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (!texture.LoadImage(Convert.FromBase64String((string)pair.Value ?? "")) || texture.width != Size || texture.height != Size)
                {
                    UnityEngine.Object.Destroy(texture);
                    continue;
                }

                var n = parts.Skip(1).Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                if (inside)
                {
                    NewTile(pair.Key, true, n[0], n[1], n[2], texture);
                }
                else
                {
                    NewTile(pair.Key, false, 0, n[0], n[1], texture);
                }

                read++;
            }

            Plugin.Log("TEST live map: " + map + " - " + read + " tile(s) drawn in earlier raids read - ok.");
            _tilesLoadedFor = map;
        }
        catch (Exception e)
        {
            Plugin.LogError("Live map: reading the tiles of " + map + " failed: " + e.Message);
            _tilesLoadedFor = map;
        }
    }

    /// <summary>The tiles drawn on since the last time go to the server (when the raid map closes, at the end of the raid, every two minutes).</summary>
    internal static void Save() => Save(true);

    /// <summary>The tiles still to be made into pictures (one a frame while playing), and those made already.</summary>
    private static readonly Queue<Tile> ToSave = new Queue<Tile>();
    private static Dictionary<string, string> _saving;
    private static string _savingMap;

    /// <summary>The drawn tiles to the server: at once (end of the raid, the map closed) or one tile a frame (while playing: a PNG of all at once made the game stop).</summary>
    private static void Save(bool now)
    {
        if (_map == null)
        {
            return;
        }

        if (_dirty)
        {
            _dirty = false;
            _nextSave = Time.unscaledTime + 120f;
            if (_saving == null)
            {
                _saving = new Dictionary<string, string>();
                _savingMap = _map;
            }

            foreach (var tile in Tiles.Values.Where(t => t.Dirty && !ToSave.Contains(t)))
            {
                ToSave.Enqueue(tile);
            }
        }

        if (now)
        {
            while (ToSave.Count > 0)
            {
                SaveStep();
            }
        }
    }

    private static void SaveStep()
    {
        if (_saving == null)
        {
            return;
        }

        if (ToSave.Count > 0)
        {
            var tile = ToSave.Dequeue();
            try
            {
                if (tile.Texture != null)
                {
                    _saving[tile.Key] = Convert.ToBase64String(tile.Texture.EncodeToPNG());
                    tile.Dirty = false;
                }
            }
            catch (Exception e)
            {
                Plugin.Trace("Live map: tile " + tile.Key + " not saved: " + e.Message);
            }

            if (ToSave.Count > 0)
            {
                return;
            }
        }

        var tiles = _saving;
        var map = _savingMap;
        _saving = null;
        if (tiles.Count > 0)
        {
            _ = Send(map, tiles);
        }
    }

    // ------------------------------------------------------------------ what was seen, for the world map

    /// <summary>The places seen of a map (author 2026-12-14: the world map showed the whole bake, "es soll immer den aktuellen stand anzeigen"): outside and inside (any floor).</summary>
    internal sealed class SeenPlaces
    {
        internal readonly Dictionary<long, bool[]> Outside = new Dictionary<long, bool[]>();
        internal readonly Dictionary<long, bool[]> Inside = new Dictionary<long, bool[]>();

        internal bool At(Vector2 world) => Look(Outside, world, OutPixel) || Look(Inside, world, InPixel);

        private static bool Look(Dictionary<long, bool[]> tiles, Vector2 world, float pixel)
        {
            var px = Mathf.FloorToInt(world.x / pixel);
            var pz = Mathf.FloorToInt(world.y / pixel);
            var tx = Mathf.FloorToInt(px / (float)Size);
            var tz = Mathf.FloorToInt(pz / (float)Size);
            return tiles.TryGetValue(((long)tx << 32) ^ (uint)tz, out var drawn) && drawn[(pz - tz * Size) * Size + (px - tx * Size)];
        }

        internal void Add(bool inside, int tx, int tz, bool[] drawn)
        {
            var key = ((long)tx << 32) ^ (uint)tz;
            var into = inside ? Inside : Outside;
            if (!into.TryGetValue(key, out var have))
            {
                into[key] = (bool[])drawn.Clone();
                return;
            }

            for (var i = 0; i < have.Length; i++)
            {
                have[i] |= drawn[i];
            }
        }
    }

    private static readonly Dictionary<string, SeenPlaces> SeenCache = new Dictionary<string, SeenPlaces>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The places seen of a map: the map of this raid from what is drawn now, another one from the server (kept until its tiles are saved again).</summary>
    internal static async void SeenOf(string map, Action<SeenPlaces> done)
    {
        try
        {
            if (string.Equals(map, _map, StringComparison.OrdinalIgnoreCase))
            {
                var now = new SeenPlaces();
                foreach (var tile in Tiles.Values)
                {
                    now.Add(tile.Inside, tile.X, tile.Z, tile.Drawn);
                }

                done(now);
                return;
            }

            if (SeenCache.TryGetValue(map, out var kept))
            {
                done(kept);
                return;
            }

            var reply = await ProServer.Ask("/pro/fog/get", JsonConvert.SerializeObject(new { Map = map }));
            var seen = new SeenPlaces();
            foreach (var pair in reply["Tiles"] as JObject ?? new JObject())
            {
                var parts = pair.Key.Split('_');
                var inside = parts[0] == "i";
                if (!inside && parts.Length != 3 || inside && parts.Length != 4)
                {
                    continue;
                }

                var texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                try
                {
                    if (!texture.LoadImage(Convert.FromBase64String((string)pair.Value ?? "")) || texture.width != Size || texture.height != Size)
                    {
                        continue;
                    }

                    var pixels = texture.GetPixels32();
                    var drawn = new bool[Size * Size];
                    for (var i = 0; i < drawn.Length; i++)
                    {
                        drawn[i] = pixels[i].a > 0;
                    }

                    var n = parts.Skip(inside ? 2 : 1).Select(p => int.Parse(p, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                    seen.Add(inside, n[0], n[1], drawn);
                }
                finally
                {
                    UnityEngine.Object.Destroy(texture);
                }
            }

            SeenCache[map] = seen;
            done(seen);
        }
        catch (Exception e)
        {
            Plugin.LogError("Live map: what was seen of " + map + ": " + e.Message);
        }
    }

    private static async System.Threading.Tasks.Task Send(string map, Dictionary<string, string> tiles)
    {
        try
        {
            var body = await System.Threading.Tasks.Task.Run(() => JsonConvert.SerializeObject(new { Map = map, Tiles = tiles })); // not in the frame
            await ProServer.Ask("/pro/fog/put", body);
            SeenCache.Remove(map); // the world map reads it anew
            Plugin.Log("TEST live map: " + tiles.Count + " tile(s) of " + map + " saved - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Live map: saving the tiles of " + map + " failed: " + e.Message);
        }
    }

    private static void Forget()
    {
        foreach (var tile in Tiles.Values)
        {
            if (tile.Texture != null)
            {
                UnityEngine.Object.Destroy(tile.Texture);
            }
        }

        _generation++; // an answer still on its way is not used
        ToSave.Clear();
        Tiles.Clear();
        ByCell.Clear();
        Outside.Clear();
        Inside.Clear();
        Queued.Clear();
        Kinds.Clear();
        Plans.Clear();
        DoorsOf.Clear();
        Colours.Clear();
        ZoneCells.Clear();
        ClearFog();
        FogToMake.Clear();
        _fogFor = null;
        _tilesLoadedFor = null;
        _shape = null;
        _floorCount = null;
        _floorY = null;
        _floorRow = null;
        _map = null;
        _dirty = false;
        _logged = 0;
        PlayerInside = null;
        RaidMap.Reset();
    }
}
#endif
