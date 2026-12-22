using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;

namespace Professional;

/// <summary>
/// Places of the game that PRO changes and another mod changes too (author 2026-12-22): after all plugins are loaded every method patched by PRO is looked at, and the patches of
/// other mods on it are named in the log (the mod, the kind of patch). SPT's own patches and those of BepInEx do not count. The server does the same for its side and sends its
/// list with the incompatible mods. The start screen shows how many there are, as a hint: two mods on one method need not clash.
/// </summary>
internal static class PatchOverlap
{
    private static List<string> _client;
    internal static List<string> Server = new List<string>();

    /// <summary>Everything found on both sides, one line per method.</summary>
    internal static List<string> All
    {
        get
        {
            Check();
            return _client.Concat(Server).ToList();
        }
    }

    private static readonly string[] NotCounted = { "SPTushonka", "BepInEx", "Il2CppInterop", "0Harmony", "HarmonyX", "MonoMod" };

    private static void Check()
    {
        if (_client != null)
        {
            return;
        }

        _client = new List<string>();
        try
        {
            var own = typeof(Plugin).Assembly;
            var methods = 0;
            foreach (var method in Harmony.GetAllPatchedMethods().ToList())
            {
                var info = Harmony.GetPatchInfo(method);
                if (info == null)
                {
                    continue;
                }

                var all = Kind(info.Prefixes, "prefix").Concat(Kind(info.Postfixes, "postfix")).Concat(Kind(info.Transpilers, "transpiler")).Concat(Kind(info.Finalizers, "finalizer")).ToList();
                if (!all.Any(p => p.Patch.PatchMethod?.DeclaringType?.Assembly == own))
                {
                    continue; // not a place of PRO
                }

                methods++;
                var others = all.Where(p =>
                    {
                        var assembly = p.Patch.PatchMethod?.DeclaringType?.Assembly;
                        var name = assembly?.GetName().Name ?? "";
                        return assembly != own && !NotCounted.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase));
                    })
                    .Select(p => (p.Patch.PatchMethod?.DeclaringType?.Assembly?.GetName().Name ?? p.Patch.owner) + " (" + p.Kind + ")").Distinct().ToList();
                if (others.Count > 0)
                {
                    var ours = all.Where(p => p.Patch.PatchMethod?.DeclaringType?.Assembly == own).Select(p => p.Patch.PatchMethod.DeclaringType.Name).Distinct();
                    _client.Add((method.DeclaringType?.Name ?? "?") + "." + method.Name + ": also " + string.Join(", ", others) + " | PRO: " + string.Join(", ", ours));
                }
            }

            foreach (var line in _client)
            {
                Plugin.Log("TEST patch overlap: " + line);
            }

            Plugin.Log("TEST patch overlap: " + methods + " place(s) of the game patched by PRO in the client, " + _client.Count + " of them also by another mod - ok.");
        }
        catch (Exception e)
        {
            Plugin.Log("Patch overlap: could not be checked: " + e.Message);
        }
    }

    /// <summary>Why PRO changes the place, by the name of its patch class (the known ones; else the name of the class in words).</summary>
    private static readonly Dictionary<string, string> Reasons = new()
    {
        ["DirectStartMenuPatch"] = "the main menu is prepared for the PRO start screen (PLAY leads to it, the direct start runs from it)",
        ["DirectStartMenuShowPatch"] = "the main menu is prepared for the PRO start screen (PLAY leads to it, the direct start runs from it)",
        ["MenuShowPatch"] = "back in the main menu PRO clears the forced spawns of the last raid and refreshes its state",
        ["ModeSkipPatch"] = "the profile and mode screen at the game start is skipped, PvE is taken at once",
        ["ModeScreenShowPatch"] = "if the profile and mode screen shows after all, PvE is chosen on it",
        ["StartMenuClickPatch"] = "PLAY opens the PRO start screen instead of the game's own start",
    };

    /// <summary>One place for the window: the method, the other mods on it, why PRO is there.</summary>
    internal static (string Place, string Others, string Why) Split(string line)
    {
        var place = line;
        var others = "";
        var why = "";
        var pro = line.IndexOf(" | PRO: ", StringComparison.Ordinal);
        if (pro >= 0)
        {
            var classes = line.Substring(pro + 8).Split(new[] { ", " }, StringSplitOptions.RemoveEmptyEntries);
            why = string.Join("; ", classes.Select(k => Reasons.TryGetValue(k, out var r) ? r : "PRO part \"" + Words(k) + "\"").Distinct());
            place = line.Substring(0, pro);
        }

        var also = place.IndexOf(": also ", StringComparison.Ordinal);
        if (also >= 0)
        {
            others = place.Substring(also + 7);
            place = place.Substring(0, also);
        }

        return (place, others, why);
    }

    private static string Words(string name)
    {
        if (name.EndsWith("Patch", StringComparison.Ordinal))
        {
            name = name.Substring(0, name.Length - 5);
        }

        return System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z0-9])(?=[A-Z])", " ");
    }

    private static IEnumerable<(Patch Patch, string Kind)> Kind(IEnumerable<Patch> patches, string kind) => (patches ?? Enumerable.Empty<Patch>()).Select(p => (p, kind));
}
