using System;
using System.Collections;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using EFT.UI;
using HarmonyLib;
using SPT.Reflection.Patching;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The PROFESSIONAL menu in the inventory screen, in the raid only (author 2026-11-26): a button "PROFESSIONAL" at the bottom, right of the quick access slots and in front of the marker
/// button, opens a panel with the entries over the inventory (it was a tab before). Escape in a window goes back to the panel, Escape in the panel closes only the panel (back to the
/// inventory), Tab closes the window, the panel and the inventory together (<see cref="PocketKeysPatch"/>).
/// </summary>
internal class PocketTabPatch : ModulePatch
{
    private static GameObject _bar, _mapBar, _panel;

    /// <summary>Width of the button bar and the gap: the marker button sits behind it.</summary>
    internal const float BarWidth = 150f, BarGap = 8f;

    /// <summary>The panel with the entries is shown over the inventory.</summary>
    internal static bool PanelVisible => _panel != null && _panel.activeSelf;

    internal static void TogglePanel()
    {
        if (_panel == null)
        {
            return;
        }

        if (_panel.activeSelf)
        {
            ClosePanel();
        }
        else
        {
            WorldMap.Close();
            _panel.SetActive(true);
            _panel.transform.SetAsLastSibling();
        }
    }

    internal static void ClosePanel()
    {
        if (_panel != null)
        {
            _panel.SetActive(false);
        }
    }

    protected override MethodBase GetTargetMethod()
    {
        foreach (var method in typeof(InventoryScreen).GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
        {
            if (method.Name == "Show" && method.GetParameters().Length == 10)
            {
                return method;
            }
        }

        throw new Exception("InventoryScreen.Show (10 parameters) not found");
    }

    [PatchPostfix]
    private static void Postfix(InventoryScreen __instance, EFT.InventoryLogic.CompoundItem lootItem)
    {
        try
        {
            Remove();
            // a container or a body is open: the marker button sets a Loot marker; not for the own stash (the hideout crate, author 2026-11-26)
            var ownStash = lootItem != null && (lootItem == GamePlayerOwner.MyPlayer?.Profile?.Inventory?.Stash || lootItem.GetType().Name.IndexOf("Stash", StringComparison.OrdinalIgnoreCase) >= 0);
            ProMarkers.LootScreen = lootItem != null && !ownStash;
            if (lootItem != null && !ownStash)
            {
                LootMarkers.Opened(lootItem);
            }
            if (lootItem != null)
            {
                Plugin.Log("Inventory open with a loot screen: " + lootItem.GetType().Name + " " + lootItem.TemplateId + (ownStash ? " (own stash, the marker button sets a POI)." : "."));
            }
            PanelLocator.Screen = __instance;
            if (!Plugin.IsInRaid())
            {
                return;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            Build(__instance);
            if (watch.ElapsedMilliseconds >= 10)
            {
                Plugin.Log("Inventory open: the pocket tab took " + watch.ElapsedMilliseconds + " ms.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Pocket tab failed: " + e);
        }
    }

    private static void Remove()
    {
        if (_bar != null)
        {
            UnityEngine.Object.Destroy(_bar);
        }

        if (_mapBar != null)
        {
            UnityEngine.Object.Destroy(_mapBar);
        }

        WorldMap.Remove();

        if (_panel != null)
        {
            UnityEngine.Object.Destroy(_panel);
        }

        _bar = _mapBar = _panel = null;
    }

    private static void Build(InventoryScreen screen)
    {
        var font = screen.GetComponentInChildren<TMP_Text>(true);

        // no marker button in a zone, at a door of a trader or the hideout, and not in the stash of a trader (author 2026-11-25)
        if (!ZoneService.InAnyZone && !ZoneService.PlayerInHideoutZone(GamePlayerOwner.MyPlayer) && !RentStashScreen.Active && DoorInteraction.TradersNear(GamePlayerOwner.MyPlayer) == null)
        {
            ProMarkers.ShowBar(); // the button for the map markers, behind the PROFESSIONAL button
        }

        var panel = BuildPanel(screen, font);
        panel.SetActive(false);
        _panel = panel;
        Plugin.Instance.StartCoroutine(BuildButton(screen));
    }

    /// <summary>The button right of the quick access slots (the marker button sits behind it).</summary>
    private static IEnumerator BuildButton(InventoryScreen screen)
    {
        InventoryScreenQuickAccessPanel quick = null;
        var deadline = Time.realtimeSinceStartup + 3f;
        while (Time.realtimeSinceStartup < deadline)
        {
            quick = screen != null ? screen.GetComponentInChildren<InventoryScreenQuickAccessPanel>(true) : null;
            if (quick != null && quick.gameObject.activeInHierarchy)
            {
                break;
            }

            quick = null;
            yield return null;
        }

        if (quick == null)
        {
            Plugin.Log("PROFESSIONAL button: the quick access panel of the inventory was not found.");
            yield break;
        }

        yield return null;
        try
        {
            var font = quick.GetComponentInChildren<TMP_Text>(true);
            var height = Mathf.Max(((RectTransform)quick.transform).rect.height, 40f);
            _bar = MakeBar(quick.transform, font, height, BarGap, "ProProfiBar", "PROFESSIONAL", TogglePanel);
            Plugin.Log("PROFESSIONAL button: built next to " + quick.name + ", with the world map button behind it.");
        }
        catch (Exception e)
        {
            Plugin.LogError("PROFESSIONAL button: building failed: " + e);
        }
    }

    /// <summary>A button bar right of the quick access slots, at the offset from their right edge.</summary>
    private static GameObject MakeBar(Transform quick, TMP_Text font, float height, float x, string name, string text, Action click)
    {
        var bar = new GameObject(name, typeof(RectTransform));
        var rect = (RectTransform)bar.transform;
        rect.SetParent(quick, false);
        rect.anchorMin = new Vector2(1f, 0.5f);
        rect.anchorMax = new Vector2(1f, 0.5f);
        rect.pivot = new Vector2(0f, 0.5f);
        rect.anchoredPosition = new Vector2(x, 0f);
        rect.sizeDelta = new Vector2(BarWidth, height);
        bar.AddComponent<LayoutElement>().ignoreLayout = true;

        var go = new GameObject("Button", typeof(RectTransform));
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
        button.onClick.AddListener(() => click());
        var label = NewLabel(go.transform, font, text, 15f, new Color32(20, 20, 20, 255), TextAlignmentOptions.Center);
        var box = label.rectTransform;
        box.anchorMin = Vector2.zero;
        box.anchorMax = Vector2.one;
        box.offsetMin = new Vector2(2f, 0f);
        box.offsetMax = new Vector2(-2f, 0f);
        rect.SetAsLastSibling();
        return bar;
    }

    private static readonly Color ButtonColor = new Color(0.16f, 0.16f, 0.16f, 1f);

    private static TextMeshProUGUI NewLabel(Transform parent, TMP_Text font, string text, float size, Color color, TextAlignmentOptions alignment)
    {
        var label = new GameObject("Label", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
        label.transform.SetParent(parent, false);
        if (font != null)
        {
            label.font = font.font;
            label.fontSharedMaterial = font.fontSharedMaterial;
        }

        label.text = text;
        label.fontSize = size;
        label.color = color;
        label.alignment = alignment;
        label.raycastTarget = false;
        return label;
    }

    private static TMP_Text AddButton(RectTransform column, TMP_Text font, string text, Action onClick)
    {
        var go = new GameObject("Button " + text, typeof(RectTransform), typeof(Image), typeof(Button), typeof(LayoutElement));
        go.transform.SetParent(column, false);
        go.GetComponent<LayoutElement>().preferredHeight = 40f;
        var image = go.GetComponent<Image>();
        image.color = ButtonColor;
        var button = go.GetComponent<Button>();
        button.targetGraphic = image;
        var colors = button.colors;
        colors.highlightedColor = new Color(1.4f, 1.4f, 1.4f, 1f);
        colors.pressedColor = new Color(0.7f, 0.7f, 0.7f, 1f);
        button.colors = colors;
        button.onClick.AddListener(() => onClick());
        var label = NewLabel(go.transform, font, text.ToUpperInvariant(), 20f, new Color(0.85f, 0.85f, 0.85f, 1f), TextAlignmentOptions.MidlineLeft);
        var labelRect = label.rectTransform;
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(16f, 0f);
        labelRect.offsetMax = new Vector2(-16f, 0f);
        return label;
    }

    private static RectTransform NewColumn(RectTransform parent, TMP_Text font, string header)
    {
        var go = new GameObject("Column " + header, typeof(RectTransform), typeof(VerticalLayoutGroup), typeof(LayoutElement));
        go.transform.SetParent(parent, false);
        go.GetComponent<LayoutElement>().flexibleWidth = 1f;
        var layout = go.GetComponent<VerticalLayoutGroup>();
        layout.spacing = 6f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        var title = NewLabel(go.transform, font, header, 18f, new Color(0.6f, 0.6f, 0.6f, 1f), TextAlignmentOptions.MidlineLeft);
        title.gameObject.AddComponent<LayoutElement>().preferredHeight = 30f;
        return go.GetComponent<RectTransform>();
    }

    /// <summary>Two columns: what works anywhere in a raid (left), and the hideout's menu (right, only in a hideout zone).</summary>
    private static GameObject BuildPanel(InventoryScreen screen, TMP_Text font)
    {
        var player = GamePlayerOwner.MyPlayer;
        var inHideout = player != null && (ZoneService.InHideoutZone || ZoneService.PlayerInHideoutZone(player));
        // a shade over the whole inventory lies behind the panel: nothing of the inventory or the stash can be clicked or dragged while the menu is open (author 2026-11-29)
        var shade = new GameObject("ProPocketShade", typeof(RectTransform), typeof(Image));
        var cover = shade.GetComponent<RectTransform>();
        cover.SetParent(screen.transform, false);
        cover.anchorMin = Vector2.zero;
        cover.anchorMax = Vector2.one;
        cover.offsetMin = cover.offsetMax = Vector2.zero;
        shade.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0.7f);
        var root = new GameObject("ProPocketPanel", typeof(RectTransform), typeof(Image));
        var rect = root.GetComponent<RectTransform>();
        rect.SetParent(cover, false);
        rect.anchorMin = new Vector2(inHideout ? 0.2f : 0.3f, 0.06f);
        rect.anchorMax = new Vector2(inHideout ? 0.8f : 0.7f, 0.86f);
        rect.offsetMin = rect.offsetMax = Vector2.zero;
        root.GetComponent<Image>().color = new Color(0.07f, 0.07f, 0.07f, 0.98f);

        var layout = root.AddComponent<HorizontalLayoutGroup>();
        layout.padding = new RectOffset(24, 24, 20, 20);
        layout.spacing = 32f;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        layout.childAlignment = TextAnchor.UpperLeft;

        var left = NewColumn(rect, font, "ANYWHERE");
        var leftList = MessagesPanel.Scroll(left); // the list scrolls: more entries than the panel is high (the last ones were cut off)
        foreach (var entry in PocketMenu.Entries())
        {
            var e = entry;
            var made = AddButton(leftList, font, e.Label, () => PocketMenu.RunFromTab(e));
            if (e.Label == "Messages")
            {
                MailCounts.Bind(made, e.Label); // "MESSAGES   3 NEW / 41": unread and all
            }
        }

        if (inHideout)
        {
            var right = NewColumn(rect, font, "HIDEOUT");
            var rightList = MessagesPanel.Scroll(right);
            foreach (var (label, action) in ZoneService.HideoutEntries())
            {
                var run = action;
                var made = AddButton(rightList, font, label, () => PocketMenu.RunHideoutFromTab(run));
                if (label == "Messages")
                {
                    MailCounts.Bind(made, label);
                }
            }
        }

        return shade;
    }
}


/// <summary>
/// Escape and Tab in the inventory with the PROFESSIONAL menu open (author 2026-11-26): Escape goes back one step (a window to the panel, the panel to the inventory, and only then does the inventory
/// close); Tab closes the window, the panel and the inventory together.
/// </summary>
internal class PocketKeysPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(InventoryScreen), nameof(InventoryScreen.TranslateCommand));
    }

    [PatchPrefix]
    private static bool Prefix(EFT.InputSystem.ECommand command, ref EFT.InputSystem.InputNode.ETranslateResult __result)
    {
        try
        {
            if (command == EFT.InputSystem.ECommand.Escape)
            {
                // a window answers Escape itself (every frame, see MessagesPanel.Tick): the inventory stays open
                if (MessagesPanel.IsOpen || MessagesWindow.Visible || HideoutHub.Visible || MessagesPanel.EscapeFrame == Time.frameCount)
                {
                    __result = EFT.InputSystem.InputNode.ETranslateResult.BlockAll;
                    return false;
                }

                if (PocketTabPatch.PanelVisible || WorldMap.Visible)
                {
                    PocketTabPatch.ClosePanel();
                    WorldMap.Close();
                    __result = EFT.InputSystem.InputNode.ETranslateResult.BlockAll;
                    return false;
                }
            }
            else if (command == EFT.InputSystem.ECommand.ToggleInventory && (PocketTabPatch.PanelVisible || WorldMap.Visible || MessagesPanel.IsOpen))
            {
                MessagesPanel.Close();
                PocketTabPatch.ClosePanel();
                WorldMap.Close(); // the inventory closes after this as usual
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("PROFESSIONAL keys: " + e.Message);
        }

        return true;
    }
}
