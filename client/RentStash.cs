using System;
using System.Globalization;
using System.Threading.Tasks;
using EFT;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;

namespace Professional;

/// <summary>
/// Renting the stash of a trader: the server notes the days (<c>rentstash/rent</c>), the roubles are taken from what the player carries. The
/// price depends on the trader's loyalty level (<see cref="Plugin.StashRentPrice"/>). The stash itself is shown in the inventory screen
/// (<see cref="RentStashScreen"/>), with the button to rent, extend or rent again; the old window of the trader menu is in notes/fallback.
/// </summary>
internal static class RentStash
{
    private const string Route = "/pro/rentstash/";

    internal static string Money(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static async Task<JObject> Post(string trader, string route)
    {
        var body = new JObject { ["TraderId"] = trader };
        var reply = JObject.Parse(await RequestHandler.PostJsonAsync(Route + route, body.ToString(Formatting.None)));
        if (!((bool?)reply["Ok"] ?? false))
        {
            throw new Exception((string)reply["Error"] ?? "no reply");
        }

        return reply;
    }

    /// <summary>Rents the stash of the trader for 7 days (or 7 days more, or again after it ran out) and takes the price from the roubles carried.</summary>
    internal static async Task<bool> RentAt(string trader, long price)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null || FastTravel.CarriedRoubles(player) < price)
            {
                NotificationGate.Warn("Not enough roubles carried.");
                return false;
            }

            await Post(trader, "rent");
            if (!await FastTravel.Pay(player, price))
            {
                Plugin.LogError("Stash rented but the roubles could not be taken (" + price + ").");
            }

            NotificationGate.Message("Stash rented for 7 days.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Renting the stash failed: " + e.Message);
            NotificationGate.Warn("Could not rent the stash: " + e.Message);
            return false;
        }
    }
}
