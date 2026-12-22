using System;
using TMPro;
using UnityEngine;

namespace Professional;

/// <summary>
/// A text of a window that counts down for real (author 2026-11-28): the times of the hideout (productions, the cultist circle) were written once when the window was built and then stood still.
/// The text asks its function four times a second, so the seconds run while the window is open.
/// </summary>
internal sealed class LiveText : MonoBehaviour
{
    public LiveText(System.IntPtr pointer) : base(pointer)
    {
    }

    private Func<string> _make;
    private TMP_Text _text;
    private float _next;
    private Func<int> _left;
    private Action _done;
    private bool _seen, _fired;
    private float _retryAt;
    private int _retries;

    /// <summary>The text shows what the function says, and again four times a second while it exists.</summary>
    internal static void On(TMP_Text text, Func<string> make, Func<int> left = null, Action done = null)
    {
        if (text == null || make == null)
        {
            return;
        }

        var live = text.gameObject.GetComponent<LiveText>() ?? text.gameObject.AddComponent<LiveText>();
        live._text = text;
        live._make = make;
        live._next = 0f;
        live._left = left;
        live._done = done;
        live._seen = false;
        live._fired = false;
        live._retries = 0;
    }

    /// <summary>The seconds that are left now: the seconds the server said at the moment <paramref name="since"/> (Time.realtimeSinceStartup), minus what has passed.</summary>
    internal static int Left(int seconds, float since) => Mathf.Max(0, seconds - (int)(Time.realtimeSinceStartup - since));

    private void Update()
    {
        if (_text == null || _make == null || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 0.25f;
        // the time is up here but the server may still count a second more (its clock differs): the window asks again every 3 seconds, up to 20 times, until the buttons are drawn anew (the component then goes with them)
        if (_fired && _left != null && _retries < 20 && Time.unscaledTime >= _retryAt)
        {
            _retries++;
            _retryAt = Time.unscaledTime + 3f;
            _done?.Invoke();
        }

        if (_left != null && !_fired)
        {
            var l = _left();
            if (l > 0)
            {
                _seen = true;
            }
            else if (_seen)
            {
                _fired = true; // the time is up: the window reads its state again (the button of a finished production works)
                _retryAt = Time.unscaledTime + 3f;
                _done?.Invoke();
            }
        }

        try
        {
            var value = _make();
            if (value != null && value != _text.text)
            {
                _text.text = value;
            }
        }
        catch (Exception)
        {
            _make = null; // a text that cannot be made stays as it is
        }
    }
}
