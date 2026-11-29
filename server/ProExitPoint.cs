using SPTarkov.Server.Core.Models.Common;
using Professional.Server.Core.Services;
using Professional.Shared.Definitions;

namespace Professional.Server;

public sealed class ExitPointRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Map { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
}

public sealed class ExitPointResponse
{
    public bool Has { get; set; }
    public string Map { get; set; } = "";
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float R { get; set; }
}

/// <summary>
/// "Exit and save" at a trader's door (author 2026-11-26): the client names the place in front of the door shortly before the extraction; when the raid ends the player's map is that of the door
/// (see RaidEndPatch), and at the start of the next raid the client takes the place and puts the player there.
/// </summary>
public static class ProExitPoint
{
    /// <summary>How long a place counts after it was set: the extraction takes a few seconds, a place that was never used must not come back later.</summary>
    internal static readonly TimeSpan Valid = TimeSpan.FromMinutes(3);

    public static ExitPointResponse Set(MongoId sessionId, ExitPointRequest request)
    {
        StateService.WithState(sessionId, state =>
        {
            if (string.IsNullOrEmpty(request.Map))
            {
                state.Resume = null; // an exit at the hideout: no place of a door
                StateService.SaveState(sessionId, state);
                return;
            }

            state.Resume = new ResumePoint { Map = request.Map, X = request.X, Y = request.Y, Z = request.Z, R = request.R, SetAtUtc = DateTime.UtcNow };
            StateService.SaveState(sessionId, state);
        });
        ProLog.Info("Exit point: set at " + request.Map + " (" + request.X.ToString("0.0") + " / " + request.Y.ToString("0.0") + " / " + request.Z.ToString("0.0") + ").");
        return new ExitPointResponse { Has = true, Map = request.Map };
    }

    /// <summary>The place for the start of a raid, once: it is cleared when taken.</summary>
    public static ExitPointResponse Take(MongoId sessionId)
    {
        return StateService.WithState(sessionId, state =>
        {
            var resume = state.Resume;
            if (resume == null)
            {
                return new ExitPointResponse();
            }

            state.Resume = null;
            StateService.SaveState(sessionId, state);
            return new ExitPointResponse { Has = true, Map = resume.Map, X = resume.X, Y = resume.Y, Z = resume.Z, R = resume.R };
        });
    }
}
