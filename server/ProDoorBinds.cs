using System.Text.Json;
using System.Text.RegularExpressions;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Utils;
using Professional.Shared.Definitions;

namespace Professional.Server;

public sealed class DoorVec
{
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
}

/// <summary>A door of a map (scenery door, gate or interactive door) and what hangs on it: the hideout and traders (author 2026-11-25, notes/PLAN-Tuerbindung.md).</summary>
public sealed class DoorBind
{
    public string Map { get; set; } = "";

    /// <summary>The key of the door: its place in the scene (scenery), or wio: and its id (interactive door).</summary>
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public DoorVec Middle { get; set; } = new();

    /// <summary>Where the player stood in front of the door when it was bound (the place to put him at: after a death, a travel).</summary>
    public DoorVec Front { get; set; } = new();

    /// <summary>hideout, or the id of a trader; several per door.</summary>
    public List<string> Entries { get; set; } = [];

    /// <summary>True for the door of the mod itself (the start point), not stored in the file of the profile.</summary>
    public bool Default { get; set; }
}

public sealed class DoorBindFile
{
    public List<DoorBind> Doors { get; set; } = [];
}

public sealed class DoorBindRequest : IRequestData
{
    public string Map { get; set; } = "";
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public DoorVec Middle { get; set; } = new();
    public DoorVec Front { get; set; } = new();

    /// <summary>hideout or the id of a trader.</summary>
    public string Entry { get; set; } = "";

    /// <summary>True: bind to the door; false: take it off.</summary>
    public bool On { get; set; } = true;
}

public sealed class DoorTrader
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
}

public sealed class DoorBindResponse : ProResponse
{
    public List<DoorBind> Doors { get; set; } = [];

    /// <summary>The profile may change the world (bind traders); the hideout can be bound by everybody.</summary>
    public bool Admin { get; set; }

    /// <summary>All traders of the database (mods add some, so the list is not fixed).</summary>
    public List<DoorTrader> Traders { get; set; } = [];
}

public static class ProDoorBinds
{
    /// <summary>
    /// The start point of the game and the fallback of the hideout (author 2026-11-25): the bunker door on Customs. A profile that has no hideout bound (new, or the file could not be
    /// read or saved) has its hideout here. Binding the hideout to another door moves it; there is only one hideout.
    /// </summary>
    internal static DoorBind DefaultHideout() => new()
    {
        Map = "customs",
        Key = "SBG_Custom_multiScene/SOO_LOD0/DOORS/Bunker_Door_B_01_R_220-110 (1)",
        Title = "Bunker_Door_B_01_R_220-110 (1)",
        Middle = new DoorVec { X = 622.17456f, Y = -1.5419861f, Z = -126.46858f },
        Front = new DoorVec { X = 624.25116f, Y = -2.615901f, Z = -126.75119f },
        Entries = ["hideout"],
        Default = true,
    };

    /// <summary>The hideout state of a new character: in front of the default bunker door, facing it.</summary>
    internal static HideoutState DefaultHideoutState()
    {
        var door = DefaultHideout();
        var yaw = (float)(Math.Atan2(door.Middle.X - door.Front.X, door.Middle.Z - door.Front.Z) * 180.0 / Math.PI);
        if (yaw < 0)
        {
            yaw += 360f;
        }

        return new HideoutState { Id = Guid.NewGuid().ToString("N")[..8].ToUpperInvariant(), Map = LocationOf(door.Map)!, X = door.Front.X, Y = door.Front.Y, Z = door.Front.Z, R = yaw };
    }

    // the name of the location as Profi keeps it in its state (the location id of the game)
    internal static string? LocationOf(string map) => map switch
    {
        "customs" => "bigmap",
        "factory" => "factory4",
        "woods" => "woods",
        "shoreline" => "shoreline",
        "interchange" => "interchange",
        "reserve" => "rezervbase",
        "lighthouse" => "lighthouse",
        "streets" => "TarkovStreets",
        "groundzero" => "sandbox",
        "laboratory" => "laboratory",
        _ => null,
    };

    /// <summary>
    /// Profi follows our hideout (author 2026-11-25, "it listens to us"): its stored hideout (map, position, direction) is set to the point in front of the door the hideout is bound
    /// to (the start point of the mod when none is). Profi then does the rest by itself: the map a raid starts on, where the player spawns, where he goes after a death, the hideout
    /// entry of the fast travel. The state service of the core is used; nothing is written when it already says the same.
    /// </summary>
    private static void SyncProfi(MongoId sessionId, List<DoorBind> doors)
    {
        try
        {
            var door = doors.FirstOrDefault(d => d.Entries.Contains("hideout"));
            var location = door == null ? null : LocationOf(door.Map);
            if (door == null || location == null)
            {
                return;
            }

            var id = sessionId.ToString();
            var state = Core.Services.StateService.GetState(id);
            if (state == null)
            {
                ProLog.Info("Door binds: Profi has no state for the profile yet, its hideout is not set.");
                return;
            }

            var yaw = (float)(Math.Atan2(door.Middle.X - door.Front.X, door.Middle.Z - door.Front.Z) * 180.0 / Math.PI);
            if (yaw < 0)
            {
                yaw += 360f;
            }

            ProHideoutExits.SetHideout(location, door.Front.X, door.Front.Y, door.Front.Z, yaw); // the transits from the native exits lead to this door
            var current = state.HideoutState;
            var same = current != null && string.Equals(current.Map, location, StringComparison.OrdinalIgnoreCase)
                       && Math.Abs((current.X ?? 0f) - door.Front.X) < 0.05f && Math.Abs((current.Y ?? 0f) - door.Front.Y) < 0.05f && Math.Abs((current.Z ?? 0f) - door.Front.Z) < 0.05f;
            if (same)
            {
                return;
            }

            state.HideoutState = new HideoutState
            {
                Id = string.IsNullOrEmpty(current?.Id) ? Guid.NewGuid().ToString("N")[..8].ToUpperInvariant() : current.Id,
                Map = location,
                X = door.Front.X,
                Y = door.Front.Y,
                Z = door.Front.Z,
                R = yaw,
            };
            Core.Services.StateService.SaveState(id, state);
            ProLog.Info("TEST profi hideout: set to the door " + door.Title + " on " + door.Map + " (" + location + ", " + door.Front.X.ToString("0.0") + " / " + door.Front.Y.ToString("0.0") + " / " + door.Front.Z.ToString("0.0") + ", facing " + yaw.ToString("0") + ") - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("door binds profi", e);
        }
    }

    /// <summary>The doors of the profile; the start point of the mod is added when no hideout is bound anywhere (a door that is the start point already gets the entry).</summary>
    private static List<DoorBind> WithDefault(List<DoorBind> doors)
    {
        var result = doors.ToList();
        if (!result.Any(d => d.Entries.Contains("hideout")))
        {
            var start = DefaultHideout();
            var same = result.FirstOrDefault(d => d.Map == start.Map && d.Key == start.Key);
            if (same != null)
            {
                same.Entries = same.Entries.Append("hideout").ToList();
                same.Default = true;
            }
            else
            {
                result.Add(start);
            }
        }

        return result;
    }

    /// <summary>The doors of the profile with the start door (for the debug travel).</summary>
    internal static List<DoorBind> DoorsOf(MongoId sessionId) => Merged(sessionId);

    private static string FileOf(MongoId sessionId) => System.IO.Path.Combine(ProLog.Folder, "doorbinds", sessionId + ".json");

    // the traders are bound for the whole server (author 2026-11-26): one file; the hideout stays with the profile
    private static string ServerFile => System.IO.Path.Combine(ProLog.Folder, "doorbinds", "server.json");
    private static readonly object FileLock = new();

    private static DoorBind Clone(DoorBind d) => new() { Map = d.Map, Key = d.Key, Title = d.Title, Middle = d.Middle, Front = d.Front, Entries = [.. d.Entries], Default = d.Default };

    private static DoorBindFile ReadServer()
    {
        lock (FileLock)
        {
            try
            {
                if (!File.Exists(ServerFile))
                {
                    ProDefaults.Restore("traders_default.json", ServerFile);
                }

                return File.Exists(ServerFile) ? JsonSerializer.Deserialize<DoorBindFile>(File.ReadAllText(ServerFile)) ?? new DoorBindFile() : new DoorBindFile();
            }
            catch (Exception e)
            {
                ProLog.Error("door binds server read", e);
                return new DoorBindFile();
            }
        }
    }

    private static void WriteServer(DoorBindFile data)
    {
        lock (FileLock)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(ServerFile)!);
            File.WriteAllText(ServerFile, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    /// <summary>The doors of the traders are the shipped default again (reset of the network); returns how many doors that is.</summary>
    internal static int ResetTraders()
    {
        lock (FileLock)
        {
            if (!ProDefaults.Restore("traders_default.json", ServerFile))
            {
                WriteServer(new DoorBindFile());
            }
        }

        return ReadServer().Doors.Count;
    }

    /// <summary>All doors as one profile sees them: the traders of the server and the hideout of the profile, with the start door as the fallback of the hideout.</summary>
    private static List<DoorBind> Merged(MongoId sessionId)
    {
        var result = ReadServer().Doors.Select(Clone).ToList();
        foreach (var door in Read(sessionId).Doors)
        {
            var same = result.FirstOrDefault(d => d.Map == door.Map && d.Key == door.Key);
            if (same == null)
            {
                result.Add(Clone(door));
            }
            else
            {
                foreach (var entry in door.Entries.Where(e => !same.Entries.Contains(e)))
                {
                    same.Entries.Add(entry);
                }
            }
        }

        return WithDefault(result);
    }

    private static string _absentTold = "";

    /// <summary>
    /// A trader of a mod that is not installed any more is not shown at his door (author 2026-12-01: else the door offered a visit to a bare id). Only what is sent to the game is cut: the
    /// binding stays saved and shows again when the trader is back.
    /// </summary>
    private static List<DoorBind> Present(List<DoorBind> doors, SPTarkov.Server.Core.Models.Spt.Tables.TradersTable table)
    {
        try
        {
            var here = table.Select(pair => pair.Key.ToString()).ToHashSet();
            if (here.Count == 0)
            {
                return doors;
            }

            var absent = new SortedSet<string>();
            foreach (var door in doors)
            {
                foreach (var gone in door.Entries.Where(e => e.Length == 24 && !here.Contains(e)).ToList())
                {
                    door.Entries.Remove(gone);
                    absent.Add(gone);
                }
            }

            var told = string.Join(", ", absent);
            if (told != _absentTold)
            {
                _absentTold = told;
                ProLog.Info("TEST door binds: " + absent.Count + " bound trader(s) are not installed and are not shown (" + told + "), the binding stays - ok.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("door binds (absent traders)", e);
        }

        return doors;
    }

    private static DoorBindFile Read(MongoId sessionId)
    {
        try
        {
            var file = FileOf(sessionId);
            if (File.Exists(file))
            {
                return JsonSerializer.Deserialize<DoorBindFile>(File.ReadAllText(file)) ?? new DoorBindFile();
            }
        }
        catch (Exception e)
        {
            ProLog.Error("door binds read", e);
        }

        return new DoorBindFile();
    }

    private static void Write(MongoId sessionId, DoorBindFile data)
    {
        var file = FileOf(sessionId);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(data, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// Traders that cannot be bound to a point (author 2026-11-25): the BTR driver sits in his vehicle, the Storyteller is no trader to visit. Author 2026-12-12: neither the people of the story
    /// who are only reached over the radio (Mr. Kerman, Voevoda, Taran, the radio station: the radio of the Intelligence Center), the Survivor (on the icebreaker) nor the nameless holder of the
    /// story steps - none of them has goods.
    /// </summary>
    private static readonly HashSet<string> NotBindable = new()
    {
        "656f0f98d80a697f855d34b1", "6864e812f9fe664cb8b8e152",
        "688246518448b05efd61d461", "688246958448b05efd61d462", "68fe15910f29ba3fdbba9d54", "68fe15990f29ba3fdbba9d55", "69e0d6cc77b63940375b9173", "67f7af56c117b6140af2a607",
    };

    private static Dictionary<string, string>? _english;

    /// <summary>
    /// The English nicknames of the game's traders (the database holds Cyrillic or odd names for some: Ref is Arena, the Lightkeeper caretaker, the BTR driver is written in Russian):
    /// read once from the English locale of the server; traders of mods that have no entry there keep the name of the database.
    /// </summary>
    private static string? _englishLanguage;

    private static string? EnglishName(string id)
    {
        // the game's language (author 2026-12-12), English when the game has not asked yet or has no file of that language
        var language = ProLanguage.Game ?? "en";
        if (_english == null || _englishLanguage != language)
        {
            _english = new Dictionary<string, string>();
            _englishLanguage = language;
            try
            {
                var folder = System.IO.Path.Combine(AppContext.BaseDirectory, "SPT_Data", "database", "locales", "global");
                var file = System.IO.Path.Combine(folder, language + ".json");
                if (!File.Exists(file))
                {
                    file = System.IO.Path.Combine(folder, "en.json");
                }

                if (File.Exists(file))
                {
                    var text = File.ReadAllText(file);
                    foreach (Match m in System.Text.RegularExpressions.Regex.Matches(text, "\"([0-9a-f]{24}) Nickname\"\\s*:\\s*\"([^\"]*)\""))
                    {
                        _english[m.Groups[1].Value] = m.Groups[2].Value;
                    }
                }
            }
            catch (Exception e)
            {
                ProLog.Error("door binds english names", e);
            }
        }

        return _english.TryGetValue(id, out var name) && !string.IsNullOrWhiteSpace(name) ? name : null;
    }

    /// <summary>All traders of the database (the table of the server, so the traders that mods add are in it).</summary>
    private static bool _tradersLogged;

    private static List<DoorTrader> Traders(SPTarkov.Server.Core.Models.Spt.Tables.TradersTable table)
    {
        var result = new List<DoorTrader>();
        try
        {
            foreach (var pair in table)
            {
                if (NotBindable.Contains(pair.Key.ToString()))
                {
                    continue;
                }

                var info = pair.Value?.Base;
                var name = EnglishName(pair.Key.ToString()) ?? info?.Nickname;
                if (string.IsNullOrWhiteSpace(name))
                {
                    name = info?.Name;
                }

                result.Add(new DoorTrader { Id = pair.Key.ToString(), Name = string.IsNullOrWhiteSpace(name) ? pair.Key.ToString() : name });
            }
        }
        catch (Exception e)
        {
            ProLog.Error("door binds traders", e);
        }

        var sorted = result.OrderBy(t => t.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        (_tradersLogged ? (Action<string>)ProLog.Trace : ProLog.Info)("Door binds: " + sorted.Count + " trader(s) in the database: " + string.Join(", ", sorted.Select(t => t.Name + " (" + t.Id + ")")) + ".");
        _tradersLogged = true;
        return sorted;
    }
    public static DoorBindResponse Info(MongoId sessionId, SPTarkov.Server.Core.Models.Spt.Tables.TradersTable table, ProfileHelper profiles)
    {
        var response = new DoorBindResponse { Ok = true, Admin = ProAdmin.Allowed(sessionId, profiles) };
        response.Doors = Present(Merged(sessionId), table);
        SyncProfi(sessionId, response.Doors);
        response.Traders = Traders(table);
        return response;
    }

    public static DoorBindResponse Set(MongoId sessionId, DoorBindRequest request, SPTarkov.Server.Core.Models.Spt.Tables.TradersTable table, ProfileHelper profiles)
    {
        var response = new DoorBindResponse();
        try
        {
            if (string.IsNullOrWhiteSpace(request.Map) || string.IsNullOrWhiteSpace(request.Key) || string.IsNullOrWhiteSpace(request.Entry))
            {
                response.Error = "Map, door and entry are needed";
                return response;
            }

            // the traders are bound for the whole server and only by an admin; the hideout belongs to the profile and everybody binds it
            var forHideout = request.Entry == "hideout";
            response.Admin = ProAdmin.Allowed(sessionId, profiles);
            if (!forHideout && !response.Admin)
            {
                ProLog.Info("Door binds: " + sessionId + " is not an admin, the trader " + request.Entry + " was not bound.");
                response.Error = "Only an admin may bind traders (Admins in pro.json).";
                return response;
            }

            var data = forHideout ? Read(sessionId) : ReadServer();
            var door = data.Doors.FirstOrDefault(d => d.Map == request.Map && d.Key == request.Key);
            if (door == null)
            {
                door = new DoorBind { Map = request.Map, Key = request.Key };
                data.Doors.Add(door);
            }

            door.Title = request.Title;
            door.Middle = request.Middle;
            door.Front = request.Front;
            if (request.On && request.Entry == "hideout")
            {
                // there is one hideout: it moves (author 2026-11-25), the start point of the mod is the fallback only
                foreach (var other in data.Doors.Where(d => d != door))
                {
                    other.Entries.Remove("hideout");
                }
            }

            if (request.On && !door.Entries.Contains(request.Entry))
            {
                door.Entries.Add(request.Entry);
            }
            else if (!request.On)
            {
                door.Entries.Remove(request.Entry);
            }

            data.Doors.RemoveAll(d => d.Entries.Count == 0);
            if (forHideout)
            {
                Write(sessionId, data);
            }
            else
            {
                WriteServer(data);
            }

            ProLog.Info("TEST door bind: " + request.Entry + (request.On ? " bound to " : " taken off ") + request.Key + " on " + request.Map + " (" + door.Entries.Count + " entry(ies) on the door now) - ok.");
            response.Ok = true;
            response.Doors = Present(Merged(sessionId), table);
            SyncProfi(sessionId, response.Doors);
            response.Traders = Traders(table);
        }
        catch (Exception e)
        {
            ProLog.Error("door binds set", e);
            response.Error = (e.InnerException ?? e).Message;
        }

        return response;
    }
}