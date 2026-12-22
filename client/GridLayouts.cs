using System;
using System.Collections.Generic;
using EFT.InventoryLogic;
using EFT.UI.DragAndDrop;
using UnityEngine;
using UnityEngine.UI;

namespace Professional;

/// <summary>
/// The arrangement of the grids of a backpack or a rig as the game shows it (author 2026-12-12: "the arrangement of the slots does not fit"). The game has a layout of its own for each of them
/// (GridLayoutName / RigLayoutName of the template, e.g. "gunslinger1"), a UI prefab with the grid views placed in it. The top left corner of each grid is read from the prefab once and
/// taken in cells; the windows of PRO place the grids there. Null when there is no layout (then the grids stand side by side as before).
/// </summary>
internal static class GridLayouts
{
    private static readonly Dictionary<string, Vector2[]> Cache = new Dictionary<string, Vector2[]>(StringComparer.OrdinalIgnoreCase);

    /// <summary>The top left corner of each grid of the item in cells (x to the right, y downwards), in the order of its grids; null without a layout of the game.</summary>
    internal static Vector2[] For(CompoundItem item)
    {
        string name = null;
        try
        {
            name = item?.Template switch
            {
                BackpackTemplate backpack => backpack.GridLayoutName,
                VestTemplate vest => vest.RigLayoutName,
                _ => null,
            };
        }
        catch (Exception)
        {
            // no layout
        }

        if (string.IsNullOrEmpty(name) || item.Grids == null || item.Grids.Length == 0)
        {
            return null;
        }

        if (!Cache.TryGetValue(name, out var places))
        {
            places = Read(name, item);
            Cache[name] = places;
        }

        return places != null && places.Length == item.Grids.Length ? places : null;
    }

    private static Vector2[] Read(string name, CompoundItem item)
    {
        try
        {
            GameObject prefab = null;
            foreach (var path in new[] { "UI/Rig Layouts/" + name, "UI/Backpack Layouts/" + name })
            {
                try
                {
                    prefab = EFT.Utilities.ResourcesCache.Pop<GameObject>(path) ?? Resources.Load<GameObject>(path);
                }
                catch (Exception)
                {
                    prefab = null;
                }

                if (prefab != null)
                {
                    break;
                }
            }

            if (prefab == null)
            {
                Plugin.Log("TEST grid layout: no layout of the game named " + name + ", the grids stand side by side.");
                return null;
            }

            // the grid views stand in the prefab where the game shows them (author 2026-12-12, from the log of "bagarii": anchored top left, positions in pixels, 63 per cell and 7 between
            // the grids); their place to the root is the sum of the local positions up the tree. Nothing is made or laid out.
            var root = prefab.transform;
            var views = prefab.GetComponentsInChildren<GridView>(true);
            if (views == null || views.Length != item.Grids.Length)
            {
                Plugin.Log("TEST grid layout: " + name + " has " + (views?.Length ?? 0) + " grid view(s) for " + item.Grids.Length + " grid(s), the grids stand side by side.");
                return null;
            }

            const float unit = 63f;
            var tops = new Vector2[views.Length];
            for (var i = 0; i < views.Length; i++)
            {
                var sum = Vector2.zero;
                for (var node = views[i].transform; node != null && node != root; node = node.parent)
                {
                    sum += (Vector2)node.localPosition;
                }

                // the top left corner: the local position is the pivot
                var rect = (RectTransform)views[i].transform;
                var size = rect.rect.size == Vector2.zero ? rect.sizeDelta : rect.rect.size;
                tops[i] = new Vector2(sum.x - rect.pivot.x * size.x, sum.y + (1f - rect.pivot.y) * size.y);
            }

            var minX = float.MaxValue;
            var maxY = float.MinValue;
            foreach (var top in tops)
            {
                minX = Math.Min(minX, top.x);
                maxY = Math.Max(maxY, top.y);
            }

            var places = new Vector2[tops.Length];
            for (var i = 0; i < tops.Length; i++)
            {
                places[i] = new Vector2((float)Math.Round((tops[i].x - minX) / unit, 2), (float)Math.Round((maxY - tops[i].y) / unit, 2));
            }

            // grids on top of each other: the layout was not worked out, the old arrangement is safer
            for (var i = 0; i < places.Length; i++)
            {
                for (var j = i + 1; j < places.Length; j++)
                {
                    var a = new Rect(places[i], new Vector2(item.Grids[i].GridWidth, item.Grids[i].GridHeight));
                    var b = new Rect(places[j], new Vector2(item.Grids[j].GridWidth, item.Grids[j].GridHeight));
                    if (a.Overlaps(b))
                    {
                        Plugin.Log("TEST grid layout: " + name + " gave grids on top of each other (" + i + " and " + j + "), the grids stand side by side. The layout:" + System.Environment.NewLine + Dump(prefab.transform, 0));
                        return null;
                    }
                }
            }

            Plugin.Log("TEST grid layout: " + name + " read, " + places.Length + " grid(s) at " + string.Join(" ", Array.ConvertAll(places, p => "(" + p.x.ToString("0.##") + "," + p.y.ToString("0.##") + ")")) + " - ok.");
            return places;
        }
        catch (Exception e)
        {
            Plugin.Log("TEST grid layout: " + name + " could not be read: " + e.Message);
            return null;
        }
    }

    /// <summary>The tree of the layout prefab (names, active, components, anchors, positions, sizes) for the log, to find out how the game arranges the grids.</summary>
    private static string Dump(Transform node, int depth)
    {
        var text = new System.Text.StringBuilder();
        try
        {
            var rect = node as RectTransform;
            var parts = new List<string>();
            foreach (var component in node.GetComponents<Component>())
            {
                var type = component?.GetIl2CppType()?.Name;
                if (type != null && type != "RectTransform" && type != "Transform")
                {
                    parts.Add(type);
                }
            }

            text.Append(new string(' ', depth * 2)).Append(node.name).Append(node.gameObject.activeSelf ? "" : " (off)").Append(" [").Append(string.Join(",", parts)).Append("]");
            if (rect != null)
            {
                text.Append(" anchors ").Append(rect.anchorMin).Append("-").Append(rect.anchorMax).Append(" pivot ").Append(rect.pivot).Append(" pos ").Append(rect.anchoredPosition).Append(" size ").Append(rect.sizeDelta).Append(" local ").Append((Vector2)rect.localPosition);
            }

            text.Append(System.Environment.NewLine);
            if (depth < 6)
            {
                for (var i = 0; i < node.childCount; i++)
                {
                    text.Append(Dump(node.GetChild(i), depth + 1));
                }
            }
        }
        catch (Exception e)
        {
            text.Append(" (" + e.Message + ")" + System.Environment.NewLine);
        }

        return text.ToString();
    }
}
