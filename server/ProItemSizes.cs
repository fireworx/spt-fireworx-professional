using System.Collections;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;

namespace Professional.Server;

/// <summary>
/// Item sizes of PRO (author 2026-12-11, before done by other mods): food and drink are always 1x1, a magazine of 1x3 is 1x2. The templates of the database are changed when the server loads, so the
/// client gets the sizes with the item templates.
/// </summary>
[Injectable(TypePriority = 100004)]
public class ProItemSizes(SPTarkov.Server.Core.Models.Spt.Tables.TemplateTable templates) : IOnLoad
{
    private const string Food = "5448e8d04bdc2ddf718b4569", Drink = "5448e8d64bdc2dce718b4568", Magazine = "5448bc234bdc2d3c308b4569";

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        try
        {
            // the item table itself, as SPT's own services take it (author 2026-12-12: the lookup of a service by its name changed nothing on 5.0, the server sorted bottles and folded bags at full size)
            IDictionary? items = templates.Items;
            if (items == null || items.Count == 0)
            {
                ProLog.Info("Item sizes: the item database was not found.");
                return Task.CompletedTask;
            }

            // read and set by name as the foldables do (the type test "is TemplateItem" let nothing through on 5.0: the server kept 1x2 bottles, SORT left gaps under them, author 2026-12-12)
            int food = 0, magazines = 0, seen = 0;
            foreach (var template in items.Values)
            {
                var props = ProHideout.Prop(template, "Properties");
                if (props == null)
                {
                    continue;
                }

                seen++;
                var parent = ProHideout.Prop(template, "Parent")?.ToString();
                var width = ProHideout.AsInt(ProHideout.Prop(props, "Width"));
                var height = ProHideout.AsInt(ProHideout.Prop(props, "Height"));
                if ((parent == Food || parent == Drink) && (width != 1 || height != 1))
                {
                    ProCraft.Set(props, "Width", 1);
                    ProCraft.Set(props, "Height", 1);
                    food++;
                }
                else if (parent == Magazine && width == 1 && height == 3)
                {
                    ProCraft.Set(props, "Height", 2);
                    magazines++;
                }
            }

            ProLog.Info("TEST item sizes: " + food + " food and drink template(s) are 1x1 now, " + magazines + " magazine(s) of 1x3 are 1x2 now (" + seen + " templates read).");
            ProLog.Info("TEST item sizes: " + food + " food and drink template(s) are 1x1 now, " + magazines + " magazine(s) of 1x3 are 1x2 now - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("item sizes", e);
        }

        return Task.CompletedTask;
    }
}
