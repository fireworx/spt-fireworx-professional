using System.Collections;
using System.Reflection;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class ProposeRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Quest { get; set; } = "";
    /// <summary>The base weapon (a template) the parts are looked for.</summary>
    public string Weapon { get; set; } = "";
}

public sealed class ProposalGroup
{
    /// <summary>The slot, as a path (receiver/pistol grip).</summary>
    public string Slot { get; set; } = "";
    /// <summary>The part that was chosen first, then the other parts of the same slot that keep the limits: with one of them the others are not needed.</summary>
    public List<string> Options { get; set; } = [];
}

public sealed class ProposalResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string Weapon { get; set; } = "";
    public bool Valid { get; set; }
    public List<ProposalGroup> Groups { get; set; } = [];
    /// <summary>The values of the chosen parts as they are estimated, and what could not be checked.</summary>
    public List<string> Stats { get; set; } = [];
    public List<string> NotChecked { get; set; } = [];
    public List<string> Candidates { get; set; } = [];
}

public sealed class WeaponWishRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Quest { get; set; } = "";
    public bool On { get; set; }
}

public sealed class StoreProposalRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Quest { get; set; } = "";
    public string Weapon { get; set; } = "";
    public List<ProposalGroup> Groups { get; set; } = [];
}

public sealed class StoredProposal
{
    public string Weapon { get; set; } = "";
    /// <summary>The base weapon is on the wishlist (default) or left off (author 2026-11-28: a switch next to the weapon).</summary>
    public bool WishWeapon { get; set; } = true;
    public List<ProposalGroup> Groups { get; set; } = [];
}

/// <summary>
/// A parts list for a weapon quest (author 2026-11-28, "Teileliste die passen wuerde"): for a base weapon the server picks parts from the item database so that the limits of the condition
/// WeaponAssembly (ergonomics, vertical recoil, weight, width, height, magazine capacity, parts it must contain, a part of a kind) hold, with the values estimated from the item data. Per slot
/// the other parts that keep the limits are listed as options: with one of them in the stash the other options of that slot drop off the wishlist. Saved per profile; the parts of a proposal
/// of a quest in progress go on the wishlist (<see cref="ProBuilds"/>).
/// </summary>
public static class ProBuildSolver
{
    private const string WeaponBase = "5422acb9af1c889c16000029";

    private sealed class Info
    {
        public string Tpl = "";
        public double Ergo, Recoil, Weight, Width, Height, ExtraW, ExtraH, Capacity, RecoilUp;
        public List<SlotDef> Slots = [];
        public bool IsMag;
    }

    private sealed class SlotDef
    {
        public string Name = "";
        public bool Required;
        public HashSet<string> Allowed = [];
    }

    private sealed class Placed
    {
        public string Path = "";
        public string Slot = "";
        public string Tpl = "";
        public bool Required;
        public HashSet<string> Allowed = [];
    }

    /// <summary>The item helper of the server, called by name (typed on the outside, dynamic inside).</summary>
    private sealed class Items(object raw)
    {
        public readonly dynamic Raw = raw;
        public bool Is(string tpl, string baseclass) => (bool)Raw.IsOfBaseclass(new MongoId(tpl), new MongoId(baseclass));
    }

    private static readonly Dictionary<string, Info?> Cache = new();
    private static List<string>? _weapons;

    private static object? P(object? o, string name) => o?.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(o);

    private static double D(object? o, string name)
    {
        var v = P(o, name);
        return v == null ? 0d : Convert.ToDouble(v);
    }

    private static object? Service(IServiceProvider services, string name)
    {
        var type = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == name && t.IsClass);
        return type == null ? null : services.GetService(type);
    }

    private static Info? Lookup(Items itemHelper, string tpl)
    {
        if (Cache.TryGetValue(tpl, out var known))
        {
            return known;
        }

        Info? info = null;
        try
        {
            var pair = itemHelper.Raw.GetItem(new MongoId(tpl));
            if ((bool)pair.Key)
            {
                object props = pair.Value.Properties;
                info = new Info
                {
                    Tpl = tpl,
                    Ergo = D(props, "Ergonomics"),
                    Recoil = D(props, "Recoil"),
                    RecoilUp = D(props, "RecoilForceUp"),
                    Weight = D(props, "Weight"),
                    Width = D(props, "Width"),
                    Height = D(props, "Height"),
                    ExtraW = D(props, "ExtraSizeLeft") + D(props, "ExtraSizeRight"),
                    ExtraH = D(props, "ExtraSizeUp") + D(props, "ExtraSizeDown"),
                };
                foreach (var slot in (P(props, "Slots") as IEnumerable)?.Cast<object>() ?? [])
                {
                    var def = new SlotDef { Name = P(slot, "Name")?.ToString() ?? "", Required = P(slot, "Required") is true };
                    foreach (var filter in (P(P(slot, "Properties"), "Filters") as IEnumerable)?.Cast<object>() ?? [])
                    {
                        foreach (var id in (P(filter, "Filter") as IEnumerable)?.Cast<object>() ?? [])
                        {
                            def.Allowed.Add(id.ToString() ?? "");
                        }
                    }

                    info.Slots.Add(def);
                }

                foreach (var cartridge in (P(props, "Cartridges") as IEnumerable)?.Cast<object>() ?? [])
                {
                    var count = D(cartridge, "MaxCount");
                    if (count <= 0)
                    {
                        count = D(P(cartridge, "Props"), "MaxCount");
                    }

                    info.Capacity += count;
                    info.IsMag = true;
                }
            }
        }
        catch (Exception)
        {
            info = null;
        }

        Cache[tpl] = info;
        return info;
    }

    // the cheap value of a part: more ergonomics and less recoil are good
    private static double Score(Info mod) => mod.Ergo - mod.Recoil * 0.5;

    private sealed class Tree
    {
        public List<Placed> Parts = [];
    }

    // the parts of a weapon for the choices made so far (path -> part, "" = left empty); what is not decided gets the best part (or none for an optional slot that does not help)
    private static Tree Build(Items itemHelper, string root, Dictionary<string, string> overrides)
    {
        var tree = new Tree();
        void Fill(Info owner, string prefix, int depth)
        {
            foreach (var slot in owner.Slots)
            {
                var path = prefix + slot.Name;
                string? pick;
                if (overrides.TryGetValue(path, out var chosen))
                {
                    pick = chosen;
                }
                else
                {
                    pick = null;
                    var best = double.NegativeInfinity;
                    foreach (var option in slot.Allowed)
                    {
                        var info = Lookup(itemHelper, option);
                        if (info == null)
                        {
                            continue;
                        }

                        var score = Score(info);
                        if (score > best)
                        {
                            best = score;
                            pick = option;
                        }
                    }

                    if (!slot.Required && best <= 0)
                    {
                        pick = null; // an optional part that does not help is left out
                    }
                }

                tree.Parts.Add(new Placed { Path = path, Slot = slot.Name, Tpl = pick ?? "", Required = slot.Required, Allowed = slot.Allowed });
                if (!string.IsNullOrEmpty(pick) && depth < 5)
                {
                    var info = Lookup(itemHelper, pick);
                    if (info != null)
                    {
                        Fill(info, path + "/", depth + 1);
                    }
                }
            }
        }

        var rootInfo = Lookup(itemHelper, root);
        if (rootInfo != null)
        {
            Fill(rootInfo, "", 0);
        }

        return tree;
    }

    private sealed class Stats
    {
        public double Ergo, Recoil, Weight, Width, Height, Capacity, EmptyTactical;
    }

    private static Stats Measure(Items itemHelper, string root, Tree tree)
    {
        var rootInfo = Lookup(itemHelper, root)!;
        var s = new Stats { Ergo = rootInfo.Ergo, Weight = rootInfo.Weight, Width = rootInfo.Width, Height = rootInfo.Height };
        double recoilPct = 0;
        foreach (var part in tree.Parts.Where(p => !string.IsNullOrEmpty(p.Tpl)))
        {
            var mod = Lookup(itemHelper, part.Tpl);
            if (mod == null)
            {
                continue;
            }

            s.Ergo += mod.Ergo;
            recoilPct += mod.Recoil;
            s.Weight += mod.Weight;
            s.Width += mod.ExtraW;
            s.Height += mod.ExtraH;
            if (mod.IsMag)
            {
                s.Capacity = Math.Max(s.Capacity, mod.Capacity);
            }
        }

        // the tactical slots (flashlight, laser) that are left empty
        s.EmptyTactical = tree.Parts.Count(p => string.IsNullOrEmpty(p.Tpl) && (p.Path.Split('/').Last().StartsWith("mod_tactical", StringComparison.OrdinalIgnoreCase)));
        s.Recoil = rootInfo.RecoilUp * (1 + recoilPct / 100d);
        if (s.Capacity <= 0)
        {
            s.Capacity = rootInfo.Capacity;
        }

        return s;
    }

    private sealed class Limit
    {
        public string Name = "";
        public string Compare = ">=";
        public double Value;
        public Func<Stats, double> Get = _ => 0;
    }

    private static double Violation(Limit limit, Stats stats)
    {
        var v = limit.Get(stats);
        var ok = limit.Compare switch { ">=" => v >= limit.Value, "<=" => v <= limit.Value, ">" => v > limit.Value, "<" => v < limit.Value, _ => Math.Abs(v - limit.Value) < 1e-6 };
        return ok ? 0d : Math.Abs(v - limit.Value) / Math.Max(1d, Math.Abs(limit.Value));
    }

    private static double Total(IEnumerable<Limit> limits, Stats stats) => limits.Sum(l => Violation(l, stats));

    // a chain of (path, part) from the weapon to a slot that takes the wanted part (depth limited)
    private static List<(string Path, string Tpl)>? Chain(Items itemHelper, Info owner, string prefix, Func<string, bool> wanted, int depth)
    {
        foreach (var slot in owner.Slots)
        {
            var path = prefix + slot.Name;
            foreach (var option in slot.Allowed)
            {
                if (wanted(option))
                {
                    return [(path, option)];
                }
            }
        }

        if (depth <= 0)
        {
            return null;
        }

        foreach (var slot in owner.Slots)
        {
            var path = prefix + slot.Name;
            foreach (var option in slot.Allowed)
            {
                var info = Lookup(itemHelper, option);
                if (info == null || info.Slots.Count == 0)
                {
                    continue;
                }

                var rest = Chain(itemHelper, info, path + "/", wanted, depth - 1);
                if (rest != null)
                {
                    rest.Insert(0, (path, option));
                    return rest;
                }
            }
        }

        return null;
    }

    private static string FileOf(PmcData pmc) => System.IO.Path.Combine(ProLog.Folder, "buildproposals", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    internal static Dictionary<string, StoredProposal> Load(PmcData pmc)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, StoredProposal>>(File.ReadAllText(file)) ?? new();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("proposals read", e);
        }

        return new();
    }

    private static void Save(PmcData pmc, Dictionary<string, StoredProposal> data)
    {
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(data));
    }

    public static ProposalResponse WishWeapon(MongoId sessionId, WeaponWishRequest request, ProfileHelper profiles)
    {
        var response = new ProposalResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var all = pmc == null ? new Dictionary<string, StoredProposal>() : Load(pmc);
            if (pmc == null || !all.TryGetValue(request.Quest, out var proposal))
            {
                response.Error = "There is no parts list for this quest yet.";
                return response;
            }

            proposal.WishWeapon = request.On;
            Save(pmc, all);
            ProLog.Info("TEST gunsmith helper: the base weapon of " + request.Quest + " is " + (request.On ? "on" : "off") + " the wishlist - ok.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("weapon wish", e);
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>The weapons the quest can mean: the weapon templates of its target (a weapon itself, or all of a kind).</summary>
    public static ProposalResponse Candidates(MongoId sessionId, ProposeRequest request, ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, IServiceProvider services)
    {
        var response = new ProposalResponse();
        try
        {
            var rawHelper = Service(services, "ItemHelper");
            var itemHelper = rawHelper == null ? null : new Items(rawHelper);
            var pmc = profiles.GetPmcProfile(sessionId);
            var wq = ProBuilds.Collect(sessionId, profiles, quests, (JsonUtil)services.GetService(typeof(JsonUtil))!).Quests.FirstOrDefault(q => q.Id == request.Quest);
            if (itemHelper == null || pmc == null || wq == null)
            {
                response.Error = "The quest is not in progress or asks for no weapon.";
                return response;
            }

            _weapons ??= ((IEnumerable)itemHelper.Raw.GetItemsClone()).Cast<object>().Where(i => P(i, "Type")?.ToString() == "Item" && itemHelper.Is(P(i, "Id")!.ToString()!, WeaponBase) && (P(P(i, "Properties"), "Slots") as IEnumerable)?.Cast<object>().Any() == true)
                .Select(i => P(i, "Id")!.ToString()!).ToList();
            foreach (var weapon in _weapons)
            {
                if (wq.Weapons.Any(w => w == weapon || itemHelper.Is(weapon, w)))
                {
                    response.Candidates.Add(weapon);
                }
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("build candidates", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>The plan the add-on has made final (improved with the game's own values) replaces the stored proposal of the quest: the parts list, where the parts lie and the wishlist follow it.</summary>
    public static ProposalResponse Store(MongoId sessionId, StoreProposalRequest request, ProfileHelper profiles)
    {
        var response = new ProposalResponse { Weapon = request.Weapon };
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || string.IsNullOrEmpty(request.Quest) || request.Groups.Count == 0)
            {
                response.Error = "Nothing to store.";
                return response;
            }

            var all = Load(pmc);
            var wish = all.TryGetValue(request.Quest, out var old) ? old.WishWeapon : true;
            all[request.Quest] = new StoredProposal { Weapon = request.Weapon, WishWeapon = wish, Groups = request.Groups.Select(g => new ProposalGroup { Slot = g.Slot, Options = g.Options.Take(1).ToList() }).ToList() };
            Save(pmc, all);
            ProLog.Info("TEST build proposal: the plan of " + request.Quest + " for " + request.Weapon + " stored with " + request.Groups.Count + " part(s) (as improved by the game's values) - ok.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("build store", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    private static List<System.Text.Json.JsonElement>? _presets;

    /// <summary>The parts (slot path, template) of the proven build of a Gunsmith quest when the weapon is the one of the build; null when there is none.</summary>
    private static List<(string Path, string Tpl)>? GunsmithPreset(string questName, string weapon)
    {
        try
        {
            if (_presets == null)
            {
                var file = System.IO.Path.Combine(ProLog.Folder, "config", "gunsmith_presets.json");
                _presets = File.Exists(file) ? System.Text.Json.JsonDocument.Parse(File.ReadAllText(file)).RootElement.EnumerateArray().ToList() : [];
            }

            foreach (var entry in _presets)
            {
                var name = entry.GetProperty("quest").GetString() ?? "";
                if (name.Length == 0 || !questName.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var items = entry.GetProperty("items").EnumerateArray().ToList();
                var root = items.FirstOrDefault(i => !i.TryGetProperty("parentId", out var p) || p.ValueKind == System.Text.Json.JsonValueKind.Null);
                if (root.ValueKind == System.Text.Json.JsonValueKind.Undefined || root.GetProperty("_tpl").GetString() != weapon)
                {
                    continue;
                }

                var byId = items.ToDictionary(i => i.GetProperty("_id").GetString()!);
                string PathOf(System.Text.Json.JsonElement i)
                {
                    var parts = new List<string>();
                    var cur = i;
                    while (cur.TryGetProperty("parentId", out var pid) && pid.ValueKind == System.Text.Json.JsonValueKind.String && byId.TryGetValue(pid.GetString()!, out var parent))
                    {
                        parts.Insert(0, cur.GetProperty("slotId").GetString()!);
                        cur = parent;
                    }

                    return string.Join("/", parts);
                }

                return items.Where(i => i.TryGetProperty("slotId", out _)).Select(i => (PathOf(i), i.GetProperty("_tpl").GetString()!)).ToList();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("gunsmith preset", e);
        }

        return null;
    }

    public static ProposalResponse Propose(MongoId sessionId, ProposeRequest request, ProfileHelper profiles, SPTarkov.Server.Core.Helpers.Quest.QuestHelper quests, IServiceProvider services)
    {
        var response = new ProposalResponse { Weapon = request.Weapon };
        try
        {
            var rawHelper = Service(services, "ItemHelper");
            var itemHelper = rawHelper == null ? null : new Items(rawHelper);
            var pmc = profiles.GetPmcProfile(sessionId);
            if (itemHelper == null || pmc == null || Lookup(itemHelper, request.Weapon) == null)
            {
                response.Error = "The weapon is not known.";
                return response;
            }

            // the condition of the quest
            QuestCondition? condition = null;
            var questName = "";
            foreach (var (quest, state, _) in ProQuests.AllQuests(sessionId, pmc, quests))
            {
                if (quest.Id.ToString() == request.Quest && state == "Started")
                {
                    questName = ProQuests.NameOf(quests, quest);
                    condition = quest.Conditions?.AvailableForFinish?.FirstOrDefault(c => c.ConditionType == "WeaponAssembly");
                }
            }

            if (condition == null)
            {
                response.Error = "The quest is not in progress or asks for no weapon.";
                return response;
            }

            // only a weapon the quest names (a test with another weapon had overwritten the saved list of the quest)
            var targets = new List<string>();
            if (condition.Target != null)
            {
                if (condition.Target.IsList)
                {
                    targets.AddRange(condition.Target.List ?? []);
                }
                else if (condition.Target.Item != null)
                {
                    targets.Add(condition.Target.Item);
                }
            }

            if (targets.Count > 0 && !targets.Any(t => t == request.Weapon || itemHelper.Is(request.Weapon, t)))
            {
                response.Error = "The quest does not ask for this weapon.";
                return response;
            }

            // a Gunsmith quest with a proven build (the list of the Gunsmith trader mod, MIT): when the weapon is the one of the build, its parts are the plan
            var preset = GunsmithPreset(questName, request.Weapon);
            if (preset != null)
            {
                response.Valid = true;
                response.Stats.Add("The parts of a proven build for " + questName + " (checked against the quest by its author).");
                foreach (var (path, tpl) in preset)
                {
                    response.Groups.Add(new ProposalGroup { Slot = path, Options = [tpl] });
                }

                var kept = Load(pmc);
                kept[request.Quest] = new StoredProposal { Weapon = request.Weapon, Groups = response.Groups };
                Save(pmc, kept);
                ProLog.Info("TEST build proposal: " + questName + " for " + request.Weapon + ": " + response.Groups.Count + " part(s) of the proven build - ok.");
                response.Ok = true;
                return response;
            }

            var limits = new List<Limit>();
            void AddLimit(string name, ValueCompare? compare, Func<Stats, double> get)
            {
                if (compare?.Value is { } value && Math.Abs(value) > 1e-9)
                {
                    limits.Add(new Limit { Name = name, Compare = compare.CompareMethod ?? ">=", Value = value, Get = get });
                }
            }

            AddLimit("Ergonomics", condition.Ergonomics, s => s.Ergo);
            AddLimit("Recoil (vertical)", condition.Recoil, s => s.Recoil);
            AddLimit("Weight (kg)", condition.Weight, s => s.Weight);
            AddLimit("Width (cells)", condition.Width, s => s.Width);
            AddLimit("Height (cells)", condition.Height, s => s.Height);
            AddLimit("Magazine capacity", condition.MagazineCapacity, s => s.Capacity);
            AddLimit("Empty tactical slots", condition.EmptyTacticalSlot, s => s.EmptyTactical);
            // width and height of 1 or more are limits too (a zero is no limit)
            foreach (var name in new[] { "Durability", "Effective distance", "Muzzle velocity", "Base accuracy" })
            {
                response.NotChecked.Add(name);
            }

            var overrides = new Dictionary<string, string>();
            var forced = new HashSet<string>();
            var rootInfo = Lookup(itemHelper, request.Weapon)!;

            // parts the weapon must contain: put along a chain of slots
            foreach (var need in condition.ContainsItems ?? [])
            {
                var chain = Chain(itemHelper, rootInfo, "", t => t == need, 4);
                if (chain == null)
                {
                    response.Error = "A part the quest wants (" + need + ") does not fit this weapon.";
                    return response;
                }

                foreach (var (path, tpl) in chain)
                {
                    overrides[path] = tpl;
                    forced.Add(path);
                }
            }

            // a part of a kind
            foreach (var category in condition.HasItemFromCategory ?? [])
            {
                var done = Build(itemHelper, request.Weapon, overrides).Parts.Any(p => !string.IsNullOrEmpty(p.Tpl) && itemHelper.Is(p.Tpl, category));
                if (done)
                {
                    continue;
                }

                var chain = Chain(itemHelper, rootInfo, "", t => itemHelper.Is(t, category), 4);
                if (chain == null)
                {
                    response.Error = "No part of the kind the quest wants fits this weapon.";
                    return response;
                }

                foreach (var (path, tpl) in chain)
                {
                    overrides[path] = tpl;
                    forced.Add(path);
                }
            }

            // improve until the limits hold: the best single change of a slot each time
            var tree = Build(itemHelper, request.Weapon, overrides);
            var current = Total(limits, Measure(itemHelper, request.Weapon, tree));
            for (var step = 0; step < 80 && current > 1e-9; step++)
            {
                string? bestPath = null, bestTpl = null;
                var best = current;
                foreach (var part in tree.Parts.Where(p => !forced.Contains(p.Path)))
                {
                    var options = part.Allowed.ToList();
                    if (!part.Required)
                    {
                        options.Add("");
                    }

                    foreach (var option in options)
                    {
                        if (option == part.Tpl)
                        {
                            continue;
                        }

                        var trial = new Dictionary<string, string>(overrides) { [part.Path] = option };
                        var value = Total(limits, Measure(itemHelper, request.Weapon, Build(itemHelper, request.Weapon, trial)));
                        if (value < best - 1e-9)
                        {
                            best = value;
                            bestPath = part.Path;
                            bestTpl = option;
                        }
                    }
                }

                if (bestPath == null)
                {
                    break;
                }

                overrides[bestPath] = bestTpl!;
                tree = Build(itemHelper, request.Weapon, overrides);
                current = best;
            }

            var stats = Measure(itemHelper, request.Weapon, tree);
            response.Valid = current <= 1e-9;
            response.Stats.Add("Ergonomics " + Math.Round(stats.Ergo, 1) + ", recoil (vertical) " + Math.Round(stats.Recoil) + ", weight " + Math.Round(stats.Weight, 2) + " kg, size " + Math.Round(stats.Width) + "x" + Math.Round(stats.Height) + ", magazine " + Math.Round(stats.Capacity));
            foreach (var limit in limits)
            {
                response.Stats.Add(limit.Name + " " + limit.Compare + " " + Math.Round(limit.Value, 2) + ": " + (Violation(limit, stats) <= 1e-9 ? "ok" : "NOT reached (" + Math.Round(limit.Get(stats), 2) + ")"));
            }

            // per slot: the chosen part and the other parts that keep the limits
            foreach (var part in tree.Parts.Where(p => !string.IsNullOrEmpty(p.Tpl)))
            {
                var group = new ProposalGroup { Slot = part.Path, Options = [part.Tpl] };
                if (!forced.Contains(part.Path) && response.Valid)
                {
                    foreach (var option in part.Allowed.Where(o => o != part.Tpl))
                    {
                        var trial = new Dictionary<string, string>(overrides) { [part.Path] = option };
                        var tTree = Build(itemHelper, request.Weapon, trial);
                        if (Total(limits, Measure(itemHelper, request.Weapon, tTree)) <= 1e-9 && tTree.Parts.Count(p => !string.IsNullOrEmpty(p.Tpl)) == tree.Parts.Count(p => !string.IsNullOrEmpty(p.Tpl)))
                        {
                            group.Options.Add(option);
                        }

                        if (group.Options.Count >= 6)
                        {
                            break;
                        }
                    }
                }

                response.Groups.Add(group);
            }

            var all = Load(pmc);
            all[request.Quest] = new StoredProposal { Weapon = request.Weapon, Groups = response.Groups };
            Save(pmc, all);
            ProLog.Info("TEST build proposal: " + request.Quest + " for " + request.Weapon + ": " + response.Groups.Count + " slot(s), " + (response.Valid ? "limits hold" : "limits NOT all reached") + " - " + response.Stats[0] + " - ok.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("build proposal", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
