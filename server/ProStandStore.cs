using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class StandData
{
    public List<Item> Items { get; set; } = [];
}

/// <summary>
/// What lies on the stands (weapon stands, equipment presets stand, place of fame) is kept in a JSON file of the server (stands\{profile}\items.json), not in the profile of the game
/// (author 2026-11-26, notes/PLAN-Hideout.md "Daten in JSON"): the player never enters the real hideout, only our menus show the stands. The stand code itself still works on the item list of the
/// profile, so around every request the items are put back into it (Attach) and taken out again afterwards (Detach). There is no migration of old profiles (author 2026-11-27: the character is reset).
/// </summary>
public static class ProStandStore
{
    private static readonly object Gate = new();

    private static string FileOf(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "stands", ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown", "items.json");

    internal static T Around<T>(MongoId sessionId, ProfileHelper profiles, IServiceProvider services, HideoutTable table, Func<T> work)
    {
        lock (Gate)
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var json = services.GetService(typeof(JsonUtil)) as JsonUtil;
            if (pmc?.Inventory?.Items == null || json == null)
            {
                return work();
            }

            Attach(pmc, json);
            try
            {
                return work();
            }
            finally
            {
                Detach(pmc, table, json);
            }
        }
    }

    private static void Attach(PmcData pmc, JsonUtil json)
    {
        try
        {
            var file = FileOf(pmc);
            if (!File.Exists(file))
            {
                return;
            }

            var data = json.Deserialize<StandData>(File.ReadAllText(file));
            var items = pmc.Inventory!.Items!;
            var have = new HashSet<string>(items.Select(i => i.Id.ToString()));
            var added = 0;
            foreach (var item in data?.Items ?? [])
            {
                if (have.Add(item.Id.ToString()))
                {
                    items.Add(item);
                    added++;
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stands store attach", e);
        }
    }

    private static void Detach(PmcData pmc, HideoutTable table, JsonUtil json)
    {
        try
        {
            var items = pmc.Inventory!.Items!;
            var roots = new HashSet<string>();
            foreach (var area in ProStands.StandAreas)
            {
                var id = ProStands.ContainerOf(pmc, area, table);
                if (id != null)
                {
                    roots.Add(id);
                }
            }

            // everything below the containers of the stands
            var below = new HashSet<string>();
            bool grew;
            do
            {
                grew = false;
                foreach (var item in items)
                {
                    if (item.ParentId != null && (roots.Contains(item.ParentId) || below.Contains(item.ParentId)) && below.Add(item.Id.ToString()))
                    {
                        grew = true;
                    }
                }
            } while (grew);

            var file = FileOf(pmc);
            var first = !File.Exists(file);
            if (below.Count == 0 && first)
            {
                return; // nothing on the stands and no file yet
            }

            var moved = items.Where(i => below.Contains(i.Id.ToString())).ToList();
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, json.Serialize(new StandData { Items = moved }) ?? "{}");
            items.RemoveAll(i => below.Contains(i.Id.ToString()));
        }
        catch (Exception e)
        {
            ProLog.Error("stands store detach", e);
        }
    }
}
