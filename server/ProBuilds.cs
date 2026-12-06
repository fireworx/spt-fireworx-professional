using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

/// <summary>Where a part of a build lies: stash, container, another weapon, a rented stash of a trader, or the mail.</summary>
public sealed class BuildPlace
{
    /// <summary>"stash", "container" (Ref = the container's template), "weapon" (Ref = the weapon's template, the part can be taken off), "rent" (Ref = the trader) or "mail" (Ref = the sender).</summary>
    public string Kind { get; set; } = "";
    public string Ref { get; set; } = "";
    public int Count { get; set; }
}

public sealed class BuildPart
{
    public string Tpl { get; set; } = "";
    public int Need { get; set; }
    public int Have { get; set; }
    public List<BuildPlace> Places { get; set; } = [];
}

public sealed class BuildInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>"WISH" or "QUEST".</summary>
    public string Kind { get; set; } = "";
    /// <summary>The quest a QUEST build belongs to.</summary>
    public string Quest { get; set; } = "";
    public List<BuildPart> Parts { get; set; } = [];
}

/// <summary>A quest in progress that asks for an assembled weapon (condition WeaponAssembly): the weapon, the parts it must contain and the limits of its values.</summary>
/// <summary>A slot of a proposal: the parts that fit it (with one of them the others are not needed).</summary>
public sealed class ProposalGroupInfo
{
    public string Slot { get; set; } = "";
    public List<BuildPart> Options { get; set; } = [];
}

public sealed class WeaponQuest
{
    /// <summary>The slots of the saved proposal of the parts list (with alternatives); empty when there is none.</summary>
    public List<ProposalGroupInfo> Groups { get; set; } = [];
    public bool HasProposal { get; set; }
    /// <summary>With a parts list: whether its base weapon is on the wishlist.</summary>
    public bool WishWeapon { get; set; } = true;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string TraderId { get; set; } = "";
    public List<string> Weapons { get; set; } = [];
    public List<BuildPart> Parts { get; set; } = [];
    public List<string> Categories { get; set; } = [];
    public List<string> Limits { get; set; } = [];
}

public sealed class AssembleResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public int Attached { get; set; }
    public int Kept { get; set; }
    public int Removed { get; set; }
    /// <summary>How many of the parts taken off were sent to the player as a message.</summary>
    public int Mailed { get; set; }
    public List<string> Missing { get; set; } = [];
}

public sealed class BuildsResponse
{
    public bool Ok { get; set; }
    public List<BuildInfo> Builds { get; set; } = [];
    public List<WeaponQuest> Quests { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>
/// Weapon builds as a wish (TODO 15, author 2026-11-26): a saved weapon build whose name starts with WISH (always) or QUEST (while a quest in progress asks for that weapon) puts the parts it lacks
/// on the wishlist. The parts count as there when they lie loose or mounted on another weapon in the stash or its containers, in a rented stash of a trader, or in the mail (the carried
/// inventory is added by the client). Quests in progress with the condition WeaponAssembly (any quest, mods included) are listed with their weapon, parts and limits.
/// </summary>
public static class ProBuilds
{
    /// <summary>The kind of build from its name: the capital word at the start, then the end of the name, a space or a colon.</summary>
    internal static string? KindOf(string? name)
    {
        foreach (var word in new[] { "WISH", "QUEST" })
        {
            if (name != null && name.StartsWith(word, StringComparison.Ordinal) && (name.Length == word.Length || name[word.Length] == ' ' || name[word.Length] == ':'))
            {
                return word;
            }
        }

        return null;
    }

    public static BuildsResponse List(MongoId sessionId, ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, JsonUtil json)
    {
        var response = new BuildsResponse();
        try
        {
            var (builds, weaponQuests) = Collect(sessionId, profiles, quests, json);
            response.Builds = builds;
            response.Quests = weaponQuests;
            response.Ok = true;
            ProLog.Info("TEST builds: " + builds.Count + " build(s) (" + string.Join(", ", builds.Select(b => b.Name + " " + b.Parts.Count(p => p.Have >= p.Need) + "/" + b.Parts.Count)) + "), " + weaponQuests.Count + " weapon quest(s) in progress - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("builds", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    // the parts of a quest that go on the wishlist: its base weapon only when that is switched on
    private static IEnumerable<BuildPart> WantedParts(WeaponQuest q) => q.Parts.Where(p => q.WishWeapon || q.Weapons.Count == 0 || p.Tpl != q.Weapons[0]);

    /// <summary>The parts that are missing for the wishlist (Count = needed, Stash = there on the server); the client counts what is carried.</summary>
    public static List<HideoutCostEntry> Needs(MongoId sessionId, ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, JsonUtil json)
    {
        var (builds, weaponQuests) = Collect(sessionId, profiles, quests, json);
        var need = new Dictionary<string, int>();
        var have = new Dictionary<string, int>();
        foreach (var part in builds.SelectMany(b => b.Parts))
        {
            need[part.Tpl] = (need.TryGetValue(part.Tpl, out var n) ? n : 0) + part.Need;
            have[part.Tpl] = part.Have;
        }

        // the weapon and the parts a quest in progress names are wanted as well (once), also without a build
        foreach (var part in weaponQuests.SelectMany(WantedParts).Concat(weaponQuests.Where(q => q.WishWeapon).SelectMany(q => q.Weapons.Take(1).Select(w => new BuildPart { Tpl = w, Need = 1 }))))
        {
            if (!need.ContainsKey(part.Tpl))
            {
                need[part.Tpl] = part.Need;
            }
        }

        foreach (var part in weaponQuests.SelectMany(WantedParts))
        {
            have[part.Tpl] = part.Have;
        }

        foreach (var quest in weaponQuests)
        {
            if (quest.Weapons.Count > 0 && !have.ContainsKey(quest.Weapons[0]))
            {
                have[quest.Weapons[0]] = 0;
            }
        }

        // the parts of a proposal: a slot that has one of its parts needs no other (author 2026-11-28); a slot with none wants all its options
        foreach (var group in weaponQuests.SelectMany(q => q.Groups))
        {
            if (group.Options.Any(o => o.Have >= 1))
            {
                continue;
            }

            foreach (var option in group.Options)
            {
                if (!need.ContainsKey(option.Tpl))
                {
                    need[option.Tpl] = 1;
                    have[option.Tpl] = option.Have;
                }
            }
        }

        return need.Select(p => new HideoutCostEntry { Tpl = p.Key, Count = p.Value, Stash = have.TryGetValue(p.Key, out var h) ? h : 0 }).ToList();
    }

    /// <summary>The builds and weapon quests one by one for the needs overview: per quest the weapon (when wished) and the parts; per slot of a parts list the part that is there, else the first one.</summary>
    public static List<NeedSource> Sources(MongoId sessionId, ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, JsonUtil json)
    {
        var list = new List<NeedSource>();
        var (builds, weaponQuests) = Collect(sessionId, profiles, quests, json);
        foreach (var build in builds)
        {
            list.Add(new NeedSource { Id = "build-" + build.Id, Name = build.Name, Items = build.Parts.Select(p => new HideoutCostEntry { Tpl = p.Tpl, Count = p.Need, Stash = p.Have }).ToList() });
        }

        foreach (var quest in weaponQuests)
        {
            var items = WantedParts(quest).Select(p => new HideoutCostEntry { Tpl = p.Tpl, Count = p.Need, Stash = p.Have }).ToList();
            foreach (var group in quest.Groups)
            {
                var option = group.Options.FirstOrDefault(o => o.Have >= 1) ?? group.Options.FirstOrDefault();
                if (option != null && !items.Any(i => i.Tpl == option.Tpl))
                {
                    items.Add(new HideoutCostEntry { Tpl = option.Tpl, Count = 1, Stash = option.Have });
                }
            }

            if (items.Count > 0)
            {
                list.Add(new NeedSource { Id = "weapon-" + quest.Id, Name = quest.Name, TraderId = quest.TraderId, Items = items });
            }
        }

        return list;
    }

    internal static (List<BuildInfo> Builds, List<WeaponQuest> Quests) Collect(MongoId sessionId, ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, JsonUtil json)
    {
        var builds = new List<BuildInfo>();
        var weaponQuests = new List<WeaponQuest>();
        var pmc = profiles.GetPmcProfile(sessionId);
        var full = profiles.GetFullProfile(sessionId);
        if (pmc == null)
        {
            return (builds, weaponQuests);
        }

        // quests in progress that want a weapon
        var progress = (ProHideout.Prop(pmc, "Quests") as System.Collections.IEnumerable)?.Cast<object>().ToList() ?? [];
        foreach (var (quest, state, _) in ProQuests.AllQuests(sessionId, pmc, quests))
        {
            if (!ProQuestTrack.Tracked(sessionId, quest.Id.ToString()))
            {
                continue;
            }

            if (state != "Started")
            {
                continue;
            }

            var mine = progress.FirstOrDefault(q => (ProHideout.Prop(q, "QId") ?? ProHideout.Prop(q, "Qid"))?.ToString() == quest.Id.ToString());
            var done = (ProHideout.Prop(mine, "CompletedConditions") as System.Collections.IEnumerable)?.Cast<object>().Select(x => x.ToString()).ToHashSet() ?? [];
            foreach (var condition in quest.Conditions?.AvailableForFinish ?? [])
            {
                if (condition.ConditionType != "WeaponAssembly" || done.Contains(condition.Id.ToString()))
                {
                    continue;
                }

                var weapons = new List<string>();
                if (condition.Target != null)
                {
                    if (condition.Target.IsList)
                    {
                        weapons.AddRange(condition.Target.List ?? []);
                    }
                    else if (condition.Target.Item != null)
                    {
                        weapons.Add(condition.Target.Item);
                    }
                }

                weaponQuests.Add(new WeaponQuest
                {
                    Id = quest.Id.ToString(),
                    Name = quest.QuestName ?? quest.Id.ToString(),
                    TraderId = quest.TraderId.ToString(),
                    Weapons = weapons,
                    Parts = (condition.ContainsItems ?? []).GroupBy(x => x).Select(g => new BuildPart { Tpl = g.Key, Need = g.Count() }).ToList(),
                    Categories = condition.HasItemFromCategory ?? [],
                    Limits = Limits(condition),
                });
            }
        }

        // the saved builds with a WISH or QUEST name
        foreach (var build in full?.UserBuildData?.WeaponBuilds ?? [])
        {
            var kind = KindOf(build.Name);
            if (kind == null || build.Items == null || build.Items.Count == 0)
            {
                continue;
            }

            var rootTpl = build.Items.FirstOrDefault(i => i.Id == build.Root)?.Template.ToString();
            WeaponQuest? quest = null;
            if (kind == "QUEST")
            {
                quest = rootTpl == null ? null : weaponQuests.FirstOrDefault(w => w.Weapons.Contains(rootTpl));
                if (quest == null)
                {
                    continue; // no quest in progress asks for this weapon: the build is not wished now
                }
            }

            builds.Add(new BuildInfo
            {
                Id = build.Id.ToString(),
                Name = build.Name ?? "",
                Kind = kind,
                Quest = quest?.Name ?? "",
                Parts = build.Items.GroupBy(i => i.Template.ToString()).Select(g => new BuildPart { Tpl = g.Key, Need = g.Count() }).ToList(),
            });
        }

        // the saved proposals (parts lists with alternatives): their weapon replaces the weapon of the quest, their parts are wanted
        var proposals = ProBuildSolver.Load(pmc);
        foreach (var quest in weaponQuests)
        {
            if (proposals.TryGetValue(quest.Id, out var proposal) && proposal.Groups.Count > 0)
            {
                quest.HasProposal = true;
                quest.WishWeapon = proposal.WishWeapon;
                quest.Weapons = [proposal.Weapon];
                quest.Groups = proposal.Groups.Select(g => new ProposalGroupInfo { Slot = g.Slot, Options = g.Options.Select(o => new BuildPart { Tpl = o, Need = 1 }).ToList() }).ToList();
            }
        }

        var wanted = builds.SelectMany(b => b.Parts).Concat(weaponQuests.SelectMany(q => q.Parts)).Select(p => p.Tpl).Concat(weaponQuests.SelectMany(q => q.Weapons)).Concat(weaponQuests.SelectMany(q => q.Groups.SelectMany(g => g.Options.Select(o => o.Tpl)))).ToHashSet();
        var found = Locate(pmc, full, json, wanted);
        foreach (var option in weaponQuests.SelectMany(q => q.Groups).SelectMany(g => g.Options))
        {
            option.Places = found.TryGetValue(option.Tpl, out var places) ? places.Select(p => new BuildPlace { Kind = p.Kind, Ref = p.Ref, Count = p.Count }).ToList() : [];
            option.Have = option.Places.Sum(p => p.Count);
        }

        foreach (var part in builds.SelectMany(b => b.Parts).Concat(weaponQuests.SelectMany(q => q.Parts)))
        {
            part.Places = found.TryGetValue(part.Tpl, out var places) ? places.Select(p => new BuildPlace { Kind = p.Kind, Ref = p.Ref, Count = p.Count }).ToList() : [];
            part.Have = part.Places.Sum(p => p.Count);
        }

        // the weapon of a quest as a part of its own (so the client can show where it lies)
        foreach (var quest in weaponQuests)
        {
            foreach (var weapon in quest.Weapons.Take(1))
            {
                var places = found.TryGetValue(weapon, out var list) ? list : [];
                quest.Parts.Insert(0, new BuildPart { Tpl = weapon, Need = 1, Places = places.Select(p => new BuildPlace { Kind = p.Kind, Ref = p.Ref, Count = p.Count }).ToList(), Have = places.Sum(p => p.Count) });
            }
        }

        return (builds, weaponQuests);
    }

    /// <summary>
    /// Builds the proposed parts onto the base weapon (author 2026-11-28): the weapon is a loose one of the stash (the one with the fewest parts), every slot of the proposal gets one of its parts
    /// that lies loose in the stash or a container (a part that is already there and fits stays, one that does not fit goes back to the stash). What is missing is reported.
    /// </summary>
    public static AssembleResponse Assemble(MongoId sessionId, ProposeRequest request, ProfileHelper profiles, IServiceProvider services, SPTarkov.Server.Core.Services.Commerce.MailSendService mail)
    {
        var response = new AssembleResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            var stashRoot = pmc?.Inventory?.Stash?.ToString();
            if (pmc == null || items == null || stashRoot == null || !ProBuildSolver.Load(pmc).TryGetValue(request.Quest, out var proposal) || proposal.Groups.Count == 0)
            {
                response.Error = "There is no parts list for this quest.";
                return response;
            }

            bool Loose(Item i) => i.ParentId == stashRoot || i.Location != null;
            int Children(string id) => items.Count(x => x.ParentId == id);

            var inStash = ProHideout.StashItems(pmc);
            var weapon = inStash.Where(i => i.Template.ToString() == proposal.Weapon && Loose(i)).OrderBy(i => Children(i.Id.ToString())).FirstOrDefault();
            if (weapon == null)
            {
                response.Error = "The weapon is not loose in the stash.";
                return response;
            }

            var weaponId = weapon.Id.ToString();
            Item? Child(string parent, string slot) => items.FirstOrDefault(x => x.ParentId == parent && x.SlotId == slot);
            void Replace(Item item, Item changed) => items[items.FindIndex(x => x.Id == item.Id)] = changed;

            // what already sits on the weapon is not "loose"
            var used = new HashSet<string>();
            var sendBack = new List<Item>();
            foreach (var group in proposal.Groups.OrderBy(g => g.Slot.Count(c => c == '/')))
            {
                var path = group.Slot.Split('/');
                var parent = weaponId;
                for (var i = 0; i < path.Length - 1 && parent != null; i++)
                {
                    parent = Child(parent, path[i])?.Id.ToString()!;
                }

                if (parent == null)
                {
                    response.Missing.Add(group.Slot + ": the part before it is missing");
                    continue;
                }

                var slot = path[^1];
                var existing = Child(parent, slot);
                if (existing != null && group.Options.Contains(existing.Template.ToString()))
                {
                    response.Kept++;
                    continue;
                }

                Item? pick = null;
                foreach (var option in group.Options)
                {
                    pick = inStash.FirstOrDefault(i => i.Template.ToString() == option && Loose(i) && i.Id.ToString() != weaponId && !used.Contains(i.Id.ToString()));
                    if (pick != null)
                    {
                        break;
                    }
                }

                if (pick == null)
                {
                    response.Missing.Add(group.Slot + ": " + string.Join(" | ", group.Options));
                    continue;
                }

                if (existing != null)
                {
                    // the part that does not fit is sent to the player as a message, with what sits on it (author 2026-11-28: nothing can go wrong with a place in the stash)
                    var ids = new HashSet<string> { existing.Id.ToString() };
                    bool grew;
                    do
                    {
                        grew = false;
                        foreach (var other in items)
                        {
                            if (other.ParentId != null && ids.Contains(other.ParentId) && ids.Add(other.Id.ToString()))
                            {
                                grew = true;
                            }
                        }
                    } while (grew);

                    var existingId = existing.Id.ToString();
                    var below = items.Where(x => ids.Contains(x.Id.ToString()) && x.Id.ToString() != existingId).ToList();
                    items.RemoveAll(x => ids.Contains(x.Id.ToString()));
                    sendBack.Add(existing with { ParentId = null, SlotId = null, Location = null });
                    sendBack.AddRange(below);
                    response.Removed++;
                }

                used.Add(pick.Id.ToString());
                Replace(pick, pick with { ParentId = parent, SlotId = slot, Location = null });
                response.Attached++;
            }

            if (sendBack.Count > 0)
            {
                mail.SendDirectNpcMessageToPlayer(sessionId, "656f0f98d80a697f855d34b1", SPTarkov.Server.Core.Models.Enums.MessageType.MessageWithItems,
                    "The parts taken off your weapon (" + response.Removed + "): take them from this message.", sendBack, ProMailKeep.Seconds(sessionId));
                response.Mailed = response.Removed;
                ProLog.Info("Build weapon: " + response.Removed + " part(s) taken off were sent as a message.");
            }

            // items without a place from earlier (the client cannot build a stash with such items) get one
            ProStash.Settle(pmc, services);
            response.Ok = true;
            ProLog.Info("TEST gunsmith assemble: " + response.Attached + " part(s) attached, " + response.Kept + " kept, " + response.Removed + " taken off, " + response.Missing.Count + " missing - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("builds assemble", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    private static List<string> Limits(QuestCondition condition)
    {
        var lines = new List<string>();
        void Add(string name, ValueCompare? compare)
        {
            if (compare != null && compare.Value is { } value && Math.Abs(value) > 1e-9)
            {
                lines.Add(name + " " + (compare.CompareMethod ?? ">=") + " " + Math.Round(value, 2));
            }
        }

        Add("Ergonomics", condition.Ergonomics);
        Add("Recoil (vertical)", condition.Recoil);
        Add("Durability", condition.Durability);
        Add("Weight (kg)", condition.Weight);
        Add("Magazine capacity", condition.MagazineCapacity);
        Add("Effective distance (m)", condition.EffectiveDistance);
        Add("Muzzle velocity (m/s)", condition.MuzzleVelocity);
        Add("Width (cells)", condition.Width);
        Add("Height (cells)", condition.Height);
        Add("Base accuracy", condition.BaseAccuracy);
        Add("Empty tactical slots", condition.EmptyTacticalSlot);
        return lines;
    }

    /// <summary>Where each wanted template lies: stash, containers, other weapons, rented stashes, the mail.</summary>
    private static Dictionary<string, List<BuildPlace>> Locate(PmcData pmc, SptProfile? full, JsonUtil json, HashSet<string> wanted)
    {
        var result = new Dictionary<string, List<BuildPlace>>();
        void Add(string tpl, string kind, string refId, int count)
        {
            if (!result.TryGetValue(tpl, out var list))
            {
                list = [];
                result[tpl] = list;
            }

            var same = list.FirstOrDefault(p => p.Kind == kind && p.Ref == refId);
            if (same != null)
            {
                same.Count += count;
            }
            else
            {
                list.Add(new BuildPlace { Kind = kind, Ref = refId, Count = count });
            }
        }

        var byId = new Dictionary<string, Item>();
        foreach (var item in pmc.Inventory?.Items ?? [])
        {
            byId[item.Id.ToString()] = item;
        }

        var stashRoot = pmc.Inventory?.Stash?.ToString();
        foreach (var item in ProHideout.StashItems(pmc))
        {
            var tpl = item.Template.ToString();
            if (!wanted.Contains(tpl))
            {
                continue;
            }

            var count = ProHideout.StackOf(item);
            var parent = item.ParentId?.ToString();
            if (parent == stashRoot)
            {
                Add(tpl, "stash", "", count);
            }
            else if (item.Location != null && parent != null && byId.TryGetValue(parent, out var container))
            {
                Add(tpl, "container", container.Template.ToString(), count);
            }
            else
            {
                // mounted: up to the weapon it sits on
                var current = item;
                for (var i = 0; i < 32 && current.Location == null && current.ParentId != null && current.ParentId.ToString() != stashRoot && byId.TryGetValue(current.ParentId.ToString(), out var up); i++)
                {
                    current = up;
                }

                Add(tpl, "weapon", current.Template.ToString(), count);
            }
        }

        foreach (var (trader, items) in ProRentStash.All(pmc, json))
        {
            foreach (var item in items.Where(x => wanted.Contains(x.Template.ToString())))
            {
                Add(item.Template.ToString(), "rent", trader, ProHideout.StackOf(item));
            }
        }

        foreach (var (dialog, items) in ProMail.PendingParcelItems(full))
        {
            foreach (var item in items.Where(x => wanted.Contains(x.Template.ToString())))
            {
                Add(item.Template.ToString(), "mail", dialog, ProHideout.StackOf(item));
            }
        }

        return result;
    }
}