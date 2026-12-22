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
/// map; the game's own unlock, the door notices and the wishlist work with it as with any key. Any other locked thing without a key (the big wooden crates on Customs, author 2026-12-12) takes the
/// Weapon safe key.
/// </summary>
internal static class SafeKeys
{
    private const string StoreSafeKey = "5a0f075686f7745bcc42ee12";
    private const string WeaponSafeKey = "59148f8286f7741b951ea113";
    /// <summary>The old Folding car key (no door of the game uses it): the locked car doors and trunks without a key (author 2026-12-12).</summary>
    private const string CarKey = "590de4a286f77423d9312a32";
    private static GameWorld _done;
    private static float _next;

    /// <summary>The key a locked thing without one takes: a safe the Store safe key, anything else (a crate) the Weapon safe key.</summary>
    internal static string KeyFor(WorldInteractiveObject target) => target is Trunk ? (IsSafe(target) ? StoreSafeKey : CarKey) : WeaponSafeKey;

    private static bool IsSafe(WorldInteractiveObject target) => target.name.StartsWith("safe", StringComparison.OrdinalIgnoreCase);

    /// <summary>A locked door (not a car part or a safe) without a key can be breached; true when it was changed.</summary>
    internal static bool MakeKickable(WorldInteractiveObject target)
    {
        if (target is not Door door || target is Trunk || !string.IsNullOrEmpty(door.KeyId) || door.DoorState != EDoorState.Locked || door.CanBeBreached && door.CanInteractWithBreach)
        {
            return false;
        }

        door.CanBeBreached = true;
        door.CanInteractWithBreach = true;
        Plugin.Log("TEST kick door: " + door.name + " (id " + door.Id + ") is locked without a key and can be kicked in.");
        return true;
    }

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
            if (world == null || Il2.Same(world, _done) || world.MainPlayer == null || !Plugin.IsInRaid())
            {
                return;
            }

            _done = world;
            // which size the client has for the magazines the server makes 1x2 (author 2026-12-12: a 6P2 of 1x3 in Partisan's pocket looked 3 cells long)
            try
            {
                var sizes = new[] { "564ca9df4bdc2d35148b4569", "5b1fb3e15acfc4001637f068", "59e5f5a486f7746c530b3ce2", "6699272a3c4fda6471005cc1" }
                    .Select(tpl => ItemTile.FromTpl(tpl)).Where(i => i != null).Select(i => i.ShortName.Localized() + " " + i.Template.Width + "x" + i.Template.Height + " (cells " + i.CalculateCellSize().X + "x" + i.CalculateCellSize().Y + ")");
                Plugin.Log("TEST item sizes client: " + string.Join(", ", sizes) + " (1x2 expected).");
            }
            catch (Exception e)
            {
                Plugin.Log("TEST item sizes client: " + e.Message);
            }

            var containers = SceneObjects.Containers(false).ToList();
            var crates = 0;
            // safes take the Store safe key, the locked car doors and trunks (Cruze, Gelik, Kamaz ...) the old Folding car key (author 2026-12-12)
            foreach (var safe in SceneObjects.Trunks(false).Where(t => string.IsNullOrEmpty(t.KeyId) && t.DoorState == EDoorState.Locked))
            {
                var isSafe = IsSafe(safe);
                safe.KeyId = KeyFor(safe);
                var inside = containers.Where(c => Vector3.Distance(c.transform.position, safe.transform.position) <= 1.2f).Select(c => c.name + " (" + (c.ItemOwner?.RootItem?.GetAllItems().Count() - 1 ?? 0) + " item(s))").ToList();
                Plugin.Log("TEST safe key: " + safe.name + " (id " + safe.Id + ", " + safe.DoorState + ") takes the " + (isSafe ? "Store safe key" : "Folding car key") + "; containers at it: " + (inside.Count > 0 ? string.Join(", ", inside) : "none") + ".");
            }

            // a locked container without a key of its own (a wooden crate): the Weapon safe key
            foreach (var crate in containers.Where(c => c != null && string.IsNullOrEmpty(c.KeyId) && c.DoorState == EDoorState.Locked))
            {
                crate.KeyId = WeaponSafeKey;
                crates++;
                Plugin.Log("TEST safe key: " + crate.name + " (id " + crate.Id + ", locked container) takes the Weapon safe key.");
            }

            Plugin.Log("TEST safe key: " + crates + " locked container(s) without a key take the Weapon safe key - ok.");

            // a locked door without a key (author 2026-12-12: the door of the pump station near the hideout on Customs): it can be kicked in, sometimes it takes a second or third kick
            var kickable = 0;
            foreach (var door in SceneObjects.Doors(false))
            {
                if (MakeKickable(door))
                {
                    kickable++;
                }
            }

            Plugin.Log("TEST kick door: " + kickable + " locked door(s) without a key can be kicked in now - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Safe keys: " + e);
        }
    }
}
