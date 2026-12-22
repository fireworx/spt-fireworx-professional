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
        public Image Bar;
        public string Text;
        public int Count = 1;
        public float Born;
        public float Life;
        public string Key; // a fixed one (author 2026-12-13): stays as long as Keep says so
        public Func<bool> Keep;
    }

    /// <summary>
    /// A fixed notification (author 2026-12-13: "fixed notifications that stay as long as one points at it, or the quest zone, or I stand at the trader or am in the hideout"): it stays while
    /// <paramref name="keep"/> is true and goes away by itself when it is not any more; the same key again changes its text. Main thread only.
    /// </summary>
    internal static void Sticky(string key, string text, Func<bool> keep)
    {
        try
        {
            var entry = Entries.FirstOrDefault(e => e.Key == key && e.Root != null);
            if (entry != null)
            {
                entry.Keep = keep;
                if (entry.Text != text)
                {
                    entry.Text = text;
                    entry.Label.text = text;
                }

                return;
            }

            Plugin.Log("Toast (fixed): " + text.Replace("\n", " | "));
            var made = Show(text, false, float.MaxValue, false);
            if (made != null)
            {
                made.Key = key;
                made.Keep = keep;
                made.Bar.color = new Color32(70, 190, 180, 255);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Toasts (fixed): " + e.Message);
        }
    }

    /// <summary>The fixed notification of this key goes away now.</summary>
    internal static void Unstick(string key)
    {
        var entry = Entries.FirstOrDefault(e => e.Key == key);
        if (entry != null)
        {
            if (entry.Root != null)
            {
                UnityEngine.Object.Destroy(entry.Root);
            }

            Entries.Remove(entry);
        }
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

            var gone = false;
            if (entry.Keep != null)
            {
                try
                {
                    gone = !entry.Keep();
                }
                catch (Exception)
                {
                    gone = true;
                }
            }

            var age = now - entry.Born;
            if (gone || age >= entry.Life)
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

        _canvas = Ui.Canvas("PRO toasts", 400); // above every window of ours
        UnityEngine.Object.DontDestroyOnLoad(_canvas);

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

    private static Entry Show(string text, bool warn, float seconds, bool merge = true)
    {
        EnsureCanvas();
        var now = Time.unscaledTime;
        var last = Entries.Count > 0 ? Entries[Entries.Count - 1] : null;
        if (merge && last != null && last.Root != null && last.Key == null && last.Text == text)
        {
            // the same thing again: counted, and shown for its time anew
            last.Count++;
            last.Born = now;
            last.Group.alpha = 1f;
            last.Label.text = text + "   (x" + last.Count + ")";
            return last;
        }

        while (Entries.Count(e => e.Key == null) >= MostAtOnce)
        {
            var oldest = Entries.First(e => e.Key == null); // a fixed one is never pushed out
            if (oldest.Root != null)
            {
                UnityEngine.Object.Destroy(oldest.Root);
            }

            Entries.Remove(oldest);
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
        var entry = new Entry
        {
            Root = root.gameObject, Group = group, Label = label, Bar = bar.GetComponent<Image>(), Text = text, Born = now,
            Life = seconds > 0f ? seconds : Mathf.Clamp(2.8f + text.Length * 0.03f, 3f, 5f),
        };
        Entries.Add(entry);
        return entry;
    }
}

/// <summary>A click on a notification takes it away at once (only where the mouse is free).</summary>
internal sealed class ToastClick : MonoBehaviour, IPointerClickHandler
{
    public ToastClick(System.IntPtr pointer) : base(pointer)
    {
    }

    public void OnPointerClick(PointerEventData data) => Toasts.Dismiss(gameObject);
}
