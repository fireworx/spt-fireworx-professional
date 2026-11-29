using System.Reflection;
using HarmonyLib;
using SPTarkov.Reflection.Patching;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Eft.Match;
using SPTarkov.Server.Core.Models.Eft.Profile;
using SPTarkov.Server.Core.Services.InRaid;

namespace Professional.Server;

/// <summary>
/// Skill points the server gives in a raid (crafting, building) are kept here until the raid ends: SPT then takes the skills of the client's profile, which do not hold them (the client keeps
/// the hideout skills locked in a raid). After SPT has done that, <see cref="Pay"/> adds the kept points (TODO 23). A transit is a raid end too.
/// </summary>
public static class ProSkillBank
{
    private static readonly object Gate = new();

    private static string FileOf(PmcData pmc) =>
        System.IO.Path.Combine(ProLog.Folder, "skillbank", (ProHideout.Prop(pmc, "Id")?.ToString() ?? "unknown") + ".json");

    private static Dictionary<string, double> Load(PmcData pmc)
    {
        try
        {
            var file = FileOf(pmc);
            if (File.Exists(file))
            {
                return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, double>>(File.ReadAllText(file)) ?? [];
            }
        }
        catch (Exception e)
        {
            ProLog.Error("skill bank", e);
        }

        return [];
    }

    private static void Save(PmcData pmc, Dictionary<string, double> bank)
    {
        var file = FileOf(pmc);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
        File.WriteAllText(file, System.Text.Json.JsonSerializer.Serialize(bank));
    }

    public static void Add(PmcData pmc, Dictionary<string, double> gained)
    {
        if (gained.Count == 0)
        {
            return;
        }

        lock (Gate)
        {
            var bank = Load(pmc);
            foreach (var pair in gained)
            {
                bank[pair.Key] = (bank.TryGetValue(pair.Key, out var have) ? have : 0d) + pair.Value;
            }

            Save(pmc, bank);
            ProLog.Info("TEST skill bank: " + string.Join(", ", gained.Select(g => g.Key + " +" + g.Value)) + " kept until the raid ends - ok.");
        }
    }

    public static void Pay(PmcData pmc)
    {
        lock (Gate)
        {
            var bank = Load(pmc);
            if (bank.Count == 0)
            {
                return;
            }

            var paid = new List<string>();
            foreach (var skill in pmc.Skills?.Common ?? [])
            {
                if (bank.TryGetValue(skill.Id.ToString(), out var points))
                {
                    skill.Progress += points;
                    paid.Add(skill.Id + " +" + points);
                    bank.Remove(skill.Id.ToString());
                }
            }

            Save(pmc, bank);
            ProLog.Info("TEST skill bank: paid at the end of the raid: " + string.Join(", ", paid) + " - ok.");
        }
    }
}

public sealed class SkillBankRaidEndPatch : AbstractPatch
{
    protected override MethodBase GetTargetMethod()
    {
        return typeof(LocationLifecycleService).GetMethod(
            "HandlePostRaidPmc",
            BindingFlags.Instance | BindingFlags.NonPublic,
            Type.DefaultBinder,
            [typeof(MongoId), typeof(SptProfile), typeof(PmcData), typeof(bool), typeof(bool), typeof(bool), typeof(EndLocalRaidRequestData), typeof(string)],
            null
        )!;
    }

    [PatchPostfix]
    public static void Postfix(SptProfile fullServerProfile)
    {
        try
        {
            ProSkillBank.Pay(fullServerProfile.CharacterData.PmcData);
        }
        catch (Exception e)
        {
            ProLog.Error("skill bank pay", e);
        }
    }
}