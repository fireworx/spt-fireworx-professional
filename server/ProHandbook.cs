using System.Text.Json;

namespace Professional.Server;

public sealed class HandbookCategoryInfo
{
    public string Id { get; set; } = "";
    public string Parent { get; set; } = "";
    public int Order { get; set; }
}

public sealed class HandbookItemInfo
{
    public string Id { get; set; } = "";
    public string Parent { get; set; } = "";
    public long Price { get; set; }
}

public sealed class HandbookResponse
{
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public List<HandbookCategoryInfo> Categories { get; set; } = [];
    public List<HandbookItemInfo> Items { get; set; } = [];
}

/// <summary>
/// The handbook of the game for the window of the add-on (author 2026-11-28): the categories and the items with their handbook price, read once from handbook.json of the server data; the names and
/// the pictures are the client's.
/// </summary>
public static class ProHandbook
{
    private static HandbookResponse? _cache;

    private static string FilePath => System.IO.Path.GetFullPath(System.IO.Path.Combine(ProLog.Folder, "..", "..", "..", "SPT_Data", "database", "templates", "handbook.json"));

    public static HandbookResponse List()
    {
        if (_cache != null)
        {
            return _cache;
        }

        try
        {
            if (!File.Exists(FilePath))
            {
                return new HandbookResponse { Error = "The handbook data was not found." };
            }

            using var document = JsonDocument.Parse(File.ReadAllText(FilePath));
            var response = new HandbookResponse { Ok = true };
            foreach (var category in document.RootElement.GetProperty("Categories").EnumerateArray())
            {
                response.Categories.Add(new HandbookCategoryInfo
                {
                    Id = category.GetProperty("Id").GetString() ?? "",
                    Parent = category.TryGetProperty("ParentId", out var parent) && parent.ValueKind == JsonValueKind.String ? parent.GetString() ?? "" : "",
                    Order = category.TryGetProperty("Order", out var order) && int.TryParse(order.GetString(), out var number) ? number : 100,
                });
            }

            foreach (var item in document.RootElement.GetProperty("Items").EnumerateArray())
            {
                response.Items.Add(new HandbookItemInfo
                {
                    Id = item.GetProperty("Id").GetString() ?? "",
                    Parent = item.TryGetProperty("ParentId", out var parent) && parent.ValueKind == JsonValueKind.String ? parent.GetString() ?? "" : "",
                    Price = item.TryGetProperty("Price", out var price) && price.ValueKind == JsonValueKind.Number ? price.GetInt64() : 0,
                });
            }

            // items mods put into the handbook at load (ProMapItems: the six plan maps) are only in the database, not in the file (author 2026-12-11)
            var added = 0;
            var known = new HashSet<string>(response.Items.Select(i => i.Id));
            var templates = Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Models.Spt.Tables.TemplateTable>();
            foreach (var item in templates?.Handbook?.Items ?? [])
            {
                if (known.Add(item.Id.ToString()))
                {
                    response.Items.Add(new HandbookItemInfo { Id = item.Id.ToString(), Parent = item.ParentId.ToString(), Price = (long)(item.Price ?? 0) });
                    added++;
                }
            }

            ProLog.Info("TEST handbook: " + added + " item(s) of mods added from the database.");
            ProLog.Info("TEST handbook: " + response.Categories.Count + " categories and " + response.Items.Count + " items read - ok.");
            return _cache = response;
        }
        catch (Exception e)
        {
            ProLog.Error("handbook", e);
            return new HandbookResponse { Error = e.Message };
        }
    }
}

public sealed class HandbookBossInfo
{
    public string Role { get; set; } = "";
    public double Chance { get; set; }
    public string Escort { get; set; } = "";
    public string EscortAmount { get; set; } = "";
}

public sealed class HandbookMapInfo
{
    public string Key { get; set; } = "";
    public List<HandbookBossInfo> Bosses { get; set; } = [];
}

public sealed class HandbookWorldResponse
{
    public bool Ok { get; set; }
    public string Error { get; set; } = "";
    public List<HandbookMapInfo> Maps { get; set; } = [];
}

public static class ProHandbookWorld
{
    private static HandbookWorldResponse? _cache;

    /// <summary>The maps and the bosses that spawn on them with their chance and escort (the boss spawns of the locations of the database; author 2026-11-28, the handbook window).</summary>
    public static HandbookWorldResponse World()
    {
        if (_cache != null)
        {
            return _cache;
        }

        try
        {
            var table = Professional.Server.Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Models.Spt.Tables.LocationTable>();
            var response = new HandbookWorldResponse { Ok = true };
            foreach (var raid in new[]
            {
                Professional.Shared.Enums.RaidLocation.Customs, Professional.Shared.Enums.RaidLocation.Woods, Professional.Shared.Enums.RaidLocation.Shoreline,
                Professional.Shared.Enums.RaidLocation.Interchange, Professional.Shared.Enums.RaidLocation.Reserve, Professional.Shared.Enums.RaidLocation.Lighthouse,
                Professional.Shared.Enums.RaidLocation.Streets, Professional.Shared.Enums.RaidLocation.GroundZero, Professional.Shared.Enums.RaidLocation.FactoryDay,
                Professional.Shared.Enums.RaidLocation.Labs,
            })
            {
                var location = Professional.Server.Core.Services.ExfilService.LocationOfRaid(table, raid);
                var info = new HandbookMapInfo { Key = ProDebugTravel.KeyOf(raid) ?? raid.ToString() };
                foreach (var spawn in location?.Base?.BossLocationSpawn ?? [])
                {
                    var role = spawn.BossName ?? "";
                    if ((spawn.BossChance ?? 0) <= 0 || role.Length == 0 || role.Contains("Test", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var known = info.Bosses.FirstOrDefault(b => b.Role == role);
                    if (known != null)
                    {
                        known.Chance = Math.Max(known.Chance, Convert.ToDouble(spawn.BossChance));
                        continue;
                    }

                    info.Bosses.Add(new HandbookBossInfo { Role = role, Chance = Convert.ToDouble(spawn.BossChance), Escort = spawn.BossEscortType ?? "", EscortAmount = spawn.BossEscortAmount ?? "" });
                }

                response.Maps.Add(info);
            }

            ProLog.Info("TEST handbook world: " + response.Maps.Count + " map(s), " + response.Maps.Sum(m => m.Bosses.Count) + " boss spawn(s) - ok.");
            return _cache = response;
        }
        catch (Exception e)
        {
            ProLog.Error("handbook world", e);
            return new HandbookWorldResponse { Error = e.Message };
        }
    }
}