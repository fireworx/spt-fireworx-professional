using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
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
    /// <summary>The objectives behind each wanted zone ("zone|kind" to "quest id|condition id"): a zone whose objectives are all done in the raid loses its marker.</summary>
    private static Dictionary<string, List<string>> _owners = new Dictionary<string, List<string>>();
    /// <summary>The zones done in this raid ("zone|kind"): the server still lists them until the raid ends.</summary>
    private static readonly HashSet<string> DoneHere = new HashSet<string>();

    /// <summary>The zones changed (an objective done): the raid map draws its markers anew.</summary>
    internal static event Action Changed;
    private static List<Zone> _zones = new List<Zone>();
    private static TriggerWithId[] _triggers = Array.Empty<TriggerWithId>();
    /// <summary>The other places a quest can name (author 2026-12-13): the exits and transits (leave through ...), the zones to shoot a flare in; found with the triggers.</summary>
    private static List<(string Id, Component Place)> _places = new List<(string, Component)>();
    private static float _triggersAt, _askAt, _insideAt, _triggersFound;
    private static int _triggerSearches;
    private static bool _loaded;
    /// <summary>Items that start a quest not started yet when found (story chapters, author 2026-12-12); the raid map shows where one lies.</summary>
    internal static HashSet<string> Starters = new HashSet<string>();
    /// <summary>Items a running quest wants found (a step of the story, author 2026-12-12); the raid map shows where one lies.</summary>
    internal static HashSet<string> Finds = new HashSet<string>();
    /// <summary>The quest things of the running quests, found or not: not to be thrown away (author 2026-12-13).</summary>
    internal static HashSet<string> Keep = new HashSet<string>();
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
        if (world == null || !Plugin.QuestMarkersOn || !Plugin.IsInRaid() || world.MainPlayer == null || !Il2.RaidRunning(Singleton<AbstractGame>.Instance?.Status ?? GameStatus.Stopped))
        {
            if (_zones.Count > 0)
            {
                _zones = new List<Zone>();
            }

            return false;
        }

        if (!Il2.Same(world, _world))
        {
            _world = world;
            _triggers = Array.Empty<TriggerWithId>();
            _places = new List<(string, Component)>();
            _triggersAt = _askAt = 0f;
            _triggerSearches = 0;
            _loaded = false;
            _zones = new List<Zone>();
            DoneHere.Clear();
            Sight.Clear();
        }

        player = world.MainPlayer;
        return true;
    }

    internal static void QuestsChanged() => _askAt = 0f;

    /// <summary>The quest left its item at its place in this raid (the server learns it at the raid end): NEEDS leaves it out (author 2026-12-12: "quest done, it should go").</summary>
    internal static bool PlacedInRaid(string questId)
    {
        foreach (var key in DoneHere)
        {
            if (key.EndsWith("|place") && _owners.TryGetValue(key, out var owners) && owners.Any(o => o.StartsWith(questId + "|")))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The zones of the quests in progress on this map, for the raid map: the middle of each zone, its kind (visit, place, kill, ...) and the quest.</summary>
    internal static List<(Vector3 Middle, string Kind, string Quest)> MapZones()
    {
        var list = new List<(Vector3, string, string)>();
        foreach (var zone in _zones)
        {
            var colliders = zone.Colliders?.Where(c => c != null).ToList();
            if (colliders == null || colliders.Count == 0)
            {
                continue;
            }

            var bounds = colliders[0].bounds;
            foreach (var collider in colliders.Skip(1))
            {
                bounds.Encapsulate(collider.bounds);
            }

            list.Add((bounds.center, zone.Kind, zone.Quest));
        }

        return list;
    }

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
            if (_loaded && !_searching && (_triggers.Length == 0 || (_triggerSearches == 1 && Time.unscaledTime - _triggersFound > 30f)) && Plugin.Instance != null)
            {
                _searching = true;
                _triggerSearches++;
                Plugin.Instance.StartCoroutine(Search());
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
                Camera.onPostRender += Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Camera.CameraCallback>(new System.Action<Camera>(Outline));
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
            var reply = await ProServer.Ask("/pro/questzones");
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            var list = new List<(string, string, string)>();
            var owners = new Dictionary<string, List<string>>();
            foreach (var entry in reply["Zones"] as JArray ?? new JArray())
            {
                var key = (string)entry["Zone"] + "|" + (string)entry["Kind"];
                if (DoneHere.Contains(key))
                {
                    if (_owners.TryGetValue(key, out var before))
                    {
                        owners[key] = before; // kept: NEEDS asks whose place was done in this raid
                    }

                    continue;
                }

                list.Add(((string)entry["Zone"], (string)entry["Kind"], (string)entry["Quest"]));
                owners[(string)entry["Zone"] + "|" + (string)entry["Kind"]] = (entry["Owners"] as JArray ?? new JArray()).Select(o => (string)o).Where(o => !string.IsNullOrEmpty(o)).ToList();
            }

            _owners = owners;
            Starters = new HashSet<string>((reply["Starters"] as JArray ?? new JArray()).Select(t => (string)t).Where(t => !string.IsNullOrEmpty(t)));
            Finds = new HashSet<string>((reply["Finds"] as JArray ?? new JArray()).Select(t => (string)t).Where(t => !string.IsNullOrEmpty(t)));
            Keep = new HashSet<string>((reply["Keep"] as JArray ?? new JArray()).Select(t => (string)t).Where(t => !string.IsNullOrEmpty(t)));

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

    /// <summary>
    /// An objective done in the raid (a place visited, an item placed, the kills made): its zone loses the marker when the raid map or the quest tab is opened, on the map and in the world (author 2026-12-11).
    /// The server knows it only at the end of the raid, so the game's own quest state of the player is asked.
    /// </summary>
    /// <summary>Asked only when it is looked at: the raid map or the quest tab opens (author 2026-12-11: not every second).</summary>
    internal static void CheckDone()
    {
        try
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            if (player != null && Plugin.IsInRaid())
            {
                DropDone(player);
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Quest markers (done): " + e.Message);
        }
    }

    private static void DropDone(Player player)
    {
        if (_zones.Count == 0 || _owners.Count == 0)
        {
            return;
        }

        var quests = player.QuestController?.Quests;
        if (quests == null)
        {
            return;
        }

        bool Done(string owner)
        {
            try
            {
                var split = owner.IndexOf('|');
                var questId = owner.Substring(0, split);
                var conditionId = owner.Substring(split + 1);
                var quest = quests.FirstOrDefault(q => q.Id == questId);
                if (quest == null)
                {
                    return false;
                }

                if (quest.QuestStatus != EFT.Quests.EQuestStatus.Started)
                {
                    return true; // handed in, ready to hand in, failed: nothing to do there any more
                }

                var condition = quest.NecessaryConditions.FirstOrDefault(c => c.id.ToString() == conditionId);
                return condition != null && (quest.CompletedConditions.Contains(condition) || quest.IsConditionDone(condition));
            }
            catch (Exception)
            {
                return false;
            }
        }

        var gone = new List<Zone>();
        foreach (var zone in _zones)
        {
            if (_owners.TryGetValue(zone.Id + "|" + zone.Kind, out var owners) && owners.Count > 0 && owners.All(Done))
            {
                gone.Add(zone);
            }
        }

        if (gone.Count == 0)
        {
            return;
        }

        foreach (var zone in gone)
        {
            _wanted.RemoveAll(w => w.Zone == zone.Id && w.Kind == zone.Kind);
            DoneHere.Add(zone.Id + "|" + zone.Kind);
            Plugin.Log("TEST quest markers: " + zone.Id + " (" + zone.Kind + ", " + zone.Quest + ") done in the raid, marker taken off - ok.");
        }

        _zones = _zones.Except(gone).ToList();
        Changed?.Invoke();
    }

    private static bool _searching;

    /// <summary>The four searches of the scene one a frame (author 2026-12-14: all in one frame held the game for half a second, 30 s into the raid).</summary>
    private static System.Collections.IEnumerator Search()
    {
        var triggers = UnityEngine.Object.FindObjectsOfType<TriggerWithId>(true);
        yield return null;
        var places = new List<(string, Component)>();
        foreach (var exit in UnityEngine.Object.FindObjectsOfType<ExfiltrationPoint>(true))
        {
            var name = exit?.Settings?.Name;
            if (!string.IsNullOrEmpty(name))
            {
                places.Add((name, exit));
            }
        }

        yield return null;
        foreach (var transit in UnityEngine.Object.FindObjectsOfType<TransitPoint>(true))
        {
            var name = transit?.parameters?.name;
            if (!string.IsNullOrEmpty(name))
            {
                places.Add((name, transit));
            }
        }

        yield return null;
        foreach (var flare in UnityEngine.Object.FindObjectsOfType<FlareShootDetectorZone>(true))
        {
            var id = flare?.zoneID;
            if (!string.IsNullOrEmpty(id))
            {
                places.Add((id, flare));
            }
        }

        _searching = false;
        try
        {
            _triggers = triggers;
            _places = places;
            _triggersFound = Time.unscaledTime;
            Build();
        }
        catch (Exception e)
        {
            Plugin.Trace("Quest markers: " + e.Message);
        }
    }

    private static void Build()
    {
        _triggersAt = Time.unscaledTime;
        var zones = new List<Zone>();
        var all = _triggers.Where(t => t != null && !string.IsNullOrEmpty(t.Id)).Select(t => (Id: t.Id, Place: (Component)t)).Concat(_places.Where(p => p.Place != null));
        foreach (var (placeId, place) in all)
        {
            foreach (var want in _wanted.Where(w => w.Zone == placeId))
            {
                var colliders = place.GetComponentsInChildren<Collider>(true);
                if (colliders.Length > 0)
                {
                    // a zone the scene has twice (customs_medblock_leave_item, 2026-12-12: "An item with the same key"): one zone with the colliders of both
                    var same = zones.FirstOrDefault(z => z.Id == placeId && z.Kind == want.Kind);
                    if (same != null)
                    {
                        same.Colliders = same.Colliders.Concat(colliders).ToArray();
                    }
                    else
                    {
                        zones.Add(new Zone { Id = placeId, Kind = want.Kind, Quest = want.Quest, Colliders = colliders });
                    }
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

    private static Bounds Grown(Bounds bounds)
    {
        bounds.Expand(2f);
        return bounds;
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
                    Plugin.Log("TEST quest markers: " + (inside ? "entered" : "left") + " the kill zone " + zone.Id + " (" + zone.Quest + ") - ok.");
                }

                if (inside)
                {
                    // a fixed notification while the player stands in it (author 2026-12-13), for every kind of quest zone
                    var here = zone;
                    Toasts.Sticky("q:" + zone.Id + "|" + zone.Kind, "Quest zone: " + QuestOverview.Readable(zone.Quest) + "\n" + What(zone.Kind), () => here.Inside && _zones.Contains(here) && Plugin.IsInRaid());
                }
            }
        }
    }

    private static string What(string kind)
    {
        switch (kind)
        {
            case "kill": return "Kills here count for the quest";
            case "visit": return "Visit: you are there";
            case "place": return "Place the item here";
            case "flare": return "Shoot a flare here";
            case "exit": return "Leave the raid here";
            case "use": return "Use something here";
            case "destroy": return "Destroy it here";
            default: return kind;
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
            if (camera == null || !Il2.Same(camera, _camera) || _zones.Count == 0 || !Plugin.QuestMarkersOn || Cursor.visible || MapBake.InRaid) // no quest zone outlines in the bake raid (author 2026-12-14)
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
        var drawn = new List<Vector3>(); // zones of the same spot (visit and place there) are one marker in the world too (author 2026-12-13), the place triangle wins
        var items = LootMarkers.QuestItemSpots();
        foreach (var zone in _zones.OrderBy(z => z.Kind == "place" ? 0 : 1))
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

            var screen = Il2.ToScreen(camera, point);
            var key = zone.Id + "|" + zone.Kind;
            if (screen.z <= 0f || screen.x < 0f || screen.x > Screen.width || screen.y < 0f || screen.y > Screen.height || Blocked(key, from, point))
            {
                continue;
            }

            if (drawn.Any(d => Vector3.Distance(d, near) < 3f) || items.Any(i => Vector3.Distance(i, near) < 3f || zone.Colliders.Any(c => c != null && Grown(c.bounds).Contains(i))))
            {
                continue; // the same spot has a marker already (another zone there, or the quest item lying in this zone)
            }

            drawn.Add(near);
            DrawShape(screen.x, Screen.height - screen.y, size, Turquoise, zone.Kind == "place");
        }
    }
}

#if SPT5
/// <summary>A quest objective changed in the raid (a place visited, an item placed, a kill counted): the markers of the objectives now done go at once, in the world and on the raid map (author 2026-12-11: the zone cube of a done objective is hidden).</summary>
public class QuestMarkersDonePatch : SPTushonka.Reflection.Patching.ModulePatch
{
    protected override System.Reflection.MethodBase GetTargetMethod() => typeof(EFT.Quests.QuestControllerClient).GetMethod("TryNotifyConditionChanged", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null, new[] { typeof(EFT.Quests.Quest) }, null);

    [SPTushonka.Reflection.Patching.PatchPostfix]
    public static void Postfix() => QuestMarkers.CheckDone();
}
#endif
