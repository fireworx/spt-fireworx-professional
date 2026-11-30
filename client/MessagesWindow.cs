using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using JsonType;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The new message window (TODO 17, author 2026-11-26, notes/PLAN-Nachrichten.md), step 2: three columns. Left the senders, in the middle the texts of the messages of the sender and
/// below them the virtual stash (the items of those messages, as the game's own grid), right our stash (the real one, loaded like the stash screen does it). Step 3: items are dragged out of the virtual stash into the stash (the virtual stash takes nothing back: a
/// blocked grid). What is found in the stash that came from a message is sent to the server first (the stash delta), then the message gives it up (/pro/mail/taken); an item that does not fit
/// is refused by the grid and stays in the message.
/// </summary>
/// <summary>The virtual stash of a message: once locked it takes nothing from outside, but what is in it can be moved around inside it (author 2026-11-26: moving inside the virtual stash showed "Item is incompatible").</summary>
internal sealed class MessageGrid : CornucopiaGrid
{
    public bool Locked;

    public MessageGrid(string id, int width, int height, bool canStretch, ItemFilter[] filters, CompoundItem parent)
        : base(id, width, height, canStretch, filters, parent)
    {
    }

    public override bool CheckCompatibility(Item item) => (!Locked || Unplaced(item)) && base.CheckCompatibility(item);

    /// <summary>Only an item that has no place at all is let in: that is the grid packing its own items again after a removal (CornucopiaGrid.RemoveInternal, asking such an item for its parent throws). An item that lies somewhere (here, the stash) is refused: the virtual stash is only emptied, nothing is moved inside it or put into it (author 2026-11-26: moving inside made the game throw).</summary>
    internal bool Unplaced(Item item)
    {
        try
        {
            return item.Parent == null;
        }
        catch (Exception)
        {
            return true;
        }
    }
}

/// <summary>
/// Diagnosis (author 2026-11-26, "Item is incompatible" while dragging in the message window): while the window is open, every time one of its two grids refuses an item the reason goes to the log
/// (once for each item and grid). A refusal of the game that comes from somewhere else than the grid check does not show up here, and that is a result as well.
/// </summary>
internal sealed class MessagesRefusalPatch : SPT.Reflection.Patching.ModulePatch
{
    private static readonly HashSet<string> Seen = new HashSet<string>();

    protected override System.Reflection.MethodBase GetTargetMethod()
    {
        return HarmonyLib.AccessTools.Method(typeof(Grid), nameof(Grid.CheckCompatibility));
    }

    [SPT.Reflection.Patching.PatchPostfix]
    private static void Postfix(Grid __instance, Item item, bool __result)
    {
        if (__result || !MessagesWindow.Visible || item == null)
        {
            return;
        }

        var name = MessagesWindow.NameOf(__instance);
        if (name == null || !Seen.Add(item.Id + "|" + name))
        {
            return;
        }

        var compound = item as CompoundItem;
        var why = new List<string>();
        if (item.IsSpecialSlotOnly) { why.Add("special slot only"); }
        if (__instance is MessageGrid g && g.Locked && !g.Unplaced(item)) { why.Add("locked: the item has a place already (nothing is moved inside or put into the virtual stash)"); }
        if (__instance.ParentItem.ForbidMissingVitalParts && compound != null && compound.MissingVitalParts.Any()) { why.Add("missing vital parts"); }
        if (__instance.ParentItem.ForbidNonEmptyContainers && compound != null && compound.Grids.Any(x => x.Items.Any())) { why.Add("not empty"); }
        if (why.Count == 0) { why.Add("filter or parent check"); }
        Plugin.Log("TEST messages window: the " + name + " refuses " + item.ShortName.Localized() + " (" + item.TemplateId + ") [" + string.Join(", ", why) + "] - ok.");
    }
}

internal static class MessagesWindow
{
    private const string CanvasName = "Openworld messages window";
    private const int Columns = 10;

    private sealed class Note
    {
        public long Time;
        public string Text = "";
        public List<Item> Items = new List<Item>();
    }

    private sealed class Sender
    {
        public string Id = "";
        public string Name = "";
        public long Last;
        public int Unread;
        public bool Seen;
        public List<Note> Notes = new List<Note>();
        // the virtual stash of this sender, built once (the items live in it; it is shown again and again without being built again)
        public CompoundItem Box;
        public ItemController BoxController;
        // what the box held when it was built: the stack size of each item of the messages, and the ids of what is inside them (rounds, parts)
        public Dictionary<string, int> Built = new Dictionary<string, int>();
        public HashSet<string> Inner = new HashSet<string>();
    }

    private static GameObject _canvas;
    private static List<Sender> _senders = new List<Sender>();
    private static string _selected;
    private static Stash _stash;
    private static RectTransform _senderList, _middle, _rightHolder;
    private static readonly List<ContainedGridsView> Views = new List<ContainedGridsView>();
    private static ContainedGridsView _template;
    private static bool _opening;
    // Transfer only at the hideout and at the traders (author 2026-11-26): there the stash is the third column and items can be dragged; on the road the window only shows the messages and what they hold
    private static bool _transfer;
    // at a trader the items go into the carried gear (vest, backpack, pockets, secure container), not into the real stash (author 2026-11-26: trader stash or inventory; the trader stash and the switch come later)
    private static bool _carried, _guarded;
    // at a trader the right column switches between the carried gear and the trader's rented stash (author 2026-11-26: trader stash or inventory)
    private static bool _targetRent;
    private static RectTransform _switchRow;

    /// <summary>The window is on the screen (the inventory behind it is then not drawn, see InventoryBehind).</summary>
    internal static bool Shown => _canvas != null;

    private static bool RentOffered => RentStashScreen.Active && RentStashScreen.Stash != null && RentStashScreen.Controller != null;

    /// <summary>The player is at the hideout (the PROFESSIONAL tab then has its HIDEOUT column with the messages entry).</summary>
    internal static bool InHideout()
    {
        var player = GamePlayerOwner.MyPlayer;
        return player != null && (ZoneService.InHideoutZone || ZoneService.PlayerInHideoutZone(player));
    }

    internal static bool CanTransfer()
    {
        var player = GamePlayerOwner.MyPlayer;
        return player != null && (ZoneService.InAnyZone || ZoneService.InHideoutZone || ZoneService.PlayerInHideoutZone(player) || RentStashScreen.Active || DoorInteraction.TradersNear(player) != null);
    }

    internal static bool Visible => _canvas != null;

    /// <summary>Which grid of the window this is, for the diagnosis log: the virtual stash, the stash, or null (a grid that is not ours).</summary>
    internal static string NameOf(Grid grid)
    {
        if (grid is MessageGrid locked)
        {
            return "virtual stash (locked " + locked.Locked + ")";
        }

        return _stash != null && ReferenceEquals(_stash.Grid, grid) ? "stash" : null;
    }

    public static async void Open()
    {
        if (_canvas != null || _opening)
        {
            return;
        }

        _opening = true;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return;
            }

            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mail/all", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Messages window: " + reply["Error"]);
                NotificationGate.Warn("Could not read the messages.");
                return;
            }

            Read(reply);
            _transfer = CanTransfer();
            _carried = _transfer && !InHideout();
            _targetRent = false;
            _stash = _transfer && !_carried ? await StashScreen.OpenForParts() : null;
            _transfer = _transfer && (_stash != null || _carried);
            if (_carried)
            {
                StatsGuard.Begin(player.Profile); // taking things into the gear is no looting (as Mail.Take does it)
                _guarded = true;
            }

            if (_stash != null)
            {
                WhoIsRefused();
            }
            Build();
            MenuStack.Push("messages", null);
            MessagesPanel.LockInput(true);
            Plugin.Log("TEST messages window: " + _senders.Count + " sender(s), " + _senders.Sum(s => s.Notes.Count) + " message(s), " + _senders.Sum(s => s.Notes.Sum(n => n.Items.Count)) + " item(s) in the virtual stashes, mode " + (_carried ? "transfer into the carried gear (trader)" : _transfer ? "transfer (hideout, stash loaded)" : "read only (on the road)") + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: " + e);
            NotificationGate.Warn("The message window could not be opened, see log.");
            Close();
        }
        finally
        {
            _opening = false;
        }
    }

    /// <summary>
    /// Diagnosis (author 2026-11-26, screenshot: dragging a rifle onto the stash showed "Item is incompatible"): asks the stash grid itself which items of the messages it refuses and why. The grid refuses
    /// an item that is only for special slots, a weapon with missing vital parts (when the stash forbids that) and a non-empty container (when the stash forbids that), or by its filters.
    /// </summary>
    private static void WhoIsRefused()
    {
        try
        {
            var grid = _stash.Grid;
            var refused = new List<string>();
            var all = 0;
            foreach (var item in _senders.SelectMany(s => s.Notes.SelectMany(n => n.Items)))
            {
                all++;
                if (grid.CheckCompatibility(item))
                {
                    continue;
                }

                var compound = item as CompoundItem;
                var why = new List<string>();
                if (item.IsSpecialSlotOnly) { why.Add("special slot only"); }
                if (_stash.ForbidMissingVitalParts && compound != null && compound.MissingVitalParts.Any()) { why.Add("missing vital parts (stash forbids them)"); }
                if (_stash.ForbidNonEmptyContainers && compound != null && compound.Grids.Any(g => g.Items.Any())) { why.Add("not empty (stash forbids that)"); }
                if (why.Count == 0) { why.Add("filter or parent check"); }
                refused.Add(item.ShortName.Localized() + " [" + string.Join(", ", why) + "]");
            }

            Plugin.Log("TEST messages window: the stash refuses " + refused.Count + " of " + all + " message item(s)" + (refused.Count > 0 ? ": " + string.Join("; ", refused.Take(12)) : "") + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: asking the stash failed: " + e.Message);
        }
    }

    private static void Read(JObject reply)
    {
        _senders = new List<Sender>();
        var factory = Singleton<ItemFactory>.Instance;
        foreach (var message in (reply["Messages"] as JArray ?? new JArray()).OrderByDescending(x => (long?)x["Time"] ?? 0))
        {
            var dialogId = (string)message["DialogId"] ?? "";
            var name = dialogId == "656f0f98d80a697f855d34b1" ? "Hideout delivery" : (dialogId + " Nickname").Localized();
            if (string.IsNullOrWhiteSpace(name) || name == dialogId + " Nickname")
            {
                name = dialogId;
            }

            var sender = _senders.FirstOrDefault(s => s.Id == dialogId);
            if (sender == null)
            {
                sender = new Sender { Id = dialogId, Name = name };
                _senders.Add(sender);
            }

            var text = (string)message["Text"];
            if (string.IsNullOrWhiteSpace(text))
            {
                var template = (string)message["TemplateId"];
                text = string.IsNullOrWhiteSpace(template) ? "" : template.Localized();
            }

            var note = new Note { Time = (long?)message["Time"] ?? 0, Text = text ?? "" };
            foreach (var parcel in message["Parcels"] as JArray ?? new JArray())
            {
                var rootId = (string)parcel["RootId"];
                try
                {
                    var flat = parcel["Items"].ToString().ParseJsonTo<FlatItem[]>();
                    var tree = factory.FlatItemsToTree(flat, true);
                    if (tree.Items != null && tree.Items.TryGetValue(rootId, out var root) && root != null)
                    {
                        note.Items.Add(root);
                    }
                }
                catch (Exception e)
                {
                    Plugin.LogError("Messages window: item " + rootId + " failed: " + e.Message);
                }
            }

            sender.Last = Math.Max(sender.Last, note.Time);
            sender.Notes.Add(note);
        }

        var unread = reply["Unread"] as JObject;
        foreach (var sender in _senders)
        {
            sender.Unread = (int?)unread?[sender.Id] ?? 0;
        }

        MailCounts.Set(reply);
        _senders = _senders.OrderByDescending(s => s.Last).ToList();
        _selected = _senders.Select(s => s.Id).FirstOrDefault();
    }

    private static bool _closing, _taking;
    // the button that was pressed once and asks again (a second press does it): "tidy" or "delete" + the sender
    private static string _armed;
    private static float _nextCheck;

    /// <summary>Closes the window; what was dragged into the stash is sent and taken out of its message first (so nothing is in both places).</summary>
    public static async void Close()
    {
        if (_closing)
        {
            return;
        }

        _closing = true;
        try
        {
            // a check that is still running (sender or target changed just before) is waited for, then everything is checked once more
            for (var wait = 0; wait < 100 && _taking; wait++)
            {
                await System.Threading.Tasks.Task.Delay(100);
            }

            Plugin.Log("TEST messages window: closing, check wanted " + (_canvas != null && (_stash != null || _carried) && _transfer) + " (stash " + (_stash != null) + ", carried " + _carried + ", busy " + _taking + ") - ok.");
            if (_canvas != null && (_stash != null || _carried))
            {
                await TakeCheck();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: closing: " + e);
        }
        finally
        {
            Destroy();
            _closing = false;
        }
    }

    /// <summary>
    /// Items of the messages that are in the stash now (dragged there): the stash changes go to the server first, then the messages give the items up. If the stash could not be sent, nothing is taken
    /// out of a message (the next try sends again), so an item is never gone from both places.
    /// </summary>
    private static async System.Threading.Tasks.Task TakeCheck()
    {
        if (_taking || (_stash == null && !_carried) || !_transfer)
        {
            return;
        }

        // what left the messages (author 2026-11-29: money dragged onto a stack of the stash merged with it, the message kept the sum and gave it again). Not "which item is in the stash now",
        // but "what of the message is no longer in its box": gone items are taken, and of stacks (money, ammo, barter) exactly the amount that is missing in the box.
        var changes = new Dictionary<string, int>(); // item of a message -> what stays of it (0 = nothing)
        var names = new List<string>();
        var rebuild = new List<Sender>();
        // what lies in the target now (the stash, or at a trader the carried gear): an item found there has left its message, whatever its box still lists
        var target = new HashSet<string>();
        try
        {
            var home = _carried ? GamePlayerOwner.MyPlayer?.Profile?.Inventory?.Equipment : (Item)_stash;
            if (home != null)
            {
                target.UnionWith(home.GetAllItems().Select(x => (string)x.Id));
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: reading the target of the take check: " + e.Message);
        }

        foreach (var sender in _senders.Where(s => s.Box != null))
        {
            var inBox = sender.Box.GetAllItems().Where(x => !ReferenceEquals(x, sender.Box) && !target.Contains(x.Id) && LiesIn(x, sender.Box)).ToList();
            var ids = new HashSet<string>(inBox.Select(x => (string)x.Id));
            var roots = sender.Notes.SelectMany(n => n.Items).Where(i => sender.Built.ContainsKey(i.Id)).ToList();
            foreach (var single in roots.Where(i => i.StackMaxSize <= 1 && !ids.Contains(i.Id)))
            {
                changes[single.Id] = 0;
                names.Add(single.ShortName.Localized());
            }

            foreach (var kind in roots.Where(i => i.StackMaxSize > 1).GroupBy(i => (string)i.TemplateId))
            {
                var there = inBox.Where(x => (string)x.TemplateId == kind.Key && !sender.Inner.Contains(x.Id)).Sum(x => x.StackObjectsCount);
                var before = kind.Sum(i => sender.Built[i.Id]);
                if (there >= before)
                {
                    continue; // all of it still lies in the box (moved or merged inside it)
                }

                var left = there;
                var stays = new Dictionary<string, int>();
                foreach (var item in kind)
                {
                    stays[item.Id] = ids.Contains(item.Id) ? Math.Min(item.StackObjectsCount, left) : 0;
                    left -= stays[item.Id];
                }

                if (left > 0)
                {
                    var first = kind.First();
                    stays[first.Id] += left; // a part split off inside the box stays with the message
                    rebuild.Add(sender);
                }

                foreach (var item in kind.Where(i => stays[i.Id] != sender.Built[i.Id]))
                {
                    changes[item.Id] = stays[item.Id];
                    names.Add(item.ShortName.Localized());
                }
            }
        }

        var listed = _senders.Where(s => s.Box != null).SelectMany(s => s.Notes.SelectMany(n => n.Items).Where(i => s.Built.ContainsKey(i.Id)).Select(i => (Sender: s, Item: i))).ToList();
        Plugin.Log("TEST messages window: take check, " + _senders.Count(s => s.Box != null) + " sender box(es), " + listed.Count + " message item(s) of which " + listed.Count(x => LiesIn(x.Item, x.Sender.Box)) + " lie in their box, "
                   + target.Count + " item(s) in the target, " + changes.Count + " to take off the messages - ok.");
        if (changes.Count == 0)
        {
            return;
        }

        _taking = true;
        try
        {
            var rent = _carried && RentOffered;
            if (rent && !await RentStashScreen.SaveNow())
            {
                NotificationGate.Warn("The trader's stash could not be saved, the items stay in your messages for now.");
                return;
            }

            if (_stash != null && !await StashScreen.SyncNow(_stash))
            {
                NotificationGate.Warn("The stash could not be saved, the items stay in your messages for now.");
                return;
            }

            var body = new JObject { ["RootIds"] = new JArray(), ["Counts"] = JObject.FromObject(changes) };
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mail/taken", body.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Messages window: the messages did not give the items up: " + reply["Error"]);
                NotificationGate.Warn("The messages could not be updated (see log).");
                return;
            }

            foreach (var sender in _senders)
            {
                foreach (var note in sender.Notes)
                {
                    note.Items.RemoveAll(i => changes.TryGetValue(i.Id, out var count) && count == 0);
                    foreach (var item in note.Items.Where(i => changes.ContainsKey(i.Id)))
                    {
                        item.StackObjectsCount = changes[item.Id];
                        sender.Built[item.Id] = changes[item.Id];
                    }
                }
            }

            foreach (var sender in rebuild.Distinct())
            {
                sender.Box = null;
                sender.BoxController = null;
            }

            if (_carried && _guarded)
            {
                StatsGuard.Revert();
            }

            var list = string.Join(", ", names.Distinct());
            NotificationGate.Message(list + " taken out of your messages.");
            Plugin.Log("TEST messages window: " + changes.Count + " item(s) taken out of their messages (" + list + "; stays: " + string.Join(", ", changes.Values) + ") - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: taking items: " + e);
        }
        finally
        {
            _taking = false;
        }
    }

    /// <summary>The item really lies in this box (its own place leads up to it), not only listed by one of its grids.</summary>
    private static bool LiesIn(Item item, Item box)
    {
        for (var step = 0; item != null && step < 20; step++)
        {
            var parent = item.CurrentAddress?.Container?.ParentItem;
            if (ReferenceEquals(parent, box))
            {
                return true;
            }

            item = ReferenceEquals(parent, item) ? null : parent;
        }

        return false;
    }

    /// <summary>Notes what the box of a sender holds when it is built.</summary>
    private static void Remember(Sender sender)
    {
        sender.Built.Clear();
        sender.Inner.Clear();
        foreach (var root in sender.Notes.SelectMany(n => n.Items))
        {
            sender.Built[root.Id] = root.StackObjectsCount;
            foreach (var child in root.GetAllItems().Where(x => !ReferenceEquals(x, root)))
            {
                sender.Inner.Add(child.Id);
            }
        }
    }
    private static bool _takingAll;

    /// <summary>
    /// TAKE ALL (author 2026-11-27): every item of the conversation goes to the target, one after the other: into the stash at the hideout (the server puts them there, as Mail.Take did), into the carried gear
    /// at a trader (a copy goes through LocalTrade.Give: backpack, vest, pockets, secure container last), into the trader's rented stash when that side is chosen. What finds no room stays in its message.
    /// The messages give up the taken items afterwards (/pro/mail/taken), the same as after dragging.
    /// </summary>
    private static async void TakeAll(Sender sender)
    {
        if (_takingAll || _taking || !_transfer || _canvas == null)
        {
            return;
        }

        await TakeCheck(); // what was dragged out before is taken off the messages first

        _takingAll = true;
        _taking = true;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var pairs = sender.Notes.SelectMany(n => n.Items.Select(i => (Note: n, Item: i))).ToList();
            if (player == null || pairs.Count == 0)
            {
                return;
            }

            var toRent = _carried && _targetRent && RentOffered;
            var taken = new List<(Note Note, Item Item)>();
            foreach (var (note, item) in pairs)
            {
                var ok = false;
                try
                {
                    if (!_carried)
                    {
                        var flat = JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(new[] { item }).ToJson());
                        var stored = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mail/send", new JObject { ["Items"] = flat }.ToString(Newtonsoft.Json.Formatting.None)));
                        ok = (bool?)stored["Ok"] ?? false;
                        if (!ok)
                        {
                            Plugin.LogError("Messages window: take all, the stash refused " + item.ShortName.Localized() + ": " + stored["Error"]);
                        }
                    }
                    else
                    {
                        var copy = item.CloneItem(player.InventoryController);
                        ok = toRent ? await RentStashScreen.PutBackIntoStash(copy) : await LocalTrade.Give(player, copy, false);
                    }
                }
                catch (Exception e)
                {
                    Plugin.LogError("Messages window: take all, " + item.ShortName.Localized() + ": " + e.Message);
                }

                if (ok)
                {
                    taken.Add((note, item));
                }
            }

            if (toRent && taken.Count > 0 && !await RentStashScreen.SaveNow())
            {
                NotificationGate.Warn("The trader's stash could not be saved, the items stay in your messages for now.");
                return;
            }

            if (taken.Count > 0)
            {
                var ids = taken.Select(x => (string)x.Item.Id).ToList();
                var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/mail/taken", new JObject { ["RootIds"] = new JArray(ids) }.ToString(Newtonsoft.Json.Formatting.None)));
                if (!((bool?)reply["Ok"] ?? false))
                {
                    Plugin.LogError("Messages window: take all, the messages did not give the items up: " + reply["Error"]);
                    NotificationGate.Warn("The messages could not be updated (see log).");
                    return;
                }

                foreach (var x in taken)
                {
                    x.Note.Items.Remove(x.Item);
                }

                sender.Box = null; // the box is built again without them
                sender.BoxController = null;
                if (_carried && _guarded)
                {
                    StatsGuard.Revert();
                }

                if (!_carried && _stash != null)
                {
                    // the stash changed on the server: load it again so that the window shows what is in it
                    await StashScreen.CloseParts(_stash);
                    _stash = await StashScreen.OpenForParts();
                }
            }

            var where = toRent ? "the trader's stash" : _carried ? "your inventory" : "your stash";
            var left = pairs.Count - taken.Count;
            NotificationGate.Message(taken.Count + " of " + pairs.Count + " item(s) are in " + where + "." + (left > 0 ? " " + left + " stay in your messages (no room?)." : ""));
            Plugin.Log("TEST messages window: take all, " + taken.Count + " of " + pairs.Count + " item(s) into " + (toRent ? "the trader stash" : _carried ? "the carried gear" : "the stash") + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: take all: " + e);
        }
        finally
        {
            _takingAll = false;
            _taking = false;
            if (_canvas != null)
            {
                FillSenders();
                FillMiddle();
                FillStash();
            }
        }
    }

    private static void Destroy()
    {
        MenuStack.Pop("messages");
        foreach (var view in Views)
        {
            try
            {
                if (view != null)
                {
                    view.Close();
                }
            }
            catch (Exception e)
            {
                Plugin.LogError("Messages window: closing a grid view failed: " + e.Message);
            }
        }

        Views.Clear();
        MailCounts.Refresh(); // the numbers behind the menu button (unread, all, with items) follow what was taken or deleted (author 2026-11-28)
        var wasOpen = _canvas != null;
        if (_canvas != null)
        {
            UnityEngine.Object.Destroy(_canvas);
            _canvas = null;
        }

        if (_stash != null)
        {
            var stash = _stash;
            _stash = null;
            _ = StashScreen.CloseParts(stash);
        }

        if (_guarded)
        {
            _guarded = false;
            StatsGuard.Revert();
            StatsGuard.End();
        }

        _carried = false;
        if (wasOpen)
        {
            MessagesPanel.LockInput(false);
        }
    }

    private static float _dropCheckAt;

    /// <summary>
    /// After every drop (the mouse button let go) the messages give up in the background what has left them, as a purchase or a move into the stash counts at once (author 2026-11-30: the
    /// check at closing alone missed takes). The window is not built anew; nothing can be put back into a message, so nothing can get lost by it.
    /// </summary>
    private static async void DropCheck()
    {
        _dropCheckAt = 0f;
        try
        {
            await TakeCheck();
            var sender = _senders.FirstOrDefault(s => s.Id == _selected);
            if (_canvas != null && !_closing && sender != null && sender.Box == null)
            {
                FillMiddle(); // a part split off stays with the message: its box is built again
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: check after a drop: " + e.Message);
        }
    }

    /// <summary>Every frame: Escape closes the window; after a drop the take check runs.</summary>
    public static void Tick()
    {
        if (_canvas == null)
        {
            _dropCheckAt = 0f;
            return;
        }

        if (_transfer && (_stash != null || _carried) && (Input.GetMouseButtonUp(0) || Input.GetMouseButtonUp(1)))
        {
            _dropCheckAt = Time.unscaledTime + 0.3f; // the move of the game is through by then
        }

        if (_dropCheckAt > 0f && Time.unscaledTime >= _dropCheckAt && !Input.GetMouseButton(0) && !_closing && !_taking && !_takingAll)
        {
            DropCheck();
        }

        if (GamePlayerOwner.MyPlayer == null)
        {
            Close();
        }
        else if (Input.GetKeyDown(KeyCode.Escape))
        {
            MessagesPanel.EscapeFrame = Time.frameCount; // the inventory behind must not close with it
            Close();
        }

    }

    /// <summary>Every frame (LateUpdate): the raid keeps hiding the pointer.</summary>
    public static void LateTick()
    {
        if (_canvas != null)
        {
            Cursor.visible = true;
            Cursor.lockState = CursorLockMode.None;
        }
    }

    private static void Build()
    {
        var stale = GameObject.Find(CanvasName);
        if (stale != null)
        {
            UnityEngine.Object.Destroy(stale);
        }

        _canvas = new GameObject(CanvasName, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = _canvas.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 60;
        var scaler = _canvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 1f;

        var veil = MessagesPanel.Node(_canvas.transform, "veil");
        MessagesPanel.Stretch(veil);
        veil.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.55f);

        var window = MessagesPanel.Node(_canvas.transform, "window");
        window.anchorMin = window.anchorMax = window.pivot = new Vector2(0.5f, 0.5f);
        window.sizeDelta = new Vector2(1840f, 1000f);
        window.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 255);
        var edge = MessagesPanel.Node(window, "edge");
        edge.anchorMin = new Vector2(0f, 1f);
        edge.anchorMax = new Vector2(1f, 1f);
        edge.pivot = new Vector2(0.5f, 1f);
        edge.sizeDelta = new Vector2(0f, 3f);
        edge.gameObject.AddComponent<Image>().color = MessagesPanel.Gold;

        var column = MessagesPanel.Node(window, "column");
        MessagesPanel.Stretch(column);
        MessagesPanel.Vertical(column, 14f, new RectOffset(30, 30, 24, 22));

        var head = MessagesPanel.Node(column, "head");
        MessagesPanel.Horizontal(head, 16f);
        var title = MessagesPanel.Text(head, "MESSAGES", 40f, MessagesPanel.Ink, true);
        title.characterSpacing = 4f;
        title.enableWordWrapping = false;
        MessagesPanel.Flexible(title.gameObject, 1f, 0f);
        MessagesPanel.Button(head, "CLOSE  [ESC]", Close, true, 190f, false);

        var body = MessagesPanel.Node(column, "body");
        MessagesPanel.Horizontal(body, 28f).childAlignment = TextAnchor.UpperLeft;
        MessagesPanel.Flexible(body.gameObject, 1f, 1f);

        // 1. the senders
        var left = MessagesPanel.Node(body, "left");
        MessagesPanel.Vertical(left, 8f, new RectOffset(0, 0, 0, 0));
        MessagesPanel.Fixed(left.gameObject, 300f);
        MessagesPanel.Heading(left, "FROM");
        _senderList = MessagesPanel.Scroll(left);

        // 2. the content of the messages, below it the virtual stash
        var middle = MessagesPanel.Node(body, "middle");
        MessagesPanel.Vertical(middle, 10f, new RectOffset(0, 0, 0, 0));
        MessagesPanel.Flexible(middle.gameObject, 1f, 1f);
        _middle = middle;

        // 3. our stash (only where the items can be taken: at the hideout and the traders)
        _rightHolder = null;
        if (_transfer)
        {
            var right = MessagesPanel.Node(body, "right");
            MessagesPanel.Vertical(right, 8f, new RectOffset(0, 0, 0, 0));
            MessagesPanel.Fixed(right.gameObject, 640f);
            MessagesPanel.Heading(right, _carried ? "GIVE TO" : "STASH");
            _switchRow = null;
            if (_carried)
            {
                _switchRow = MessagesPanel.Node(right, "switch");
                MessagesPanel.Horizontal(_switchRow, 8f);
                FillSwitch();
            }

            _rightHolder = MessagesPanel.Scroll(right);
        }

        FillSenders();
        FillMiddle();
        if (_transfer)
        {
            FillStash();
        }

        MarkRead(_senders.FirstOrDefault(s => s.Id == _selected));
    }

    /// <summary>A conversation that is shown counts as read: the server sets the game's counter of its unread messages to zero (the *n in the list stays until the window is opened again).</summary>
    private static async void MarkRead(Sender sender)
    {
        if (sender == null || sender.Seen)
        {
            return;
        }

        sender.Seen = true;
        if (sender.Unread == 0)
        {
            return;
        }

        try
        {
            await RequestHandler.PostJsonAsync("/pro/mail/read", new JObject { ["DialogId"] = sender.Id }.ToString(Newtonsoft.Json.Formatting.None));
            MailCounts.Read(sender.Unread);
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: marking read: " + e.Message);
        }
    }

    /// <summary>The sender is changed: what was dragged into the stash so far is sent first (one delta for all of it), then the other sender shows (author 2026-11-26: not a refresh at every drop).</summary>
    private static async void Switch(Sender sender)
    {
        try
        {
            await TakeCheck();
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: switching: " + e.Message);
        }

        if (_canvas == null)
        {
            return;
        }

        _selected = sender.Id;
        _armed = null;
        MarkRead(sender);
        FillSenders();
        FillMiddle();
    }

    private static void FillSenders()
    {
        for (var i = _senderList.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(_senderList.GetChild(i).gameObject);
        }

        if (_senders.Count == 0)
        {
            var none = MessagesPanel.Text(_senderList, "No messages.", 20f, MessagesPanel.Dim, false);
            none.enableWordWrapping = true;
            return;
        }

        foreach (var sender in _senders)
        {
            var id = sender.Id;
            var items = sender.Notes.Sum(n => n.Items.Count);
            MessagesPanel.Button(_senderList, sender.Name + (items > 0 ? "  [" + items + "]" : "") + (sender.Unread > 0 ? "  *" + sender.Unread : ""), () => Switch(sender), true, 280f, id == _selected);
        }

        // tidy up: the conversations without items go (never one that holds items)
        var empty = _senders.Count(s => s.Notes.All(n => n.Items.Count == 0));
        if (empty > 0)
        {
            MessagesPanel.Button(_senderList, _armed == "tidy" ? "SURE? CLICK AGAIN" : "TIDY UP  (" + empty + ")", () =>
            {
                if (_armed != "tidy")
                {
                    _armed = "tidy";
                    FillSenders();
                    return;
                }

                _armed = null;
                DoDelete(null);
            }, true, 280f, false, new Color32(197, 160, 72, 255));
        }
    }

    /// <summary>Deletes one conversation (its id) or tidies up (null): the server does it, the lists follow.</summary>
    private static async void DoDelete(string dialogId)
    {
        try
        {
            var reply = JObject.Parse(dialogId == null
                ? await RequestHandler.PostJsonAsync("/pro/mail/tidy", "{}")
                : await RequestHandler.PostJsonAsync("/pro/mail/delete", new JObject { ["DialogId"] = dialogId }.ToString(Newtonsoft.Json.Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "Could not delete.");
                return;
            }

            if (dialogId == null)
            {
                _senders.RemoveAll(s => s.Notes.All(n => n.Items.Count == 0));
            }
            else
            {
                _senders.RemoveAll(s => s.Id == dialogId);
            }

            if (_selected == null || !_senders.Any(s => s.Id == _selected))
            {
                _selected = _senders.Select(s => s.Id).FirstOrDefault();
            }

            NotificationGate.Message(dialogId == null ? "Tidied up: " + (int?)reply["Count"] + " conversation(s) deleted." : "Conversation deleted.");
            Plugin.Log("TEST messages window: " + (dialogId == null ? "tidy up deleted " + (int?)reply["Count"] + " conversation(s)" : "conversation deleted") + " - ok.");
            if (_canvas != null)
            {
                FillSenders();
                FillMiddle();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: deleting: " + e);
            NotificationGate.Warn("Could not delete, see log.");
        }
    }

    private static void ClearViews(RectTransform parent)
    {
        foreach (var view in parent.GetComponentsInChildren<ContainedGridsView>(true))
        {
            try
            {
                view.Close();
            }
            catch (Exception e)
            {
                Plugin.LogError("Messages window: closing a grid view failed: " + e.Message);
            }

            Views.Remove(view);
        }

        for (var i = parent.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(parent.GetChild(i).gameObject);
        }
    }

    private static void FillMiddle()
    {
        if (_middle == null)
        {
            return;
        }

        ClearViews(_middle);
        var sender = _senders.FirstOrDefault(s => s.Id == _selected);
        if (sender == null)
        {
            return;
        }

        MessagesPanel.Heading(_middle, sender.Name.ToUpperInvariant());
        if (sender.Notes.All(n => n.Items.Count == 0))
        {
            // a conversation without items can be deleted (never one with items: that would take them away)
            var key = "delete" + sender.Id;
            MessagesPanel.Button(_middle, _armed == key ? "SURE? CLICK AGAIN" : "DELETE CONVERSATION", () =>
            {
                if (_armed != key)
                {
                    _armed = key;
                    FillMiddle();
                    return;
                }

                _armed = null;
                DoDelete(sender.Id);
            }, true, 300f, false, new Color32(200, 90, 80, 255));
        }
        if (_transfer)
        {
            var count = sender.Notes.Sum(n => n.Items.Count);
            if (count > 0)
            {
                MessagesPanel.Button(_middle, "TAKE ALL (" + count + ")", () => TakeAll(sender), !_takingAll, 300f, false);
            }
        }

        var texts = MessagesPanel.Scroll(_middle);
        MessagesPanel.Flexible(texts.parent.parent.gameObject, 1f, 1f);
        foreach (var note in sender.Notes)
        {
            var when = note.Time > 0 ? DateTimeOffset.FromUnixTimeSeconds(note.Time).LocalDateTime.ToString("yyyy-MM-dd HH:mm") : "";
            var line = MessagesPanel.Text(texts, (when.Length > 0 ? when + "   " : "") + (note.Text.Length > 0 ? note.Text : "(no text)") + (note.Items.Count > 0 ? "   [" + note.Items.Count + " item(s)]" : ""), 20f, MessagesPanel.Ink, false);
            line.enableWordWrapping = true;
        }

        MessagesPanel.Heading(_middle, "VIRTUAL STASH");
        var holder = MessagesPanel.Scroll(_middle);
        MessagesPanel.Flexible(holder.parent.parent.gameObject, 1f, 1.4f);
        var items = sender.Notes.SelectMany(n => n.Items).ToList();
        if (items.Count == 0)
        {
            var empty = MessagesPanel.Text(holder, "Nothing is attached to the messages of " + sender.Name + ".", 20f, MessagesPanel.Dim, false);
            empty.enableWordWrapping = true;
            return;
        }

        try
        {
            if (sender.Box == null)
            {
                // big enough for every item even when large ones pack badly (twice the cells and some rows more)
                var cells = items.Sum(x => Math.Max(1, x.Template.Width) * Math.Max(1, x.Template.Height));
                var rows = Math.Max(6, cells * 2 / Columns + 8);
                sender.Box = BuildBox(items, rows, out var made);
                sender.BoxController = made;
                Remember(sender);
            }

            ShowGrid(holder, sender.Box, sender.BoxController, false);
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: the virtual stash could not be shown: " + e);
            MessagesPanel.Text(holder, "The items could not be shown (see log).", 20f, MessagesPanel.Dim, false);
        }
    }

    private static void FillSwitch()
    {
        if (_switchRow == null)
        {
            return;
        }

        for (var i = _switchRow.childCount - 1; i >= 0; i--)
        {
            UnityEngine.Object.Destroy(_switchRow.GetChild(i).gameObject);
        }

        MessagesPanel.Button(_switchRow, "INVENTORY", () => SwitchTarget(false), true, 200f, !_targetRent);
        MessagesPanel.Button(_switchRow, "TRADER STASH", () => SwitchTarget(true), RentOffered, 230f, _targetRent);
    }

    /// <summary>The target of the right column is changed: what was dragged so far is handed over first (as with a change of the sender).</summary>
    private static async void SwitchTarget(bool rent)
    {
        if (rent == _targetRent || (rent && !RentOffered))
        {
            return;
        }

        try
        {
            await TakeCheck();
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: switching the target: " + e.Message);
        }

        if (_canvas == null)
        {
            return;
        }

        _targetRent = rent;
        FillSwitch();
        FillStash();
        FillMiddle();
    }

    private static void FillRent()
    {
        MessagesPanel.Text(_rightHolder, RentStashScreen.StatusLine(), 18f, MessagesPanel.Dim, false).enableWordWrapping = true;
        try
        {
            ShowGrid(_rightHolder, RentStashScreen.Stash, RentStashScreen.Controller, true);
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: the trader stash could not be shown: " + e.Message);
        }
    }

    private static readonly (EquipmentSlot Slot, string Title)[] CarriedSlots =
    {
        (EquipmentSlot.TacticalVest, "VEST"), (EquipmentSlot.Backpack, "BACKPACK"), (EquipmentSlot.Pockets, "POCKETS"), (EquipmentSlot.SecuredContainer, "SECURE CONTAINER"),
    };

    /// <summary>The ids of everything the player carries in his gear containers (vest, backpack, pockets, secure container) with what is inside.</summary>
    private static HashSet<string> CarriedIds()
    {
        var ids = new HashSet<string>();
        var equipment = GamePlayerOwner.MyPlayer?.Profile.Inventory.Equipment;
        if (equipment == null)
        {
            return ids;
        }

        foreach (var (slot, _) in CarriedSlots)
        {
            if (equipment.GetSlot(slot).ContainedItem is CompoundItem container)
            {
                foreach (var item in container.GetAllItems())
                {
                    ids.Add(item.Id);
                }
            }
        }

        return ids;
    }

    /// <summary>The carried containers as the game's own grids (like the trader screen, TradeLayouts): the items of the messages are dragged into them.</summary>
    private static void FillCarried()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return;
        }

        var equipment = player.Profile.Inventory.Equipment;
        foreach (var (slot, title) in CarriedSlots)
        {
            if (!(equipment.GetSlot(slot).ContainedItem is CompoundItem container))
            {
                continue;
            }

            try
            {
                MessagesPanel.Heading(_rightHolder, title);
                ShowGrid(_rightHolder, container, player.InventoryController, true);
            }
            catch (Exception e)
            {
                Plugin.LogError("Messages window: " + title + " could not be shown: " + e.Message);
            }
        }
    }

    private static void FillStash()
    {
        if (_rightHolder == null)
        {
            return;
        }

        ClearViews(_rightHolder);
        if (_carried)
        {
            if (_targetRent && RentOffered)
            {
                FillRent();
            }
            else
            {
                FillCarried();
            }

            return;
        }

        if (_stash == null || StashScreen.Controller == null)
        {
            var none = MessagesPanel.Text(_rightHolder, "The stash is not available now (the stash screen is open).", 20f, MessagesPanel.Dim, false);
            none.enableWordWrapping = true;
            return;
        }

        try
        {
            ShowGrid(_rightHolder, _stash, StashScreen.Controller, true);
        }
        catch (Exception e)
        {
            Plugin.LogError("Messages window: the stash could not be shown: " + e);
            MessagesPanel.Text(_rightHolder, "The stash could not be shown (see log).", 20f, MessagesPanel.Dim, false);
        }
    }

    /// <summary>A stand-in container (like the cases of CaseTiles) with the items of the messages in a grid of its own.</summary>
    private static CompoundItem BuildBox(List<Item> items, int rows, out ItemController controller)
    {
        var holder = Singleton<ItemFactory>.Instance.CreateFakeStash();
        controller = new ItemController(holder, MongoID.Generate().ToString(), "Messages");
        var grid = new MessageGrid(Guid.NewGuid().ToString(), Columns, rows, false, new ItemFilter[0], holder);
        holder.Grids[0] = grid;
        foreach (var item in items)
        {
            var added = grid.AddAnywhere(item, EErrorHandlingType.Ignore);
            if (added.Failed)
            {
                Plugin.LogError("Messages window: " + item.TemplateId + " does not fit into the virtual stash: " + added.Error);
            }
        }

        grid.Locked = true; // items only leave it (and can be moved around inside it): nothing from outside can be put into a message
        return holder;
    }

    private static ContainedGridsView Template()
    {
        if (_template == null)
        {
            _template = Resources.FindObjectsOfTypeAll<SearchableItemView>().Select(v => v._containedGridsTemplate).FirstOrDefault(t => t != null)
                        ?? Resources.FindObjectsOfTypeAll<GridWindow>().Select(w => w._containedGridsTemplate).FirstOrDefault(t => t != null);
        }

        return _template;
    }

    private static void ShowGrid(RectTransform parent, CompoundItem item, ItemController controller, bool stash)
    {
        var view = ContainedGridsView.CreateGrids(item, Template());
        if (view == null)
        {
            Plugin.Log("Messages window: no grid layout (no template found) for " + (stash ? "the stash" : "the virtual stash") + ".");
            return;
        }

        var holder = MessagesPanel.Node(parent, "grid holder");
        holder.anchorMin = holder.anchorMax = holder.pivot = new Vector2(0f, 1f);
        var element = holder.gameObject.AddComponent<LayoutElement>();
        var viewRect = (RectTransform)view.transform;
        viewRect.SetParent(holder, false);
        view.Show(item, new DefaultItemContext(item, EItemViewType.Inventory), controller, null, ItemUiContext.Instance, false);
        Views.Add(view);
        if (Plugin.Instance != null)
        {
            Plugin.Instance.StartCoroutine(FitLater(holder, viewRect, element));
        }

        if (!_transfer && !stash)
        {
            // on the road the items are only shown: a cover takes the clicks, nothing can be dragged
            var cover = MessagesPanel.Node(holder, "cover");
            MessagesPanel.Stretch(cover);
            var coverImage = cover.gameObject.AddComponent<Image>();
            coverImage.color = new Color(0f, 0f, 0f, 0f);
            coverImage.raycastTarget = true;
            cover.SetAsLastSibling();
        }


    }

    private static IEnumerator FitLater(RectTransform holder, RectTransform view, LayoutElement element)
    {
        for (var i = 0; i < 3; i++)
        {
            yield return null;
            if (holder == null || view == null)
            {
                yield break;
            }

            Canvas.ForceUpdateCanvases();
            var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(holder, view);
            element.preferredWidth = Mathf.Max(bounds.size.x, 10f);
            element.preferredHeight = Mathf.Max(bounds.size.y, 10f);
            view.anchorMin = view.anchorMax = view.pivot = new Vector2(0f, 1f);
            view.anchoredPosition = Vector2.zero;
        }
    }
}