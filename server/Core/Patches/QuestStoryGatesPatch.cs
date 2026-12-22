using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.Quest;

namespace Professional.Server.Core.Patches;

/// <summary>
/// SPT 5.0 (author 2026-12-07): quests of the traders hang on the main story (a quest asks for a story variable, "GlobalVariableValue") and on hidden gates of the quest config; Skier had no quest for the
/// author, because his story had not got far enough. Both checks answer "met" now, so the quests of all traders are on offer (their own rules, level, quests before them and loyalty, stay).
/// </summary>
public sealed class QuestStoryVariablesOpenPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => typeof(MainStoryChapterHelper).GetMethod(nameof(MainStoryChapterHelper.GlobalVariableRequirementsMet))!;

    [PatchPostfix]
    public static void Postfix(ref bool __result) => __result = true;
}

public sealed class QuestHiddenGatesOpenPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() => typeof(MainStoryChapterHelper).GetMethod(nameof(MainStoryChapterHelper.HiddenGateMet))!;

    [PatchPostfix]
    public static void Postfix(ref bool __result) => __result = true;
}
