using System.Reflection;
using System.Text.Json;
using Professional.Shared.Data;
using Professional.Shared.Enums;
using Professional.Server.Core.Services;

namespace Professional.Server.Core.Config;

public sealed class ProConfig
{

    /// <summary>The profiles that may change the world (bind traders to doors, edit transits) and use the debug mode: profile ids or user names; "*" is every profile, an empty list nobody.</summary>
    public List<string> Admins { get; set; } = ["*"];

    public List<string> IgnoredTraders { get; set; } =
    [
        "656f0f98d80a697f855d34b1", // BTR Driver
        "638f541a29ffd1183d187f57", // Lightkeeper
        "6864e812f9fe664cb8b8e152", // Storyteller
        "69e0d6cc77b63940375b9173", // Survivor
        "68fe15910f29ba3fdbba9d54", // Taran
        "688246958448b05efd61d462", // Voevoda
        "688246518448b05efd61d461", // Mr. Kerman
        "68fe15990f29ba3fdbba9d55", // Radio station
        "6617beeaa9cfa777ca915b7c" // Ref
    ];

    public static ProConfig Config = new();

    /// <summary>The one config file of the mod (pro.json); the hideout rules read from it too.</summary>
    public static string ConfigPath { get; private set; } = "";

    public static void Initialize()
    {
        Config = LoadConfig();
    }

    private static ProConfig LoadConfig()
    {
        try
        {
            var assemblyDir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ??
                              AppContext.BaseDirectory;
            var localConfig = Path.Combine(assemblyDir, "config", "pro.json");
            var siblingConfig = Path.Combine(Directory.GetParent(assemblyDir)?.FullName ?? assemblyDir, "config",
                "pro.json");

            var chosen = File.Exists(localConfig) ? localConfig : siblingConfig;
            ConfigPath = chosen;
            if (!File.Exists(chosen))
            {
                throw new Exception($"pro.json config not found, tried {localConfig} and {siblingConfig}");
            }

            var json = File.ReadAllText(chosen);
            return JsonSerializer.Deserialize<ProConfig>(json, new JsonSerializerOptions
            {
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                PropertyNameCaseInsensitive = true
            }) ?? throw new Exception($"failed to read {chosen}");
        }
        catch (Exception ex)
        {
            ProLogger.Error($"config error, will use default. Error: {ex}");
            return new ProConfig();
        }
    }
}