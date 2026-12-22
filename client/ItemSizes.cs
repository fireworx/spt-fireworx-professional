using System;
using Comfort.Common;
using EFT;

namespace Professional;

/// <summary>
/// The item sizes of PRO on the client (author 2026-12-12): the server makes food and drink 1x1 and a magazine of 1x3 1x2 (server/ProItemSizes.cs), but the client keeps the sizes of its own
/// templates (log: "6L18 1x3" while the server laid two of them into a 1x2 pocket of Partisan). The same rules are set on the client's templates, once per item factory.
/// </summary>
internal static class ItemSizes
{
    private const string Food = "5448e8d04bdc2ddf718b4569", Drink = "5448e8d64bdc2dce718b4568", Magazine = "5448bc234bdc2d3c308b4569";
    private static ItemFactory _done;
    private static float _next;

    internal static void Tick()
    {
        if (UnityEngine.Time.unscaledTime < _next)
        {
            return;
        }

        _next = UnityEngine.Time.unscaledTime + 2f;
        try
        {
            var factory = Singleton<ItemFactory>.Instance;
            if (factory == null || Il2.Same(factory, _done) || factory.ItemTemplates == null || factory.ItemTemplates.Count == 0)
            {
                return;
            }

            _done = factory;
            int food = 0, magazines = 0;
            var zero = new System.Collections.Generic.List<string>();
            foreach (var template in factory.ItemTemplates.Values)
            {
                var parent = template?.ParentId?.ToString();
                if (parent == null)
                {
                    continue;
                }

                if ((template.Width <= 0 || template.Height <= 0) && parent == "567849dd4bdc2d150f8b456e") // plan maps only: other templates without a size are base classes
                {
                    // author 2026-12-12: the Terminal and Icebreaker plan maps of PRO came as 0x0 and were not to be seen in the stash
                    zero.Add(template.ShortName + " " + template._id);
                    template.Width = Math.Max(1, template.Width);
                    template.Height = Math.Max(1, template.Height);
                    continue;
                }

                if ((parent == Food || parent == Drink) && (template.Width != 1 || template.Height != 1))
                {
                    template.Width = 1;
                    template.Height = 1;
                    food++;
                }
                else if (parent == Magazine && template.Width == 1 && template.Height == 3)
                {
                    template.Height = 2;
                    magazines++;
                }
            }

            Plugin.Log("TEST item sizes client: " + food + " food and drink template(s) set to 1x1, " + magazines + " magazine(s) of 1x3 set to 1x2 (as the server has them), " + zero.Count + " template(s) without a size set to 1x1" + (zero.Count > 0 ? " (" + string.Join(", ", zero) + ")" : "") + " - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Item sizes: " + e.Message);
        }
    }
}
