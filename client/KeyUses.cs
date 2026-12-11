using System.Collections.Generic;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// Immersion setting Key Uses (author 2026-11-28): how often a key opens a door. 0 = as often as you like, 1 to 40 = that many uses, -1 = as the game has it. The
/// templates of the keys are set (the game reads them when a door is opened); the originals are kept so the setting can be switched back.
/// </summary>
internal static class KeyUses
{
    private static readonly Dictionary<string, int> Originals = new Dictionary<string, int>();
    private static int _applied = int.MinValue;
    private static bool _hooked, _dirty = true;

    internal static void Tick()
    {
        if (!_hooked && Plugin.Instance != null)
        {
            _hooked = true;
            Plugin.Instance.Config.SettingChanged += (_, args) => { if (args.ChangedSetting.Definition.Key == "Key Uses") _dirty = true; };
        }

        if (!_dirty)
        {
            return; // set once the game's item table is there, then only when the setting is changed
        }

        var wanted = Plugin.KeyUsesSetting;
        if (wanted == _applied || !Singleton<ItemFactory>.Instantiated)
        {
            return;
        }

        try
        {
            var changed = 0;
            foreach (var template in Singleton<ItemFactory>.Instance.ItemTemplates.Values)
            {
                if (!(template is KeyTemplate key))
                {
                    continue;
                }

                var id = key._id.ToString();
                if (!Originals.ContainsKey(id))
                {
                    Originals[id] = key.MaximumNumberOfUsage;
                }

                var target = wanted < 0 ? Originals[id] : wanted;
                if (key.MaximumNumberOfUsage != target)
                {
                    key.MaximumNumberOfUsage = target;
                    changed++;
                }
            }

            _applied = wanted;
            _dirty = false;
            Plugin.Log("TEST key uses: " + changed + " key(s) set to " + (wanted < 0 ? "the game's own uses" : wanted == 0 ? "no limit" : wanted + " uses") + " (" + Originals.Count + " keys known) - ok.");
        }
        catch (System.Exception e)
        {
            _applied = wanted;
            Plugin.LogError("Key uses: " + e.Message);
        }
    }
}
