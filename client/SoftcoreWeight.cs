using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using UnityEngine;

namespace Professional;

/// <summary>
/// Softcore weight (config "Ammo Weight Percent" and "Weight Limit Multiplier"): the weight of ammunition scaled between 0 and 100 percent
/// and the carry limits (overweight limits and inertia limit) multiplied by 1 to 3. The idea follows the mods Ammo Weight Modifier
/// (LumurkFox, MIT) and Multiply Weight Limits (Daedalus, MIT); here the game client changes its own copy of the values, so the
/// settings take effect without the server. Everything is done by name, an unknown name is logged and left alone.
/// </summary>
public static class SoftcoreWeight
{
    private const string AmmoClass = "5485a8684bdc2da71d8b4567";
    private const string AmmoBoxClass = "543be5cb4bdc2deb348b4568";
    private static readonly BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

    private static readonly Dictionary<object, float> OriginalWeights = new Dictionary<object, float>();
    private static readonly Dictionary<string, object> OriginalLimits = new Dictionary<string, object>();
    private static readonly Dictionary<object, int> OriginalStacks = new Dictionary<object, int>();
    private static float _next;
    private static int _appliedStacks = -1;
    private static int _appliedBarter = -1;
    private static int _appliedFood = -1;
    private static int _appliedMed = -1;
    // the classes below the barter item class of the item database (electronics, tools, building material, household goods, jewelry, lubricant, battery, medical supplies, other)
    private static readonly HashSet<string> BarterClasses = new HashSet<string> { "57864a66245977548f04a81f", "57864c322459775490116fbf", "57864bb7245977548b3b66c2", "590c745b86f7743cc433c5f2", "57864e4c24597754843f8723", "57864c8c245977548867e7f1", "57864a3d24597754843f8721", "57864ada245977548638de91", "57864ee62459775490116fc1" };
    private static bool _stacksLogged;
    private const string MoneyClass = "543be5dd4bdc2deb348b4569";
    /// <summary>The size of a stack of roubles, dollars and euros.</summary>
    internal const int MoneyStack = 500000;
    private static int _appliedAmmo = -1;
    private static float _appliedLimit = -1f;
    private static int _appliedDrain = -1;
    private static bool _drainLogged;
    private static bool _ammoLogged;
    private static bool _limitLogged;
    private static bool _searchLogged;
    private static Type _settingsType;

    private static object _factory;
    private static object _stamina;

    /// <summary>Everything is set again at the next Tick (a new character, a new raid: author 2026-11-27).</summary>
    public static void Reset()
    {
        _next = 0f;
        _factory = null;
        _appliedAmmo = -1;
        _appliedStacks = -1;
        _appliedBarter = -1;
        _appliedFood = -1;
        _appliedDrain = -1;
        _appliedLimit = -1f;
        _stamina = null;
    }

    public static void Tick()
    {
        if (UnityEngine.Time.unscaledTime < _next)
        {
            return;
        }

        _next = UnityEngine.Time.unscaledTime + 2f;
        try
        {
            // the game makes a new item factory (with new templates) after a character was created: what was set on the old templates is gone, so it is set again on the new ones
            var factory = Singleton<ItemFactory>.Instance;
            if (factory != null && !ReferenceEquals(factory, _factory))
            {
                if (_factory != null)
                {
                    Plugin.Log("Immersion: the game made new item templates, the ammo stacks and the ammo weight are set again.");
                }

                _factory = factory;
                _appliedAmmo = -1;
                _appliedStacks = -1;
                _appliedBarter = -1;
                _appliedFood = -1;
            }

            if (_appliedAmmo != Plugin.AmmoWeightPercent)
            {
                if (ApplyAmmo(Plugin.AmmoWeightPercent))
                {
                    _appliedAmmo = Plugin.AmmoWeightPercent;
                }
            }

            if (_appliedStacks != Plugin.AmmoStackMultiplier || _appliedBarter != Plugin.BarterStackMultiplier || _appliedFood != Plugin.FoodStackMultiplier || _appliedMed != Plugin.MedicalStackMultiplier)
            {
                if (ApplyStacks(Plugin.AmmoStackMultiplier, Plugin.BarterStackMultiplier))
                {
                    _appliedStacks = Plugin.AmmoStackMultiplier;
                    _appliedBarter = Plugin.BarterStackMultiplier;
                    _appliedFood = Plugin.FoodStackMultiplier;
                    _appliedMed = Plugin.MedicalStackMultiplier;
                }
            }

            // a new stamina settings object (new raid or character): the kept originals belong to the old one, everything is taken and set again
            var settings = FindSettings();
            var stamina = settings == null ? null : Member(settings, "Stamina");
            if (stamina != null && !ReferenceEquals(stamina, _stamina))
            {
                _stamina = stamina;
                OriginalLimits.Clear();
                _appliedDrain = -1;
                _appliedLimit = -1f;
            }

            if (_appliedDrain != Plugin.StaminaDrainPercent)
            {
                if (ApplyDrain(Plugin.StaminaDrainPercent))
                {
                    _appliedDrain = Plugin.StaminaDrainPercent;
                }
            }

            if (Math.Abs(_appliedLimit - Plugin.WeightLimitMultiplier) > 0.001f)
            {
                if (ApplyLimits(Plugin.WeightLimitMultiplier))
                {
                    _appliedLimit = Plugin.WeightLimitMultiplier;
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Immersion weight: " + e.Message);
        }
    }

    private static float Fill(object template, string name)
    {
        var type = template.GetType();
        var value = type.GetField(name, Flags)?.GetValue(template) ?? type.GetProperty(name, Flags)?.GetValue(template);
        return value == null ? 0f : Convert.ToSingle(value);
    }

    /// <summary>The stack size of every ammunition type (not the boxes) multiplied; the original size is kept, so 1 gives it back.</summary>
    private static bool ApplyStacks(int factor, int barterFactor)
    {
        var factory = Singleton<ItemFactory>.Instance;
        if (factory == null)
        {
            return false;
        }

        var sources = factory.GetType().GetProperties(Flags).Select(p => p.GetIndexParameters().Length == 0 ? p.GetValue(factory) : null)
            .Concat(factory.GetType().GetFields(Flags).Select(f => f.GetValue(factory)));
        var count = 0;
        foreach (var source in sources.OfType<IDictionary>())
        {
            foreach (var template in source.Values)
            {
                var type = template?.GetType();
                if (type == null)
                {
                    continue;
                }

                var parent = (type.GetProperty("_parent", Flags) ?? type.GetProperty("ParentId", Flags))?.GetValue(template)?.ToString();
                var isBarter = parent != null && BarterClasses.Contains(parent);
                var isMoney = parent == MoneyClass;
                // food and medicine stack only when they are used up in one go (no fill level)
                var isFood = parent != null && ConsumableStacks.FoodClasses.Contains(parent);
                var isMed = parent != null && ConsumableStacks.MedClasses.Contains(parent);
                if ((isFood && Fill(template, "MaxResource") > 1.01f) || (isMed && Fill(template, "MaxHpResource") > 1.01f))
                {
                    continue;
                }

                if (parent != AmmoClass && !isBarter && !isMoney && !isFood && !isMed)
                {
                    continue;
                }

                var property = type.GetProperty("StackMaxSize", Flags);
                var field = type.GetField("StackMaxSize", Flags);
                var current = property != null ? property.GetValue(template) : field?.GetValue(template);
                if (!(current is int size))
                {
                    continue;
                }

                if (!OriginalStacks.TryGetValue(template, out var original))
                {
                    original = size;
                    OriginalStacks[template] = original;
                }

                var scaled = isMoney ? MoneyStack : Math.Max(1, original * (isBarter ? barterFactor : isFood ? Plugin.FoodStackMultiplier : isMed ? Plugin.MedicalStackMultiplier : factor)); // money stacks are fixed (author 2026-11-27)
                if (property != null && property.CanWrite)
                {
                    property.SetValue(template, scaled);
                }
                else if (field != null)
                {
                    field.SetValue(template, scaled);
                }
                else
                {
                    continue;
                }

                count++;
            }
        }

        if (count == 0)
        {
            return false;
        }

        if (!_stacksLogged || _appliedStacks != factor || _appliedBarter != barterFactor || _appliedFood != Plugin.FoodStackMultiplier || _appliedMed != Plugin.MedicalStackMultiplier)
        {
            _stacksLogged = true;
            Plugin.Log("Immersion stacks: " + count + " ammo and barter templates now stack " + factor + " (ammo) and " + barterFactor + " (barter) times as high; food " + Plugin.FoodStackMultiplier + ", medicine " + Plugin.MedicalStackMultiplier + ".");
        }

        return true;
    }

    private static bool ApplyAmmo(int percent)
    {
        var factory = Singleton<ItemFactory>.Instance;
        if (factory == null)
        {
            return false;
        }

        var sources = factory.GetType().GetProperties(Flags).Select(p => p.GetIndexParameters().Length == 0 ? p.GetValue(factory) : null)
            .Concat(factory.GetType().GetFields(Flags).Select(f => f.GetValue(factory)));
        var count = 0;
        foreach (var source in sources.OfType<IDictionary>())
        {
            foreach (var template in source.Values)
            {
                var type = template?.GetType();
                if (type == null)
                {
                    continue;
                }

                var parent = (type.GetProperty("_parent", Flags) ?? type.GetProperty("ParentId", Flags))?.GetValue(template)?.ToString();
                if (parent != AmmoClass && parent != AmmoBoxClass)
                {
                    continue;
                }

                var weightProperty = type.GetProperty("Weight", Flags);
                var weightField = type.GetField("Weight", Flags);
                var current = weightProperty != null ? weightProperty.GetValue(template) : weightField?.GetValue(template);
                if (!(current is float weight))
                {
                    continue;
                }

                if (!OriginalWeights.TryGetValue(template, out var original))
                {
                    original = weight;
                    OriginalWeights[template] = original;
                }

                var scaled = original * percent / 100f;
                if (weightProperty != null && weightProperty.CanWrite)
                {
                    weightProperty.SetValue(template, scaled);
                }
                else if (weightField != null)
                {
                    weightField.SetValue(template, scaled);
                }
                else
                {
                    continue;
                }

                count++;
            }
        }

        if (count == 0)
        {
            return false;
        }

        if (!_ammoLogged || _appliedAmmo != percent)
        {
            _ammoLogged = true;
            Plugin.Log("Immersion weight: " + count + " ammo and ammo box templates now weigh " + percent + " percent.");
        }

        return true;
    }

    private static readonly string[] DrainNames =
    {
        "SprintDrainRate", "JumpConsumption", "WeaponFastSwitchConsumption", "AimDrainRate", "AimRangeFinderDrainRate", "ProneConsumption", "BaseHoldBreathConsumption",
        "CrouchConsumption", "WalkConsumption", "VaultLegsConsumption", "VaultOneHandConsumption", "ClimbLegsConsumption", "ClimbOneHandConsumption", "ClimbTwoHandsConsumption",
        "StandupConsumption", "PoseLevelConsumptionPerNotch", "OverweightConsumptionByPose", "GrenadeHighThrow", "GrenadeLowThrow", "AimConsumptionByPose",
    };

    /// <summary>The stamina the character uses up (the consumption and drain values of the game's stamina settings) scaled between 0 and 100 percent; the recovery is left alone, the original is kept so 100 gives it back.</summary>
    private static bool ApplyDrain(int percent)
    {
        var instance = FindSettings();
        var stamina = instance == null ? null : Member(instance, "Stamina");
        if (stamina == null)
        {
            return false;
        }

        var done = 0;
        foreach (var name in DrainNames)
        {
            if (ScaleAll(stamina, "Drain." + name, name, percent / 100f))
            {
                done++;
            }
        }

        if (!_drainLogged || _appliedDrain != percent)
        {
            _drainLogged = true;
            Plugin.Log("Immersion stamina: " + done + " of " + DrainNames.Length + " drain values now at " + percent + " percent.");
        }

        return true;
    }

    // a float, Vector2 or Vector3 value: every part times the factor (from the kept original)
    private static bool ScaleAll(object owner, string key, string name, float factor)
    {
        var type = owner.GetType();
        var property = type.GetProperty(name, Flags);
        var field = type.GetField(name, Flags);
        var value = property != null ? property.GetValue(owner) : field?.GetValue(owner);
        if (value == null)
        {
            return false;
        }

        if (!OriginalLimits.TryGetValue(key, out var original))
        {
            original = value;
            OriginalLimits[key] = original;
        }

        object result;
        if (original is float f)
        {
            result = f * factor;
        }
        else if (original is Vector2 v2)
        {
            result = v2 * factor;
        }
        else if (original is Vector3 v3)
        {
            result = v3 * factor;
        }
        else
        {
            return false;
        }

        if (property != null && property.CanWrite)
        {
            property.SetValue(owner, result);
        }
        else if (field != null)
        {
            field.SetValue(owner, result);
        }
        else
        {
            return false;
        }

        return true;
    }
    private static bool ApplyLimits(float multiplier)
    {
        var instance = FindSettings();
        if (instance == null)
        {
            if (!_searchLogged)
            {
                _searchLogged = true;
                Plugin.Log("Immersion weight: the game's settings object with the stamina limits is not there yet, trying again.");
            }

            return false;
        }

        var stamina = Member(instance, "Stamina");
        var inertia = Member(instance, "Inertia");
        if (stamina == null)
        {
            LogLimitOnce("Immersion weight: no Stamina settings found, carry limits unchanged.");
            return true;
        }

        var done = new List<string>();
        foreach (var name in new[] { "BaseOverweightLimits", "SprintOverweightLimits", "WalkOverweightLimits", "WalkSpeedOverweightLimits" })
        {
            if (Scale(stamina, "Stamina." + name, name, multiplier, false))
            {
                done.Add(name);
            }
        }

        if (inertia != null && Scale(inertia, "Inertia.InertiaLimits", "InertiaLimits", multiplier, true))
        {
            done.Add("InertiaLimits");
        }

        LogLimitOnce("Immersion weight: carry limits x" + multiplier.ToString("0.0#") + " on " + (done.Count == 0 ? "nothing (names not found)" : string.Join(", ", done)) + ".");
        return true;
    }

    // the class that holds the stamina settings has no fixed name in every game version: the one with Stamina.BaseOverweightLimits is searched once
    private static object FindSettings()
    {
        if (_settingsType == null)
        {
            foreach (var type in typeof(EFT.Player).Assembly.GetTypes())
            {
                try
                {
                    if (type.IsGenericTypeDefinition)
                    {
                        continue;
                    }

                    var member = (MemberInfo)type.GetProperty("Stamina", Flags) ?? type.GetField("Stamina", Flags);
                    var memberType = (member as PropertyInfo)?.PropertyType ?? (member as FieldInfo)?.FieldType;
                    if (memberType != null && (memberType.GetProperty("BaseOverweightLimits", Flags) != null || memberType.GetField("BaseOverweightLimits", Flags) != null))
                    {
                        _settingsType = type;
                        Plugin.Log("Immersion weight: stamina settings found in " + type.FullName + ".");
                        break;
                    }
                }
                catch (Exception)
                {
                    // a type that cannot be looked at
                }
            }
        }

        if (_settingsType == null)
        {
            return null;
        }

        return typeof(Singleton<>).MakeGenericType(_settingsType).GetProperty("Instance", BindingFlags.Public | BindingFlags.Static)?.GetValue(null);
    }

    private static void LogLimitOnce(string text)
    {
        if (!_limitLogged || _appliedLimit != Plugin.WeightLimitMultiplier)
        {
            _limitLogged = true;
            Plugin.Log(text);
        }
    }

    private static object Member(object owner, string name)
    {
        var type = owner.GetType();
        return type.GetProperty(name, Flags)?.GetValue(owner) ?? type.GetField(name, Flags)?.GetValue(owner);
    }

    // a Vector2 or Vector3 limit: X and Y times the factor (the inertia limit only Y), the original is kept so the factor never piles up
    private static bool Scale(object owner, string key, string name, float factor, bool onlyY)
    {
        var type = owner.GetType();
        var property = type.GetProperty(name, Flags);
        var field = type.GetField(name, Flags);
        var value = property != null ? property.GetValue(owner) : field?.GetValue(owner);
        if (value == null)
        {
            return false;
        }

        if (!OriginalLimits.TryGetValue(key, out var original))
        {
            original = value;
            OriginalLimits[key] = original;
        }

        object result;
        if (original is Vector2 v2)
        {
            result = new Vector2(onlyY ? v2.x : v2.x * factor, v2.y * factor);
        }
        else if (original is Vector3 v3)
        {
            result = new Vector3(onlyY ? v3.x : v3.x * factor, v3.y * factor, v3.z);
        }
        else
        {
            return false;
        }

        if (property != null && property.CanWrite)
        {
            property.SetValue(owner, result);
        }
        else if (field != null)
        {
            field.SetValue(owner, result);
        }
        else
        {
            return false;
        }

        return true;
    }
}
