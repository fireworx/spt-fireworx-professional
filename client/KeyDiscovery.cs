using System;
using System.Collections.Generic;
using EFT;
using EFT.Interactive;
using EFT.UI;
using HarmonyLib;
using SPT.Common.Http;
using SPT.Reflection.Patching;
using System.Reflection;

namespace Professional;

/// <summary>
/// A key is only known when a locked door that needs it was touched (author 2026-11-24: a door that was not touched is not known, so its key cannot be wished for yet).
/// A try to open a locked door tells the server the key of the door (<c>WorldInteractiveObject.KeyId</c>); the key list and the wishlist show only known keys
/// (and keys the player owns).
/// </summary>
internal class KeyDiscoveryPatch : ModulePatch
{
    private static readonly HashSet<string> Told = new HashSet<string>();

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Door), "Interact", new[] { typeof(InteractionResult) });
    }

    [PatchPostfix]
    private static void Postfix(Door __instance) => Handle(__instance);

    /// <summary>A locked door or container (safe) that was touched: the key it needs is known from now on.</summary>
    internal static void Handle(WorldInteractiveObject target)
    {
        try
        {
            var key = target.KeyId;
            // a door that needs a key counts in every state (author 2026-11-25: an unknown door that stands open is known too when looked at)
            if (string.IsNullOrEmpty(key))
            {
                return;
            }

            var locked = target.DoorState == EDoorState.Locked;

            DynamicMapsCompat.DoorKnown(key, target.transform.position); // this door shows on the map from now on
            if (!Told.Add(key))
            {
                return;
            }

            _ = Tell(key, locked);
        }
        catch (Exception)
        {
            // only the discovery is lost
        }
    }

    private static async System.Threading.Tasks.Task Tell(string key, bool locked)
    {
        try
        {
            var reply = Newtonsoft.Json.Linq.JObject.Parse(await RequestHandler.PostJsonAsync("/pro/keys/discover", "{\"KeyId\":\"" + key + "\"}"));
            var already = (bool?)reply["AlreadyKnown"] ?? false; // known from an earlier session: no message again (author 2026-11-28)
            string name = key;
            try
            {
                var item = Comfort.Common.Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), key, null);
                var full = item.Name.Localized();
                var shortName = item.ShortName.Localized();
                name = string.IsNullOrEmpty(full) || full == shortName ? shortName : full + " (" + shortName + ")";
            }
            catch (Exception)
            {
                // the id alone
            }

            Plugin.Log("TEST key discovery: a " + (locked ? "locked" : "open") + " door or container needs " + name + " (" + key + ") - ok.");
            if (!already)
            {
                NotificationGate.Message((locked ? "This needs a key: " : "This door takes a key: ") + name + ". It is on your key list now.");
            }
        }
        catch (Exception e)
        {
            Told.Remove(key);
            Plugin.LogError("Key discovery failed: " + e.Message);
        }
    }
}

/// <summary>The same for locked containers (safes, cash registers, lockers).</summary>
internal class KeyDiscoveryContainerPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(LootableContainer), "Interact", new[] { typeof(InteractionResult) });
    }

    [PatchPostfix]
    private static void Postfix(LootableContainer __instance) => KeyDiscoveryPatch.Handle(__instance);
}

/// <summary>
/// Pointing at a locked door is enough (author 2026-11-24: the door offers "Breach" and the interaction of the key never ran): the game asks
/// <c>InteractionContextHelper.GetAvailableActions</c> for what it shows when the player looks at a door, so that is the trigger, not the touch.
/// </summary>
internal class KeyDiscoveryDoorLookPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(InteractionContextHelper), "GetAvailableActions", new[] { typeof(GamePlayerOwner), typeof(Door) });
    }

    [PatchPostfix]
    private static void Postfix(Door door) => KeyDiscoveryPatch.Handle(door);
}

/// <summary>The same for a locked container (safe, cash register, locker) the player looks at.</summary>
internal class KeyDiscoveryContainerLookPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(InteractionContextHelper), "GetAvailableActions", new[] { typeof(GamePlayerOwner), typeof(LootableContainer) });
    }

    [PatchPostfix]
    private static void Postfix(LootableContainer container) => KeyDiscoveryPatch.Handle(container);
}
