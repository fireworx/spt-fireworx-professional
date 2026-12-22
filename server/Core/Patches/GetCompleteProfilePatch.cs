using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using Professional.Server.Core.Services;

namespace Professional.Server.Core.Patches;

public sealed class GetCompleteProfilePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ProfileHelper).GetMethod(nameof(ProfileHelper.GetCompleteProfile))!;
    }

    /// <summary>
    /// SPT 5.0 (author 2026-12-07): the game keeps a list of unlocked locations in the profile (UnlockedLocations); a map that is not in it shows as "unknown" in the map selection.
    /// Every map that can be played is entered, with its id and its name (the profile held only Interchange).
    /// </summary>
    private static readonly string[] AllLocations =
    [
        "bigmap", "Customs", "factory4_day", "factory4_night", "Factory", "Woods", "Shoreline", "Interchange", "RezervBase", "ReserveBase", "Lighthouse",
        "TarkovStreets", "Streets of Tarkov", "Sandbox", "Sandbox_high", "Sandbox_start", "laboratory", "laboratory_dark", "Laboratory", "Labyrinth", "Terminal", "Icebreaker",
    ];

    private static readonly Dictionary<string, int> Examined = new();
    private static List<MongoId>? _allItems;

    /// <summary>
    /// Every item is examined and read in the handbook (author 2026-12-14, always, no setting): names, values and the handbook are known from the start, no entry is marked new.
    /// In the profile false = examined, true = examined and read (SPT: FlagItemsAsInspectedAndRewardXp / ReadEncyclopedia). The item table is read once; a profile is gone
    /// through again only when the table or the profile changed.
    /// </summary>
    private static void ExamineAll(PmcData pmc)
    {
        try
        {
            if (_allItems == null)
            {
                var table = ReflectionUtil.GetService<SPTarkov.Server.Core.Models.Spt.Tables.TemplateTable>();
                System.Collections.IDictionary? items = table?.Items;
                if (items == null || items.Count == 0)
                {
                    return;
                }

                var list = new List<MongoId>();
                foreach (System.Collections.DictionaryEntry entry in items)
                {
                    if (Professional.Server.ProHideout.Prop(entry.Value, "Type")?.ToString() != "Item")
                    {
                        continue; // the nodes of the tree are no items
                    }

                    list.Add(entry.Key is MongoId id ? id : new MongoId(entry.Key.ToString()!));
                }

                _allItems = list;
            }

            var key = pmc.Id?.ToString() ?? "";
            pmc.Encyclopedia ??= new Dictionary<MongoId, bool>();
            if (Examined.TryGetValue(key, out var count) && count == pmc.Encyclopedia.Count && pmc.Encyclopedia.Count >= _allItems.Count)
            {
                return;
            }

            var added = 0;
            var read = 0;
            foreach (var id in _allItems)
            {
                if (!pmc.Encyclopedia.TryGetValue(id, out var was))
                {
                    added++;
                }
                else if (was)
                {
                    continue;
                }
                else
                {
                    read++;
                }

                pmc.Encyclopedia[id] = true;
            }

            Examined[key] = pmc.Encyclopedia.Count;
            if (added + read > 0)
            {
                Professional.Server.ProLog.Info("TEST examined: " + added + " item(s) newly examined and " + read + " examined one(s) marked read in the handbook for " + key + " (" + pmc.Encyclopedia.Count + " known of " + _allItems.Count + ") - ok.");
            }
        }
        catch (Exception e)
        {
            Professional.Server.ProLog.Error("examine all", e);
        }
    }

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, ref List<PmcData> __result)
    {
        foreach (var each in __result ?? [])
        {
            if (each == null)
            {
                continue;
            }

            ExamineAll(each);
            each.UnlockedLocations ??= [];
            foreach (var location in AllLocations)
            {
                if (!each.UnlockedLocations.Contains(location))
                {
                    each.UnlockedLocations.Add(location);
                }
            }
        }

        if (!ProService.ShouldApplyProfiRules(sessionId))
        {
            return;
        }

        if (__result.Count == 0)
        {
            return;
        }

        var pmc = __result[0];
        StateService.WithState(sessionId, state => HideoutService.UpdateTraderAccess(pmc, state));
    }
}