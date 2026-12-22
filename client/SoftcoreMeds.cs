using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using EFT.UI;
using HarmonyLib;
using UnityEngine;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// Softcore healing (config "Instant Healing"): a medical item of the local player does its work in a fraction of a second,
/// so the body parts fill up at once. The item is used up as always, because the game's own treatment still runs, only its time is cut.
/// </summary>
public static class SoftcoreMeds
{
    internal static readonly HashSet<object> Mine = new HashSet<object>();

    internal static bool Enabled => Plugin.InstantHealing;

    // food and drink have their own switch, medicine the healing one
    internal static bool Wants(Item item)
    {
        return item is FoodDrink ? Plugin.InstantEating : Plugin.InstantHealing;
    }

    internal static bool IsMine(ActiveHealthController controller)
    {
        var player = Singleton<GameWorld>.Instance?.MainPlayer;
        return player != null && Il2.Same(player.ActiveHealthController, controller);
    }
}

public class SoftcoreMedsDoPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ActiveHealthController), nameof(ActiveHealthController.DoMedEffect));
    }

    [PatchPostfix]
    private static void Postfix(ActiveHealthController __instance, object __result)
    {
        try
        {
            if (__result is ActiveHealthController.MedEffect effect && SoftcoreMeds.Wants(effect.MedItem) && SoftcoreMeds.IsMine(__instance))
            {
                SoftcoreMeds.Mine.Add(__result);

                // an item without a start pause (surgical kits, CMS) is already running when DoMedEffect returns,
                // so the "started" hook came before this capture: treat it now
                if (effect.State.ToString() == "Started")
                {
                    SoftcoreMedsStartedPatch.Apply(effect);
                }

                // the pause the game makes before it starts to treat a body part: over at once
                var delay = effect.DelayTime;
                if (delay > 0.05f && !float.IsInfinity(delay) && !float.IsNaN(delay))
                {
                    effect.StateCurrentTime = delay;
                    Plugin.Log("Instant healing: start delay " + delay.ToString("0.0") + "s skipped.");
                }
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant healing (capture): " + e.Message);
        }
    }
}

public class SoftcoreMedsStartedPatch : ModulePatch
{
    // a surgical kit (CMS and the like) brings back every blacked-out body part at once, one point of its durability each;
    // the part the game treats itself is left to the game. The way of restoring follows the mod KeepMeAlive (awnova, MIT).
    internal static void SpeedUpHands(string where)
    {
        try
        {
            var hands = Singleton<GameWorld>.Instance?.MainPlayer?.HandsController as Player.MedsController;
            if (hands?.FirearmsAnimator != null)
            {
                hands.FirearmsAnimator.SetAnimationSpeed(60f);
                Plugin.Log("Instant healing: animation speed 60 (" + where + ").");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant healing (hands): " + e.Message);
        }
    }

    private static void RestoreOtherBlackedOut(ActiveHealthController.MedEffect effect)
    {
        var meds = effect.MedItem as EFT.InventoryLogic.Meds;
        var kit = meds?.MedKitComponent;
        if (kit == null || meds.HealthEffectsComponent == null || !meds.HealthEffectsComponent.AffectsAny(EDamageEffectType.DestroyedPart))
        {
            return;
        }

        var health = Singleton<GameWorld>.Instance?.MainPlayer?.ActiveHealthController;
        if (health == null)
        {
            return;
        }

        var restored = 0;
        foreach (var part in HealthHelper.RealBodyParts)
        {
            if (part == effect.BodyPart || !health.IsBodyPartDestroyed(part))
            {
                continue;
            }

            var before = kit.HpResource;
            if (before < 2f)
            {
                break;
            }

            if (health.FullRestoreBodyPart(part) && !health.IsBodyPartDestroyed(part))
            {
                health.RemoveNegativeEffects(part);
                kit.HpResource = before - 1f;
                restored++;
            }
        }

        if (restored > 0)
        {
            meds.RaiseRefreshEvent();
            Plugin.Log("Instant healing: " + restored + " more blacked-out body part(s) restored at once.");
        }
    }

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.DeclaredMethod(typeof(ActiveHealthController.MedEffect), "Started");
    }

    [PatchPostfix]
    private static void Postfix(ActiveHealthController.MedEffect __instance)
    {
        Apply(__instance);
    }

    internal static void Apply(ActiveHealthController.MedEffect __instance)
    {
        try
        {
            if (!SoftcoreMeds.Mine.Remove(__instance))
            {
                return;
            }

            float work = __instance.WorkStateTime;
            if (work > 0.05f && !float.IsInfinity(work) && !float.IsNaN(work))
            {
                __instance.StateCurrentTime = 0f;
                __instance.AddWorkTime(0.05f, true);
                Plugin.Log("Instant healing: treatment time " + work.ToString("0.0") + "s -> 0.05s.");
            }

            RestoreOtherBlackedOut(__instance);
            SpeedUpHands("effect started");
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant healing: " + e.Message);
        }
    }
}

/// <summary>Instant healing: the use animation of the local player runs so fast that nothing of it can be seen.</summary>
public class SoftcoreMedsAnimPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(Player.MedsController), nameof(Player.MedsController.Spawn), new[] { typeof(float), typeof(Action) })
               ?? throw new InvalidOperationException("Player.MedsController.Spawn(float, Action) not found.");
    }

    [PatchPostfix]
    private static void Postfix(Player.MedsController __instance)
    {
        try
        {
            if (!SoftcoreMeds.Wants(__instance.Item))
            {
                return;
            }

            var player = (Player)Acc.Of(typeof(Player.ItemHandsController), "_player")?.GetValue(__instance);
            if (player == null || !player.IsYourPlayer)
            {
                return;
            }

            __instance.FirearmsAnimator?.SetAnimationSpeed(60f);
            Plugin.Log("Instant healing: animation speed 60 (item drawn).");
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant healing (animation): " + e.Message);
        }
    }
}

/// <summary>Instant healing: a body part that was blacked out and is restored gets its full maximum back (no health penalty).</summary>
public class SoftcoreNoPenaltyPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        var args = new[] { typeof(EBodyPart), typeof(float) };
        // the class that declares it (SPT 5.0: Harmony patches only implemented methods, the derived class has none of its own)
        return AccessTools.DeclaredMethod(typeof(PlayerHealthController), "RestoreBodyPart", args)
               ?? AccessTools.DeclaredMethod(typeof(ActiveHealthController), "RestoreBodyPart", args)
               ?? throw new InvalidOperationException("RestoreBodyPart(EBodyPart, float) not found.");
    }

    [PatchPrefix]
    private static void Prefix(ref float __1)
    {
        if (SoftcoreMeds.Enabled && __1 < 1f)
        {
            Plugin.Log("Instant healing: restored body part keeps its full maximum (penalty " + __1.ToString("0.00") + " -> 1).");
            __1 = 1f;
        }
    }
}

/// <summary>
/// Instant healing: the sounds that belong to the use animation are switched off for the local player (at 60 times the speed they
/// would only squeak). The methods are found by name (anything with Sound or Audio in its name on the medical hands controller and its
/// base class); the log lists what was muted, so a miss can be seen.
/// </summary>
public static class SoftcoreMedsMute
{
    public static void Install()
    {
        var harmony = new Harmony("pro.softcore.mute");
        var prefix = new HarmonyMethod(typeof(SoftcoreMedsMute).GetMethod(nameof(Skip), BindingFlags.Static | BindingFlags.NonPublic));
        var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        var types = new List<Type> { typeof(Player.MedsController), typeof(Player.ItemHandsController) };
        types.AddRange(typeof(Player.MedsController).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic));
        var done = new List<string>();
        foreach (var type in types)
        {
            foreach (var method in type.GetMethods(flags))
            {
                var name = method.Name;
                if (method.IsAbstract || method.ContainsGenericParameters || (name.IndexOf("Sound", StringComparison.OrdinalIgnoreCase) < 0 && name.IndexOf("Audio", StringComparison.OrdinalIgnoreCase) < 0))
                {
                    continue;
                }

                try
                {
                    harmony.Patch(method, prefix: prefix);
                    done.Add(type.Name + "." + name);
                }
                catch (Exception e)
                {
                    Plugin.LogError("Instant healing (mute) " + type.Name + "." + name + ": " + e.Message);
                }
            }
        }

        Plugin.Log("Instant healing: sound methods muted while healing: " + (done.Count == 0 ? "none found" : string.Join(", ", done)) + ".");
    }

    private static bool Skip(object __instance)
    {
        try
        {
            if (!SoftcoreMeds.Enabled || !(__instance is Player.MedsController))
            {
                return true;
            }

            var player = (Player)Acc.Of(typeof(Player.ItemHandsController), "_player")?.GetValue(__instance);
            return player == null || !player.IsYourPlayer;
        }
        catch (Exception)
        {
            return true;
        }
    }
}

/// <summary>Writes the signatures of the game's calls that start the use of an item into the log (a look for the next step of instant healing).</summary>
public static class SoftcoreMedsProbe
{
    public static void Run()
    {
        try
        {
            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
            foreach (var method in typeof(Player).GetMethods(flags))
            {
                if (method.Name.IndexOf("SetInHands", StringComparison.OrdinalIgnoreCase) >= 0 || method.Name.IndexOf("UseMed", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Plugin.Log("Probe: Player." + Describe(method));
                }
            }

            foreach (var type in new[] { typeof(Player.MedsController), typeof(Player.ItemHandsController) })
            {
                foreach (var method in type.GetMethods(flags))
                {
                    Plugin.Log("Probe: " + type.Name + "." + Describe(method));
                }
            }

            foreach (var nested in typeof(Player).GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (nested.Name.IndexOf("Controller", StringComparison.OrdinalIgnoreCase) >= 0 || nested.Name.IndexOf("Usable", StringComparison.OrdinalIgnoreCase) >= 0 || nested.Name.IndexOf("Food", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Plugin.Log("Probe: Player nested type " + nested.Name + " : " + nested.BaseType?.Name);
                    if (nested.Name.IndexOf("Usable", StringComparison.OrdinalIgnoreCase) >= 0 || nested.Name.IndexOf("Food", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        foreach (var method in nested.GetMethods(flags))
                        {
                            Plugin.Log("Probe: " + nested.Name + "." + Describe(method));
                        }
                    }
                }
            }

            foreach (var method in typeof(ActiveHealthController).GetMethods(flags))
            {
                if (method.Name.IndexOf("Food", StringComparison.OrdinalIgnoreCase) >= 0 || method.Name.IndexOf("Drink", StringComparison.OrdinalIgnoreCase) >= 0 || method.Name.IndexOf("MedEffect", StringComparison.OrdinalIgnoreCase) >= 0 || method.Name.IndexOf("Eat", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Plugin.Log("Probe: ActiveHealthController." + Describe(method));
                }
            }

            // second round: what the direct way needs (the callback of SetInHands, destroying an empty item, the health calls, the item components)
            var setInHands = typeof(Player).GetMethods(flags).FirstOrDefault(m => m.Name == "SetInHands" && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(Meds));
            var callbackType = setInHands?.GetParameters()[3].ParameterType;
            if (callbackType != null)
            {
                Plugin.Log("Probe: callback type " + callbackType.FullName + " (delegate: " + typeof(Delegate).IsAssignableFrom(callbackType) + ", base " + callbackType.BaseType?.Name + ")");
                foreach (var member in callbackType.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                {
                    Plugin.Log("Probe: callback member " + member.MemberType + " " + member.ToString());
                }

                var invoke = callbackType.GetMethod("Invoke");
                if (invoke != null)
                {
                    foreach (var p in invoke.GetParameters())
                    {
                        Plugin.Log("Probe: callback parameter " + p.ParameterType.FullName);
                        foreach (var member in p.ParameterType.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                        {
                            Plugin.Log("Probe: result member " + member.MemberType + " " + member.ToString());
                        }
                    }
                }
            }

            foreach (var type in new[] { typeof(InventoryController), typeof(ActiveHealthController), typeof(Meds), typeof(FoodDrink), AccessTools.TypeByName("HealthEffectsComponent"), AccessTools.TypeByName("FoodDrinkComponent") }.Where(t => t != null))
            {
                foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (member is MethodBase mb && mb.IsSpecialName && !mb.Name.StartsWith("get_", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    Plugin.Log("Probe: " + type.Name + " " + member.MemberType + " " + member);
                }
            }

            foreach (var method in typeof(Player).GetMethods(flags))
            {
                if (method.Name.IndexOf("Use", StringComparison.OrdinalIgnoreCase) >= 0 || method.Name.IndexOf("Meds", StringComparison.OrdinalIgnoreCase) >= 0 || method.Name.IndexOf("Heal", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    Plugin.Log("Probe: Player." + Describe(method));
                }
            }

            var kit = typeof(MedKitComponent);
            foreach (var member in kit.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                Plugin.Log("Probe: MedKitComponent." + member.MemberType + " " + member.Name);
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Probe: " + e.Message);
        }
    }

    private static string Describe(MethodInfo method)
    {
        var args = new List<string>();
        foreach (var p in method.GetParameters())
        {
            args.Add(p.ParameterType.Name + " " + p.Name);
        }

        return method.ReturnType.Name + " " + method.Name + "(" + string.Join(", ", args) + ")";
    }
}


/// <summary>
/// Instant healing and eating without any animation or sound: when the game is about to put a medical item or food into the hands,
/// the item is used on the health controller directly. The game's own effect does the work (treatment, bleeds and fractures with their
/// costs, blacked-out parts, using up the item and removing it when empty), only the hands are never involved and the pauses are cut.
/// The callback of the game gets a "failed" answer, so nothing waits for a hand controller that never comes.
/// </summary>
public static class SoftcoreDirect
{
    public static bool Try(Player player, Item item, List<EBodyPart> parts, float amount, object callback)
    {
        try
        {
            if (player == null || !player.IsYourPlayer || !SoftcoreMeds.Wants(item))
            {
                return false;
            }

            var health = player.ActiveHealthController;
            if (health == null || parts.Count == 0)
            {
                return false;
            }

            if (SoftcoreWait.Busy)
            {
                // a treatment is still running: the use is swallowed, the normal way with its animation must not start
                Fail(callback);
                return true;
            }

            var chain = false;
            if (item is Meds && Plugin.AutoHeal)
            {
                // any medical item is the trigger of the heal key: the item and the parts are chosen here (AutoHeal)
                var plan = AutoHeal.Choose(player);
                if (plan == null)
                {
                    NotificationGate.Message("Nothing to heal (or no item for it).");
                    Plugin.Log("Auto heal: nothing to heal, or no item for it.");
                    Fail(callback);
                    return true;
                }

                Plugin.Log("TEST auto heal: " + plan.Item.ShortName.Localized() + " for " + plan.Reason + " (" + string.Join(", ", plan.Parts) + ") instead of " + item.ShortName.Localized() + " - ok.");
                item = plan.Item;
                parts = plan.Parts;
                chain = true; // after this plan the next need is looked at until the body is healed (author 2026-11-25: heal from start to end)
            }

            _pressed = item; // the item of the key, before another one is chosen
            if (item is FoodDrink && Plugin.AutoFood && AutoFood.FromKey(item))
            {
                // any food or drink is the trigger of the eat key: the need decides, the items of the quick slots are used last (AutoFood)
                var pick = AutoFood.Choose(player, item, out var why, out var blocked);
                if (blocked != null)
                {
                    NotificationGate.Message(blocked);
                    Plugin.Log("Auto food: blocked, " + blocked);
                    Fail(callback);
                    return true;
                }

                if (pick != null && !Il2.Same(pick, item))
                {
                    Plugin.Log("TEST auto food: " + pick.ShortName.Localized() + " for " + why + " instead of " + item.ShortName.Localized() + " - ok.");
                    item = pick;
                    amount = 1f; // the amount of the item of the key does not count for another item; it is cut to the need below
                }
            }

            var food = item.Comp<FoodDrinkComponent>();
            if (food != null && food.MaxResource > 0f)
            {
                amount = Mathf.Clamp(amount, 0f, food.HpPercent / food.MaxResource);
                // only as much as the body needs (author 2026-11-25): the energy or water that is missing, not more than the item gives
                // the eat key fills up to the limit of the setting only; from the inventory up to full
                var upTo = item is FoodDrink && Plugin.AutoFood && AutoFood.FromKey(_pressed ?? item) ? Plugin.AutoFoodLimit / 100f : 1f;
                var needed = item is FoodDrink eaten && !AutoFood.ByHand(eaten) ? NeededAmount(health, eaten, upTo) : null;
                if (needed.HasValue)
                {
                    if (needed.Value <= 0.001f || (upTo < 1f && AutoFood.Nearly(health)))
                    {
                        NotificationGate.Message("Nothing to eat or drink right now.   " + AutoFood.Status(health) + (upTo < 1f ? "   (limit " + Plugin.AutoFoodLimit + " %)" : ""));
                        Plugin.Log("Instant use: " + item.ShortName.Localized() + " not used, energy and water are full.");
                        Fail(callback);
                        return true;
                    }

                    amount = Mathf.Min(amount, needed.Value);
                    Plugin.Log("TEST eat only what is needed: " + item.ShortName.Localized() + ", " + Math.Round(amount * 100f) + " % of the item - ok.");
                }
            }

            var run = new Run(player, health, item, parts, item is Meds ? 1f : amount) { Chain = chain };
            if (!run.Begin())
            {
                Plugin.Log("Instant use: nothing to apply for " + item.ShortName.Localized() + ", the normal way follows.");
                return false;
            }

            Fail(callback);
            Plugin.Log("Instant use: " + item.ShortName.Localized() + " used without hands.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant use: " + e);
            return false;
        }
    }

    /// <summary>
    /// How much of a food or drink item the body needs: the fraction of the whole item that brings the energy or water that is missing (the larger of the two when the item gives
    /// both), or null when the item does not raise energy or water (alcohol, things with only harmful effects): then the amount of the game stays.
    /// </summary>
    private static float? NeededAmount(ActiveHealthController health, FoodDrink item, float upTo)
    {
        var effects = item.HealthEffectsComponent?.HealthEffects;
        if (effects == null)
        {
            return null;
        }

        float? need = null;
        if (effects.TryGetValue(EHealthFactorType.Energy, out var energy) && energy.Value > 0f)
        {
            need = Mathf.Max(need ?? 0f, Mathf.Max(0f, health.Energy.Maximum * upTo - health.Energy.Current) / energy.Value);
        }

        if (effects.TryGetValue(EHealthFactorType.Hydration, out var water) && water.Value > 0f)
        {
            need = Mathf.Max(need ?? 0f, Mathf.Max(0f, health.Hydration.Maximum * upTo - health.Hydration.Current) / water.Value);
        }

        return need;
    }

    private static void Fail(object callback)
    {
        try
        {
            var del = callback as Delegate;
            if (del == null)
            {
                return;
            }

            var resultType = del.GetType().GetMethod("Invoke").GetParameters()[0].ParameterType;
            var ctor = resultType.GetConstructors().FirstOrDefault(c => c.GetParameters().Length == 2 && c.GetParameters()[1].ParameterType == typeof(string));
            if (ctor == null)
            {
                return;
            }

            del.DynamicInvoke(ctor.Invoke(new object[] { null, "instant use" }));
        }
        catch (Exception e)
        {
            Plugin.LogError("Instant use (callback): " + e.Message);
        }
    }

    private static Item _pressed;

    private sealed class Run
    {
        private readonly Player _player;
        private readonly ActiveHealthController _health;
        private readonly Item _item;
        private readonly Queue<EBodyPart> _queue;
        private readonly float _amount;

        /// <summary>Auto heal: when this plan is done, the next one is chosen (see <see cref="Next"/>).</summary>
        public bool Chain;
        private int _step;
        private string _lastKey;
        private bool _done;

        public Run(Player player, ActiveHealthController health, Item item, List<EBodyPart> parts, float amount)
        {
            _player = player;
            _health = health;
            _item = item;
            _queue = new Queue<EBodyPart>(parts);
            _amount = amount;
        }

        /// <summary>
        /// The plan is done (everything of it treated, or the item is used up): the next need is looked at and treated, until nothing is left or nothing more can be done (a
        /// plan that comes twice in a row stops it, so it can never loop).
        /// </summary>
        private void Finish()
        {
            if (_done)
            {
                return;
            }

            _done = true;
            _health.EffectRemovedEvent -= OnRemoved;
            if (!Chain || _step >= 15)
            {
                return;
            }

            try
            {
                var plan = AutoHeal.Choose(_player);
                if (plan == null || plan.Parts.Count == 0)
                {
                    Plugin.Log("TEST auto heal chain: the body is healed after " + (_step + 1) + " step(s) - ok.");
                    return;
                }

                var key = plan.Item.Id + "|" + plan.Reason + "|" + string.Join(",", plan.Parts);
                if (key == _lastKey)
                {
                    Plugin.Log("Auto heal chain: the same step comes again (" + plan.Reason + "), stopped.");
                    return;
                }

                Plugin.Log("Auto heal chain: next " + plan.Item.ShortName.Localized() + " for " + plan.Reason + " (" + string.Join(", ", plan.Parts) + ").");
                var run = new Run(_player, _health, plan.Item, plan.Parts, 1f) { Chain = true, _step = _step + 1, _lastKey = key };
                run.Begin();
            }
            catch (Exception e)
            {
                Plugin.LogError("Auto heal chain: " + e.Message);
            }
        }

        public bool Begin()
        {
            _health.EffectRemovedEvent += OnRemoved;
            if (!Step(true))
            {
                _health.EffectRemovedEvent -= OnRemoved;
                return false;
            }

            return true;
        }

        private bool Step(bool first)
        {
            if (!first)
            {
                while (_queue.TryPeek(out var next) && (next == EBodyPart.Common || !_player.HealthController.CanApplyItem(_item, next)))
                {
                    _queue.Dequeue();
                }

                if (_queue.Count == 0 || !HaveToContinue())
                {
                    return false;
                }
            }

            if (!_queue.TryPeek(out var part))
            {
                return false;
            }

            var seconds = SoftcoreWait.Cost(_health, _item, part, out var label, _amount);
            if (seconds > 0.05f)
            {
                SoftcoreWait.Start(_player, _item, seconds, label, ApplyNow, Cancel);
                return true;
            }

            return Applied(_health.DoMedEffect(_item, part, _amount) != null);
        }

        // food and drink: the status is shown once the item has really been taken, after its waiting time (author 2026-11-30)
        private bool Applied(bool done)
        {
            if (done && _item is FoodDrink)
            {
                AutoFood.ShowStatus(_health);
            }

            return done;
        }

        // after the waiting time: the part at the head of the queue is treated at once
        private void ApplyNow()
        {
            try
            {
                if (!_queue.TryPeek(out var part) || !Applied(_health.DoMedEffect(_item, part, _amount) != null))
                {
                    _health.EffectRemovedEvent -= OnRemoved;
                    if (Chain && part != EBodyPart.Common)
                    {
                        Finish(); // the treatment did not take: the next plan is tried (the repeat guard stops a loop)
                    }
                }
            }
            catch (Exception e)
            {
                _health.EffectRemovedEvent -= OnRemoved;
                Plugin.LogError("Instant use (after waiting): " + e.Message);
            }
        }

        private void Cancel()
        {
            _health.EffectRemovedEvent -= OnRemoved;
        }

        private bool HaveToContinue()
        {
            return _item != null && _item.TryGetItemComponent<MedKitComponent>(out var kit) && kit.HpResource >= Mathf.Epsilon;
        }

        private void OnRemoved(IHealthEffect effect)
        {
            try
            {
                if (!(effect is ActiveHealthController.MedEffect med) || med.MedItem != _item)
                {
                    return;
                }

                if (!Step(false))
                {
                    _health.EffectRemovedEvent -= OnRemoved;
                    Finish();
                }
            }
            catch (Exception e)
            {
                _health.EffectRemovedEvent -= OnRemoved;
                Plugin.LogError("Instant use (next part): " + e.Message);
            }
        }
    }
}

public class SoftcoreDirectOnePartPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(Player).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                   .FirstOrDefault(m => m.Name == "SetInHands" && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(Meds) && m.GetParameters()[1].ParameterType == typeof(EBodyPart))
               ?? throw new InvalidOperationException("Player.SetInHands(Meds, EBodyPart, ...) not found.");
    }

    [PatchPrefix]
    private static bool Prefix(Player __instance, Meds meds, EBodyPart bodyPart, object callback)
    {
        return !SoftcoreDirect.Try(__instance, meds, new List<EBodyPart> { bodyPart }, 1f, callback);
    }
}

public class SoftcoreDirectManyPartsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(Player).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                   .FirstOrDefault(m => m.Name == "SetInHands" && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(Meds) && m.GetParameters()[1].ParameterType != typeof(EBodyPart))
               ?? throw new InvalidOperationException("Player.SetInHands(Meds, parts, ...) not found.");
    }

    [PatchPrefix]
    private static bool Prefix(Player __instance, Meds meds, object bodyParts, object callback)
    {
        var parts = new List<EBodyPart>();
        var type = bodyParts.GetType();
        var length = (int)(type.GetProperty("Length")?.GetValue(bodyParts) ?? Acc.Of(type, "Length")?.GetValue(bodyParts) ?? 0);
        var indexer = type.GetProperties().FirstOrDefault(p => p.GetIndexParameters().Length == 1);
        for (var i = 0; indexer != null && i < length; i++)
        {
            parts.Add((EBodyPart)indexer.GetValue(bodyParts, new object[] { i }));
        }

        return !SoftcoreDirect.Try(__instance, meds, parts, 1f, callback);
    }
}

public class SoftcoreDirectFoodPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(Player).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                   .FirstOrDefault(m => m.Name == "SetInHands" && m.GetParameters().Length == 4 && m.GetParameters()[0].ParameterType == typeof(FoodDrink))
               ?? throw new InvalidOperationException("Player.SetInHands(FoodDrink, ...) not found.");
    }

    [PatchPrefix]
    private static bool Prefix(Player __instance, FoodDrink foodDrink, float amount, object callback)
    {
        return !SoftcoreDirect.Try(__instance, foodDrink, new List<EBodyPart> { EBodyPart.Common }, amount, callback);
    }
}

public class SoftcoreDirectProceedMedsPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(Player).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                   .FirstOrDefault(m => m.Name == "Proceed" && m.GetParameters().Length == 5 && m.GetParameters()[0].ParameterType == typeof(Meds))
               ?? throw new InvalidOperationException("Player.Proceed(Meds, parts, ...) not found.");
    }

    [PatchPrefix]
    private static bool Prefix(Player __instance, Meds meds, object bodyParts, object callback)
    {
        var parts = new List<EBodyPart>();
        var type = bodyParts.GetType();
        var length = (int)(type.GetProperty("Length")?.GetValue(bodyParts) ?? Acc.Of(type, "Length")?.GetValue(bodyParts) ?? 0);
        var indexer = type.GetProperties().FirstOrDefault(p => p.GetIndexParameters().Length == 1);
        for (var i = 0; indexer != null && i < length; i++)
        {
            parts.Add((EBodyPart)indexer.GetValue(bodyParts, new object[] { i }));
        }

        return !SoftcoreDirect.Try(__instance, meds, parts, 1f, callback);
    }
}

public class SoftcoreDirectProceedFoodPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(Player).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                   .FirstOrDefault(m => m.Name == "Proceed" && m.GetParameters().Length == 5 && m.GetParameters()[0].ParameterType == typeof(FoodDrink))
               ?? throw new InvalidOperationException("Player.Proceed(FoodDrink, ...) not found.");
    }

    [PatchPrefix]
    private static bool Prefix(Player __instance, FoodDrink foodDrink, float amount, object callback)
    {
        return !SoftcoreDirect.Try(__instance, foodDrink, new List<EBodyPart> { EBodyPart.Common }, amount, callback);
    }
}
