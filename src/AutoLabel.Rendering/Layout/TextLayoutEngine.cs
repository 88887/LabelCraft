using System;
using System.Collections.Generic;
using SkiaSharp;

namespace AutoLabel.Rendering.Layout
{
    public sealed class TextLayoutResult
    {
        public List<string> Lines { get; set; } = new List<string>();
        public float LineHeightPx { get; set; }
        public float TotalHeightPx { get; set; }
        public float MaxLineWidthPx { get; set; }
        public bool IsOverflow { get; set; }
    }

    public static class TextLayoutEngine
    {
        public static TextLayoutResult LayoutText(
            string text,
            SKPaint paint,
            float maxWidthPx,
            float maxHeightPx,
            double lineSpacing,
            bool wordWrap)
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
                    var w = paint.MeasureText(paragraph);
                    if (w > result.MaxLineWidthPx) result.MaxLineWidthPx = w;
                    continue;
                }

                if (paragraph.Length == 0)
                {
                    result.Lines.Add(string.Empty);
                    continue;
                }

                var start = 0;
                while (start < paragraph.Length)
                {
                    var len = paragraph.Length - start;
                    var best = 1;
                    var low = 1;
                    var high = len;

                    while (low <= high)
                    {
                        var mid = (low + high) / 2;
                        var candidate = paragraph.Substring(start, mid);
                        if (paint.MeasureText(candidate) <= maxWidthPx + 0.01f)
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
                    if (start + best < paragraph.Length)
                    {
                        var lastSpace = paragraph.LastIndexOf(' ', start + best - 1, best);
                        if (lastSpace > start)
                        {
                            splitLen = lastSpace - start + 1;
                        }
                    }

                    var line = paragraph.Substring(start, splitLen).TrimEnd(' ');
                    result.Lines.Add(line);
                    var lw = paint.MeasureText(line);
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
    }
}
