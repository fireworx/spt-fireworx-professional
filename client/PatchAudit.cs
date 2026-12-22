#if SPT5
using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Professional;

/// <summary>
/// 5.0 (IL2CPP): a patch only runs when the game calls the patched method itself. The interop marks each method with how many places of the game call it directly
/// (CallerCount); a method that is not virtual and has no caller is built into its callers, its patch never runs (author 2026-12-10: Instant Leaning on
/// MovementContext.SmoothTilt did nothing). At the start every method patched by PRO is looked at and such ones are named in the log.
/// </summary>
internal static class PatchAudit
{
    /// <summary>
    /// Methods without a direct caller that the game reaches through an event or delegate; their patch runs, the log shows it (2026-12-11: "TEST exit guard: walking into ...",
    /// "TEST spawn rules: ... in group ..."). Not named as errors.
    /// </summary>
    private static readonly string[] ReachedByDelegate = { "EFT.Interactive.ExfiltrationPoint.OnPlayerEnter", "EFT.BotSpawner.GetGroupAndSetEnemies", "EFT.UI.MenuScreen.Click" };

    private static readonly string[] UnityMessages = { "Awake", "Start", "Update", "LateUpdate", "FixedUpdate", "OnEnable", "OnDisable", "OnDestroy", "OnGUI", "OnApplicationQuit" };

    internal static void Run()
    {
        try
        {
            int all = 0, dead = 0;
            foreach (var method in Harmony.GetAllPatchedMethods().ToList())
            {
                var info = Harmony.GetPatchInfo(method);
                var owners = info == null ? Enumerable.Empty<Patch>() : info.Prefixes.Concat(info.Postfixes).Concat(info.Transpilers).Concat(info.Finalizers);
                var ours = owners.Where(p => p.PatchMethod?.DeclaringType?.Namespace?.StartsWith("Professional", StringComparison.Ordinal) == true).ToList();
                if (ours.Count == 0)
                {
                    continue;
                }

                all++;
                // virtual calls, delegates (lambdas, button handlers) and the messages of Unity reach a method without a direct caller
                if (method.IsVirtual || method.IsConstructor && method.IsStatic || method.Name.Contains("_b__") || UnityMessages.Contains(method.Name)
                    || ReachedByDelegate.Contains(method.DeclaringType?.FullName + "." + method.Name))
                {
                    continue;
                }

                var count = CallerCount(method);
                if (count != 0)
                {
                    continue;
                }

                dead++;
                Plugin.LogError("Patch audit: " + method.DeclaringType?.FullName + "." + method.Name + " has no direct caller in the game (built into its callers): "
                                + string.Join(", ", ours.Select(p => p.PatchMethod.DeclaringType?.Name).Distinct()) + " probably never runs (unless an event or delegate calls it).");
            }

            Plugin.Log("TEST patch audit: " + all + " method(s) patched by PRO, " + dead + " of them never called directly by the game - " + (dead == 0 ? "ok." : "see the errors."));
        }
        catch (Exception e)
        {
            Plugin.LogError("Patch audit: " + e.Message);
        }
    }

    /// <summary>The CallerCount of the interop, or -1 when the method has none (not a method of the game).</summary>
    internal static int CallerCount(MethodBase method)
    {
        foreach (var attribute in method.GetCustomAttributes(false))
        {
            var type = attribute.GetType();
            if (type.Name == "CallerCountAttribute")
            {
                var value = type.GetField("Count")?.GetValue(attribute) ?? type.GetProperty("Count")?.GetValue(attribute);
                return value is int n ? n : -1;
            }
        }

        return -1;
    }
}
#endif
