using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Eft.ItemEvent;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class KeyringRequest : IRequestData
{
    /// <summary>A key lying in the stash (put in); empty for a carried key.</summary>
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    /// <summary>Uses used up (a carried key, or the new count after a use).</summary>
    public int Used { get; set; }
    /// <summary>The place in the key ring (take out, use).</summary>
    public int Index { get; set; }
    /// <summary>take: the key went into what the player carries (dragged out of the case tile); it is only removed from the ring, nothing goes into the stash. Found by Tpl (and Used) when Index is not given.</summary>
    public bool Carried { get; set; }
}

public sealed class KeyringSlot
{
    public string Tpl { get; set; } = "";
    public int Used { get; set; }
    public int Max { get; set; }
    /// <summary>The map the key belongs to (the ring is sorted by it).</summary>
    public string Map { get; set; } = "";
}

public sealed class KeyringStashKey
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    public int Used { get; set; }
    public int Max { get; set; }
}

public sealed class KeyringResponse : ProResponse
{
    public int Places { get; set; } = ProKeyring.PlaceCount;
    public List<KeyringSlot> Ring { get; set; } = [];
    /// <summary>The keys in the stash that could be put in.</summary>
    public List<KeyringStashKey> Stash { get; set; } = [];
}

/// <summary>
/// The key ring: up to three keys that stay with the profile (not with the raid) and open doors and containers like carried keys. It is a
/// list in the mod folder (keyring/&lt;profile id&gt;.json); the client turns the entries into key items when a door looks for a key and
/// reports how many uses were used up. Keys come from the stash or from what is carried and go back to the stash.
/// </summary>
public static class ProKeyring
{
    public const int PlaceCount = 3;
    private static readonly object Lock = new();

    private static string FileOf(PmcData pmc)
    {
        var id = ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown";
        return System.IO.Path.Combine(ProLog.Folder, "keyring", id + ".json");
    }

    private static List<KeyringSlot> Load(PmcData pmc)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                var ring = System.Text.Json.JsonSerializer.Deserialize<List<KeyringSlot>>(File.ReadAllText(file)) ?? [];
                Sort(ring, ProHideout.Prop(pmc, "Id")?.ToString() ?? "");
                return ring;
            }
        }
        catch (Exception e)
        {
            ProLog.Error("keyring (file)", e);
        }

        return [];
    }

    internal static int CountOf(PmcData pmc, string tpl)
    {
        lock (Lock)
        {
            return Load(pmc).Count(x => x.Tpl == tpl);
        }
    }

    /// <summary>
    /// By map, the same keys next to each other (author 2026-11-29). The order of equal keys stays, so a use does not move them. Done when read and before written: the places the client names
    /// (take out, use) are those of the list it was sent.
    /// </summary>
    private static void Sort(List<KeyringSlot> ring, string profile)
    {
        var maps = ProKeys.MapsOfKeys(profile); // a key's map only from a door of it you have seen (author 2026-12-14)
        (int Order, string Name) MapOf(string tpl) => maps.TryGetValue(tpl, out var m) ? (m.Order, m.Name) : (int.MaxValue, ProKeys.UnknownMap);
        foreach (var slot in ring)
        {
            slot.Map = MapOf(slot.Tpl).Name;
        }

        var sorted = ring.OrderBy(x => MapOf(x.Tpl).Order).ThenBy(x => x.Tpl, StringComparer.Ordinal).ToList(); // OrderBy keeps the order of equals
        ring.Clear();
        ring.AddRange(sorted);
    }

    private static void Save(PmcData pmc, List<KeyringSlot> ring)
    {
        Sort(ring, ProHideout.Prop(pmc, "Id")?.ToString() ?? "");
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(ring));
    }

    private static KeyringResponse Answer(PmcData pmc, List<KeyringSlot> ring)
    {
        var response = new KeyringResponse { Ok = true };
        foreach (var slot in ring)
        {
            slot.Max = ProKeys.MaxUses(slot.Tpl);
            response.Ring.Add(slot);
        }

        foreach (var item in ProHideout.StashItems(pmc).Where(x => ProKeys.IsKey(x.Template.ToString())))
        {
            var tpl = item.Template.ToString();
            response.Stash.Add(new KeyringStashKey { Id = item.Id.ToString(), Tpl = tpl, Used = ProKeys.UsedOf(item), Max = ProKeys.MaxUses(tpl) });
        }

        return response;
    }

    private static bool Ready(object? database, IServiceProvider services, KeyringResponse response)
    {
        if (ProKeys.Ensure(database, services))
        {
            return true;
        }

        response.Error = "No database service" + ProKeys.DbInfo;
        return false;
    }

    public static KeyringResponse List(MongoId sessionId, ProfileHelper profiles, IServiceProvider services, object? database)
    {
        var response = new KeyringResponse();
        try
        {
            lock (Lock)
            {
                var pmc = profiles.GetPmcProfile(sessionId);
                ProProfileStamp.Check(pmc);
                if (pmc == null || !Ready(database, services, response))
                {
                    response.Error ??= "No profile";
                    return response;
                }

                return Answer(pmc, Load(pmc));
            }
        }
        catch (Exception e)
        {
            response.Failed("keyring", e);
            return response;
        }
    }

    public static KeyringResponse Put(MongoId sessionId, KeyringRequest request, ProfileHelper profiles, IServiceProvider services, object? database)
    {
        var response = new KeyringResponse();
        try
        {
            lock (Lock)
            {
                var pmc = profiles.GetPmcProfile(sessionId);
                if (pmc == null || !Ready(database, services, response))
                {
                    response.Error ??= "No profile";
                    return response;
                }

                var ring = Load(pmc);
                var tpl = request.Tpl;
                var used = request.Used;
                if (!string.IsNullOrEmpty(request.Id))
                {
                    var item = ProHideout.StashItems(pmc).FirstOrDefault(x => x.Id.ToString() == request.Id);
                    if (item == null)
                    {
                        response.Error = "That key is not in the stash";
                        return response;
                    }

                    tpl = item.Template.ToString();
                    used = ProKeys.UsedOf(item);
                    if (!ProKeys.IsKey(tpl))
                    {
                        response.Error = "That is not a key";
                        return response;
                    }

                }
                else if (!ProKeys.IsKey(tpl))
                {
                    response.Error = "That is not a key";
                    return response;
                }

                if (ring.Count(x => x.Tpl == tpl) >= PlaceCount)
                {
                    response.Error = "The key ring holds " + PlaceCount + " of each key";
                    return response;
                }

                if (!string.IsNullOrEmpty(request.Id))
                {
                    pmc.Inventory!.Items!.RemoveAll(x => x.Id.ToString() == request.Id);
                }

                ring.Add(new KeyringSlot { Tpl = tpl, Used = Math.Max(0, used) });
                Save(pmc, ring);
                ProLog.Info("Key " + tpl + " (" + used + " uses used) put into the key ring.");
                return Answer(pmc, ring);
            }
        }
        catch (Exception e)
        {
            response.Failed("keyring", e);
            return response;
        }
    }

    public static KeyringResponse Take(MongoId sessionId, KeyringRequest request, ProfileHelper profiles, IServiceProvider services, object? database,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, EventOutputHolder outputs)
    {
        var response = new KeyringResponse();
        try
        {
            lock (Lock)
            {
                var pmc = profiles.GetPmcProfile(sessionId);
                if (pmc == null || !Ready(database, services, response))
                {
                    response.Error ??= "No profile";
                    return response;
                }

                var ring = Load(pmc);
                var index = request.Index;
                // by template: a key dragged into what is carried, or taken out from the needs overview
                if (index < 0 && !string.IsNullOrEmpty(request.Tpl))
                {
                    index = ring.FindIndex(x => x.Tpl == request.Tpl && x.Used == request.Used);
                    if (index < 0)
                    {
                        index = ring.FindIndex(x => x.Tpl == request.Tpl);
                    }
                }

                if (index < 0 || index >= ring.Count)
                {
                    response.Error = "No key in that place";
                    return response;
                }

                var slot = ring[index];
                if (request.Carried)
                {
                    ring.RemoveAt(index);
                    Save(pmc, ring);
                    ProLog.Info("Key " + slot.Tpl + " (" + slot.Used + " uses used) taken out of the key ring into the carried gear.");
                    return Answer(pmc, ring);
                }

                var item = new Item { Id = new MongoId(), Template = new MongoId(slot.Tpl), Upd = new Upd { StackObjectsCount = 1 } };
                var keyProperty = typeof(Upd).GetProperty("Key");
                if (keyProperty != null && keyProperty.CanWrite)
                {
                    var key = Activator.CreateInstance(Nullable.GetUnderlyingType(keyProperty.PropertyType) ?? keyProperty.PropertyType)!;
                    var counter = key.GetType().GetProperty("NumberOfUsages");
                    counter?.SetValue(key, Convert.ChangeType(slot.Used, Nullable.GetUnderlyingType(counter.PropertyType) ?? counter.PropertyType));
                    keyProperty.SetValue(item.Upd, key);
                }

                var where = ProStash.Put(sessionId, pmc, [item], services, mail, outputs.GetOutput(sessionId));
                ring.RemoveAt(index);
                Save(pmc, ring);
                ProLog.Info("Key " + slot.Tpl + " taken out of the key ring (" + where + ").");
                return Answer(pmc, ring);
            }
        }
        catch (Exception e)
        {
            response.Failed("keyring", e);
            return response;
        }
    }

    /// <summary>A door used a key of the ring: the new count of uses used up; a worn-out key leaves the ring.</summary>
    public static KeyringResponse Use(MongoId sessionId, KeyringRequest request, ProfileHelper profiles, IServiceProvider services, object? database)
    {
        var response = new KeyringResponse();
        try
        {
            lock (Lock)
            {
                var pmc = profiles.GetPmcProfile(sessionId);
                if (pmc == null || !Ready(database, services, response))
                {
                    response.Error ??= "No profile";
                    return response;
                }

                var ring = Load(pmc);
                if (request.Index < 0 || request.Index >= ring.Count || ring[request.Index].Tpl != request.Tpl)
                {
                    response.Error = "No such key in the ring";
                    return response;
                }

                var slot = ring[request.Index];
                slot.Used = Math.Max(slot.Used, request.Used);
                var max = ProKeys.MaxUses(slot.Tpl);
                if (max > 0 && slot.Used >= max)
                {
                    ring.RemoveAt(request.Index);
                    ProLog.Info("Key " + slot.Tpl + " of the key ring is worn out.");
                }

                Save(pmc, ring);
                return Answer(pmc, ring);
            }
        }
        catch (Exception e)
        {
            response.Failed("keyring", e);
            return response;
        }
    }
}
