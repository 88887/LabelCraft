using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Ai.Models;
using LabelCraft.Core.Editing;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Rendering.Barcodes;
using SkiaSharp;

namespace LabelCraft.Ai.Services
{
    public sealed class PixelAlignmentOutcome
    {
        public LabelTemplate AlignedTemplate { get; set; } = new LabelTemplate();
        public int BarcodesLockedCount { get; set; }
        public int TextsAlignedCount { get; set; }
        public int RegularizedCount { get; set; }
        public int TotalAlignedCount => BarcodesLockedCount + TextsAlignedCount + RegularizedCount;
    }

    /// <summary>
    /// Pure-local deterministic pixel-snap aligner (Automated Scheme 4).
    /// 1. Locks BarcodeElement X/Y/Width/Height 1:1 to ZXing + tight-ink measured reference boxes.
    /// 2. Slides each TextElement in a local +/-4.5mm window (+ font-size micro-tuning) to maximize
    ///    pixel Dice overlap against the cropped reference image's dark-ink mask, while strictly
    ///    preventing out-of-bounds or overlap with locked barcodes / already-aligned texts.
    /// Zero extra LLM tokens, zero external dependencies, runs in < 50ms.
    /// </summary>
    public static class ReferenceImagePixelAligner
    {
        private const int WorkingDpi = 150; // ~5.9055 px/mm (0.17mm per pixel)
        private const double SearchRadiusMm = 4.5;
        private const double CoarseStepMm = 0.4;
        private const double FineStepMm = 0.15;
        private const double MinDiceAcceptScore = 0.28;

        public static PixelAlignmentOutcome AlignTemplateToReference(
            LabelTemplate sourceTemplate,
            AiAttachmentItem referenceAttachment,
            Func<LabelTemplate, bool>? isCandidateValid = null)
        {
            if (sourceTemplate == null) throw new ArgumentNullException(nameof(sourceTemplate));
            if (referenceAttachment == null)
            {
                return new PixelAlignmentOutcome { AlignedTemplate = TemplateEditingHelper.CloneTemplate(sourceTemplate) };
            }

            var pageW = sourceTemplate.Page?.LabelWidthMm ?? 80.0;
            var pageH = sourceTemplate.Page?.LabelHeightMm ?? 50.0;
            if (pageW <= 1.0 || pageH <= 1.0)
            {
                return new PixelAlignmentOutcome { AlignedTemplate = TemplateEditingHelper.CloneTemplate(sourceTemplate) };
            }

            var candidate = TemplateEditingHelper.CloneTemplate(sourceTemplate);
            var fieldDefaults = BuildFieldDefaultMap(candidate);
            var lockedRects = new List<(string ElementId, double X, double Y, double W, double H)>();

            var barcodesLocked = 0;
            var textsAligned = 0;

            // ===== Phase 1: 1:1 Rigid Barcode Locking =====
            var detectedBarcodes = referenceAttachment.DetectedBarcodes ?? new List<DetectedBarcodeHint>();
            var usedBarcodeIndices = new HashSet<int>();

            foreach (var element in candidate.Elements)
            {
                if (element is not BarcodeElement bc || bc.Rotation != RotationDegrees.Deg0)
                {
                    continue;
                }

                var resolvedText = ResolveElementDefaultText(bc.Segments, fieldDefaults).Trim();
                var matchIdx = FindBestBarcodeHintMatch(bc, resolvedText, detectedBarcodes, usedBarcodeIndices, pageW, pageH);
                if (matchIdx < 0)
                {
                    lockedRects.Add((bc.Id, bc.XMm, bc.YMm, bc.WidthMm, bc.HeightMm));
                    continue;
                }

                var hint = detectedBarcodes[matchIdx];
                // Always enforce verified symbology even if pixel bounds are not reliable enough to overwrite dimensions.
                var symbologyCorrected = false;
                if (Enum.TryParse<BarcodeSymbology>(hint.Symbology, ignoreCase: true, out var detectedSym) &&
                    bc.Symbology != detectedSym)
                {
                    bc.Symbology = detectedSym;
                    symbologyCorrected = true;
                }

                if (hint.HasReliableBounds)
                {
                    var targetX = Math.Round(hint.XPercent / 100.0 * pageW, 1);
                    var targetY = Math.Round(hint.YPercent / 100.0 * pageH, 1);
                    var targetW = Math.Round(hint.WidthPercent / 100.0 * pageW, 1);
                    var targetH = Math.Round(hint.HeightPercent / 100.0 * pageH, 1);

                    // Clamp strictly inside page bounds
                    if (targetW >= 3.0 && targetH >= 3.0 &&
                        targetX >= 0 && targetY >= 0 &&
                        targetX + targetW <= pageW + 0.1 &&
                        targetY + targetH <= pageH + 0.1)
                    {
                        targetX = Math.Clamp(targetX, 0.2, Math.Max(0.2, pageW - targetW - 0.2));
                        targetY = Math.Clamp(targetY, 0.2, Math.Max(0.2, pageH - targetH - 0.2));
                        targetW = Math.Min(targetW, pageW - targetX - 0.2);
                        targetH = Math.Min(targetH, pageH - targetY - 0.2);

                        if (!OverlapsAny(lockedRects, bc.Id, targetX, targetY, targetW, targetH, marginMm: 0.5))
                        {
                            bc.XMm = Math.Round(targetX, 1);
                            bc.YMm = Math.Round(targetY, 1);
                            bc.WidthMm = Math.Round(targetW, 1);
                            bc.HeightMm = Math.Round(targetH, 1);
                            usedBarcodeIndices.Add(matchIdx);
                            barcodesLocked++;
                            lockedRects.Add((bc.Id, bc.XMm, bc.YMm, bc.WidthMm, bc.HeightMm));
                            continue;
                        }
                    }
                }

                if (symbologyCorrected)
                {
                    usedBarcodeIndices.Add(matchIdx);
                    barcodesLocked++;
                }

                lockedRects.Add((bc.Id, bc.XMm, bc.YMm, bc.WidthMm, bc.HeightMm));
            }

            // ===== Phase 2: Local Pixel-Overlap (Dice) Auto-Snap for Text Elements =====
            var refBytes = (referenceAttachment.CroppedReferencePngBytes != null && referenceAttachment.CroppedReferencePngBytes.Length > 0)
                ? referenceAttachment.CroppedReferencePngBytes
                : referenceAttachment.ImageBytes;

            if (refBytes != null && refBytes.Length > 0)
            {
                try
                {
                    using var refBmp = SKBitmap.Decode(refBytes);
                    if (refBmp != null && refBmp.Width >= 20 && refBmp.Height >= 20)
                    {
                        var pxPerMm = WorkingDpi / 25.4;
                        var normW = Math.Clamp((int)Math.Round(pageW * pxPerMm), 60, 1200);
                        var normH = Math.Clamp((int)Math.Round(pageH * pxPerMm), 40, 1200);
                        var actualPxPerMmX = normW / pageW;
                        var actualPxPerMmY = normH / pageH;

                        var refMask = BuildNormalizedDarkMask(refBmp, normW, normH);

                        // Erase locked barcode zones from reference mask so nearby text is never pulled into barcode bars
                        foreach (var br in lockedRects)
                        {
                            ClearRectInMask(refMask, normW, normH,
                                (int)Math.Floor((br.X - 0.4) * actualPxPerMmX),
                                (int)Math.Floor((br.Y - 0.4) * actualPxPerMmY),
                                (int)Math.Ceiling((br.X + br.W + 0.4) * actualPxPerMmX),
                                (int)Math.Ceiling((br.Y + br.H + 0.4) * actualPxPerMmY));
                        }

                        // Build integral image of refMask for O(1) reference-ink-count queries inside any window
                        var refIntegral = BuildIntegralImage(refMask, normW, normH);

                        foreach (var element in candidate.Elements)
                        {
                            if (element is not TextElement txt || txt.Rotation != RotationDegrees.Deg0)
                            {
                                continue;
                            }

                            var displayText = ResolveElementDefaultText(txt.Segments, fieldDefaults).Trim();
                            if (string.IsNullOrWhiteSpace(displayText) || displayText.Contains('\n'))
                            {
                                lockedRects.Add((txt.Id, txt.XMm, txt.YMm, txt.WidthMm, txt.HeightMm));
                                continue;
                            }

                            if (TryAlignSingleTextElement(
                                    txt,
                                    displayText,
                                    refMask,
                                    refIntegral,
                                    normW,
                                    normH,
                                    actualPxPerMmX,
                                    actualPxPerMmY,
                                    pageW,
                                    pageH,
                                    lockedRects))
                            {
                                textsAligned++;
                            }

                            lockedRects.Add((txt.Id, txt.XMm, txt.YMm, txt.WidthMm, txt.HeightMm));
                        }
                    }
                }
                catch
                {
                    // Best-effort pixel alignment: never fail generation on bitmap errors.
                }
            }

            // ===== Phase 3: Column Left-Alignment, Row Baseline & 1D Barcode Tight-Width Regularization =====
            var regularizedCount = RegularizeColumnAndRowAlignment(candidate, pageW, pageH)
                                   + Tighten1DBarcodeWidthsToEliminateCenteringIndent(candidate, fieldDefaults);

            // Final fail-safe validation gate: if calibrated template breaks any validator rule, return untouched original.
            if (isCandidateValid != null && !isCandidateValid(candidate))
            {
                return new PixelAlignmentOutcome
                {
                    AlignedTemplate = TemplateEditingHelper.CloneTemplate(sourceTemplate),
                    BarcodesLockedCount = 0,
                    TextsAlignedCount = 0,
                    RegularizedCount = 0
                };
            }

            return new PixelAlignmentOutcome
            {
                AlignedTemplate = candidate,
                BarcodesLockedCount = barcodesLocked,
                TextsAlignedCount = textsAligned,
                RegularizedCount = regularizedCount
            };
        }

        private static bool TryAlignSingleTextElement(
            TextElement txt,
            string displayText,
            bool[] refMask,
            int[] refIntegral,
            int normW,
            int normH,
            double pxPerMmX,
            double pxPerMmY,
            double pageW,
            double pageH,
            List<(string ElementId, double X, double Y, double W, double H)> lockedRects)
        {
            var origX = txt.XMm;
            var origY = txt.YMm;
            var origPt = txt.FontSizePt;

            // Evaluate baseline score first
            var origMask = RasterizeSingleLineText(displayText, txt.FontFamily, origPt, txt.IsBold, txt.IsItalic, pxPerMmY);
            if (origMask == null || origMask.InkCount < 6)
            {
                return false;
            }

            var origScore = ComputeDiceScore(
                origMask,
                (int)Math.Round(origX * pxPerMmX),
                (int)Math.Round(origY * pxPerMmY),
                refMask,
                refIntegral,
                normW,
                normH);

            var bestScore = origScore;
            var bestX = origX;
            var bestY = origY;
            var bestPt = origPt;
            var bestMask = origMask;

            // Candidate font sizes: current + micro-adjustments
            double[] ptDeltas = { 0.0, -0.5, 0.5, -1.0, 1.0, -1.5, 1.5, -2.0, 2.0 };
            var coarseStepPxX = Math.Max(1, (int)Math.Round(CoarseStepMm * pxPerMmX));
            var coarseStepPxY = Math.Max(1, (int)Math.Round(CoarseStepMm * pxPerMmY));
            var radiusPxX = (int)Math.Round(SearchRadiusMm * pxPerMmX);
            var radiusPxY = (int)Math.Round(SearchRadiusMm * pxPerMmY);
            var origPxX = (int)Math.Round(origX * pxPerMmX);
            var origPxY = (int)Math.Round(origY * pxPerMmY);

            foreach (var deltaPt in ptDeltas)
            {
                var candPt = Math.Round(origPt + deltaPt, 1);
                if (candPt < 5.0 || candPt > 32.0) continue;

                var textMask = Math.Abs(deltaPt) < 0.01
                    ? origMask
                    : RasterizeSingleLineText(displayText, txt.FontFamily, candPt, txt.IsBold, txt.IsItalic, pxPerMmY);
                if (textMask == null || textMask.InkCount < 6) continue;

                // Coarse 2D sweep
                var localBestScore = -1.0;
                var localBestPxX = origPxX;
                var localBestPxY = origPxY;

                var minPxX = Math.Max(0, origPxX - radiusPxX);
                var maxPxX = Math.Min(normW - textMask.Width, origPxX + radiusPxX);
                var minPxY = Math.Max(0, origPxY - radiusPxY);
                var maxPxY = Math.Min(normH - textMask.Height, origPxY + radiusPxY);

                for (var py = minPxY; py <= maxPxY; py += coarseStepPxY)
                {
                    for (var px = minPxX; px <= maxPxX; px += coarseStepPxX)
                    {
                        var s = ComputeDiceScore(textMask, px, py, refMask, refIntegral, normW, normH);
                        if (s > localBestScore)
                        {
                            localBestScore = s;
                            localBestPxX = px;
                            localBestPxY = py;
                        }
                    }
                }

                // Fine 2D refinement around coarse peak
                var fineStepPx = Math.Max(1, (int)Math.Round(FineStepMm * pxPerMmX));
                var fineMinX = Math.Max(0, localBestPxX - coarseStepPxX);
                var fineMaxX = Math.Min(normW - textMask.Width, localBestPxX + coarseStepPxX);
                var fineMinY = Math.Max(0, localBestPxY - coarseStepPxY);
                var fineMaxY = Math.Min(normH - textMask.Height, localBestPxY + coarseStepPxY);

                for (var py = fineMinY; py <= fineMaxY; py += fineStepPx)
                {
                    for (var px = fineMinX; px <= fineMaxX; px += fineStepPx)
                    {
                        var s = ComputeDiceScore(textMask, px, py, refMask, refIntegral, normW, normH);
                        if (s > bestScore + 0.005)
                        {
                            bestScore = s;
                            bestX = px / pxPerMmX;
                            bestY = py / pxPerMmY;
                            bestPt = candPt;
                            bestMask = textMask;
                        }
                    }
                }
            }

            // Require minimum Dice confidence and meaningful improvement over original placement
            var movedDist = Math.Abs(bestX - origX) + Math.Abs(bestY - origY) + Math.Abs(bestPt - origPt);
            if (bestScore < MinDiceAcceptScore || bestScore < origScore + 0.03 || movedDist < 0.15)
            {
                return false;
            }

            var newX = Math.Round(bestX, 1);
            var newY = Math.Round(bestY, 1);
            var neededW = Math.Round(Math.Max(txt.WidthMm, bestMask.Width / pxPerMmX + 1.0), 1);
            var neededH = Math.Round(Math.Max(txt.HeightMm, bestMask.Height / pxPerMmY + 0.6), 1);

            if (newX < 0 || newY < 0 || newX + neededW > pageW || newY + neededH > pageH)
            {
                // Keep original box width/height if expanded box touches edge
                neededW = Math.Min(neededW, Math.Round(pageW - newX - 0.1, 1));
                neededH = Math.Min(neededH, Math.Round(pageH - newY - 0.1, 1));
                if (newX < 0 || newY < 0 || neededW < 2.0 || neededH < 2.0)
                {
                    return false;
                }
            }

            if (OverlapsAny(lockedRects, txt.Id, newX, newY, neededW, neededH, marginMm: 0.5))
            {
                return false;
            }

            txt.XMm = newX;
            txt.YMm = newY;
            txt.WidthMm = neededW;
            txt.HeightMm = neededH;
            txt.FontSizePt = bestPt;
            return true;
        }

        private sealed class TextRasterMask
        {
            public int Width { get; set; }
            public int Height { get; set; }
            public int[] InkPixelXs { get; set; } = Array.Empty<int>();
            public int[] InkPixelYs { get; set; } = Array.Empty<int>();
            public int InkCount => InkPixelXs.Length;
        }

        private static TextRasterMask? RasterizeSingleLineText(
            string text,
            string? fontFamily,
            double fontSizePt,
            bool bold,
            bool italic,
            double pxPerMm)
        {
            var textSizePx = (float)(fontSizePt / 72.0 * WorkingDpi);
            if (textSizePx < 4f) return null;

            var style = new SKFontStyle(
                bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                SKFontStyleWidth.Normal,
                italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

            using var typeface = SKTypeface.FromFamilyName(string.IsNullOrWhiteSpace(fontFamily) ? "Arial" : fontFamily, style)
                                 ?? SKTypeface.Default;
            using var paint = new SKPaint
            {
                Typeface = typeface,
                TextSize = textSizePx,
                Color = SKColors.Black,
                IsAntialias = true
            };

            var measuredW = paint.MeasureText(text);
            var ascent = -paint.FontMetrics.Ascent;
            var descent = paint.FontMetrics.Descent;
            var bmpW = Math.Clamp((int)Math.Ceiling(measuredW) + 4, 4, 1200);
            var bmpH = Math.Clamp((int)Math.Ceiling(ascent + descent) + 4, 4, 300);

            using var bmp = new SKBitmap(bmpW, bmpH, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawText(text, 0f, ascent, paint);
            }

            var bytes = bmp.Bytes;
            var xs = new List<int>(bmpW * bmpH / 4);
            var ys = new List<int>(bmpW * bmpH / 4);

            for (var y = 0; y < bmpH; y++)
            {
                var rowOff = y * bmpW * 4;
                for (var x = 0; x < bmpW; x++)
                {
                    var idx = rowOff + x * 4;
                    var lum = (bytes[idx] * 299 + bytes[idx + 1] * 587 + bytes[idx + 2] * 114) / 1000;
                    if (lum < 180)
                    {
                        xs.Add(x);
                        ys.Add(y);
                    }
                }
            }

            return new TextRasterMask
            {
                Width = bmpW,
                Height = bmpH,
                InkPixelXs = xs.ToArray(),
                InkPixelYs = ys.ToArray()
            };
        }

        private static double ComputeDiceScore(
            TextRasterMask textMask,
            int offsetX,
            int offsetY,
            bool[] refMask,
            int[] refIntegral,
            int normW,
            int normH)
        {
            if (offsetX < 0 || offsetY < 0 || offsetX + textMask.Width > normW || offsetY + textMask.Height > normH)
            {
                return 0.0;
            }

            var refInkInBox = QueryIntegralSum(refIntegral, normW, offsetX, offsetY, offsetX + textMask.Width - 1, offsetY + textMask.Height - 1);
            if (refInkInBox == 0)
            {
                return 0.0;
            }

            var intersection = 0;
            var xs = textMask.InkPixelXs;
            var ys = textMask.InkPixelYs;
            for (var i = 0; i < xs.Length; i++)
            {
                var rx = offsetX + xs[i];
                var ry = offsetY + ys[i];
                if (refMask[ry * normW + rx])
                {
                    intersection++;
                }
            }

            if (intersection == 0)
            {
                return 0.0;
            }

            return (2.0 * intersection) / (textMask.InkCount + refInkInBox);
        }

        private static bool Is2DSymbologyName(string? sym)
        {
            return string.Equals(sym, "DataMatrix", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(sym, "Gs1DataMatrix", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(sym, "QrCode", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(sym, "Gs1QrCode", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(sym, "Aztec", StringComparison.OrdinalIgnoreCase)
                   || string.Equals(sym, "Pdf417", StringComparison.OrdinalIgnoreCase);
        }

        private static int FindBestBarcodeHintMatch(
            BarcodeElement bc,
            string resolvedText,
            List<DetectedBarcodeHint> hints,
            HashSet<int> usedIndices,
            double pageW,
            double pageH)
        {
            var bcSym = bc.Symbology.ToString();
            var bcIs2D = Is2DSymbologyName(bcSym);
            var bcCenterX = bc.XMm + bc.WidthMm / 2.0;
            var bcCenterY = bc.YMm + bc.HeightMm / 2.0;

            var bestIdx = -1;
            var bestScore = double.NegativeInfinity;

            for (var i = 0; i < hints.Count; i++)
            {
                if (usedIndices.Contains(i)) continue;
                var h = hints[i];
                var exactSymMatch = string.Equals(h.Symbology, bcSym, StringComparison.OrdinalIgnoreCase);
                // Allow 2D-to-2D cross-match so a model-guessed QrCode gets corrected to detected DataMatrix!
                var compatible2D = bcIs2D && Is2DSymbologyName(h.Symbology);
                if (!exactSymMatch && !compatible2D) continue;

                var hCenterX = (h.XPercent + h.WidthPercent / 2.0) / 100.0 * pageW;
                var hCenterY = (h.YPercent + h.HeightPercent / 2.0) / 100.0 * pageH;
                var dist = Math.Sqrt(Math.Pow(hCenterX - bcCenterX, 2) + Math.Pow(hCenterY - bcCenterY, 2));

                var exactTextMatch = !string.IsNullOrWhiteSpace(resolvedText) &&
                                     string.Equals(resolvedText, h.DecodedText?.Trim(), StringComparison.OrdinalIgnoreCase);

                if (!exactTextMatch && dist > 22.0) continue;

                var score = (exactTextMatch ? 1000.0 : 0.0) + (exactSymMatch ? 100.0 : 0.0) + (h.HasReliableBounds ? 50.0 : 0.0) - dist;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                }
            }

            return bestIdx;
        }

        private static bool[] BuildNormalizedDarkMask(SKBitmap source, int targetW, int targetH)
        {
            using var resized = new SKBitmap(targetW, targetH, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(resized))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(source, new SKRect(0, 0, targetW, targetH));
            }

            var bytes = resized.Bytes;
            var mask = new bool[targetW * targetH];
            for (var i = 0; i < mask.Length; i++)
            {
                var idx = i * 4;
                var lum = (bytes[idx] * 299 + bytes[idx + 1] * 587 + bytes[idx + 2] * 114) / 1000;
                mask[i] = lum < 175;
            }

            return mask;
        }

        private static void ClearRectInMask(bool[] mask, int w, int h, int x0, int y0, int x1, int y1)
        {
            x0 = Math.Clamp(x0, 0, w - 1);
            y0 = Math.Clamp(y0, 0, h - 1);
            x1 = Math.Clamp(x1, 0, w - 1);
            y1 = Math.Clamp(y1, 0, h - 1);
            for (var y = y0; y <= y1; y++)
            {
                var rowOff = y * w;
                for (var x = x0; x <= x1; x++)
                {
                    mask[rowOff + x] = false;
                }
            }
        }

        private static int[] BuildIntegralImage(bool[] mask, int w, int h)
        {
            var stride = w + 1;
            var integral = new int[(h + 1) * stride];
            for (var y = 1; y <= h; y++)
            {
                var rowSum = 0;
                var maskRowOff = (y - 1) * w;
                var intRowOff = y * stride;
                var prevRowOff = (y - 1) * stride;
                for (var x = 1; x <= w; x++)
                {
                    if (mask[maskRowOff + x - 1]) rowSum++;
                    integral[intRowOff + x] = integral[prevRowOff + x] + rowSum;
                }
            }

            return integral;
        }

        private static int QueryIntegralSum(int[] integral, int w, int x0, int y0, int x1, int y1)
        {
            var stride = w + 1;
            var a = y0 * stride + x0;
            var b = y0 * stride + (x1 + 1);
            var c = (y1 + 1) * stride + x0;
            var d = (y1 + 1) * stride + (x1 + 1);
            return integral[d] - integral[b] - integral[c] + integral[a];
        }

        /// <summary>
        /// Snaps nearly-aligned vertical columns (within 1.2mm) to a shared left XMm line,
        /// and snaps nearly-aligned horizontal row peers (within 0.9mm) to a shared YMm baseline.
        /// Eliminates jagged 0.5-1.0mm visual drift across multi-row industrial labels.
        /// </summary>
        private static int RegularizeColumnAndRowAlignment(LabelTemplate template, double pageW, double pageH)
        {
            var changed = 0;
            var items = template.Elements
                .Where(e => e is TextElement || e is BarcodeElement)
                .ToList();
            if (items.Count < 2) return 0;

            // 1. Vertical column left-edge clustering (tolerance 1.2mm)
            var xVisited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var anchor in items.OrderBy(e => e.XMm))
            {
                if (!xVisited.Add(anchor.Id)) continue;
                var cluster = new List<LabelElement> { anchor };
                foreach (var other in items)
                {
                    if (xVisited.Contains(other.Id)) continue;
                    if (Math.Abs(other.XMm - anchor.XMm) <= 1.2)
                    {
                        cluster.Add(other);
                        xVisited.Add(other.Id);
                    }
                }

                if (cluster.Count >= 2)
                {
                    var textXs = cluster.OfType<TextElement>().Select(t => t.XMm).OrderBy(v => v).ToList();
                    var targetX = textXs.Count > 0
                        ? Math.Round(textXs[textXs.Count / 2], 1)
                        : Math.Round(cluster.OrderBy(e => e.XMm).ElementAt(cluster.Count / 2).XMm, 1);

                    foreach (var el in cluster)
                    {
                        if (Math.Abs(el.XMm - targetX) >= 0.1 && targetX >= 0 && targetX + el.WidthMm <= pageW)
                        {
                            el.XMm = targetX;
                            changed++;
                        }
                    }
                }
            }

            // 2. Horizontal row baseline clustering for side-by-side TextElements (tolerance 0.9mm)
            var texts = items.OfType<TextElement>().OrderBy(t => t.YMm).ToList();
            var yVisited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var anchor in texts)
            {
                if (!yVisited.Add(anchor.Id)) continue;
                var rowCluster = new List<TextElement> { anchor };
                foreach (var other in texts)
                {
                    if (yVisited.Contains(other.Id)) continue;
                    if (Math.Abs(other.YMm - anchor.YMm) <= 0.9 &&
                        (other.XMm >= anchor.XMm + anchor.WidthMm - 0.5 || anchor.XMm >= other.XMm + other.WidthMm - 0.5))
                    {
                        rowCluster.Add(other);
                        yVisited.Add(other.Id);
                    }
                }

                if (rowCluster.Count >= 2)
                {
                    var targetY = Math.Round(rowCluster.Average(t => t.YMm), 1);
                    foreach (var t in rowCluster)
                    {
                        if (Math.Abs(t.YMm - targetY) >= 0.1 && targetY >= 0 && targetY + t.HeightMm <= pageH)
                        {
                            t.YMm = targetY;
                            changed++;
                        }
                    }
                }
            }

            return changed;
        }

        /// <summary>
        /// In 1:1 dot-aligned thermal rendering, a 1D barcode centers its integer-dot bars inside WidthMm:
        /// startX = (drawW - totalBarPx) / 2. If WidthMm has excess slack (e.g. just below 2x module width),
        /// it creates a visible left indent vs the left-aligned text above. Tightening WidthMm to match
        /// the actual 203-DPI integer-dot bar width eliminates this fake indent so bars align crisply.
        /// </summary>
        private static int Tighten1DBarcodeWidthsToEliminateCenteringIndent(
            LabelTemplate template,
            Dictionary<string, string> fieldDefaults)
        {
            const double refDpi = 203.0;
            var encoder = new ZXingBarcodeEncoder();
            var changed = 0;

            foreach (var el in template.Elements)
            {
                if (el is not BarcodeElement bc || bc.Rotation != RotationDegrees.Deg0 || Is2DSymbologyName(bc.Symbology.ToString()))
                {
                    continue;
                }

                var data = ResolveElementDefaultText(bc.Segments, fieldDefaults).Trim();
                if (string.IsNullOrWhiteSpace(data)) continue;

                try
                {
                    var encoded = encoder.Encode(bc.Symbology, data);
                    if (encoded == null || encoded.Is2D || encoded.ModulesWidth <= 0) continue;

                    var moduleCount = encoded.ModulesWidth;
                    var drawW = (int)Math.Round(bc.WidthMm / 25.4 * refDpi);
                    if (drawW < moduleCount) continue;

                    var modulePx = Math.Max(1, drawW / moduleCount);
                    var actualBarPx = moduleCount * modulePx;
                    var actualBarWidthMm = Math.Round((actualBarPx / refDpi) * 25.4 + 0.3, 1);

                    if (bc.WidthMm - actualBarWidthMm > 1.2 && actualBarWidthMm >= 6.0)
                    {
                        bc.WidthMm = actualBarWidthMm;
                        changed++;
                    }
                }
                catch
                {
                    // Skip unencodable placeholder data safely.
                }
            }

            return changed;
        }

        private static bool OverlapsAny(
            List<(string ElementId, double X, double Y, double W, double H)> rects,
            string selfId,
            double x,
            double y,
            double w,
            double h,
            double marginMm)
        {
            foreach (var r in rects)
            {
                if (string.Equals(r.ElementId, selfId, StringComparison.OrdinalIgnoreCase)) continue;
                var sepX = (x + w + marginMm <= r.X) || (r.X + r.W + marginMm <= x);
                var sepY = (y + h + marginMm <= r.Y) || (r.Y + r.H + marginMm <= y);
                if (!sepX && !sepY)
                {
                    return true;
                }
            }

            return false;
        }

        private static Dictionary<string, string> BuildFieldDefaultMap(LabelTemplate template)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in template.Fields)
            {
                var val = !string.IsNullOrWhiteSpace(f.DefaultValue) ? f.DefaultValue : f.DisplayName;
                if (!string.IsNullOrWhiteSpace(f.Id)) map[f.Id] = val;
                if (!string.IsNullOrWhiteSpace(f.SdkFieldName)) map[f.SdkFieldName] = val;
            }

            return map;
        }

        private static string ResolveElementDefaultText(List<DataSegment>? segments, Dictionary<string, string> fieldDefaults)
        {
            if (segments == null || segments.Count == 0) return string.Empty;
            var parts = new List<string>(segments.Count);
            foreach (var seg in segments)
            {
                if (seg.IsFieldReference && !string.IsNullOrWhiteSpace(seg.Value) &&
                    fieldDefaults.TryGetValue(seg.Value, out var val))
                {
                    parts.Add(val);
                }
                else if (!string.IsNullOrEmpty(seg.Value))
                {
                    parts.Add(seg.Value);
                }
            }

            return string.Concat(parts);
        }
    }
}
