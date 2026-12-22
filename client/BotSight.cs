using System;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// Diagnosis (author 2026-12-10: "no bot attacks me any more", also without god mode): every 20 s in a raid the nearest bots are written to the log with what they think of the player
/// (enemy for the group, in the enemy or ally list of the group, the goal enemy of the bot).
/// </summary>
internal static class BotSight
{
    private static float _next;

    internal static void Tick()
    {
        if (!Plugin.IsInRaid() || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 20f;
        try
        {
            var player = Singleton<GameWorld>.Instance?.MainPlayer;
            var list = Singleton<IBotGame>.Instance?.BotsController?.Bots;
            if (player == null || list == null)
            {
                return;
            }

            var near = Il2.BotOwnersOf(list).Where(b => b != null && b.GetPlayer != null && b.GetPlayer.HealthController?.IsAlive == true)
                .Select(b => (Bot: b, Distance: Vector3.Distance(b.Position, player.Position))).Where(x => x.Distance <= 80f).OrderBy(x => x.Distance).Take(5).ToList();
            if (near.Count == 0)
            {
                return;
            }

            var lines = near.Select(x =>
            {
                var bot = x.Bot;
                var group = bot.BotsGroup;
                string Try(Func<string> f)
                {
                    try { return f(); } catch (Exception e) { return "?(" + e.GetType().Name + ")"; }
                }

                return bot.Profile?.Info?.Settings?.Role + " (" + Try(() => bot.Profile.Info.Settings.BotDifficulty.ToString()) + ") " + x.Distance.ToString("0") + " m: enemy " + Try(() => group?.IsEnemy(player).ToString())
                       + ", in enemies " + Try(() => group?.Enemies?.ContainsKey(player).ToString()) + ", in allies " + Try(() => group?.Allies?.ContainsKey(player).ToString())
                       + ", goal " + Try(() => bot.Memory?.GoalEnemy?.Person == null ? "none" : Il2.Same(bot.Memory.GoalEnemy.Person, player) ? "player" : "other")
                       + ", sees " + Try(() => bot.Memory?.GoalEnemy == null ? "-" : bot.Memory.GoalEnemy.IsVisible.ToString()) + ", can shoot " + Try(() => bot.Memory?.GoalEnemy == null ? "-" : bot.Memory.GoalEnemy.CanShoot.ToString())
                       + ", hands " + Try(() => bot.GetPlayer.HandsController?.Item?.ShortName.Localized() ?? "none")
                       + ", magazine " + Try(() => bot.GetPlayer.HandsController?.Item?.TryCast<EFT.InventoryLogic.Weapon>()?.GetCurrentMagazine()?.Count.ToString() ?? "none")
                       + ", goal is " + Try(() => bot.Memory?.GoalEnemy?.Person == null ? "-" : bot.Memory.GoalEnemy.Person.Profile?.Nickname + " " + bot.Memory.GoalEnemy.Distance.ToString("0") + " m")
                       + ", knows player " + Try(() => bot.EnemiesController?.EnemyInfos == null ? "?" : bot.EnemiesController.EnemyInfos.TryGetValue(player, out var info) ? "yes (seen " + info.HaveSeen + ", visible " + info.IsVisible + ")" : "no")
                       + ", knows " + Try(() => bot.EnemiesController?.EnemyInfos?.Count.ToString() ?? "?")
                       + ", known and visible " + Try(() =>
                       {
                           var seen = 0;
                           foreach (var pair in bot.EnemiesController.EnemyInfos)
                           {
                               if (pair.Value != null && pair.Value.IsVisible)
                               {
                                   seen++;
                               }
                           }

                           return seen.ToString();
                       })
                       + ", sight " + Try(() => bot.LookSensor == null ? "none" : bot.LookSensor.VisibleDist.ToString("0") + " m (clear " + bot.LookSensor.ClearVisibleDist.ToString("0") + " m)")
                       + ", file sight " + Try(() => bot.Settings?.FileSettings?.Core == null ? "none" : bot.Settings.FileSettings.Core.VisibleDistance.ToString("0") + " m")
                       + ", state " + Try(() => bot.BotState.ToString());
            });
            Plugin.Log("TEST bot sight: " + string.Join(" | ", lines) + ", player side " + player.Side + ".");
        }
        catch (Exception e)
        {
            Plugin.LogError("Bot sight: " + e.Message);
        }
    }
}
