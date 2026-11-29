using SPTarkov.Server.Core.Models.Eft.Common;

namespace Professional.Server;

/// <summary>
/// Notices a reset profile: the add-on's files are named after the profile id, and a profile that was wiped may get the same id again.
/// For every profile a stamp (its registration date) is kept in profile-stamp/&lt;profile id&gt;.txt. A profile with no stamp yet just
/// gets one (what is saved so far is kept). When the stamp of a known profile differs, the profile was reset: all files of the add-on
/// for that profile id are deleted (discovery, weapon table, rented stashes, map case, key ring, wishlist, hideout progress, gym, ...).
/// </summary>
public static class ProProfileStamp
{
    private static readonly Dictionary<string, string> Seen = [];
    private static readonly object Lock = new();

    public static void Check(PmcData? pmc)
    {
        try
        {
            var id = ProHideout.Prop(pmc, "Id")?.ToString();
            var stamp = ProHideout.Prop(ProHideout.Prop(pmc, "Info"), "RegistrationDate")?.ToString();
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(stamp))
            {
                return;
            }

            lock (Lock)
            {
                if (Seen.TryGetValue(id, out var known) && known == stamp)
                {
                    return;
                }

                var file = System.IO.Path.Combine(ProLog.Folder, "profile-stamp", id + ".txt");
                var saved = File.Exists(file) ? File.ReadAllText(file).Trim() : null;
                if (saved != null && saved != stamp)
                {
                    Wipe(id);
                    ProLog.Info("Profile " + id + " was reset (stamp " + saved + " -> " + stamp + "): the add-on's files for it were deleted.");
                }

                if (saved != stamp)
                {
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, stamp);
                }

                Seen[id] = stamp;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("profile stamp", e);
        }
    }

    /// <summary>Deletes "&lt;id&gt;.json" (or the folder "&lt;id&gt;") in every sub folder of the mod folder.</summary>
    private static void Wipe(string id)
    {
        foreach (var folder in Directory.GetDirectories(ProLog.Folder))
        {
            if (System.IO.Path.GetFileName(folder) == "profile-stamp")
            {
                continue;
            }

            var json = System.IO.Path.Combine(folder, id + ".json");
            if (File.Exists(json))
            {
                File.Delete(json);
            }

            var own = System.IO.Path.Combine(folder, id);
            if (Directory.Exists(own))
            {
                Directory.Delete(own, true);
            }
        }
    }
}
