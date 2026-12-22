using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;

namespace Professional;

/// <summary>
/// Where the time of a frame goes (author 2026-11-28, the game stutters): every call in Update and OnGUI of the add-on is timed (Mark before it, End after the last); when the add-on took more than
/// 6 ms in a frame the three slowest are written to the log ("TEST perf"), and a frame that took more than 60 ms in all is written with the time of the add-on in it ("TEST hitch"). At most one line
/// every two seconds each, so the log stays small.
/// </summary>
internal static class Perf
{
    private const double SlowMs = 6.0, HitchMs = 60.0;
    private static readonly double ToMs = 1000.0 / Stopwatch.Frequency;
    private static string _name;
    private static long _last, _start;
    private static readonly List<(string Name, double Ms)> Parts = new List<(string, double)>();
    private static float _nextPerf, _nextHitch;
    private static double _updateMs, _guiMs;
    private static int _frame = -1, _gcSeen;

    internal static void Mark(string next)
    {
// (the file trace of every mark of the SPT 5.0 port was taken out: a file write per mark cost 3.5 ms each and made the window lag)
        var now = Stopwatch.GetTimestamp();
        if (_name == null)
        {
            _start = now;
            Parts.Clear();
        }
        else
        {
            Parts.Add((_name, (now - _last) * ToMs));
        }

        _name = next;
        _last = now;
    }

    /// <summary>The last call is over: the time of the whole run is known.</summary>
    internal static void End(string what)
    {
        var now = Stopwatch.GetTimestamp();
        if (_name != null)
        {
            Parts.Add((_name, (now - _last) * ToMs));
            _name = null;
        }

        var total = (now - _start) * ToMs;
        if (what == "Update")
        {
            _updateMs = total;
        }
        else
        {
            _guiMs = total;
        }

        if (total > SlowMs && Time.unscaledTime >= _nextPerf)
        {
            _nextPerf = Time.unscaledTime + 2f;
            var top = Parts.OrderByDescending(p => p.Ms).Take(3).Select(p => p.Name + " " + p.Ms.ToString("0.0") + " ms");
            Plugin.Log("TEST perf: " + what + " of the add-on took " + total.ToString("0.0") + " ms (" + string.Join(", ", top) + ").");
        }

        // one frame took long in all: was it the add-on?
        if (what == "Update" && Time.frameCount != _frame)
        {
            _frame = Time.frameCount;
            var frame = Time.unscaledDeltaTime * 1000.0;
            if (frame > HitchMs && Time.unscaledTime >= _nextHitch)
            {
                _nextHitch = Time.unscaledTime + 2f;
                var gc = System.GC.CollectionCount(0);
                Plugin.Log("TEST hitch: the last frame took " + frame.ToString("0") + " ms; the add-on had " + _updateMs.ToString("0.0") + " ms in Update and " + _guiMs.ToString("0.0") + " ms in OnGUI before it (" + (gc - _gcSeen) + " garbage collection(s) since the last line).");
                _gcSeen = gc;
            }
        }
    }
}
