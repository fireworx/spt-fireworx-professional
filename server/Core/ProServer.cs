using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Services.Locales;
using SPTarkov.Server.Core.Services.Modding;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Helpers.Traders;
using SPTarkov.Server.Core.Routers;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Generators;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Config;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Utils;
using SPTarkov.Server.Core.Utils.Cloners;
using Professional.Shared;
using Professional.Server.Core.Config;
using Professional.Server.Core.Services;

namespace Professional.Server.Core;

// the mod metadata of Profi is gone: PROFESSIONAL has one metadata for the whole assembly (server/ProMod.cs)

[Injectable(TypePriority = OnLoadOrder.Preload)]
public sealed class ProLoader : IOnLoad
{
    public ProLoader(ISptLogger<ProLoader> logger)
    {
        ProLogger.Init(logger);
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        ProConfig.Initialize();
        Professional.Server.ProBackup.OnStart(); // before anything reads the stash
        ExfilsConfig.Initialize();
        TraderLocationsConfig.Initialize();
        StaticTransitionsConfig.Initialize();
        HideoutService.LoadTraderLocations(TraderLocationsConfig.Locations);

        new Patches.ProfileBootstrapPatch().Enable();
        new Patches.ProfileCreatePatch().Enable();
        new Patches.RaidEndPatch().Enable();
        new Patches.RaidJoinPatch().Enable();
        new Patches.ChooseRaidLocationsPatch().Enable();
        new Patches.StartLocalRaidPatch().Enable();
        new Patches.GetCompleteProfilePatch().Enable();
        new Patches.QuestCallbacksAcceptQuestPatch().Enable();
        new Patches.QuestCallbacksCompleteQuestPatch().Enable();
        new Patches.GameConfigPveOnlyPatch().Enable();
        // SPT 5.0 (author 2026-12-07): off again, opening the quests of all traders was a mistake; only the locations are unlocked
        // new Patches.QuestStoryVariablesOpenPatch().Enable();
        // SPT 5.0 (author 2026-12-07): off again, opening the quests of all traders was a mistake; only the locations are unlocked
        // new Patches.QuestHiddenGatesOpenPatch().Enable();

        return Task.CompletedTask;
    }
}

[Injectable(TypePriority = OnLoadOrder.PostLoad + 1)]
public sealed class ProDbLoader : IOnLoad
{
    private readonly IServiceProvider _services;
    private readonly ProfileDataService _profileDataService;
    private readonly SaveServer _saveServer;
    private readonly InventoryHelper _invHelper;
    private readonly EventOutputHolder _eventOutputHolder;
    private readonly LocationTable _locationTable;
    private readonly TemplateTable _templateTable;
    private readonly LocaleTable _localeTable;
    private readonly SPTarkov.Server.Core.Models.Spt.Config.AirdropConfig _airdropConfig;
    private readonly MailSendService _mailSendService;
    private readonly LocationController _locationController;
    private readonly LocaleService _localeService;
    private readonly JsonUtil _jsonUtil;
    private readonly ICloner _cloner;

    private readonly ISptLogger<ProDbLoader> _logger;

    public ProDbLoader(
        IServiceProvider services,
        ProfileDataService profileDataService,
        LocationTable locationTable,
        TemplateTable templateTable,
        LocaleTable localeTable,
        SPTarkov.Server.Core.Models.Spt.Config.AirdropConfig airdropConfig,
        SaveServer saveServer,
        InventoryHelper invHelper,
        EventOutputHolder eventOutputHolder,
        MailSendService mailSendService,
        LocationController locationController,
        LocaleService localeService,
        JsonUtil jsonUtil,
        ICloner cloner,
        ISptLogger<ProDbLoader> logger)
    {
        _services = services;
        _profileDataService = profileDataService;
        _saveServer = saveServer;
        _logger = logger;
        _invHelper = invHelper;
        _eventOutputHolder = eventOutputHolder;
        _mailSendService = mailSendService;
        _locationController = locationController;
        _locationTable = locationTable;
        _templateTable = templateTable;
        _localeTable = localeTable;
        _airdropConfig = airdropConfig;
        _localeService = localeService;
        _jsonUtil = jsonUtil;
        _cloner = cloner;
    }

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        ReflectionUtil.Register(_services);
        ReflectionUtil.Register(_profileDataService);
        ReflectionUtil.Register(_saveServer);
        ReflectionUtil.Register(_invHelper);
        ReflectionUtil.Register(_eventOutputHolder);
        ReflectionUtil.Register(_mailSendService);
        ReflectionUtil.Register(_locationController);
        ReflectionUtil.Register(_locationTable);
        ReflectionUtil.Register(_templateTable);
        ReflectionUtil.Register(_localeTable);
        ReflectionUtil.Register(_airdropConfig);
        ReflectionUtil.Register(_localeService);
        ReflectionUtil.Register(_jsonUtil);
        ReflectionUtil.Register(_cloner);
        ExfilService.Apply(_locationTable);
        ProDontTouch.LoadAll();

        if (FikaAdapter.Init(_services))
        {
            _logger.Success("[PRO] Fika detected.");
        }

        _logger.Success($"[PRO] modules loaded.");
        return Task.CompletedTask;
    }
}

[Injectable(TypePriority = OnLoadOrder.PostLoad + 2)]
public class GameChanges(
    LocationTable locationTable,
    GlobalTable globalTable,
    TemplateTable templateTable) : IOnLoad
{
    private const int UnlimitedRaidMinutes = 20000;
    /// <summary>What a raid is planned for: the bot mods fill this time with waves; the client makes the running raid 24 hours long (author 2026-12-06).</summary>
    private const int PlannedRaidMinutes = 60;

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        locationTable.SandboxHigh.Base.Enabled = true;

        GlobalConfig globalConfig = globalTable.Configuration;
        globalConfig.SavagePlayCooldown = 14400;
        globalConfig.Exp.MatchEnd.SurvivedSecondsRequirement = 0;

        // no flea market and no seasonal events (author 2026-11-26, no options): the flea market needs level 99, events are off
        globalConfig.RagFair.MinUserLevel = 99;
        globalConfig.EventSettings.EventActive = false;

        // Credit: https://github.com/GhostFenixx/svm-csharp
        // ty ty <3
        var items = templateTable.Items;
        foreach (TemplateItem basetemplate in items.Values)
        {
            //Remove container Restrictions
            if (basetemplate.Parent == "5448e53e4bdc2d60728b4567")
            {
                if (basetemplate.Properties?.Grids == null)
                {
                    continue;
                }

                List<Grid> gridsfilters = basetemplate.Properties.Grids.ToList();
                gridsfilters.ForEach(grid =>
                {
                    try
                    {
                        if (grid.Properties?.Filters is not null)
                        {
                            var filters = grid.Properties.Filters.ToList();
                            if (filters.Count > 0)
                            {
                                filters[0].Filter?.Clear();
                                filters[0].Filter?.Add(new MongoId("54009119af1c881c07000029"));
                                filters[0].ExcludedFilter = [];
                                grid.Properties.Filters = filters;
                            }
                        }
                    }
                    catch
                    {
                    }
                });

                basetemplate.Properties.Grids = gridsfilters;
            }

            //Remove in-raid restrictions
            if (basetemplate.Type == "Item" && basetemplate.Properties?.DiscardLimit is not null)
            {
                basetemplate.Properties.DiscardLimit = -1;
            }

            // remove trial heals
            globalConfig.Health.HealPrice.TrialRaids = 0;
            globalConfig.Health.HealPrice.TrialLevels = 0;

            //Remove max number of item you can take in raid
            // Credit: https://github.com/acidphantasm/itemlimitsbegone-csharp/
            // ty ty <3
            var restrictionsInRaid = globalConfig.RestrictionsInRaid;

            foreach (var restriction in restrictionsInRaid)
            {
                restriction.MaxInRaid = Int32.MaxValue;
                restriction.MaxInLobby = Int32.MaxValue;
            }
        }

        // the raid is planned for one hour and made 24 hours long by the client once it runs; the exits stay open for good (before 2026-12-06 the plan itself was 20000 minutes)
        foreach (Location names in locationTable.GetDictionary().Values)
        {
            names.Base.ExitAccessTime = UnlimitedRaidMinutes;
            names.Base.EscapeTimeLimit = PlannedRaidMinutes;
            names.Base.EscapeTimeLimitCoop = PlannedRaidMinutes;
            names.Base.EscapeTimeLimitPVE = PlannedRaidMinutes;
        }

        return Task.CompletedTask;
    }
}

// run as late as possible, to allow custom traders to all load in so they can be validated
[Injectable(TypePriority = OnLoadOrder.PostLoad + 100)]
public sealed class ConfigVerification(TradersTable tradersTable) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        ConfigVerificationService.VerifyAgainstDatabase(tradersTable);
        ConfigVerificationService.LogSummary();
        return Task.CompletedTask;
    }
}
