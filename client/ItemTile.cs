using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// One item tile for every window (author 2026-12-11, TODO 25: the stash, the trader, the hand-in grid, the messages, the inspect window and the builder each built their own picture, so an
/// item looked and behaved a little different in each). Here: the game's picture of the item, the tile with the colour of its value tier, the marks on it (count, armor class and condition,
/// fill level, caliber, map tag, wishlist frame, quest mark, pin) and the hover (the name label of the PRO window and the green glow on what it fits). What only one place does (dragging in
/// the stash, a click that puts an offer on the table) is added there on top.
/// </summary>
internal static class ItemTile
{
    private static readonly HashSet<string> Unmade = new HashSet<string>();

    /// <summary>
    /// A new item of a template (for pictures, names, prices and checks; it lies nowhere), <paramref name="count"/> as its stack. Null when the template is unknown (logged once per template).
    /// The one place for it (author 2026-12-11: twelve windows had their own copy of this).
    /// </summary>
    internal static Item FromTpl(string tpl, int count = 1)
    {
        if (string.IsNullOrEmpty(tpl))
        {
            return null;
        }

        try
        {
            var item = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
            if (item != null && count > 1)
            {
                item.StackObjectsCount = count;
            }

            return item;
        }
        catch (Exception e)
        {
            if (Unmade.Add(tpl))
            {
                Plugin.LogError("Item tile: no item can be made of " + tpl + ": " + e.Message);
            }

            return null;
        }
    }

    /// <summary>The background of a tile without a value tier.</summary>
    internal static readonly Color32 Plain = new Color32(60, 58, 50, 255);

    /// <summary>The game's picture of the item in this node; it fills in when the game has drawn it. Without an item the node gets an empty (hidden) image.</summary>
    internal static Image Picture(RectTransform node, Item item, bool fresh = false, Item fallback = null)
    {
        var image = node.gameObject.AddComponent<Image>();
        image.preserveAspect = true;
        image.raycastTarget = false;
        image.enabled = false;
        if (item == null)
        {
            return image;
        }

        var view = node.gameObject.AddComponent<MessagesIcon>();
        view.Target = image;
        try
        {
            // the plan maps the PRO server makes have no picture of their own in the game: the picture of the plan map they were made from (author 2026-12-12)
            var drawn = ProMaps.MadeByPro(item.TemplateId) ? FromTpl(ProMaps.MadeFrom) ?? item : item;
            view.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(drawn, 1, fresh);
        }
        catch (Exception e)
        {
            Plugin.Trace("Item tile: no picture for " + item.TemplateId + ": " + e.Message);
            try
            {
                if (fallback != null && !Il2.Same(fallback, item))
                {
                    view.Source = EFT.UI.DragAndDrop.ItemViewFactory.LoadItemIcon(fallback); // e.g. the planned weapon of the builder could not be drawn: the real one
                }
            }
            catch (Exception)
            {
                // no picture at all
            }
        }

        return image;
    }

    /// <summary>The picture in a child node that fills the box, <paramref name="inset"/> pixels from its edges.</summary>
    internal static Image PictureIn(RectTransform box, Item item, float inset, bool fresh = false)
    {
        var picture = MessagesPanel.Node(box, "picture");
        MessagesPanel.Stretch(picture);
        picture.offsetMin = new Vector2(inset, inset);
        picture.offsetMax = new Vector2(-inset, -inset);
        return Picture(picture, item, fresh);
    }

    /// <summary>The marks on the tile, the same everywhere: pin, stack count (unless the place shows its own number), armor, fill level, tags, caliber, magazine content, wishlist frame, quest mark.</summary>
    internal static void Marks(RectTransform box, Item item, bool count = true) => VStash.TileMarks(box, item, count);

    /// <summary>Only the blue frame of the wishlist (small pictures in lists, where the other marks would not be readable).</summary>
    internal static void WishFrame(RectTransform box, Item item) => VStash.WishFrame(box, item);

    /// <summary>The hover: the name label of the PRO window (with an extra text under it) and the green glow on what the item fits.</summary>
    internal static VStashOfferHover Hover(GameObject tile, Item item, string extra = null)
    {
        var hover = tile.AddComponent<VStashOfferHover>();
        hover.Item = item;
        hover.Extra = extra;
        return hover;
    }

    /// <summary>
    /// A whole tile at a place of a grid (top left anchored): background in the colour of the value tier (or <paramref name="back"/>), the picture, the marks and the hover.
    /// <paramref name="count"/> false: the place writes its own number (the stock of an offer, what is needed).
    /// </summary>
    internal static RectTransform Make(RectTransform parent, Item item, Vector2 at, Vector2 size, float inset = 2f, Color? back = null, bool count = true, string extra = null, bool hover = true)
    {
        var tile = MessagesPanel.Node(parent, "item tile");
        tile.anchorMin = tile.anchorMax = tile.pivot = new Vector2(0f, 1f);
        tile.anchoredPosition = at;
        tile.sizeDelta = size;
        tile.gameObject.AddComponent<Image>().color = back ?? (item != null ? VStash.TierColorOf(item) : null) ?? (Color)Plain;
        PictureIn(tile, item, inset);
        if (item != null)
        {
            Marks(tile, item, count);
            if (hover)
            {
                Hover(tile.gameObject, item, extra);
            }
        }

        return tile;
    }
}
