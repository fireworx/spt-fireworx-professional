using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

/// <summary>
/// The on/off state of the hideout stations (generator, water collector, air filter, bitcoin farm, everything that needs power), kept by this mod in a file of its own
/// (stations\{profile}.json beside the DLL) and no longer in the flag of the game's hideout (author 2026-12-02: "entkoppeln, alles virtuell"). The game's own hideout screen and the
/// hideout tick of SPT used the same flag and showed or switched it by themselves (the generator still looked on); now the real flag is kept off and is never read.
/// The first time a profile is seen, the flags of the profile are taken over (migration), then the real ones are switched off.
/// </summary>
public static class ProStations
{
    private static bool _guardLogged;

    private static readonly object Gate = new();

    /// <summary>The lock of the stations' slots: putting in and taking out wait while SPT's hideout update has them (author 2026-12-12).</summary>
    internal static object Lock => Gate;
    private static readonly Dictionary<string, Dictionary<int, bool>> Cache = new();

    private static string IdOf(PmcData pmc) => ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown";

    private static string FileOf(PmcData pmc) => System.IO.Path.Combine(ProLog.Folder, "stations", IdOf(pmc) + ".json");

    private static Dictionary<int, bool> State(PmcData pmc)
    {
        lock (Gate)
        {
            var id = IdOf(pmc);
            if (!Cache.TryGetValue(id, out var state))
            {
                state = Load(pmc);
                Cache[id] = state;
            }

            Neutralize(pmc);
            return state;
        }
    }

    private static Dictionary<int, bool> Load(PmcData pmc)
    {
        var file = FileOf(pmc);
        try
        {
            if (File.Exists(file))
            {
                var read = System.Text.Json.JsonSerializer.Deserialize<Dictionary<int, bool>>(File.ReadAllText(file));
                if (read != null)
                {
                    return read;
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stations: reading " + file, e);
        }

        // migration: what the profile says now becomes the state of this mod (a copy of the old file is kept next to it)
        var state = new Dictionary<int, bool>();
        foreach (var area in pmc.Hideout?.Areas ?? [])
        {
            state[(int)area.Type] = (bool)(ProHideout.Prop(area, "Active") ?? false);
        }

        Save(pmc, state);
        ProLog.Info("TEST stations: the state of " + state.Count + " station(s) of the hideout was taken over into " + file + " (generator " + (state.TryGetValue(4, out var generator) && generator ? "on" : "off") + ") - ok.");
        return state;
    }

    private static void Save(PmcData pmc, Dictionary<int, bool> state)
    {
        try
        {
            var file = FileOf(pmc);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(state));
        }
        catch (Exception e)
        {
            ProLog.Error("stations: writing", e);
        }
    }

    /// <summary>The flags of the game's hideout stay off: it is not used, and what it used to show or switch is no longer of any meaning.</summary>
    private static void Neutralize(PmcData pmc)
    {
        foreach (var area in pmc.Hideout?.Areas ?? [])
        {
            if ((bool)(ProHideout.Prop(area, "Active") ?? false))
            {
                ProCraft.Set(area, "Active", false);
            }
        }
    }

    // ---- the stations with slots (generator, water collector, air filter, bitcoin farm): their slots with the tanks, filters and cards are kept here too

    internal static JsonUtil? Json { get; set; }

    private static readonly int[] Virtualized = [4, 6, 17, 20];
    private static readonly Dictionary<string, Dictionary<int, BotHideoutArea>> Areas = new();

    private static string AreasFileOf(PmcData pmc) => System.IO.Path.Combine(ProLog.Folder, "stations", IdOf(pmc) + ".areas.json");

    private sealed class AreasData
    {
        public Dictionary<string, BotHideoutArea> Areas { get; set; } = new();
    }

    private static BotHideoutArea? Real(PmcData pmc, int type) => pmc.Hideout?.Areas?.FirstOrDefault(a => (int)a.Type == type);

    private static Dictionary<int, BotHideoutArea> AreaMap(PmcData pmc)
    {
        var id = IdOf(pmc);
        if (Areas.TryGetValue(id, out var known))
        {
            return known;
        }

        var map = new Dictionary<int, BotHideoutArea>();
        var file = AreasFileOf(pmc);
        try
        {
            if (File.Exists(file) && Json != null)
            {
                var read = Json.Deserialize<AreasData>(File.ReadAllText(file));
                if (read != null)
                {
                    foreach (var pair in read.Areas)
                    {
                        map[int.Parse(pair.Key)] = pair.Value;
                    }
                }

                Areas[id] = map;
                return map;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("stations: reading " + file, e);
        }

        // migration: the slots of these stations are copied out of the profile; only when the file holds them are the slots of the profile emptied
        if (Json != null)
        {
            foreach (var type in Virtualized)
            {
                var real = Real(pmc, type);
                if (real != null)
                {
                    map[type] = Json.Deserialize<BotHideoutArea>(Json.Serialize(real) ?? "{}")!;
                }
            }

            if (WriteAreas(pmc, map))
            {
                var held = map.Values.Sum(a => a.Slots?.Count(s => s.Items?.Count > 0) ?? 0);
                foreach (var type in map.Keys)
                {
                    foreach (var slot in Real(pmc, type)?.Slots ?? [])
                    {
                        slot.Items?.Clear();
                    }
                }

                ProLog.Info("TEST stations: " + map.Count + " station(s) with " + held + " filled slot(s) were taken over into " + file + " and emptied in the profile - ok.");
            }
        }

        Areas[id] = map;
        return map;
    }

    private static bool WriteAreas(PmcData pmc, Dictionary<int, BotHideoutArea> map)
    {
        try
        {
            var file = AreasFileOf(pmc);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            var data = new AreasData();
            foreach (var pair in map)
            {
                data.Areas[pair.Key.ToString()] = pair.Value;
            }

            var text = Json!.Serialize(data) ?? "{}";
            File.WriteAllText(file, text);
            return File.ReadAllText(file) == text;
        }
        catch (Exception e)
        {
            ProLog.Error("stations: writing the slots", e);
            return false;
        }
    }

    /// <summary>The station for the code of the mod: for the generator and its like the copy of this mod (its level follows the real one), else the real one.</summary>
    public static object? Area(PmcData pmc, int type)
    {
        var real = Real(pmc, type);
        if (real == null || !Virtualized.Contains(type) || Json == null)
        {
            return real;
        }

        lock (Gate)
        {
            var map = AreaMap(pmc);
            if (!map.TryGetValue(type, out var own))
            {
                own = Json.Deserialize<BotHideoutArea>(Json.Serialize(real) ?? "{}")!;
                foreach (var slot in own.Slots ?? [])
                {
                    slot.Items?.Clear();
                }

                map[type] = own;
            }

            own.Level = real.Level; // built and upgraded in the real hideout, filled here
            return own;
        }
    }

    /// <summary>
    /// Around SPT's hideout update (see <see cref="ProGameClock"/>): into = true puts the slots and the on/off state of the stations into the real areas (SPT consumes the fuel and the filters there and
    /// needs the cards for the bitcoin farm); into = false takes the changed slots back into the file of this mod, empties the real slots again and keeps the real flags off.
    /// </summary>
    // What the stations use up (author 2026-12-03): the fuel of the generator and the filters of the water collector and the air filtering unit are used by the hours of raid time, but they should last as in real time of
    // play: 8 h 12 min of a water filter are 8 h 12 min of play, whatever the Raid Time Speed is. The hideout update uses them by the credited game seconds; what is used above the share of the real time is
    // given back right after it (the crafts, the endless productions and the farm still run on the game seconds).
    private static readonly Dictionary<string, double[]> UsedBefore = new();

    private static void NoteUse(PmcData pmc, int type, BotHideoutArea real)
    {
        if (type != 4 && type != 6 && type != 17)
        {
            return;
        }

        UsedBefore[IdOf(pmc) + "/" + type] = (real.Slots ?? []).Select(slot => slot.Items?.FirstOrDefault()?.Upd?.Resource?.Value ?? -1d).ToArray();
    }

    private static void GiveBackUse(PmcData pmc, int type, BotHideoutArea real)
    {
        var factor = ProGameClock.Factor;
        if ((type != 4 && type != 6 && type != 17) || factor <= 1.0001 || !UsedBefore.TryGetValue(IdOf(pmc) + "/" + type, out var before))
        {
            return;
        }

        var slots = (real.Slots ?? []).ToList();
        double given = 0;
        for (var i = 0; i < slots.Count && i < before.Length; i++)
        {
            var resource = slots[i].Items?.FirstOrDefault()?.Upd?.Resource;
            if (resource == null || before[i] < 0 || resource.Value == null)
            {
                continue;
            }

            var used = before[i] - resource.Value.Value;
            if (used > 0.0000001)
            {
                var back = used * (1 - 1 / factor);
                resource.Value += back;
                given += back;
            }
        }

        if (given > 0.001)
        {
            ProLog.Trace("station " + type + ": " + Math.Round(given, 4) + " units given back, the use runs as in real play time (factor " + factor + ")");
        }

        UsedBefore.Remove(IdOf(pmc) + "/" + type);
    }

    public static void Mirror(PmcData pmc, bool into)
    {
        if (Json == null)
        {
            return;
        }

        lock (Gate)
        {
            var map = AreaMap(pmc);
            foreach (var type in Virtualized)
            {
                var real = Real(pmc, type);
                if (real == null || !map.TryGetValue(type, out var own))
                {
                    continue;
                }

                if (into)
                {
                    real.Slots = Json.Deserialize<BotHideoutArea>(Json.Serialize(own) ?? "{}")!.Slots;
                    NoteUse(pmc, type, real);
                }
                else
                {
                    GiveBackUse(pmc, type, real);
                    // only what the update did to the items that are in both (the fuel used) is taken back; the slots of this mod are never replaced: a card or tank put in or taken out
                    // while the update ran (another request) stayed lost that way (author 2026-12-12: "die bitcoinfarm frisst die GPUs", a card loaded at 22:35 was gone a minute later)
                    var after = Json.Deserialize<BotHideoutArea>(Json.Serialize(real) ?? "{}")!.Slots ?? [];
                    var kept = 0;
                    foreach (var mine in own.Slots ?? [])
                    {
                        var theirs = after.FirstOrDefault(x => x.LocationIndex == mine.LocationIndex)?.Items;
                        for (var i = 0; mine.Items != null && i < mine.Items.Count; i++)
                        {
                            var same = theirs?.FirstOrDefault(x => x.Id == mine.Items[i].Id);
                            if (same != null)
                            {
                                mine.Items[i] = same;
                            }
                            else
                            {
                                kept++;
                            }
                        }
                    }

                    if (kept > 0)
                    {
                        ProLog.Info("TEST stations: station " + type + ": " + kept + " item(s) in its slots were not in the game's update (put in meanwhile), they stay - ok.");
                    }

                    foreach (var slot in real.Slots ?? [])
                    {
                        slot.Items?.Clear();
                    }
                }
            }

            var state = State(pmc);
            foreach (var area in pmc.Hideout?.Areas ?? [])
            {
                var type = (int)area.Type;
                if (into)
                {
                    ProCraft.Set(area, "Active", state.TryGetValue(type, out var on) && on);
                }
                else
                {
                    // the game's update switches the generator off when its fuel is gone: that is kept; the real flags go off again
                    if (type == 4 && (state.TryGetValue(4, out var was) && was) && !(bool)(ProHideout.Prop(area, "Active") ?? false))
                    {
                        // only when the fuel is really gone (a switch-off by the game with fuel left is not taken over: it came from the tick finding no tank, not from an empty one)
                        var fuel = map.TryGetValue(4, out var generator) ? FuelLeft(generator) : 0d;
                        if (fuel <= 0.0001)
                        {
                            state[4] = false;
                            _guardLogged = false;
                            Save(pmc, state);
                            ProLog.Info("Generator: the fuel is used up, the generator went off.");
                        }
                        else
                        {
                            // expected on every tick (the real area holds no fuel, the mod does): written once, not every ten seconds
                            if (!_guardLogged)
                            {
                                _guardLogged = true;
                                ProLog.Trace("Generator: the game's update switches it off on every tick (its own area holds no fuel; the mod does, " + Math.Round(fuel, 2) + " units left): it stays on. Written once.");
                            }
                        }
                    }

                    ProCraft.Set(area, "Active", false);
                }
            }

            if (!into)
            {
                WriteAreas(pmc, map);
            }
        }
    }

    /// <summary>Writes the slots of the stations (after a tank was put in or taken out, or fuel was used).</summary>
    public static void SaveAreas(PmcData pmc)
    {
        lock (Gate)
        {
            if (Json != null && Areas.TryGetValue(IdOf(pmc), out var map))
            {
                WriteAreas(pmc, map);
            }
        }
    }

    /// <summary>The units of fuel in the tanks of the generator area (a tank without a resource value counts as full).</summary>
    private static double FuelLeft(BotHideoutArea generator)
    {
        double total = 0;
        foreach (var slot in generator.Slots ?? [])
        {
            var item = slot.Items?.FirstOrDefault();
            if (item == null)
            {
                continue;
            }

            total += item.Upd?.Resource?.Value ?? 1d;
        }

        return total;
    }

    public static bool Active(PmcData pmc, int type)
    {
        var state = State(pmc);
        lock (Gate)
        {
            return state.TryGetValue(type, out var on) && on;
        }
    }

    public static void SetActive(PmcData pmc, int type, bool on)
    {
        var state = State(pmc);
        lock (Gate)
        {
            state[type] = on;
            Save(pmc, state);
        }
    }
}
