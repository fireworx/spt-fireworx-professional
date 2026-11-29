using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using Professional.Server.Core.Config;

namespace Professional.Server;

/// <summary>Who may change the world (trader doors, transits) and use the debug mode: the list Admins of pro.json (profile ids or user names, "*" for every profile).</summary>
public static class ProAdmin
{
    public static bool Allowed(MongoId sessionId, ProfileHelper profiles)
    {
        try
        {
            var admins = ProConfig.Config.Admins ?? [];
            if (admins.Contains("*"))
            {
                return true;
            }

            var id = sessionId.ToString();
            var name = profiles.GetFullProfile(sessionId)?.ProfileInfo?.Username;
            return admins.Any(a => string.Equals(a, id, StringComparison.OrdinalIgnoreCase) || (!string.IsNullOrEmpty(name) && string.Equals(a, name, StringComparison.OrdinalIgnoreCase)));
        }
        catch (Exception e)
        {
            ProLog.Error("admin check", e);
            return false;
        }
    }
}
