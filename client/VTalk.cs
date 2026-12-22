#if SPT5
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.Dialogs;
using UnityEngine;

namespace Professional;

/// <summary>
/// TALK at a trader (author 2026-12-11: quests of 1.3.5 ask to talk to a trader, the game's talk screen needs the 3D trader that our window does not have). A page of the trader tab runs the game's own
/// dialog controller (ClientBackendDialogController): it loads the trader's talk, decides which lines are open (variables, quests, standing), executes a chosen answer and saves the progress at the
/// server the way the game's screen does. The page shows what the trader said last, the lines before it, and every answer the game offers as a button - also when a talk has several ways.
/// </summary>
internal static class VTalk
{
    private static ClientBackendDialogController _talk;
    private static string _trader;
    private static int _executed;
    private static bool _nothing;

    internal static async void Open(string traderId)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            var session = SPTushonka.Reflection.Utils.ClientAppUtils.GetClientApp()?.Session?.TryCast<IEftSession>();
            if (player?.Profile == null || player.QuestController == null || session == null)
            {
                Toasts.Add("Talk: no player or session.", true);
                return;
            }

            // the page is drawn anew (an answer said, the tab redrawn): the running talk goes on
            if (_talk == null || _trader != traderId)
            {
                Stop();
                _trader = traderId;
                _executed = 0;
                _nothing = false;
                _talk = new ClientBackendDialogController(player.Profile, player.QuestController, player.InventoryController, session);
                await Il2.AwaitTask(_talk.StartDialogAsync(traderId, null, null));
                var dialog = _talk.CurrentDialog;
                Plugin.Log("TEST talk: the talk with " + ZoneService.TraderName(traderId) + " started on the trader tab (dialog " + (dialog == null ? "none" : dialog.Id.ToString()) + ", " + Choices().Count + " answer(s) open).");
                if (dialog == null)
                {
                    Stop();
                    _trader = traderId;
                    _nothing = true;
                }
            }

            MessagesPanel.Open("TALK", "TALK", "SAY", Build(), () => Task.FromResult(Build()), false, "END", End);
        }
        catch (Exception e)
        {
            Plugin.LogError("Talk: " + e);
            Toasts.Add("Talk failed: " + e.Message, true);
            Stop();
        }
    }

    private static Task<bool> End()
    {
        Stop();
        VStash.TalkEnded(); // the tab goes back to the quests and closes the embedded page
        return Task.FromResult(true);
    }

    internal static void Stop()
    {
        if (_talk == null)
        {
            return;
        }

        try
        {
            _talk.StopDialog();
            _talk.Dispose();
        }
        catch (Exception e)
        {
            Plugin.Trace("Talk stop: " + e.Message);
        }

        Plugin.Log("TEST talk: the talk with " + ZoneService.TraderName(_trader) + " ended after " + _executed + " answer(s).");
        _talk = null;
    }

    private static List<BaseTraderDialogLine> Choices()
    {
        var list = new List<BaseTraderDialogLine>();
        var lines = _talk?.CurrentDialog?.Lines;
        if (lines == null || _talk.HidePlayerChoices)
        {
            return list;
        }

        var e = lines.GetEnumerator();
        var walk = e.TryCast<Il2CppSystem.Collections.IEnumerator>();
        while (walk != null && walk.MoveNext())
        {
            var line = e.Current;
            if (line != null && line.DialogSide == EDialogSide.Player && line.IsActiveAndInteractive)
            {
                list.Add(line);
            }
        }

        return list;
    }

    private static string Text(DialogLineTextConstructor text)
    {
        try
        {
            var said = text?.GetDialogLine();
            // the game marks some answers with tags (<color=red>BACK</color>); the rows draw plain text, the tags are taken out (author 2026-12-13)
            said = said == null ? null : System.Text.RegularExpressions.Regex.Replace(said, "<[^<>]+>", "");
            return string.IsNullOrWhiteSpace(said) ? "..." : said.Trim();
        }
        catch (Exception e)
        {
            return "(" + e.Message + ")";
        }
    }

    private static List<MessagesPanel.Group> Build()
    {
        var name = ZoneService.TraderName(_trader);
        var group = new MessagesPanel.Group { Name = "TALK WITH " + name, Key = "talk" };
        if (_talk == null)
        {
            group.Rows.Add(new MessagesPanel.Row { Label = _nothing ? name + " has nothing to talk about at the moment." : "The talk has ended.", Blank = true });
            return new List<MessagesPanel.Group> { group };
        }

        // what was said before (oldest first, the last eight), the trader with his picture
        var said = new List<(bool Npc, string Who, string Text)>();
        try
        {
            var history = _talk.History;
            if (history != null)
            {
                var e = history.GetEnumerator();
                var walk = e.TryCast<Il2CppSystem.Collections.IEnumerator>();
                while (walk != null && walk.MoveNext())
                {
                    var line = e.Current;
                    if (line != null)
                    {
                        said.Add((line.DialogSide == EDialogSide.Npc, line.SpeakerName, string.IsNullOrWhiteSpace(line.Line) ? "..." : line.Line.Trim()));
                    }
                }
            }
        }
        catch (Exception e)
        {
            Plugin.Trace("Talk history: " + e.Message);
        }

        if (said.Count == 0 && _talk.LastNpcLine != null)
        {
            said.Add((true, name, Text(_talk.LastNpcLine.LineTextConstructor)));
        }

        foreach (var (npc, who, text) in said.Skip(Math.Max(0, said.Count - 8)))
        {
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = (npc ? (string.IsNullOrEmpty(who) ? name : who) : "You") + ":  " + text,
                Portrait = npc ? () => ZoneService.PortraitSprite(_trader) : null,
                Back = npc ? null : new Color32(60, 60, 50, 120),
            });
        }

        var choices = Choices();
        for (var i = 0; i < choices.Count; i++)
        {
            var line = choices[i];
            var number = i + 1;
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = number + ".  " + Text(line.LineTextConstructor),
                Verb = "SAY",
                NoBulk = true,
                Back = new Color32(90, 120, 70, 90),
                Act = () => Say(line, number),
            });
        }

        if (choices.Count == 0)
        {
            group.Rows.Add(new MessagesPanel.Row { Label = "(no answer open - END closes the talk)", Blank = true });
        }

        return new List<MessagesPanel.Group> { group };
    }

    private static async Task<bool> Say(BaseTraderDialogLine line, int number)
    {
        if (_talk == null)
        {
            return false;
        }

        var text = Text(line.LineTextConstructor);
        try
        {
            await Il2.AwaitTask(_talk.ExecuteLine(line));
            // the trader's answer is played without a 3D trader: what is left of an animation is skipped
            for (var i = 0; i < 20 && _talk != null && _talk.TrySkipAnimation(); i++)
            {
            }

            _executed++;
            Plugin.Log("TEST talk: answer " + number + " \"" + text + "\" said, " + Choices().Count + " answer(s) open now, the trader said \"" + (_talk?.LastNpcLine == null ? "-" : Text(_talk.LastNpcLine.LineTextConstructor)) + "\".");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Talk answer \"" + text + "\": " + e);
            return false;
        }
    }
}
#endif
