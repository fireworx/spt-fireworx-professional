using System;
using System.Collections.Generic;
using System.Linq;
using EFT.InventoryLogic;
using EFT.UI;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using EFT.HealthSystem;
using HarmonyLib;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using SPT.Reflection.Patching;
using UnityEngine;

namespace Professional;

/// <summary>
/// No death (author 2026-11-24: there is no normal death any more, no setting for it): the kill of the local player is cancelled
/// (<c>ActiveHealthController.Kill</c>, the same place the KeepMeAlive mod uses), health, energy and water are full again, and the player wakes up at his
/// hideout: on this map he is moved to the hideout point, on another map a transit to that map starts (Profi's way, as the debug travel does). The raid never
/// ends in a death screen and nothing is lost.
/// </summary>
internal class DeathRevivePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ActiveHealthController), "Kill");
    }

    [PatchPrefix]
    private static bool Prefix(ActiveHealthController __instance, EDamageType damageType)
    {
        try
        {
            if (!Plugin.IsInRaid())
            {
                return true;
            }

            var player = __instance.Player;
            if (player == null || !player.IsYourPlayer)
            {
                return true;
            }

            DeathRevive.Handle(player, __instance, damageType);
            return false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Death revive: " + e.Message);
            return true;
        }
    }
}

internal static class DeathRevive
{
    private static float _until;

    internal static void Handle(Player player, ActiveHealthController health, EDamageType type)
    {
        Heal(health);
        if (Time.unscaledTime < _until)
        {
            return; // the damage that follows (bleeding, a second hit) is healed again, the move is under way already
        }

        _until = Time.unscaledTime + 10f;
        Plugin.Log("Death: " + type + " would have killed the player, cancelled; health, energy and water restored.");
        CountDeath(player);
        _ = Settle(health);
        _ = DropGear(player);
        DeathFade.Start(() => ToHideout(player));
    }

    /// <summary>
    /// The death still counts for SPT (author 2026-11-24): the game's own "Deaths" counter of this raid is raised by one; at the end of the raid it goes into the
    /// profile statistics like a real death would.
    /// </summary>
    private static void CountDeath(Player player)
    {
        try
        {
            player.Profile.EftStats.SessionCounters.AddLong(1L, EFT.Counters.PredefinedCounters.Deaths);
            DiedThisRaid = true;
            Plugin.Log("Death: counted for the statistics (Deaths +1 in this raid).");
        }
        catch (Exception e)
        {
            Plugin.LogError("Death: could not be counted: " + e.Message);
        }
    }

    /// <summary>A faked death happened in this raid and is not yet entered as an exit status (KIA) in the statistics, see <see cref="DeathStatsPatch"/>.</summary>
    internal static bool DiedThisRaid;

    /// <summary>What the player left behind (shown when the screen is clear again); null when nothing.</summary>
    internal static string LostNote;

    /// <summary>
    /// The gear the settings name is thrown to the ground where the character fell (the game's own throw, with everything in it), one item at a time.
    /// </summary>
    private static async Task DropGear(Player player)
    {
        LostNote = null;
        var groups = new List<EquipmentSlot[]>();
        if (Plugin.DropBackpackOnDeath) { groups.Add(new[] { EquipmentSlot.Backpack }); }
        if (Plugin.DropVestOnDeath) { groups.Add(new[] { EquipmentSlot.TacticalVest, EquipmentSlot.ArmorVest }); }
        if (Plugin.DropWeaponsOnDeath) { groups.Add(new[] { EquipmentSlot.FirstPrimaryWeapon, EquipmentSlot.SecondPrimaryWeapon, EquipmentSlot.Holster, EquipmentSlot.Scabbard }); }
        if (Plugin.DropHeadgearOnDeath) { groups.Add(new[] { EquipmentSlot.Headwear, EquipmentSlot.FaceCover, EquipmentSlot.Eyewear, EquipmentSlot.Earpiece }); }
        if (groups.Count == 0)
        {
            return;
        }

        var lost = new List<string>();
        var equipment = player.Profile.Inventory.Equipment;
        foreach (var slot in groups.SelectMany(g => g))
        {
            try
            {
                var item = equipment.GetSlot(slot).ContainedItem;
                if (item == null)
                {
                    continue;
                }

                var name = item.ShortName.Localized();
                player.InventoryController.TryThrowItem(item);
                lost.Add(name);
                Plugin.Log("Death: " + name + " (" + slot + ") thrown to the ground.");
                await Task.Delay(300);
            }
            catch (Exception e)
            {
                Plugin.LogError("Death: dropping " + slot + " failed: " + e.Message);
            }
        }

        LostNote = lost.Count > 0 ? "You left behind: " + string.Join(", ", lost) + "." : null;
    }

    /// <summary>
    /// The fatal hit goes on working after the kill was cancelled (a bleeding or a broken part that is added a moment later; found 2026-11-25: after the revival not everything
    /// was at 100 %): the healing is done again after 1, 3 and 6 seconds, and the state of the body is written to the log after the last one.
    /// </summary>
    private static async Task Settle(ActiveHealthController health)
    {
        try
        {
            foreach (var wait in new[] { 1000, 2000, 3000 })
            {
                await Task.Delay(wait);
                Heal(health);
            }

            var lines = new List<string>();
            foreach (EBodyPart part in Enum.GetValues(typeof(EBodyPart)))
            {
                try
                {
                    var hp = health.GetBodyPartHealth(part);
                    // Existence is the permanent base effect of the body (energy and water use), not a damage
                    var effects = health.GetAllActiveEffects(part).Select(e => e.GetType().Name).Where(n => n != "Existence").ToList();
                    if (part != EBodyPart.Common && (hp.Current < hp.Maximum - 0.5f || health.IsBodyPartDestroyed(part)) || effects.Count > 0)
                    {
                        lines.Add(part + " " + Mathf.RoundToInt(hp.Current) + "/" + Mathf.RoundToInt(hp.Maximum) + (health.IsBodyPartDestroyed(part) ? " destroyed" : "") + (effects.Count > 0 ? " [" + string.Join(", ", effects) + "]" : ""));
                    }
                }
                catch (Exception)
                {
                    // a part this controller does not have
                }
            }

            Plugin.Log("TEST death vitals: after healing, energy " + Mathf.RoundToInt(health.Energy.Current) + "/" + Mathf.RoundToInt(health.Energy.Maximum) + ", water " + Mathf.RoundToInt(health.Hydration.Current) + "/" + Mathf.RoundToInt(health.Hydration.Maximum)
                + (lines.Count == 0 ? ", the body is whole and without effects - ok." : "; left over: " + string.Join("; ", lines) + "."));
        }
        catch (Exception e)
        {
            Plugin.LogError("Death vitals: " + e.Message);
        }
    }

    private static void Heal(ActiveHealthController health)
    {
        foreach (EBodyPart part in Enum.GetValues(typeof(EBodyPart)))
        {
            try
            {
                health.FullRestoreBodyPart(part);
                health.RemoveNegativeEffects(part);
            }
            catch (Exception)
            {
                // a part this controller does not have (Common)
            }
        }

        health.ChangeEnergy(health.Energy.Maximum - health.Energy.Current);
        health.ChangeHydration(health.Hydration.Maximum - health.Hydration.Current);
    }

    /// <summary>Moves the player to the hideout; returns the map of a transit that was started, else null.</summary>
    private static async Task<string> ToHideout(Player player)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/debugtravel/list", "{}"));
            var here = FastTravel.CurrentMap();
            var hideouts = (reply["Entries"] as JArray ?? new JArray()).Where(e => (string)e["Kind"] == "hideout").ToList();
            var target = hideouts.FirstOrDefault(e => (string)e["Map"] == here) ?? hideouts.FirstOrDefault();
            if (target == null)
            {
                Plugin.Log("Death: the server lists no hideout, the player stays where he is.");
                return null;
            }

            var map = (string)target["Map"];
            if (map == here && ((bool?)target["HasPos"] ?? false))
            {
                var position = new Vector3((float?)target["X"] ?? 0f, (float?)target["Y"] ?? 0f, (float?)target["Z"] ?? 0f);
                Plugin.Log("Death: moved to the hideout at " + position + ".");
                player.Teleport(position + new Vector3(0f, 0.2f, 0f));
                return null;
            }

            Plugin.Log("Death: transit to the hideout on " + map + ", exit " + (string)target["Id"] + ".");
            await FastTravel.TravelTo(map, (string)target["Id"]);
            return map;
        }
        catch (Exception e)
        {
            Plugin.LogError("Death: moving to the hideout failed: " + e);
            return null;
        }
    }
}

/// <summary>
/// The faked death is a KIA in the statistics (author 2026-11-25: the KIA counter did not rise when leaving the raid): the raid ends as survived or as a transit, so the game
/// counts that exit status. When the statistics of the raid are closed (<c>BaseStatisticsManager.EndStatisticsSession</c>, the profile statistics go to the server as they are:
/// SPT takes <c>Stats.Eft</c> from the client's profile) the counter of the exit is taken back, KIA (Killed) counted instead and the win streak ended, as a real death does.
/// </summary>
internal class DeathStatsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(BaseStatisticsManager), "EndStatisticsSession", new[] { typeof(ExitStatus), typeof(float) });
    }

    [PatchPostfix]
    private static void Postfix(BaseStatisticsManager __instance, ExitStatus exitStatus)
    {
        try
        {
            if (!DeathRevive.DiedThisRaid)
            {
                return;
            }

            DeathRevive.DiedThisRaid = false;
            var profile = __instance.Profile;
            var stats = profile.EftStats.OverallCounters;
            var side = profile.Info.Side == EPlayerSide.Savage ? EFT.Counters.CounterTag.Scav : EFT.Counters.CounterTag.Pmc;
            if (exitStatus != ExitStatus.Killed)
            {
                stats.AddInt(-1, EFT.Counters.CounterTag.ExitStatus, exitStatus, side);
                stats.AddInt(1, EFT.Counters.CounterTag.ExitStatus, ExitStatus.Killed, side);
                var streak = stats.GetInt(EFT.Counters.CounterTag.CurrentWinStreak, side);
                stats.MaxInt(streak, EFT.Counters.CounterTag.LongestWinStreak, side);
                stats.SetInt(0, EFT.Counters.CounterTag.CurrentWinStreak, side);
            }

            Plugin.Log("TEST death stats: the raid ended as " + exitStatus + ", counted as KIA in the statistics (win streak ended) - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Death stats: " + e.Message);
        }
    }
}