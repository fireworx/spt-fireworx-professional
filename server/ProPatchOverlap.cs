using HarmonyLib;

namespace Professional.Server;

/// <summary>
/// Places of the server that PRO patches and another server mod patches too (author 2026-12-22). SPT's own patches do not count. Checked once when the game asks for the
/// incompatible mods (all mods are loaded by then); the client shows the count as a hint on the start screen.
/// </summary>
public static class ProPatchOverlap
{
    private static List<string>? _found;
    private static readonly string[] NotCounted = ["SPTarkov", "0Harmony", "HarmonyX", "MonoMod"];

    public static List<string> Found()
    {
        if (_found != null)
        {
            return _found;
        }

        var found = new List<string>();
        try
        {
            var own = typeof(ProPatchOverlap).Assembly;
            var methods = 0;
            foreach (var method in Harmony.GetAllPatchedMethods().ToList())
            {
                var info = Harmony.GetPatchInfo(method);
                if (info == null)
                {
                    continue;
                }

                var all = info.Prefixes.Select(p => (p, "prefix")).Concat(info.Postfixes.Select(p => (p, "postfix"))).Concat(info.Transpilers.Select(p => (p, "transpiler")))
                    .Concat(info.Finalizers.Select(p => (p, "finalizer"))).ToList();
                if (!all.Any(x => x.p.PatchMethod?.DeclaringType?.Assembly == own))
                {
                    continue;
                }

                methods++;
                var others = all.Where(x =>
                    {
                        var assembly = x.p.PatchMethod?.DeclaringType?.Assembly;
                        var name = assembly?.GetName().Name ?? "";
                        return assembly != own && !NotCounted.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase));
                    })
                    .Select(x => (x.p.PatchMethod?.DeclaringType?.Assembly?.GetName().Name ?? x.p.owner) + " (" + x.Item2 + ")").Distinct().ToList();
                if (others.Count > 0)
                {
                    var ours = all.Where(x => x.p.PatchMethod?.DeclaringType?.Assembly == own).Select(x => x.p.PatchMethod!.DeclaringType!.Name).Distinct();
                    found.Add((method.DeclaringType?.Name ?? "?") + "." + method.Name + ": also " + string.Join(", ", others) + " | PRO: " + string.Join(", ", ours));
                }
            }

            foreach (var line in found)
            {
                ProLog.Info("TEST patch overlap: " + line);
            }

            ProLog.Info("TEST patch overlap: " + methods + " place(s) of the server patched by PRO, " + found.Count + " of them also by another mod - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("patch overlap", e);
        }

        _found = found;
        return found;
    }
}
