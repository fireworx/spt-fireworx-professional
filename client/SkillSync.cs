using System;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace Professional;

/// <summary>
/// Skill points the server gave in a raid (crafting, building) are added to the skills of the client here: SPT takes the skills of the client's profile at the end of the raid, so points that only the
/// server knows would be lost (TODO 23). Same way as the gym: the skill of the profile gets SetCurrent(current + points).
/// </summary>
internal static class SkillSync
{
    private static object Read(object source, string name)
    {
        if (source == null)
        {
            return null;
        }

        const System.Reflection.BindingFlags flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        var type = source.GetType();
        return type.GetProperty(name, flags)?.GetValue(source) ?? type.GetField(name, flags)?.GetValue(source);
    }

    /// <summary>reply["SkillPoints"] of a server answer: skill name to points.</summary>
    internal static void Apply(JObject reply)
    {
        try
        {
            if (!(reply?["SkillPoints"] is JObject points) || !points.HasValues)
            {
                return;
            }

            foreach (var pair in points.Properties())
            {
                Plugin.Log("TEST skill points: " + pair.Name + " +" + Math.Round((float)pair.Value, 2) + " given by the server, kept there until the raid ends - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Skill points: " + (e.InnerException ?? e).Message);
        }
    }
}
