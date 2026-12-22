using System;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// The speed of filling and emptying magazines in the inventory as a setting (author 2026-11-25, Immersion Settings "Magazine Load Time", 100 = as the game does it, 0 = at once; it
/// replaces the instant loading of the add-on). The game works round by round: the time of one round (<c>_loadOneAmmoSpeed</c>, from the base time, the Mag Drills skill and
/// the magazine) is given to the process when it is made; here it is multiplied by the percentage (the setting is a slider from 0 to 100). The reload animation of the weapon in the hand is not touched.
/// </summary>
internal class LoadMagazineSpeedPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        var type = AccessTools.Inner(typeof(Player.PlayerInventoryController), "LoadMagazineProcess") ?? throw new Exception("LoadMagazineProcess not found");
        return MagazineSpeed.Constructor(type);
    }

    [PatchPrefix]
    private static void Prefix(ref float loadOneAmmoSpeed) => MagazineSpeed.Scale(ref loadOneAmmoSpeed, "load");
}

internal class UnloadMagazineSpeedPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        var type = AccessTools.Inner(typeof(Player.PlayerInventoryController), "UnloadMagazineProcess") ?? throw new Exception("UnloadMagazineProcess not found");
        return MagazineSpeed.Constructor(type);
    }

    [PatchPrefix]
    private static void Prefix(ref float loadOneAmmoSpeed) => MagazineSpeed.Scale(ref loadOneAmmoSpeed, "unload");
}

internal static class MagazineSpeed
{
    /// <summary>The constructor that gets the time per round (SPT 5.0: the interop type lists the static constructor first, the patch failed on it).</summary>
    internal static MethodBase Constructor(Type type) => AccessTools.GetDeclaredConstructors(type).Find(c => !c.IsStatic && Array.Exists(c.GetParameters(), p => p.Name == "loadOneAmmoSpeed"))
                                                         ?? throw new Exception(type.Name + ": no constructor with loadOneAmmoSpeed");

    private static float _logged;

    internal static void Scale(ref float timePerRound, string what)
    {
        var percent = Plugin.MagazineLoadTimePercent;
        if (percent == 100 || timePerRound <= 0f)
        {
            return;
        }

        var before = timePerRound;
        timePerRound = before * percent / 100f;
        if (UnityEngine.Time.unscaledTime - _logged > 20f)
        {
            _logged = UnityEngine.Time.unscaledTime;
            Plugin.Log("TEST magazine time: " + what + " " + percent + " % of the game's time (time per round " + Math.Round(before, 3) + " s -> " + Math.Round(timePerRound, 3) + " s) - ok.");
        }
    }
}