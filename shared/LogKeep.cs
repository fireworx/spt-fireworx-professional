using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Professional.Shared;

/// <summary>
/// The logs of the client and of the server (author 2026-11-27): the lines are also split by context into one file per topic (stash, hideout, quests, transits, trade, menus, raid, settings, errors) in
/// a folder per run, and only the last five runs are kept. For bug reports a context file is shorter to read than the whole log.
/// </summary>
public static class LogKeep
{
    public const int Runs = 5;

    private static readonly (string Name, string[] Words)[] Contexts =
    {
        ("errors", new[] { "ERROR", " failed", "Exception" }),
        ("stash", new[] { "stash", "tidy", "merge", "stack", "inventory", "keyring", "key ring" }),
        ("hideout", new[] { "hideout", "station", "craft", "build", "regeneration", "rest ", "sleep" }),
        ("quests", new[] { "quest", "board", "wishlist", "skill", "xp live", "standing" }),
        ("transits", new[] { "transit", "exfil", "briefing", "discovery", "travel", "extract", "native exit", "door" }),
        ("trade", new[] { "trade", "trader", "mail", "message", "price", "rewards", "insurance" }),
        ("menus", new[] { "menu", "window", "screen", "button", "cases", "mod settings", "start screen", "p.r.o.f.i" }),
        ("settings", new[] { "immersion", "setting", "dynamicmaps", "ui fixes", "softcore", "rules" }),
        ("raid", new[] { "raid", "loot", "persistent", "siphon", "death", "spawn", "kill", "bot", "map" }),
    };

    /// <summary>The topic of a line (the first of the list that fits), "other" when none does.</summary>
    public static string Context(string text)
    {
        foreach (var context in Contexts)
        {
            foreach (var word in context.Words)
            {
                if (text.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return context.Name;
                }
            }
        }

        return "other";
    }

    /// <summary>Appends the line to the file of its topic in the folder of this run.</summary>
    public static void WriteContext(string runFolder, string line)
    {
        Directory.CreateDirectory(runFolder);
        File.AppendAllText(Path.Combine(runFolder, Context(line) + ".log"), line + Environment.NewLine);
    }

    // the run of a log file name: "<prefix>2026-11-27_22-25-19[.xxxxxx].log" -> "2026-11-27_22-25-19"
    private static string RunOf(string fileName, string prefix)
    {
        var name = Path.GetFileName(fileName);
        return name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && name.Length >= prefix.Length + 19 ? name.Substring(prefix.Length, 19) : null;
    }

    /// <summary>Keeps the newest runs (logs next to the plugin, in its logs folder, and the context folders); everything older is deleted.</summary>
    public static void Prune(string dir, string prefix, int keep = Runs)
    {
        try
        {
            var archive = Path.Combine(dir, "logs");
            var files = Directory.GetFiles(dir, prefix + "*.log").ToList();
            if (Directory.Exists(archive))
            {
                files.AddRange(Directory.GetFiles(archive, prefix + "*.log"));
            }

            var runs = files.Select(f => RunOf(f, prefix)).Where(r => r != null).Distinct().OrderByDescending(r => r, StringComparer.Ordinal).ToList();
            var old = new HashSet<string>(runs.Skip(keep));
            foreach (var file in files.Where(f => old.Contains(RunOf(f, prefix))))
            {
                File.Delete(file);
            }

            if (Directory.Exists(archive))
            {
                foreach (var folder in Directory.GetDirectories(archive))
                {
                    var run = Path.GetFileName(folder);
                    if (run.Length == 19 && old.Contains(run))
                    {
                        Directory.Delete(folder, true);
                    }
                }
            }
        }
        catch (Exception)
        {
            // old logs staying is no harm
        }
    }
}
