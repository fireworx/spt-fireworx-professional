using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using EFT;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPTushonka.Common.Http;

namespace Professional;

/// <summary>
/// The rest space from inside a raid: sleeping until a time of day or for a number of hours. The clock of the raid jumps ahead,
/// hunger and thirst grow for the hours slept, and the server lets the hideout (productions, generator, filters) run for them.
/// </summary>
public static class RestWindow
{
    private static double _hours = 4;
    private static string _trader;

    public static void Open() => OpenAt(null);

    /// <summary>The bed of a trader (null: the rest space of the hideout): paid by the hour, the price depends on the trader's loyalty level.</summary>
    public static async void OpenAt(string traderId)
    {
        _trader = traderId;
        var groups = await Load();
        if (groups == null)
        {
            return;
        }

        MessagesPanel.Open("REST", "REST", "SLEEP", groups, Load, false);
    }

    private static object Read(object source, string name)
    {
        if (source == null)
        {
            return null;
        }

        var type = source.GetType();
        return type.GetProperty(name)?.GetValue(source) ?? type.GetField(name)?.GetValue(source);
    }

    /// <summary>Current and maximum of "Energy" or "Hydration" of the player, or null.</summary>
    internal static (float Current, float Max)? Need(Player player, string name)
    {
        try
        {
            var value = Read(player.ActiveHealthController, name) ?? Read(player.HealthController, name);
            var current = Read(value, "Current");
            var max = Read(value, "Maximum");
            if (current == null)
            {
                return null;
            }

            return (Convert.ToSingle(current), max == null ? 100f : Convert.ToSingle(max));
        }
        catch (Exception e)
        {
            Plugin.LogError("Rest: could not read " + name + ": " + e.Message);
            return null;
        }
    }

    internal static bool Change(Player player, string method, float delta)
    {
        try
        {
            // SPT 5.0: reflection does not find the methods on the interop type (the log was flooded each frame); the calls are typed
            var controller = player.ActiveHealthController;
            if (controller == null)
            {
                return false;
            }

            switch (method)
            {
                case "ChangeEnergy":
                    controller.ChangeEnergy(delta);
                    return true;
                case "ChangeHydration":
                    controller.ChangeHydration(delta);
                    return true;
                default:
                    Plugin.LogError("Rest: unknown change " + method + ".");
                    return false;
            }
        }
        catch (Exception e)
        {
            Plugin.LogError("Rest: " + method + " failed: " + (e.InnerException ?? e).Message);
            return false;
        }
    }

    /// <summary>Sleeps at the bed of a trader (the buttons in the inventory next to his stash): paid by the hour, the clock jumps, energy and hydration drop.</summary>
    internal static Task<bool> SleepAt(string traderId, double hours)
    {
        _trader = traderId;
        return Sleep(hours);
    }

    internal static double HoursUntil(DateTime now, int hour)
    {
        var target = new DateTime(now.Year, now.Month, now.Day, hour, 0, 0, now.Kind);
        if (target <= now.AddMinutes(1))
        {
            target = target.AddDays(1);
        }

        return (target - now).TotalHours;
    }

    private static string Clock(DateTime now) => now.ToString("HH:mm");

    public static async Task<List<MessagesPanel.Group>> Load()
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return null;
            }

            var group = new MessagesPanel.Group { Name = _trader == null ? "Rest space" : "Bed", Key = "rest" };
            long? rate = null;
            if (_trader == null)
            {
                var reply = await ProServer.Ask("/pro/rest/info");
                var level = (int?)reply["Level"] ?? 0;
                if (!((bool?)reply["Ok"] ?? false) || level <= 0)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "The rest space is not built in your hideout yet.", Good = false });
                    return new List<MessagesPanel.Group> { group };
                }
            }
            else
            {
                rate = Plugin.BedPrice(TraderLevel.Of(player, _trader));
                if (rate == null)
                {
                    group.Rows.Add(new MessagesPanel.Row { Label = "The bed is there from loyalty level 2 of this trader on.", Good = false });
                    return new List<MessagesPanel.Group> { group };
                }

                group.Rows.Add(new MessagesPanel.Row
                {
                    Label = "One hour of sleep costs " + rate.Value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)
                        + " roubles (you carry " + FastTravel.CarriedRoubles(player).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + ")."
                });
            }

            string Play(double hours) => RealTime.Note(hours * 3600);
            string Cost(double hours) => rate == null ? "" : "   " + ((long)Math.Round(hours * rate.Value)).ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " roubles";

            var now = RaidClock.Now();
            var energy = Need(player, "Energy");
            var hydration = Need(player, "Hydration");
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = "Time " + (now.HasValue ? Clock(now.Value) : "?")
                    + "   Energy " + (energy.HasValue ? Math.Round(energy.Value.Current) + "/" + Math.Round(energy.Value.Max) : "?")
                    + "   Hydration " + (hydration.HasValue ? Math.Round(hydration.Value.Current) + "/" + Math.Round(hydration.Value.Max) : "?")
            });
            if (!now.HasValue)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "The clock of the raid is not available.", Good = false });
                return new List<MessagesPanel.Group> { group };
            }

            foreach (var hour in new[] { 7, 22 })
            {
                var hours = HoursUntil(now.Value, hour);
                var wanted = hours;
                group.Rows.Add(new MessagesPanel.Row
                {
                    Label = "Sleep until " + hour.ToString("00") + ":00  (" + Math.Round(hours, 1) + " hours)" + Play(hours) + Cost(hours),
                    Verb = "SLEEP",
                    NoBulk = true,
                    Act = () => Sleep(wanted)
                });
            }

            var custom = new MessagesPanel.Row
            {
                Label = "Sleep for " + _hours + " hours (until " + Clock(now.Value.AddHours(_hours)) + ")" + Play(_hours) + Cost(_hours),
                NoBulk = true,
                Act = () => Sleep(_hours),
                Buttons = new List<(string, Func<Task<bool>>)>
                {
                    ("-1 h", () => { _hours = Math.Max(1, _hours - 1); return Task.FromResult(true); }),
                    ("+1 h", () => { _hours = Math.Min(12, _hours + 1); return Task.FromResult(true); }),
                    ("SLEEP", () => Sleep(_hours))
                }
            };
            group.Rows.Add(custom);
            return new List<MessagesPanel.Group> { group };
        }
        catch (Exception e)
        {
            Plugin.LogError("Reading the rest space failed: " + e);
            NotificationGate.Warn("Could not read the rest space, see log.");
            return null;
        }
    }

    private static async Task<bool> Sleep(double hours)
    {
        try
        {
            var player = GamePlayerOwner.MyPlayer;
            if (player == null)
            {
                return false;
            }

            long price = 0;
            if (_trader != null)
            {
                var rate = Plugin.BedPrice(TraderLevel.Of(player, _trader));
                if (rate == null)
                {
                    NotificationGate.Warn("There is no bed at this trader yet.");
                    return false;
                }

                price = (long)Math.Round(hours * rate.Value);
                if (FastTravel.CarriedRoubles(player) < price)
                {
                    NotificationGate.Warn("Not enough roubles carried (" + price.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) + " needed).");
                    return false;
                }
            }

            var reply = await ProServer.Ask("/pro/rest/sleep", JsonConvert.SerializeObject(new { Hours = hours, Rented = _trader != null }));
            if (!((bool?)reply["Ok"] ?? false))
            {
                Plugin.LogError("Rest failed: " + reply["Error"]);
                NotificationGate.Warn("Could not sleep: " + reply["Error"]);
                return false;
            }

            if (price > 0 && !await FastTravel.Pay(player, price))
            {
                Plugin.LogError("Slept, but the roubles could not be taken (" + price + ").");
            }

            var skipped = RaidClock.Skip(hours);
            var notes = new List<string>();
            var energy = Need(player, "Energy");
            var hydration = Need(player, "Hydration");
            if (energy.HasValue)
            {
                var cost = (float)Math.Min(hours * Plugin.SleepEnergy, Math.Max(0f, energy.Value.Current - 5f));
                if (cost > 0f && Change(player, "ChangeEnergy", -cost))
                {
                    notes.Add("energy -" + Math.Round(cost));
                }
            }

            if (hydration.HasValue)
            {
                var cost = (float)Math.Min(hours * Plugin.SleepHydration, Math.Max(0f, hydration.Value.Current - 5f));
                if (cost > 0f && Change(player, "ChangeHydration", -cost))
                {
                    notes.Add("hydration -" + Math.Round(cost));
                }
            }

            if (_trader == null)
            {
                HideoutRegen.Credit(hours); // the rest space of the hideout: the stations regenerate for the hours slept
            }

            Plugin.Log("Rest: slept " + hours + " hours (clock moved: " + skipped + "; " + string.Join(", ", notes) + ").");
            // the hours slept finished crafts and moved the stations on: a window that is open (a station in the hideout tab, the crafts) reads its state again
            MenuStack.Changed();
            MessagesPanel.RefreshNow();
            VStash.Redraw();
            NotificationGate.Message("You slept " + Math.Round(hours, 1) + " hours" + (notes.Count > 0 ? " (" + string.Join(", ", notes) + ")" : "") + ".");
            return true;
        }
        catch (Exception e)
        {
            Plugin.LogError("Sleeping failed: " + e);
            NotificationGate.Warn("Could not sleep, see log.");
            return false;
        }
    }
}
