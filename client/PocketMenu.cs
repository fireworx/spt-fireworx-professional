using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The pocket menu: the last tab "POCKET MENU" of the inventory screen in a raid (<see cref="PocketTabPatch"/>), in two columns: on the left what works
/// anywhere in a raid (quests by map, what the hideout still needs by station, missing tools, stock to keep, keys by map, map, cases, the wishlist,
/// the hideout position), on the right what the hideout offers, only in a hideout zone (<see cref="ZoneService.HideoutEntries"/>). The key (backslash)
/// and the window it opened are gone (author 2026-11-24, code in the git history, commit 7839dd9).
/// </summary>
public static class PocketMenu
{
    public static void Tick()
    {
        if (TabOpen && !MessagesPanel.IsOpen && Time.unscaledTime > _tabGrace)
        {
            TabOpen = false;
        }
    }
    private static float _hideoutArmedUntil;
    private static bool _hideoutBusy;

    /// <summary>
    /// Moves the hideout to where you stand, a zone of 2 x 2 m (author 2026-12-12; before: the door you look at). You
    /// press twice within 10 seconds, and the setting Move Your Hideout says how many days of the world clock must lie between two moves (the server counts them; the debug menu can
    /// always bind the hideout to a door).
    /// </summary>
    private static void MoveHideout() => _ = MoveToDoor();

    private static async Task MoveToDoor()
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (player == null)
        {
            NotificationGate.Warn("You must be in raid.");
            return;
        }

        if (_hideoutBusy)
        {
            NotificationGate.Warn("Moving the hideout is in progress.");
            return;
        }

        // the hideout is set where the player stands, a zone of 2 x 2 m (author 2026-12-12: it was bound to a door); a point he stands in (of a trader) gets the hideout too
        var known = DoorBinds.Last ?? await DoorBinds.Load();
        var map = FastTravel.CurrentMap();
        var inside = known?.Doors.FirstOrDefault(d => d.Map == map && DoorBinds.Inside(d, player.Position));
        var spot = DoorBinds.NewSpot(player);
        var door = inside != null ? (inside.Key, inside.Title, inside.Middle, inside.Front) : spot;

        if (Time.unscaledTime > _hideoutArmedUntil)
        {
            _hideoutArmedUntil = Time.unscaledTime + 10f;
            NotificationGate.Warn("Press \"Move your hideout here\" again within 10 seconds to move your hideout to where you stand.");
            return;
        }

        _hideoutArmedUntil = 0f;
        MessagesPanel.Close();
        _hideoutBusy = true;
        try
        {
            // how often the hideout may be moved (setting Move Your Hideout; the server counts the days of the world clock)
            var gate = await ProServer.Ask("/pro/hideoutmove/try", "{\"Days\":" + Plugin.MoveHideoutDays + ",\"Debug\":false}");
            Professional.Core.Services.RaidService.RefreshSoon();
            if (!((bool?)gate["Ok"] ?? true))
            {
                var hours = (double?)gate["RemainingHours"] ?? 0.0;
                var left = hours >= 24.0 ? Math.Round(hours / 24.0, 1) + " days" : Math.Ceiling(hours) + " hours";
                NotificationGate.Warn("You can move your hideout again in " + left + " (world clock).");
                Plugin.Log("Pocket menu: moving the hideout refused, " + hours + " h left.");
                return;
            }

            var state = await DoorBinds.Set(map, door.Key, door.Title, door.Middle, door.Front, DoorBinds.Hideout, true);
            if (state != null)
            {
                DoorInteraction.Reload();
                NotificationGate.Message("Your hideout is here now (" + door.Title + ").");
                Plugin.Log("TEST pocket menu: the hideout was moved to the point " + door.Key + " (" + door.Title + ") - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Pocket menu: moving the hideout failed: " + e.Message);
            NotificationGate.Warn("Moving the hideout failed, see the log.");
        }
        finally
        {
            _hideoutBusy = false;
        }
    }
    /// <summary>One entry of the pocket menu: a window (<see cref="Open"/>) or a direct action (<see cref="Direct"/>). Shown in the left column of the inventory tab.</summary>
    internal sealed class Entry
    {
        public string Label, Picture, Picture2, Verb = "OPEN";
        public Func<Task> Open;
        public Action Direct;
    }

    /// <summary>The entries of the menu; "World map" shows the world map of DynamicMaps, or the old map as the fallback for a game without it (author 2026-11-26).</summary>
    internal static List<Entry> Entries()
    {
        var list = EntryList();
        list.InsertRange(0, VexPoints.Entries()); // in a V-Ex point: fast travel and delivery first (author 2026-12-13)
        // the Gunsmith Helper has no entry of its own any more (author 2026-12-04): the weapon quests with PROPOSE A WEAPON AND PLAN IT are in the weapon builder
        list.RemoveAll(e => e.Label == "Gunsmith Helper");

        // at the hideout the messages are in the hideout column (author 2026-11-26); here on the road (read only) and at the traders (there is no hideout column, the window has the transfer)
        if (MessagesWindow.InHideout())
        {
            list.RemoveAll(e => e.Label == "Messages");
        }

        return list;
    }

    private static List<Entry> EntryList() => new List<Entry>
    {
        new Entry { Label = "Quests by map", Picture = "590c645c86f77412b01304d9", Open = () => { QuestOverview.Open(); return Task.CompletedTask; } },
        new Entry { Label = "Quests by person", Picture = "590c645c86f77412b01304d9", Open = () => { QuestOverview.OpenByTrader(); return Task.CompletedTask; } },
        new Entry { Label = "Black board", Picture = "5c1d0c5f86f7744bb2683cf0", Open = () => { BoardWindow.Open(); return Task.CompletedTask; } },
        new Entry { Label = "Needs overview", Picture = "5d1b2fa286f77425227d1674", Open = OpenOverview },
        new Entry { Label = "Hideout needs by station", Picture = "590c639286f774151567fa95", Open = OpenStations },
        new Entry { Label = "Missing tools", Picture = "590c2e1186f77425357b6124", Open = OpenTools },
        new Entry { Label = "Stock to keep", Picture = ProStockPicture, Open = StockWindow.Open },
        new Entry { Label = "Gunsmith Helper", Picture = "5447a9cd4bdc2dbd208b4567", Open = BuildParts.Open },
        new Entry { Label = "Keys by map", Picture = "5c1d0c5f86f7744bb2683cf0", Open = OpenKeys },
        new Entry { Label = "Handbook", Picture = "5c1d0c5f86f7744bb2683cf0", Open = HandbookWindow.Open },
        new Entry { Label = "Mod handbook", Picture = "5c1d0c5f86f7744bb2683cf0", Open = ModHelp.OpenAll },
        WorldMap.Available
            ? new Entry { Label = "World map", Picture = "62a0a124de7ac81993580542", Verb = "OPEN", Direct = () => WorldMap.Toggle(PanelLocator.Screen, PanelLocator.Screen.GetComponentInChildren<TMPro.TMP_Text>(true)) }
            : new Entry { Label = "World map", Picture = "62a0a124de7ac81993580542", Open = () => { NotificationGate.Warn(Professional.WorldMap.NoMapsText); return Task.CompletedTask; } },
        new Entry { Label = "Messages", Picture = "5448ba0b4bdc2d02308b456c", Verb = "OPEN", Direct = () => MessagesWindow.Open() },
        new Entry { Label = "Key ring", Picture = "59fafd4b86f7745ca07e1232", Open = () => { Keyring.Open(); return Task.CompletedTask; } }, // the map case went away (author 2026-12-14)
        new Entry { Label = "Mod settings", Picture = "5c1d0c5f86f7744bb2683cf0", Verb = "OPEN", Direct = ModSettings.Open },
        new Entry { Label = "Move your hideout here", Picture = "59faff1d86f7746c51718c9c", Verb = "SET", Direct = MoveHideout },
    };

    /// <summary>True while a window opened from the inventory tab is shown: Escape just closes it (back to the tab), no menu behind it.</summary>
    public static bool TabOpen { get; private set; }

    private static float _tabGrace;

    /// <summary>Called from the inventory tab: opens the window of the entry above the inventory.</summary>
    internal static void RunFromTab(Entry entry)
    {
        MessagesPanel.Close();
        if (entry.Direct != null)
        {
            entry.Direct();
            return;
        }

        TabOpen = true;
        _tabGrace = Time.unscaledTime + 5f;
        _ = entry.Open();
    }

    /// <summary>Called from the right column of the tab (hideout entries): runs the entry above the inventory; Escape closes it back to the tab.</summary>
    internal static void RunHideoutFromTab(Action action)
    {
        MessagesPanel.Close();
        TabOpen = true;
        _tabGrace = Time.unscaledTime + 5f;
        action();
    }
    private const string ProStockPicture = "5d1b385e86f774252167b98a";

    private static async Task<JObject> Needs()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/needs");
            if ((bool?)reply["Ok"] ?? false)
            {
                return reply;
            }

            Plugin.LogError("Needs failed: " + reply["Error"]);
        }
        catch (Exception e)
        {
            Plugin.LogError("Needs failed: " + e);
        }

        NotificationGate.Warn("Could not read what the hideout needs.");
        return null;
    }

    private static string Line(ItemFactory factory, string tpl, int have, int need, int carried, int stash, out Item item, int ring = 0)
    {
        item = null;
        try
        {
            item = ItemTile.FromTpl(tpl);
        }
        catch (Exception)
        {
            // no picture
        }

        return (item != null ? item.ShortName.Localized() : tpl) + "   " + have + " / " + need
            + (ring > 0 || stash > 0 || carried > 0
                ? "   (" + string.Join(", ", new[] { carried > 0 ? carried + " carried" : null, stash > 0 ? stash + " stash" : null, ring > 0 ? ring + " key ring" : null }.Where(x => x != null)) + ")"
                : "");
    }

    private static async Task<List<MessagesPanel.Group>> StationGroups()
    {
        var reply = await Needs();
        var player = GamePlayerOwner.MyPlayer;
        if (reply == null || player == null)
        {
            return null;
        }

        var carried = HideoutBuild.Carried(player);
        var factory = Singleton<ItemFactory>.Instance;
        var groups = new List<MessagesPanel.Group>();
        foreach (var entry in (reply["Stations"] as JArray ?? new JArray()).OrderBy(x => HideoutBuild.AreaName((int)x["Area"]), StringComparer.CurrentCultureIgnoreCase))
        {
            var area = (int)entry["Area"];
            var group = new MessagesPanel.Group { Key = area.ToString(), Name = HideoutBuild.AreaName(area) + "  LV " + (int)entry["Level"] + " > " + ((int)entry["Level"] + 1) };
            var allMet = true;
            foreach (var cost in entry["Items"] as JArray ?? new JArray())
            {
                var tpl = (string)cost["Tpl"];
                var need = (int)cost["Count"];
                carried.TryGetValue(tpl, out var have);
                var stash = (int?)cost["Stash"] ?? 0;
                var good = have + stash >= need;
                allMet &= good;
                var label = Line(factory, tpl, Math.Min(need, have + stash), need, have, stash, out var item);
                group.Rows.Add(new MessagesPanel.Row { Item = item, Label = label, Good = good });
            }

            if (allMet)
            {
                group.Tint = new Color32(120, 205, 120, 255);
            }

            groups.Add(group);
        }

        if (groups.Count == 0)
        {
            var none = new MessagesPanel.Group { Name = "Nothing", Key = "none" };
            none.Rows.Add(new MessagesPanel.Row { Label = "No station needs material right now." });
            groups.Add(none);
        }

        return groups;
    }

    private static async Task OpenStations()
    {
        var groups = await StationGroups();
        if (groups != null)
        {
            MessagesPanel.Open("HIDEOUT NEEDS", "STATIONS", "", groups, StationGroups, false);
        }
    }

    /// <summary>Where each trader sits in this setup (used when the server names no place).</summary>
    internal static readonly Dictionary<string, string[]> TraderPlaces = new Dictionary<string, string[]>
    {
        ["54cb50c76803fa8b248b4571"] = new[] { "Streets of Tarkov" }, // Prapor
        ["54cb57776803fa99248b456e"] = new[] { "Ground Zero" }, // Therapist
        ["579dc571d53a0658a154fbec"] = new[] { "Lighthouse", "Streets of Tarkov" }, // Fence
        ["58330581ace78e27b8b10cee"] = new[] { "Customs" }, // Skier
        ["5935c25fb3acc3127c3d8cd9"] = new[] { "Shoreline" }, // Peacekeeper
        ["5ac3b934156ae10c4430e83c"] = new[] { "Interchange" }, // Ragman
        ["5c0647fdd443bc2504c2d371"] = new[] { "Woods" }, // Jaeger
        ["6617beeaa9cfa777ca915b7c"] = new[] { "Reserve" }, // Ref
        ["5a7c2eca46aef81a7ca2145d"] = new[] { "Factory" }, // Mechanic
    };

    /// <summary>
    /// Everything that asks for items, by reason: "All" first (each item once, summed up), then every station upgrade, every wished craft and every
    /// quest in progress with its own items on the right.
    /// </summary>
    private static async Task<List<MessagesPanel.Group>> OverviewGroups()
    {
        var reply = await Needs();
        var player = GamePlayerOwner.MyPlayer;
        if (reply == null || player == null)
        {
            return null;
        }

        var carried = HideoutBuild.Carried(player);
        // quest items (a hard drive found in the raid) are in the quest raid items and the quest stash of the profile, not in the pack
        var questItems = new Dictionary<string, int>();
        try
        {
            foreach (var questItem in player.Profile.Inventory.GetPlayerItems(EPlayerItems.QuestItems))
            {
                if (questItem != null)
                {
                    questItems[questItem.TemplateId] = (questItems.TryGetValue(questItem.TemplateId, out var owned) ? owned : 0) + questItem.StackObjectsCount;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Needs overview: could not read the quest items: " + e.Message);
        }

        var factory = Singleton<ItemFactory>.Instance;
        var total = new Dictionary<string, int>();
        var totalStash = new Dictionary<string, int>();
        var groups = new List<MessagesPanel.Group>();

        // a hand-over that takes any of several variants (7 tags, USEC or BEAR): the first template stands for all, the carried ones of every variant count together
        var anyOf = new Dictionary<string, List<string>>();
        int Carried(string tpl)
        {
            carried.TryGetValue(tpl, out var c);
            if (anyOf.TryGetValue(tpl, out var alt))
            {
                foreach (var other in alt)
                {
                    carried.TryGetValue(other, out var more);
                    c += more;
                }
            }

            return c;
        }

        MessagesPanel.Group Make(string key, string name, IEnumerable<(string Tpl, int Need, int Stash)> items, bool pack = false, bool sum = true, bool packOnlyWhenComplete = false, JArray entries = null)
        {
            // quests: what was handed in already, and what lies in the key ring
            var extra = (entries ?? new JArray()).GroupBy(e => (string)e["Tpl"]).ToDictionary(g => g.Key, g => g.First());
            var group = new MessagesPanel.Group { Key = key, Name = name };
            var allMet = true;
            items = items.ToList();
            // a quest offers PACK only when everything it hands in is there (in the stash, or already carried; author 2026-11-25)
            var complete = items.All(i =>
            {
                var c = Carried(i.Tpl);
                if (!sum)
                {
                    questItems.TryGetValue(i.Tpl, out c);
                    return c >= i.Need;
                }

                return c + i.Stash >= i.Need;
            });
            foreach (var (tpl, need, serverStash) in items)
            {
                var stash = serverStash;
                var have = Carried(tpl);
                if (!sum)
                {
                    // a quest item: only the quest items count (the server's stash figure is not used)
                    questItems.TryGetValue(tpl, out have);
                    stash = 0;
                }

                var good = have + stash >= need;
                allMet &= good;
                if (sum)
                {
                    total[tpl] = (total.TryGetValue(tpl, out var added) ? added : 0) + need;
                    totalStash[tpl] = stash;
                }

                var label = Line(factory, tpl, Math.Min(need, have + stash), need, have, stash, out var item);
                if (!sum)
                {
                    label = label.Replace(" carried)", " in your quest items)");
                }

                if (anyOf.TryGetValue(tpl, out var kinds))
                {
                    label += "   (any of " + (kinds.Count + 1) + " kinds)";
                    // the carried number counts every kind: which ones you carry (author 2026-12-12: "TP-200 9 carried, I have none")
                    var mine = new[] { tpl }.Concat(kinds).Distinct()
                        .Select(k => (Tpl: k, Count: carried.TryGetValue(k, out var n) ? n : 0)).Where(k => k.Count > 0).OrderByDescending(k => k.Count).ToList();
                    if (mine.Count > 0)
                    {
                        string NameOf(string k)
                        {
                            try
                            {
                                var it = ItemTile.FromTpl(k);
                                return it != null ? it.ShortName.Localized() : k;
                            }
                            catch (Exception)
                            {
                                return k;
                            }
                        }

                        label += "   carried: " + string.Join(", ", mine.Take(4).Select(k => k.Count + " " + NameOf(k.Tpl))) + (mine.Count > 4 ? " ..." : "");
                    }
                }

                var row = new MessagesPanel.Row { Item = item, Label = label, Good = good };
                if (pack && (!packOnlyWhenComplete || complete) && have < need && stash > 0)
                {
                    // handing in needs the item in the inventory: take what is missing out of the stash (of any of the kinds the quest takes)
                    var ptpls = new List<string> { tpl };
                    if (anyOf.TryGetValue(tpl, out var variants))
                    {
                        ptpls.AddRange(variants);
                    }

                    var missing = need - have;
                    var pname = item != null ? item.ShortName.Localized() : tpl;
                    row.Label += "   (in the stash: pack it)";
                    row.Buttons = new List<(string, Func<Task<bool>>)> { ("PACK", () => StashWindow.Pack(ptpls, missing, pname)) };
                }

                if (extra.TryGetValue(tpl, out var info))
                {
                    var handed = (int?)info["Handed"] ?? 0;
                    if (handed > 0)
                    {
                        row.Label += "   (" + handed + " handed in already)";
                    }

                    var inRing = (int?)info["Ring"] ?? 0;
                    if (!good && inRing > 0)
                    {
                        var ctpl = tpl;
                        row.Label += "   (" + inRing + " in the key ring: take it out)";
                        row.Buttons = new List<(string, Func<Task<bool>>)> { ("TAKE OUT", () => Keyring.TakeOutKind(ctpl)) };
                    }
                }

                group.Rows.Add(row);
            }

            if (allMet)
            {
                group.Tint = new Color32(120, 205, 120, 255);
            }

            return group;
        }

        var sources = new List<MessagesPanel.Group>();
        foreach (var entry in (reply["Stations"] as JArray ?? new JArray()).OrderBy(x => HideoutBuild.AreaName((int)x["Area"]), StringComparer.CurrentCultureIgnoreCase))
        {
            var area = (int)entry["Area"];
            sources.Add(Make("build" + area, "Build: " + HideoutBuild.AreaName(area) + " LV " + (int)entry["Level"] + " > " + ((int)entry["Level"] + 1),
                (entry["Items"] as JArray ?? new JArray()).Select(c => ((string)c["Tpl"], (int)c["Count"], (int?)c["Stash"] ?? 0))));
        }

        foreach (var craft in reply["CraftList"] as JArray ?? new JArray())
        {
            var product = (string)craft["Product"];
            string name;
            try
            {
                name = ItemTile.FromTpl(product).ShortName.Localized();
            }
            catch (Exception)
            {
                name = product;
            }

            var rows = (craft["Items"] as JArray ?? new JArray()).Select(c => ((string)c["Tpl"], (int)c["Count"], (int?)c["Stash"] ?? 0))
                .Concat((craft["Tools"] as JArray ?? new JArray()).Select(c => ((string)c["Tpl"], (int)c["Count"], (int?)c["Stash"] ?? 0)));
            var times = (int)craft["Times"];
            sources.Add(Make("craft" + (string)craft["Id"], "Craft: " + name + (times > 1 ? " x" + times : ""), rows));
        }

        foreach (var weapon in reply["BuildList"] as JArray ?? new JArray())
        {
            var isBuild = ((string)weapon["Id"]).StartsWith("build-");
            sources.Add(Make("weapon" + (string)weapon["Id"], (isBuild ? "Build: " : "Weapon: ") + (string)weapon["Name"],
                (weapon["Items"] as JArray ?? new JArray()).Select(c => ((string)c["Tpl"], (int)c["Count"], (int?)c["Stash"] ?? 0))));
        }

        await Discovery.Load();
        var skippedQuests = 0;
        foreach (var quest in reply["QuestList"] as JArray ?? new JArray())
        {
            // only the quests of traders the player has met (like Quests by map; author 2026-11-24: not met traders are hidden in the menus)
            if (!KnownQuests.Listed(quest))
            {
                skippedQuests++;
                continue;
            }

            var id = (string)quest["Id"];
            var name = QuestOverview.Readable((string)quest["Name"]);
            if (string.IsNullOrEmpty(name) || name.StartsWith(id, StringComparison.OrdinalIgnoreCase))
            {
                name = (id + " name").Localized();
                if (string.IsNullOrEmpty(name) || name == id + " name" || name.StartsWith(id, StringComparison.OrdinalIgnoreCase))
                {
                    continue; // a hidden quest without a name (the quest overview leaves them out too, author 2026-12-12: "<id> NAME" in the needs)
                }
            }

            var place = (bool?)quest["Place"] ?? false;
            var find = (bool?)quest["Find"] ?? false;
            if (place && QuestMarkers.PlacedInRaid(id))
            {
                continue; // left at its place in this raid
            }

            foreach (var entry in quest["Items"] as JArray ?? new JArray())
            {
                var others = (entry["Any"] as JArray ?? new JArray()).Select(a => (string)a).ToList();
                if (others.Count > 0)
                {
                    anyOf[(string)entry["Tpl"]] = others;
                }
            }

            var group = Make("quest" + id + (place ? "|place" : find ? "|find" : ""), "Quest: " + name + (place ? " (leave at place)" : find ? " (find)" : ""),
                (quest["Items"] as JArray ?? new JArray()).Select(c => ((string)c["Tpl"], (int)c["Count"], (int?)c["Stash"] ?? 0)), pack: !find, sum: !find, packOnlyWhenComplete: true, /* items left at a place are packed too: they go into the raid (author 2026-12-12) */ entries: quest["Items"] as JArray);
            foreach (var finished in quest["Done"] as JArray ?? new JArray())
            {
                var count = (int)finished["Count"];
                var label = Line(factory, (string)finished["Tpl"], count, count, 0, 0, out var item);
                group.Rows.Add(new MessagesPanel.Row { Item = item, Label = label + "   handed in", Good = true });
            }

            var maps = (quest["Maps"] as JArray ?? new JArray()).Select(m => QuestOverview.MapName((string)m)).ToList();
            if (find)
            {
                // a quest item lies somewhere on the map: it is picked up in the raid, it cannot be bought or taken from the stash
                group.Rows.Insert(0, new MessagesPanel.Row { Label = maps.Count > 0 ? "Find on: " + string.Join(", ", maps) + " (quest item, not in the stash)" : "Find it in a raid (quest item, not in the stash)." });
            }
            else if (place)
            {
                // left on the map, not handed in: the place matters, not the trader
                group.Rows.Insert(0, new MessagesPanel.Row { Label = maps.Count > 0 ? "Leave these on: " + string.Join(", ", maps) + " (not at the trader)" : "Leave these where the quest says (not at the trader)." });
            }
            else
            {
                group.Rows.Insert(0, new MessagesPanel.Row { Label = maps.Count > 0 ? "Do this on: " + string.Join(", ", maps) : "Can be done on any map." });
                var traderId = (string)quest["TraderId"];
                if (!string.IsNullOrEmpty(traderId))
                {
                    var places = (quest["Places"] as JArray ?? new JArray()).Select(m => QuestOverview.MapName((string)m)).Distinct().ToList();
                    if (places.Count == 0 && TraderPlaces.TryGetValue(traderId, out var known))
                    {
                        places = known.ToList();
                    }

                    group.Rows.Insert(1, new MessagesPanel.Row { Item = null, Label = "Hand in to " + QuestOverview.TraderName(traderId) + (places.Count > 0 ? " at " + string.Join(", ", places) : "") });
                }
            }

            sources.Add(group);
        }

        Plugin.Log("TEST needs overview: " + ((reply["QuestList"] as JArray)?.Count - skippedQuests ?? 0) + " quest(s) shown, " + skippedQuests + " of traders not met left out.");

        // "All": the same item asked for by several reasons is shown once with the sum
        var all = new MessagesPanel.Group { Key = "all", Name = "All (summed up)" };
        var allGood = true;
        foreach (var pair in total.OrderBy(t => t.Key))
        {
            carried.TryGetValue(pair.Key, out var have);
            var stash = totalStash.TryGetValue(pair.Key, out var st) ? st : 0;
            var good = have + stash >= pair.Value;
            allGood &= good;
            var label = Line(factory, pair.Key, Math.Min(pair.Value, have + stash), pair.Value, have, stash, out var item);
            all.Rows.Add(new MessagesPanel.Row { Item = item, Label = label, Good = good });
        }

        if (all.Rows.Count == 0)
        {
            all.Rows.Add(new MessagesPanel.Row { Label = "Nothing is needed right now." });
        }
        else if (allGood)
        {
            all.Tint = new Color32(120, 205, 120, 255);
        }

        groups.Add(all);
        groups.AddRange(sources);
        return groups;
    }

    private static async Task OpenOverview()
    {
        var groups = await OverviewGroups();
        if (groups != null)
        {
            MessagesPanel.Open("NEEDS OVERVIEW", "REASON", "", groups, OverviewGroups, false);
        }
    }

    private static async Task<List<MessagesPanel.Group>> ToolGroups()
    {
        var reply = await Needs();
        var player = GamePlayerOwner.MyPlayer;
        if (reply == null || player == null)
        {
            return null;
        }

        var carried = HideoutBuild.Carried(player);
        var factory = Singleton<ItemFactory>.Instance;
        var group = new MessagesPanel.Group { Name = "Missing tools", Key = "tools" };
        foreach (var tool in reply["Tools"] as JArray ?? new JArray())
        {
            var tpl = (string)tool["Tpl"];
            var need = (int)tool["Count"];
            carried.TryGetValue(tpl, out var have);
            var stash = (int?)tool["Stash"] ?? 0;
            if (have + stash >= need)
            {
                continue;
            }

            var label = Line(factory, tpl, have + stash, need, have, stash, out var item);
            group.Rows.Add(new MessagesPanel.Row { Item = item, Label = label, Good = false });
        }

        if (group.Rows.Count == 0)
        {
            group.Rows.Add(new MessagesPanel.Row { Label = "No tool is missing for the recipes you can craft." });
        }

        return new List<MessagesPanel.Group> { group };
    }

    private static async Task OpenTools()
    {
        var groups = await ToolGroups();
        if (groups != null)
        {
            MessagesPanel.Open("MISSING TOOLS", "TOOLS", "", groups, ToolGroups, false);
        }
    }

    private static async Task<List<MessagesPanel.Group>> KeyGroups()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var reply = await ProServer.Ask("/pro/keys", Keyring.OwnedBody());
            if (player == null || !((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Keys failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the keys.");
                return null;
            }

            var wanted = (int?)reply["Wanted"] ?? 2;
            var carried = HideoutBuild.Carried(player);
            var factory = Singleton<ItemFactory>.Instance;
            var groups = new List<MessagesPanel.Group>();
            await Discovery.Load();
            // the keys of a map the player does not know yet go into one group without the name of the map (author 2026-11-25)
            var unknownRows = new List<MessagesPanel.Row>();
            foreach (var map in reply["Maps"] as JArray ?? new JArray())
            {
                var id = (string)map["Id"];
                var name = (string)map["Name"] ?? id;
                // the server names the maps like Discovery does (customs, factory, ...), only the lab differs; the table of the quest ids does not know these names
                var mapKey = id == "lab" ? "laboratory" : id;
                var knownMap = mapKey != null && Discovery.KnowsMap(mapKey);

                var group = new MessagesPanel.Group { Key = id, Name = name };
                var rows = new List<(string Label, Item Item, bool Ring)>();
                foreach (var key in map["Keys"] as JArray ?? new JArray())
                {
                    var tpl = (string)key["Tpl"];
                    carried.TryGetValue(tpl, out var have);
                    var stash = (int?)key["Stash"] ?? 0;
                    var ring = Keyring.Count(tpl);
                    if (have + stash + ring >= wanted)
                    {
                        continue;
                    }

                    var label = Line(factory, tpl, have + stash + ring, wanted, have, stash, out var item, ring);
                    rows.Add((label, item, ring > 0));
                }

                foreach (var (label, item, inRing) in rows.OrderBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase))
                {
                    group.Rows.Add(new MessagesPanel.Row { Item = item, Label = label, Good = inRing }); // green: already in the key ring
                }

                if (rows.Count == 0)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "No key is missing on this map (" + wanted + " of each, worn keys do not count)." });
                    group.Tint = new Color32(120, 205, 120, 255);
                }
                else
                {
                    group.Name = name + "  (" + rows.Count + ")";
                }

                if (knownMap)
                {
                    groups.Add(group);
                }
                else if (rows.Count > 0)
                {
                    unknownRows.AddRange(group.Rows);
                }
            }

            var result = groups.OrderBy(g => g.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (unknownRows.Count > 0)
            {
                var unknown = new MessagesPanel.Group { Key = "unknown", Name = "Unknown map  (" + unknownRows.Count + ")" };
                unknown.Rows.AddRange(unknownRows.OrderBy(r => r.Label, StringComparer.CurrentCultureIgnoreCase));
                result.Add(unknown);
            }

            Plugin.Log("TEST keys by map: " + result.Count + " group(s), " + unknownRows.Count + " key(s) of unknown maps are shown under Unknown map - ok.");
            return result;
        }
        catch (Exception e)
        {
            Plugin.LogError("Keys failed: " + e);
            NotificationGate.Warn("Could not read the keys, see log.");
            return null;
        }
    }

    private static async Task OpenKeys()
    {
        var groups = await KeyGroups();
        if (groups != null && groups.Count > 0)
        {
            MessagesPanel.Open("KEYS BY MAP", "MAPS", "", groups, KeyGroups, false);
        }
    }
}
