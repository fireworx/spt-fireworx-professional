using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>
/// Every bot type is asked for once at the raid start (author 2026-12-05). The game adds up the bots of all planned waves (with a long raid time that is every wave of many hours), splits the sum into packets of 100 and cuts
/// every type of a request to 30: a type with a large sum made the same request over and over (19 times "30 PMCs", half a second of waiting and the loading of the bundles each time). Here each role and difficulty keeps
/// at most 30 over all packets; waves and spawns stay as they are, and when the stock runs out in the raid the game loads more by itself.
/// </summary>
internal class BotPreloadOncePatch : ModulePatch
{
    private const int PerType = 30;

    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(ABotProfileCreator), "DelemiterCountBotTypes");

    [PatchPostfix]
    private static void Postfix(ref List<List<CountTypeBotWave>> __result)
    {
        try
        {
            if (Plugin.BotPreloadPercent <= 0)
            {
                Plugin.Log("TEST bot preload once: 0 % - no stock is asked for at the raid start.");
                __result = new List<List<CountTypeBotWave>>();
                return;
            }

            var taken = new Dictionary<string, int>();
            var kept = new List<List<CountTypeBotWave>>();
            foreach (var packet in __result)
            {
                var rest = new List<CountTypeBotWave>();
                foreach (var wave in packet)
                {
                    var key = wave.Role + "/" + wave.Difficulty;
                    taken.TryGetValue(key, out var have);
                    var more = Math.Min(wave.Limit, PerType - have);
                    if (more <= 0)
                    {
                        continue;
                    }

                    taken[key] = have + more;
                    wave.Limit = more;
                    rest.Add(wave);
                }

                if (rest.Count > 0)
                {
                    kept.Add(rest);
                }
            }

            Plugin.Log("TEST bot preload once: " + __result.Count + " packet(s) of the game -> " + kept.Count + ", " + taken.Count + " bot type(s), " + taken.Values.Sum() + " profile(s) asked for - ok.");
            __result = kept;
        }
        catch (Exception e)
        {
            Plugin.LogError("Bot preload once: " + e.Message);
        }
    }
}
