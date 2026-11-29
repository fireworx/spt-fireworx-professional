using System.Collections;
using System.Reflection;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class WishlistSyncRequest : IRequestData
{
    /// <summary>The wishlist group number of the hideout group (the client knows its value).</summary>
    public int Group { get; set; }
    /// <summary>What the wishlist should hold for this add-on: item template ids.</summary>
    public List<string> Desired { get; set; } = [];
}

public sealed class WishlistSetRequest : IRequestData
{
    public string Tpl { get; set; } = "";
    public bool On { get; set; }
    /// <summary>The wishlist group number the client knows (Other for what the player wishes himself).</summary>
    public int Group { get; set; }
}

public sealed class WishlistSyncResponse
{
    public bool Ok { get; set; }
    public List<string> Added { get; set; } = [];
    public List<string> Removed { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>
/// The automatic wishlist: the client says which items are missing (material of the next levels, tools, stock to keep), the server adds
/// them to the profile's wishlist and takes out what it added earlier and is not wanted any more. Entries the player put in himself are never
/// touched; what this add-on added is remembered in wishlist-auto/&lt;profile id&gt;.json in the mod folder. The wishlist is found by its
/// name (the property holding "wish" in its name), so it works with whatever the server version calls it.
/// </summary>
public static class ProWishlist
{
    private static readonly object Lock = new();

    private static string FileOf(object pmc)
    {
        var id = ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown";
        return System.IO.Path.Combine(ProLog.Folder, "wishlist-auto", id + ".json");
    }

    private static HashSet<string> Load(string file)
    {
        try
        {
            if (File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(file)) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Error("wishlist (own file)", e);
        }

        return [];
    }

    private static void Save(string file, HashSet<string> ours)
    {
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(ours));
    }

    /// <summary>The wishlist dictionary of the profile (created when the property is empty), or null.</summary>
    private static IDictionary? FindWishlist(object root, int depth, HashSet<object> seen)
    {
        if (root == null || depth < 0 || !seen.Add(root))
        {
            return null;
        }

        foreach (var property in root.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || !property.CanRead)
            {
                continue;
            }

            if (property.Name.Contains("wish", StringComparison.OrdinalIgnoreCase) && typeof(IDictionary).IsAssignableFrom(property.PropertyType) || property.Name.Contains("wish", StringComparison.OrdinalIgnoreCase) && property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition().Name.StartsWith("Dictionary"))
            {
                var value = property.GetValue(root) as IDictionary;
                if (value == null && property.CanWrite)
                {
                    value = Activator.CreateInstance(property.PropertyType) as IDictionary;
                    property.SetValue(root, value);
                }

                if (value != null)
                {
                    return value;
                }
            }
        }

        // one or two levels down (the profile around the character, the character's own data)
        foreach (var property in root.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || !property.CanRead || property.PropertyType.IsPrimitive || property.PropertyType == typeof(string)
                || property.PropertyType.Namespace == null || !property.PropertyType.Namespace.StartsWith("SPTarkov") || typeof(IEnumerable).IsAssignableFrom(property.PropertyType))
            {
                continue;
            }

            object? child;
            try
            {
                child = property.GetValue(root);
            }
            catch (Exception)
            {
                continue;
            }

            var found = FindWishlist(child!, depth - 1, seen);
            if (found != null)
            {
                return found;
            }
        }

        return null;
    }

    private static object Key(IDictionary dict, string tpl)
    {
        var keyType = dict.GetType().IsGenericType ? dict.GetType().GetGenericArguments()[0] : typeof(string);
        return keyType == typeof(MongoId) ? new MongoId(tpl) : tpl;
    }

    private static object Value(IDictionary dict, int group)
    {
        var valueType = dict.GetType().IsGenericType ? dict.GetType().GetGenericArguments()[1] : typeof(int);
        return Convert.ChangeType(group, Nullable.GetUnderlyingType(valueType) ?? valueType);
    }

    /// <summary>One item on or off the wishlist by hand (the handbook window, author 2026-11-28): an entry the player puts in himself, never taken out by the automatic wishlist.</summary>
    public static WishlistSyncResponse Set(MongoId sessionId, WishlistSetRequest request, ProfileHelper profiles)
    {
        var response = new WishlistSyncResponse();
        try
        {
            lock (Lock)
            {
                var pmc = profiles.GetPmcProfile(sessionId);
                var dict = pmc == null ? null : FindWishlist(pmc, 0, []) ?? FindWishlist(profiles.GetFullProfile(sessionId)!, 2, []);
                if (dict == null || string.IsNullOrWhiteSpace(request.Tpl))
                {
                    response.Error = "No wishlist in the profile";
                    return response;
                }

                var key = Key(dict, request.Tpl);
                var file = FileOf(pmc!);
                var ours = Load(file);
                if (request.On)
                {
                    dict[key] = Value(dict, request.Group);
                    ours.Remove(request.Tpl); // from now on it is the player's own entry
                    response.Added.Add(request.Tpl);
                }
                else if (dict.Contains(key))
                {
                    dict.Remove(key);
                    ours.Remove(request.Tpl);
                    response.Removed.Add(request.Tpl);
                }

                Save(file, ours);
                ProLog.Info("TEST wishlist by hand: " + request.Tpl + (request.On ? " put on" : " taken off") + " the wishlist - ok.");
                response.Ok = true;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("wishlist set", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
    public static WishlistSyncResponse Sync(MongoId sessionId, WishlistSyncRequest request, ProfileHelper profiles)
    {
        var response = new WishlistSyncResponse();
        try
        {
            lock (Lock)
            {
                var pmc = profiles.GetPmcProfile(sessionId);
                if (pmc == null)
                {
                    response.Error = "No profile";
                    return response;
                }

                var dict = FindWishlist(pmc, 0, [])
                    ?? FindWishlist(profiles.GetFullProfile(sessionId)!, 2, []);
                if (dict == null)
                {
                    ProLog.Info("wishlist: no wishlist found in the profile (looked for a property with 'wish' in its name).");
                    response.Error = "No wishlist in the profile";
                    return response;
                }

                var file = FileOf(pmc);
                var ours = Load(file);
                var desired = (request.Desired ?? []).Where(t => !string.IsNullOrWhiteSpace(t)).ToHashSet();
                foreach (var tpl in ours.ToList())
                {
                    if (desired.Contains(tpl))
                    {
                        continue;
                    }

                    ours.Remove(tpl);
                    var key = Key(dict, tpl);
                    if (dict.Contains(key))
                    {
                        dict.Remove(key);
                        response.Removed.Add(tpl);
                    }
                }

                foreach (var tpl in desired)
                {
                    var key = Key(dict, tpl);
                    if (dict.Contains(key))
                    {
                        continue; // already there (put in by the player, or by us earlier)
                    }

                    dict[key] = Value(dict, request.Group);
                    ours.Add(tpl);
                    response.Added.Add(tpl);
                }

                Save(file, ours);
                if (response.Added.Count > 0 || response.Removed.Count > 0)
                {
                    ProLog.Info("wishlist: " + response.Added.Count + " added, " + response.Removed.Count + " removed.");
                }

                response.Ok = true;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("wishlist", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
