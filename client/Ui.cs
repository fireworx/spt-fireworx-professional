using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// Small building blocks that every window of the mod used to write out itself (author 2026-12-11, refactoring): the canvas of a window and the text labels laid over a tile.
/// </summary>
internal static class Ui
{
    /// <summary>
    /// The canvas of one of our windows: drawn over the screen, scaled from 1920 x 1080 (the height decides), clickable. <paramref name="order"/>: which window lies over which
    /// (60 stash and messages, 61 hideout, 62 raid map, 70 settings, 75 panels, 95 help, 400 toasts).
    /// </summary>
    internal static GameObject Canvas(string name, int order)
    {
        var go = Il2.Go(name, typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = go.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = order;
        var scaler = go.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 1f;
        return go;
    }

    /// <summary>
    /// A text laid over the whole box (a count, a caliber, a tag ...): it is placed by its alignment and margin (left, top, right, bottom) and lets the clicks through to the box.
    /// </summary>
    internal static TextMeshProUGUI Overlay(RectTransform box, string name, string text, float size, Color color, TextAlignmentOptions alignment, Vector4 margin = default, bool wrap = true)
    {
        var node = MessagesPanel.Node(box, name);
        MessagesPanel.Stretch(node);
        var label = node.gameObject.AddComponent<TextMeshProUGUI>();
        label.text = text;
        label.fontSize = size;
        label.color = color;
        label.alignment = alignment;
        label.margin = margin;
        label.raycastTarget = false;
        if (!wrap)
        {
            label.enableWordWrapping = false;
        }

        return label;
    }
}
