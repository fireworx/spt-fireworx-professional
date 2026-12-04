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

public sealed class KeysResponse
{
    public bool Ok { get; set; }
    /// <summary>How many copies of each key are wanted (keys wear out).</summary>
    public int Wanted { get; set; }
    public List<KeyMapInfo> Maps { get; set; } = [];
    public string? Error { get; set; }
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
            ProLog.Error("keys discover", e);
            response.Error = e.GetType().Name + ": " + e.Message;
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

    /// <summary>
    /// The keys that open a locked door of each map (the door lists of the DynamicMaps mod, https://github.com/acidphantasm/SPT-DynamicMaps,
    /// built from tarkov.dev data). The loot tables of a map list far more keys than it has doors, so they are not used.
    /// </summary>
    private static readonly Dictionary<string, string[]> MapKeyIds = new()
    {
        ["customs"] = ["5780d0532459777a5108b9a2", "5780d07a2459777de4559324", "5913611c86f77479e0084092", "5448ba0b4bdc2d02308b456c", "593962ca86f774068014d9af", "59387a4986f77401cc236e62", "5938603e86f77435642354f4", "591382d986f774465a6413a7", "59136e1e86f774432f15d133", "591383f186f7744a4c5edcf3", "59136a4486f774447a1ed172", "59148c8a86f774197930e983", "5914578086f774123569ffa4", "5780cf7f2459777de4559322", "5780cf9e2459777df90dcb73", "5672c92d4bdc2d180f8b4567", "5780cfa52459777dfb276eb1", "5780cf722459777a5108b9a1", "5780cf692459777de4559321", "5780cf942459777df90dcb72", "5938504186f7740991483f30", "5938994586f774523a425196", "5780cda02459777b272ede61", "593aa4be86f77457f56379f8", "5913877a86f774432f15d444", "5780d0652459777df90dcb74", "5da743f586f7744014504f72", "5937ee6486f77408994ba448", "5913915886f774123603c392", "5938144586f77473c2087145", "6761a6f90575f25e020816a4"],
        ["factory"] = ["5448ba0b4bdc2d02308b456c", "66acd6702b17692df20144c0"],
        ["groundzero"] = ["658199972dc4e60f6d556a2f", "658199aa38c79576a2569e13", "6581998038c79576a2569e11", "658199a0490414548c0fa83b"],
        ["interchange"] = ["5ad5d49886f77455f9731921", "5e42c71586f7747f245e1343", "5addaffe86f77470b455f900", "5ad5d7d286f77450166e0a89", "5e42c81886f7742a01529f57", "5e42c83786f7742a021fdf3c", "5ad5d64486f774079b080af8", "5ad5db3786f7743568421cce", "5ad5cfbd86f7742c825d6104", "5ad5d20586f77449be26d877", "5ad5ccd186f774446d5706e9", "664d3dd590294949fe2d81b7"],
        ["lab"] = ["5c94bbff86f7747ee735c08f", "5c1e2a1e86f77431ea0ea84c", "5c1e2d1f86f77431e9280bee", "5c1d0c5f86f7744bb2683cf0", "5c1d0dc586f7744baf2e7b79", "5efde6b4f5448336730dbd61", "5c1d0d6d86f7744bb2683e1f", "5c1d0f4986f7744bb01837fa", "5c1e495a86f7743109743dfb", "5c1d0efb86f7744baf2e7b7b", "5c1f79a086f7746ed066fb8f", "6711039f9e648049e50b3307"],
        ["labyrinth"] = ["679b9819a2f2dd4da9023512"],
        ["lighthouse"] = ["61a64428a8c6aa1b795f0ba1", "62987dfc402c7f69bf010923", "62987cb98081af308d7558c8", "61aa5b518f5e7a39b41416e2", "62987c658081af308d7558c6", "61a6444b8c141d68246e2d2f", "62987da96188c076bc0d8c51", "62987e26a77ec735f90a2995", "62a9cb937377a65d7b070cef", "61aa5aed32a4743c3453d319", "61aa81fcb225ac1ead7957c3", "61a64492ba05ef10d62adcc1", "664d3de85f2355673b09aed5", "66265d7be65f224b2e17c6aa"],
        ["reserve"] = ["5d80c66d86f774405611c7d6", "5d80c62a86f7744036212b3f", "5d8e0e0e86f774321140eb56", "5d9f1fa686f774726974a992", "5d947d3886f774447b415893", "5d947d4e86f774447b415895", "5d80cb3886f77440556dbf09", "5d95d6fa86f77424484aa5e9", "5d95d6be86f77424444eb3a7", "5d80cb5686f77440545d1286", "5d80c78786f774403a401e3e", "5d80c88d86f77440556dbf07", "5d80c6fc86f774403a401e3c", "5d80ccdd86f77474f7575e02", "5d80c6c586f77440351beef1", "5d80cd1a86f77402aa362f42", "5d80ccac86f77470841ff452", "5d80c60f86f77440373c4ece", "5da5cdcd86f774529238fb9b", "5d80c8f586f77440373c4ed0", "5d8e3ecc86f774414c78d05e", "5d8e0db586f7744450412a42", "5da46e3886f774653b7a83fe", "5ede7b0c6d23e5473e6e8c66", "5d80cbd886f77470855c26c2", "5d80ca9086f774403a401e40", "5d80c95986f77440351beef3", "5d80c93086f7744036212b41", "5d80cab086f77440535be201", "5ede7a8229445733cb4c18e2"],
        ["shoreline"] = ["5d8e15b686f774445103b190", "5a0eb38b86f774153b320eb0", "5a0eb6ac86f7743124037a28", "5a144dfd86f77445cb5a0982", "5a0ee30786f774023b6ee08f", "5a13f46386f7741dd7384b04", "5a0ee34586f774023b6ee092", "5a0ee4b586f7743698200d22", "5a144bdb86f7741d374bbde0", "5a0eecf686f7740350630097", "5a0ea79b86f7741d4a35298e", "5a13eebd86f7746fd639aa93", "5a0eee1486f77402aa773226", "5a13f35286f77413ef1436b0", "5a0ea64786f7741707720468", "5a0ec6d286f7742c0b518fb5", "5a13f24186f77410e57c5626", "5a0dc95c86f77452440fc675", "5a0dc45586f7742f6b0b73e3", "5a13ef0686f7746e5a411744", "5a145d7b86f7744cbb6f4a13", "5a0eec9686f77402ac5c39f2", "5a13ef7e86f7741290491063", "5a1452ee86f7746f33111763", "5a145d4786f7744cbb6f4a12", "5a145ebb86f77458f1796f05", "5a0eed4386f77405112912aa", "5eff09cd30a7dc22fd1ddfed", "5a0ee37f86f774023657a86f", "664d3ddfdda2e85aca370d75"],
        ["streets"] = ["6582dc4b6ba9e979af6b79f4", "63a39f08cd6db0635c197600", "6582dbf0b8d7830efc45016f", "63a3a93f8a56922e82001f5d", "63a39667c9b3aa4b61683e98", "63a71ed21031ac76fe773c7f", "6398fd8ad3de3849057f5128", "6582dc5740562727a654ebb1", "63a39f6e64283b5e9c56b289", "63a39fd1c9b3aa4b61683efb", "63a39fc0af870e651d58e6ae", "63a39e1d234195315d4020bd", "63a71eb5b7f4570d3a29316b", "63a39dfe3901f439517cafba", "63a39e49cd6db0635c1975fc", "63a39df18a56922e82001f25", "64ccc25f95763a1ae376e447", "64d4b23dc1b37504b41ac2b6", "64ccc268c41e91416064ebc7", "64ccc246ff54fb38131acf29", "6582dbe43a2e5248357dbe9a", "63a39cb1c9b3aa4b61683ee2", "63a397d3af870e651d58e65b", "63a399193901f439517cafb6", "63a39fdf1e21260da44a0256", "64ce572331dd890873175115", "63a39ce4cd6db0635c1975fa", "64ccc1ec1779ad6ba200a137", "64ccc1d4a0f13c24561edf27", "63a71e781031ac76fe773c7d", "63a71e86b7f4570d3a293169", "64ccc1f4ff54fb38131acf27", "63a71e922b25f7513905ca20", "63a39c7964283b5e9c56b280", "63a39c69af870e651d58e6aa", "64ccc24de61ea448b507d34d", "64ccc206793ca11c8f450a38", "64ccc1fe088064307e14a6f7"],
        ["woods"] = ["591ae8f986f77406f854be45", "591afe0186f77431bd616a11", "664d3db6db5dea2bad286955", "6761a6ccd9bbb27ad703c48a"],
    };

    /// <summary>The first map whose doors the key opens (its place in the display order, its name); keys of no listed map come last.</summary>
    internal static (int Order, string Name) MapOf(string tpl)
    {
        for (var i = 0; i < MapGroups.Length; i++)
        {
            if (MapKeyIds.TryGetValue(MapGroups[i].Id, out var keys) && keys.Contains(tpl))
            {
                return (i, MapGroups[i].Name);
            }
        }

        return (MapGroups.Length, "Other");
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
                    _maxUses[tpl] = ProHideout.AsInt(ProHideout.Prop(ProHideout.Prop(pair.Value, "Properties"), "MaximumNumberOfUsage"));
                }
            }
        }

        KeySet.UnionWith(keys);
        ProLog.Info("keys: " + keys.Count + " key templates in the database.");
        foreach (var (id, name) in MapGroups)
        {
            if (!MapKeyIds.TryGetValue(id, out var wanted))
            {
                continue;
            }

            var found = wanted.Where(keys.Contains).Distinct().ToList();
            var unknown = wanted.Where(x => !keys.Contains(x)).Distinct().ToList();
            ProLog.Info("keys: map " + name + " (" + id + "): " + found.Count + " key(s)" + (unknown.Count > 0 ? ", not in the database: " + string.Join(" ", unknown) : "") + ".");
            result.Add((id, name, found));
        }

        return result;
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
            var known = Known(profile);
            foreach (var (id, name, keys) in _maps)
            {
                response.Maps.Add(new KeyMapInfo
                {
                    Id = id,
                    Name = name,
                    Keys = keys.Where(known.Contains).Select(k => new HideoutCostEntry { Tpl = k, Count = WantedCopies, Stash = Usable(stash, k) }).ToList(),
                });
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("keys", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
