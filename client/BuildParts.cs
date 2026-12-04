using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using EFT.UI;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;

namespace Professional;

/// <summary>
/// "Build parts" (TODO 15, author 2026-11-26): the weapon builds saved with a name that starts with WISH (always) or QUEST (while a quest in progress asks for that weapon) and the weapon quests
/// in progress, with every part and where it lies: stash, a container, another weapon (it can be taken off), a rented stash, the mail, or carried. What is missing goes on the wishlist
/// (the server lists it with the needs, <see cref="WishlistSync"/>).
/// </summary>
internal static class BuildParts
{
    internal static async Task Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("GUNSMITH HELPER", "BUILDS", "", groups, Load, false);
    }

    private static Item Make(string tpl)
    {
        try
        {
            return Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), tpl, null);
        }
        catch (Exception)
        {
            return null;
        }
    }

    internal static string NameOf(string tpl)
    {
        var item = Make(tpl);
        return item != null ? item.ShortName.Localized() : tpl;
    }

    internal static string Places(JArray places, int carried)
    {
        var parts = new List<string>();
        if (carried > 0)
        {
            parts.Add(carried + " carried");
        }

        foreach (var place in places)
        {
            var count = (int?)place["Count"] ?? 1;
            var reference = (string)place["Ref"] ?? "";
            string where;
            switch ((string)place["Kind"])
            {
                case "stash":
                    where = "in the stash";
                    break;
                case "container":
                    where = "in " + NameOf(reference);
                    break;
                case "weapon":
                    where = "on " + NameOf(reference) + " (can be taken off)";
                    break;
                case "rent":
                    where = "in the stash of " + ZoneService.TraderName(reference);
                    break;
                case "mail":
                    where = "in the mail from " + ZoneService.TraderName(reference);
                    break;
                default:
                    where = "somewhere";
                    break;
            }

            parts.Add(count + " " + where);
        }

        return parts.Count == 0 ? "not found" : string.Join(", ", parts);
    }

    private static MessagesPanel.Row PartRow(JToken part, Dictionary<string, int> carried)
    {
        var tpl = (string)part["Tpl"];
        var need = (int)part["Need"];
        carried.TryGetValue(tpl, out var inHands);
        var have = (int)part["Have"] + inHands;
        return new MessagesPanel.Row
        {
            Item = Make(tpl),
            Label = NameOf(tpl) + "   " + Math.Min(have, need) + "/" + need,
            Note = Places(part["Places"] as JArray ?? new JArray(), inHands),
            Good = have >= need,
            NoBulk = true,
        };
    }

    private static async Task<bool> WishWeapon(string questId, bool on)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/weaponwish", Newtonsoft.Json.JsonConvert.SerializeObject(new { Quest = questId, On = on })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "Could not change the wishlist.");
                return false;
            }

            NotificationGate.Message(on ? "The base weapon is on the wishlist." : "The base weapon is off the wishlist.");
            _ = WishlistSync.Run(false);
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Gunsmith helper (wish): " + e.Message);
            return false;
        }
    }

    // the entry in the menu shows when the first weapon quest (or a WISH/QUEST build) is there (author 2026-11-28)
    internal static bool Visible { get; private set; }
    private static float _nextVisible;

    internal static async void RefreshVisible()
    {
        if (UnityEngine.Time.unscaledTime < _nextVisible)
        {
            return;
        }

        _nextVisible = UnityEngine.Time.unscaledTime + 30f;
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/list", "{}"));
            if ((bool?)reply["Ok"] ?? false)
            {
                // only a weapon quest in progress shows the entry (author 2026-11-28: the author makes his own WISH builds in Edit Build, so a build alone does not)
                var show = ((reply["Quests"] as JArray)?.Count ?? 0) > 0;
                if (show != Visible)
                {
                    Visible = show;
                    Plugin.Log("TEST gunsmith helper: the menu entry is " + (show ? "shown (a weapon quest is in progress)" : "hidden") + " - ok.");
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Gunsmith helper (visible): " + e.Message);
        }
    }

    /// <summary>The weapons the quest can mean: the window lists them, one is picked and the server proposes the parts for it.</summary>
    private static async Task<bool> ChooseWeapon(string questId)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/candidates", Newtonsoft.Json.JsonConvert.SerializeObject(new { Quest = questId })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "No weapons found.");
                return false;
            }

            var group = new MessagesPanel.Group { Key = "weapons", Name = "Which weapon?" };
            foreach (var tpl in (reply["Candidates"] as JArray ?? new JArray()).Select(c => (string)c).OrderBy(NameOf))
            {
                var weapon = tpl;
                group.Rows.Add(new MessagesPanel.Row { Item = Make(weapon), Label = NameOf(weapon), Verb = "USE", Good = true, NoBulk = true, Act = () => Propose(questId, weapon) });
            }

            if (group.Rows.Count == 0)
            {
                NotificationGate.Warn("No weapon of that kind is known.");
                return false;
            }

            MessagesPanel.Open("CHOOSE THE WEAPON", "WEAPONS", "USE", new List<MessagesPanel.Group> { group }, null, false);
            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Build parts (weapons): " + e.Message);
            return false;
        }
    }

    private static async Task<bool> Propose(string questId, string weapon)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/propose", Newtonsoft.Json.JsonConvert.SerializeObject(new { Quest = questId, Weapon = weapon })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "The parts list failed.");
                return false;
            }

            var valid = (bool?)reply["Valid"] ?? false;
            NotificationGate.Message(valid ? "Parts list made: the limits hold (estimated). Missing parts are on the wishlist." : "Parts list made, but not all limits are reached (estimated). See the values in the log.");
            foreach (var line in reply["Stats"] as JArray ?? new JArray())
            {
                Plugin.Log("Build proposal: " + (string)line);
            }

            _ = WishlistSync.Run(false);
            MessagesPanel.Close();
            _ = Open();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Build parts (propose): " + e.Message);
            return false;
        }
    }

    // builds the proposed parts onto the base weapon from what lies loose in the stash (author 2026-11-28)
    private static async Task<bool> Assemble(string questId)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/assemble", Newtonsoft.Json.JsonConvert.SerializeObject(new { Quest = questId })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn((string)reply["Error"] ?? "The weapon could not be built.");
                return false;
            }

            var missing = reply["Missing"] as JArray ?? new JArray();
            foreach (var line in missing)
            {
                Plugin.Log("Build weapon: missing " + (string)line);
            }

            var mailed = (int?)reply["Mailed"] ?? 0;
            NotificationGate.Message("Weapon built: " + (int)reply["Attached"] + " part(s) attached, " + (int)reply["Kept"] + " were already right" + (missing.Count > 0 ? ", " + missing.Count + " slot(s) still without a part (see the wishlist)" : "")
                + (mailed > 0 ? ". " + mailed + " part(s) taken off were sent to you as a message." : "."));
            _ = WishlistSync.Run(false);
            MenuStack.Changed();
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Build parts (assemble): " + e.Message);
            return false;
        }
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

            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/builds/list", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Build parts failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the builds.");
                return null;
            }

            var carried = HideoutBuild.Carried(player);
            var groups = new List<MessagesPanel.Group>();
            var quests = reply["Quests"] as JArray ?? new JArray();
            foreach (var quest in quests)
            {
                var group = new MessagesPanel.Group { Key = "q-" + (string)quest["Id"] + "-" + groups.Count, Name = "Quest: " + (string)quest["Name"] };
                foreach (var limit in quest["Limits"] as JArray ?? new JArray())
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "Limit: " + (string)limit, NoBulk = true });
                }

                foreach (var category in quest["Categories"] as JArray ?? new JArray())
                {
                    var id = (string)category;
                    var name = (id + " Name").Localized();
                    group.Rows.Add(new MessagesPanel.Row { Label = "Needs a part of the kind: " + (string.IsNullOrWhiteSpace(name) || name == id + " Name" ? id : name), NoBulk = true });
                }

                var proposed = (bool?)quest["HasProposal"] ?? false;
                var wishWeapon = (bool?)quest["WishWeapon"] ?? true;
                var partIndex = 0;
                foreach (var part in quest["Parts"] as JArray ?? new JArray())
                {
                    var partRow = PartRow(part, carried);
                    if (proposed && partIndex == 0)
                    {
                        // the base weapon: a switch to put it on or off the wishlist, so it can be found (author 2026-11-28)
                        var id = (string)quest["Id"];
                        partRow.Buttons = new List<(string, Func<Task<bool>>)> { (wishWeapon ? "WISHLIST: ON" : "WISHLIST: OFF", () => WishWeapon(id, !wishWeapon)) };
                    }

                    group.Rows.Add(partRow);
                    partIndex++;
                }

                // the parts list that fits (author 2026-11-28): one part per slot with the other parts that fit as options
                var questId = (string)quest["Id"];
                if ((bool?)quest["HasProposal"] ?? false)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "Proposed parts (values estimated from the item data): with one part of a slot the others are not needed", NoBulk = true });
                    foreach (var slot in quest["Groups"] as JArray ?? new JArray())
                    {
                        var options = slot["Options"] as JArray ?? new JArray();
                        var anyHave = options.Any(o => { carried.TryGetValue((string)o["Tpl"], out var inHands); return (int)o["Have"] + inHands >= 1; });
                        var first = (string)options.FirstOrDefault()?["Tpl"];
                        group.Rows.Add(new MessagesPanel.Row
                        {
                            Item = first == null ? null : Make(first),
                            Label = (string)slot["Slot"] + ":  " + string.Join("  |  ", options.Select(o => NameOf((string)o["Tpl"]))),
                            Note = options.Count > 1 ? "pick one of these" : "",
                            Good = anyHave,
                            NoBulk = true,
                        });
                    }

                    group.Rows.Add(new MessagesPanel.Row { Label = "Build the weapon from the parts that lie loose in the stash (parts that do not fit go back to the stash)", Verb = "BUILD", Good = true, NoBulk = true, Act = () => Assemble(questId) });
                    group.Rows.Add(new MessagesPanel.Row { Label = "Propose again with another weapon", Verb = "CHOOSE", Good = true, NoBulk = true, Act = () => ChooseWeapon(questId) });
                }
                else
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "A parts list that fits the limits (and goes on the wishlist)", Verb = "PROPOSE", Good = true, NoBulk = true, Act = () => ChooseWeapon(questId) });
                }

                groups.Add(group);
            }

            var builds = reply["Builds"] as JArray ?? new JArray();
            foreach (var build in builds)
            {
                var parts = build["Parts"] as JArray ?? new JArray();
                var done = parts.Count(p =>
                {
                    carried.TryGetValue((string)p["Tpl"], out var inHands);
                    return (int)p["Have"] + inHands >= (int)p["Need"];
                });
                var group = new MessagesPanel.Group
                {
                    Key = "b-" + (string)build["Id"],
                    Name = (string)build["Name"] + "   " + done + "/" + parts.Count + (done == parts.Count ? "  complete" : ""),
                };
                var quest = (string)build["Quest"];
                if (!string.IsNullOrEmpty(quest))
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "For the quest: " + quest, NoBulk = true });
                }

                foreach (var part in parts.OrderBy(p => (int)p["Have"] >= (int)p["Need"] ? 1 : 0))
                {
                    group.Rows.Add(PartRow(part, carried));
                }

                groups.Add(group);
            }

            if (groups.Count == 0)
            {
                var group = new MessagesPanel.Group { Key = "none", Name = "Builds" };
                group.Rows.Add(new MessagesPanel.Row { Label = "No quest in progress asks for a weapon.", NoBulk = true });
                groups.Add(group);
            }

            Plugin.Log("TEST build parts: " + builds.Count + " build(s), " + quests.Count + " weapon quest(s) shown - ok.");
            return groups;
        }
        catch (Exception e)
        {
            Plugin.LogError("Build parts: " + e);
            NotificationGate.Warn("Build parts failed (see the log).");
            return null;
        }
    }
}