using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Ai.Models;
using SkiaSharp;
using ZXing;
using ZXing.Aztec;
using ZXing.Common;
using ZXing.Datamatrix;
using ZXing.Multi;
using ZXing.PDF417;
using ZXing.QrCode;

namespace LabelCraft.Ai.Attachments
{
    /// <summary>
    /// Deterministic local barcode/2D-code pre-scanner using ZXing.Net + SkiaSharp.
    /// Extracts exact symbology (e.g., DataMatrix vs QrCode vs Code128), decoded text,
    /// and normalized bounding box coordinates from reference images or embedded PDF/Word images.
    /// </summary>
    internal static class ReferenceImageBarcodeScanner
    {
        private static readonly List<BarcodeFormat> SupportedFormats = new List<BarcodeFormat>
        {
            BarcodeFormat.DATA_MATRIX,
            BarcodeFormat.QR_CODE,
            BarcodeFormat.CODE_128,
            BarcodeFormat.CODE_39,
            BarcodeFormat.EAN_13,
            BarcodeFormat.EAN_8,
            BarcodeFormat.UPC_A,
            BarcodeFormat.UPC_E,
            BarcodeFormat.ITF,
            BarcodeFormat.PDF_417,
            BarcodeFormat.AZTEC
        };

        public static List<DetectedBarcodeHint> ScanBytes(byte[]? imageBytes)
        {
            if (imageBytes == null || imageBytes.Length == 0)
            {
                return new List<DetectedBarcodeHint>();
            }

            try
            {
                using var bmp = SKBitmap.Decode(imageBytes);
                if (bmp == null || bmp.Width <= 0 || bmp.Height <= 0)
                {
                    return new List<DetectedBarcodeHint>();
                }

                return ScanBitmap(bmp);
            }
            catch
            {
                return new List<DetectedBarcodeHint>();
            }
        }

        public static List<DetectedBarcodeHint> ScanBitmap(SKBitmap bitmap)
        {
            var results = new List<DetectedBarcodeHint>();
            if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return results;
            }

            try
            {
                var luminance = CreateLuminanceSource(bitmap);
                var hints = new Dictionary<DecodeHintType, object>
                {
                    [DecodeHintType.TRY_HARDER] = true,
                    [DecodeHintType.POSSIBLE_FORMATS] = SupportedFormats
                };

                var found = new List<(Result Res, double OffsetX, double OffsetY, double Scale)>();

                // 1. Multi-barcode pass (finds multiple 1D + 2D barcodes on a single label image)
                try
                {
                    var multiReader = new GenericMultipleBarcodeReader(new MultiFormatReader());
                    var binarizer = new HybridBinarizer(luminance);
                    var binaryBitmap = new BinaryBitmap(binarizer);
                    var multiResults = multiReader.decodeMultiple(binaryBitmap, hints);
                    if (multiResults != null)
                    {
                        foreach (var r in multiResults.Where(r => r != null))
                        {
                            found.Add((r, 0, 0, 1.0));
                        }
                    }
                }
                catch
                {
                    // Fallback passes below.
                }

                // 2. Dedicated 2D full-image passes (DataMatrix / QR / Aztec / PDF417)
                TryDedicated2DDecode(luminance, 0, 0, 1.0, found);

                // 3. Upscaled 2x/3x + binarized passes for low-resolution screenshots (e.g. 400x260px)
                if (bitmap.Width >= 60 && bitmap.Height >= 40 && bitmap.Width <= 1400 && bitmap.Height <= 1400)
                {
                    var scale = Math.Max(bitmap.Width, bitmap.Height) < 600 ? 3.0 : 2.0;
                    using var upscaled = CropAndUpscale(bitmap, new SKRectI(0, 0, bitmap.Width, bitmap.Height), scale, padWhitePx: 16);
                    var upLum = CreateLuminanceSource(upscaled);
                    try
                    {
                        var multiUp = new GenericMultipleBarcodeReader(new MultiFormatReader())
                            .decodeMultiple(new BinaryBitmap(new HybridBinarizer(upLum)), hints);
                        if (multiUp != null)
                        {
                            foreach (var r in multiUp.Where(r => r != null))
                            {
                                found.Add((r, -16.0 / scale, -16.0 / scale, scale));
                            }
                        }
                    }
                    catch
                    {
                    }

                    TryDedicated2DDecode(upLum, -16.0 / scale, -16.0 / scale, scale, found);

                    // Also try sharpened high-contrast thresholded bitmap (helps anti-aliased 1-2px bars/modules)
                    using var sharpened = CreateSharpenedThresholdBitmap(upscaled, threshold: 155);
                    var sharpLum = CreateLuminanceSource(sharpened);
                    try
                    {
                        var multiSharp = new GenericMultipleBarcodeReader(new MultiFormatReader())
                            .decodeMultiple(new BinaryBitmap(new HybridBinarizer(sharpLum)), hints);
                        if (multiSharp != null)
                        {
                            foreach (var r in multiSharp.Where(r => r != null))
                            {
                                found.Add((r, -16.0 / scale, -16.0 / scale, scale));
                            }
                        }
                    }
                    catch
                    {
                    }

                    TryDedicated2DDecode(sharpLum, -16.0 / scale, -16.0 / scale, scale, found);
                }

                // 4. Exhaustive 4-quadrant 3x scan with white quiet-zone padding so multiple 2D codes
                //    (e.g. QR + DataMatrix or two separate DataMatrix codes) are never missed by early exit.
                if (bitmap.Width >= 60 && bitmap.Height >= 40)
                {
                    var w = bitmap.Width;
                    var h = bitmap.Height;
                    var halfW = w / 2;
                    var halfH = h / 2;
                    var padX = Math.Max(8, w / 8);
                    var padY = Math.Max(8, h / 8);

                    var regions = new[]
                    {
                        new SKRectI(0, 0, Math.Min(w, halfW + padX), Math.Min(h, halfH + padY)),
                        new SKRectI(Math.Max(0, halfW - padX), 0, w, Math.Min(h, halfH + padY)),
                        new SKRectI(0, Math.Max(0, halfH - padY), Math.Min(w, halfW + padX), h),
                        new SKRectI(Math.Max(0, halfW - padX), Math.Max(0, halfH - padY), w, h)
                    };

                    foreach (var rect in regions)
                    {
                        if (rect.Width < 24 || rect.Height < 24) continue;
                        const int padWhite = 16;

                        // Pass A: 1x native resolution with white quiet-zone padding
                        using (var subNative = CropAndUpscale(bitmap, rect, 1.0, padWhite))
                        {
                            TryDedicated2DDecode(CreateLuminanceSource(subNative), rect.Left - padWhite, rect.Top - padWhite, 1.0, found);
                        }

                        // Pass B & C: always run 3x upscaled + sharpened threshold without early exit
                        // so a second smaller/blurrier 2D code in the same quadrant is never skipped.
                        const double upscale = 3.0;
                        const int padWhiteUp = 20;
                        using var sub = CropAndUpscale(bitmap, rect, upscale, padWhiteUp);
                        TryDedicated2DDecode(CreateLuminanceSource(sub), rect.Left - padWhiteUp / upscale, rect.Top - padWhiteUp / upscale, upscale, found);
                        using var subSharp = CreateSharpenedThresholdBitmap(sub, threshold: 155);
                        TryDedicated2DDecode(CreateLuminanceSource(subSharp), rect.Left - padWhiteUp / upscale, rect.Top - padWhiteUp / upscale, upscale, found);
                    }

                    // 4b. Horizontal strips (top / middle / bottom) 1D pass: GenericMultipleBarcodeReader deduplicates by text
                    //     internally, so vertically stacked identical-content 1D barcodes need independent strip decoding.
                    var stripH = Math.Max(20, h / 3);
                    var stripOverlap = Math.Max(6, h / 12);
                    var strips = new[]
                    {
                        new SKRectI(0, 0, w, Math.Min(h, stripH + stripOverlap)),
                        new SKRectI(0, Math.Max(0, stripH - stripOverlap), w, Math.Min(h, stripH * 2 + stripOverlap)),
                        new SKRectI(0, Math.Max(0, stripH * 2 - stripOverlap), w, h)
                    };
                    foreach (var sRect in strips)
                    {
                        if (sRect.Height < 16) continue;
                        try
                        {
                            using var stripBmp = CropAndUpscale(bitmap, sRect, 1.0, padWhitePx: 0);
                            var sLum = CreateLuminanceSource(stripBmp);
                            var sRes = new MultiFormatReader().decode(new BinaryBitmap(new HybridBinarizer(sLum)), hints);
                            if (sRes != null)
                            {
                                found.Add((sRes, sRect.Left, sRect.Top, 1.0));
                            }
                        }
                        catch
                        {
                        }
                    }
                }

                // 5. Single-barcode fallback if nothing found at all
                if (found.Count == 0)
                {
                    try
                    {
                        var singleReader = new MultiFormatReader();
                        var binarizer = new HybridBinarizer(luminance);
                        var binaryBitmap = new BinaryBitmap(binarizer);
                        var single = singleReader.decode(binaryBitmap, hints);
                        if (single != null)
                        {
                            found.Add((single, 0, 0, 1.0));
                        }
                    }
                    catch
                    {
                    }
                }

                // Spatial + content deduplication: keep two separate physical barcodes even when they share identical symbology and text.
                foreach (var (res, offX, offY, scale) in found)
                {
                    var text = (res.Text ?? string.Empty).Trim();
                    var symbology = MapBarcodeFormat(res.BarcodeFormat, text);
                    if (string.IsNullOrEmpty(symbology))
                    {
                        continue;
                    }
                    var hint = new DetectedBarcodeHint
                    {
                        Symbology = symbology,
                        DecodedText = text,
                        HasReliableBounds = false
                    };

                    if (res.ResultPoints != null && res.ResultPoints.Length > 0)
                    {
                        var xs = res.ResultPoints.Where(p => p != null).Select(p => offX + p.X / scale).ToList();
                        var ys = res.ResultPoints.Where(p => p != null).Select(p => offY + p.Y / scale).ToList();
                        if (xs.Count > 0 && ys.Count > 0)
                        {
                            var minX = Math.Max(0, xs.Min());
                            var maxX = Math.Min(bitmap.Width, xs.Max());
                            var minY = Math.Max(0, ys.Min());
                            var maxY = Math.Min(bitmap.Height, ys.Max());
                            hint.XPercent = Math.Round(minX / bitmap.Width * 100.0, 2);
                            hint.YPercent = Math.Round(minY / bitmap.Height * 100.0, 2);
                            hint.WidthPercent = Math.Round(Math.Max(1.0, (maxX - minX) / bitmap.Width * 100.0), 2);
                            hint.HeightPercent = Math.Round(Math.Max(1.0, (maxY - minY) / bitmap.Height * 100.0), 2);
                        }
                    }

                    var duplicateIdx = FindSpatialDuplicateIndex(results, hint);
                    if (duplicateIdx >= 0)
                    {
                        // Keep the candidate with larger feature-point coverage if same physical entity was scanned multiple times
                        var existing = results[duplicateIdx];
                        if (hint.WidthPercent * hint.HeightPercent > existing.WidthPercent * existing.HeightPercent)
                        {
                            results[duplicateIdx] = hint;
                        }
                        continue;
                    }

                    results.Add(hint);
                }
            }
            catch
            {
                // Best-effort pre-scan: never fail attachment processing on scanner error.
            }

            return results;
        }

        internal static int FindSpatialDuplicateIndex(List<DetectedBarcodeHint> existing, DetectedBarcodeHint candidate)
        {
            var cX1 = candidate.XPercent;
            var cY1 = candidate.YPercent;
            var cX2 = cX1 + candidate.WidthPercent;
            var cY2 = cY1 + candidate.HeightPercent;
            var cCx = (cX1 + cX2) * 0.5;
            var cCy = (cY1 + cY2) * 0.5;

            for (var i = 0; i < existing.Count; i++)
            {
                var e = existing[i];
                if (!string.Equals(e.Symbology, candidate.Symbology, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!string.Equals(e.DecodedText, candidate.DecodedText, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                // If neither has coordinates, fall back to text dedup
                if ((e.WidthPercent <= 0 && e.HeightPercent <= 0) || (candidate.WidthPercent <= 0 && candidate.HeightPercent <= 0))
                {
                    return i;
                }

                var eX1 = e.XPercent;
                var eY1 = e.YPercent;
                var eX2 = eX1 + e.WidthPercent;
                var eY2 = eY1 + e.HeightPercent;
                var eCx = (eX1 + eX2) * 0.5;
                var eCy = (eY1 + eY2) * 0.5;

                // Pure geometric overlap deduplication (no fixed % center-distance cutoff that could merge adjacent small barcodes):
                // Same physical barcode iff their bounding boxes overlap significantly (IoU >= 0.30 or containment >= 0.60)
                // or one's center lies strictly inside the other's bounding box.
                var centerInside =
                    (cCx >= eX1 && cCx <= eX2 && cCy >= eY1 && cCy <= eY2) ||
                    (eCx >= cX1 && eCx <= cX2 && eCy >= cY1 && eCy <= cY2);
                if (centerInside)
                {
                    return i;
                }

                var interW = Math.Max(0, Math.Min(cX2, eX2) - Math.Max(cX1, eX1));
                var interH = Math.Max(0, Math.Min(cY2, eY2) - Math.Max(cY1, eY1));
                var interArea = interW * interH;
                if (interArea > 0)
                {
                    var areaC = candidate.WidthPercent * candidate.HeightPercent;
                    var areaE = e.WidthPercent * e.HeightPercent;
                    var union = areaC + areaE - interArea;
                    if (union > 0 && (interArea / union >= 0.30 || interArea / Math.Min(areaC, areaE) >= 0.60))
                    {
                        return i;
                    }
                }
            }

            return -1;
        }

        private static void TryDedicated2DDecode(
            RGBLuminanceSource luminance,
            double offsetX,
            double offsetY,
            double scale,
            List<(Result Res, double OffsetX, double OffsetY, double Scale)> found)
        {
            var tryHarderHints = new Dictionary<DecodeHintType, object>
            {
                [DecodeHintType.TRY_HARDER] = true
            };

            // Try all major 2D symbologies (DataMatrix, QR, Aztec, PDF417) with both Hybrid and Global binarizers
            Reader[] readers =
            {
                new DataMatrixReader(),
                new QRCodeReader(),
                new AztecReader(),
                new PDF417Reader()
            };

            foreach (var reader in readers)
            {
                foreach (var useGlobal in new[] { false, true })
                {
                    try
                    {
                        Binarizer binarizer = useGlobal ? new GlobalHistogramBinarizer(luminance) : new HybridBinarizer(luminance);
                        var res = reader.decode(new BinaryBitmap(binarizer), tryHarderHints);
                        if (res != null)
                        {
                            found.Add((res, offsetX, offsetY, scale));
                            break;
                        }
                    }
                    catch
                    {
                    }
                }
            }
        }

        private static SKBitmap CropAndUpscale(SKBitmap source, SKRectI rect, double scale, int padWhitePx = 0)
        {
            var outW = Math.Max(1, (int)Math.Round(rect.Width * scale)) + padWhitePx * 2;
            var outH = Math.Max(1, (int)Math.Round(rect.Height * scale)) + padWhitePx * 2;
            var dst = new SKBitmap(outW, outH, SKColorType.Rgba8888, SKAlphaType.Premul);
            using var canvas = new SKCanvas(dst);
            canvas.Clear(SKColors.White);
            using var paint = new SKPaint { FilterQuality = SKFilterQuality.Medium };
            canvas.DrawBitmap(source, rect, new SKRect(padWhitePx, padWhitePx, outW - padWhitePx, outH - padWhitePx), paint);
            return dst;
        }

        private static SKBitmap CreateSharpenedThresholdBitmap(SKBitmap source, int threshold)
        {
            var w = source.Width;
            var h = source.Height;
            var dst = new SKBitmap(w, h, SKColorType.Rgba8888, SKAlphaType.Premul);
            var srcBytes = source.Bytes;
            var dstBytes = new byte[srcBytes.Length];
            for (var i = 0; i < w * h; i++)
            {
                var idx = i * 4;
                var lum = (srcBytes[idx] * 299 + srcBytes[idx + 1] * 587 + srcBytes[idx + 2] * 114) / 1000;
                var v = lum < threshold ? (byte)0 : (byte)255;
                dstBytes[idx] = v;
                dstBytes[idx + 1] = v;
                dstBytes[idx + 2] = v;
                dstBytes[idx + 3] = 255;
            }

            System.Runtime.InteropServices.Marshal.Copy(dstBytes, 0, dst.GetPixels(), dstBytes.Length);
            return dst;
        }

        private static RGBLuminanceSource CreateLuminanceSource(SKBitmap source)
        {
            using var rgba = new SKBitmap(source.Width, source.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(rgba))
            {
                canvas.Clear(SKColors.White);
                canvas.DrawBitmap(source, 0, 0);
            }

            var pixels = rgba.Bytes;
            return new RGBLuminanceSource(pixels, rgba.Width, rgba.Height, RGBLuminanceSource.BitmapFormat.RGBA32);
        }

        private static string MapBarcodeFormat(BarcodeFormat format, string decodedText)
        {
            return format switch
            {
                BarcodeFormat.DATA_MATRIX => "DataMatrix",
                BarcodeFormat.QR_CODE => "QrCode",
                BarcodeFormat.CODE_128 => "Code128",
                BarcodeFormat.CODE_39 => "Code39",
                BarcodeFormat.EAN_13 => "Ean13",
                BarcodeFormat.EAN_8 => "Ean8",
                BarcodeFormat.UPC_A => "UpcA",
                BarcodeFormat.UPC_E => "UpcE",
                BarcodeFormat.ITF => IsValidItf14Text(decodedText) ? "Itf14" : "Interleaved2Of5",
                BarcodeFormat.PDF_417 => "Pdf417",
                BarcodeFormat.AZTEC => "Aztec",
                BarcodeFormat.CODE_93 => "Code93",
                BarcodeFormat.CODABAR => "Codabar",
                BarcodeFormat.MSI => "Msi",
                BarcodeFormat.PLESSEY => "Plessey",
                _ => string.Empty
            };
        }

        private static bool IsValidItf14Text(string text)
        {
            if (string.IsNullOrEmpty(text) || text.Length != 14) return false;
            var sum = 0;
            for (var i = 0; i < 13; i++)
            {
                var c = text[i];
                if (c < '0' || c > '9') return false;
                sum += (i % 2 == 0) ? (c - '0') * 3 : (c - '0');
            }
            var check = text[13];
            if (check < '0' || check > '9') return false;
            return ((10 - (sum % 10)) % 10) == (check - '0');
        }
    }
}
