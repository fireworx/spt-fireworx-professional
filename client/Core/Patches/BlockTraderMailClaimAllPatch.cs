using System.Reflection;
using ChatShared;
using EFT.Communications;
using HarmonyLib;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;

namespace Professional.Core.Patches;

/// <summary>
/// The take all button (5.0: ChatScreen.TransferAll is built into its callers, its delegate ChatScreen._TransferAll_b__54_0 runs): trader mail is not taken in the chat.
/// </summary>
public class BlockTraderMailClaimAllPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(EFT.UI.Chat.ChatScreen), "_TransferAll_b__54_0", new[] { typeof(Il2CppReferenceArray<DialogueChatMessage>) });
    }

    [PatchPrefix]
    public static bool Prefix(Il2CppReferenceArray<DialogueChatMessage> __0)
    {
        if (__0 == null)
        {
            return true;
        }

        foreach (var message in __0)
        {
            if (MongoIdGuard.Block(message?.Member?.Id))
            {
                return false;
            }
        }

        return true;
    }
}

internal static class MongoIdGuard
{
    /// <summary>True (and the warning shown) when the mail is from a trader: a 24 hex id, the BTR driver is allowed.</summary>
    public static bool Block(string traderId)
    {
        if (string.IsNullOrEmpty(traderId) || traderId == "656f0f98d80a697f855d34b1" || !IsMongoIdFormat(traderId))
        {
            return false;
        }

        NotificationManager.DisplayWarningNotification("Trader mail is collected at the trader stash or in the pocket menu.");
        return true;
    }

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
