using System.Collections;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;

namespace Professional.Server;

/// <summary>
/// More food and drink for the bots (author 2026-12-03: bots get hungry now and eat what they carry, and most of them carried nothing): in the bot types of the scavs and the PMCs the chance of carrying food and drink is raised
/// at the start of the server (the weights of the generation: how many food items and drinks a bot gets, 0 to 3). The game's own weights are about 60 % for nothing.
/// </summary>
[Injectable(TypePriority = 100005)]
public class ProBotFood(IServiceProvider services) : IOnLoad
{
    private static readonly string[] Types = ["assault", "marksman", "assaultgroup", "cursedassault", "pmcbear", "pmcusec"];

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var dbType = typeof(SPTarkov.Server.Core.Models.Utils.IRequestData).Assembly.GetTypes().FirstOrDefault(x => x.Name == "DatabaseService" && x.IsClass);
            var database = dbType == null ? null : services.GetService(dbType);
            // the bots are found by name: GetBots, or GetTables().Bots (the name differs between versions); what was found is written to botfood.txt
            object? bots = null;
            var tried = new List<string>();
            foreach (var method in dbType?.GetMethods().Where(m => m.GetParameters().Length == 0 && (m.Name == "GetBots" || m.Name == "GetTables")) ?? [])
            {
                var result = database == null ? null : method.Invoke(database, null);
                tried.Add(method.Name + (result == null ? "=null" : "=" + result.GetType().Name));
                bots ??= method.Name == "GetBots" ? result : result?.GetType().GetProperty("Bots")?.GetValue(result);
            }

            var types = bots?.GetType().GetProperty("Types")?.GetValue(bots) as IDictionary;
            var names = string.Join(",", (dbType?.GetMethods().Select(m => m.Name).Where(n => n.StartsWith("Get", StringComparison.Ordinal)).Distinct() ?? []).Take(60));
            File.WriteAllText(System.IO.Path.Combine(ProLog.Folder, "botfood-methods.txt"), "database " + (database != null) + "; tried " + string.Join(" ", tried) + "; bots " + bots?.GetType().Name + "; methods: " + names);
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
                        // none 10, one 40, two 30, three 15 (the weights are relative)
                        var wanted = new double[] { 10, 40, 30, 15 };
                        var keys = weights.Keys.Cast<object>().OrderBy(k => Convert.ToDouble(k, System.Globalization.CultureInfo.InvariantCulture)).ToList();
                        for (var i = 0; i < keys.Count; i++)
                        {
                            weights[keys[i]] = Convert.ChangeType(i < wanted.Length ? wanted[i] : wanted[^1], weights[keys[i]]!.GetType());
                        }

                        changed++;
                    }
                }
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
