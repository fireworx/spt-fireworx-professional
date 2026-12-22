using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using JsonType;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using HarmonyLib;
using UnityEngine;

namespace Professional;

/// <summary>
/// The stash in the game's own inventory screen, from a hideout zone. The raid's inventory screen can show one extra container next to
/// the gear (what you loot from a box or a body): the whole stash is handed to it as such a container (flagged as a stand-in, so
/// nothing counts as searched). The client remembers what it got; what changed since (new, removed, changed items) goes to the server
/// every 20 seconds while the screen is open and when it closes. Only these ids are touched on the server, so an item the screen never
/// showed cannot be lost. The input stays locked after closing until the server has confirmed (at most 10 seconds).
/// </summary>
public static class StashScreen
{
    private const string Route = "/pro/stashfull/";

    /// <summary>True while the stash screen is open or being saved.</summary>
    public static bool Active { get; private set; }

    private static float _quietUntil;

    /// <summary>While the screen is open and for 10 s after it closed the game's own pop-ups (experience, skills) are dropped: showing items counts as looting.</summary>
    public static bool Quiet => Active || Held || Time.unscaledTime < _quietUntil;

    /// <summary>Another screen of ours that shows stash-like items holds the quiet mode (the rented stash screen).</summary>
    internal static bool Held;

    /// <summary>The item lies in the stash that the inventory shows right now (pin and lock in the right-click menu work there, see RaidModify).</summary>
    private static bool _holdsLogged;

    internal static bool Holds(EFT.InventoryLogic.Item item)
    {
        var stash = _stash;
        // at most 40 steps up: this is asked for every item view (and every address) while the inventory opens, a chain that loops must not hang the game
        // (found 2026-11-24 15:19: the game froze right after the stash opened, with the pin/lock patches of 15:14)
        var current = item;
        for (var steps = 0; stash != null && current != null && steps < 40; steps++)
        {
            if (Il2.Same(current, stash))
            {
                return true;
            }

            current = current.Parent?.Container?.ParentItem;
        }

        if (current != null && !_holdsLogged)
        {
            _holdsLogged = true;
            Plugin.Log("Stash: the parent chain of " + item?.ShortName.Localized() + " is longer than 40 steps or loops, taken as not in the stash.");
        }

        return false;
    }

    /// <summary>Takes a root item out of the open stash screen (an unpacked container: its content comes by mail).</summary>
    internal static async System.Threading.Tasks.Task<bool> DiscardFromStash(EFT.InventoryLogic.Item item)
    {
        var controller = _stash?.Owner as ItemController;
        if (controller == null)
        {
            return false;
        }

        return await ItemMove.Discard(item, controller, "Stash screen");
    }

    internal static void Release()
    {
        Held = false;
        _quietUntil = Time.unscaledTime + 10f;
    }

    private static Stash _stash;
    private static Dictionary<string, JObject> _snapshot = new Dictionary<string, JObject>();
    private static readonly Dictionary<string, string> Alias = new Dictionary<string, string>();
    private static bool _syncing;

    /// <summary>The stash of the inventory screen, null when none is open.</summary>
    internal static Stash Shown => _stash;

    /// <summary>The controller of the stash that was loaded last (the message window shows its grid with it).</summary>
    internal static ItemController Controller;

    /// <summary>The profile of the character: the one in the raid or hideout, in the main menu the one of the session.</summary>
    internal static Profile CurrentProfile => GamePlayerOwner.MyPlayer?.Profile ?? SPTushonka.Reflection.Utils.ClientAppUtils.GetClientApp()?.Session?.Profile;

    private static bool _outgrown;

    /// <summary>No menu of the mod covers the inventory any more: an outgrown stash screen is closed (it saves what it holds) and opened again.</summary>
    internal static async void ReopenIfOutgrown()
    {
        if (!_outgrown)
        {
            return;
        }

        _outgrown = false;
        if (!Active)
        {
            return;
        }

        MessagesPanel.LockInput(true);
        try
        {
            if (await StashWindow.CloseInventory())
            {
                Show();
                await Task.Delay(600);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash screen: opening it anew failed: " + e.Message);
        }
        finally
        {
            MessagesPanel.LockInput(false);
        }
    }

    /// <summary>Opens the stash screen (menu entries).</summary>
    public static void Show()
    {
        _ = TryShow();
    }

    /// <summary>Opens the stash screen; true when it opened (false: it could not be loaded or opened, or it is open already).</summary>
    public static async Task<bool> TryShow()
    {
        if (Active)
        {
            return false;
        }

        Active = true;
        var opened = false;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return false;
            }

            var stash = await Load(player.Profile);
            if (stash == null)
            {
                return false;
            }

            StatsGuard.Begin(player.Profile);
            opened = true;

            var owner = player.GetComponent<GamePlayerOwner>() ?? UnityEngine.Object.FindObjectOfType<GamePlayerOwner>();
            var method = owner?.GetType().GetMethod("ShowInventoryScreenLoot", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (method == null)
            {
                NotificationGate.Warn("Could not open the stash screen (ShowInventoryScreenLoot not found).");
                Plugin.LogError("Stash screen: ShowInventoryScreenLoot not found on " + (owner?.GetType().FullName ?? "no owner") + ".");
                StatsGuard.End();
                _stash = null;
                opened = false;
                return false;
            }

            Action closed = Closed;
            method.Invoke(owner, new object[] { stash, closed, false });
            _screenOpen = true;
            Plugin.Log("Stash screen opened.");
            MenuStack.Push("stash screen", () => { _ = Merge(); }); // the stash behind our windows follows changes of the server
            StashBar.Show();
            AutoSave(stash);
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash screen failed: " + e);
            NotificationGate.Warn("Could not open the stash screen, see log.");
            if (opened)
            {
                StatsGuard.End();
            }

            _stash = null;
            opened = false;
            return false;
        }
        finally
        {
            if (!opened)
            {
                Active = false;
            }
        }
    }

    /// <summary>Loads the stash from the server and builds it like the game builds the profile's own (the part of Show that is shared with the parts source for Modify).</summary>
    private static Stash _held;
    private static string _heldRev, _heldProfile;

    private static async Task<Stash> Load(Profile profile)
    {
            // the stash that was loaded before is kept (author 2026-12-03): while the server's mark of the stash is the one the client knows, the held stash is taken again, without loading and building it
            if (_held != null && _heldProfile == profile.Id && !string.IsNullOrEmpty(_heldRev))
            {
                try
                {
                    var mark = await Post("rev", null);
                    if ((string)mark["Rev"] == _heldRev)
                    {
                        Controller = new ItemController(_held, profile.Id, profile.Nickname);
                        _stash = _held; // the aliases (new ids the server gave) stay: the held items still have their old ids
                        _snapshot = Current(_held);
                        _carried = Carried();
                        _signature = Signature(_held);
                        Plugin.Log("TEST stash held: the stash was kept from the last time (" + _held.Grid.Items.Count() + " top items), nothing loaded - ok.");
                        return _held;
                    }

                    Plugin.Log("Stash screen: the stash changed on the server since the last time, it is loaded again.");
                }
                catch (Exception e)
                {
                    Plugin.LogError("Stash screen: asking for the mark of the stash failed: " + e.Message);
                }

                _held = null;
            }

            var reply = await Post("info", null);
            // FALLBACK hook (notes/fallback/README.md): the server's lost-items check (items without a parent) reports what it moved; it is switched off, Cleaned stays empty
            var cleaned = (string)reply["Cleaned"];
            if (!string.IsNullOrEmpty(cleaned))
            {
                Plugin.Log("Stash screen: lost items check: " + cleaned);
                NotificationGate.Message(cleaned);
            }

            var flatToken = reply["Items"] as JArray ?? new JArray();
            var stashId = (string)reply["Stash"];
            if (flatToken.Count == 0 || string.IsNullOrEmpty(stashId))
            {
                NotificationGate.Warn("The stash could not be loaded: " + ((string)reply["Error"] ?? "empty answer"));
                return null;
            }

            // the stash is built from the server's list like the game builds the profile's own: items keep their places, containers their grids, the stash its size
            var flat = flatToken.ToString().ParseJsonTo<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<FlatItem>>();
            var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(flat, true);
            var stash = tree.Items != null && tree.Items.TryGetValue(stashId, out var found) ? found as Stash : null;
            if (stash == null)
            {
                Plugin.LogError("Stash screen: the stash item " + stashId + " is not in the list of " + flatToken.Count + " entries.");
                NotificationGate.Warn("The stash could not be built, see log.");
                return null;
            }

            // pin and lock come with the list (upd.PinLockState, a number: 1 pinned, 2 locked); the icon on the item and the container needs it set here
            var fixedStates = new Dictionary<string, int>();
            foreach (var token in flatToken)
            {
                var number = token["upd"]?["PinLockState"];
                if (number != null && int.TryParse(number.ToString(), out var state) && state > 0 && state <= 2)
                {
                    fixedStates[(string)token["_id"]] = state;
                }
            }

            foreach (var pair in tree.Items)
            {
                pair.Value.PinLockState = fixedStates.TryGetValue(pair.Key, out var fixedState) ? (EItemPinLockState)fixedState : EItemPinLockState.Free;
            }

            Controller = new ItemController(stash, profile.Id, profile.Nickname);
            var topIds = flatToken.Where(t => (string)t["parentId"] == stashId).Select(t => (string)t["_id"]).ToList();
            // a top item that has no valid place (saved without one, or overlapping) is laid down where there is room; the next sync sends its place
            var inGrid = new HashSet<string>(stash.Grid.Items.Select(i => i.Id));
            var placed = new List<string>();
            var rescue = new List<string>();
            foreach (var id in topIds.Where(i => !inGrid.Contains(i)))
            {
                if (tree.Items.TryGetValue(id, out var lost) && lost != null)
                {
                    // an item that was half put in before (it lay on another one) throws instead of answering "failed": one such item must not stop the whole stash (author 2026-11-28)
                    try
                    {
                        var result = stash.Grid.AddAnywhere(lost, EErrorHandlingType.Ignore);
                        if (result.Failed)
                        {
                            Plugin.LogError("Stash screen: no place for " + lost.TemplateId + ": " + result.Error);
                            rescue.Add(id);
                        }
                        else
                        {
                            placed.Add(id);
                        }
                    }
                    catch (Exception e)
                    {
                        Plugin.LogError("Stash screen: " + lost.TemplateId + " could not be placed: " + e.Message);
                        rescue.Add(id);
                    }
                }
            }

            // the emergency exit (author 2026-11-28): what has no place is sent to the player as a message with the items; the stash is opened again by the player, without them
            if (rescue.Count > 0)
            {
                try
                {
                    var answer = await ProServer.Ask("/pro/stash/rescue", Newtonsoft.Json.JsonConvert.SerializeObject(new { Ids = rescue }));
                    if ((bool?)answer["ok"] == true)
                    {
                        NotificationGate.Message(rescue.Count + " stash item(s) had no place and were sent to you as a message. Open the stash again.");
                        Plugin.Log("TEST stash rescue: " + rescue.Count + " item(s) without a place sent as a message - ok.");
                        return null;
                    }
                }
                catch (Exception e)
                {
                    Plugin.LogError("Stash rescue failed: " + e.Message);
                }
            }

            var shown = stash.Grid.Items.Count();
            // which entries of the server's list did not become an item of the stash (author 2026-12-12: the plan maps PRO makes were in the list but not to be seen)
            try
            {
                var missing = flatToken.Where(t => !tree.Items.ContainsKey((string)t["_id"])).Select(t => (string)t["_tpl"]).ToList();
                var offGrid = topIds.Where(i => tree.Items.TryGetValue(i, out var it) && it != null && !(it.CurrentAddress is GridItemAddress)).Select(i => tree.Items[i].TemplateId.ToString()).ToList();
                var made = stash.Grid.Items.Count(i => ProMaps.MadeByPro(i.TemplateId));
                Plugin.Log("TEST stash build: " + missing.Count + " entr(ies) of the list not built" + (missing.Count > 0 ? " (" + string.Join(", ", missing.Distinct().Take(10)) + ")" : "") + ", " + offGrid.Count + " top item(s) without a grid place"
                           + (offGrid.Count > 0 ? " (" + string.Join(", ", offGrid.Distinct().Take(10)) + ")" : "") + ", " + made + " plan map(s) of PRO in the grid.");
            }
            catch (Exception e)
            {
                Plugin.Log("TEST stash build: " + e.Message);
            }

            Plugin.Log("Stash screen: " + flatToken.Count + " entries, " + topIds.Count + " top items, " + shown + " of them in the grid (" + (int)stash.Grid.GridWidth + "x" + (int)stash.Grid.GridHeight + ").");
            if (shown < topIds.Count)
            {
                NotificationGate.Warn((topIds.Count - shown) + " of " + topIds.Count + " stash items are not shown (they stay where they are).");
            }

            // what the screen starts with is the reference: only changes to it are sent
            _snapshot = Current(stash);
            _carried = Carried();
            foreach (var id in placed)
            {
                // the server still has these without a place: the first sync sends the new one
                if (_snapshot.TryGetValue(id, out var entry))
                {
                    entry.Remove("location");
                }
            }

            if (placed.Count > 0)
            {
                Plugin.Log("Stash screen: " + placed.Count + " item(s) without a place were laid down in free room.");
            }


        Alias.Clear();
        _stash = stash;
        _held = stash;
        _heldProfile = profile.Id;
        _heldRev = (string)reply["Rev"];
        return stash;
    }

    /// <summary>
    /// The stash as one more source of parts for the modding screen (Modify): loaded like the stash screen does, handed to the screen as a
    /// container, and what the screen took out of it goes to the server when it closes (<see cref="CloseParts"/>). Null when the stash
    /// screen is open or the stash could not be loaded (Modify then works with the carried gear and the weapon table as before).
    /// </summary>
    internal static async Task<Stash> OpenForParts()
    {
        // Edit Build opened from the inventory in the hideout zone: the inventory's own stash screen is still open (it closes only when the weapon
        // screen opens) and holds the real stash already: that one is lent, no second copy is loaded (CHECK 2026-11-24 14:10: waiting for it to
        // close ran into the 3 s limit). Its own closing sends what changed up to then; CloseParts sends the rest.
        if (Active && _stash != null)
        {
            Plugin.Log("Stash as parts source: the open stash of the inventory is lent to the weapon screen.");
            return _stash;
        }

        // the inventory's stash screen may still be saving (it closes as Modify opens): wait for it, it clears the registration of the stash when it is done
        for (var wait = 0; wait < 30 && (_stash != null || _syncing); wait++)
        {
            await Task.Delay(100);
        }

        if (Active || _stash != null)
        {
            Plugin.Log("Stash as parts source: the stash screen is still open (Active " + Active + "), the stash is not offered.");
            return null;
        }

        Active = true;
        try
        {
            var profile = CurrentProfile;
            var stash = profile == null ? null : await Load(profile);
            if (stash == null)
            {
                _stash = null;
                Active = false;
                return null;
            }

            StatsGuard.Begin(profile);
            Plugin.Log("Stash as parts source: the stash is loaded for Modify.");
            return stash;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash as parts source failed: " + e);
            _stash = null;
            Active = false;
            return null;
        }
    }

    /// <summary>The modding screen closed: the parts it took out of the stash are removed there (the same delta as the stash screen sends).</summary>
    internal static async Task CloseParts(Stash stash, EFT.InventoryLogic.Item carried = null)
    {
        if (stash == null)
        {
            return;
        }

        // Lent to a window that lies over the open stash screen (messages): that screen lives on and keeps its stash. It was unregistered here before, and from then on nothing of it was saved any
        // more: what was moved in was lost, what was moved out stayed in the stash as well (found 2026-11-30: an AK gone, a rifle double).
        if (_screenOpen && Active && Il2.Same(_stash, stash))
        {
            for (var wait = 0; wait < 50 && _syncing; wait++)
            {
                await Task.Delay(100);
            }

            await Sync(stash, true);
            await Merge(); // what the server added meanwhile (take all) shows on the screen
            Plugin.Log("TEST stash screen: the stash lent to a window is saved and stays with the open screen - ok.");
            return;
        }

        if (!Il2.Same(_stash, stash))
        {
            // found in the log of 2026-11-24 13:54: another stash screen cleared the registration while the weapon screen was open, and the
            // parts taken out of the stash were never sent (they stayed in the stash and on the weapon: a double). Register it again.
            Plugin.Log("Stash as parts source: the stash was no longer registered when the weapon screen closed, registered again.");
            _stash = stash;
        }

        try
        {
            // a part that went onto the weapon can stay in the grid as a loose copy with the same id (the screens move it with the player's
            // controller, not the stash's): the one on the weapon counts, the copy must not stay in the stash (that would be a double)
            _attached = new HashSet<string>();
            if (carried != null)
            {
                foreach (var part in carried.GetAllItems())
                {
                    if (part != carried)
                    {
                        _attached.Add(part.Id.ToString());
                    }
                }
            }

            var roots = stash.Grid.Items.ToArray();
            foreach (var root in roots)
            {
                foreach (var part in root.GetAllItems())
                {
                    if (part != root)
                    {
                        _attached.Add(part.Id.ToString());
                    }
                }
            }

            var phantoms = roots.Where(x => _attached.Contains(x.Id.ToString())).ToArray();
            Plugin.Log("Stash as parts source: closing with " + roots.Length + " root(s) in the stash" + (phantoms.Length > 0 ? ", " + phantoms.Length + " loose copy(ies) of attached parts are taken out of the stash (" + string.Join(", ", phantoms.Select(x => x.ShortName.Localized()).ToArray()) + ")" : "") + ".");
            StatsGuard.Revert();
            await FinalSync(stash);
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash as parts source: closing failed: " + e);
        }
        finally
        {
            StatsGuard.End();
            _stash = null;
            _attached = new HashSet<string>();
            _quietUntil = Time.unscaledTime + 10f;
            Active = false;
        }
    }

    /// <summary>
    /// The open stash screen gets what the server added meanwhile (a finished craft that went into the stash by itself, author 2026-11-26): the list is read again in the background, each top item the
    /// screen does not have yet (with what is inside it) is built and laid into the grid, and the reference of the changes learns them (they are on the server already, they must not be sent again).
    /// </summary>
    internal static async Task Merge()
    {
        if (!Active)
        {
            _outgrown = false;
        }

        if (!Active || _stash == null || _syncing)
        {
            return;
        }

        try
        {
            var stash = _stash;
            var reply = await Post("info", null);
            var flatToken = reply["Items"] as JArray;
            var stashId = (string)reply["Stash"];
            if (flatToken == null || string.IsNullOrEmpty(stashId) || !Active || !Il2.Same(stash, _stash))
            {
                return;
            }

            // the Stash station was built while the screen is open: the stash is another item with more rows, the screen is opened anew once no menu covers it (author 2026-11-30)
            var now = (string)flatToken.FirstOrDefault(t => (string)t["_id"] == stashId)?["_tpl"];
            if (now != null && !string.Equals(now, stash.TemplateId.ToString(), StringComparison.OrdinalIgnoreCase))
            {
                _outgrown = true;
                Plugin.Log("TEST stash screen: the stash got another size (" + stash.TemplateId + " -> " + now + "), it is opened anew when the menus are closed - ok.");
                return;
            }

            // an item the server gave a fresh id after a save (Alias: old id -> fresh id) is the same item: both ids count as present (else it was taken for new and laid in a second time, and the old one was taken out as gone)
            var ids = stash.Grid.Items.SelectMany(i => i.GetAllItems()).Select(i => (string)i.Id).ToList();
            var have = new HashSet<string>(ids.Concat(ids.Select(Resolve)));
            var byParent = flatToken.GroupBy(t => (string)t["parentId"] ?? "").ToDictionary(g => g.Key, g => g.ToList());
            var added = 0;
            // an item the screen knows and that is not in its grid any more was moved out (into the backpack) and is not saved yet: it is not new, else it lay there twice (author 2026-11-30)
            var known = new HashSet<string>(_snapshot.Keys.Concat(_snapshot.Keys.Select(Resolve)));
            var carried = CurrentProfile?.Inventory?.Equipment?.GetAllItems().Select(i => (string)i.Id);
            if (carried != null)
            {
                known.UnionWith(carried);
            }

            var movedOut = flatToken.Count(t => (string)t["parentId"] == stashId && !have.Contains((string)t["_id"]) && known.Contains((string)t["_id"]));
            if (movedOut > 0)
            {
                Plugin.Log("TEST stash screen: " + movedOut + " item(s) moved out of the stash and not saved yet are not laid in again - ok.");
            }

            foreach (var top in flatToken.Where(t => (string)t["parentId"] == stashId && !have.Contains((string)t["_id"]) && !known.Contains((string)t["_id"])).ToList())
            {
                var parts = new List<JObject>();
                var queue = new Queue<JToken>();
                queue.Enqueue(top);
                while (queue.Count > 0)
                {
                    var next = queue.Dequeue();
                    parts.Add((JObject)next.DeepClone());
                    if (byParent.TryGetValue((string)next["_id"], out var children))
                    {
                        foreach (var child in children)
                        {
                            queue.Enqueue(child);
                        }
                    }
                }

                parts[0].Remove("parentId");
                parts[0].Remove("slotId");
                parts[0].Remove("location");
                var flat = new JArray(parts).ToString().ParseJsonTo<Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<FlatItem>>();
                var tree = Singleton<ItemFactory>.Instance.FlatItemsToTree(flat, true);
                if (tree.Items == null || !tree.Items.TryGetValue((string)top["_id"], out var item))
                {
                    continue;
                }

                var result = stash.Grid.AddAnywhere(item, EErrorHandlingType.Ignore);
                if (result.Failed)
                {
                    Plugin.LogError("Stash screen: no place for the new item " + item.TemplateId + ": " + result.Error);
                    continue;
                }

                added++;
            }

            // what the server used up or took meanwhile (material of a craft or a building, an item taken out in another window) leaves the open screen too; only items the screen got from the server
            // before count, so an item you just laid in and did not save yet stays
            var onServer = new HashSet<string>(flatToken.Select(t => (string)t["_id"]));
            var gone = 0;
            foreach (var item in stash.Grid.Items.ToList())
            {
                if (!onServer.Contains(item.Id) && !onServer.Contains(Resolve(item.Id)) && _snapshot.ContainsKey(item.Id) && await DiscardFromStash(item))
                {
                    foreach (var part in item.GetAllItems())
                    {
                        _snapshot.Remove(part.Id);
                    }

                    gone++;
                }
            }

            if (gone > 0)
            {
                Plugin.Log("TEST stash screen: " + gone + " item(s) the server no longer has taken out of the open stash screen - ok.");
            }

            if (added > 0)
            {
                var server = new HashSet<string>(flatToken.Select(t => (string)t["_id"]));
                foreach (var pair in Current(stash))
                {
                    if (!_snapshot.ContainsKey(pair.Key) && server.Contains(pair.Key))
                    {
                        _snapshot[pair.Key] = pair.Value;
                    }
                }

                Plugin.Log("TEST stash screen: " + added + " new item(s) of the server laid into the open stash screen - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash screen: bringing in the new items failed: " + e.Message);
        }
    }

    /// <summary>Ids of parts that sit on a weapon: a loose root with such an id in the stash grid is not counted as part of the stash.</summary>
    private static HashSet<string> _attached = new HashSet<string>();
    /// <summary>Every item of the screen as it is now, by id, with parent, slot and place.</summary>
    private static Dictionary<string, JObject> Current(Stash stash)
    {
        var roots = stash.Grid.Items.Where(r => !_attached.Contains(r.Id.ToString())).ToArray();
        var flat = JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(roots).ToJson());
        var map = new Dictionary<string, JObject>();
        var places = Places(stash);
        var missing = 0;
        foreach (var token in flat)
        {
            var copy = (JObject)token.DeepClone();
            // the place of a top item in the stash grid, when the flattening left it out
            if (copy["location"] == null && places.TryGetValue((string)copy["_id"], out var where))
            {
                copy["location"] = where;
            }

            if (copy["location"] == null && roots.Any(r => r.Id == (string)copy["_id"]))
            {
                missing++;
            }

            // top items come out of the game's flattening without parent and slot: they are in the stash, the same id as on the server
            if (string.IsNullOrEmpty((string)copy["parentId"]) && roots.Any(r => r.Id == (string)copy["_id"]))
            {
                copy["parentId"] = stash.Id;
                copy["slotId"] = "hideout";
            }

            // places stay; only the "searched" flag is the screen's own
            if (copy["location"] is JObject place)
            {
                place.Remove("isSearched");
            }

            map[(string)copy["_id"]] = copy;
        }

        if (missing > 0 || !_placesLogged)
        {
            _placesLogged = true;
            Plugin.Log("Stash screen: " + places.Count + " place(s) read from the grid, " + missing + " top item(s) without a place" + (flat.Count > 0 ? "; first entry: " + flat[0].ToString(Formatting.None) : "") + ".");
        }

        return map;
    }

    private static bool _placesLogged;

    /// <summary>Where each top item lies in the stash grid (x, y, rotation), as the game keeps it.</summary>
    private static Dictionary<string, JObject> Places(Stash stash)
    {
        var result = new Dictionary<string, JObject>();
        try
        {
            var collection = stash.Grid.GetType().GetProperty("ItemCollection", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(stash.Grid, null)
                             ?? stash.Grid.GetType().GetField("ItemCollection", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(stash.Grid);
            if (collection is System.Collections.IEnumerable entries)
            {
                foreach (var entry in entries)
                {
                    var type = entry.GetType();
                    var key = type.GetProperty("Key")?.GetValue(entry, null) as EFT.InventoryLogic.Item;
                    var value = type.GetProperty("Value")?.GetValue(entry, null);
                    if (key != null && value != null)
                    {
                        var json = JObject.Parse(value.ToJson());
                        json.Remove("isSearched");
                        result[key.Id] = json;
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash screen: reading the places failed: " + e.Message);
        }

        return result;
    }

    private static string Resolve(string id)
    {
        return id != null && Alias.TryGetValue(id, out var fresh) ? fresh : id;
    }

    private static JObject Translated(JObject token)
    {
        var copy = (JObject)token.DeepClone();
        copy["_id"] = Resolve((string)copy["_id"]);
        if (copy["parentId"] != null)
        {
            copy["parentId"] = Resolve((string)copy["parentId"]);
        }

        return copy;
    }

    /// <summary>What changed since the reference: new items, ids that are gone, items that are still there but differ.</summary>
    private static (List<JObject> Added, List<string> Removed, List<JObject> Changed) Difference(Dictionary<string, JObject> now)
    {
        var added = new List<JObject>();
        var removed = new List<string>();
        var changed = new List<JObject>();
        var handled = new HashSet<string>();

        foreach (var pair in now)
        {
            if (handled.Contains(pair.Key))
            {
                continue;
            }

            if (!_snapshot.TryGetValue(pair.Key, out var before))
            {
                added.Add(pair.Value);
            }
            else if (!JToken.DeepEquals(before, pair.Value))
            {
                changed.Add(pair.Value);
            }
        }

        foreach (var id in _snapshot.Keys)
        {
            if (!now.ContainsKey(id))
            {
                removed.Add(id);
            }
        }

        return (added, removed, changed);
    }

    /// <summary>Sends what changed; returns false when the server did not take it (the reference stays, so the next try sends it again).</summary>
    private static async Task<bool> Sync(Stash stash, bool report)
    {
        if (_syncing)
        {
            return true;
        }

        _syncing = true;
        try
        {
            var now = Current(stash);
            var carried = Carried();
            var (added, removed, changed) = Difference(now);
            if (added.Count == 0 && removed.Count == 0 && changed.Count == 0)
            {
                _carried = carried;
                return true;
            }

            var body = new JObject
            {
                ["Added"] = new JArray(added.Select(Translated)),
                ["Removed"] = new JArray(removed.Select(Resolve)),
                ["Changed"] = new JArray(changed.Select(Translated)),
                ["Left"] = LeftCarried(carried, now),
            };
            // what leaves and what comes, by name: a duplicate can be followed in the log (author 2026-11-30)
            string Name(string id, JObject from) => ((string)(from ?? (_snapshot.TryGetValue(id, out var old) ? old : null))?["_tpl"] is { } tpl ? (tpl + " Name").Localized() : "?") + " " + id;
            if (removed.Count + added.Count > 0)
            {
                Plugin.Log("TEST stash screen items: removed [" + string.Join("; ", removed.Take(12).Select(id => Name(id, null))) + "] added [" + string.Join("; ", added.Take(12).Select(a => Name((string)a["_id"], a))) + "] - ok.");
            }

            var reply = await Post("delta", body);
            if (Il2.Same(stash, _held) && !string.IsNullOrEmpty((string)reply["Rev"]))
            {
                _heldRev = (string)reply["Rev"]; // the held stash is in step with the server
            }
            else if (Il2.Same(stash, _held))
            {
                _held = null;
            }

            if (reply["Renamed"] is JObject renamed)
            {
                foreach (var pair in renamed)
                {
                    Alias[pair.Key] = (string)pair.Value;
                }
            }

            _snapshot = now;
            _carried = carried;
            _signature = Signature(stash);
            if (report)
            {
                Plugin.Log("Stash screen: " + added.Count + " added, " + removed.Count + " removed, " + changed.Count + " changed item(s) sent.");
            }

            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash screen: sending the changes failed: " + e.Message);
            return false;
        }
        finally
        {
            _syncing = false;
        }
    }

    /// <summary>The state of the open stash is the reference again (a change that was made on the server by another route is not sent a second time).</summary>
    internal static void Rebase()
    {
        if (_stash == null)
        {
            return;
        }

        _snapshot = Current(_stash);
        _carried = Carried();
        _signature = Signature(_stash);
    }

    /// <summary>Sends what changed in the stash now (the message window does it before it tells the server that an item left a message); false when the server did not take it.</summary>
    internal static async Task<bool> SyncNow(Stash stash)
    {
        for (var wait = 0; wait < 50 && _syncing; wait++)
        {
            await Task.Delay(100);
        }

        return await Sync(stash, true);
    }

    /// <summary>What the player carries, by id: kind and amount. Compared with the last save to tell the server what really left the carried gear.</summary>
    private static Dictionary<string, (string Tpl, int Count)> _carried = new Dictionary<string, (string Tpl, int Count)>();

    private static Dictionary<string, (string Tpl, int Count)> Carried()
    {
        var result = new Dictionary<string, (string Tpl, int Count)>();
        var equipment = CurrentProfile?.Inventory?.Equipment;
        if (equipment != null)
        {
            foreach (var item in equipment.GetAllItems())
            {
                result[item.Id] = (item.TemplateId.ToString(), Math.Max(1, item.StackObjectsCount));
            }
        }

        return result;
    }

    /// <summary>Amount per kind the carried gear lost since the last save; things that went into the stash under their own id do not count (the server sees those by the id).</summary>
    private static JObject LeftCarried(Dictionary<string, (string Tpl, int Count)> now, Dictionary<string, JObject> stashNow)
    {
        var sum = new Dictionary<string, int>();
        foreach (var pair in _carried)
        {
            if (!stashNow.ContainsKey(pair.Key))
            {
                sum[pair.Value.Tpl] = (sum.TryGetValue(pair.Value.Tpl, out var n) ? n : 0) + pair.Value.Count;
            }
        }

        foreach (var pair in now)
        {
            if (sum.ContainsKey(pair.Value.Tpl) && !_snapshot.ContainsKey(pair.Key))
            {
                sum[pair.Value.Tpl] -= pair.Value.Count;
            }
        }

        var result = new JObject();
        foreach (var pair in sum.Where(p => p.Value > 0))
        {
            result[pair.Key] = pair.Value;
        }

        return result;
    }

    private static float _dropSaveAt;
    private static int _signature; // what lay where at the last save

    /// <summary>
    /// A cheap picture of what lies where and how many: reading the whole stash for the comparison takes some 50 ms, so after a click that moved nothing it is not done (author 2026-11-30).
    /// Other changes (a name tag, folding) are saved by the regular save and the one at the end.
    /// </summary>
    private static int Signature(Stash stash)
    {
        var sum = 17;
        foreach (var root in stash.Grid.Items)
        {
            foreach (var item in root.GetAllItems())
            {
                var address = item.CurrentAddress;
                var one = ((string)item.Id).GetHashCode();
                one = unchecked(one * 31 + (address?.Container?.ID?.GetHashCode() ?? 0));
                one = unchecked(one * 31 + (address?.Container?.ParentItem is { } parent ? ((string)parent.Id).GetHashCode() : 0));
                one = unchecked(one * 31 + item.StackObjectsCount);
                one = unchecked(one * 31 + (int)item.PinLockState);
                one = unchecked(one * 31 + (item.Comp<FoldableComponent>()?.Folded == true ? 1 : 0));
                if (address is GridItemAddress grid)
                {
                    var at = grid.LocationInGrid;
                    one = unchecked(one * 31 + at.x * 1009 + at.y * 13 + (int)at.r);
                }

                sum = unchecked(sum + one * 486187739); // the order of the items does not matter
            }
        }

        return sum;
    }

    /// <summary>An item operation of ours (ItemMove) changed something: the stash is saved a moment later, not only after a mouse drop.</summary>
    internal static void Touch()
    {
        if (Active && _stash != null)
        {
            _dropSaveAt = Time.unscaledTime + 0.3f;
        }
    }

    /// <summary>After every drop (the mouse button let go) what changed in the stash is saved at once, like the messages do (author 2026-11-30); the save every 20 s stays.</summary>
    internal static async void DropTick()
    {
        if (!Active || _stash == null || VStash.IsOpen)
        {
            _dropSaveAt = 0f; // the window of ours sends every step itself (and the server confirms it): no second look at the whole stash after a mouse click
            return;
        }

        if (Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1))
        {
            _dropSaveAt = Time.unscaledTime + 0.3f; // the move of the game is through by then
        }

        if (_dropSaveAt <= 0f || Time.unscaledTime < _dropSaveAt || Input.GetMouseButton(0) || _syncing)
        {
            return;
        }

        _dropSaveAt = 0f;
        try
        {
            if (Signature(_stash) == _signature)
            {
                return; // nothing moved
            }

            await Sync(_stash, true);
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash screen: saving after a drop failed: " + e.Message);
        }
    }

    private static async void AutoSave(Stash stash)
    {
        while (Active && _stash == stash)
        {
            await Task.Delay(20000);
            if (Active && _stash == stash)
            {
                await Sync(stash, true);
            }
        }
    }

    // the inventory's stash screen is on the screen (from opening until the game closes it)
    private static bool _screenOpen;

    private static async void Closed()
    {
        _screenOpen = false;
        var stash = _stash;
        if (stash == null)
        {
            Active = false;
            return;
        }

        MessagesPanel.LockInput(true);
        try
        {
            StatsGuard.Revert();
            var work = FinalSync(stash);
            var finished = await Task.WhenAny(work, Task.Delay(10000));
            if (finished != work)
            {
                NotificationGate.Warn("The stash is still being saved, one moment.");
                NotificationGate.Message("Saving the inventory takes longer than usual, one moment...");
                Plugin.LogError("Stash screen: the save took longer than 10 seconds.");
            }

            await work;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash screen: closing failed: " + e);
        }
        finally
        {
            StatsGuard.End();
            StashBar.Hide();
            MenuStack.Pop("stash screen");
            _stash = null;
            _quietUntil = Time.unscaledTime + 10f;
            Active = false;
            MessagesPanel.LockInput(false);
        }
    }

    private static async Task FinalSync(Stash stash)
    {
        for (var attempt = 1; attempt <= 3; attempt++)
        {
            while (_syncing)
            {
                await Task.Delay(100);
            }

            if (await Sync(stash, true))
            {
                Plugin.Log("Stash screen saved.");
                NotificationGate.Message("Inventory saved, all went OK");
                return;
            }

            await Task.Delay(500);
        }

        // nothing is lost: what changed goes into a file
        try
        {
            var (added, removed, changed) = Difference(Current(stash));
            var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location), "pro-stash-unsaved-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ".json");
            System.IO.File.WriteAllText(file, new JObject { ["Added"] = new JArray(added), ["Removed"] = new JArray(removed), ["Changed"] = new JArray(changed) }.ToString());
            Plugin.LogError("Stash screen: the changes could not be sent. They are in " + file);
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash screen: could not write the recovery file: " + e.Message);
        }

        NotificationGate.Warn("The stash changes could not be saved (see log).");
        NotificationGate.Message("Inventory NOT saved! The changes are in a file, see log.");
    }

    private static async Task<JObject> Post(string route, JObject body)
    {
        var reply = await ProServer.Ask(Route + route, (body ?? new JObject()).ToString(Formatting.None));
        if (!((bool?)reply["Ok"] ?? false))
        {
            throw new Exception((string)reply["Error"] ?? "no reply");
        }

        return reply;
    }
}

/// <summary>
/// Items of a container you loot are "unknown" until they are searched; the screen would show question marks, take search time and
/// count searching (experience, skill). While the stash screen (or one of our trader screens) is open, the search state of every item
/// is "known" and no container reports unknown contents. The methods are found by their names in the game's assembly, so a changed
/// game version only means the patch is not installed (the log says how many were).
/// </summary>
public static class SearchGuard
{
    public static void Install()
    {
        var harmony = new Harmony("pro.stashsearch");
        var patched = 0;
        foreach (var type in Types(typeof(GamePlayerOwner).Assembly))
        {
            MethodInfo[] methods;
            try
            {
                methods = type.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            }
            catch (Exception)
            {
                continue;
            }

            bool Has(string name) => methods.Any(m => m.Name == name);
            foreach (var method in methods.Where(m => m.ReturnType == typeof(bool) && !m.IsAbstract && m.GetMethodBody() != null))
            {
                // IsSearched(SearchableItem) is what the container panel asks (SearchableView.UpdateSearchState): false shows the red "?" tile
                var known = (method.Name == "IsItemKnown" && Has("SetItemAsKnown")) || (method.Name == "IsSearched" && Has("SearchContents"));
                var unknown = method.Name == "ContainsUnknownItems" && Has("SearchContents");
                var examined = method.Name == "Examined" && type.Name.IndexOf("Controller", StringComparison.Ordinal) >= 0 &&
                               method.GetParameters().Length == 1 && typeof(EFT.InventoryLogic.Item).IsAssignableFrom(method.GetParameters()[0].ParameterType);
                if (!known && !unknown && !examined)
                {
                    continue;
                }

                try
                {
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(SearchGuard), unknown ? nameof(UnknownPre) : examined ? nameof(ExaminedPre) : nameof(KnownPre)));
                    patched++;
                    Plugin.Log("Search guard: patched " + type.FullName + "." + method.Name + ".");
                }
                catch (Exception e)
                {
                    Plugin.LogError("Search guard: " + type.FullName + "." + method.Name + ": " + e.Message);
                }
            }
        }

        // belt and braces: whatever controller the panel asks, in the stash screen its "unsearched" tile is switched off and the contents are shown
        try
        {
            var view = Types(typeof(GamePlayerOwner).Assembly).FirstOrDefault(t => t.Name == "SearchableView" && t.GetMethod("UpdateSearchState", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) != null);
            if (view != null)
            {
                foreach (var name in new[] { "UpdateSearchState", "Show" })
                {
                    foreach (var method in view.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Where(m => m.Name == name))
                    {
                        harmony.Patch(method, postfix: new HarmonyMethod(typeof(SearchGuard), nameof(ViewPost)));
                        patched++;
                        Plugin.Log("Search guard: patched " + view.FullName + "." + name + " (view).");
                    }
                }
            }
            else
            {
                Plugin.LogError("Search guard: SearchableView not found.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Search guard: SearchableView: " + e.Message);
        }

        Plugin.Log("Search guard: " + patched + " method(s) patched.");
    }

    private static bool _viewLogged;

    private static void ViewPost(object __instance)
    {
        if (!Guarding || __instance == null)
        {
            return;
        }

        try
        {
            var trav = HarmonyLib.Traverse.Create(__instance);
            foreach (var field in new[] { "_unsearchedPanel", "_searchButton", "_unsearchedButtonLoader" })
            {
                var target = trav.Field(field).GetValue();
                (target as Component)?.gameObject.SetActive(false);
                (target as GameObject)?.SetActive(false);
            }

            if (!_viewLogged)
            {
                _viewLogged = true;
                Plugin.Log("Search guard: the container panel's search tile was switched off.");
            }

            var grids = trav.Field("_onShowGrids").GetValue();
            grids?.GetType().GetMethod("Invoke", Type.EmptyTypes)?.Invoke(grids, null);
        }
        catch (Exception e)
        {
            Plugin.LogError("Search guard view: " + e.Message);
        }
    }

    private static IEnumerable<Type> Types(Assembly assembly)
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

    private static bool Guarding => StashScreen.Active || LocalTrade.Active || (VStash.IsOpen && !VStash.Searching); // a looted body or container is searched (author 2026-12-05)

    private static bool ExaminedPre(ref bool __result, object[] __args)
    {
        if (!(StashScreen.Active || LocalTrade.Active || VStash.IsOpen) && !CaseTiles.HoldsAny(__args))
        {
            return true;
        }

        __result = true;
        return false;
    }

    private static bool KnownPre(ref bool __result, object[] __args)
    {
        if (!Guarding && !CaseTiles.HoldsAny(__args))
        {
            return true;
        }

        __result = true;
        return false;
    }

    private static bool UnknownPre(ref bool __result, object[] __args)
    {
        if (!Guarding && !CaseTiles.HoldsAny(__args))
        {
            return true;
        }

        __result = false;
        return false;
    }
}
