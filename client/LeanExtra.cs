using System;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// Leaning further (author 2026-12-14, experimental, setting "Lean Degrees" 0 = the game's lean): the lean (Q/E) is an animation with fixed steps (tilt -5 to 5), it cannot go past its
/// last frame. The own player is turned on further around the direction the body faces, the pivot is the lower spine: at a full lean the rest up to the set angle, in between in part.
/// The angle of the game's own full lean is measured (head over pelvis) and taken off, so the setting is the whole lean.
/// Done in Unity's call right before the picture is drawn (Application.onBeforeRender), after every update and animation: a patch on the player's LateUpdate was never reached on 5.0
/// (the game calls its player updates from its own code). Turned are: the lower spine (the body), the camera, the weapon with the arms of the first person view (its own root), and
/// the camera of a scope (it draws the picture in the glass, set by the game at the lens before this). The game set each of them before this call; when it did not set one again
/// by the next frame, the last turn is taken back first, so nothing adds up.
/// </summary>
internal static class LeanExtra
{
    private static float _gameFull = 15f;
    private static bool _measured, _installed;
    private static string _told;

    /// <summary>One part that is turned by hand, with what is needed to take the turn back.</summary>
    private sealed class Turned
    {
        private readonly string _what;
        private Transform _part;
        private Vector3 _positionBefore, _positionSet;
        private Quaternion _rotationBefore, _rotationSet;
        private bool _turned, _told;

        public Turned(string what) => _what = what;

        /// <summary>The game did not set the part again since the last turn: back to where it was, so the turns do not add up.</summary>
        public void Undo()
        {
            if (_turned && _part != null && (_part.position - _positionSet).sqrMagnitude < 1e-8f && Quaternion.Angle(_part.rotation, _rotationSet) < 0.01f)
            {
                _part.position = _positionBefore;
                _part.rotation = _rotationBefore;
            }

            _turned = false;
        }

        /// <summary>Turns the part around the pivot; a part that hangs on one already turned goes with it by itself and is left alone.</summary>
        public void Turn(Transform part, Vector3 pivot, Quaternion turn, params Transform[] turnedAlready)
        {
            if (part == null)
            {
                return;
            }

            foreach (var other in turnedAlready)
            {
                if (other != null && part != other && part.IsChildOf(other))
                {
                    if (!_told)
                    {
                        _told = true;
                        Plugin.Log("TEST lean: the " + _what + " '" + part.name + "' hangs on '" + other.name + "', it goes with it by itself.");
                    }

                    return;
                }
            }

            _part = part;
            _positionBefore = part.position;
            _rotationBefore = part.rotation;
            part.position = pivot + turn * (part.position - pivot);
            part.rotation = turn * part.rotation;
            _positionSet = part.position;
            _rotationSet = part.rotation;
            _turned = true;
            if (!_told)
            {
                _told = true;
                Plugin.Log("TEST lean: the " + _what + " '" + part.name + "' goes with the lean (turned by hand around the spine).");
            }
        }
    }

    private static readonly Turned Spine = new Turned("spine");
    private static readonly Turned View = new Turned("camera");
    private static readonly Turned Weapon = new Turned("weapon root");
    private static readonly Turned Scope = new Turned("scope camera");

    internal static void Install()
    {
        if (_installed)
        {
            return;
        }

        _installed = true;
        Application.onBeforeRender += new Action(BeforeRender);
        Plugin.Log("Lean: hooked into the call before drawing.");
    }

    private static Transform ScopeCamera()
    {
        try
        {
            var camera = EFT.CameraControl.CameraManager.Instance?.OpticCameraManager?.Camera;
            return camera != null && camera.isActiveAndEnabled ? camera.transform : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void BeforeRender()
    {
        try
        {
            Spine.Undo();
            View.Undo();
            Weapon.Undo();
            Scope.Undo();
            var target = Plugin.LeanDegrees;
            if (target <= 0 || !Plugin.IsInRaid())
            {
                return;
            }

            var player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (player == null || !player.IsYourPlayer || player.HealthController == null || !player.HealthController.IsAlive)
            {
                return;
            }

            var tilt = player.MovementContext?.Tilt ?? 0f;
            if (Mathf.Abs(tilt) < 0.05f)
            {
                return;
            }

            var bones = player.PlayerBones;
            var spine = bones?.Spine1;
            var head = bones?.Head?.Original;
            var pelvis = bones?.Pelvis?.Original;
            if (spine == null || head == null || pelvis == null)
            {
                return;
            }

            var body = player.Transform.Original;
            var up = head.position - pelvis.position;
            var side = Vector3.Dot(up, body.right);
            var lean = Mathf.Atan2(Mathf.Abs(side), Mathf.Max(0.01f, Vector3.Dot(up, body.up))) * Mathf.Rad2Deg;
            var full = Mathf.Abs(tilt) / 5f;
            if (full >= 0.98f)
            {
                _gameFull = _measured ? Mathf.Lerp(_gameFull, lean, 0.05f) : lean; // the game's own full lean, measured
                _measured = true;
            }

            var extra = full * Mathf.Max(0f, target - _gameFull);
            if (extra <= 0.01f)
            {
                return;
            }

            // the top goes further to the side it leans to (a positive turn around the facing direction takes the top to the left)
            var toRight = Mathf.Abs(side) > 0.005f ? side > 0f : tilt > 0f;
            var turn = Quaternion.AngleAxis(toRight ? -extra : extra, body.forward);
            var pivot = spine.position;
            var view = Camera.main != null ? Camera.main.transform : null;
            var weapon = bones.WeaponRoot?.Original;
            Spine.Turn(spine, pivot, turn);
            View.Turn(view, pivot, turn, spine);
            Weapon.Turn(weapon, pivot, turn, spine, view);
            Scope.Turn(ScopeCamera(), pivot, turn, spine, view, weapon);

            var text = target + " / " + (toRight ? "right" : "left");
            if (full >= 0.98f && text != _told)
            {
                _told = text;
                Plugin.Log("TEST lean: full lean " + (toRight ? "right" : "left") + " goes to " + target + " degrees (the game's own about " + Mathf.RoundToInt(_gameFull) + ", " + extra.ToString("0") + " added) - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Lean: " + e.Message);
        }
    }
}
