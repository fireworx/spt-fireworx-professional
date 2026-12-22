using System;
using System.Reflection;
using EFT.InputSystem;
using EFT.UI.Settings;
using HarmonyLib;
using SPTushonka.Reflection.Patching;
using TMPro;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// Unbinding keys (author 2026-12-04): the controls of the game can only be replaced, never cleared. A right click on the key of a command (the first or the second key) now clears it; the field shows the game's own "not set" text,
/// and the settings are saved with the other settings as always (Accept).
/// </summary>
public class KeyUnbindPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(CommandKeyPair), "Show");

    [PatchPostfix]
    public static void Postfix(CommandKeyPair __instance)
    {
        try
        {
            Hook(__instance, "_keyButton", "_keyName", 0);
            Hook(__instance, "_key2Button", "_key2Name", 1);
        }
        catch (Exception e)
        {
            Plugin.Trace("Key unbind: " + e.Message);
        }
    }

    private static void Hook(CommandKeyPair pair, string buttonField, string textField, int index)
    {
        var flags = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        var button = pair.GetType().GetField(buttonField, flags)?.GetValue(pair) as Button;
        var text = pair.GetType().GetField(textField, flags)?.GetValue(pair) as TMP_Text;
        if (button == null || text == null)
        {
            return;
        }

        var click = button.gameObject.GetComponent<RightClick>() ?? button.gameObject.AddComponent<RightClick>();
        click.Action = () => Clear(pair, text, index);
    }

    private static void Clear(CommandKeyPair pair, TMP_Text text, int index)
    {
        try
        {
            var group = pair.KeyGroup;
            if (group?.variants == null || index >= group.variants.Count)
            {
                return;
            }

            var empty = new InputSource();
            empty.keyCode?.Clear();
            group.variants[index] = empty;
            pair.GetType().GetMethod("UpdateKeyNameText", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.Invoke(pair, new object[] { text, index });
            (pair.GetType().GetField("OnKeyPressedAction", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(pair) as Action)?.Invoke();
            Plugin.Log("TEST key unbind: " + group.keyName + " key " + (index + 1) + " cleared - ok.");
        }
        catch (Exception e)
        {
            Plugin.LogError("Key unbind: " + e.Message);
        }
    }
}
