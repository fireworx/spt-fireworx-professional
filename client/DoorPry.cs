using System;
using EFT;
using EFT.Interactive;
using UnityEngine;

namespace Professional;

/// <summary>
/// A breach door from the wrong side is pried open with a crowbar (author 2026-12-13: "when I carry the crowbar I can unlock the door on the wrong side for opening, 15 s"): the door offers
/// "Pry open" instead of the hidden breach when the Freeman crowbar is carried (also on its sheath). It takes 15 s with a bar; walking away (more than 1.5 m) stops it; at the end the door is
/// unlocked and opens as usual.
/// </summary>
internal static class DoorPry
{
    internal const string Crowbar = "5c07df7f0db834001b73588a";
    private const float Seconds = 15f;
    private static Door _door;
    private static Vector3 _from;
    private static float _start;
    private static GUIStyle _style;
    private static Texture2D _white;

    internal static bool Carries(Player player)
    {
        try
        {
            return player != null && LocalTrade.CarriedItems(player).Exists(i => i.TemplateId.ToString() == Crowbar);
        }
        catch (Exception)
        {
            return false;
        }
    }

    internal static void Begin(Door door, Player player)
    {
        if (door == null || player == null || _door != null)
        {
            return;
        }

        if (door.DoorState != EDoorState.Locked)
        {
            Plugin.Log("TEST door pry: " + door.name + " is " + door.DoorState + ", not locked: nothing to pry.");
            return;
        }

        _door = door;
        _from = player.Transform.position;
        _start = Time.time;
        Plugin.Log("TEST door pry: " + door.name + " (id " + door.Id + ") is pried open with the crowbar from the wrong side, " + Seconds + " s - ok.");
    }

    internal static void Tick()
    {
        if (_door == null)
        {
            return;
        }

        var player = GamePlayerOwner.MyPlayer;
        if (player == null || !Plugin.IsInRaid() || _door.DoorState != EDoorState.Locked)
        {
            Plugin.Log("TEST door pry: stopped, the door is " + _door.DoorState + " now (not locked).");
            _door = null;
            return;
        }

        if (Vector3.Distance(player.Transform.position, _from) > 1.5f || !player.HealthController.IsAlive)
        {
            NotificationGate.Warn("Prying stopped.");
            Plugin.Log("TEST door pry: stopped, you walked away - ok.");
            _door = null;
            return;
        }

        if (Time.time - _start < Seconds)
        {
            return;
        }

        var door = _door;
        _door = null;
        try
        {
            door.Unlock();
            NotificationGate.Message("The door is pried open.");
            Plugin.Log("TEST door pry: " + door.name + " unlocked (state " + door.DoorState + ") - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Door pry: " + e.Message);
        }
    }

    internal static void Draw()
    {
        if (_door == null)
        {
            return;
        }

        var width = 320f;
        var x = (Screen.width - width) / 2f;
        var y = Screen.height * 0.72f;
        _style ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 18, fontStyle = FontStyle.Bold };
        _white ??= Texture2D.whiteTexture;
        GUI.color = Color.black;
        GUI.Label(new Rect(x + 1, y + 1, width, 28), "Prying the door open...", _style);
        GUI.color = Color.white;
        GUI.Label(new Rect(x, y, width, 28), "Prying the door open...", _style);
        GUI.color = new Color(0f, 0f, 0f, 0.6f);
        GUI.DrawTexture(new Rect(x, y + 30, width, 8), _white);
        GUI.color = new Color(0.9f, 0.75f, 0.2f, 0.95f);
        GUI.DrawTexture(new Rect(x, y + 30, width * Mathf.Clamp01((Time.time - _start) / Seconds), 8), _white);
        GUI.color = Color.white;
    }
}
