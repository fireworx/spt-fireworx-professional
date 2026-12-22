using System.Text.Json;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace Professional.Server;

public sealed class DontTouchRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>The item that is marked or freed.</summary>
    public string Id { get; set; } = "";
    /// <summary>True: don't touch it; false: free again.</summary>
    public bool On { get; set; }
}

/// <summary>
/// "Don't touch" (author 2026-12-12, the KEEP tag of 4.1.6 for every item): an item of the stash marked so stays where it is. SORT, Tidy up and the boxes leave it and what lies
/// in it alone, nothing is sorted into it, and nothing of it is used: crafts, fuel, builds, the needs and the wishlist count it as not there (<see cref="ProHideout.StashItems"/>).
/// Kept per profile in donttouch/&lt;profile&gt;.json as the list of the marked item ids; the ids are unique, so the checks without a profile ask the ids of all profiles.
/// </summary>
public static class ProDontTouch
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, HashSet<string>> Marked = new();
    private static HashSet<string> _all = new();

    private static string FileOf(string profile) => System.IO.Path.Combine(ProLog.Folder, "donttouch", profile + ".json");

    private static HashSet<string> Of(string profile)
    {
        lock (Gate)
        {
            if (Marked.TryGetValue(profile, out var known))
            {
                return known;
            }

            var set = new HashSet<string>();
            try
            {
                var file = FileOf(profile);
                if (File.Exists(file))
                {
                    set = JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(file)) ?? new();
                }
            }
            catch (Exception e)
            {
                ProLog.Error("don't touch read", e);
            }

            Marked[profile] = set;
            _all = Marked.Values.SelectMany(s => s).ToHashSet();
            return set;
        }
    }

    /// <summary>Reads the marks of every profile that has some (at the start, so the checks without a profile know them).</summary>
    internal static void LoadAll()
    {
        try
        {
            var folder = System.IO.Path.Combine(ProLog.Folder, "donttouch");
            if (!Directory.Exists(folder))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(folder, "*.json"))
            {
                Of(System.IO.Path.GetFileNameWithoutExtension(file));
            }

            ProLog.Info("TEST don't touch: " + _all.Count + " item(s) marked are left alone - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("don't touch load", e);
        }
    }

    /// <summary>The item itself is marked.</summary>
    internal static bool Has(string id) => _all.Count > 0 && _all.Contains(id);

    internal static bool Has(Item item) => Has(item.Id.ToString());

    /// <summary>The item or a container it lies in is marked.</summary>
    internal static bool Covered(Item item, IReadOnlyDictionary<string, Item> byId)
    {
        if (_all.Count == 0)
        {
            return false;
        }

        var current = item;
        for (var i = 0; i < 64 && current != null; i++)
        {
            if (_all.Contains(current.Id.ToString()))
            {
                return true;
            }

            current = current.ParentId != null && byId.TryGetValue(current.ParentId.ToString(), out var up) ? up : null;
        }

        return false;
    }

    internal static bool Covered(Item item, IEnumerable<Item> all) => _all.Count > 0 && Covered(item, ById(all));

    internal static Dictionary<string, Item> ById(IEnumerable<Item> all)
    {
        var map = new Dictionary<string, Item>();
        foreach (var item in all)
        {
            map[item.Id.ToString()] = item;
        }

        return map;
    }

    public static object Get(MongoId sessionId)
    {
        lock (Gate)
        {
            return new { Ok = true, Ids = Of(sessionId.ToString()).ToList() };
        }
    }

    public static object Set(MongoId sessionId, DontTouchRequest request)
    {
        try
        {
            lock (Gate)
            {
                var profile = sessionId.ToString();
                var set = Of(profile);
                var changed = request.On ? set.Add(request.Id) : set.Remove(request.Id);
                if (changed)
                {
                    var file = FileOf(profile);
                    Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, JsonSerializer.Serialize(set));
                    _all = Marked.Values.SelectMany(s => s).ToHashSet();
                }

                ProLog.Info("TEST don't touch: " + request.Id + (request.On ? " marked" : " freed") + ", " + set.Count + " marked in all - ok.");
                return new { Ok = true, Ids = set.ToList() };
            }
        }
        catch (Exception e)
        {
            ProLog.Error("don't touch set", e);
            return new { Ok = false, Error = e.Message };
        }
    }
}
