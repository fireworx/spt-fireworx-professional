using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Services.Modding.Custom;

namespace Professional.Server;

/// <summary>
/// The plan maps the game does not have (author 2026-12-11: in 4.1.6 they came from the server part of DynamicMaps, MIT, which does not exist for 5.0): Ground Zero, Streets, Reserve, Labs,
/// Lighthouse and Labyrinth (and Terminal and Icebreaker, author 2026-12-12), made as copies of the Woods plan with the same template ids as DynamicMaps (maps in old profiles stay valid), sold by Therapist like there.
/// Since the map case went away (author 2026-12-14: the raid map shows what the player has seen) they are no longer sold; kept as items so maps in old profiles stay valid.
/// </summary>
[Injectable(TypePriority = 100006)]
public class ProMapItems(TradersTable tradersTable, CustomItemService customItemService) : IOnLoad
{
    private const string MapParent = "567849dd4bdc2d150f8b456e";
    private const string HandbookMaps = "5b47574386f77428ca22b343";
    private const double Price = 32500;

    private static readonly (string Id, string Assort, string Name, string Short, string Place)[] Maps =
    {
        ("6738033eb7305d3bdafe9518", "6738076415fd9232e8dae982", "gz_map_plan", "Ground Zero", "Ground Zero"),
        ("673803448cb3819668d77b1b", "67380769ebda082cf01c3fd7", "streets_map_plan", "Streets of Tarkov", "Streets of Tarkov"),
        ("6738034a9713b5f42b4a8b78", "6738076e704fef20a1a580e6", "reserve_map_plan", "Reserve", "Reserve"),
        ("6738034e9d22459ad7cd1b81", "673807742ef49729b9dd1b0a", "labs_map_plan", "Laboratory", "the Laboratory"),
        ("6738035350b24a4ae4a57997", "6738077be5a03fda63c9917d", "lighthouse_map_plan", "Lighthouse", "Lighthouse"),
        ("68f1ad32317cc52f4c0b6fae", "68f1ad38317cc52f4c0b6faf", "labyrinth_map_plan", "Labyrinth", "the Labyrinth"),
        // author 2026-12-12: Terminal and Icebreaker are on the world map now, their raid map needs a plan map like the others
        ("b84ecb64ad6ce1775ee92e20", "f64fc65680be6675e09de965", "terminal_map_plan", "Terminal", "the Terminal"),
        ("e1802f016f05347b92e3fe24", "8d4816ae9d5f9b55b173820c", "icebreaker_map_plan", "Icebreaker", "the Icebreaker"),
    };

    /// <summary>Template ids of the plan maps made here (route /pro/maps/send mails them).</summary>
    public static IEnumerable<string> Ids => Maps.Select(m => m.Id);

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        var made = 0;
        foreach (var map in Maps)
        {
            try
            {
                var name = map.Short + " plan map";
                var description = "A plan map of " + map.Place + ".";
                var details = new NewItemFromCloneDetails
                {
                    NewItemName = map.Name,
                    ItemTplToClone = ItemTpl.MAP_WOODS_PLAN,
                    ParentId = MapParent,
                    NewId = map.Id,
                    FleaPriceRoubles = 25000,
                    HandbookPriceRoubles = Price,
                    HandbookParentId = HandbookMaps,
                    // the size given here as well (author 2026-12-12: Terminal and Icebreaker reached the client as 0x0, were not to be seen and lay on top of each other in the stash)
                    OverrideProperties = new TemplateItemProperties { Name = name, ShortName = map.Short, Description = description, Width = 1, Height = 1 },
                    Locales = new Dictionary<string, LocaleDetails> { ["en"] = new LocaleDetails { Name = name, ShortName = map.Short, Description = description } },
                };
                customItemService.CreateItemFromClone(details);
                made++;
            }
            catch (Exception e)
            {
                ProLog.Error("plan map " + map.Short, e);
            }
        }

        ProLog.Info("TEST plan maps: " + made + " plan map(s) kept as items (no longer sold, the map case went away) - ok.");

        // the map case went away (author 2026-12-14: "einfach löschen"): what it held is deleted
        try
        {
            var folder = System.IO.Path.Combine(ProLog.Folder, "mapcase");
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
                ProLog.Info("TEST map case: its files deleted (the raid map shows what you have seen) - ok.");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("map case delete", e);
        }
        return Task.CompletedTask;
    }

    private void Sell(string item, string assortId)
    {
        var assort = tradersTable[Traders.THERAPIST].Assort;
        if (assort.Items.Any(i => i.Id == assortId))
        {
            return;
        }

        assort.Items.Add(new Item
        {
            Id = assortId,
            Template = item,
            ParentId = "hideout",
            SlotId = "hideout",
            Upd = new Upd { UnlimitedCount = false, StackObjectsCount = 4, BuyRestrictionMax = 10, BuyRestrictionCurrent = 0 },
        });
        assort.BarterScheme[assortId] = new List<List<BarterScheme>> { new List<BarterScheme> { new BarterScheme { Count = Price, Template = ItemTpl.MONEY_ROUBLES } } };
        assort.LoyalLevelItems[assortId] = 1;
    }
}
