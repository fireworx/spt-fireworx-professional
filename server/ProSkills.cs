using SPTarkov.Server.Core.Models.Eft.Common;

namespace Professional.Server;

/// <summary>
/// Skill points the server gives in a raid (crafting, building) do not survive the end of the raid: SPT then takes the skills of the client's profile (HandlePostRaidPmc). So the server tells the
/// client what it gave (the difference of the skills before and after the step) and the client adds it to its own skills (TODO 23; the gym does the same on the client).
/// </summary>
public static class ProSkills
{
    public static Dictionary<string, double> Snapshot(PmcData pmc)
    {
        var map = new Dictionary<string, double>();
        foreach (var skill in pmc.Skills?.Common ?? [])
        {
            map[skill.Id.ToString()] = skill.Progress;
        }

        return map;
    }

    public static Dictionary<string, double> Delta(Dictionary<string, double> before, PmcData pmc)
    {
        var result = new Dictionary<string, double>();
        foreach (var pair in Snapshot(pmc))
        {
            var gain = pair.Value - (before.TryGetValue(pair.Key, out var was) ? was : 0d);
            if (gain > 0.0001)
            {
                result[pair.Key] = Math.Round(gain, 3);
            }
        }

        return result;
    }
}
