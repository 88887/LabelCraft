using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    /// <summary>
    /// REQ-DES-15 (T2.28): Format Painter (same-type style copy without overwriting content/ID/position/data sources),
    /// Z-Order arrangement helpers (BringToFront/SendToBack/BringForward/SendBackward),
    /// and design-time CanvasGuide management.
    /// </summary>
    public static class CanvasFormatPainterAndOrderService
    {
        public sealed class CapturedStyle
        {
            public Type ElementType { get; init; } = typeof(LabelElement);
            public LabelElement SourceSnapshot { get; init; } = null!;
        }

        public static CapturedStyle? CaptureStyle(LabelElement? source)
        {
            if (source == null) return null;
            // Deep clone via UndoRedoManager.CloneTemplate wrapper so source mutations don't affect clipboard
            var wrapper = new LabelTemplate { Elements = new List<LabelElement> { source } };
            var cloned = UndoRedoManager.CloneTemplate(wrapper).Elements.FirstOrDefault();
            if (cloned == null) return null;
            return new CapturedStyle
            {
                ElementType = source.GetType(),
                SourceSnapshot = cloned
            };
        }

        /// <summary>
        /// Applies style-only properties to a same-type target element.
        /// Never modifies Id, Name, XMm, YMm, WidthMm, HeightMm, LayerId, ZIndex, Rotation, AnchorPoint, or Segments/Content.
        /// Returns false for cross-type or null inputs.
        /// </summary>
        public static bool TryApplyStyle(CapturedStyle? captured, LabelElement? target)
        {
            if (captured?.SourceSnapshot == null || target == null) return false;
            if (captured.ElementType != target.GetType()) return false;

            switch (captured.SourceSnapshot)
            {
                case TextElement srcText when target is TextElement dstText:
                    dstText.FontFamily = srcText.FontFamily;
                    dstText.FontSizePt = srcText.FontSizePt;
                    dstText.IsBold = srcText.IsBold;
                    dstText.IsItalic = srcText.IsItalic;
                    dstText.IsUnderline = srcText.IsUnderline;
                    dstText.IsStrikethrough = srcText.IsStrikethrough;
                    dstText.FontScaleXPercent = srcText.FontScaleXPercent;
                    dstText.LetterSpacingMm = srcText.LetterSpacingMm;
                    dstText.InvertColors = srcText.InvertColors;
                    dstText.Alignment = srcText.Alignment;
                    dstText.VerticalAlignment = srcText.VerticalAlignment;
                    dstText.LineSpacing = srcText.LineSpacing;
                    dstText.WordWrap = srcText.WordWrap;
                    dstText.AutoFitMode = srcText.AutoFitMode;
                    dstText.AutoFitMinFontSizePt = srcText.AutoFitMinFontSizePt;
                    dstText.AutoFitMinScaleXPercent = srcText.AutoFitMinScaleXPercent;
                    dstText.BorderEnabled = srcText.BorderEnabled;
                    dstText.BorderWidthMm = srcText.BorderWidthMm;
                    dstText.BorderDashStyle = srcText.BorderDashStyle;
                    dstText.BorderCornerRadiusMm = srcText.BorderCornerRadiusMm;
                    dstText.BorderPaddingMm = srcText.BorderPaddingMm;
                    return true;

                case BarcodeElement srcBc when target is BarcodeElement dstBc:
                    dstBc.ShowHumanReadableText = srcBc.ShowHumanReadableText;
                    dstBc.HriPosition = srcBc.HriPosition;
                    dstBc.HriAlignment = srcBc.HriAlignment;
                    dstBc.HriFontFamily = srcBc.HriFontFamily;
                    dstBc.HriFontSizePt = srcBc.HriFontSizePt;
                    dstBc.HriIsBold = srcBc.HriIsBold;
                    dstBc.HriIsItalic = srcBc.HriIsItalic;
                    dstBc.HriOffsetXMm = srcBc.HriOffsetXMm;
                    dstBc.HriOffsetYMm = srcBc.HriOffsetYMm;
                    dstBc.InvertColors = srcBc.InvertColors;
                    dstBc.BarWidthReductionDots = srcBc.BarWidthReductionDots;
                    dstBc.BorderEnabled = srcBc.BorderEnabled;
                    dstBc.BorderWidthMm = srcBc.BorderWidthMm;
                    dstBc.BorderDashStyle = srcBc.BorderDashStyle;
                    dstBc.BorderCornerRadiusMm = srcBc.BorderCornerRadiusMm;
                    dstBc.BorderPaddingMm = srcBc.BorderPaddingMm;
                    dstBc.PrintMethod = srcBc.PrintMethod;
                    return true;

                case RectElement srcRect when target is RectElement dstRect:
                    dstRect.StrokeThicknessMm = srcRect.StrokeThicknessMm;
                    dstRect.CornerRadiusMm = srcRect.CornerRadiusMm;
                    dstRect.DashStyle = srcRect.DashStyle;
                    dstRect.IsFilled = srcRect.IsFilled;
                    dstRect.InnerRatio = srcRect.InnerRatio;
                    dstRect.AdjustRatio1 = srcRect.AdjustRatio1;
                    dstRect.AdjustRatio2 = srcRect.AdjustRatio2;
                    dstRect.Sides = srcRect.Sides;
                    dstRect.IsDoubleArrow = srcRect.IsDoubleArrow;
                    return true;

                case LineElement srcLine when target is LineElement dstLine:
                    dstLine.StrokeThicknessMm = srcLine.StrokeThicknessMm;
                    return true;

                case ImageElement srcImg when target is ImageElement dstImg:
                    dstImg.KeepAspectRatio = srcImg.KeepAspectRatio;
                    return true;

                default:
                    return false;
            }
        }

        public static bool BringToFront(LabelTemplate template, IReadOnlyList<string> elementIds)
            => ReorderZIndex(template, elementIds, toFront: true, singleStep: false);

        public static bool SendToBack(LabelTemplate template, IReadOnlyList<string> elementIds)
            => ReorderZIndex(template, elementIds, toFront: false, singleStep: false);

        public static bool BringForward(LabelTemplate template, IReadOnlyList<string> elementIds)
            => ReorderZIndex(template, elementIds, toFront: true, singleStep: true);

        public static bool SendBackward(LabelTemplate template, IReadOnlyList<string> elementIds)
            => ReorderZIndex(template, elementIds, toFront: false, singleStep: true);

        private static bool ReorderZIndex(LabelTemplate template, IReadOnlyList<string> elementIds, bool toFront, bool singleStep)
        {
            if (template?.Elements == null || template.Elements.Count < 2 || elementIds == null || elementIds.Count == 0)
                return false;

            var targetSet = new HashSet<string>(elementIds.Where(id => !string.IsNullOrWhiteSpace(id)), StringComparer.Ordinal);
            if (targetSet.Count == 0) return false;

            // Normalize current ZIndex order by existing ZIndex then list index
            var ordered = template.Elements
                .Select((el, idx) => (Element: el, Index: idx))
                .Where(x => x.Element != null)
                .OrderBy(x => x.Element.ZIndex)
                .ThenBy(x => x.Index)
                .Select(x => x.Element)
                .ToList();

            var beforeOrder = ordered.Select(e => e.Id).ToList();

            if (!singleStep)
            {
                var selected = ordered.Where(e => targetSet.Contains(e.Id)).ToList();
                var others = ordered.Where(e => !targetSet.Contains(e.Id)).ToList();
                ordered = toFront ? others.Concat(selected).ToList() : selected.Concat(others).ToList();
            }
            else if (toFront)
            {
                for (var i = ordered.Count - 2; i >= 0; i--)
                {
                    if (targetSet.Contains(ordered[i].Id) && !targetSet.Contains(ordered[i + 1].Id))
                    {
                        var tmp = ordered[i];
                        ordered[i] = ordered[i + 1];
                        ordered[i + 1] = tmp;
                    }
                }
            }
            else
            {
                for (var i = 1; i < ordered.Count; i++)
                {
                    if (targetSet.Contains(ordered[i].Id) && !targetSet.Contains(ordered[i - 1].Id))
                    {
                        var tmp = ordered[i];
                        ordered[i] = ordered[i - 1];
                        ordered[i - 1] = tmp;
                    }
                }
            }

            var changed = false;
            for (var i = 0; i < ordered.Count; i++)
            {
                if (!string.Equals(beforeOrder[i], ordered[i].Id, StringComparison.Ordinal))
                {
                    changed = true;
                }
                ordered[i].ZIndex = i;
            }

            return changed;
        }

        public static CanvasGuide AddGuide(LabelTemplate template, GuideOrientation orientation, double positionMm, bool isLocked = false)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (!CanvasGeometryHelper.IsFinite(positionMm)) throw new ArgumentOutOfRangeException(nameof(positionMm));

            template.Guides ??= new List<CanvasGuide>();
            var guide = new CanvasGuide
            {
                Id = Guid.NewGuid().ToString("N"),
                Orientation = orientation,
                PositionMm = Math.Round(positionMm, 3),
                IsLocked = isLocked
            };
            template.Guides.Add(guide);
            return guide;
        }

        public static bool MoveGuide(LabelTemplate template, string guideId, double newPositionMm)
        {
            if (template?.Guides == null || !CanvasGeometryHelper.IsFinite(newPositionMm)) return false;
            var guide = template.Guides.FirstOrDefault(g => g != null && string.Equals(g.Id, guideId, StringComparison.Ordinal));
            if (guide == null || guide.IsLocked) return false;
            guide.PositionMm = Math.Round(newPositionMm, 3);
            return true;
        }

        public static bool ToggleGuideLock(LabelTemplate template, string guideId)
        {
            if (template?.Guides == null) return false;
            var guide = template.Guides.FirstOrDefault(g => g != null && string.Equals(g.Id, guideId, StringComparison.Ordinal));
            if (guide == null) return false;
            guide.IsLocked = !guide.IsLocked;
            return true;
        }

        public static bool RemoveGuide(LabelTemplate template, string guideId)
        {
            if (template?.Guides == null) return false;
            var removed = template.Guides.RemoveAll(g => g != null && string.Equals(g.Id, guideId, StringComparison.Ordinal)) > 0;
            if (template.Guides.Count == 0) template.Guides = null;
            return removed;
        }

        public static bool ClearGuides(LabelTemplate template, bool includeLocked = true)
        {
            if (template?.Guides == null || template.Guides.Count == 0) return false;
            var removed = includeLocked
                ? template.Guides.RemoveAll(_ => true)
                : template.Guides.RemoveAll(g => g == null || !g.IsLocked);
            if (template.Guides.Count == 0) template.Guides = null;
            return removed > 0;
        }
    }
}
