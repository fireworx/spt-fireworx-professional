using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;
using UnityEngine;

namespace Professional;

/// <summary>
/// The gym from inside a raid, without the mini game: one button per skill, a training takes one hour. The clock of the raid
/// moves on, energy and hydration drop, Strength or Endurance gain a few points (up to a level cap) and the legs ache for a
/// while (a pain effect, "sore muscles"). The server lets the hideout run for the hour.
/// </summary>
public static class GymWindow
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    // both in game hours, kept in BepInEx\config\FireWorx-PRO.gym.txt; they run down with the clock of the raid
    private static float _cooldown;
    private static float _sore;
    private static bool _loaded;
    private static DateTime? _last;
    private static float _next;
    private static object _acheOwner;
    private static object _acheFailed;

    private static bool _dirty;
    private static float _nextSave;

    // the state lives on the server, per profile (gym/<profile id>.json in the mod folder); the client counts the hours down
    private static void Load0()
    {
        if (_loaded)
        {
            return;
        }

        _loaded = true;
        try
        {
            var reply = JObject.Parse(RequestHandler.PostJson("/pro/gym/info", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                _loaded = false; // no profile yet (main menu at the start): ask again later, do not take the zeros
                return;
            }

            _cooldown = (float?)reply["Cooldown"] ?? 0f;
            _sore = (float?)reply["Sore"] ?? 0f;
            Plugin.Log("Gym: state from the server, next training in " + Math.Round(_cooldown, 1) + " h, sore for " + Math.Round(_sore, 1) + " h.");
        }
        catch (Exception e)
        {
            _loaded = false;
            Plugin.LogError("Could not read the gym state from the server: " + e.Message);
        }
    }

    private static void Save(bool now = true)
    {
        _dirty = true;
        if (!now && Time.realtimeSinceStartup < _nextSave)
        {
            return;
        }

        _nextSave = Time.realtimeSinceStartup + 30f;
        try
        {
            RequestHandler.PostJson("/pro/gym/state", Newtonsoft.Json.JsonConvert.SerializeObject(new { Cooldown = _cooldown, Sore = _sore }));
            _dirty = false;
        }
        catch (Exception e)
        {
            Plugin.LogError("Could not send the gym state to the server: " + e.Message);
        }
    }

    /// <summary>Game hours until the next training (0 = now).</summary>

    internal static float CooldownHours

    {

        get

        {

            Load0();

            return _cooldown;

        }

    }


    /// <summary>
    /// Every frame (cheap): while a raid runs, the game hours that pass (also jumps by sleeping) run the cooldown and the soreness
    /// down; the pain on the legs is put on once per raid while there is soreness, and taken off when it is over.
    /// </summary>
    public static void Tick()
    {
        if (Time.realtimeSinceStartup < _next)
        {
            return;
        }

        _next = Time.realtimeSinceStartup + 3f;
        try
        {
            var now = RaidClock.Now();
            if (!now.HasValue)
            {
                if (_dirty)
                {
                    Save();
                }

                _last = null;
                _acheOwner = null;
                return;
            }

            if (_last.HasValue)
            {
                var hours = (float)(now.Value - _last.Value).TotalHours;
                if (hours > 0f && hours < 30f && (_cooldown > 0f || _sore > 0f))
                {
                    _cooldown = Math.Max(0f, _cooldown - hours);
                    _sore = Math.Max(0f, _sore - hours);
                    Save(false);
                }
            }

            Load0();
            _last = now;
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return;
            }

            if (_sore > 0f && !Il2.Same(_acheOwner, player) && !Il2.Same(_acheFailed, player))
            {
                if (Ache(player, _sore))
                {
                    _acheOwner = player;
                }
                else
                {
                    _acheFailed = player; // one error per raid, not one every few seconds
                }
            }
            else if (_sore <= 0f && _acheOwner != null)
            {
                Heal();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Gym tick failed: " + e.Message);
        }
    }

    private static void Heal()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var controller = player?.ActiveHealthController;
            var effect = controller == null ? null : Find(controller, "IMusclePain");
            if (effect != null)
            {
                var type = effect.GetType();
                var force = type.GetMethod("ForceRemove", Any);
                if (force != null)
                {
                    force.Invoke(effect, null);
                }
                else
                {
                    type.GetMethod("AddWorkTime", Any)?.Invoke(effect, new object[] { 0f, true });
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Gym: could not take the sore muscles off: " + (e.InnerException ?? e).Message);
        }

        _acheOwner = null;
        Plugin.Log("Gym: the sore muscles are over.");
    }

    private static Type HealthType(string name)
    {
        return typeof(Player).Assembly.GetTypes().FirstOrDefault(t => t.Name == name);
    }

    private static object Find(object controller, string interfaceName)
    {
        var type = HealthType(interfaceName);
        if (type == null)
        {
            return null;
        }

        for (var t = controller.GetType(); t != null; t = t.BaseType)
        {
            foreach (var m in t.GetMethods(Any | BindingFlags.DeclaredOnly))
            {
                if (m.Name == "FindActiveEffect" && m.IsGenericMethodDefinition && m.GetParameters().Length >= 1 && m.GetParameters().Length <= 2)
                {
                    try
                    {
                        var args = m.GetParameters().Select(p => Type.Missing).ToArray();
                        return m.MakeGenericMethod(type).Invoke(controller, BindingFlags.OptionalParamBinding, null, args, null);
                    }
                    catch
                    {
                        // another constraint or shape: try the next one
                    }
                }
            }
        }

        return null;
    }

    private static bool Has(object controller, string interfaceName) => Find(controller, interfaceName) != null;

    /// <summary>Why the body is not fit for a training, or null.</summary>
    private static string Unfit(Player player)
    {
        var controller = player.ActiveHealthController;
        if (controller == null)
        {
            return null;
        }

        if (Has(controller, "IBleeding"))
        {
            return "you are bleeding";
        }

        if (Has(controller, "IFracture"))
        {
            return "you have a fracture";
        }

        if (Has(controller, "IDehydration"))
        {
            return "you are thirsty";
        }

        if (Has(controller, "IExhaustion"))
        {
            return "you are hungry";
        }

        if (Has(controller, "IPain"))
        {
            return "you are in pain";
        }

        var destroyed = controller.GetType().GetMethod("IsBodyPartDestroyed", new[] { typeof(EBodyPart) });
        if (destroyed != null)
        {
            foreach (var part in new[] { EBodyPart.Head, EBodyPart.Chest, EBodyPart.Stomach, EBodyPart.LeftArm, EBodyPart.RightArm, EBodyPart.LeftLeg, EBodyPart.RightLeg })
            {
                if ((bool)destroyed.Invoke(controller, new object[] { part }))
                {
                    return "a body part is blacked out";
                }
            }
        }

        return null;
    }

    internal static string Days(float hours) => hours >= 24f ? Math.Round(hours / 24f, 1) + " days" : Math.Ceiling(hours) + " hours";

    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("GYM", "GYM", "TRAIN", groups, Load, false);
    }

    private static object Read(object source, string name)
    {
        if (source == null)
        {
            return null;
        }

        var type = source.GetType();
        return type.GetProperty(name)?.GetValue(source) ?? type.GetField(name)?.GetValue(source);
    }

    private static object Skill(Player player, string name) => Read(Read(player.Profile, "Skills"), name);

    private static (float Current, float Max)? Need(Player player, string name)
    {
        try
        {
            var value = Read(player.ActiveHealthController, name) ?? Read(player.HealthController, name);
            var current = Read(value, "Current");
            var max = Read(value, "Maximum");
            return current == null ? null : (Convert.ToSingle(current), max == null ? 100f : Convert.ToSingle(max));
        }
        catch (Exception e)
        {
            Plugin.LogError("Gym: could not read " + name + ": " + e.Message);
            return null;
        }
    }

    private static bool Change(Player player, string method, float delta)
    {
        try
        {
            // SPT 5.0: reflection does not find the methods on the interop type (the log was flooded each frame); the calls are typed
            var controller = player.ActiveHealthController;
            if (controller == null)
            {
                return false;
            }

            switch (method)
            {
                case "ChangeEnergy":
                    controller.ChangeEnergy(delta);
                    return true;
                case "ChangeHydration":
                    controller.ChangeHydration(delta);
                    return true;
                default:
                    Plugin.LogError("Gym: unknown change " + method + ".");
                    return false;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Gym: " + method + " failed: " + (e.InnerException ?? e).Message);
            return false;
        }
    }

    private static float Points(int gymLevel) => gymLevel >= Plugin.GymBonusLevel ? Plugin.GymBonusPoints : Plugin.GymPoints;

    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return null;
            }

            var reply = await ProServer.Ask("/pro/gym/info");
            var level = (int?)reply["Level"] ?? 0;
            var group = new MessagesPanel.Group { Name = "Gym", Key = "gym" };
            if (!((bool?)reply["Ok"] ?? false) || level <= 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "The gym is not built in your hideout yet.", Good = false });
                return new List<MessagesPanel.Group> { group };
            }

            var now = RaidClock.Now();
            var energy = Need(player, "Energy");
            var hydration = Need(player, "Hydration");
            Load0();
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = "Gym level " + level + "   Time " + (now.HasValue ? now.Value.ToString("HH:mm") : "?")
                    + "   Energy " + (energy.HasValue ? Math.Round(energy.Value.Current) + "/" + Math.Round(energy.Value.Max) : "?")
                    + "   Hydration " + (hydration.HasValue ? Math.Round(hydration.Value.Current) + "/" + Math.Round(hydration.Value.Max) : "?")
            });
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = "One training = 1 hour, every " + Plugin.GymCooldownDays + " days. It costs " + Math.Round(Plugin.GymEnergy * Plugin.GymDrainFactor, 1) + " energy and "
                    + Math.Round(Plugin.GymHydration * Plugin.GymDrainFactor, 1) + " hydration, gives " + Points(level) + " skill points (100 = one level, up to level "
                    + Plugin.GymMaxSkill + ") and leaves sore muscles for " + Plugin.GymSoreHours + " hours. Not possible while bleeding, with a fracture, hungry, thirsty, in pain or with a blacked out body part.",
            });
            if (_cooldown > 0f)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "Next training possible in " + Days(_cooldown) + RealTime.Note(_cooldown * 3600d) + (_sore > 0f ? " (sore muscles for " + Days(_sore) + RealTime.Note(_sore * 3600d).Trim().Replace("  ", " ") + ")" : "") + ".", Good = false });
            }
            else
            {
                var unfit = Unfit(player);
                if (unfit != null)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "Not fit for a training: " + unfit + ".", Good = false });
                }
            }

            foreach (var skill in new[] { "Strength", "Endurance" })
            {
                var name = skill;
                var obj = Skill(player, name);
                if (obj == null)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = name + ": the skill is not available.", Good = false });
                    continue;
                }

                var current = Convert.ToSingle(Read(obj, "Current") ?? 0f);
                var skillLevel = (int)(current / 100f);
                var capped = skillLevel >= Plugin.GymMaxSkill;
                group.Rows.Add(new MessagesPanel.Row
                {
                    Label = name + ": level " + skillLevel + "  (" + Math.Round(current - skillLevel * 100f, 1) + "/100)"
                        + (capped ? "  - the gym trains no further" : ""),
                    Verb = "TRAIN",
                    NoBulk = true,
                    Good = !capped,
                    Act = () => Train(name, level)
                });
            }

            return new List<MessagesPanel.Group> { group };
        }
        catch (Exception e)
        {
            Plugin.LogError("Reading the gym failed: " + e);
            NotificationGate.Warn("Could not read the gym, see log.");
            return null;
        }
    }

    /// <summary>
    /// A float or no value for a parameter of the game: on 5.0 it is an Il2CppSystem.Nullable (a System float? could not be converted, the sore muscles failed);
    /// on 4.1.6 a normal float?.
    /// </summary>
    private static object Optional(Type type, float? value)
    {
        if (type.IsGenericType && type.FullName != null && type.FullName.StartsWith("Il2CppSystem.Nullable"))
        {
            return value.HasValue ? Activator.CreateInstance(type, value.Value) : Activator.CreateInstance(type);
        }

        return value;
    }

    /// <summary>The game's own muscle pain effect (MildMusclePain / SevereMusclePain) for the given game hours, by AddEffect&lt;T&gt; (reflection).</summary>
    private static bool Ache(Player player, float gameHours)
    {
        try
        {
            var controller = player.ActiveHealthController;
            if (controller == null)
            {
                return false;
            }

            if (Has(controller, "IMusclePain"))
            {
                return true; // already on (the game keeps it in the profile)
            }

            var name = Plugin.GymSevere ? "SevereMusclePain" : "MildMusclePain";
            Type pain = null;
            for (var t = controller.GetType(); t != null && pain == null; t = t.BaseType)
            {
                pain = t.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(n => n.Name == name);
            }

            if (pain == null)
            {
                Plugin.LogError("Gym: no " + name + " effect type found.");
                return false;
            }

            MethodInfo add = null;
            for (var t = controller.GetType(); t != null && add == null; t = t.BaseType)
            {
                add = t.GetMethods(Any).FirstOrDefault(m => m.Name == "AddEffect" && m.IsGenericMethodDefinition && m.GetParameters().Length >= 5 && m.GetParameters()[0].ParameterType == typeof(EBodyPart));
            }

            if (add == null)
            {
                Plugin.LogError("Gym: no AddEffect<T> found on the health controller.");
                return false;
            }

            // the effect runs in real seconds, the soreness is counted in game hours
            var seconds = Math.Max(5f, gameHours * 3600f / Math.Max(1f, RaidClock.Factor() ?? 1f));
            // (bodyPart, delay, work, residue, strength [, initCallback]): the callback stays null
            var parameters = add.GetParameters();
            var args = new object[parameters.Length];
            args[0] = EBodyPart.Chest; // Common is no body part of the health controller (KeyNotFound)
            args[1] = Optional(parameters[1].ParameterType, null);
            args[2] = Optional(parameters[2].ParameterType, seconds);
            args[3] = Optional(parameters[3].ParameterType, 5f);
            args[4] = Optional(parameters[4].ParameterType, 1f);
            add.MakeGenericMethod(pain).Invoke(controller, args);
            Plugin.Log("Gym: " + name + " for " + Math.Round(gameHours, 1) + " game hours (" + Math.Round(seconds) + " real seconds).");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Gym: the sore muscles failed: " + (e.InnerException ?? e));
            return false;
        }
    }

    private static async Task<bool> Train(string skillName, int gymLevel)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var skill = player == null ? null : Skill(player, skillName);
            if (skill == null)
            {
                return false;
            }

            Load0();
            if (_cooldown > 0f)
            {
                NotificationGate.Warn("The next training is possible in " + Days(_cooldown) + ".");
                return false;
            }

            var unfit = Unfit(player);
            if (unfit != null)
            {
                NotificationGate.Warn("No training: " + unfit + ".");
                return false;
            }

            var energyCost = Plugin.GymEnergy * Plugin.GymDrainFactor;
            var hydrationCost = Plugin.GymHydration * Plugin.GymDrainFactor;
            var energy = Need(player, "Energy");
            var hydration = Need(player, "Hydration");
            if ((energy.HasValue && energy.Value.Current < energyCost + 5f) || (hydration.HasValue && hydration.Value.Current < hydrationCost + 5f))
            {
                NotificationGate.Warn("You are too exhausted or thirsty to train.");
                return false;
            }

            var current = Convert.ToSingle(Read(skill, "Current") ?? 0f);
            if ((int)(current / 100f) >= Plugin.GymMaxSkill)
            {
                NotificationGate.Warn("The gym trains " + skillName + " only up to level " + Plugin.GymMaxSkill + ".");
                return false;
            }

            var reply = await ProServer.Ask("/pro/gym/train");
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Gym failed: " + reply["Error"]);
                NotificationGate.Warn("Could not train: " + reply["Error"]);
                return false;
            }

            RaidClock.Skip(1.0);
            var notes = new List<string>();
            if (energyCost > 0f && Change(player, "ChangeEnergy", -energyCost))
            {
                notes.Add("energy -" + Math.Round(energyCost, 1));
            }

            if (hydrationCost > 0f && Change(player, "ChangeHydration", -hydrationCost))
            {
                notes.Add("hydration -" + Math.Round(hydrationCost, 1));
            }

            var gain = Points(gymLevel);
            var set = skill.GetType().GetMethod("SetCurrent", new[] { typeof(float), typeof(bool) });
            if (set == null)
            {
                Plugin.LogError("Gym: no SetCurrent(float, bool) on the skill.");
            }
            else
            {
                set.Invoke(skill, new object[] { current + gain, false });
                notes.Add(skillName + " +" + gain);
            }

            _cooldown = Plugin.GymCooldownDays * 24f;
            _sore = Plugin.GymSoreHours;
            Save();
            if (_sore > 0f && Ache(player, _sore))
            {
                _acheOwner = player;
                notes.Add("sore muscles for " + Plugin.GymSoreHours + " hours");
            }

            _last = RaidClock.Now(); // the hour of the training is not counted a second time by the tick

            Plugin.Log("Gym: trained " + skillName + " (" + current + " -> " + Read(skill, "Current") + "; " + string.Join(", ", notes) + ").");
            NotificationGate.Message("You trained " + skillName + " for an hour (" + string.Join(", ", notes) + ").");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Training failed: " + e);
            NotificationGate.Warn("Could not train, see log.");
            return false;
        }
    }
}
