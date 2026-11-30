using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The weapon stands and the place of fame (trophies, dog tags) from inside a raid: one entry per slot, what is in it with TAKE OUT,
/// and for an empty slot the stash items it accepts with PLACE.
/// </summary>
public static class StandsWindow
{
    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("STANDS", "STANDS", "PLACE", groups, Load, false);
    }

    private static string AreaName(int area)
    {
        return area == 24 || area == 25 ? "Weapon rack" : area == 16 ? "Place of fame" : area == 26 ? "Gear rack" : "Stand " + area;
    }

    private static string Pretty(string slot)
    {
        var spaced = Regex.Replace(slot.Replace('_', ' '), "([a-z])([A-Z0-9])", "$1 $2");
        return spaced.Length == 0 ? slot : char.ToUpperInvariant(spaced[0]) + spaced.Substring(1);
    }

    private static Item Make(string tpl, int count)
    {
        try
        {
            var item = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
            if (count > 1)
            {
                item.StackObjectsCount = count;
            }

            return item;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stands: no item for " + tpl + ": " + e.Message);
            return null;
        }
    }

    /// <summary>"  lvl 42 Name" for a dog tag item the player carries (read from its component), else "".</summary>
    private static string TagText(Item item)
    {
        try
        {
            foreach (var component in item.Components)
            {
                if (component == null || component.GetType().Name != "DogtagComponent")
                {
                    continue;
                }

                var type = component.GetType();
                var level = type.GetProperty("Level")?.GetValue(component) ?? type.GetField("Level")?.GetValue(component);
                var nick = type.GetProperty("Nickname")?.GetValue(component) ?? type.GetField("Nickname")?.GetValue(component);
                return "  lvl " + level + (string.IsNullOrEmpty(nick?.ToString()) ? "" : " " + Shorten(nick.ToString()));
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Dog tag level: " + e.Message);
        }

        return "";
    }

    /// <summary>A name that is too long for the row ends with "...".</summary>
    private static string Shorten(string text, int max = 16)
    {
        return string.IsNullOrEmpty(text) || text.Length <= max ? text : text.Substring(0, max - 1).TrimEnd() + "...";
    }

    private static string Describe(JToken entry, Item item)
    {
        var count = (int)entry["Count"];
        var inside = (int)entry["Inside"];
        var name = item != null ? item.ShortName.Localized() : (string)entry["Tpl"];
        var holder = (string)entry["InTpl"];
        var holderItem = string.IsNullOrEmpty(holder) ? null : Make(holder, 1);
        var level = (int?)entry["Level"] ?? 0;
        var tag = level > 0 ? "  lvl " + level + (string.IsNullOrEmpty((string)entry["Nick"]) ? "" : " " + Shorten((string)entry["Nick"])) : "";
        return name + tag + (count > 1 ? "  x" + count : "") + (inside > 0 ? "  (+" + inside + " parts/contents)" : "")
            + (holderItem != null ? "  (in " + holderItem.ShortName.Localized() + ")" : "");
    }

    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            if (GamePlayerOwner.MyPlayer == null)
            {
                return null;
            }

            var carried = LocalTrade.CarriedAll(GamePlayerOwner.MyPlayer);
            var byId = new Dictionary<string, Item>();
            foreach (var c in carried)
            {
                byId[c.Id.ToString()] = c;
            }

            var ask = new JObject { ["Carried"] = new JArray(carried.Select(c => new JObject { ["Id"] = c.Id.ToString(), ["Tpl"] = c.TemplateId.ToString() })) };
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/stands/info", ask.ToString(Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Stands failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the stands.");
                return null;
            }

            var table = reply["Items"] as JObject ?? new JObject();
            var groups = new List<MessagesPanel.Group>();
            foreach (var area in reply["Areas"] as JArray ?? new JArray())
            {
                var number = (int)area["Area"];
                if (!(area["Slots"] as JArray ?? new JArray()).Any())
                {
                    groups.Add(new MessagesPanel.Group
                    {
                        Key = number + "|none",
                        Name = AreaName(number),
                        Rows = { new MessagesPanel.Row { Label = "This station has no slots in the item database (container " + (string)area["Container"] + ").", Good = false } }
                    });
                    continue;
                }

                var slots = area["Slots"] as JArray ?? new JArray();
                foreach (var slot in slots)
                {
                    var name = (string)slot["Name"];
                    var isGrid = (bool?)slot["Grid"] ?? false;
                    var group = new MessagesPanel.Group
                    {
                        Key = number + "|" + name,
                        Name = isGrid && slots.Count == 1 ? AreaName(number) : AreaName(number) + " - " + (name.Contains("/") ? "Mannequin " + new string(name.Substring(0, name.IndexOf('/')).Where(char.IsDigit).ToArray()) + ": " + Pretty(name.Substring(name.IndexOf('/') + 1)) : Pretty(name))
                    };
                    var heldList = slot["Held"] as JArray ?? new JArray();
                    foreach (var held in heldList)
                    {
                        var item = Make((string)held["Tpl"], (int)held["Count"]);
                        var heldId = (string)held["Id"];
                        group.Frame = new Color32(120, 205, 120, 255);
                        group.Rows.Add(new MessagesPanel.Row
                        {
                            Item = item,
                            Label = Describe(held, item) + "  (placed)",
                            Verb = "TAKE OUT",
                            NoBulk = true,
                            Act = () => Take(number, name, isGrid ? heldId : "", item != null ? item.ShortName.Localized() : (string)held["Tpl"])
                        });
                    }

                    if (isGrid || heldList.Count == 0)
                    {
                        var any = false;
                        foreach (var id in slot["Candidates"] as JArray ?? new JArray())
                        {
                            var entry = table[(string)id];
                            if (entry == null)
                            {
                                continue;
                            }

                            var item = Make((string)entry["Tpl"], (int)entry["Count"]);
                            var rid = (string)id;
                            any = true;
                            group.Rows.Add(new MessagesPanel.Row
                            {
                                Item = item,
                                Label = Describe(entry, item),
                                Verb = "PLACE",
                                NoBulk = true,
                                Act = () => Put(number, name, rid, item != null ? item.ShortName.Localized() : (string)entry["Tpl"])
                            });
                        }

                        foreach (var id in slot["Fits"] as JArray ?? new JArray())
                        {
                            if (!byId.TryGetValue((string)id, out var carriedItem))
                            {
                                continue;
                            }

                            any = true;
                            var shown = carriedItem.ShortName.Localized();
                            group.Rows.Add(new MessagesPanel.Row
                            {
                                Item = carriedItem,
                                Label = shown + TagText(carriedItem) + (carriedItem.StackObjectsCount > 1 ? "  x" + carriedItem.StackObjectsCount : "") + "  (on you)",
                                Verb = "PLACE",
                                NoBulk = true,
                                Act = () => PutCarried(number, name, carriedItem, shown)
                            });
                        }

                        if (!any && heldList.Count == 0)
                        {
                            group.Rows.Add(new MessagesPanel.Row { Label = "Empty. Nothing in the stash or on you fits.", Good = false });
                        }
                    }

                    groups.Add(group);
                }
            }

            if (groups.Count == 0)
            {
                groups.Add(new MessagesPanel.Group
                {
                    Name = "No stand",
                    Rows = { new MessagesPanel.Row { Label = "None of the weapon racks or the place of fame is built in your hideout yet.", Good = false } }
                });
            }

            return HideoutHub.Filter(groups, g => int.TryParse(g.Key.Split('|')[0], out var number) ? number : (int?)null);
        }
        catch (Exception e)
        {
            Plugin.LogError("Reading the stands failed: " + e);
            NotificationGate.Warn("Could not read the stands, see log.");
            return null;
        }
    }

    private static async Task<bool> Post(string route, object body, string failed)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/stands/" + route, JsonConvert.SerializeObject(body)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Stands " + route + " failed: " + reply["Error"]);
                NotificationGate.Warn(failed + ": " + reply["Error"]);
                return false;
            }

            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Stands " + route + " failed: " + e);
            NotificationGate.Warn(failed + ", see log.");
            return false;
        }
    }

    private static async Task<bool> PutCarried(int area, string slot, Item item, string name)
    {
        var guarded = false;
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return false;
            }

            StatsGuard.Begin(player.Profile);
            guarded = true;
            var flat = JArray.Parse(Singleton<ItemFactory>.Instance.TreeToFlatItems(new[] { item }).ToJson());
            // a place on a stand holds ONE piece (author 2026-11-28: the whole stack was used up): only one is taken and sent, the rest of the stack stays in the inventory
            var wholeStack = item.StackObjectsCount;
            var count = 1;
            if (flat.Count > 0 && flat[0] is JObject rootToken)
            {
                var upd = rootToken["upd"] as JObject;
                if (upd == null)
                {
                    upd = new JObject();
                    rootToken["upd"] = upd;
                }

                upd["StackObjectsCount"] = 1;
            }

            if (!await LocalTrade.TakeForServer(player, item, count))
            {
                NotificationGate.Warn("Could not take " + name + " out of your inventory.");
                return false;
            }

            var body = new JObject { ["Area"] = area, ["Slot"] = slot, ["Items"] = flat };
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/stands/put", body.ToString(Formatting.None)));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Stands put (carried) failed: " + reply["Error"]);
                if (wholeStack > 1)
                {
                    item.StackObjectsCount += 1; // one piece was split off: it goes back onto the stack that is still there
                    item.RaiseRefreshEvent(false, false);
                }
                else
                {
                    await LocalTrade.Give(player, item); // put it back
                }
                NotificationGate.Warn("Could not place " + name + ": " + reply["Error"]);
                return false;
            }

            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Placing a carried item failed: " + e);
            NotificationGate.Warn("Could not place " + name + ", see log.");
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

    private static Task<bool> Put(int area, string slot, string id, string name) => Post("put", new { Area = area, Slot = slot, Id = id }, "Could not place " + name);

    private static Task<bool> Take(int area, string slot, string id, string name) => Post("take", new { Area = area, Slot = slot, Id = id }, "Could not take " + name + " out");
}
