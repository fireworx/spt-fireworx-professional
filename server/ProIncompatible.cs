namespace Professional.Server;

/// <summary>Server mods that do not work together with this one (author 2026-11-29), found by the name of their folder in user/mods. The client refuses to start while one is there.</summary>
public static class ProIncompatible
{
    private static readonly (string Key, string Text)[] Mods =
    [
        ("keeplockedcases", "KeepLockedCases (server mod): unpacking a case in the raid hangs"),
        ("unlockextractions", "UnlockExtractions (server mod): collides with the exits and transits of this mod"),
    ];

    public static List<string> Found()
    {
        try
        {
            var folder = System.IO.Path.GetFullPath(System.IO.Path.Combine(ProLog.Folder, ".."));
            var names = Directory.GetDirectories(folder).Select(d => System.IO.Path.GetFileName(d)!.ToLowerInvariant().Replace(" ", "").Replace("-", "").Replace("_", "")).ToList();
            var found = Mods.Where(m => names.Any(n => n.Contains(m.Key))).Select(m => m.Text).ToList();
            if (found.Count > 0)
            {
                ProLog.Info("TEST incompatible: " + string.Join("; ", found) + " - ok.");
            }

            return found;
        }
        catch (Exception e)
        {
            ProLog.Error("incompatible mods", e);
            return [];
        }
    }
}