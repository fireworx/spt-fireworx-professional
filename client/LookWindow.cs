using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;

namespace Professional;

/// <summary>
/// The look of the hideout (TODO 20, point 3): walls, floor, ceiling and the targets of the shooting range, picked from the options of the game. There is no hideout scene to show them in,
/// so this is only what the profile says (and what the real hideout would show the next time it is opened).
/// </summary>
public static class LookWindow
{
    private static readonly Dictionary<string, string> Titles = new Dictionary<string, string>
    {
        ["Wall"] = "Walls", ["Floor"] = "Floor", ["Ceiling"] = "Ceiling", ["ShootingRangeMark"] = "Shooting range targets", ["Light"] = "Light",
    };

    public static async void Open()
    {
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("HIDEOUT LOOK", "STATIONS", "APPLY", groups, Load, false);
    }

    private static string Pretty(string name)
    {
        var text = (name ?? "").Replace('_', ' ');
        return text.Length > 0 ? text.Substring(0, 1).ToUpperInvariant() + text.Substring(1) : text;
    }

    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/look/info", "{}"));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Hideout look failed: " + reply["Error"]);
                NotificationGate.Warn("Could not read the hideout look.");
                return null;
            }

            var groups = new List<MessagesPanel.Group>();
            foreach (var part in reply["Parts"] as JArray ?? new JArray())
            {
                var type = (string)part["Type"];
                var group = new MessagesPanel.Group { Key = "look" + type, Name = Titles.TryGetValue(type, out var title) ? title : type };
                foreach (var option in part["Options"] as JArray ?? new JArray())
                {
                    var id = (string)option["OfferId"];
                    var name = Pretty((string)option["Name"]);
                    var selected = (bool?)option["Selected"] ?? false;
                    var available = (bool?)option["Available"] ?? false;
                    var row = new MessagesPanel.Row
                    {
                        Label = name + (selected ? "   (in use)" : available ? "" : "   (" + (string)option["Why"] + ")"),
                        Good = selected || available,
                        Verb = selected ? "IN USE" : "APPLY",
                        NoBulk = true
                    };
                    if (available && !selected)
                    {
                        row.Act = () => Apply(id, name);
                    }

                    group.Rows.Add(row);
                }

                groups.Add(group);
            }

            return groups;
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout look failed: " + e.Message);
            return null;
        }
    }

    private static async Task<bool> Apply(string id, string name)
    {
        try
        {
            var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/pro/look/set", JsonConvert.SerializeObject(new { OfferId = id })));
            if (!((bool?)reply["Ok"] ?? false))
            {
                NotificationGate.Warn("Could not apply: " + reply["Error"]);
                return false;
            }

            NotificationGate.Message(name + " applied.");
            Plugin.Log("TEST hideout look: " + name + " applied - ok.");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Hideout look apply failed: " + e.Message);
            return false;
        }
    }
}
