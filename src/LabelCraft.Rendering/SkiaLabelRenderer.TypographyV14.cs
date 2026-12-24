using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using SkiaSharp;

namespace LabelCraft.Rendering
{
    public sealed partial class SkiaLabelRenderer
    {
        private void DrawTextV14(
            SKCanvas canvas,
            LabelTemplate template,
            TextElement element,
            ExpandedLabelData labelData,
            int drawW,
            int drawH,
            RenderOptions options)
        {
            var isPrint = options.Mode == RenderMode.Print1bpp;
            var fgColor = element.InvertColors ? SKColors.White : SKColors.Black;

            // Optional 1bpp border & invert background
            var borderInsetPx = 0f;
            if (element.BorderEnabled && element.BorderWidthMm > 0)
            {
                var strokePx = Math.Max(1f, (float)Math.Round(element.BorderWidthMm / 25.4 * options.Dpi));
                var padPx = Math.Max(0f, (float)(element.BorderPaddingMm / 25.4 * options.Dpi));
                borderInsetPx = strokePx + padPx;

                using var borderPaint = new SKPaint
                {
                    Style = SKPaintStyle.Stroke,
                    Color = SKColors.Black,
                    StrokeWidth = strokePx,
                    IsAntialias = !isPrint
                };
                var half = strokePx * 0.5f;
                var borderRect = new SKRect(half, half, Math.Max(half + 1, drawW - half), Math.Max(half + 1, drawH - half));
                if (element.BorderCornerRadiusMm > 0)
                {
                    var rPx = (float)(element.BorderCornerRadiusMm / 25.4 * options.Dpi);
                    canvas.DrawRoundRect(borderRect, rPx, rPx, borderPaint);
                }
                else
                {
                    canvas.DrawRect(borderRect, borderPaint);
                }
            }

            var contentRect = new SKRect(
                borderInsetPx,
                borderInsetPx,
                Math.Max(borderInsetPx + 1, drawW - borderInsetPx),
                Math.Max(borderInsetPx + 1, drawH - borderInsetPx));

            if (element.InvertColors)
            {
                using var bgPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = SKColors.Black, IsAntialias = false };
                canvas.DrawRect(contentRect, bgPaint);
            }

            if (element.ArcText != null)
            {
                var text = _expander.ResolveElementContent(template, element, labelData);
                DrawArcText(canvas, element, text, contentRect, fgColor, options);
                return;
            }

            if (element.IsVerticalText)
            {
                var text = _expander.ResolveElementContent(template, element, labelData);
                DrawVerticalEastAsianText(canvas, element, text, contentRect, fgColor, options);
                return;
            }

            if (element.RichTextEnabled || (element.Segments != null && element.Segments.Any(s => s?.StyleOverride != null && s.StyleOverride.HasAnyOverride)))
            {
                DrawRichText(canvas, template, element, labelData, contentRect, fgColor, options);
                return;
            }

            // Paragraph typography (Justify / Indents / ParagraphSpacing / Clip / Ellipsis)
            var plainText = _expander.ResolveElementContent(template, element, labelData);
            DrawParagraphText(canvas, element, plainText, contentRect, fgColor, options);
        }

        private SKTypeface ResolveTypefaceForV14(string? fontFamily, bool isBold, bool isItalic, RenderOptions options)
        {
            var family = string.IsNullOrWhiteSpace(fontFamily) ? "Arial" : fontFamily!;
            if (options.ThrowOnMissingFont && !_fontChecker.IsFontInstalled(family))
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.FontMissing,
                    $"缺少所需字体「{family}」，请先在系统安装该字体。");
            }
            var style = new SKFontStyle(
                isBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                SKFontStyleWidth.Normal,
                isItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            return SKTypeface.FromFamilyName(family, style) ?? SKTypeface.Default;
        }

        private void DrawParagraphText(
            SKCanvas canvas,
            TextElement element,
            string text,
            SKRect contentRect,
            SKColor fgColor,
            RenderOptions options)
        {
            if (string.IsNullOrEmpty(text)) return;
            var isPrint = options.Mode == RenderMode.Print1bpp;
            using var typeface = ResolveTypefaceForV14(element.FontFamily, element.IsBold, element.IsItalic, options);
            var fontSizePx = (float)(element.FontSizePt / 72.0 * options.Dpi);
            using var paint = new SKPaint
            {
                Typeface = typeface,
                TextSize = fontSizePx,
                Color = fgColor,
                IsAntialias = !isPrint,
                SubpixelText = !isPrint,
                TextScaleX = (float)(element.FontScaleXPercent / 100.0)
            };

            var leftIndentPx = (float)(element.LeftIndentMm / 25.4 * options.Dpi);
            var rightIndentPx = (float)(element.RightIndentMm / 25.4 * options.Dpi);
            var firstLineIndentPx = (float)(element.FirstLineIndentMm / 25.4 * options.Dpi);
            var paraSpacePx = (float)(element.ParagraphSpacingMm / 25.4 * options.Dpi);

            var availW = Math.Max(1f, contentRect.Width - leftIndentPx - rightIndentPx);
            var metrics = paint.FontMetrics;
            var baseLineH = Math.Max(1f, (-metrics.Ascent + metrics.Descent));
            var lineStep = baseLineH * (float)Math.Max(0.5, element.LineSpacing);

            var paragraphs = text.Replace("\r\n", "\n").Split('\n');
            var layoutLines = new List<(string Text, bool IsFirstLine, bool IsLastLineOfParagraph, bool StartsNewParagraph)>();

            for (var pIdx = 0; pIdx < paragraphs.Length; pIdx++)
            {
                var para = paragraphs[pIdx];
                var isFirst = true;
                if (!element.WordWrap)
                {
                    layoutLines.Add((para, true, true, pIdx > 0));
                    continue;
                }

                var pos = 0;
                if (para.Length == 0)
                {
                    layoutLines.Add((string.Empty, true, true, pIdx > 0));
                    continue;
                }

                while (pos < para.Length)
                {
                    var lineAvail = Math.Max(1f, availW - (isFirst ? firstLineIndentPx : 0f));
                    var len = FitLineLength(para, pos, lineAvail, paint);
                    var slice = para.Substring(pos, len);
                    pos += len;
                    var isLast = pos >= para.Length;
                    layoutLines.Add((slice, isFirst, isLast, isFirst && pIdx > 0));
                    isFirst = false;
                }
            }

            // Compute total height and overflow check
            var totalH = 0f;
            for (var i = 0; i < layoutLines.Count; i++)
            {
                if (layoutLines[i].StartsNewParagraph) totalH += paraSpacePx;
                totalH += i == layoutLines.Count - 1 ? baseLineH : lineStep;
            }

            var overflowed = totalH > contentRect.Height + 0.5f ||
                             (!element.WordWrap && layoutLines.Any(l => paint.MeasureText(l.Text) > availW + 0.5f));
            if (overflowed && element.OverflowStrategy == TextOverflowStrategy.Error && options.ThrowOnTextOverflow)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TextOverflow,
                    $"文本「{element.Name ?? element.Id}」超出设定区域，请调整字号、缩进或启用截断策略。",
                    elementId: element.Id);
            }

            canvas.Save();
            canvas.ClipRect(contentRect);

            var y = contentRect.Top;
            if (!overflowed)
            {
                if (element.VerticalAlignment == TextVerticalAlignment.Center)
                    y = contentRect.Top + Math.Max(0f, (contentRect.Height - totalH) * 0.5f);
                else if (element.VerticalAlignment == TextVerticalAlignment.Bottom)
                    y = contentRect.Bottom - totalH;
            }

            for (var i = 0; i < layoutLines.Count; i++)
            {
                var line = layoutLines[i];
                if (line.StartsNewParagraph) y += paraSpacePx;

                var isLastVisibleLine = (y + lineStep + baseLineH > contentRect.Bottom + 0.5f) && (i < layoutLines.Count - 1);
                var drawTextStr = line.Text;
                var lineLeft = contentRect.Left + leftIndentPx + (line.IsFirstLine ? firstLineIndentPx : 0f);
                var lineMaxW = Math.Max(1f, contentRect.Right - rightIndentPx - lineLeft);

                if (element.OverflowStrategy == TextOverflowStrategy.Ellipsis &&
                    (isLastVisibleLine || paint.MeasureText(drawTextStr) > lineMaxW + 0.5f))
                {
                    drawTextStr = TruncateWithEllipsis(drawTextStr, lineMaxW, paint);
                }

                var baselineY = y - metrics.Ascent;
                if (element.Alignment == TextAlignment.Justify && !line.IsLastLineOfParagraph && !isLastVisibleLine && drawTextStr.Length > 1)
                {
                    DrawJustifiedLine(canvas, drawTextStr, lineLeft, baselineY, lineMaxW, paint);
                }
                else
                {
                    var w = paint.MeasureText(drawTextStr);
                    var x = element.Alignment switch
                    {
                        TextAlignment.Center => lineLeft + (lineMaxW - w) * 0.5f,
                        TextAlignment.Right => lineLeft + lineMaxW - w,
                        _ => lineLeft
                    };
                    canvas.DrawText(drawTextStr, x, baselineY, paint);
                }

                if (isLastVisibleLine) break;
                y += lineStep;
            }

            canvas.Restore();
        }

        private static int FitLineLength(string text, int start, float maxWidth, SKPaint paint)
        {
            var len = 0;
            var slice = text.Substring(start);
            var enumerator = StringInfo.GetTextElementEnumerator(slice);
            var nextLen = 0;
            while (enumerator.MoveNext())
            {
                nextLen += enumerator.GetTextElement().Length;
                var w = paint.MeasureText(slice.Substring(0, nextLen));
                if (w > maxWidth && len > 0)
                {
                    break;
                }
                len = nextLen;
            }
            return Math.Max(1, len);
        }

        private static string TruncateWithEllipsis(string text, float maxWidth, SKPaint paint)
        {
            const string ellipsis = "…";
            var ellW = paint.MeasureText(ellipsis);
            if (ellW >= maxWidth) return ellipsis;
            var cur = text;
            while (cur.Length > 0 && paint.MeasureText(cur) + ellW > maxWidth)
            {
                cur = cur.Substring(0, cur.Length - 1);
            }
            return cur + ellipsis;
        }

        private static void DrawJustifiedLine(SKCanvas canvas, string line, float left, float baselineY, float targetWidth, SKPaint paint)
        {
            var trimmed = line.TrimEnd();
            if (trimmed.Length <= 1)
            {
                canvas.DrawText(trimmed, left, baselineY, paint);
                return;
            }

            var words = trimmed.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 1)
            {
                var wordsW = words.Sum(w => paint.MeasureText(w));
                var extraPerGap = (targetWidth - wordsW) / (words.Length - 1);
                if (extraPerGap >= 0)
                {
                    var cx = left;
                    foreach (var w in words)
                    {
                        canvas.DrawText(w, cx, baselineY, paint);
                        cx += paint.MeasureText(w) + extraPerGap;
                    }
                    return;
                }
            }

            // CJK or single-token justify: distribute spacing across text elements
            var glyphs = new List<string>();
            var enumerator = StringInfo.GetTextElementEnumerator(trimmed);
            while (enumerator.MoveNext()) glyphs.Add(enumerator.GetTextElement());
            if (glyphs.Count <= 1)
            {
                canvas.DrawText(trimmed, left, baselineY, paint);
                return;
            }

            var totalGlyphW = glyphs.Sum(g => paint.MeasureText(g));
            var gap = (targetWidth - totalGlyphW) / (glyphs.Count - 1);
            var x = left;
            foreach (var g in glyphs)
            {
                canvas.DrawText(g, x, baselineY, paint);
                x += paint.MeasureText(g) + Math.Max(0f, gap);
            }
        }

        /// <summary>
        /// REQ-DES-17: True East Asian vertical text (top-to-bottom glyphs, right-to-left columns).
        /// </summary>
        private void DrawVerticalEastAsianText(
            SKCanvas canvas,
            TextElement element,
            string text,
            SKRect contentRect,
            SKColor fgColor,
            RenderOptions options)
        {
            if (string.IsNullOrEmpty(text)) return;
            var isPrint = options.Mode == RenderMode.Print1bpp;
            using var typeface = ResolveTypefaceForV14(element.FontFamily, element.IsBold, element.IsItalic, options);
            var fontSizePx = (float)(element.FontSizePt / 72.0 * options.Dpi);
            using var paint = new SKPaint
            {
                Typeface = typeface,
                TextSize = fontSizePx,
                Color = fgColor,
                IsAntialias = !isPrint,
                SubpixelText = !isPrint
            };

            var metrics = paint.FontMetrics;
            var glyphStepY = Math.Max(1f, (-metrics.Ascent + metrics.Descent));
            var colStepX = Math.Max(1f, fontSizePx * (float)Math.Max(0.8, element.LineSpacing));

            canvas.Save();
            canvas.ClipRect(contentRect);

            var colRight = contentRect.Right;
            var curY = contentRect.Top;
            var enumerator = StringInfo.GetTextElementEnumerator(text.Replace("\r\n", "\n"));
            while (enumerator.MoveNext())
            {
                var ch = enumerator.GetTextElement();
                if (ch == "\n")
                {
                    colRight -= colStepX;
                    curY = contentRect.Top;
                    continue;
                }

                if (curY + glyphStepY > contentRect.Bottom + 0.5f && curY > contentRect.Top)
                {
                    colRight -= colStepX;
                    curY = contentRect.Top;
                }

                if (colRight - colStepX < contentRect.Left - 0.5f)
                {
                    if (element.OverflowStrategy == TextOverflowStrategy.Error && options.ThrowOnTextOverflow)
                    {
                        canvas.Restore();
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TextOverflow,
                            $"竖排文本「{element.Name ?? element.Id}」超出设定区域。",
                            elementId: element.Id);
                    }
                    break;
                }

                var gw = paint.MeasureText(ch);
                var gx = colRight - colStepX + (colStepX - gw) * 0.5f;
                var baselineY = curY - metrics.Ascent;
                canvas.DrawText(ch, gx, baselineY, paint);
                curY += glyphStepY;
            }

            canvas.Restore();
        }

        private sealed class RichGlyphRun
        {
            public string Text { get; set; } = string.Empty;
            public string? FontFamily { get; set; }
            public double FontSizePt { get; set; }
            public bool IsBold { get; set; }
            public bool IsItalic { get; set; }
            public bool IsUnderline { get; set; }
            public bool IsStrikethrough { get; set; }
            public SegmentBaselineShift Shift { get; set; }
            public float WidthPx { get; set; }
            public float FontSizePx { get; set; }
        }

        private sealed class RichLayoutLine
        {
            public List<RichGlyphRun> Runs { get; } = new List<RichGlyphRun>();
            public float WidthPx { get; set; }
            public float LineHeightPx { get; set; }
            public float MaxFontPx { get; set; }
            public bool IsFirstLine { get; set; }
            public bool StartsNewParagraph { get; set; }
        }

        /// <summary>
        /// REQ-DES-19: Rich text rendering preserving per-segment style overrides, indents, alignment,
        /// superscript/subscript, and strict OverflowStrategy (Error / Clip / Ellipsis) enforcement.
        /// </summary>
        private void DrawRichText(
            SKCanvas canvas,
            LabelTemplate template,
            TextElement element,
            ExpandedLabelData labelData,
            SKRect contentRect,
            SKColor fgColor,
            RenderOptions options)
        {
            var isPrint = options.Mode == RenderMode.Print1bpp;
            var segValues = SegmentValueResolver.ResolveElementSegmentValues(template, element, labelData);
            var segments = element.Segments ?? new List<DataSegment>();
            if (segments.Count == 0) return;

            var leftIndentPx = (float)(element.LeftIndentMm / 25.4 * options.Dpi);
            var rightIndentPx = (float)(element.RightIndentMm / 25.4 * options.Dpi);
            var firstLineIndentPx = (float)(element.FirstLineIndentMm / 25.4 * options.Dpi);
            var paraSpacePx = (float)(element.ParagraphSpacingMm / 25.4 * options.Dpi);
            var baseAvailW = Math.Max(1f, contentRect.Width - leftIndentPx - rightIndentPx);
            var baseFontPx = (float)(element.FontSizePt / 72.0 * options.Dpi);
            var lineSpacingFactor = (float)Math.Max(0.5, element.LineSpacing);
            var defaultLineH = baseFontPx * 1.25f * lineSpacingFactor;

            // Pass 1: layout into lines respecting indents, wrapping, and per-line dynamic glyph heights
            var lines = new List<RichLayoutLine>();
            var curLine = new RichLayoutLine { IsFirstLine = true, StartsNewParagraph = false, LineHeightPx = defaultLineH, MaxFontPx = baseFontPx };
            lines.Add(curLine);
            var horizontalOverflow = false;

            for (var i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                var segText = (segValues != null && i < segValues.Count) ? (segValues[i] ?? string.Empty) : string.Empty;
                if (string.IsNullOrEmpty(segText)) continue;

                var ov = seg?.StyleOverride;
                var fam = !string.IsNullOrWhiteSpace(ov?.FontFamily) ? ov!.FontFamily : element.FontFamily;
                var bold = ov?.IsBold ?? element.IsBold;
                var italic = ov?.IsItalic ?? element.IsItalic;
                var underline = ov?.IsUnderline ?? element.IsUnderline;
                var strike = ov?.IsStrikethrough ?? element.IsStrikethrough;
                var shift = ov?.BaselineShift ?? SegmentBaselineShift.Normal;
                var rawPt = ov?.FontSizePt ?? element.FontSizePt;
                var pt = shift != SegmentBaselineShift.Normal ? rawPt * 0.65 : rawPt;

                using var tf = ResolveTypefaceForV14(fam, bold, italic, options);
                var px = (float)(pt / 72.0 * options.Dpi);
                var effectiveRunH = (float)(rawPt / 72.0 * options.Dpi) * (shift != SegmentBaselineShift.Normal ? 1.45f : 1.25f) * lineSpacingFactor;
                using var measurePaint = new SKPaint
                {
                    Typeface = tf,
                    TextSize = px,
                    IsAntialias = !isPrint,
                    SubpixelText = !isPrint
                };

                var enumerator = StringInfo.GetTextElementEnumerator(segText.Replace("\r\n", "\n"));
                while (enumerator.MoveNext())
                {
                    var ch = enumerator.GetTextElement();
                    if (ch == "\n")
                    {
                        curLine = new RichLayoutLine { IsFirstLine = true, StartsNewParagraph = true, LineHeightPx = defaultLineH, MaxFontPx = baseFontPx };
                        lines.Add(curLine);
                        continue;
                    }

                    var cw = measurePaint.MeasureText(ch);
                    var lineAvailW = Math.Max(1f, baseAvailW - (curLine.IsFirstLine ? firstLineIndentPx : 0f));
                    if (element.WordWrap && curLine.WidthPx + cw > lineAvailW + 0.5f && curLine.Runs.Count > 0)
                    {
                        curLine = new RichLayoutLine { IsFirstLine = false, StartsNewParagraph = false, LineHeightPx = defaultLineH, MaxFontPx = baseFontPx };
                        lines.Add(curLine);
                        lineAvailW = baseAvailW;
                    }

                    curLine.Runs.Add(new RichGlyphRun
                    {
                        Text = ch,
                        FontFamily = fam,
                        FontSizePt = pt,
                        IsBold = bold,
                        IsItalic = italic,
                        IsUnderline = underline,
                        IsStrikethrough = strike,
                        Shift = shift,
                        WidthPx = cw,
                        FontSizePx = px
                    });
                    curLine.WidthPx += cw;
                    if (effectiveRunH > curLine.LineHeightPx) curLine.LineHeightPx = effectiveRunH;
                    if (px > curLine.MaxFontPx) curLine.MaxFontPx = px;
                    if (curLine.WidthPx > lineAvailW + 0.5f)
                    {
                        horizontalOverflow = true;
                    }
                }
            }

            var totalH = 0f;
            for (var i = 0; i < lines.Count; i++)
            {
                if (lines[i].StartsNewParagraph) totalH += paraSpacePx;
                totalH += lines[i].LineHeightPx;
            }

            var overflowed = horizontalOverflow || totalH > contentRect.Height + 0.5f;
            if (overflowed && element.OverflowStrategy == TextOverflowStrategy.Error && options.ThrowOnTextOverflow)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TextOverflow,
                    $"富文本「{element.Name ?? element.Id}」超出设定区域，请调整字号、缩进或启用截断策略。",
                    elementId: element.Id);
            }

            // Pass 2: draw lines with alignment, vertical alignment, and accurate Clip / Ellipsis handling
            canvas.Save();
            canvas.ClipRect(contentRect);

            var curY = contentRect.Top;
            if (!overflowed)
            {
                if (element.VerticalAlignment == TextVerticalAlignment.Center)
                    curY = contentRect.Top + Math.Max(0f, (contentRect.Height - totalH) * 0.5f);
                else if (element.VerticalAlignment == TextVerticalAlignment.Bottom)
                    curY = contentRect.Bottom - totalH;
            }

            using var baseTf = ResolveTypefaceForV14(element.FontFamily, element.IsBold, element.IsItalic, options);
            using var ellPaint = new SKPaint
            {
                Typeface = baseTf,
                TextSize = baseFontPx,
                Color = fgColor,
                IsAntialias = !isPrint,
                SubpixelText = !isPrint
            };
            var ellW = ellPaint.MeasureText("…");

            for (var lineIdx = 0; lineIdx < lines.Count; lineIdx++)
            {
                var line = lines[lineIdx];
                if (line.StartsNewParagraph) curY += paraSpacePx;

                var hasNextLine = lineIdx < lines.Count - 1;
                var nextNeededY = hasNextLine
                    ? curY + line.LineHeightPx + (lines[lineIdx + 1].StartsNewParagraph ? paraSpacePx : 0f) + lines[lineIdx + 1].LineHeightPx
                    : curY + line.LineHeightPx;
                var isLastVisibleLine = hasNextLine && (nextNeededY > contentRect.Bottom + 0.5f);

                var lineLeft = contentRect.Left + leftIndentPx + (line.IsFirstLine ? firstLineIndentPx : 0f);
                var lineAvailW = Math.Max(1f, contentRect.Right - rightIndentPx - lineLeft);
                var needEllipsis = element.OverflowStrategy == TextOverflowStrategy.Ellipsis &&
                                   (isLastVisibleLine || line.WidthPx > lineAvailW + 0.5f);

                var drawWidth = Math.Min(line.WidthPx, lineAvailW);
                var startX = element.Alignment switch
                {
                    TextAlignment.Center => lineLeft + Math.Max(0f, (lineAvailW - drawWidth) * 0.5f),
                    TextAlignment.Right => lineLeft + Math.Max(0f, lineAvailW - drawWidth),
                    _ => lineLeft
                };

                var curX = startX;
                var maxX = needEllipsis ? lineLeft + Math.Max(0f, lineAvailW - ellW) : lineLeft + lineAvailW + 0.5f;
                var lineBaselineY = curY + line.MaxFontPx * 0.9f;

                foreach (var run in line.Runs)
                {
                    if (needEllipsis && curX + run.WidthPx > maxX)
                    {
                        break;
                    }

                    using var tf = ResolveTypefaceForV14(run.FontFamily, run.IsBold, run.IsItalic, options);
                    using var paint = new SKPaint
                    {
                        Typeface = tf,
                        TextSize = run.FontSizePx,
                        Color = fgColor,
                        IsAntialias = !isPrint,
                        SubpixelText = !isPrint
                    };

                    var baselineY = lineBaselineY;
                    if (run.Shift == SegmentBaselineShift.Superscript) baselineY -= line.MaxFontPx * 0.35f;
                    else if (run.Shift == SegmentBaselineShift.Subscript) baselineY += line.MaxFontPx * 0.22f;

                    canvas.DrawText(run.Text, curX, baselineY, paint);

                    if (run.IsUnderline)
                    {
                        var uy = baselineY + Math.Max(1f, run.FontSizePx * 0.1f);
                        canvas.DrawLine(curX, uy, curX + run.WidthPx, uy, paint);
                    }
                    if (run.IsStrikethrough)
                    {
                        var sy = baselineY - run.FontSizePx * 0.32f;
                        canvas.DrawLine(curX, sy, curX + run.WidthPx, sy, paint);
                    }

                    curX += run.WidthPx;
                }

                if (needEllipsis)
                {
                    canvas.DrawText("…", curX, lineBaselineY, ellPaint);
                }

                if (isLastVisibleLine) break;
                curY += line.LineHeightPx;
            }

            canvas.Restore();
        }

        /// <summary>
        /// REQ-DES-20: Arc / curved text along a circular path (clockwise/counter-clockwise, outside/inside).
        /// </summary>
        private void DrawArcText(
            SKCanvas canvas,
            TextElement element,
            string text,
            SKRect contentRect,
            SKColor fgColor,
            RenderOptions options)
        {
            if (string.IsNullOrEmpty(text) || element.ArcText == null) return;
            var isPrint = options.Mode == RenderMode.Print1bpp;
            var arc = element.ArcText;
            var radiusPx = (float)(arc.RadiusMm / 25.4 * options.Dpi);
            if (radiusPx <= 0.5f) return;

            using var tf = ResolveTypefaceForV14(element.FontFamily, element.IsBold, element.IsItalic, options);
            var fontSizePx = (float)(element.FontSizePt / 72.0 * options.Dpi);
            using var paint = new SKPaint
            {
                Typeface = tf,
                TextSize = fontSizePx,
                Color = fgColor,
                IsAntialias = !isPrint,
                SubpixelText = !isPrint
            };

            var centerX = contentRect.MidX;
            var centerY = contentRect.MidY;
            var dirSign = arc.Direction == ArcTextDirection.Clockwise ? 1.0 : -1.0;
            var angleRad = (arc.StartAngleDeg - 90.0) * Math.PI / 180.0;

            var enumerator = StringInfo.GetTextElementEnumerator(text);
            while (enumerator.MoveNext())
            {
                var ch = enumerator.GetTextElement();
                var cw = Math.Max(1f, paint.MeasureText(ch));
                var halfSweep = (cw * 0.5) / radiusPx;
                angleRad += dirSign * halfSweep;

                var gx = centerX + (float)(radiusPx * Math.Cos(angleRad));
                var gy = centerY + (float)(radiusPx * Math.Sin(angleRad));
                var rotDeg = (float)(angleRad * 180.0 / Math.PI + (arc.Placement == ArcTextPlacement.Outside ? 90.0 : -90.0));

                canvas.Save();
                canvas.Translate(gx, gy);
                canvas.RotateDegrees(rotDeg);
                canvas.DrawText(ch, -cw * 0.5f, 0f, paint);
                canvas.Restore();

                angleRad += dirSign * halfSweep;
            }
        }

        /// <summary>
        /// REQ-DES-18: Table / layout grid rendering with merged cells, borders, invert fill, and data-bound cell text.
        /// </summary>
        private void DrawTable(
            SKCanvas canvas,
            LabelTemplate template,
            TableElement table,
            ExpandedLabelData labelData,
            int drawW,
            int drawH,
            RenderOptions options)
        {
            if (table.ColumnWidthsMm == null || table.ColumnWidthsMm.Count == 0 ||
                table.RowHeightsMm == null || table.RowHeightsMm.Count == 0)
            {
                return;
            }

            var isPrint = options.Mode == RenderMode.Print1bpp;
            var colEdges = new float[table.ColumnWidthsMm.Count + 1];
            for (var c = 0; c < table.ColumnWidthsMm.Count; c++)
            {
                colEdges[c + 1] = colEdges[c] + (float)(table.ColumnWidthsMm[c] / 25.4 * options.Dpi);
            }

            var rowEdges = new float[table.RowHeightsMm.Count + 1];
            for (var r = 0; r < table.RowHeightsMm.Count; r++)
            {
                rowEdges[r + 1] = rowEdges[r] + (float)(table.RowHeightsMm[r] / 25.4 * options.Dpi);
            }

            var rows = table.RowHeightsMm.Count;
            var cols = table.ColumnWidthsMm.Count;
            var covered = new bool[rows, cols];

            if (table.Cells != null)
            {
                foreach (var cell in table.Cells)
                {
                    if (cell == null) continue;
                    var r0 = Math.Max(0, Math.Min(rows - 1, cell.Row));
                    var c0 = Math.Max(0, Math.Min(cols - 1, cell.Column));
                    var r1 = Math.Max(r0 + 1, Math.Min(rows, cell.Row + Math.Max(1, cell.RowSpan)));
                    var c1 = Math.Max(c0 + 1, Math.Min(cols, cell.Column + Math.Max(1, cell.ColSpan)));
                    for (var r = r0; r < r1; r++)
                        for (var c = c0; c < c1; c++)
                            covered[r, c] = true;

                    var cellRect = new SKRect(colEdges[c0], rowEdges[r0], colEdges[c1], rowEdges[r1]);
                    DrawSingleTableCell(canvas, template, table, cell, labelData, cellRect, isPrint, options);
                }
            }

            // Draw empty uncovered default grid cells
            var defaultStrokePx = table.DefaultBorderWidthMm > 0
                ? Math.Max(1f, (float)Math.Round(table.DefaultBorderWidthMm / 25.4 * options.Dpi))
                : 0f;
            if (defaultStrokePx > 0)
            {
                using var borderPaint = CreateTableBorderPaint(defaultStrokePx, table.DefaultBorderDashStyle, isPrint);
                for (var r = 0; r < rows; r++)
                {
                    for (var c = 0; c < cols; c++)
                    {
                        if (covered[r, c]) continue;
                        var rect = new SKRect(colEdges[c], rowEdges[r], colEdges[c + 1], rowEdges[r + 1]);
                        canvas.DrawRect(rect, borderPaint);
                    }
                }
            }
        }

        private void DrawSingleTableCell(
            SKCanvas canvas,
            LabelTemplate template,
            TableElement table,
            TableCell cell,
            ExpandedLabelData labelData,
            SKRect cellRect,
            bool isPrint,
            RenderOptions options)
        {
            if (cell.InvertColors)
            {
                using var bgPaint = new SKPaint { Style = SKPaintStyle.Fill, Color = SKColors.Black, IsAntialias = false };
                canvas.DrawRect(cellRect, bgPaint);
            }

            var borderW = cell.BorderWidthMm ?? table.DefaultBorderWidthMm;
            var borderDash = cell.BorderDashStyle ?? table.DefaultBorderDashStyle;
            if (borderW > 0)
            {
                var strokePx = Math.Max(1f, (float)Math.Round(borderW / 25.4 * options.Dpi));
                using var borderPaint = CreateTableBorderPaint(strokePx, borderDash, isPrint);
                canvas.DrawRect(cellRect, borderPaint);
            }

            // Resolve cell text from DataSegments (supporting FixedText & FieldReference)
            var cellText = ResolveTableCellText(template, cell, labelData);
            if (string.IsNullOrEmpty(cellText)) return;

            var padPx = Math.Max(0f, (float)(cell.PaddingMm / 25.4 * options.Dpi));
            var inner = new SKRect(
                cellRect.Left + padPx,
                cellRect.Top + padPx,
                Math.Max(cellRect.Left + padPx + 1, cellRect.Right - padPx),
                Math.Max(cellRect.Top + padPx + 1, cellRect.Bottom - padPx));

            var fam = !string.IsNullOrWhiteSpace(cell.FontFamily) ? cell.FontFamily : table.DefaultFontFamily;
            var pt = cell.FontSizePt ?? table.DefaultFontSizePt;
            using var tf = ResolveTypefaceForV14(fam, cell.IsBold, cell.IsItalic, options);
            var fontSizePx = (float)(pt / 72.0 * options.Dpi);
            using var textPaint = new SKPaint
            {
                Typeface = tf,
                TextSize = fontSizePx,
                Color = cell.InvertColors ? SKColors.White : SKColors.Black,
                IsAntialias = !isPrint,
                SubpixelText = !isPrint
            };

            var metrics = textPaint.FontMetrics;
            var textW = textPaint.MeasureText(cellText);
            var textH = -metrics.Ascent + metrics.Descent;

            var x = cell.Alignment switch
            {
                TextAlignment.Center => inner.Left + (inner.Width - textW) * 0.5f,
                TextAlignment.Right => inner.Right - textW,
                _ => inner.Left
            };
            var yTop = cell.VerticalAlignment switch
            {
                TextVerticalAlignment.Center => inner.Top + (inner.Height - textH) * 0.5f,
                TextVerticalAlignment.Bottom => inner.Bottom - textH,
                _ => inner.Top
            };

            canvas.Save();
            canvas.ClipRect(inner);
            canvas.DrawText(cellText, x, yTop - metrics.Ascent, textPaint);
            canvas.Restore();
        }

        private static string ResolveTableCellText(LabelTemplate template, TableCell cell, ExpandedLabelData labelData)
        {
            if (cell.Segments == null || cell.Segments.Count == 0) return string.Empty;
            var parts = new List<string>(cell.Segments.Count);
            foreach (var seg in cell.Segments)
            {
                if (seg == null) continue;
                if (seg.Kind == SegmentSourceKind.FixedText)
                {
                    parts.Add(seg.Value ?? string.Empty);
                }
                else if (seg.Kind == SegmentSourceKind.FieldReference && !string.IsNullOrWhiteSpace(seg.Value))
                {
                    if (labelData?.FieldValues != null && labelData.FieldValues.TryGetValue(seg.Value!, out var fv))
                    {
                        parts.Add(fv ?? string.Empty);
                    }
                    else
                    {
                        var field = template.Fields?.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                        parts.Add(field?.DefaultValue ?? string.Empty);
                    }
                }
            }
            return string.Concat(parts);
        }

        private static SKPaint CreateTableBorderPaint(float strokePx, ShapeDashStyle dashStyle, bool isPrint)
        {
            var paint = new SKPaint
            {
                Style = SKPaintStyle.Stroke,
                Color = SKColors.Black,
                StrokeWidth = strokePx,
                IsAntialias = !isPrint
            };
            if (dashStyle == ShapeDashStyle.Dash)
            {
                paint.PathEffect = SKPathEffect.CreateDash(new[] { strokePx * 4f, strokePx * 2f }, 0);
            }
            else if (dashStyle == ShapeDashStyle.Dot)
            {
                paint.PathEffect = SKPathEffect.CreateDash(new[] { strokePx, strokePx * 2f }, 0);
            }
            else if (dashStyle == ShapeDashStyle.DashDot)
            {
                paint.PathEffect = SKPathEffect.CreateDash(new[] { strokePx * 4f, strokePx * 2f, strokePx, strokePx * 2f }, 0);
            }
            return paint;
        }
    }
}
