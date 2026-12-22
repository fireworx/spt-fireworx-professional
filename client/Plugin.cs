using System;
using System.IO;
using BepInEx;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Configuration;
using BepInEx.Unity.IL2CPP.Utils;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using UnityEngine;
using UnityEngine.Rendering;

namespace Professional;

/// <summary>
/// Addon for the Profi mod: trader exits no longer end the raid, they offer the trader screen;
/// the hideout exit offers a menu. Profi itself is not modified, its exfil trigger is patched on top.
/// </summary>
[BepInPlugin("com.fireworx.professional", "FireWorx-PROFESSIONAL", "3.0.0")]
public class Plugin : BasePlugin
{
    public static Plugin Instance { get; private set; }
    private static ManualLogSource _log;

    private static ConfigEntry<float> _promptOffset;
    private static ConfigEntry<float> _extractionTime;
    private static ConfigEntry<float> _poiDistance;
    private static ConfigEntry<float> _transitTime;
    public static float TransitTimeSeconds => _transitTime?.Value ?? 1f;
    public static float PoiDistance => _poiDistance?.Value ?? 40f;
    private static ConfigEntry<bool> _debugUnityErrors;
    private static ConfigEntry<bool> _fileLog;
    private static ConfigEntry<bool> _instantHealing;
    private static ConfigEntry<int> _healTime, _timeSpeed, _keepRate, _moveHideout;
    private static ConfigEntry<bool> _mailForever;
    private static ConfigEntry<KeyCode> _waitCancel;
    private static ConfigEntry<bool> _instantEating;
    private static ConfigEntry<int> _magazineSpeed;
    private static ConfigEntry<int> _staminaDrain;
    private static ConfigEntry<string> _siphonMilitaryWords, _siphonHeavyWords;
    private static ConfigEntry<float> _siphonMilitaryFactor, _siphonHeavyFactor;
    private static ConfigEntry<int> _drainPercent;
    private static ConfigEntry<bool> _dropBackpack, _dropVest, _dropWeapons, _dropHeadgear, _dropPockets, _deathGearStays, _defibUsedUp, _hideUnknownDoors, _manualMarkLoot, _autoHeal, _autoFood, _handbookKnown, _showCrosshair;
    private static ConfigEntry<int> _searchTime;
    private static ConfigEntry<int> _ammoWeight;
    private static ConfigEntry<float> _limitFactor;
    private static ConfigEntry<int> _ammoStacks;
    private static ConfigEntry<bool> _skipRaidSettings;
    private static ConfigEntry<bool> _directStart;
    private static ConfigEntry<float> _sleepEnergy;
    private static ConfigEntry<float> _sleepHydration;
    private static ConfigEntry<bool> _traderLevel;
    private static ConfigEntry<bool> _skillLevel;
    private static ConfigEntry<bool> _questWait;
    private static ConfigEntry<bool> _surgeryLock;
    public static bool BlockMovementDuringSurgery => _surgeryLock?.Value ?? false;
    private static ConfigEntry<int> _barterStacks;
    private static ConfigEntry<bool> _regenOn, _noWalkBob, _botNeeds, _noBushSlow;
    private static ConfigEntry<int> _swayRemoval, _inertiaRemoval, _instantAim;
    private static ConfigEntry<bool> _zoneProtect;
    private static ConfigEntry<int> _regenFactor;
    private static ConfigEntry<float> _regenBlackHours;
    private static ConfigEntry<float> _gymEnergy;
    private static ConfigEntry<float> _gymHydration;
    private static ConfigEntry<float> _gymPoints;
    private static ConfigEntry<float> _gymBonusPoints;
    private static ConfigEntry<int> _gymBonusLevel;
    private static ConfigEntry<int> _gymMaxSkill;
    private static ConfigEntry<float> _gymSoreHours;
    private static ConfigEntry<float> _gymCooldownDays;
    private static ConfigEntry<float> _gymDrainFactor;
    private static ConfigEntry<bool> _gymSevere;
    public static ConfigEntry<bool> PauseWorldWhileBuilding;
    private static ConfigEntry<bool> _keepRaidTime;
    private static ConfigEntry<bool> _fastTravel;
    private static ConfigEntry<bool> _delivery;
    private static ConfigEntry<int> _rublesPerSlot;
    private static ConfigEntry<float> _hoursPerTransit;
    private static ConfigEntry<string> _mapLayout;
    private static ConfigEntry<bool> _forceMapRequirement;
    private static ConfigEntry<bool> _onlyUsedTransits;
    private static ConfigEntry<bool> _onlyMetTraders;
    private static ConfigEntry<string> _bedPrices;
    private static ConfigEntry<string> _stashRentPrices;
    private static ConfigEntry<KeyboardShortcut> _scanKey;
    private static ConfigEntry<bool> _siphon;
    private static ConfigEntry<float> _siphonSeconds;
    private static ConfigEntry<bool> _siphonPlant;
    private static ConfigEntry<int> _siphonEmpty;
    private static ConfigEntry<int> _siphonMin;
    private static ConfigEntry<int> _siphonMax;
    private static ConfigEntry<int> _waterHours;

    private static ConfigEntry<int> _craftPercent;
    private static ConfigEntry<float> _barterMultiplier;
    private static ConfigEntry<int> _barterMinimum;
    private static ConfigEntry<int> _bitcoinHours;
    // sorts after all other sections in the BepInEx menu (it lists them by name)
    private const string DebugSection = "Z Debug";
    private static string _logPath;
    private static string _runFolder; // the context files of this run (logs\<run>)
    internal static string LogPath => _logPath;
    private static readonly object LogGate = new object();

    private static ConfigEntry<float> _repairFactor, _kitUnit;
    public static float RepairPriceFactor => _repairFactor?.Value ?? 0.35f;
    public static float KitDurabilityPerUnit => _kitUnit?.Value ?? 1f;
    private static ConfigEntry<bool> _zoneWindow;
    private static ConfigEntry<bool> _zonePrompt;
    private static ConfigEntry<bool> _debugTravel, _debugMenu, _markTransits, _markArrivals;
    private static ConfigEntry<KeyboardShortcut> _debugMenuKey;
    private static ConfigEntry<KeyboardShortcut> _cheatKey;
    public static KeyboardShortcut CheatKey => _cheatKey?.Value ?? new KeyboardShortcut(KeyCode.F1);
    private static ConfigEntry<KeyboardShortcut> _debugTravelKey;
    private static ConfigEntry<bool> _autoWishlist, _startAuto;
    public static int AmmoWeightPercent => _ammoWeight?.Value ?? 100;
    public static int AmmoStackMultiplier => _ammoStacks?.Value ?? 10;
    public static float WeightLimitMultiplier => _limitFactor?.Value ?? 1f;
    public static bool DropBackpackOnDeath => _dropBackpack?.Value ?? true;
    public static bool DefibrillatorUsedUp => _defibUsedUp?.Value ?? false;
    public static bool DropVestOnDeath => _dropVest?.Value ?? true;
    public static bool DropWeaponsOnDeath => _dropWeapons?.Value ?? true;
    public static bool DropHeadgearOnDeath => _dropHeadgear?.Value ?? true;
    public static bool DropPocketsOnDeath => _dropPockets?.Value ?? true;
    public static int DrainPercent => _drainPercent?.Value ?? 100;
    public static bool DeathGearStays => _deathGearStays?.Value ?? true;

    /// <summary>The locked doors of the DynamicMaps map whose key the player does not know yet are left out (author 2026-11-24; default on).</summary>
    public static bool HideUnknownDoors => _hideUnknownDoors?.Value ?? true;

    /// <summary>Immersion (author 2026-11-25, default off): DynamicMaps does not show the dropped vests and backpacks by itself, the player marks his loot with the marker button.</summary>
    public static bool ManualMarkLoot => _manualMarkLoot?.Value ?? false;
    private static ConfigEntry<bool> _hideBodies;
    private static ConfigEntry<bool> _hideQuests;
    public static bool HideUnknownQuests => _hideQuests?.Value ?? false;
    public static bool HideStrangerBodies => _hideBodies?.Value ?? true;

    /// <summary>Immersion (author 2026-11-25, default on): the add-on shows its crosshair; off = none.</summary>
    public static bool ShowCrosshair => _showCrosshair?.Value ?? true;
    public static bool CorpsesFreezeSooner => _corpsesFreezeSooner?.Value ?? true;
    private static ConfigEntry<bool> _corpsesFreezeSooner, _noArenaLoot;

    /// <summary>Immersion (author 2026-11-25): how long searching a container or body takes, in percent of the game's time; 100 = as the game does it, 0 = at once.</summary>
    public static int SearchTimePercent => _searchTime?.Value ?? 100;

    /// <summary>Safety switch: off = a medical item is used as it is (no automatic choice of item and body part).</summary>
    public static bool AutoHeal => _autoHeal?.Value ?? true;
    /// <summary>The old scans of the transit points (TransitTime.Tick): off, the patch does the work. A fallback for later tests.</summary>
    public static bool TransitScanFallback => false;
    public static bool AutoFood => _autoFood?.Value ?? true;
    private static ConfigEntry<int> _autoFoodLimit;
    public static int AutoFoodLimit => _autoFoodLimit?.Value ?? 80;

    /// <summary>Safety switch: off = the game plays its own weapon animation on opening/closing the inventory and a weapon can fire with it open (the two patches of ours do nothing).</summary>
    /// <summary>Safety switch: on = no weapon animation when a part is attached or taken off in the Modify of the add-on (author 2026-11-28).</summary>
    /// <summary>Safety switch: on = a weapon with a vital part missing (as the game says it) does not fire (author 2026-11-28).</summary>
    /// <summary>Immersion setting (off by default): the handbook window shows only what the profile has examined (author 2026-11-28).</summary>
    public static bool HandbookOnlyKnown => _handbookKnown?.Value ?? false;
    // the switch Weapon Needs All Parts is archived (author 2026-12-03): an unusable weapon cannot be put into a weapon slot any more; the ban on shooting stays as a safety
    public static bool NeedAllParts => true;
    // the two safety switches of the hand animations are archived (author 2026-12-03): both stay on for good, see notes/archiv/SAFETY-SWITCHES-animations.md
    private static ConfigEntry<bool> _noModAnimation;
    public static bool NoModAnimation => _noModAnimation?.Value ?? false;
    public static bool NoInventoryWeaponAnimation => true;
    /// <summary>Immersion (author 2026-11-25): how long filling and emptying a magazine takes in percent of the game's own time; 100 = as the game does it, 0 = at once.</summary>
    public static int MagazineLoadTimePercent => _magazineSpeed?.Value ?? 100;
    /// <summary>Immersion (author 2026-11-26): how much stamina walking, sprinting, jumping, climbing, aiming and holding the breath use, in percent of the game's own drain; 100 = as the game does it, 0 = none.</summary>
    public static int StaminaDrainPercent => _staminaDrain?.Value ?? 100;
    public static bool InstantEating => _instantEating?.Value ?? false;
    public static bool InstantHealing => _instantHealing?.Value ?? false;
    public static int WeaponSwayRemoval => _swayRemoval?.Value ?? 0;
    public static int WeaponInertiaRemoval => _inertiaRemoval?.Value ?? 0;
    private static ConfigEntry<int> _freeLookH, _leanDegrees;
    public static int LeanDegrees => _leanDegrees?.Value ?? 0;
    public static int FreeLookHorizontal => _freeLookH?.Value ?? 0;
    /// <summary>The hunger and thirst of the bots, fixed (author 2026-12-13, no setting): 5 % of the maximum energy and water are lost per minute (author 2026-12-13: 10 % was too fast).</summary>
    public const float BotNeedsLossPerMinute = 0.05f;
    public static bool BotNeedsOn => _botNeeds?.Value ?? false;
    // the aura that draws scavs and PMCs towards the player (author 2026-12-13)
    private static ConfigEntry<bool> _botDrift;
    private static ConfigEntry<int> _botDriftRadius, _botDriftSeconds;
    public static bool BotDriftOn => _botDrift?.Value ?? true;
    public static float BotDriftRadius => _botDriftRadius?.Value ?? 300;
    public static float BotDriftSeconds => _botDriftSeconds?.Value ?? 120;
    private static ConfigEntry<int> _ownSounds, _botSounds, _worldSounds, _windSounds, _rainSounds;
    public static int OwnSoundsPercent => _ownSounds?.Value ?? 100;
    public static int BotSoundsPercent => _botSounds?.Value ?? 100;
    public static int WorldSoundsPercent => _worldSounds?.Value ?? 100;
    public static int WindSoundsPercent => _windSounds?.Value ?? 100;
    public static int RainSoundsPercent => _rainSounds?.Value ?? 100;
    public static bool NoBushSlowdown => _noBushSlow?.Value ?? false;
    public static bool NoWeaponWalkBob => _noWalkBob?.Value ?? false;
    public static int InstantAimingPercent => _instantAim?.Value ?? 0;
    private static ConfigEntry<int> _instantLean;
    private static ConfigEntry<int> _weightSlow;
    private static ConfigEntry<int> _moveInertia;
    public static int MovementInertiaPercent => _moveInertia?.Value ?? 100;
    private static ConfigEntry<int> _fallDamage;
    private static ConfigEntry<bool> _surviveAtTrader;
    public static bool SurviveAtTrader => _surviveAtTrader?.Value ?? true;
    public static int FallDamagePercent => _fallDamage?.Value ?? 100;
    public static int WeightSlowdownPercent => _weightSlow?.Value ?? 100;
    public static int InstantLeaningPercent => _instantLean?.Value ?? 0;
    public static int HealTimePercent => _healTime?.Value ?? 100;
    public static int RaidTimeFactor => _timeSpeed?.Value ?? 7;
    public static int KeepRatePercent => _keepRate?.Value ?? 50;
    public static int MoveHideoutDays => _moveHideout?.Value ?? 3;
    public static bool MessagesNeverExpire => _mailForever?.Value ?? true;
    public static KeyCode HealCancelKey => _waitCancel?.Value ?? KeyCode.R;
    public static bool ZoneMenuWindow => _zoneWindow?.Value ?? true;
    /// <summary>The prompt of a zone or of a door (hideout, traders) that hangs at the crosshair; off by default: the HIDEOUT / TRADER tab of the PRO window has everything (author 2026-12-02).</summary>
    public static bool ShowZonePrompt => _zonePrompt?.Value ?? false;
    public static bool AutoWishlist => _autoWishlist?.Value ?? true;
    public static bool StartAutostart => _startAuto?.Value ?? false;
    internal static void SetStartAutostart(bool on) { if (_startAuto != null) { _startAuto.Value = on; } }
    public static bool DebugTravelEnabled => (_debugTravel?.Value ?? false) && DebugAccess.Allowed;
    public static bool DebugMenuEnabled => (_debugMenu?.Value ?? false) && DebugAccess.Allowed;
    public static bool DebugTransitMarkers => DebugMenuEnabled && (_markTransits?.Value ?? true);
    public static bool DebugArrivalMarkers => DebugMenuEnabled && (_markArrivals?.Value ?? true);
    public static KeyboardShortcut DebugMenuKey => _debugMenuKey?.Value ?? new KeyboardShortcut(KeyCode.F2);
    public static KeyboardShortcut DebugTravelKey => _debugTravelKey?.Value ?? new KeyboardShortcut(KeyCode.F3);
    private static ConfigEntry<int> _rollingHours, _containerHours, _rollingPercent, _looseAmount, _containerAmount;
    public static int LooseLootPercent => _looseAmount?.Value ?? 50;
    public static int ContainerLootPercent => _containerAmount?.Value ?? 50;
    /// <summary>Rolling Loot is always on (author 2026-12-13: no setting any more).</summary>
    public static bool RollingLootOn => true;
    public static int LooseRefillHours => _rollingHours?.Value ?? 36;
    public static int ContainerRefillHours => _containerHours?.Value ?? 36;
    /// <summary>Rolling Loot works at any distance from you (author 2026-12-13).</summary>
    public static int RollingLootDistance => 0;
    public static int RollingLootPercent => _rollingPercent?.Value ?? 80;
    private static ConfigEntry<bool> _everyoneFights;
    public static bool EveryoneFights => _everyoneFights?.Value ?? false;
    private static ConfigEntry<bool> _autoBotCap;
    private static ConfigEntry<bool> _botCycle;
    private static ConfigEntry<int> _airFrequency, _airPerRaid, _airFill;
    private static ConfigEntry<bool> _keepFull;
    private static ConfigEntry<int> _keepFullSeconds;

    /// <summary>Seconds between two new bots of Keep Raid Full (setting, 60 to 300).</summary>
    public static float KeepFullSeconds => _keepFullSeconds?.Value ?? 180;
    /// <summary>
    /// Fika (multiplayer) is installed (author 2026-12-06, PLAN-FIKA). Then the raid starts the way Fika has it (its host / join screens), and what would write the world of one player
    /// alone (kept loot, kept bots, bots added to the raid, the changed start flow) stays off until the addon FireWorx-PRO-Fika takes over.
    /// </summary>
    public static bool FikaHere => Chainloader.PluginInfos.ContainsKey("com.fika.core");

    public static bool KeepRaidFull => !FikaHere && (_keepFull?.Value ?? false);
    /// <summary>The bots alive at the end of a raid are there again (author 2026-12-13: always, no setting); not with Fika.</summary>
    public static bool BotsPersist => !FikaHere;
    private static ConfigEntry<int> _botNightMin;
    public static bool BotDayNightCycle => _botCycle?.Value ?? false;
    public static int BotNightMinimum => _botNightMin?.Value ?? 5;
    private static ConfigEntry<int> _botFps, _botCapMin, _botCapMax, _botMinutes, _botDropPercent, _botDropSeconds;
    public static bool AutoBotCap => _autoBotCap?.Value ?? false;
    public static int BotTargetFps => _botFps?.Value ?? 60;
    public static int BotCapMinimum => _botCapMin?.Value ?? 8;
    private static ConfigEntry<int> _pmcGroupChance, _pmcGroupMax, _spawnDistance;
    public static int PmcGroupChance => _pmcGroupChance?.Value ?? 10;
    public static int PmcGroupMax => _pmcGroupMax?.Value ?? 2;
    public static int SpawnDistance => _spawnDistance?.Value ?? 80;
    private static ConfigEntry<bool> _weeklyBoss;
    public static bool WeeklyBossPerMap => _weeklyBoss?.Value ?? true;
    public static int BotCapMaximum => _botCapMax?.Value ?? 40;
    public static int BotCheckMinutes => _botMinutes?.Value ?? 5;
    public static int BotDropPercent => _botDropPercent?.Value ?? 10;
    public static int BotDropSeconds => _botDropSeconds?.Value ?? 3;
    /// <summary>Tells the server the production times set in the BepInEx menu (0 = the server's own data).</summary>
    public static void PushRules()
    {
        try
        {
            var body = Newtonsoft.Json.JsonConvert.SerializeObject(new { WaterSeconds = (_waterHours?.Value ?? 8) * 3600f, BitcoinSeconds = (_bitcoinHours?.Value ?? 40) * 3600f, CraftPercent = (double)(_craftPercent?.Value ?? 100), BarterMultiplier = (double)(_barterMultiplier?.Value ?? 1f), BarterMinPercent = (double)(_barterMinimum?.Value ?? 75), LootHours = (double)LootHours, RaidTimeFactor = (double)RaidTimeFactor, RollingLoot = RollingLootOn, LooseLootPercent = LooseLootPercent, ContainerLootPercent = ContainerLootPercent, AmmoStacks = AmmoStackMultiplier, BarterStacks = BarterStackMultiplier, FoodStacks = FoodStackMultiplier, MedStacks = MedicalStackMultiplier, TraderLevelRequired = TraderLevelRequired, SkillLevelRequired = SkillLevelRequired, QuestWaitOriginal = QuestWaitOriginal, KeyUses = KeyUsesSetting, BotDifficulty = BotDifficultyLevel, BodiesStay = true, OtherBodies = 100, SearchedBodyHours = _searchedBodyHours?.Value ?? 24, AirdropFrequency = _airFrequency?.Value ?? 100, AirdropMax = _airPerRaid?.Value ?? 0, AirdropFill = _airFill?.Value ?? 100, NoArenaLoot = _noArenaLoot?.Value ?? true });
            SPTushonka.Common.Http.RequestHandler.PostJson("/pro/rules", body);
        }
        catch (Exception e)
        {
            LogError("Could not send the production times: " + e.Message);
        }
    }

    public static bool SiphonEnabled => _siphon?.Value ?? true;
    public static float SiphonSeconds => _siphonSeconds?.Value ?? 1f;
    public static bool SiphonUsesPlantTime => _siphonPlant?.Value ?? true;
    public static int SiphonEmptyChance => _siphonEmpty?.Value ?? 25;
    public static int SiphonMin => _siphonMin?.Value ?? 1;
    public static int SiphonMax => _siphonMax?.Value ?? 15;
    public static string SiphonMilitaryWords => _siphonMilitaryWords?.Value ?? "t_90,t90,btr,bmp,brdm,apc,military";
    public static string SiphonHeavyWords => _siphonHeavyWords?.Value ?? "kalmar,k702,kirovets,excavator,digger,bulldozer,dozer,crane,loader,mixer,dumper,forklift,jcb,tractor,barrel,drum,tonne";
    public static float SiphonMilitaryFactor => _siphonMilitaryFactor?.Value ?? 3f;
    public static float SiphonHeavyFactor => _siphonHeavyFactor?.Value ?? 2f;
    public static bool DeliveryEnabled => _delivery?.Value ?? true;
    public static bool FastTravelEnabled => _fastTravel?.Value ?? true;
    public static int RublesPerSlot => _rublesPerSlot?.Value ?? 5000;
    public static float HoursPerTransit => _hoursPerTransit?.Value ?? 2.5f;
    public static string MapLayout => _mapLayout?.Value;
    public static bool OnlyMetTraders => _onlyMetTraders?.Value ?? true;
    public static bool OnlyUsedTransits => _onlyUsedTransits?.Value ?? true;
    public static bool LiveMapOn => _forceMapRequirement?.Value ?? true;

    /// <summary>The price for a trader loyalty level from "level2,level3,level4" (level 1: not offered, above 4: the last one).</summary>
    private static long? ByLevel(string list, int level)
    {
        if (level < 2)
        {
            return null;
        }

        var parts = (list ?? "").Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return null;
        }

        return long.TryParse(parts[Math.Min(level - 2, parts.Length - 1)].Trim(), out var price) ? price : (long?)null;
    }

    /// <summary>Roubles for one hour in the bed of a trader of this level (null: no bed yet).</summary>
    public static long? BedPrice(int level) => ByLevel(_bedPrices?.Value ?? "20000,15000,10000", level);

    /// <summary>Roubles for 7 days of the rented stash at a trader of this level (null: not offered yet).</summary>
    public static long? StashRentPrice(int level) => ByLevel(_stashRentPrices?.Value ?? "100000,75000,50000", level);
    public static bool KeepRaidTime => _keepRaidTime?.Value ?? true;
    public static float SleepEnergy => _sleepEnergy?.Value ?? 4f;
    public static int BarterStackMultiplier => _barterStacks?.Value ?? 1;
    private static ConfigEntry<int> _foodStacks, _medStacks;
    public static int FoodStackMultiplier => _foodStacks?.Value ?? 1;
    public static int MedicalStackMultiplier => _medStacks?.Value ?? 1;
    public static bool QuestWaitOriginal => _questWait?.Value ?? false;
    private static ConfigEntry<bool> _traderMarkers;
    private static ConfigEntry<float> _traderMarkerDistance;
    private static ConfigEntry<bool> _hideoutMarker, _transitMarkers, _lootMarkers, _questMarkers, _showFps;
    private static ConfigEntry<int> _eatSpeed, _healSpeed;
    /// <summary>Immersion (author 2026-11-28): how fast the player may walk while he eats or drinks (percent of the walking speed, no sprinting); 100 = no limit.</summary>
    public static int EatSpeedPercent => _eatSpeed?.Value ?? 75;
    /// <summary>Immersion (author 2026-11-28): the same while he treats himself with medical items; 100 = no limit.</summary>
    public static int HealSpeedPercent => _healSpeed?.Value ?? 50;
    /// <summary>General (author 2026-11-28): the frame counter of the game is switched on by itself (the console command "fps 1"); default on.</summary>
    public static bool ShowFps => _showFps?.Value ?? true;
    /// <summary>Immersion (author 2026-11-28): markers at the places of the quests in progress (a square where to go, an upside-down triangle where to place or pick up) and a note at the zones to kill in; default on.</summary>
    public static bool QuestMarkersOn => _questMarkers?.Value ?? true;
    /// <summary>Immersion (author 2026-11-28): small squares at bodies (40 m), containers (10 m) and loose loot (5 m) in sight; default on. Replaces the outlines.</summary>
    public static bool LootMarkersOn => _lootMarkers?.Value ?? true;
    /// <summary>Immersion (author 2026-11-28): a floating marker at the door of the hideout; default on.</summary>
    public static bool HideoutMarkerOn => _hideoutMarker?.Value ?? true;
    /// <summary>Immersion (author 2026-11-28): floating markers at transits (green = the way is known, red = not) and at the exits of the game; default on.</summary>
    public static bool TransitMarkersOn => _transitMarkers?.Value ?? true;
    /// <summary>Immersion (author 2026-11-28): floating markers at the doors of traders (green = met, red = not met); default on.</summary>
    public static bool TraderMarkersOn => _traderMarkers?.Value ?? true;
    public static float TraderMarkerDistance => _traderMarkerDistance?.Value ?? 40f;
    private static ConfigEntry<int> _keyUses;
    private static ConfigEntry<int> _botDifficulty;
    // the bodies of dead bots in the kept loot (author 2026-12-11: before only in pro.json of the server)
    private static ConfigEntry<int> _searchedBodyHours;
    /// <summary>The difficulty of the bots (author 2026-12-11): 0 easy, 1 normal (default), 2 hard, 3 impossible.</summary>
    public static int BotDifficultyLevel => Math.Max(0, Math.Min(3, _botDifficulty?.Value ?? 1));
    public static BotDifficulty SpawnDifficulty => BotDifficultyLevel switch { 0 => BotDifficulty.easy, 2 => BotDifficulty.hard, 3 => BotDifficulty.impossible, _ => BotDifficulty.normal };
    /// <summary>Immersion (author 2026-11-28): how often a key opens a door; 0 = no limit (default), 1 to 40 = that many, -1 = as the game has it.</summary>
    public static int KeyUsesSetting => _keyUses?.Value ?? 0;
    public static bool TraderLevelRequired => _traderLevel?.Value ?? true;
    public static bool SkillLevelRequired => _skillLevel?.Value ?? true;
    /// <summary>The loot of a map is kept for good (author 2026-12-13: no setting any more); Rolling Loot renews it.</summary>
    public static int LootHours => 0;
    public static bool RegenOn => _regenOn?.Value ?? true;
    /// <summary>In a hideout or trader zone: immortal, invisible to the bots, no hunger or thirst.</summary>
    public static bool ZoneProtectOn => _zoneProtect?.Value ?? true;
    public static int RegenFactor => _regenFactor?.Value ?? 100;
    public static float RegenBlackHours => _regenBlackHours?.Value ?? 2f;
    public static float SleepHydration => _sleepHydration?.Value ?? 6f;
    public static float GymEnergy => _gymEnergy?.Value ?? 4f;
    public static float GymHydration => _gymHydration?.Value ?? 6f;
    public static float GymPoints => _gymPoints?.Value ?? 0.5f;
    public static float GymBonusPoints => _gymBonusPoints?.Value ?? 0.75f;
    public static int GymBonusLevel => _gymBonusLevel?.Value ?? 3;
    public static int GymMaxSkill => _gymMaxSkill?.Value ?? 20;
    public static float GymSoreHours => _gymSoreHours?.Value ?? 24f;
    public static float GymCooldownDays => _gymCooldownDays?.Value ?? 3f;
    public static bool GymSevere => _gymSevere?.Value ?? false;
    public static float GymDrainFactor => _gymDrainFactor?.Value ?? 3f;
    public static bool DirectStart => !FikaHere && (_directStart?.Value ?? true);
    private static ConfigEntry<bool> _skipResults;
    public static bool SkipResultScreens => !FikaHere && (_skipResults?.Value ?? true);
    private static ConfigEntry<bool> _directStartNoScreens;
    public static bool DirectStartNoScreens => !FikaHere && (_directStartNoScreens?.Value ?? true);
    public static bool SkipRaidSettings => !FikaHere && (_skipRaidSettings?.Value ?? true);
    public static float ExtractionTime => _extractionTime?.Value ?? 20f;
    public static float PromptOffset => _promptOffset?.Value ?? 0f;
    public static bool FileLogEnabled => _logPath != null;

    /// <summary>The current log lies next to the DLL; the logs of earlier starts are moved into the "logs" folder beside it.</summary>
    internal static void ArchiveOldLogs(string dir, string prefix, string pattern = ".log", string keep = null)
    {
        try
        {
            var archive = Path.Combine(dir, "logs");
            foreach (var file in Directory.GetFiles(dir, prefix + "*" + pattern))
            {
                if (keep != null && string.Equals(Path.GetFileName(file), keep, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                Directory.CreateDirectory(archive);
                var target = Path.Combine(archive, Path.GetFileName(file));
                if (File.Exists(target))
                {
                    target = Path.Combine(archive, Path.GetFileNameWithoutExtension(file) + "." + Guid.NewGuid().ToString("N").Substring(0, 6) + Path.GetExtension(file));
                }

                File.Move(file, target);
            }
        }
        catch (Exception e)
        {
            // the old logs staying where they are is no harm
            _log?.LogWarning("[PRO] Could not move the old logs: " + e.Message);
        }
    }
    public static bool DebugUnityErrors => _debugUnityErrors?.Value ?? false;

    /// <summary>A setting under a new name (author 2026-11-28): the value the player saved under the old name is taken over.</summary>
    private ConfigEntry<bool> BindRenamed(string section, string oldKey, string newKey, bool defaultValue, string description)
    {
        var entry = Config.Bind(section, newKey, defaultValue, description);
        try
        {
            var old = new ConfigDefinition(section, oldKey);
            var orphans = Config.GetType().GetProperty("OrphanedEntries", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(Config) as System.Collections.Generic.Dictionary<ConfigDefinition, string>;
            if (orphans != null && orphans.TryGetValue(old, out var saved))
            {
                entry.SetSerializedValue(saved);
                orphans.Remove(old);
                Config.Save();
            }
        }
        catch (Exception e)
        {
            _log?.LogWarning("[PRO] Could not take over the old value of " + oldKey + ": " + e.Message);
        }

        return entry;
    }

    private static int _stopAt = int.MaxValue;
    private static bool _hadWorld;

    /// <summary>SPT 5.0 port, to find what crashes the game: load-stop.txt next to the plugin holds the step at which Load ends (0 = at once, 1 = after the runner, 2 = after ProCore, 3 = after BackGui, 4 = before the installers).</summary>
    private static bool Stop(int step)
    {
        if (step == 0)
        {
            try
            {
                var file = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".", "load-stop.txt");
                if (System.IO.File.Exists(file) && int.TryParse(System.IO.File.ReadAllText(file).Trim(), out var at))
                {
                    _stopAt = at;
                }
            }
            catch (Exception)
            {
            }
        }

        if (step >= _stopAt)
        {
            _log?.LogWarning("[PRO] load-stop.txt: Load ends at step " + step + ".");
            return true;
        }

        return false;
    }

    public override void Load()
    {
        Instance = this;
        _log = ((BasePlugin)this).Log;
        if (Stop(0)) return;
        _runner = AddComponent<ProRunner>();
        if (Stop(1)) return;
        StartTimes.Mark("plugin loaded");
        AddComponent<Professional.Core.ProCore>();
        if (Stop(2)) return;

        _repairFactor = Config.Bind("Repair", "Repair Shop Price Factor", 0.35f, new ConfigDescription("Price at the trader zones: item price x missing durability share x this factor.", new AcceptableValueRange<float>(0f, 5f)));
        _kitUnit = Config.Bind("Repair", "Kit Durability Per Unit", 1f, new ConfigDescription("Durability points a repair kit restores per unit of its resource.", new AcceptableValueRange<float>(0.05f, 20f)));
        const string loseNote = " On (default): lost like in the original game. Off: it stays on the character. When the character goes down (he never dies: he wakes up at the hideout) the lost item is thrown to the ground where he fell, with everything in it.";
        _dropBackpack = Config.Bind("Immersion Settings", "Lose Backpack On Death", true, "The backpack." + loseNote);
        _dropVest = Config.Bind("Immersion Settings", "Lose Vest On Death", true, "The tactical vest / rig." + loseNote);
        _dropWeapons = Config.Bind("Immersion Settings", "Lose Weapons On Death", true, "The weapons (primary, secondary, holster, melee)." + loseNote);
        _dropHeadgear = Config.Bind("Immersion Settings", "Lose Headgear On Death", true, "The helmet and the head gear (mask, glasses, headset)." + loseNote);
        _deathGearStays = Config.Bind("Immersion Settings", "Gear Lost On Death Stays", true, "On = what falls from you when you die stays where it lies until you take it. Off = it counts like other things you threw away and is removed after Clean Up Hours unless a Loot marker is near (Rolling Loot).");
        _drainPercent = Config.Bind("Immersion Settings", "Hunger And Thirst Drain", 100, new ConfigDescription("How fast energy and water run down by themselves, in percent of the game's own drain (100 = as the game does it, 50 = half as fast). Stimulants, wounds and food are not changed. In the debug god mode (F1) nothing runs down.", new AcceptableValueRange<int>(1, 100)));
        _dropPockets = Config.Bind("Immersion Settings", "Lose Pockets On Death", true, "What is in your pockets (not the special slots)." + loseNote);
        _defibUsedUp = Config.Bind("Immersion Settings", "Defibrillator Used Up", false, "When you go down carrying a portable defibrillator (not on the map of your hideout) you may use it: you are fully back with all your gear at the nearest transit of the map you know. On = the defibrillator is gone after it. Off (default) = you keep it.");
        _autoHeal = Config.Bind("Safety Switches", "Auto Heal Order", true, "On = any medical item on a quick slot (or used from the inventory) is the trigger: the add-on picks the item and the body part itself (heavy bleeding, light bleeding, fracture, blacked-out part, pain; the emptiest item first; a blacked-out part waits while a bleeding is there). Off = the item you use is used as it is.");
        _autoFood = Config.Bind("Safety Switches", "Auto Food Order", true, "On = any food or drink on a quick slot (or used from the inventory) is the trigger: the add-on picks what is missing more, energy or water, and uses the items that are not on a quick slot first, so the slot and its key stay. Off = the item you use is used as it is.");
        _autoFoodLimit = Config.Bind("Safety Switches", "Auto Food Limit", 80, new ConfigDescription("The eat key fills energy and water up to this percentage: above it nothing more is eaten or drunk. Using an item from the inventory is not limited.", new AcceptableValueRange<int>(1, 100)));
        _handbookKnown = Config.Bind("Immersion Settings", "Handbook Shows Only Known", false, "On = the handbook window (menu Anywhere) shows only the items you have examined, as the handbook of the game does for items you have not seen. Off = every item.");
        _searchTime = Config.Bind("Immersion Settings", "Search Time", 100, new ConfigDescription("How long it takes until the items of a container or a body show when you open it (the search), in percent of the game's own time (it includes your Attention skill). 100 = as the game does it, 50 = half the time, 0 = at once.", new AcceptableValueRange<int>(0, 100)));
        _corpsesFreezeSooner = Config.Bind("BSG-SHiT", "Corpses Freeze Sooner", true, "On = the dead lie still after a few seconds: the game freezes a body only when it hardly moves any more, and its threshold is raised (0.01 to 0.05), so a body trembling on the ground is frozen. Off = the game's own threshold.");
        _corpsesFreezeSooner.SettingChanged += (_, _) => CorpseSleep.Apply();
        _noArenaLoot = Config.Bind("BSG-SHiT", "No Arena Loot", true, "On = the items of the Arena are not found as loot (containers, loose loot, airdrops, bots): its masks, balaclavas, armor, glasses, posters. GP coins, the Lega Medal, the loot and cache crates, the secure containers and what a quest asks for stay. Traders and the flea market are not touched. Counts for loot made from the next raid on.");
        _showCrosshair = Config.Bind("Immersion Settings", "Show Crosshair", true, "On = the add-on draws a crosshair in the middle of the screen (hidden in menus, while healing and reloading, aiming, sprinting, at doors and anything you can use, in free look, and without a weapon, knife or grenade in the hands). Off = no crosshair.");
        _hideBodies = Config.Bind("Immersion Settings", "Map Hides Stranger Bodies", true, "On (default) = the map does not show the bodies of those you did not kill; a body shows once you have searched it. Your own kills show as before. Off = the map shows all bodies you know of.");
        _hideBodies.SettingChanged += (s, e) => ProMarkers.Refreshed();
        _hideQuests = Config.Bind("Immersion Settings", "Hide Unknown Quests", false, "On = what you have not found out is not named: a new quest shows as New quest - visit <person> in the quest lists (its name is seen at the person), persons you have not met and maps you have not been on are not known; the briefing and the needs overview show accepted quests only. Off (default) = everything is named.");
        _manualMarkLoot = Config.Bind("Immersion Settings", "Manual Mark Your Loot", false, "On = the raid map does not show your dropped backpacks (and vests) by itself any more; you mark your loot yourself with the marker button (MARK LOOT in a loot screen). Off = the raid map shows them as before.");
        _hideUnknownDoors = Config.Bind("Immersion Settings", "Hide Unknown Doors On Map", true, "On = the map shows a locked door only after you looked at that door (red without its key, green with it). Off = every locked door is shown.");        _ammoWeight = Config.Bind("Immersion Settings", "Ammo Weight Percent", 100, new ConfigDescription("Weight of ammunition and ammo boxes in percent of the normal weight (0 = weightless). Takes effect in the main menu and at the next raid.", new AcceptableValueRange<int>(0, 100)));
        _limitFactor = Config.Bind("Immersion Settings", "Weight Limit Multiplier", 1f, new ConfigDescription("Multiplies the weight limits from which the character gets slower and tired, and the inertia limit (1 = normal, 3 = three times as much).", new AcceptableValueRange<float>(1f, 3f)));
        _ammoStacks = Config.Bind("Immersion Settings", "Ammo Stack Multiplier", 10, new ConfigDescription("Multiplies how many rounds of one kind fit into a single stack (1 = normal, 10 = ten times as many; ammo boxes are left as they are).", new AcceptableValueRange<int>(1, 10)));
        _magazineSpeed = Config.Bind("Immersion Settings", "Magazine Load Time", 100, new ConfigDescription("How long it takes to fill and empty a magazine in the inventory (round by round), in percent of the game's own time (it includes your Mag Drills skill). 100 = as the game does it, 50 = half the time, 0 = at once. The reload animation of the weapon in your hand stays as the game plays it.", new AcceptableValueRange<int>(0, 100)));
        _staminaDrain = Config.Bind("Immersion Settings", "Stamina Drain", 100, new ConfigDescription("How much stamina the character uses up when walking, crouching, sprinting, jumping, vaulting, climbing, standing up, aiming and holding the breath, in percent of the game's own drain (the weight you carry counts as before). 100 = as the game does it, 50 = half as much, 0 = no drain. The recovery of stamina stays as the game has it.", new AcceptableValueRange<int>(0, 100)));
        _instantEating = BindRenamed("Immersion Settings", "Instant Eating", "Auto Progress Meal", false, "Food and drink are used up at once, without hands, animation or sound. Works like Instant Healing, for eating and drinking.");
        _swayRemoval = Config.Bind("Immersion Settings", "Weapon Sway Removal", 0, new ConfigDescription("How much of the weapon sway (the breathing sway of the aim) is taken away, in percent. 100 = none at all, 0 = as the game does it. Recoil stays as it is.", new AcceptableValueRange<int>(0, 100)));
        _inertiaRemoval = Config.Bind("Immersion Settings", "Weapon Inertia Removal", 0, new ConfigDescription("How much of the inertia of the weapon is taken away, in percent: the weapon lagging behind when you turn or move. 100 = none at all, 0 = as the game does it. Recoil stays as it is.", new AcceptableValueRange<int>(0, 100)));
        _freeLookH = Config.Bind("Immersion Settings", "Free Look Left Right Degrees", 0, new ConfigDescription("How far the head turns to the left and to the right in free look, in degrees each way (up to 100). 0 = as the game has it.", new AcceptableValueRange<int>(0, 100)));
        _freeLookH.SettingChanged += (_, _) => LookLimits.Apply();
        _leanDegrees = Config.Bind("Immersion Settings", "Lean Degrees", 0, new ConfigDescription("Experimental: how far the upper body leans at a full lean (Q/E), in degrees (up to 180, upside down). 0 = as the game has it. The spine is turned on after the game's lean, the head, the camera, the weapon and the scope go with it.", new AcceptableValueRange<int>(0, 180)));
        _botNeeds = Config.Bind("Immersion Settings", "Bot Hunger And Thirst", false, "On = scavs and PMCs (not bosses, followers, cultists or event fighters) lose 5 % of their energy and water per minute. They eat and drink what they carry or walk to food lying near them, and they are slower when they are hungry or thirsty. Wounded, they walk to a loose healing item that treats their wound when they carry none.");
        _noBushSlow = Config.Bind("Immersion Settings", "No Bush Slowdown", false, "On = bushes and other foliage no longer slow you down or throw you from running into walking when you push through them. Off (default) = as the game does it.");
        _noWalkBob = Config.Bind("Immersion Settings", "No Weapon Walk Bob", false, "On = the weapon does not swing up and down while you walk. Recoil stays as it is.");
        _instantLean = Config.Bind("Immersion Settings", "Instant Leaning", 0, new ConfigDescription("How fast the character leans (Q and E), in percent: 0 = as the game does it, 100 = the lean is there at once.", new AcceptableValueRange<int>(0, 100)));
        _weightSlow = Config.Bind("Immersion Settings", "Weight Slowdown", 100, new ConfigDescription("How much of the overweight penalty works, in percent: 100 = as the game does it, 0 = carried weight does not slow you down, cost extra stamina, make noise or add fall damage. The weight limits stay.", new AcceptableValueRange<int>(0, 100)));
        _weightSlow.SettingChanged += (s, e) => WeightSlowdownPatch.Again();
        _fallDamage = Config.Bind("Immersion Settings", "Fall Damage", 100, new ConfigDescription("How much of the fall damage you take, in percent: 100 = as the game does it, 0 = falling does not hurt and breaks no legs.", new AcceptableValueRange<int>(0, 100)));
        _moveInertia = Config.Bind("Immersion Settings", "Movement Inertia", 100, new ConfigDescription("How much inertia the movement has, in percent: 100 = as the game does it, 0 = starting, stopping, turning and the sprint brake react at once whatever you carry. Takes full effect from the next raid when raised again.", new AcceptableValueRange<int>(0, 100)));
        _surviveAtTrader = Config.Bind("Immersion Settings", "Survive Counts At The Trader", true, "On = a quest objective \"survive and extract\" counts as done while you stand at the trader the quest belongs to (a raid rarely ends in the open world). Objectives with a certain exit stay as they are.");
        _noModAnimation = Config.Bind("Safety Switches", "No Modding Animation", false, "Off (default) = the hands play the game's animation when a part is attached to or taken off the weapon you hold. On = no animation, the part is there at once (turn it on if the weapon hangs after modding).");
        _instantAim = Config.Bind("Immersion Settings", "Instant Aiming", 0, new ConfigDescription("How fast the weapon comes up to the sights and drops back, in percent. 100 = at once, 0 = as the game does it (with the slow-down by weight).", new AcceptableValueRange<int>(0, 100)));
        _instantHealing = BindRenamed("Immersion Settings", "Instant Healing", "Auto Progress Healing", false, "A medical item is used at once, without hands, animation or sound: bleeds, fractures and blacked-out parts are treated and the item is used up by the game's own rules (costs as in the game).");
        _healTime = Config.Bind("Immersion Settings", "Heal Time", 100, new ConfigDescription("How long an instantly used medical item takes (progress bar, no shooting meanwhile), in percent of the use time the game gives that item. 100 = as the game does it, 50 = half the time, 0 = at once.", new AcceptableValueRange<int>(0, 100)));
        _timeSpeed = Config.Bind("Immersion Settings", "Raid Time Speed", 7, new ConfigDescription("How fast the clock of a raid runs compared with real time (1 = real time, 7 = the game's own speed, 14 = twice as fast). It also sets how fast the seasons and the loot clock pass in real time. Takes effect at once, also in a running raid.", new AcceptableValueRange<int>(1, 14)));
        _timeSpeed.SettingChanged += (s, e) => { RaidClock.SetSpeed(RaidTimeFactor); PushRules(); };
        _keepRate = Config.Bind("Immersion Settings", "Keep Rate", 50, new ConfigDescription("The chance in percent that a case stays when you unpack it (the usable case of the container, for example a weapon case from a sealed one): 100 = always, 50 = half of the time, 0 = never (you only get the loot). You are told whether it stayed or cracked.", new AcceptableValueRange<int>(0, 100)));
        _moveHideout = Config.Bind("Immersion Settings", "Move Your Hideout", 3, new ConfigDescription("How often you may move your hideout to another place (Move your hideout here in the pocket menu): the days of the world clock that must pass between two moves. 0 = whenever you want, 7 = once a week. The debug menu can always set the hideout.", new AcceptableValueRange<int>(0, 7)));
        _mailForever = Config.Bind("Immersion Settings", "Messages Never Expire", true, "Messages with items (the loot of an unpack, deliveries, finished crafts and items that did not fit into the stash) wait for you for good. Off: they are removed after 30 days.");
        _waitCancel = Config.Bind("Immersion Settings", "Heal Cancel Key", KeyCode.R, "Pressing this key stops the waiting; the item is not used up then.");
        _zonePrompt = Config.Bind("General", "Show Zone Prompt At Crosshair", false, "The menu of a zone or of a door of the hideout or a trader (Open trader, Exit and save, ...) that hangs at the crosshair. Off: it is not shown, everything is in the HIDEOUT / TRADER tab of the PRO window (Tab key).");
        _zoneWindow = Config.Bind("General", "Zone Menu As Window", true,
            "In a zone the menu opens as a window with the mouse (key below) and a note at the bottom right tells that the zone was entered. Off: the entries are shown as the game's interaction prompt.");
        _autoWishlist = Config.Bind("General", "Auto Wishlist", true, "Keeps the wishlist (group Hideout) up to date with what the hideout still needs: material of the next levels, tools, a water filter and a fuel tank in the stash. Entries you add yourself stay.");
        _startAuto = Config.Bind("General", "Autostart", false, "Autostart (the checkbox next to START on the black start screen): the raid starts by itself in the background when the game has loaded, the briefing takes the screen over. Hold Esc while the game starts to leave the automatic start out once.");
        AddComponent<BackGui>();
        if (Stop(3)) return;

        _extractionTime = Config.Bind("Immersion Settings", "Extraction Countdown", 20f,
            new ConfigDescription("Seconds you wait before leaving through the hideout exfil (Leave to hideout) and with Exit and save at a trader's door (3 to 20, 20 is the original). Shorter is less immersive.",
                new AcceptableValueRange<float>(3f, 20f)));
        _transitTime = Config.Bind("Immersion Settings", "Transit Countdown", 1f,
            new ConfigDescription("Seconds you wait in a transit zone once you have confirmed it (1 to 20, the original game 20).",
                new AcceptableValueRange<float>(1f, 20f)));
        _poiDistance = Config.Bind("General", "POI Notice Distance", 40f,
            new ConfigDescription("Metres: coming this near to a trader's door or a transit you have not seen yet plays a signal and shows a note (You are near a POI). 0 = off.", new AcceptableValueRange<float>(0f, 150f)));
        _promptOffset = Config.Bind("General", "Prompt Offset", 150f,
            "How far the zone menu (Open trader, Build hideout, ...) is moved down on the screen, in UI units. 0 leaves it where the game puts it.");

        // the hideout runs on raid time: these are hours of the raid clock (the hours of the raids and of sleeping), not real hours
        _waterHours = Config.Bind("Hideout", "Pure Water Hours", 8,
            new ConfigDescription("How many hours of raid time the water collector needs for one pure water (1 to 336, 336 hours are 14 days). The game's own value is about 8.",
                new AcceptableValueRange<int>(1, 336)));
        _barterMultiplier = Config.Bind("Trader", "Barter Substitute Multiplier", 1f,
            new ConfigDescription("A barter at a trader can be paid with other items than the ones it asks for (the right click on an item: OFFER FOR). The part that is paid with other items counts this much more: 1 = no markup, 1.5 = 50 % markup.",
                new AcceptableValueRange<float>(1f, 5f)));
        _barterMinimum = Config.Bind("Trader", "Barter Minimum Value Percent", 75,
            new ConfigDescription("A barter is worth at least this share of the handbook value of what it gives (0 = no minimum). Keeps barters from being cheap when the asked items are worth little.",
                new AcceptableValueRange<int>(0, 100)));
        _craftPercent = Config.Bind("Immersion Settings", "Craft Time Percent", 100,
            new ConfigDescription("The time of every craft in percent of the original time (1 to 100). 100 = the original time of the game (on raid time), 1 = almost at once. Takes effect when the server is told (main menu).",
                new AcceptableValueRange<int>(1, 100)));
        _bitcoinHours = Config.Bind("Hideout", "Bitcoin Hours", 40,
            new ConfigDescription("How many hours of raid time the bitcoin farm needs for one bitcoin with one graphics card (more cards are faster; 1 to 336, 336 hours are 14 days). The game's own value is about 40.",
                new AcceptableValueRange<int>(1, 336)));

        _skipRaidSettings = Config.Bind("General", "Skip Raid Settings Screen", true,
            "Skip the pre-raid settings screen: from the map selection straight on, with the server's defaults. Do not run RaidSettingsSkipper at the same time.");
        _directStart = Config.Bind("General", "Direct Start", true,
            "The Escape from Tarkov button of the main menu starts the raid at once: PMC, on the one map Profi leaves open.");
        _directStartNoScreens = Config.Bind("General", "Direct Start Without Screens", true,
            "START goes straight into the raid: no side selection, map selection or ready screen is opened. Off = the screens are opened and clicked through.");
        _skipResults = Config.Bind("General", "Skip Raid Result Screens", true,
            "After a raid straight to the main menu: no exit status, kill list, statistics or experience screens.");
        _sleepEnergy = Config.Bind("Rest", "Energy Per Hour", 4f, new ConfigDescription("How much energy sleeping costs per hour slept.", new AcceptableValueRange<float>(0f, 30f)));
        _barterStacks = Config.Bind("Immersion Settings", "Barter Stack Multiplier", 1, new ConfigDescription("Barter items (nails, wires, bolts, tools ...) normally do not stack at all. With 5 five of one kind fit into one stack, with 10 ten. 1 = as the game has it. The hideout, crafts and quest hand-ins take exactly as many as they need out of a stack. Food, drinks, meds and fuel stack their uses up to this many full ones too. Takes effect in the main menu and at the next raid; Tidy up merges the stacks.", new AcceptableValueRange<int>(1, 10)));
        _foodStacks = Config.Bind("Immersion Settings", "Food Stack Multiplier", 1, new ConfigDescription("How many of one food or drink fit into one stack. Only things that are used up in one go (no fill level). 1 = as the game has it. Using one takes one off the stack.", new AcceptableValueRange<int>(1, 10)));
        _medStacks = Config.Bind("Immersion Settings", "Medical Stack Multiplier", 1, new ConfigDescription("How many of one medical item fit into one stack. Only things used up in one go (bandage, splint, morphine, stimulators ...), not medkits and others with a fill level. 1 = as the game has it. Using one takes one off the stack.", new AcceptableValueRange<int>(1, 10)));
        _foodStacks.SettingChanged += (s, e) => PushRules();
        _medStacks.SettingChanged += (s, e) => PushRules();
        _traderLevel = Config.Bind("Immersion Settings", "Trader Level Required", true, "On = a station upgrade can also need a trader loyalty level (as in the game). Off = trader levels are no requirement: the station windows do not show them and the upgrade does not wait for them.");
        _traderLevel.SettingChanged += (s, e) => PushRules();
        _skillLevel = Config.Bind("Immersion Settings", "Skill Level Required", true, "On = a station upgrade (and some crafts) can also need a skill level (as in the game). Off = skill levels are no requirement: the station windows do not show them and the upgrade does not wait for them.");
        _skillLevel.SettingChanged += (s, e) => PushRules();
        _questWait = Config.Bind("Immersion Settings", "Quest Wait Times", false, "On = the waiting times between quests as the game has them (a follow-up quest can take hours until a trader offers it). Off (default) = no waiting time. Takes effect when the quest list is read again (restart the game).");
        _questWait.SettingChanged += (s, e) => PushRules();
        _traderMarkers = Config.Bind("Immersion Settings", "Trader Markers", true, "On (default) = a floating marker above the door of a trader: green with the name when you have met the trader, red 'Unknown trader' when not. Off = none (you find the doors yourself).");
        _eatSpeed = Config.Bind("Immersion Settings", "Eating Speed", 75, new ConfigDescription("How fast you may walk while you eat or drink, in percent of your walking speed. You cannot sprint then. 100 = no limit. Default 75.", new AcceptableValueRange<int>(10, 100)));
        _healSpeed = Config.Bind("Immersion Settings", "Healing Speed", 50, new ConfigDescription("How fast you may walk while you treat yourself with medical items, in percent of your walking speed. You cannot sprint then. 100 = no limit. Default 50.", new AcceptableValueRange<int>(10, 100)));
        _showFps = Config.Bind("General", "Show FPS Counter", true, "On (default) = the frame counter of the game (what the console command 'fps 1' shows) is switched on by itself when the game starts. Off = you switch it on in the console yourself.");
        _lootMarkers = Config.Bind("Immersion Settings", "Loot Markers", true, "On (default) = small squares at what you can search, in sight only: bodies up to 40 m, containers up to 10 m, loose loot up to 5 m. Yellow = not searched, white = searched, red = a wishlist item, turquoise = a quest item. Empty containers get none. Off = none (you look for the loot yourself).");
        _questMarkers = Config.Bind("Immersion Settings", "Quest Markers", true, "On (default) = markers at the places of your quests in progress, up to 40 m and in sight: a turquoise square where a place is to be visited, an upside-down triangle where something is to be placed or picked up; at a zone where enemies are to be killed only a note 'Entered quest zone' / 'Left quest zone'. Off = none.");
        _hideoutMarker = Config.Bind("Immersion Settings", "Hideout Marker", true, "On (default) = a floating green marker 'Hideout' above the door of your hideout. Off = none.");
        _transitMarkers = Config.Bind("Immersion Settings", "Transit Markers", true, "On (default) = floating markers at transits (green with the destination when you know the way, red 'Unknown transit' when not) and at the exits of the game (green with the name). Off = none. Distance: Trader Marker Distance.");
        _traderMarkerDistance = Config.Bind("Immersion Settings", "Trader Marker Distance", 40f, new ConfigDescription("How far away (metres) the floating markers (traders, hideout, transits, exits) can be seen; they fade out at the far end, behind a wall a third of it.", new AcceptableValueRange<float>(10f, 300f)));
        // the first default was 80 m (author 2026-11-28: halve it); a config file that still holds that value gets the new one
        if (Math.Abs(_traderMarkerDistance.Value - 80f) < 0.01f)
        {
            _traderMarkerDistance.Value = 40f;
        }

        _botDifficulty = Config.Bind("Immersion Settings", "Bot Difficulty", 1, new ConfigDescription("How well the bots aim, react and fight: 0 = easy, 1 = normal (default), 2 = hard, 3 = impossible. The server makes every bot with it from the next raid on (also those PRO brings in); bosses and their followers keep their own.", new AcceptableValueRange<int>(0, 3)));
        _botDifficulty.SettingChanged += (s, e) => PushRules();
        // the clean up (author 2026-12-13): bodies and loot are always kept, Rolling Loot always runs; only this time is a setting: every body (also your own kills, searched or not, near or far) and what you left lying goes after it, unless a Loot marker stands at it
        _searchedBodyHours = Config.Bind("Bodies", "Clean Up Hours", 24, new ConfigDescription("Raid hours (the hours slept count) after which a body is taken away with what you threw out of it next to it, and a seen loose thing you left lying: every body, also your own kills, searched or not, near you or far. A Loot marker at it keeps it.", new AcceptableValueRange<int>(1, 36)));
        _searchedBodyHours.SettingChanged += (s, e) => PushRules();
        _keyUses = Config.Bind("Immersion Settings", "Key Uses", 0, new ConfigDescription("How often a key opens a door before it is used up. 0 (default) = no limit, 1 to 40 = that many uses, -1 = as the game has it (every key its own number). 0 keeps a key from being used up (it still shows its number); a number or -1 takes effect at the next game start. Keys already worn out stay as they are.", new AcceptableValueRange<int>(-1, 40)));
        _keyUses.SettingChanged += (s, e) =>
        {
            PushRules();
            WishlistSync.Request(); // the number of copies wanted changes
        };
        _surgeryLock = Config.Bind("Immersion Settings", "Block Movement While Surgery", false, "On = while you use the CMS kit or the Surv12 field surgical kit you cannot move (you are busy with the operation). Off (default) = you can walk meanwhile, as in the game.");
        _zoneProtect = Config.Bind("Hideout", "Safe Zones", true, "On = while you stand in a hideout zone or in the zone of a trader you are immortal, invisible to the bots and have no hunger and no thirst. Off = the zones are as dangerous as the rest of the map.");
        _regenOn = Config.Bind("Hideout", "Hideout Regeneration", true, "On = while you are in a hideout zone, health, energy and hydration come back by the bonuses of the stations you built (the rates the game shows in the station windows, per hour of game time). Sleeping adds the hours slept. Off = no regeneration here.");
        _regenFactor = Config.Bind("Hideout", "Hideout Regeneration Factor", 100, new ConfigDescription("How fast the stations regenerate, in percent of the rates the game gives (100 = as the game does it, 200 = twice as fast).", new AcceptableValueRange<int>(0, 1000)));
        _regenBlackHours = Config.Bind("Hideout", "Blacked Part Restore Hours", 2f, new ConfigDescription("Game hours you have to stay in the hideout zone (or sleep there) until one blacked-out body part is restored (stomach, legs, arms, one after the other). It comes back with 1 HP and then regenerates. 0 = at once.", new AcceptableValueRange<float>(0f, 24f)));
        _sleepHydration = Config.Bind("Rest", "Hydration Per Hour", 6f, new ConfigDescription("How much hydration sleeping costs per hour slept.", new AcceptableValueRange<float>(0f, 30f)));
        _gymEnergy = Config.Bind("Gym", "Energy Per Hour", 4f, new ConfigDescription("Normal energy use per hour; a training costs this times 'Hunger Thirst Factor'.", new AcceptableValueRange<float>(0f, 30f)));
        _gymHydration = Config.Bind("Gym", "Hydration Per Hour", 6f, new ConfigDescription("Normal hydration use per hour; a training costs this times 'Hunger Thirst Factor'.", new AcceptableValueRange<float>(0f, 30f)));
        _gymDrainFactor = Config.Bind("Gym", "Hunger Thirst Factor", 3f, new ConfigDescription("A training (one hour) uses this many times the normal energy and hydration.", new AcceptableValueRange<float>(1f, 10f)));
        _gymCooldownDays = Config.Bind("Gym", "Days Between Trainings", 3f, new ConfigDescription("Game days that must pass before the next training (any skill).", new AcceptableValueRange<float>(0f, 14f)));
        _gymSoreHours = Config.Bind("Gym", "Sore Muscles Hours", 24f, new ConfigDescription("Game hours of pain (both legs) after a training. 0 switches it off.", new AcceptableValueRange<float>(0f, 48f)));
        PauseWorldWhileBuilding = Config.Bind("Weapon builds", "Pause Raid View", true, "Switch off the cameras of the raid while the weapon builds screen is open (saves performance, the background is black). They come back when it closes.");
        _gymSevere = Config.Bind("Gym", "Severe Sore Muscles", false, "Use the game's severe muscle pain effect instead of the mild one.");
        _gymPoints = Config.Bind("Gym", "Skill Points Per Training", 0.5f, new ConfigDescription("Skill points (100 make one level) a training gives.", new AcceptableValueRange<float>(0f, 20f)));
        _gymBonusPoints = Config.Bind("Gym", "Skill Points With Bonus", 0.75f, new ConfigDescription("Skill points a training gives once the gym has the level set in 'Bonus From Gym Level'.", new AcceptableValueRange<float>(0f, 20f)));
        _gymBonusLevel = Config.Bind("Gym", "Bonus From Gym Level", 3, new ConfigDescription("From this level of the gym on a training gives the bonus points.", new AcceptableValueRange<int>(1, 3)));
        _gymMaxSkill = Config.Bind("Gym", "Highest Skill Level", 20, new ConfigDescription("The gym trains Strength and Endurance up to this level, not further.", new AcceptableValueRange<int>(1, 51)));
        _fastTravel = Config.Bind("Fast Travel", "Fast Travel At Traders", true,
            "The traders offer a fast travel service: the maps with the number of transits, the price and the time.");
        _delivery = Config.Bind("Fast Travel", "Delivery Service At Traders", true,
            "The traders deliver carried items to the hideout as a message; the price is Rubles Per Slot for every grid cell sent.");
        _rublesPerSlot = Config.Bind("Fast Travel", "Rubles Per Slot", 5000,
            new ConfigDescription("Price of one transit per grid cell of the tactical vest and the backpack you wear. The total is this x the cells x the number of transits.",
                new AcceptableValueRange<int>(0, 10000000)));
        _hoursPerTransit = Config.Bind("Fast Travel", "Hours Per Transit", 2.5f,
            new ConfigDescription("Hours on the raid clock that one transit takes.", new AcceptableValueRange<float>(0f, 24f)));
        _mapLayout = Config.Bind("Fast Travel", "Map Layout",
            "woods:0,0/0,1/1,0;factory:1,1;lighthouse:3,0/4,0;reserve:3,1;shoreline:4,1;customs:2,1/2,2;interchange:2,3;streets:1,3;groundzero:0,3;laboratory:1,2;labyrinth:3,2;terminal:4,3;icebreaker:4,2",
            "Where the zones of the fast travel map lie on a field of 5 rows (0 to 4, from the top) and 4 columns (0 to 3, from the left): 'map:row,column/row,column;map:...'. A zone may cover several cells. A map that is missing here is not drawn on the map (it stays in the list).");
        _bedPrices = Config.Bind("Traders", "Bed Price Per Hour", "20000,15000,10000",
            "Roubles for one hour of sleep in the bed of a trader: for his loyalty level 2, 3 and 4 (level 1: no bed).");
        _stashRentPrices = Config.Bind("Traders", "Rented Stash Price", "100000,75000,50000",
            "Roubles for 7 days of a rented 10x10 stash at a trader: for his loyalty level 2, 3 and 4 (level 1: not offered).");
        _onlyUsedTransits = Config.Bind("Fast Travel", "Only Used Transits On Map", true,
            "The map only shows the transits you have used (their way is known); the others get no marker.");
        _onlyMetTraders = Config.Bind("Fast Travel", "Only Met Traders On Map", true,
            "The map only shows the doors of traders you have met; the others get no marker.");
        _forceMapRequirement = Config.Bind("Maps", "Live Map", true,
            "The map of a raid is drawn as you go: what you see from above outside, the plan of the floor you are on inside; kept between raids. Off = the baked map.");
        _keepRaidTime = Config.Bind("General", "Keep Raid Time", true,
            "The next raid starts at the time of day the last raid had when you left it (instead of a random time). Works together with Skip Raid Settings Screen.");
        _debugUnityErrors = Config.Bind(DebugSection, "Forward Unity Errors", false,
            "Copy Unity errors/exceptions into the BepInEx log while a trader screen is open (noisy, for bug reports).");

        _siphon = Config.Bind("Fuel", "Siphon Fuel From Cars", true,
            "Bind the silicone tube to a quick slot and press that key while looking at a standing car (with a fuel tank with room in your inventory): the tanks fill with its fuel by themselves, press again to stop.");
        _siphonSeconds = Config.Bind("Fuel", "Seconds Per Unit", 1f,
            new ConfigDescription("How long the key has to be held for every unit of fuel taken (1 unit = 1 second by default).", new AcceptableValueRange<float>(0.05f, 10f)));
        _siphonPlant = Config.Bind("Fuel", "Use Plant Time Modifier", true,
            "When the Plant Time Modifier mod is installed, the time is multiplied by its 'Repair objective Time Multiplier' (0 there = instant).");
        _siphonEmpty = Config.Bind("Fuel", "Empty Car Chance", 25,
            new ConfigDescription("Percent of the cars that have no fuel at all.", new AcceptableValueRange<int>(0, 100)));
        _siphonMin = Config.Bind("Fuel", "Fuel Per Car Min", 1,
            new ConfigDescription("Least fuel units a car holds (random per car and raid).", new AcceptableValueRange<int>(0, 100)));
        _siphonMax = Config.Bind("Fuel", "Fuel Per Car Max", 15,
            new ConfigDescription("Most fuel units a car holds.", new AcceptableValueRange<int>(0, 100)));
        _scanKey = Config.Bind(DebugSection, "Vehicle Scan Key", new KeyboardShortcut(KeyCode.F8),
            "In a raid, only with Debug Menu on: writes the vehicle-like objects within 40 m and the carried fuel tanks / silicone tube into the log (finding aid). Takes a short moment.");
        _debugTravel = Config.Bind(DebugSection, "Debug Travel", false,
            "Debug fast travel: the key below opens a list of every trader point and your hideout, on all maps, in a raid. Free and without the raid clock. On the map you stand on you are put there at once; on another map a transit starts and Profi places you at the point. Off by default.");
        _debugTravelKey = Config.Bind(DebugSection, "Debug Travel Key", new KeyboardShortcut(KeyCode.F3),
            "Opens and closes the debug fast travel list (only when Debug Travel is on).");
        _debugMenu = Config.Bind(DebugSection, "Debug Menu", false, "The debug menu (key below): the door in front of you and the ghost mode (invisible to the bots and immortal while the menu is open). Off by default.");
        _cheatKey = Config.Bind(DebugSection, "Debug God Mode Key", new KeyboardShortcut(KeyCode.F1), "Key that switches the debug god mode on and off in a raid (needs Debug Menu): immortal, unlimited ammo in the weapon in your hands and no hunger or thirst, the bots see and fight you. With Shift: the same, and invisible to the bots.");
        _debugMenuKey = Config.Bind(DebugSection, "Debug Menu Key", new KeyboardShortcut(KeyCode.F2), "Key that opens and closes the debug menu in a raid (needs Debug Menu).");
        _markTransits = Config.Bind("Z Debug Markers", "Transit Points", true, "Raid map, only with Debug Menu on: a star at every transit point of this map.");
        _markArrivals = Config.Bind("Z Debug Markers", "Transit Arrivals", true, "Raid map, only with Debug Menu on: a star where a way to this map ends (Arrival from).");
        _siphonMilitaryWords = Config.Bind("Fuel", "Military Vehicle Words", "t_90,t90,btr,bmp,brdm,apc,military",
            "Parts of the names of military vehicles (comma separated, no case): they hold the fuel of a car times the Military Fuel Factor.");
        _siphonMilitaryFactor = Config.Bind("Fuel", "Military Fuel Factor", 3f, new ConfigDescription("How much more fuel military vehicles hold than a car.", new AcceptableValueRange<float>(0f, 20f)));
        _siphonHeavyWords = Config.Bind("Fuel", "Heavy Vehicle Words", "kalmar,k702,kirovets,excavator,digger,bulldozer,dozer,crane,loader,mixer,dumper,forklift,jcb,tractor,barrel,drum,tonne",
            "Parts of the names of construction vehicles and barrels (comma separated, no case): they hold the fuel of a car times the Heavy Fuel Factor.");
        _siphonHeavyFactor = Config.Bind("Fuel", "Heavy Fuel Factor", 2f, new ConfigDescription("How much more fuel construction vehicles and barrels hold than a car.", new AcceptableValueRange<float>(0f, 20f)));

        _autoBotCap = Config.Bind("Bots", "Auto Bot Cap", true,
            "Sets the most bots alive on a map by the frame rate, in the running raid. Below the target minus the reserve for some seconds the cap goes down by 1; at the target for some minutes with the cap used up it goes up by 1. Every change is written into the Max Bots setting of ABPS for the map. Half of the cap is held for scavs, the rest for PMCs, also the starting bots (set on the ABPS server in memory). A map starts with 10 (5 and 5). Off by default.");
        _airFrequency = Config.Bind("Airdrops", "Airdrop Frequency Percent", 100, new ConfigDescription("How likely an airdrop plane comes, in percent of the map's own chance (about 10 to 25 % per raid). 200 = twice as likely, 0 = never. Counts from the next raid.", new AcceptableValueRange<int>(0, 1000)));
        _airPerRaid = Config.Bind("Airdrops", "Airdrops Per Raid", 0, new ConfigDescription("The most airdrops one raid can have. 0 = as the map has it (1, Streets 2). The second comes about 10 minutes after the first. Counts from the next raid.", new AcceptableValueRange<int>(0, 10)));
        _airFill = Config.Bind("Airdrops", "Airdrop Fill Percent", 100, new ConfigDescription("How full an airdrop crate is: items, weapons and armor in percent of the original.", new AcceptableValueRange<int>(10, 500)));
        _airFrequency.SettingChanged += (s, e) => PushRules();
        _airPerRaid.SettingChanged += (s, e) => PushRules();
        _airFill.SettingChanged += (s, e) => PushRules();
        _keepFull = Config.Bind("Bots", "Keep Raid Full", false, "While fewer bots are alive than the cap that counts (our bot cap, the day and night cycle included), a new scav or PMC comes after the time of Keep Raid Full Seconds (default 180) in a zone at least 120 m from you. Starts two minutes into the raid.");
        _keepFullSeconds = Config.Bind("Bots", "Keep Raid Full Seconds", 180, new ConfigDescription("Keep Raid Full: the time in seconds between two new bots (60 to 300).", new AcceptableValueRange<int>(60, 300)));
        _botFps = Config.Bind("Bots", "Target FPS", 60, new ConfigDescription("The frame rate that is to be held.", new AcceptableValueRange<int>(60, 144)));
        _botDrift = Config.Bind("Bots", "Bots Come To You", true, "On (default) = scavs and PMCs within Bots Come To You Radius that are not fighting walk now and then, while they patrol or loot, to a place some tens of metres from you (in their own way, fighting stays as it is): the raid does not stay empty around you. Bosses, followers and marksmen are left alone; not in the hideout or trader zones.");
        _botDriftRadius = Config.Bind("Bots", "Bots Come To You Radius", 300, new ConfigDescription("How far away (metres) scavs and PMCs can be to be drawn towards you.", new AcceptableValueRange<int>(100, 1000)));
        _ownSounds = Config.Bind("Immersion Settings", "Own Sounds Volume", 100, new ConfigDescription("How loud the steps, the gear, searching and handling of your own character are for your ears, in percent (100 = as the game does it). What the bots hear stays as it is.", new AcceptableValueRange<int>(0, 100)));
        _worldSounds = Config.Bind("Immersion Settings", "World Sounds Volume", 100, new ConfigDescription("How loud the sounds of the world are for you (nature: wind, birds, insects; the common sounds of the map), in percent (100 = as the game does it, 0 = silent). Gunshots, bots and your own character are not changed by it.", new AcceptableValueRange<int>(0, 100)));
        _windSounds = Config.Bind("Immersion Settings", "Wind Sounds Volume", 100, new ConfigDescription("How loud the wind is for you, outdoors and the room tone that takes its place inside buildings, in percent (100 = as the game does it, 0 = silent).", new AcceptableValueRange<int>(0, 100)));
        _rainSounds = Config.Bind("Immersion Settings", "Rain Sounds Volume", 100, new ConfigDescription("How loud the rain is for you, in percent (100 = as the game does it, 0 = silent).", new AcceptableValueRange<int>(0, 100)));
        _botSounds = Config.Bind("Bots", "Bot Sounds Volume", 100, new ConfigDescription("How loud the steps, the gear and the looting of scavs, PMCs and all other bots are for you, in percent (100 = as the game does it, 300 = three times as loud and heard from three times as far).", new AcceptableValueRange<int>(100, 300)));
        _botDriftSeconds = Config.Bind("Bots", "Bots Come To You Seconds", 120, new ConfigDescription("How often one bot is sent towards you again (seconds) while it does not fight.", new AcceptableValueRange<int>(30, 600)));
        _botCapMin = Config.Bind("Bots", "Bot Cap Minimum", 8, new ConfigDescription("Never fewer than this many bots as the cap.", new AcceptableValueRange<int>(1, 50)));
        _botCapMax = Config.Bind("Bots", "Bot Cap Maximum", 40, new ConfigDescription("Never more than this many bots as the cap.", new AcceptableValueRange<int>(5, 60)));
        _botMinutes = Config.Bind("Bots", "Bot Check Minutes", 5, new ConfigDescription("How many minutes of play at the target before the cap goes up by 1.", new AcceptableValueRange<int>(1, 15)));
        _botDropPercent = Config.Bind("Bots", "Drop Reserve Percent", 10, new ConfigDescription("How far below the target the frame rate may fall (10 percent of 60 = 54 fps).", new AcceptableValueRange<int>(0, 30)));
        _botDropSeconds = Config.Bind("Bots", "Drop After Seconds", 3, new ConfigDescription("How long the frame rate must stay below that before the cap goes down by 1. After a change it waits a minute.", new AcceptableValueRange<int>(1, 30)));
        _rollingHours = Config.Bind("Rolling Loot", "Loose Loot Refill Hours", 36, new ConfigDescription("Every so many raid hours of the world (sleeping counts) a map gets new loose loot. Checked in the raid.", new AcceptableValueRange<int>(1, 100)));
        _containerHours = Config.Bind("Rolling Loot", "Container Refill Hours", 36, new ConfigDescription("Every so many raid hours of the world searched containers far away are emptied and filled anew (not those you put something into). Checked in the raid.", new AcceptableValueRange<int>(1, 100)));
        _looseAmount = Config.Bind("Loot Amount", "Loose Loot Percent", 50, new ConfigDescription("How much loose loot is generated, in percent of what the server would make (other mods included). Counts for newly generated maps and for what Rolling Loot lays down; what lies already stays.", new AcceptableValueRange<int>(10, 200)));
        _containerAmount = Config.Bind("Loot Amount", "Container Loot Percent", 50, new ConfigDescription("How much is generated inside containers, in percent of what the server would make. Counts for newly generated maps, added containers and containers filled anew.", new AcceptableValueRange<int>(10, 200)));
        _rollingPercent = Config.Bind("Rolling Loot", "Rolling Loot Percent", 80, new ConfigDescription("Loose items are filled up to this share of what a fresh map has.", new AcceptableValueRange<int>(10, 100)));
        _botCycle = Config.Bind("Bots", "Day Night Bot Cycle", true,
            "The bots follow the clock of the game: at 12:00 the full maximum (Auto Bot Cap, else what the game set), towards 0:00 less and less; at midnight nobody new comes unless fewer than the night minimum are alive. Nobody is removed. Bosses and their guards are not held back. Not on Factory, Labs and the Labyrinth. On by default.");
        _botNightMin = Config.Bind("Bots", "Night Minimum Bots", 5, new ConfigDescription("The cap never goes below this, so the map is not empty at night.", new AcceptableValueRange<int>(1, 20)));
        _pmcGroupChance = Config.Bind("Bots", "PMC Group Chance", 10, new ConfigDescription("How often a BEAR or USEC spawn is a group instead of one man, in percent. Scavs always spawn alone, bosses stay as the game has them. Takes effect from the next raid.", new AcceptableValueRange<int>(1, 100)));
        _pmcGroupMax = Config.Bind("Bots", "PMC Group Max", 2, new ConfigDescription("The most BEARs or USECs in one group (a group has 2 up to this many). Takes effect from the next raid.", new AcceptableValueRange<int>(2, 4)));
        _spawnDistance = Config.Bind("Bots", "Spawn Distance From Player", 80, new ConfigDescription("No bot spawns closer to the player than this many meters (bosses and their followers stay as the game has them). 0 = off.", new AcceptableValueRange<int>(0, 300)));
        _weeklyBoss = Config.Bind("Bots", "Weekly Boss Per Map", true, "Every map has one boss for the week of the world (it changes every 7 days of raid time, the clock of the seasons): it spawns for sure, the other bosses of that map do not. Cultists, rogues and raiders are no bosses and stay; maps with a scripted scenario (Icebreaker, Labyrinth, Terminal, Labs Dark, events) stay as the game has them. Takes effect from the next raid.");
        _everyoneFights = Config.Bind("Bots", "Everyone Fights Everyone", true,
            "Every bot is the enemy of every other bot, only the members of one group (what spawned together) are not: scavs fight scavs and bosses, PMCs fight their own side. The BTR gunner, Santa and the event priests stay peaceful. Takes effect for bots that spawn from then on. On by default.");
        _fileLog = Config.Bind(DebugSection, "Write Log File", false,
            "Write FireWorx-PRO.client.<date>_<time>.log (a new file for every game start) next to the plugin (older ones are moved into a \"logs\" folder there) with the add-on's own lines and extra detail (for bug reports). Restart the game after changing it.");
        MoveOldDebugValues();

        if (_fileLog.Value)
        {
            try
            {
                var logDir = Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".";
                ArchiveOldLogs(logDir, "FireWorx-PRO.client.");
                var run = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                _logPath = Path.Combine(logDir, "FireWorx-PRO.client." + run + ".log");
                File.WriteAllText(_logPath, "FireWorx-PRO client log, started " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + Environment.NewLine);
                _runFolder = Path.Combine(logDir, "logs", run);
                Professional.Shared.LogKeep.Prune(logDir, "FireWorx-PRO.client."); // only the last five runs stay
            }
            catch (Exception e)
            {
                _logPath = null;
                _log.LogError("[PRO] Could not start the log file: " + e.Message);
            }
        }

        if (IsHeadless())
        {
            Log("Headless instance, addon disabled.");
            return;
        }

        NotificationGate.Install();
        if (Stop(4)) return;
        EnablePatch(new DirectStartMenuPatch(), "DirectStartMenuPatch");
#if SPT5
        EnablePatch(new DirectStartMenuShowPatch(), "DirectStartMenuShowPatch");
        EnablePatch(new StartMenuClickPatch(), "StartMenuClickPatch");
        EnablePatch(new ModeSkipPatch(), "ModeSkipPatch");
        EnablePatch(new ModeScreenShowPatch(), "ModeScreenShowPatch");
        try { LeanExtra.Install(); } catch (Exception e) { LogError("Lean could not be hooked: " + e.Message); }
#endif
        EnablePatch(new SearchXpPatch(), "SearchXpPatch");
        EnablePatch(new LooseModdingPatch(), "LooseModdingPatch");
        EnablePatch(new UseStackWeightPatch(), "UseStackWeightPatch");
        EnablePatch(new BotDriftGoalPatch(), "BotDriftGoalPatch");
        EnablePatch(new BotDriftWayPatch(), "BotDriftWayPatch");
        EnablePatch(new SimpleSourceVolumePatch(), "SimpleSourceVolumePatch");
        EnablePatch(new SimpleSourceRolloffPatch(), "SimpleSourceRolloffPatch");
        EnablePatch(new SuperSourceVolumePatch(), "SuperSourceVolumePatch");
        EnablePatch(new SuperSourceRolloffPatch(), "SuperSourceRolloffPatch");
        EnablePatch(new SuperSourceDistantVolumePatch(), "SuperSourceDistantVolumePatch");
        EnablePatch(new SuperSourceDistantRolloffPatch(), "SuperSourceDistantRolloffPatch");
        EnablePatch(new BotKeepWeaponPatch(), "BotKeepWeaponPatch");
        EnablePatch(new BotKeepWeaponBasePatch(), "BotKeepWeaponBasePatch");
        EnablePatch(new FoodDialogPatch(), "FoodDialogPatch");
        EnablePatch(new StackWithFillPatch(), "StackWithFillPatch");
        EnablePatch(new TransitTimePatch(), "TransitTimePatch");
        EnablePatch(new StackedUsePatch(), "StackedUsePatch");
        EnablePatch(new ThrownLootPatch(), "ThrownLootPatch");
        EnablePatch(new EnergyDrainPatch(), "EnergyDrainPatch");
        EnablePatch(new HydrationDrainPatch(), "HydrationDrainPatch");
        EnablePatch(new RaidTimeSidePatch(), "RaidTimeSidePatch");
        EnablePatch(new QuickSlotUsePatch(), "QuickSlotUsePatch");
        EnablePatch(new BotCapSettingsPatch(), "BotCapSettingsPatch");
#if MAPBAKE
        EnablePatch(new MapBakeBotsPatch(), "MapBakeBotsPatch"); // the map baker only in builds with -p:MapBake=true, not in releases
#endif
        EnablePatch(new BotBossNightPatch(), "BotBossNightPatch");
        EnablePatch(new BotSpawnCheckPatch(), "BotSpawnCheckPatch");
        EnablePatch(new TransitWithoutEndPatch(), "TransitWithoutEndPatch");
        EnablePatch(new PlaceOneFromStackPatch(), "PlaceOneFromStackPatch");
        EnablePatch(new NoAddModAnimationPatch(), "NoAddModAnimationPatch");
        EnablePatch(new NoRemoveModAnimationPatch(), "NoRemoveModAnimationPatch");
        EnablePatch(new NoSetupModAnimatorPatch(), "NoSetupModAnimatorPatch");
        EnablePatch(new RaidModMovePatch(), "RaidModMovePatch");
        EnablePatch(new RaidModdableFlagPatch(), "RaidModdableFlagPatch");
        EnablePatch(new RaidSlotAcceptPatch(), "RaidSlotAcceptPatch");
        EnablePatch(new RaidArmorSlotAcceptPatch(), "RaidArmorSlotAcceptPatch");
        EnablePatch(new RaidSlotRemovePatch(), "RaidSlotRemovePatch");
        EnablePatch(new FoldableComponentPatch(), "FoldableComponentPatch");
        EnablePatch(new FoldedSavePatch(), "FoldedSavePatch");
        EnablePatch(new FoldedLoadPatch(), "FoldedLoadPatch");
        EnablePatch(new QuickBindAnywherePatch(), "QuickBindAnywherePatch");
        EnablePatch(new FoldedHeightPatch(), "FoldedHeightPatch");
        EnablePatch(new FoldCellsPatch(), "FoldCellsPatch");
        EnablePatch(new FoldedTakesNothingPatch(), "FoldedTakesNothingPatch");
        EnablePatch(new FoldedNoPlacePatch(), "FoldedNoPlacePatch");
        EnablePatch(new RaidMovePathCheckPatch(), "RaidMovePathCheckPatch");
        EnablePatch(new PlateSewingPatch(), "PlateSewingPatch");
        EnablePatch(new DirectStartSidePatch(), "DirectStartSidePatch");
        EnablePatch(new AfterRaid.OperationPatch(), "AfterRaidOperationPatch");
        EnablePatch(new AfterRaid.ExitStatusPatch(), "AfterRaidExitStatusPatch");
#if !SPT5
        EnablePatch(new DirectStartNoScreensPatch(), "DirectStartNoScreensPatch");
#endif
        EnablePatch(new DirectStartMapPatch(), "DirectStartMapPatch");
#if !SPT5
        EnablePatch(new DirectStartReadyPatch(), "DirectStartReadyPatch");
#endif
        EnablePatch(new DirectStartAcceptPatch(), "DirectStartAcceptPatch");
#if !SPT5
        EnablePatch(new SkipRaidSettingsScreenPatch(), "SkipRaidSettingsScreenPatch");
#endif
        EnablePatch(new SkipTransitTransferScreenPatch(), "SkipTransitTransferScreenPatch");
#if !SPT5
        EnablePatch(new SkipScavRaidSettingsScreenPatch(), "SkipScavRaidSettingsScreenPatch");
#endif
#if SPT5
        EnablePatch(new SkipRaidSettingsScreenPatch(), "SkipRaidSettingsScreenPatch");
#endif
        EnablePatch(new RaidClockInitPatch(), "RaidClockInitPatch");
        EnablePatch(new ExfilEnterPatch(), "ExfilEnterPatch");
        EnablePatch(new ExfilPlayerEnterPatch(), "ExfilPlayerEnterPatch");
        EnablePatch(new ExfilProceedGuardPatch(), "ExfilProceedGuardPatch");
        EnablePatch(new ExfilStatusGuardPatch(), "ExfilStatusGuardPatch");
        EnablePatch(new ExfilExternalStatusGuardPatch(), "ExfilExternalStatusGuardPatch");
        EnablePatch(new ExfilStatusSetterGuardPatch(), "ExfilStatusSetterGuardPatch");
        EnablePatch(new TransitEnterLogPatch(), "TransitEnterLogPatch");
        EnablePatch(new InventoryStashPatch(), "InventoryStashPatch");
        EnablePatch(new PocketTabPatch(), "PocketTabPatch");
        EnablePatch(new PocketKeysPatch(), "PocketKeysPatch");
        EnablePatch(new LocalPurchasePatch(), "LocalPurchasePatch");
        EnablePatch(new LocalSellPatch(), "LocalSellPatch");
        EnablePatch(new CarriedPaymentPatch(), "CarriedPaymentPatch");
        EnablePatch(new DrawPackItemsPatch(), "DrawPackItemsPatch");
        // 5.0 (2026-12-10): on again; the bots that did not attack the player were the ghost mode of the zones (DebugGhost.Remember), not bot war.
        // EnemyPatch is on the hostility service of 5.0 (BotHostilityService.EvaluateHostility), not on IsEnemy as in 4.x
        EnablePatch(new BotWar.EnemyPatch(), "BotWar.EnemyPatch");
        EnablePatch(new BotWar.MemberPatch(), "BotWar.MemberPatch");
#if SPT5
        EnablePatch(new PmcGroupsPatch(), "PmcGroupsPatch");
        EnablePatch(new SpawnDistanceInterfacePatch(), "SpawnDistanceInterfacePatch");
        EnablePatch(new SpawnDistancePatch(), "SpawnDistancePatch");
        EnablePatch(new SpawnGroupLogPatch(), "SpawnGroupLogPatch");
#endif
#if !SPT5
        EnablePatch(new BotWar.GroupPatch(), "BotWar.GroupPatch");
#endif
#if SPT5
        EnablePatch(new QuestStartItemsPatch5(), "QuestStartItemsPatch5");
#else
        EnablePatch(new QuestStartItemsPatch(), "QuestStartItemsPatch");
#endif
#if !SPT5
        EnablePatch(new QuestHandoverLogPatch(), "QuestHandoverLogPatch");
#endif
        EnablePatch(new QuestRewardItemsPatch(), "QuestRewardItemsPatch");
#if SPT5
        EnablePatch(new QuestFinishRewardsPatch5(), "QuestFinishRewardsPatch5");
        EnablePatch(new QuestMarkersDonePatch(), "QuestMarkersDonePatch");
#else
        EnablePatch(new QuestFinishRewardsPatch(), "QuestFinishRewardsPatch");
#endif
        if (Stop(5)) return;
        QuestDiag.Install();
        Keyring.Install();
        if (Stop(6)) return;
        try { CaseTiles.Install(); } catch (Exception e) { LogError("Case tiles could not be installed: " + e.Message); }
        if (Stop(7)) return;
#if !SPT5 // SPT 5.0: its patches on the search views crash the game at once (found with load-stop 7/8), it comes back when it is made for the new views
        try { SearchGuard.Install(); } catch (Exception e) { LogError("Search guard could not be installed: " + e.Message); }
#endif
        if (Stop(8)) return;
        try { RaidModify.Install(); } catch (Exception e) { LogError("Raid Modify could not be installed: " + e.Message); }
        if (Stop(9)) return;
        try { NoDeployCharacter.Install(); } catch (Exception e) { LogError("Deploy character hiding could not be installed: " + e.Message); }
        if (Stop(10)) return;
#if !SPT5 // SPT 5.0 port: the briefing over the raid loading screen is off for now
        try { Briefing.Install(); } catch (Exception e) { LogError("Briefing could not be installed: " + e.Message); }
#endif
        EnablePatch(new WishlistCompat.RequestPatch(), "WishlistCompat.RequestPatch");
        EnablePatch(new DeathRevivePatch(), "DeathRevivePatch");
        EnablePatch(new DeathStatsPatch(), "DeathStatsPatch");
        EnablePatch(new NoInventoryAnimationPatch(), "NoInventoryAnimationPatch");
        EnablePatch(new NoFireInInventoryPatch(), "NoFireInInventoryPatch");
        EnablePatch(new InventoryHandsLogPatch(), "InventoryHandsLogPatch");
        EnablePatch(new HideoutUnpackPatch(), "HideoutUnpackPatch");
        EnablePatch(new UnpackNoticePatch(), "UnpackNoticePatch");
        EnablePatch(new PersistentLootPatch(), "PersistentLootPatch");
        EnablePatch(new PersistentKillPatch(), "PersistentKillPatch");
#if !SPT5 // 5.0: the game loads the bodies of the kept loot itself (bodies of earlier raids seen and searched 2026-12-10, no "not loaded" error); its LoadCustomizationResources is inlined into InitBody anyway
        EnablePatch(new CorpseResourcesPatch(), "CorpseResourcesPatch");
#endif
        EnablePatch(new KeyDiscoveryPatch(), "KeyDiscoveryPatch");
        EnablePatch(new KeyUsedPatch(), "KeyUsedPatch");
        EnablePatch(new KeyUses.WorldPatch(), "KeyUses.WorldPatch");
        EnablePatch(new KeyUses.KeycardDoorPatch(), "KeyUses.KeycardDoorPatch");
        EnablePatch(new KeyUses.CardReaderPatch(), "KeyUses.CardReaderPatch");
        EnablePatch(new RaidLengthShownPatch(), "RaidLengthShownPatch");
        EnablePatch(new KeyDiscoveryContainerPatch(), "KeyDiscoveryContainerPatch");
        EnablePatch(new KeyDiscoveryDoorLookPatch(), "KeyDiscoveryDoorLookPatch");
        EnablePatch(new KeyDiscoveryContainerLookPatch(), "KeyDiscoveryContainerLookPatch");
        EnablePatch(new ContainerStayOpenPatch(), "ContainerStayOpenPatch");
        EnablePatch(new KeyDiscoveryAnyLookPatch(), "KeyDiscoveryAnyLookPatch");
        EnablePatch(new LoadMagazineSpeedPatch(), "LoadMagazineSpeedPatch");
        EnablePatch(new UnloadMagazineSpeedPatch(), "UnloadMagazineSpeedPatch");
        try { EnablePatch(new MessagesRefusalPatch(), "MessagesRefusalPatch"); } catch (Exception e) { LogError("MessagesRefusalPatch could not be made: " + e.Message); } // a diagnosis must never stop the start
        try { EnablePatch(new InsuranceOffPatch(), "InsuranceOffPatch"); EnablePatch(new InsuranceWindowOffPatch(), "InsuranceWindowOffPatch"); } catch (Exception e) { LogError("Insurance patches could not be made: " + e.Message); }
#if !SPT5 // the healing runs through our own process, the game never plays the animation (author 2026-12-08)
        EnablePatch(new SoftcoreMedsAnimPatch(), "SoftcoreMedsAnimPatch");
#endif
        EnablePatch(new SoftcoreNoPenaltyPatch(), "SoftcoreNoPenaltyPatch");
        if (Stop(11)) return;
        try { SoftcoreMedsMute.Install(); } catch (Exception e) { LogError("Instant healing (mute) could not be installed: " + e.Message); }
        EnablePatch(new SoftcoreDirectOnePartPatch(), "SoftcoreDirectOnePartPatch");
        EnablePatch(new SoftcoreDirectManyPartsPatch(), "SoftcoreDirectManyPartsPatch");
        EnablePatch(new SoftcoreDirectFoodPatch(), "SoftcoreDirectFoodPatch");
        EnablePatch(new SoftcoreDirectProceedMedsPatch(), "SoftcoreDirectProceedMedsPatch");
        EnablePatch(new SoftcoreDirectProceedFoodPatch(), "SoftcoreDirectProceedFoodPatch");
        EnablePatch(new SoftcoreMedsDoPatch(), "SoftcoreMedsDoPatch");
        EnablePatch(new SoftcoreMedsStartedPatch(), "SoftcoreMedsStartedPatch");
        EnablePatch(new KeyUnbindPatch(), "KeyUnbindPatch");
#if !SPT5 // not needed on 5.0 (author 2026-12-08)
#endif
#if !SPT5 // 5.0: SmoothTilt is built into its callers, LeanSpeed.Tick pushes the lean every frame instead
        EnablePatch(new LeanSpeedPatch(), "LeanSpeedPatch");
#endif
        EnablePatch(new WeightSlowdownPatch(), "WeightSlowdownPatch");
        EnablePatch(new FallDamagePatch(), "FallDamagePatch");
        EnablePatch(new BotPersistence.StockPatch(), "BotPersistence.StockPatch");
        EnablePatch(new BotPersistence.PlacePatch(), "BotPersistence.PlacePatch");
        EnablePatch(new BotPersistence.TurnPatch(), "BotPersistence.TurnPatch");
#if SPT5
        PatchAudit.Run();
#endif
        Log("Loaded, version " + Professional.Shared.ProModInfo.Version + " (zone menu window: " + ZoneMenuWindow + ").");
    }

    /// <summary>The section was called "Debug" before: the values saved there are taken over once.</summary>
    private void MoveOldDebugValues()
    {
        try
        {
            // BepInEx keeps values it found in the file but no setting for in this (not public) dictionary
            var orphans = typeof(ConfigFile).GetProperty("OrphanedEntries", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                ?.GetValue(Config) as System.Collections.Generic.Dictionary<ConfigDefinition, string>;
            if (orphans == null)
            {
                return;
            }

            foreach (var entry in new ConfigEntryBase[] { _debugUnityErrors, _scanKey, _fileLog })
            {
                var old = new ConfigDefinition("Debug", entry.Definition.Key);
                if (orphans.TryGetValue(old, out var text))
                {
                    entry.SetSerializedValue(text);
                    orphans.Remove(old);
                }
            }

            Config.Save();
        }
        catch (Exception e)
        {
            LogError("Could not take over the old debug settings: " + e.Message);
        }
    }

    private static int _patchCount = -1, _patchLimit = int.MaxValue;

    internal static void EnablePatch(SPTushonka.Reflection.Patching.ModulePatch patch, string name)
    {
        try
        {
#if SPT5
            // SPT 5.0 port, to find a patch that crashes the game: patch-limit.txt next to the plugin holds how many patches may be enabled (in the order of enabling); every name is written to patch-trace.txt first
            if (_patchCount < 0)
            {
                _patchCount = 0;
                try
                {
                    var limitFile = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".", "patch-limit.txt");
                    if (System.IO.File.Exists(limitFile) && int.TryParse(System.IO.File.ReadAllText(limitFile).Trim(), out var limit))
                    {
                        _patchLimit = limit;
                    }
                }
                catch (Exception)
                {
                }
            }

            _patchCount++;
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(System.IO.Path.GetDirectoryName(typeof(Plugin).Assembly.Location) ?? ".", "patch-trace.txt"), _patchCount + " " + name + (_patchCount > _patchLimit ? " (skipped)" : "") + Environment.NewLine);
            }
            catch (Exception)
            {
            }

            if (_patchCount > _patchLimit)
            {
                return;
            }
#endif
            patch.Enable();
        }
        catch (Exception e)
        {
            LogError(name + " could not be enabled (another game version?): " + e.Message);
        }
    }

    internal void Tick()
    {
#if SPT5
        // the end of a raid: the state of the exits is cleared when the game world is gone (it was the job of a patch on GameWorld.OnDestroy)
        var worldNow = Singleton<GameWorld>.Instantiated;
        if (_hadWorld && !worldNow)
        {
            Professional.Core.Patches.CustomExfilCleanupPatch.Reset();
        }

        _hadWorld = worldNow;
        Il2.PumpMain();
        SearchPace.Tick();
#endif
        Perf.Mark("DirectStart"); Professional.DirectStart.WatchSkipKey(); // the class, not the setting Plugin.DirectStart
        Perf.Mark("ZoneService"); ZoneService.Tick();
        Perf.Mark("StationLevels"); StationLevels.Tick();
        Perf.Mark("CarriedBundles"); CarriedBundles.Tick();
        Perf.Mark("DebugAccess"); DebugAccess.Tick();
        Perf.Mark("FastTravel"); FastTravel.Tick();
        Perf.Mark("ResumePoint"); ResumePoint.Tick();
        Perf.Mark("PocketMenu"); PocketMenu.Tick();
        Perf.Mark("VersionLabel"); VersionLabel.Tick();
        Perf.Mark("DeathFade"); DeathFade.Tick();
        Perf.Mark("TransitNotice");
        StartMenu.Tick(); // 5.0 too again (author 2026-12-14): only START (opens our start screen), Settings and EXIT are usable
        ModSettings.FikaTick(); RaidLength.Tick(); StartTimes.MemoryTick(); TransitNotice.Tick();
#if !SPT5
        Briefing.ReplaceLoadingScreen();
#endif
        Perf.Mark("PersistentLoot"); PersistentLoot.Tick();
        Perf.Mark("DynamicMapsMarkers"); DynamicMapsMarkers.Tick();
        Perf.Mark("DebugTravel"); DebugTravel.Tick();
        Perf.Mark("DebugMenu"); DebugMenu.Tick();
        Perf.Mark("DebugCheat"); DebugCheat.Tick();
        Perf.Mark("DebugGhost"); DebugGhost.Tick();
        Perf.Mark("ZoneProtect"); ZoneProtect.Tick();
        Perf.Mark("WorldRefs"); WorldRefs.Tick();
        Perf.Mark("WeaponSway"); WeaponSway.Tick(); BushWalk.Tick(); LeanSpeed.Tick();
#if SPT5
        Perf.Mark("RaidMap"); RaidMap.Tick();
#endif
        Perf.Mark("MapBake"); MapBake.Tick(); Perf.Mark("CorpseSleep"); CorpseSleep.Tick(); Perf.Mark("LookLimits"); LookLimits.Tick();
        Perf.Mark("BotNeeds"); BotNeeds.Tick();
        Perf.Mark("BotDrift"); BotDrift.Tick();
        Perf.Mark("UseWeight"); VStash.UseWeightTick();
        Perf.Mark("Sounds"); PlayerSounds.Tick();
        Perf.Mark("Unstuck"); Unstuck.Tick();
        Perf.Mark("VexPoints"); VexPoints.Tick();
        Perf.Mark("KeyDoors"); KeyDoors.Tick();
        Perf.Mark("WeightSlowdown"); WeightSlowdownPatch.Tick();
        Perf.Mark("QuestSurvive"); QuestSurvive.Tick();
        Perf.Mark("BotRefill"); BotRefill.Tick(); Perf.Mark("BotSpawnTell"); BotSpawnTell.Tick(); Perf.Mark("Airdrops"); Airdrops.Tick(); Perf.Mark("SafeKeys"); SafeKeys.Tick(); Perf.Mark("ItemSizes"); ItemSizes.Tick();
        Perf.Mark("QuestNotify"); QuestNotify.Tick();
        Perf.Mark("MedsLock"); MedsLock.Tick();
        Perf.Mark("HideoutCraft"); HideoutCraft.AutoTick();
        Perf.Mark("PoiNotice"); PoiNotice.Tick();
        Perf.Mark("WishlistSync"); WishlistSync.Tick();
        Perf.Mark("Keyring"); Keyring.Tick();
        Perf.Mark("LiveMap"); LiveMap.Tick();
        Perf.Mark("TransitTime"); TransitTime.Tick();
        MailCounts.Tick();
        ModHelp.Tick();
        Perf.Mark("DynamicMapsCompat"); DynamicMapsCompat.Tick();
        Perf.Mark("SoftcoreWeight"); SoftcoreWeight.Tick();
        Perf.Mark("BotCap"); BotCap.Tick();
        Perf.Mark("InventoryBehind"); InventoryBehind.Tick();
        Perf.Mark("QuestItemsLive"); QuestItemsLive.Tick();
        Perf.Mark("LabyrinthKey"); LabyrinthKey.Tick();
        Perf.Mark("RollingLoot"); RollingLoot.Tick();
        Perf.Mark("StashDrop"); StashScreen.DropTick();
        Perf.Mark("VStash"); VStash.Tick();
        StartTimes.Tick();
        Toasts.Tick();
        Perf.Mark("SoftcoreWait"); SoftcoreWait.Tick();
        Perf.Mark("UseSpeed"); UseSpeed.Tick();
        Perf.Mark("Crosshair"); Crosshair.Tick();
        Perf.Mark("RaidClock"); RaidClock.Tick();
        Perf.Mark("Discovery"); Discovery.Tick();
        Perf.Mark("GymWindow"); GymWindow.Tick();
        Perf.Mark("WishlistCompat"); WishlistCompat.Tick();
        Perf.Mark("MenuStack"); MenuStack.Tick();
        Perf.Mark("FpsAuto"); FpsAuto.Tick();
        Perf.Mark("LootMarkers"); LootMarkers.Tick(); BotSight.Tick();
        Perf.Mark("QuestMarkers"); QuestMarkers.Tick();
        Perf.Mark("VehicleFuel"); VehicleFuel.Tick();
        Perf.Mark("DoorPry"); DoorPry.Tick();
        Perf.Mark("MailKeepSync"); MailKeepSync.Tick();
        Perf.Mark("KnownGear"); KnownGear.Tick();
        // only with the debug menu on (2026-11-29: it ran on every F8, a hitch of 375 ms that the timing booked on KnownGear)
        Perf.Mark("VehicleScan");
        if (DebugMenuEnabled && _scanKey != null && !MessagesPanel.IsOpen && Il2.Down(_scanKey.Value) && IsInRaid())
        {
            VehicleScan.Scan(40f);
        }

        Perf.End("Update");
    }

    internal void Draw()
    {
        if (MapBake.InRaid)
        {
            // the bake raid shows none of the markers and hints of the mod (author 2026-12-14)
            Perf.Mark("DeathFade"); DeathFade.Draw();
#if SPT5
            SoftCursor.Draw();
#endif
            Perf.End("OnGUI");
            return;
        }

        Perf.Mark("VehicleFuel"); VehicleFuel.Draw();
        Perf.Mark("DoorPry"); DoorPry.Draw();
        Perf.Mark("SoftcoreWait"); SoftcoreWait.Draw();
        Perf.Mark("Crosshair"); Crosshair.Draw();
        Perf.Mark("TraderMarkers"); TraderMarkers.Draw();
        Perf.Mark("LootMarkers"); LootMarkers.Draw();
        Perf.Mark("QuestMarkers"); QuestMarkers.Draw();
        Perf.Mark("ZoneService"); ZoneService.DrawHint();
        Perf.Mark("DeathFade"); DeathFade.Draw();
#if SPT5
        SoftCursor.Draw(); // the last: over everything
#endif
        Perf.End("OnGUI");
    }

    internal void Late()
    {
        ZoneService.LateTick();
    }

    private ProRunner _runner;

    /// <summary>Coroutines run on the runner component (the plugin itself is no MonoBehaviour any more).</summary>
    public UnityEngine.Coroutine StartCoroutine(System.Collections.IEnumerator routine) => _runner.StartCoroutine(routine);

    public static bool IsInRaid()
    {
        var gameWorld = Singleton<GameWorld>.Instance;
        return gameWorld?.ExfiltrationController != null && !string.IsNullOrWhiteSpace(gameWorld.LocationId) && !IsHideout(gameWorld);
    }

    /// <summary>
    /// The game's own hideout (outside the raid) also has a game world with a location ("hideout", class HideoutGameWorld) and an
    /// exfiltration controller; it is not a raid (scene dump 2026-11-23).
    /// </summary>
    public static bool IsHideout(GameWorld gameWorld = null)
    {
        gameWorld ??= Singleton<GameWorld>.Instance;
        return gameWorld != null && (string.Equals(gameWorld.LocationId, "hideout", StringComparison.OrdinalIgnoreCase) || gameWorld.GetType().Name == "HideoutGameWorld");
    }

    public static bool IsHeadless()
    {
        return Application.isBatchMode || SystemInfo.graphicsDeviceType == GraphicsDeviceType.Null;
    }

    public static void Log(string message)
    {
        _log?.LogInfo($"[PRO] {message}");
        Trace(message);
    }

    public static void LogError(string message)
    {
        _log?.LogError($"[PRO] {message}");
        Trace("ERROR " + message);
    }

    /// <summary>A detail line, only for the add-on's own log file (when switched on in the configuration).</summary>
    public static void Trace(string message)
    {
        if (_logPath == null)
        {
            return;
        }

        try
        {
            lock (LogGate)
            {
                var line = DateTime.Now.ToString("HH:mm:ss.fff") + " " + message;
                File.AppendAllText(_logPath, line + Environment.NewLine);
                Professional.Shared.LogKeep.WriteContext(_runFolder, line);
            }
        }
        catch (Exception)
        {
            // a log must never break the game
        }
    }
}
