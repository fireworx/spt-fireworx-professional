using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;

namespace Professional.Server;

/// <summary>
/// What PRO sets itself on top of the game's content (author 2026-12-12: "on a version change of SPT check whether the content got an update"): the keys given to locks without a key, the plan
/// maps PRO makes, the story contacts, the maps and traders PRO knows by id, the story and quest-group tables it reads. At every server start a snapshot of that content of the game's own
/// database (the files, before any mod changed them) is compared with the one of the last start (content-check.json next to the logs); what changed is told in the log with what to look at
/// (notes/version-check.md). Nothing is changed here, it only tells.
/// </summary>
[Injectable(TypePriority = 100090)]
public class ProContentCheck : IOnLoad
{
    private const string KeyParent = "5c99f98d86f7745c314214b3", KeycardParent = "5c164d2286f774194c5e69fa", MapParent = "567849dd4bdc2d150f8b456e";

    /// <summary>Templates PRO uses by id: the keys it gives to locks without one (client SafeKeys), the Woods plan its maps are copies of, the plan maps of the game (client ProMaps).</summary>
    private static readonly (string Id, string What)[] Templates =
    {
        ("5a0f075686f7745bcc42ee12", "Store safe key (safes without a key, client SafeKeys)"),
        ("59148f8286f7741b951ea113", "Weapon safe key (locked containers without a key, client SafeKeys)"),
        ("590de4a286f77423d9312a32", "old Folding car key (car doors and trunks without a key, client SafeKeys)"),
        ("5900b89686f7744e704a8747", "Woods plan map (the plan maps of PRO are copies of it, ProMapItems)"),
        ("574eb85c245977648157eec3", "Factory plan map (client ProMaps)"),
        ("5798a2832459774b53341029", "Customs plan map (client ProMaps)"),
        ("5be4038986f774527d3fae60", "Interchange plan map (client ProMaps)"),
        ("5a8036fb86f77407252ddc02", "Shoreline plan map (client ProMaps)"),
        ("5a80a29286f7742b25692012", "Sanatorium plan map (client ProMaps)"),
    };

    /// <summary>Traders PRO knows by id: the story contacts (client RadioWindow, DoorBinds.NotBindable), the story step holder, the storyteller, the survivor.</summary>
    private static readonly string[] Traders =
    {
        "688246518448b05efd61d461", "688246958448b05efd61d462", "68fe15910f29ba3fdbba9d54", "68fe15990f29ba3fdbba9d55", "67f7af56c117b6140af2a607", "6864e812f9fe664cb8b8e152", "69e0d6cc77b63940375b9173",
    };

    /// <summary>Whole files PRO reads (the story chapters, their steps, the quest groups).</summary>
    private static readonly string[] Files = { "templates/mainQuests.json", "templates/mainQuestNotes.json", "templates/questVariables.json" };

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var database = Path.Combine(AppContext.BaseDirectory, "SPT_Data", "database");
            var now = Snapshot(database);
            var file = Path.Combine(ProLog.Folder, "content-check.json");
            var report = new List<string> { "content check " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + ", SPT " + now["version SPT"] };
            void Tell(string line)
            {
                ProLog.Info(line);
                report.Add(line);
            }

            Dictionary<string, string>? before = null;
            if (File.Exists(file))
            {
                before = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(file));
            }

            if (before == null)
            {
                Tell("TEST content check: first snapshot of what PRO sets itself (" + now.Count + " entries) written - ok.");
            }
            else
            {
                var changes = new List<string>();
                foreach (var (key, value) in now)
                {
                    if (!before.TryGetValue(key, out var old))
                    {
                        changes.Add("new " + key + (value.Length < 80 ? " = " + value : ""));
                    }
                    else if (old != value)
                    {
                        changes.Add("changed " + key + (value.Length < 80 && old.Length < 80 ? ": " + old + " -> " + value : ""));
                    }
                }

                changes.AddRange(before.Keys.Where(k => !now.ContainsKey(k)).Select(k => "gone " + k));
                if (changes.Count == 0)
                {
                    Tell("TEST content check: nothing of what PRO sets itself changed in the game's content (" + now.Count + " entries) - ok.");
                }
                else
                {
                    Tell("TEST content check: " + changes.Count + " change(s) in the game's content that PRO sets something on - look at them (notes/version-check.md):");
                    foreach (var change in changes)
                    {
                        Tell("  content check: " + change);
                    }
                }
            }

            File.WriteAllText(file, JsonSerializer.Serialize(now, new JsonSerializerOptions { WriteIndented = true }));
            // the log of the mod is only switched on later by the client: the result of the start stays readable in its own file (with changes it is kept until a start finds none)
            var reportFile = Path.Combine(ProLog.Folder, "content-check.txt");
            if (report.Count > 2 || !File.Exists(reportFile) || !File.ReadAllText(reportFile).Contains(" change(s) "))
            {
                File.WriteAllLines(reportFile, report);
            }
            else
            {
                File.AppendAllLines(reportFile, report);
            }
        }
        catch (Exception e)
        {
            ProLog.Error("content check", e);
        }

        return Task.CompletedTask;
    }

    private static Dictionary<string, string> Snapshot(string database)
    {
        var result = new SortedDictionary<string, string>(StringComparer.Ordinal);
        result["version SPT"] = SptVersion();

        using (var items = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(database, "templates", "items.json"))))
        {
            var root = items.RootElement;
            foreach (var (id, what) in Templates)
            {
                result["item " + id + " (" + what + ")"] = root.TryGetProperty(id, out var item) ? Hash(item.GetRawText()) : "missing";
            }

            // the plan maps and the keys of the game: one more of them can mean the game has a plan map of its own now (ProMapItems) or a key for a lock PRO gives one
            var maps = new List<string>();
            var keys = 0;
            foreach (var item in root.EnumerateObject())
            {
                var parent = item.Value.TryGetProperty("_parent", out var p) ? p.GetString() : null;
                var name = item.Value.TryGetProperty("_name", out var n) ? n.GetString() : item.Name;
                if (parent == MapParent)
                {
                    maps.Add(name + " " + item.Name);
                }
                else if (parent == KeyParent || parent == KeycardParent)
                {
                    keys++;
                }
            }

            maps.Sort(StringComparer.Ordinal);
            result["plan maps of the game"] = string.Join(", ", maps);
            result["keys of the game (count)"] = keys.ToString();
        }

        var traders = Directory.GetDirectories(Path.Combine(database, "traders")).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
        result["traders of the game"] = string.Join(", ", traders);
        foreach (var id in Traders)
        {
            var folder = Path.Combine(database, "traders", id);
            var files = Directory.Exists(folder) ? Directory.GetFiles(folder, "*.json").OrderBy(x => x, StringComparer.Ordinal).ToList() : [];
            result["trader " + id] = files.Count == 0 ? "missing" : string.Join(" ", files.Select(f => Path.GetFileNameWithoutExtension(f) + ":" + Hash(File.ReadAllText(f))));
        }

        var locations = Directory.GetDirectories(Path.Combine(database, "locations")).Select(Path.GetFileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
        result["maps of the game"] = string.Join(", ", locations);
        foreach (var name in Files)
        {
            var path = Path.Combine(database, name);
            result["file " + name] = File.Exists(path) ? Hash(File.ReadAllText(path)) : "missing";
        }

        return new Dictionary<string, string>(result);
    }

    private static string SptVersion()
    {
        try
        {
            return SPTarkov.Server.Core.Utils.ProgramStatics.SPT_VERSION() + " (" + SPTarkov.Server.Core.Utils.ProgramStatics.COMMIT() + ")";
        }
        catch (Exception)
        {
            return "?";
        }
    }

    private static string Hash(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}
