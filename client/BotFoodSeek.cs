using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using EFT.Interactive;
using EFT.InventoryLogic;
using UnityEngine;
using UnityEngine.AI;

namespace Professional;

/// <summary>
/// Bots look for food (author 2026-12-13: "the looting of the bot, can we build our search for food into it"): a scav or PMC that is hungry or thirsty and carries nothing for it walks to the nearest
/// loose food or drink that helps (up to 80 m, the walk goal of BotDriftGoalPatch / BotDriftWayPatch, so only while it patrols or loots), picks it up into its gear with a move of the game, and
/// BotNeeds lets it eat or drink it as usual. The goal is given up after two minutes, or when the item is gone (taken by someone else).
/// </summary>
internal static class BotFoodSeek
{
    private const float Reach = 80f;

    internal static readonly Dictionary<IntPtr, (BotOwner Bot, Vector3 Point, float Until)> Goals = new Dictionary<IntPtr, (BotOwner, Vector3, float)>();
    private static readonly Dictionary<IntPtr, LootItem> Targets = new Dictionary<IntPtr, LootItem>();
    private static readonly HashSet<IntPtr> Taken = new HashSet<IntPtr>(); // items one bot goes for: not two for the same
    private static readonly Dictionary<IntPtr, Item> Wanted = new Dictionary<IntPtr, Item>(); // the item itself: loose, or in a body

    /// <summary>
    /// The nearest wanted item within reach: lying loose, or in the gear of a body (author 2026-12-13: "bots also look for food, drink and meds on bot bodies"). A body is looked into only when
    /// it is in reach.
    /// </summary>
    private static (LootItem Loot, Item Item, float Square) Find(GameWorld world, Vector3 here, Func<Item, bool> wants)
    {
        LootItem best = null;
        Item bestItem = null;
        var bestSquare = Reach * Reach;
        for (var i = 0; i < world.LootItems.Count; i++)
        {
            if (!(world.LootItems.GetByIndex(i) is LootItem loot) || loot == null || !loot.gameObject.activeInHierarchy || loot.Item == null)
            {
                continue;
            }

            var square = (loot.transform.position - here).sqrMagnitude;
            if (square >= bestSquare)
            {
                continue;
            }

            Item found = null;
            if (loot is Corpse)
            {
                foreach (var inner in loot.Item.GetAllItems())
                {
                    if (inner != null && !Taken.Contains(inner.Pointer) && wants(inner))
                    {
                        found = inner;
                        break;
                    }
                }
            }
            else if (!Taken.Contains(loot.Item.Pointer) && wants(loot.Item))
            {
                found = loot.Item;
            }

            if (found != null)
            {
                bestSquare = square;
                best = loot;
                bestItem = found;
            }
        }

        return (best, bestItem, bestSquare);
    }

    private static void Go(BotOwner owner, Player player, LootItem loot, Item item)
    {
        var point = loot.transform.position;
        if (NavMesh.SamplePosition(point, out var hit, 3f, NavMesh.AllAreas))
        {
            point = hit.position;
        }

        Goals[player.Pointer] = (owner, point, Time.unscaledTime + 120f);
        Targets[player.Pointer] = loot;
        Wanted[player.Pointer] = item;
        Taken.Add(item.Pointer);
    }

    private static string Where(LootItem loot) => loot is Corpse ? " on a body" : "";
    private static int _told;

    internal static void Seek(BotOwner owner, bool hungry, bool thirsty)
    {
        try
        {
            var player = owner?.GetPlayer;
            var world = Singleton<GameWorld>.Instance;
            if (player == null || world?.LootItems == null || Goals.ContainsKey(player.Pointer))
            {
                return;
            }

            var here = player.Transform.position;
            var (best, item, bestSquare) = Find(world, here, x => x.TryCast<FoodDrink>() is FoodDrink food && food.FoodDrinkComponent != null && food.FoodDrinkComponent.HpPercent > 0f && Helps(food, hungry, thirsty));
            if (best == null)
            {
                return;
            }

            Go(owner, player, best, item);
            if (_told++ < 20)
            {
                Plugin.Log("TEST bot food seek: " + owner.Profile.Info.Nickname + " (" + owner.Profile.Info.Settings.Role + ", " + (hungry ? "hungry" : "") + (hungry && thirsty ? " and " : "") + (thirsty ? "thirsty" : "") + ") goes for " + item.ShortName.Localized() + Where(best) + " " + Math.Round(Mathf.Sqrt(bestSquare)) + " m away - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot food seek: " + e.Message);
        }
    }

    private static readonly Dictionary<int, float> MedLooked = new Dictionary<int, float>();
    private static readonly EBodyPart[] Parts = { EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg };
    private const EDamageEffectType LostHp = (EDamageEffectType)(-1);

    /// <summary>
    /// A wounded bot looks for the healing item it needs (author 2026-12-13): heavy or light bleeding, a fracture, pain, a blacked-out limb or a body part that lost hit points (author 2026-12-13: "the bots should try to heal fully first"). When it carries
    /// nothing that treats one of its wounds and is out of a fight, it walks to the nearest loose item that treats the worst one (up to 80 m), picks it up and the game's own medicine of the bot uses it.
    /// Looked at every 15 s per bot.
    /// </summary>
    internal static void SeekMeds(BotOwner owner)
    {
        try
        {
            var player = owner?.GetPlayer;
            var health = player?.ActiveHealthController;
            var world = Singleton<GameWorld>.Instance;
            if (health == null || world?.LootItems == null || Goals.ContainsKey(player.Pointer) || owner.Memory?.GoalEnemy != null || owner.Memory?.IsUnderFire == true
                || (MedLooked.TryGetValue(owner.Id, out var at) && Time.unscaledTime - at < 15f))
            {
                return;
            }

            MedLooked[owner.Id] = Time.unscaledTime;
            var needs = new List<(string Name, EDamageEffectType Type)>();
            if (Parts.Any(p => health.FindActiveEffect<IHeavyBleeding>(p) != null)) needs.Add(("heavy bleeding", EDamageEffectType.HeavyBleeding));
            if (Parts.Any(p => health.FindActiveEffect<ILightBleeding>(p) != null)) needs.Add(("light bleeding", EDamageEffectType.LightBleeding));
            if (Parts.Any(p => health.FindActiveEffect<IFracture>(p) != null)) needs.Add(("fracture", EDamageEffectType.Fracture));
            if (Parts.Any(p => health.IsBodyPartDestroyed(p) && p != EBodyPart.Head && p != EBodyPart.Chest)) needs.Add(("blacked-out limb", EDamageEffectType.DestroyedPart));
            if (Parts.Any(p => { var hp = health.GetBodyPartHealth(p); return hp.Maximum > 0f && hp.Current > 0f && hp.Current < hp.Maximum * 0.95f; })) needs.Add(("lost hit points", LostHp));
            if (health.FindActiveEffect<IPain>(EBodyPart.Common) != null) needs.Add(("pain", EDamageEffectType.Pain));
            if (needs.Count == 0)
            {
                return;
            }

            // something carried treats a wound: the game's own medicine of the bot does it
            var carried = player.Profile.Inventory.Equipment.GetAllItems().OfType<Meds>().Where(Usable).ToList();
            if (needs.Any(n => carried.Any(m => Treats(m, n.Type))))
            {
                return;
            }

            var here = player.Transform.position;
            foreach (var need in needs) // the worst wound first
            {
                var (best, item, bestSquare) = Find(world, here, x => x.TryCast<Meds>() is Meds med && Usable(med) && Treats(med, need.Type));
                if (best == null)
                {
                    continue;
                }

                Go(owner, player, best, item);
                if (_told++ < 40)
                {
                    Plugin.Log("TEST bot med seek: " + owner.Profile.Info.Nickname + " (" + owner.Profile.Info.Settings.Role + ", " + string.Join(", ", needs.Select(n => n.Name)) + ", carries nothing for it) goes for "
                        + item.ShortName.Localized() + Where(best) + " against " + need.Name + ", " + Math.Round(Mathf.Sqrt(bestSquare)) + " m away - ok.");
                }

                return;
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot med seek: " + e.Message);
        }
    }

    private static bool Usable(Meds med) => med?.HealthEffectsComponent != null && (med.MedKitComponent == null || med.MedKitComponent.HpResource > 0f);

    private static bool Treats(Meds med, EDamageEffectType type)
    {
        if (type == LostHp)
        {
            return med is MedKit && med.MedKitComponent != null && med.MedKitComponent.HpResource > 0f;
        }

        return med.HealthEffectsComponent.AffectsAny(type);
    }

    internal static void ClearMeds() => MedLooked.Clear();

    private static bool Helps(FoodDrink food, bool hungry, bool thirsty)
    {
        var effects = food.HealthEffectsComponent?.HealthEffects;
        if (effects == null)
        {
            return false;
        }

        return (hungry && effects.TryGetValue(EHealthFactorType.Energy, out var e) && e.Value > 0f) || (thirsty && effects.TryGetValue(EHealthFactorType.Hydration, out var h) && h.Value > 0f);
    }

    /// <summary>Every 5 s with BotNeeds: there - it picks the item up; gone, dead or too long - the goal is given up.</summary>
    internal static void Tick()
    {
        if (Goals.Count == 0)
        {
            return;
        }

        foreach (var key in Goals.Keys.ToList())
        {
            var (bot, point, until) = Goals[key];
            Targets.TryGetValue(key, out var loot);
            Wanted.TryGetValue(key, out var item);
            var body = bot?.GetPlayer;
            // gone: the loose item was taken, or the item is no longer in the body
            var gone = loot == null || item == null || loot.Item == null || !loot.gameObject.activeInHierarchy || !StillThere(loot, item);
            // the time is up but it stands close (the log: 5 m short of an Esmarch after two minutes, the walk ends a few metres before the item): it reaches for it
            if (!gone && body != null && body.HealthController.IsAlive && Time.unscaledTime > until && Vector3.Distance(body.Transform.position, loot.transform.position) < 6f)
            {
                Drop(key, item);
                _ = PickUp(bot, item, loot is Corpse);
                continue;
            }

            if (body == null || !body.HealthController.IsAlive || gone || Time.unscaledTime > until)
            {
                if (!gone && body != null && _told++ < 40)
                {
                    Plugin.Log("TEST bot " + (item.TryCast<Meds>() != null ? "med" : "food") + " seek: " + bot.Profile.Info.Nickname + (body.HealthController.IsAlive ? " gave up on " : " died on its way to ") + item.ShortName.Localized() + Where(loot) + " (" + Math.Round(Vector3.Distance(body.Transform.position, point)) + " m short) - ok.");
                }

                if (gone && body != null && item != null && _told++ < 40)
                {
                    Plugin.Log("TEST bot " + (item.TryCast<Meds>() != null ? "med" : "food") + " seek: " + bot.Profile.Info.Nickname + " lost its goal " + item.ShortName.Localized() + Where(loot) + " (taken by someone else) - ok.");
                }

                Drop(key, item);
                continue;
            }

            // there: near the loot or the point of the walk (a body's object can lie apart from where it fell)
            var here = body.Transform.position;
            if (Vector3.Distance(here, loot.transform.position) < 2.5f || Vector3.Distance(here, point) < 2.5f)
            {
                Drop(key, item);
                _ = PickUp(bot, item, loot is Corpse);
            }
        }
    }

    /// <summary>
    /// The item is still where the bot goes: the loose item itself, or found again in the gear of the body by its native pointer (the log: the root item and its id compared did not hold for a body,
    /// every goal on a body was lost at once).
    /// </summary>
    private static bool StillThere(LootItem loot, Item item)
    {
        if (!(loot is Corpse))
        {
            return loot.Item.Pointer == item.Pointer;
        }

        foreach (var inner in loot.Item.GetAllItems())
        {
            if (inner != null && inner.Pointer == item.Pointer)
            {
                return true;
            }
        }

        return false;
    }

    private static void Drop(IntPtr key, Item item)
    {
        Goals.Remove(key);
        Targets.Remove(key);
        Wanted.Remove(key);
        if (item != null)
        {
            Taken.Remove(item.Pointer);
        }
    }

    private static async Task PickUp(BotOwner bot, Item item, bool fromBody)
    {
        try
        {
            var player = bot.GetPlayer;
            var controller = player.InventoryController;
            var name = item.ShortName.Localized() + (fromBody ? " from a body" : "");
            var equipment = player.Profile.Inventory.Equipment;
            foreach (var which in new[] { EquipmentSlot.Pockets, EquipmentSlot.TacticalVest, EquipmentSlot.Backpack })
            {
                if (!(equipment.GetSlot(which)?.ContainedItem is CompoundItem box) || box.Grids == null)
                {
                    continue;
                }

                foreach (var grid in box.Grids)
                {
                    var to = grid.FindLocationForItem(item);
                    if (to == null)
                    {
                        continue;
                    }

                    var trial = ItemManipulator.Move(item, to, controller, true);
                    if (trial.Failed)
                    {
                        continue;
                    }

                    var run = Il2.Await(controller.TryRunNetworkTransaction(trial));
                    if (await Task.WhenAny(run, Task.Delay(5000)) == run && !run.Result.Failed)
                    {
                        if (item is Meds)
                        {
                            try
                            {
                                bot.Medecine?.RefreshCurMeds(); // the game's own medicine of the bot sees the new item
                            }
                            catch (Exception e)
                            {
                                Plugin.Trace("Bot meds refresh: " + e.Message);
                            }

                            Plugin.Log("TEST bot med seek: " + bot.Profile.Info.Nickname + " picked up " + name + " (into its " + which + "), its own medicine uses it now - ok.");
                        }
                        else
                        {
                            Plugin.Log("TEST bot food seek: " + bot.Profile.Info.Nickname + " picked up " + name + " (into its " + which + "), it eats or drinks it now - ok.");
                        }

                        return;
                    }
                }
            }

            Plugin.Log("TEST bot food seek: " + bot.Profile.Info.Nickname + " could not take " + name + " (no room, or the game refused the move).");
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot food pick up: " + e.Message);
        }
    }

    internal static void Clear()
    {
        Goals.Clear();
        Targets.Clear();
        Taken.Clear();
        Wanted.Clear();
        _told = 0;
    }
}
