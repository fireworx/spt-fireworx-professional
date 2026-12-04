using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// Regeneration of the hideout (TODO 19, plan in notes/PLAN-Regeneration.md): the player stays in the raid, so what the real hideout does is rebuilt here. While he stands in a hideout zone,
/// health, energy and hydration come back by the bonuses of the built stations (rates per hour of game time from the server), and a blacked-out body part is restored after a minimum time
/// there. Sleeping credits the hours slept. Health goes to the parts in the order head, chest, stomach, legs, arms; blacked-out parts come back in the order stomach, legs, arms.
/// </summary>
internal static class HideoutRegen
{
    private static readonly EBodyPart[] HealOrder = { EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftLeg, EBodyPart.RightLeg, EBodyPart.LeftArm, EBodyPart.RightArm };
    private static readonly EBodyPart[] BlackOrder = { EBodyPart.Stomach, EBodyPart.LeftLeg, EBodyPart.RightLeg, EBodyPart.LeftArm, EBodyPart.RightArm };

    /// <summary>The regeneration of the zone as the window shows it (rates per hour, the wait for a blacked-out part); false outside a hideout zone or before the rates are known.</summary>
    internal static bool Shows => _wasIn && _known && Plugin.RegenOn;
    internal static double HealthPerHour => _health * Plugin.RegenFactor / 100.0;
    internal static double EnergyPerHour => _energy * Plugin.RegenFactor / 100.0;
    internal static double HydrationPerHour => _hydration * Plugin.RegenFactor / 100.0;
    internal static double BlackWaitLeft => Math.Max(0d, Plugin.RegenBlackHours - _black);
    internal static EBodyPart[] HealOrderOf => HealOrder;
    internal static EBodyPart[] BlackOrderOf => BlackOrder;

    private static double _health, _energy, _hydration;
    private static bool _known, _loading, _wasIn;
    private static int _version = -1;
    private static float _last, _logAt;
    private static double _black;
    private static double _gained;

    internal static void Tick()
    {
        var now = Time.unscaledTime;
        var player = GamePlayerOwner.MyPlayer;
        var inZone = Plugin.RegenOn && player != null && player.HealthController != null && player.HealthController.IsAlive && ZoneService.PlayerInHideoutZone(player);
        if (!inZone)
        {
            if (_wasIn)
            {
                _wasIn = false;
                _black = 0d; // leaving the zone: the wait for a blacked-out part starts again
                Plugin.Log("TEST hideout regeneration: left the zone, gained " + Math.Round(_gained, 1) + " in all - ok.");
                _gained = 0d;
            }

            return;
        }

        if (!_wasIn)
        {
            _wasIn = true;
            _last = now;
            _version = -1;
        }

        if (!_loading && (!_known || _version != StationLevels.Version))
        {
            Load();
        }

        var factor = RaidClock.Factor();
        var delta = now - _last;
        _last = now;
        if (!_known || factor == null || delta <= 0f || delta > 5f)
        {
            return;
        }

        var hours = delta * factor.Value / 3600.0;
        Apply(player, hours, false);

        // the generator uses fuel while stations with power run: the time in the zone goes to the server every 30 s, the new rates come back (author 2026-11-28)
        _powerSeconds += delta;
        if (_powerSeconds >= 30f && !_loading)
        {
            var seconds = _powerSeconds;
            _powerSeconds = 0f;
            Drain(seconds);
        }
        if (now > _logAt)
        {
            _logAt = now + 30f;
            Plugin.Log("TEST hideout regeneration: in the zone, rates per hour health " + _health + ", energy " + _energy + ", hydration " + _hydration + " (black wait " + Math.Round(_black, 2) + " h) - ok.");
        }
    }

    private static float _powerSeconds;

    private static async void Drain(double seconds)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/hideout/power", "{\"Seconds\":" + seconds.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}"));
            if ((bool?)reply["Ok"] ?? false)
            {
                _health = (double?)reply["Health"] ?? 0d;
                _energy = (double?)reply["Energy"] ?? 0d;
                _hydration = (double?)reply["Hydration"] ?? 0d;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout power report: " + e.Message);
        }
    }

    private static async void Load()
    {
        _loading = true;
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/hideout/regen", "{}"));
            if ((bool?)reply["Ok"] ?? false)
            {
                _health = (double?)reply["Health"] ?? 0d;
                _energy = (double?)reply["Energy"] ?? 0d;
                _hydration = (double?)reply["Hydration"] ?? 0d;
                _known = true;
                _version = StationLevels.Version;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout regeneration: rates: " + e.Message);
            _version = StationLevels.Version; // no endless retry
        }

        _loading = false;
    }

    /// <summary>Sleeping in the hideout: the hours slept count as time in the zone (the rates are loaded fresh).</summary>
    internal static async void Credit(double hours)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (!Plugin.RegenOn || player == null || hours <= 0d)
            {
                return;
            }

            // the hours slept also run the stations: the fuel goes down, the rates come back
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/hideout/power", "{\"Seconds\":" + (hours * 3600d).ToString(System.Globalization.CultureInfo.InvariantCulture) + "}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                return;
            }

            _health = (double?)reply["Health"] ?? 0d;
            _energy = (double?)reply["Energy"] ?? 0d;
            _hydration = (double?)reply["Hydration"] ?? 0d;
            _known = true;
            Apply(player, hours, true);
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout regeneration: credit: " + e.Message);
        }
    }

    private static void Apply(Player player, double hours, bool sleep)
    {
        try
        {
            var scale = hours * Plugin.RegenFactor / 100.0;
            var health = player.ActiveHealthController;
            if (health == null)
            {
                return;
            }

            var notes = new List<string>();
            Need(player, "Energy", "ChangeEnergy", _energy * scale, notes, "energy");
            Need(player, "Hydration", "ChangeHydration", _hydration * scale, notes, "hydration");

            // a blacked-out part: after the minimum time in the zone the next one comes back with 1 HP
            var black = BlackOrder.FirstOrDefault(p => health.IsBodyPartDestroyed(p));
            if (black != default)
            {
                _black += hours;
                var need = Plugin.RegenBlackHours;
                if (_black >= need)
                {
                    _black = need > 0f ? _black - need : 0d;
                    if (health.RestoreBodyPart(black, 0f))
                    {
                        notes.Add(black + " restored");
                        NotificationGate.Message("Your " + black.ToString().ToLowerInvariant() + " is usable again.");
                    }
                }
            }
            else
            {
                _black = 0d;
            }

            // health: the pool of the hour goes to the parts in order
            var pool = (float)(_health * scale);
            var healed = 0f;
            foreach (var part in HealOrder)
            {
                if (pool <= 0.0001f)
                {
                    break;
                }

                if (health.IsBodyPartDestroyed(part))
                {
                    continue;
                }

                var hp = health.GetBodyPartHealth(part);
                var room = hp.Maximum - hp.Current;
                if (room <= 0.0001f)
                {
                    continue;
                }

                var add = Mathf.Min(room, pool);
                health.ChangeHealth(part, add, DamageHelper.Existence);
                pool -= add;
                healed += add;
            }

            if (healed > 0f)
            {
                notes.Add("health +" + Math.Round(healed, 1));
            }

            _gained += healed;
            if (sleep)
            {
                Plugin.Log("TEST hideout regeneration: slept " + Math.Round(hours, 1) + " h, " + (notes.Count > 0 ? string.Join(", ", notes) : "nothing to regenerate") + " - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout regeneration: " + e);
        }
    }

    private static void Need(Player player, string name, string method, double amount, List<string> notes, string label)
    {
        if (amount <= 0d)
        {
            return;
        }

        var value = RestWindow.Need(player, name);
        if (!value.HasValue)
        {
            return;
        }

        var add = (float)Math.Min(amount, Math.Max(0f, value.Value.Max - value.Value.Current));
        if (add > 0.0001f && RestWindow.Change(player, method, add))
        {
            notes.Add(label + " +" + Math.Round(add, 1));
            _gained += add;
        }
    }
}
