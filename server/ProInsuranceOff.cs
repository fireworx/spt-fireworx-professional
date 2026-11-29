using System.Reflection;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Services.Commerce;

namespace Professional.Server;

/// <summary>No insurance (author 2026-11-27, TODO 22): after a raid the server does not start the process that decides what insured items are lost and returned by mail.</summary>
public sealed class InsuranceOffPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod() =>
        typeof(InsuranceService).GetMethod("StartPostRaidInsuranceLostProcess", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!;

    [PatchPrefix]
    public static bool Prefix()
    {
        ProLog.Info("TEST insurance: the insurance process after the raid was skipped - ok.");
        return false;
    }
}