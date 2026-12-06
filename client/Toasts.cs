using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// Our own notifications (author 2026-12-02: the pop-ups of the game lay on top of each other so that nothing could be read): a list in the bottom right, the newest at the bottom, each one fades
/// out after 3 to 5 seconds (longer text stays longer); where the mouse is free (in the menu) a click takes one away at once. The same text again in a row is counted instead of stacked.
/// Every message of the add-on and every text notification of the game goes here (see <see cref="NotificationGate"/>).
/// </summary>
internal static class Toasts
{
    private sealed class Entry
    {
        public GameObject Root;
        public CanvasGroup Group;
        public TextMeshProUGUI Label;
        public string Text;
        public int Count = 1;
        public float Born;
        public float Life;
    }

    private const int MostAtOnce = 7;
    private const float FadeSeconds = 1.0f;
    private static GameObject _canvas;
    private static RectTransform _list;
    private static readonly List<Entry> Entries = new List<Entry>();
    private static readonly ConcurrentQueue<(string Text, bool Warn, float Seconds)> Pending = new ConcurrentQueue<(string, bool, float)>();

    /// <summary>From any thread: the message is shown with the next frame.</summary>
    internal static void Add(string text, bool warn, float seconds = 0f) // 0 = by the length of the text
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            Plugin.Log("Toast: " + text.Trim().Replace("\n", " | ") + (warn ? "  (warning)" : "")); // what the game or the mod says (to find out where a message comes from)
            Pending.Enqueue((text.Trim(), warn, seconds));
        }
    }

    internal static void Tick()
    {
        while (Pending.TryDequeue(out var item))
        {
            try
            {
                Show(item.Text, item.Warn, item.Seconds);
            }
            catch (Exception e)
            {
                Plugin.LogError("Toasts: " + e.Message);
            }
        }

        var now = Time.unscaledTime;
        for (var i = Entries.Count - 1; i >= 0; i--)
        {
            var entry = Entries[i];
            if (entry.Root == null)
            {
                Entries.RemoveAt(i);
                continue;
            }

            var age = now - entry.Born;
            if (age >= entry.Life)
            {
                UnityEngine.Object.Destroy(entry.Root);
                Entries.RemoveAt(i);
            }
            else
            {
                entry.Group.alpha = age < entry.Life - FadeSeconds ? 1f : Mathf.Clamp01((entry.Life - age) / FadeSeconds);
            }
        }
    }

    internal static void Dismiss(GameObject root)
    {
        var entry = Entries.FirstOrDefault(e => e.Root == root);
        if (entry != null)
        {
            UnityEngine.Object.Destroy(entry.Root);
            Entries.Remove(entry);
        }
    }

    private static void EnsureCanvas()
    {
        if (_canvas != null)
        {
            return;
        }

        _canvas = new GameObject("PRO toasts", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        UnityEngine.Object.DontDestroyOnLoad(_canvas);
        var canvas = _canvas.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 400; // above every window of ours
        var scaler = _canvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 1f;

        _list = MessagesPanel.Node(_canvas.transform, "list");
        _list.anchorMin = _list.anchorMax = _list.pivot = new Vector2(1f, 0f);
        _list.anchoredPosition = new Vector2(-24f, 70f);
        _list.sizeDelta = new Vector2(600f, 10f);
        var layout = _list.gameObject.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 6f;
        layout.childAlignment = TextAnchor.LowerRight;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = false;
        layout.childForceExpandHeight = false;
        var fitter = _list.gameObject.AddComponent<ContentSizeFitter>();
        fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
    }

    private static void Show(string text, bool warn, float seconds)
    {
        EnsureCanvas();
        var now = Time.unscaledTime;
        var last = Entries.Count > 0 ? Entries[Entries.Count - 1] : null;
        if (last != null && last.Root != null && last.Text == text)
        {
            // the same thing again: counted, and shown for its time anew
            last.Count++;
            last.Born = now;
            last.Group.alpha = 1f;
            last.Label.text = text + "   (x" + last.Count + ")";
            return;
        }

        while (Entries.Count >= MostAtOnce)
        {
            if (Entries[0].Root != null)
            {
                UnityEngine.Object.Destroy(Entries[0].Root);
            }

            Entries.RemoveAt(0);
        }

        var root = MessagesPanel.Node(_list, "toast");
        root.gameObject.AddComponent<Image>().color = new Color32(18, 18, 16, 235);
        var group = root.gameObject.AddComponent<CanvasGroup>();
        var element = root.gameObject.AddComponent<LayoutElement>();
        element.minWidth = 260f;
        element.preferredWidth = 580f;
        var row = root.gameObject.AddComponent<HorizontalLayoutGroup>();
        row.spacing = 12f;
        row.padding = new RectOffset(0, 14, 0, 0);
        row.childControlWidth = true;
        row.childControlHeight = true;
        row.childForceExpandWidth = false;
        row.childForceExpandHeight = true;

        var bar = MessagesPanel.Node(root, "bar");
        bar.gameObject.AddComponent<Image>().color = warn ? new Color32(229, 100, 100, 255) : new Color32(197, 160, 72, 255);
        var barElement = bar.gameObject.AddComponent<LayoutElement>();
        barElement.minWidth = barElement.preferredWidth = 6f;

        var label = MessagesPanel.Text(root, text, 20f, MessagesPanel.Ink, false);
        label.enableWordWrapping = true;
        label.margin = new Vector4(0f, 10f, 0f, 10f);
        var labelElement = label.gameObject.AddComponent<LayoutElement>();
        labelElement.flexibleWidth = 1f;
        labelElement.preferredWidth = 540f;

        root.gameObject.AddComponent<ToastClick>();
        Entries.Add(new Entry
        {
            Root = root.gameObject, Group = group, Label = label, Text = text, Born = now,
            Life = seconds > 0f ? seconds : Mathf.Clamp(2.8f + text.Length * 0.03f, 3f, 5f),
        });
    }
}

/// <summary>A click on a notification takes it away at once (only where the mouse is free).</summary>
internal sealed class ToastClick : MonoBehaviour, IPointerClickHandler
{
    public void OnPointerClick(PointerEventData data) => Toasts.Dismiss(gameObject);
}
