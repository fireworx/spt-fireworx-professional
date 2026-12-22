using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Models.Eft.Game;

namespace Professional.Server.Core.Patches;

/// <summary>
/// SPT 5.0 (author 2026-12-07): the game offers three modes at the start (regular, pve, pvp-season) and shows a screen to choose; only PvE is ever played. The server reports PvE as the only available mode,
/// so that the game has nothing to choose and goes on to the menu.
/// </summary>
public sealed class GameConfigPveOnlyPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(GameController).GetMethod(nameof(GameController.GetGameConfig))!;
    }

    [PatchPostfix]
    public static void Postfix(ref GameConfigResponse __result)
    {
        if (__result != null)
        {
            __result.AvailableGameModes = new Dictionary<string, bool> { { "pve", true } };
        }
    }
}
