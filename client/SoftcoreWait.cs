using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.UI;
using UnityEngine;

namespace Professional;

/// <summary>
/// An artificial waiting time for the instantly used medical items (the setting "Heal Time"): a progress bar like the one of
/// the fuel siphon names the body part that is being treated; when the bar is full, the part is treated at once. The item is used
/// up only then, so stopping the wait (cancel key, death, the item moved away) costs nothing.
/// </summary>
public static class SoftcoreWait
{
    private static Action _then;
    private static Action _cancel;
    private static Player _player;
    private static Item _item;
    private static GameWorld _world;
    private static float _held;
    private static float _span;
    private static string _label = "";
    private static Texture2D _white;

    private static int _stoppedFrame = -10;

    public static bool Busy => _then != null;
    internal static Item CurrentItem => _item;

    /// <summary>True while waiting and in the frame after it stopped, so the key that cancels does not reload as well.</summary>
    public static bool BlocksReload => _then != null || Time.frameCount - _stoppedFrame <= 1;

    private static string PartName(EBodyPart part)
    {
        switch (part)
        {
            case EBodyPart.Head: return "Head";
            case EBodyPart.Chest: return "Chest";
            case EBodyPart.Stomach: return "Stomach";
            case EBodyPart.LeftArm: return "Left arm";
            case EBodyPart.RightArm: return "Right arm";
            case EBodyPart.LeftLeg: return "Left leg";
            case EBodyPart.RightLeg: return "Right leg";
            default: return part.ToString();
        }
    }

    /// <summary>How long treating this body part with this item takes (0 = no waiting), and what the bar says.</summary>
    internal static float Cost(ActiveHealthController health, Item item, EBodyPart part, out string label, float amount = 1f)
    {
        label = "";
        try
        {
            // food and drink wait too (author 2026-11-25: eating like healing, a bar, no shot): the use time of the item (as much of it as is taken at once)
            if (item is FoodDrink food)
            {
                var use = food.HealthEffectsComponent?.UseTime ?? 0f;
                label = "Using " + food.ShortName.Localized();
                return Mathf.Max(0f, use * Mathf.Clamp01(amount)); // no upper limit: the time follows the amount that is really taken (a drink container, a small sip)
            }

            var meds = item as Meds;
            var effects = meds?.HealthEffectsComponent;
            if (effects == null)
            {
                return 0f;
            }

            if (part == EBodyPart.Common)
            {
                // "the whole body" (splints, bandages from a quick slot): the game picks the damaged part itself, so the first part with work counts
                foreach (var real in HealthHelper.RealBodyParts)
                {
                    var found = CostFor(health, meds, real, out label);
                    if (found > 0f)
                    {
                        return found;
                    }
                }

                Plugin.Log("Instant healing: no waiting time for " + item.ShortName.Localized() + " (whole body): " + Describe(health, effects) + ".");
                return 0f;
            }

            var seconds = CostFor(health, meds, part, out label);
            if (seconds <= 0f)
            {
                Plugin.Log("Instant healing: no waiting time for " + item.ShortName.Localized() + " on " + PartName(part) + ": " + Describe(health, effects) + ".");
            }

            return seconds;
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant healing (waiting time): " + e.Message);
            return 0f;
        }
    }

    // what the item treats and what is found on the body, for the log when no waiting time came out
    private static string Describe(ActiveHealthController health, HealthEffectsComponent effects)
    {
        var parts = new List<string>
        {
            "item: fracture " + effects.AffectsAny(EDamageEffectType.Fracture) + ", light bleed " + effects.AffectsAny(EDamageEffectType.LightBleeding)
            + ", heavy bleed " + effects.AffectsAny(EDamageEffectType.HeavyBleeding) + ", blacked-out " + effects.AffectsAny(EDamageEffectType.DestroyedPart)
        };
        foreach (var real in HealthHelper.RealBodyParts)
        {
            var list = new List<string>();
            if (health.FindActiveEffect<IFracture>(real) != null)
            {
                list.Add("fracture");
            }

            if (health.FindActiveEffect<ILightBleeding>(real) != null)
            {
                list.Add("light bleed");
            }

            if (health.FindActiveEffect<IHeavyBleeding>(real) != null)
            {
                list.Add("heavy bleed");
            }

            if (health.IsBodyPartDestroyed(real))
            {
                list.Add("blacked out");
            }

            if (list.Count > 0)
            {
                parts.Add(PartName(real) + " " + string.Join("/", list));
            }
        }

        return string.Join("; ", parts);
    }

    private static float CostFor(ActiveHealthController health, Meds meds, EBodyPart part, out string label)
    {
        label = "";
        try
        {
            var effects = meds.HealthEffectsComponent;
            if (effects == null || part == EBodyPart.Common)
            {
                return 0f;
            }

            // the time is the use time of the item itself (author 2026-11-25), as often as it works on a part, scaled by the setting Heal Time
            var work = false;
            var times = 1;
            var what = new List<string>();
            var kit = meds.MedKitComponent;
            if (health.IsBodyPartDestroyed(part))
            {
                if (effects.AffectsAny(EDamageEffectType.DestroyedPart) && part != EBodyPart.Head && part != EBodyPart.Chest)
                {
                    var count = 1;
                    if (kit != null)
                    {
                        // a surgical kit brings back the other blacked-out parts at once (one point of durability each): they wait too
                        var left = Mathf.FloorToInt(kit.HpResource) - 1;
                        foreach (var other in HealthHelper.RealBodyParts)
                        {
                            if (left > 0 && other != part && other != EBodyPart.Head && other != EBodyPart.Chest && health.IsBodyPartDestroyed(other))
                            {
                                count++;
                                left--;
                            }
                        }
                    }

                    work = true;
                    times = count; // every part it brings back takes its own use time, one after the other (author 2026-11-25)
                    what.Add(count > 1 ? "restoring (+" + (count - 1) + " more)" : "restoring");
                }
            }
            else
            {
                if (kit != null && kit.HpResourceRate > 0.001f)
                {
                    var hp = health.GetBodyPartHealth(part);
                    var missing = Mathf.Min(hp.Maximum - hp.Current, kit.HpResource);
                    if (missing > 0.5f)
                    {
                        work = true;
                        what.Add("healing " + Mathf.RoundToInt(missing) + " HP");
                    }
                }

            }

            // a bleeding or a fracture is treated (and waited for) on a blacked-out part too (found 2026-11-25: CALOK-B on a blacked-out arm with a heavy bleed took no time)
            {
                var bleeds = 0;
                if (effects.AffectsAny(EDamageEffectType.LightBleeding) && health.FindActiveEffect<ILightBleeding>(part) != null)
                {
                    bleeds++;
                }

                if (effects.AffectsAny(EDamageEffectType.HeavyBleeding) && health.FindActiveEffect<IHeavyBleeding>(part) != null)
                {
                    bleeds++;
                }

                if (bleeds > 0)
                {
                    work = true;
                    what.Add("stopping bleeding");
                }

                if (effects.AffectsAny(EDamageEffectType.Fracture) && health.FindActiveEffect<IFracture>(part) != null)
                {
                    work = true;
                    what.Add("setting fracture");
                }
            }

            var seconds = work ? times * effects.UseTime * Plugin.HealTimePercent / 100f : 0f;
            if (seconds <= 0f || what.Count == 0)
            {
                return 0f;
            }

            label = PartName(part) + ": " + string.Join(", ", what);
            return seconds;
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant healing (waiting time): " + e.Message);
            return 0f;
        }
    }

    internal static void Start(Player player, Item item, float seconds, string label, Action then, Action cancel)
    {
        _player = player;
        _item = item;
        _world = Singleton<GameWorld>.Instance;
        _span = seconds;
        _held = 0f;
        _label = label;
        _then = then;
        _cancel = cancel;
        Plugin.Log("Instant healing: waiting " + seconds.ToString("0.0") + "s (" + label + ").");
    }

    private static void Stop(string why)
    {
        var cancel = _cancel;
        _stoppedFrame = Time.frameCount;
        _then = null;
        _cancel = null;
        _player = null;
        _item = null;
        _label = "";
        cancel?.Invoke();
        Plugin.Log("Instant healing: waiting stopped (" + why + "), nothing used up.");
    }

    public static void Tick()
    {
        if (_then == null)
        {
            return;
        }

        try
        {
            var alive = _player != null && _player.HealthController != null && _player.HealthController.IsAlive;
            if (!alive || Singleton<GameWorld>.Instance != _world || !Plugin.IsInRaid())
            {
                Stop("raid over or dead");
                return;
            }

            if (_item == null || _item.CurrentAddress == null)
            {
                Stop("item gone");
                return;
            }

            if (Input.GetKeyDown(Plugin.HealCancelKey))
            {
                Stop("cancelled");
                return;
            }

            _held += Time.deltaTime;
            if (_held >= _span)
            {
                var then = _then;
                _then = null;
                _cancel = null;
                _player = null;
                _item = null;
                _label = "";
                then();
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant healing (waiting): " + e.Message);
            _then = null;
        }
    }

    private static GUIStyle _hintStyle;

    public static void Draw()
    {
        if (_then == null)
        {
            return;
        }

        var width = 320f;
        var x = (Screen.width - width) / 2f;
        var y = Screen.height * 0.72f;
        var style = _hintStyle ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontSize = 18, fontStyle = FontStyle.Bold }; // made once, not in every OnGUI call
        GUI.color = Color.black;
        GUI.Label(new Rect(x + 1, y + 1, width, 28), _label, style);
        GUI.color = Color.white;
        GUI.Label(new Rect(x, y, width, 28), _label, style);
        _white ??= Texture2D.whiteTexture;
        GUI.color = new Color(0f, 0f, 0f, 0.6f);
        GUI.DrawTexture(new Rect(x, y + 30, width, 8), _white);
        GUI.color = new Color(0.9f, 0.75f, 0.2f, 0.95f);
        GUI.DrawTexture(new Rect(x, y + 30, width * Mathf.Clamp01(_held / _span), 8), _white);
        GUI.color = Color.white;
    }
}
