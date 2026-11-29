using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

public sealed class SaveWatchResponse
{
    public bool Ok { get; set; }
    /// <summary>When SPT last wrote the profile file (unix milliseconds); 0 when the file was not found.</summary>
    public long Time { get; set; }
}

/// <summary>Tells the client when SPT last saved the profile to disk, so it can say so ("Profile saved").</summary>
public static class ProSaveWatch
{
    public static SaveWatchResponse Check(MongoId sessionId)
    {
        var response = new SaveWatchResponse { Ok = true };
        try
        {
            // this mod lives in user/mods/<name>; the profiles are in user/profiles
            var file = Path.GetFullPath(Path.Combine(ProLog.Folder, "..", "..", "profiles", sessionId.ToString() + ".json"));
            if (File.Exists(file))
            {
                response.Time = new DateTimeOffset(File.GetLastWriteTimeUtc(file)).ToUnixTimeMilliseconds();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("save watch", e);
        }

        return response;
    }
}
