using System.Collections;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;

namespace Professional.Server;

/// <summary>
/// More food and drink for the bots (author 2026-12-03: bots get hungry now and eat what they carry, and most of them carried nothing): in the bot types of the scavs and the PMCs the chance of carrying food and drink is raised
/// at the start of the server (the weights of the generation: how many food items and drinks a bot gets, 0 to 3). The game's own weights are about 60 % for nothing.
/// </summary>
[Injectable(TypePriority = 100005)]
public class ProBotFood(SPTarkov.Server.Core.Models.Spt.Tables.BotTable bots, SPTarkov.Server.Core.Helpers.Items.ItemHelper itemHelper) : IOnLoad
{
    private static readonly string[] Types = ["assault", "marksman", "assaultgroup", "cursedassault", "pmcbear", "pmcusec"];

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            // the bot types are a table of their own in this server version (there is no database service)
            var types = bots?.GetType().GetProperty("Types")?.GetValue(bots) as IDictionary;
            File.WriteAllText(System.IO.Path.Combine(ProLog.Folder, "botfood-methods.txt"), "bot table " + (bots != null) + "; members: " + string.Join(",", bots?.GetType().GetProperties().Select(x => x.Name) ?? []));
            var changed = 0;
            foreach (var key in (types?.Keys.Cast<object>() ?? []).ToList())
            {
                if (!Types.Contains(key.ToString()!.ToLowerInvariant()))
                {
                    continue;
                }

                var generation = types![key]?.GetType().GetProperty("BotGeneration")?.GetValue(types[key]);
                var items = generation?.GetType().GetProperty("Items")?.GetValue(generation);
                foreach (var name in new[] { "Food", "Drink" })
                {
                    var data = items?.GetType().GetProperty(name)?.GetValue(items);
                    if (data?.GetType().GetProperty("Weights")?.GetValue(data) is IDictionary weights && weights.Count > 0)
                    {
                        // none 10, one 40, two 30, three 15 (the weights are relative); the PMCs and marksmen of 5.0 have only "0" in the list (author 2026-12-13: they never carried food):
                        // the counts 1 to 3 are added with the types of the list
                        var wanted = new double[] { 10, 40, 30, 15 };
                        var first = weights.Keys.Cast<object>().First();
                        var keyType = first.GetType();
                        var valueType = weights[first]!.GetType();
                        var added = 0;
                        for (var i = 0; i < wanted.Length; i++)
                        {
                            var count = weights.Keys.Cast<object>().FirstOrDefault(k => Math.Abs(Convert.ToDouble(k, System.Globalization.CultureInfo.InvariantCulture) - i) < 0.001)
                                      ?? Convert.ChangeType(keyType == typeof(string) ? (object)i.ToString() : i, keyType, System.Globalization.CultureInfo.InvariantCulture);
                            if (!weights.Contains(count))
                            {
                                added++;
                            }

                            weights[count] = Convert.ChangeType(wanted[i], valueType, System.Globalization.CultureInfo.InvariantCulture);
                        }

                        foreach (var more in weights.Keys.Cast<object>().Where(k => Convert.ToDouble(k, System.Globalization.CultureInfo.InvariantCulture) > 3.5).ToList())
                        {
                            weights[more] = Convert.ChangeType(wanted[^1], valueType, System.Globalization.CultureInfo.InvariantCulture);
                        }

                        ProLog.Info("Bot food: " + key + " " + name + " - counts 0 to 3 weighted " + string.Join("/", wanted) + (added > 0 ? ", " + added + " count(s) the list did not have added" : "") + ".");
                        changed++;
                    }
                }
            }

            // the marksmen have no food or drink in their pools at all (author 2026-12-13): they get those of the scavs, else a raised count finds nothing to give
            try
            {
                var food = new SPTarkov.Server.Core.Models.Common.MongoId("5448e8d04bdc2ddf718b4569");
                var drink = new SPTarkov.Server.Core.Models.Common.MongoId("5448e8d64bdc2dce718b4568");
                bool Eatable(SPTarkov.Server.Core.Models.Common.MongoId tpl) => itemHelper.IsOfBaseclass(tpl, food) || itemHelper.IsOfBaseclass(tpl, drink);
                var all = types!.Keys.Cast<object>().ToDictionary(k => k.ToString()!.ToLowerInvariant(), k => types[k] as SPTarkov.Server.Core.Models.Eft.Common.Tables.BotType);
                var scav = all.TryGetValue("assault", out var a) ? a?.BotInventory?.Items : null;
                foreach (var name in new[] { "marksman" })
                {
                    var pools = all.TryGetValue(name, out var t) ? t?.BotInventory?.Items : null;
                    if (scav == null || pools == null)
                    {
                        continue;
                    }

                    var given = 0;
                    foreach (var (from, to) in new[] { (scav.Pockets, pools.Pockets), (scav.TacticalVest, pools.TacticalVest), (scav.Backpack, pools.Backpack) })
                    {
                        if (from == null || to == null || to.Keys.Any(Eatable))
                        {
                            continue;
                        }

                        foreach (var entry in from.Where(e => Eatable(e.Key)))
                        {
                            to[entry.Key] = entry.Value;
                            given++;
                        }
                    }

                    ProLog.Info("TEST bot food: " + name + " got " + given + " food and drink entr(ies) of the scavs into its pools - " + (given > 0 ? "ok." : "none needed."));
                }
            }
            catch (Exception e)
            {
                ProLog.Error("bot food pools", e);
            }

            File.WriteAllText(System.IO.Path.Combine(ProLog.Folder, "botfood.txt"), DateTime.Now + ": " + changed + " weight list(s) for food and drink of scav and PMC bots raised (types found: " + (types?.Count ?? 0) + ")");
            ProLog.Info("TEST bot food: " + changed + " weight list(s) for food and drink of scav and PMC bots raised - " + (changed > 0 ? "ok." : "NOT found."));
        }
        catch (Exception e)
        {
            ProLog.Error("bot food", e);
        }

        return Task.CompletedTask;
    }
}
