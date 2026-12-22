using System.Collections.Generic;
using System.Linq;
using EFT;
using Comfort.Common;
using EFT.InventoryLogic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

using Grid = EFT.InventoryLogic.Grid;

namespace Professional;

/// <summary>Smaller parts of the window (author 2026-12-05): the cases inside the searched grids, the number to split off and the marker button over the loot.</summary>
public static partial class VStash
{
    private static string _wishedCarried;
    private static string _questCarried;

    /// <summary>Finding aid (author 2026-12-05: the stims of a Therapist quest counted only after the raid): which carried items a quest asks for carry the found-in-raid mark, and what the game's counters say.</summary>
    private static void QuestCarried(InventoryEquipment equipment)
    {
        try
        {
            var wanted = equipment.GetAllItems().Where(QuestWants).ToList();
            var player = GamePlayerOwner.MyPlayer;
            var now = string.Join(", ", wanted.Select(i => i.ShortName.Localized() + " found-in-raid=" + i.SpawnedInSession));
            if (now == _questCarried || wanted.Count == 0 || player?.QuestController == null)
            {
                return;
            }

            _questCarried = now;
            var counts = new System.Collections.Generic.List<string>();
            foreach (var quest in player.QuestController.Quests.Where(q => q.QuestStatus == EFT.Quests.EQuestStatus.Started))
            {
                foreach (var condition in quest.GetConditions<EFT.Quests.ConditionFindItem>(EFT.Quests.EQuestStatus.AvailableForFinish))
                {
                    if (wanted.Any(i => condition.target.Contains(i.TemplateId.ToString())))
                    {
                        counts.Add(quest.Template?.Name + " " + (quest.ProgressCheckers.TryGetValue(condition, out var checker) ? checker.CurrentValue : -1) + "/" + condition.value);
                    }
                }
            }

            Plugin.Log("TEST quest find: carried " + now + "; counters: " + (counts.Count == 0 ? "no find objective for them" : string.Join(", ", counts)));
        }
        catch (System.Exception e)
        {
            Plugin.Trace("Quest find check: " + e.Message);
        }
    }

    /// <summary>After the gear went to the server: when the number of wished items in it changed (one came in or left), the wishlist is worked out anew.</summary>
    private static void WishCameIn(InventoryEquipment equipment)
    {
        Wished.Clear();
        QuestCarried(equipment);
        var now = string.Join(";", equipment.GetAllItems().Where(IsWished).GroupBy(i => i.TemplateId.ToString()).OrderBy(g => g.Key, System.StringComparer.Ordinal)
            .Select(g => g.Key + ":" + g.Sum(i => i.StackObjectsCount)));
        if (_wishedCarried != null && now != _wishedCarried)
        {
            Plugin.Log("TEST wishlist live: the wished items in the gear changed, the wishlist is worked out anew.");
            WishlistCompat.Request();
        }

        _wishedCarried = now;
    }

    private static GameWorld _openedIn;

    /// <summary>
    /// The window with the stash was still open when another world came (a raid started from the main menu while it was open, author 2026-12-05: the Tab key then gave the inventory of the game): it is closed properly,
    /// which sends the stash and frees it. Otherwise the stash stays "in use" and the window never takes the inventory key again.
    /// </summary>
    private static void LeftOpen()
    {
        // the start screen came up over the open window (switched on in its mod settings, author 2026-12-05): it covers everything and the window could not be closed any more
        if (_canvas != null && !_busy && !Plugin.IsInRaid() && StartScreen.Visible && !StartScreen.GameSettingsOpen())
        {
            Plugin.Log("TEST virtual stash: the start screen is shown, the window behind it is closed.");
            Close();
            return;
        }

        if (_stash == null || _busy || Il2.Same(Singleton<GameWorld>.Instance, _openedIn))
        {
            return;
        }

        _openedIn = Singleton<GameWorld>.Instance;
        Plugin.Log("TEST virtual stash: still open with the stash while the world changed, closed now.");
        if (_canvas != null)
        {
            Close();
            return;
        }

        var left = _stash; // the window itself is gone already: the stash is still sent and freed
        _stash = null;
        _ = StashScreen.CloseParts(left);
    }

    /// <summary>The wishlist changed behind the window: the frames are read anew.</summary>
    internal static void WishesChanged()
    {
        Wished.Clear();
        if (Alive)
        {
            MarksFollow(_ => true); // only the marks, in place
        }
    }

    /// <summary>The grids and the grids of every case that lies in them (a car battery in a junk box in the backpack takes the next one).</summary>
    private static List<Grid> Deep(List<Grid> grids)
    {
        var all = new List<Grid>(grids);
        for (var i = 0; i < all.Count && all.Count < 200; i++)
        {
            foreach (var box in all[i].Items.OfType<CompoundItem>().Where(c => !(c is Weapon) && c.Grids != null))
            {
                all.AddRange(box.Grids.Where(g => !all.Contains(g)));
            }
        }

        return all;
    }

    /// <summary>The window is drawn anew first (the dragged picture goes back): drawing closes menus, so the popup is opened after it.</summary>
    private static async void AskSplit(Item item, ItemAddress to)
    {
        var at = Input.mousePosition;
        SpringBack();
        await System.Threading.Tasks.Task.Delay(150);
        OpenSplitAmount(item, to, at);
    }

    /// <summary>Shift + drag: a small popup takes the number that is laid down at the target.</summary>
    private static void OpenSplitAmount(Item item, ItemAddress to, Vector3 at)
    {
        CloseMenu();
        if (_canvas == null)
        {
            return;
        }

        var menu = MessagesPanel.Node(_canvas.transform, "menu");
        _menu = menu;
        OnTop(menu);
        menu.anchorMin = menu.anchorMax = Vector2.zero;
        menu.pivot = new Vector2(0f, 1f);
        var root = (RectTransform)_canvas.transform;
        RectTransformUtility.ScreenPointToLocalPointInRectangle(root, at, null, out var local);
        menu.anchoredPosition = local + root.rect.size * 0.5f;
        menu.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 250);
        MessagesPanel.Vertical(menu, 6f, new RectOffset(10, 10, 10, 10));
        menu.gameObject.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
        menu.sizeDelta = new Vector2(250f, 0f);
        // a stack of uses (a Grizzly 3 x 1800 is one item, author 2026-12-12: "Shift + drag to split did not work") splits off full ones
        // an item of uses that is no stack (a fuel tank, a medkit) is never split by the game (author 2026-12-13: Shift + drag of a merged fuel tank made an empty new tank and took nothing off): only full ones come off it
        var usesItem = !Stacks(item) && UsesOf(item, out _, out _);
        var full = usesItem || item.StackObjectsCount <= 1 ? FullOnes(item) : 0;
        var of = full > 1 ? full : usesItem ? 1 : item.StackObjectsCount;
        MessagesPanel.Text(menu, "SPLIT OFF  (of " + of + ")", 18f, MessagesPanel.Gold, true);

        var holder = MessagesPanel.Node(menu, "number");
        var size = holder.gameObject.AddComponent<LayoutElement>();
        size.minHeight = size.preferredHeight = 40f;
        var back = holder.gameObject.AddComponent<Image>();
        back.color = new Color32(40, 38, 32, 255);
        var viewport = MessagesPanel.Node(holder, "viewport");
        MessagesPanel.Stretch(viewport);
        viewport.offsetMin = new Vector2(10f, 4f);
        viewport.offsetMax = new Vector2(-10f, -4f);
        viewport.gameObject.AddComponent<RectMask2D>();
        var text = MessagesPanel.Text(viewport, "", 20f, MessagesPanel.Ink, false);
        MessagesPanel.Stretch(text.rectTransform);
        var input = holder.gameObject.AddComponent<TMP_InputField>();
        input.textViewport = viewport;
        input.textComponent = text;
        input.targetGraphic = back;
        input.contentType = TMP_InputField.ContentType.IntegerNumber;
        input.text = Mathf.Max(1, of / 2).ToString();

        async void Go()
        {
            if (!int.TryParse(input.text, out var count) || count < 1)
            {
                return;
            }

            CloseMenu();
            var controller = ControllerFor(item, to);
            if (full > 1 && count < full)
            {
                await TakeUses(item, count, to);
                return;
            }

            if (count >= of || usesItem)
            {
                await RunMove("move " + item.ShortName.Localized(), item, to, controller);
                return;
            }

            await Run("split " + item.ShortName.Localized(), s => ItemManipulator.SplitExact(item, count, to, controller, controller, s), controller);
        }

        input.onSubmit.AddListener(_ => Go());
        MessagesPanel.Button(menu, "SPLIT", Go, true, 230f, false);
        MessagesPanel.Button(menu, "CANCEL", CloseMenu, true, 230f, false);
        PlaceMenu(menu, item.Id); // at the tile of the stack that is split (author 2026-12-12)
        input.ActivateInputField();
    }

    /// <summary>Over what is searched: MARK LOOT; without a loot spot: MARK POI (the marker of the map where the player stands).</summary>
    private static void MarkerButton(RectTransform column)
    {
        var player = GamePlayerOwner.MyPlayer;
        if (player == null || !Plugin.IsInRaid())
        {
            return;
        }

        var loot = _mode == Mode.Loot && _loot != null;
        ProMarkers.LootScreen = loot;
        if (loot)
        {
            // only containers and bodies carry a Loot marker
            ProMarkers.LootTarget = LootMarkers.TargetOf(_loot, out ProMarkers.LootTargetAt);
            if (ProMarkers.LootTarget == null)
            {
                return;
            }
        }

        var there = (loot ? ProMarkers.OfTarget(ProMarkers.LootTarget) : ProMarkers.Near(player.Position, false)) != null;
        Plugin.Log("TEST marker button: " + (loot ? "MARK LOOT" : "MARK POI") + " shown (" + _mode + ").");
        var row = MessagesPanel.Node(column, "marker row");
        MessagesPanel.Horizontal(row, 0f);
        if (!loot)
        {
            // nothing is opened: in the middle of the empty column, a bit below its centre (author's arrow in the screenshot of 2026-12-05)
            row.gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
            row.anchorMin = row.anchorMax = new Vector2(0.5f, 0.37f);
            row.pivot = new Vector2(0.5f, 0.5f);
            row.anchoredPosition = Vector2.zero;
            row.sizeDelta = new Vector2(260f, 42f);
        }
        TMPro.TextMeshProUGUI label = null;
        MessagesPanel.Button(row, loot ? (there ? "REMOVE LOOT MARKER" : "MARK LOOT") : (there ? "REMOVE POI" : "MARK POI"), () =>
        {
            ProMarkers.LootScreen = loot;
            ProMarkers.Toggle();
            there = !there;
            if (label != null)
            {
                label.text = loot ? (there ? "REMOVE LOOT MARKER" : "MARK LOOT") : (there ? "REMOVE POI" : "MARK POI"); // only the words of the button change
            }
            else
            {
                Redraw();
            }
        }, true, 260f, false);
        label = row.childCount > 0 ? row.GetChild(row.childCount - 1).GetComponentInChildren<TMPro.TextMeshProUGUI>() : null;
    }
}
