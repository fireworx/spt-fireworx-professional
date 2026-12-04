using System.Collections;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;

namespace Professional.Server;

public sealed class BriefingResponse
{
    public bool Ok { get; set; }
    public int Day { get; set; }

    /// <summary>The date of the world: "Day 17", from the 31st day "Month 2, Day 1", from the 361st "Year 2, Month 1, Day 1" (months of 30 days, years of 12 months), counted from the world hours saved apart.</summary>
    public string Date { get; set; } = "";
    public string Season { get; set; } = "";
    public double HoursToNextSeason { get; set; }
    public string NextSeason { get; set; } = "";

    /// <summary>The weather of the next raid in one line (kept for the raid).</summary>
    public string Weather { get; set; } = "";

    /// <summary>The stations that need something now (nothing in the slots, or only the last container left and it is opened: with the percentage), one line each.</summary>
    public List<string> Needs { get; set; } = [];

    public string? Error { get; set; }
}

public static class ProBriefing
{
    // the stations that use up something the player has to put in (area type, name, what)
    private static readonly (int Type, string Name, string What)[] Consumers =
    [
        (4, "Generator", "fuel"),
        (6, "Water collector", "filter"),
        (17, "Air filtering unit", "filter"),
    ];

    private static string Time(double seconds)
    {
        var span = TimeSpan.FromSeconds(Math.Max(0, seconds));
        return span.TotalHours >= 1 ? (int)span.TotalHours + " h " + span.Minutes + " min" : span.Minutes + " min";
    }

    /// <summary>What the briefing shows besides the quests: the day and the season of the raid time, and the stations that need fuel or a filter.</summary>
    public static BriefingResponse Handle(MongoId sessionId, ProfileHelper profiles, IServiceProvider services, SPTarkov.Server.Core.Models.Spt.Tables.HideoutTable table)
    {
        var response = new BriefingResponse();
        try
        {
            var hours = ProPersistentLoot.Hours(sessionId.ToString());
            response.Day = (int)(hours / 24) + 1;
            var dayIndex = response.Day - 1;
            var year = dayIndex / 360 + 1;
            var month = dayIndex % 360 / 30 + 1;
            var dayOfMonth = dayIndex % 30 + 1;
            response.Date = year > 1 || dayIndex >= 360 ? "Year " + year + ", Month " + month + ", Day " + dayOfMonth : month > 1 ? "Month " + month + ", Day " + dayOfMonth : "Day " + dayOfMonth;
            var (season, next, toNext) = ProSeasons.Describe(hours);
            response.Season = season;
            response.NextSeason = next;
            response.HoursToNextSeason = Math.Round(toNext, 1);

            try
            {
                response.Weather = ProWeather.Describe(sessionId, services);
            }
            catch (Exception e)
            {
                ProLog.Error("briefing weather", e);
            }

            var pmc = profiles.GetPmcProfile(sessionId);
            var itemHelperType = typeof(ProfileHelper).Assembly.GetTypes().FirstOrDefault(t => t.Name == "ItemHelper" && t.IsClass);
            dynamic? itemHelper = itemHelperType == null ? null : services.GetService(itemHelperType);
            foreach (var area in pmc?.Hideout?.Areas ?? [])
            {
                var consumer = Consumers.FirstOrDefault(c => c.Type == (int)area.Type);
                if (consumer.Name == null || (area.Level ?? 0) < 1)
                {
                    continue;
                }

                var slots = (ProHideout.Prop(ProStations.Area(pmc!, (int)area.Type) ?? area, "Slots") as IEnumerable)?.Cast<object>().ToList() ?? [];
                double have = 0, max = 0;
                var count = 0;
                foreach (var slot in slots)
                {
                    foreach (var item in (ProHideout.Prop(slot, "Items") ?? ProHideout.Prop(slot, "Item")) is IEnumerable list ? list.Cast<object>() : [])
                    {
                        var upd = ProHideout.Prop(item, "Upd");
                        var resource = ProHideout.Prop(upd, "Resource");
                        var value = Convert.ToDouble(ProHideout.Prop(resource, "Value") ?? 0);
                        double full = 100;
                        try
                        {
                            var tpl = ProHideout.Prop(item, "Template")?.ToString() ?? ProHideout.Prop(item, "Tpl")?.ToString();
                            if (tpl != null && itemHelper != null)
                            {
                                var properties = itemHelper.GetItem(tpl).Value.Properties;
                                var resourceMax = properties.MaxResource ?? properties.Resource;
                                if (resourceMax != null && (double)resourceMax > 0)
                                {
                                    full = (double)resourceMax;
                                }
                            }
                        }
                        catch (Exception)
                        {
                            // the item stays at 100 as the full value
                        }

                        // a container that was never used has no value of its own: it is full
                        if (resource == null)
                        {
                            value = full;
                        }

                        have += value;
                        max += full;
                        count++;
                    }
                }

                if (count == 0 || max <= 0)
                {
                    response.Needs.Add(consumer.Name + ": no " + consumer.What);
                }
                else if (count == 1 && have < max)
                {
                    // the last container is opened (author 2026-11-25): that is when the need shows, with how much is left
                    response.Needs.Add(consumer.Name + ": last " + consumer.What + (consumer.What == "fuel" ? " tank" : "") + " at " + Math.Round(have / max * 100) + " %, " + Time(ProGenerator.LastsSeconds(pmc!, table, consumer.Type, have)) + " left");
                }
            }

            response.Ok = true;
            ProLog.Info("TEST briefing data: day " + response.Day + ", " + response.Season + ", " + response.Needs.Count + " station need(s) - ok.");
        }
        catch (Exception e)
        {
            ProLog.Error("briefing", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}