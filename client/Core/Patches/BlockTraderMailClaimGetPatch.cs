using System.Reflection;
using ChatShared;
using EFT;
using EFT.Communications;
using EFT.UI.Chat;
using HarmonyLib;
using SPT.Reflection.Patching;
using SPT.Reflection.Utils;

namespace Professional.Core.Patches;

public class BlockTraderMailClaimGetPatch : ModulePatch
{
    private static readonly AccessTools.FieldRef<MessageView, DialogueChatMessage> _messageField =
        AccessTools.FieldRefAccess<MessageView, DialogueChatMessage>("DialogueChatMessage");

    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(AttachmentMessageView), "CG_Awake");
    }

    [PatchPrefix]
    public static bool Prefix(AttachmentMessageView __instance)
    {
        var traderId = _messageField(__instance)?.Member?.Id;
        if (string.IsNullOrEmpty(traderId))
        {
            return true;
        }

        // whitelist BTR driver
        if (traderId == "656f0f98d80a697f855d34b1")
        {
            return true;
        }

        if (!MongoIdGuard.IsMongoIdFormat(traderId))
        {
            return true;
        }

        NotificationManager.DisplayWarningNotification("Trader mail is collected at the trader stash or in the pocket menu.");
        return false;
    }
}