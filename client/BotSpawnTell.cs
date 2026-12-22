using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;

namespace Professional;

/// <summary>With the debug menu on, every bot that comes is told: Scav, PMC (BEAR / USEC) or its role (author 2026-12-05).</summary>
internal static class BotSpawnTell
{
    private static BotSpawner _spawner;

    /// <summary>The holder of the ready profiles of the raid.</summary>
    internal static BotProfileClient Client;

    // how many ready profiles lie in stock: of this role and in all
    private static (int Role, int All)? Stock(WildSpawnType role)
    {
        // SPT 5.0: the field is an interop property (Traverse found nothing)
        var stock = Client?._simpleProfiles;
        if (stock == null)
        {
            return null;
        }

        var mine = 0;
        foreach (var p in stock)
        {
            if (p?.Info?.Settings != null && p.Info.Settings.Role == role)
            {
                mine++;
            }
        }

        return (mine, stock.Count);
    }

    internal static void Tick()
    {
        var spawner = (Singleton<IBotGame>.Instance)?.BotsController?.BotSpawner;
        if (Il2.Same(spawner, _spawner))
        {
            return;
        }

        if (_spawner != null)
        {
            _spawner.OnBotCreated -= Told;
        }

        _spawner = spawner;
        if (spawner != null)
        {
            spawner.OnBotCreated += Told;
        }
    }

    private static void Told(BotOwner bot)
    {
        try
        {
            var info = bot?.Profile?.Info;
            if (!Plugin.DebugMenuEnabled || info == null)
            {
                return;
            }

            var role = info.Settings?.Role;
            var what = info.Side == EPlayerSide.Bear ? "PMC BEAR"
                : info.Side == EPlayerSide.Usec ? "PMC USEC"
                : role == WildSpawnType.assault || role == WildSpawnType.marksman || role == WildSpawnType.cursedAssault ? "Scav"
                : role.ToString();
            var stock = role.HasValue ? Stock(role.Value) : null;
            var left = stock.HasValue ? " (stock: " + stock.Value.Role + ", all " + stock.Value.All + ")" : "";
            NotificationGate.Message("Bot spawned: " + what + left);
            Plugin.Log("TEST bot spawned: " + what + " (" + role + ")" + left + ".");
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot spawn message: " + e.Message);
        }
    }
}
