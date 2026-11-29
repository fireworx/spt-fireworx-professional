using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class WishStationRequest : IRequestData
{
    public int Area { get; set; }
    public bool On { get; set; }
}

public sealed class WishStationResponse
{
    public bool Ok { get; set; }
    public bool On { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// Which stations' materials go on the wishlist (author 2026-11-27): by default none (author 2026-11-27); the player switches stations on in the hideout menu (gold star).
/// Only the switched-on stations are stored (wishstationson\{profile}.json in the mod folder). The needs overview (and with it the automatic wishlist) takes only these.
/// </summary>
public static class ProWishStation
{
    private static readonly object Lock = new();

    private static string FileOf(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "wishstationson", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    internal static HashSet<int> On(PmcData pmc)
    {
        lock (Lock)
        {
            try
            {
                var file = FileOf(pmc);
                if (File.Exists(file))
                {
                    return System.Text.Json.JsonSerializer.Deserialize<HashSet<int>>(File.ReadAllText(file)) ?? [];
                }
            }
            catch (Exception e)
            {
                ProLog.Error("wish stations", e);
            }

            return [];
        }
    }

    public static WishStationResponse Set(MongoId sessionId, WishStationRequest request, ProfileHelper profiles)
    {
        var response = new WishStationResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null)
            {
                response.Error = "No profile";
                return response;
            }

            lock (Lock)
            {
                var on = On(pmc);
                if (request.On)
                {
                    on.Add(request.Area);
                }
                else
                {
                    on.Remove(request.Area);
                }

                var file = FileOf(pmc);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(on));
            }

            response.On = request.On;
            response.Ok = true;
            ProLog.Info("Wishlist of station " + request.Area + " is now " + (request.On ? "on" : "off") + ".");
        }
        catch (Exception e)
        {
            ProLog.Error("wish station", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
