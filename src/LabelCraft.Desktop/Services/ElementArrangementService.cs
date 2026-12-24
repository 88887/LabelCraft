using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    public enum ElementArrangementAction
    {
        AlignLeft = 0,
        AlignCenterHorizontal = 1,
        AlignRight = 2,
        AlignTop = 3,
        AlignCenterVertical = 4,
        AlignBottom = 5,
        DistributeHorizontal = 6,
        DistributeVertical = 7
    }

    public static class ElementArrangementService
    {
        private const double Epsilon = 1e-6;

        public static int GetMinimumRequiredCount(ElementArrangementAction action)
            => action is ElementArrangementAction.DistributeHorizontal or ElementArrangementAction.DistributeVertical
                ? 3
                : 2;

        public static bool CanApply(int selectedCount, ElementArrangementAction action)
            => selectedCount >= GetMinimumRequiredCount(action);

        public static bool Apply(
            LabelTemplate? template,
            IEnumerable<int>? selectedIndices,
            ElementArrangementAction action,
            Action? onBeforeMutate = null)
        {
            if (template?.Elements == null || selectedIndices == null)
            {
                return false;
            }

            var indices = selectedIndices
                .Where(i => i >= 0 && i < template.Elements.Count && template.Elements[i] != null)
                .Distinct()
                .OrderBy(i => i)
                .ToList();

            if (!CanApply(indices.Count, action))
            {
                return false;
            }

            var targets = indices.Select(i => template.Elements[i]).ToList();
            var newPositions = ComputeTargetPositions(targets, action);
            if (newPositions == null)
            {
                return false;
            }

            var anyChanged = false;
            for (var k = 0; k < targets.Count; k++)
            {
                var (nx, ny) = newPositions[k];
                if (!double.IsFinite(nx) || !double.IsFinite(ny))
                {
                    return false;
                }

                if (Math.Abs(targets[k].XMm - nx) > Epsilon || Math.Abs(targets[k].YMm - ny) > Epsilon)
                {
                    anyChanged = true;
                }
            }

            if (!anyChanged)
            {
                return false;
            }

            onBeforeMutate?.Invoke();

            for (var k = 0; k < targets.Count; k++)
            {
                var (nx, ny) = newPositions[k];
                targets[k].XMm = Math.Round(nx, 4, MidpointRounding.AwayFromZero);
                targets[k].YMm = Math.Round(ny, 4, MidpointRounding.AwayFromZero);
            }

            return true;
        }

        private static (double X, double Y)[]? ComputeTargetPositions(
            List<LabelElement> elements,
            ElementArrangementAction action)
        {
            var result = elements.Select(e => (e.XMm, e.YMm)).ToArray();

            switch (action)
            {
                case ElementArrangementAction.AlignLeft:
                {
                    var minX = elements.Min(e => e.XMm);
                    for (var i = 0; i < elements.Count; i++) result[i] = (minX, elements[i].YMm);
                    return result;
                }
                case ElementArrangementAction.AlignRight:
                {
                    var maxRight = elements.Max(e => e.XMm + e.WidthMm);
                    for (var i = 0; i < elements.Count; i++) result[i] = (maxRight - elements[i].WidthMm, elements[i].YMm);
                    return result;
                }
                case ElementArrangementAction.AlignCenterHorizontal:
                {
                    var minX = elements.Min(e => e.XMm);
                    var maxRight = elements.Max(e => e.XMm + e.WidthMm);
                    var centerX = (minX + maxRight) / 2.0;
                    for (var i = 0; i < elements.Count; i++) result[i] = (centerX - (elements[i].WidthMm / 2.0), elements[i].YMm);
                    return result;
                }
                case ElementArrangementAction.AlignTop:
                {
                    var minY = elements.Min(e => e.YMm);
                    for (var i = 0; i < elements.Count; i++) result[i] = (elements[i].XMm, minY);
                    return result;
                }
                case ElementArrangementAction.AlignBottom:
                {
                    var maxBottom = elements.Max(e => e.YMm + e.HeightMm);
                    for (var i = 0; i < elements.Count; i++) result[i] = (elements[i].XMm, maxBottom - elements[i].HeightMm);
                    return result;
                }
                case ElementArrangementAction.AlignCenterVertical:
                {
                    var minY = elements.Min(e => e.YMm);
                    var maxBottom = elements.Max(e => e.YMm + e.HeightMm);
                    var centerY = (minY + maxBottom) / 2.0;
                    for (var i = 0; i < elements.Count; i++) result[i] = (elements[i].XMm, centerY - (elements[i].HeightMm / 2.0));
                    return result;
                }
                case ElementArrangementAction.DistributeHorizontal:
                {
                    var order = Enumerable.Range(0, elements.Count)
                        .OrderBy(i => elements[i].XMm)
                        .ThenBy(i => elements[i].XMm + elements[i].WidthMm)
                        .ThenBy(i => i)
                        .ToList();
                    var first = elements[order[0]];
                    var last = elements[order[^1]];
                    var availableSpace = last.XMm - (first.XMm + first.WidthMm);
                    double middleWidths = 0;
                    for (var k = 1; k < order.Count - 1; k++)
                    {
                        middleWidths += elements[order[k]].WidthMm;
                    }

                    var gap = (availableSpace - middleWidths) / (order.Count - 1);
                    var cursor = first.XMm + first.WidthMm + gap;
                    for (var k = 1; k < order.Count - 1; k++)
                    {
                        var idx = order[k];
                        result[idx] = (cursor, elements[idx].YMm);
                        cursor += elements[idx].WidthMm + gap;
                    }
                    return result;
                }
                case ElementArrangementAction.DistributeVertical:
                {
                    var order = Enumerable.Range(0, elements.Count)
                        .OrderBy(i => elements[i].YMm)
                        .ThenBy(i => elements[i].YMm + elements[i].HeightMm)
                        .ThenBy(i => i)
                        .ToList();
                    var first = elements[order[0]];
                    var last = elements[order[^1]];
                    var availableSpace = last.YMm - (first.YMm + first.HeightMm);
                    double middleHeights = 0;
                    for (var k = 1; k < order.Count - 1; k++)
                    {
                        middleHeights += elements[order[k]].HeightMm;
                    }

                    var gap = (availableSpace - middleHeights) / (order.Count - 1);
                    var cursor = first.YMm + first.HeightMm + gap;
                    for (var k = 1; k < order.Count - 1; k++)
                    {
                        var idx = order[k];
                        result[idx] = (elements[idx].XMm, cursor);
                        cursor += elements[idx].HeightMm + gap;
                    }
                    return result;
                }
                default:
                    return null;
            }
        }
    }
}
