using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading.Tasks;
using Comfort.Common;
using Diz.LanguageExtensions;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The key ring as a tile below the special slots (the map case went away, author 2026-12-14).
/// The game draws the special slots in <c>SearchableSlotView.CreateSlots</c> (pockets) into <c>_specSlotsPanel</c>, one copy of
/// <c>_specSlotTemplate</c> per slot. A postfix puts an own panel below it (no header) with two copies of the same template,
/// each showing a stand-in slot that holds a stand-in container (key tool / documents case look) filled from the key ring and the map case.
/// Open (double click or context menu) shows its grid as the game's own window (<c>ItemUiContext.OpenItem</c>).
/// Moving a key or map into a case or out of it into what is carried asks the server first (put / take with Carried), then lets the
/// game do the move; if the game fails afterwards, the server is told the opposite. Moves inside one case are allowed (not saved),
/// everything else that touches a case (swap, merge, discard, case to case) is refused.
/// Own panel instead of tiles inside <c>_specSlotsPanel</c>: special-slot mods (ExtraSpecialSlots) lay out that panel themselves.
/// Where the special slots are drawn was learned from ExtraSpecialSlots (MIT, knowledge only, see THIRD-PARTY-NOTICES).
/// </summary>
public static class CaseTiles
{
    // the look of the two containers; the log says whether the templates exist and have a grid
    private const string KeyToolTpl = "59fafd4b86f7745ca07e1232";
    private const string DocumentsCaseTpl = "590c60fc86f77412b13fddcf";
    private const string PanelName = "ProCasesPanel";
    private const int Columns = 5;

    /// <summary>The stand-in containers shown now, and the stand-in items that hold their slots.</summary>
    private static readonly HashSet<Item> Ours = new HashSet<Item>();

    /// <summary>The stand-in slot of each stand-in container, to put a container back when it lost its place.</summary>
    private static readonly Dictionary<Item, Slot> SlotOf = new Dictionary<Item, Slot>();

    /// <summary>Which stand-in container is the key ring (true) and which the map case (false).</summary>
    private static readonly Dictionary<Item, bool> KindOf = new Dictionary<Item, bool>();

    private static readonly Acc ShowSlotsField = Acc.Of(typeof(SearchableSlotView), "_showSlots");
    private static readonly Acc SlotsDisposableField = Acc.Of(typeof(SearchableSlotView), "_slotsDisposable");
    private static readonly Acc ControllerField = Acc.Of(typeof(SlotView), "ItemController");
    private static readonly Acc SkillsField = Acc.Of(typeof(SlotView), "Skills");
    private static readonly Acc InsuranceField = Acc.Of(typeof(SlotView), "InsuranceCompany");

    private static float _nextWarn;
    private static readonly string StandInProfile = MongoID.Generate().ToString();

    /// <summary>A slot that belongs to no real item: its parent is a stand-in stash, so the slot view finds an owner.</summary>
    private sealed class CaseSlot : Slot
    {
        private readonly Item _holder;

        public CaseSlot(string id, Item holder)
            : base(id, Array.Empty<ItemFilter>(), false, EParentMergeType.Merge)
        {
            _holder = holder;
        }

        public override Item ParentItem => _holder;
    }

    public static void Install()
    {
        var harmony = new Harmony("pro.cases");
        var create = AccessTools.Method(typeof(SearchableSlotView), "CreateSlots");
        if (create != null)
        {
            harmony.Patch(create, postfix: new HarmonyMethod(typeof(CaseTiles), nameof(CreateSlotsPost)));
        }
        else
        {
            Plugin.LogError("Cases: SearchableSlotView.CreateSlots not found, no tiles at the special slots.");
        }

        var canExecute = AccessTools.Method(typeof(ItemController), "CanExecute", new[] { typeof(IOperationResult) });
        var run = AccessTools.Method(typeof(ItemController), "RunNetworkTransaction");
        var tryRun = AccessTools.GetDeclaredMethods(typeof(ItemController)).FirstOrDefault(m => m.Name == "TryRunNetworkTransaction");
        if (canExecute != null)
        {
            try
            {
                harmony.Patch(canExecute, prefix: new HarmonyMethod(typeof(CaseTiles), nameof(CanExecutePre)));
            }
            catch (Exception e)
            {
                Plugin.LogError("Cases: a hook could not be set: " + e.Message);
            }
        }

        if (run != null)
        {
            try
            {
                harmony.Patch(run, prefix: new HarmonyMethod(typeof(CaseTiles), nameof(RunPre)));
            }
            catch (Exception e)
            {
                Plugin.LogError("Cases: a hook could not be set: " + e.Message);
            }
        }

        if (tryRun != null)
        {
            try
            {
                harmony.Patch(tryRun, prefix: new HarmonyMethod(typeof(CaseTiles), nameof(TryRunPre)));
            }
            catch (Exception e)
            {
                Plugin.LogError("Cases: a hook could not be set: " + e.Message);
            }
        }

        // 5.0: TryShowSearchableItemView is built into its callers; it ends in ShowContent(Item), which the game calls directly
        var inline = AccessTools.Method(typeof(SearchableSlotView), "ShowContent", new[] { typeof(Item) });
        if (inline != null)
        {
            try
            {
                harmony.Patch(inline, prefix: new HarmonyMethod(typeof(CaseTiles), nameof(InlinePre)));
            }
            catch (Exception e)
            {
                Plugin.LogError("Cases: a hook could not be set: " + e.Message);
            }
        }

        var accept = AccessTools.Method(typeof(SlotView), "CanAccept");
        if (accept != null)
        {
            try
            {
                harmony.Patch(accept, prefix: new HarmonyMethod(typeof(CaseTiles), nameof(SlotAcceptPre)));
            }
            catch (Exception e)
            {
                Plugin.LogError("Cases: a hook could not be set: " + e.Message);
            }
        }

        var click = AccessTools.Method(typeof(ItemView), "OnClick");
        if (click != null)
        {
            try
            {
                harmony.Patch(click, prefix: new HarmonyMethod(typeof(CaseTiles), nameof(ClickPre)));
            }
            catch (Exception e)
            {
                Plugin.LogError("Cases: a hook could not be set: " + e.Message);
            }
        }

        Plugin.Log("Cases: hooks " + (inline != null ? "ShowContent " : "") + (accept != null ? "SlotView.CanAccept " : "") + (click != null ? "OnClick " : "") + (create != null ? "CreateSlots " : "") + (canExecute != null ? "CanExecute " : "") + (run != null ? "RunNetworkTransaction " : "") + (tryRun != null ? "TryRunNetworkTransaction" : "") + ".");
    }

    // ---------------------------------------------------------------- tiles

    public static void CreateSlotsPost(SearchableSlotView __instance, Item __0)
    {
        try
        {
            if (!Plugin.IsInRaid() || __instance == null || __instance.Slot == null || __instance.Slot.ID != "Pockets")
            {
                return;
            }

            if (!(ShowSlotsField?.GetValue(__instance) is bool show) || !show || __instance._specSlotsPanel == null ||
                !__instance._specSlotsPanel.gameObject.activeSelf || __instance._specSlotTemplate == null)
            {
                return;
            }

            var parent = __instance._specSlotsPanel.parent;
            if (parent == null || parent.Find(PanelName) != null)
            {
                return; // already there (CreateSlots ran again)
            }

            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return;
            }

            // the game counts the stand-ins as looted/searched (experience, skill, loot counters, wishlist pop-ups): put it back
            Quiet(player, "case tiles");
            var panel = BuildPanel(__instance._specSlotsPanel, __instance);
            var controller = ControllerField?.GetValue(__instance) as ItemController;
            var skills = SkillsField?.GetValue(__instance) as SkillManager;
            var insurance = InsuranceField?.GetValue(__instance) as EFT.UI.Insurance.InsuranceCompany;

            var keys = Keyring.Snapshot().Select(k => MakeKey(k.Tpl, k.Used)).Where(x => x != null).ToList();
            var views = new List<SlotView>();
            var built = new List<Item>();
            foreach (var (id, tpl, contents) in new[] { ("Key ring", KeyToolTpl, keys) })
            {
                var slot = BuildCase(player, id, tpl, contents, built);
                if (slot == null)
                {
                    continue;
                }

                var view = UnityEngine.Object.Instantiate(__instance._specSlotTemplate);
                view.transform.SetParent(panel.transform, false);
                view.gameObject.SetActive(true);
                view.Show(slot, __instance.ParentItemContext, controller, ItemUiContext.Instance, skills, insurance);
                views.Add(view);
            }

            void Remove()
            {
                foreach (var view in views)
                {
                    try
                    {
                        view.Close();
                        UnityEngine.Object.Destroy(view.gameObject);
                    }
                    catch (Exception e)
                    {
                        Plugin.LogError("Cases: closing a tile failed: " + e.Message);
                    }
                }

                foreach (var item in built)
                {
                    Ours.Remove(item);
                    SlotOf.Remove(item);
                    KindOf.Remove(item);
                }

                if (panel != null)
                {
                    UnityEngine.Object.Destroy(panel);
                }
            }

            // removed together with the game's own special slot views (inventory closed, pockets taken out)
            var disposable = SlotsDisposableField?.GetValue(__instance);
            var add = disposable?.GetType().GetMethod("AddDisposable", new[] { typeof(Action) });
            if (add != null)
            {
                add.Invoke(disposable, new object[] { (Action)Remove });
            }
            else
            {
                Plugin.LogError("Cases: _slotsDisposable.AddDisposable(Action) not found, the tiles are removed with the panel only.");
                panel.AddComponent<DestroyHook>().OnGone = Remove;
            }

            foreach (var view in views)
            {
                var rect = (RectTransform)view.transform;
                Plugin.Log("Cases: tile " + view.Slot?.ID + ": " + view.GetType().Name + ", active " + view.gameObject.activeInHierarchy + ", pos " + rect.anchoredPosition + ", size " + rect.rect.size +
                           ", item view " + (view.GetComponentInChildren<ItemView>(true) != null ? "yes (active " + view.GetComponentInChildren<ItemView>(true).gameObject.activeInHierarchy + ")" : "no") + ".");
            }

            Plugin.Log("Cases: tile added (" + views.Count + " of 1; key ring " + keys.Count + " key(s)).");
        }
        catch (Exception e)
        {
            Plugin.LogError("Cases: the tiles could not be added: " + e);
        }
    }

    /// <summary>A copy of the special slots panel without its slot views and without components of other mods.</summary>
    private static GameObject BuildPanel(Transform specPanel, SearchableSlotView pockets)
    {
        LogHierarchy(specPanel);
        var panel = UnityEngine.Object.Instantiate(specPanel.gameObject, specPanel.parent, false);
        panel.name = PanelName;
        panel.transform.SetSiblingIndex(specPanel.GetSiblingIndex() + 1);
        foreach (var view in panel.GetComponentsInChildren<SlotView>(true))
        {
            UnityEngine.Object.DestroyImmediate(view.gameObject);
        }

        // a special-slot mod may have put its own layout on the panel (ExtraSpecialSlots: a 3x2 grid); ours keeps the game's row
        var removed = new List<string>();
        foreach (var component in panel.GetComponents<MonoBehaviour>())
        {
            var space = component.GetType().Namespace ?? "";
            if (!space.StartsWith("UnityEngine") && !space.StartsWith("TMPro"))
            {
                removed.Add(component.GetType().FullName);
                UnityEngine.Object.DestroyImmediate(component);
            }
        }

        var row = panel.GetComponent<HorizontalLayoutGroup>();
        if (row != null)
        {
            row.enabled = true;
        }

        // not placed by the parent's row (there it is hidden behind the stash): a row of its own right below the special slots
        var element = panel.GetComponent<LayoutElement>() ?? panel.AddComponent<LayoutElement>();
        element.ignoreLayout = true;
        // no header: every text of the panel outside the tiles (the game's upper-case one and a localised one) is switched off
        var headers = panel.GetComponentsInChildren<TMP_Text>(true).Where(t => t.GetComponentInParent<SlotView>() == null).ToList();
        foreach (var text in headers)
        {
            text.gameObject.SetActive(false);
        }

        panel.AddComponent<BelowRow>().Init(specPanel as RectTransform, pockets);

        Plugin.Log("Cases: panel copied (" + headers.Count + " header text(s) switched off" + (removed.Count > 0 ? ", removed " + string.Join(", ", removed) : "") + ").");
        return panel;
    }

    /// <summary>The stand-in slot with the stand-in container in it, filled with the given items.</summary>
    private static Slot BuildCase(Player player, string id, string tpl, List<Item> contents, List<Item> built)
    {
        var factory = Singleton<ItemFactory>.Instance;
        var holder = factory.CreateFakeStash();
        // its own profile id: with the player's id the game counted the stand-ins as looted (LootItem counters, looting experience) [theory]
        new ItemController(holder, StandInProfile, "Cases");

        CompoundItem box = null;
        try
        {
            box = ItemTile.FromTpl(tpl) as CompoundItem;
        }
        catch (Exception e)
        {
            Plugin.Log("Cases: template " + tpl + " for the " + id + " could not be made (" + e.Message + "), a plain stash is used.");
        }

        if (box == null || box.Grids == null || box.Grids.Length == 0)
        {
            Plugin.Log("Cases: template " + tpl + " has " + (box == null ? "no item" : "no grid") + ", the " + id + " uses a plain stash look.");
            box = factory.CreateFakeStash();
        }

        var cells = contents.Sum(x => Math.Max(1, x.Template.Width) * Math.Max(1, x.Template.Height));
        var rows = Math.Max(2, (cells + Columns - 1) / Columns + 1);
        box.Grids[0] = new CornucopiaGrid(Guid.NewGuid().ToString(), Columns, rows, false, new ItemFilter[0], box);
        foreach (var item in contents)
        {
            var added = box.Grids[0].AddAnywhere(item, EErrorHandlingType.Ignore);
            if (added.Failed)
            {
                Plugin.LogError("Cases: " + item.TemplateId + " does not fit into the " + id + ": " + added.Error);
            }
        }

        var slot = new CaseSlot(id, holder);
        var put = slot.AddWithoutRestrictions(box);
        if (put.Failed)
        {
            Plugin.LogError("Cases: the " + id + " could not be put into its slot: " + put.Error);
            return null;
        }

        Ours.Add(box);
        Ours.Add(holder);
        SlotOf[box] = slot;
        KindOf[box] = id == "Key ring";
        built.Add(box);
        built.Add(holder);
        Plugin.Log("Cases: " + id + " built (" + box.TemplateId + ", grid " + Columns + "x" + rows + ", " + contents.Count + " item(s)).");
        return slot;
    }


    private static Item MakeKey(string tpl, int used)
    {
        var item = ItemTile.FromTpl(tpl);
        var key = Keyring.KeyOf(item);
        if (key != null)
        {
            key.NumberOfUsages = used;
        }

        return item;
    }

    /// <summary>
    /// A click on one of our tiles opens its grid as a window (the game's context menu for these stand-ins offered no Open and
    /// added a Discard line on every right click). Any other item goes its normal way.
    /// </summary>
    public static bool ClickPre(ItemView __instance, object[] __args)
    {
        try
        {
            if (__instance == null || !(__instance.Item is CompoundItem box) || !Ours.Contains(box))
            {
                return true;
            }

            var address = box.CurrentAddress;
            Plugin.Log("Cases: click on " + box.TemplateId + " (" + string.Join(", ", (__args ?? new object[0]).Select(a => a?.ToString() ?? "null")) + "), opening its grid; address " +
                       (address == null ? "none" : address.GetType().Name + " in " + (address.Container?.ParentItem?.TemplateId.ToString() ?? "?") + " (" + (address.Container?.ID ?? "?") + ")") + ".");
            // GridWindow.Show reads box.Parent.GetOwner(): a container without a place cannot open; put it back into its slot first
            if (address == null && SlotOf.TryGetValue(box, out var home))
            {
                var back = home.AddWithoutRestrictions(box);
                Plugin.Log("Cases: " + box.TemplateId + " had no place, put back into its slot: " + (back.Failed ? "failed (" + back.Error + ")" : "ok") + ".");
            }

            Quiet(GamePlayerOwner.MyPlayer, "a case opened");
            ItemUiContext.Instance.OpenItem(box, __instance.ItemContext);
            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Cases: opening a case failed: " + e);
            return false;
        }
    }

    /// <summary>
    /// A case tile takes only its own kind (a key on the key ring, a map on the map case, see below): dropping another item on it (which would put that item into the stand-in slot or swap it with the
    /// case) is refused here, before any operation is built, with the game's own "modification unavailable" result (red frame).
    /// </summary>
    public static bool SlotAcceptPre(SlotView __instance, DragItemContext __0, ref OperationResult operation, ref bool __result)
    {
        if (__instance == null || !(__instance.Slot is CaseSlot))
        {
            return true;
        }

        // a key on the key ring tile or a map on the map case tile goes in without opening the case (author 2026-11-26): the game then builds the move into the case itself
        // (the slot holds the case, so it looks for a place in its grid); the checks of the move (3 of a key, 1 of a map, the server) are the ones of a move into the open case
        var dragged = __0?.Item;
        if (dragged != null && __instance.Slot.ContainedItem is Item box && KindOf.TryGetValue(box, out var forKeys)
            && forKeys && Keyring.KeyOf(dragged) != null)
        {
            return true;
        }

        operation = new EFT.InventoryLogic.Grid.ModificationUnavailable(__instance.Slot);
        __result = false;
        return false;
    }

    /// <summary>
    /// The special slot template is a searchable slot view: for a container it lays the grid open right under the tile. For our cases
    /// that is skipped (the tile keeps its icon); their grid opens as a window on click.
    /// </summary>
    public static bool InlinePre(Item item)
    {
        return !(item is CompoundItem box && Ours.Contains(box));
    }

    private static bool _hierarchyLogged;

    /// <summary>Once: where the special slots panel sits (names, layout components, sizes), to place our row.</summary>
    private static void LogHierarchy(Transform specPanel)
    {
        if (_hierarchyLogged)
        {
            return;
        }

        _hierarchyLogged = true;
        var text = new StringBuilder("Cases: special slots panel hierarchy:");
        var current = specPanel;
        for (var depth = 0; current != null && depth < 6; depth++, current = current.parent)
        {
            var rect = current as RectTransform;
            var layouts = current.GetComponents<Component>().Where(c => c is LayoutGroup || c is LayoutElement || c is ContentSizeFitter).Select(c => c.GetType().Name);
            text.Append(" | ").Append(current.name).Append(" [").Append(string.Join(",", layouts)).Append("]");
            if (rect != null)
            {
                text.Append(" pos ").Append(rect.anchoredPosition).Append(" size ").Append(rect.rect.size);
            }
        }

        Plugin.Log(text.ToString());
    }

    /// <summary>
    /// Keeps our panel right below the special slots panel (same parent, so the same coordinates) and makes the pockets view tall
    /// enough for it, so the next slot (backpack) moves down instead of being covered. Follows the special slots panel when it changes
    /// (a special-slot mod may make it taller).
    /// </summary>
    private sealed class BelowRow : MonoBehaviour
    {
        public BelowRow(System.IntPtr pointer) : base(pointer)
        {
        }

        private const float Gap = 4f;
        private RectTransform _spec;
        private RectTransform _self;
        private LayoutElement _reserve;
        private bool _added;
        private float _oldMin = -1f;
        private float _lastExtra = -1f;

        public void Init(RectTransform spec, SearchableSlotView pockets)
        {
            _spec = spec;
            _self = (RectTransform)transform;
            if (pockets != null)
            {
                _reserve = pockets.GetComponent<LayoutElement>();
                if (_reserve == null)
                {
                    _reserve = pockets.gameObject.AddComponent<LayoutElement>();
                    _added = true;
                }
                else
                {
                    _oldMin = _reserve.minHeight;
                }
            }
        }

        private void LateUpdate()
        {
            if (_spec == null || _self == null)
            {
                return;
            }


            _self.anchorMin = _spec.anchorMin;
            _self.anchorMax = _spec.anchorMax;
            _self.pivot = _spec.pivot;
            _self.sizeDelta = new Vector2(_self.sizeDelta.x, _spec.rect.height);
            _self.anchoredPosition = _spec.anchoredPosition - new Vector2(0f, _spec.rect.height + Gap);

            if (_reserve == null)
            {
                return;
            }

            // the pockets view must reach down to the bottom of our row
            var root = (RectTransform)_reserve.transform;
            var bottom = root.InverseTransformPoint(_self.TransformPoint(new Vector3(_self.rect.xMin, _self.rect.yMin, 0f))).y;
            var need = root.rect.yMax - bottom;
            if (need > 0f && Mathf.Abs(need - _lastExtra) > 1f)
            {
                _lastExtra = need;
                _reserve.minHeight = Mathf.Max(_oldMin, need);
                LayoutRebuilder.MarkLayoutForRebuild(root);
                Plugin.Log("Cases: row placed " + _self.anchoredPosition + ", pockets view height reserved " + need.ToString("0") + ".");
            }
        }

        private void OnDestroy()
        {
            if (_reserve == null)
            {
                return;
            }

            if (_added)
            {
                Destroy(_reserve);
            }
            else
            {
                _reserve.minHeight = _oldMin;
            }
        }
    }

    /// <summary>Removes the tiles when the panel goes without the game's dispose having run.</summary>
    private sealed class DestroyHook : MonoBehaviour
    {
        public DestroyHook(System.IntPtr pointer) : base(pointer)
        {
        }

        public Action OnGone;

        private void OnDestroy()
        {
            var gone = OnGone;
            OnGone = null;
            gone?.Invoke();
        }
    }

    // ---------------------------------------------------------------- operations (step 2: moving in and out)

    private enum MoveKind { None, Internal, Out, In, Refused }

    /// <summary>What a move does with our cases: which item, which case, and why it is refused.</summary>
    private sealed class CaseMove
    {
        public MoveKind Kind;
        public Item Item;
        public CompoundItem Box;
        public bool Keys;
        public string Reason;
        public string Tpl => Item?.TemplateId.ToString() ?? "";
        public int Used => Keyring.KeyOf(Item)?.NumberOfUsages ?? 0;
    }

    /// <summary>Operations we run again ourselves after the server agreed: the prefixes let them through once.</summary>
    private static readonly HashSet<object> Bypass = new HashSet<object>();

    private static MethodInfo _tryRun;

    public static bool CanExecutePre(IOperationResult operationResult, ref bool __result)
    {
        var move = Classify(operationResult, "CanExecute");
        if (move.Kind != MoveKind.Refused)
        {
            return true;
        }

        __result = false;
        return false;
    }

    public static bool RunPre(ItemController __instance, IOperationResult operationResult, Callback callback)
    {
        if (operationResult != null && Bypass.Remove(operationResult))
        {
            return true;
        }

        var move = Classify(operationResult, "RunNetworkTransaction");
        switch (move.Kind)
        {
            case MoveKind.Refused:
                callback?.Fail(move.Reason);
                return false;
            case MoveKind.In:
            case MoveKind.Out:
                _ = RunAfterServer(__instance, operationResult, callback, move);
                return false;
            default:
                return true;
        }
    }

    public static bool TryRunPre(ItemController __instance, MethodBase __originalMethod, OperationResult operationResult, Callback callback, ref Il2CppSystem.Threading.Tasks.Task<IResult> __result)
    {
        // SPT 5.0 (IL2CPP): the parameters are named (an array of them is not given to the patch), the task of the game is an Il2Cpp task
        var __args = new object[] { operationResult, callback };
        object operation = operationResult;
        var inner = Unwrap(operation);
        if (inner != null && Bypass.Remove(inner))
        {
            return true;
        }

        var move = Classify(inner, "TryRunNetworkTransaction");
        switch (move.Kind)
        {
            case MoveKind.Refused:
                __result = Il2.Completed<IResult>(new FailedResult(move.Reason));
                return false;
            case MoveKind.In:
            case MoveKind.Out:
                _tryRun = __originalMethod as MethodInfo;
                __result = Il2.Bridge(TryRunAfterServer(__instance, inner, (object[])__args.Clone(), move));
                return false;
            default:
                return true;
        }
    }

    /// <summary>TryRunNetworkTransaction gets an OperationResult (a wrapper); the move itself is its Value.</summary>
    private static object Unwrap(object operation)
    {
        if (operation == null || operation is IOperationResult)
        {
            return operation;
        }

        try
        {
            return operation.GetType().GetProperty("Value", BindingFlags.Instance | BindingFlags.Public)?.GetValue(operation, null) ?? operation;
        }
        catch
        {
            return operation;
        }
    }

    /// <summary>
    /// Sorts an operation: a move inside one case (allowed, nothing to save), out of a case, into a case (checked like the server does),
    /// or anything else that touches a case (refused: swaps, merges, discards, a move from one case into the other).
    /// </summary>
    private static CaseMove Classify(object operation, string where)
    {
        var move = new CaseMove();
        if (operation == null || Ours.Count == 0)
        {
            return move;
        }

        try
        {
            var type = operation.GetType();
            if (type.Name != "MoveResult")
            {
                if (Touches(operation, where))
                {
                    move.Kind = MoveKind.Refused;
                    move.Reason = "Only moving items into or out of the cases works.";
                    Warn(move.Reason);
                }

                return move;
            }

            move.Item = type.GetProperty("Item")?.GetValue(operation, null) as Item;
            var from = BoxOf(type.GetProperty("From")?.GetValue(operation, null) as ItemAddress);
            var to = BoxOf(type.GetProperty("To")?.GetValue(operation, null) as ItemAddress);
            if (from == null && to == null)
            {
                return move;
            }

            if (from != null && to != null)
            {
                move.Kind = from == to ? MoveKind.Internal : MoveKind.Refused;
                move.Reason = "A key or map cannot go from one case into the other.";
                if (move.Kind == MoveKind.Refused)
                {
                    Warn(move.Reason);
                }

                return move;
            }

            move.Box = from ?? to;
            move.Keys = KindOf.TryGetValue(move.Box, out var keys) && keys;
            if (from != null)
            {
                move.Kind = MoveKind.Out;
                return move;
            }

            move.Kind = MoveKind.In;
            move.Reason = CheckIn(move);
            if (move.Reason != null)
            {
                move.Kind = MoveKind.Refused;
                Warn(move.Reason);
            }

            return move;
        }
        catch (Exception e)
        {
            Plugin.LogError("Cases: sorting an operation failed (" + operation.GetType().Name + "): " + e.Message);
            move.Kind = MoveKind.Refused;
            move.Reason = "The cases could not check this move.";
            return move;
        }
    }

    /// <summary>The same rules the server applies: keys into the key ring (3 of each), maps into the map case (1 of each).</summary>
    private static string CheckIn(CaseMove move)
    {
        var item = move.Item;
        if (item == null)
        {
            return "Nothing to put in.";
        }

        // the game may already have laid the moving item (or a copy with its id) into the case when it asks CanExecute: count by id, not by object
        var same = move.Box.Grids[0].Items.Count(x => x.TemplateId == item.TemplateId && x.Id != item.Id);
        if (move.Keys)
        {
            if (Keyring.KeyOf(item) == null)
            {
                return "Only keys go into the key ring.";
            }

            if (same >= 3)
            {
                Plugin.Log("Cases: key " + item.TemplateId + " (" + item.Id + ") refused, the key ring holds " + same + " of it.");
                return "The key ring holds only 3 of each key.";
            }

            return null;
        }

        if (!(item is EFT.InventoryLogic.Map))
        {
            return "Only maps go into the map case.";
        }

        if (same >= 1)
        {
            Plugin.Log("Cases: map " + item.TemplateId + " (" + item.Id + ") refused, the map case holds " +
                       string.Join(", ", move.Box.Grids[0].Items.Select(x => x.TemplateId + " (" + x.Id + ")")) + ".");
            return "The map case holds that map already.";
        }

        return null;
    }

    private static CompoundItem BoxOf(ItemAddress address)
    {
        if (address == null)
        {
            return null;
        }

        foreach (var parent in address.GetAllParentItems())
        {
            if (parent is CompoundItem box && KindOf.ContainsKey(box))
            {
                return box;
            }
        }

        return null;
    }

    private static async Task RunAfterServer(ItemController controller, IOperationResult operation, Callback callback, CaseMove move)
    {
        try
        {
            if (!await Server(move, false))
            {
                callback?.Fail("The server did not agree.");
                return;
            }

            Quiet(GamePlayerOwner.MyPlayer, "a case move");
            Bypass.Add(operation);
            controller.RunNetworkTransaction(operation, result =>
            {
                callback?.Invoke(result);
                if (result.Failed)
                {
                    Plugin.LogError("Cases: the game could not do the move after the server agreed, undoing on the server.");
                    _ = Server(move, true);
                }
            });
        }
        catch (Exception e)
        {
            Plugin.LogError("Cases: moving failed: " + e);
            callback?.Fail("Moving failed.");
        }
    }

    private static async Task<IResult> TryRunAfterServer(ItemController controller, object inner, object[] args, CaseMove move)
    {
        try
        {
            if (!await Server(move, false))
            {
                return new FailedResult("The server did not agree.");
            }

            if (_tryRun == null)
            {
                Plugin.LogError("Cases: TryRunNetworkTransaction not known, undoing on the server.");
                await Server(move, true);
                return new FailedResult("Moving failed.");
            }

            Quiet(GamePlayerOwner.MyPlayer, "a case move");
            Bypass.Add(inner);
            var result = await Il2.Await((Il2CppSystem.Threading.Tasks.Task<IResult>)_tryRun.Invoke(controller, args));
            if (result == null || result.Failed)
            {
                Plugin.LogError("Cases: the game could not do the move after the server agreed, undoing on the server.");
                await Server(move, true);
            }

            return result ?? new FailedResult("Moving failed.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Cases: moving failed: " + e);
            return new FailedResult("Moving failed.");
        }
    }

    /// <summary>
    /// Tells the server: a key/map went into a case (put, from what is carried) or out of it into what is carried (take, not into the
    /// stash). With undo the opposite is sent (the game could not do the move after all).
    /// </summary>
    private static async Task<bool> Server(CaseMove move, bool undo)
    {
        var putIn = (move.Kind == MoveKind.In) != undo;
        var route = "/pro/" + (move.Keys ? "keyring/" : "mapcase/") + (putIn ? "put" : "take");
        var body = move.Keys
            ? Newtonsoft.Json.JsonConvert.SerializeObject(new { Id = "", Tpl = move.Tpl, Used = move.Used, Index = -1, Carried = true })
            : Newtonsoft.Json.JsonConvert.SerializeObject(new { Id = "", Tpl = move.Tpl, Carried = true });
        try
        {
            var reply = await ProServer.Ask(route, body);
            var ok = (bool?)reply["Ok"] ?? false;
            Plugin.Log("Cases: " + (undo ? "undo, " : "") + (move.Keys ? "key " : "map ") + move.Tpl + (move.Keys ? " (" + move.Used + " uses used)" : "") +
                       (putIn ? " put into the " : " taken out of the ") + (move.Keys ? "key ring" : "map case") + ": " + (ok ? "ok" : "refused (" + reply["Error"] + ")") + ".");
            if (ok && !undo)
            {
                NotificationGate.Message(move.Keys ? (putIn ? "Key put into the key ring." : "Key taken out of the key ring.") : (putIn ? "Map put into the map case." : "Map taken out of the map case."));
            }
            else if (!ok)
            {
                NotificationGate.Warn((putIn ? "Could not put it in: " : "Could not take it out: ") + reply["Error"]);
            }

            // the client's own lists (doors, DynamicMaps) follow the server
            if (ok)
            {
                if (move.Keys)
                {
                    _ = Keyring.Refresh();
                }
            }

            return ok;
        }
        catch (Exception e)
        {
            Plugin.LogError("Cases: " + route + " failed: " + e.Message);
            NotificationGate.Warn("The server could not be asked, nothing was moved.");
            return false;
        }
    }

    private static void Warn(string text)
    {
        Plugin.Log("Cases: refused: " + text);
        if (Time.realtimeSinceStartup > _nextWarn)
        {
            _nextWarn = Time.realtimeSinceStartup + 3f;
            NotificationGate.Warn(text);
        }
    }

    /// <summary>True when the operation names one of our containers or an item in them (for operations other than a move).</summary>
    private static bool Touches(object operation, string where)
    {
        if (operation == null || Ours.Count == 0)
        {
            return false;
        }

        try
        {
            var hit = false;
            var text = new StringBuilder();
            foreach (var (name, value) in Members(operation))
            {
                string shown = null;
                if (value is Item item)
                {
                    var mine = IsOurs(item) || (item.CurrentAddress != null && item.CurrentAddress.GetAllParentItems().Any(IsOurs));
                    hit |= mine;
                    shown = item.TemplateId + (mine ? " (case)" : "");
                }
                else if (value is ItemAddress address)
                {
                    var mine = address.GetAllParentItems().Any(IsOurs);
                    hit |= mine;
                    shown = address.GetType().Name + " in " + (address.Container?.ParentItem?.TemplateId.ToString() ?? "?") + (mine ? " (case)" : "");
                }

                if (shown != null)
                {
                    text.Append(" ").Append(name).Append("=").Append(shown);
                }
            }

            if (hit)
            {
                Plugin.Log("Cases: " + where + " stopped: " + operation.GetType().FullName + text);
            }

            return hit;
        }
        catch (Exception e)
        {
            Plugin.LogError("Cases: checking an operation failed (" + operation.GetType().Name + "): " + e.Message);
            return false;
        }
    }

    private static bool IsOurs(Item item) => item != null && Ours.Contains(item);

    /// <summary>For 3 s: counted looting/searching is put back (StatsGuard) and the game's pop-ups (e.g. "wishlist item found") are hidden.</summary>
    private static void Quiet(Player player, string why)
    {
        if (player?.Profile != null)
        {
            StatsGuard.Brief(player.Profile, 3f, why);
        }

        NotificationGate.Open(3f);
    }

    /// <summary>
    /// For the search guard: an argument is a case, its holder or an item inside a case. Those count as known and searched, so the
    /// game does not search them (searching gave "Searching" skill points, looting experience and loot counters in the normal
    /// raid inventory, where no other guard runs).
    /// </summary>
    public static bool HoldsAny(object[] args)
    {
        if (Ours.Count == 0 || args == null)
        {
            return false;
        }

        foreach (var arg in args)
        {
            if (arg is Item item && (Ours.Contains(item) || (item.CurrentAddress != null && item.CurrentAddress.GetAllParentItems().Any(Ours.Contains))))
            {
                return true;
            }
        }

        return false;
    }

    private static IEnumerable<(string, object)> Members(object target)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        var type = target.GetType();
        foreach (var field in type.GetFields(flags))
        {
            object value;
            try
            {
                value = field.GetValue(target);
            }
            catch
            {
                continue;
            }

            yield return (field.Name, value);
        }

        foreach (var property in type.GetProperties(flags))
        {
            if (property.GetIndexParameters().Length > 0 || !property.CanRead)
            {
                continue;
            }

            if (!typeof(Item).IsAssignableFrom(property.PropertyType) && !typeof(ItemAddress).IsAssignableFrom(property.PropertyType))
            {
                continue; // only items and addresses are of interest; other getters may do work
            }

            object value;
            try
            {
                value = property.GetValue(target, null);
            }
            catch
            {
                continue;
            }

            yield return (property.Name, value);
        }
    }
}
