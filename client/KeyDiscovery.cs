using System;
using EFT.InventoryLogic;
using System.Collections.Generic;
using EFT;
using EFT.Interactive;
using EFT.UI;
using HarmonyLib;
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Patching;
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
            // a locked container or safe without a key that the raid start did not catch (author 2026-12-12: the wooden crates on Customs) takes its key now (SafeKeys)
            if (string.IsNullOrEmpty(key) && target.DoorState == EDoorState.Locked && (target is LootableContainer || target is Trunk))
            {
                key = target.KeyId = SafeKeys.KeyFor(target);
            }

            if (string.IsNullOrEmpty(key) && SafeKeys.MakeKickable(target))
            {
                Look(target, "Locked, no key: kick it in (Breach), it may take more than one kick.");
                return;
            }

            // a door that needs a key counts in every state (author 2026-11-25: an unknown door that stands open is known too when looked at)
            if (string.IsNullOrEmpty(key))
            {
                // the game only says "Locked": say that there is no key for it, and note what it is (author 2026-12-05: safes)
                if (target.DoorState == EDoorState.Locked)
                {
                    Look(target, "Locked: no key is set for this one.");
                }

                if (target.DoorState == EDoorState.Locked && (!Reminded.TryGetValue(target.GetInstanceID(), out var when) || UnityEngine.Time.unscaledTime - when > 20f))
                {
                    Reminded[target.GetInstanceID()] = UnityEngine.Time.unscaledTime;
                    Plugin.Log("TEST locked without key: " + target.GetType().Name + " " + target.name + " (id " + target.Id + ", can be breached " + (target is Door door && door.CanBeBreached) + ").");
                }

                return;
            }

            var locked = target.DoorState == EDoorState.Locked;

            DynamicMapsCompat.DoorKnown(key, target.transform.position); // this door shows on the map from now on
            if (!Told.Add(key))
            {
                // a known door says which key it needs whenever it is looked at again (author 2026-12-05); not over and over while one stands there
                if (locked)
                {
                    Look(target, "Locked, needs: " + KeyName(key));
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

    /// <summary>A fixed notification as long as the player points at it (author 2026-12-13).</summary>
    internal static void Look(WorldInteractiveObject target, string text)
    {
        Toasts.Sticky("look", text, () => target != null && Il2.Same(GamePlayerOwner.MyPlayer?.InteractableObject, target));
    }
    private static readonly Dictionary<string, string> Names = new Dictionary<string, string>();

    /// <summary>What a key opens, in words for the notices: door, keycard door, container, ...</summary>
    internal static string Kind(WorldInteractiveObject target)
    {
        try
        {
            if (target == null)
            {
                return "lock";
            }

            if (target.TryCast<KeycardDoor>() != null)
            {
                return "keycard door";
            }

            if (target.TryCast<LootableContainer>() != null)
            {
                return "container";
            }

            if (target.TryCast<Trunk>() != null)
            {
                return "trunk";
            }

            return target.TryCast<Door>() != null ? "door" : "lock";
        }
        catch (Exception)
        {
            return "lock";
        }
    }

    /// <summary>"3 of 10 uses left", "no limit" or "used up" for a key with the given uses.</summary>
    internal static string UsesText(int used, int most)
    {
        if (most <= 0 || Plugin.KeyUsesSetting == 0)
        {
            return "no limit";
        }

        var left = most - used;
        return left <= 0 ? "used up, it is gone" : left + " of " + most + " use(s) left";
    }

    internal static string KeyName(string key)
    {
        if (Names.TryGetValue(key, out var known))
        {
            return known;
        }

        try
        {
            var item = ItemTile.FromTpl(key);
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
            var reply = await ProServer.Ask("/pro/keys/discover", "{\"KeyId\":\"" + key + "\"}");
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

    private static readonly HashSet<string> Told = new HashSet<string>();

    [PatchPostfix]
    private static void Postfix(GamePlayerOwner owner, Door door, EFT.UI.AvailableInteractionState __result)
    {
        KeyDiscoveryPatch.Handle(door);
        HideBreach(owner, door, __result);
    }

    /// <summary>Breach only where it can work (author 2026-12-13): not on a door that needs a key, not from the wrong side.</summary>
    private static void HideBreach(GamePlayerOwner owner, Door door, EFT.UI.AvailableInteractionState state)
    {
        try
        {
            var actions = state?.Actions;
            var player = owner?.Player;
            if (actions == null || player == null || door == null)
            {
                return;
            }

            for (var i = actions.Count - 1; i >= 0; i--)
            {
                var action = actions[i];
                if (action == null || (action.Name ?? "").IndexOf("breach", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var why = !string.IsNullOrEmpty(door.KeyId) ? "it needs a key" : !door.IsOnBreachSide(player.Position) ? "you stand on the wrong side" : null;
                if (why == null)
                {
                    continue;
                }

                // from the wrong side with a crowbar carried: pried open instead (author 2026-12-13)
                if (string.IsNullOrEmpty(door.KeyId) && door.DoorState == EDoorState.Locked && DoorPry.Carries(player)) // only a locked one (the log: a shut door was offered, the pry ended at once)
                {
                    var target = door;
                    var who = player;
                    action.Name = "Pry open (crowbar, 15 s)";
                    action.Disabled = false;
                    action.Action = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(new Action(() => DoorPry.Begin(target, who)));
                    if (Told.Add(door.Id + "pry"))
                    {
                        Plugin.Log("TEST door pry: " + door.name + " (id " + door.Id + ") offers Pry open instead of the breach (wrong side, crowbar carried) - ok.");
                    }

                    continue;
                }

                actions.RemoveAt(i);
                if (Il2.Same(state.SelectedAction, action))
                {
                    state.SelectedAction = actions.Count > 0 ? actions[0] : null;
                }

                if (Told.Add(door.Id + why))
                {
                    Plugin.Log("TEST breach hidden: " + door.name + " (id " + door.Id + "): " + why + " - ok.");
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Breach hidden: " + e.Message);
        }
    }
}

/// <summary>
/// The same for a locked container (safe, cash register, locker) the player looks at. 5.0: the overload for LootableContainer is built into its caller; the overload for
/// IInteractive (called directly, it picks the kind) is patched and looks whether the thing is a container.
/// </summary>
internal class KeyDiscoveryContainerLookPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(InteractionContextHelper), "GetAvailableActions", new[] { typeof(GamePlayerOwner), typeof(IInteractive) });
    }

    [PatchPostfix]
    private static void Postfix(IInteractive __1)
    {
        var container = (__1 as Il2CppInterop.Runtime.InteropTypes.Il2CppObjectBase)?.TryCast<LootableContainer>();
        if (container != null)
        {
            KeyDiscoveryPatch.Handle(container);
        }
    }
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
    private static void Postfix(KeyComponent key, Player player, WorldInteractiveObject wio, Diz.LanguageExtensions.Option<UnlockResult> __result)
    {
        try
        {
            if (key == null || player == null || !player.IsYourPlayer || __result.Failed)
            {
                return;
            }

            // which lock and which key (author 2026-12-11)
            var text = KeyDiscoveryPatch.Kind(wio) + " unlocked with " + KeyDiscoveryPatch.KeyName(key.Item.TemplateId.ToString()) + " - " + KeyDiscoveryPatch.UsesText(key.NumberOfUsages, key.Template.MaximumNumberOfUsage);
            text = char.ToUpperInvariant(text[0]) + text.Substring(1);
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
