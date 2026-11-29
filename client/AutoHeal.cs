using System;
using System.Collections.Generic;
using System.Linq;
using EFT;
using EFT.HealthSystem;
using EFT.InventoryLogic;

namespace Professional;

/// <summary>
/// The heal key does the choosing (author 2026-11-25): any medical item on a quick slot is the trigger; its use is replaced by the item and the body parts this class
/// picks. Order: heavy bleeding, light bleeding, fracture, blacked-out body parts, pain, lost hit points; of the items that can do the job the emptiest (the smallest rest of its resource) is
/// taken. A blacked-out part is not treated while a bleeding is still there. The treatment itself is the add-on's instant healing (<see cref="SoftcoreDirect"/>).
/// </summary>
internal static class AutoHeal
{
    internal sealed class Plan
    {
        public Meds Item;
        public List<EBodyPart> Parts;
        public string Reason;
    }

    /// <summary>Stands for no effect at all: plain lost hit points.</summary>
    private const EDamageEffectType NoEffect = (EDamageEffectType)(-1);

    private static readonly EBodyPart[] Real = HealthHelper.RealBodyParts.ToArray();

    internal static Plan Choose(Player player)
    {
        var health = player?.ActiveHealthController;
        if (health == null)
        {
            return null;
        }

        var meds = player.Profile.Inventory.Equipment.GetAllItems().OfType<Meds>().Where(m => m.MedKitComponent != null && m.MedKitComponent.HpResource > 0f && m.HealthEffectsComponent != null).ToList();
        var heavy = Real.Where(p => health.FindActiveEffect<IHeavyBleeding>(p) != null).ToList();
        var light = Real.Where(p => health.FindActiveEffect<ILightBleeding>(p) != null).ToList();
        var fracture = Real.Where(p => health.FindActiveEffect<IFracture>(p) != null).ToList();
        // the game restores a blacked-out part only for the limbs (ActiveHealthController.RestoreBodyPart refuses Head and Chest): they are not part of the work, else the item waits for nothing
        var black = Real.Where(p => health.IsBodyPartDestroyed(p) && p != EBodyPart.Head && p != EBodyPart.Chest).ToList();
        var pain = health.FindActiveEffect<IPain>(EBodyPart.Common) != null;
        // body parts that have lost hit points (author 2026-11-25, test 31): the most damaged first; only items that can be used on them are taken
        var hurt = Real.Where(p => { var hp = health.GetBodyPartHealth(p); return hp.Maximum > 0f && hp.Current < hp.Maximum - 0.5f; })
            .OrderByDescending(p => { var hp = health.GetBodyPartHealth(p); return hp.Maximum - hp.Current; }).ToList();

        var steps = new List<(string Reason, EDamageEffectType Type, List<EBodyPart> Parts)>
        {
            ("heavy bleeding", EDamageEffectType.HeavyBleeding, heavy),
            ("light bleeding", EDamageEffectType.LightBleeding, light),
            ("fracture", EDamageEffectType.Fracture, fracture),
            ("blacked-out part", EDamageEffectType.DestroyedPart, black),
            ("pain", EDamageEffectType.Pain, pain ? new List<EBodyPart> { EBodyPart.Common } : new List<EBodyPart>()),
            ("lost hit points", NoEffect, hurt),
        };

        foreach (var (reason, type, parts) in steps)
        {
            if (parts.Count == 0)
            {
                continue;
            }

            if (type == EDamageEffectType.DestroyedPart && (heavy.Count > 0 || light.Count > 0))
            {
                Plugin.Log("Auto heal: " + black.Count + " blacked-out part(s) are left alone, a bleeding is still there.");
                continue; // a bleeding that no item could stop: the black part is not treated (author 2026-11-25)
            }

            // the items that can do this work, the emptiest first (smallest rest of the resource, then the smallest kit)
            var item = meds.Where(m => (type == NoEffect || m.HealthEffectsComponent.AffectsAny(type)) && parts.Any(p => p == EBodyPart.Common || player.HealthController.CanApplyItem(m, p)))
                .OrderBy(m => m.MedKitComponent.HpResource).ThenBy(m => m.MedKitComponent.MaxHpResource).FirstOrDefault();
            if (item == null)
            {
                continue; // nothing in the pockets for this one; the next need is looked at
            }

            // only the parts this item can treat, the others would make it wait for nothing
            var treatable = parts.Where(p => p == EBodyPart.Common || player.HealthController.CanApplyItem(item, p)).ToList();
            return new Plan { Item = item, Parts = treatable, Reason = reason };
        }

        return null;
    }
}