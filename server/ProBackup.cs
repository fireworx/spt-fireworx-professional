using System.Text.Json.Nodes;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class BackupRequest : IRequestData
{
    /// <summary>The backup to restore at the next start of the server (empty = take the order back).</summary>
    public string Name { get; set; } = "";
}

public sealed class BackupEntry
{
    public string Name { get; set; } = "";
    public int Items { get; set; }
}

public sealed class BackupResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public List<BackupEntry> Backups { get; set; } = [];
    /// <summary>The backup that is restored at the next start (empty = none).</summary>
    public string Pending { get; set; } = "";
}

/// <summary>
/// Backups of what the mod itself holds of a player's items (author 2026-11-29, after a junk box with its content was lost): the virtual stash, the rented stashes, the key ring and the map case are
/// copied at every start of the server into backups\&lt;time&gt;, the last ten are kept. A restore is ordered in the mod settings (debug) and carried out at the next start, before anything is read.
/// </summary>
public static class ProBackup
{
    private const int Keep = 10;
    private static readonly string[] Sources = ["stash", "rentstash", "keyring", "mapcase", "mail", "stations", "production"];

    private static string Root => System.IO.Path.Combine(ProLog.Folder, "backups");
    private static string OrderFile(string profile) => System.IO.Path.Combine(Root, "restore-" + profile + ".txt");

    public static void OnStart()
    {
        try
        {
            var made = Make();
            if (Directory.Exists(Root))
            {
                foreach (var order in Directory.GetFiles(Root, "restore-*.txt"))
                {
                    var profile = System.IO.Path.GetFileNameWithoutExtension(order)["restore-".Length..];
                    Restore(profile, File.ReadAllText(order).Trim());
                    File.Delete(order);
                }

                foreach (var old in Folders().Skip(Keep))
                {
                    Directory.Delete(System.IO.Path.Combine(Root, old), true);
                }
            }

            if (made != null)
            {
                ProLog.Info("TEST backup: " + made + " written, " + Folders().Count + " kept - ok.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("backup", e);
        }
    }

    /// <summary>The backup folders, the newest first.</summary>
    private static List<string> Folders() => !Directory.Exists(Root) ? [] : Directory.GetDirectories(Root).Select(d => System.IO.Path.GetFileName(d)!).OrderByDescending(n => n, StringComparer.Ordinal).ToList();

    private static string? Make()
    {
        var present = Sources.Where(s => Directory.Exists(System.IO.Path.Combine(ProLog.Folder, s))).ToList();
        if (present.Count == 0)
        {
            return null;
        }

        var name = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
        foreach (var source in present)
        {
            var from = System.IO.Path.Combine(ProLog.Folder, source);
            foreach (var file in Directory.GetFiles(from, "*.json", SearchOption.AllDirectories))
            {
                var to = System.IO.Path.Combine(Root, name, source, System.IO.Path.GetRelativePath(from, file));
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
                File.Copy(file, to, true);
            }
        }

        return name;
    }

    private static void Restore(string profile, string name)
    {
        var folder = System.IO.Path.Combine(Root, name);
        if (name.Length == 0 || !Folders().Contains(name))
        {
            ProLog.Info("Backup: the ordered backup '" + name + "' is not there, nothing restored.");
            return;
        }

        // what the character has by now (carried, equipped) must not come back a second time into the stash
        var profileFile = System.IO.Path.GetFullPath(System.IO.Path.Combine(ProLog.Folder, "..", "..", "profiles", profile + ".json"));
        var carried = File.Exists(profileFile) ? File.ReadAllText(profileFile) : "";
        var files = 0;
        var left = 0;
        foreach (var file in Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories))
        {
            var relative = System.IO.Path.GetRelativePath(folder, file);
            if (!relative.Contains(profile))
            {
                continue;
            }

            var to = System.IO.Path.Combine(ProLog.Folder, relative);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
            var text = File.ReadAllText(file);
            if (relative.StartsWith("stash", StringComparison.Ordinal) && System.IO.Path.GetFileName(file) == "items.json" && JsonNode.Parse(text) is JsonObject root && root["Items"] is JsonArray items)
            {
                var gone = new HashSet<string>(items.Select(i => (string?)i?["_id"] ?? "").Where(id => id.Length > 0 && carried.Contains("\"" + id + "\"")));
                bool grew;
                do
                {
                    grew = false;
                    foreach (var item in items)
                    {
                        grew |= gone.Contains((string?)item?["parentId"] ?? "") && gone.Add((string?)item?["_id"] ?? "");
                    }
                } while (grew);

                for (var i = items.Count - 1; i >= 0; i--)
                {
                    if (gone.Contains((string?)items[i]?["_id"] ?? ""))
                    {
                        items.RemoveAt(i);
                        left++;
                    }
                }

                text = root.ToJsonString();
            }

            File.WriteAllText(to, text);
            files++;
        }

        ProLog.Info("TEST backup: " + name + " restored for " + profile + " (" + files + " file(s), " + left + " item(s) left out because the character has them) - ok.");
    }

    public static BackupResponse List(string profile)
    {
        var response = new BackupResponse();
        try
        {
            foreach (var name in Folders())
            {
                var file = System.IO.Path.Combine(Root, name, "stash", profile, "items.json");
                if (File.Exists(file) && JsonNode.Parse(File.ReadAllText(file))?["Items"] is JsonArray items)
                {
                    response.Backups.Add(new BackupEntry { Name = name, Items = items.Count });
                }
            }

            response.Pending = File.Exists(OrderFile(profile)) ? File.ReadAllText(OrderFile(profile)).Trim() : "";
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("backup list", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    public static BackupResponse Order(string profile, BackupRequest request)
    {
        try
        {
            if (string.IsNullOrEmpty(request.Name))
            {
                File.Delete(OrderFile(profile));
            }
            else if (Folders().Contains(request.Name))
            {
                File.WriteAllText(OrderFile(profile), request.Name);
                ProLog.Info("Backup: " + request.Name + " is restored for " + profile + " at the next start of the server.");
            }
            else
            {
                return new BackupResponse { Error = "That backup is not there any more." };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("backup order", e);
            return new BackupResponse { Error = e.GetType().Name + ": " + e.Message };
        }

        return List(profile);
    }
}
