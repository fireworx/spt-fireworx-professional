using System;
using EFT.InventoryLogic;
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
                // the game only says "Locked": say that there is no key for it, and note what it is (author 2026-12-05: safes)
                if (target.DoorState == EDoorState.Locked && (!Reminded.TryGetValue(target.GetInstanceID(), out var when) || UnityEngine.Time.unscaledTime - when > 20f))
                {
                    Reminded[target.GetInstanceID()] = UnityEngine.Time.unscaledTime;
                    NotificationGate.Message("Locked: no key is set for this one.");
                    Plugin.Log("TEST locked without key: " + target.GetType().Name + " " + target.name + " (id " + target.Id + ", can be breached " + (target is Door door && door.CanBeBreached) + ").");
                }

                return;
            }

            var locked = target.DoorState == EDoorState.Locked;

            DynamicMapsCompat.DoorKnown(key, target.transform.position); // this door shows on the map from now on
            if (!Told.Add(key))
            {
                // a known door says which key it needs whenever it is looked at again (author 2026-12-05); not over and over while one stands there
                if (locked && (!Reminded.TryGetValue(target.GetInstanceID(), out var at) || UnityEngine.Time.unscaledTime - at > 20f))
                {
                    Reminded[target.GetInstanceID()] = UnityEngine.Time.unscaledTime;
                    NotificationGate.Message("Locked, needs: " + KeyName(key));
                }

                return;
            }

            Reminded[target.GetInstanceID()] = UnityEngine.Time.unscaledTime;

            _ = Tell(key, locked);
        }
        catch (Exception)
        {
            // only the discovery is lost
        }
    }

    private static readonly Dictionary<int, float> Reminded = new Dictionary<int, float>();
    private static readonly Dictionary<string, string> Names = new Dictionary<string, string>();

    internal static string KeyName(string key)
    {
        if (Names.TryGetValue(key, out var known))
        {
            return known;
        }

        try
        {
            var item = Comfort.Common.Singleton<ItemFactory>.Instance.CreateItem(MongoID.Generate(), key, null);
            var full = item.Name.Localized();
            var shortName = item.ShortName.Localized();
            return Names[key] = string.IsNullOrEmpty(full) || full == shortName ? shortName : full + " (" + shortName + ")";
        }
        catch (Exception)
        {
            return key; // the id alone
        }
    }

    private static async System.Threading.Tasks.Task Tell(string key, bool locked)
    {
        try
        {
            var reply = Newtonsoft.Json.Linq.JObject.Parse(await RequestHandler.PostJsonAsync("/pro/keys/discover", "{\"KeyId\":\"" + key + "\"}"));
            var already = (bool?)reply["AlreadyKnown"] ?? false; // known from an earlier session: no message again (author 2026-11-28)
            var name = KeyName(key);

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

/// <summary>The key that is used on a door or container, with the uses it has left when keys wear (author 2026-12-05, always on).</summary>
internal class KeyUsedPatch : ModulePatch
{
    private static string _last;
    private static float _lastAt;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(WorldInteractiveObject), nameof(WorldInteractiveObject.UnlockOperation));
    }

    [PatchPostfix]
    private static void Postfix(KeyComponent key, Player player, Diz.LanguageExtensions.Option<UnlockResult> __result)
    {
        try
        {
            if (key == null || player == null || !player.IsYourPlayer || __result.Failed)
            {
                return;
            }

            var most = key.Template.MaximumNumberOfUsage;
            var left = most - key.NumberOfUsages;
            var text = "Key used: " + KeyDiscoveryPatch.KeyName(key.Template.KeyId) + (most <= 0 ? "" : left <= 0 ? " - used up, it is gone" : " - " + left + " of " + most + " use(s) left");
            if (text == _last && UnityEngine.Time.unscaledTime - _lastAt < 3f)
            {
                return;
            }

            _last = text;
            _lastAt = UnityEngine.Time.unscaledTime;
            NotificationGate.Message(text);
            Plugin.Log("TEST key used: " + text);
        }
        catch (Exception e)
        {
            Plugin.Trace("Key used: " + e.Message);
        }
    }
}

/// <summary>Everything that can be locked goes through this one (trunks, safes and whatever else is neither door nor container): the same notices there (author 2026-12-05: a safe on Ground Zero).</summary>
internal class KeyDiscoveryAnyLookPatch : ModulePatch
{
    private static readonly HashSet<int> Noted = new HashSet<int>();

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(InteractionContextHelper), "GetAvailableActions", new[] { typeof(GamePlayerOwner), typeof(WorldInteractiveObject) });
    }

    [PatchPostfix]
    private static void Postfix(WorldInteractiveObject worldInteractiveObject)
    {
        if (worldInteractiveObject == null || worldInteractiveObject.DoorState != EDoorState.Locked)
        {
            return;
        }

        if (Noted.Add(worldInteractiveObject.GetInstanceID()))
        {
            Plugin.Log("TEST locked thing looked at: " + worldInteractiveObject.GetType().Name + " " + worldInteractiveObject.name + " (id " + worldInteractiveObject.Id + ", key " + (string.IsNullOrEmpty(worldInteractiveObject.KeyId) ? "none" : worldInteractiveObject.KeyId) + ").");
        }

        KeyDiscoveryPatch.Handle(worldInteractiveObject);
    }
}
