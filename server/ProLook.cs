using System.Collections;
using SPTarkov.Server.Core.Controllers;
using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Hideout;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class LookSetRequest : IRequestData
{
    public string OfferId { get; set; } = "";
}

public sealed class LookOption
{
    public string OfferId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Available { get; set; }
    public bool Selected { get; set; }
    public string Why { get; set; } = "";
}

public sealed class LookPart
{
    public string Type { get; set; } = "";
    public List<LookOption> Options { get; set; } = [];
}

public sealed class LookResponse
{
    public bool Ok { get; set; }
    public List<LookPart> Parts { get; set; } = [];
    public string? Error { get; set; }
}

/// <summary>The look of the hideout (walls, floor, ceiling, targets of the shooting range): the options of the game's customisation table with the conditions it names (blocked, hideout level, player level, finished quest), and applying one through the server's own HideoutCustomizationApply.</summary>
public static class ProLook
{
    private static readonly Dictionary<string, string> Keys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["wall"] = "Wall", ["floor"] = "Floor", ["ceiling"] = "Ceiling", ["shootingRangeMark"] = "ShootingRangeMark", ["light"] = "Light",
    };

    private static bool Compare(string? method, double have, double want) => method switch
    {
        ">" => have > want, "<" => have < want, "<=" => have <= want, "=" or "==" => Math.Abs(have - want) < 1e-9, _ => have >= want,
    };

    /// <summary>Null when the option can be used, otherwise what is missing.</summary>
    private static string? Missing(object pmc, object global)
    {
        if (ProHideout.Prop(global, "IsEnabled") is false)
        {
            return "not available";
        }

        if (ProHideout.Prop(global, "Conditions") is not IEnumerable conditions)
        {
            return null;
        }

        foreach (var condition in conditions)
        {
            var type = ProHideout.Prop(condition, "ConditionType")?.ToString();
            var method = ProHideout.Prop(condition, "CompareMethod")?.ToString();
            var value = Convert.ToDouble(ProHideout.Prop(condition, "Value") ?? 0d);
            switch (type)
            {
                case "Block":
                    return "not available";
                case "Level":
                    var level = Convert.ToDouble(ProHideout.Prop(ProHideout.Prop(pmc, "Info"), "Level") ?? 0);
                    if (!Compare(method, level, value))
                    {
                        return "needs level " + value;
                    }

                    break;
                case "HideoutArea":
                    var areaType = Convert.ToInt32(ProHideout.Prop(condition, "AreaType") ?? -1);
                    var built = 0d;
                    if (ProHideout.Prop(ProHideout.Prop(pmc, "Hideout"), "Areas") is IEnumerable areas)
                    {
                        foreach (var area in areas)
                        {
                            if (Convert.ToInt32(ProHideout.Prop(area, "Type") ?? -2) == areaType)
                            {
                                built = Convert.ToDouble(ProHideout.Prop(area, "Level") ?? 0);
                            }
                        }
                    }

                    if (!Compare(method, built, value))
                    {
                        return "needs station " + areaType + " level " + value;
                    }

                    break;
                case "Quest":
                    var target = ProHideout.Prop(condition, "Target")?.ToString();
                    var wanted = (ProHideout.Prop(condition, "Status") as IEnumerable)?.Cast<object>().Select(s => Convert.ToInt32(s)).ToList() ?? [4];
                    var done = false;
                    if (ProHideout.Prop(pmc, "Quests") is IEnumerable quests)
                    {
                        foreach (var quest in quests)
                        {
                            if (ProHideout.Prop(quest, "QId")?.ToString() == target && wanted.Contains(Convert.ToInt32(ProHideout.Prop(quest, "Status") ?? 0)))
                            {
                                done = true;
                            }
                        }
                    }

                    if (!done)
                    {
                        return "needs a quest";
                    }

                    break;
            }
        }

        return null;
    }

    public static LookResponse Info(MongoId sessionId, ProfileHelper profiles, HideoutTable table)
    {
        var response = new LookResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var globals = table.Customisation?.Globals;
            if (pmc?.Hideout == null || globals == null)
            {
                response.Error = "No profile";
                return response;
            }

            var current = ProHideout.Prop(pmc.Hideout, "Customization") as IDictionary;
            foreach (var group in globals.GroupBy(g => g.Type ?? "").Where(g => Keys.ContainsKey(g.Key)))
            {
                var key = Keys[group.Key];
                var part = new LookPart { Type = key };
                var chosen = current != null && current.Contains(key) ? current[key]?.ToString() : null;
                foreach (var global in group.OrderBy(g => g.Index ?? 0).ThenBy(g => g.SystemName))
                {
                    var why = Missing(pmc, global);
                    part.Options.Add(new LookOption
                    {
                        OfferId = global.Id ?? "",
                        Name = global.SystemName ?? "",
                        Available = why == null,
                        Why = why ?? "",
                        Selected = chosen != null && chosen == global.ItemId?.ToString()
                    });
                }

                response.Parts.Add(part);
            }

            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("look/info", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }

    public static LookResponse Set(MongoId sessionId, LookSetRequest request, ProfileHelper profiles, HideoutTable table, HideoutController controller)
    {
        var response = new LookResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            var global = table.Customisation?.Globals?.FirstOrDefault(g => g.Id == request.OfferId);
            if (pmc?.Hideout == null || global == null)
            {
                response.Error = "Unknown option";
                return response;
            }

            var why = Missing(pmc, global);
            if (why != null)
            {
                response.Error = why;
                return response;
            }

            controller.HideoutCustomizationApply(sessionId, pmc, new HideoutCustomizationApplyRequestData { OfferId = request.OfferId });
            ProLog.Info("Hideout look: " + global.SystemName + " applied.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            ProLog.Error("look/set", e);
            response.Error = e.GetType().Name + ": " + e.Message;
        }

        return response;
    }
}
