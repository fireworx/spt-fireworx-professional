using System;
using System.Threading.Tasks;
using EFT;
using Comfort.Common;
using UnityEngine;

namespace Professional;

/// <summary>
/// The black screen around the "death" of the softcore mode (author 2026-11-24): fade to black, "You went down." for 2 seconds, then the move to the hideout under
/// the black screen (a teleport on this map, a transit to another one); "You wake up in the hideout." stays on the black screen until the player stands there
/// (2 seconds after the arrival, in the new raid after a transit), then it fades out. Drawn with OnGUI, the plugin lives on across the raids, so the screen
/// stays black over the transit. The player's input is locked while the screen is not clear.
/// </summary>
internal static class DeathFade
{
    private enum Phase { None, FadeIn, Down, Moving, Wake, Transit, FadeOut, Choice }

    private const float FadeInSeconds = 1f;
    private const float DownSeconds = 2f;
    private const float WakeSeconds = 2f;
    private const float FadeOutSeconds = 1.5f;

    private static Phase _phase = Phase.None;
    private static float _alpha, _until, _arrivedAt;
    private static string _text;
    private static Func<Task<string>> _move;
    private static string _targetMap;

    internal static bool Active => _phase != Phase.None;

    private static TaskCompletionSource<bool> _choice;
    private static string _choiceA, _choiceB;

    /// <summary>
    /// The screen goes black and asks (author 2026-12-13: a defibrillator you carry or the hideout); true for the first answer. The death goes on with <see cref="Start"/> (the second)
    /// or <see cref="WakeHere"/> (the first).
    /// </summary>
    internal static Task<bool> Ask(string text, string first, string second)
    {
        _choice = new TaskCompletionSource<bool>();
        _choiceA = first;
        _choiceB = second;
        _text = text;
        _alpha = Mathf.Max(_alpha, 0.01f);
        _phase = Phase.Choice;
        MessagesPanel.LockInput(true);
        return _choice.Task;
    }

    /// <summary>After the choice: no move, the player wakes where he is now (moved by the caller), the text is shown and the screen clears.</summary>
    internal static void WakeHere(string text)
    {
        _text = text;
        _alpha = 1f;
        _phase = Phase.Wake;
        _until = Time.unscaledTime + WakeSeconds;
    }

    private static void Choose(bool first)
    {
        var choice = _choice;
        _choice = null;
        _phase = Phase.Moving; // nothing runs until the caller goes on
        Plugin.Log("TEST death choice: " + (first ? _choiceA : _choiceB) + " - ok.");
        choice?.TrySetResult(first);
    }

    /// <param name="move">The move to the hideout; returns the map of a transit that was started, or null when the player was moved on this map (or not at all).</param>
    internal static void Start(Func<Task<string>> move)
    {
        if (Active && _phase != Phase.Moving)
        {
            return;
        }

        _move = move;
        _phase = Phase.FadeIn;
        _text = null;
        _alpha = 0f;
        MessagesPanel.LockInput(true);
    }

    internal static void Tick()
    {
        if (_phase == Phase.None)
        {
            return;
        }

        var dt = Time.unscaledDeltaTime;
        switch (_phase)
        {
            case Phase.FadeIn:
                _alpha = Mathf.Min(1f, _alpha + dt / FadeInSeconds);
                if (_alpha >= 1f)
                {
                    _phase = Phase.Down;
                    _text = "You went down.";
                    _until = Time.unscaledTime + DownSeconds;
                }

                break;
            case Phase.Down:
                if (Time.unscaledTime >= _until)
                {
                    _phase = Phase.Moving;
                    _text = null;
                    RunMove();
                }

                break;
            case Phase.Wake:
                if (Time.unscaledTime >= _until)
                {
                    _phase = Phase.FadeOut;
                    _text = null;
                }

                break;
            case Phase.Transit:
                WaitForArrival();
                break;
            case Phase.Choice:
                _alpha = Mathf.Min(1f, _alpha + dt / FadeInSeconds);
                Cursor.visible = true;
                Cursor.lockState = CursorLockMode.None;
                if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1))
                {
                    Choose(true);
                }
                else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2))
                {
                    Choose(false);
                }

                break;
            case Phase.FadeOut:
                _alpha = Mathf.Max(0f, _alpha - dt / FadeOutSeconds);
                if (_alpha <= 0f)
                {
                    Finish();
                }

                break;
        }
    }

    private static async void RunMove()
    {
        try
        {
            _targetMap = await _move();
        }
        catch (Exception e)
        {
            Plugin.LogError("Death fade: the move failed: " + e.Message);
            _targetMap = null;
        }

        _text = "You wake up in the hideout.";
        if (_targetMap == null)
        {
            _phase = Phase.Wake;
            _until = Time.unscaledTime + WakeSeconds;
        }
        else
        {
            _phase = Phase.Transit;
            _arrivedAt = 0f;
            _until = Time.unscaledTime + 300f; // the longest wait for the new raid
        }
    }

    /// <summary>After a transit: the new raid on the target map, the player in it, and the spawn settled (2 s).</summary>
    private static void WaitForArrival()
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        if (Time.unscaledTime > _until)
        {
            Plugin.Log("Death fade: no arrival on " + _targetMap + " seen within 5 minutes, the screen is cleared.");
            _phase = Phase.FadeOut;
            _text = null;
            return;
        }

        if (player == null || !Plugin.IsInRaid() || FastTravel.CurrentMap() != _targetMap)
        {
            _arrivedAt = 0f;
            return;
        }

        if (_arrivedAt == 0f)
        {
            _arrivedAt = Time.unscaledTime;
        }

        if (Time.unscaledTime - _arrivedAt >= 2f + WakeSeconds)
        {
            _phase = Phase.FadeOut;
            _text = null;
        }
    }

    private static void Finish()
    {
        _phase = Phase.None;
        _text = null;
        _move = null;
        MessagesPanel.LockInput(false);
        if (!string.IsNullOrEmpty(DeathRevive.LostNote))
        {
            NotificationGate.Warn(DeathRevive.LostNote);
            DeathRevive.LostNote = null;
        }
    }

    /// <summary>Called from OnGUI after everything else.</summary>
    internal static void Draw()
    {
        // the transit of a death has the briefing with the loading status: it must be seen, not the black of the fade over it (author 2026-12-05)
        if (_phase == Phase.None || _alpha <= 0f || TransitNotice.Active)
        {
            return;
        }

        var depth = GUI.depth;
        GUI.depth = -10000;
        var previous = GUI.color;
        GUI.color = new Color(0f, 0f, 0f, _alpha);
        GUI.DrawTexture(new Rect(0f, 0f, Screen.width, Screen.height), Texture2D.whiteTexture);
        if (!string.IsNullOrEmpty(_text))
        {
            var style = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = Mathf.Max(24, Screen.height / 22), fontStyle = FontStyle.Bold };
            GUI.color = new Color(1f, 1f, 1f, _alpha);
            GUI.Label(new Rect(0f, 0f, Screen.width, _phase == Phase.Choice ? Screen.height * 0.8f : Screen.height), _text, style);
        }

        if (_phase == Phase.Choice && _choice != null)
        {
            var size = new Vector2(Mathf.Max(380f, Screen.width / 4.5f), Mathf.Max(56f, Screen.height / 16f));
            var y = Screen.height * 0.55f;
            var button = new GUIStyle(GUI.skin.button) { fontSize = Mathf.Max(18, Screen.height / 45), fontStyle = FontStyle.Bold };
            GUI.color = new Color(1f, 1f, 1f, _alpha);
            if (GUI.Button(new Rect(Screen.width / 2f - size.x - 20f, y, size.x, size.y), "1   " + _choiceA, button))
            {
                Choose(true);
            }

            if (GUI.Button(new Rect(Screen.width / 2f + 20f, y, size.x, size.y), "2   " + _choiceB, button))
            {
                Choose(false);
            }
        }

        GUI.color = previous;
        GUI.depth = depth;
    }
}