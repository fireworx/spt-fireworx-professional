using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Inventory;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Routers;

namespace Professional.Server;

public sealed class UnpackRequest : IRequestData
{
    /// <summary>The id of the container to unpack.</summary>
    public string Item { get; set; } = "";

    /// <summary>A rented stash: the container with its parts as the client holds them (the rented stash is not part of the profile); empty for the stash of the profile.</summary>
    public List<Item>? Items { get; set; }

    /// <summary>The trader whose rented stash it is (the loot comes as his message); empty in the hideout (a system message).</summary>
    public string? TraderId { get; set; }

    /// <summary>The stash of the profile (the client has closed the inventory, so it is saved): what comes out stays in the stash, only what finds no place there is mailed.</summary>
    public bool ToStash { get; set; }
}

public sealed class UnpackResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }

    /// <summary>The container can leave a case behind (see <see cref="ProKeepCase"/>): Kept tells whether it stayed.</summary>
    public bool Has { get; set; }
    public bool Kept { get; set; }
    public string Name { get; set; } = "";

    /// <summary>How many items were sent to the player's messages.</summary>
    public int Sent { get; set; }

    /// <summary>How many items stayed in the stash.</summary>
    public int InStash { get; set; }
}

/// <summary>
/// Unpacking a container in a raid (author 2026-11-25): the game's own way goes through the operation queue of the backend session, whose answer does not reach the client in a
/// raid (the second unpack never left the client). Here the client asks by a route of its own and the server does what SPT does for the unpack
/// (<c>InventoryController.OpenRandomLootContainer</c>, with the chance of the kept case, see <see cref="ProKeepCase"/>).
/// </summary>
public static class ProUnpack
{
    public static UnpackResponse Run(MongoId sessionId, UnpackRequest request, ProfileHelper profiles, InventoryController inventory, EventOutputHolder outputs, SPTarkov.Server.Core.Services.Commerce.MailSendService mail)
    {
        var response = new UnpackResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var items = pmc?.Inventory?.Items;
            if (pmc == null || items == null)
            {
                response.Error = "No inventory";
                return response;
            }

            var before = items.Select(x => x.Id.ToString()).ToHashSet();
            // a stash of a trader, or an item the saved stash does not know yet (just put in): the client sends the container with its parts
            var rented = !before.Contains(request.Item) && request.Items is { Count: > 0 };
            if (rented)
            {
                var stash = pmc.Inventory!.Stash?.ToString() ?? "";
                if (request.Items!.Any(x => before.Contains(x.Id.ToString())))
                {
                    response.Error = "Those items exist in the profile already";
                    return response;
                }

                // the container (with its parts) is put into the stash of the profile for the moment
                items.AddRange(request.Items!.Select(x => x.Id.ToString() == request.Item ? x with { ParentId = stash, SlotId = "hideout", Location = new ItemLocation { X = 0, Y = 0, R = ItemRotation.Horizontal, IsSearched = true } } : x));
            }
            else if (!before.Contains(request.Item))
            {
                response.Error = "That item is not in the saved stash: close the inventory once and try again";
                return response;
            }

            var output = outputs.GetOutput(sessionId);
            inventory.OpenRandomLootContainer(pmc, new OpenRandomLootContainerRequestData { Action = "OpenRandomLootContainer", Item = new MongoId(request.Item) }, sessionId, output);
            outputs.ResetOutput(sessionId);

            var stillThere = items.Any(x => x.Id.ToString() == request.Item);
            var last = ProKeepCase.Last(sessionId.ToString());
            response.Has = last.Has;
            response.Kept = last.Kept;
            response.Name = last.Name;
            // what came out of it (the loot and a case that stayed) leaves the profile again and comes by mail: the stash screens keep copies of their own, and a message can
            // be collected anywhere (author 2026-11-25)
            var fresh = items.Where(x => !before.Contains(x.Id.ToString()) && x.Id.ToString() != request.Item).ToList();
            if (request.ToStash && !rented)
            {
                // the stash of the profile keeps what lies in it (the inventory is opened again by the client); only what SPT put somewhere else (the sorting table) is mailed
                var stashId = pmc.Inventory!.Stash?.ToString() ?? "";
                var under = items.Where(x => x.ParentId == stashId && x.SlotId == "hideout").Select(x => x.Id.ToString()).ToHashSet();
                bool grew;
                do
                {
                    grew = false;
                    foreach (var other in items)
                    {
                        if (other.ParentId != null && under.Contains(other.ParentId) && under.Add(other.Id.ToString()))
                        {
                            grew = true;
                        }
                    }
                }
                while (grew);
                response.InStash = fresh.Count(x => under.Contains(x.Id.ToString()));
                var outside = fresh.Where(x => !under.Contains(x.Id.ToString())).Select(x => x.Id.ToString()).ToHashSet();
                fresh = fresh.Where(x => outside.Contains(x.Id.ToString())).ToList();
                items.RemoveAll(x => outside.Contains(x.Id.ToString()));
            }
            else
            {
                items.RemoveAll(x => !before.Contains(x.Id.ToString()));
            }

            if (stillThere)
            {
                response.Error = "The unpack did not work (no room in the stash?)";
                return response;
            }

            if (fresh.Count > 0)
            {
                var ids = fresh.Select(x => x.Id.ToString()).ToHashSet();
                var parcel = fresh.Select(x =>
                {
                    var isRoot = x.ParentId == null || !ids.Contains(x.ParentId);
                    return isRoot ? x with { ParentId = null, SlotId = null, Location = null } : x;
                }).ToList();
                var text = "The loot of the unpacked container" + (response.Has ? (response.Kept ? ", and the case stayed." : ", but the case cracked.") : ".");
                if (string.IsNullOrEmpty(request.TraderId))
                {
                    mail.SendSystemMessageToPlayer(sessionId, text, parcel, ProMailKeep.Seconds(sessionId));
                }
                else
                {
                    mail.SendDirectNpcMessageToPlayer(sessionId, request.TraderId, SPTarkov.Server.Core.Models.Enums.MessageType.MessageWithItems, text, parcel, ProMailKeep.Seconds(sessionId));
                }
            }

            response.Sent = fresh.Count;
            response.Ok = true;
            ProLog.Info("TEST unpack route: " + request.Item + " unpacked in the " + (rented ? "rented" : "saved") + " stash, " + response.InStash + " item(s) in the stash, " + response.Sent + " item(s) sent by mail" + (response.Has ? ", the case " + (response.Kept ? "stayed" : "cracked") : "") + " - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("unpack", e);
            response.Error = (e.InnerException ?? e).Message;
        }

        return response;
    }
}