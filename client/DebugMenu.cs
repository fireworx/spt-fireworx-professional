using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using HarmonyLib;
using UnityEngine;

namespace Professional;

/// <summary>
/// The debug menu (key F2, only with the setting Debug Menu on; author 2026-11-25, step 1 of notes/PLAN-Tuerbindung.md): the places the debug things of the add-on will meet.
/// While it is open the player is invisible to the bots and immortal (<see cref="DebugGhost"/>). First entries: what the door in front of you is (the data the binding of the
/// traders and the hideout to doors will need), and the state of the ghost mode.
/// </summary>
internal static class DebugMenu
{
    private static float _grace;

    /// <summary>True while the menu is open.</summary>
    internal static bool Active { get; private set; }

    internal static void Tick()
    {
        if (Active && !MessagesPanel.IsOpen && Time.unscaledTime > _grace)
        {
            Close();
        }

        if (DebugGhost.On && !Plugin.IsInRaid())
        {
            DebugGhost.End(); // the raid is over: nothing of the ghost mode stays
        }

        if (!Plugin.DebugMenuEnabled || !Il2.Down(Plugin.DebugMenuKey) || !Plugin.IsInRaid())
        {
            return;
        }

        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null)
        {
            return;
        }

        if (MessagesPanel.IsOpen)
        {
            if (Active)
            {
                Close();
            }

            return;
        }

        if (Cursor.lockState == CursorLockMode.Locked)
        {
            Open(player);
        }
    }

    internal static void Close()
    {
        if (MessagesPanel.IsOpen)
        {
            MessagesPanel.Close();
        }

        Active = false;
        DebugGhost.End();
    }

    /// <summary>What is in front of you as a door for the binding: its key (place in the scene, or wio: and the id), name, middle and the description for the log.</summary>
    private sealed class DoorInfo
    {
        public string Key, Title, Line;
        public Vector3 Middle;
        public bool Operatable = true;

        /// <summary>Can hold the hideout or traders: a door that does not open (scenery, or an interactive door that is not operatable and cannot be breached).</summary>
        public bool Candidate;
        public string Why = "";
    }

    private static DoorInfo Describe(List<RaycastHit> hits, WorldInteractiveObject wio)
    {
        if (wio != null)
        {
            var data = DoorData(wio);
            var key = "wio:" + (string.IsNullOrEmpty(wio.Id) ? PathOf(wio.transform) : wio.Id);
            var breachable = wio is Door real && real.CanBeBreached;
            return new DoorInfo
            {
                Key = key, Title = data.Title, Line = data.Line, Middle = wio.transform.position, Operatable = wio.Operatable,
                Candidate = !wio.Operatable && !breachable,
                Why = wio.Operatable ? "it can be opened" : breachable ? "it can be breached" : "",
            };
        }

        foreach (var hit in hits.OrderBy(h => h.distance))
        {
            var door = DoorObject(hit.collider.transform);
            if (door != null)
            {
                var renderers = door.GetComponentsInChildren<Renderer>();
                var bounds = renderers.Length > 0 ? renderers.Skip(1).Aggregate(renderers[0].bounds, (b, r) => { b.Encapsulate(r.bounds); return b; }) : new Bounds(door.position, Vector3.zero);
                return new DoorInfo { Key = PathOf(door), Title = door.name, Line = HitData(hit).Line, Middle = bounds.center, Candidate = true };
            }
        }

        return null;
    }

    /// <summary>The door (or gate) in front of the player within the distance as the binding sees it: key, title, middle and whether it can hold the hideout; null when there is none.</summary>
    internal static (string Key, string Title, Vector3 Middle, bool Candidate, string Why)? DoorInFront(float maxDistance)
    {
        var hits = Looked().Where(h => h.distance <= maxDistance).ToList();
        var wio = hits.Select(h => h.collider.GetComponentInParent<WorldInteractiveObject>()).FirstOrDefault(d => d != null);
        var info = Describe(hits, wio);
        return info == null ? ((string, string, Vector3, bool, string)?)null : (info.Key, info.Title, info.Middle, info.Candidate, info.Why);
    }

    /// <summary>The key of the door (or gate) in front of the player within the distance, as the binding stores it; null when there is none.</summary>
    internal static string DoorKeyInFront(float maxDistance)
    {
        var hits = Looked().Where(h => h.distance <= maxDistance).ToList();
        var wio = hits.Select(h => h.collider.GetComponentInParent<WorldInteractiveObject>()).FirstOrDefault(d => d != null);
        return Describe(hits, wio)?.Key;
    }

    private static async void Open(Player player)
    {
        try
        {
            var hits = Looked();
            var wio = hits.Select(h => h.collider.GetComponentInParent<WorldInteractiveObject>()).FirstOrDefault(d => d != null);
            var info = Describe(hits, wio);
            var front = player.Position;
            var map = FastTravel.CurrentMap();
            DebugGhost.Begin(player);
            Active = true;
            _grace = Time.unscaledTime + 10f;
            var state = await DoorBinds.Load(); // the points are set where the player stands, a door is not needed any more (author 2026-12-12)
            var transits = await TransitEdit.Load();
            if (!Active)
            {
                return; // closed in the meantime
            }

            Show(player, info, state, front, map, hits, transits);
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug menu: " + e);
            DebugGhost.End();
            Active = false;
        }
    }

    private static void Show(Player player, DoorInfo info, DoorBinds.State state, Vector3 front, string map, List<RaycastHit> hits, List<TransitEdit.Transit> transits)
    {
        // the door and what can be bound to it come first and in one list (the first tab of the window); the state of the ghost mode is the second tab
        var groups = new List<MessagesPanel.Group>();
        // the hideout and the traders are set where the player stands, a zone of 2 x 2 m like a transit (author 2026-12-12: they were bound to doors)
        if (state != null)
        {
            groups.Add(SpotGroup(player, state, map));
            groups.Add(PointsGroup(player, state, map));
        }
        else
        {
            var failed = new MessagesPanel.Group { Key = "bind", Name = "Hideout and traders" };
            failed.Rows.Add(new MessagesPanel.Row { Label = "The bindings could not be read from the server." });
            groups.Add(failed);
        }

        var doors = new MessagesPanel.Group { Key = "doors", Name = info == null ? "No door in front of you" : "Door: " + info.Title };
        if (info == null)
        {
            doors.Rows.Add(new MessagesPanel.Row { Label = "No door in front of you (a door, a gate or a hatch within 6 m).", Note = hits.Count == 0 ? "the view hits nothing" : "the view hits: " + HitData(hits[0]).Line });
            foreach (var hit in hits.Take(3))
            {
                Plugin.Log("Debug menu: no door; hit " + HitData(hit).Title + " - " + HitData(hit).Line);
            }
        }
        else
        {
            doors.Rows.Add(new MessagesPanel.Row { Label = info.Title, Note = info.Line, Good = !info.Operatable });
            Plugin.Log("Debug menu: door " + info.Key + " - " + info.Line);
        }

        groups.Add(doors);
        // the V-Ex points are with the transits (author 2026-12-13)
        var vex = VexGroup(player, map);
        if (transits != null)
        {
            var transitGroup = TransitEdit.Group(player, map, transits, Close);
            transitGroup.Name = "Transits and V-Ex points on " + FastTravel.MapName(map);
            transitGroup.Rows.Add(new MessagesPanel.Row { Label = vex.Name.ToUpperInvariant(), Good = true, NoBulk = true });
            transitGroup.Rows.AddRange(vex.Rows);
            groups.Add(transitGroup);
        }
        else
        {
            groups.Add(vex);
        }

        var ghost = new MessagesPanel.Group { Key = "ghost", Name = "Player" };
        ghost.Rows.Add(new MessagesPanel.Row { Label = "Invisible to the bots and immortal while this menu is open", Note = DebugGhost.Report, Good = DebugGhost.On });
        groups.Add(ghost);

        _grace = Time.unscaledTime + 5f;
        MessagesPanel.Open("DEBUG MENU", "SECTIONS", "", groups, null, false);
    }
    /// <summary>
    /// The hideout and the traders at the point where the player stands (author 2026-12-12): the point he stands in (its 2 x 2 m zone) gets more of them, else a new point is made here.
    /// </summary>
    private static MessagesPanel.Group SpotGroup(Player player, DoorBinds.State state, string map)
    {
        var at = player.Position;
        var here = state.Doors.FirstOrDefault(d => d.Map == map && DoorBinds.Inside(d, at));
        DoorInfo info;
        Vector3 front;
        if (here != null)
        {
            info = new DoorInfo { Key = here.Key, Title = here.Title, Middle = here.Middle, Candidate = true };
            front = here.Front;
        }
        else
        {
            var spot = DoorBinds.NewSpot(player);
            info = new DoorInfo { Key = spot.Key, Title = spot.Title, Middle = spot.Middle, Candidate = true };
            front = spot.Front;
        }

        var group = BindGroup(player, info, state, front, map);
        group.Name = here != null ? "Hideout and traders at " + here.Title + " (you stand in it)" : "Hideout and traders: new point where you stand (zone 2 x 2 m)";
        Plugin.Log("Debug menu: " + group.Rows.Count + " bind row(s) for " + (here != null ? "the point " + here.Title : "a new point") + ", " + state.Doors.Count + " point(s)/door(s) bound so far.");
        return group;
    }

    private static string _deletePoint;
    private static float _deletePointAt;

    /// <summary>Every point and door of this map with the hideout or traders, nearest first, each can be deleted (press twice) (author 2026-12-12).</summary>
    private static MessagesPanel.Group PointsGroup(Player player, DoorBinds.State state, string map)
    {
        var group = new MessagesPanel.Group { Key = "points", Name = "Hideout and trader points on " + FastTravel.MapName(map) };
        var points = state.Doors.Where(d => d.Map == map && d.Entries.Count > 0).OrderBy(d => Vector3.Distance(d.Spot, player.Position)).ToList();
        if (points.Count == 0)
        {
            group.Rows.Add(new MessagesPanel.Row { Label = "None on this map." });
        }

        foreach (var point in points)
        {
            var p = point;
            var onlyStart = p.Default && p.Entries.All(e => e == DoorBinds.Hideout);
            var label = string.Join(", ", p.Entries.Select(state.NameOf));
            var row = new MessagesPanel.Row
            {
                Label = label,
                Note = (p.IsSpot ? p.Title : "door " + p.Title) + ", " + Vector3.Distance(p.Spot, player.Position).ToString("0") + " m away" + (p.Default ? ", the start point of the hideout" : ""),
                Verb = onlyStart ? "" : "DELETE",
                NoBulk = true,
            };
            row.Act = async () =>
            {
                MessagesPanel.KeepAsIs(); // only this line changes (author 2026-12-13)
                if (!(_deletePoint == p.Map + "|" + p.Key && Time.unscaledTime - _deletePointAt < 10f))
                {
                    _deletePoint = p.Map + "|" + p.Key;
                    _deletePointAt = Time.unscaledTime;
                    MessagesPanel.SetLabel(row, label + "   (press again to delete)");
                    NotificationGate.Warn("Press DELETE again within 10 seconds to delete " + label + " at " + p.Title + ".");
                    return false;
                }

                _deletePoint = null;
                if (await DeletePoint(p, state))
                {
                    MessagesPanel.DropRow(row);
                }
                else
                {
                    MessagesPanel.SetLabel(row, label);
                }

                return false;
            };
            group.Rows.Add(row);
        }

        return group;
    }

    private static string _deleteVex;
    private static float _deleteVexAt;

    /// <summary>The V-Ex points of this map (author 2026-12-13): set one where you stand, delete one (press twice), bring a deleted exit point back.</summary>
    private static MessagesPanel.Group VexGroup(Player player, string map)
    {
        var group = new MessagesPanel.Group { Key = "vex", Name = "V-Ex points on " + FastTravel.MapName(map) + (VexPoints.Admin ? "" : " (only an admin may change them)") };
        if (map == "terminal")
        {
            group.Rows.Add(new MessagesPanel.Row { Label = "Terminal has no V-Ex points." });
            return group;
        }

        var at = player.Position;
        group.Rows.Add(new MessagesPanel.Row
        {
            Label = "New V-Ex point where you stand (zone 2 x 2 m)",
            Note = "Point " + at.x.ToString("0") + " / " + at.z.ToString("0"),
            Verb = "SET",
            NoBulk = true,
            Act = async () =>
            {
                var key = "hand:" + Guid.NewGuid().ToString("N").Substring(0, 8);
                if (await VexPoints.Change("add", key, "Point " + at.x.ToString("0") + " / " + at.z.ToString("0"), at))
                {
                    NotificationGate.Message("V-Ex point set where you stand.");
                }

                Close();
                return false;
            },
        });

        foreach (var point in VexPoints.Points.OrderBy(p => Vector3.Distance(p.At, at)))
        {
            var p = point;
            var row = new MessagesPanel.Row
            {
                Label = p.Title,
                Note = (p.ByHand ? "set by hand" : "at the vehicle exit") + ", " + Vector3.Distance(p.At, at).ToString("0") + " m away" + (Discovery.KnowsVex(map, p.Key) ? ", discovered" : ", not discovered"),
                Verb = "DELETE",
                NoBulk = true,
            };
            row.Act = async () =>
            {
                // only this line changes (author 2026-12-13: a delete drew the whole menu anew)
                MessagesPanel.KeepAsIs();
                if (!(_deleteVex == p.Key && Time.unscaledTime - _deleteVexAt < 10f))
                {
                    _deleteVex = p.Key;
                    _deleteVexAt = Time.unscaledTime;
                    MessagesPanel.SetLabel(row, p.Title + "   (press again to delete)");
                    NotificationGate.Warn("Press DELETE again within 10 seconds to delete the V-Ex point " + p.Title + ".");
                    return false;
                }

                _deleteVex = null;
                if (await VexPoints.Change(p.ByHand ? "delete" : "off", p.Key, p.Title, p.At))
                {
                    NotificationGate.Message("V-Ex point deleted: " + p.Title);
                    MessagesPanel.DropRow(row);
                }
                else
                {
                    MessagesPanel.SetLabel(row, p.Title);
                }

                return false;
            };
            group.Rows.Add(row);
        }

        foreach (var point in VexPoints.Deleted)
        {
            var p = point;
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = p.Title + " (deleted)",
                Note = "at the vehicle exit, " + Vector3.Distance(p.At, at).ToString("0") + " m away",
                Verb = "RESTORE",
                NoBulk = true,
                Act = async () =>
                {
                    if (await VexPoints.Change("on", p.Key, p.Title, p.At))
                    {
                        NotificationGate.Message("V-Ex point back: " + p.Title);
                    }

                    Close();
                    return false;
                },
            });
        }

        return group;
    }

    private static async Task<bool> DeletePoint(DoorBinds.Bound point, DoorBinds.State state)
    {
        var after = await DoorBinds.Delete(point);
        if (after != null)
        {
            NotificationGate.Message("Deleted: " + string.Join(", ", point.Entries.Select(state.NameOf)) + " at " + point.Title);
        }

        DoorInteraction.Reload();
        ProMarkers.RaiseChanged();
        return after != null;
    }

    /// <summary>The hideout and every trader (mods add some): bound to this door or not; one of them is chosen and confirmed.</summary>
    private static MessagesPanel.Group BindGroup(Player player, DoorInfo info, DoorBinds.State state, Vector3 front, string map)
    {
        var group = new MessagesPanel.Group { Key = "bind", Name = "Hideout and traders at this door" };
        var here = state.Doors.FirstOrDefault(d => d.Map == map && d.Key == info.Key);
        var entries = new List<string> { DoorBinds.Hideout };
        entries.AddRange(state.Traders.Select(t => t.Id));
        foreach (var entry in entries)
        {
            var id = entry;
            var bound = here != null && here.Entries.Contains(id);
            var elsewhere = state.Doors.Where(d => d.Entries.Contains(id) && !(d.Map == map && d.Key == info.Key)).Select(d => FastTravel.MapName(d.Map) + ": " + d.Title).ToList();
            var start = bound && id == DoorBinds.Hideout && here != null && here.Default;
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = state.NameOf(id),
                Note = start ? "the start point and fallback of the hideout (bind the hideout to another door to move it)" : bound ? "bound here" : elsewhere.Count > 0 ? "also at " + string.Join(", ", elsewhere) : "",
                Good = bound,
                Verb = start ? "" : bound ? "UNBIND" : "BIND",
                NoBulk = true,
                Act = () =>
                {
                    Confirm(player, info, state, front, map, id, !bound);
                    return Task.FromResult(false);
                },
            });
        }

        return group;
    }

    private static async void Confirm(Player player, DoorInfo info, DoorBinds.State state, Vector3 front, string map, string entry, bool on)
    {
        await Task.Yield();
        var name = state.NameOf(entry);
        var group = new MessagesPanel.Group { Key = "confirm", Name = (on ? "Bind " : "Take off ") + name + (on ? " to " : " from ") + info.Title + "?" };
        group.Rows.Add(new MessagesPanel.Row
        {
            Label = (on ? "Yes: bind " : "Yes: take off ") + name + (on ? " at " : " from ") + info.Title,
            Verb = "CONFIRM",
            NoBulk = true,
            Act = () =>
            {
                Apply(info, front, map, entry, on);
                return Task.FromResult(false);
            },
        });
        group.Rows.Add(new MessagesPanel.Row
        {
            Label = "No: back to the debug menu",
            Verb = "BACK",
            NoBulk = true,
            Act = () =>
            {
                Reopen(player);
                return Task.FromResult(false);
            },
        });
        MessagesPanel.Close();
        _grace = Time.unscaledTime + 5f;
        MessagesPanel.Open("DEBUG MENU", "CONFIRM", "", new List<MessagesPanel.Group> { group }, null, false);
    }

    private static async void Reopen(Player player)
    {
        await Task.Yield();
        Close();
        Open(player);
    }

    private static async void Apply(DoorInfo info, Vector3 front, string map, string entry, bool on)
    {
        var state = await DoorBinds.Set(map, info.Key, info.Title, info.Middle, front, entry, on);
        if (state != null)
        {
            NotificationGate.Message((on ? "Bound: " : "Taken off: ") + state.NameOf(entry) + (on ? " at " : " from ") + info.Title);
        }

        DoorInteraction.Reload(); // the doors are read again
        Close(); // the debug menu is left, the ghost mode ends
    }
    /// <summary>What the camera points at, nearest first, within 6 metres (the body of the player itself is left out).</summary>
    private static List<RaycastHit> Looked()
    {
        var camera = Camera.main;
        if (camera == null)
        {
            return new List<RaycastHit>();
        }

        var ray = new Ray(camera.transform.position, camera.transform.forward);
        return Physics.RaycastAll(ray, 6f, ~0, QueryTriggerInteraction.Ignore).Where(h => h.distance > 0.3f && h.collider != null && !h.collider.isTrigger && LayerMask.LayerToName(h.collider.gameObject.layer) != "LevelBorder").OrderBy(h => h.distance).ToList();
    }

    private static string PathOf(Transform transform)
    {
        var names = new List<string>();
        for (var current = transform; current != null && names.Count < 8; current = current.parent)
        {
            names.Add(current.name);
        }

        names.Reverse();
        return string.Join("/", names);
    }

    /// <summary>The door object of the scene a collider belongs to: the ancestor that sits directly under a node called DOORS (the scenery doors of the maps), or null.</summary>
    private static Transform DoorObject(Transform from)
    {
        for (var current = from; current != null; current = current.parent)
        {
            if (current.parent != null && string.Equals(current.parent.name, "DOORS", StringComparison.OrdinalIgnoreCase))
            {
                return current;
            }
        }

        // gates and doors that are props (a gate frame has colliders below a node called gate_metall2, found 2026-11-25 at Skier's depot): the nearest ancestor named like a door or a gate
        for (var current = from; current != null; current = current.parent)
        {
            var name = current.name.ToLowerInvariant();
            if (name.Contains("door") || name.Contains("gate") || name.Contains("hatch"))
            {
                return current;
            }
        }

        return null;
    }

    private static (string Title, string Line) HitData(RaycastHit hit)
    {
        var collider = hit.collider;
        var door = DoorObject(collider.transform);
        if (door != null)
        {
            // the scenery door itself: its place in the scene (the key of a binding), its middle, how it faces, how big it is
            var renderers = door.GetComponentsInChildren<Renderer>();
            var bounds = renderers.Length > 0 ? renderers.Skip(1).Aggregate(renderers[0].bounds, (b, r) => { b.Encapsulate(r.bounds); return b; }) : new Bounds(door.position, Vector3.zero);
            return (door.name, "DOOR OBJECT " + PathOf(door) + ", middle " + bounds.center + ", size " + bounds.size + ", facing " + door.forward + ", " + hit.distance.ToString("0.0") + " m, hit " + collider.name + " (layer " + LayerMask.LayerToName(collider.gameObject.layer) + ")");
        }

        var line = PathOf(collider.transform) + ", layer " + LayerMask.LayerToName(collider.gameObject.layer) + ", " + hit.distance.ToString("0.0") + " m, at " + hit.point + ", " + collider.GetType().Name;
        return (collider.name, line);
    }
    private static (string Title, string Line) DoorData(WorldInteractiveObject door)
    {
        var key = string.IsNullOrEmpty(door.KeyId) ? "no key" : "key " + door.KeyId;
        // a door that can be breached (kicked in) is no candidate; one that can never be breached is (author 2026-11-25)
        var breach = door is Door real ? ", breach " + (real.CanBeBreached ? "possible" : "NEVER") + (real.CanInteractWithBreach ? "" : " (no interaction with breach)") + (real.IsBroken ? ", broken" : "") : "";
        var line = door.GetType().Name + ", state " + door.DoorState + ", " + (door.Operatable ? "operatable" : "NOT operatable") + ", " + key + breach + ", at " + door.transform.position;
        return (string.IsNullOrEmpty(door.Id) ? door.name : door.Id, line);
    }
}

/// <summary>
/// Invisible and immortal for as long as the debug menu (later the trader and hideout menus at a door) is open: the damage factor of the health controller is 0, and the player
/// counts as an ally of every group of bots (the bots then neither see an enemy in him nor shoot). Everything is put back when the mode ends, also when the raid ends.
/// </summary>
internal static class DebugGhost
{
    private static Player _player;
    private static float _coeff = 1f;
    private static readonly List<BotsGroup> Groups = new List<BotsGroup>();
    private static string _report = "off";

    internal static bool On { get; private set; }

    /// <summary>The god mode of the key (F1) keeps the ghost mode on when the debug menu closes.</summary>
    internal static bool Keep;

    internal static string Report => _report;

    // ------------------------------------------------------------ made safer (author 2026-11-28): no group can add the player as an enemy, bots forget him, groups of later spawns are told every 3 seconds
    private static bool _patched;
    private static float _nextTick;

    private static void Install()
    {
        if (_patched)
        {
            return;
        }

        _patched = true;
        try
        {
            var harmony = new Harmony("pro.debug.ghost");
#if !SPT5 // SPT 5.0: the enemy list of the bot groups was reworked, ghost mode comes back after the port
            harmony.Patch(AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.AddEnemy)), prefix: new HarmonyMethod(typeof(DebugGhost), nameof(RefuseAdd)));
#endif
#if !SPT5 // SPT 5.0: the enemy list of the bot groups was reworked, ghost mode comes back after the port
            harmony.Patch(AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.CheckAndAddEnemy)), prefix: new HarmonyMethod(typeof(DebugGhost), nameof(RefuseCheck)));
#endif
            harmony.Patch(AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.IsEnemy)), postfix: new HarmonyMethod(typeof(DebugGhost), nameof(NotEnemy)));
#if SPT5
            // 5.0 (author 2026-12-13: the safe zones did not hide the player): a group decides how it stands to a player in the hostility service; the ghost is neutral there, and no group
            // takes him as an enemy
            harmony.Patch(AccessTools.Method(typeof(BotHostilityService), nameof(BotHostilityService.EvaluateHostility), new[] { typeof(BotGroupInnerHostilityData), typeof(PlayerHostilityData) }), postfix: new HarmonyMethod(typeof(DebugGhost), nameof(Neutral)));
            harmony.Patch(AccessTools.Method(typeof(BotGroupHostility), nameof(BotGroupHostility.AddEnemyAction)), prefix: new HarmonyMethod(typeof(DebugGhost), nameof(NoEnemy)));
            Plugin.Log("Debug ghost: 5.0 hostility hooks in place.");
#endif
#if !SPT5 // SPT 5.0: the enemy list of the bot groups was reworked, ghost mode comes back after the port
            harmony.Patch(AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.IsPlayerEnemy)), postfix: new HarmonyMethod(typeof(DebugGhost), nameof(NotEnemy)));
#endif
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (patches): " + e.Message);
        }
    }

    private static bool Ghost(IPlayer person) => On && _player != null && person != null && Il2.Same(person, _player);

    private static bool RefuseAdd(IPlayer person, ref bool __result)
    {
        if (Ghost(person))
        {
            __result = false;
            return false;
        }

        return true;
    }

    private static bool RefuseCheck(IPlayer player, ref bool __result)
    {
        if (Ghost(player))
        {
            __result = false;
            return false;
        }

        return true;
    }

#if SPT5
    private static int _neutralTold;

    private static void Neutral(PlayerHostilityData __1, ref HostilityEvaluationResult __result)
    {
        try
        {
            if (__1 != null && Ghost(__1.Player))
            {
                __result = new HostilityEvaluationResult(BotHostilityStatus.Neutral, "PRO safe zone");
                if (_neutralTold++ < 3)
                {
                    Plugin.Log("TEST debug ghost: a bot group looked at the player and found him neutral - ok.");
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Debug ghost (neutral): " + e.Message);
        }
    }

    private static bool NoEnemy(IPlayer player) => !Ghost(player);

    /// <summary>Every group decides again how it stands to the player (with the ghost on: neutral; off: as the game says).</summary>
    private static int Reconsider()
    {
        var groups = 0;
        try
        {
            var all = Singleton<IBotGame>.Instance?.BotsController?.Bots;
            var done = new List<BotsGroup>();
            foreach (var owner in (all == null ? null : Il2.BotOwnersOf(all)) ?? Enumerable.Empty<BotOwner>())
            {
                var group = owner?.BotsGroup;
                if (group == null || done.Any(g => Il2.Same(g, group)))
                {
                    continue;
                }

                done.Add(group);
                try
                {
                    group.BotGroupHostility?.UpdateHostilityStatusForAllPlayers();
                    groups++;
                }
                catch (Exception e)
                {
                    Plugin.Trace("Debug ghost (reconsider, a group): " + e.Message);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Debug ghost (reconsider): " + e.Message);
        }

        return groups;
    }
#endif

    private static void NotEnemy(IPlayer player, ref bool __result)
    {
        if (Ghost(player))
        {
            __result = false;
        }
    }

    /// <summary>Every 3 seconds while the mode is on: the groups of new bots are told, and the bots forget the player.</summary>
    internal static void Tick()
    {
        if (!On || _player == null || Time.unscaledTime < _nextTick)
        {
            return;
        }

        _nextTick = Time.unscaledTime + 3f;
        Refresh();
        Forget();
    }

    private static void Forget()
    {
        try
        {
            var list = Singleton<IBotGame>.Instance?.BotsController?.Bots;
            var owners = list == null ? null : Il2.BotOwnersOf(list);
            foreach (var owner in owners ?? Enumerable.Empty<BotOwner>())
            {
                owner?.Memory?.DeleteInfoAboutEnemy(_player);
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Debug ghost (forget): " + e.Message);
        }
    }

    /// <summary>Bots made after the mode began are told as well (the groups are looked at again).</summary>
    internal static void Refresh()
    {
        if (!On || _player == null)
        {
            return;
        }

        try
        {
            var game = Singleton<IBotGame>.Instance;
            var list = game?.BotsController?.Bots;
            var owners = list == null ? null : Il2.BotOwnersOf(list);
            foreach (var group in (owners ?? Enumerable.Empty<BotOwner>()).Select(b => b?.BotsGroup).Where(g => g != null).Distinct())
            {
                if (!Groups.Contains(group))
                {
#if !SPT5 // SPT 5.0: the enemy list of the bot groups was reworked, ghost mode comes back after the port
                    group.AddAlly(_player);
#endif
#if !SPT5 // SPT 5.0: the enemy list of the bot groups was reworked, ghost mode comes back after the port
                    group.RemoveEnemy(_player);
#endif
                    Groups.Add(group);
#if SPT5
                    try
                    {
                        group.BotGroupHostility?.UpdateHostilityStatusForAllPlayers(); // a new group: neutral to the ghost at once
                    }
                    catch (Exception e)
                    {
                        Plugin.Trace("Debug ghost (refresh, a group): " + e.Message);
                    }
#endif
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Debug ghost (refresh): " + e.Message);
        }
    }

    internal static void Begin(Player player)
    {
        if (On || player == null)
        {
            return;
        }

        On = true;
        _player = player;
        Install();
        var immortal = false;
        try
        {
            var health = player.ActiveHealthController;
            _coeff = health.DamageCoeff > 0f ? health.DamageCoeff : 1f; // begun while another mode had it at 0 (author 2026-12-13: Shift + F1 in the hideout, then the zone left): never keep 0 for later
            health.SetDamageCoeff(0f);
            immortal = true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (immortal): " + e.Message);
        }

        var hidden = 0;
        try
        {
            var game = Singleton<IBotGame>.Instance;
            var list = game?.BotsController?.Bots;
            var owners = list == null ? null : Il2.BotOwnersOf(list);
            foreach (var group in (owners ?? Enumerable.Empty<BotOwner>()).Select(b => b?.BotsGroup).Where(g => g != null).Distinct())
            {
#if !SPT5 // SPT 5.0: the enemy list of the bot groups was reworked, ghost mode comes back after the port
                group.AddAlly(player);
#endif
#if !SPT5 // SPT 5.0: the enemy list of the bot groups was reworked, ghost mode comes back after the port
                group.RemoveEnemy(player);
#endif
                Groups.Add(group);
                hidden++;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (invisible): " + e.Message);
        }

        Forget();
#if SPT5
        hidden = Reconsider();
#endif
        _report = (immortal ? "immortal" : "not immortal") + ", hidden from " + hidden + " bot group(s)";
        Plugin.Log("TEST debug ghost: on, " + _report + " - ok.");
    }

#if SPT5
    /// <summary>5.0: the bots learn about the player again when the mode ends. Forget() takes him out of every bot's memory, and the group, which still has him
    /// as an enemy, never puts him back (author 2026-12-10: no bot attacked any more, a scav at 2 m did not know the player - every raid starts in a zone).</summary>
    private static void Remember()
    {
        // first the game's own way (2026-12-11: after leaving the zone the bots still did not know the player, a BEAR at 5 m had no info about him): each group forgets the player
        // and decides again how it stands to him; a new enemy is handed to every member by the group itself
        var groups = 0;
        try
        {
            var all = Singleton<IBotGame>.Instance?.BotsController?.Bots;
            var bots = all == null ? null : Il2.BotOwnersOf(all);
            var done = new List<BotsGroup>();
            foreach (var owner in bots ?? Enumerable.Empty<BotOwner>())
            {
                var group = owner?.BotsGroup;
                if (group == null || done.Any(g => Il2.Same(g, group)))
                {
                    continue;
                }

                done.Add(group);
                try
                {
                    // one group the game cannot handle (author 2026-12-12: a NullReferenceException inside RemoveInfo stopped all the others) does not stop the rest
                    group.RemoveInfo(_player);
                    group.BotGroupHostility?.UpdateHostilityStatusForAllPlayers();
                    groups++;
                }
                catch (Exception e)
                {
                    Plugin.Trace("Debug ghost (remember, a group): " + e.Message);
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (remember, groups): " + e.Message);
        }

        Plugin.Log("TEST debug ghost: " + groups + " bot group(s) looked at the player again.");
        var back = 0;
        var nulls = 0;
        var set = 0;
        try
        {
            var list = Singleton<IBotGame>.Instance?.BotsController?.Bots;
            var owners = list == null ? null : Il2.BotOwnersOf(list);
            foreach (var owner in owners ?? Enumerable.Empty<BotOwner>())
            {
              try
              {
                var group = owner?.BotsGroup;
                var enemies = owner?.EnemiesController;
                if (group?.Enemies == null || enemies?.EnemyInfos == null || enemies.EnemyInfos.ContainsKey(_player))
                {
                    continue;
                }

                if (group.Enemies.TryGetValue(_player, out var info) && info != null)
                {
                    var made = enemies.AddNew(group, _player, info);
                    if (made == null)
                    {
                        nulls++;
                    }
                    else if (!enemies.EnemyInfos.ContainsKey(_player))
                    {
                        enemies.SetInfo(_player, made); // AddNew gave an info but did not keep it: put it in by hand
                        set++;
                    }

                    back++;
                }
              }
              catch (Exception e)
              {
                  Plugin.Trace("Debug ghost (remember, a bot): " + e.Message); // one bot in a broken state does not stop the others (author 2026-12-12)
              }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (remember): " + e.Message);
        }

        var know = 0;
        var byScan = 0;
        var total = 0;
        try
        {
            var all = Singleton<IBotGame>.Instance?.BotsController?.Bots;
            foreach (var owner in (all == null ? null : Il2.BotOwnersOf(all)) ?? Enumerable.Empty<BotOwner>())
            {
                total++;
                var infos = owner?.EnemiesController?.EnemyInfos;
                if (infos == null)
                {
                    continue;
                }

                if (infos.ContainsKey(_player))
                {
                    know++;
                }

                // the lookup by key could fail between the interop wrappers: the keys are compared by the game object as well
                foreach (var key in infos.Keys)
                {
                    if (Il2.Same(key, _player))
                    {
                        byScan++;
                        break;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (remember, count): " + e.Message);
        }

        Plugin.Log("TEST debug ghost: " + back + " bot(s) told again (AddNew gave nothing " + nulls + ", put in by hand " + set + "), " + know + " of " + total + " bot(s) know the player now (by scan " + byScan + ") - " + (know == total ? "ok." : "check."));
    }
#endif

    internal static void End(bool force = false)
    {
        if (!On || (Keep && !force))
        {
            return;
        }

        On = false;
        try
        {
            _player?.ActiveHealthController?.SetDamageCoeff(DebugCheat.On && DebugCheat.Visible ? 0f : _coeff); // the visible god mode stays immortal
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (end, damage): " + e.Message);
        }

        foreach (var group in Groups)
        {
            try
            {
#if !SPT5 // SPT 5.0: the enemy list of the bot groups was reworked, ghost mode comes back after the port
                group.Allies.Remove(_player);
#endif
            }
            catch (Exception e)
            {
                Plugin.LogError("Debug ghost (end, bots): " + e.Message);
            }
        }

#if SPT5
        Remember();
#endif
        Groups.Clear();
        _player = null;
        _report = "off";
        Plugin.Log("Debug ghost: off, the damage factor is " + _coeff + " again.");
    }
}