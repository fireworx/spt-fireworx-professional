using SPTarkov.Server.Core.Helpers.Profile;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Utils;

namespace Professional.Server;

public sealed class QuestHandedRequest : IRequestData
{
    public string QuestId { get; set; } = "";
    public string ConditionId { get; set; } = "";
    public int Count { get; set; }
    public int Needed { get; set; }
}

/// <summary>
/// A hand-in at a trader during a raid (author 2026-12-12: "First in Line: it did not see that the hand-in was done"): the game counts it only in its copy of the profile, the server learns it at the
/// raid end. The client reports it at once: the counter of the objective goes up, and when it is full the objective is done, so the quest list, NEEDS and the trader tab see it.
/// </summary>
public sealed class QuestHandedResponse : ProResponse
{
}

public static class ProQuestHanded
{
    public static QuestHandedResponse Run(MongoId sessionId, QuestHandedRequest request, ProfileHelper profiles)
    {
        var response = new QuestHandedResponse();
        try
        {
            var pmc = profiles.GetPmcProfile(sessionId);
            if (pmc == null || string.IsNullOrEmpty(request.QuestId) || string.IsNullOrEmpty(request.ConditionId) || request.Count <= 0)
            {
                response.Error = "no quest or condition";
                return response;
            }

            var conditionId = new MongoId(request.ConditionId);
            pmc.TaskConditionCounters ??= new Dictionary<MongoId, TaskConditionCounter>();
            if (!pmc.TaskConditionCounters.TryGetValue(conditionId, out var counter) || counter == null)
            {
                counter = new TaskConditionCounter { Id = conditionId, Type = "HandoverItem", Value = 0, SourceId = new MongoId(request.QuestId) };
                pmc.TaskConditionCounters[conditionId] = counter;
            }

            counter.Value = (counter.Value ?? 0) + request.Count;
            var full = request.Needed > 0 && counter.Value >= request.Needed;
            if (full)
            {
                var quest = pmc.Quests?.FirstOrDefault(q => q.QId.ToString() == request.QuestId);
                if (quest != null)
                {
                    quest.CompletedConditions ??= [];
                    if (!quest.CompletedConditions.Contains(request.ConditionId))
                    {
                        quest.CompletedConditions.Add(request.ConditionId);
                    }
                }
            }

            ProLog.Info("TEST quest handed: " + request.Count + " for " + request.QuestId + " / " + request.ConditionId + " counted on the server (" + counter.Value + " of " + request.Needed + (full ? ", objective done" : "") + ") - ok.");
            response.Ok = true;
        }
        catch (Exception e)
        {
            response.Failed("quest handed", e);
        }

        return response;
    }
}
