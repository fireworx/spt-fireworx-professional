using System;
using EFT;

namespace Professional;

/// <summary>The loyalty level the player has with a trader (read by name, so another game version does not break the build).</summary>
internal static class TraderLevel
{
    public static int Of(Player player, string traderId)
    {
        try
        {
            if (player?.Profile?.TradersInfo == null || !player.Profile.TradersInfo.TryGetValue(traderId, out var info) || info == null)
            {
                return 0;
            }

            var type = info.GetType();
            var value = type.GetProperty("LoyaltyLevel")?.GetValue(info) ?? type.GetField("LoyaltyLevel")?.GetValue(info);
            var level = value == null ? 0 : Convert.ToInt32(value);
            return level;
        }
        catch (Exception e)
        {
            Plugin.LogError("Trader level: " + e.Message);
            return 0;
        }
    }
}
