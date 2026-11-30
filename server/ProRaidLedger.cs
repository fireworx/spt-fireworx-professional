using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

/// <summary>Something that left the stash in the running raid: a whole item with what is in it, or an amount of a stack.</summary>
public sealed class LedgerEntry
{
    /// <summary>The items of a whole thing, the first one is its root; empty for an amount.</summary>
    public List<Item> Items { get; set; } = [];
    public string Tpl { get; set; } = "";
    public int Amount { get; set; }
}

public sealed class LedgerUsed
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public int Count { get; set; }
}

public sealed class LedgerRequest : IRequestData
{
    /// <summary>used: what was taken from the carried gear for something the server keeps (paid, sent, put on the key ring).</summary>
    public List<LedgerUsed> Used { get; set; } = [];
}

public sealed class LedgerResponse
{
    public bool Ok { get; set; }
    public int Restored { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// "C safe" (author 2026-11-30, notes/PLAN-RaidStashSchutz.md): the stash is saved at once, the carried gear only when the raid ends. So that closing the game in a raid neither doubles nor loses
/// anything: what goes from the gear into the stash is taken out of the saved profile at once; what goes from the stash into the gear is only noted here, and if the raid never ends properly it
/// is back in the stash at the next start of the game. Nothing is ever added to the saved gear.
/// </summary>
public static class ProRaidLedger
{
    private static readonly object Lock = new();
    internal static JsonUtil? Json;

    private static string FileOf(string profile) => System.IO.Path.Combine(ProLog.Folder, "raidledger", profile + ".json");

    private static List<LedgerEntry> Load(string profile) =>
        Json != null && File.Exists(FileOf(profile)) ? Json.Deserialize<List<LedgerEntry>>(File.ReadAllText(FileOf(profile))) ?? [] : [];

    private static void Save(string profile, List<LedgerEntry> entries)
    {
        if (Json == null)
        {
            return;
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(FileOf(profile))!);
        File.WriteAllText(FileOf(profile), Json.Serialize(entries) ?? "[]");
    }

    /// <summary>The raid ended properly: the profile has what was carried.</summary>
    internal static void Clear(string profile)
    {
        lock (Lock)
        {
            if (File.Exists(FileOf(profile)))
            {
                File.Delete(FileOf(profile));
            }
        }
    }

    private static int Count(Item item) => Math.Max(1, ProHideout.StackOf(item));

    private static List<Item> Subtree(List<Item> all, Item root)
    {
        var tree = new List<Item> { root };
        for (var i = 0; i < tree.Count; i++)
        {
            var id = tree[i].Id.ToString();
            tree.AddRange(all.Where(x => x.ParentId == id));
        }

        return tree;
    }

    /// <summary>Takes up to amount of a kind off the noted entries; returns what is left over.</summary>
    private static int Cancel(List<LedgerEntry> entries, string tpl, int amount)
    {
        foreach (var entry in entries.Where(e => e.Tpl == tpl).ToList())
        {
            if (amount <= 0)
            {
                break;
            }

            var take = Math.Min(amount, entry.Amount);
            entry.Amount -= take;
            amount -= take;
            if (entry.Amount <= 0)
            {
                entries.Remove(entry);
            }
            else if (entry.Items.Count > 0)
            {
                entry.Items = []; // a stack that went back in part: only the amount counts now
            }
        }

        return amount;
    }

    /// <summary>
    /// Called before a change of the stash screen is applied. items = the whole profile (the stash is attached), stashIds = the ids in the stash now. Takes what comes into the stash out of the
    /// saved gear and notes what leaves it.
    /// </summary>
    internal static void BeforeDelta(string profile, PmcData pmc, List<Item> items, HashSet<string> stashIds, IReadOnlyCollection<string> removed, IReadOnlyCollection<Item> added, IReadOnlyCollection<Item> changed, Dictionary<string, int> left)
    {
        try
        {
            lock (Lock)
            {
                var entries = Load(profile);
                var equipmentRoot = pmc.Inventory?.Equipment?.ToString() ?? "";
                var equipment = new HashSet<string>(Subtree(items, new Item { Id = new MongoId(equipmentRoot) }).Skip(1).Select(x => x.Id.ToString()));
                var addedIds = new HashSet<string>(added.Select(x => x.Id.ToString()));
                int noted = 0, taken = 0;
                // what the stash loses and gains in the same change is a move inside it; only what the client saw leaving the carried gear is taken from the saved one
                var down = new Dictionary<string, int>();
                var fromGear = new Dictionary<string, int>(left);

                void Down(string tpl, int amount) => down[tpl] = down.GetValueOrDefault(tpl) + amount;

                void Up(string tpl, int amount)
                {
                    var inside = Math.Min(amount, down.GetValueOrDefault(tpl));
                    if (inside > 0)
                    {
                        down[tpl] -= inside;
                        Cancel(entries, tpl, inside);
                    }

                    var carriedPart = Math.Min(amount - inside, fromGear.GetValueOrDefault(tpl));
                    if (carriedPart <= 0)
                    {
                        return; // from a message or a trader: nothing of the gear
                    }

                    fromGear[tpl] -= carriedPart;
                    var rest = Cancel(entries, tpl, carriedPart);
                    foreach (var carried in items.Where(x => equipment.Contains(x.Id.ToString()) && x.Template.ToString() == tpl).ToList())
                    {
                        if (rest <= 0)
                        {
                            break;
                        }

                        var take = Math.Min(rest, Count(carried));
                        rest -= take;
                        taken++;
                        if (take >= Count(carried))
                        {
                            items.Remove(carried);
                            equipment.Remove(carried.Id.ToString());
                        }
                        else if (carried.Upd != null)
                        {
                            carried.Upd.StackObjectsCount = Count(carried) - take;
                        }
                    }
                }

                // out of the stash: whole things by their roots, with a copy of everything in them
                var gone = new HashSet<string>(removed.Where(stashIds.Contains));
                foreach (var item in items.Where(x => gone.Contains(x.Id.ToString()) && (x.ParentId == null || !gone.Contains(x.ParentId))).ToList())
                {
                    var tree = Subtree(items, item).Where(x => gone.Contains(x.Id.ToString())).ToList();
                    entries.Add(new LedgerEntry { Items = tree.Select(x => x with { }).ToList(), Tpl = item.Template.ToString(), Amount = Count(item) });
                    noted++;
                    foreach (var part in tree)
                    {
                        Down(part.Template.ToString(), Count(part));
                    }
                }

                // stacks that stay: a part split off is noted; an amount merged in is counted after all losses
                var gains = new List<(string Tpl, int Amount)>();
                foreach (var change in changed)
                {
                    var old = items.FirstOrDefault(x => x.Id.ToString() == change.Id.ToString());
                    if (old == null || !stashIds.Contains(old.Id.ToString()))
                    {
                        continue;
                    }

                    var tpl = old.Template.ToString();
                    var more = Count(change) - Count(old);
                    if (more < 0)
                    {
                        entries.Add(new LedgerEntry { Tpl = tpl, Amount = -more });
                        noted++;
                        Down(tpl, -more);
                    }
                    else if (more > 0)
                    {
                        gains.Add((tpl, more));
                    }
                }

                foreach (var (tpl, amount) in gains)
                {
                    Up(tpl, amount);
                }

                // into the stash: a thing that was noted is just crossed off; one the saved gear holds leaves it
                foreach (var item in added.Where(x => !stashIds.Contains(x.Id.ToString())).ToList())
                {
                    var id = item.Id.ToString();
                    var note = entries.FirstOrDefault(e => e.Items.Count > 0 && e.Items[0].Id.ToString() == id);
                    if (note != null)
                    {
                        entries.Remove(note);
                        continue;
                    }

                    var carried = equipment.Contains(id) ? items.FirstOrDefault(x => x.Id.ToString() == id) : null;
                    if (carried == null)
                    {
                        Up(item.Template.ToString(), Count(item)); // a split part under a new id, or something from a message

                        continue;
                    }

                    var tree = Subtree(items, carried);
                    // what the player had taken out of it before (in the gear, not saved) must not vanish with it
                    foreach (var other in tree.Skip(1).Where(x => !addedIds.Contains(x.Id.ToString())).ToList())
                    {
                        entries.Add(new LedgerEntry { Items = [other with { }], Tpl = other.Template.ToString(), Amount = Count(other) });
                    }

                    var ids = new HashSet<string>(tree.Select(x => x.Id.ToString()));
                    items.RemoveAll(x => ids.Contains(x.Id.ToString()));
                    equipment.ExceptWith(ids);
                    taken++;
                }

                Save(profile, entries);
                if (noted + taken > 0)
                {
                    ProLog.Info("TEST raid ledger: " + noted + " note(s) of what left the stash, " + taken + " thing(s) taken out of the saved gear, " + entries.Count + " note(s) open - ok.");
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("raid ledger", e);
        }
    }

    /// <summary>Taken from the carried gear for something the server keeps: it must not come back to the stash.</summary>
    public static LedgerResponse Used(MongoId sessionId, LedgerRequest request)
    {
        lock (Lock)
        {
            try
            {
                var entries = Load(sessionId.ToString());
                if (entries.Count > 0)
                {
                    foreach (var used in request.Used)
                    {
                        var note = entries.FirstOrDefault(e => e.Items.Count > 0 && e.Items[0].Id.ToString() == used.Id);
                        if (note != null)
                        {
                            entries.Remove(note);
                        }
                        else
                        {
                            Cancel(entries, used.Tpl, Math.Max(1, used.Count));
                        }
                    }

                    Save(sessionId.ToString(), entries);
                }

                return new LedgerResponse { Ok = true };
            }
            catch (Exception e)
            {
                ProLog.Error("raid ledger (used)", e);
                return new LedgerResponse { Error = e.Message };
            }
        }
    }

    /// <summary>The game was just started: notes that are still there belong to a raid that never ended; what they hold goes back into the stash.</summary>
    public static LedgerResponse Start(MongoId sessionId, ProfileHelper profiles, IServiceProvider services, SPTarkov.Server.Core.Services.Commerce.MailSendService mail, EventOutputHolder outputs)
    {
        lock (Lock)
        {
            var response = new LedgerResponse { Ok = true };
            try
            {
                var pmc = profiles.GetPmcProfile(sessionId);
                var entries = Load(sessionId.ToString());
                if (pmc?.Inventory?.Items == null || entries.Count == 0)
                {
                    return response;
                }

                var have = new HashSet<string>(pmc.Inventory.Items.Select(x => x.Id.ToString()));
                foreach (var entry in entries)
                {
                    List<Item> back;
                    if (entry.Items.Count > 0)
                    {
                        if (have.Contains(entry.Items[0].Id.ToString()))
                        {
                            continue; // it is there (saved gear or stash)
                        }

                        back = entry.Items.Where(x => x == entry.Items[0] || !have.Contains(x.Id.ToString())).ToList();
                        back[0] = back[0] with { ParentId = null, SlotId = null, Location = null };
                    }
                    else
                    {
                        back = [new Item { Id = new MongoId(), Template = new MongoId(entry.Tpl), Upd = new Upd { StackObjectsCount = entry.Amount } }];
                    }

                    ProStash.Put(sessionId, pmc, back, services, mail, outputs.GetOutput(sessionId));
                    response.Restored++;
                }

                Save(sessionId.ToString(), []);
                ProLog.Info("TEST raid ledger: the last raid never ended, " + response.Restored + " thing(s) taken out of the stash in it are back in the stash - ok.");
            }
            catch (Exception e)
            {
                ProLog.Error("raid ledger (start)", e);
                response.Ok = false;
                response.Error = e.Message;
            }

            return response;
        }
    }
}
