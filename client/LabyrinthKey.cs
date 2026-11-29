using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// Three keys of the Labyrinth have no source in the game's data (no loot, bot, trader or quest names them), so their doors could never be opened: Labyrinth key, Observation room key, Torture room key.
/// On every visit one of each is made and given to the boss of the Labyrinth (Tagilla, else Killa), into backpack, vest or pockets, always (author 2026-11-29).
/// </summary>
internal static class LabyrinthKey
{
    private static readonly string[] Keys = { "679bac1d61f588ae2b062a26", "679baace4e9ca6b3d80586b2", "679baae891966fe40408f14c" };
    private static readonly HashSet<string> Given = new HashSet<string>();
    private static GameWorld _world;
    private static float _next;
    private static bool _busy;

    internal static void Tick()
    {
        if (_busy || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 3f;
        var world = Singleton<GameWorld>.Instance;
        if (world == null || !string.Equals(world.LocationId, "labyrinth", StringComparison.OrdinalIgnoreCase) || !Plugin.IsInRaid())
        {
            return;
        }

        if (!ReferenceEquals(world, _world))
        {
            _world = world;
            Given.Clear(); // a new visit
        }

        if (Given.Count >= Keys.Length)
        {
            return;
        }

        var bots = world.AllAlivePlayersList?.Where(p => p != null && p.IsAI).ToList() ?? new List<Player>();
        var bosses = bots.Where(p => Role(p) == "bossTagillaAgro").Concat(bots.Where(p => Role(p) == "bossKillaAgro")).ToList();
        if (bosses.Count > 0)
        {
            Give(bosses);
        }
    }

    private static string Role(Player player) => player.Profile?.Info?.Settings?.Role.ToString();

    private static async void Give(List<Player> bosses)
    {
        _busy = true;
        try
        {
            foreach (var key in Keys.Where(k => !Given.Contains(k)).ToList())
            {
                if (bosses.Any(b => b.Profile.Inventory.GetPlayerItems(EPlayerItems.Equipment).Any(x => x.TemplateId == key)))
                {
                    Given.Add(key);
                    continue;
                }

                // the first boss with room takes it
                foreach (var boss in bosses)
                {
                    var item = Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), key, null);
                    item.SpawnedInSession = true;
                    if (!await LocalTrade.Give(boss, item, false))
                    {
                        continue;
                    }

                    Given.Add(key);
                    Plugin.Log("TEST labyrinth key: " + item.ShortName.Localized() + " given to " + Role(boss) + " (in " + (item.CurrentAddress?.Container?.ParentItem?.ShortName?.Localized() ?? "?") + ") - ok.");
                    break;
                }

                if (!Given.Contains(key))
                {
                    _next = Time.unscaledTime + 30f;
                    Plugin.LogError("Labyrinth key: no boss has room for " + key + ", tried again later.");
                }
            }
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 30f;
            Plugin.LogError("Labyrinth key: " + e);
        }
        finally
        {
            _busy = false;
        }
    }
}
