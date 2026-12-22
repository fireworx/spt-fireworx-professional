using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using HarmonyLib;

namespace Professional;

/// <summary>
/// Hunger and thirst of the bots (author 2026-12-03, bots are in a raid longer now): the scavs and the PMCs (not bosses, followers, cultists, event fighters) get the metabolism of a player: the game
/// switches it off for bots, here it is switched on again with the rates of the own player. What they eat or drink is left to the game's own logic of the bot (BotOwner.EatDrinkData); every 20 seconds
/// the log shows a few of these bots (needs, rates, food carried, eating now).
/// </summary>
internal static class BotNeeds
{
    private static readonly HashSet<WildSpawnType> Roles = new HashSet<WildSpawnType> { WildSpawnType.assault, WildSpawnType.marksman, WildSpawnType.assaultGroup, WildSpawnType.cursedAssault, WildSpawnType.pmcBEAR, WildSpawnType.pmcUSEC };

    private static readonly HashSet<int> Done = new HashSet<int>();
    private static readonly Dictionary<int, float> Slowed = new Dictionary<int, float>();
    private static readonly Dictionary<int, float> LastMeal = new Dictionary<int, float>();
    private static float _next, _last;
    private static int _lines, _round;

    internal static void Tick()
    {
        if (UnityEngine.Time.unscaledTime < _next)
        {
            return;
        }

        _next = UnityEngine.Time.unscaledTime + 5f;
        var passed = _last <= 0f ? 5f : UnityEngine.Time.unscaledTime - _last;
        _last = UnityEngine.Time.unscaledTime;
        try
        {
            var mine = GamePlayerOwner.MyPlayer?.ActiveHealthController;
            var list = Singleton<IBotGame>.Instance?.BotsController?.Bots;
            var owners = list == null ? null : Il2.BotOwnersOf(list);
            var bots = (owners ?? Enumerable.Empty<BotOwner>()).Where(o => o != null && o.GetPlayer != null && o.GetPlayer.HealthController.IsAlive && o.Profile?.Info?.Settings != null && Roles.Contains(o.Profile.Info.Settings.Role)).ToList();
            if (bots.Count == 0)
            {
                LastMeal.Clear();
                Slowed.Clear();
                BotFoodSeek.ClearMeds();
                BotFoodSeek.Clear();
                Done.Clear(); // a new raid numbers its bots anew
            }

            if (!Plugin.BotNeedsOn || mine == null)
            {
                return;
            }

            foreach (var owner in bots)
            {
                var health = owner.GetPlayer.ActiveHealthController;
                if (health == null || Done.Contains(owner.Id))
                {
                    continue;
                }

                Done.Add(owner.Id); // noted once per bot (the game's own metabolism of bots does not run: the log showed it for every bot)
            }

            // the drain by hand (author 2026-12-13): 5 % of the maximum per minute, fixed
            foreach (var owner in bots)
            {
                var health = owner.GetPlayer.ActiveHealthController;
                if (health != null)
                {
                    health.ChangeEnergy(-health.Energy.Maximum * Plugin.BotNeedsLossPerMinute * passed / 60f);
                    health.ChangeHydration(-health.Hydration.Maximum * Plugin.BotNeedsLossPerMinute * passed / 60f);
                }
            }

            foreach (var owner in bots)
            {
                Eat(owner);
                Slow(owner);
                BotFoodSeek.SeekMeds(owner);
            }

            BotFoodSeek.Tick();

            if (bots.Count == 0 || _lines > 80 || (int)(UnityEngine.Time.unscaledTime / 5f) % 4 != 0)
            {
                return;
            }

            // a few bots per round, in turn
            for (var i = 0; i < Math.Min(3, bots.Count); i++)
            {
                var owner = bots[(_round + i) % bots.Count];
                var health = owner.GetPlayer.ActiveHealthController;
                var data = owner.EatDrinkData;
                _lines++;
                Plugin.Log("TEST bot needs: " + owner.Profile.Info.Nickname + " (" + owner.Profile.Info.Settings.Role + ") energy " + Math.Round(health.Energy.Current, 1) + "/" + Math.Round(health.Energy.Maximum)
                    + ", hydration " + Math.Round(health.Hydration.Current, 1) + "/" + Math.Round(health.Hydration.Maximum) + ", rates " + Math.Round(health.EnergyRate, 2) + "/" + Math.Round(health.HydrationRate, 2) + " (own " + Math.Round(mine.EnergyRate, 2) + "/" + Math.Round(mine.HydrationRate, 2)
                     + "), loss " + Math.Round(Plugin.BotNeedsLossPerMinute * 100f) + " %/min, has food " + (data != null && data.HaveEat()) + ", eating now " + (data != null && data.Using) + " - ok.");
            }

            _round += 3;
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot needs: " + e.Message);
        }
    }

    internal const float Hungry = 0.30f; // eats, drinks or looks for it under 30 % (author 2026-12-13), and is not called to the player then

    /// <summary>
    /// A bot that is hungry or thirsty (under 35 %) and out of a fight eats or drinks what it carries: the game's own logic of the bot (EatDrinkData) did not start in the log, even at 0 energy with food in the bag. The meal is without hands and animation:
    /// the effects of the item are applied to its body, one portion of a stack (or the whole item) goes. At most one meal per 30 seconds.
    /// </summary>
    private static void Eat(BotOwner owner)
    {
        try
        {
            var player = owner.GetPlayer;
            var health = player?.ActiveHealthController;
            if (health == null || (owner.Memory?.GoalEnemy != null) || (LastMeal.TryGetValue(owner.Id, out var at) && UnityEngine.Time.unscaledTime - at < 30f))
            {
                return;
            }

            var hungry = health.Energy.Maximum > 0f && health.Energy.Current / health.Energy.Maximum < Hungry;
            var thirsty = health.Hydration.Maximum > 0f && health.Hydration.Current / health.Hydration.Maximum < Hungry;
            if (!hungry && !thirsty)
            {
                return;
            }

            bool Gives(FoodDrink f, EHealthFactorType type) => f.HealthEffectsComponent?.HealthEffects != null && f.HealthEffectsComponent.HealthEffects.TryGetValue(type, out var e) && e.Value > 0f;
            var all = player.Profile.Inventory.Equipment.GetAllItems().OfType<FoodDrink>().Where(f => f.FoodDrinkComponent != null && f.FoodDrinkComponent.HpPercent > 0f).ToList();
            var food = all.Where(f => (hungry && Gives(f, EHealthFactorType.Energy)) || (thirsty && Gives(f, EHealthFactorType.Hydration)))
                .OrderBy(f => f.FoodDrinkComponent.HpPercent).FirstOrDefault();
            LastMeal[owner.Id] = UnityEngine.Time.unscaledTime;
            if (food == null)
            {
                BotFoodSeek.Seek(owner, hungry, thirsty); // nothing carried that helps: it goes for food lying near it (author 2026-12-13; a thirsty bot with only food ate it again and again at water 0)
                return;
            }

            // first the game's own way with hands and animation (the bot's EatDrinkData), only when everything it carries helps (it picks the item itself); else the meal below with the right item
            var data = owner.EatDrinkData;
            if (data != null && !data.Using && all.All(f => (hungry && Gives(f, EHealthFactorType.Energy)) || (thirsty && Gives(f, EHealthFactorType.Hydration))))
            {
                try
                {
                    data.RefreshItems();
                    if (data.HaveEat())
                    {
                        data.Apply(null, null);
                        if (data.Using)
                        {
                            LastMeal[owner.Id] = UnityEngine.Time.unscaledTime + 20f;
                            Plugin.Log("TEST bot eats: " + owner.Profile.Info.Nickname + " (" + owner.Profile.Info.Settings.Role + ") started the game's own eating, with animation - ok.");
                            return;
                        }
                    }
                }
                catch (Exception e)
                {
                    Plugin.Log("Bot meal: the game's own eating threw " + e.Message + ", the meal without animation follows.");
                }
            }

            var before = Math.Round(health.Energy.Current) + "/" + Math.Round(health.Hydration.Current);
            var share = food.FoodDrinkComponent.MaxResource > 0f ? food.FoodDrinkComponent.HpPercent / food.FoodDrinkComponent.MaxResource : 1f;
            foreach (var effect in food.HealthEffectsComponent.HealthEffects)
            {
                if (effect.Key == EHealthFactorType.Energy && effect.Value.Value > 0f)
                {
                    health.ChangeEnergy(effect.Value.Value * share);
                }
                else if (effect.Key == EHealthFactorType.Hydration && effect.Value.Value > 0f)
                {
                    health.ChangeHydration(effect.Value.Value * share);
                }
            }

            if (food.StackObjectsCount > 1)
            {
                food.StackObjectsCount--;
            }
            else
            {
                _ = ItemMove.Discard(food, player.InventoryController, "Bot meal");
            }

            Plugin.Log("TEST bot eats: " + owner.Profile.Info.Nickname + " (" + owner.Profile.Info.Settings.Role + ") used " + food.ShortName.Localized() + ", energy/water " + before + " -> " + Math.Round(health.Energy.Current) + "/" + Math.Round(health.Hydration.Current) + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot meal: " + e.Message);
        }
    }

    /// <summary>
    /// A bot that is hungry or thirsty is slower (author 2026-12-03): under 35 % of energy or water its speed falls linearly to 55 % at nothing left. It is the same speed limit of the game that the swamp uses; at 35 % and above the limit is lifted again.
    /// </summary>
    private static void Slow(BotOwner owner)
    {
        try
        {
            var player = owner.GetPlayer;
            var health = player?.ActiveHealthController;
            if (health == null || health.Energy.Maximum <= 0f || health.Hydration.Maximum <= 0f)
            {
                return;
            }

            var need = Math.Min(health.Energy.Current / health.Energy.Maximum, health.Hydration.Current / health.Hydration.Maximum);
            var factor = need >= Hungry ? 1f : 0.55f + 0.45f * Math.Max(0f, need) / Hungry;
            var had = Slowed.TryGetValue(owner.Id, out var old) ? old : 1f;
            if (Math.Abs(factor - had) < 0.02f)
            {
                return;
            }

            player.RemoveStateSpeedLimit(Player.ESpeedLimit.Swamp);
            if (factor < 0.999f)
            {
                player.AddStateSpeedLimit(factor, Player.ESpeedLimit.Swamp);
            }

            Slowed[owner.Id] = factor;
            if (_lines < 120 && (had >= 0.999f || factor >= 0.999f))
            {
                _lines++;
                Plugin.Log("TEST bot slow: " + owner.Profile.Info.Nickname + " (" + owner.Profile.Info.Settings.Role + ") " + (factor < 0.999f ? "is slowed (speed " + Math.Round(factor * 100f) + " %, energy/water " + Math.Round(health.Energy.Current) + "/" + Math.Round(health.Hydration.Current) + ")" : "is back to full speed") + " - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Bot slow: " + e.Message);
        }
    }
}
