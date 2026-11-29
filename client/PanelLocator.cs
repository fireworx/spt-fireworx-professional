using System.Linq;
using EFT.UI;
using UnityEngine;

namespace Professional;

/// <summary>
/// Finds the stash panel of the open inventory without scanning every object of the game (Resources.FindObjectsOfTypeAll took its time each frame while the
/// bars of ours waited for the panel, author 2026-11-24: the inventory lags). The inventory screen is known from its Show; its own children are searched first, the
/// slow search over all objects runs at most twice a second.
/// </summary>
internal static class PanelLocator
{
    internal static InventoryScreen Screen;
    private static float _nextSlow;

    internal static SimpleStashPanel Find()
    {
        if (Screen != null)
        {
            var near = Screen.GetComponentsInChildren<SimpleStashPanel>(false).FirstOrDefault();
            if (near != null)
            {
                return near;
            }
        }

        if (Time.realtimeSinceStartup < _nextSlow)
        {
            return null;
        }

        _nextSlow = Time.realtimeSinceStartup + 0.5f;
        return Resources.FindObjectsOfTypeAll<SimpleStashPanel>().FirstOrDefault(p => p != null && p.gameObject.activeInHierarchy);
    }
}