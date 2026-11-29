using System;
using System.Collections;
using System.Linq;
using EFT.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// A bar over the stash in the inventory of a hideout zone with two buttons, SORT (push everything up, <see cref="StashWindow.SortUp"/>) and TIDY UP (lay loose
/// items into the boxes, <see cref="StashWindow.TidyUp"/>): what the stash outside the raid has (author 2026-11-24; search is a TODO). Built the same way as the
/// bars of the rented stash (<see cref="RentStashScreen"/>), on the stash panel of the inventory screen.
/// </summary>
internal static class StashBar
{
    private static GameObject _bar;

    /// <summary>Builds the bar once the inventory has drawn its stash panel.</summary>
    internal static void Show()
    {
        Plugin.Instance.StartCoroutine(Build());
    }

    /// <summary>Removes the bar (the inventory closed).</summary>
    internal static void Hide()
    {
        if (_bar != null)
        {
            UnityEngine.Object.Destroy(_bar);
            _bar = null;
        }
    }

    private static IEnumerator Build()
    {
        SimpleStashPanel panel = null;
        var deadline = Time.realtimeSinceStartup + 3f;
        while (Time.realtimeSinceStartup < deadline && StashScreen.Active)
        {
            panel = PanelLocator.Find();
            if (panel != null)
            {
                break;
            }

            yield return null;
        }

        if (panel == null || !StashScreen.Active)
        {
            Plugin.Log("Stash bar: the stash panel of the inventory was not found, no bar.");
            yield break;
        }

        yield return null; // the panel lays itself out first
        try
        {
            Hide();
            var font = panel._containerName;
            _bar = new GameObject("ProStashBar", typeof(RectTransform));
            var rect = (RectTransform)_bar.transform;
            rect.SetParent(panel.transform, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            // above the top edge of the panel, so that the stash grid is not covered (author 2026-11-24: the grid lay under the buttons)
            rect.pivot = new Vector2(0.5f, 0f);
            rect.anchoredPosition = Vector2.zero;
            rect.sizeDelta = new Vector2(0f, 38f);
            var clipping = panel.GetComponentsInParent<Component>(true).Where(c => c is Mask || c is RectMask2D).Select(c => c.name).ToArray();
            if (clipping.Length > 0)
            {
                Plugin.Log("Stash bar: the panel sits under a mask (" + string.Join(", ", clipping) + "), the bar above it may be cut off.");
            }
            _bar.AddComponent<Image>().color = new Color(0.07f, 0.08f, 0.08f, 0.97f);
            // no layout group (a group inside the panel's own layout hung the game at 15:19 on 2026-11-24): the bar ignores the panel's layout and the
            // two buttons sit at fixed halves
            _bar.AddComponent<LayoutElement>().ignoreLayout = true;

            AddButton(rect, font, "SORT", StashWindow.SortUp, 0f, 0.5f);
            AddButton(rect, font, "TIDY UP", StashWindow.TidyUp, 0.5f, 1f);
            rect.SetAsLastSibling();
            Plugin.Log("Stash bar: built over " + panel.name + " (" + ((RectTransform)panel.transform).rect.size + ").");
        }
        catch (Exception e)
        {
            Plugin.LogError("Stash bar: building failed: " + e);
        }
    }

    private static void AddButton(RectTransform bar, TextMeshProUGUI font, string text, Action click, float from, float to)
    {
        var go = new GameObject(text, typeof(RectTransform));
        go.transform.SetParent(bar, false);
        var place = (RectTransform)go.transform;
        place.anchorMin = new Vector2(from, 0f);
        place.anchorMax = new Vector2(to, 1f);
        place.offsetMin = new Vector2(from == 0f ? 6f : 3f, 4f);
        place.offsetMax = new Vector2(to == 1f ? -6f : -3f, -4f);
        var image = go.AddComponent<Image>();
        image.color = new Color32(197, 160, 72, 255);
        var button = go.AddComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(() => click());

        var label = new GameObject("Label", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
        label.transform.SetParent(go.transform, false);
        if (font != null)
        {
            label.font = font.font;
            label.fontSharedMaterial = font.fontSharedMaterial;
        }

        label.text = text;
        label.fontSize = 13f;
        label.color = new Color32(20, 20, 20, 255);
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        var box = label.rectTransform;
        box.anchorMin = Vector2.zero;
        box.anchorMax = Vector2.one;
        box.offsetMin = new Vector2(2f, 0f);
        box.offsetMax = new Vector2(-2f, 0f);
    }
}
