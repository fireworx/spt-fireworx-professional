using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Markers for the zones of the quests in progress (author 2026-11-28): a turquoise square where a place is to be visited, an upside-down triangle where something is to be placed or left (and at quest items to
/// pick up, see <see cref="LootMarkers"/>); at a zone where enemies are to be killed (or the player is to stay) only a note "Entered quest zone" / "Left quest zone". The zones come from the server (the open
/// objectives of the quests, /pro/questzones), their places from the triggers of the scene (TriggerWithId with the same id). Seen up to 40 m with a free view; the marker sits at the nearest point of the zone.
/// </summary>
internal static class QuestMarkers
{
    private const float Distance = 40f;
    private static readonly Color Turquoise = new Color(0.15f, 0.9f, 0.85f);

    private sealed class Zone
    {
        public string Id, Kind, Quest;
        public Collider[] Colliders;
        public bool Inside;
    }

    private static object _world;
    private static List<(string Zone, string Kind, string Quest)> _wanted = new List<(string, string, string)>();
    private static List<Zone> _zones = new List<Zone>();
    private static TriggerWithId[] _triggers = Array.Empty<TriggerWithId>();
    private static float _triggersAt, _askAt, _insideAt, _triggersFound;
    private static int _triggerSearches;
    private static bool _loaded;
    private static Texture2D _triangle;
    private static readonly Dictionary<string, (float At, bool Blocked)> Sight = new Dictionary<string, (float, bool)>();
    private static int _mask = -1;

    /// <summary>The upside-down triangle (a small picture made once, white, tinted when drawn).</summary>
    internal static Texture2D Triangle
    {
        get
        {
            if (_triangle == null)
            {
                const int size = 32;
                _triangle = new Texture2D(size, size, TextureFormat.RGBA32, false) { filterMode = FilterMode.Bilinear };
                for (var y = 0; y < size; y++)
                {
                    for (var x = 0; x < size; x++)
                    {
                        // the point is at the bottom (y = 0), the broad side at the top
                        var half = (y / (float)(size - 1)) * (size / 2f);
                        var inside = Mathf.Abs(x - (size - 1) / 2f) <= half;
                        _triangle.SetPixel(x, y, inside ? Color.white : new Color(1f, 1f, 1f, 0f));
                    }
                }

                _triangle.Apply();
            }

            return _triangle;
        }
    }

    private static bool Active(out Player player)
    {
        player = null;
        var world = Singleton<GameWorld>.Instance;
        if (world == null || !Plugin.QuestMarkersOn || !Plugin.IsInRaid() || world.MainPlayer == null || Singleton<AbstractGame>.Instance?.Status != GameStatus.Started)
        {
            if (_zones.Count > 0)
            {
                _zones = new List<Zone>();
            }

            return false;
        }

        if (!ReferenceEquals(world, _world))
        {
            _world = world;
            _triggers = Array.Empty<TriggerWithId>();
            _triggersAt = _askAt = 0f;
            _triggerSearches = 0;
            _loaded = false;
            _zones = new List<Zone>();
            Sight.Clear();
        }

        player = world.MainPlayer;
        return true;
    }

    internal static void QuestsChanged() => _askAt = 0f;

    internal static void Tick()
    {
        try
        {
            if (!Active(out var player))
            {
                return;
            }

            if (Time.unscaledTime >= _askAt && (!_loaded || ZoneService.InZoneNow(player)))
            {
                _askAt = Time.unscaledTime + 30f; // the zones of the quests are asked for at the start of a raid and then only in the zones
                Ask();
            }

            // the scene is searched twice per raid at most (a search of the whole scene costs a quarter of a second); a changed list of zones is matched to what was found
            if (_loaded && (_triggers.Length == 0 || (_triggerSearches == 1 && Time.unscaledTime - _triggersFound > 30f)))
            {
                _triggers = UnityEngine.Object.FindObjectsOfType<TriggerWithId>(true);
                _triggersFound = Time.unscaledTime;
                _triggerSearches++;
                Build();
            }
            else if (_loaded && _triggersAt == 0f)
            {
                Build();
            }

            if (Time.unscaledTime >= _insideAt)
            {
                _insideAt = Time.unscaledTime + 0.5f;
                CheckInside(player);
            }

            // the outline of the zones is drawn after the camera has rendered (lines in the world)
            if (!_hooked)
            {
                _hooked = true;
                Camera.onPostRender += Outline;
            }

            if (Time.unscaledTime >= _camAt)
            {
                _camAt = Time.unscaledTime + 1f;
                _camera = Camera.main;
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Quest markers: " + e.Message);
        }
    }

    private static async void Ask()
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/questzones", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            var list = new List<(string, string, string)>();
            foreach (var entry in reply["Zones"] as JArray ?? new JArray())
            {
                list.Add(((string)entry["Zone"], (string)entry["Kind"], (string)entry["Quest"]));
            }

            var changed = list.Count != _wanted.Count || list.Except(_wanted).Any();
            _wanted = list;
            _loaded = true;
            if (changed)
            {
                _triggersAt = 0f; // the zones are looked for again
            }
        }
        catch (Exception)
        {
            // the next try follows
        }
    }

    // the zones of the open objectives that this map has
    private static void Build()
    {
        _triggersAt = Time.unscaledTime;
        var zones = new List<Zone>();
        foreach (var trigger in _triggers)
        {
            if (trigger == null || string.IsNullOrEmpty(trigger.Id))
            {
                continue;
            }

            foreach (var want in _wanted.Where(w => w.Zone == trigger.Id))
            {
                var colliders = trigger.GetComponentsInChildren<Collider>(true);
                if (colliders.Length > 0)
                {
                    zones.Add(new Zone { Id = trigger.Id, Kind = want.Kind, Quest = want.Quest, Colliders = colliders });
                }
            }
        }

        var old = _zones.ToDictionary(z => z.Id + "|" + z.Kind, z => z.Inside);
        foreach (var zone in zones)
        {
            zone.Inside = old.TryGetValue(zone.Id + "|" + zone.Kind, out var inside) && inside;
        }

        _zones = zones;
        var missing = _wanted.Where(w => !zones.Any(z => z.Id == w.Zone && z.Kind == w.Kind)).Select(w => w.Zone + " (" + w.Kind + ", " + w.Quest + ")").Distinct().ToList();
        if (missing.Count > 0)
        {
            Plugin.Log("TEST quest markers: zone(s) wanted by the quests but not found in this map's scene: " + string.Join("; ", missing) + ".");
        }

        Plugin.Log("TEST quest markers: " + zones.Count + " zone(s) of the quests in progress on this map (" + string.Join(", ", zones.GroupBy(z => z.Kind).Select(g => g.Count() + " " + g.Key)) + ") - ok.");
    }

    private static Vector3 Nearest(Zone zone, Vector3 from)
    {
        var best = zone.Colliders[0].bounds.center;
        var bestSquare = float.MaxValue;
        foreach (var collider in zone.Colliders)
        {
            if (collider == null)
            {
                continue;
            }

            Vector3 point;
            try
            {
                point = collider is MeshCollider mesh && !mesh.convex ? collider.bounds.ClosestPoint(from) : collider.ClosestPoint(from);
            }
            catch (Exception)
            {
                point = collider.bounds.ClosestPoint(from);
            }

            var square = (point - from).sqrMagnitude;
            if (square < bestSquare)
            {
                bestSquare = square;
                best = point;
            }
        }

        return best;
    }

    // a note when the player comes into a zone to kill in, and when he leaves it
    private static void CheckInside(Player player)
    {
        foreach (var zone in _zones)
        {
            var inside = (Nearest(zone, player.Position) - player.Position).sqrMagnitude < 0.01f;
            if (inside != zone.Inside)
            {
                zone.Inside = inside;
                if (zone.Kind == "kill")
                {
                    NotificationGate.Message((inside ? "Entered quest zone: " : "Left quest zone: ") + QuestOverview.Readable(zone.Quest));
                    Plugin.Log("TEST quest markers: " + (inside ? "entered" : "left") + " the kill zone " + zone.Id + " (" + zone.Quest + ") - ok.");
                }
            }
        }
    }

    private static bool Blocked(string key, Vector3 from, Vector3 to) => SightCheck.Blocked("q:" + key, from, to);

    /// <summary>A square or an upside-down triangle on the screen (centre x, y from the top), size in pixels.</summary>
    internal static void DrawShape(float x, float y, float size, Color color, bool triangle)
    {
        var previous = GUI.color;
        var texture = triangle ? Triangle : Texture2D.whiteTexture;
        GUI.color = new Color(0f, 0f, 0f, 0.65f);
        GUI.DrawTexture(new Rect(x - size / 2f - 1.5f, y - size / 2f - 1.5f, size + 3f, size + 3f), texture);
        GUI.color = color;
        GUI.DrawTexture(new Rect(x - size / 2f, y - size / 2f, size, size), texture);
        GUI.color = previous;
    }

    // --- the outline of the zones -------------------------------------------------------------------------------------------------

    private static bool _hooked;
    private static float _camAt;
    private static Camera _camera;
    private static Material _lineMaterial;
    private const float OutlineDistance = 120f;

    private static void EnsureMaterial()
    {
        if (_lineMaterial != null)
        {
            return;
        }

        var shader = Shader.Find("Hidden/Internal-Colored");
        if (shader == null)
        {
            return;
        }

        _lineMaterial = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
        _lineMaterial.SetInt("_SrcBlend", (int)UnityEngine.Rendering.BlendMode.SrcAlpha);
        _lineMaterial.SetInt("_DstBlend", (int)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
        _lineMaterial.SetInt("_Cull", (int)UnityEngine.Rendering.CullMode.Off);
        _lineMaterial.SetInt("_ZWrite", 0);
        _lineMaterial.SetInt("_ZTest", (int)UnityEngine.Rendering.CompareFunction.LessEqual); // walls and ground hide the lines
    }

    private static void Line(Vector3 a, Vector3 b)
    {
        GL.Vertex(a);
        GL.Vertex(b);
    }

    private static void Box(Vector3[] c)
    {
        // c: the eight corners, the first four below, the next four above, in the same order
        for (var i = 0; i < 4; i++)
        {
            Line(c[i], c[(i + 1) % 4]);
            Line(c[4 + i], c[4 + (i + 1) % 4]);
            Line(c[i], c[4 + i]);
        }
    }

    private static Vector3[] Corners(Transform t, Vector3 center, Vector3 half)
    {
        var corners = new Vector3[8];
        var signs = new[] { new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(1, -1, 1), new Vector3(-1, -1, 1), new Vector3(-1, 1, -1), new Vector3(1, 1, -1), new Vector3(1, 1, 1), new Vector3(-1, 1, 1) };
        for (var i = 0; i < 8; i++)
        {
            corners[i] = t.TransformPoint(center + Vector3.Scale(half, signs[i]));
        }

        return corners;
    }

    private static void Circle(Vector3 center, Vector3 u, Vector3 v, float radius)
    {
        const int steps = 32;
        var last = center + u * radius;
        for (var i = 1; i <= steps; i++)
        {
            var angle = i * Mathf.PI * 2f / steps;
            var next = center + (u * Mathf.Cos(angle) + v * Mathf.Sin(angle)) * radius;
            Line(last, next);
            last = next;
        }
    }

    private static void Shape(Collider collider)
    {
        switch (collider)
        {
            case BoxCollider box:
                Box(Corners(box.transform, box.center, box.size * 0.5f));
                break;
            case SphereCollider sphere:
                var t = sphere.transform;
                var radius = sphere.radius * Mathf.Max(t.lossyScale.x, Mathf.Max(t.lossyScale.y, t.lossyScale.z));
                var middle = t.TransformPoint(sphere.center);
                Circle(middle, Vector3.right, Vector3.forward, radius);
                Circle(middle, Vector3.right, Vector3.up, radius);
                Circle(middle, Vector3.forward, Vector3.up, radius);
                break;
            default:
            {
                // any other shape: the box around it
                var b = collider.bounds;
                var half = b.extents;
                var c = b.center;
                Box(new[]
                {
                    c + new Vector3(-half.x, -half.y, -half.z), c + new Vector3(half.x, -half.y, -half.z), c + new Vector3(half.x, -half.y, half.z), c + new Vector3(-half.x, -half.y, half.z),
                    c + new Vector3(-half.x, half.y, -half.z), c + new Vector3(half.x, half.y, -half.z), c + new Vector3(half.x, half.y, half.z), c + new Vector3(-half.x, half.y, half.z),
                });
                break;
            }
        }
    }

    private static void Outline(Camera camera)
    {
        try
        {
            if (camera == null || !ReferenceEquals(camera, _camera) || _zones.Count == 0 || !Plugin.QuestMarkersOn || Cursor.visible)
            {
                return;
            }

            var player = (_world as GameWorld)?.MainPlayer;
            if (player == null || player.HealthController == null || !player.HealthController.IsAlive)
            {
                return;
            }

            EnsureMaterial();
            if (_lineMaterial == null)
            {
                return;
            }

            var here = player.Position;
            var near = _zones.Where(z => (Nearest(z, here) - here).sqrMagnitude < OutlineDistance * OutlineDistance).ToList();
            if (near.Count == 0)
            {
                return;
            }

            _lineMaterial.SetPass(0);
            GL.PushMatrix();
            GL.Begin(GL.LINES);
            GL.Color(new Color(Turquoise.r, Turquoise.g, Turquoise.b, 0.9f));
            foreach (var zone in near)
            {
                foreach (var collider in zone.Colliders)
                {
                    if (collider != null)
                    {
                        Shape(collider);
                    }
                }
            }

            GL.End();
            GL.PopMatrix();
        }
        catch (Exception)
        {
            // a zone that is gone in this frame
        }
    }

    public static void Draw()
    {
        if (Event.current.type != EventType.Repaint || _zones.Count == 0 || !Plugin.QuestMarkersOn || Cursor.visible)
        {
            return;
        }

        var player = (_world as GameWorld)?.MainPlayer;
        if (player == null || player.IsInventoryOpened || player.HealthController == null || !player.HealthController.IsAlive)
        {
            return;
        }

        var camera = Camera.main;
        if (camera == null)
        {
            return;
        }

        var size = 13f * Screen.height / 1080f;
        var from = camera.transform.position;
        foreach (var zone in _zones)
        {
            if (zone.Kind == "kill" || zone.Inside)
            {
                continue; // no marker for a zone to kill in; none while the player stands in the zone
            }

            var near = Nearest(zone, player.Position);
            var point = near + Vector3.up * 1.5f;
            if (Vector3.Distance(player.Position, near) > Distance)
            {
                continue;
            }

            var screen = camera.WorldToScreenPoint(point);
            var key = zone.Id + "|" + zone.Kind;
            if (screen.z <= 0f || screen.x < 0f || screen.x > Screen.width || screen.y < 0f || screen.y > Screen.height || Blocked(key, from, point))
            {
                continue;
            }

            DrawShape(screen.x, Screen.height - screen.y, size, Turquoise, zone.Kind == "place");
        }
    }
}
