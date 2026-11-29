using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace Professional.Server;

/// <summary>
/// Integrity check of the profile's items (decided by the author 2026-11-24, after parts that went onto a weapon stayed in the stash too): an item id
/// lives once in the profile. It runs when the stash screen opens and after its changes were taken. A double whose one copy is a top item of the
/// stash (slot "hideout") and has nothing below it is removed from the stash (the other copy, on a weapon or in the gear, counts); every other double is
/// only written to the log with the parents and slots of its copies (no guess about which one is right).
/// </summary>
public static class ProIntegrity
{
    /// <summary>The message for the player when something was repaired, else null.</summary>
    public static string? Check(PmcData pmc)
    {
        var items = pmc.Inventory?.Items;
        if (items == null)
        {
            return null;
        }

        var stash = pmc.Inventory!.Stash?.ToString() ?? "";
        var doubles = items.GroupBy(x => x.Id.ToString()).Where(g => g.Count() > 1).ToList();
        if (doubles.Count == 0)
        {
            return null;
        }

        var repaired = 0;
        foreach (var group in doubles)
        {
            var copies = group.ToList();
            ProLog.Info("Integrity check: id " + group.Key + " (" + copies[0].Template + ") is in the profile " + copies.Count + " times: "
                + string.Join("; ", copies.Select(x => "parent " + (x.ParentId ?? "none") + ", slot " + (x.SlotId ?? "none"))) + ".");
            var inStash = copies.Where(x => x.ParentId != null && x.ParentId == stash && x.SlotId == "hideout").ToList();
            if (inStash.Count != 1 || copies.Count - inStash.Count < 1)
            {
                ProLog.Info("Integrity check: " + group.Key + " left alone (no single copy in the stash next to others).");
                continue;
            }

            if (items.Any(x => x.ParentId == group.Key))
            {
                ProLog.Info("Integrity check: " + group.Key + " left alone (it has parts or contents below it, the copies cannot be told apart).");
                continue;
            }

            var victim = inStash[0];
            items.RemoveAll(x => ReferenceEquals(x, victim));
            repaired++;
            ProLog.Info("Integrity check: the copy of " + group.Key + " in the stash was removed, the other copy stays.");
        }

        ProLog.Info("Integrity check: " + doubles.Count + " double id(s), " + repaired + " repaired.");
        return repaired > 0 ? repaired + " double item(s) removed from the stash (they were already on a weapon or in your gear)." : null;
    }
}