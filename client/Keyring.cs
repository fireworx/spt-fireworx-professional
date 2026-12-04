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
using SPT.Common.Http;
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

    private static async Task LoadMapCodes()
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/keys", OwnedBody()));
            foreach (var map in reply["Maps"] as JArray ?? new JArray())
            {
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

            VStash.Redraw();
        }
        catch (Exception e)
        {
            _mapCodesAsked = false;
            Plugin.Trace("Key map codes: " + e.Message);
        }
    }

    internal static KeyComponent KeyOf(EFT.InventoryLogic.Item item) => item == null ? null : item.GetItemComponent<KeyComponent>() ?? item.GetItemComponent<KeycardComponent>()?.Key;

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

    private static Item MakeItem(string tpl)
    {
        try
        {
            return Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void Apply(JArray ring)
    {
        Ring.Clear();
        WishlistSync.Request(); // a key in or out of the ring changes what is wanted
        foreach (var entry in ring ?? new JArray())
        {
            var tpl = (string)entry["Tpl"];
            var item = MakeItem(tpl);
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
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/keyring/list", "{}"));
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
            var field = t.GetField(name, flags);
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
        var field = target.GetType().GetField(name, flags);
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
    public static void AddPost(GamePlayerOwner owner, WorldInteractiveObject worldInteractiveObject, System.Collections.IList actions)
    {
        try
        {
            if (_ringDoor == null || !ReferenceEquals(_ringDoor, worldInteractiveObject) || actions == null || actions.Count == 0)
            {
                return;
            }

            var index = actions.Count - 1;
            var last = actions[index];
            if (!(Member(last, "Name") is string name) || name != "Unlock")
            {
                return;
            }

            Action unlock = () => RingUnlock(worldInteractiveObject, owner);
            SetMember(last, "Action", unlock);
            actions[index] = last;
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
            NotificationGate.Message("Unlocking ...");
            MessagesPanel.LockInput(true);
            await Task.Delay(UnlockMilliseconds);
            if (door == null || owner?.Player == null || !Plugin.IsInRaid())
            {
                return;
            }

            owner.Player.MovementContext.ResetCanUsePropState();
            var index = Ring.IndexOf(slot);
            slot.Used++;
            slot.Component.NumberOfUsages = slot.Used;
            if (slot.Max > 0 && slot.Used >= slot.Max)
            {
                Ring.RemoveAt(index);
                NotificationGate.Message("A key of the key ring is worn out.");
            }

            _ = Report(index, slot);
            door.Unlock();
            Plugin.Log("Key ring: door unlocked with a key of the ring (uses " + slot.Used + ").");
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
                    Item = MakeItem(slot.Tpl),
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
                var item = MakeItem(tpl);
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
        var taken = await TakeOut(new { Index = -1, Tpl = tpl });
        await Refresh();
        return taken;
    }

    private static async Task<bool> TakeOut(object body)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/keyring/take", JsonConvert.SerializeObject(body)));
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
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/keyring/put", body));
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
