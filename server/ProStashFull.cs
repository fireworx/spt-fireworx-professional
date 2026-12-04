using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class StashDeltaRequest : IRequestData
{
    /// <summary>New items (a flat list, parts included); the top ones are placed in the stash by the server.</summary>
    public List<Item>? Added { get; set; }
    /// <summary>Ids of items that left the stash screen (taken out, or moved to be a top item again).</summary>
    public List<string>? Removed { get; set; }
    /// <summary>Items that are still there but changed (stack, contents, place inside a container).</summary>
    public List<Item>? Changed { get; set; }
    /// <summary>Amount per template the carried gear lost since the last time (without things that kept their id).</summary>
    public Dictionary<string, int>? Left { get; set; }
}

public sealed class StashDeltaResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    /// <summary>Items that came from the carried gear got a new id here: old id to new id.</summary>
    public Dictionary<string, string> Renamed { get; set; } = [];
    public string? Where { get; set; }
    /// <summary>The state of the stash after this change (see ProStashFull.RevOf): the client keeps its loaded stash while this is still the state of the server.</summary>
    public string Rev { get; set; } = "";
}

public sealed class StashRevResponse
{
    public bool Ok { get; set; }
    public string Rev { get; set; } = "";
}

public sealed class StashFullResponse
{
    public bool Ok { get; set; }
    public List<Item> Items { get; set; } = [];
    public string Version { get; set; } = "";
    public string Rev { get; set; } = "";
    /// <summary>The id of the stash item itself (first in the list); the client builds the stash from it with the game's own loader, so places and size are the real ones.</summary>
    public string Stash { get; set; } = "";
    public int Width { get; set; } = 10;
    public int Height { get; set; } = 120;
    public string? Error { get; set; }
    /// <summary>TEMPORARY: what the lost-items check did when the screen opened (null = nothing found).</summary>
    public string? Cleaned { get; set; }
}

/// <summary>
/// The whole stash as one flat list for the game's own inventory screen (shown as a container in a hideout zone), and the way back:
/// what the screen holds when it closes replaces what the stash held, except that the stash must not have changed in between.
/// </summary>
public static class ProStashFull
{
    private static (List<Item> Tree, HashSet<string> Ids, string Stash) Current(PmcData pmc)
    {
        var items = pmc.Inventory!.Items!;
        var stash = pmc.Inventory.Stash?.ToString() ?? "";
        var ids = new HashSet<string>(items.Where(x => x.ParentId != null && x.ParentId == stash && x.SlotId == "hideout").Select(x => x.Id.ToString()));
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
        }
        while (grew);
        return (items.Where(x => ids.Contains(x.Id.ToString())).ToList(), ids, stash);
    }

    /// <summary>A short mark of everything that is in the stash and where (places, amounts, pin and lock): equal marks = the same stash. The client keeps its loaded stash while the mark of the server is the one it knows.</summary>
    internal static string RevOf(List<Item> tree)
    {
        long sum = 0;
        foreach (var x in tree)
        {
            var text = x.Id + "|" + x.ParentId + "|" + x.SlotId + "|" + (x.Location == null ? "" : System.Text.Json.JsonSerializer.Serialize(x.Location)) + "|" + x.Upd?.StackObjectsCount + "|" + x.Upd?.PinLockState;
            var h = 17;
            foreach (var c in text)
            {
                h = unchecked(h * 31 + c);
            }

            sum += h;
        }

        return tree.Count + ":" + sum;
    }

    public static StashRevResponse Rev(MongoId sessionId, ProfileHelper profiles)
    {
        var pmc = profiles.GetPmcProfile(sessionId);
        if (pmc?.Inventory?.Items == null)
        {
            return new StashRevResponse();
        }

        var (tree, _, _) = Current(pmc);
        return new StashRevResponse { Ok = true, Rev = RevOf(tree) };
    }

    private static string VersionOf(HashSet<string> ids)
    {
        long sum = 0;
        foreach (var id in ids)
        {
            var h = 17;
            foreach (var c in id)
            {
                h = unchecked(h * 31 + c);
            }

            sum += h;
        }

        return ids.Count + ":" + sum;
    }

    public static StashFullResponse Info(MongoId sessionId, ProfileHelper profiles, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, ItemEventRouterResponse output)
    {
        var response = new StashFullResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No inventory";
                return response;
            }

            response.Cleaned = ProIntegrity.Check(pmc);
            if (services.GetService(typeof(SPTarkov.Server.Core.Helpers.Items.ItemHelper)) is SPTarkov.Server.Core.Helpers.Items.ItemHelper itemHelper)
            {
                ProStash.UnfoldBare(pmc.Inventory.Items, itemHelper); // what an earlier Tidy up folded without a stock
            }

            ProStash.Settle(pmc, services); // items without a place would make the client's stash build fail

            // FALLBACK (notes/fallback/README.md): the lost items check (ProOrphans) was taken out here; put the call back to use it again:
            // response.Cleaned = ProOrphans.Check(sessionId, pmc, services, mail, output);

            var (tree, ids, stash) = Current(pmc);
            var stashItem = pmc.Inventory.Items.FirstOrDefault(x => x.Id.ToString() == stash);
            if (stashItem == null)
            {
                response.Error = "No stash item";
                return response;
            }

            // the stash item itself and everything in it, with the places the items have: the client builds it like the game builds the profile's stash
            response.Items = new List<Item> { stashItem };
            response.Items.AddRange(tree);
            response.Stash = stash;
            response.Version = VersionOf(ids);
            response.Rev = RevOf(tree);
            ProLog.Info("Stash screen: " + response.Items.Count + " item(s) handed out (" + response.Width + "x" + response.Height + ").");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stash screen", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>
    /// What changed in the stash screen since the last time (the client compares with what it got): removed items, new items and
    /// changed items. Only these ids are touched, so nothing that the screen never showed can be lost.
    /// </summary>
    public static StashDeltaResponse Delta(MongoId sessionId, StashDeltaRequest request, ProfileHelper profiles, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, ItemEventRouterResponse output)
    {
        var response = new StashDeltaResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc?.Inventory?.Items == null)
            {
                response.Error = "No inventory";
                return response;
            }

            var items = pmc.Inventory.Items;
            var (_, ids, stash) = Current(pmc);

            // the saved gear follows (author 2026-11-30): what comes into the stash leaves it, what leaves the stash is noted for a raid that never ends
            ProRaidLedger.BeforeDelta(sessionId.ToString(), pmc, items, ids, request.Removed ?? [], request.Added ?? [], request.Changed ?? [], request.Left ?? []);

            var removed = new HashSet<string>((request.Removed ?? []).Where(ids.Contains));
            foreach (var gone in (request.Removed ?? []).Where(x => !ids.Contains(x)))
            {
                ProLog.Info("Stash screen delta: removal of " + gone + " ignored, it is not in the stash tree.");
            }

            var skipped = (request.Removed?.Count ?? 0) - removed.Count;
            items.RemoveAll(x => removed.Contains(x.Id.ToString()));
            ids.ExceptWith(removed);

            // new items: an id lives once in the profile, so what is still in the equipment under that id gets a new one here
            var outside = new HashSet<string>(items.Where(x => !ids.Contains(x.Id.ToString())).Select(x => x.Id.ToString()));
            var added = (request.Added ?? []).GroupBy(x => x.Id.ToString()).Select(g => g.First()).Where(x => !ids.Contains(x.Id.ToString())).ToList();
            foreach (var item in added)
            {
                var id = item.Id.ToString();
                if (outside.Contains(id))
                {
                    response.Renamed[id] = new MongoId().ToString();
                }
            }

            if (added.Count > 0)
            {
                // the screen is a faithful copy of the stash, so its places are valid: top items keep the place the player gave them
                var fresh = added.Select(item =>
                {
                    var id = item.Id.ToString();
                    var parent = item.ParentId != null && response.Renamed.TryGetValue(item.ParentId, out var movedParent) ? movedParent : item.ParentId;
                    var copy = response.Renamed.TryGetValue(id, out var newId) ? item with { Id = new MongoId(newId), ParentId = parent } : parent != item.ParentId ? item with { ParentId = parent } : item;
                    // an item whose parent is neither the stash nor an item of the stash is a top item: it goes into the stash
                    var known = copy.ParentId != null && (copy.ParentId == stash || ids.Contains(copy.ParentId) || added.Any(a => (response.Renamed.TryGetValue(a.Id.ToString(), out var n) ? n : a.Id.ToString()) == copy.ParentId));
                    return !known ? copy with { ParentId = stash, SlotId = "hideout" } : copy.ParentId == stash ? copy with { SlotId = "hideout" } : copy;
                }).ToList();
                items.AddRange(fresh);
                foreach (var item in fresh)
                {
                    ids.Add(item.Id.ToString());
                }
            }

            var changedCount = 0;
            foreach (var change in request.Changed ?? [])
            {
                var id = change.Id.ToString();
                var index = items.FindIndex(x => x.Id.ToString() == id);
                var changeParent = change.ParentId ?? (index >= 0 && ids.Contains(id) ? stash : null);
                if (index < 0 || !ids.Contains(id) || changeParent == null)
                {
                    skipped++;
                    ProLog.Info("Stash screen delta: change of " + id + " (" + change.Template + ") skipped: " + (index < 0 ? "not in the profile" : !ids.Contains(id) ? "not in the stash tree" : "no parent") + ", parent " + (change.ParentId ?? "none") + ", slot " + (change.SlotId ?? "none") + ".");
                    continue;
                }

                var parent = response.Renamed.TryGetValue(changeParent, out var movedParent) ? movedParent : changeParent;
                items[index] = items[index] with { ParentId = parent, SlotId = parent == stash ? "hideout" : change.SlotId, Location = change.Location, Upd = change.Upd };
                changedCount++;
            }

            ProIntegrity.Check(pmc);
            response.Rev = RevOf(Current(pmc).Tree);
            ProLog.Info("Stash screen delta: " + removed.Count + " removed, " + added.Count + " added (" + response.Renamed.Count + " new ids), " + changedCount + " changed, " + skipped + " not found.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("stash screen", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
