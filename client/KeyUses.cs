using System.Reflection;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional;

/// <summary>
/// Immersion setting Key Uses (author 2026-11-28; reworked 2026-12-11): how often a key opens a door. 1 to 40 and -1 (the game's own number) are put into the item table by the server
/// (server/ProKeys.cs SetTemplates), the game gets them when it starts; nothing is changed here afterwards. 0 = no limit: the key keeps its number and only does not use up a use when it
/// opens something (the game counts up and throws the key away inside UnlockOperation; the counter is moved out of reach there and put back afterwards).
/// </summary>
internal static class KeyUses
{
    private static KeyComponent _key;
    private static int _used;
    private static bool _logged;

    private const int OutOfReach = int.MinValue / 2;

    internal static void Before(KeyComponent key)
    {
        _key = null;
        if (key == null || Plugin.KeyUsesSetting != 0)
        {
            return;
        }

        _key = key;
        _used = key.NumberOfUsages;
        key.NumberOfUsages = OutOfReach; // counted up by one it is still far below any limit, so the game does not throw the key away
    }

    internal static void After()
    {
        if (_key == null)
        {
            return;
        }

        try
        {
            _key.NumberOfUsages = _used;
            if (!_logged)
            {
                _logged = true;
                Plugin.Log("TEST key uses: no limit - the key kept its uses (" + _used + " used) - ok.");
            }
        }
        finally
        {
            _key = null;
        }
    }

    internal class WorldPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(WorldInteractiveObject), nameof(WorldInteractiveObject.UnlockOperation));

        [PatchPrefix]
        private static void Prefix(KeyComponent key) => Before(key);

        [PatchPostfix]
        private static void Postfix() => After();
    }

    internal class KeycardDoorPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(KeycardDoor), nameof(KeycardDoor.UnlockOperation));

        [PatchPrefix]
        private static void Prefix(KeyComponent key) => Before(key);

        [PatchPostfix]
        private static void Postfix() => After();
    }

    internal class CardReaderPatch : ModulePatch
    {
        protected override MethodBase GetTargetMethod() => AccessTools.Method(typeof(CardReader), nameof(CardReader.UnlockOperation));

        [PatchPrefix]
        private static void Prefix(KeyComponent key) => Before(key);

        [PatchPostfix]
        private static void Postfix() => After();
    }
}
