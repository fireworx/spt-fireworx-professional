using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The key ring: keys kept with the profile (up to three of each) that open doors like carried keys. The server keeps the list; here the
/// entries are turned into key items when a door looks for a key (the game's own "which key do I carry" lookup gets a second chance), the
/// unlock action of such a door unlocks it directly, and the uses used up are reported back. A key that is used up leaves the ring. Filled and emptied from the zone menu, keys come from the stash or from
/// what is carried and go back to the stash.
/// </summary>
public static class Keyring
{
    /// <summary>The key part of an item: a key has it, a keycard (Labs and others) keeps it inside its card part (author 2026-11-28: the Labs cards were forgotten).</summary>
    private static readonly Dictionary<string, string> KeyMapCodes = new Dictionary<string, string>();
    private static bool _mapCodesAsked;

    private static string CodeOfMap(string id, string name)
    {
        switch (id)
        {
            case "customs": return "CUS";
            case "factory": return "FAC";
            case "groundzero": return "GZ";
            case "interchange": return "INT";
            case "lab": return "LAB";
            case "labyrinth": return "LBY";
            case "lighthouse": return "LH";
            case "reserve": return "RES";
            case "shoreline": return "SHO";
            case "streets": return "STR";
            case "woods": return "WDS";
            default: return string.IsNullOrEmpty(name) ? "?" : name.Substring(0, Math.Min(3, name.Length)).ToUpperInvariant();
        }
    }

    /// <summary>The short form of the map(s) a key belongs to (CUS, SHO ...), for the label on the key; null while the list is not read yet or when the key is on no map (author 2026-12-03).</summary>
    internal static string MapCodeOf(string tpl)
    {
        if (!_mapCodesAsked)
        {
            _mapCodesAsked = true;
            _ = LoadMapCodes();
        }

        return KeyMapCodes.TryGetValue(tpl, out var code) ? code : null;
    }

    /// <summary>A door was seen: the map of its key is known now, the labels are read again.</summary>
    internal static void MapCodesChanged()
    {
        if (_mapCodesAsked)
        {
            _ = LoadMapCodes();
        }
    }

    private static async Task LoadMapCodes()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/keys", OwnedBody());
            foreach (var map in reply["Maps"] as JArray ?? new JArray())
            {
                if ((string)map["Id"] == "unknown")
                {
                    continue; // no door of it seen yet: no map on the key (author 2026-12-14)
                }

                var code = CodeOfMap((string)map["Id"], (string)map["Name"]);
                foreach (var key in map["Keys"] as JArray ?? new JArray())
                {
                    var tpl = (string)key["Tpl"];
                    if (string.IsNullOrEmpty(tpl))
                    {
                        continue;
                    }

                    KeyMapCodes[tpl] = KeyMapCodes.TryGetValue(tpl, out var have) && !have.Split('/').Contains(code) ? (have.Split('/').Length < 2 ? have + "/" + code : have) : code;
                }
            }

            VStash.TilesFollow(i => KeyMapCodes.ContainsKey(i.TemplateId.ToString())); // only the keys get their label
        }
        catch (Exception e)
        {
            _mapCodesAsked = false;
            Plugin.Trace("Key map codes: " + e.Message);
        }
    }

    internal static KeyComponent KeyOf(EFT.InventoryLogic.Item item) => item == null ? null : item.Comp<KeyComponent>() ?? item.Comp<KeycardComponent>()?.Key;

    private sealed class Slot
    {
        public string Tpl;
        public int Used;
        public int Max;
        public string Map;
        public Item Item;
        public KeyComponent Component;
    }

    private static readonly List<Slot> Ring = new();
    private static GameWorld _world;
    private static int _places = 3;

    public static bool Any() => Ring.Count > 0;

    /// <summary>Copies of a key in the ring that still have uses left.</summary>
    public static int Count(string tpl) => Ring.Count(s => s.Tpl == tpl && (s.Max <= 0 || s.Used < s.Max));

    /// <summary>The body for the key list of the server: what the player carries and has in the key ring (he knows these keys).</summary>
    internal static string OwnedBody()
    {
        var owned = new System.Collections.Generic.HashSet<string>(Tpls());
        try
        {
            var player = EFT.GamePlayerOwner.MyPlayer;
            if (player != null)
            {
                foreach (var tpl in HideoutBuild.Carried(player).Keys)
                {
                    owned.Add(tpl);
                }
            }
        }
        catch (System.Exception)
        {
            // the ring alone
        }

        return new Newtonsoft.Json.Linq.JObject { ["Owned"] = new Newtonsoft.Json.Linq.JArray(owned) }.ToString(Newtonsoft.Json.Formatting.None);
    }

    public static System.Collections.Generic.IEnumerable<string> Tpls() => Ring.Select(s => s.Tpl).Distinct().ToList();

    public static void Install()
    {
        try
        {
            var harmony = new Harmony("pro.keyring");
            var found = 0;
            foreach (var type in SafeTypes(typeof(GamePlayerOwner).Assembly))
            {
                foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    if (method.Name == "GetKey" && method.ReturnType == typeof(KeyComponent) && method.GetParameters().Any(p => p.ParameterType == typeof(WorldInteractiveObject)))
                    {
                        harmony.Patch(method, postfix: new HarmonyMethod(typeof(Keyring), nameof(GetKeyPost)));
                        found++;
                        Plugin.Log("Key ring: hooked " + type.Name + ".GetKey.");
                    }
                }
            }

            var helper = SafeTypes(typeof(Player).Assembly).FirstOrDefault(t => t.Name == "InteractionContextHelper");
            var add = helper?.GetMethod("TryAddUnlock", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
            if (add != null)
            {
                harmony.Patch(add, prefix: new HarmonyMethod(typeof(Keyring), nameof(AddPre)), postfix: new HarmonyMethod(typeof(Keyring), nameof(AddPost)));
                Plugin.Log("Key ring: the unlock action is hooked (a ring key unlocks the door directly).");
            }
            else
            {
                Plugin.LogError("Key ring: TryAddUnlock was not found, a ring key cannot unlock doors.");
            }

            if (found == 0)
            {
                Plugin.LogError("Key ring: the key lookup (GetKey) was not found, the key ring cannot open doors.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Key ring could not be installed: " + e);
        }
    }

    private static IEnumerable<Type> SafeTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException e)
        {
            return e.Types.Where(t => t != null);
        }
    }

    /// <summary>The keys in the ring as the client knows them (template, uses used up), for the case tiles.</summary>
    internal static List<(string Tpl, int Used)> Snapshot() => Ring.Select(s => (s.Tpl, s.Used)).ToList();

    /// <summary>Called every frame: reads the ring once at the start of a raid.</summary>
    public static void Tick()
    {
        var world = Singleton<GameWorld>.Instance;
        if (world != null && world != _world && Plugin.IsInRaid())
        {
            _world = world;
            _ = Refresh();
        }
    }


    private static void Apply(JArray ring)
    {
        Ring.Clear();
        WishlistSync.Request(); // a key in or out of the ring changes what is wanted
        foreach (var entry in ring ?? new JArray())
        {
            var tpl = (string)entry["Tpl"];
            var item = ItemTile.FromTpl(tpl);
            var component = Keyring.KeyOf(item);
            if (component == null)
            {
                continue;
            }

            var used = (int?)entry["Used"] ?? 0;
            component.NumberOfUsages = used;
            Ring.Add(new Slot { Tpl = tpl, Map = (string)entry["Map"], Used = used,Max = (int?)entry["Max"] ?? 0, Item = item, Component = component });
        }
    }

    /// <summary>The ring was read from the server at least once (the window then does not ask at every opening: moves, the start of a raid and the case window refresh it).</summary>
    internal static bool Loaded;

    public static async Task<JObject> Refresh()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/keyring/list");
            if ((bool?)reply["Ok"] ?? false)
            {
                _places = (int?)reply["Places"] ?? 3;
                Apply(reply["Ring"] as JArray);
                Loaded = true;
                Plugin.Log("Key ring: " + Ring.Count + " key(s).");
                DynamicMapsCompat.RingChanged();
                return reply;
            }

            Plugin.LogError("Key ring: " + reply["Error"]);
        }
        catch (Exception e)
        {
            Plugin.LogError("Key ring could not be read: " + e.Message);
        }

        return null;
    }

    // --- the game's key lookup -------------------------------------------------------------------------------------------------

    /// <summary>The game found no key among the carried items: look in the ring.</summary>
    public static void GetKeyPost(ref KeyComponent __result, object[] __args)
    {
        try
        {
            if (__result != null || Ring.Count == 0 || __args == null)
            {
                return;
            }

            var door = __args.OfType<WorldInteractiveObject>().FirstOrDefault();
            if (door == null || string.IsNullOrEmpty(door.KeyId))
            {
                return;
            }

            // the copy that is used up the most goes first, so worn keys are finished before fresh ones are touched
            var slot = Ring.Where(s => s.Component.Template.KeyId == door.KeyId && (s.Max <= 0 || s.Used < s.Max)).OrderByDescending(s => s.Used).FirstOrDefault();
            if (slot != null)
            {
                __result = slot.Component;
                _ringDoor = door;
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Key ring lookup failed: " + e.Message);
        }
    }

    private static WorldInteractiveObject _ringDoor;
    private static object Member(object target, string name)
    {
        for (var t = target?.GetType(); t != null; t = t.BaseType)
        {
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var field = Acc.Of(t, name);
            if (field != null)
            {
                return field.GetValue(target);
            }

            var property = t.GetProperty(name, flags);
            if (property != null && property.GetIndexParameters().Length == 0)
            {
                return property.GetValue(target);
            }
        }

        return null;
    }

    public static void AddPre()
    {
        _ringDoor = null;
    }

    private static void SetMember(object target, string name, object value)
    {
        var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var field = Acc.Of(target.GetType(), name);
        if (field != null)
        {
            field.SetValue(target, value);
            return;
        }

        target.GetType().GetProperty(name, flags)?.SetValue(target, value);
    }

    /// <summary>
    /// The game's own unlock action starts a door interaction that works with the key item (which a ring key does not have in any inventory) and
    /// leaves the player stuck in it. For a door that is opened by a ring key the action is replaced by one that unlocks the door directly.
    /// </summary>
    public static void AddPost(GamePlayerOwner owner, WorldInteractiveObject worldInteractiveObject, Il2CppSystem.Collections.Generic.List<EFT.UI.InteractionAction> actions)
    {
        try
        {
            if (_ringDoor == null || !Il2.Same(_ringDoor, worldInteractiveObject) || actions == null || actions.Count == 0)
            {
                return;
            }

            var last = actions[actions.Count - 1];
            if (last == null || last.Name != "Unlock")
            {
                return;
            }

            // SPT 5.0 (IL2CPP): the list and the actions are the game's own objects, the action is turned into a delegate of the game
            Action unlock = () => RingUnlock(worldInteractiveObject, owner);
            last.Action = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(unlock);
        }
        catch (Exception e)
        {
            Plugin.LogError("Key ring: the unlock action could not be replaced: " + e.Message);
        }
    }

    private static bool _unlocking;

    /// <summary>How long unlocking with a key of the ring takes; the player can neither move nor shoot meanwhile (author 2026-11-28).</summary>
    private const int UnlockMilliseconds = 2500;

    private static async void RingUnlock(WorldInteractiveObject door, GamePlayerOwner owner)
    {
        if (_unlocking)
        {
            return;
        }

        var locked = false;
        try
        {
            var slot = Ring.Where(s => s.Component.Template.KeyId == door.KeyId && (s.Max <= 0 || s.Used < s.Max)).OrderByDescending(s => s.Used).FirstOrDefault();
            if (slot == null)
            {
                NotificationGate.Warn("No usable key in the key ring.");
                return;
            }

            // unlocking takes a moment, the input is blocked (no walking, no shooting)
            _unlocking = true;
            locked = true;
            var kind = KeyDiscoveryPatch.Kind(door);
            var keyName = KeyDiscoveryPatch.KeyName(slot.Tpl);
            NotificationGate.Message("Unlocking " + kind + " with " + keyName + " (key ring) ...");
            MessagesPanel.LockInput(true);
            // the game's own unlock animation (author 2026-12-12): the player's door interaction with an unlock result of the ring key; the key is no item of the inventory, so the game
            // takes no charge of it (that is counted here). When the animation does not start or does not come back in time, the waiting time stands in for it, as before.
            var started = DateTime.UtcNow;
            var animated = await Animate(door, owner, slot);
            if (!animated && (DateTime.UtcNow - started).TotalMilliseconds < UnlockMilliseconds)
            {
                await Task.Delay(UnlockMilliseconds); // no animation could be started: the plain wait (after a hung one of 6 s no more waiting)
            }

            if (door == null || owner?.Player == null || !Plugin.IsInRaid())
            {
                return;
            }

            owner.Player.MovementContext.ResetCanUsePropState();
            var index = Ring.IndexOf(slot);
            if (Plugin.KeyUsesSetting != 0)
            {
                slot.Used++; // Key Uses 0 = no limit: the key of the ring keeps its uses
                slot.Component.NumberOfUsages = slot.Used;
            }
            if (slot.Max > 0 && slot.Used >= slot.Max)
            {
                Ring.RemoveAt(index);
                NotificationGate.Message("A key of the key ring is worn out.");
            }

            _ = Report(index, slot);
            if (door.DoorState == EDoorState.Locked || door.DoorState == EDoorState.Interacting)
            {
                // the animation did not unlock it (or there was none); a hung one leaves the door Interacting (GCHECK 2026-12-13: "something is wrong when unlocking",
                // the door stayed Interacting and was not unlocked): it is unlocked and shut here
                var was = door.DoorState;
                door.Unlock();
                if (door.DoorState != EDoorState.Shut && door.DoorState != EDoorState.Open)
                {
                    door.DoorState = EDoorState.Shut;
                }

                Plugin.Log("TEST key ring unlock: the door was " + was + ", now " + door.DoorState + " - ok.");
            }

            var done = kind + " unlocked with " + keyName + " (key ring) - " + KeyDiscoveryPatch.UsesText(slot.Used, slot.Max);
            NotificationGate.Message(char.ToUpperInvariant(done[0]) + done.Substring(1));
            Plugin.Log("TEST key used: " + done + " (uses " + slot.Used + ").");
        }
        catch (Exception e)
        {
            Plugin.LogError("Key ring: the door could not be unlocked: " + e);
        }
        finally
        {
            if (locked)
            {
                MessagesPanel.LockInput(false);
                _unlocking = false;
            }
        }
    }

    /// <summary>
    /// Plays the game's unlock of the door with the ring key (Player.StartInteraction with an UnlockResult, no key charge taken by the game). True when it came back (the callback) within
    /// a few seconds; false when it could not be started or hung (then the door interaction is cancelled).
    /// </summary>
    private static async Task<bool> Animate(WorldInteractiveObject door, GamePlayerOwner owner, Slot slot)
    {
        var player = owner?.Player;
        if (player == null || door == null)
        {
            return false;
        }

        UnlockResult result = null;
        var done = new TaskCompletionSource<bool>();
        try
        {
            // the constructor asks the key for its place in the inventory (a ring key has none: "Trying to get parent of an item that doesn't have a parent"); the result is made
            // empty and filled here instead, without the place it would be taken from
            result = new UnlockResult(Il2CppInterop.Runtime.IL2CPP.il2cpp_object_new(Il2CppInterop.Runtime.Il2CppClassPointerStore<UnlockResult>.NativeClassPtr));
            result.InteractionType = EInteractionType.Unlock;
            result.Key = slot.Component;
            result.Succeed = true;
            result.KeyChargeConsumed = false;
            Action back = () => done.TrySetResult(true);
            player.StartInteraction(door, result, Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(back));
        }
        catch (Exception e)
        {
            Plugin.Log("TEST key ring animation: could not be started (" + e.Message + "), the plain wait stands in.");
            return false;
        }

        var finished = await Task.WhenAny(done.Task, Task.Delay(6000)) == done.Task;
        if (!finished)
        {
            try
            {
                player.CancelDoorInteraction(door, result);
            }
            catch (Exception)
            {
                // nothing to cancel
            }

            Plugin.Log("TEST key ring animation: did not come back within 6 s, cancelled; the door is " + door.DoorState + ".");
            Unstuck.Run("the key ring animation hung");
            return false;
        }

        Plugin.Log("TEST key ring animation: the unlock animation was played, the door is " + door.DoorState + " - ok.");
        return true;
    }

    private static async Task Report(int index, Slot slot)
    {
        try
        {
            var body = JsonConvert.SerializeObject(new { Index = index, Tpl = slot.Tpl, Used = slot.Used });
            await RequestHandler.PostJsonAsync("/pro/keyring/use", body);
        }
        catch (Exception e)
        {
            Plugin.LogError("Key ring: the use could not be reported: " + e.Message);
        }
    }

    // --- the window ------------------------------------------------------------------------------------------------------------

    public static async void Open()
    {
        var groups = await Groups();
        if (groups != null)
        {
            MessagesPanel.Open("KEY RING", "KEYS", "", groups, Groups, false);
        }
    }

    private static string Uses(int used, int max)
    {
        return max > 0 ? (max - used) + "/" + max + " uses left" : "no limit";
    }

    private static string Name(Item item, string tpl)
    {
        return item != null ? item.ShortName.Localized() : tpl;
    }

    internal static async Task<List<MessagesPanel.Group>> Groups()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var reply = await Refresh();
            if (player == null || reply == null)
            {
                NotificationGate.Warn("Could not read the key ring.");
                return null;
            }

            var ring = new MessagesPanel.Group { Key = "ring", Name = "Key ring (" + Ring.Count + " keys, up to " + _places + " of each)" };
            for (var i = 0; i < Ring.Count; i++)
            {
                var index = i;
                var slot = Ring[i];
                ring.Rows.Add(new MessagesPanel.Row
                {
                    Item = ItemTile.FromTpl(slot.Tpl),
                    Label = (string.IsNullOrEmpty(slot.Map) ? "" : slot.Map + ":   ") + Name(slot.Item, slot.Tpl) + "   " + Uses(slot.Used, slot.Max),
                    Verb = "TAKE OUT",
                    NoBulk = true,
                    Act = () => TakeOut(index),
                });
            }

            if (Ring.Count == 0)
            {
                ring.Rows.Add(new MessagesPanel.Row { Label = "The key ring is empty (up to " + _places + " of each key)." });
            }

            var stash = new MessagesPanel.Group { Key = "stash", Name = "Keys in the stash" };
            foreach (var key in reply["Stash"] as JArray ?? new JArray())
            {
                var id = (string)key["Id"];
                var tpl = (string)key["Tpl"];
                var used = (int?)key["Used"] ?? 0;
                var max = (int?)key["Max"] ?? 0;
                var item = ItemTile.FromTpl(tpl);
                stash.Rows.Add(new MessagesPanel.Row
                {
                    Item = item,
                    Label = Name(item, tpl) + "   " + Uses(used, max),
                    Verb = "PUT IN",
                    NoBulk = true,
                    Act = () => PutIn(player, null, id, tpl, used),
                });
            }

            if (stash.Rows.Count == 0)
            {
                stash.Rows.Add(new MessagesPanel.Row { Label = "No key in the stash." });
            }

            var carried = new MessagesPanel.Group { Key = "carried", Name = "Keys you carry" };
            foreach (var (item, container) in LocalTrade.SendableItems(player))
            {
                var component = Keyring.KeyOf(item);
                if (component == null)
                {
                    continue;
                }

                var it = item;
                var tpl = item.TemplateId;
                var used = component.NumberOfUsages;
                var max = component.Template.MaximumNumberOfUsage;
                carried.Rows.Add(new MessagesPanel.Row
                {
                    Item = it,
                    Label = Name(it, tpl) + "   " + Uses(used, max) + "   (" + container + ")",
                    Verb = "PUT IN",
                    NoBulk = true,
                    Act = () => PutIn(player, it, null, tpl, used),
                });
            }

            if (carried.Rows.Count == 0)
            {
                carried.Rows.Add(new MessagesPanel.Row { Label = "You carry no key." });
            }

            return new List<MessagesPanel.Group> { ring, stash, carried };
        }
        catch (Exception e)
        {
            Plugin.LogError("Key ring window failed: " + e);
            NotificationGate.Warn("Could not open the key ring, see log.");
            return null;
        }
    }

    private static Task<bool> TakeOut(int index) => TakeOut(new { Index = index });

    /// <summary>One key of this kind goes from the ring back into the stash (needs overview).</summary>
    internal static async Task<bool> TakeOutKind(string tpl)
    {
        // the most worn copy first (author 2026-12-11): the server finds it by template and uses
        var used = Ring.Where(s => s.Tpl == tpl).Select(s => s.Used).DefaultIfEmpty(0).Max();
        var taken = await TakeOut(new { Index = -1, Tpl = tpl, Used = used });
        await Refresh();
        return taken;
    }

    /// <summary>
    /// Out of the ring into the carried gear (a raid, a trader: no stash to put it into). The server takes the most worn copy off the ring (Carried: nothing goes into the stash), the
    /// client makes the key with its uses and puts it into backpack, rig or pockets; when there is no room it goes back into the ring.
    /// </summary>
    internal static async Task<bool> TakeOutCarried(Player player, string tpl)
    {
        var used = Ring.Where(s => s.Tpl == tpl).Select(s => s.Used).DefaultIfEmpty(0).Max();
        var key = ItemTile.FromTpl(tpl);
        if (key == null)
        {
            return false;
        }

        var component = KeyOf(key);
        if (component != null)
        {
            component.NumberOfUsages = used;
        }

        var reply = await ProServer.Ask("/pro/keyring/take", JsonConvert.SerializeObject(new { Index = -1, Tpl = tpl, Used = used, Carried = true }));
        if (!((bool?)reply["Ok"] ?? false))
        {
            NotificationGate.Warn("Could not take the key out: " + reply["Error"]);
            return false;
        }

        if (!await LocalTrade.Give(player, key, false))
        {
            await ProServer.Ask("/pro/keyring/put", JsonConvert.SerializeObject(new { Id = "", Tpl = tpl, Used = used }));
            NotificationGate.Warn("No room in your gear for the key, it stays in the key ring.");
            await Refresh();
            return false;
        }

        NotificationGate.Message("Key taken out, it is in your gear.");
        await Refresh();
        return true;
    }

    private static async Task<bool> TakeOut(object body)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/keyring/take", JsonConvert.SerializeObject(body));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Could not take the key out: " + reply["Error"]);
                return false;
            }

            NotificationGate.Message("Key taken out, it is in your stash.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Taking a key out failed: " + e);
            NotificationGate.Warn("Could not take the key out, see log.");
            return false;
        }
    }

    internal static async Task<bool> PutIn(Player player, Item carried, string stashId, string tpl, int used)
    {
        var guarded = false;
        try
        {
            if (Ring.Count(s => s.Tpl == tpl) >= _places)
            {
                NotificationGate.Warn("The key ring holds only " + _places + " of each key.");
                return false;
            }

            if (carried != null)
            {
                StatsGuard.Begin(player.Profile);
                guarded = true;
                if (!await LocalTrade.TakeForServer(player, carried, 1))
                {
                    NotificationGate.Warn("Could not take the key out of your inventory.");
                    return false;
                }
            }

            var body = JsonConvert.SerializeObject(new { Id = stashId ?? "", Tpl = tpl, Used = used });
            var reply = await ProServer.Ask("/pro/keyring/put", body);
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Key ring: putting a key in failed on the server: " + reply["Error"] + (carried != null ? " (the key was already taken)" : ""));
                NotificationGate.Warn("Could not put the key in: " + reply["Error"]);
                return false;
            }

            NotificationGate.Message("Key put into the key ring.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Putting a key in failed: " + e);
            NotificationGate.Warn("Could not put the key in, see log.");
            return false;
        }
        finally
        {
            if (guarded)
            {
                StatsGuard.Revert();
                StatsGuard.End();
            }
        }
    }
}
