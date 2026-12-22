using System.Collections;
using System.Reflection;
using SPTarkov.DI.Annotations;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Bot;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace Professional.Server;

/// <summary>
/// Everything on a body can be looted, from every slot (author 2026-12-11, always, no setting): the item templates lose their "unlootable" mark (armband, knife in the sheath, secure container,
/// dog tag slot ...), so the game lets every item be taken. And the bots carry no secure container any more: what SPT put into it (ammunition, loot) is gone with it.
/// </summary>
[Injectable(TypePriority = 100003)]
public class ProLootAll(IServiceProvider services) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            var type = typeof(SPTarkov.Server.Core.Models.Utils.IRequestData).Assembly.GetTypes().FirstOrDefault(x => x.Name == "DatabaseService" && x.IsClass);
            var database = type == null ? null : services.GetService(type);
            if (database?.GetType().GetMethod("GetItems", Type.EmptyTypes)?.Invoke(database, null) is not IDictionary items)
            {
                ProLog.Info("Loot all: the item database was not found.");
            }
            else
            {
                var freed = new List<string>();
                foreach (var template in items.Values)
                {
                    if (template is TemplateItem item && item.Properties?.Unlootable == true)
                    {
                        item.Properties.Unlootable = false;
                        freed.Add(item.Name ?? item.Id.ToString());
                    }
                }

                ProLog.Info("TEST loot all: " + freed.Count + " item template(s) were unlootable and can be looted now (" + string.Join(", ", freed.Take(12)) + (freed.Count > 12 ? ", ..." : "") + ").");
            }

            new BotNoSecureContainerPatch().Enable();
        }
        catch (Exception e)
        {
            ProLog.Error("loot all", e);
        }

        return Task.CompletedTask;
    }
}

/// <summary>
/// A bot is made without a secure container: the container and all that is in it are taken out of its inventory. Every kind of bot is made here (SPT 5.0: BotGenerator.PrepareAndGenerateBot calls
/// GenerateInventory for each PMC, scav, boss, follower, raider, rogue, cultist ...), so none keeps one (author 2026-12-11).
/// </summary>
public sealed class BotNoSecureContainerPatch : AbstractPatch
{
    private static readonly HashSet<string> Logged = new();

    protected override MethodBase GetTargetMethod() => typeof(BotInventoryGenerator).GetMethod("GenerateInventory", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    [PatchPostfix]
    public static void Postfix(BotBaseInventory __result, object botGenerationDetails)
    {
        try
        {
            var items = __result?.Items;
            if (items == null)
            {
                return;
            }

            var secure = items.FirstOrDefault(i => i.SlotId == "SecuredContainer" && i.ParentId == __result!.Equipment?.ToString());
            if (secure == null)
            {
                return;
            }

            // the container and everything below it
            var gone = new HashSet<string> { secure.Id.ToString() };
            bool more;
            do
            {
                more = false;
                foreach (var item in items)
                {
                    if (item.ParentId != null && gone.Contains(item.ParentId) && gone.Add(item.Id.ToString()))
                    {
                        more = true;
                    }
                }
            }
            while (more);

            items.RemoveAll(i => gone.Contains(i.Id.ToString()));
            var role = ProHideout.Prop(botGenerationDetails, "Role")?.ToString() ?? "?";
            bool first;
            lock (Logged)
            {
                // bots are made in parallel; a HashSet does not stand concurrent Add (log 2026-12-13: "concurrent update was performed on this collection")
                first = Logged.Add(role);
            }

            if (first)
            {
                ProLog.Info("TEST bot without secure container: " + role + " - the secure container and " + (gone.Count - 1) + " item(s) in it were taken out (logged once per role).");
            }
        }
        catch (Exception e)
        {
            ProLog.Error("bot without secure container", e);
        }
    }
}
