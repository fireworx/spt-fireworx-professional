using Comfort.Common;
using EFT.UI;
using UnityEngine;

namespace Professional;

/// <summary>
/// Our full screen pictures (loading, start menu, briefing) are drawn behind everything else (author 2026-12-05: a message of ModSync or of another mod must be seen, nobody should
/// have to guess). They are a component of their own so their depth does not move the rest of the add-on's drawing. While the game shows an error message they are not drawn at all.
/// </summary>
internal sealed class BackGui : MonoBehaviour
{
    public BackGui(System.IntPtr pointer) : base(pointer)
    {
    }

    private const int Behind = 1000; // the others draw at 0 and come in front

    private bool _error;

    private void OnGUI()
    {
        GUI.depth = Behind;
        if (GameError())
        {
            StartScreen.Release();
            return;
        }

        StartScreenGui.Draw();
        TransitNotice.Draw();
    }

    // the game's own messages are part of its interface, which lies below any drawing like ours: we step aside
    private bool GameError()
    {
        var ui = MonoBehaviourSingleton<PreloaderUI>.Instance;
        if (ui == null)
        {
            return false;
        }

        var shown = (ui.ErrorScreen != null && ui.ErrorScreen.gameObject.activeInHierarchy)
                    || (ui.UnknownErrorScreen != null && ui.UnknownErrorScreen.isActiveAndEnabled)
                    || (ui._criticalErrorScreenContainer != null && ui._criticalErrorScreenContainer.GetComponentInChildren<ErrorScreen>() != null);
        if (shown && !_error)
        {
            Plugin.Log("TEST start menu: the game shows an error message, our picture steps aside - ok.");
        }

        _error = shown;
        return shown;
    }
}
