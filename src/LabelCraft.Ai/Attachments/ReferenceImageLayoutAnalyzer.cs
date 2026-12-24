using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Ai.Models;
using SkiaSharp;

namespace LabelCraft.Ai.Attachments
{
    public sealed class ReferenceLayoutAnalysisResult
    {
        public byte[]? CroppedPngBytes { get; set; }
        public bool WasAutoCropped { get; set; }
        public int CroppedWidthPx { get; set; }
        public int CroppedHeightPx { get; set; }
        public List<DetectedBarcodeHint> Barcodes { get; set; } = new List<DetectedBarcodeHint>();
        public List<ReferenceLayoutBlockHint> LayoutBlocks { get; set; } = new List<ReferenceLayoutBlockHint>();
    }

    /// <summary>
    /// Local deterministic SkiaSharp + ZXing layout measurement engine (Scheme 1).
    /// 1. Auto-crops outer gray/dotted canvas margins and drop shadows around the white label paper.
    /// 2. Scans barcodes via ZXing and tightens 1D/2D ink bounding boxes in pixel space.
    /// 3. Masks detected barcode boxes and segments non-barcode text blocks via horizontal/vertical projections.
    /// All coordinates are returned as normalized percentages (0..100) relative to the cropped label paper,
    /// so they can be converted into exact millimeter coordinates for any target labelWidthMm x labelHeightMm.
    /// </summary>
    public static class ReferenceImageLayoutAnalyzer
    {
        private const int MaxCroppedEdgePx = 1280;
        private const int MaxLayoutBlocks = 32;

        public static ReferenceLayoutAnalysisResult AnalyzeBytes(byte[]? imageBytes)
        {
            if (imageBytes == null || imageBytes.Length == 0)
            {
                return new ReferenceLayoutAnalysisResult();
            }

            try
            {
                using var bmp = SKBitmap.Decode(imageBytes);
                if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0)
                {
                    return new ReferenceLayoutAnalysisResult();
                }

                return AnalyzeBitmap(bmp);
            }
            catch
            {
                return new ReferenceLayoutAnalysisResult();
            }
        }

        public static ReferenceLayoutAnalysisResult AnalyzeBitmap(SKBitmap source)
        {
            var result = new ReferenceLayoutAnalysisResult();
            if (source == null || source.Width <= 0 || source.Height <= 0)
            {
                return result;
            }

            try
            {
                using var rgba = ToWhiteBackedRgba(source);
                var cropRect = DetectLabelPaperCropRect(rgba);
                var wasCropped = cropRect.Left > 0 || cropRect.Top > 0 || cropRect.Right < rgba.Width || cropRect.Bottom < rgba.Height;

                using var cropped = wasCropped ? CropBitmap(rgba, cropRect) : rgba.Copy();
                using var working = AutoDeskewIfNeeded(cropped, out var deskewedAngle);
                result.WasAutoCropped = wasCropped || Math.Abs(deskewedAngle) >= 0.8;
                result.CroppedWidthPx = working.Width;
                result.CroppedHeightPx = working.Height;
                result.CroppedPngBytes = EncodeScaledPng(working, MaxCroppedEdgePx);

                // Build binary dark-ink mask (true = dark ink pixel)
                var w = working.Width;
                var h = working.Height;
                var mask = BuildDarkInkMask(working);

                // Scan barcodes on the cropped clean paper image
                var rawBarcodes = ReferenceImageBarcodeScanner.ScanBitmap(working);
                var barcodePixelRects = new List<SKRectI>();

                foreach (var bc in rawBarcodes)
                {
                    var refinedRect = RefineBarcodeInkRect(bc, mask, w, h, out var isReliable);
                    bc.HasReliableBounds = isReliable;
                    if (refinedRect.Width > 0 && refinedRect.Height > 0)
                    {
                        bc.XPercent = Math.Round(refinedRect.Left / (double)w * 100.0, 2);
                        bc.YPercent = Math.Round(refinedRect.Top / (double)h * 100.0, 2);
                        bc.WidthPercent = Math.Round(refinedRect.Width / (double)w * 100.0, 2);
                        bc.HeightPercent = Math.Round(refinedRect.Height / (double)h * 100.0, 2);
                    }

                    // Deduplicate again after true outer-bounds recovery so two scanlines on the same 1D barcode merge cleanly,
                    // while two physically distinct adjacent barcodes with identical content remain separate.
                    var dupIdx = ReferenceImageBarcodeScanner.FindSpatialDuplicateIndex(result.Barcodes, bc);
                    if (dupIdx >= 0)
                    {
                        // Prefer the candidate with reliable recovered bounds
                        if (bc.HasReliableBounds && !result.Barcodes[dupIdx].HasReliableBounds)
                        {
                            result.Barcodes[dupIdx] = bc;
                        }
                        continue;
                    }

                    // Drop degenerate scanline duplicates that failed vertical expansion ONLY when they overlap an existing
                    // reliable barcode with the same symbology & content in BOTH X and Y (within a 2% edge tolerance),
                    // so vertically stacked identical-content barcodes at different Y positions are never dropped.
                    if (!bc.HasReliableBounds && result.Barcodes.Any(e =>
                            e.HasReliableBounds &&
                            string.Equals(e.Symbology, bc.Symbology, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(e.DecodedText, bc.DecodedText, StringComparison.OrdinalIgnoreCase) &&
                            Math.Min(e.XPercent + e.WidthPercent, bc.XPercent + bc.WidthPercent) > Math.Max(e.XPercent, bc.XPercent) &&
                            bc.YPercent <= e.YPercent + e.HeightPercent + 2.0 &&
                            bc.YPercent + bc.HeightPercent >= e.YPercent - 2.0))
                    {
                        continue;
                    }

                    if (refinedRect.Width > 0 && refinedRect.Height > 0)
                    {
                        barcodePixelRects.Add(refinedRect);
                    }

                    result.Barcodes.Add(bc);
                }

                // Geometry-based 2D matrix fallback: locate any remaining unscanned dense square matrix block
                // (excluding already-scanned barcode rects), try decoding the tight crop directly, and classify DataMatrix vs QrCode.
                var geom2D = DetectUnscanned2DMatrixByGeometry(working, mask, w, h, barcodePixelRects);
                if (geom2D != null)
                {
                    result.Barcodes.Add(geom2D.Value.Hint);
                    barcodePixelRects.Add(geom2D.Value.Rect);
                }

                // Clear detected barcode areas from dark-ink mask so text projection does not duplicate barcodes
                foreach (var br in barcodePixelRects)
                {
                    var pad = Math.Max(2, (int)Math.Round(Math.Min(w, h) * 0.004));
                    var x0 = Math.Max(0, br.Left - pad);
                    var y0 = Math.Max(0, br.Top - pad);
                    var x1 = Math.Min(w - 1, br.Right + pad);
                    var y1 = Math.Min(h - 1, br.Bottom + pad);
                    for (var y = y0; y <= y1; y++)
                    {
                        var rowOffset = y * w;
                        for (var x = x0; x <= x1; x++)
                        {
                            mask[rowOffset + x] = false;
                        }
                    }
                }

                // Extract non-barcode text/content blocks via horizontal & vertical projection
                result.LayoutBlocks = ExtractTextBlocks(mask, w, h);
            }
            catch
            {
                // Best-effort measurement: never break attachment processing.
            }

            return result;
        }

        /// <summary>
        /// Detects the inner white label paper rectangle when the screenshot has outer gray/dotted canvas margins or drop shadow.
        /// Returns full image bounds if no clear outer margin is detected.
        /// </summary>
        internal static SKRectI DetectLabelPaperCropRect(SKBitmap rgba)
        {
            var w = rgba.Width;
            var h = rgba.Height;
            var full = new SKRectI(0, 0, w, h);
            if (w < 40 || h < 40)
            {
                return full;
            }

            var bytes = rgba.Bytes;
            var stride = w * 4;

            // Sample 4 corners (6x6 each) to check if the image has a non-pure-white outer border (e.g., #F3F6FA drafting board or shadow).
            var cornerWhiteCount = 0;
            var cornerTotal = 0;
            var patch = Math.Min(6, Math.Min(w, h) / 8);
            if (patch < 2) return full;

            int[] startXs = { 0, w - patch };
            int[] startYs = { 0, h - patch };
            foreach (var sy in startYs)
            {
                foreach (var sx in startXs)
                {
                    for (var y = sy; y < sy + patch; y++)
                    {
                        for (var x = sx; x < sx + patch; x++)
                        {
                            var idx = y * stride + x * 4;
                            if (IsPurePaperWhite(bytes[idx], bytes[idx + 1], bytes[idx + 2]))
                            {
                                cornerWhiteCount++;
                            }
                            cornerTotal++;
                        }
                    }
                }
            }

            // If >= 85% of corner pixels are already pure paper white, there is no gray outer canvas to crop.
            if (cornerTotal == 0 || (double)cornerWhiteCount / cornerTotal >= 0.85)
            {
                return full;
            }

            // Count "paper white or dark ink" pixels per row & column.
            // Outer gray canvas / drop-shadow pixels (neither pure white nor dark ink) will score low.
            var rowPaperRatio = new double[h];
            for (var y = 0; y < h; y++)
            {
                var count = 0;
                var rowOff = y * stride;
                for (var x = 0; x < w; x++)
                {
                    var idx = rowOff + x * 4;
                    if (IsPaperOrInk(bytes[idx], bytes[idx + 1], bytes[idx + 2]))
                    {
                        count++;
                    }
                }
                rowPaperRatio[y] = (double)count / w;
            }

            var top = 0;
            while (top < h && rowPaperRatio[top] < 0.50) top++;
            var bottom = h - 1;
            while (bottom > top && rowPaperRatio[bottom] < 0.50) bottom--;

            if (bottom - top < h * 0.45)
            {
                return full;
            }

            var colPaperRatio = new double[w];
            var innerHeight = bottom - top + 1;
            for (var x = 0; x < w; x++)
            {
                var count = 0;
                for (var y = top; y <= bottom; y++)
                {
                    var idx = y * stride + x * 4;
                    if (IsPaperOrInk(bytes[idx], bytes[idx + 1], bytes[idx + 2]))
                    {
                        count++;
                    }
                }
                colPaperRatio[x] = (double)count / innerHeight;
            }

            var left = 0;
            while (left < w && colPaperRatio[left] < 0.50) left++;
            var right = w - 1;
            while (right > left && colPaperRatio[right] < 0.50) right--;

            var cropW = right - left + 1;
            var cropH = bottom - top + 1;
            if (cropW < w * 0.45 || cropH < h * 0.45)
            {
                return full;
            }

            // Only apply crop if it removes a meaningful margin (>= 2% on width or height)
            var removedW = w - cropW;
            var removedH = h - cropH;
            if (removedW < w * 0.02 && removedH < h * 0.02)
            {
                return full;
            }

            // Trim 2px inward when cropping rounded-corner screenshots to eliminate faint corner anti-aliasing artifacts
            var inset = Math.Min(2, Math.Min(cropW, cropH) / 20);
            return new SKRectI(left + inset, top + inset, right + 1 - inset, bottom + 1 - inset);
        }

        private static (DetectedBarcodeHint Hint, SKRectI Rect)? DetectUnscanned2DMatrixByGeometry(
            SKBitmap working,
            bool[] mask,
            int w,
            int h,
            List<SKRectI> existingBarcodeRects)
        {
            if (w < 80 || h < 60) return null;

            // Find dense connected components using 4-connected BFS (with 1px dilation gap tolerance via 3x3 neighborhood)
            var visited = new bool[w * h];
            var candidates = new List<(SKRectI Rect, int InkCount, double FillRatio)>();
            var minSide = Math.Max(22, (int)Math.Round(Math.Min(w, h) * 0.14));
            var maxSide = (int)Math.Round(Math.Min(w, h) * 0.65);

            var queue = new Queue<int>();
            for (var y = 2; y < h - 2; y += 2)
            {
                for (var x = 2; x < w - 2; x += 2)
                {
                    var startIdx = y * w + x;
                    if (!mask[startIdx] || visited[startIdx]) continue;

                    var minX = x;
                    var maxX = x;
                    var minY = y;
                    var maxY = y;
                    var ink = 0;

                    visited[startIdx] = true;
                    queue.Enqueue(startIdx);
                    while (queue.Count > 0)
                    {
                        var cur = queue.Dequeue();
                        var cx = cur % w;
                        var cy = cur / w;
                        ink++;
                        if (cx < minX) minX = cx;
                        if (cx > maxX) maxX = cx;
                        if (cy < minY) minY = cy;
                        if (cy > maxY) maxY = cy;

                        // 2px radius bridges 1-module white gaps inside a 2D barcode so the whole matrix merges into 1 blob
                        var ny0 = Math.Max(0, cy - 2);
                        var ny1 = Math.Min(h - 1, cy + 2);
                        var nx0 = Math.Max(0, cx - 2);
                        var nx1 = Math.Min(w - 1, cx + 2);
                        for (var ny = ny0; ny <= ny1; ny++)
                        {
                            var nOff = ny * w;
                            for (var nx = nx0; nx <= nx1; nx++)
                            {
                                var nIdx = nOff + nx;
                                if (mask[nIdx] && !visited[nIdx])
                                {
                                    visited[nIdx] = true;
                                    queue.Enqueue(nIdx);
                                }
                            }
                        }
                    }

                    var bw = maxX - minX + 1;
                    var bh = maxY - minY + 1;
                    if (bw < minSide || bh < minSide || bw > maxSide || bh > maxSide) continue;

                    var aspect = (double)bw / bh;
                    if (aspect < 0.80 || aspect > 1.25) continue; // 2D square matrix

                    var fill = (double)ink / (bw * bh);
                    if (fill < 0.30 || fill > 0.78) continue; // 2D barcode density is ~40%-65%

                    var rect = new SKRectI(minX, minY, maxX + 1, maxY + 1);
                    if (existingBarcodeRects.Any(r => r.IntersectsWith(rect))) continue;

                    candidates.Add((rect, ink, fill));
                }
            }

            if (candidates.Count == 0) return null;

            // Pick the largest dense square candidate
            var best = candidates.OrderByDescending(c => c.Rect.Width * c.Rect.Height).First().Rect;
            var symbology = Classify2DSymbologyByFinderPattern(mask, w, h, best);
            var decodedText = TryDecodeTight2DCrop(working, best, ref symbology);

            var hint = new DetectedBarcodeHint
            {
                Symbology = symbology,
                DecodedText = decodedText,
                XPercent = Math.Round(best.Left / (double)w * 100.0, 2),
                YPercent = Math.Round(best.Top / (double)h * 100.0, 2),
                WidthPercent = Math.Round(best.Width / (double)w * 100.0, 2),
                HeightPercent = Math.Round(best.Height / (double)h * 100.0, 2),
                HasReliableBounds = true
            };
            return (hint, best);
        }

        private static string TryDecodeTight2DCrop(SKBitmap working, SKRectI rect, ref string symbology)
        {
            try
            {
                const int pad = 8;
                var cropW = rect.Width + pad * 2;
                var cropH = rect.Height + pad * 2;
                using var tight = new SKBitmap(cropW, cropH, SKColorType.Rgba8888, SKAlphaType.Premul);
                using (var c = new SKCanvas(tight))
                {
                    c.Clear(SKColors.White);
                    c.DrawBitmap(working, rect, new SKRect(pad, pad, pad + rect.Width, pad + rect.Height));
                }

                var lum = new ZXing.RGBLuminanceSource(tight.Bytes, tight.Width, tight.Height, ZXing.RGBLuminanceSource.BitmapFormat.RGBA32);
                ZXing.Reader[] readers = { new ZXing.Datamatrix.DataMatrixReader(), new ZXing.QrCode.QRCodeReader() };
                foreach (var pure in new[] { false, true })
                {
                    var hints = new Dictionary<ZXing.DecodeHintType, object>
                    {
                        [ZXing.DecodeHintType.TRY_HARDER] = true
                    };
                    if (pure) hints[ZXing.DecodeHintType.PURE_BARCODE] = true;

                    foreach (var reader in readers)
                    {
                        try
                        {
                            var res = reader.decode(new ZXing.BinaryBitmap(new ZXing.Common.HybridBinarizer(lum)), hints);
                            if (res != null && !string.IsNullOrWhiteSpace(res.Text))
                            {
                                if (res.BarcodeFormat == ZXing.BarcodeFormat.DATA_MATRIX) symbology = "DataMatrix";
                                else if (res.BarcodeFormat == ZXing.BarcodeFormat.QR_CODE) symbology = "QrCode";
                                return res.Text.Trim();
                            }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }

            return string.Empty;
        }

        private static string Classify2DSymbologyByFinderPattern(bool[] mask, int w, int h, SKRectI r)
        {
            // Check DataMatrix solid L-finder: left edge (2px band) and bottom edge (2px band) are predominantly continuous black
            double EdgeDarkRatio(int x0, int y0, int x1, int y1)
            {
                var dark = 0;
                var total = 0;
                for (var y = Math.Max(0, y0); y <= Math.Min(h - 1, y1); y++)
                {
                    var rowOff = y * w;
                    for (var x = Math.Max(0, x0); x <= Math.Min(w - 1, x1); x++)
                    {
                        if (mask[rowOff + x]) dark++;
                        total++;
                    }
                }
                return total > 0 ? (double)dark / total : 0;
            }

            var leftSolid = EdgeDarkRatio(r.Left, r.Top, r.Left + 1, r.Bottom - 1);
            var bottomSolid = EdgeDarkRatio(r.Left, r.Bottom - 2, r.Right - 1, r.Bottom - 1);
            var topEdge = EdgeDarkRatio(r.Left, r.Top, r.Right - 1, r.Top + 1);
            var rightEdge = EdgeDarkRatio(r.Right - 2, r.Top, r.Right - 1, r.Bottom - 1);

            // DataMatrix has 2 adjacent solid dark borders (usually left+bottom, or any 90-degree rotated pair)
            // while the opposite 2 edges are alternating dotted clock tracks (~40-65% dark).
            var solidPairs =
                (leftSolid >= 0.78 && bottomSolid >= 0.78 && topEdge < 0.78 && rightEdge < 0.78) ||
                (leftSolid >= 0.78 && topEdge >= 0.78 && bottomSolid < 0.78 && rightEdge < 0.78) ||
                (rightEdge >= 0.78 && topEdge >= 0.78 && leftSolid < 0.78 && bottomSolid < 0.78) ||
                (rightEdge >= 0.78 && bottomSolid >= 0.78 && leftSolid < 0.78 && topEdge < 0.78);

            if (solidPairs)
            {
                return "DataMatrix";
            }

            // QR code has 3 finder squares at TL, TR, BL (each ~22-30% of side) and NO solid continuous outer border along the entire side
            var cornerSize = Math.Max(6, (int)Math.Round(Math.Min(r.Width, r.Height) * 0.24));
            var tlBorder = EdgeDarkRatio(r.Left, r.Top, r.Left + cornerSize, r.Top + 1) >= 0.70
                           && EdgeDarkRatio(r.Left, r.Top, r.Left + 1, r.Top + cornerSize) >= 0.70;
            var trBorder = EdgeDarkRatio(r.Right - 1 - cornerSize, r.Top, r.Right - 1, r.Top + 1) >= 0.70
                           && EdgeDarkRatio(r.Right - 2, r.Top, r.Right - 1, r.Top + cornerSize) >= 0.70;
            var blBorder = EdgeDarkRatio(r.Left, r.Bottom - 2, r.Left + cornerSize, r.Bottom - 1) >= 0.70
                           && EdgeDarkRatio(r.Left, r.Bottom - 1 - cornerSize, r.Left + 1, r.Bottom - 1) >= 0.70;

            if (tlBorder && trBorder && blBorder && leftSolid < 0.78 && bottomSolid < 0.78)
            {
                return "QrCode";
            }

            return (leftSolid + bottomSolid) >= 1.45 ? "DataMatrix" : "QrCode";
        }

        private static bool IsPurePaperWhite(byte r, byte g, byte b)
        {
            return r >= 249 && g >= 249 && b >= 249;
        }

        private static bool IsPaperOrInk(byte r, byte g, byte b)
        {
            if (r >= 249 && g >= 249 && b >= 249)
            {
                return true;
            }

            var lum = (r * 299 + g * 587 + b * 114) / 1000;
            return lum < 145;
        }

        private static bool[] BuildDarkInkMask(SKBitmap rgba)
        {
            var w = rgba.Width;
            var h = rgba.Height;
            var bytes = rgba.Bytes;
            var total = w * h;
            var lums = new byte[total];
            var hist = new int[256];

            for (var i = 0; i < total; i++)
            {
                var idx = i * 4;
                var lum = (byte)((bytes[idx] * 299 + bytes[idx + 1] * 587 + bytes[idx + 2] * 114) / 1000);
                lums[i] = lum;
                hist[lum]++;
            }

            // Adaptive Otsu threshold handles dim/unevenly-lit camera photos while staying crisp on clean screenshots
            var threshold = ComputeOtsuThreshold(hist, total);
            threshold = Math.Clamp(threshold, 95, 195);

            var mask = new bool[total];
            for (var i = 0; i < total; i++)
            {
                mask[i] = lums[i] < threshold;
            }

            return mask;
        }

        private static int ComputeOtsuThreshold(int[] hist, int total)
        {
            if (total <= 0) return 165;
            double sum = 0;
            for (var t = 0; t < 256; t++) sum += t * hist[t];

            double sumB = 0;
            var wB = 0;
            var maxVar = -1.0;
            var bestT = 165;

            for (var t = 0; t < 256; t++)
            {
                wB += hist[t];
                if (wB == 0) continue;
                var wF = total - wB;
                if (wF == 0) break;

                sumB += t * hist[t];
                var mB = sumB / wB;
                var mF = (sum - sumB) / wF;
                var betweenVar = (double)wB * wF * (mB - mF) * (mB - mF);
                if (betweenVar > maxVar)
                {
                    maxVar = betweenVar;
                    bestT = t;
                }
            }

            return bestT;
        }

        /// <summary>
        /// Automatically detects and corrects small tilt/skew angles (-8°..+8°) on photographed/scanned labels
        /// using horizontal projection profile variance maximization.
        /// </summary>
        private static SKBitmap AutoDeskewIfNeeded(SKBitmap source, out double appliedAngleDeg)
        {
            appliedAngleDeg = 0;
            if (source.Width < 120 || source.Height < 80)
            {
                return source.Copy();
            }

            // Downscale for fast angle search (< 10ms)
            const int probeMaxW = 240;
            var scale = source.Width > probeMaxW ? (double)probeMaxW / source.Width : 1.0;
            var pw = Math.Max(40, (int)Math.Round(source.Width * scale));
            var ph = Math.Max(30, (int)Math.Round(source.Height * scale));

            using var probe = source.Resize(new SKImageInfo(pw, ph, SKColorType.Rgba8888, SKAlphaType.Premul), SKFilterQuality.Medium)
                              ?? source.Copy();
            var mask = BuildDarkInkMask(probe);

            // Collect dark ink coordinates (subsampled for speed)
            var xs = new List<float>(pw * ph / 8);
            var ys = new List<float>(pw * ph / 8);
            var cx = pw * 0.5f;
            var cy = ph * 0.5f;
            for (var y = 0; y < ph; y++)
            {
                var rowOff = y * pw;
                for (var x = 0; x < pw; x++)
                {
                    if (mask[rowOff + x])
                    {
                        xs.Add(x - cx);
                        ys.Add(y - cy);
                    }
                }
            }

            if (xs.Count < 40)
            {
                return source.Copy();
            }

            double EvalAngleVariance(double deg)
            {
                var rad = deg * Math.PI / 180.0;
                var sin = (float)Math.Sin(rad);
                var cos = (float)Math.Cos(rad);
                var bins = new int[ph + 4];
                for (var i = 0; i < xs.Count; i++)
                {
                    var ry = (int)Math.Round(xs[i] * sin + ys[i] * cos + cy);
                    if (ry >= 0 && ry < ph) bins[ry]++;
                }

                double sumSq = 0;
                for (var i = 0; i < ph; i++) sumSq += (double)bins[i] * bins[i];
                return sumSq;
            }

            var zeroScore = EvalAngleVariance(0.0);
            var bestAngle = 0.0;
            var bestScore = zeroScore;

            for (var deg = -8.0; deg <= 8.0; deg += 0.5)
            {
                if (Math.Abs(deg) < 0.01) continue;
                var sc = EvalAngleVariance(deg);
                if (sc > bestScore)
                {
                    bestScore = sc;
                    bestAngle = deg;
                }
            }

            // Only apply rotation if tilt is noticeable (>= 1.0 deg) and improves horizontal line sharpness by >= 18%
            if (Math.Abs(bestAngle) < 1.0 || bestScore < zeroScore * 1.18)
            {
                return source.Copy();
            }

            appliedAngleDeg = bestAngle;
            var rotated = new SKBitmap(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(rotated);
            canvas.Clear(SKColors.White);
            canvas.Translate(source.Width / 2f, source.Height / 2f);
            canvas.RotateDegrees((float)bestAngle);
            canvas.Translate(-source.Width / 2f, -source.Height / 2f);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.High };
            canvas.DrawBitmap(source, 0, 0, paint);
            return rotated;
        }

        private static SKRectI RefineBarcodeInkRect(DetectedBarcodeHint bc, bool[] mask, int w, int h, out bool isReliable)
        {
            isReliable = false;
            if (bc.WidthPercent <= 0 || bc.HeightPercent <= 0)
            {
                return SKRectI.Empty;
            }

            var rx0 = Math.Clamp((int)Math.Floor(bc.XPercent / 100.0 * w), 0, w - 1);
            var ry0 = Math.Clamp((int)Math.Floor(bc.YPercent / 100.0 * h), 0, h - 1);
            var rx1 = Math.Clamp((int)Math.Ceiling((bc.XPercent + bc.WidthPercent) / 100.0 * w), rx0 + 1, w);
            var ry1 = Math.Clamp((int)Math.Ceiling((bc.YPercent + bc.HeightPercent) / 100.0 * h), ry0 + 1, h);

            var is2D = string.Equals(bc.Symbology, "DataMatrix", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(bc.Symbology, "QrCode", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(bc.Symbology, "Aztec", StringComparison.OrdinalIgnoreCase)
                       || string.Equals(bc.Symbology, "Pdf417", StringComparison.OrdinalIgnoreCase);

            if (is2D)
            {
                // ZXing ResultPoints for QR/Aztec/DataMatrix are feature points (e.g., QR finder-pattern centers,
                // ~3.5 modules inset from the outer border). Grow connected dark modules outward via 2px-radius BFS
                // from all dark pixels inside the ResultPoints region, stopping naturally at the surrounding quiet zone.
                var seedW = Math.Max(1, rx1 - rx0);
                var seedH = Math.Max(1, ry1 - ry0);
                var maxExpand = Math.Max(16, (int)Math.Round(Math.Max(seedW, seedH) * 0.65));
                var limX0 = Math.Max(0, rx0 - maxExpand);
                var limY0 = Math.Max(0, ry0 - maxExpand);
                var limX1 = Math.Min(w - 1, rx1 + maxExpand);
                var limY1 = Math.Min(h - 1, ry1 + maxExpand);

                var visited = new bool[w * h];
                var queue = new Queue<int>();
                var minX = w;
                var maxX = -1;
                var minY = h;
                var maxY = -1;
                var inkCount = 0;

                // Seed from dark pixels inside the feature-point bounding box (slightly padded by 2px)
                var seedX0 = Math.Max(limX0, rx0 - 2);
                var seedY0 = Math.Max(limY0, ry0 - 2);
                var seedX1 = Math.Min(limX1, rx1 + 2);
                var seedY1 = Math.Min(limY1, ry1 + 2);
                for (var y = seedY0; y <= seedY1; y++)
                {
                    var rowOff = y * w;
                    for (var x = seedX0; x <= seedX1; x++)
                    {
                        var idx = rowOff + x;
                        if (mask[idx] && !visited[idx])
                        {
                            visited[idx] = true;
                            queue.Enqueue(idx);
                        }
                    }
                }

                // Bridge up to 2px white gaps between adjacent modules (smaller than typical quiet zone >= 4px)
                var bridgeRadius = Math.Clamp((int)Math.Round(Math.Max(seedW, seedH) / 28.0), 1, 3);
                while (queue.Count > 0)
                {
                    var cur = queue.Dequeue();
                    var cx = cur % w;
                    var cy = cur / w;
                    inkCount++;
                    if (cx < minX) minX = cx;
                    if (cx > maxX) maxX = cx;
                    if (cy < minY) minY = cy;
                    if (cy > maxY) maxY = cy;

                    var ny0 = Math.Max(limY0, cy - bridgeRadius);
                    var ny1 = Math.Min(limY1, cy + bridgeRadius);
                    var nx0 = Math.Max(limX0, cx - bridgeRadius);
                    var nx1 = Math.Min(limX1, cx + bridgeRadius);
                    for (var ny = ny0; ny <= ny1; ny++)
                    {
                        var nOff = ny * w;
                        for (var nx = nx0; nx <= nx1; nx++)
                        {
                            var nIdx = nOff + nx;
                            if (mask[nIdx] && !visited[nIdx])
                            {
                                visited[nIdx] = true;
                                queue.Enqueue(nIdx);
                            }
                        }
                    }
                }

                if (maxX >= minX && maxY >= minY)
                {
                    var bw = maxX - minX + 1;
                    var bh = maxY - minY + 1;
                    var isPdf417 = string.Equals(bc.Symbology, "Pdf417", StringComparison.OrdinalIgnoreCase);
                    var aspect = (double)bw / Math.Max(1, bh);
                    var fill = (double)inkCount / (bw * bh);

                    // Validate recovered outer bounds: square 2D codes should have aspect ~0.75..1.35 and density ~0.25..0.82
                    var validShape = isPdf417
                        ? (bw >= 20 && bh >= 8 && aspect >= 1.2 && fill >= 0.20)
                        : (bw >= 16 && bh >= 16 && aspect >= 0.75 && aspect <= 1.35 && fill >= 0.22 && fill <= 0.85);

                    isReliable = validShape && bw >= seedW && bh >= seedH;
                    return new SKRectI(minX, minY, maxX + 1, maxY + 1);
                }

                isReliable = false;
                return new SKRectI(rx0, ry0, rx1, ry1);
            }
            else
            {
                // 1D barcode: ZXing ResultPoints usually lie on a single horizontal scanline (height ~1px).
                // Expand vertically upward and downward while rows have dense barcode bars inside [rx0, rx1].
                var x0 = Math.Max(0, rx0 - 2);
                var x1 = Math.Min(w - 1, rx1 + 2);
                var spanW = Math.Max(1, x1 - x0 + 1);
                var midY = Math.Clamp((ry0 + ry1) / 2, 0, h - 1);

                // Count ink density in a row within [x0, x1]; barcode bars typically have >= 15% dark pixels and >= 6 vertical transitions.
                bool IsBarcodeBarRow(int y)
                {
                    if (y < 0 || y >= h) return false;
                    var rowOff = y * w;
                    var dark = 0;
                    var transitions = 0;
                    var prev = false;
                    for (var x = x0; x <= x1; x++)
                    {
                        var cur = mask[rowOff + x];
                        if (cur) dark++;
                        if (x > x0 && cur != prev) transitions++;
                        prev = cur;
                    }

                    return dark >= Math.Max(4, spanW * 0.12) && transitions >= 6;
                }

                var topY = midY;
                var blankRun = 0;
                for (var y = midY; y >= 0; y--)
                {
                    if (IsBarcodeBarRow(y))
                    {
                        topY = y;
                        blankRun = 0;
                    }
                    else
                    {
                        blankRun++;
                        if (blankRun >= 2) break;
                    }
                }

                var botY = midY;
                blankRun = 0;
                for (var y = midY; y < h; y++)
                {
                    if (IsBarcodeBarRow(y))
                    {
                        botY = y;
                        blankRun = 0;
                    }
                    else
                    {
                        blankRun++;
                        if (blankRun >= 2) break;
                    }
                }

                // Tighten left/right inside [topY, botY]
                var minX = x1;
                var maxX = x0;
                var found = false;
                for (var y = topY; y <= botY; y++)
                {
                    var rowOff = y * w;
                    for (var x = x0; x <= x1; x++)
                    {
                        if (mask[rowOff + x])
                        {
                            found = true;
                            if (x < minX) minX = x;
                            if (x > maxX) maxX = x;
                        }
                    }
                }

                var barH = botY - topY + 1;
                var barW = maxX - minX + 1;
                isReliable = found && barH >= 6 && barW >= 12;
                return found && botY > topY
                    ? new SKRectI(minX, topY, maxX + 1, botY + 1)
                    : new SKRectI(rx0, ry0, rx1, ry1);
            }
        }

        private static List<ReferenceLayoutBlockHint> ExtractTextBlocks(bool[] mask, int w, int h)
        {
            var blocks = new List<ReferenceLayoutBlockHint>();
            if (w < 16 || h < 16) return blocks;

            // 1. Horizontal projection -> find ink bands (rows)
            var rowDarkCounts = new int[h];
            for (var y = 0; y < h; y++)
            {
                var count = 0;
                var rowOff = y * w;
                for (var x = 0; x < w; x++)
                {
                    if (mask[rowOff + x]) count++;
                }
                rowDarkCounts[y] = count;
            }

            var rawBands = new List<(int Top, int Bottom)>();
            var minRowInk = Math.Max(2, w / 400);
            var inBand = false;
            var bandTop = 0;
            for (var y = 0; y < h; y++)
            {
                if (rowDarkCounts[y] >= minRowInk)
                {
                    if (!inBand)
                    {
                        inBand = true;
                        bandTop = y;
                    }
                }
                else if (inBand)
                {
                    rawBands.Add((bandTop, y - 1));
                    inBand = false;
                }
            }
            if (inBand) rawBands.Add((bandTop, h - 1));

            // Merge very close bands (e.g., accents/dots on 'i'/'j' or split Chinese strokes)
            var mergeGapY = Math.Max(2, (int)Math.Round(h * 0.008));
            var bands = new List<(int Top, int Bottom)>();
            foreach (var b in rawBands)
            {
                if (bands.Count > 0 && b.Top - bands[^1].Bottom <= mergeGapY)
                {
                    bands[^1] = (bands[^1].Top, b.Bottom);
                }
                else
                {
                    bands.Add(b);
                }
            }

            // 2. For each horizontal band, project vertically and split by wide horizontal gaps
            foreach (var band in bands)
            {
                var bandH = band.Bottom - band.Top + 1;
                if (bandH < Math.Max(4, h * 0.012)) continue; // skip tiny 1-3px noise/divider hairlines

                var colHasInk = new bool[w];
                for (var x = 0; x < w; x++)
                {
                    for (var y = band.Top; y <= band.Bottom; y++)
                    {
                        if (mask[y * w + x])
                        {
                            colHasInk[x] = true;
                            break;
                        }
                    }
                }

                var splitGapX = Math.Max((int)Math.Round(bandH * 1.45), (int)Math.Round(w * 0.035));
                var xSegments = new List<(int Left, int Right)>();
                var segStart = -1;
                var lastInkX = -1;

                for (var x = 0; x < w; x++)
                {
                    if (colHasInk[x])
                    {
                        if (segStart < 0)
                        {
                            segStart = x;
                        }
                        lastInkX = x;
                    }
                    else if (segStart >= 0 && x - lastInkX > splitGapX)
                    {
                        xSegments.Add((segStart, lastInkX));
                        segStart = -1;
                        lastInkX = -1;
                    }
                }
                if (segStart >= 0 && lastInkX >= segStart)
                {
                    xSegments.Add((segStart, lastInkX));
                }

                // Tighten each segment vertically and record
                foreach (var seg in xSegments)
                {
                    var segW = seg.Right - seg.Left + 1;
                    if (segW < Math.Max(4, w * 0.01)) continue;

                    var minY = band.Bottom;
                    var maxY = band.Top;
                    var darkPixels = 0;
                    for (var y = band.Top; y <= band.Bottom; y++)
                    {
                        var rowOff = y * w;
                        for (var x = seg.Left; x <= seg.Right; x++)
                        {
                            if (mask[rowOff + x])
                            {
                                darkPixels++;
                                if (y < minY) minY = y;
                                if (y > maxY) maxY = y;
                            }
                        }
                    }

                    var tightH = maxY - minY + 1;
                    if (darkPixels < 8 || tightH < 4) continue;

                    blocks.Add(new ReferenceLayoutBlockHint
                    {
                        Kind = "TextBlock",
                        XPercent = Math.Round(seg.Left / (double)w * 100.0, 2),
                        YPercent = Math.Round(minY / (double)h * 100.0, 2),
                        WidthPercent = Math.Round(segW / (double)w * 100.0, 2),
                        HeightPercent = Math.Round(tightH / (double)h * 100.0, 2)
                    });
                }
            }

            return blocks
                .OrderBy(b => b.YPercent)
                .ThenBy(b => b.XPercent)
                .Take(MaxLayoutBlocks)
                .ToList();
        }

        private static SKBitmap ToWhiteBackedRgba(SKBitmap source)
        {
            var rgba = new SKBitmap(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(rgba);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(source, 0, 0);
            return rgba;
        }

        private static SKBitmap CropBitmap(SKBitmap source, SKRectI rect)
        {
            var cropped = new SKBitmap(rect.Width, rect.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(cropped);
            canvas.Clear(SKColors.White);
            canvas.DrawBitmap(source, rect, new SKRect(0, 0, rect.Width, rect.Height));
            return cropped;
        }

        private static byte[] EncodeScaledPng(SKBitmap bitmap, int maxEdge)
        {
            var largest = Math.Max(bitmap.Width, bitmap.Height);
            if (largest <= maxEdge)
            {
                using var img = SKImage.FromBitmap(bitmap);
                using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                return data.ToArray();
            }

            var scale = (double)maxEdge / largest;
            var targetW = Math.Max(1, (int)Math.Round(bitmap.Width * scale));
            var targetH = Math.Max(1, (int)Math.Round(bitmap.Height * scale));
            using var resized = bitmap.Resize(new SKImageInfo(targetW, targetH, SKColorType.Rgba8888, SKAlphaType.Premul), SKFilterQuality.High);
            using var imgResized = SKImage.FromBitmap(resized ?? bitmap);
            using var dataResized = imgResized.Encode(SKEncodedImageFormat.Png, 100);
            return dataResized.ToArray();
        }
    }
}
