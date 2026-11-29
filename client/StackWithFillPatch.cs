using System.Reflection;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using SPT.Reflection.Patching;

namespace Professional;

/// <summary>
/// A stack of items that also show a fill level (the blue fuel tanks, stacked by Tidy up): the game puts the fill level into the corner of the picture where the number of the stack stands, so the
/// number was hidden (author 2026-11-28). After the item view has built its texts the number is put in front of the fill level: "x3 60/60".
/// </summary>
internal sealed class StackWithFillPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(GridItemView), "UpdateInfo");

    [PatchPostfix]
    private static void Postfix(GridItemView __instance)
    {
        try
        {
            var item = __instance.Item;
            if (item == null || item.UnlimitedCount || item.StackObjectsCount <= 1)
            {
                return;
            }

            // stacked food and medicine (author 2026-11-29): used up in one go, so only the number of the stack
            var food = item.GetItemComponent<EFT.InventoryLogic.FoodDrinkComponent>();
            var kit = item.GetItemComponent<EFT.InventoryLogic.MedKitComponent>();
            if ((food != null && food.MaxResource <= 1.01f) || (kit != null && kit.MaxHpResource <= 1))
            {
                __instance.CurrentItemValue = "<color=" + GridItemView.GetStackColor(item) + ">x" + item.StackObjectsCount + "</color>";
                return;
            }

            var resource = item.GetItemComponent<EFT.InventoryLogic.ResourceComponent>();
            if (resource == null)
            {
                return; // only items with a fill level (fuel tanks); money and ammo show their number as the game does
            }

            if (resource.MaxResource <= 1.01f)
            {
                // a fill level of 1 of 1 (the NaCl bottle, the blood set) says nothing: only the number of the stack (author 2026-11-28)
                __instance.CurrentItemValue = "<color=" + GridItemView.GetStackColor(item) + ">x" + item.StackObjectsCount + "</color>";
                return;
            }

            var text = __instance.CurrentItemValue;
            if (string.IsNullOrEmpty(text) || !text.Contains("/"))
            {
                return; // no fill level shown: the game shows the number itself
            }

            // the whole amount of the stack (author 2026-11-28): the fill of one times the number, against the most the stack can hold ("x3 180/180" for three full tanks of 60)
            var count = item.StackObjectsCount;
            text = UnityEngine.Mathf.RoundToInt(resource.Value * count) + "/" + UnityEngine.Mathf.RoundToInt(resource.MaxResource * count);
            var number = "<color=" + GridItemView.GetStackColor(item) + ">x" + count + "</color> ";
            // a narrow item (the NaCl bottle, one cell wide) has no room for "x3 3/3" on one line: the number on the first line and the fill level under it; a single cell shows only the number
            var width = item.Template.Width;
            var height = item.Template.Height;
            __instance.CurrentItemValue = width >= 2 ? number + text : height >= 2 ? number + "\n" + text : number.TrimEnd();
            var label = __instance.ItemValue;
            if (label != null)
            {
                label.enableWordWrapping = false;
            }
        }
        catch (System.Exception e)
        {
            Plugin.Trace("Stack with fill: " + e.Message);
        }
    }
}
