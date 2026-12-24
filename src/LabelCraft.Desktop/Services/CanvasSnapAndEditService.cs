using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    /// <summary>
    /// Configurable engineering options for designer canvas grid overlay and drag snapping.
    /// GridStepMm and SnapToleranceMm are engineering defaults (not confirmed business thresholds).
    /// </summary>
    public sealed class CanvasSnapOptions
    {
        public bool ShowGrid { get; set; }
        public bool SnapToGrid { get; set; }
        public bool SnapToElements { get; set; }
        public bool SnapToGuides { get; set; } = true;
        public double GridStepMm { get; set; } = 1.0;
        public double SnapToleranceMm { get; set; } = 0.5;
    }

    public readonly record struct SnapComputationResult(
        double XMm,
        double YMm,
        double? GuideVerticalXMm,
        double? GuideHorizontalYMm,
        bool SnappedX,
        bool SnappedY);

    public static class CanvasSnapAndEditService
    {
        private static readonly JsonSerializerOptions CloneJsonOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public static SnapComputationResult ComputeSnappedPosition(
            LabelTemplate? template,
            int movingIndex,
            double candidateXMm,
            double candidateYMm,
            CanvasSnapOptions? options)
        {
            if (template?.Elements == null || options == null ||
                movingIndex < 0 || movingIndex >= template.Elements.Count ||
                template.Elements[movingIndex] == null ||
                (!options.SnapToElements && !options.SnapToGrid && !(options.SnapToGuides && template.Guides?.Count > 0)))
            {
                return new SnapComputationResult(candidateXMm, candidateYMm, null, null, false, false);
            }

            var moving = template.Elements[movingIndex];
            return ComputeSnappedPositionCore(
                template,
                movingIndex,
                Math.Max(0, moving.WidthMm),
                Math.Max(0, moving.HeightMm),
                candidateXMm,
                candidateYMm,
                options);
        }

        public static SnapComputationResult ComputeSnappedPositionForNewElement(
            LabelTemplate? template,
            double candidateXMm,
            double candidateYMm,
            double elementWidthMm,
            double elementHeightMm,
            CanvasSnapOptions? options)
        {
            if (template?.Elements == null || options == null ||
                (!options.SnapToElements && !options.SnapToGrid && !(options.SnapToGuides && template.Guides?.Count > 0)))
            {
                return new SnapComputationResult(candidateXMm, candidateYMm, null, null, false, false);
            }

            return ComputeSnappedPositionCore(
                template,
                excludeIndex: -1,
                Math.Max(0, elementWidthMm),
                Math.Max(0, elementHeightMm),
                candidateXMm,
                candidateYMm,
                options);
        }

        private static SnapComputationResult ComputeSnappedPositionCore(
            LabelTemplate template,
            int excludeIndex,
            double movW,
            double movH,
            double candidateXMm,
            double candidateYMm,
            CanvasSnapOptions options)
        {
            var tol = (double.IsFinite(options.SnapToleranceMm) && options.SnapToleranceMm > 0)
                ? options.SnapToleranceMm
                : 0.5;

            var finalX = candidateXMm;
            var finalY = candidateYMm;
            double? guideX = null;
            double? guideY = null;
            var snappedX = false;
            var snappedY = false;

            // 1a. Snap to design-time canvas guides (REQ-DES-15)
            if (options.SnapToGuides && template.Guides != null && template.Guides.Count > 0)
            {
                var bestGuideDx = double.PositiveInfinity;
                var bestGuideDy = double.PositiveInfinity;
                var movXAnchorsG = new[] { (Offset: 0.0, Pos: candidateXMm), (Offset: movW / 2.0, Pos: candidateXMm + movW / 2.0), (Offset: movW, Pos: candidateXMm + movW) };
                var movYAnchorsG = new[] { (Offset: 0.0, Pos: candidateYMm), (Offset: movH / 2.0, Pos: candidateYMm + movH / 2.0), (Offset: movH, Pos: candidateYMm + movH) };

                foreach (var guide in template.Guides)
                {
                    if (guide == null || !double.IsFinite(guide.PositionMm)) continue;
                    if (guide.Orientation == GuideOrientation.Vertical)
                    {
                        foreach (var m in movXAnchorsG)
                        {
                            var dist = Math.Abs(m.Pos - guide.PositionMm);
                            if (dist <= tol && dist < bestGuideDx)
                            {
                                bestGuideDx = dist;
                                finalX = guide.PositionMm - m.Offset;
                                guideX = guide.PositionMm;
                                snappedX = true;
                            }
                        }
                    }
                    else
                    {
                        foreach (var m in movYAnchorsG)
                        {
                            var dist = Math.Abs(m.Pos - guide.PositionMm);
                            if (dist <= tol && dist < bestGuideDy)
                            {
                                bestGuideDy = dist;
                                finalY = guide.PositionMm - m.Offset;
                                guideY = guide.PositionMm;
                                snappedY = true;
                            }
                        }
                    }
                }
            }

            // 1. Snap to other elements' edges and centers (emits alignment guide lines)
            if (options.SnapToElements)
            {
                var bestDx = double.PositiveInfinity;
                var bestDy = double.PositiveInfinity;

                var movXAnchors = new[] { (Offset: 0.0, Pos: candidateXMm), (Offset: movW / 2.0, Pos: candidateXMm + movW / 2.0), (Offset: movW, Pos: candidateXMm + movW) };
                var movYAnchors = new[] { (Offset: 0.0, Pos: candidateYMm), (Offset: movH / 2.0, Pos: candidateYMm + movH / 2.0), (Offset: movH, Pos: candidateYMm + movH) };

                for (var i = 0; i < template.Elements.Count; i++)
                {
                    if (i == excludeIndex) continue;
                    var other = template.Elements[i];
                    if (other == null) continue;

                    var othW = Math.Max(0, other.WidthMm);
                    var othH = Math.Max(0, other.HeightMm);
                    var othXTargets = new[] { other.XMm, other.XMm + (othW / 2.0), other.XMm + othW };
                    var othYTargets = new[] { other.YMm, other.YMm + (othH / 2.0), other.YMm + othH };

                    foreach (var m in movXAnchors)
                    {
                        foreach (var target in othXTargets)
                        {
                            var dist = Math.Abs(m.Pos - target);
                            if (dist <= tol && dist < bestDx)
                            {
                                bestDx = dist;
                                finalX = target - m.Offset;
                                guideX = target;
                                snappedX = true;
                            }
                        }
                    }

                    foreach (var m in movYAnchors)
                    {
                        foreach (var target in othYTargets)
                        {
                            var dist = Math.Abs(m.Pos - target);
                            if (dist <= tol && dist < bestDy)
                            {
                                bestDy = dist;
                                finalY = target - m.Offset;
                                guideY = target;
                                snappedY = true;
                            }
                        }
                    }
                }
            }

            // 2. Fallback to grid snap on any unsnapped axis
            if (options.SnapToGrid && double.IsFinite(options.GridStepMm) && options.GridStepMm > 0)
            {
                var step = options.GridStepMm;
                if (!snappedX)
                {
                    var gridX = Math.Round(candidateXMm / step, MidpointRounding.AwayFromZero) * step;
                    if (Math.Abs(candidateXMm - gridX) <= tol)
                    {
                        finalX = gridX;
                        snappedX = true;
                    }
                }

                if (!snappedY)
                {
                    var gridY = Math.Round(candidateYMm / step, MidpointRounding.AwayFromZero) * step;
                    if (Math.Abs(candidateYMm - gridY) <= tol)
                    {
                        finalY = gridY;
                        snappedY = true;
                    }
                }
            }

            return new SnapComputationResult(
                Math.Round(finalX, 4, MidpointRounding.AwayFromZero),
                Math.Round(finalY, 4, MidpointRounding.AwayFromZero),
                guideX,
                guideY,
                snappedX,
                snappedY);
        }

        public static List<string> CopySelectedElementsToClipboard(
            LabelTemplate? template,
            IEnumerable<int>? selectedIndices)
        {
            var clipboard = new List<string>();
            if (template?.Elements == null || selectedIndices == null)
            {
                return clipboard;
            }

            var indices = selectedIndices
                .Where(i => i >= 0 && i < template.Elements.Count && template.Elements[i] != null)
                .Distinct()
                .OrderBy(i => i)
                .ToList();

            foreach (var idx in indices)
            {
                clipboard.Add(JsonSerializer.Serialize<LabelElement>(template.Elements[idx], CloneJsonOptions));
            }

            return clipboard;
        }

        public static List<int> PasteElementsFromClipboard(
            LabelTemplate? template,
            IReadOnlyList<string>? clipboardJson,
            double offsetMm = 2.0,
            Action? onBeforeMutate = null)
        {
            var addedIndices = new List<int>();
            if (template?.Elements == null || clipboardJson == null || clipboardJson.Count == 0)
            {
                return addedIndices;
            }

            var clones = new List<LabelElement>(clipboardJson.Count);
            foreach (var json in clipboardJson)
            {
                if (string.IsNullOrWhiteSpace(json)) continue;
                var clone = JsonSerializer.Deserialize<LabelElement>(json, CloneJsonOptions);
                if (clone == null) continue;
                clone.Id = "el_" + Guid.NewGuid().ToString("N").Substring(0, 8);
                clone.Name = null; // Assigned next unique sequential name (e.g. 文本 2) on insert
                clone.XMm = Math.Round(clone.XMm + offsetMm, 4, MidpointRounding.AwayFromZero);
                clone.YMm = Math.Round(clone.YMm + offsetMm, 4, MidpointRounding.AwayFromZero);
                clones.Add(clone);
            }

            if (clones.Count == 0)
            {
                return addedIndices;
            }

            onBeforeMutate?.Invoke();
            foreach (var clone in clones)
            {
                template.Elements.Add(clone);
                addedIndices.Add(template.Elements.Count - 1);
            }

            return addedIndices;
        }

        public static List<int> DuplicateSelectedElements(
            LabelTemplate? template,
            IEnumerable<int>? selectedIndices,
            double offsetMm = 2.0,
            Action? onBeforeMutate = null)
        {
            var clipboard = CopySelectedElementsToClipboard(template, selectedIndices);
            return PasteElementsFromClipboard(template, clipboard, offsetMm, onBeforeMutate);
        }

        public static bool DeleteSelectedElements(
            LabelTemplate? template,
            IEnumerable<int>? selectedIndices,
            Action? onBeforeMutate = null)
        {
            if (template?.Elements == null || selectedIndices == null)
            {
                return false;
            }

            var indices = selectedIndices
                .Where(i => i >= 0 && i < template.Elements.Count)
                .Distinct()
                .OrderByDescending(i => i)
                .ToList();

            if (indices.Count == 0)
            {
                return false;
            }

            onBeforeMutate?.Invoke();
            foreach (var idx in indices)
            {
                template.Elements.RemoveAt(idx);
            }

            return true;
        }
    }
}
