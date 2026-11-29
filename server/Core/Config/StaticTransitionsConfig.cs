using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Professional.Shared.Enums;
using Professional.Shared.Models;
using Professional.Server.Core.Services;

namespace Professional.Server.Core.Config;

public sealed class StaticTransitionEntry
{
    public RaidLocation From { get; set; }
    public RaidLocation To { get; set; }
    /// <summary>"any": true = the default arrival of the destination for every map the player comes from (a row of the exact from/to pair wins over it).</summary>
    public bool Any { get; set; }
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public double Rotation { get; set; }
}

public static class StaticTransitionsConfig
{
    private const string FileName = "static_transitions.json";

    private static Dictionary<(RaidLocation, RaidLocation), ManualSpawnPoint> _spawns = new();
    private static Dictionary<RaidLocation, ManualSpawnPoint> _anySpawns = new();
    private static readonly HashSet<(RaidLocation, RaidLocation)> _random = new();

    public static void Initialize()
    {
        _anySpawns = new Dictionary<RaidLocation, ManualSpawnPoint>();
        _spawns = LoadConfig();
    }

    /// <summary>An arrival set by an admin (transits.json) replaces or adds the place of the shipped data.</summary>
    internal static void SetSpawn(RaidLocation from, RaidLocation to, ManualSpawnPoint spawn)
    {
        _random.Remove((from, to));
        _spawns[(from, to)] = spawn;
    }

    /// <summary>The way from -> to ends at a random player spawn point of the map: no place is forced (the game picks the spawn).</summary>
    internal static void SetRandom(RaidLocation from, RaidLocation to)
    {
        _spawns.Remove((from, to));
        _random.Add((from, to));
    }

    internal static bool IsRandom(RaidLocation from, RaidLocation to) => _random.Contains((from, to));

    public static ManualSpawnPoint? GetSpawn(RaidLocation from, RaidLocation to)
    {
        if (_random.Contains((from, to)))
        {
            return null; // random: nothing is forced
        }

        if (_spawns.TryGetValue((from, to), out var spawn))
        {
            return spawn;
        }

        return _anySpawns.TryGetValue(to, out var any) ? any : null;
    }

    private static Dictionary<(RaidLocation, RaidLocation), ManualSpawnPoint> LoadConfig()
    {
        try
        {
            var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ??
                              AppContext.BaseDirectory;
            var localConfig = Path.Combine(assemblyDir, "config", FileName);
            var siblingConfig = Path.Combine(Directory.GetParent(assemblyDir)?.FullName ?? assemblyDir, "config",
                FileName);

            var chosen = File.Exists(localConfig) ? localConfig : siblingConfig;
            if (!File.Exists(chosen))
            {
                throw new Exception(
                    $"{FileName} config not found, tried {localConfig} and {siblingConfig}");
            }

            var options = new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                PropertyNameCaseInsensitive = true,
                Converters = { new JsonStringEnumConverter() }
            };

            var json = File.ReadAllText(chosen);
            var rows = JsonSerializer.Deserialize<List<JsonElement>>(json, options)
                       ?? throw new Exception($"failed to read {chosen}");

            var result = new Dictionary<(RaidLocation, RaidLocation), ManualSpawnPoint>();
            for (var i = 0; i < rows.Count; i++)
            {
                StaticTransitionEntry? entry;
                try
                {
                    entry = rows[i].Deserialize<StaticTransitionEntry>(options);
                }
                catch (Exception ex)
                {
                    ConfigVerificationService.ReportSkippedRow(FileName, i,
                        $"{ex.Message} Row content: {rows[i].GetRawText()}");
                    continue;
                }

                if (entry == null)
                {
                    ConfigVerificationService.ReportSkippedRow(FileName, i, "row is null.");
                    continue;
                }

                if (entry.Any && entry.To != RaidLocation.Nil)
                {
                    _anySpawns[entry.To] = new ManualSpawnPoint { X = entry.X, Y = entry.Y, Z = entry.Z, Rotation = entry.Rotation };
                    continue;
                }

                if (entry.From == RaidLocation.Nil || entry.To == RaidLocation.Nil)
                {
                    ConfigVerificationService.ReportSkippedRow(FileName, i,
                        $"from/to must both be supported raid names, got '{entry.From}' -> '{entry.To}'.");
                    continue;
                }

                result[(entry.From, entry.To)] = new ManualSpawnPoint
                {
                    X = entry.X,
                    Y = entry.Y,
                    Z = entry.Z,
                    Rotation = entry.Rotation
                };
            }

            return result;
        }
        catch (Exception ex)
        {
            ProLogger.Error($"{FileName} config error, will use empty. Error: {ex}");
            return new Dictionary<(RaidLocation, RaidLocation), ManualSpawnPoint>();
        }
    }
}