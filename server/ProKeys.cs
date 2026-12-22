using System.Reflection;
using System.Collections;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class KeyMapInfo
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public List<HideoutCostEntry> Keys { get; set; } = [];
}

public sealed class KeysRequest : IRequestData
{
    /// <summary>The keys the client carries or has in the key ring: a key you own is a key you know.</summary>
    public List<string>? Owned { get; set; }
}

public sealed class KeyDiscoverRequest : IRequestData
{
    public string KeyId { get; set; } = "";
}

public sealed class KeysResponse : ProResponse
{
    /// <summary>How many copies of each key are wanted (keys wear out).</summary>
    public int Wanted { get; set; }
    public List<KeyMapInfo> Maps { get; set; } = [];
    /// <summary>For the discover route: the key was known before (the client shows the message only for a new one).</summary>
    public bool AlreadyKnown { get; set; }
}

/// <summary>
/// The keys of every map: all keys that appear in the loot tables of a map (loose loot and containers), counted in the stash with the
/// copies that still have uses left. The database is read by name, so it works with the names of the server version at hand. The table of
/// a map is built once and kept.
/// </summary>
public static class ProKeys
{
    // keys the player knows (author 2026-11-24): a key is on the key list and the wishlist only after the player touched a locked door it opens, or after he owns it
    private static string KnownFile(string profile) => System.IO.Path.Combine(ProLog.Folder, "keysknown", profile + ".json");

    private static HashSet<string> Known(string profile)
    {
        try
        {
            var file = KnownFile(profile);
            return File.Exists(file) ? new HashSet<string>(File.ReadAllLines(file).Where(x => x.Length > 0)) : [];
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static void AddKnown(string profile, IEnumerable<string> ids)
    {
        var known = Known(profile);
        var before = known.Count;
        foreach (var id in ids)
        {
            known.Add(id);
        }

        if (known.Count == before)
        {
            return;
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(KnownFile(profile))!);
        File.WriteAllLines(KnownFile(profile), known);
    }

    /// <summary>The client touched a locked door that needs this key: from now on the key is known.</summary>
    public static KeysResponse Discover(MongoId sessionId, KeyDiscoverRequest request)
    {
        var response = new KeysResponse();
        try
        {
            if (!string.IsNullOrWhiteSpace(request.KeyId) && (KeySet.Count == 0 || KeySet.Contains(request.KeyId)))
            {
                var profile = sessionId.ToString();
                response.AlreadyKnown = Known(profile).Contains(request.KeyId);
                if (!response.AlreadyKnown)
                {
                    AddKnown(profile, [request.KeyId]);
                    ProLog.Info("Keys: " + request.KeyId + " is known now (a locked door that needs it was touched).");
                }
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("keys discover", e);
        }

        return response;
    }

    // two copies because keys wear out; with the setting Key Uses at 0 (no limit) one is enough (author 2026-11-29)
    private static int WantedCopies => ProRules.KeyUses == 0 ? 1 : 2;
    private static readonly string[] KeyParents = ["5c99f98d86f7745c314214b3", "5c164d2286f774194c5e69fa"]; // mechanical key, keycard
    private static List<(string Id, string Name, List<string> Keys)>? _maps;
    private static Dictionary<string, int> _maxUses = new();
    private static readonly HashSet<string> KeySet = new();

    /// <summary>Makes sure the key templates are known (the table of the maps is built on the way).</summary>
    internal static bool Ensure(object? injected, IServiceProvider services)
    {
        var database = Database(services);
        if (database == null)
        {
            return false;
        }

        _maps ??= Build(database);
        return true;
    }

    internal static bool IsKey(string tpl) => KeySet.Contains(tpl);

    /// <summary>Every mechanical key and keycard of the game's item table (not only those that lie in a loot table of a map).</summary>
    internal static List<string> AllKeyTemplates(IServiceProvider services)
    {
        var result = new List<string>();
        try
        {
            var database = Database(services);
            if (database?.Items == null)
            {
                return result;
            }

            foreach (DictionaryEntry pair in database.Items)
            {
                var parent = ProHideout.Prop(pair.Value, "Parent")?.ToString();
                if (parent != null && KeyParents.Contains(parent))
                {
                    // SPT 5.0 (author 2026-12-07): what belongs to no map is not spread through the containers and so never gets into the key case: the outdated keys (deprecated),
                    // the test key, the Labyrinth items and the tools (valve, torch); the marked keys open real doors and stay
                    var name = ProHideout.Prop(pair.Value, "Name")?.ToString() ?? "";
                    if (name.Contains("deprecated") || name.Contains("labyrinth") || name.Contains("item_tool_") || name.EndsWith("_test") || name.Contains("_test_") || name.Contains("weapon_test"))
                    {
                        continue;
                    }

                    result.Add(pair.Key.ToString() ?? "");
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("all key templates", e);
        }

        // the three keys that the boss of the Labyrinth carries (client/LabyrinthKey.cs: Labyrinth key, Observation room key, Torture room key) are not spread: the boss is their source (author 2026-12-03; the Knossos card is spread like the others)
        var bossKeys = new HashSet<string> { "679bac1d61f588ae2b062a26", "679baace4e9ca6b3d80586b2", "679baae891966fe40408f14c" };
        return result.Where(x => x.Length > 0 && !bossKeys.Contains(x)).ToList();
    }

    // the setting Key Uses of the client: 0 = no limit, 1 to 40 = that many, -1 = the game's own number
    internal static int MaxUses(string tpl) => ProRules.KeyUses >= 0 ? ProRules.KeyUses : _maxUses.TryGetValue(tpl, out var max) ? max : 0;

    /// <summary>
    /// The limit of the keys at the source (author 2026-12-11): 1 to 40 is put into the item table of the server, the game gets it from there when it starts, nothing is changed in the game
    /// afterwards. 0 (no limit) and -1 leave the game's own number; with 0 the client only stops a key from being used up when it opens something (client/KeyUses.cs).
    /// </summary>
    internal static void SetTemplates()
    {
        try
        {
            var templates = Core.Services.ReflectionUtil.GetService<SPTarkov.Server.Core.Models.Spt.Tables.TemplateTable>();
            if (templates?.Items == null)
            {
                return;
            }

            var changed = 0;
            foreach (var pair in templates.Items)
            {
                var props = pair.Value?.Properties;
                if (props == null || !KeyParents.Contains(pair.Value!.Parent.ToString()))
                {
                    continue;
                }

                var tpl = pair.Key.ToString();
                _maxUses.TryAdd(tpl, props.MaximumNumberOfUsage ?? 0);
                var target = ProRules.KeyUses > 0 ? ProRules.KeyUses : _maxUses[tpl];
                if (props.MaximumNumberOfUsage != target)
                {
                    props.MaximumNumberOfUsage = target;
                    changed++;
                }
            }

            ProLog.Info("TEST key uses: " + changed + " key template(s) set to " + (ProRules.KeyUses > 0 ? ProRules.KeyUses + " use(s)" : "the game's own uses") + (ProRules.KeyUses == 0 ? " (no limit: the client keeps them from being used up)" : "")
                        + " - the game gets it at its next start.");
        }
        catch (Exception e)
        {
            ProLog.Error("key uses (templates)", e);
        }
    }

    /// <summary>The number of uses a copy of a key has used up (0 when it has no counter).</summary>
    internal static int UsedOf(object? item)
    {
        return ProHideout.AsInt(ProHideout.Prop(ProHideout.Prop(ProHideout.Prop(item, "Upd"), "Key"), "NumberOfUsages"));
    }

    internal static string DbInfo = "";

    private sealed class DbSource
    {
        public IDictionary? Items;
        public object? Locations;
    }

    private static bool IsItemTable(IDictionary table)
    {
        foreach (DictionaryEntry pair in table)
        {
            return pair.Value != null && pair.Value.GetType().GetProperty("Properties") != null && pair.Value.GetType().GetProperty("Parent") != null;
        }

        return false;
    }

    private static bool IsLocationTable(IDictionary table)
    {
        foreach (DictionaryEntry pair in table)
        {
            return ProHideout.Prop(pair.Value, "Base") != null;
        }

        return false;
    }

    private static void Probe(object? node, int depth, DbSource source, HashSet<object> seen)
    {
        node = Unwrap(node);
        if (node == null || depth > 3 || source.Items != null && source.Locations != null)
        {
            return;
        }

        var type = node.GetType();
        if (type.IsPrimitive || node is string || !seen.Add(node))
        {
            return;
        }

        if (node is IDictionary dict)
        {
            if (source.Items == null && IsItemTable(dict))
            {
                source.Items = dict;
            }
            else if (source.Locations == null && IsLocationTable(dict))
            {
                source.Locations = dict;
            }

            return;
        }

        if (type.Namespace == null || !type.Namespace.StartsWith("SPTarkov", StringComparison.Ordinal))
        {
            return;
        }

        if (source.Locations == null && type.GetProperties().Count(x => x.GetIndexParameters().Length == 0 && ProHideout.Prop(x.GetValue(node), "Base") != null) > 3)
        {
            source.Locations = node;
            return;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length != 0)
            {
                continue;
            }

            try
            {
                Probe(property.GetValue(node), depth + 1, source, seen);
            }
            catch (Exception)
            {
                // a property that cannot be read is skipped
            }
        }
    }

    private static DbSource? Database(IServiceProvider services)
    {
        var source = new DbSource();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var info = new List<string>();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException e)
            {
                types = e.Types.Where(t => t != null).ToArray()!;
            }
            catch (Exception)
            {
                continue;
            }

            foreach (var type in types.Where(x => x.IsClass && !x.IsAbstract && x.Namespace != null && x.Name != null
                         && (x.Namespace == "SPTarkov.Server.Core.Models.Spt.Tables" || x.Name == "DatabaseTables" || x.Name == "ItemHelper" || x.Name == "DatabaseServer" || x.Name == "DatabaseService")))
            {
                object? instance;
                try
                {
                    instance = services.GetService(type);
                }
                catch (Exception e)
                {
                    info.Add(type.Name + ": " + e.GetType().Name);
                    continue;
                }

                info.Add(type.Name + (instance == null ? ": not registered" : ": ok"));
                if (instance == null)
                {
                    continue;
                }

                if (source.Items == null && type.GetMethod("GetItems", Type.EmptyTypes)?.Invoke(instance, null) is IEnumerable all)
                {
                    var table = new Dictionary<object, object>();
                    foreach (var entry in all)
                    {
                        var key = ProHideout.Prop(entry, "Id");
                        if (key != null)
                        {
                            table[key] = entry;
                        }
                    }

                    if (table.Count > 0)
                    {
                        source.Items = new System.Collections.Hashtable(table);
                    }
                }

                try
                {
                    Probe(instance, 0, source, seen);
                }
                catch (Exception)
                {
                    // looked at the next one
                }
            }
        }

        if (source.Items != null)
        {
            return source;
        }

        DbInfo = " (looked at: " + string.Join(", ", info) + ")";
        return null;
    }

    private static object? Unwrap(object? value)
    {
        // a lazily loaded table keeps its content in Value
        return value != null && value.GetType().Name.StartsWith("LazyLoad", StringComparison.Ordinal) ? ProHideout.Prop(value, "Value") : value;
    }

    private static void Walk(object? node, int depth, HashSet<string> keys, HashSet<string> found, HashSet<object> seen)
    {
        if (node == null || depth > 14)
        {
            return;
        }

        if (node is string text)
        {
            if (keys.Contains(text))
            {
                found.Add(text);
            }

            return;
        }

        var type = node.GetType();
        if (type.IsPrimitive || type.IsEnum)
        {
            return;
        }

        if (type.Name == "MongoId")
        {
            var id = node.ToString() ?? "";
            if (keys.Contains(id))
            {
                found.Add(id);
            }

            return;
        }

        if (!type.IsValueType && !seen.Add(node))
        {
            return;
        }

        node = Unwrap(node);
        if (node is IDictionary dict)
        {
            foreach (DictionaryEntry pair in dict)
            {
                Walk(pair.Key, depth + 1, keys, found, seen);
                Walk(pair.Value, depth + 1, keys, found, seen);
            }

            return;
        }

        if (node is IEnumerable list)
        {
            foreach (var entry in list)
            {
                Walk(entry, depth + 1, keys, found, seen);
            }

            return;
        }

        if (type.Namespace == null || !type.Namespace.StartsWith("SPTarkov", StringComparison.Ordinal))
        {
            return;
        }

        foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || !property.CanRead)
            {
                continue;
            }

            try
            {
                Walk(property.GetValue(node), depth + 1, keys, found, seen);
            }
            catch (Exception)
            {
                // a property that cannot be read is skipped
            }
        }
    }

    /// <summary>The maps a player knows, in display order (day and night factory are one, the two ground zero levels are one).</summary>
    private static readonly (string Id, string Name)[] MapGroups =
    [
        ("customs", "Customs"), ("factory", "Factory"), ("groundzero", "Ground Zero"), ("interchange", "Interchange"),
        ("lighthouse", "Lighthouse"), ("reserve", "Reserve"), ("shoreline", "Shoreline"), ("streets", "Streets of Tarkov"),
        ("lab", "The Lab"), ("labyrinth", "Labyrinth"), ("woods", "Woods"),
    ];

    /// <summary>The map a key belongs to is known only from a door of it you have seen (author 2026-12-14: "solange ich die tür nicht besucht habe, weiss ich nicht wo
    /// der schlüssel hingehört"): the known doors of the profile (ProDoors), the first map in the display order; a key of no seen door is "Unknown map", last.</summary>
    internal const string UnknownMap = "Unknown map";

    internal static Dictionary<string, (int Order, string Id, string Name)> MapsOfKeys(string profile)
    {
        var result = new Dictionary<string, (int, string, string)>();
        foreach (var door in ProDoors.Known(profile))
        {
            var group = MapGroup(door.Map);
            if (group == null || string.IsNullOrEmpty(door.Key))
            {
                continue;
            }

            var order = Array.FindIndex(MapGroups, g => g.Id == group.Value.Id);
            if (!result.TryGetValue(door.Key, out var had) || order < had.Item1)
            {
                result[door.Key] = (order, group.Value.Id, group.Value.Name);
            }
        }

        return result;
    }

    private static (string Id, string Name)? MapGroup(params string[] names)
    {
        foreach (var raw in names)
        {
            var text = (raw ?? "").ToLowerInvariant().Replace(" ", "").Replace("_", "");
            var id = text switch
            {
                "bigmap" or "customs" => "customs",
                "factory4day" or "factory4night" or "factory" => "factory",
                "sandbox" or "sandboxhigh" or "groundzero" or "groundzerohigh" => "groundzero",
                "interchange" => "interchange",
                "lighthouse" => "lighthouse",
                "rezervbase" or "reserve" => "reserve",
                "shoreline" => "shoreline",
                "tarkovstreets" or "streetsoftarkov" => "streets",
                "laboratory" or "thelab" or "lab" => "lab",
                "labyrinth" => "labyrinth",
                "woods" => "woods",
                _ => null,
            };
            if (id != null)
            {
                return MapGroups.First(g => g.Id == id);
            }
        }

        return null;
    }

    private static List<(string Id, string Name, List<string> Keys)> Build(DbSource database)
    {
        var result = new List<(string, string, List<string>)>();
        var keys = new HashSet<string>();
        if (database.Items is IDictionary items)
        {
            foreach (DictionaryEntry pair in items)
            {
                var parent = ProHideout.Prop(pair.Value, "Parent")?.ToString() ?? "";
                if (KeyParents.Contains(parent))
                {
                    var tpl = pair.Key.ToString() ?? "";
                    keys.Add(tpl);
                    _maxUses.TryAdd(tpl, ProHideout.AsInt(ProHideout.Prop(ProHideout.Prop(pair.Value, "Properties"), "MaximumNumberOfUsage"))); // the game's own number: SetTemplates may have changed the table already
                }
            }
        }

        KeySet.UnionWith(keys);
        ProLog.Info("keys: " + keys.Count + " key templates in the database.");
        return result; // the maps of the keys come from the doors each profile has seen (MapsOfKeys)
    }

    /// <summary>Copies of a key in the stash that still have uses left (a key without a limit always counts).</summary>
    private static int Usable(List<SPTarkov.Server.Core.Models.Eft.Common.Tables.Item> stash, string tpl)
    {
        var max = MaxUses(tpl);
        var count = 0;
        foreach (var item in stash.Where(x => x.Template.ToString() == tpl))
        {
            var used = ProHideout.AsInt(ProHideout.Prop(ProHideout.Prop(item.Upd, "Key"), "NumberOfUsages"));
            if (max <= 0 || used < max)
            {
                count++;
            }
        }

        return count;
    }

    public static KeysResponse Get(MongoId sessionId, KeysRequest? request, ProfileHelper profiles, IServiceProvider services, object? injected)
    {
        var response = new KeysResponse { Wanted = WantedCopies };
        try
        {
            var database = Database(services);
            if (database == null)
            {
                response.Error = "No database service" + ProKeys.DbInfo;
                return response;
            }

            _maps ??= Build(database);
            var pmc = profiles.GetPmcProfile(sessionId);
            var stash = pmc == null ? [] : ProHideout.StashItems(pmc);
            var profile = sessionId.ToString();
            // known: touched a locked door that needs it (kept in a file), or owned (in the stash, or reported by the client from the pack and the key ring)
            var owned = new HashSet<string>(stash.Select(x => x.Template.ToString()).Where(KeySet.Contains));
            foreach (var tpl in request?.Owned ?? [])
            {
                if (KeySet.Contains(tpl))
                {
                    owned.Add(tpl);
                }
            }

            AddKnown(profile, owned);
            var known = Known(profile).Where(KeySet.Contains).ToList();
            var mapOf = MapsOfKeys(profile);
            foreach (var group in known.GroupBy(k => mapOf.TryGetValue(k, out var m) ? m : (MapGroups.Length, "unknown", UnknownMap)).OrderBy(g => g.Key.Item1))
            {
                response.Maps.Add(new KeyMapInfo
                {
                    Id = group.Key.Item2,
                    Name = group.Key.Item3,
                    Keys = group.OrderBy(k => k, StringComparer.Ordinal).Select(k => new HideoutCostEntry { Tpl = k, Count = WantedCopies, Stash = Usable(stash, k) }).ToList(),
                });
            }

            ProLog.Info("TEST keys by door: " + known.Count + " known key(s), " + known.Count(mapOf.ContainsKey) + " with the map of a door seen, " + known.Count(k => !mapOf.ContainsKey(k)) + " on an unknown map.");

            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("keys", e);
        }

        return response;
    }
}
