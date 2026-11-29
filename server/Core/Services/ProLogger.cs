using SPTarkov.Common.Models.Logging;

namespace Professional.Server.Core.Services;

public class ProLogger
{
    private static ISptLogger<ProLoader>? _logger;

    public static void Init(ISptLogger<ProLoader> logger)
    {
        _logger = logger;
    }

    public static void Log(string message)
    {
        _logger?.Info($"[PRO] {message}");
    }

    public static void Error(string message)
    {
        _logger?.Error($"[PRO] {message}");
    }

    public static void Warning(string message)
    {
        _logger?.Warning($"[PRO] {message}");
    }

    public static void Success(string message)
    {
        _logger?.Success($"[PRO] {message}");
    }

    public static void Critical(string message)
    {
        _logger?.Critical($"[PRO] {message}");
    }

    public static void Debug(string message)
    {
        _logger?.Debug($"[PRO] {message}");
    }
}