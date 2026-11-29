using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using Professional.Server.Core.Services;

namespace Professional.Server.Core.Patches;

public sealed class GetCompleteProfilePatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(ProfileHelper).GetMethod(nameof(ProfileHelper.GetCompleteProfile))!;
    }

    [PatchPostfix]
    public static void Postfix(MongoId sessionId, ref List<PmcData> __result)
    {
        if (!ProService.ShouldApplyProfiRules(sessionId))
        {
            return;
        }

        if (__result.Count == 0)
        {
            return;
        }

        var pmc = __result[0];
        StateService.WithState(sessionId, state => HideoutService.UpdateTraderAccess(pmc, state));
    }
}