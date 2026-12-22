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
using SPTushonka.Common.Http;
using SPTushonka.Reflection.Patching;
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
        _ = Decide(player, health);
    }

    /// <summary>The portable defibrillator (a barter item of the game).</summary>
    private const string Defibrillator = "5c052e6986f7746b207bc3c9";

    /// <summary>
    /// A defibrillator you carry, on a map that is not the one of the hideout (author 2026-12-13): the black screen asks - the defibrillator (used up) brings you back fully, without losing
    /// your gear, at the nearest transit of this map you know; or the hideout as always. On the map of the hideout, or without one, it is the hideout without asking.
    /// </summary>
    private static async Task Decide(Player player, ActiveHealthController health)
    {
        Item defib = null;
        try
        {
            defib = player.Profile.Inventory.Equipment.GetAllItems().FirstOrDefault(i => i != null && i.TemplateId == Defibrillator);
            if (defib != null)
            {
                var here = FastTravel.CurrentMap();
                var hideoutMap = await HideoutMap();
                if (hideoutMap != null && string.Equals(hideoutMap, here, StringComparison.OrdinalIgnoreCase))
                {
                    Plugin.Log("TEST death choice: on the map of the hideout, no question (defibrillator kept) - ok.");
                    defib = null;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Death: the defibrillator check failed: " + e.Message);
            defib = null;
        }

        if (defib == null)
        {
            ToTheHideout(player, health);
            return;
        }

        // safe while the question stands: the damage that comes is healed, the bots do not see the player
        _until = Time.unscaledTime + 600f;
        DebugGhost.Begin(player);
        var useIt = await DeathFade.Ask("You went down.\nYou carry a portable defibrillator.", "USE THE DEFIBRILLATOR", "GO TO THE HIDEOUT");
        DebugGhost.End();
        _until = Time.unscaledTime + 10f;
        if (!useIt)
        {
            ToTheHideout(player, health);
            return;
        }

        var used = Plugin.DefibrillatorUsedUp && await LocalTrade.TakeForServer(player, defib, 1); // the setting Defibrillator Used Up (author 2026-12-13, default off)
        Heal(health);
        _ = Settle(health);
        var where = WakeAtTransit(player);
        Plugin.Log("TEST death defibrillator: " + (used ? "used up" : Plugin.DefibrillatorUsedUp ? "could not be taken (kept)" : "kept (setting Defibrillator Used Up off)") + ", the player is fully back " + where + ", the gear stays - ok.");
        DeathFade.WakeHere("The defibrillator brought you back.\n" + (where.StartsWith("at", StringComparison.Ordinal) ? "You wake up " + where + "." : "You wake up where you fell."));
    }

    /// <summary>The map the hideout is on (the server's list), or null.</summary>
    private static async Task<string> HideoutMap()
    {
        var reply = await ProServer.Ask("/pro/debugtravel/list");
        var hideout = (reply["Entries"] as JArray ?? new JArray()).FirstOrDefault(e => (string)e["Kind"] == "hideout");
        return hideout == null ? null : (string)hideout["Map"];
    }

    /// <summary>The player is put at the nearest transit of this map whose way he knows; returns where ("at the transit to ...") or "where he fell".</summary>
    private static string WakeAtTransit(Player player)
    {
        var here = FastTravel.CurrentMap();
        var known = FastTravel.ServerPoints.Where(p => string.Equals(p.From, here, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrEmpty(p.To) && Discovery.KnowsLink(here, p.To))
            .OrderBy(p => Vector3.Distance(p.Position, player.Position)).FirstOrDefault();
        if (known == null)
        {
            return "where he fell (no known transit on this map)";
        }

        var target = known.Position;
        if (Physics.Raycast(target + new Vector3(0f, 6f, 0f), Vector3.down, out var ground, 20f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore))
        {
            target = ground.point;
        }

        player.Teleport(target + new Vector3(0f, 0.2f, 0f));
        return "at the transit to " + FastTravel.MapName(known.To);
    }

    /// <summary>The death as before the defibrillator: counted, the gear the settings name dropped, the player moved to the hideout.</summary>
    private static void ToTheHideout(Player player, ActiveHealthController health)
    {
        CountDeath(player);
        _ = Settle(health);
        var dropped = DropGear(player);
        // the move only when the gear lies on the ground: moved in the middle of it, the weapon stayed in the hands although the inventory no longer had it (author 2026-12-01)
        DeathFade.Start(async () =>
        {
            await Task.WhenAny(dropped, Task.Delay(12000));
            return await ToHideout(player);
        });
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

    /// <summary>The ids of what the death is throwing down right now (see <see cref="ThrownLootPatch"/>).</summary>
    internal static readonly HashSet<string> Dropping = new HashSet<string>();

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
        if (groups.Count == 0 && !Plugin.DropPocketsOnDeath)
        {
            return;
        }

        var lost = new List<string>();
        var equipment = player.Profile.Inventory.Equipment;
        if (Plugin.DropWeaponsOnDeath)
        {
            await EmptyHands(player, "before the weapons are dropped"); // first put away, then thrown
        }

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
                Dropping.Add(item.Id);
                if (!await ItemMove.Throw(player.InventoryController, item, () => !Il2.Same(equipment.GetSlot(slot).ContainedItem, item)))
                {
                    Plugin.LogError("Death: " + name + " (" + slot + ") could not be thrown, it stays with you.");
                    continue;
                }

                lost.Add(name);
                Plugin.Log("TEST death drop: " + name + " (" + slot + ") thrown to the ground - ok.");
            }
            catch (Exception e)
            {
                Plugin.LogError("Death: dropping " + slot + " failed: " + e.Message);
            }
        }

        // the pockets themselves stay, what is in them goes; the special slots are not grids and are left alone
        if (Plugin.DropPocketsOnDeath && equipment.GetSlot(EquipmentSlot.Pockets).ContainedItem is CompoundItem pockets)
        {
            foreach (var item in pockets.Grids.SelectMany(g => g.Items).ToList())
            {
                try
                {
                    var name = item.ShortName.Localized();
                    Dropping.Add(item.Id);
                    player.InventoryController.TryThrowItem(item);
                    await Task.Delay(500);
                    lost.Add(name);
                    Plugin.Log("TEST death drop: " + name + " (pockets) thrown to the ground - ok.");
                }
                catch (Exception e)
                {
                    Plugin.LogError("Death: dropping from the pockets failed: " + e.Message);
                }
            }
        }

        // still something in the hands that the character no longer has: put the hands empty
        var held = player.HandsController?.Item;
        if (held != null && Plugin.DropWeaponsOnDeath && !equipment.GetAllItems().Contains(held))
        {
            await EmptyHands(player, "the hands still held " + held.ShortName.Localized());
        }

        LostNote = lost.Count > 0 ? "You left behind: " + string.Join(", ", lost) + "." : null;
    }

    private static async Task EmptyHands(Player player, string why)
    {
        try
        {
            var done = new TaskCompletionSource<bool>();
            player.SetEmptyHands(_ => done.TrySetResult(true));
            await Task.WhenAny(done.Task, Task.Delay(2500));
            Plugin.Log("TEST death drop: hands emptied (" + why + "), " + (done.Task.IsCompleted ? "done" : "no answer after 2.5 s") + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Death: the hands could not be emptied: " + e.Message);
        }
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
            var reply = await ProServer.Ask("/pro/debugtravel/list");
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
                stats.AddInt(-1, Il2.Box(EFT.Counters.CounterTag.ExitStatus), Il2.Box(exitStatus), Il2.Box(side));
                stats.AddInt(1, Il2.Box(EFT.Counters.CounterTag.ExitStatus), Il2.Box(ExitStatus.Killed), Il2.Box(side));
                var streak = stats.GetInt(Il2.Box(EFT.Counters.CounterTag.CurrentWinStreak), Il2.Box(side));
                stats.MaxInt(streak, Il2.Box(EFT.Counters.CounterTag.LongestWinStreak), Il2.Box(side));
                stats.SetInt(0, Il2.Box(EFT.Counters.CounterTag.CurrentWinStreak), Il2.Box(side));
            }

            Plugin.Log("TEST death stats: the raid ended as " + exitStatus + ", counted as KIA in the statistics (win streak ended) - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Death stats: " + e.Message);
        }
    }
}