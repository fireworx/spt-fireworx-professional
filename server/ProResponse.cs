namespace Professional.Server;

/// <summary>
/// What every answer of the mod to the client has (author 2026-12-11, refactoring: 70 answers each declared it and wrote out the same failure lines): Ok when the request was done, Error with
/// the reason when not. The names stay as they were, the client reads them the same.
/// </summary>
public abstract class ProResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
}

public static class ProResponseExtensions
{
    /// <summary>The request failed with an exception: it goes into the log (where it happened) and its type and message into Error.</summary>
    public static T Failed<T>(this T response, string where, Exception e) where T : ProResponse
    {
        ProLog.Error(where, e);
        response.Error = e.GetType().Name + ": " + e.Message;
        return response;
    }

    /// <summary>The player has no profile (yet): the answer says so.</summary>
    public static T NoProfile<T>(this T response) where T : ProResponse
    {
        response.Error = "No profile";
        return response;
    }
}
