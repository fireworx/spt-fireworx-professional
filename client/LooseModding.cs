using System;
using System.Reflection;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// The actions of an item lying in the world (author 2026-12-12): "Search" shows what is in a backpack or rig (the loot window, grids only), "Modding" its inspect window with the plates and
/// parts. The game's actions of a loose item are looked at when they are made: the one for modding (its name has "mod" or "inspect" in it) notes the item before the game's own action runs; when
/// the game then asks for the inventory screen with that item, the PRO window opens with its inspect window.
/// </summary>
internal sealed class LooseModdingPatch : ModulePatch
{
    internal static Item Requested;
    internal static float RequestedAt;
    private static string _told;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(InteractionContextHelper), nameof(InteractionContextHelper.GetAvailableInteractionState));

    [PatchPostfix]
    private static void Postfix(Item rootItem, object __result)
    {
        try
        {
            if (rootItem == null || __result == null)
            {
                return;
            }

            var actions = Member(__result, "Actions") as Il2CppSystem.Collections.Generic.List<EFT.UI.InteractionAction>;
            if (actions == null)
            {
                return;
            }

            var names = new System.Collections.Generic.List<string>();
            for (var i = 0; i < actions.Count; i++)
            {
                var action = actions[i];
                if (action == null)
                {
                    continue;
                }

                names.Add(action.Name);
                var name = action.Name ?? "";
                if (name.IndexOf("mod", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("inspect", StringComparison.OrdinalIgnoreCase) < 0)
                {
                    continue;
                }

                var original = action.Action;
                var item = rootItem;
                Action wrapped = () =>
                {
                    Requested = item;
                    RequestedAt = UnityEngine.Time.unscaledTime;
                    original?.Invoke();
                };
                action.Action = Il2CppInterop.Runtime.DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(wrapped);
            }

            VStash.WorldActions(rootItem, actions); // USE under Take for food, drinks and meds, Take of a stack onto the carried stacks first (author 2026-12-13)
            var line = rootItem.ShortName.Localized() + ": " + string.Join(", ", names);
            if (line != _told)
            {
                _told = line;
                Plugin.Log("TEST loose item actions: " + line + ".");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Loose item actions: " + e.Message);
        }
    }

    /// <summary>True (once) when the item was asked for by the modding action a moment ago.</summary>
    internal static bool TakeRequest(Item item)
    {
        if (Requested == null || item == null || !Il2.Same(Requested, item) || UnityEngine.Time.unscaledTime - RequestedAt > 3f)
        {
            return false;
        }

        Requested = null;
        return true;
    }

    private static object Member(object target, string name)
    {
        for (var t = target.GetType(); t != null; t = t.BaseType)
        {
            var property = t.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (property != null)
            {
                return property.GetValue(target);
            }

            var field = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (field != null)
            {
                return field.GetValue(target);
            }
        }

        return null;
    }
}
