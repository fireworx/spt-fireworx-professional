using System;
using System.Collections.Generic;
using System.Linq;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;

namespace Professional.Server;

/// <summary>
/// The airdrop settings of the client (author 2026-12-05): how often a plane comes (percent of the map's own chance), how many a raid can have, and how full the crate is. Always worked out
/// from the server's own values, which are remembered the first time, so a setting can be put back without a restart. Counts from the next raid on.
/// </summary>
public static class ProAirdrops
{
    private static readonly Dictionary<AirdropParameter, (double Chance, int Max)> Plane = new(ReferenceEqualityComparer.Instance);
    private static readonly Dictionary<AirdropLoot, (int[] Items, int[] Weapons, int[] Armor)> Crates = new(ReferenceEqualityComparer.Instance);
    private static (int Frequency, int Max, int Fill) _now = (100, 0, 100);

    public static void Apply(int? frequency, int? perRaid, int? fill)
    {
        var wanted = (Frequency: Math.Clamp(frequency ?? _now.Frequency, 0, 1000), Max: Math.Clamp(perRaid ?? _now.Max, 0, 10), Fill: Math.Clamp(fill ?? _now.Fill, 10, 500));
        if (wanted == _now)
        {
            return;
        }

        try
        {
            var table = Core.Services.ReflectionUtil.GetService<LocationTable>();
            if (table == null)
            {
                ProLog.Info("Airdrops: the map table was not found, nothing is changed.");
                return;
            }

            var maps = 0;
            foreach (var location in table.GetDictionary().Values)
            {
                foreach (var plane in location?.Base?.AirdropParameters ?? [])
                {
                    if (!Plane.TryGetValue(plane, out var own))
                    {
                        Plane[plane] = own = (plane.PlaneAirdropChance ?? 0, plane.PlaneAirdropMax ?? 0);
                    }

                    plane.PlaneAirdropChance = Math.Min(1.0, own.Chance * wanted.Frequency / 100.0);
                    plane.PlaneAirdropMax = wanted.Max > 0 && own.Max > 0 ? wanted.Max : own.Max;
                    maps++;
                }
            }

            // the crate settings: each part on its own, a crate kind need not have all three (the radar crate has no weapons: that threw, 2026-12-06)
            var config = Core.Services.ReflectionUtil.GetService<AirdropConfig>();
            var kinds = 0;
            foreach (var crate in config?.Loot?.Values.ToList() ?? [])
            {
                if (crate == null)
                {
                    continue;
                }

                if (!Crates.TryGetValue(crate, out var own))
                {
                    Crates[crate] = own = (new[] { crate.ItemCount?.Min ?? 0, crate.ItemCount?.Max ?? 0 }, new[] { crate.WeaponPresetCount?.Min ?? 0, crate.WeaponPresetCount?.Max ?? 0 }, new[] { crate.ArmorPresetCount?.Min ?? 0, crate.ArmorPresetCount?.Max ?? 0 });
                }

                int Scaled(int value) => (int)Math.Round(value * wanted.Fill / 100.0);
                if (crate.ItemCount != null)
                {
                    crate.ItemCount.Min = Scaled(own.Items[0]);
                    crate.ItemCount.Max = Scaled(own.Items[1]);
                }

                if (crate.WeaponPresetCount != null)
                {
                    crate.WeaponPresetCount.Min = Scaled(own.Weapons[0]);
                    crate.WeaponPresetCount.Max = Scaled(own.Weapons[1]);
                }

                if (crate.ArmorPresetCount != null)
                {
                    crate.ArmorPresetCount.Min = Scaled(own.Armor[0]);
                    crate.ArmorPresetCount.Max = Scaled(own.Armor[1]);
                }

                kinds++;
            }

            if (config == null)
            {
                ProLog.Info("Airdrops: the server's crate settings were not found, only the planes are set.");
            }

            _now = wanted;
            ProLog.Info("TEST airdrops: chance " + wanted.Frequency + " %, per raid " + (wanted.Max > 0 ? wanted.Max.ToString() : "as the map has it") + ", crate fill " + wanted.Fill + " % (" + maps + " map(s), " + kinds + " crate kind(s)) - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("airdrops", e);
        }
    }
}
