using System;
using UnityEngine;
using UnityEngine.EventSystems;

namespace Professional;

/// <summary>Pointer enter and exit as two actions (the slot chips of the weapon builder mark their place on the picture while the mouse is over them).</summary>
public sealed class BuilderHover : MonoBehaviour, IPointerEnterHandler, IPointerExitHandler
{
    public BuilderHover(System.IntPtr pointer) : base(pointer)
    {
    }

    public Action OnEnter;
    public Action OnExit;

    public void OnPointerEnter(PointerEventData data) => OnEnter?.Invoke();

    public void OnPointerExit(PointerEventData data) => OnExit?.Invoke();

    private void OnDisable() => OnExit?.Invoke();
}

/// <summary>
/// Tiles of different sizes in rows (author 2026-12-11: the builder's slots and parts as items at 125 % of a stash cell, no names, the hover tells them): each child keeps its size, a row breaks
/// when the width is full; the height of the holder follows (its LayoutElement), so the window or the scroll area around it fits.
/// </summary>
public sealed class TileFlow : MonoBehaviour
{
    public TileFlow(System.IntPtr pointer) : base(pointer)
    {
    }

    public float Gap = 4f;
    private float _width = -1f;
    private int _count = -1;

    private void LateUpdate()
    {
        var box = GetComponent<RectTransform>();
        var width = box != null ? box.rect.width : 0f;
        if (width <= 1f || (Mathf.Abs(width - _width) < 0.5f && transform.childCount == _count))
        {
            return;
        }

        Place(width);
    }

    /// <summary>Puts the tiles in rows for this width (also called at once with a guess, so the first frame is not a heap).</summary>
    public void Place(float width)
    {
        _width = width;
        _count = transform.childCount;
        float x = 0f, y = 0f, row = 0f;
        for (var i = 0; i < transform.childCount; i++)
        {
            var tile = transform.GetChild(i).GetComponent<RectTransform>();
            if (tile == null)
            {
                continue;
            }

            var size = tile.sizeDelta;
            if (x > 0f && x + size.x > width)
            {
                x = 0f;
                y += row + Gap;
                row = 0f;
            }

            tile.anchorMin = tile.anchorMax = tile.pivot = new Vector2(0f, 1f);
            tile.anchoredPosition = new Vector2(x, -y);
            x += size.x + Gap;
            row = Mathf.Max(row, size.y);
        }

        var layout = GetComponent<UnityEngine.UI.LayoutElement>();
        if (layout != null)
        {
            layout.minHeight = layout.preferredHeight = y + row;
        }
    }
}
