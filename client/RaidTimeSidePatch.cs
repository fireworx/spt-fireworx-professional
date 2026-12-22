using System.Reflection;
using System.Text.RegularExpressions;
using EFT;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// Reported 2026-12-01 ("Error handling request: /singleplayer/settings/getRaidTime", at the first start after the character was created): the request carried the side as a number, the server
/// takes only its name, and the raid start broke off. Why the number is written is not known; the side is put in by name.
/// </summary>
internal class RaidTimeSidePatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(SPTushonka.Common.Http.RequestHandler), "PostJson", new[] { typeof(string), typeof(string) });

    [PatchPrefix]
    private static void Prefix(string __0, ref string __1)
    {
        if (__0 != "/singleplayer/settings/getRaidTime" || __1 == null)
        {
            return;
        }

        var fixedBody = Regex.Replace(__1, "(\"[Ss]ide\"\\s*:\\s*)(\\d+)", m => m.Groups[1].Value + "\"" + (ESideType)int.Parse(m.Groups[2].Value) + "\"");
        if (fixedBody != __1)
        {
            Plugin.Log("TEST raid time request: the side was a number (" + __1 + "), sent by name - ok.");
            __1 = fixedBody;
        }
    }
}