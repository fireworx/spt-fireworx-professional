using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using SPT.Reflection.Utils;

namespace Professional;

/// <summary>
/// The setting Hide Unknown Quests (author 2026-11-29, off by default): a quest a trader offers is known only after the player has been at that trader since it is offered (his screen, or standing
/// at him). Until then it is not in the briefing, Quests by map and the needs overview. Accepted quests are always shown. What is known is kept per character in config\FireWorx-PRO.knownquests.txt.
/// </summary>
internal static class KnownQuests
{
    private static HashSet<string> _known;

    private static string FilePath => Path.Combine(global::BepInEx.Paths.ConfigPath, "FireWorx-PRO.knownquests.txt");

    private static string Profile => ClientAppUtils.GetClientApp()?.Session?.Profile?.Id ?? "";

    private static HashSet<string> Known
    {
        get
        {
            if (_known == null)
            {
                try
                {
                    _known = new HashSet<string>(File.Exists(FilePath) ? File.ReadAllLines(FilePath) : new string[0]);
                }
                catch (Exception e)
                {
                    Plugin.LogError("Known quests: " + e.Message);
                    _known = new HashSet<string>();
                }
            }

            return _known;
        }
    }

    /// <summary>Is this entry of the quest overview of the server to be shown?</summary>
    internal static bool Show(JToken quest) => !Plugin.HideUnknownQuests || (string)quest["Status"] != "Available" || Known.Contains(Profile + ";" + (string)quest["Id"]);

    /// <summary>The player is at this trader: what he offers now is known. Kept also while the setting is off, so switching it on does not hide what was seen.</summary>
    internal static async void Visit(string traderId)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/quests/overview", "{}"));
            if (!((bool?)reply["Ok"] ?? false) || Profile.Length == 0)
            {
                return;
            }

            var added = (reply["Quests"] as JArray ?? new JArray()).Where(q => (string)q["TraderId"] == traderId).Count(q => Known.Add(Profile + ";" + (string)q["Id"]));
            if (added > 0)
            {
                File.WriteAllLines(FilePath, Known);
                Plugin.Log("TEST known quests: " + added + " quest(s) of " + QuestOverview.TraderName(traderId) + " are known now - ok.");
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Known quests: " + e.Message);
        }
    }
}
