using System.Reflection;
using ChatShared;
using EFT;
using EFT.Communications;
using EFT.UI.Chat;
using HarmonyLib;
using SPT.Reflection.Patching;
using SPT.Reflection.Utils;

namespace Professional.Core.Patches;

public class BlockTraderMailClaimAllPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(ChatScreen), nameof(ChatScreen.TransferAll),
            new[] { typeof(UpdatableChatDialogue) });
    }

    [PatchPrefix]
    public static bool Prefix(UpdatableChatDialogue dialog)
    {
        if (dialog == null || dialog.Type != EMessageType.NpcTraderMessage)
        {
            return true;
        }

        // whitelist BTR driver
        if (dialog._id == "656f0f98d80a697f855d34b1")
        {
            return true;
        }

        if (!MongoIdGuard.IsMongoIdFormat(dialog._id))
        {
            return true;
        }

        NotificationManager.DisplayWarningNotification("Trader mail is collected at the trader stash or in the pocket menu.");
        return false;
    }
}

internal static class MongoIdGuard
{
    public static bool IsMongoIdFormat(string id)
    {
        if (id == null || id.Length != 24)
        {
            return false;
        }

        foreach (var c in id)
        {
            if (!System.Uri.IsHexDigit(c))
            {
                return false;
            }
        }

        return true;
    }
}