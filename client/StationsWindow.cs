using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The hideout stations that work with inserted items, from inside a raid: generator (fuel tanks, on/off, real-time runtime),
/// water collector (filters) and bitcoin farm (graphics cards, collecting bitcoins). Only stations that are built are shown.
/// </summary>
public static class StationsWindow
{
    private const int Generator = 4;
    private const int Water = 6;
    private const int Bitcoin = 20;
    private const int Air = 17;

    private sealed class Station
    {
        public int Area;
        public string Title;
        public string Noun;      // what goes into the slots
        public string NounPlural;
    }

    private static readonly Station[] All =
    [
        new Station { Area = Generator, Title = "Generator", Noun = "fuel tank", NounPlural = "Fuel tanks" },
        new Station { Area = Water, Title = "Water collector", Noun = "water filter", NounPlural = "Water filters" },
        new Station { Area = Air, Title = "Air filtering unit", Noun = "air filter", NounPlural = "Air filters" },
        new Station { Area = Bitcoin, Title = "Bitcoin farm", Noun = "graphics card", NounPlural = "Graphics cards" },
    ];

    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("STATIONS", "STATIONS", "LOAD", groups, Load);
    }

    private static string Duration(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalHours >= 1 ? (int)span.TotalHours + " h " + span.Minutes + " min" : span.Minutes + " min";
    }


    private static string Amount(double value)
    {
        return value > 0 ? "  " + Math.Round(value).ToString("0") + " units" : "";
    }

    private static async Task<JObject> Info(int area)
    {
        var reply = await ProServer.Ask("/pro/station/info", JsonConvert.SerializeObject(new { Area = area }));
        if (!((bool?)reply["Ok"] ?? false))
        {
            Plugin.LogError("Station " + area + " info failed: " + reply["Error"]);
            return null;
        }

        return reply;
    }

    /// <summary>The frames of the four pictures of the "Stations" menu entry: motor, fuel tank, water filter, bitcoin (green: fine / collectable, red: something is missing, none: nothing to say).</summary>
    public static async Task<Color?[]> Frames()
    {
        var frames = new Color?[4];
        try
        {
            var green = new Color32(120, 205, 120, 255);
            var red = new Color32(215, 85, 75, 255);
            var gen = await Info(Generator);
            var generatorOn = gen != null && (int)gen["Level"] > 0 && ((bool?)gen["Active"] ?? false);
            if (gen != null && (int)gen["Level"] > 0)
            {
                var fuel = ((double?)gen["Seconds"] ?? 0) > 0;
                frames[0] = generatorOn && fuel ? green : red;
                frames[1] = fuel ? green : red;
            }

            var water = await Info(Water);
            if (water != null && (int)water["Level"] > 0)
            {
                frames[2] = ((double?)water["Seconds"] ?? 0) <= 0 ? red : ((int?)water["Ready"] ?? 0) > 0 ? green : (Color?)null;
            }

            var coin = await Info(Bitcoin);
            if (coin != null && (int)coin["Level"] > 0)
            {
                var cards = (coin["Slots"] as JArray ?? new JArray()).Count(x => !string.IsNullOrEmpty((string)x["Tpl"]));
                frames[3] = ((int?)coin["Ready"] ?? 0) > 0 ? green : cards <= 0 || !generatorOn ? red : (Color?)null;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Station frames failed: " + e.Message);
        }

        return frames;
    }

    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return null;
            }

            Plugin.PushRules();
            var infos = new Dictionary<int, JObject>();
            foreach (var station in All)
            {
                var info = await Info(station.Area);
                if (info != null && (int)info["Level"] > 0) // only stations that are built
                {
                    infos[station.Area] = info;
                }
            }

            var generatorOn = infos.TryGetValue(Generator, out var gen) && ((bool?)gen["Active"] ?? false);
            var powered = generatorOn && ((double?)gen["Seconds"] ?? 0) > 0;
            var groups = new List<MessagesPanel.Group>();
            // no overview of the stations any more (author 2026-11-27): the hideout menu shows them as tiles
            if (infos.Count == 0)
            {
                NotificationGate.Warn("None of these stations is built in your hideout yet.");
                return null;
            }

            foreach (var station in All.Where(x => infos.ContainsKey(x.Area)))
            {
                groups.AddRange(Build(station, infos[station.Area], player, generatorOn));
            }

            // how fuel and filters get on the wishlist (author 2026-11-29): under every station
            foreach (var group in groups)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = StockWindow.Hint, Good = true });
            }

            return HideoutHub.Filter(groups, g => g.Key.StartsWith("station") && int.TryParse(g.Key.Substring(7), out var number) ? number : (int?)null);
        }
        catch (Exception e)
        {
            Plugin.LogError("Reading the stations failed: " + e);
            NotificationGate.Warn("Could not read the stations, see log.");
            return null;
        }
    }

    private static string Pretty(string name)
    {
        var text = System.Text.RegularExpressions.Regex.Replace(name ?? "", "(?<=[a-z])(?=[A-Z])", " ");
        return text.Length > 0 ? text.Substring(0, 1).ToUpperInvariant() + text.Substring(1).ToLowerInvariant() : text;
    }

    // bonuses that are percentages (the table already holds the percent); regeneration is per hour; everything else is the plain number
    private static readonly HashSet<string> Shares = new HashSet<string>
    {
        "DebuffEndDelay", "ScavCooldownTimer", "SkillGroupLevelingBoost", "ExperienceRate", "InsuranceReturnTime", "RagfairCommission",
        "FuelConsumption", "QuestMoneyReward", "RepairArmorBonus", "RepairWeaponBonus", "ReceiveItemBonus", "UnlockWeaponModification"
    };

    internal static string Bonus(string type, string skill, double value)
    {
        if (type.StartsWith("Unlock", StringComparison.Ordinal))
        {
            return Pretty(type);
        }

        var name = Pretty(type) + (string.IsNullOrEmpty(skill) ? "" : " (" + Pretty(skill) + ")");
        var sign = value > 0 ? "+" : "";
        if (Shares.Contains(type))
        {
            return name + ": " + sign + Math.Round(value, 2) + " %";
        }

        if (type.EndsWith("Regeneration"))
        {
            return name + ": " + sign + Math.Round(value, 2) + " per hour";
        }

        return name + ": " + sign + Math.Round(value, 2);
    }

    /// <summary>A short overview of everything built: level, and for the stations that need power whether the generator gives it.</summary>
    private static async Task<MessagesPanel.Group> Overview(bool powered, bool generatorBuilt)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/station/overview");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Station overview failed: " + reply["Error"]);
                return null;
            }

            var group = new MessagesPanel.Group { Key = "overview", Name = "Overview" };
            foreach (var entry in (reply["Areas"] as JArray ?? new JArray()).OrderBy(x => (string)x["Name"]))
            {
                var needs = (bool?)entry["NeedsPower"] ?? false;
                var max = (int?)entry["MaxLevel"] ?? 0;
                var label = Pretty((string)entry["Name"]) + "  LV " + (int)entry["Level"] + (max > 0 ? "/" + max : "");
                string note;
                var good = true;
                var on = (bool?)entry["Active"] ?? true;
                var areaId = (int)entry["Area"];
                if (!needs)
                {
                    note = "no power needed";
                }
                else if (!on)
                {
                    good = false;
                    note = "switched off";
                }
                else if (powered)
                {
                    note = "needs power: running";
                }
                else
                {
                    good = false;
                    note = generatorBuilt ? "needs power: generator off or out of fuel" : "needs power: no generator";
                }

                var row = new MessagesPanel.Row { Label = label + "   (" + note + ")", Good = good, Note = "Built" };
                if (needs && areaId != Generator)
                {
                    row.Verb = on ? "SWITCH OFF" : "SWITCH ON";
                    row.NoBulk = true;
                    row.Act = () => Post("station/switch", new { Area = areaId, On = !on }, Pretty((string)entry["Name"]) + " is " + (on ? "off." : "on."), "Could not switch the station");
                }

                group.Rows.Add(row);
                foreach (var bonus in entry["Bonuses"] as JArray ?? new JArray())
                {
                    if (Math.Abs((double)bonus["Value"]) < 1e-9)
                    {
                        continue; // +0 / 0 is an empty effect
                    }

                    group.Rows.Add(new MessagesPanel.Row { Label = "    " + Bonus((string)bonus["Type"], (string)bonus["Skill"], (double)bonus["Value"]), Good = true, Note = "Effects" });
                }
            }

            return group.Rows.Count > 0 ? group : null;
        }
        catch (Exception e)
        {
            Plugin.LogError("Station overview failed: " + e.Message);
            return null;
        }
    }

    private static IEnumerable<MessagesPanel.Group> Build(Station station, JObject reply, Player player, bool generatorOn)
    {
        var area = station.Area;
        var level = (int)reply["Level"];
        var active = (bool?)reply["Active"] ?? false;
        var seconds = (double?)reply["Seconds"] ?? 0;
        var ready = (int?)reply["Ready"] ?? 0;
        var readyRecipe = (string)reply["ReadyRecipe"];
        var next = (double?)reply["NextSeconds"] ?? 0;
        var slots = reply["Slots"] as JArray ?? new JArray();
        var free = slots.Any(x => string.IsNullOrEmpty((string)x["Tpl"]));
        var filled = slots.Count(x => !string.IsNullOrEmpty((string)x["Tpl"]));

        var status = new MessagesPanel.Group
        {
            Key = "station" + area,
            Name = station.Title + "  LV " + level,
        };

        var green = new Color32(120, 205, 120, 255);
        var red = new Color32(215, 85, 75, 255);
        if (area == Generator)
        {
            status.Frame = active && seconds > 0 ? green : red;
            status.Tint = active ? new Color32(120, 205, 120, 255) : (Color?)null;
            status.Rows.Add(new MessagesPanel.Row { Label = active ? "Running" : "Switched off", Good = active, Note = "Status" });
            status.Rows.Add(new MessagesPanel.Row
            {
                Label = seconds <= 0 ? "No fuel" : "Fuel lasts about " + Duration(seconds) + " (real time" + (active ? "" : ", once switched on") + ")",
                Good = seconds > 0,
                Note = "Status"
            });
            status.ActionLabel = active ? "SWITCH OFF" : "SWITCH ON";
            status.Action = () => Toggle(!active);
        }
        else
        {
            if (!generatorOn)
            {
                status.Rows.Add(new MessagesPanel.Row
                {
                    Label = area == Water ? "The generator is switched off: the water collector still works, but more than 14 times slower." : "The generator is switched off, this station does not work" + (area == Air ? " and the filters do not wear." : "."),
                    Good = area == Water,
                    Note = "Status"
                });
            }

            if (area == Water)
            {
                status.Frame = seconds <= 0 ? red : ready > 0 ? green : (Color?)null;
                status.Rows.Add(new MessagesPanel.Row
                {
                    Label = seconds <= 0 ? "No filter inserted" : generatorOn ? "Filters last about " + Duration(seconds) + " (real time, one after another)" : "Filters inserted: " + Duration(seconds) + " of filter time with power",
                    Good = seconds > 0,
                    Note = "Status"
                });
                status.Rows.Add(new MessagesPanel.Row
                {
                    Label = ready + " pure water ready" + (next > 0 ? ", the next one in about " + Duration(next) + RealTime.Note(next) : ""),
                    Good = ready > 0,
                    Note = "Status",
                    Verb = "COLLECT",
                    NoBulk = true,
                    Act = ready > 0 ? () => Collect(readyRecipe) : (Func<Task<bool>>)null
                });
            }

            if (area == Air)
            {
                status.Frame = seconds <= 0 || !generatorOn ? red : green;
                status.Rows.Add(new MessagesPanel.Row
                {
                    Label = seconds <= 0 ? "No filter inserted" : generatorOn ? "Filters last about " + Duration(seconds) + " (real time, one after another)" : "Filters inserted: " + Duration(seconds) + " of filter time (they do not wear without power)",
                    Good = seconds > 0,
                    Note = "Status"
                });
            }

            if (area == Bitcoin)
            {
                status.Frame = ready > 0 ? green : filled <= 0 || !generatorOn ? red : (Color?)null;
                status.Rows.Add(new MessagesPanel.Row
                {
                    Label = filled + " graphics cards inserted, " + ready + (ready == 1 ? " bitcoin" : " bitcoins") + " ready" + (next > 0 ? ", the next one in about " + Duration(next) + RealTime.Note(next) : ""),
                    Good = filled > 0,
                    Note = "Status",
                    Verb = "COLLECT",
                    NoBulk = true,
                    Act = ready > 0 ? () => Collect(readyRecipe) : (Func<Task<bool>>)null
                });
            }
        }

        // what is inserted, each with its unload
        foreach (var slot in slots.Where(x => !string.IsNullOrEmpty((string)x["Tpl"])))
        {
            var tpl = (string)slot["Tpl"];
            var item = ItemTile.FromTpl(tpl);
            var index = (int)slot["Index"];
            status.Rows.Add(new MessagesPanel.Row
            {
                Item = item,
                Label = "Slot " + ((int)slot["Index"] + 1) + ": " + (item != null ? item.ShortName.Localized() : tpl) + Amount((double)slot["Value"]),
                Note = "Inserted",
                Verb = "UNLOAD",
                NoBulk = true,
                Good = true,
                Act = () => Unload(area, index)
            });
        }

        // what can be inserted into the empty slots
        var empty = slots.Count - filled;
        if (area == Water && level < 3)
        {
            // pure water, which uses the filters, only exists from level 3
            empty = 0;
        }

        var heading = empty > 0 ? empty + (empty == 1 ? " slot is empty, you can insert" : " slots are empty, you can insert") : "All slots are full";
        if (empty > 0)
        {
            var accepted = new HashSet<string>((reply["FuelTpls"] as JArray ?? new JArray()).Select(x => (string)x));
            var any = false;
            // identical tanks (same kind, same fill) are one line with their number (author 2026-11-28: the count could not be seen, the fill level of the picture sits where the number is)
            foreach (var group in (reply["Fuel"] as JArray ?? new JArray()).GroupBy(e => (string)e["Tpl"] + "|" + ((double)e["Value"]).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))
            {
                var entry = group.First();
                var count = group.Count();
                var id = (string)entry["Id"];
                var item = ItemTile.FromTpl((string)entry["Tpl"]);
                any = true;
                status.Rows.Add(new MessagesPanel.Row
                {
                    Item = item,
                    Label = (item != null ? item.ShortName.Localized() : (string)entry["Tpl"]) + Amount((double)entry["Value"]) + (count > 1 ? "   x" + count : "") + "  (stash)",
                    Note = heading,
                    Act = () => LoadStash(area, id)
                });
            }

            foreach (var (item, container) in LocalTrade.SendableItems(player).Where(x => accepted.Contains(x.Item.TemplateId)))
            {
                var it = item;
                any = true;
                status.Rows.Add(new MessagesPanel.Row
                {
                    Item = it,
                    Label = it.ShortName.Localized() + ItemFill.Text(it) + "  (" + container + ")",
                    Note = heading,
                    Act = () => LoadCarried(area, it)
                });
            }

            if (!any)
            {
                status.Rows.Add(new MessagesPanel.Row { Label = "You have no " + station.Noun + "s in the stash or on you.", Good = false, Note = heading });
            }
        }
        else
        {
            status.Rows.Add(new MessagesPanel.Row
            {
                Label = area == Water && level < 3 ? "Pure water, which uses filters, needs level 3. Filters are of no use before." : "All slots are full.",
                Good = false,
                Note = area == Water && level < 3 ? "Filters" : heading
            });
        }

        yield return status;
    }

    private static async Task<bool> Post(string route, object body, string done, string failed)
    {
        try
        {
            var reply = await ProServer.Ask("/pro/" + route, JsonConvert.SerializeObject(body));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError(route + " failed: " + reply["Error"]);
                NotificationGate.Warn(failed + ": " + reply["Error"]);
                return false;
            }

            SkillSync.Apply(reply);
            if (route == "generator/toggle" || route == "station/switch")
            {
                StationLevels.Invalidate(); // the rates of the regeneration and the menus are read again at once
            }

            if (!string.IsNullOrEmpty(done))
            {
                NotificationGate.Message(done);
            }

            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError(route + " failed: " + e);
            NotificationGate.Warn(failed + ", see log.");
            return false;
        }
    }

    private static Task<bool> Toggle(bool on)
    {
        return Post("generator/toggle", new { On = on }, "The generator is " + (on ? "on." : "off."), "Could not switch the generator");
    }

    private static Task<bool> Collect(string recipe)
    {
        return Post("station/collect", new { Recipe = recipe }, "It is in your stash.", "Could not collect");
    }

    private static Task<bool> Unload(int area, int index)
    {
        return Post("generator/unload", new { Area = area, Index = index }, "The item is in your stash.", "Could not unload");
    }

    private static Task<bool> LoadStash(int area, string id)
    {
        return Post("generator/load", new { Area = area, StashId = id }, "Loaded.", "Could not load");
    }

    private static async Task<bool> LoadCarried(int area, Item item)
    {
        var guarded = false;
        (Item Item, float Amount) takenOff = (null, 0f);
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return false;
            }

            StatsGuard.Begin(player.Profile);
            guarded = true;
            // one a slot (author 2026-12-12): of a stack one is taken, of a stack of uses one full one is taken off and sent as a new item, the rest stays on you
            var flat = JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(new[] { item }).ToJson());
            var root = (JObject)flat[0];
            root["upd"] ??= new JObject();
            root["upd"]["StackObjectsCount"] = 1;
            if (VStash.TakeOneFull(item, out var full))
            {
                root["_id"] = MongoID.Generate().ToString();
                root["upd"]["Resource"] = new JObject { ["Value"] = full };
                takenOff = (item, full);
            }
            else if (!await LocalTrade.TakeForServer(player, item, 1))
            {
                NotificationGate.Warn("Could not take the item out of your inventory.");
                return false;
            }

            var body = new JObject { ["Area"] = area, ["Items"] = flat };
            var reply = await ProServer.Ask("/pro/generator/load", body.ToString(Formatting.None));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Station load failed: " + reply["Error"]);
                if (takenOff.Item != null)
                {
                    VStash.GiveBackFull(takenOff.Item, takenOff.Amount);
                }
                else
                {
                    await LocalTrade.Give(player, item); // put it back
                }
                NotificationGate.Warn("Could not load: " + reply["Error"]);
                return false;
            }

            NotificationGate.Message("Loaded.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Loading the station failed: " + e);
            NotificationGate.Warn("Could not load, see log.");
            return false;
        }
        finally
        {
            if (guarded)
            {
                StatsGuard.Revert();
                StatsGuard.End();
            }
        }
    }
}
