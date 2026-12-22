using System.Text.Json.Nodes;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

/// <summary>What the transfer moves from one version of the game to the next (author 2026-12-11: from SPT 4.1.6 to 5.0).</summary>
public sealed class TransferBundle
{
    public string Format { get; set; } = "PRO-transfer-1";
    public string From { get; set; } = "";
    public string Made { get; set; } = "";
    public string Profile { get; set; } = "";
    public string Nickname { get; set; } = "";
    /// <summary>Everything in the stash; the top items have the parent "STASH".</summary>
    public List<Item> Stash { get; set; } = [];
    /// <summary>The worn gear; the top items have the parent "EQUIPMENT" and keep their slot.</summary>
    public List<Item> Equipment { get; set; } = [];
    public List<TransferArea> Hideout { get; set; } = [];
    /// <summary>Materials handed in ahead of time for the next level of a station: station number to template id to count.</summary>
    public Dictionary<string, Dictionary<string, int>> Paid { get; set; } = new();
    /// <summary>The files of the key ring and the map case, as they are.</summary>
    public string Keyring { get; set; } = "";
    public string MapCase { get; set; } = "";
    /// <summary>The rented stashes: trader id to the file.</summary>
    public Dictionary<string, string> Rent { get; set; } = new();
    /// <summary>The names of the templates (for the list of what the new version does not have).</summary>
    public Dictionary<string, string> Names { get; set; } = new();
}

public sealed class TransferArea
{
    public int Type { get; set; }
    public int Level { get; set; }
}

public sealed class TransferRequest : IRequestData
{
    /// <summary>import: the file in the import folder (empty: the newest).</summary>
    public string? File { get; set; }
    /// <summary>"rescue": only send again what was in or on unknown items (nothing else is changed; author 2026-12-11, the first import failed at that mail).</summary>
    public string? Mode { get; set; }
}

public sealed class TransferResponse
{
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public string File { get; set; } = "";
    public string Folder { get; set; } = "";
    public int Stash { get; set; }
    public int Equipment { get; set; }
    public int Areas { get; set; }
    public int Keys { get; set; }
    public int Maps { get; set; }
    public int Rent { get; set; }
    /// <summary>Stations whose handed-in materials came along; how many items went back by mail (no longer needed, or more than the new version asks for).</summary>
    public int Paid { get; set; }
    public int Refunded { get; set; }
    /// <summary>Items that were in or on an item the version does not have, sent by mail.</summary>
    public int Rescued { get; set; }
    public List<string> Skipped { get; set; } = [];
    /// <summary>info: the files that can be imported, newest first.</summary>
    public List<string> Files { get; set; } = [];
}

/// <summary>
/// Moving a character to a new version of the game (author 2026-12-11): EXPORT writes the stash, the worn gear, the levels of the hideout, the key ring, the map case and the rented stashes into one file
/// (folder export of the mod); IMPORT in the new version reads such a file from its folder import and replaces the stash, the gear, the key ring, the map case and the rented stashes with it; the hideout
/// is built up to the levels of the file (never down). Items the new version does not know are left out and listed. Everything is copied to backups\import-... first.
/// Both run inside the stash store (routes /pro/stash/transfer/...), so the stash is attached to the profile while they work.
/// </summary>
public static class ProTransfer
{
    /// <summary>The version this build of the mod runs on (written into an export).</summary>
    public const string ThisVersion = "SPT 5.0";

    private const string StashRoot = "STASH", EquipmentRoot = "EQUIPMENT";
    private static readonly string MailRoot = new MongoId().ToString();

    private static string ExportFolder => System.IO.Path.Combine(ProLog.Folder, "export");
    private static string ImportFolder => System.IO.Path.Combine(ProLog.Folder, "import");

    private static string Id(PmcData pmc) => ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown";

    private static List<Item> Below(List<Item> items, string root)
    {
        var children = items.Where(i => i.ParentId != null).ToLookup(i => i.ParentId!);
        var below = new List<Item>();
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            foreach (var child in children[queue.Dequeue()])
            {
                below.Add(child);
                queue.Enqueue(child.Id.ToString());
            }
        }

        return below;
    }

    private static string ReadOr(string file) => System.IO.File.Exists(file) ? System.IO.File.ReadAllText(file) : "";

    public static TransferResponse Export(MongoId sessionId, ProfileHelper profiles, JsonUtil json, ItemHelper itemHelper, string from)
    {
        var response = new TransferResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            var stash = pmc?.Inventory?.Stash?.ToString();
            var equipment = pmc?.Inventory?.Equipment?.ToString();
            if (pmc == null || items == null || stash == null || equipment == null)
            {
                response.Error = "No character";
                return response;
            }

            var bundle = new TransferBundle
            {
                From = from,
                Made = DateTime.Now.ToString("yyyy-MM-dd HH:mm"),
                Profile = Id(pmc),
                Nickname = pmc.Info?.Nickname ?? "",
            };

            var copy = json.Deserialize<List<Item>>(json.Serialize(items) ?? "[]") ?? [];
            bundle.Stash = Below(copy, stash);
            foreach (var top in bundle.Stash.Where(i => i.ParentId == stash))
            {
                top.ParentId = StashRoot;
            }

            bundle.Equipment = Below(copy, equipment);
            foreach (var top in bundle.Equipment.Where(i => i.ParentId == equipment))
            {
                top.ParentId = EquipmentRoot;
            }

            bundle.Hideout = (pmc.Hideout?.Areas ?? []).Select(a => new TransferArea { Type = (int)a.Type, Level = a.Level ?? 0 }).ToList();
            bundle.Paid = HideoutOwnStore.All(pmc);
            var id = Id(pmc);
            bundle.Keyring = ReadOr(System.IO.Path.Combine(ProLog.Folder, "keyring", id + ".json"));
            var rent = System.IO.Path.Combine(ProLog.Folder, "rentstash", id);
            if (System.IO.Directory.Exists(rent))
            {
                foreach (var file in System.IO.Directory.GetFiles(rent, "*.json"))
                {
                    bundle.Rent[System.IO.Path.GetFileNameWithoutExtension(file)] = System.IO.File.ReadAllText(file);
                }
            }

            foreach (var tpl in bundle.Stash.Concat(bundle.Equipment).Select(i => i.Template.ToString()).Concat(bundle.Paid.Values.SelectMany(p => p.Keys)).Distinct())
            {
                var template = itemHelper.GetItem(new MongoId(tpl));
                bundle.Names[tpl] = template.Key ? template.Value?.Name ?? tpl : tpl;
            }

            System.IO.Directory.CreateDirectory(ExportFolder);
            var safe = new string(bundle.Nickname.Where(char.IsLetterOrDigit).ToArray());
            var name = "PRO-transfer-" + (safe.Length == 0 ? "character" : safe) + "-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm") + ".json";
            System.IO.File.WriteAllText(System.IO.Path.Combine(ExportFolder, name), json.Serialize(bundle) ?? "{}");
            response.Ok = true;
            response.File = name;
            response.Folder = ExportFolder;
            response.Stash = bundle.Stash.Count;
            response.Equipment = bundle.Equipment.Count;
            response.Areas = bundle.Hideout.Count(a => a.Level > 0);
            response.Rent = bundle.Rent.Count;
            response.Paid = bundle.Paid.Count(p => p.Value.Count > 0);
            ProLog.Info("TEST transfer export: " + name + " written (" + response.Stash + " stash item(s), " + response.Equipment + " worn, " + response.Areas + " hideout area(s) built, " + response.Paid + " station(s) with handed-in materials, " + response.Rent + " rented stash(es)) - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("transfer export", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>The files that can be imported (newest first) and where they go.</summary>
    public static TransferResponse Info()
    {
        System.IO.Directory.CreateDirectory(ImportFolder);
        return new TransferResponse
        {
            Ok = true,
            Folder = ImportFolder,
            Files = new System.IO.DirectoryInfo(ImportFolder).GetFiles("*.json").OrderByDescending(f => f.LastWriteTimeUtc).Select(f => f.Name).ToList(),
        };
    }

    public static TransferResponse Import(MongoId sessionId, TransferRequest request, ProfileHelper profiles, JsonUtil json, ItemHelper itemHelper, HideoutController hideout, EventOutputHolder outputs,
        SPTarkov.Server.Core.Models.Spt.Tables.HideoutTable table)
    {
        var response = new TransferResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            var stash = pmc?.Inventory?.Stash?.ToString();
            var equipment = pmc?.Inventory?.Equipment?.ToString();
            if (pmc == null || items == null || stash == null || equipment == null)
            {
                response.Error = "No character";
                return response;
            }

            var files = Info().Files;
            var name = string.IsNullOrEmpty(request.File) ? files.FirstOrDefault() : files.FirstOrDefault(f => f == request.File);
            if (name == null)
            {
                response.Error = "No file in " + ImportFolder;
                return response;
            }

            var bundle = json.Deserialize<TransferBundle>(System.IO.File.ReadAllText(System.IO.Path.Combine(ImportFolder, name)));
            if (bundle == null || bundle.Format != "PRO-transfer-1")
            {
                response.Error = name + " is not a transfer file of PRO";
                return response;
            }

            var id = Id(pmc);
            bool Known(string tpl) => itemHelper.GetItem(new MongoId(tpl)).Key;
            void Skip(string tpl)
            {
                var label = bundle.Names.TryGetValue(tpl, out var n) ? n : tpl;
                if (!response.Skipped.Contains(label))
                {
                    response.Skipped.Add(label);
                }
            }

            if (request.Mode == "rescue")
            {
                var again = new List<Item>();
                Place([], bundle.Stash, StashRoot, stash, Known, Skip, again);
                Place([], bundle.Equipment, EquipmentRoot, equipment, Known, Skip, again);
                SendRescued(sessionId, again);
                response.Ok = true;
                response.File = name;
                response.Rescued = again.Count;
                ProLog.Info("TEST transfer rescue: " + again.Count + " item(s) out of unknown ones sent again from " + name + " - ok.");
                return response;
            }

            BackUp(id);

            // 1. the hideout first: a bigger stash comes with its level
            foreach (var wanted in bundle.Hideout.Where(a => a.Level > 0))
            {
                var area = pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == wanted.Type);
                if (area == null)
                {
                    continue;
                }

                var built = false;
                for (var guard = 0; guard < 10 && (area.Level ?? 0) < wanted.Level; guard++)
                {
                    var before = area.Level ?? 0;
                    hideout.UpgradeComplete(pmc, new HideoutUpgradeCompleteRequestData
                    {
                        Action = "HideoutUpgradeComplete",
                        AreaType = area.Type,
                        Timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                    }, sessionId, outputs.GetOutput(sessionId));
                    if ((area.Level ?? 0) == before)
                    {
                        break;
                    }

                    built = true;
                }

                if (built)
                {
                    response.Areas++;
                }
            }

            // the materials handed in ahead of time: they count for the next level when the station stands at the level of the file; what the new version no longer asks for
            // (or more than it asks for) goes back by mail
            var paid = new Dictionary<string, Dictionary<string, int>>();
            var refund = new List<(string Tpl, int Count)>();
            foreach (var (areaKey, list) in bundle.Paid)
            {
                var fileLevel = bundle.Hideout.FirstOrDefault(a => a.Type.ToString() == areaKey)?.Level ?? -1;
                var area = pmc.Hideout?.Areas?.FirstOrDefault(a => ((int)a.Type).ToString() == areaKey);
                var next = area != null && table != null && (area.Level ?? 0) == fileLevel ? ProHideout.NextStage(table, area.Type, fileLevel) : null;
                foreach (var (tpl, count) in list.Where(e => e.Value > 0))
                {
                    if (!Known(tpl))
                    {
                        Skip(tpl);
                        continue;
                    }

                    var wanted = (next?.Requirements ?? []).Where(r => string.Equals(r.Type, "Item", StringComparison.OrdinalIgnoreCase) && r.TemplateId.ToString() == tpl).Sum(r => r.Count ?? 0);
                    var keep = (int)Math.Min(count, wanted);
                    if (keep > 0)
                    {
                        if (!paid.TryGetValue(areaKey, out var into))
                        {
                            paid[areaKey] = into = new Dictionary<string, int>();
                        }

                        into[tpl] = keep;
                    }

                    if (count > keep)
                    {
                        refund.Add((tpl, count - keep));
                    }
                }
            }

            HideoutOwnStore.Replace(pmc, paid);
            response.Paid = paid.Count;
            response.Refunded = Refund(sessionId, refund, itemHelper);

            // 2. the stash and the worn gear are replaced
            var oldIds = new HashSet<string>(Below(items, stash).Concat(Below(items, equipment)).Select(i => i.Id.ToString()));
            items.RemoveAll(i => oldIds.Contains(i.Id.ToString()));
            var rescued = new List<Item>();
            response.Stash = Place(items, bundle.Stash, StashRoot, stash, Known, Skip, rescued);
            response.Equipment = Place(items, bundle.Equipment, EquipmentRoot, equipment, Known, Skip, rescued);

            // 3. key ring, rented stashes (the map case went away, author 2026-12-14: what an old export holds of it is left out)
            response.Keys = WriteList(bundle.Keyring, System.IO.Path.Combine(ProLog.Folder, "keyring", id + ".json"), node => (string?)node?["Tpl"], Known, Skip);
            var rentFolder = System.IO.Path.Combine(ProLog.Folder, "rentstash", id);
            if (System.IO.Directory.Exists(rentFolder))
            {
                System.IO.Directory.Delete(rentFolder, true);
            }

            foreach (var (trader, text) in bundle.Rent)
            {
                var data = json.Deserialize<RentData>(text);
                if (data == null)
                {
                    continue;
                }

                var kept = new List<Item>();
                Place(kept, data.Items, null, null, Known, Skip, rescued);
                data.Items = kept;
                System.IO.Directory.CreateDirectory(rentFolder);
                System.IO.File.WriteAllText(System.IO.Path.Combine(rentFolder, trader + ".json"), json.Serialize(data) ?? "{}");
                response.Rent++;
            }

            response.Rescued = rescued.Count;
            try
            {
                SendRescued(sessionId, rescued);
            }
            catch (Exception e)
            {
                ProLog.Error("transfer import (mail of the rescued items)", e);
            }

            Core.Services.ProService.PersistProfileIfPossible(sessionId);
            response.Ok = true;
            response.File = name;
            ProLog.Info("TEST transfer import: " + name + " (" + bundle.From + ", " + bundle.Made + ") - " + response.Stash + " stash item(s), " + response.Equipment + " worn, " + response.Areas + " hideout area(s) built up, "
                        + response.Paid + " station(s) with handed-in materials, " + response.Refunded + " item(s) back by mail, " + response.Rescued + " item(s) rescued out of unknown ones (mail), " + response.Keys + " key(s), " + response.Maps + " map(s), " + response.Rent + " rented stash(es); left out (unknown here): " + (response.Skipped.Count == 0 ? "nothing" : string.Join(", ", response.Skipped)) + " - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("transfer import", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>
    /// Puts the items of the file in: new ids (nothing can clash with what is there), the top items below the new parent. An item the version does not know is left out;
    /// what was in or on it and is known goes into rescued (sent by mail at the end, author 2026-12-11). rootMark null: the items keep their own tree (a rented stash). Returns how many went in.
    /// </summary>
    private static int Place(List<Item> into, List<Item> source, string? rootMark, string? parent, Func<string, bool> known, Action<string> skip, List<Item> rescued)
    {
        var unknown = new HashSet<string>();
        foreach (var item in source.Where(i => !known(i.Template.ToString())))
        {
            skip(item.Template.ToString());
            unknown.Add(item.Id.ToString());
        }

        var byId = source.GroupBy(i => i.Id.ToString()).ToDictionary(g => g.Key, g => g.First());
        var rescue = new Dictionary<string, bool>();
        bool Rescued(Item item)
        {
            var key = item.Id.ToString();
            if (rescue.TryGetValue(key, out var known1))
            {
                return known1;
            }

            rescue[key] = false; // guards a loop in a broken file
            var up = item.ParentId ?? "";
            var result = unknown.Contains(up) || (up != rootMark && byId.TryGetValue(up, out var above) && !unknown.Contains(above.Id.ToString()) && Rescued(above));
            rescue[key] = result;
            return result;
        }

        var kept = source.Where(i => !unknown.Contains(i.Id.ToString())).ToList();
        var ids = kept.ToDictionary(i => i.Id.ToString(), _ => new MongoId());
        var count = 0;
        foreach (var item in kept)
        {
            var old = item.ParentId ?? "";
            var saved = Rescued(item);
            item.Id = ids[item.Id.ToString()];
            if (saved && unknown.Contains(old))
            {
                // the top of what is rescued: into the mail
                item.ParentId = MailRoot; // one parent for all tops: the mail puts each of them into the message
                item.SlotId = "hideout";
                item.Location = null;
            }
            else if (rootMark != null && old == rootMark)
            {
                item.ParentId = parent;
            }
            else if (ids.TryGetValue(old, out var newParent))
            {
                item.ParentId = newParent.ToString();
            }

            if (saved)
            {
                rescued.Add(item);
            }
            else
            {
                into.Add(item);
                count++;
            }
        }

        return count;
    }

    private static void SendRescued(MongoId sessionId, List<Item> rescued)
    {
        if (rescued.Count > 0)
        {
            Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Services.Commerce.MailSendService>()?
                .SendSystemMessageToPlayer(sessionId, "PRO transfer: what was in or on items this version does not have", rescued, 604800L);
        }
    }

    /// <summary>Handed-in materials the new version does not ask for: back to the player by mail (one message).</summary>
    private static int Refund(MongoId sessionId, List<(string Tpl, int Count)> refund, ItemHelper itemHelper)
    {
        if (refund.Count == 0)
        {
            return 0;
        }

        var items = new List<Item>();
        foreach (var (tpl, count) in refund)
        {
            var template = itemHelper.GetItem(new MongoId(tpl));
            if (!template.Key || template.Value == null)
            {
                continue;
            }

            var item = new Item { Id = new MongoId(), Template = new MongoId(tpl), Upd = itemHelper.GenerateUpdForItem(template.Value) ?? new Upd() };
            item.Upd.StackObjectsCount = count;
            items.AddRange(count > 1 ? itemHelper.SplitStack(item) : [item]);
        }

        var mail = Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Services.Commerce.MailSendService>();
        mail?.SendSystemMessageToPlayer(sessionId, "PRO transfer: materials handed in for the hideout that this version does not ask for", items, 604800L);
        return items.Count;
    }

    /// <summary>A list file (key ring, map case): the entries the version knows are written, the others left out.</summary>
    private static int WriteList(string text, string file, Func<JsonNode?, string?> tplOf, Func<string, bool> known, Action<string> skip)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        var list = JsonNode.Parse(text) as JsonArray ?? [];
        var kept = new JsonArray();
        foreach (var node in list)
        {
            var tpl = tplOf(node);
            if (string.IsNullOrEmpty(tpl) || !known(tpl))
            {
                skip(tpl ?? "?");
                continue;
            }

            kept.Add(node?.DeepClone());
        }

        System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        System.IO.File.WriteAllText(file, kept.ToJsonString());
        return kept.Count;
    }

    /// <summary>The profile and every store of the mod that the import replaces, copied to backups\import-(time) first.</summary>
    private static void BackUp(string id)
    {
        var folder = System.IO.Path.Combine(ProLog.Folder, "backups", "import-" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss"));
        System.IO.Directory.CreateDirectory(folder);
        void Copy(string source, string name)
        {
            if (System.IO.File.Exists(source))
            {
                System.IO.File.Copy(source, System.IO.Path.Combine(folder, name), true);
            }
        }

        Copy(System.IO.Path.Combine(AppContext.BaseDirectory, "user", "profiles", id + ".json"), "profile.json");
        Copy(System.IO.Path.Combine(ProLog.Folder, "stash", id, "items.json"), "stash-items.json");
        Copy(System.IO.Path.Combine(ProLog.Folder, "keyring", id + ".json"), "keyring.json");
        Copy(System.IO.Path.Combine(ProLog.Folder, "hideout-progress", id + ".json"), "hideout-progress.json");
        var rent = System.IO.Path.Combine(ProLog.Folder, "rentstash", id);
        if (System.IO.Directory.Exists(rent))
        {
            foreach (var file in System.IO.Directory.GetFiles(rent, "*.json"))
            {
                Copy(file, "rent-" + System.IO.Path.GetFileName(file));
            }
        }

        ProLog.Info("TEST transfer import: backup in " + folder + ".");
    }
}
