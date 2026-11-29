using System.Text.Json;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class HideoutMoveRequest : IRequestData
{
    /// <summary>The setting Move Your Hideout of the client: days of the world clock that must pass between two moves (0 = always).</summary>
    public int Days { get; set; } = 3;

    /// <summary>The debug menu moves the hideout whenever it wants (and does not start the waiting time).</summary>
    public bool Debug { get; set; }
}

public sealed class HideoutMoveResponse
{
    public bool Ok { get; set; }

    /// <summary>When the move is refused: the hours of the world clock that are left.</summary>
    public double RemainingHours { get; set; }
    public string? Error { get; set; }
}

public sealed class HideoutMoveFile
{
    /// <summary>The world hours (ProPersistentLoot.Hours) of the last move.</summary>
    public double? LastHours { get; set; }
}

/// <summary>
/// How often the hideout may be moved (author 2026-11-25, setting Move Your Hideout of the client: 0 to 7 days, default 3; the debug menu always may). The days are days of the world
/// clock of the profile, the clock that also runs the loot, the seasons and the sleeping.
/// </summary>
public static class ProHideoutMove
{
    private static string FileOf(MongoId sessionId) => System.IO.Path.Combine(ProLog.Folder, "hideoutmove", sessionId + ".json");

    public static HideoutMoveResponse Try(MongoId sessionId, HideoutMoveRequest request)
    {
        var response = new HideoutMoveResponse();
        try
        {
            var file = FileOf(sessionId);
            var data = File.Exists(file) ? JsonSerializer.Deserialize<HideoutMoveFile>(File.ReadAllText(file)) ?? new HideoutMoveFile() : new HideoutMoveFile();
            var now = ProPersistentLoot.Hours(sessionId.ToString());
            var days = Math.Clamp(request.Days, 0, 7);
            var left = data.LastHours.HasValue ? data.LastHours.Value + days * 24.0 - now : 0.0;
            if (request.Debug || days <= 0 || left <= 0.0)
            {
                if (!request.Debug)
                {
                    data.LastHours = now;
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, JsonSerializer.Serialize(data));
                }

                response.Ok = true;
                ProLog.Info("TEST hideout move: allowed (" + (request.Debug ? "debug menu" : days + " day(s) setting") + ") - ok.");
                return response;
            }

            response.RemainingHours = Math.Round(left, 1);
            ProLog.Info("Hideout move: refused, " + response.RemainingHours + " h of the world clock are left.");
        }
        catch (Exception e)
        {
            ProLog.Error("hideout move", e);
            response.Error = (e.InnerException ?? e).Message;
            response.Ok = true; // a failing check must not lock the hideout in place
        }

        return response;
    }
}