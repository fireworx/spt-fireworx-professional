namespace Professional.Server;

/// <summary>
/// The add-on's own log file, next to the server mod: FireWorx-PRO.server.<date>_<time>.log (a new file for every server start). It is written only while
/// a file named FireWorx-PRO.debug exists in the same folder (create it to switch the log on, delete it
/// to switch it off; no restart needed). The normal console lines are printed either way.
/// </summary>
public static class ProLog
{
    private static readonly object Gate = new();
    private static readonly List<string> Early = new();
    private static readonly string Dir = FindDir();
    private static readonly string Run = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
    private static readonly string Name = "FireWorx-PRO.server." + Run + ".log";
    private static bool _started;
    private static bool _announced;

    private static string FindDir()
    {
        var location = typeof(ProLog).Assembly.Location;
        return string.IsNullOrEmpty(location) ? AppContext.BaseDirectory : Path.GetDirectoryName(location) ?? AppContext.BaseDirectory;
    }

    /// <summary>Switched on by the client when its own log is on (route /pro/log).</summary>
    public static bool FromClient { get; set; }

    public static string Folder => Dir;

    public static string FileName => Name;

    public static bool Enabled
    {
        get
        {
            var on = FromClient || File.Exists(Path.Combine(Dir, "FireWorx-PRO.debug"));
            if (!_announced)
            {
                _announced = true;
                Console.WriteLine("[FireWorx-PRO] Log folder: " + Dir + " (" + (on ? "log is on" : "log is off, create FireWorx-PRO.debug there to switch it on") + ")");
            }

            return on;
        }
    }

    /// <summary>A line for the console and, if switched on, for the file.</summary>
    public static void Info(string text)
    {
        Console.WriteLine("[FireWorx-PRO] " + text);
        Trace(text);
    }

    /// <summary>A detail line, only for the file.</summary>
    public static void Trace(string text)
    {
        if (!Enabled)
        {
            // the lines of the start come before the client switches the log on: kept and written first (author 2026-12-12, the start of the item sizes could not be seen)
            lock (Gate)
            {
                if (Early.Count < 400)
                {
                    Early.Add(DateTime.Now.ToString("HH:mm:ss.fff") + " " + text);
                }
            }

            return;
        }

        try
        {
            lock (Gate)
            {
                var path = Path.Combine(Dir, Name);
                if (!_started)
                {
                    _started = true;
                    ArchiveOld();
                    File.WriteAllText(path, "FireWorx-PRO server log, started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine + (Early.Count > 0 ? string.Join(Environment.NewLine, Early) + Environment.NewLine : ""));
                    Early.Clear();
                    Professional.Shared.LogKeep.Prune(Dir, "FireWorx-PRO.server."); // only the last five runs stay
                }

                var line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + text;
                File.AppendAllText(path, line + Environment.NewLine);
                Professional.Shared.LogKeep.WriteContext(Path.Combine(Dir, "logs", Run), line); // the same line in the file of its topic
            }
        }
        catch (Exception)
        {
            // a log must never break the game
        }
    }

    /// <summary>The current log lies next to the DLL; logs of earlier starts are moved into the "logs" folder beside it.</summary>
    private static void ArchiveOld()
    {
        try
        {
            var archive = Path.Combine(Dir, "logs");
            foreach (var file in Directory.GetFiles(Dir, "FireWorx-PRO.server.*.log"))
            {
                if (string.Equals(Path.GetFileName(file), Name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Directory.CreateDirectory(archive);
                var target = Path.Combine(archive, Path.GetFileName(file));
                if (File.Exists(target))
                {
                    target = Path.Combine(archive, Path.GetFileNameWithoutExtension(file) + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + ".log");
                }

                File.Move(file, target);
            }
        }
        catch (Exception)
        {
            // the old logs staying where they are is no harm
        }
    }

    /// <summary>The end of the current log (for the bug report of the client), at most this many characters; empty when the log is off.</summary>
    public static string Tail(int characters)
    {
        try
        {
            var path = Path.Combine(Dir, Name);
            if (!File.Exists(path))
            {
                return string.Empty;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);
            var text = reader.ReadToEnd();
            return text.Length > characters ? text.Substring(text.Length - characters) : text;
        }
        catch (Exception)
        {
            return string.Empty;
        }
    }

    public static void Error(string where, Exception e)
    {
        Console.WriteLine("[FireWorx-PRO] " + where + " failed: " + e.GetType().Name + ": " + e.Message);
        Trace(where + " failed: " + e);
    }
}
