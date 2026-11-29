using System.Reflection;

namespace Professional.Server;

/// <summary>The default network (author 2026-11-26, TODO 18): the transits with their arrivals and the doors of the traders, as the author made them, shipped with the mod (config/network_default.json, config/traders_default.json). A new server starts from them; the editor changes the working copies (transits.json, doorbinds/server.json); reset puts the defaults back.</summary>
internal static class ProDefaults
{
    /// <summary>The shipped file of the given name, or null when it is not there.</summary>
    internal static string? Path(string name)
    {
        var assemblyDir = System.IO.Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? AppContext.BaseDirectory;
        foreach (var dir in new[] { System.IO.Path.Combine(assemblyDir, "config"), System.IO.Path.Combine(System.IO.Directory.GetParent(assemblyDir)?.FullName ?? assemblyDir, "config") })
        {
            var file = System.IO.Path.Combine(dir, name);
            if (File.Exists(file))
            {
                return file;
            }
        }

        return null;
    }

    /// <summary>Copies the shipped file to the working copy; false when there is no shipped file.</summary>
    internal static bool Restore(string name, string target)
    {
        var source = Path(name);
        if (source == null)
        {
            return false;
        }

        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(target)!);
        File.Copy(source, target, true);
        return true;
    }
}
