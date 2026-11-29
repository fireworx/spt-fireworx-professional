using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Routers;

namespace Professional.Server;

public sealed class MapCaseRequest : IRequestData
{
    /// <summary>A map lying in the stash (put in); empty for a carried map.</summary>
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
    /// <summary>take: the map went into what the player carries (dragged out of the case tile); it is only removed from the case.</summary>
    public bool Carried { get; set; }
}

public sealed class MapCaseStashMap
{
    public string Id { get; set; } = "";
    public string Tpl { get; set; } = "";
}

public sealed class MapCaseResponse
{
    public bool Ok { get; set; }
    /// <summary>The maps in the case (template ids).</summary>
    public List<string> Maps { get; set; } = [];
    /// <summary>The maps in the stash that could be put in.</summary>
    public List<MapCaseStashMap> Stash { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>
/// The map case: the plan maps (Customs plan map and so on) kept with the profile, one of each. A map in the case counts as a map
/// in the inventory for DynamicMaps ("Require a map in your inventory"), like the key ring does for doors. It is a list in the mod
/// folder (mapcase/&lt;profile id&gt;.json). Maps come from the stash or from what is carried and go back to the stash.
/// </summary>
public static class ProMapCase
{
    private const string MapBaseClass = "567849dd4bdc2d150f8b456e";
    private static readonly object Lock = new();

    private static string FileOf(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "mapcase", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    private static List<string> Load(PmcData pmc)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<List<string>>(File.ReadAllText(file)) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Error("map case (file)", e);
        }

        return [];
    }

    internal static int CountOf(PmcData pmc, string tpl)
    {
        lock (Lock)
        {
            return Load(pmc).Count(x => x == tpl);
        }
    }

    private static void Save(PmcData pmc, List<string> maps)
    {
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(maps));
    }

    private static bool IsMap(string tpl, IServiceProvider services)
    {
        try
        {
            var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            dynamic? helper = itemHelperType == null ? null : services.GetService(itemHelperType);
            return helper != null && (bool)helper.IsOfBaseclass(new MongoId(tpl), new MongoId(MapBaseClass));
        }
        catch (Exception e)
        {
            ProLog.Error("map case (class check)", e);
            return false;
        }
    }

    private static MapCaseResponse Answer(PmcData pmc, List<string> maps, IServiceProvider services)
    {
        var response = new MapCaseResponse { Ok = true, Maps = maps };
        foreach (var item in ProHideout.StashItems(pmc))
        {
            var tpl = item.Template.ToString();
            if (!maps.Contains(tpl) && IsMap(tpl, services))
            {
                response.Stash.Add(new MapCaseStashMap { Id = item.Id.ToString(), Tpl = tpl });
            }
        }

        return response;
    }

    private static MapCaseResponse Run(MongoId sessionId, ProfileHelper profiles, Func<PmcData, MapCaseResponse> work)
    {
        try
        {
            lock (Lock)
            {
                var pmc = profiles.GetPmcProfile(sessionId);
                ProProfileStamp.Check(pmc);
                return pmc == null ? new MapCaseResponse { Error = "No profile" } : work(pmc);
            }
        }
        catch (Exception e)
        {
            ProLog.Error("map case", e);
            return new MapCaseResponse { Error = e.GetType().Name + ": " + e.Message };
        }
    }

    public static MapCaseResponse List(MongoId sessionId, ProfileHelper profiles, IServiceProvider services) =>
        Run(sessionId, profiles, pmc => Answer(pmc, Load(pmc), services));

    public static MapCaseResponse Put(MongoId sessionId, MapCaseRequest request, ProfileHelper profiles, IServiceProvider services) =>
        Run(sessionId, profiles, pmc =>
        {
            var maps = Load(pmc);
            var tpl = request.Tpl;
            if (!string.IsNullOrEmpty(request.Id))
            {
                var item = ProHideout.StashItems(pmc).FirstOrDefault(x => x.Id.ToString() == request.Id);
                if (item == null)
                {
                    return new MapCaseResponse { Error = "That map is not in the stash" };
                }

                tpl = item.Template.ToString();
            }

            if (!IsMap(tpl, services))
            {
                return new MapCaseResponse { Error = "That is not a map" };
            }

            if (maps.Contains(tpl))
            {
                return new MapCaseResponse { Error = "The case holds that map already" };
            }

            if (!string.IsNullOrEmpty(request.Id))
            {
                pmc.Inventory!.Items!.RemoveAll(x => x.Id.ToString() == request.Id);
            }

            maps.Add(tpl);
            Save(pmc, maps);
            ProLog.Info("Map " + tpl + " put into the map case.");
            return Answer(pmc, maps, services);
        });

    public static MapCaseResponse Take(MongoId sessionId, MapCaseRequest request, ProfileHelper profiles, IServiceProvider services,
        SPTarkov.Server.Core.Services.Commerce.MailSendService mail, EventOutputHolder outputs) =>
        Run(sessionId, profiles, pmc =>
        {
            var maps = Load(pmc);
            if (!maps.Contains(request.Tpl))
            {
                return new MapCaseResponse { Error = "That map is not in the case" };
            }

            if (request.Carried)
            {
                maps.Remove(request.Tpl);
                Save(pmc, maps);
                ProLog.Info("Map " + request.Tpl + " taken out of the map case into the carried gear.");
                return Answer(pmc, maps, services);
            }

            var item = new Item { Id = new MongoId(), Template = new MongoId(request.Tpl), Upd = new Upd { StackObjectsCount = 1 } };
            var where = ProStash.Put(sessionId, pmc, [item], services, mail, outputs.GetOutput(sessionId));
            maps.Remove(request.Tpl);
            Save(pmc, maps);
            ProLog.Info("Map " + request.Tpl + " taken out of the map case (" + where + ").");
            return Answer(pmc, maps, services);
        });
}
