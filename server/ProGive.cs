using SPTarkov.Server.Core.Helpers;
using SPTarkov.Server.Core.Helpers.Items;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Enums;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Services.Commerce;
using SPTarkov.Server.Core.Utils.Cloners;
using SPTarkov.Server.Core.Extensions;

namespace Professional.Server;

public sealed class GiveRequest : IRequestData
{
    public string? Tpl { get; set; }
}

/// <summary>
/// GIVE in the handbook (only shown with the debug menu on, author 2026-12-11): mails one item as a system message,
/// ammo as 100 rounds, money as 100 000, a weapon with its default preset. Works for items made by mods too (spt give did not).
/// </summary>
public static class ProGive
{
    public static object Run(MongoId sessionId, GiveRequest request, IServiceProvider services)
    {
        try
        {
            var itemHelper = (ItemHelper)services.GetService(typeof(ItemHelper))!;
            var presetHelper = (PresetHelper)services.GetService(typeof(PresetHelper))!;
            var cloner = (ICloner)services.GetService(typeof(ICloner))!;
            var mail = (MailSendService)services.GetService(typeof(MailSendService))!;
            if (string.IsNullOrEmpty(request.Tpl))
            {
                return new { Ok = false, Error = "no item" };
            }

            var tpl = new MongoId(request.Tpl);
            var found = itemHelper.GetItem(tpl);
            if (!found.Key || found.Value == null)
            {
                return new { Ok = false, Error = "unknown item " + request.Tpl };
            }

            var template = found.Value;
            var items = new List<Item>();
            var amount = 1;
            var preset = presetHelper.GetDefaultPreset(tpl);
            if (preset != null)
            {
                items.AddRange(cloner.Clone(preset.Items)!.ReplaceIDs());
            }
            else
            {
                if (itemHelper.IsOfBaseclass(tpl, BaseClasses.AMMO))
                {
                    amount = 100;
                }
                else if (itemHelper.IsOfBaseclass(tpl, BaseClasses.MONEY))
                {
                    amount = 100000;
                }

                var item = new Item { Id = new MongoId(), Template = tpl, Upd = itemHelper.GenerateUpdForItem(template) ?? new Upd() };
                item.Upd.StackObjectsCount = amount;
                if (amount > 1)
                {
                    items.AddRange(itemHelper.SplitStack(item));
                }
                else
                {
                    items.Add(item);
                }
            }

            itemHelper.SetFoundInRaid(items);
            var name = template.Name ?? request.Tpl;
            mail.SendSystemMessageToPlayer(sessionId, "PRO GIVE: " + (amount > 1 ? amount + " x " : "") + name, items, 172800L);
            ProLog.Info("TEST handbook give: " + (amount > 1 ? amount + " x " : "") + name + " (" + request.Tpl + ") sent as message - ok.");
            return new { Ok = true, Error = (string?)null };
        }
        catch (Exception e)
        {
            ProLog.Error("handbook give", e);
            return new { Ok = false, Error = e.Message };
        }
    }
}
