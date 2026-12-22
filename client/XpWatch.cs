using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using EFT;
using UnityEngine;

namespace Professional;

/// <summary>
/// Measurement for TODO 23 (live sync of level, experience and skills): does the client count level, experience and skills during the raid, or only at its end? Every two seconds the values of the
/// profile of the player are read; a change goes to the log as a TEST line ('TEST xp live: ...'). Reads only, changes nothing.
/// </summary>
internal static class XpWatch
{
    private static float _next;
    private static string _last = "";
    private static readonly Dictionary<string, string> Skills = new Dictionary<string, string>();
    private static bool _logged;
    private static double _experience;
    private static readonly Dictionary<string, double> SkillValues = new Dictionary<string, double>();
    private static string _sent = "";
    private static float _nextSend;

    private static object Read(object source, string name)
    {
        if (source == null)
        {
            return null;
        }

        var type = source.GetType();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        return type.GetProperty(name, flags)?.GetValue(source) ?? type.GetField(name, flags)?.GetValue(source);
    }

    /// <summary>The live sync (TODO 23, author 2026-11-27): in a raid the server gets the experience and the skills of the client when they changed (at most every 10 seconds), so level checks of traders and quests see the new level.</summary>
    private static async void Send()
    {
        if (Time.unscaledTime < _nextSend || !Plugin.IsInRaid() || SkillValues.Count == 0)
        {
            return;
        }

        var body = Newtonsoft.Json.JsonConvert.SerializeObject(new { Experience = _experience, Skills = SkillValues });
        if (body == _sent)
        {
            return;
        }

        _nextSend = Time.unscaledTime + 10f;
        _sent = body;
        try
        {
            await SPTushonka.Common.Http.RequestHandler.PostJsonAsync("/pro/live/sync", body);
        }
        catch (Exception e)
        {
            _sent = "";
            Plugin.LogError("Live sync failed: " + e.Message);
        }
    }

    internal static void Tick()
    {
        if (Time.unscaledTime < _next)
        {
            return;
        }

        _next = Time.unscaledTime + 2f;
        var player = GamePlayerOwner.MyPlayer;
        var profile = player?.Profile;
        if (profile == null)
        {
            return;
        }

        try
        {
            var info = Read(profile, "Info");
            var level = Read(info, "Level");
            var experience = Read(info, "Experience");
            var session = Read(Read(Read(profile, "Stats"), "Eft"), "TotalSessionExperience");
            _experience = experience == null ? _experience : Convert.ToDouble(experience);
            var now = "level " + level + ", experience " + experience + ", session experience " + session;
            if (now != _last)
            {
                Plugin.Log("TEST xp live: " + (_last.Length == 0 ? "start: " : "changed: ") + now + ".");
                _last = now;
            }

            var skills = Read(profile, "Skills");
            foreach (var member in skills?.GetType().GetMembers(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic) ?? new MemberInfo[0])
            {
                object value = member is FieldInfo f ? f.GetValue(skills) : member is PropertyInfo p && p.GetIndexParameters().Length == 0 ? p.GetValue(skills) : null;
                if (value is string || !(value is IEnumerable list))
                {
                    continue;
                }

                foreach (var skill in list)
                {
                    var id = Read(skill, "Id")?.ToString() ?? Read(skill, "Name")?.ToString();
                    var progress = Read(skill, "Current") ?? Read(skill, "Progress");
                    var skillLevel = Read(skill, "Level");
                    if (id == null || progress == null)
                    {
                        continue;
                    }

                    var text = "level " + skillLevel + ", progress " + progress;
                    if (Skills.TryGetValue(id, out var before) && before != text)
                    {
                        Plugin.Log("TEST xp live: skill " + id + " changed: " + before + " -> " + text + ".");
                    }

                    Skills[id] = text;
                    SkillValues[id] = Convert.ToDouble(progress);
                }
            }

            Send();

            if (!_logged)
            {
                _logged = true;
                Plugin.Log("TEST xp live: watching " + Skills.Count + " skill(s) of the profile (level, experience, skills are logged when they change).");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("XP watch: " + e.Message);
            _next = Time.unscaledTime + 60f;
        }
    }
}
