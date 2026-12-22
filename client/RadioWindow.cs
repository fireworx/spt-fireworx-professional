#if SPT5
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace Professional;

/// <summary>
/// The radio of the hideout at the Intelligence Center (author 2026-12-12): the people of the story who are only reached over the radio (Mr. Kerman, Voevoda, Taran, the radio station itself) have
/// no place on a map and no goods. Whoever the story has unlocked (the game's quest rewards do that) is listed here, TALK runs the game's own talk with him (<see cref="VTalk"/>).
/// </summary>
internal static class RadioWindow
{
    /// <summary>Mr. Kerman, Voevoda, Taran, the radio station.</summary>
    internal static readonly string[] Contacts = { "688246518448b05efd61d461", "688246958448b05efd61d462", "68fe15910f29ba3fdbba9d54", "68fe15990f29ba3fdbba9d55" };

    internal static async void Open()
    {
        try
        {
            var reply = await ProServer.Ask("/pro/trader/list", Newtonsoft.Json.JsonConvert.SerializeObject(new { Traders = Contacts }));
            var open = (reply["Traders"] as JArray ?? new JArray()).Where(t => (bool?)t["Unlocked"] == true).Select(t => (string)t["Id"]).ToList();
            var group = new MessagesPanel.Group { Key = "radio", Name = "Radio contacts" };
            if (open.Count == 0)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "Nobody answers yet.", Note = "The story brings you in contact with the people you reach over the radio." });
            }

            foreach (var id in open)
            {
                var trader = id;
                group.Rows.Add(new MessagesPanel.Row
                {
                    Label = ZoneService.TraderName(trader),
                    Verb = "TALK",
                    NoBulk = true,
                    Act = () =>
                    {
                        Talk(trader);
                        return Task.FromResult(false);
                    },
                });
            }

            Plugin.Log("TEST radio: " + open.Count + " of " + Contacts.Length + " contact(s) unlocked (" + string.Join(", ", open.Select(ZoneService.TraderName)) + ") - ok.");
            MessagesPanel.Open("RADIO", "CONTACTS", "", new List<MessagesPanel.Group> { group }, null, false);
        }
        catch (Exception e)
        {
            Plugin.LogError("Radio: " + e.Message);
            NotificationGate.Warn("The radio could not be read, see the log.");
        }
    }

    private static async void Talk(string trader)
    {
        await Task.Yield();
        MessagesPanel.Close();
        VTalk.Open(trader);
    }
}
#endif
