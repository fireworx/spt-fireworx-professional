using System.Collections;
using Professional.Server.Core.Services;

namespace Professional.Server;

/// <summary>
/// The items of the Arena are not found as loot (author 2026-12-14, setting "No Arena Loot" under BSG-SHiT, on by default): containers, loose loot, airdrops and bots do not give them.
/// Counted are the items with arena in their name (not the battle pass of Tarkov itself); they stay: GP coins and the Lega Medal, every container (the loot and cache crates, the secure containers) and every
/// item a quest asks for (Ref's quests). Traders, the flea market and the handbook are not touched. Done with SPT's own list of items that are never loot (LootableItemBlacklist).
/// </summary>
public static class ProArenaLoot
{
    private const string GpCoin = "5d235b4d86f7742e017bc88a", LegaMedal = "6656560053eaaa7a23349c86";
    private static readonly string[] KeptKinds = ["ArenaContainer", "RandomLootContainer", "EventContainer", "SecureContainer", "QuestItem", "LootContainer", "SimpleContainer"];
    private static List<string>? _arena;
    private static bool? _now;

    public static void Apply(bool? on)
    {
        var wanted = on ?? _now ?? true;
        if (wanted == _now)
        {
            return;
        }

        try
        {
            var services = ReflectionUtil.GetService<IServiceProvider>();
            var config = services?.GetService(typeof(SPTarkov.Server.Core.Models.Spt.Config.ItemConfig)) as SPTarkov.Server.Core.Models.Spt.Config.ItemConfig;
            var filter = services?.GetService(typeof(SPTarkov.Server.Core.Services.Items.ItemFilterService));
            if (config == null)
            {
                ProLog.Info("Arena loot: the item config was not found, nothing is changed.");
                return;
            }

            var arena = _arena ??= ArenaItems();
            var list = config.LootableItemBlacklist ?? [];
            var cache = filter?.GetType().GetField("LootableItemBlacklistCache", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)?.GetValue(filter);
            var changed = 0;
            foreach (var id in arena)
            {
                var mongo = new SPTarkov.Server.Core.Models.Common.MongoId(id);
                if (wanted ? list.Add(mongo) : list.Remove(mongo))
                {
                    changed++;
                }

                // the filter keeps the list once read: the same change there
                switch (cache)
                {
                    case HashSet<SPTarkov.Server.Core.Models.Common.MongoId> ids:
                        _ = wanted ? ids.Add(mongo) : ids.Remove(mongo);
                        break;
                    case HashSet<string> texts:
                        _ = wanted ? texts.Add(id) : texts.Remove(id);
                        break;
                }
            }

            config.LootableItemBlacklist = list;
            _now = wanted;
            ProLog.Info("TEST arena loot: " + (wanted ? "off" : "back") + " - " + arena.Count + " arena item(s) " + (wanted ? "are no loot any more" : "are loot again") + " (" + changed + " changed, GP coins, Lega Medal, containers and quest items stay, filter cache "
                        + (cache == null ? "NOT found" : cache.GetType().Name) + ") - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("arena loot", e);
        }
    }

    /// <summary>The items named by a quest condition with at most 10 targets ("target" as a list: the rewards name their item as a single text).</summary>
    private static void Asked(System.Text.Json.JsonElement element, HashSet<string> asked)
    {
        switch (element.ValueKind)
        {
            case System.Text.Json.JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                {
                    if (property.NameEquals("target") && property.Value.ValueKind == System.Text.Json.JsonValueKind.Array && property.Value.GetArrayLength() <= 10)
                    {
                        foreach (var target in property.Value.EnumerateArray())
                        {
                            if (target.ValueKind == System.Text.Json.JsonValueKind.String)
                            {
                                asked.Add(target.GetString()!);
                            }
                        }
                    }
                    else
                    {
                        Asked(property.Value, asked);
                    }
                }

                break;
            case System.Text.Json.JsonValueKind.Array:
                foreach (var each in element.EnumerateArray())
                {
                    Asked(each, asked);
                }

                break;
        }
    }

    private static List<string> ArenaItems()
    {
        var result = new List<string>();
        var table = ReflectionUtil.GetService<SPTarkov.Server.Core.Models.Spt.Tables.TemplateTable>();
        IDictionary? items = table?.Items;
        if (items == null)
        {
            return result;
        }

        // what a quest asks for stays: a condition that names at most a few items (a hand-in of "any item" lists thousands, an Arena mask among them is not needed; author 2026-12-14)
        var asked = new HashSet<string>();
        try
        {
            var json = ReflectionUtil.GetService<SPTarkov.Server.Core.Utils.JsonUtil>();
            foreach (var text in new[] { json?.Serialize(table!.Quests), json?.Serialize(table!.MainQuests) })
            {
                if (!string.IsNullOrEmpty(text))
                {
                    using var doc = System.Text.Json.JsonDocument.Parse(text);
                    Asked(doc.RootElement, asked);
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Info("Arena loot: the quests could not be read (" + e.Message + "), quest items are looked for by kind only.");
        }

        var names = new Dictionary<string, string>();
        foreach (DictionaryEntry entry in items)
        {
            names[entry.Key.ToString()!] = ProHideout.Prop(entry.Value, "Name")?.ToString() ?? "";
        }

        var questKept = 0;
        foreach (DictionaryEntry entry in items)
        {
            var id = entry.Key.ToString()!;
            var name = names[id];
            if (ProHideout.Prop(entry.Value, "Type")?.ToString() != "Item" || id == GpCoin || id == LegaMedal
                || name.IndexOf("arena", StringComparison.OrdinalIgnoreCase) < 0) // only the Arena: the battle pass of Tarkov itself (its posters, documents, crates) stays
            {
                continue;
            }

            var parent = ProHideout.Prop(entry.Value, "Parent")?.ToString() ?? "";
            var kind = names.TryGetValue(parent, out var p) ? p : "";
            var grids = ProHideout.Prop(ProHideout.Prop(entry.Value, "Properties"), "Grids") as ICollection;
            if (KeptKinds.Contains(kind) || name.IndexOf("crate", StringComparison.OrdinalIgnoreCase) >= 0 || name.IndexOf("container", StringComparison.OrdinalIgnoreCase) >= 0
                || (grids != null && grids.Count > 0 && kind != "ChestRig" && kind != "PlateCarrier"))
            {
                continue; // a container: the loot and cache crates, the secure containers stay
            }

            if (asked.Contains(id))
            {
                questKept++;
                continue;
            }

            result.Add(id);
        }

        ProLog.Info("Arena loot: " + result.Count + " arena item(s) found, " + questKept + " of them kept as a quest asks for them.");
        return result;
    }
}
