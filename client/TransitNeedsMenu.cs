using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using EFT;
using EFT.InventoryLogic;
using UnityEngine;

namespace Professional;

/// <summary>
/// What a way needs (author 2026-11-26: the transit editor offers to set requirements so that the way can be used): a window for the two directions of the pair that is picked in the debug mode of the
/// world map; each direction that has a transit shows what it needs, with ADD ITEM (a list of the items the admin carries) and CLEAR.
/// </summary>
internal static class TransitNeedsMenu
{
    internal static void Open(string mapA, string mapB, Action changed)
    {
        MessagesPanel.Open("WHAT THE WAY NEEDS", "TRANSIT", "SELECT", Groups(mapA, mapB, changed), null, false);
    }

    private static List<MessagesPanel.Group> Groups(string mapA, string mapB, Action changed)
    {
        var groups = new List<MessagesPanel.Group>();
        foreach (var (from, to) in new[] { (mapA, mapB), (mapB, mapA) })
        {
            var transit = (TransitEdit.Cache ?? new List<TransitEdit.Transit>()).FirstOrDefault(t => string.Equals(t.Map, from, StringComparison.OrdinalIgnoreCase) && string.Equals(t.Dest, to, StringComparison.OrdinalIgnoreCase));
            var group = new MessagesPanel.Group { Key = from + ">" + to, Name = FastTravel.MapName(from) + " > " + FastTravel.MapName(to) };
            if (transit == null)
            {
                group.Rows.Add(new MessagesPanel.Row { Label = "There is no transit in this direction yet." });
                groups.Add(group);
                continue;
            }

            group.Rows.Add(new MessagesPanel.Row { Label = transit.Needs.Count == 0 ? "The way needs nothing." : "The way needs: " + string.Join(", ", transit.Needs.Select(FastTravel.ItemName)), Good = transit.Needs.Count > 0 });
            var id = transit.Id;
            var current = transit.Needs.ToList();
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = "Add an item (one you carry now)",
                Verb = "ADD",
                NoBulk = true,
                Act = () =>
                {
                    MessagesPanel.Close();
                    Picker(id, current, changed);
                    return Task.FromResult(false);
                },
            });
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = "Take every need away",
                Verb = "CLEAR",
                NoBulk = true,
                Act = () =>
                {
                    MessagesPanel.Close();
                    TransitEdit.SetNeeds(id, new List<string>(), changed);
                    return Task.FromResult(false);
                },
            });
            groups.Add(group);
        }

        return groups;
    }

    /// <summary>The items the admin carries (one row for each kind): the one chosen is added to what the way needs.</summary>
    private static void Picker(string id, List<string> current, Action changed)
    {
        var player = GamePlayerOwner.MyPlayer;
        var group = new MessagesPanel.Group { Key = "items", Name = "Items you carry" };
        foreach (var item in LocalTrade.CarriedItems(player).GroupBy(i => i.TemplateId.ToString()).Select(g => g.First()).OrderBy(i => FastTravel.ItemName(i.TemplateId.ToString())))
        {
            var tpl = item.TemplateId.ToString();
            if (current.Contains(tpl))
            {
                continue;
            }

            group.Rows.Add(new MessagesPanel.Row
            {
                Item = item,
                Label = FastTravel.ItemName(tpl),
                Verb = "NEEDS",
                NoBulk = true,
                Act = () =>
                {
                    MessagesPanel.Close();
                    var all = current.ToList();
                    all.Add(tpl);
                    TransitEdit.SetNeeds(id, all, changed);
                    return Task.FromResult(false);
                },
            });
        }

        if (group.Rows.Count == 0)
        {
            group.Rows.Add(new MessagesPanel.Row { Label = "You carry nothing that could be added." });
        }

        MessagesPanel.Open("ITEM THE WAY NEEDS", "TRANSIT", "NEEDS", new List<MessagesPanel.Group> { group }, null, false);
    }
}