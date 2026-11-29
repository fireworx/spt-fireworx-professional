using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class MailKeepRequest : IRequestData
{
    /// <summary>True: messages with items stay for good; false: 30 days.</summary>
    public bool Forever { get; set; } = true;
}

/// <summary>
/// How long a message with items waits for the player (author 2026-11-25: all 30 days or for good, setting Messages Never Expire of the client, default for good). The client sends
/// the setting; until it has, messages stay for good.
/// </summary>
public static class ProMailKeep
{
    private const long Days30 = 30L * 24 * 3600;
    private const long Forever = 100L * 365 * 24 * 3600;
    private static readonly Dictionary<string, bool> ForeverBySession = new();

    public static void Set(string session, bool forever) => ForeverBySession[session] = forever;

    /// <summary>The seconds a message is kept (for the parameter maxStorageTimeSeconds of the mail service).</summary>
    public static long Seconds(MongoId sessionId) => ForeverBySession.TryGetValue(sessionId.ToString(), out var forever) && !forever ? Days30 : Forever;
}