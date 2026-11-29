using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.DragAndDrop;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// PROTOTYPE (config "Z Debug" - "Trade Layout Grids", off by default): on the player side of the trader screen the carried containers are
/// shown as their real grids in the layout of the inventory (the game's own rig layout prefab, <c>ContainedGridsView.CreateGrids</c>), each
/// with a header (VEST, BACKPACK), instead of one packed reference list. The old list stays underneath; our panel covers it.
/// Step 1 only: vest and backpack. Whether selling and dragging work through real grids is what this prototype shows; the log names the
/// layout of the screen (once per opening) so the placement can be corrected.
/// </summary>
internal static class TradeLayouts
{
    private static GameObject _root;
    private static bool _treeLogged;

    // what of the old packed list was hidden (the screen lives on between openings, so it must be shown again)
    private static ScrollRect _oldScroll;
    private static CanvasGroup _hiddenList;
    private static GameObject _hiddenFilter, _hiddenHeader;

    // the grid views we made: they must be closed before the panel goes, or their item views stay subscribed to the items' events and fail
    // (NullReferenceException in ItemView.IconChangedHandler / TradingItemView.SetPrice, seen in the CHECK of 2026-11-23 at every purchase)
    private static readonly List<ContainedGridsView> Views = new List<ContainedGridsView>();

    private static void DestroyPanel()
    {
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
                Plugin.LogError("Trade layouts: closing a grid view failed: " + e.Message);
            }
        }

        Views.Clear();
        Holders.Clear();
        if (_root != null)
        {
            UnityEngine.Object.Destroy(_root);
            _root = null;
        }
    }

    internal static void Clear()
    {
        DestroyPanel();

        if (_oldScroll != null)
        {
            _oldScroll.enabled = true;
            _oldScroll = null;
        }

        if (_hiddenList != null)
        {
            _hiddenList.alpha = 1f;
            _hiddenList.blocksRaycasts = true;
            _hiddenList.interactable = true;
        }

        if (_hiddenFilter != null)
        {
            _hiddenFilter.SetActive(true);
        }

        if (_hiddenHeader != null)
        {
            _hiddenHeader.SetActive(true);
        }

        _hiddenList = null;
        _hiddenFilter = null;
        _hiddenHeader = null;
        _treeLogged = false;
    }

    /// <summary>
    /// The packed reference list of the trader screen (and its category filter and "STASH" tab) is not shown any more: our groups replace it.
    /// Its data stays (the trade screen and barters read the stand-in stash's grid), only the picture and the clicks are taken away.
    /// </summary>
    private static void HideOldList(TraderDealScreen screen)
    {
        try
        {
            if (screen._stashGridView != null)
            {
                _hiddenList = screen._stashGridView.GetComponent<CanvasGroup>() ?? screen._stashGridView.gameObject.AddComponent<CanvasGroup>();
                _hiddenList.alpha = 0f;
                _hiddenList.blocksRaycasts = false;
                _hiddenList.interactable = false;
                var filter = screen._stashGridView.FilterPanel;
                if (filter != null && filter.gameObject.activeSelf)
                {
                    _hiddenFilter = filter.gameObject;
                    _hiddenFilter.SetActive(false);
                }
            }

            var header = screen._stashPanel != null ? screen._stashPanel.transform.Find("TopPanel/Header") : null;
            if (header != null && header.gameObject.activeSelf)
            {
                _hiddenHeader = header.gameObject;
                _hiddenHeader.SetActive(false);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Trade layouts: hiding the old list failed: " + e);
        }
    }

    internal static void Build(ItemContext sourceContext, InventoryController controller, ItemUiContext ui)
    {
        try
        {
            var screen = Resources.FindObjectsOfTypeAll<TraderDealScreen>().FirstOrDefault(s => s != null && s.gameObject.activeInHierarchy);
            if (screen == null || screen._stashScroll == null)
            {
                Plugin.Log("Trade layouts: the trader screen with its stash scroll was not found.");
                return;
            }

            if (!_treeLogged)
            {
                _treeLogged = true;
                var text = new StringBuilder();
                Dump(screen._stashPanel != null ? screen._stashPanel.transform : screen._stashScroll.transform, 0, 3, text);
                Plugin.Log("Trade layouts: layout of the player side:" + Environment.NewLine + text);
                Plugin.Log("Trade layouts: scroll " + screen._stashScroll.name + ", viewport " + (screen._stashScroll.viewport != null ? screen._stashScroll.viewport.name : "none")
                    + ", content " + (screen._stashScroll.content != null ? screen._stashScroll.content.name + " size " + screen._stashScroll.content.rect.size : "none")
                    + ", grid view " + (screen._stashGridView != null ? screen._stashGridView.name : "none"));
            }

            var player = EFT.GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return;
            }

            DestroyPanel();
            var parent = screen._stashScroll.viewport != null ? screen._stashScroll.viewport : (RectTransform)screen._stashScroll.transform;
            _root = new GameObject("ProTradeLayouts", typeof(RectTransform));
            var rect = (RectTransform)_root.transform;
            rect.SetParent(parent, false);
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = Vector2.zero;
            rect.offsetMax = Vector2.zero;
            var background = _root.AddComponent<Image>();
            background.color = new Color(0.07f, 0.08f, 0.08f, 1f);
            _root.AddComponent<RectMask2D>();
            rect.SetAsLastSibling();

            // the groups stand one below the other in a scroll area of their own (more grids than the screen is high)
            var content = new GameObject("Content", typeof(RectTransform));
            var contentRect = (RectTransform)content.transform;
            contentRect.SetParent(rect, false);
            contentRect.anchorMin = new Vector2(0f, 1f);
            contentRect.anchorMax = new Vector2(1f, 1f);
            contentRect.pivot = new Vector2(0f, 1f);
            contentRect.offsetMin = Vector2.zero;
            contentRect.offsetMax = Vector2.zero;
            var layout = content.AddComponent<VerticalLayoutGroup>();
            layout.childControlWidth = false;
            layout.childControlHeight = false;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = false;
            layout.spacing = 6f;
            layout.padding = new RectOffset(8, 8, 8, 8);
            layout.childAlignment = TextAnchor.UpperLeft;
            var fitter = content.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            var scroll = _root.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.vertical = true;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 30f;
            scroll.viewport = rect;
            scroll.content = contentRect;
            // the scrollbar the player sees belongs to the game's scroll area: our panel takes it over (and the old scroll area stops driving it until we are gone)
            var oldScroll = screen._stashScroll;
            if (oldScroll.verticalScrollbar != null)
            {
                scroll.verticalScrollbar = oldScroll.verticalScrollbar;
                scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
                _oldScroll = oldScroll;
                _oldScroll.enabled = false;
            }

            var font = screen._stashPanel != null && screen._stashPanel._containerName != null ? screen._stashPanel._containerName : null;
            // backpacks and pockets have no layout prefab of their own: the game's default container layout is used for them
            var template = (screen._stashPanel != null && screen._stashPanel._simplePanel != null ? screen._stashPanel._simplePanel._containedGridsTemplate : null)
                ?? Resources.FindObjectsOfTypeAll<SearchableItemView>().Select(v => v._containedGridsTemplate).FirstOrDefault(t => t != null)
                ?? Resources.FindObjectsOfTypeAll<GridWindow>().Select(w => w._containedGridsTemplate).FirstOrDefault(t => t != null);
            var equipment = player.Profile.Inventory.Equipment;
            // every container money and bought things can land in, so the player sees where they went (landing order: secure container, backpack, vest, pockets; the groups stand in the order of the inventory)
            foreach (var (slot, title) in new[]
                     {
                         (EquipmentSlot.TacticalVest, "VEST"), (EquipmentSlot.Backpack, "BACKPACK"),
                         (EquipmentSlot.Pockets, "POCKETS"), (EquipmentSlot.SecuredContainer, "SECURE CONTAINER"),
                     })
            {
                var item = equipment.GetSlot(slot).ContainedItem as CompoundItem;
                if (item == null)
                {
                    continue;
                }

                try
                {
                    AddGroup(contentRect, title, item, sourceContext, controller, ui, font, template);
                }
                catch (Exception e)
                {
                    Plugin.LogError("Trade layouts: " + title + ": " + e);
                }
            }
            HideOldList(screen);
            Plugin.Log("Trade layouts: panel built over " + parent.name + " (" + parent.rect.size + "), old list hidden.");
            if (Plugin.Instance != null)
            {
                Plugin.Instance.StartCoroutine(FitLater(Holders.ToList()));
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Trade layouts: " + e);
        }
    }

    private static void AddGroup(RectTransform parent, string title, CompoundItem item, ItemContext sourceContext, InventoryController controller, ItemUiContext ui, TextMeshProUGUI font, ContainedGridsView template)
    {
        var header = new GameObject("Header " + title, typeof(RectTransform));
        header.transform.SetParent(parent, false);
        var label = header.AddComponent<TextMeshProUGUI>();
        if (font != null)
        {
            label.font = font.font;
            label.fontSharedMaterial = font.fontSharedMaterial;
        }

        label.text = title;
        label.fontSize = 18f;
        label.color = new Color32(197, 160, 72, 255);
        label.raycastTarget = false;
        ((RectTransform)header.transform).sizeDelta = new Vector2(300f, 24f);

        var context = sourceContext as TradingItemContext;
        var itemContext = context != null ? new TradingItemContext(item, context) : sourceContext;
        var view = item.GetItemComponent<GridLayoutComponent>() != null || template != null ? ContainedGridsView.CreateGrids(item, template) : null;
        if (view == null)
        {
            Plugin.Log("Trade layouts: " + title + " has no layout view (no layout prefab, no default template found).");
            return;
        }

        // The view's own rectangle does not always cover its grids (a backpack's did not): it stands in a holder whose size is taken from
        // everything the view really draws, so the groups below it do not run into it.
        var holder = new GameObject("Holder " + title, typeof(RectTransform));
        var holderRect = (RectTransform)holder.transform;
        holderRect.SetParent(parent, false);
        holderRect.anchorMin = new Vector2(0f, 1f);
        holderRect.anchorMax = new Vector2(0f, 1f);
        holderRect.pivot = new Vector2(0f, 1f);
        var viewRect = (RectTransform)view.transform;
        viewRect.SetParent(holderRect, false);
        view.Show(item, itemContext, controller, null, ui, false);
        Fit(holderRect, viewRect);
        Views.Add(view);
        Holders.Add((holderRect, viewRect));
        Plugin.Log("Trade layouts: " + title + " built (" + item.TemplateId + ", " + view.GridViews?.Length + " grid(s), view size " + viewRect.rect.size + ", holder size " + holderRect.rect.size + ").");
    }

    private static readonly List<(RectTransform Holder, RectTransform View)> Holders = new List<(RectTransform, RectTransform)>();

    /// <summary>Sizes the holder to the bounds of the view and everything in it, and puts the view's top left corner at the holder's.</summary>
    private static void Fit(RectTransform holder, RectTransform view)
    {
        if (holder == null || view == null)
        {
            return;
        }

        Canvas.ForceUpdateCanvases();
        var bounds = RectTransformUtility.CalculateRelativeRectTransformBounds(holder, view);
        holder.sizeDelta = new Vector2(Mathf.Max(bounds.size.x, 10f), Mathf.Max(bounds.size.y, 10f));
        view.anchoredPosition += new Vector2(-bounds.min.x, -bounds.max.y);
    }

    /// <summary>One frame later the grids have their final sizes: fit again (the grids are sized in the frame after Show).</summary>
    private static System.Collections.IEnumerator FitLater(List<(RectTransform Holder, RectTransform View)> holders)
    {
        yield return null;
        foreach (var (holder, view) in holders)
        {
            Fit(holder, view);
        }

        Plugin.Log("Trade layouts: sizes fitted: " + string.Join(", ", holders.Where(h => h.Holder != null).Select(h => h.Holder.name + " " + h.Holder.rect.size)));
    }

    private static void Dump(Transform node, int depth, int max, StringBuilder text)
    {
        if (node == null || depth > max)
        {
            return;
        }

        var rect = node as RectTransform;
        var components = node.GetComponents<Component>().Where(c => c != null && !(c is Transform)).Select(c => c.GetType().Name);
        text.Append(new string(' ', depth * 2)).Append(node.name).Append(node.gameObject.activeSelf ? "" : " (off)")
            .Append(rect != null ? " size " + rect.rect.size : "").Append(" [").Append(string.Join(", ", components)).Append("]").AppendLine();
        for (var i = 0; i < node.childCount && i < 12; i++)
        {
            Dump(node.GetChild(i), depth + 1, max, text);
        }
    }
}
