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
    internal static void Open(string mapA, string mapB, Action changed, UnityEngine.Vector3 pointA, UnityEngine.Vector3 pointB)
    {
        MessagesPanel.Open("WHAT THE WAY NEEDS", "TRANSIT", "SELECT", Groups(mapA, mapB, changed, pointA, pointB), null, false);
    }

    private static List<MessagesPanel.Group> Groups(string mapA, string mapB, Action changed, UnityEngine.Vector3 pointA, UnityEngine.Vector3 pointB)
    {
        var groups = new List<MessagesPanel.Group>();
        foreach (var (from, to, point) in new[] { (mapA, mapB, pointA), (mapB, mapA, pointB) })
        {
            var transit = TransitEdit.WayAt(from, to, point); // the way of the picked point, not just any between the two maps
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

        // keys in the key ring and maps in the map case are not "carried", but are meant too (author 2026-12-05)
        var carried = new HashSet<string>(LocalTrade.CarriedItems(player).Select(i => i.TemplateId.ToString()));
        foreach (var (tpl, from) in Keyring.Snapshot().Select(k => (k.Tpl, "key ring")).Concat(MapCase.Snapshot().Select(m => (m, "map case")))
                     .Where(x => !carried.Contains(x.Item1) && !current.Contains(x.Item1)).GroupBy(x => x.Item1).Select(g => g.First()).OrderBy(x => x.Item2).ThenBy(x => FastTravel.ItemName(x.Item1)))
        {
            var chosen = tpl;
            group.Rows.Add(new MessagesPanel.Row
            {
                Label = FastTravel.ItemName(chosen) + "   (" + from + ")",
                Verb = "NEEDS",
                NoBulk = true,
                Act = () =>
                {
                    MessagesPanel.Close();
                    var all = current.ToList();
                    all.Add(chosen);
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