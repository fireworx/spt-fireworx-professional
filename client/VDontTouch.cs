using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// "Don't touch" (author 2026-12-12, the KEEP tag of 4.1.6 for every item): an item of the stash marked by the menu or the key T stays where it lies. SORT, Tidy up and the boxes
/// leave it and its contents alone, nothing is sorted into it, and nothing of it is used for builds, crafts, fuel or the gear rack (the server leaves it out of the stash it reads).
/// The mark: a black dashed frame; when something in it is wanted (wishlist, quest) the gaps between the dashes are turquoise.
/// </summary>
public static partial class VStash
{
    private static HashSet<string> _dontTouch = new HashSet<string>();
    private static bool _dontTouchAsked;

    /// <summary>The item itself is marked.</summary>
    internal static bool DontTouchMarked(Item item)
    {
        if (!_dontTouchAsked)
        {
            _dontTouchAsked = true;
            _ = LoadDontTouch();
        }

        return item != null && _dontTouch.Count > 0 && _dontTouch.Contains(item.Id.ToString());
    }

    /// <summary>The item or a container it lies in is marked: it is not used.</summary>
    internal static bool DontTouch(Item item)
    {
        if (item == null || (_dontTouchAsked && _dontTouch.Count == 0))
        {
            return false;
        }

        var current = item;
        for (var i = 0; i < 64 && current != null; i++)
        {
            if (DontTouchMarked(current))
            {
                return true;
            }

            current = current.CurrentAddress?.Container?.ParentItem;
        }

        return false;
    }

    private static async Task LoadDontTouch()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/donttouch/get", "{}");
            if ((bool?)reply["Ok"] ?? false)
            {
                _dontTouch = new HashSet<string>((reply["Ids"] as JArray ?? new JArray()).Select(t => (string)t));
                if (_dontTouch.Count > 0)
                {
                    var marked = new HashSet<string>(_dontTouch);
                    MarksFollow(i => marked.Contains(i.Id.ToString()));
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Don't touch: " + e.Message);
        }
    }

    /// <summary>Marks or frees an item of the stash (the menu entry DON'T TOUCH / TOUCH AGAIN and the key T); only its frame is drawn again.</summary>
    internal static async Task<bool> SetDontTouch(Item item, bool on)
    {
        try
        {
            var id = item.Id.ToString();
            var reply = await ProServer.Ask("/pro/donttouch/set", Newtonsoft.Json.JsonConvert.SerializeObject(new { Id = id, On = on }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Don't touch could not be changed: " + (string)reply["Error"]);
                return false;
            }

            _dontTouch = new HashSet<string>((reply["Ids"] as JArray ?? new JArray()).Select(t => (string)t));
            _dontTouchAsked = true;
            var tiles = MarksFollow(i => i.Id.ToString() == id);
            var name = item.ShortName.Localized();
            NotificationGate.Message(on ? name + ": don't touch. SORT, crafts, fuel and builds leave it" + (item is CompoundItem ? " and its contents" : "") + " alone." : name + " can be used again.");
            Plugin.Log("TEST don't touch: " + name + (on ? " marked" : " freed") + ", " + tiles + " tile(s) framed anew in place - ok.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Don't touch: " + e.Message);
            return false;
        }
    }

    /// <summary>The item lies in your stash (directly or in a container there): only those can be marked.</summary>
    internal static bool InOwnStash(Item item)
    {
        try
        {
            // the stash check of every place (StashScreen.Holds walks up the containers); GetRootItem did not reach the stash in 5.0, the menu entry and T stayed away (2026-12-12)
            return item?.CurrentAddress != null && !(item is Stash) && StashScreen.Holds(item);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>The black dashed frame of a marked item; turquoise between the dashes when something in it is wanted (wishlist, quest).</summary>
    private static void DontTouchFrame(RectTransform box, Item item)
    {
        var wanted = false;
        try
        {
            wanted = item.GetAllItems().Any(i => IsWished(i) || QuestWants(i));
        }
        catch (Exception)
        {
            // nothing known as wanted
        }

        var frame = MessagesPanel.Node(box, "dont touch frame");
        MessagesPanel.Stretch(frame);
        const float thick = 3f;
        var size = box.sizeDelta;
        if (size.x < 1f || size.y < 1f)
        {
            size = new Vector2(64f, 64f);
        }

        void Piece(Vector2 min, Vector2 max, Vector2 pivot, Vector2 sizeDelta, Color colour)
        {
            var piece = MessagesPanel.Node(frame, "dash");
            piece.anchorMin = min;
            piece.anchorMax = max;
            piece.pivot = pivot;
            piece.anchoredPosition = Vector2.zero;
            piece.sizeDelta = sizeDelta;
            var image = piece.gameObject.AddComponent<Image>();
            image.color = colour;
            image.raycastTarget = false;
        }

        if (wanted)
        {
            var gap = (Color)LootMarkers.QuestColour;
            Piece(new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(0.5f, 1f), new Vector2(0f, thick), gap);
            Piece(new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0.5f, 0f), new Vector2(0f, thick), gap);
            Piece(new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(0f, 0.5f), new Vector2(thick, 0f), gap);
            Piece(new Vector2(1f, 0f), new Vector2(1f, 1f), new Vector2(1f, 0.5f), new Vector2(thick, 0f), gap);
        }

        var black = new Color(0f, 0f, 0f, 1f);
        var across = Math.Max(3, Mathf.RoundToInt(size.x / 10f));
        for (var i = 0; i < across; i++)
        {
            var from = (float)i / across;
            var to = (i + 0.55f) / across;
            Piece(new Vector2(from, 1f), new Vector2(to, 1f), new Vector2(0f, 1f), new Vector2(0f, thick), black);
            Piece(new Vector2(from, 0f), new Vector2(to, 0f), new Vector2(0f, 0f), new Vector2(0f, thick), black);
        }

        var down = Math.Max(3, Mathf.RoundToInt(size.y / 10f));
        for (var i = 0; i < down; i++)
        {
            var from = (float)i / down;
            var to = (i + 0.55f) / down;
            Piece(new Vector2(0f, from), new Vector2(0f, to), new Vector2(0f, 0f), new Vector2(thick, 0f), black);
            Piece(new Vector2(1f, from), new Vector2(1f, to), new Vector2(1f, 0f), new Vector2(thick, 0f), black);
        }
    }
}
