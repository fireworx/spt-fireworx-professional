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

        if (!Plugin.DebugMenuEnabled || !Plugin.DebugMenuKey.IsDown() || !Plugin.IsInRaid())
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
            var state = info == null ? null : await DoorBinds.Load();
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
            if (state != null)
            {
                doors.Rows.AddRange(BindGroup(player, info, state, front, map).Rows);
                Plugin.Log("Debug menu: " + (doors.Rows.Count - 1) + " bind row(s): the hideout and " + state.Traders.Count + " trader(s), " + state.Doors.Count + " door(s) bound so far.");
            }
            else
            {
                doors.Rows.Add(new MessagesPanel.Row { Label = "The bindings could not be read from the server." });
                Plugin.Log("Debug menu: the bindings could not be read from the server.");
            }
        }

        groups.Add(doors);
        if (transits != null)
        {
            groups.Add(TransitEdit.Group(player, map, transits, Close));
        }

        var ghost = new MessagesPanel.Group { Key = "ghost", Name = "Player" };
        ghost.Rows.Add(new MessagesPanel.Row { Label = "Invisible to the bots and immortal while this menu is open", Note = DebugGhost.Report, Good = DebugGhost.On });
        groups.Add(ghost);

        _grace = Time.unscaledTime + 5f;
        MessagesPanel.Open("DEBUG MENU", "SECTIONS", "", groups, null, false);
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
                Note = start ? "the start point and fallback of the hideout (bind the hideout to another door to move it)" : bound ? "bound to this door" : elsewhere.Count > 0 ? "also at " + string.Join(", ", elsewhere) : "",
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
            Label = (on ? "Yes: bind " : "Yes: take off ") + name + (on ? " to the door " : " from the door ") + info.Title,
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
            harmony.Patch(AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.AddEnemy)), prefix: new HarmonyMethod(typeof(DebugGhost), nameof(RefuseAdd)));
            harmony.Patch(AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.CheckAndAddEnemy)), prefix: new HarmonyMethod(typeof(DebugGhost), nameof(RefuseCheck)));
            harmony.Patch(AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.IsEnemy)), postfix: new HarmonyMethod(typeof(DebugGhost), nameof(NotEnemy)));
            harmony.Patch(AccessTools.Method(typeof(BotsGroup), nameof(BotsGroup.IsPlayerEnemy)), postfix: new HarmonyMethod(typeof(DebugGhost), nameof(NotEnemy)));
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (patches): " + e.Message);
        }
    }

    private static bool Ghost(IPlayer person) => On && _player != null && person != null && ReferenceEquals(person, _player);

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
            var owners = list == null ? null : AccessTools.Field(typeof(BotsList), "_botOwners")?.GetValue(list) as IEnumerable<BotOwner>;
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
            var owners = list == null ? null : AccessTools.Field(typeof(BotsList), "_botOwners")?.GetValue(list) as IEnumerable<BotOwner>;
            foreach (var group in (owners ?? Enumerable.Empty<BotOwner>()).Select(b => b?.BotsGroup).Where(g => g != null).Distinct())
            {
                if (!Groups.Contains(group))
                {
                    group.AddAlly(_player);
                    group.RemoveEnemy(_player);
                    Groups.Add(group);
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
            _coeff = health.DamageCoeff;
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
            var owners = list == null ? null : AccessTools.Field(typeof(BotsList), "_botOwners")?.GetValue(list) as IEnumerable<BotOwner>;
            foreach (var group in (owners ?? Enumerable.Empty<BotOwner>()).Select(b => b?.BotsGroup).Where(g => g != null).Distinct())
            {
                group.AddAlly(player);
                group.RemoveEnemy(player);
                Groups.Add(group);
                hidden++;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (invisible): " + e.Message);
        }

        Forget();
        _report = (immortal ? "immortal" : "not immortal") + ", hidden from " + hidden + " bot group(s)";
        Plugin.Log("TEST debug ghost: on, " + _report + " - ok.");
    }

    internal static void End(bool force = false)
    {
        if (!On || (Keep && !force))
        {
            return;
        }

        On = false;
        try
        {
            _player?.ActiveHealthController?.SetDamageCoeff(_coeff);
        }
        catch (Exception e)
        {
            Plugin.LogError("Debug ghost (end, damage): " + e.Message);
        }

        foreach (var group in Groups)
        {
            try
            {
                group.Allies.Remove(_player);
            }
            catch (Exception e)
            {
                Plugin.LogError("Debug ghost (end, bots): " + e.Message);
            }
        }

        Groups.Clear();
        _player = null;
        _report = "off";
        Plugin.Log("Debug ghost: off, the damage factor is " + _coeff + " again.");
    }
}