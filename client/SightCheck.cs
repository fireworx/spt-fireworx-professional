using System;
using System.Collections.Generic;
using UnityEngine;

namespace Professional;

/// <summary>
/// "Is a wall between the camera and the place" for all markers (author 2026-11-28, the game stuttered): the rays are limited to a few per frame and every answer is kept for a third of a second with a small
/// spread, so they never come all in one frame. A place that has no answer yet counts as hidden until its turn has come; an old answer is used while a new one waits.
/// </summary>
internal static class SightCheck
{
    private const int PerFrame = 3;
    private const float Keep = 0.35f;
    private static readonly Dictionary<string, (float At, bool Blocked)> Answers = new Dictionary<string, (float, bool)>();
    private static int _frame = -1, _used;
    private static int _mask = -1;

    internal static void Clear() => Answers.Clear();

    internal static bool Blocked(string key, Vector3 from, Vector3 to)
    {
        var known = Answers.TryGetValue(key, out var seen);
        if (known && Time.unscaledTime - seen.At < Keep)
        {
            return seen.Blocked;
        }

        if (Time.frameCount != _frame)
        {
            _frame = Time.frameCount;
            _used = 0;
        }

        if (_used >= PerFrame)
        {
            return known ? seen.Blocked : true; // its turn comes in one of the next frames
        }

        _used++;
        if (_mask == -1)
        {
            _mask = LayerMask.GetMask("HighPolyCollider", "LowPolyCollider", "Terrain");
        }

        var blocked = false;
        try
        {
            var way = to - from;
            var length = way.magnitude - 0.9f;
            blocked = _mask != 0 && length > 0.5f && Physics.Raycast(from, way.normalized, length, _mask, QueryTriggerInteraction.Ignore);
        }
        catch (Exception)
        {
            blocked = false;
        }

        // a small spread of the time the answer is kept, so the places do not run out together again
        Answers[key] = (Time.unscaledTime + (key.GetHashCode() & 7) * 0.01f, blocked);
        return blocked;
    }
}
