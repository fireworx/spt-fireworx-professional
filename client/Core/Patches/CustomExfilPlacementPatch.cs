using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Comfort.Common;
using CommonAssets.Scripts.Game;
using EFT;
using EFT.Communications;
using EFT.Interactive;
using EFT.Interactive.SecretExfiltrations;
using EFT.UI;
using HarmonyLib;
using JsonType;
using SPTushonka.Reflection.Patching;
using UnityEngine;
using Professional.Core.Services;
using Professional.Shared.Data;
using Professional.Shared.Definitions;
using Professional.Shared.Enums;

namespace Professional.Core.Patches;

internal class CustomExfilPlacementPatch : ModulePatch
{
    public static bool ExtractsAppliedThisRaid;
    public static bool TransitsAppliedThisRaid;
    public static bool LocationDesyncedThisRaid;
    public static readonly Dictionary<int, CustomExfil> CustomTransitDefinitions = new();
    public static Dictionary<string, ExfiltrationPoint> ExfilPointTemplateCache = new();
    private const int PlacementRetryFrameBudget = 60;
    private static int _placementRetryFrames;
    internal static bool RaidInitCompletedThisRaid;
    private static bool _transitControllerMissingLogged;
    private static bool _transitTemplateMissingLogged;
    private static bool _exfilPointsMissingLogged;

    internal static void CountPlacementRetryFrame()
    {
        if (_placementRetryFrames < PlacementRetryFrameBudget)
        {
            _placementRetryFrames++;
        }
    }

    private static bool RetryBudgetExhausted()
    {
        return _placementRetryFrames >= PlacementRetryFrameBudget;
    }

    internal static void ResetPlacementRetryBudget()
    {
        _placementRetryFrames = 0;
        RaidInitCompletedThisRaid = false;
        _transitControllerMissingLogged = false;
        _transitTemplateMissingLogged = false;
        _exfilPointsMissingLogged = false;
    }

    /// <summary>5.0: the exit settings of the raid as the backend sent them (InitAllExfiltrationPoints): the entry points of the map are named there.</summary>
    private static Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BackendExitTriggerSettings> _backendExits;

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ExfiltrationController),
            nameof(ExfiltrationController.InitAllExfiltrationPoints));
    }

    [PatchPostfix]
    public static void Postfix(ExfiltrationController __instance, Il2CppInterop.Runtime.InteropTypes.Arrays.Il2CppReferenceArray<BackendExitTriggerSettings> settings)
    {
        RaidInitCompletedThisRaid = true;
        _backendExits = settings;

        if (ExtractsAppliedThisRaid && TransitsAppliedThisRaid)
        {
            return;
        }

        var gameWorld = Singleton<GameWorld>.Instance;
        var locationId = gameWorld?.LocationId;
        if (string.IsNullOrWhiteSpace(locationId))
        {
            ProCore.Log($"null locations");
            return;
        }

        if (!ProLocations.LookupTable.ContainsKey(locationId))
        {
            ProCore.Log($"Unknown location => {locationId}");
            return;
        }

        var raid = ProLocations.NormaliseMapName(locationId);
        if (raid == RaidLocation.Nil)
        {
            ProCore.Log($"Unknown Raid => {locationId}");
            return;
        }

        if (!LocationDesyncedThisRaid && DetectLocationDesync(__instance, settings, locationId))
        {
            LocationDesyncedThisRaid = true;
            ExtractsAppliedThisRaid = true;
            TransitsAppliedThisRaid = true;
        }

        ProCore.Log($"RefreshProfiStateBlocking");
        CommunicationService.RefreshProfiStateBlocking();
        ProCore.Log($"RefreshExfilStateBlocking");
        CommunicationService.RefreshExfilStateBlocking();

        if (LocationDesyncedThisRaid)
        {
            return;
        }

        ProCore.State.CustomExfils.TryGetValue(raid, out var exfils);
        if (exfils == null)
        {
            return;
        }

        exfils.TryGetValue(locationId, out var definitions);
        ApplyCustomExtracts(__instance, raid, definitions?.Where(x => !x.IsTransit).ToList());
        ApplyCustomTransits(gameWorld.TransitController, raid, definitions?.Where(x => x.IsTransit).ToList());
        FilterExtractions(__instance);
    }

    public static List<ExfiltrationPoint> ApplyCustomExtracts(ExfiltrationController controller, RaidLocation raid,
        List<CustomExfil> definitions, bool force = false)
    {
        var addedPoints = new List<ExfiltrationPoint>();

        if (ExtractsAppliedThisRaid && !force)
        {
            return addedPoints;
        }

        if (definitions == null || definitions.Count == 0)
        {
            ExtractsAppliedThisRaid = true;
            return addedPoints;
        }

        var pmcExfils = controller?.ExfiltrationPoints?.Where(x => x != null).ToList();
        if (pmcExfils == null || pmcExfils.Count == 0)
        {
            if (!RetryBudgetExhausted())
            {
                return addedPoints;
            }

            if (!_exfilPointsMissingLogged)
            {
                _exfilPointsMissingLogged = true;
                ProCore.LogError(
                    $"No exfiltration points exist on {raid} after {PlacementRetryFrameBudget} frames; " +
                    "custom extracts cannot be placed this raid.");
            }

            ExtractsAppliedThisRaid = true;
            return addedPoints;
        }

        foreach (var definition in definitions)
        {
            if (pmcExfils.Any(x =>
                    string.Equals(x.Settings?.Name, definition.DisplayName, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }

            var template = FindTemplateExfil(pmcExfils, definition, definitions);
            if (template == null)
            {
                ProCore.LogError($"No template exfil found for '{definition.Identifier}' on {raid}.");
                continue;
            }

            if (definition.HijackExfil)
            {
                template.gameObject.name = definition.Identifier;
                ConfigureHijackedClone(template, definition);
            }
            else
            {
                var cloneObject = UnityEngine.Object.Instantiate(template.gameObject);
                cloneObject.name = definition.Identifier;

                var clone = cloneObject.GetComponent<ExfiltrationPoint>();
                if (clone == null)
                {
                    ProCore.LogError(
                        $"Cloned object for '{definition.Identifier}' does not contain ExfiltrationPoint.");
                    UnityEngine.Object.Destroy(cloneObject);
                    continue;
                }

                cloneObject.transform.SetParent(template.transform.parent, true);
                cloneObject.transform.position = new Vector3(definition.X, definition.Y, definition.Z);
                cloneObject.transform.rotation = Quaternion.Euler(0f, definition.RotationY, 0f);
                cloneObject.SetActive(true);
                ConfigureExtractClone(clone, template, definition, pmcExfils.Count + 1);

                if (!clone.enabled || !cloneObject.activeInHierarchy)
                {
                    ProCore.LogError(
                        $"Clone '{definition.Identifier}' state after configure: component.enabled={clone.enabled}, activeInHierarchy={cloneObject.activeInHierarchy}. " +
                        "Another mods's patch likely threw an error. Forcing object to be enabled and active as a failover.");
                    cloneObject.SetActive(true);
                    clone.enabled = true;
                }

                if (!force)
                {
                    var mainPlayer = Singleton<GameWorld>.Instance?.MainPlayer;
                    if (mainPlayer == null)
                    {
                        ExfilService.PendingSpawnOverlapPoints.Add(clone);
                    }
                    else if (ExfilService.IsPlayerInsidePointTrigger(mainPlayer, clone))
                    {
                        ExfilService.SuppressedCustomExtractPointIds.Add(clone.GetInstanceID());
                    }
                }

                pmcExfils.Add(clone);
                addedPoints.Add(clone);
            }

            ProCore.Log(
                $"Added custom extract '{definition.DisplayName}' (identifier '{definition.Identifier}') using template '{template.Settings?.Name}'.");
        }

        controller.ExfiltrationPoints = pmcExfils.ToArray();
        ExtractsAppliedThisRaid = true;
        return addedPoints;
    }

    private static ExfiltrationPoint FindTemplateExfil(
        List<ExfiltrationPoint> pmcExfils,
        CustomExfil definition,
        List<CustomExfil> definitions)
    {
        // Hit cache first
        if (!string.IsNullOrWhiteSpace(definition.TemplateExitName))
        {
            if (ExfilPointTemplateCache.TryGetValue(definition.TemplateExitName, out ExfiltrationPoint cachedSpecific))
            {
                return cachedSpecific;
            }
        }

        if (ExfilPointTemplateCache.TryGetValue("preferred", out ExfiltrationPoint cachedPreferred))
        {
            return cachedPreferred;
        }

        if (ExfilPointTemplateCache.TryGetValue("fallback", out ExfiltrationPoint cachedFallback))
        {
            return cachedFallback;
        }
        // cache miss

        bool MatchesExplicitTemplate(ExfiltrationPoint x) =>
            string.Equals(x.Settings?.Name, definition.TemplateExitName, StringComparison.OrdinalIgnoreCase);

        bool IsGoodTemplate(ExfiltrationPoint x, bool requireActiveStatus)
        {
            if (x == null || x.Settings == null)
            {
                return false;
            }

            if (IsCustomExtract(x, definitions))
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(x.Settings.Name))
            {
                return false;
            }

            if (x is SharedExfiltrationPoint)
            {
                return false;
            }

            if (x.Switch != null)
            {
                return false;
            }

            if (x.Settings.ExfiltrationType != EExfiltrationType.Individual)
            {
                return false;
            }

            if (x.Requirements?.Length > 0)
            {
                return false;
            }

            if (ExfilService.IsVehicleTemplate(x))
            {
                return false;
            }

            if (x.Settings.Chance < 100f)
            {
                return false;
            }

            if (x.Settings.MinTime > 0f || x.Settings.MaxTime > 0f)
            {
                return false;
            }

            if (x.Settings.EventAvailable)
            {
                return false;
            }

            if (requireActiveStatus && x.Status == EExfiltrationStatus.NotPresent)
            {
                return false;
            }

            return true;
        }

        if (!string.IsNullOrWhiteSpace(definition.TemplateExitName))
        {
            var explicitTemplate = pmcExfils.FirstOrDefault(MatchesExplicitTemplate);
            if (explicitTemplate != null)
            {
                ExfilPointTemplateCache.Add(definition.TemplateExitName, explicitTemplate);
                return explicitTemplate;
            }
        }

        var preferred = pmcExfils.FirstOrDefault(x => IsGoodTemplate(x, requireActiveStatus: true));
        if (preferred != null)
        {
            ExfilPointTemplateCache.Add("preferred", preferred);
            return preferred;
        }

        var fallback = pmcExfils.FirstOrDefault(x => IsGoodTemplate(x, requireActiveStatus: false));
        if (fallback != null)
        {
            ExfilPointTemplateCache.Add("fallback", fallback);
            return fallback;
        }

        return null;
    }

    public static void ApplyCustomTransits(TransitController transitController, RaidLocation raid,
        List<CustomExfil> definitions, bool force = false)
    {
        if (TransitsAppliedThisRaid && !force)
        {
            return;
        }

        if (definitions == null || definitions.Count == 0)
        {
            // Empty means its applied, stops the per frame retry
            TransitsAppliedThisRaid = true;
            return;
        }

        if (transitController == null)
        {
            if (!RetryBudgetExhausted())
            {
                return;
            }

            if (!_transitControllerMissingLogged)
            {
                _transitControllerMissingLogged = true;
                ProCore.Log(
                    $"Transit controller is null on {raid} after {PlacementRetryFrameBudget} frames " +
                    "(transits are disabled for this raid); custom transit points will not be placed.");
            }

            TransitsAppliedThisRaid = true;
            return;
        }

        var lookup = transitController.pointsById;
        var existingTransitPoints = LocationScene.GetAllObjects<TransitPoint>().Where(x => x != null).ToList();
        if (existingTransitPoints.Count == 0)
        {
            if (!force && !RetryBudgetExhausted())
            {
                return;
            }

            if (!_transitTemplateMissingLogged)
            {
                _transitTemplateMissingLogged = true;
                ProCore.Log($"No TransitPoint in the {raid} scene to copy: the transit points are made from nothing.");
            }
        }
        foreach (var definition in definitions)
        {
            if (NativeExitReport.QuestNeedsExit(definition.Identifier))
            {
                continue; // the quest needs the native exit: it stays, and its transit to the hideout is left out
            }

            if (!definition.TransitPointId.HasValue)
            {
                ProCore.LogError($"Custom transit '{definition.Identifier}' is missing TransitPointId.");
                continue;
            }

            if (lookup.ContainsKey(definition.TransitPointId.Value)
                || existingTransitPoints.Any(x =>
                    x.parameters != null && x.parameters.id == definition.TransitPointId.Value))
            {
                // a transit point of the game that the data adopted (the same id): no clone, but the definition is known now, so its needs are checked (TransitNeedsPatch)
                CustomTransitDefinitions[definition.TransitPointId.Value] = definition;
                continue;
            }

            var template = existingTransitPoints.FirstOrDefault(x =>
                               definition.TemplateTransitId.HasValue && x.parameters != null &&
                               x.parameters.id == definition.TemplateTransitId.Value)
                           ?? existingTransitPoints.FirstOrDefault();

            // a map without any transit point (the Labyrinth): a trigger box with the component, as the game's points are
            var cloneObject = template != null ? UnityEngine.Object.Instantiate(template.gameObject) : BareTransit();
            cloneObject.name = definition.Identifier;
            cloneObject.SetActive(true);
            if (template != null)
            {
                cloneObject.transform.SetParent(template.transform.parent, true);
            }

            cloneObject.transform.position = new Vector3(definition.X, definition.Y, definition.Z);
            cloneObject.transform.rotation = Quaternion.Euler(0f, definition.RotationY, 0f);
            var clone = cloneObject.GetComponent<TransitPoint>();
            if (clone == null)
            {
                ProCore.LogError($"Cloned object for '{definition.Identifier}' does not contain TransitPoint.");
                UnityEngine.Object.Destroy(cloneObject);
                continue;
            }

            ConfigureTransitClone(clone, transitController, template != null ? template : clone, definition);
            lookup[definition.TransitPointId.Value] = clone;
            CustomTransitDefinitions[definition.TransitPointId.Value] = definition;

            ProCore.Log(
                $"Added custom transit '{raid}' (identifier '{definition.Identifier}') to '{definition.DestinationLocation}'.");
        }

        TransitsAppliedThisRaid = true;
    }

    /// <summary>
    /// The transit editor's APPLY NOW (author 2026-11-29): the transits of the running raid follow the server's list. The points the mod made are moved, or switched off when their transit
    /// is gone (and on again when it is back); new ones are made. Points of the game itself are not touched.
    /// </summary>
    internal static string ReapplyTransits(TransitController transitController, RaidLocation raid, List<CustomExfil> definitions)
    {
        if (transitController == null)
        {
            return null;
        }

        var lookup = transitController.pointsById;
        var wanted = definitions.Where(d => d.TransitPointId.HasValue).GroupBy(d => d.TransitPointId.Value).ToDictionary(g => g.Key, g => g.First());
        int moved = 0, off = 0, before = CustomTransitDefinitions.Count;
        foreach (var pair in CustomTransitDefinitions.ToList())
        {
            if (!lookup.TryGetValue(pair.Key, out var point) || point == null || point.gameObject.name != pair.Value.Identifier)
            {
                continue; // a point of the game
            }

            if (!wanted.TryGetValue(pair.Key, out var now))
            {
                off += point.gameObject.activeSelf ? 1 : 0;
                point.gameObject.SetActive(false);
                continue;
            }

            var position = new Vector3(now.X, now.Y, now.Z);
            if (!point.gameObject.activeSelf || Vector3.Distance(point.transform.position, position) > 0.05f)
            {
                moved++;
            }

            point.transform.position = position;
            point.transform.rotation = Quaternion.Euler(0f, now.RotationY, 0f);
            point.gameObject.SetActive(true);
            SizeZone(point, now);
            CustomTransitDefinitions[pair.Key] = now;
        }

        ApplyCustomTransits(transitController, raid, definitions, true);
        var missing = definitions.Count(d => !d.TransitPointId.HasValue || !lookup.ContainsKey(d.TransitPointId.Value));
        return (CustomTransitDefinitions.Count - before) + " new, " + moved + " moved, " + off + " switched off (" + definitions.Count + " in the list for this map" + (missing > 0 ? ", " + missing + " could not be set" : "") + ")";
    }

    private static GameObject BareTransit()
    {
        var made = new GameObject("ProTransit");
        made.SetActive(false);
        var layer = LayerMask.NameToLayer("Triggers");
        if (layer >= 0)
        {
            made.layer = layer;
        }

        var box = made.AddComponent<BoxCollider>();
        box.isTrigger = true;
        box.size = new Vector3(5f, 3f, 5f);
        box.center = new Vector3(0f, 1f, 0f);
        made.AddComponent<TransitPoint>();
        return made;
    }

    private static string ResolveTransitTargetId(CustomExfil definition)
    {
        var source = string.IsNullOrWhiteSpace(definition.AccessKeysSourceLocation)
            ? definition.DestinationLocation
            : definition.AccessKeysSourceLocation;

        var raid = ProLocations.NormaliseMapName(source);
        if (raid == RaidLocation.Nil
            || !ProLocations.Locations.TryGetValue(raid, out var ids)
            || ids.Count == 0)
        {
            ProCore.LogError(
                $"Custom transit '{definition.Identifier}' points at unknown location '{source}'; " +
                "its access keys cannot gate it.");
            return source;
        }

        return ids.First();
    }

    private static void ConfigureTransitClone(TransitPoint clone, TransitController controller,
        TransitPoint template, CustomExfil definition)
    {
        clone.Controller = controller;
        clone.Enabled = true;
        clone.IsActive = definition.IsActive;
        clone.parameters = new LocationSettings.Location.TransitParameters
        {
            id = definition.TransitPointId!.Value,
            active = definition.IsActive,
            name = definition.Identifier,
            description = string.IsNullOrWhiteSpace(definition.Description)
                ? definition.DisplayName
                : definition.Description,
            conditions = BuildTransitConditionsString(definition),
            activateAfterSec = definition.ActivateAfterSeconds,
            time = (ushort)Mathf.Clamp(Mathf.RoundToInt(definition.ExfiltrationTime), 1, ushort.MaxValue),
            target = ResolveTransitTargetId(definition),
            location = definition.DestinationLocation,
            events = definition.Events,
            hideIfNoKey = definition.HideIfNoKey,
            eventsEnable = definition.Events
        };

        // SPT 5.0: the template is a native point the game disabled ("no backend transit config"): the clone inherits the switched off
        // behaviour and colliders, so entering never fired. Everything the trigger needs is switched on again, and the state is logged.
        clone.enabled = true;
        var all = clone.GetComponentsInChildren<Collider>(true);
        foreach (var each in all)
        {
            each.enabled = true;
            if (!each.gameObject.activeSelf)
            {
                each.gameObject.SetActive(true);
            }
        }

        var collider = clone.GetComponent<Collider>();
        if (collider != null)
        {
            collider.enabled = true;
            collider.isTrigger = true;
        }

        ProCore.Log($"Transit clone '{definition.Identifier}': behaviour {(clone.enabled ? "on" : "off")}, " +
            $"{all.Length} collider(s) on, root {(collider == null ? "none" : collider.GetType().Name + " trigger=" + collider.isTrigger + " layer=" + collider.gameObject.layer)}.");

        var templateCollider = template.GetComponent<Collider>();
        if (collider is BoxCollider box && templateCollider is BoxCollider templateBox)
        {
            box.center = templateBox.center;
            //box.size = templateBox.size;
            // I hope this is not too small now. 
            // Going for 5x5m, and 2m high
            box.size = new Vector3(5f, templateBox.size.y, 5f);
        }

        SizeZone(clone, definition);
    }

    /// <summary>A zone with a size of its own (the editor), in metres around the point, whatever the scale of the copied object.</summary>
    private static void SizeZone(TransitPoint point, CustomExfil definition)
    {
        if (definition.Size <= 0f || !(point.GetComponent<Collider>() is BoxCollider box))
        {
            return;
        }

        var scale = point.transform.lossyScale;
        box.center = new Vector3(0f, box.center.y, 0f);
        box.size = new Vector3(definition.Size / Mathf.Max(0.01f, Mathf.Abs(scale.x)), box.size.y, definition.Size / Mathf.Max(0.01f, Mathf.Abs(scale.z)));
    }

    private static void ConfigureHijackedClone(ExfiltrationPoint template, CustomExfil definition)
    {
        template.Settings.Name = definition.DisplayName;
        template.Settings.Chance = 100f;

        if (template.Switch != null)
        {
            var sw = template.Switch;
            while (sw != null)
            {
                sw.Operatable = true;
                sw = sw.PreviousSwitch;
            }
        }

        if (definition.Requirements.Count > 0)
        {
            var added = BuildRequirements(definition, template);
            var existing = template.Requirements ?? Array.Empty<ExfiltrationRequirement>();

            var existingTransfer = existing.OfType<TransferItemRequirement>().FirstOrDefault();
            var addedTransfer = added.OfType<TransferItemRequirement>().FirstOrDefault();

            if (existingTransfer != null && addedTransfer != null)
            {
                existingTransfer.Count = addedTransfer.Count;
                existingTransfer.Id = addedTransfer.Id;
                if (!string.IsNullOrWhiteSpace(addedTransfer.RequirementTip))
                {
                    existingTransfer.RequirementTip = addedTransfer.RequirementTip;
                }

                added = added.Where(r => r is not TransferItemRequirement).ToArray();
            }

            if (added.Length > 0)
            {
                var merged = new ExfiltrationRequirement[existing.Length + added.Length];
                Array.Copy(existing, 0, merged, 0, existing.Length);
                Array.Copy(added, 0, merged, existing.Length, added.Length);
                template.Requirements = merged;
            }
        }
    }

    private static void ConfigureExtractClone(ExfiltrationPoint clone, ExfiltrationPoint template,
        CustomExfil definition, int idOffset)
    {
        var eligibleEntryPoints = BuildEligibleEntryPoints(definition, template);
        var settings = new BackendExitTriggerSettings
        {
            Name = definition.DisplayName,
            EntryPoints = string.Join(",", eligibleEntryPoints),
            ExfiltrationTime = definition.ExfiltrationTime,
            ExfiltrationType = EExfiltrationType.Individual,
            PassageRequirement = ERequirementState.None,
            PlayersCount = 0,
            Id = string.Empty,
            Count = 0,
            RequiredSlot = EFT.InventoryLogic.EquipmentSlot.FirstPrimaryWeapon,
            RequirementTip = string.Empty,
            MinTime = 0f,
            MaxTime = 0f,
            Chance = 100f,
            EventAvailable = false
        };

        clone.QueuedPlayers.Clear();
        clone.LoadSettings(template.Id.Add(idOffset + 1000), settings, true);
        clone.Requirements = BuildRequirements(definition, clone);

        clone.Settings.Name = definition.DisplayName;
        clone.Settings.EntryPoints = settings.EntryPoints;
        clone.Settings.Chance = 100f;
        clone.Settings.MinTime = 0f;
        clone.Settings.MaxTime = 0f;
        clone.Settings.EventAvailable = false;
        clone.EligibleEntryPoints = eligibleEntryPoints;
        clone.Reusable = true;
        clone.Switch = null;

        ExfilService.NormalizeExtractColliders(clone, template);

        clone.Enable();
        clone.EnableInteraction();
        clone.SetStatusLogged(EExfiltrationStatus.RegularMode, "PRO.CustomExfilPlacementPatch");

        var playerEntryDiag = Singleton<GameWorld>.Instance?.MainPlayer?.Profile?.Info?.EntryPoint ?? "<null>";
        ProCore.Log(
            $"Configured extract clone '{definition.Identifier}' (player entry='{playerEntryDiag}', enabled={clone.enabled}, activeInHierarchy={clone.gameObject.activeInHierarchy}, isActiveAndEnabled={clone.isActiveAndEnabled}) with EligibleEntryPoints=[{string.Join(", ", eligibleEntryPoints)}]");
    }

    private static string[] BuildEligibleEntryPoints(CustomExfil definition, ExfiltrationPoint template)
    {
        var eligible = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        AddEntryPoints(eligible, definition.EntryPoints);

        var syncedDefinition = TryGetSyncedDefinition(definition);
        if (syncedDefinition != null)
        {
            AddEntryPoints(eligible, syncedDefinition.EntryPoints);
        }

        if (eligible.Count == 0)
        {
            foreach (var entry in GetAllMapPmcEntryPoints())
            {
                eligible.Add(entry);
            }
        }

        if (eligible.Count == 0)
        {
            AddEntryPoints(eligible, template?.Settings?.EntryPoints);
        }

        // SPT 5.0: the points of the scene are not filled yet: the exit settings the backend sent for this raid name the entry points (all of them, the template's exit first)
        var backend = 0;
        if (eligible.Count == 0 && _backendExits != null)
        {
            foreach (var exit in _backendExits)
            {
                backend++;
                if (exit != null && (template?.Settings?.Name == null || exit.Name == template.Settings.Name))
                {
                    AddEntryPoints(eligible, exit.EntryPoints);
                }
            }

            if (eligible.Count == 0)
            {
                foreach (var exit in _backendExits)
                {
                    AddEntryPoints(eligible, exit?.EntryPoints);
                }
            }
        }

        if (eligible.Count == 0 && template?.EligibleEntryPoints != null)
        {
            foreach (var entryPoint in template.EligibleEntryPoints)
            {
                if (!string.IsNullOrWhiteSpace(entryPoint))
                {
                    eligible.Add(entryPoint.Trim().ToLowerInvariant());
                }
            }
        }

        var currentEntry = Singleton<GameWorld>.Instance?.MainPlayer?.Profile?.Info?.EntryPoint;
        if (!string.IsNullOrWhiteSpace(currentEntry))
        {
            eligible.Add(currentEntry.Trim().ToLowerInvariant());
        }

        if (eligible.Count == 0)
        {
            ProCore.LogError(
                $"BuildEligibleEntryPoints: resolved no entry points for '{definition.Identifier}' (template '{template?.Settings?.Name}', {backend} exit setting(s) of the backend).");
        }

        return eligible.ToArray();
    }

    private static void AddEntryPoints(HashSet<string> target, string entryPoints)
    {
        if (string.IsNullOrWhiteSpace(entryPoints))
        {
            return;
        }

        foreach (var entry in entryPoints.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            if (!string.IsNullOrWhiteSpace(entry))
            {
                target.Add(entry.Trim().ToLowerInvariant());
            }
        }
    }

    private static CustomExfil TryGetSyncedDefinition(CustomExfil definition)
    {
        var locationId = Singleton<GameWorld>.Instance?.LocationId;
        if (string.IsNullOrWhiteSpace(locationId))
        {
            return null;
        }

        var raid = ProLocations.NormaliseMapName(locationId);
        if (raid == RaidLocation.Nil)
        {
            return null;
        }

        if (!ProCore.State.CustomExfils.TryGetValue(raid, out var byMap) || byMap == null)
        {
            return null;
        }

        if (!byMap.TryGetValue(locationId, out var defs) || defs == null)
        {
            return null;
        }

        return defs.FirstOrDefault(x =>
            !x.IsTransit &&
            (
                string.Equals(x.Identifier, definition.Identifier, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(x.DisplayName, definition.DisplayName, StringComparison.OrdinalIgnoreCase)
            ));
    }

    private static IEnumerable<string> GetAllMapPmcEntryPoints()
    {
        var controller = Singleton<GameWorld>.Instance?.ExfiltrationController;
        var points = controller?.ExfiltrationPoints;
        if (points == null)
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var point in points)
        {
            if (point?.Settings == null)
            {
                continue;
            }

            if (point is SharedExfiltrationPoint)
            {
                continue;
            }

            if (point.Settings.ExfiltrationType != EExfiltrationType.Individual)
            {
                continue;
            }

            // SPT 5.0: at InitAllExfiltrationPoints the list of a point is still empty (and no player exists yet); its settings already name the entry points
            var entries = point.EligibleEntryPoints != null && point.EligibleEntryPoints.Length > 0
                ? point.EligibleEntryPoints.ToArray()
                : (point.Settings.EntryPoints ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries);

            foreach (var entry in entries)
            {
                if (string.IsNullOrWhiteSpace(entry))
                {
                    continue;
                }

                var normalized = entry.Trim().ToLowerInvariant();
                if (seen.Add(normalized))
                {
                    yield return normalized;
                }
            }
        }
    }

    private static ExfiltrationRequirement[] BuildRequirements(CustomExfil definition, ExfiltrationPoint point)
    {
        if (definition.Requirements.Count == 0)
        {
            return Array.Empty<ExfiltrationRequirement>();
        }

        var built = new List<ExfiltrationRequirement>();

        foreach (var reqDef in definition.Requirements)
        {
            var eftType = MapRequirementType(reqDef.Type);
            if (eftType == ERequirementState.None)
            {
                continue;
            }

            var req = ExfiltrationRequirement.CreateRequirement(eftType) as ExfiltrationRequirement;
            if (req == null)
            {
                ProCore.LogError($"Unsupported requirement '{reqDef.Type}' on '{definition.Identifier}'.");
                continue;
            }

            var reqId = reqDef.Id;
            if (eftType == ERequirementState.TransferItem && string.IsNullOrWhiteSpace(reqId))
            {
                reqId = Currencies.Ruble;
            }

            req.Requirement = eftType;
            req.Id = reqId;
            req.Count = reqDef.Count;
            req.RequirementTip = reqDef.RequirementTip;

            if (!string.IsNullOrWhiteSpace(reqDef.RequiredSlot)
                && Enum.TryParse<EFT.InventoryLogic.EquipmentSlot>(reqDef.RequiredSlot, true, out var slot))
            {
                req.RequiredSlot = slot;
            }

            req.Start(point);
            built.Add(req);
        }

        return built.ToArray();
    }

    private static string BuildTransitConditionsString(CustomExfil definition)
    {
        if (definition.Requirements == null || definition.Requirements.Count == 0)
        {
            return string.Empty;
        }

        var parts = new List<string>();
        foreach (var req in definition.Requirements)
        {
            if (req.Type != CustomExfilRequirementType.Cost)
            {
                continue;
            }

            var id = string.IsNullOrWhiteSpace(req.Id) ? Currencies.Ruble : req.Id;
            var shortName = (id + " ShortName").Localized();
            parts.Add(string.Format("EXFIL_Transfer".Localized(), shortName, req.Count));
        }

        return parts.Count == 0 ? string.Empty : string.Join(", ", parts);
    }

    private static bool IsCustomExtract(ExfiltrationPoint exfil, List<CustomExfil> definitions)
    {
        return !string.IsNullOrWhiteSpace(exfil?.Settings?.Name)
               && definitions
                   .Where(x => !x.IsTransit)
                   .Any(x => string.Equals(x.DisplayName, exfil.Settings.Name, StringComparison.OrdinalIgnoreCase));
    }

    private static ERequirementState MapRequirementType(CustomExfilRequirementType type)
    {
        return type switch
        {
            CustomExfilRequirementType.HasItem => ERequirementState.HasItem,
            CustomExfilRequirementType.EmptySlot => ERequirementState.Empty,
            CustomExfilRequirementType.Cost => ERequirementState.TransferItem,
            _ => ERequirementState.None
        };
    }

    private static bool DetectLocationDesync(ExfiltrationController controller,
        BackendExitTriggerSettings[] settings, string locationId)
    {
        var scenePoints = controller?.ExfiltrationPoints;
        if (scenePoints == null || scenePoints.Length == 0 || settings == null || settings.Length == 0)
        {
            return false;
        }

        var expectedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var setting in settings)
        {
            // SPT 5.0: the backend list holds only the extracts of PRO (PRO_...), not the native ones of the map, so they say nothing about the location
            if (!string.IsNullOrWhiteSpace(setting?.Name) && !setting.Name.StartsWith("PRO_", StringComparison.OrdinalIgnoreCase))
            {
                expectedNames.Add(setting.Name);
            }
        }

        if (expectedNames.Count == 0)
        {
            return false;
        }

        var total = 0;
        var matched = 0;
        var unmatched = new List<string>();
        foreach (var point in scenePoints)
        {
            var name = point?.Settings?.Name;
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            total++;
            if (expectedNames.Contains(name))
            {
                matched++;
            }
            else
            {
                unmatched.Add(name);
            }
        }

        // SPT 5.0: the backend list holds only a few entries (the extracts of PRO, by display name), not the exits of the map: it cannot tell the map
        if (total == 0 || matched * 2 >= total || expectedNames.Count * 2 < total)
        {
            return false;
        }

        ProCore.LogError(
            $"LOCATION DESYNC DETECTED (issue 136): gameWorld.LocationId claims '{locationId}' but only " +
            $"{matched}/{total} scene exfil points match that map's exit list [{string.Join(", ", expectedNames)}] " +
            $"(scene-only exits: {string.Join(", ", unmatched)}). Profi will NOT place custom " +
            "extracts/transits and will NOT hide native exits for this raid — all of the real map's " +
            "extracts stay available. Extract normally and report this raid (map shown may be wrong).");
        return true;
    }

    public static void FilterExtractions(ExfiltrationController __instance)
    {
        if (__instance == null)
        {
            return;
        }

        if (__instance.ExfiltrationPoints != null)
        {
            var natives = new List<NativeExitReport.Item>();
            foreach (var exfil in __instance.ExfiltrationPoints)
            {
                if (exfil == null)
                {
                    continue;
                }

                if (exfil.Settings != null && (ExfilService.IsCustomExfil(exfil.Settings) ||
                                               ExfilService.IsQuestNativeExfil(exfil.Settings)))
                {
                    continue;
                }

                if (exfil.Settings != null && !(exfil is SharedExfiltrationPoint) && !string.IsNullOrWhiteSpace(exfil.Settings.Name))
                {
                    var place = exfil.transform;
                    natives.Add(new NativeExitReport.Item { Name = exfil.Settings.Name, X = place.position.x, Y = place.position.y, Z = place.position.z, R = place.eulerAngles.y });
                }

                HideExfil(exfil);
            }

            NativeExitReport.Send(natives);
        }

        if (__instance.SecretExfiltrationPoints != null)
        {
            var kept = new List<SecretExfiltrationPoint>();
            foreach (var secret in __instance.SecretExfiltrationPoints)
            {
                if (secret == null)
                {
                    continue;
                }

                if (secret.Settings != null && ExfilService.IsQuestNativeExfil(secret.Settings))
                {
                    kept.Add(secret);
                    continue;
                }

                HideExfil(secret);
            }

            __instance.SecretExfiltrationPoints = kept.ToArray();
        }
    }

    private static void HideExfil(ExfiltrationPoint exfil)
    {
        if (exfil?.Settings == null)
        {
            return;
        }

        if (exfil is SharedExfiltrationPoint shared)
        {
            shared.EligibleEntryPoints = Array.Empty<string>();
            shared.Settings.EntryPoints = string.Empty;
            return;
        }

        if (exfil is SecretExfiltrationPoint secret)
        {
            secret.EligibleForPmc = false;
            secret.EligibleForScav = false;
            secret.SetStatusLogged(EExfiltrationStatus.Hidden, "PRO.HideExfil");
            DisableColliders(secret);
            return;
        }

        exfil.Settings.Chance = 0f;
        exfil.Settings.EntryPoints = string.Empty;
        exfil.EligibleEntryPoints = Array.Empty<string>();
        DisableColliders(exfil);

        if (MonoBehaviourSingleton<GameUI>.Instance?.TimerPanel != null)
        {
            exfil.DisableInteraction();
        }
    }

    private static void DisableColliders(ExfiltrationPoint exfil)
    {
        foreach (var collider in exfil.GetComponentsInChildren<Collider>(true))
        {
            collider.enabled = false;
        }
    }
}

internal class CustomExfilCleanupPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(GameWorld), nameof(GameWorld.OnDestroy));
    }

    // SPT 5.0 (IL2CPP): OnDestroy is a Unity message that the engine calls itself, a patch on it crashed the game when a raid map was loaded or left. The state is reset by Reset() when the
    // game world is gone (Plugin.Tick), the patch is not enabled any more.
    [PatchPrefix]
    private static void Prefix() => Reset();

    internal static void Reset()
    {
        CustomExfilPlacementPatch.TransitsAppliedThisRaid = false;
        CustomExfilPlacementPatch.ExtractsAppliedThisRaid = false;
        CustomExfilPlacementPatch.LocationDesyncedThisRaid = false;
        CustomExfilPlacementPatch.ResetPlacementRetryBudget();
        CustomExfilPlacementPatch.CustomTransitDefinitions.Clear();
        CustomExfilPlacementPatch.ExfilPointTemplateCache.Clear();
        ExfilService.SuppressedCustomExtractPointIds.Clear();
        ExfilService.PendingSpawnOverlapPoints.Clear();
        ActiveHealthControllerPatch.ResetFallDamageArming();
        ForcedSpawnService.Clear();
    }
}

internal class CustomTransitRetryPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(GameWorld), nameof(GameWorld.Update));
    }

    [PatchPostfix]
    private static void Postfix(GameWorld __instance)
    {
        if (CustomExfilPlacementPatch.LocationDesyncedThisRaid)
        {
            return;
        }

        if (!CustomExfilPlacementPatch.RaidInitCompletedThisRaid)
        {
            return;
        }

        if (CustomExfilPlacementPatch.ExtractsAppliedThisRaid && CustomExfilPlacementPatch.TransitsAppliedThisRaid)
        {
            return;
        }

        var locationId = __instance?.LocationId;
        if (string.IsNullOrWhiteSpace(locationId))
        {
            return;
        }

        if (!ProLocations.LookupTable.ContainsKey(locationId))
        {
            return;
        }

        var raid = ProLocations.NormaliseMapName(locationId);
        if (raid == RaidLocation.Nil)
        {
            return;
        }

        ProCore.State.CustomExfils.TryGetValue(raid, out var exfils);

        if (exfils == null)
        {
            CustomExfilPlacementPatch.ExtractsAppliedThisRaid = true;
            CustomExfilPlacementPatch.TransitsAppliedThisRaid = true;
            return;
        }

        exfils.TryGetValue(locationId, out var definitions);

        CustomExfilPlacementPatch.CountPlacementRetryFrame();

        var extractsWereApplied = CustomExfilPlacementPatch.ExtractsAppliedThisRaid;
        var transitsWereApplied = CustomExfilPlacementPatch.TransitsAppliedThisRaid;
        if (!extractsWereApplied)
        {
            CustomExfilPlacementPatch.ApplyCustomExtracts(__instance.ExfiltrationController, raid,
                definitions?.Where(x => !x.IsTransit).ToList());
        }

        if (!transitsWereApplied)
        {
            CustomExfilPlacementPatch.ApplyCustomTransits(__instance.TransitController, raid,
                definitions?.Where(x => x.IsTransit).ToList());
        }

        if (CustomExfilPlacementPatch.ExtractsAppliedThisRaid != extractsWereApplied ||
            CustomExfilPlacementPatch.TransitsAppliedThisRaid != transitsWereApplied)
        {
            CustomExfilPlacementPatch.FilterExtractions(__instance.ExfiltrationController);
        }
    }
}