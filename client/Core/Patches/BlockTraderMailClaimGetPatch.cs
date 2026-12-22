using System.Reflection;
using ChatShared;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace Professional.Core.Patches;

/// <summary>
/// The take button of one mail (5.0: AttachmentMessageView.CG_Awake is gone; the button reaches the chat screen through the delegate ChatScreen._DialogueSelected_b__56_1,
/// that one runs): trader mail is not taken in the chat.
/// </summary>
public class BlockTraderMailClaimGetPatch : ModulePatch
{
    protected override MethodBase GetTargetMethod()
    {
        return AccessTools.Method(typeof(EFT.UI.Chat.ChatScreen), "_DialogueSelected_b__56_1", new[] { typeof(DialogueChatMessage) });
    }

    [PatchPrefix]
    public static bool Prefix(DialogueChatMessage __0)
    {
        return !MongoIdGuard.Block(__0?.Member?.Id);
    }
}
