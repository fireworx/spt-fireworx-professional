using System.Reflection;
using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services.InRaid;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class LootDoor
{
    public string Id { get; set; } = "";
    /// <summary>The game's door state: 1 locked, 2 shut, 4 open.</summary>
    public int State { get; set; }
    public double Angle { get; set; }
}

public sealed class LootMarker
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public string Text { get; set; } = "";
}

public sealed class LootBody
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    /// <summary>A body of a bot the player shot (red on the map), else white.</summary>
    public bool Mine { get; set; }
}

public sealed class LootCar
{
    /// <summary>The name and place of the car (stable between raids).</summary>
    public string Key { get; set; } = "";
    /// <summary>The fuel it has left, in units.</summary>
    public double Fuel { get; set; }
}

public sealed class LootDoorsRequest : IRequestData
{
    public string Map { get; set; } = "";
}

public sealed class LootDoorsResponse
{
    public bool Ok { get; set; }
    public List<LootDoor> Doors { get; set; } = [];
    public List<LootCar> Cars { get; set; } = [];
    public List<LootMarker> Markers { get; set; } = [];
    public List<LootBody> Bodies { get; set; } = [];
}

public sealed class LootSaveRequest : IRequestData
{
    public List<LootDoor> Doors { get; set; } = [];
    public List<LootCar> Cars { get; set; } = [];
    public List<LootMarker> Markers { get; set; } = [];
    public string Map { get; set; } = "";
    /// <summary>The game time that passed in the raid, in hours (the clock of the raid).</summary>
    public double ElapsedHours { get; set; }
    public List<SpawnpointTemplate> Loot { get; set; } = [];
}

public sealed class LootSaveResponse
{
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public double WorldHours { get; set; }
}

public sealed class LootWipeRequest : IRequestData
{
    /// <summary>The key of a map (see LootWipeEntry.Map) or "all".</summary>
    public string Map { get; set; } = "";
}
public sealed class LootWipeEntry
{
    public string Map { get; set; } = "";
    /// <summary>Loot of this map is kept and still valid.</summary>
    public bool Kept { get; set; }
    /// <summary>Raid hours since it was kept.</summary>
    public double Age { get; set; }
    /// <summary>Raid hours until it is wiped.</summary>
    public double Left { get; set; }
}

public sealed class LootWipeResponse
{
    public bool Ok { get; set; }
    public bool Enabled { get; set; }
    /// <summary>The world hours of the profile now, and how long kept loot stays.</summary>
    public double Now { get; set; }
    public double Limit { get; set; }
    public List<LootWipeEntry> Maps { get; set; } = [];
    public string? Error { get; set; }
}
/// <summary>
/// Loot that stays (TODO 8, decided by the author 2026-11-24): the loot of a map is generated once and then kept for 24 hours of raid time, with what players took,
/// moved or dropped. The client reports the loose items and the containers when a raid ends or a transit starts (<c>persistentloot/save</c>), the server keeps them per
/// profile and map. When a raid starts on that map and a state is there that is younger than 24 hours, the generation of the loot is <b>skipped</b> and the kept loot
/// is handed to the client (hook on <c>LocationLootGenerator.GenerateLocationLoot</c>); an older state is deleted and the map is generated anew (with the
/// wishlist boost). The time is the "world time" of the profile: the game hours of the raids plus the hours slept (Rest). Checked at the start of a raid only.
/// </summary>
public static class ProPersistentLoot
{
    public static JsonUtil? Json;

    /// <summary>The loot the generation of this raid is replaced with; null when the map is generated.</summary>
    public static List<SpawnpointTemplate>? Stored;

    private static readonly Dictionary<string, double> Fresh = new();

    private static string Dir(string profile) => System.IO.Path.Combine(ProLog.Folder, "persistentloot", profile);

    /// <summary>The key of a map in the file names. Factory has a day and a night map (the time picks one, author 2026-11-24): both share one kept loot.</summary>
    internal static string Safe(string map)
    {
        var key = new string(map.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        return key.StartsWith("factory4", StringComparison.Ordinal) ? "factory4" : key;
    }

    public static double Hours(string profile)
    {
        try
        {
            var file = System.IO.Path.Combine(Dir(profile), "world.json");
            return File.Exists(file) && double.TryParse(File.ReadAllText(file).Trim(), System.Globalization.CultureInfo.InvariantCulture, out var hours) ? hours : 0;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public static void AddHours(string profile, double hours)
    {
        if (hours <= 0)
        {
            return;
        }

        Directory.CreateDirectory(Dir(profile));
        var total = Hours(profile) + hours;
        File.WriteAllText(System.IO.Path.Combine(Dir(profile), "world.json"), total.ToString(System.Globalization.CultureInfo.InvariantCulture));
        ProSeasons.Apply(total); // the season follows the raid time
    }

    // maps whose loot is not kept (author 2026-11-29: a button under each map of the transit network, on by default), by the map's short name, per profile
    private static string OffFile(string profile) => System.IO.Path.Combine(Dir(profile), "off.json");

    private static string TileOf(string map) => Safe(map) switch
    {
        "bigmap" => "customs",
        "factory4" or "factory4day" or "factory4night" => "factory",
        "sandbox" or "sandboxhigh" => "groundzero",
        "rezervbase" => "reserve",
        "tarkovstreets" => "streets",
        var other => other,
    };

    private static HashSet<string> OffMaps(string profile)
    {
        try
        {
            return File.Exists(OffFile(profile)) ? System.Text.Json.JsonSerializer.Deserialize<HashSet<string>>(File.ReadAllText(OffFile(profile))) ?? [] : [];
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot (off list)", e);
            return [];
        }
    }

    private static bool IsOff(string profile, string map) => OffMaps(profile).Contains(TileOf(map));

    public static LootKeepResponse Keep(MongoId sessionId, LootKeepRequest request, SPTarkov.Server.Core.Helpers.Profile.ProfileHelper profiles)
    {
        var response = new LootKeepResponse { Ok = true, Enabled = ProRules.Config.PersistentLoot };
        try
        {
            var profile = sessionId.ToString();
            var off = OffMaps(profile);
            if (!string.IsNullOrEmpty(request.Map))
            {
                if (!ProAdmin.Allowed(sessionId, profiles))
                {
                    return new LootKeepResponse { Error = "Only an admin may change that (Admins in pro.json)." };
                }

                var tile = TileOf(request.Map);
                if (request.Off ? off.Add(tile) : off.Remove(tile))
                {
                    Directory.CreateDirectory(Dir(profile));
                    File.WriteAllText(OffFile(profile), System.Text.Json.JsonSerializer.Serialize(off));
                    ProLog.Info("TEST persistent loot: " + tile + " " + (request.Off ? "off" : "on") + " - ok.");
                }
            }

            response.Off = off.ToList();
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot keep", e);
            response.Ok = false;
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>The start of a raid on a map: loads the kept loot, or notes that the map is generated now.</summary>
    public static void BeginRaid(MongoId sessionId, string map)
    {
        Stored = null;
        ProSeasons.Apply(Hours(sessionId.ToString())); // the season of this raid follows the raid time
        try
        {
            if (!ProRules.Config.PersistentLoot || Json == null || string.Equals(map, "hideout", StringComparison.OrdinalIgnoreCase) || IsOff(sessionId.ToString(), map))
            {
                ProSeen.Clear(sessionId.ToString(), map); // the map is generated anew every raid
                return;
            }

            var profile = sessionId.ToString();
            var now = Hours(profile);
            var meta = System.IO.Path.Combine(Dir(profile), Safe(map) + ".meta");
            var lootFile = System.IO.Path.Combine(Dir(profile), Safe(map) + ".loot.json");
            if (File.Exists(meta) && File.Exists(lootFile) && double.TryParse(File.ReadAllText(meta).Trim(), System.Globalization.CultureInfo.InvariantCulture, out var created))
            {
                var limit = ProRules.Config.PersistentLootHours;
                if (now - created < limit)
                {
                    Stored = Json.Deserialize<List<SpawnpointTemplate>>(File.ReadAllText(lootFile));
                    if (Stored != null)
                    {
                        Stored = FilterCorpses(Stored);
                        ProLog.Info("Persistent loot: " + map + " is not generated, " + Stored.Count + " kept loot entries are loaded (age " + Math.Round(now - created, 1) + " of " + limit + " hours).");
                        return;
                    }
                }

                File.Delete(meta);
                File.Delete(lootFile);
                foreach (var extra in new[] { ".doors.json", ".cars.json", ".markers.json" })
                {
                    var old = System.IO.Path.Combine(Dir(profile), Safe(map) + extra);
                    if (File.Exists(old))
                    {
                        File.Delete(old);
                    }
                }
                ProLog.Info("Persistent loot: the kept loot of " + map + " is older than " + limit + " hours and was deleted, the map is generated anew.");
            }

            Fresh[profile + "|" + Safe(map)] = now;
            ProSeen.Clear(profile, map); // generated anew: nothing is searched on it
        }
        catch (Exception e)
        {
            Stored = null;
            ProLog.Error("persistent loot begin", e);
        }
    }

    /// <summary>The bodies in the kept loot: none when the setting is off, else all the player shot (marked by the client) plus the first N others (the client sends them nearest first).</summary>
    /// <summary>Items that lie loose and are inside a body or container as well (older saves): taken out of the body or container.</summary>
    private static void RemoveDoubles(List<SpawnpointTemplate> list)
    {
        var loose = new HashSet<string>();
        foreach (var entry in list)
        {
            if (entry.IsContainer == true || (entry.ExtensionData?.ContainsKey("ProCorpse") ?? false))
            {
                continue;
            }

            foreach (var item in entry.Items ?? [])
            {
                loose.Add(item.Id.ToString());
            }
        }

        var removed = 0;
        foreach (var entry in list)
        {
            if (!(entry.IsContainer == true || (entry.ExtensionData?.ContainsKey("ProCorpse") ?? false)) || entry.Items == null)
            {
                continue;
            }

            var items = entry.Items.ToList();
            var gone = new HashSet<string>(items.Select(i => i.Id.ToString()).Where(loose.Contains));
            for (var grew = true; grew && gone.Count > 0;)
            {
                grew = false;
                foreach (var item in items)
                {
                    if (item.ParentId != null && gone.Contains(item.ParentId) && gone.Add(item.Id.ToString()))
                    {
                        grew = true;
                    }
                }
            }

            if (gone.Count > 0)
            {
                removed += items.RemoveAll(i => gone.Contains(i.Id.ToString()));
                entry.Items = items;
            }
        }

        if (removed > 0)
        {
            ProLog.Info("Persistent loot: " + removed + " item(s) lay loose and inside a body or container as well, taken out of the body or container.");
        }
    }

    private static List<SpawnpointTemplate> FilterCorpses(List<SpawnpointTemplate> list)
    {
        foreach (var entry in list)
        {
            if (string.IsNullOrEmpty(entry.Id)) // the game reads Id.Contains(..) when it restores loot: an entry without one ends the raid start with a NullReferenceException
            {
                entry.Id = entry.Root ?? Guid.NewGuid().ToString("N");
            }
        }

        RemoveDoubles(list);
        var keep = ProRules.Config.PersistentCorpses;
        var maxOthers = Math.Max(0, ProRules.Config.PersistentCorpsesOthers);
        var result = new List<SpawnpointTemplate>();
        var others = 0;
        foreach (var entry in list)
        {
            var ext = entry.ExtensionData;
            if (ext == null || !ext.ContainsKey("ProCorpse"))
            {
                result.Add(entry);
                continue;
            }

            if (!keep)
            {
                continue;
            }

            var mine = ext.TryGetValue("ProMine", out var flag) && string.Equals(flag?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
            if (mine || others < maxOthers)
            {
                others += mine ? 0 : 1;
                result.Add(entry);
            }
        }

        var corpses = result.Count(e => e.ExtensionData != null && e.ExtensionData.ContainsKey("ProCorpse"));
        if (corpses > 0 || list.Count != result.Count)
        {
            ProLog.Info("Persistent loot: " + corpses + " bot bodies are loaded (" + (list.Count - result.Count) + " left out by the settings).");
        }

        return result;
    }

    /// <summary>The maps whose kept loot is shown in the mod window (the keys of the file names, see Safe).</summary>
    private static readonly string[] WipeMaps = ["bigmap", "factory4", "interchange", "laboratory", "labyrinth", "lighthouse", "rezervbase", "sandbox", "sandboxhigh", "shoreline", "tarkovstreets", "woods"];

    /// <summary>Wipes the kept loot of a map (or of all) on the author's wish (2026-11-28): the files of the loot, the doors, the cars and the markers, and what was searched there; the next raid generates the map anew.</summary>
    public static LootWipeResponse Wipe(MongoId sessionId, LootWipeRequest request)
    {
        try
        {
            var profile = sessionId.ToString();
            var keys = string.Equals(request.Map, "all", StringComparison.OrdinalIgnoreCase) ? WipeMaps.ToList() : WipeMaps.Where(k => string.Equals(k, request.Map, StringComparison.OrdinalIgnoreCase)).ToList();
            var removed = 0;
            foreach (var key in keys)
            {
                foreach (var extra in new[] { ".meta", ".loot.json", ".doors.json", ".cars.json", ".markers.json" })
                {
                    var file = System.IO.Path.Combine(Dir(profile), key + extra);
                    if (File.Exists(file))
                    {
                        File.Delete(file);
                        removed++;
                    }
                }

                ProSeen.ClearWhere(profile, name => Safe(name) == key);
                Fresh.Remove(profile + "|" + key);
            }

            ProLog.Info("Persistent loot: wiped on request: " + (keys.Count == 0 ? "no such map (" + request.Map + ")" : string.Join(", ", keys)) + " (" + removed + " file(s)).");
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot wipe", e);
        }

        return Wipes(sessionId);
    }
    /// <summary>For the mod window (author 2026-11-28): per map whether loot is kept, how old it is and how many raid hours are left until it is wiped (the next raid there generates the map anew).</summary>
    public static LootWipeResponse Wipes(MongoId sessionId)
    {
        var response = new LootWipeResponse { Enabled = ProRules.Config.PersistentLoot, Limit = ProRules.Config.PersistentLootHours };
        try
        {
            var profile = sessionId.ToString();
            response.Now = Hours(profile);
            foreach (var key in WipeMaps)
            {
                var entry = new LootWipeEntry { Map = key };
                var meta = System.IO.Path.Combine(Dir(profile), key + ".meta");
                var lootFile = System.IO.Path.Combine(Dir(profile), key + ".loot.json");
                if (File.Exists(meta) && File.Exists(lootFile) && double.TryParse(File.ReadAllText(meta).Trim(), System.Globalization.CultureInfo.InvariantCulture, out var created))
                {
                    entry.Age = Math.Max(0, response.Now - created);
                    entry.Left = response.Limit - entry.Age;
                    entry.Kept = entry.Left > 0;
                }

                response.Maps.Add(entry);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot wipes", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
    /// <summary>The kept door states of a map (open, shut, locked), while the kept loot of that map is valid; the same age rule as the loot.</summary>
    public static LootDoorsResponse Doors(MongoId sessionId, LootDoorsRequest request)
    {
        var response = new LootDoorsResponse { Ok = true };
        try
        {
            if (!ProRules.Config.PersistentLoot || Json == null || string.IsNullOrWhiteSpace(request.Map))
            {
                return response;
            }

            var profile = sessionId.ToString();
            var meta = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".meta");
            var file = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".doors.json");
            if (IsOff(profile, request.Map))
            {
                // nothing of the map is kept, only the player's own markers
                var own = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".markers.json");
                if (File.Exists(own))
                {
                    response.Markers = Json.Deserialize<List<LootMarker>>(File.ReadAllText(own)) ?? [];
                }

                return response;
            }
            if (File.Exists(meta) && File.Exists(file) && double.TryParse(File.ReadAllText(meta).Trim(), System.Globalization.CultureInfo.InvariantCulture, out var created)
                && Hours(profile) - created < ProRules.Config.PersistentLootHours)
            {
                response.Doors = Json.Deserialize<List<LootDoor>>(File.ReadAllText(file)) ?? [];
                var markers = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".markers.json");
                if (File.Exists(markers))
                {
                    response.Markers = Json.Deserialize<List<LootMarker>>(File.ReadAllText(markers)) ?? [];
                }

                var lootFile = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".loot.json");
                if (File.Exists(lootFile))
                {
                    // the bodies of the kept loot (limited by the settings), for the red and white markers of the map
                    var list = Json.Deserialize<List<SpawnpointTemplate>>(File.ReadAllText(lootFile)) ?? [];
                    foreach (var entry in FilterCorpses(list).Where(e => e.ExtensionData != null && e.ExtensionData.ContainsKey("ProCorpse")))
                    {
                        response.Bodies.Add(new LootBody
                        {
                            X = entry.Position?.X ?? 0,
                            Y = entry.Position?.Y ?? 0,
                            Z = entry.Position?.Z ?? 0,
                            Mine = entry.ExtensionData!.TryGetValue("ProMine", out var mine) && string.Equals(mine?.ToString(), "true", StringComparison.OrdinalIgnoreCase),
                        });
                    }
                }

                var cars = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".cars.json");
                if (File.Exists(cars))
                {
                    response.Cars = Json.Deserialize<List<LootCar>>(File.ReadAllText(cars)) ?? [];
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot doors", e);
        }

        return response;
    }

    public static LootSaveResponse Save(MongoId sessionId, LootSaveRequest request)
    {
        var response = new LootSaveResponse();
        try
        {
            if (!ProRules.Config.PersistentLoot || Json == null || string.IsNullOrWhiteSpace(request.Map))
            {
                response.Ok = true;
                return response;
            }

            var profile = sessionId.ToString();
            var dir = Dir(profile);
            Directory.CreateDirectory(dir);
            var started = Hours(profile);
            AddHours(profile, Math.Clamp(request.ElapsedHours, 0, 24));
            if (IsOff(profile, request.Map))
            {
                File.WriteAllText(System.IO.Path.Combine(dir, Safe(request.Map) + ".markers.json"), Json.Serialize(request.Markers) ?? "[]");
                response.WorldHours = Hours(profile);
                response.Ok = true;
                ProLog.Info("Persistent loot: " + request.Map + " is switched off, nothing of its loot is kept.");
                return response;
            }

            var meta = System.IO.Path.Combine(dir, Safe(request.Map) + ".meta");
            var key = profile + "|" + Safe(request.Map);
            string created;
            if (File.Exists(meta))
            {
                created = File.ReadAllText(meta).Trim(); // the age counts from the generation, not from the last save
            }
            else
            {
                created = (Fresh.TryGetValue(key, out var at) ? at : started).ToString(System.Globalization.CultureInfo.InvariantCulture);
            }

            File.WriteAllText(System.IO.Path.Combine(dir, Safe(request.Map) + ".loot.json"), Json.Serialize(request.Loot) ?? "[]");
            File.WriteAllText(meta, created);
            File.WriteAllText(System.IO.Path.Combine(dir, Safe(request.Map) + ".doors.json"), Json.Serialize(request.Doors) ?? "[]");
            File.WriteAllText(System.IO.Path.Combine(dir, Safe(request.Map) + ".cars.json"), Json.Serialize(request.Cars) ?? "[]");
            File.WriteAllText(System.IO.Path.Combine(dir, Safe(request.Map) + ".markers.json"), Json.Serialize(request.Markers) ?? "[]");
            response.WorldHours = Hours(profile);
            response.Ok = true;
            ProLog.Info("Persistent loot: " + request.Loot.Count + " loot entries of " + request.Map + " kept (" + Math.Round(request.ElapsedHours, 2) + " raid hours added, world time " + Math.Round(response.WorldHours, 1) + " h).");
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot save", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}

public sealed class LootKeepRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>Empty: only read the list; else switch this map (short name).</summary>
    public string Map { get; set; } = "";
    public bool Off { get; set; }
}

public sealed class LootKeepResponse
{
    public bool Ok { get; set; }
    public bool Enabled { get; set; }
    public List<string> Off { get; set; } = [];
    public string? Error { get; set; }
}

public sealed class PersistentLootBeginPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLifecycleService), "GenerateLocationAndLoot");

    [PatchPrefix]
    [HarmonyPriority(Priority.First)]
    public static void Prefix(MongoId sessionId, string name) => ProPersistentLoot.BeginRaid(sessionId, name);

    [PatchPostfix]
    [HarmonyPriority(Priority.Last)]
    public static void Postfix() => ProPersistentLoot.Stored = null;
}

/// <summary>
/// A kept map is not generated: the stored loot is handed out instead. Quest items are not part of it (the game keeps them aside and the client never saves them), so they are taken from a
/// generation of the map and added (author 2026-11-29: the golden Zibbo of "Golden Swag" was missing). Quest items of an older stored list are left out, so none is doubled.
/// </summary>
public sealed class PersistentLootGeneratePatch : AbstractPatch
{
    /// <summary>The item templates of the server (set at the start): is an item a quest item?</summary>
    internal static SPTarkov.Server.Core.Helpers.Items.ItemHelper? Items;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(LocationLootGenerator), "GenerateLocationLoot");

    [PatchPostfix]
    [HarmonyPriority(Priority.Last)]
    public static void Postfix(ref List<SpawnpointTemplate> __result)
    {
        var stored = ProPersistentLoot.Stored;
        if (stored == null)
        {
            return;
        }

        try
        {
            var quest = (__result ?? []).Where(IsQuest).ToList();
            var result = stored.Where(e => e.IsContainer == true || !IsQuest(e)).ToList();
            result.AddRange(quest);
            __result = result;
            ProLog.Info("TEST persistent loot: " + quest.Count + " quest item(s) of the map added to the kept loot - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot (quest items)", e);
            __result = stored;
        }
    }

    private static bool IsQuest(SpawnpointTemplate entry) =>
        Items != null && (entry.Items ?? []).Any(i => Items.GetItem(i.Template).Value?.Properties?.QuestItem == true);
}
[Injectable(TypePriority = 100000)]
public class ProPersistentLootStart(JsonUtil json, SPTarkov.Server.Core.Helpers.Items.ItemHelper items) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            ProPersistentLoot.Json = json;
            PersistentLootGeneratePatch.Items = items;
            new PersistentLootBeginPatch().Enable();
            new PersistentLootGeneratePatch().Enable();
            ProLog.Info("Persistent loot: " + (ProRules.Config.PersistentLoot ? "on, the loot of a map is kept for " + ProRules.Config.PersistentLootHours + " raid hours." : "off (setting PersistentLoot)."));
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot start", e);
        }

        return Task.CompletedTask;
    }
}