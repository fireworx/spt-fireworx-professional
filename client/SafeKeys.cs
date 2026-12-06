using System;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// A safe that is locked and has no key in the game cannot be opened at all (as on Ground Zero). Every such safe, on every map, takes the Store safe key (author 2026-12-05). Set at the start of each raid on the objects of the
/// map; the game's own unlock, the door notices and the wishlist work with it as with any key.
/// </summary>
internal static class SafeKeys
{
    private const string StoreSafeKey = "5a0f075686f7745bcc42ee12";
    private static GameWorld _done;
    private static float _next;

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 3f;
        try
        {
            var world = Singleton<GameWorld>.Instance;
            if (world == null || ReferenceEquals(world, _done) || world.MainPlayer == null || !Plugin.IsInRaid())
            {
                return;
            }

            _done = world;
            var containers = UnityEngine.Object.FindObjectsOfType<LootableContainer>();
            foreach (var safe in UnityEngine.Object.FindObjectsOfType<Trunk>().Where(t => t.name.StartsWith("safe", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(t.KeyId) && t.DoorState == EDoorState.Locked))
            {
                safe.KeyId = StoreSafeKey;
                var inside = containers.Where(c => Vector3.Distance(c.transform.position, safe.transform.position) <= 1.2f).Select(c => c.name + " (" + (c.ItemOwner?.RootItem?.GetAllItems().Count() - 1 ?? 0) + " item(s))").ToList();
                Plugin.Log("TEST safe key: " + safe.name + " (id " + safe.Id + ", " + safe.DoorState + ") takes the Store safe key; containers at it: " + (inside.Count > 0 ? string.Join(", ", inside) : "none") + ".");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Safe keys: " + e);
        }
    }
}
