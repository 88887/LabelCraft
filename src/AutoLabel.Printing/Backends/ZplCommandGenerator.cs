using System;
using System.Globalization;
using System.Text;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Models;
using AutoLabel.Rendering;
using AutoLabel.Rendering.Barcodes;
using SkiaSharp;

namespace AutoLabel.Printing.Backends
{
    /// <summary>
    /// Clean-room ZPL II command generator per Zebra ZPL Programming Guide (T4.2).
    /// </summary>
    public sealed class ZplCommandGenerator : IPrinterCommandGenerator
    {
        private static readonly BarcodeElement DefaultBarcode = new BarcodeElement();

        private readonly IBatchDataExpander _expander;
        private readonly SkiaLabelRenderer _renderer;

        public ZplCommandGenerator(IBatchDataExpander? expander = null, SkiaLabelRenderer? renderer = null)
        {
            _expander = expander ?? new BatchDataExpander();
            _renderer = renderer ?? new SkiaLabelRenderer(_expander);
        }

        public string Language => "ZPL";

        /// <summary>
        /// Evaluates whether a barcode element requesting <see cref="BarcodePrintMethod.Native"/>
        /// can be accurately expressed with native ZPL commands without dropping any configured feature (ADR-0004).
        /// </summary>
        public static bool CanUseNativeBarcodeCommand(BarcodeElement bcEl, out string? fallbackReason)
        {
            if (bcEl == null) throw new ArgumentNullException(nameof(bcEl));

            if (bcEl.InvertColors)
            {
                fallbackReason = "ZPL 原生反白（^FR）难以保证完整保护区与边框隔离顺序，已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.BarWidthReductionDots > 0)
            {
                fallbackReason = "ZPL 原生条码指令不支持按点条宽削减（BWR），已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.BorderEnabled)
            {
                fallbackReason = "ZPL 原生条码指令不支持条码边框/内边距/线型，已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.ShowHumanReadableText && bcEl.Segments != null)
            {
                for (var i = 0; i < bcEl.Segments.Count; i++)
                {
                    if (bcEl.Segments[i] != null && !bcEl.Segments[i].HriVisible)
                    {
                        fallbackReason = "ZPL 原生条码指令不支持按子字符串隐藏 HRI，已自动整对象回退 1bpp 光栅（^GFA）。";
                        return false;
                    }
                }
            }

            if (bcEl.Symbology != BarcodeSymbology.Code128 &&
                bcEl.Symbology != BarcodeSymbology.QrCode &&
                bcEl.Symbology != BarcodeSymbology.DataMatrix &&
                bcEl.Symbology != BarcodeSymbology.Pdf417)
            {
                fallbackReason = $"ZPL 原生通道暂不对 {bcEl.Symbology} 提供完整原生指令等效映射，已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.Symbology == BarcodeSymbology.Code128 && bcEl.Code128CodeSet != Code128CodeSetMode.Auto)
            {
                fallbackReason = "ZPL 原生通道不支持强制 Code 128 代码集，已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.Symbology == BarcodeSymbology.QrCode &&
                (bcEl.QrVersion.HasValue || bcEl.QrMaskPattern.HasValue || bcEl.QrStartMode != QrStartMode.Auto || bcEl.TextEncoding != BarcodeTextEncoding.Utf8))
            {
                fallbackReason = "ZPL 原生 QR 指令不支持固定版本/掩码/开始模式或非 UTF-8 编码，已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.Symbology == BarcodeSymbology.DataMatrix &&
                (bcEl.DataMatrixShape != DataMatrixShapeMode.AutoSquare || bcEl.DataMatrixPrefix != DataMatrixPrefixMode.None || bcEl.TextEncoding != BarcodeTextEncoding.Utf8))
            {
                fallbackReason = "ZPL 原生 Data Matrix 指令不支持自定义形状/前缀或非 UTF-8 编码，已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.Symbology == BarcodeSymbology.Pdf417 && bcEl.TextEncoding != BarcodeTextEncoding.Utf8)
            {
                fallbackReason = "ZPL 原生 PDF417 指令不支持非 UTF-8 字符编码，已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.ShowHumanReadableText && BarcodeElement.Is2DSymbology(bcEl.Symbology))
            {
                fallbackReason = "ZPL 原生二维条码指令不支持内置人类可读文本（HRI），已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.ShowHumanReadableText)
            {
                var hasCustomHriFontFamily = !string.IsNullOrWhiteSpace(bcEl.HriFontFamily) &&
                                             !string.Equals(bcEl.HriFontFamily.Trim(), DefaultBarcode.HriFontFamily, StringComparison.OrdinalIgnoreCase);
                var hasCustomHriFontSize = Math.Abs(bcEl.HriFontSizePt - DefaultBarcode.HriFontSizePt) > 1e-9;

                if (hasCustomHriFontFamily ||
                    hasCustomHriFontSize ||
                    bcEl.HriAlignment != BarcodeHriAlignment.Center ||
                    Math.Abs(bcEl.HriOffsetXMm) > 1e-9 ||
                    Math.Abs(bcEl.HriOffsetYMm) > 1e-9 ||
                    bcEl.HriIsBold ||
                    bcEl.HriIsItalic ||
                    bcEl.HriHideCheckDigit ||
                    bcEl.HriShowStartStop ||
                    bcEl.HriGs1Parentheses)
                {
                    fallbackReason = "ZPL 原生条码指令不支持自定义 HRI 字体/字号/对齐/偏移/样式或特殊格式化，已自动整对象回退 1bpp 光栅（^GFA）。";
                    return false;
                }
            }

            fallbackReason = null;
            return true;
        }

        public byte[] GenerateJob(PrintJobContext job, PrinterCapability capability)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));
            if (capability == null) throw new ArgumentNullException(nameof(capability));

            var dpi = capability.Dpi > 0 ? capability.Dpi : job.TargetDpi;
            var pw = SkiaLabelRenderer.MmToDots(job.Template.Page.TotalRowWidthMm, dpi);
            var ll = SkiaLabelRenderer.MmToDots(job.Template.Page.LabelHeightMm, dpi);
            var lhX = Math.Max(0, SkiaLabelRenderer.MmToDots(job.Template.CalibrationOffset.OffsetXMm, dpi));
            var lhY = Math.Max(0, SkiaLabelRenderer.MmToDots(job.Template.CalibrationOffset.OffsetYMm, dpi));

            var sb = new StringBuilder();
            foreach (var row in job.Rows)
            {
                sb.AppendLine("^XA");
                sb.AppendLine($"^PW{pw}");
                sb.AppendLine($"^LL{ll}");
                sb.AppendLine($"^LH{lhX},{lhY}");

                for (var col = 0; col < row.Slots.Length; col++)
                {
                    var slot = row.Slots[col];
                    if (slot == null) continue;

                    var colX = SkiaLabelRenderer.MmToDots(col * (job.Template.Page.LabelWidthMm + job.Template.Page.ColumnGapMm), dpi);
                    foreach (var el in job.Template.Elements)
                    {
                        var x = colX + SkiaLabelRenderer.MmToDots(el.XMm, dpi);
                        var y = SkiaLabelRenderer.MmToDots(el.YMm, dpi);
                        var w = Math.Max(1, SkiaLabelRenderer.MmToDots(el.WidthMm, dpi));
                        var h = Math.Max(1, SkiaLabelRenderer.MmToDots(el.HeightMm, dpi));
                        var rot = MapRotation(el.Rotation);

                        if (el is TextElement textEl)
                        {
                            var fontH = Math.Max(10, (int)Math.Round(textEl.FontSizePt / 72.0 * dpi));
                            var txt = _expander.ResolveElementContent(job.Template, textEl, slot);
                            sb.AppendLine($"^FO{x},{y}^A0{rot},{fontH},{fontH}^FD{EscapeZpl(txt)}^FS");
                        }
                        else if (el is BarcodeElement bcEl)
                        {
                            AppendBarcodeZpl(sb, job.Template, bcEl, slot, x, y, rot, dpi);
                        }
                        else if (el is RectElement rectEl)
                        {
                            AppendShapeZpl(sb, rectEl, x, y, w, h, dpi);
                        }
                        else if (el is LineElement lineEl)
                        {
                            var stroke = Math.Max(1, SkiaLabelRenderer.MmToDots(lineEl.StrokeThicknessMm, dpi));
                            sb.AppendLine(lineEl.IsHorizontal
                                ? $"^FO{x},{y}^GB{w},{stroke},{stroke}^FS"
                                : $"^FO{x},{y}^GB{stroke},{h},{stroke}^FS");
                        }
                    }
                }

                sb.AppendLine("^PQ1");
                sb.AppendLine("^XZ");
            }

            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        /// <summary>
        /// Generates a 100% template-faithful ZPL II job using tight-cropped RLE-compressed 1bpp ^GFA graphics
        /// (preserving Chinese/TrueType fonts, images, shapes, borders, BWR and negative/positive calibration offsets),
        /// optional hybrid native ZPL barcodes when explicitly requested and supported, and ^PQn run coalescing.
        /// </summary>
        public byte[] GenerateFullFidelityJob(PrintJobContext job, int dpi, bool useRleCompression = true)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));

            var effectiveDpi = dpi > 0 ? dpi : (job.TargetDpi > 0 ? job.TargetDpi : 203);
            var runs = PrintRowRunCompressor.Compress(job.Template, _expander, job.Rows);
            if (runs.Count == 0)
            {
                return Array.Empty<byte>();
            }

            var pw = Math.Max(1, SkiaLabelRenderer.MmToDots(job.Template.Page.TotalRowWidthMm, effectiveDpi));
            var ll = Math.Max(1, SkiaLabelRenderer.MmToDots(job.Template.Page.LabelHeightMm, effectiveDpi));
            var offsetX = SkiaLabelRenderer.MmToDots(job.Template.CalibrationOffset.OffsetXMm, effectiveDpi);
            var offsetY = SkiaLabelRenderer.MmToDots(job.Template.CalibrationOffset.OffsetYMm, effectiveDpi);

            var nativeBarcodes = new System.Collections.Generic.List<BarcodeElement>();
            var nativeBarcodeSet = new System.Collections.Generic.HashSet<LabelElement>();
            foreach (var el in job.Template.Elements)
            {
                if (el is BarcodeElement bcEl &&
                    bcEl.PrintMethod == BarcodePrintMethod.Native &&
                    CanUseNativeBarcodeCommand(bcEl, out _))
                {
                    nativeBarcodes.Add(bcEl);
                    nativeBarcodeSet.Add(bcEl);
                }
            }

            var hasRasterElements = nativeBarcodes.Count < job.Template.Elements.Count;
            var renderOptions = new RenderOptions
            {
                Dpi = effectiveDpi,
                Mode = RenderMode.Print1bpp,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false,
                ElementFilter = nativeBarcodeSet.Count > 0
                    ? (Func<LabelElement, bool>)(el => !nativeBarcodeSet.Contains(el))
                    : null
            };

            var sb = new StringBuilder(runs.Count * 1024);
            for (var r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                sb.AppendLine("^XA");
                sb.AppendLine("^PON");
                sb.AppendLine("^LH0,0");
                sb.AppendLine("^LS0");
                sb.AppendLine($"^PW{pw}");
                sb.AppendLine($"^LL{ll}");

                if (hasRasterElements)
                {
                    using (var rowBitmap = _renderer.RenderRow(job.Template, run.Row, job.Assets, renderOptions))
                    {
                        var chunk = ZplGfaRleEncoder.Encode1BppBitmap(rowBitmap, useRleCompression, trimWhiteMargins: true);
                        if (!chunk.IsEmpty)
                        {
                            sb.AppendLine(chunk.BuildFieldCommand(0, 0));
                        }
                    }
                }

                if (nativeBarcodes.Count > 0)
                {
                    for (var col = 0; col < run.Row.Slots.Length; col++)
                    {
                        var slot = run.Row.Slots[col];
                        if (slot == null) continue;

                        var colX = SkiaLabelRenderer.MmToDots(col * (job.Template.Page.LabelWidthMm + job.Template.Page.ColumnGapMm), effectiveDpi);
                        for (var b = 0; b < nativeBarcodes.Count; b++)
                        {
                            var bcEl = nativeBarcodes[b];
                            var x = Math.Max(0, colX + offsetX + SkiaLabelRenderer.MmToDots(bcEl.XMm, effectiveDpi));
                            var y = Math.Max(0, offsetY + SkiaLabelRenderer.MmToDots(bcEl.YMm, effectiveDpi));
                            var rot = MapRotation(bcEl.Rotation);
                            AppendBarcodeZpl(sb, job.Template, bcEl, slot, x, y, rot, effectiveDpi);
                        }
                    }
                }

                sb.AppendLine(run.RepeatCount > 1
                    ? $"^PQ{run.RepeatCount},0,1,Y"
                    : "^PQ1");
                sb.AppendLine("^XZ");
            }

            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        private void AppendBarcodeZpl(
            StringBuilder sb,
            LabelTemplate template,
            BarcodeElement bcEl,
            ExpandedLabelData slot,
            int x,
            int y,
            string rot,
            int dpi)
        {
            var useRasterFallback = bcEl.PrintMethod != BarcodePrintMethod.Native ||
                                    !CanUseNativeBarcodeCommand(bcEl, out _);

            if (useRasterFallback)
            {
                using (var bmp = _renderer.RenderBarcodeElement1bpp(template, bcEl, slot, dpi, out var dx, out var dy))
                {
                    var fx = Math.Max(0, x + dx);
                    var fy = Math.Max(0, y + dy);
                    var gfa = EncodeBitmapToZplGfa(bmp);
                    sb.AppendLine($"^FO{fx},{fy}{gfa}^FS");
                }
                return;
            }

            var data = _expander.ResolveElementContent(template, bcEl, slot);
            var hri = bcEl.ShowHumanReadableText ? "Y" : "N";
            var hriAbove = bcEl.HriPosition == HriPosition.Top ? "Y" : "N";
            var is2D = BarcodeElement.Is2DSymbology(bcEl.Symbology);
            var moduleDots = bcEl.XDimensionMm.HasValue && bcEl.XDimensionMm.Value > 0
                ? Math.Max(1, SkiaLabelRenderer.MmToDots(bcEl.XDimensionMm.Value, dpi))
                : (is2D ? 4 : 2);

            if (bcEl.Symbology == BarcodeSymbology.DataMatrix || bcEl.Symbology == BarcodeSymbology.Gs1DataMatrix)
            {
                sb.AppendLine($"^FO{x},{y}^BX{rot},{moduleDots},200^FD{EscapeZpl(data)}^FS");
            }
            else if (bcEl.Symbology == BarcodeSymbology.QrCode)
            {
                var mag = Math.Max(1, Math.Min(10, moduleDots));
                var ec = MapQrErrorCorrectionZpl(bcEl.QrErrorCorrection);
                sb.AppendLine($"^FO{x},{y}^BQ{rot},2,{mag}^FD{ec}A,{EscapeZpl(data)}^FS");
            }
            else if (bcEl.Symbology == BarcodeSymbology.Pdf417)
            {
                var rowH = Math.Max(1, moduleDots * Math.Max(1, Math.Min(10, bcEl.Pdf417RowHeightMultiplier)));
                var ec = bcEl.Pdf417ErrorCorrectionLevel ?? 2;
                var cols = bcEl.Pdf417Columns ?? 0;
                var rows = bcEl.Pdf417Rows ?? 0;
                var trunc = bcEl.Pdf417Compact ? "Y" : "N";
                sb.AppendLine($"^FO{x},{y}^BY{moduleDots}^B7{rot},{rowH},{ec},{cols},{rows},{trunc}^FD{EscapeZpl(data)}^FS");
            }
            else
            {
                var barH = Math.Max(1, SkiaLabelRenderer.MmToDots(BarcodeLayoutCalculator.GetLocalBarHeightMm(bcEl), dpi));
                var ratio = bcEl.WideToNarrowRatio.HasValue
                    ? bcEl.WideToNarrowRatio.Value.ToString("0.#", CultureInfo.InvariantCulture)
                    : "2.5";
                sb.AppendLine($"^FO{x},{y}^BY{moduleDots},{ratio},{barH}^BC{rot},{barH},{hri},{hriAbove},N^FD{EscapeZpl(data)}^FS");
            }
        }

        private static string MapQrErrorCorrectionZpl(QrErrorCorrectionLevel level)
        {
            switch (level)
            {
                case QrErrorCorrectionLevel.H: return "H";
                case QrErrorCorrectionLevel.Q: return "Q";
                case QrErrorCorrectionLevel.L: return "L";
                default: return "M";
            }
        }

        private static string MapRotation(RotationDegrees r)
        {
            switch (r)
            {
                case RotationDegrees.Deg90: return "R";
                case RotationDegrees.Deg180: return "I";
                case RotationDegrees.Deg270: return "B";
                default: return "N";
            }
        }

        private static string EscapeZpl(string value)
        {
            return (value ?? string.Empty).Replace("^", " ").Replace("~", " ");
        }

        private static void AppendShapeZpl(StringBuilder sb, RectElement rectEl, int x, int y, int w, int h, int dpi)
        {
            var isSolid = rectEl.DashStyle == ShapeDashStyle.Solid;
            var stroke = rectEl.StrokeThicknessMm > 0
                ? Math.Max(1, SkiaLabelRenderer.MmToDots(rectEl.StrokeThicknessMm, dpi))
                : 1;

            if (isSolid && (rectEl.ShapeKind == ShapeKind.Rectangle || rectEl.ShapeKind == ShapeKind.RoundedRectangle))
            {
                var thickness = rectEl.IsFilled ? Math.Min(w, h) : stroke;
                var radiusPx = Math.Max(0, SkiaLabelRenderer.MmToDots(rectEl.CornerRadiusMm, dpi));
                var halfMin = Math.Min(w, h) / 2.0;
                var rounding = (radiusPx > 0 && halfMin > 0)
                    ? Math.Max(1, Math.Min(8, (int)Math.Round((radiusPx / halfMin) * 8.0, MidpointRounding.AwayFromZero)))
                    : 0;

                if (rounding > 0)
                {
                    sb.AppendLine($"^FO{x},{y}^GB{w},{h},{thickness},B,{rounding}^FS");
                }
                else if (rectEl.IsFilled)
                {
                    sb.AppendLine($"^FO{x},{y}^GB{w},{h},{thickness},B,0^FS");
                }
                else
                {
                    sb.AppendLine($"^FO{x},{y}^GB{w},{h},{thickness}^FS");
                }
                return;
            }

            if (isSolid && rectEl.ShapeKind == ShapeKind.Ellipse)
            {
                if (w == h)
                {
                    var thickness = rectEl.IsFilled ? w : stroke;
                    sb.AppendLine($"^FO{x},{y}^GC{w},{thickness},B^FS");
                }
                else
                {
                    var thickness = rectEl.IsFilled ? Math.Min(w, h) : stroke;
                    sb.AppendLine($"^FO{x},{y}^GE{w},{h},{thickness},B^FS");
                }
                return;
            }

            using (var bmp = SkiaLabelRenderer.RenderShapeElement1bpp(rectEl, dpi))
            {
                var gfa = EncodeBitmapToZplGfa(bmp);
                sb.AppendLine($"^FO{x},{y}{gfa}^FS");
            }
        }

        private static string EncodeBitmapToZplGfa(SKBitmap bitmap)
        {
            var width = bitmap.Width;
            var height = bitmap.Height;
            var bytesPerRow = (width + 7) / 8;
            var totalBytes = bytesPerRow * height;
            var pixels = bitmap.Pixels;
            var hex = new StringBuilder(totalBytes * 2);

            for (var py = 0; py < height; py++)
            {
                var rowOffset = py * width;
                for (var bx = 0; bx < bytesPerRow; bx++)
                {
                    byte b = 0;
                    for (var bit = 0; bit < 8; bit++)
                    {
                        var px = (bx * 8) + bit;
                        if (px < width)
                        {
                            var c = pixels[rowOffset + px];
                            var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                            if (lum < 128)
                            {
                                b |= (byte)(0x80 >> bit);
                            }
                        }
                    }
                    hex.Append(b.ToString("X2", CultureInfo.InvariantCulture));
                }
            }

            return $"^GFA,{totalBytes},{totalBytes},{bytesPerRow},{hex}";
        }
    }
}
