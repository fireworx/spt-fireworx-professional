using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// The raid has the models loaded only for what was in it at its start. A thing that came into the gear later (dragged from the stash screen or out of a message) has none: using it breaks the
/// hands (2026-11-30: planting an MS2000 marker from a message, the camera threw every frame and no menu opened). So every kind that shows up in the carried gear is loaded.
/// </summary>
internal static class CarriedBundles
{
    private static readonly HashSet<string> Loaded = new HashSet<string>();
    private static GameWorld _world;
    private static float _next;
    private static bool _busy, _started;

    internal static async void Tick()
    {
        if (_busy || Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 1f;
        var world = Singleton<GameWorld>.Instance;
        var equipment = world?.MainPlayer?.Profile?.Inventory?.Equipment;
        if (equipment == null || !Plugin.IsInRaid())
        {
            return;
        }

        if (!ReferenceEquals(world, _world))
        {
            _world = world;
            _started = false;
            Loaded.Clear();
        }

        _busy = true;
        try
        {
            var fresh = equipment.GetAllItems().Where(i => !Loaded.Contains(i.TemplateId.ToString())).GroupBy(i => i.TemplateId.ToString()).Select(g => g.First()).ToList();
            if (fresh.Count == 0)
            {
                return;
            }

            var resources = fresh.SelectMany(i => i.Template.AllResources).ToArray();
            if (resources.Length > 0)
            {
                await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid, ObjectsFactory.AssemblyType.Local, resources, JobYieldPriority.General);
            }

            foreach (var item in fresh)
            {
                Loaded.Add(item.TemplateId.ToString());
            }

            if (_started)
            {
                Plugin.Log("TEST carried bundles: loaded " + string.Join(", ", fresh.Take(8).Select(i => i.ShortName.Localized())) + " (new in the gear) - ok.");
            }

            _started = true;
        }
        catch (Exception e)
        {
            _next = Time.unscaledTime + 10f;
            Plugin.LogError("Models of the carried things could not be loaded: " + e.Message);
        }
        finally
        {
            _busy = false;
        }
    }
}