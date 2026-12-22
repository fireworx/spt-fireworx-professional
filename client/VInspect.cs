using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Diz.LanguageExtensions;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The inspect window of the PRO window (author 2026-12-02: the game's inspect window has to be our own, so that parts can be taken off and put on): the values of the item, and for an item with slots
/// (a weapon, a part) the tree of its slots with what sits in them. A part is taken off with one button (it lies on the side of the weapon afterwards); an empty slot offers the parts of the stash and of the
/// carried gear that fit into it. The game's window with the 3D view stays behind a button.
/// </summary>
public static partial class VStash
{
    private static string _inspectId;
    private static Item _inspectItem; // the window keeps the item itself: a part on a weapon is not among the drawn items
    private static string _pickKey;
    private static readonly List<Item> InspectTrail = new List<Item>(); // the items looked at before (a part of the weapon): BACK goes there

    internal static void InspectOwn(Item item, bool deeper = false)
    {
        if (item == null || _canvas == null)
        {
            return;
        }

        if (deeper && _inspectItem != null)
        {
            InspectTrail.Add(_inspectItem);
        }
        else if (!deeper)
        {
            InspectTrail.Clear();
        }

        _inspectItem = item;
        _inspectId = item.Id;
        _pickKey = null;
        RedrawInspect();
    }

    internal static void CloseInspect()
    {
        _inspectId = null;
        _inspectItem = null;
        _pickKey = null;
        InspectTrail.Clear();
        RedrawInspect();
    }

    private static void InspectBack()
    {
        if (InspectTrail.Count == 0)
        {
            CloseInspect();
            return;
        }

        _inspectItem = InspectTrail[InspectTrail.Count - 1];
        InspectTrail.RemoveAt(InspectTrail.Count - 1);
        _inspectId = _inspectItem.Id;
        _pickKey = null;
        RedrawInspect();
    }

    private static bool InspectIsOpen => _inspectId != null;
    private static RectTransform _inspectPanel;

    /// <summary>Only the inspect window is drawn again (opened, closed, another part, the builder changed): the window behind stays as it is (author 2026-12-12, no whole drawing).
    /// It lies above everything of the window and of the hideout menu in it.</summary>
    internal static void RedrawInspect()
    {
        if (_canvas == null)
        {
            return;
        }

        var scroll = _inspectPanel != null ? _inspectPanel.GetComponentInChildren<ScrollRect>()?.verticalNormalizedPosition : null;
        var same = _inspectPanel != null && _inspectPanel.name == "inspect " + (_inspectItem?.ShortName.Localized() ?? "");
        DropInspectPanel();
        BuildInspect();
        if (_inspectPanel != null && same && scroll.HasValue)
        {
            var view = _inspectPanel.GetComponentInChildren<ScrollRect>();
            if (view != null)
            {
                Canvas.ForceUpdateCanvases();
                view.verticalNormalizedPosition = scroll.Value;
            }
        }
    }

    private static void DropInspectPanel()
    {
        for (var i = _canvas.transform.childCount - 1; i >= 0; i--)
        {
            var overlay = _canvas.transform.GetChild(i).gameObject;
            if (overlay.name.StartsWith("inspect ", StringComparison.Ordinal))
            {
                overlay.SetActive(false);
                UnityEngine.Object.Destroy(overlay);
            }
        }

        _inspectPanel = null;
    }

    /// <summary>In the inspect window: only it is drawn again; elsewhere (the builder tab) the window.</summary>
    private static void RedrawBuilderView()
    {
        if (InspectIsOpen && _inspectPanel != null)
        {
            RedrawInspect();
        }
        else
        {
            Redraw();
        }
    }

    private static void BuildInspect()
    {
        if (_inspectId == null)
        {
            return;
        }

        var item = Items.TryGetValue(_inspectId, out var shown) ? shown : RackItems.TryGetValue(_inspectId, out var onRack) ? onRack.Item : _inspectItem;
        if (item == null || (item.CurrentAddress == null && !(item is Weapon) && !OnGearRack(item))) // an item on the gear rack has no place in an inventory of the client
        {
            _inspectId = null; // gone
            _inspectItem = null;
            return;
        }

        var key = "inspect:" + item.Id;
        var panel = MessagesPanel.Node(_canvas.transform, "inspect " + item.ShortName.Localized());
        panel.anchorMin = panel.anchorMax = new Vector2(0f, 1f);
        panel.pivot = new Vector2(0f, 1f);
        panel.sizeDelta = new Vector2(780f, 860f);
        panel.anchoredPosition = BoxAt.TryGetValue(key, out var at) ? at : new Vector2(560f, -110f);
        panel.gameObject.AddComponent<Image>().color = new Color32(20, 20, 18, 252);
        var layer = panel.gameObject.AddComponent<Canvas>();
        layer.overrideSorting = true;
        layer.sortingOrder = (_canvas.GetComponent<Canvas>()?.sortingOrder ?? 0) + 20; // above the window, its boxes (+5) and the hideout menu with its panels (75)
        panel.gameObject.AddComponent<GraphicRaycaster>();
        panel.SetAsLastSibling();
        _inspectPanel = panel;
        MessagesPanel.Vertical(panel, 0f, new RectOffset(0, 0, 0, 10));

        var header = MessagesPanel.Node(panel, "header");
        header.gameObject.AddComponent<Image>().color = new Color32(40, 38, 32, 255);
        var headerSize = header.gameObject.AddComponent<LayoutElement>();
        headerSize.minHeight = headerSize.preferredHeight = 44f;
        MessagesPanel.Horizontal(header, 8f);
        header.GetComponent<HorizontalLayoutGroup>().padding = new RectOffset(12, 6, 4, 4);
        var drag = header.gameObject.AddComponent<VStashPanelDrag>();
        drag.Panel = panel;
        drag.Id = key;
        var title = MessagesPanel.Text(header, item.Name.Localized().ToUpperInvariant(), 20f, MessagesPanel.Gold, true);
        title.enableWordWrapping = false;
        title.overflowMode = TextOverflowModes.Ellipsis;
        MessagesPanel.Flexible(title.gameObject, 1f, 0f);
        if (BuilderFits(item))
        {
            MessagesPanel.Button(header, _inspectValues ? "BUILDER" : "VALUES", () => { _inspectValues = !_inspectValues; RedrawInspect(); }, true, 120f, false);
        }

        if (InspectTrail.Count > 0)
        {
            MessagesPanel.Button(header, "BACK", InspectBack, true, 100f, false);
        }

        MessagesPanel.Button(header, "X", CloseInspect, true, 50f, false);

        var content = MessagesPanel.Scroll(panel);
        content.GetComponent<VerticalLayoutGroup>().padding = new RectOffset(16, 16, 12, 8);

        if (BuilderFits(item) && !_inspectValues)
        {
            BuilderMobile(content, (CompoundItem)item); // a weapon, a helmet, an armour, a rig with plates: the small builder (VALUES in the header shows the list below)
        }
        else
        {
            InspectValues(content, item);
        }

        // the window is no bigger than what is in it (up to the height of the screen)
        try
        {
            Canvas.ForceUpdateCanvases();
            LayoutRebuilder.ForceRebuildLayoutImmediate(content);
            var wanted = 44f + content.rect.height + 12f + 22f;
            var screenHeight = ((RectTransform)_canvas.transform).rect.height;
            panel.sizeDelta = new Vector2(780f, Mathf.Clamp(wanted, 160f, Math.Min(860f, screenHeight - 20f)));
            var shifted = panel.anchoredPosition;
            shifted.y = Mathf.Clamp(shifted.y, -(screenHeight - panel.sizeDelta.y), 0f);
            panel.anchoredPosition = shifted;
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: sizing the inspect window: " + e.Message);
        }
    }

    /// <summary>The values of the item and its parts (the list of the inspect window).</summary>
    private static void InspectValues(RectTransform content, Item item)
    {
        if (ContentInfoOn)
        {
            InspectHead(content, item); // the picture, the weight and the description of the item (what the old 3D window showed)
        }

        // the values of the item
        var lines = 0;
        foreach (var attribute in item.Attributes ?? new Il2CppSystem.Collections.Generic.List<ItemAttribute>())
        {
            try
            {
                var name = attribute.DisplayName;
                var value = attribute.StringValue?.Invoke();
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                var row = MessagesPanel.Node(content, "value");
                MessagesPanel.Horizontal(row, 12f);
                var label = MessagesPanel.Text(row, name, 18f, MessagesPanel.Dim, false);
                MessagesPanel.Flexible(label.gameObject, 1f, 0f);
                MessagesPanel.Text(row, value, 18f, MessagesPanel.Ink, true);
                lines++;
            }
            catch (Exception)
            {
                // an attribute that cannot be read is left out
            }
        }

        if (lines == 0)
        {
            MessagesPanel.Text(content, "No values.", 18f, MessagesPanel.Dim, false);
        }

        if (item is CompoundItem root && root.Slots != null && root.Slots.Length > 0)
        {
            var heading = MessagesPanel.Text(content, "PARTS", 22f, MessagesPanel.Gold, true);
            heading.margin = new Vector4(0f, 14f, 0f, 2f);
            InspectRows(content, item, root, 0);
        }
    }

    private static BepInEx.Configuration.ConfigEntry<bool> _contentInfo;

    /// <summary>The setting "Inspect Content Info" (mod settings, default on): the picture, weight and description of the item are shown at the top of the inspect window.</summary>
    private static bool ContentInfoOn
    {
        get
        {
            _contentInfo ??= Plugin.Instance.Config.Bind("Stash Window", "Inspect Content Info", true, "The inspect window of the PRO window shows the picture, size, weight and the description of the item (what the old 3D window showed). Off: only the values and the parts.");
            return _contentInfo.Value;
        }
    }

    private static void InspectHead(RectTransform content, Item item)
    {
        try
        {
            var row = MessagesPanel.Node(content, "head");
            var rowSize = row.gameObject.AddComponent<LayoutElement>();
            rowSize.minHeight = rowSize.preferredHeight = 170f;
            var layout = MessagesPanel.Horizontal(row, 18f);
            layout.childAlignment = TextAnchor.UpperLeft;

            var picture = MessagesPanel.Node(row, "picture");
            var pictureSize = picture.gameObject.AddComponent<LayoutElement>();
            pictureSize.minWidth = pictureSize.preferredWidth = 250f;
            pictureSize.minHeight = pictureSize.preferredHeight = 160f;
            picture.gameObject.AddComponent<Image>().color = new Color32(60, 58, 50, 255);
            ItemTile.PictureIn(picture, item, 6f);
            ItemTile.WishFrame(picture, item); // the blue frame of the wishlist, as everywhere

            var texts = MessagesPanel.Node(row, "texts");
            MessagesPanel.Vertical(texts, 6f, new RectOffset(0, 0, 0, 0));
            MessagesPanel.Flexible(texts.gameObject, 1f, 1f);
            var weight = 0f;
            try
            {
                weight = item.TotalWeight;
            }
            catch (Exception)
            {
                // no weight to show
            }

            var size = item.CalculateCellSize();
            MessagesPanel.Text(texts, item.ShortName.Localized() + "   " + size.X + " x " + size.Y + (weight > 0f ? "   " + weight.ToString("0.###") + " kg" : ""), 18f, MessagesPanel.Gold, true);
            var description = (item.TemplateId.ToString() + " Description").Localized();
            if (!string.IsNullOrWhiteSpace(description) && description != item.TemplateId.ToString() + " Description")
            {
                var text = MessagesPanel.Text(texts, description, 17f, MessagesPanel.Ink, false);
                text.enableWordWrapping = true;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the head of the inspect window: " + e.Message);
        }
    }

    /// <summary>The weight under the name (author 2026-12-13): everything with what is in it; a stack the whole stack and in brackets one of it.</summary>
    private static string WeightLine(Item item)
    {
        if (item == null)
        {
            return "";
        }

        try
        {
            var total = item.TotalWeight;
            if (total <= 0f)
            {
                return "";
            }

            var count = item.StackObjectsCount;
            var full = FullOnes(item); // a stack of uses weighs as many full ones as it holds (author 2026-12-13)
            var text = total.ToString("0.###") + " kg" + (count > 1 ? "  (" + (total / count).ToString("0.###") + " kg each)" : full > 1 ? "  (" + full + " x " + (total / full).ToString("0.###") + " kg)" : "");
            return "\n<size=16><color=#B5B3A8>" + text + "</color></size>";
        }
        catch (Exception)
        {
            return "";
        }
    }

    // ---- the name of the item under the mouse

    internal static Item TipItem;
    internal static string TipExtra;
    internal static string TipTitle; // a label without an item (a filter symbol)

    private static RectTransform _tip;
    private static TextMeshProUGUI _tipText;

    /// <summary>Every frame: a small label with the name of the item under the mouse follows the pointer (not while dragging or with a menu open).</summary>
    /// <summary>What a stimulator, a medical item or food does: the health effects (+5 hydration), what it treats (heavy bleeding), the use time and for stimulators the buffs the game lists.</summary>
    private static List<string> EffectLines(Item item)
    {
        var lines = new List<string>();
        try
        {
            string Pretty(string key)
            {
                var spaced = System.Text.RegularExpressions.Regex.Replace(key, "(?<=[a-z])(?=[A-Z])", " ").ToLowerInvariant();
                return spaced.Length > 0 ? char.ToUpperInvariant(spaced[0]) + spaced.Substring(1) : spaced;
            }

            var effects = item.Comp<HealthEffectsComponent>();
            if (effects != null)
            {
                foreach (var pair in effects.HealthEffects ?? new Il2CppSystem.Collections.Generic.Dictionary<EHealthFactorType, JsonType.HealthEffectSpecification>())
                {
                    var value = pair.Value.Value;
                    if (Math.Abs(value) > 0.001f)
                    {
                        lines.Add((value > 0f ? "+" : "") + Math.Round(value, 1) + " " + Pretty(pair.Key.ToString()) + (pair.Value.Duration > 1f ? "  over " + Math.Round(pair.Value.Duration) + " s" : ""));
                    }
                }

                foreach (var pair in effects.DamageEffects ?? new Il2CppSystem.Collections.Generic.Dictionary<EDamageEffectType, JsonType.DamageEffectSpecification>())
                {
                    lines.Add((item is Meds ? "Treats " : "") + Pretty(pair.Key.ToString()).ToLowerInvariant() + (pair.Value.Cost > 0 ? "  (costs " + pair.Value.Cost + ")" : ""));
                }

                if (effects.UseTime > 0f)
                {
                    lines.Add("Use time " + effects.UseTimeString + " s");
                }
            }

            var kit = item.Comp<MedKitComponent>();
            if (kit != null && kit.MaxHpResource > 0)
            {
                lines.Add("Uses " + Math.Round(kit.HpResource) + " / " + kit.MaxHpResource);
            }

            if (item.Template.ParentId.ToString() == "5448f3a64bdc2d60728b456a") // stimulators: the buffs are attributes of the item
            {
                foreach (var attribute in item.Attributes ?? new Il2CppSystem.Collections.Generic.List<ItemAttribute>())
                {
                    var name = attribute.DisplayName;
                    var value = attribute.StringValue?.Invoke();
                    if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(value) && !name.StartsWith("Weight", StringComparison.OrdinalIgnoreCase))
                    {
                        lines.Add(name + ": " + value);
                    }
                }
            }
        }
        catch (Exception)
        {
            // no effects to show
        }

        return lines;
    }

    private static void TipTick()
    {
        // an offer of a trader is not among the drawn items: its tile tells the label what to show (TipItem and TipExtra)
        Item item = null;
        var shown = TipItem != null || TipTitle != null || (HoverId != null && Items.TryGetValue(HoverId, out item));
        if (TipItem != null)
        {
            item = TipItem;
        }

        if (_canvas == null || !shown || Dragging || (_menu != null && _menu.name != "case list") || (item == null && TipTitle == null))
        {
            if (_tip != null)
            {
                _tip.gameObject.SetActive(false);
            }

            return;
        }

        if (_tip == null)
        {
            _tip = MessagesPanel.Node(_canvas.transform, "name tip");
            _tip.anchorMin = _tip.anchorMax = Vector2.zero;
            _tip.pivot = new Vector2(0f, 1f);
            var back = _tip.gameObject.AddComponent<Image>();
            back.color = new Color32(10, 10, 9, 235);
            back.raycastTarget = false;
            var layer = _tip.gameObject.AddComponent<Canvas>();
            layer.overrideSorting = true;
            layer.sortingOrder = (_canvas.GetComponent<Canvas>()?.sortingOrder ?? 0) + 40; // above everything of the window, also the case lists and menus (+30)
            var textNode = MessagesPanel.Node(_tip, "text");
            MessagesPanel.Stretch(textNode);
            _tipText = textNode.gameObject.AddComponent<TextMeshProUGUI>();
            _tipText.fontSize = 18f;
            _tipText.color = MessagesPanel.Ink;
            _tipText.alignment = TextAlignmentOptions.MidlineLeft;
            _tipText.margin = new Vector4(10f, 4f, 10f, 4f);
            _tipText.enableWordWrapping = false;
            _tipText.richText = true;
            _tipText.raycastTarget = false;
        }

        var effects = item != null ? EffectLines(item) : new List<string>();
        if (item != null && ItemManipulator.CanFold(item, out var foldable))
        {
            effects.Insert(0, "Foldable, now " + (foldable.Folded ? "folded" : "unfolded")); // the FA mark top left of the tile (author 2026-12-11)
        }
        var extra = TipItem != null || TipTitle != null ? TipExtra : null;
        var fits = FitsText(item);
        var protects = item != null ? ArmorOf(item) : null;
        if (protects != null)
        {
            var condition = "Armor class " + protects.Value.Class + (protects.Value.Condition.Length > 0 ? "\n" + protects.Value.Condition : "");
            extra = string.IsNullOrEmpty(extra) ? condition : condition + "\n" + extra;
        }

        var door = item != null ? KeyDoors.Describe(item) ?? KeyDoors.TagInfo(item) : null;
        if (!string.IsNullOrEmpty(door))
        {
            extra = string.IsNullOrEmpty(extra) ? door : door + "\n" + extra;
        }

        // the one hover of every window (stash, racks, lists, offers, messages, TOOLS): wishlist and quest are told the same everywhere (author 2026-12-12)
        var wishWhy = "";
        if (item != null && IsWished(item))
        {
            if (WishReasons.Stale)
            {
                WishlistSync.ReadReasons();
            }

            wishWhy = "On your wishlist\n" + WishReasons.For(item.TemplateId.ToString()); // the blue frame is explained: why, how many, for what
        }

        if (item != null && QuestWants(item) && !wishWhy.Contains("Quest "))
        {
            var tpl = item.TemplateId.ToString();
            var quest = "Wanted by a quest: " + QuestStock.Line(tpl) + (QuestStock.Has(tpl) ? ", enough" : "");
            wishWhy = wishWhy.Length > 0 ? quest + "\n" + wishWhy : quest;
        }

        if (item != null && DontTouch(item))
        {
            var keep = DontTouchMarked(item) ? "Don't touch: SORT, crafts, fuel and builds leave it alone (T)" : "In a don't touch container: not used";
            wishWhy = wishWhy.Length > 0 ? keep + "\n" + wishWhy : keep;
        }

        if (wishWhy.Length > 0)
        {
            extra = string.IsNullOrEmpty(extra) ? wishWhy : wishWhy + "\n" + extra;
        }

        if (!string.IsNullOrEmpty(fits))
        {
            extra = string.IsNullOrEmpty(extra) ? fits : fits + "\n" + extra;
        }
        _tipText.text = (item != null ? item.Name.Localized() : TipTitle) + WeightLine(item) + (effects.Count > 0 ? "\n<size=16><color=#B9D9A0>" + string.Join("\n", effects) + "</color></size>" : "") + (string.IsNullOrEmpty(extra) ? "" : "\n<size=16><color=#E6C86E>" + extra + "</color></size>");
        var size = _tipText.GetPreferredValues(_tipText.text) + new Vector2(24f, 10f);
        _tip.sizeDelta = size;
        var root = (RectTransform)_canvas.transform;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, Input.mousePosition, null, out var local);
        var at = local + root.rect.size * 0.5f + new Vector2(18f, -22f);
        at.x = Mathf.Clamp(at.x, 0f, Math.Max(0f, root.rect.width - size.x));
        at.y = Mathf.Clamp(at.y, size.y, root.rect.height);
        _tip.anchoredPosition = at;
        _tip.gameObject.SetActive(true);
        _tip.SetAsLastSibling();
    }

    private static void InspectRows(RectTransform list, Item weapon, CompoundItem holder, int depth)
    {
        foreach (var slot in holder.Slots)
        {
            if (holder is Weapon armed && armed.Chambers != null && armed.Chambers.Contains(slot))
            {
                continue; // the chambers are for ammunition: the weapon menu has UNLOAD CHAMBER
            }

            var part = slot.ContainedItem;
            var key = holder.Id + "/" + slot.ID;
            var row = MessagesPanel.Node(list, "slot");
            var rowSize = row.gameObject.AddComponent<LayoutElement>();
            rowSize.minHeight = rowSize.preferredHeight = 46f;
            var layout = MessagesPanel.Horizontal(row, 10f);
            layout.padding = new RectOffset(22 * depth, 0, 2, 2);
            layout.childAlignment = TextAnchor.MiddleLeft;

            var icon = MessagesPanel.Node(row, "icon");
            var iconSize = icon.gameObject.AddComponent<LayoutElement>();
            iconSize.minWidth = iconSize.preferredWidth = 42f;
            iconSize.minHeight = iconSize.preferredHeight = 42f;
            if (part != null)
            {
                ItemTile.WishFrame(icon, part);
                ItemTile.Picture(icon, part);
            }
            else
            {
                icon.gameObject.AddComponent<Image>().color = new Color32(231, 229, 212, 14);
            }

            var words = MessagesPanel.Text(row, slot.Name.Localized() + (part != null ? "  –  " + part.ShortName.Localized() : "  –  empty"), 18f, part != null ? MessagesPanel.Ink : MessagesPanel.Dim, part != null);
            words.enableWordWrapping = false;
            words.overflowMode = TextOverflowModes.Ellipsis;
            MessagesPanel.Flexible(words.gameObject, 1f, 0f);

            if (part != null)
            {
                var taken = part;
                if (part is CompoundItem inner && inner.Slots != null && inner.Slots.Length > 0)
                {
                    MessagesPanel.Button(row, "INSPECT", () => InspectOwn(taken, true), true, 120f, false);
                }

                var openChange = _pickKey == key;
                MessagesPanel.Button(row, openChange ? "CLOSE LIST" : "CHANGE", () =>
                {
                    _pickKey = openChange ? null : key;
                    RedrawBuilderView();
                }, true, 130f, openChange);
                MessagesPanel.Button(row, "TAKE OFF", async () => await TakeOff(weapon, taken), true, 130f, false);
                if (openChange)
                {
                    InspectPicker(list, slot, depth + 1, taken);
                }

                if (part is CompoundItem inner2 && inner2.Slots != null && inner2.Slots.Length > 0)
                {
                    InspectRows(list, weapon, inner2, depth + 1);
                }
            }
            else
            {
                var open = _pickKey == key;
                MessagesPanel.Button(row, open ? "CLOSE LIST" : "PUT ON", () =>
                {
                    _pickKey = open ? null : key;
                    RedrawBuilderView();
                }, true, 130f, open);
                if (open)
                {
                    InspectPicker(list, slot, depth + 1);
                }
            }
        }
    }

    /// <summary>The parts of the stash and of the carried gear that fit into the empty slot.</summary>
    private static void InspectPicker(RectTransform list, Slot slot, int depth, Item replace = null)
    {
        var fitting = new List<Item>();
        var pool = 0;
        string refusal = null;
        try
        {
            var address = slot.CreateItemAddress();
            foreach (var candidate in InspectPool().ToList()) // a copy: the game's simulation touches the grids while we look
            {
                pool++;
                if (fitting.Count >= 14)
                {
                    break;
                }

                if (candidate is Ammo || candidate is Weapon || Il2.Same(candidate, slot.ParentItem) || Il2.Same(candidate, replace))
                {
                    continue;
                }

                var controller = ControllerFor(candidate, address);
                bool ok;
                if (replace == null || candidate.CurrentAddress == null)
                {
                    var trial = ItemManipulator.Move(candidate, address, controller, true);
                    ok = trial.Succeeded;
                    if (!ok)
                    {
                        refusal = trial.Error?.ToString();
                    }
                }
                else
                {
                    var trial = ItemManipulator.Swap(candidate, address, replace, candidate.CurrentAddress, controller, true);
                    ok = trial.Succeeded;
                    if (!ok)
                    {
                        refusal = trial.Error?.ToString();
                    }
                }

                if (ok)
                {
                    fitting.Add(candidate);
                }
            }

            Plugin.Log("Virtual stash: parts for " + slot.Name + " of " + slot.ParentItem.ShortName.Localized() + ": " + pool + " item(s) looked at, " + fitting.Count + " fit; last refusal: " + (refusal ?? "none") + ".");
        }
        catch (Exception e)
        {
            Plugin.LogError("Virtual stash: the list of fitting parts failed: " + e.Message);
        }

        if (fitting.Count == 0)
        {
            var none = MessagesPanel.Text(list, "Nothing that fits in your stash or gear.", 17f, MessagesPanel.Dim, false);
            none.margin = new Vector4(22f * depth, 0f, 0f, 4f);
            return;
        }

        foreach (var candidate in fitting)
        {
            var chosen = candidate;
            var row = MessagesPanel.Node(list, "candidate");
            var rowSize = row.gameObject.AddComponent<LayoutElement>();
            rowSize.minHeight = rowSize.preferredHeight = 44f;
            var layout = MessagesPanel.Horizontal(row, 10f);
            layout.padding = new RectOffset(22 * depth, 0, 1, 1);
            layout.childAlignment = TextAnchor.MiddleLeft;
            var icon = MessagesPanel.Node(row, "icon");
            var iconSize = icon.gameObject.AddComponent<LayoutElement>();
            iconSize.minWidth = iconSize.preferredWidth = 40f;
            iconSize.minHeight = iconSize.preferredHeight = 40f;
            ItemTile.Picture(icon, chosen);
            ItemTile.WishFrame(icon, chosen); // a part on the wishlist is marked in the list of what fits
            var words = MessagesPanel.Text(row, chosen.Name.Localized(), 17f, MessagesPanel.Ink, false);
            words.enableWordWrapping = false;
            words.overflowMode = TextOverflowModes.Ellipsis;
            MessagesPanel.Flexible(words.gameObject, 1f, 0f);
            MessagesPanel.Button(row, "ATTACH", async () =>
            {
                _pickKey = null;
                var to = slot.CreateItemAddress();
                if (replace != null && chosen.CurrentAddress != null)
                {
                    await RunSwap("change " + replace.ShortName.Localized() + " for " + chosen.ShortName.Localized(), chosen, to, replace, chosen.CurrentAddress, ControllerFor(chosen, to));
                    return;
                }

                await RunMove("attach " + chosen.ShortName.Localized() + " to " + slot.ParentItem.ShortName.Localized(), chosen, to, ControllerFor(chosen, to));
            }, true, 130f, false);
        }
    }

    /// <summary>What can be put on: the root items of the stash and of the carried containers (rig, backpack, pockets, secure container).</summary>
    private static IEnumerable<Item> InspectPool()
    {
        if (_stash != null)
        {
            foreach (var item in _stash.Grid.Items.ToList())
            {
                yield return item;
            }
        }

        else if (_loot != null)
        {
            foreach (var item in OtherGrids().SelectMany(g => g.Items.ToList())) // the parts that lie in the searched body or container
            {
                yield return item;
            }
        }

        var gear = StashScreen.CurrentProfile?.Inventory?.Equipment;
        if (gear == null)
        {
            yield break;
        }

        foreach (var which in MagazineOrder)
        {
            if (gear.GetSlot(which)?.ContainedItem is CompoundItem bag && bag.Grids != null)
            {
                foreach (var grid in bag.Grids)
                {
                    foreach (var item in grid.Items.ToList())
                    {
                        yield return item;
                    }
                }
            }
        }
    }

    /// <summary>A part comes off with everything on it and lies on the side of the weapon (next to it, in the gear / body / stash it belongs to).</summary>
    private static async Task<bool> TakeOff(Item weapon, Item part)
    {
        var gear = StashScreen.CurrentProfile?.Inventory?.Equipment;
        var real = gear?.GetAllItems().FirstOrDefault(i => i.Id == part.Id);
        if (real != null)
        {
            part = real;
            weapon = gear.GetAllItems().FirstOrDefault(i => i.Id == weapon.Id) ?? weapon;
        }

        if (!ModdingHere() && !GameAllowsInRaid(part))
        {
            NotificationGate.Warn("Only the parts the game allows in a raid (scopes, lights, ...) can be taken off here. For all parts go to the hideout or a trader, or carry the Leatherman Multitool and the #FireKlean gun lube.");
            return false;
        }

        // a worn weapon stays usable: a vital part, the grip and the stock are not taken off (they can be swapped for another part)
        if (weapon is Weapon worn && worn.CurrentAddress is SlotItemAddress wornAt && wornAt.Container?.ParentItem is InventoryEquipment
            && part.CurrentAddress is SlotItemAddress partAt && NoFireInInventoryPatch.IsVitalSlot(partAt.Container as Slot))
        {
            NotificationGate.Warn("The " + part.ShortName.Localized() + " is needed: swap it for another one instead.");
            return false;
        }

        await SpinNow(weapon.Id);
        return await UnloadStacks(weapon, new List<Item> { part });
    }
}
