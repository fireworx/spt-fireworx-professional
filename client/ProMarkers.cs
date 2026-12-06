using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.UI;
using Newtonsoft.Json.Linq;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// Markers for the map of the DynamicMaps mod (author 2026-11-24): the player's own markers, set on the way with a button right of the quick access slots of the inventory
/// (SET MARKER, or REMOVE MARKER when one is within <see cref="Radius"/> metres), and the bodies that come back with the kept loot (those of bots the player shot
/// red, the others white). Kept with the loot on the server and gone with it when its time is over (48 hours of raid time). The drawing is
/// <see cref="DynamicMapsMarkers"/>; this part works without that mod.
/// </summary>
internal static class ProMarkers
{
    internal sealed class Marker
    {
        public Vector3 Position;
        /// <summary>"Loot" (set in the loot screen) or "POI" (set on the way); a marker of the first version is called "Marker" and counts as a POI.</summary>
        public string Text = Poi;

        /// <summary>A Loot marker belongs to one container ("c:" + its id) or body ("b:" + the id of its equipment), not to a place (author 2026-12-05).</summary>
        public string Target = "";

        public bool IsLoot => Text == Loot;
    }

    /// <summary>What a Loot marker set now would belong to, and where that is (set by the window that shows it).</summary>
    internal static string LootTarget;
    internal static Vector3 LootTargetAt;

    internal static Marker OfTarget(string target) => string.IsNullOrEmpty(target) ? null : User.FirstOrDefault(m => m.IsLoot && m.Target == target);

    internal const string Loot = "Loot";
    internal const string Poi = "POI";

    /// <summary>True while the inventory shows a loot screen (a container or a body is open): the button sets a Loot marker, otherwise a POI.</summary>
    internal static bool LootScreen;

    internal const float Radius = 10f;

    /// <summary>A Loot marker within this distance of a bot body means the body (it is drawn gold, the marker is not drawn extra).</summary>
    internal const float BodyReach = 3f;

    internal static readonly List<Marker> User = new List<Marker>();
    /// <summary>The map reads its markers again.</summary>
    internal static void Refreshed() => Changed?.Invoke();

    internal static List<(Vector3 Position, bool Mine)> Bodies = new List<(Vector3, bool)>();

    /// <summary>The markers or the bodies changed (the provider of the map draws them again).</summary>
    internal static event Action Changed;

    /// <summary>The map draws its markers again (also for markers of other sources, like the transit points of the debug mode).</summary>
    internal static void RaiseChanged() => Changed?.Invoke();

    /// <summary>The nearest marker of this kind within reach (a Loot marker and a POI can stand at the same place).</summary>
    internal static Marker Near(Vector3 position, bool loot) => User.Where(m => m.IsLoot == loot && Vector3.Distance(m.Position, position) <= Radius).OrderBy(m => Vector3.Distance(m.Position, position)).FirstOrDefault();

    internal static JArray Snapshot()
    {
        return new JArray(User.Select(m => new JObject { ["X"] = m.Position.x, ["Y"] = m.Position.y, ["Z"] = m.Position.z, ["Text"] = m.Text, ["Target"] = m.Target }));
    }

    /// <summary>The kept markers and bodies of the map came from the server (at the start of a raid).</summary>
    internal static void Load(JObject reply)
    {
        User.Clear();
        foreach (var m in reply["Markers"] as JArray ?? new JArray())
        {
            User.Add(new Marker { Position = new Vector3((float)m["X"], (float)m["Y"], (float)m["Z"]), Text = (string)m["Text"] ?? Poi, Target = (string)m["Target"] ?? "" });
        }

        Bodies = (reply["Bodies"] as JArray ?? new JArray()).Select(b => (new Vector3((float)b["X"], (float)b["Y"], (float)b["Z"]), (bool?)b["Mine"] ?? false)).ToList();
        Plugin.Log("Markers: " + User.Count + " own marker(s) and " + Bodies.Count + " bot bod(ies) for the map.");
        Changed?.Invoke();
    }

    /// <summary>Sets a marker where the player stands, or takes away the one within reach.</summary>
    internal static void Toggle()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null)
        {
            return;
        }

        if (LootScreen && string.IsNullOrEmpty(LootTarget))
        {
            NotificationGate.Message("Only containers and bodies can be marked.");
            return;
        }

        var near = LootScreen ? OfTarget(LootTarget) : Near(player.Position, false);
        if (near != null)
        {
            User.Remove(near);
            NotificationGate.Message((near.IsLoot ? "Loot" : "POI") + " marker removed.");
        }
        else
        {
            User.Add(new Marker { Position = LootScreen ? LootTargetAt : player.Position, Text = LootScreen ? Loot : Poi, Target = LootScreen ? LootTarget : "" });
            NotificationGate.Message((LootScreen ? "Loot" : "POI") + " marker set.");
        }

        Changed?.Invoke();
    }

    // ---------------------------------------------------------------- the button right of the quick access slots of the inventory

    private static GameObject _bar;
    private static TextMeshProUGUI _label;

    internal static void ShowBar()
    {
        if (Plugin.Instance != null)
        {
            Plugin.Instance.StartCoroutine(BuildBar());
        }
    }

    private static System.Collections.IEnumerator BuildBar()
    {
        // to the right of the quick access slots of the inventory (author 2026-11-24: the nearby items panel of Loot In Vicinity is gone)
        InventoryScreenQuickAccessPanel quick = null;
        var deadline = Time.realtimeSinceStartup + 3f;
        while (Time.realtimeSinceStartup < deadline)
        {
            quick = PanelLocator.Screen != null ? PanelLocator.Screen.GetComponentInChildren<InventoryScreenQuickAccessPanel>(true) : null;
            if (quick != null && quick.gameObject.activeInHierarchy)
            {
                break;
            }

            quick = null;
            yield return null;
        }

        if (quick == null)
        {
            Plugin.Log("Marker button: the quick access panel of the inventory was not found.");
            yield break;
        }

        yield return null;
        try
        {
            if (_bar != null)
            {
                UnityEngine.Object.Destroy(_bar);
            }

            var font = quick.GetComponentInChildren<TMP_Text>(true);
            var height = Mathf.Max(((RectTransform)quick.transform).rect.height, 40f);
            _bar = new GameObject("ProMarkerBar", typeof(RectTransform));
            var rect = (RectTransform)_bar.transform;
            rect.SetParent(quick.transform, false);
            rect.anchorMin = new Vector2(1f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.anchoredPosition = new Vector2(PocketTabPatch.BarGap + (WorldMap.Available ? 2f : 1f) * (PocketTabPatch.BarWidth + PocketTabPatch.BarGap), 0f); // behind the PROFESSIONAL and the world map button
            rect.sizeDelta = new Vector2(150f, height);
            Plugin.Log("Marker button: next to " + quick.name + " (" + Math.Round(((RectTransform)quick.transform).rect.width) + " x " + Math.Round(height) + ").");
            _bar.AddComponent<LayoutElement>().ignoreLayout = true;

            var go = new GameObject("Marker", typeof(RectTransform));
            go.transform.SetParent(rect, false);
            var place = (RectTransform)go.transform;
            place.anchorMin = Vector2.zero;
            place.anchorMax = Vector2.one;
            place.offsetMin = new Vector2(6f, 4f);
            place.offsetMax = new Vector2(-6f, -4f);
            var image = go.AddComponent<Image>();
            image.color = new Color32(197, 160, 72, 255);
            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.onClick.AddListener(() =>
            {
                Toggle();
                Refresh();
            });

            _label = new GameObject("Label", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            _label.transform.SetParent(go.transform, false);
            if (font != null)
            {
                _label.font = font.font;
                _label.fontSharedMaterial = font.fontSharedMaterial;
            }

            _label.fontSize = 13f;
            _label.color = new Color32(20, 20, 20, 255);
            _label.alignment = TextAlignmentOptions.Center;
            _label.raycastTarget = false;
            var box = _label.rectTransform;
            box.anchorMin = Vector2.zero;
            box.anchorMax = Vector2.one;
            box.offsetMin = new Vector2(2f, 0f);
            box.offsetMax = new Vector2(-2f, 0f);
            Refresh();
            rect.SetAsLastSibling();
            Plugin.Log("Marker button: built.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Marker button: building failed: " + e);
        }
    }

    private static void Refresh()
    {
        var player = GamePlayerOwner.MyPlayer;
        if (_label != null && player != null)
        {
            _label.text = (LootScreen ? OfTarget(LootTarget) : Near(player.Position, false)) != null ? (LootScreen ? "REMOVE LOOT MARKER" : "REMOVE POI") : (LootScreen ? "MARK LOOT" : "MARK POI");
        }
    }
}