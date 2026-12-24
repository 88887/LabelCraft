using System;
using System.Collections.Generic;
using System.Globalization;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using SkiaSharp;

namespace LabelCraft.Rendering.Layout
{
    public sealed class TextLayoutResult
    {
        public List<string> Lines { get; set; } = new List<string>();
        public float LineHeightPx { get; set; }
        public float TotalHeightPx { get; set; }
        public float MaxLineWidthPx { get; set; }
        public bool IsOverflow { get; set; }
    }

    public sealed class TextAutoFitResult
    {
        public TextLayoutResult Layout { get; set; } = new TextLayoutResult();
        public double EffectiveFontSizePt { get; set; }
        public double EffectiveScaleXPercent { get; set; }
    }

    public static class TextLayoutEngine
    {
        public static List<string> SplitGraphemes(string text)
        {
            var elements = new List<string>();
            if (string.IsNullOrEmpty(text))
            {
                return elements;
            }

            var enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                elements.Add(enumerator.GetTextElement());
            }

            return elements;
        }

        public static (float MinX, float MaxX, float Width) MeasureLineHorizontalSpan(string line, SKPaint paint, float letterSpacingPx)
        {
            if (string.IsNullOrEmpty(line))
            {
                return (0f, 0f, 0f);
            }

            if (Math.Abs(letterSpacingPx) <= 1e-4f)
            {
                var w = Math.Max(0f, paint.MeasureText(line));
                return (0f, w, w);
            }

            var graphemes = SplitGraphemes(line);
            if (graphemes.Count == 0)
            {
                return (0f, 0f, 0f);
            }

            var cursor = 0f;
            var minX = float.MaxValue;
            var maxX = float.MinValue;
            for (var i = 0; i < graphemes.Count; i++)
            {
                var w = Math.Max(0f, paint.MeasureText(graphemes[i]));
                if (cursor < minX) minX = cursor;
                if (cursor + w > maxX) maxX = cursor + w;
                cursor += w + letterSpacingPx;
            }

            if (minX > maxX)
            {
                return (0f, 0f, 0f);
            }

            return (minX, maxX, Math.Max(0f, maxX - minX));
        }

        public static float MeasureLineWidth(string line, SKPaint paint, float letterSpacingPx)
        {
            return MeasureLineHorizontalSpan(line, paint, letterSpacingPx).Width;
        }

        public static TextLayoutResult LayoutText(
            string text,
            SKPaint paint,
            float maxWidthPx,
            float maxHeightPx,
            double lineSpacing,
            bool wordWrap)
        {
            return LayoutText(text, paint, maxWidthPx, maxHeightPx, lineSpacing, wordWrap, 0f);
        }

        public static TextLayoutResult LayoutText(
            string text,
            SKPaint paint,
            float maxWidthPx,
            float maxHeightPx,
            double lineSpacing,
            bool wordWrap,
            float letterSpacingPx)
        {
            var result = new TextLayoutResult();
            var metrics = paint.FontMetrics;
            var baseLineHeight = Math.Max(1f, metrics.Descent - metrics.Ascent + metrics.Leading);
            var effectiveSpacing = lineSpacing > 0.1 ? (float)lineSpacing : 1.0f;
            result.LineHeightPx = baseLineHeight * effectiveSpacing;

            if (string.IsNullOrEmpty(text))
            {
                return result;
            }

            var paragraphs = text.Replace("\r\n", "\n").Split('\n');
            foreach (var paragraph in paragraphs)
            {
                if (!wordWrap)
                {
                    result.Lines.Add(paragraph);
                    var w = MeasureLineWidth(paragraph, paint, letterSpacingPx);
                    if (w > result.MaxLineWidthPx) result.MaxLineWidthPx = w;
                    continue;
                }

                if (paragraph.Length == 0)
                {
                    result.Lines.Add(string.Empty);
                    continue;
                }

                var graphemes = SplitGraphemes(paragraph);
                var start = 0;
                while (start < graphemes.Count)
                {
                    var len = graphemes.Count - start;
                    var best = 1;
                    var low = 1;
                    var high = len;

                    while (low <= high)
                    {
                        var mid = (low + high) / 2;
                        var candidate = string.Concat(graphemes.GetRange(start, mid));
                        if (MeasureLineWidth(candidate, paint, letterSpacingPx) <= maxWidthPx + 0.01f)
                        {
                            best = mid;
                            low = mid + 1;
                        }
                        else
                        {
                            high = mid - 1;
                        }
                    }

                    // Prefer breaking on whitespace when wrapping ASCII words if possible
                    var splitLen = best;
                    if (start + best < graphemes.Count)
                    {
                        var lastSpace = -1;
                        for (var idx = start + best - 1; idx > start; idx--)
                        {
                            if (graphemes[idx] == " ")
                            {
                                lastSpace = idx;
                                break;
                            }
                        }

                        if (lastSpace > start)
                        {
                            splitLen = lastSpace - start + 1;
                        }
                    }

                    var line = string.Concat(graphemes.GetRange(start, splitLen)).TrimEnd(' ');
                    result.Lines.Add(line);
                    var lw = MeasureLineWidth(line, paint, letterSpacingPx);
                    if (lw > result.MaxLineWidthPx) result.MaxLineWidthPx = lw;
                    start += splitLen;
                }
            }

            result.TotalHeightPx = result.Lines.Count == 0
                ? 0f
                : ((result.Lines.Count - 1) * result.LineHeightPx) + baseLineHeight;

            var widthOverflow = result.MaxLineWidthPx > maxWidthPx + 0.5f;
            var heightOverflow = result.TotalHeightPx > maxHeightPx + 0.5f;
            result.IsOverflow = widthOverflow || heightOverflow;
            return result;
        }

        public static TextAutoFitResult LayoutWithAutoFit(
            TextElement element,
            string text,
            SKPaint paint,
            float contentWidthPx,
            float contentHeightPx,
            int dpi)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (paint == null) throw new ArgumentNullException(nameof(paint));

            var baseFontPt = element.FontSizePt > 0 ? element.FontSizePt : 9.0;
            var baseScaleX = (element.FontScaleXPercent >= TextElement.MinFontScaleXPercent &&
                              element.FontScaleXPercent <= TextElement.MaxFontScaleXPercent)
                ? element.FontScaleXPercent
                : TextElement.DefaultFontScaleXPercent;
            var letterSpacingPx = (float)(element.LetterSpacingMm / 25.4 * dpi);

            TextLayoutResult Eval(double fontPt, double scaleX)
            {
                paint.TextSize = (float)(fontPt / 72.0 * dpi);
                paint.TextScaleX = (float)(scaleX / 100.0);
                return LayoutText(text, paint, contentWidthPx, contentHeightPx, element.LineSpacing, element.WordWrap, letterSpacingPx);
            }

            var initial = Eval(baseFontPt, baseScaleX);
            if (!initial.IsOverflow || element.AutoFitMode == TextAutoFitMode.None || string.IsNullOrEmpty(text))
            {
                return new TextAutoFitResult
                {
                    Layout = initial,
                    EffectiveFontSizePt = baseFontPt,
                    EffectiveScaleXPercent = baseScaleX
                };
            }

            var minFontPt = element.AutoFitMinFontSizePt.HasValue && element.AutoFitMinFontSizePt.Value > 0
                ? Math.Min(baseFontPt, element.AutoFitMinFontSizePt.Value)
                : Math.Min(baseFontPt, TextElement.DefaultAutoFitMinFontSizePt);
            var minScaleX = element.AutoFitMinScaleXPercent.HasValue && element.AutoFitMinScaleXPercent.Value >= TextElement.MinFontScaleXPercent
                ? Math.Min(baseScaleX, element.AutoFitMinScaleXPercent.Value)
                : Math.Min(baseScaleX, TextElement.DefaultAutoFitMinScaleXPercent);

            if (element.AutoFitMode == TextAutoFitMode.ShrinkFontSize)
            {
                var atMin = Eval(minFontPt, baseScaleX);
                if (atMin.IsOverflow)
                {
                    return new TextAutoFitResult
                    {
                        Layout = atMin,
                        EffectiveFontSizePt = minFontPt,
                        EffectiveScaleXPercent = baseScaleX
                    };
                }

                var bestPt = BinarySearchMaxFit(minFontPt, baseFontPt, pt => !Eval(pt, baseScaleX).IsOverflow);
                var bestLayout = Eval(bestPt, baseScaleX);
                return new TextAutoFitResult
                {
                    Layout = bestLayout,
                    EffectiveFontSizePt = bestPt,
                    EffectiveScaleXPercent = baseScaleX
                };
            }

            if (element.AutoFitMode == TextAutoFitMode.ShrinkScaleX)
            {
                var atMin = Eval(baseFontPt, minScaleX);
                if (atMin.IsOverflow)
                {
                    return new TextAutoFitResult
                    {
                        Layout = atMin,
                        EffectiveFontSizePt = baseFontPt,
                        EffectiveScaleXPercent = minScaleX
                    };
                }

                var bestScale = BinarySearchMaxFit(minScaleX, baseScaleX, sx => !Eval(baseFontPt, sx).IsOverflow);
                var bestLayout = Eval(baseFontPt, bestScale);
                return new TextAutoFitResult
                {
                    Layout = bestLayout,
                    EffectiveFontSizePt = baseFontPt,
                    EffectiveScaleXPercent = bestScale
                };
            }

            // ShrinkFontSizeThenScaleX
            var atMinFont = Eval(minFontPt, baseScaleX);
            if (!atMinFont.IsOverflow)
            {
                var bestPt = BinarySearchMaxFit(minFontPt, baseFontPt, pt => !Eval(pt, baseScaleX).IsOverflow);
                var bestLayout = Eval(bestPt, baseScaleX);
                return new TextAutoFitResult
                {
                    Layout = bestLayout,
                    EffectiveFontSizePt = bestPt,
                    EffectiveScaleXPercent = baseScaleX
                };
            }

            var atBothMin = Eval(minFontPt, minScaleX);
            if (atBothMin.IsOverflow)
            {
                return new TextAutoFitResult
                {
                    Layout = atBothMin,
                    EffectiveFontSizePt = minFontPt,
                    EffectiveScaleXPercent = minScaleX
                };
            }

            var bestScaleAtMinFont = BinarySearchMaxFit(minScaleX, baseScaleX, sx => !Eval(minFontPt, sx).IsOverflow);
            var finalLayout = Eval(minFontPt, bestScaleAtMinFont);
            return new TextAutoFitResult
            {
                Layout = finalLayout,
                EffectiveFontSizePt = minFontPt,
                EffectiveScaleXPercent = bestScaleAtMinFont
            };
        }

        private static double BinarySearchMaxFit(double low, double high, Func<double, bool> fits)
        {
            var best = low;
            var lo = low;
            var hi = high;
            for (var i = 0; i < 18; i++)
            {
                var mid = (lo + hi) * 0.5;
                if (fits(mid))
                {
                    best = mid;
                    lo = mid;
                }
                else
                {
                    hi = mid;
                }
            }

            return best;
        }
    }

    public sealed class SkiaTextOverflowEvaluator : ITextOverflowEvaluator
    {
        public bool IsTextOverflow(TextElement element, string text, int dpi)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (dpi <= 0) dpi = 203;

            var w = Math.Max(1, SkiaLabelRenderer.MmToDots(element.WidthMm, dpi));
            var h = Math.Max(1, SkiaLabelRenderer.MmToDots(element.HeightMm, dpi));
            var isQuarterTurn = element.Rotation == RotationDegrees.Deg90 || element.Rotation == RotationDegrees.Deg270;
            var drawW = isQuarterTurn ? h : w;
            var drawH = isQuarterTurn ? w : h;

            var borderStrokePx = element.BorderEnabled ? Math.Max(1, SkiaLabelRenderer.MmToDots(element.BorderWidthMm, dpi)) : 0;
            var paddingPx = element.BorderPaddingMm > 0 ? Math.Max(0, SkiaLabelRenderer.MmToDots(element.BorderPaddingMm, dpi)) : 0;
            var insetPx = borderStrokePx + paddingPx;
            var contentW = drawW - (2 * insetPx);
            var contentH = drawH - (2 * insetPx);
            if (contentW <= 0 || contentH <= 0)
            {
                return true;
            }

            var style = new SKFontStyle(
                element.IsBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                SKFontStyleWidth.Normal,
                element.IsItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

            using (var primaryTypeface = SKTypeface.FromFamilyName(element.FontFamily, style))
            using (var fallbackTypeface = ResolveFallbackTypeface(primaryTypeface, text, style))
            using (var paint = new SKPaint
            {
                Typeface = fallbackTypeface ?? primaryTypeface,
                TextSize = (float)(element.FontSizePt / 72.0 * dpi),
                TextScaleX = (float)(element.FontScaleXPercent / 100.0),
                Color = SKColors.Black,
                IsAntialias = false,
                SubpixelText = false,
                LcdRenderText = false
            })
            {
                var fit = TextLayoutEngine.LayoutWithAutoFit(element, text ?? string.Empty, paint, contentW, contentH, dpi);
                return fit.Layout.IsOverflow;
            }
        }

        private static SKTypeface? ResolveFallbackTypeface(SKTypeface? primary, string? text, SKFontStyle style)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            if (primary != null && primary.ContainsGlyphs(text))
            {
                return null;
            }

            foreach (var ch in text!)
            {
                if (char.IsWhiteSpace(ch)) continue;
                if (primary != null && primary.ContainsGlyph(ch)) continue;
                var matched = SKFontManager.Default.MatchCharacter(null, style, null, ch);
                if (matched != null)
                {
                    return matched;
                }
            }

            return null;
        }
    }
}
