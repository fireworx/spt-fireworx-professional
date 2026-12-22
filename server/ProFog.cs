using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

public sealed class FogRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>The location id (bigmap, woods ...).</summary>
    public string Map { get; set; } = "";
    /// <summary>put: the tiles drawn of the map (key: o_x_z outside, i_level_x_z inside; value: the picture, PNG in base64).</summary>
    public Dictionary<string, string> Tiles { get; set; } = new();
}

/// <summary>
/// The live map of each place (author 2026-12-14: "das er eine liveview von oben macht und diese speichert auch in den gebäuden", the map case went away): the client draws what the
/// player sees from above and inside the buildings in tiles; they are kept per profile and map as pictures in fog/&lt;profile&gt;/&lt;map&gt;/&lt;tile&gt;.png. A put replaces the tiles it brings
/// (the client holds each tile whole, with what it read at the start of the raid).
/// </summary>
public static class ProFog
{
    private static readonly object Gate = new();

    private static string FolderOf(string profile, string map) => System.IO.Path.Combine(ProLog.Folder, "fog", profile, Clean(map));

    private static string Clean(string name) => new string((name ?? "").ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '_' || c == '-').ToArray());

    public static object Get(MongoId sessionId, FogRequest request)
    {
        lock (Gate)
        {
            var tiles = new Dictionary<string, string>();
            try
            {
                var folder = FolderOf(sessionId.ToString(), request.Map);
                if (Directory.Exists(folder))
                {
                    foreach (var file in Directory.GetFiles(folder, "*.png"))
                    {
                        tiles[System.IO.Path.GetFileNameWithoutExtension(file)] = Convert.ToBase64String(File.ReadAllBytes(file));
                    }
                }
            }
            catch (Exception e)
            {
                ProLog.Error("live map read", e);
            }

            return new { Ok = true, Tiles = tiles };
        }
    }

    /// <summary>The map changed (its hash, author 2026-12-14): what was drawn of it goes from every profile.</summary>
    public static object Forget(FogRequest request)
    {
        var gone = 0;
        try
        {
            lock (Gate)
            {
                var root = System.IO.Path.Combine(ProLog.Folder, "fog");
                if (Directory.Exists(root))
                {
                    foreach (var profile in Directory.GetDirectories(root))
                    {
                        var folder = System.IO.Path.Combine(profile, Clean(request.Map));
                        if (Directory.Exists(folder))
                        {
                            Directory.Delete(folder, true);
                            gone++;
                        }
                    }
                }
            }

            ProLog.Info("TEST live map: " + request.Map + " changed, its drawing deleted in " + gone + " profile(s).");
        }
        catch (Exception e)
        {
            ProLog.Error("live map forget", e);
        }

        return new { Ok = true, Profiles = gone };
    }

    public static object Put(MongoId sessionId, FogRequest request)
    {
        try
        {
            lock (Gate)
            {
                var folder = FolderOf(sessionId.ToString(), request.Map);
                Directory.CreateDirectory(folder);
                foreach (var (key, value) in request.Tiles)
                {
                    var name = Clean(key);
                    if (name.Length > 0 && !string.IsNullOrEmpty(value))
                    {
                        File.WriteAllBytes(System.IO.Path.Combine(folder, name + ".png"), Convert.FromBase64String(value));
                    }
                }

                ProLog.Trace("TEST live map: " + request.Tiles.Count + " tile(s) of " + request.Map + " kept (" + Directory.GetFiles(folder, "*.png").Length + " in all) - ok.");
                return new { Ok = true };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("live map put", e);
            return new { Ok = false };
        }
    }
}
