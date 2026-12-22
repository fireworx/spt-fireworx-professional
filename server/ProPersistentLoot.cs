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
    /// <summary>A door that needs a key, and whether it is locked now (rolling loot).</summary>
    public bool KeyDoor { get; set; }
    public bool Locked { get; set; }
}

public sealed class LootMarker
{
    public double X { get; set; }
    public double Y { get; set; }
    public double Z { get; set; }
    public string Text { get; set; } = "";
    /// <summary>A Loot marker belongs to one container ("c:" + its id) or body ("b:" + the id of its equipment).</summary>
    public string Target { get; set; } = "";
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

public sealed class LootSaveResponse : ProResponse
{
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

public sealed class LootWipeResponse : ProResponse
{
    public bool Enabled { get; set; }
    /// <summary>The world hours of the profile now, and how long kept loot stays.</summary>
    public double Now { get; set; }
    public double Limit { get; set; }
    public List<LootWipeEntry> Maps { get; set; } = [];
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

    /// <summary>The world hours of a profile as stored: the hours of the raids that ended and the hours slept.</summary>
    public static double StoredHours(string profile)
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

    /// <summary>The world hours: the stored ones plus the raid time of the running raid (real seconds * the factor of the setting, credited live; the hideout is read often, which brings the credit up to date).</summary>
    public static double Hours(string profile)
    {
        ProGameClock.LiveCredit(profile);
        return StoredHours(profile) + ProGameClock.LiveHours(profile);
    }

    public static void AddHours(string profile, double hours, bool creditHideout = true)
    {
        if (hours <= 0)
        {
            return;
        }

        if (creditHideout)
        {
            ProGameClock.Credit(profile, hours * 3600); // the hideout runs on raid time
        }

        Directory.CreateDirectory(Dir(profile));
        var total = StoredHours(profile) + hours;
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
        Running[sessionId.ToString()] = Safe(map ?? "");
        WipedInRaid.Remove(sessionId.ToString() + "|" + Safe(map ?? "")); // a mark of a raid that never saved
        ProSeasons.Apply(Hours(sessionId.ToString())); // the season of this raid follows the raid time
        ProMapBake.Begin(sessionId, map);
        if (ProMapBake.Is(sessionId, map))
        {
            ProLog.Info("TEST map bake: " + map + " is generated fresh, the kept loot is not loaded.");
            return; // the bake raid: nothing kept is loaded, the kept files stay as they are
        }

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
                if (RollingOn || now - created < limit) // with rolling loot the map is never generated anew (author 2026-11-30)
                {
                    Stored = Json.Deserialize<List<SpawnpointTemplate>>(File.ReadAllText(lootFile));
                    if (Stored != null)
                    {
                        RemoveDrops(profile, map, Stored, now);
                        RemoveOldLoose(profile, map, Stored, now);
                        Stored = FilterCorpses(Stored, now);
                        ProLog.Info("Persistent loot: " + map + " is not generated, " + Stored.Count + " kept loot entries are loaded (age " + Math.Round(now - created, 1) + " of " + limit + " hours).");
                        return;
                    }
                }

                File.Delete(meta);
                File.Delete(lootFile);
                foreach (var extra in new[] { ".doors.json", ".cars.json", ".markers.json", ".bots.json", ".bodyitems.json", ".bodytimes.json", ".keydoors.json", ".fueltime", ".loosetimes.json", ".loosefill", ".containerfill" })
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
        // a body keeps what it holds (author 2026-12-12): a loose entry whose item is in a body goes (older saves too)
        var inBodies = new HashSet<string>(list.Where(e => e.ExtensionData?.ContainsKey("ProCorpse") ?? false).SelectMany(e => e.Items ?? []).Select(i => i.Id.ToString()));
        var keptInBody = list.RemoveAll(e => e.IsContainer != true && !(e.ExtensionData?.ContainsKey("ProCorpse") ?? false) && e.Root != null && inBodies.Contains(e.Root));
        if (keptInBody > 0)
        {
            ProLog.Info("TEST persistent loot: " + keptInBody + " loose item(s) were in a body as well, the body keeps them - ok.");
        }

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

    private static string Ext(SpawnpointTemplate entry, string name) => entry.ExtensionData != null && entry.ExtensionData.TryGetValue(name, out var value) ? value?.ToString() ?? "" : "";

    private static bool Flag(SpawnpointTemplate entry, string name) => string.Equals(Ext(entry, name), "true", StringComparison.OrdinalIgnoreCase);

    /// <summary>Since when (world hours) an own body is searched and not marked; null for the others.</summary>
    private static double? SearchedSince(SpawnpointTemplate entry) =>
        double.TryParse(Ext(entry, "ProSearchedAt"), System.Globalization.CultureInfo.InvariantCulture, out var at) ? at : null;

    private static bool Expired(SpawnpointTemplate entry, double now) =>
        ProRules.Config.PersistentSearchedBodyHours > 0 && SearchedSince(entry) is { } since && now - since >= ProRules.Config.PersistentSearchedBodyHours;

    // since when (world hours) each own body is searched and not marked, per map: also what was searched in the running raid
    private static string BodyTimesFile(string profile, string map) => System.IO.Path.Combine(Dir(profile), Safe(map) + ".bodytimes.json");

    private static Dictionary<string, double> BodyTimes(string profile, string map)
    {
        var file = BodyTimesFile(profile, map);
        return File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file)) ?? [] : [];
    }

    private static void WriteBodyTimes(string profile, string map, Dictionary<string, double> times)
    {
        Directory.CreateDirectory(Dir(profile));
        File.WriteAllText(BodyTimesFile(profile, map), System.Text.Json.JsonSerializer.Serialize(times));
    }

    /// <summary>
    /// Rolling loot, first part (author 2026-11-30): the own kills all stay, but one that was searched and has no Loot marker is gone after some hours. The time it was first searched is
    /// carried over from the stored list from save to save; a marker set later takes it back.
    /// </summary>
    private static void StampBodies(string profile, string map, List<SpawnpointTemplate> loot, string storedFile, double now)
    {
        var before = BodyTimes(profile, map);
        var kept = new Dictionary<string, double>();
        if (File.Exists(storedFile))
        {
            foreach (var old in Json!.Deserialize<List<SpawnpointTemplate>>(File.ReadAllText(storedFile)) ?? [])
            {
                if (SearchedSince(old) is { } since && Ext(old, "CorpseProfileID") is { Length: > 0 } id && !before.ContainsKey(id))
                {
                    before[id] = since;
                }
            }
        }

        int waiting = 0, gone = 0;
        var expired = new List<SpawnpointTemplate>();
        foreach (var entry in loot.Where(e => e.ExtensionData != null && e.ExtensionData.ContainsKey("ProCorpse")).ToList())
        {
            if (Flag(entry, "ProMarked")) // every body without a Loot marker, shot by the player or not, searched or not (author 2026-12-13; before only searched ones)
            {
                entry.ExtensionData!.Remove("ProSearchedAt");
                continue;
            }

            var since = before.TryGetValue(Ext(entry, "CorpseProfileID"), out var was) ? was : now;
            entry.ExtensionData!["ProSearchedAt"] = since;
            if (Expired(entry, now))
            {
                expired.Add(entry);
                gone++;
            }
            else
            {
                waiting++;
                kept[Ext(entry, "CorpseProfileID")] = since;
            }
        }

        WriteBodyTimes(profile, map, kept);
        RemoveDrops(profile, map, loot, now); // what was thrown out of such a body and lies next to it goes with it
        loot.RemoveAll(expired.Contains);

        if (waiting + gone > 0)
        {
            ProLog.Info("TEST rolling loot: " + waiting + " bod(ies) wait for their " + ProRules.Config.PersistentSearchedBodyHours + " h (Clean Up Hours), " + gone + " removed - ok.");
        }
    }

    private const double DropReach = 3d; // how near to its body a thing must lie to go with it

    // what each own body held when it was first searched, per map: only such things count as "of that body"
    private static string BodyItemsFile(string profile, string map) => System.IO.Path.Combine(Dir(profile), Safe(map) + ".bodyitems.json");

    private static Dictionary<string, List<string>> BodyItems(string profile, string map)
    {
        var file = BodyItemsFile(profile, map);
        return File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(File.ReadAllText(file)) ?? [] : [];
    }

    public static LootSaveResponse RememberBodyItems(MongoId sessionId, BodyItemsRequest request)
    {
        var response = new LootSaveResponse();
        try
        {
            var profile = sessionId.ToString();
            var all = BodyItems(profile, request.Map);
            if (request.Map.Length > 0 && request.Id.Length > 0 && !all.ContainsKey(request.Id))
            {
                all[request.Id] = request.Items; // the first look counts: later the body holds less
                Directory.CreateDirectory(Dir(profile));
                File.WriteAllText(BodyItemsFile(profile, request.Map), System.Text.Json.JsonSerializer.Serialize(all));
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("body items", e);
            response.Error = e.Message;
        }

        return response;
    }

    /// <summary>For the bodies in the list whose time is over: the loose things next to them that came out of them leave the list too.</summary>
    private static void RemoveDrops(string profile, string map, List<SpawnpointTemplate> list, double now)
    {
        var bodies = list.Where(e => e.ExtensionData != null && e.ExtensionData.ContainsKey("ProCorpse") && Expired(e, now)).ToList();
        if (bodies.Count == 0)
        {
            return;
        }

        var all = BodyItems(profile, map);
        var removed = 0;
        foreach (var body in bodies)
        {
            if (!all.TryGetValue(Ext(body, "CorpseProfileID"), out var items))
            {
                continue;
            }

            var held = new HashSet<string>(items);
            removed += list.RemoveAll(e => e.IsContainer != true && !(e.ExtensionData?.ContainsKey("ProCorpse") ?? false) && e.Root != null && held.Contains(e.Root)
                && Math.Pow((e.Position.X) - (body.Position.X), 2) + Math.Pow((e.Position.Y) - (body.Position.Y), 2) + Math.Pow((e.Position.Z) - (body.Position.Z), 2) <= DropReach * DropReach);
        }

        if (removed > 0)
        {
            ProLog.Info("TEST rolling loot: " + removed + " loose thing(s) of removed bodies gone with them - ok.");
        }
    }

    // since when (world hours) a loose thing the player has seen (white) lies there, per map (author 2026-11-30): it goes after the same time as the searched bodies
    private static string LooseTimesFile(string profile, string map) => System.IO.Path.Combine(Dir(profile), Safe(map) + ".loosetimes.json");

    private static Dictionary<string, double> LooseTimes(string profile, string map)
    {
        var file = LooseTimesFile(profile, map);
        return File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file)) ?? [] : [];
    }

    private static void WriteLooseTimes(string profile, string map, Dictionary<string, double> times)
    {
        Directory.CreateDirectory(Dir(profile));
        File.WriteAllText(LooseTimesFile(profile, map), System.Text.Json.JsonSerializer.Serialize(times));
    }

    private static bool Over(double since, double now) => ProRules.Config.PersistentSearchedBodyHours > 0 && now - since >= ProRules.Config.PersistentSearchedBodyHours;

    private static bool Loose(SpawnpointTemplate e) => e.IsContainer != true && !(e.ExtensionData?.ContainsKey("ProCorpse") ?? false) && e.Root != null;

    private static void RemoveOldLoose(string profile, string map, List<SpawnpointTemplate> list, double now)
    {
        var times = LooseTimes(profile, map);
        var removed = list.RemoveAll(e => Loose(e) && times.TryGetValue(e.Root!, out var since) && Over(since, now));
        if (removed > 0)
        {
            ProLog.Info("TEST rolling loot: " + removed + " seen loose thing(s) left lying are gone - ok.");
        }
    }

    // at the end of a raid: what is white and unmarked starts or keeps its time, the rest loses it
    private static void StampLoose(string profile, string map, List<SpawnpointTemplate> loot, double now)
    {
        var before = LooseTimes(profile, map);
        var kept = new Dictionary<string, double>();
        foreach (var e in loot.Where(e => Loose(e) && Flag(e, "ProWhite")))
        {
            kept[e.Root!] = before.TryGetValue(e.Root!, out var was) ? was : now;
        }

        WriteLooseTimes(profile, map, kept);
        var removed = loot.RemoveAll(e => Loose(e) && kept.TryGetValue(e.Root!, out var since) && Over(since, now));
        ProLog.Info("TEST rolling loot: " + (kept.Count - removed) + " seen loose thing(s) wait for their " + ProRules.Config.PersistentSearchedBodyHours + " h, " + removed + " removed - ok.");
    }

    // since when (world hours) a door that needs a key is not locked any more, per map (rolling loot, author 2026-11-30)
    private static string KeyDoorFile(string profile, string map) => System.IO.Path.Combine(Dir(profile), Safe(map) + ".keydoors.json");

    private static Dictionary<string, double> KeyDoors(string profile, string map)
    {
        var file = KeyDoorFile(profile, map);
        return File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file)) ?? [] : [];
    }

    private static void StampKeyDoors(string profile, string map, List<LootDoor> doors)
    {
        var opened = KeyDoors(profile, map);
        var now = Hours(profile);
        foreach (var door in doors.Where(d => d.KeyDoor))
        {
            if (door.Locked)
            {
                opened.Remove(door.Id);
            }
            else if (!opened.ContainsKey(door.Id))
            {
                opened[door.Id] = now;
            }
        }

        File.WriteAllText(KeyDoorFile(profile, map), System.Text.Json.JsonSerializer.Serialize(opened));
    }

    // is the refill of this kind due on this map? Notes the time then; the first look only notes it
    private static bool FillDue(string profile, string map, string kind, double every, double now)
    {
        var file = System.IO.Path.Combine(Dir(profile), Safe(map) + kind);
        var known = File.Exists(file) && double.TryParse(File.ReadAllText(file), System.Globalization.CultureInfo.InvariantCulture, out var last);
        var due = known && now - double.Parse(File.ReadAllText(file), System.Globalization.CultureInfo.InvariantCulture) >= every;
        if (!known || due)
        {
            Directory.CreateDirectory(Dir(profile));
            File.WriteAllText(file, now.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return due;
    }

    /// <summary>The client has rolling loot on (default, until it says otherwise): the kept loot then never expires.</summary>
    internal static bool RollingOn { get; set; } = true; // always on (author 2026-12-13)

    /// <summary>
    /// Rolling loot, second part (author 2026-11-30): in the running raid a fresh generation of the map is made on request; the client lays loose items of it on free places far from the
    /// player. Rooms behind doors with a key get new loot only when the door has been open for some hours; the door is locked again first.
    /// </summary>
    public static RollingResponse Rolling(MongoId sessionId, RollingRequest request, IServiceProvider services)
    {
        var response = new RollingResponse { Ok = true };
        if (ProMapBake.Active(sessionId))
        {
            return response; // the bake raid: no rolling loot
        }

        try
        {
            var generator = services.GetService(typeof(LocationLootGenerator)) as LocationLootGenerator;
            if (generator == null || string.IsNullOrWhiteSpace(request.Map))
            {
                return new RollingResponse { Error = "No loot generator or no map." };
            }

            var profile = sessionId.ToString();
            var now = StoredHours(profile) + Math.Clamp(request.RaidHours, 0, 240);
            // loose loot and containers are refilled every so many world hours, each by its own setting (author 2026-12-01); the client asks often, the map is generated only when one is due
            var hours = Math.Clamp(request.RefillHours, 1, 100);
            response.Refill = FillDue(profile, request.Map, ".loosefill", hours, now);
            var containerHours = Math.Clamp(request.ContainerHours, 1, 100);
            response.ContainerRefill = FillDue(profile, request.Map, ".containerfill", containerHours, now);
            var fresh = new List<SpawnpointTemplate>();
            if (response.Refill || response.ContainerRefill)
            {
                fresh = generator.GenerateLocationLoot(request.Map.ToLowerInvariant()) ?? [];
            }

            if (response.Refill)
            {
                response.Loot = fresh.Where(e => e.IsContainer != true && !PersistentLootGeneratePatch.IsQuest(e)).ToList();
                response.Count = response.Loot.Count;
            }

            if (response.ContainerRefill)
            {
                var wanted = new HashSet<string>(request.Containers ?? []);
                response.Containers = fresh.Where(e => e.IsContainer == true && e.Id != null && wanted.Contains(e.Id)).ToList();
                ProLog.Info("TEST rolling loot: container refill, " + response.Containers.Count + " of " + wanted.Count + " asked container(s) in the fresh map - ok.");
            }
            // the bodies the client names (own, searched, not marked): which have had their time and go now
            var hoursToGo = ProRules.Config.PersistentSearchedBodyHours;
            var times = BodyTimes(profile, request.Map);
            foreach (var id in request.Searched)
            {
                if (!times.ContainsKey(id))
                {
                    times[id] = now;
                }

                if (hoursToGo > 0 && now - times[id] >= hoursToGo)
                {
                    response.Gone.Add(id);
                }
            }

            WriteBodyTimes(profile, request.Map, times);
            var held = BodyItems(profile, request.Map);
            response.Dropped = response.Gone.Where(held.ContainsKey).ToDictionary(id => id, id => held[id]);
            // the cars in the running raid too (author 2026-11-30), wherever the player is
            var stamp = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".fueltime");
            if (ProRules.Config.PersistentFuelHours > 0 && File.Exists(stamp) && double.TryParse(File.ReadAllText(stamp), System.Globalization.CultureInfo.InvariantCulture, out var rolled) && now - rolled >= ProRules.Config.PersistentFuelHours)
            {
                response.Fuel = true;
                File.WriteAllText(stamp, now.ToString(System.Globalization.CultureInfo.InvariantCulture));
                File.Delete(System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".cars.json"));
                ProLog.Info("TEST fuel: the cars of " + request.Map + " are rolled anew in the raid after " + Math.Round(now - rolled, 1) + " h - ok.");
            }
            else if (!File.Exists(stamp))
            {
                Directory.CreateDirectory(Dir(profile));
                File.WriteAllText(stamp, now.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            var loose = LooseTimes(profile, request.Map);
            foreach (var id in request.Loose ?? [])
            {
                if (!loose.ContainsKey(id))
                {
                    loose[id] = now;
                }

                if (Over(loose[id], now))
                {
                    response.LooseGone.Add(id);
                }
            }

            WriteLooseTimes(profile, request.Map, loose);

            if (response.Refill || response.ContainerRefill)
            {
                response.Due = KeyDoors(profile, request.Map).Where(d => now - d.Value >= ProRules.Config.PersistentLockedRoomHours).Select(d => d.Key).ToList(); // a room is only locked again when it also gets loot
            }
            ProLog.Info("TEST rolling loot: round on " + request.Map + " at world hour " + Math.Round(now, 1) + ", refill every " + hours + " h (containers " + containerHours + " h): loose " + (response.Refill ? "due (" + response.Count + " place(s))" : "not due") + ", containers " + (response.ContainerRefill ? "due" : "not due") + ", " + response.Due.Count + " locked room(s) due, " + response.Gone.Count + " of " + request.Searched.Count + " searched bod(ies) over their time - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("rolling loot", e);
            response.Ok = false;
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    /// <summary>Airdrop crates are not kept (author 2026-12-12): the game looks for a container of the scene with the crate's id when it restores the loot ("... is missing").</summary>
    private static readonly HashSet<string> AirdropCrates =
    [
        "622334c873090231d904a9fc", "6223351bb5d97a7b2c635ca7", "6223349b3136504a544d1608", "622334fa3136504a544d160c",
        "66da1b546916142b3b022777", "66da1b49099cf6adcc07a36b", "67614e3a6a90e4f10b0b140d",
    ];

    private static bool IsAirdrop(SpawnpointTemplate e) =>
        e.IsContainer == true && e.Items != null && e.Items.Any(i => i.Id.ToString() == (e.Root ?? e.Id) && AirdropCrates.Contains(i.Template.ToString()));

    private static List<SpawnpointTemplate> FilterCorpses(List<SpawnpointTemplate> list, double now)
    {
        list.RemoveAll(IsAirdrop); // older saves
        foreach (var entry in list)
        {
            if (string.IsNullOrEmpty(entry.Id)) // the game reads Id.Contains(..) when it restores loot: an entry without one ends the raid start with a NullReferenceException
            {
                entry.Id = entry.Root ?? Guid.NewGuid().ToString("N");
            }
        }

        RemoveDoubles(list);
        // every body stays until its clean up time is over (author 2026-12-13: no count of other bodies, no distance; own kills go too)
        var result = new List<SpawnpointTemplate>();
        foreach (var entry in list)
        {
            var ext = entry.ExtensionData;
            if (ext == null || !ext.ContainsKey("ProCorpse"))
            {
                result.Add(entry);
                continue;
            }

            if (!Expired(entry, now))
            {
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
    /// <summary>The map of the raid that runs now, per profile (set when the raid begins, taken away when it is saved).</summary>
    private static readonly Dictionary<string, string> Running = new();

    /// <summary>
    /// Maps wiped while a raid ran on them (author 2026-12-10: the wipe of Customs during a raid was undone 14 s later by the save at its end, with all the bodies): the save of that raid
    /// is thrown away and the files are deleted once more. A mark left from a raid that never saved is dropped when the next raid on that map begins.
    /// </summary>
    private static readonly HashSet<string> WipedInRaid = new();

    private static int WipeFiles(string profile, string key)
    {
        var removed = 0;
        foreach (var extra in new[] { ".meta", ".loot.json", ".doors.json", ".cars.json", ".markers.json", ".bots.json", ".bodyitems.json", ".bodytimes.json", ".keydoors.json", ".fueltime", ".loosetimes.json", ".loosefill", ".containerfill" })
        {
            // Factory keeps its bots by the day or night map
            foreach (var name in key == "factory4" ? new[] { "factory4", "factory4_day", "factory4_night" } : new[] { key })
            {
                var file = System.IO.Path.Combine(Dir(profile), name + extra);
                if (File.Exists(file))
                {
                    File.Delete(file);
                    removed++;
                }
            }
        }

        ProSeen.ClearWhere(profile, name => Safe(name) == key);
        Fresh.Remove(profile + "|" + key);
        return removed;
    }

    public static LootWipeResponse Wipe(MongoId sessionId, LootWipeRequest request)
    {
        try
        {
            var profile = sessionId.ToString();
            var keys = string.Equals(request.Map, "all", StringComparison.OrdinalIgnoreCase) ? WipeMaps.ToList() : WipeMaps.Where(k => string.Equals(k, request.Map, StringComparison.OrdinalIgnoreCase)).ToList();
            var removed = 0;
            var inRaid = "";
            foreach (var key in keys)
            {
                removed += WipeFiles(profile, key);
                if (Running.TryGetValue(profile, out var running) && running == key)
                {
                    WipedInRaid.Add(profile + "|" + key);
                    inRaid = "; a raid runs on " + key + ": what it saves at its end is thrown away";
                }
            }

            ProLog.Info("Persistent loot: wiped on request: " + (keys.Count == 0 ? "no such map (" + request.Map + ")" : string.Join(", ", keys)) + " (" + removed + " file(s))" + inRaid + ".");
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
                    // with Rolling Loot (always on since 2026-12-13) the loot is kept for good: older than Loot Stays Hours it still counts as kept (author 2026-12-13: WIPE was greyed out)
                    entry.Kept = RollingOn || entry.Left > 0;
                }

                response.Maps.Add(entry);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("persistent loot wipes", e);
        }

        return response;
    }
    /// <summary>The kept door states of a map (open, shut, locked), while the kept loot of that map is valid; the same age rule as the loot.</summary>
    public static LootDoorsResponse Doors(MongoId sessionId, LootDoorsRequest request)
    {
        var response = new LootDoorsResponse { Ok = true };
        if (ProMapBake.Active(sessionId))
        {
            return response; // the bake raid: no kept doors, cars, markers or bodies
        }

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
                && (RollingOn || Hours(profile) - created < ProRules.Config.PersistentLootHours))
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
                    foreach (var entry in FilterCorpses(list, Hours(profile)).Where(e => e.ExtensionData != null && e.ExtensionData.ContainsKey("ProCorpse")))
                    {
                        response.Bodies.Add(new LootBody
                        {
                            X = entry.Position.X,
                            Y = entry.Position.Y,
                            Z = entry.Position.Z,
                            Mine = entry.ExtensionData!.TryGetValue("ProMine", out var mine) && string.Equals(mine?.ToString(), "true", StringComparison.OrdinalIgnoreCase),
                        });
                    }
                }

                var cars = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".cars.json");
                // all cars of the map are rolled anew after some hours, also the emptied ones: the client gets no kept amounts then
                var stamp = System.IO.Path.Combine(Dir(profile), Safe(request.Map) + ".fueltime");
                var rollAnew = false;
                if (!File.Exists(stamp) || !double.TryParse(File.ReadAllText(stamp), System.Globalization.CultureInfo.InvariantCulture, out var rolled))
                {
                    File.WriteAllText(stamp, Hours(profile).ToString(System.Globalization.CultureInfo.InvariantCulture));
                }
                else if (ProRules.Config.PersistentFuelHours > 0 && Hours(profile) - rolled >= ProRules.Config.PersistentFuelHours)
                {
                    rollAnew = true;
                    File.WriteAllText(stamp, Hours(profile).ToString(System.Globalization.CultureInfo.InvariantCulture));
                    if (File.Exists(cars))
                    {
                        File.Delete(cars);
                    }

                    ProLog.Info("TEST fuel: the cars of " + request.Map + " are rolled anew after " + Math.Round(Hours(profile) - rolled, 1) + " h - ok.");
                }

                if (!rollAnew && File.Exists(cars))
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
        if (ProMapBake.Active(sessionId))
        {
            ProLog.Info("TEST map bake: the loot of the bake raid is not kept.");
            response.Ok = true;
            return response;
        }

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
            var started = StoredHours(profile);
            var raidHours = Math.Clamp(request.ElapsedHours, 0, 24);
            var creditedLive = ProGameClock.RaidEnded(profile); // the hideout got a part of the raid time already while the raid ran
            AddHours(profile, raidHours, false);
            ProGameClock.Credit(profile, Math.Max(0, raidHours * 3600 - creditedLive));
            Running.Remove(profile);
            if (WipedInRaid.Remove(profile + "|" + Safe(request.Map)))
            {
                var again = WipeFiles(profile, Safe(request.Map)); // what the raid wrote after the wipe (searched things, bodies) goes as well
                response.WorldHours = Hours(profile);
                response.Ok = true;
                ProLog.Info("TEST loot wipe: " + request.Map + " was wiped during this raid: its loot is not kept, " + again + " file(s) written since the wipe deleted, the next raid generates the map - ok.");
                return response;
            }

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

            var lootPath = System.IO.Path.Combine(dir, Safe(request.Map) + ".loot.json");
            var drops = request.Loot.RemoveAll(IsAirdrop);
            if (drops > 0)
            {
                ProLog.Info("TEST persistent loot: " + drops + " airdrop crate(s) of " + request.Map + " not kept - ok.");
            }

            StampBodies(profile, request.Map, request.Loot, lootPath, Hours(profile));
            if (RollingOn)
            {
                StampLoose(profile, request.Map, request.Loot, Hours(profile));
            }
            StampKeyDoors(profile, request.Map, request.Doors);
            File.WriteAllText(lootPath, Json.Serialize(request.Loot) ?? "[]");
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
            response.Failed("persistent loot save", e);
        }

        return response;
    }
}

public sealed class RollingRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>The game's name of the map (bigmap, rezervbase ...).</summary>
    public string Map { get; set; } = "";
    /// <summary>The hours of the running raid so far.</summary>
    public double RaidHours { get; set; }
    /// <summary>The profile ids of the own bodies that are searched and have no Loot marker.</summary>
    public List<string> Searched { get; set; } = [];
    /// <summary>Containers that are to be filled up.</summary>
    public List<string>? Containers { get; set; }
    /// <summary>The ids of the loose things that are white (seen) and not near a Loot marker.</summary>
    public List<string>? Loose { get; set; }
    /// <summary>The setting Rolling Loot Hours.</summary>
    public int RefillHours { get; set; } = 36;
    /// <summary>The setting Container Refill Hours.</summary>
    public int ContainerHours { get; set; } = 36;
}

public sealed class RollingResponse : ProResponse
{
    public int Count { get; set; }
    public List<SpawnpointTemplate> Loot { get; set; } = [];
    /// <summary>Doors with a key that are open long enough: locked again, then their room gets loot.</summary>
    public List<string> Due { get; set; } = [];
    /// <summary>Bodies whose time is over.</summary>
    public List<string> Gone { get; set; } = [];
    /// <summary>Per such body: what it held when first searched.</summary>
    public Dictionary<string, List<string>> Dropped { get; set; } = [];
    public List<SpawnpointTemplate> Containers { get; set; } = [];
    /// <summary>The cars are to be rolled anew.</summary>
    public bool Fuel { get; set; }
    public bool Refill { get; set; }
    public bool ContainerRefill { get; set; }
    public List<string> LooseGone { get; set; } = [];
}

public sealed class BodyItemsRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    public string Map { get; set; } = "";
    /// <summary>The profile id of the body.</summary>
    public string Id { get; set; } = "";
    public List<string> Items { get; set; } = [];
}

public sealed class LootKeepRequest : SPTarkov.Server.Core.Models.Utils.IRequestData
{
    /// <summary>Empty: only read the list; else switch this map (short name).</summary>
    public string Map { get; set; } = "";
    public bool Off { get; set; }
}

public sealed class LootKeepResponse : ProResponse
{
    public bool Enabled { get; set; }
    public List<string> Off { get; set; } = [];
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
            // containers the kept loot does not have (kept before all containers stood on the map) come from the generation, with its content (author 2026-11-30)
            var kept = new HashSet<string>(stored.Where(e => e.IsContainer == true && e.Id != null).Select(e => e.Id!));
            var missing = (__result ?? []).Where(e => e.IsContainer == true && e.Id != null && !kept.Contains(e.Id) && !IsQuest(e)).ToList();
            result.AddRange(missing);
            __result = result;
            ProLog.Info("TEST persistent loot: " + quest.Count + " quest item(s) and " + missing.Count + " missing container(s) of the map added to the kept loot (" + kept.Count + " containers were kept) - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("persistent loot (quest items)", e);
            __result = stored;
        }
    }

    internal static bool IsQuest(SpawnpointTemplate entry) =>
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
            ProRaidLedger.Json = json;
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