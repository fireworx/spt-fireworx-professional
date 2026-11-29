using System.Reflection;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.Inventory;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class KeepRateRequest : IRequestData
{
    /// <summary>The chance in percent (0 to 100) that an unpacked case stays; set by the client setting Keep Rate.</summary>
    public int Rate { get; set; } = 50;
}

public sealed class KeepLastResponse
{
    public bool Ok { get; set; }

    /// <summary>True when the last unpack was one of a case that can stay (otherwise there is nothing to tell).</summary>
    public bool Has { get; set; }
    public bool Kept { get; set; }
    public string Name { get; set; } = "";
}

/// <summary>
/// Unpacked cases can stay (author 2026-11-25, replaces the mod KeepLockedCases which skipped the game's own unpack and left the client without an answer): the unpack of
/// SPT runs as it is, and afterwards the usable case of the container (the same table as KeepLockedCases, ScrewTSW, MIT: see THIRD-PARTY-NOTICES.md) is added to the stash
/// with the chance of the client setting Keep Rate (default 50 %). The client is told by <see cref="Last"/> whether the case stayed or cracked.
/// </summary>
public static class ProKeepCase
{
    public static InventoryHelper? Inventory;
    public static ItemHelper? Items;

    private const string WeaponCase = "59fb023c86f7746d0d4b423c";

    // the container that can be unpacked, the case it leaves behind (table of KeepLockedCases 1.0.1, MIT)
    private static readonly Dictionary<string, string> CaseMapping = new()
    {
        { "674078c4a9c9adf0450d59f9", "59fb016586f7746d0d4b423a" }, // opened case -> Money case
        { "674098588466ebb03408b210", "5b7c710788a4506dec015957" }, // opened box -> Lucky Scav Junk box
        { "665732e7ac60f009f270d1ef", WeaponCase },                 // unlocked weapon crate (rare)
        { "665829424de4820934746ce6", WeaponCase },                 // unlocked weapon crate (epic)
        { "665888282c4a1b73af576b77", WeaponCase },                 // unlocked weapon crate (common)
        { "66573310a1657263d816a139", "59fb016586f7746d0d4b423a" }, // unlocked valuables crate (rare) -> Money case
        { "665829a6efd94e2d665b14a8", "59fb016586f7746d0d4b423a" }, // epic
        { "665886abdaadd1069736c539", "59fb016586f7746d0d4b423a" }, // common
        { "665730fa4de4820934746c48", "59fb042886f7746c5005a7b2" }, // unlocked equipment crate (rare) -> Item case
        { "6658291eefd94e2d665b14a4", "59fb042886f7746c5005a7b2" }, // epic
        { "6658876e146af22739040fad", "59fb042886f7746c5005a7b2" }, // common
        { "67cad3226bf74131800752b7", "59fb042886f7746c5005a7b2" }, // equipment crate (battle pass 0)
        { "665732f4464c4b4ba4670fa9", "5aafbcd986f7745e590fff23" }, // unlocked supply crate (rare) -> Medicine case
        { "66582972ac60f009f270d2aa", "5aafbcd986f7745e590fff23" }, // epic
        { "6658892e6e007c6f33662002", "5aafbcd986f7745e590fff23" }, // common
    };

    // event containers: SPT alone (no case)
    private static readonly HashSet<string> Ignored = new()
    {
        "634959225289190e5e773b3b", "63a8970d7108f713591149f5", "63a897c6b1ff6e29734fcc95", "63a898a328e385334e0640a5",
        "6694f4101ae1778e310f4f8e", "6694f418c74d8a180f0f78c0", "6694f423909d2322a8073151",
    };

    private static readonly Dictionary<string, int> Rates = new();
    private static readonly Dictionary<string, (bool Kept, string Name)> LastBySession = new();

    public static void SetRate(string session, int rate) => Rates[session] = Math.Clamp(rate, 0, 100);

    public static int RateOf(string session) => Rates.TryGetValue(session, out var rate) ? rate : 50;

    public static KeepLastResponse Last(string session)
    {
        var response = new KeepLastResponse { Ok = true };
        if (LastBySession.Remove(session, out var last))
        {
            response.Has = true;
            response.Kept = last.Kept;
            response.Name = last.Name;
        }

        return response;
    }

    /// <summary>The case that stays when this container is unpacked, or null (not a container of the list, an event container).</summary>
    public static string? CaseFor(string tpl)
    {
        if (Ignored.Contains(tpl))
        {
            return null;
        }

        if (CaseMapping.TryGetValue(tpl, out var mapped))
        {
            return mapped;
        }

        var template = Items?.GetItem(new MongoId(tpl));
        var name = template?.Value?.Name ?? "";
        return template?.Key == true && (name.Contains("event_container_airdrop", StringComparison.OrdinalIgnoreCase) || name.Contains("arena_weaponcrate", StringComparison.OrdinalIgnoreCase)) ? WeaponCase : null;
    }

    public static void Decide(string session, PmcData pmc, MongoId sessionId, ItemEventRouterResponse output, string containerTpl, string containerName, bool? foundInRaid)
    {
        var caseTpl = CaseFor(containerTpl);
        if (caseTpl == null || Inventory == null || output.Warnings is { Count: > 0 })
        {
            return;
        }

        var rate = RateOf(session);
        var keep = Random.Shared.Next(100) < rate;
        LastBySession[session] = (keep, containerName);
        if (keep)
        {
            var bonus = new Item { Id = new MongoId(), Template = new MongoId(caseTpl) };
            Inventory.AddItemsToStash(sessionId, new AddItemsDirectRequest { ItemsWithModsToAdd = new List<List<Item>> { new() { bonus } }, FoundInRaid = foundInRaid, Callback = null, UseSortingTable = true }, pmc, output);
        }

        ProLog.Info("TEST keep case: " + containerName + " unpacked, the case " + (keep ? "stayed (" + caseTpl + ")" : "cracked") + " (keep rate " + rate + " %) - ok.");
    }
}

public sealed class KeepCaseState
{
    public string Tpl = "";
    public string Name = "";
    public bool? FoundInRaid;
}

public sealed class KeepCasePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InventoryController), "OpenRandomLootContainer");

    // before the unpack: what is being unpacked (the item is gone from the profile afterwards)
    [PatchPrefix]
    public static void Prefix(PmcData pmcData, OpenRandomLootContainerRequestData request, out KeepCaseState? __state)
    {
        __state = null;
        try
        {
            var item = pmcData.Inventory?.Items?.FirstOrDefault(x => x.Id == request.Item);
            if (item != null)
            {
                var name = ProKeepCase.Items?.GetItem(item.Template).Value?.Name ?? item.Template.ToString();
                __state = new KeepCaseState { Tpl = item.Template.ToString(), Name = name, FoundInRaid = item.Upd?.SpawnedInSession };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("keep case (before)", e);
        }
    }

    // after the unpack of SPT: the case that stays
    [PatchPostfix]
    public static void Postfix(PmcData pmcData, MongoId sessionId, ItemEventRouterResponse output, KeepCaseState? __state)
    {
        try
        {
            if (__state != null)
            {
                ProKeepCase.Decide(sessionId.ToString(), pmcData, sessionId, output, __state.Tpl, __state.Name, __state.FoundInRaid);
            }
        }
        catch (Exception e)
        {
            ProLog.Error("keep case (after)", e);
        }
    }
}

/// <summary>Takes the helpers and turns the patch on once the server has started.</summary>
[Injectable(TypePriority = 100000)]
public class ProKeepCaseStart(InventoryHelper inventory, ItemHelper items) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ProKeepCase.Inventory = inventory;
            ProKeepCase.Items = items;
            new KeepCasePatch().Enable();
            ProLog.Info("Keep case: an unpacked case stays with the chance of the client setting Keep Rate (default 50 %).");
        }
        catch (Exception e)
        {
            ProLog.Error("keep case start", e);
        }

        return Task.CompletedTask;
    }
}