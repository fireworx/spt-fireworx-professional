using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Utils;

namespace Professional.Server;

public sealed class RentRequest : IRequestData
{
    /// <summary>The trader whose stash it is (every trader has his own).</summary>
    public string TraderId { get; set; } = "";
    /// <summary>take: the item (root) to take out.</summary>
    public string Id { get; set; } = "";
    /// <summary>put: the items (with their parts) to put in.</summary>
    public List<Item>? Items { get; set; }
}

public sealed class RentResponse
{
    public bool Ok { get; set; }
    /// <summary>Unix time (seconds) until which the stash is rented (full access); 0 = not rented.</summary>
    public long Until { get; set; }
    /// <summary>"none" (not rented, or deleted), "active" (rented: full access) or "grace" (rental ran out: items can be taken out, nothing can be put in; renting again gives full access).</summary>
    public string State { get; set; } = "none";
    /// <summary>Unix time (seconds) at which the contents are deleted (the end of the grace period); 0 = not rented.</summary>
    public long Deletes { get; set; }
    /// <summary>The game clock of the profile (the rent counts on raid time); Until and Deletes are on this clock.</summary>
    public long Now { get; set; }
    public List<Item> Items { get; set; } = [];
    public string? Error { get; set; }
}

public sealed class RentData
{
    public long Until { get; set; }
    public List<Item> Items { get; set; } = [];
}

/// <summary>
/// The rented stash: a 10x10 stash at a trader, rented for 7 days, kept on the server per profile and trader. When the time runs out
/// there are 7 more days (grace): items can still be taken out, nothing can be put in, renting again gives full access. After that, 14 days
/// after the rental started (7 paid + 7 grace; every renewal moves both on) the contents are deleted. The days run on the real clock and
/// also with the hours slept (sleeping moves the end of the rental closer).
/// </summary>
public static class ProRentStash
{
    private const int Days = 7;
    private const int GraceDays = 7;

    private static string StateOf(RentData data)
    {
        var now = Now();
        return data.Until <= 0 ? "none" : data.Until > now ? "active" : now < data.Until + GraceDays * 86400L ? "grace" : "none";
    }

    private static string Folder(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "rentstash", ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown");

    private static string FileOf(PmcData pmc, string trader)
    {
        var safe = new string((trader ?? "").Where(char.IsLetterOrDigit).ToArray());
        return System.IO.Path.Combine(Folder(pmc), (safe.Length == 0 ? "none" : safe) + ".json");
    }

    /// <summary>What lies in the rented stashes of the profile (every trader; a stash whose rental ran out is kept for a grace period and still counts).</summary>
    internal static List<(string Trader, List<Item> Items)> All(PmcData pmc, JsonUtil json)
    {
        var list = new List<(string, List<Item>)>();
        try
        {
            if (Directory.Exists(Folder(pmc)))
            {
                foreach (var file in Directory.GetFiles(Folder(pmc), "*.json"))
                {
                    var trader = System.IO.Path.GetFileNameWithoutExtension(file);
                    var data = Read(pmc, trader, json);
                    if (data.Items.Count > 0)
                    {
                        list.Add((trader, data.Items));
                    }
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("rent stash all", e);
        }

        return list;
    }

    /// <summary>Takes <paramref name="count"/> items of a kind out of the stash of the trader (a hand-in of the black board); false when there are not enough. Whole items go, a stack is cut.</summary>
    internal static bool TakeItems(PmcData pmc, string trader, string tpl, int count, JsonUtil json)
    {
        var data = Read(pmc, trader, json);
        var roots = data.Items.Where(i => i.Template.ToString() == tpl).ToList();
        var have = roots.Sum(i => (long)(i.Upd?.StackObjectsCount ?? 1));
        if (have < count)
        {
            return false;
        }

        var left = (long)count;
        foreach (var item in roots)
        {
            if (left <= 0)
            {
                break;
            }
            var stack = (long)(item.Upd?.StackObjectsCount ?? 1);
            if (stack > left)
            {
                item.Upd!.StackObjectsCount = stack - left;
                left = 0;
            }
            else
            {
                var ids = ProWeaponTable.Below(data.Items, item.Id.ToString()).Select(x => x.Id.ToString()).ToHashSet();
                data.Items.RemoveAll(x => ids.Contains(x.Id.ToString()));
                left -= stack;
            }
        }

        Write(pmc, trader, data, json);
        return true;
    }

    [ThreadStatic]
    private static string? _profile;

    /// <summary>The rent runs on the game clock of the profile (raid time, author 2026-12-02): 7 days are 7 days of raid time. Read() names the profile.</summary>
    private static long Now() => _profile == null ? DateTimeOffset.UtcNow.ToUnixTimeSeconds() : ProGameClock.Total(_profile);

    private static RentData Read(PmcData pmc, string trader, JsonUtil json)
    {
        _profile = ProHideout.Prop(pmc, "Id")?.ToString();
        try
        {
            var file = FileOf(pmc, trader);
            if (File.Exists(file))
            {
                var data = json.Deserialize<RentData>(File.ReadAllText(file)) ?? new RentData();
                if (data.Until > 0 && Now() >= data.Until + GraceDays * 86400L)
                {
                    ProLog.Info("Rented stash of " + trader + " was not paid again in time: " + data.Items.Count + " item(s) deleted.");
                    data = new RentData();
                    Write(pmc, trader, data, json);
                }

                return data;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("rent stash read", e);
        }

        return new RentData();
    }

    private static void Write(PmcData pmc, string trader, RentData data, JsonUtil json)
    {
        var file = FileOf(pmc, trader);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, json.Serialize(data) ?? "{}");
    }

    private static RentResponse Reply(RentData data) => new() { Ok = true, Until = data.Until, State = StateOf(data), Deletes = data.Until > 0 ? data.Until + GraceDays * 86400L : 0, Now = Now(), Items = data.Items };

    private static RentResponse Run(MongoId sessionId, ProfileHelper profiles, string name, Func<PmcData, RentResponse> work)
    {
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            return pmc == null ? new RentResponse { Error = "No profile" } : work(pmc);
        }
        catch (Exception e)
        {
            ProLog.Error("rent stash " + name, e);
            return new RentResponse { Error = (e.InnerException ?? e).Message };
        }
    }

    public static RentResponse Info(MongoId sessionId, RentRequest request, ProfileHelper profiles, JsonUtil json) =>
        Run(sessionId, profiles, "info", pmc => Reply(Read(pmc, request.TraderId, json)));

    /// <summary>Rents it for 7 days from now, or 7 days more when it is rented already (the client has taken the money).</summary>
    public static RentResponse Rent(MongoId sessionId, RentRequest request, ProfileHelper profiles, JsonUtil json) =>
        Run(sessionId, profiles, "rent", pmc =>
        {
            var data = Read(pmc, request.TraderId, json);
            data.Until = Math.Max(Now(), data.Until) + Days * 86400L;
            Write(pmc, request.TraderId, data, json);
            ProLog.Info("Stash rented at " + request.TraderId + " until " + DateTimeOffset.FromUnixTimeSeconds(data.Until).ToString("u") + ".");
            return Reply(data);
        });

    public static RentResponse Put(MongoId sessionId, RentRequest request, ProfileHelper profiles, JsonUtil json) =>
        Run(sessionId, profiles, "put", pmc =>
        {
            var data = Read(pmc, request.TraderId, json);
            if (StateOf(data) != "active")
            {
                return new RentResponse { Error = StateOf(data) == "grace" ? "The rental ran out: rent the stash again to put things in" : "The stash is not rented" };
            }

            data.Items.AddRange(request.Items ?? []);
            Write(pmc, request.TraderId, data, json);
            return Reply(data);
        });

    /// <summary>Takes an item (with its parts) out and sends it back in the reply; the client puts it into the player's inventory.</summary>
    public static RentResponse Take(MongoId sessionId, RentRequest request, ProfileHelper profiles, JsonUtil json) =>
        Run(sessionId, profiles, "take", pmc =>
        {
            var data = Read(pmc, request.TraderId, json);
            var taken = ProWeaponTable.Below(data.Items, request.Id);
            if (taken.Count == 0)
            {
                return new RentResponse { Error = "That item is not in the stash" };
            }

            var ids = taken.Select(x => x.Id.ToString()).ToHashSet();
            data.Items.RemoveAll(x => ids.Contains(x.Id.ToString()));
            Write(pmc, request.TraderId, data, json);
            return new RentResponse { Ok = true, Until = data.Until, State = StateOf(data), Deletes = data.Until > 0 ? data.Until + GraceDays * 86400L : 0, Items = taken };
        });

    /// <summary>
    /// The whole stash as the inventory screen left it (a flat list). Active: it replaces what was stored. Grace: only taking things out is allowed,
    /// so a list with an item that was not stored is refused. Not rented: refused.
    /// </summary>
    public static RentResponse Save(MongoId sessionId, RentRequest request, ProfileHelper profiles, JsonUtil json) =>
        Run(sessionId, profiles, "save", pmc =>
        {
            var data = Read(pmc, request.TraderId, json);
            var state = StateOf(data);
            if (state == "none")
            {
                return new RentResponse { Error = "The stash is not rented" };
            }

            var incoming = request.Items ?? [];
            if (state == "grace")
            {
                var known = data.Items.Select(x => x.Id.ToString()).ToHashSet();
                var added = incoming.Count(x => !known.Contains(x.Id.ToString()));
                if (added > 0)
                {
                    ProLog.Info("Rented stash of " + request.TraderId + ": save refused, " + added + " new item(s) while the rental has run out.");
                    return new RentResponse { Error = "The rental ran out: nothing can be put in" };
                }
            }

            var before = data.Items.Count;
            data.Items = incoming;
            Write(pmc, request.TraderId, data, json);
            ProLog.Info("Rented stash of " + request.TraderId + " saved (" + state + "): " + incoming.Count + " item(s) now, " + before + " before.");
            return Reply(data);
        });

    /// <summary>Time slept: the end of every rental of the profile moves closer by that many seconds.</summary>
    internal static void Shift(PmcData pmc, long seconds, JsonUtil json)
    {
        try
        {
            var folder = Folder(pmc);
            if (!Directory.Exists(folder))
            {
                return;
            }

            foreach (var file in Directory.GetFiles(folder, "*.json"))
            {
                var data = json.Deserialize<RentData>(File.ReadAllText(file));
                if (data != null && data.Until > 0)
                {
                    data.Until -= seconds;
                    File.WriteAllText(file, json.Serialize(data) ?? "{}");
                }
            }
        }
        catch (Exception e)
        {
            ProLog.Error("rent stash shift", e);
        }
    }
}
