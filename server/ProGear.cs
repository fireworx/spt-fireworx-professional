using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class GearMoveRequest : IRequestData
{
    /// <summary>The item that moves (with everything on and in it).</summary>
    public string? Item { get; set; }
    /// <summary>The item the target belongs to: the equipment for a slot, a container item for its grid, the stash for the stash grid.</summary>
    public string? ToId { get; set; }
    /// <summary>The slot name or the grid id inside that item ("hideout" for the stash grid).</summary>
    public string? Container { get; set; }
    /// <summary>The place in a grid (x, y, r), none for a slot.</summary>
    public object? Location { get; set; }
    /// <summary>A second item that moves in the same step (a swap: the one that was in the slot goes where the first one was).</summary>
    public string? Item2 { get; set; }
    public string? ToId2 { get; set; }
    public string? Container2 { get; set; }
    public object? Location2 { get; set; }
}

public sealed class GearPinRequest : IRequestData
{
    public string? Item { get; set; }
    /// <summary>0 free, 1 pinned, 2 locked.</summary>
    public int State { get; set; }
}

public sealed class GearSyncRequest : IRequestData
{
    /// <summary>The whole worn gear as the game has it now (flat items, the equipment item itself among them).</summary>
    public List<SPTarkov.Server.Core.Models.Eft.Common.Tables.Item>? Items { get; set; }
}

public sealed class GearMoveResponse : ProResponse
{

}

/// <summary>
/// The worn gear in the main menu (author 2026-12-02: the server is the truth): a move between the equipment and the stash, or inside the equipment, is made here on the
/// profile with the virtual stash attached (the route runs inside the stash store's Around, so an item coming from the stash is found and one going to it is kept).
/// The window of the client checks the geometry with the game's own simulation first; this checks that the things exist and that nothing is put into itself.
/// </summary>
public static class ProGear
{
    /// <summary>The place of the item as the client sent it (a JSON number or object) in the form SPT 5.0 wants: a grid place or the index of a cartridge stack.</summary>
    private static SPTarkov.Server.Core.Models.Eft.Common.Tables.ItemLocationOrIndex? AsLocation(object? raw)
    {
        switch (raw)
        {
            case null:
                return null;
            case SPTarkov.Server.Core.Models.Eft.Common.Tables.ItemLocation place:
                return new SPTarkov.Server.Core.Models.Eft.Common.Tables.ItemLocationOrIndex(place);
            case int index:
                return new SPTarkov.Server.Core.Models.Eft.Common.Tables.ItemLocationOrIndex(index);
            case System.Text.Json.JsonElement element when element.ValueKind == System.Text.Json.JsonValueKind.Number:
                return new SPTarkov.Server.Core.Models.Eft.Common.Tables.ItemLocationOrIndex(element.GetInt32());
            case System.Text.Json.JsonElement element when element.ValueKind == System.Text.Json.JsonValueKind.Object:
                var parsed = System.Text.Json.JsonSerializer.Deserialize<SPTarkov.Server.Core.Models.Eft.Common.Tables.ItemLocation>(element.GetRawText());
                return parsed == null ? null : new SPTarkov.Server.Core.Models.Eft.Common.Tables.ItemLocationOrIndex(parsed);
            default:
                return null;
        }
    }

    public static GearMoveResponse Move(MongoId sessionId, GearMoveRequest request, ProfileHelper profiles)
    {
        var response = new GearMoveResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            if (pmc?.Inventory == null || items == null)
            {
                response.Error = "No inventory";
                return response;
            }

            var steps = new List<(string Item, string ToId, string Container, object? Location)> { (request.Item ?? "", request.ToId ?? "", request.Container ?? "", request.Location) };
            if (!string.IsNullOrEmpty(request.Item2))
            {
                steps.Add((request.Item2, request.ToId2 ?? "", request.Container2 ?? "", request.Location2));
            }

            // everything is checked before anything is changed (a swap is made whole or not at all)
            foreach (var step in steps)
            {
                var error = Check(pmc.Inventory, items, step.Item, step.ToId, step.Container, steps.Select(s => s.Item).ToHashSet());
                if (error != null)
                {
                    response.Error = error;
                    return response;
                }
            }

            foreach (var step in steps)
            {
                var index = items.FindIndex(x => x.Id.ToString() == step.Item);
                var old = items[index];
                items[index] = old with { ParentId = step.ToId, SlotId = step.Container, Location = AsLocation(step.Location) };
                ProLog.Info("Gear move: " + step.Item + " (" + old.Template + ") from " + (old.SlotId ?? "?") + " to " + step.Container + " of " + step.ToId + ".");
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("gear move", e);
        }

        return response;
    }

    /// <summary>
    /// The worn gear in the hideout and in a raid (author 2026-12-02: what is in the character is saved on the server too): the client sends the whole gear after every change, and the equipment tree of the
    /// profile is replaced by it. Items that left for the stash are in the stash already (the stash was sent first), so they are not touched; items that came out of the stash are taken over from the snapshot.
    /// </summary>
    public static GearMoveResponse Sync(MongoId sessionId, GearSyncRequest request, ProfileHelper profiles)
    {
        var response = new GearMoveResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            var equipment = pmc?.Inventory?.Equipment?.ToString();
            if (items == null || string.IsNullOrEmpty(equipment) || request.Items == null)
            {
                response.Error = "No inventory";
                return response;
            }

            var snapshot = request.Items.Where(x => x.Id.ToString() != equipment).ToList();
            var ids = snapshot.Select(x => x.Id.ToString()).ToHashSet();
            if (snapshot.Count == 0 || ids.Count != snapshot.Count)
            {
                response.Error = "The snapshot is empty or has an id twice";
                return response;
            }

            // every item of the snapshot hangs on the equipment or on another item of the snapshot
            if (snapshot.Any(x => x.ParentId != equipment && (x.ParentId == null || !ids.Contains(x.ParentId))))
            {
                response.Error = "The snapshot has an item without a parent in the equipment";
                return response;
            }

            var tree = new HashSet<string>();
            var grown = true;
            while (grown)
            {
                grown = false;
                foreach (var item in items)
                {
                    var id = item.Id.ToString();
                    if (!tree.Contains(id) && item.ParentId != null && (item.ParentId == equipment || tree.Contains(item.ParentId)))
                    {
                        tree.Add(id);
                        grown = true;
                    }
                }
            }

            var removed = items.RemoveAll(x => tree.Contains(x.Id.ToString()) || ids.Contains(x.Id.ToString()));
            items.AddRange(snapshot);
            ProLog.Info("Gear sync: " + snapshot.Count + " item(s) of the worn gear taken over (" + removed + " replaced).");
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("gear sync", e);
        }

        return response;
    }

    /// <summary>Pin or lock of an item (the PIN / LOCK of the menu), also for what is worn.</summary>
    public static GearMoveResponse Pin(MongoId sessionId, GearPinRequest request, ProfileHelper profiles)
    {
        var response = new GearMoveResponse();
        try
        {
            var items = profiles.GetPmcProfile(sessionId)?.Inventory?.Items;
            var index = items?.FindIndex(x => x.Id.ToString() == request.Item) ?? -1;
            if (items == null || index < 0)
            {
                response.Error = "The item is not in the profile or the stash";
                return response;
            }

            var old = items[index];
            var upd = old.Upd ?? new SPTarkov.Server.Core.Models.Eft.Common.Tables.Upd();
            items[index] = old with { Upd = upd with { PinLockState = request.State <= 0 ? null : (SPTarkov.Server.Core.Models.Eft.Common.Tables.PinLockState)Math.Min(2, request.State) } };
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("gear pin", e);
        }

        return response;
    }

    /// <summary>Null when the move is possible: the things exist, the stash and the equipment stay where they are, nothing goes into itself.</summary>
    private static string? Check(SPTarkov.Server.Core.Models.Eft.Common.Tables.BotBaseInventory inventory, List<SPTarkov.Server.Core.Models.Eft.Common.Tables.Item> items, string item, string toId, string container, HashSet<string> moving)
    {
        if (string.IsNullOrEmpty(item) || string.IsNullOrEmpty(toId) || string.IsNullOrEmpty(container))
        {
            return "The request is incomplete";
        }

        if (!items.Any(x => x.Id.ToString() == item))
        {
            return "The item is not in the profile or the stash";
        }

        var target = items.Find(x => x.Id.ToString() == toId);
        if (target == null)
        {
            return "The target is not in the profile or the stash";
        }

        if (item == inventory.Stash?.ToString() || item == inventory.Equipment?.ToString())
        {
            return "The stash and the equipment themselves do not move";
        }

        // nothing goes into itself or into something that sits on it (what moves in the same step counts as moved, so a swap passes)
        var guard = target;
        for (var steps = 0; guard != null && steps < 64; steps++)
        {
            if (guard.Id.ToString() == item)
            {
                return "An item cannot be put into itself";
            }

            var parent = guard.ParentId;
            guard = parent == null ? null : items.Find(x => x.Id.ToString() == parent);
        }

        return null;
    }
}
