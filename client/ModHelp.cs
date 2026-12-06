using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The handbook of the mod (author 2026-11-29): a "?" next to the title of a menu opens a short explanation of it, and the entry "Mod handbook" of the menu Anywhere lists all of them. The texts are
/// short lines, one topic for each window (by its title); a window without a text has no "?". Escape or the button closes the help.
/// </summary>
internal static class ModHelp
{
    private static readonly Dictionary<string, string[]> Topics = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
    {
        ["BLACK BOARD"] = new[]
        {
            "The jobs of the traders you know: each offers two jobs, one more for every level of the Intelligence Center. You can carry 15 jobs at once.",
            "Kill job: TAKE it, kills in your raids count, the pay comes as a message with the money.",
            "Barter job: bring the item. HAND IN works with the item in your inventory while you stand at a trader (door or zone), or from the rented stash of a trader while its screen is open. PACK (only at the hideout) takes it out of the stash into your inventory.",
            "Boss job (trader at loyalty level 4): kill the boss on his map, paid in roubles, dollars or euros. With the Intelligence Center on its top level you choose the map.",
            "A finished job is paid at once; the place waits some hours of raid time before it offers new jobs (\"(realtime ...)\" says how long that is in real play).",
        },
        ["WEAPON BUILDER"] = new[]
        {
            "Left the weapons you can plan with, sorted by kind (assault rifles, SMGs, pistols ...): a click on a kind shows only those. NOT OWNED adds every weapon of the game to plan a build and wish for it.",
            "Under the picture are the slots of the weapon that can be changed now. The mouse over a slot marks its place on the picture, a click opens the parts that fit it.",
            "RIGHT CLICK on a slot takes its part off the plan (the slot is empty then, the real weapon is not touched until BUILD IT).",
            "A part you select (click on a slot or on a part tile, gold frame) can go on the wishlist or come off it with the button WISH / UNWISH SELECTED at the bottom.",
            "3D turns the picture into the 3D view of the game: drag with the mouse to turn the weapon, wheel to zoom; the point of a slot marks its mount on the model.",
            "Under the slots: the values of the weapon with your plan against the real weapon (green is better, red is worse) and the limits of a quest when a plan was made for one.",
            "Below that the parts that fit the chosen slot as tiles: STASH and INVENTORY are what you own, NOT OWNED is the rest (put on the wishlist with WISH MISSING). Sort and search narrow them down; red tiles do not fit the plan (the reason shows when the mouse is over).",
            "BUILD IT builds the plan from your parts, RESET goes back to the real weapon, SAVE BUILD keeps the plan, BUILDS lists your saved builds, QUESTS shows the weapon quests in progress: PLAN IT makes the plan for the weapon you picked, PROPOSE A WEAPON AND PLAN IT picks one for you.",
            "Gunsmith quests: with the weapon of a proven build the plan is exactly that build. After a plan for a quest the text under the stats lists every part with have / need and where it lies (stash, a container, another weapon, a rented stash, the mail); what is missing is on the wishlist.",
            "FLIP turns the flat picture over. In a raid the rule of Modify holds: parts of a weapon can only be changed in a zone of the hideout or a trader.",
        },
        ["QUESTS BY MAP"] = new[]
        {
            "The quests you can accept and those in progress, sorted by the map they are played on. A quest shows under every map it asks for.",
            "It is only a list: quests are accepted at the trader.",
        },
        ["NEEDS OVERVIEW"] = new[]
        {
            "What your quests and the hideout still need: the items, how many you carry and how many lie in the stash.",
            "A line with '(any of N kinds)' accepts several variants together, for example USEC and BEAR dog tags.",
            "Quests show what you handed in already. An item that lies in the key ring or the map case has a TAKE OUT button.",
        },
        ["HIDEOUT NEEDS"] = new[]
        {
            "The material the next level of each station needs. What is missing can go on your wishlist (UPDATE WISHLIST in the mod settings).",
        },
        ["MISSING TOOLS"] = new[]
        {
            "Tools that crafts or quests need and that you do not have yet.",
        },
        ["STOCK TO KEEP"] = new[]
        {
            "How many of an item you want in your stash. Add items with KEEP in the Handbook; change or remove them here. Only full ones count, variants do not count together.",
            "While some are missing, the item, its ingredients or both go on the wishlist (the setting Auto Wishlist). Ingredients: one level of a recipe of a station you have built, tools once.",
        },
        ["KEYS BY MAP"] = new[]
        {
            "The keys of each map that are missing. Carried keys, the stash and the key ring count.",
            "Wanted are 2 copies of each key (keys wear out), with the setting Key Uses at 0 (no limit) 1. The auto wishlist follows the same rule; the key ring holds up to 3.",
        },
        ["HANDBOOK"] = new[]
        {
            "Every item of the game with picture and handbook price (also per cell of the stash), the places with their traders, ways and bosses, and the bosses with the maps they spawn on and their chance.",
            "WISHLIST puts an item on your wishlist: the loot markers show it red, also a container, a body or a dropped weapon that holds it (a part on a weapon too), and it is more likely in the loot of a map. The group WISHLISTED shows them, and the filter 'wishlisted' finds them too.",
            "The filter looks through names and prices; several terms are separated by commas.",
            "With the setting 'Handbook Shows Only Known' (immersion) you see only the items you have examined and the maps you have been on.",
        },
        ["CASES"] = new[]
        {
            "The map case keeps plan maps with your profile (one of each); the map mod finds them there. Filled and emptied from the hideout menu: maps come from the stash or from what you carry.",
        },
        ["KEY RING"] = new[]
        {
            "Keys kept with your profile (up to three of each) that open doors like keys you carry, sorted by map. A key that is used up leaves the ring. Filled and emptied from the hideout menu.",
        },
        ["STASH SEARCH"] = new[]
        {
            "The whole stash as a list. The filter takes several terms separated by commas, '@' terms for a kind of item (@weapons, @ammo, @medical), the caliber, the name you gave an item and the box it lies in.",
            "Items can be taken into your inventory from the list.",
        },
        ["HIDEOUT"] = new[]
        {
            "The overview of your stations as tiles: it shows whether a station is on, crafting, ready or can be upgraded. A click opens the menu of the station.",
            "The bottom left corner of a tile: fuel and filters inside and how long they last in real play time (a warning when empty); the times of crafts, the scav case, the circle of cultists, the next bitcoin and the next training are shown as real play time with 'real' behind them (the game time is longer by the factor of Raid Time Speed); or that something can be used or collected.",
            "A green arrow in the bottom right corner of a tile: something for its next level can be handed in now (TRANSFER ITEMS), from what you carry or the stash.",
            "Stations whose conditions are not met yet are not shown.",
        },
        ["STATIONS"] = new[]
        {
            "The stations that work with inserted items: generator (fuel, on and off), water collector and air filtering unit (filters) and bitcoin farm (graphics cards, collecting bitcoins).",
            "Fuel and filters last in real play time, whatever the Raid Time Speed is. The bitcoin farm and the water run on game time: \"(realtime ...)\" behind a time says how long it is in real play.",
        },
        ["CRAFTING"] = new[]
        {
            "Crafts of the stations. Ingredients come from what you carry first, the rest from the stash. The craft runs on raid time (the hideout runs while a raid runs and while you sleep): \"(realtime ...)\" behind a time says how long it is in real play. It is collected there; the times count down while the window is open.",
        },
        ["CRAFTS"] = new[]
        {
            "What is crafted now. A finished craft can be collected; the times count down while the window is open, with \"(realtime ...)\" for the real play time.",
        },
        ["STANDS"] = new[]
        {
            "The weapon racks and the place of fame. A full place has TAKE OUT; for an empty place the items it accepts from the stash or from your inventory are listed with PLACE. A place holds one piece.",
        },
        ["GYM"] = new[]
        {
            "Training without the mini game: one button for each skill, a training takes one hour. The clock of the raid moves on, energy and water drop, strength or endurance gain points (up to a cap) and the legs ache for a while. The wait for the next training runs in game hours, \"(realtime ...)\" says what that is in real play.",
        },
        ["REST"] = new[]
        {
            "Sleeping until a time of day or for a number of hours. The clock moves on, hunger and thirst grow, and the hideout (productions, generator, filters) runs for the hours slept. The bed of a trader is paid by the hour. \"(realtime ...)\" behind the hours says how long that is in real play.",
        },
        ["SCAV CASE"] = new[]
        {
            "Pick a recipe: the items are paid from what you carry first, the rest from the stash. The case runs on raid time (the countdown shows the real play time first, the game time behind it) and its content is collected into the stash.",
        },
        ["CIRCLE OF CULTISTS"] = new[]
        {
            "Lay items from the stash into the circle and start the sacrifice. The server decides the reward and its time; the finished reward is collected into the stash. The time counts down while the window is open, as real play time with the game time behind it.",
        },
        ["DELIVERY SERVICE"] = new[]
        {
            "Pick items you carry and pay (cells of the items times roubles per cell): the trader sends them to the hideout as a message with the items.",
        },
        ["FAST TRAVEL"] = new[]
        {
            "The maps you can reach from here with the number of transits, the price and the time. Click the ways one after another to the destination.",
        },
        ["WORLD MAP"] = new[]
        {
            "The map of the world: the maps as tiles with the ways (transits) between them. Exits are green, a way that leads to the hideout is one-way.",
            "The traders are blue dots at their doors with their names (all of them, or only the ones you met with the setting Only Met Traders). With the mouse wheel you zoom, a drag with the left or middle button moves the zoomed map.",
            "It only shows the network. To travel, use Fast travel. The button TRANSIT EDITOR (Debug Menu on, admin profile) edits the ways.",
        },
        ["TRANSIT NETWORK"] = new[]
        {
            "The debug view of the ways between the maps (the button TRANSIT EDITOR of the world map; it exists only with the setting Debug Menu on and an admin profile). BACK TO MAP returns to the normal map.",
            "The dots on the maps: WHITE = a transit point of the map, GREY = a free point (its way was deleted or it was made in the debug menu, link it like any other), GREEN = an exit of the game, shown as an aid only and not clickable (the exits are not used any more except for quests), ORANGE = the hideout of the map, RED under the name of a map = a random spawn point of that map.",
            "Make a way: press a white or grey dot, then a dot of ANOTHER map (the hideout or the red dot only as the second one). The dots turn gold. Then choose: A > B, B > A, BOTH, or ONE WAY TO A RANDOM SPAWN (red dot) or one way into the hideout. A way to the hideout or to a random spawn is one-way and not drawn on the normal map.",
            "NEEDS sets what the way costs (items it asks for). CLEAR drops your picks. RESET TO DEFAULT (two presses) puts the shipped network back, your changes are lost.",
            "Right-click twice (within 6 seconds). A WAY: it is deleted and its point stays as a grey one. A POINT (white or grey): it is removed together with its transit. Wheel = zoom, middle mouse button = move.",
            "APPLY NOW (in a raid, with no point picked): the transits of the running raid follow your changes at once; without it they count from the next raid start.",
            "PERSISTENCE ON / OFF under each map (on by default): OFF = the map is generated anew every raid and nothing of its loot, doors and cars is kept; your own map markers stay.",
            "On the normal world map a red dot or line means the map behind the way is not visited yet, green means both maps are. Changes are saved on the server (transits.json).",
        },
        ["DEBUG MENU"] = new[]
        {
            "Opens in a raid with the key F2 (setting Debug Menu on, and your profile is an admin: Admins in pro.json, '*' means everyone). While it is open you are invisible to the bots and immortal.",
            "Door: what is in front of you (a door, gate or hatch within 6 m). BIND puts the hideout or a trader at this door (two steps: CONFIRM). UNBIND takes it off. Bindings are saved on the server for everyone.",
            "Transits: New free point where you stand (a zone of 2 x 2 m, link it on the transit network). For each transit of this map: MOVE it to where you stand, change the size of its zone (2, 3 or 5 m, for example for a small room), DELETE it (twice; the point stays). SET places where an incoming way ends.",
            "Player: the state of the ghost mode.",
        },
        ["DEBUG TRAVEL"] = new[]
        {
            "Opens with Ctrl+F3 (setting Debug Travel on, admin only). The maps as groups: the hideout, the trader points and the ways of the map.",
            "GO travels at once without a key or card: on the map you stand on it teleports you, on another map it is a transit. The groups at the end set the time of day and list what is known.",
        },
        ["HIDEOUT LOOK"] = new[]
        {
            "The look of the hideout: walls, floor, ceiling and the targets of the shooting range. There is no hideout scene to show it, so this is what the profile says.",
        },
        ["MOD SETTINGS"] = new[]
        {
            "All settings of the mod in sections. The ones in Immersion decide how much the game helps you (for example the weapon sway, inertia, instant aiming, instant leaning, weight slowdown, movement inertia and fall damage sliders, Bot Hunger And Thirst, No Bush Slowdown), the Safety Switches turn single fixes off. Raid Time Speed sets how fast the raid clock and the hideout run against real time.",
            "With the setting Rolling Loot (on by default) the loot of a map is kept for good: loose items renew every 36 raid hours, searched containers are emptied and filled anew every 36 raid hours (not those you put something into; settings Loose Loot and Container Refill Hours), and searched bodies and seen loose things left lying go after 12 raid hours unless a Loot marker is within 10 m, car fuel every 36 raid hours, also during the raid. PERSISTENT LOOT shows what is kept and can wipe it (two presses). Keeping can be switched off for single maps on the transit network (debug).",
            "PROFILES saves all settings under a name of your own on the server. SAVE, LOAD, UPDATE (two presses) and DELETE (two presses). PRESET profiles come with the mod.",
            "EMERGENCY leaves the raid and saves (two presses), for when the Exit and save entry of the menus is missing.",
            "DEBUG (admin): STASH BACKUPS lists the copies of your stash made at every start of the server; RESTORE (two presses) brings one back at the next start.",
        },
        ["MOD HANDBOOK"] = new[]
        {
            "Every window of the mod has a '?' next to its title with a short explanation. This list holds all of them.",
            "The PRO window replaces the inventory, stash, loot and trader screens of the game: the inventory key (Tab) or Ctrl+F9 outside a raid opens it. Tabs: INVENTORY, BUILDER, MAP, HIDEOUT (TRADER at a trader), QUESTS, TOOLS, MESSAGES, SEARCH, LOOK, SETTINGS.",
            "Ctrl+click moves an item and stacks it with its kind first; an item dragged onto a container is stacked with what is inside, one put on a free cell by hand is not stacked. R turns an item while you drag it, Shift + drag asks how many to split off, a right click opens the menu of an item.",
            "In the controls of the game a right click on a key clears it (unbinds it).",
        },
    };

    internal static bool Has(string title) => !string.IsNullOrEmpty(title) && Topics.ContainsKey(title.Trim());

    // ---- the help window over everything ----
    private static GameObject _canvas;

    internal static bool IsOpen => _canvas != null;

    internal static void Show(string title)
    {
        if (!Has(title))
        {
            return;
        }

        Close();
        _canvas = new GameObject("ProModHelp", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        var canvas = _canvas.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = 95;
        var scaler = _canvas.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 1f;

        var veil = MessagesPanel.Node(_canvas.transform, "veil");
        MessagesPanel.Stretch(veil);
        veil.gameObject.AddComponent<Image>().color = new Color(0f, 0f, 0f, 0.75f);

        var window = MessagesPanel.Node(_canvas.transform, "window");
        window.anchorMin = window.anchorMax = window.pivot = new Vector2(0.5f, 0.5f);
        window.sizeDelta = new Vector2(1180f, 780f);
        window.gameObject.AddComponent<Image>().color = new Color32(14, 14, 13, 255);
        var edge = MessagesPanel.Node(window, "edge");
        edge.anchorMin = new Vector2(0f, 1f);
        edge.anchorMax = new Vector2(1f, 1f);
        edge.pivot = new Vector2(0.5f, 1f);
        edge.sizeDelta = new Vector2(0f, 3f);
        edge.gameObject.AddComponent<Image>().color = MessagesPanel.Gold;

        var column = MessagesPanel.Node(window, "column");
        MessagesPanel.Stretch(column);
        MessagesPanel.Vertical(column, 16f, new RectOffset(36, 36, 28, 24));

        var head = MessagesPanel.Node(column, "head");
        MessagesPanel.Horizontal(head, 16f);
        var heading = MessagesPanel.Text(head, "HELP", 34f, MessagesPanel.Gold, true);
        heading.enableWordWrapping = false;
        var name = MessagesPanel.Text(head, title.Trim().ToUpperInvariant(), 34f, MessagesPanel.Ink, true);
        name.enableWordWrapping = false;
        MessagesPanel.Flexible(name.gameObject, 1f, 0f);
        MessagesPanel.Button(head, "CLOSE  [ESC]", Close, true, 190f, false);

        var list = MessagesPanel.Scroll(column);
        foreach (var line in Topics[title.Trim()])
        {
            var text = MessagesPanel.Text(list, line, 22f, MessagesPanel.Ink, false);
            text.alignment = TMPro.TextAlignmentOptions.TopLeft;
            var spacer = MessagesPanel.Node(list, "gap");
            var element = spacer.gameObject.AddComponent<LayoutElement>();
            element.preferredHeight = element.minHeight = 8f;
        }
    }

    internal static void Close()
    {
        if (_canvas != null)
        {
            UnityEngine.Object.Destroy(_canvas);
            _canvas = null;
        }
    }

    /// <summary>Every frame (Update): Escape closes the help first.</summary>
    internal static void Tick()
    {
        if (_canvas != null && Input.GetKeyDown(KeyCode.Escape))
        {
            MessagesPanel.EscapeFrame = Time.frameCount; // the window behind must not close with it
            Close();
        }
    }

    /// <summary>The entry "Mod handbook" of the menu Anywhere: a window with a group for each topic.</summary>
    internal static Task OpenAll()
    {
        var groups = Topics.OrderBy(t => t.Key).Select(t => new MessagesPanel.Group
        {
            Name = t.Key,
            Key = t.Key,
            Rows = t.Value.Select(line => new MessagesPanel.Row { Label = line, Good = true }).ToList(),
        }).ToList();
        MessagesPanel.Open("MOD HANDBOOK", "MENUS", "", groups, null, false);
        return Task.CompletedTask;
    }
}
