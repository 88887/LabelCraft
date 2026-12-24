using System;
using System.Globalization;
using System.Text;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Barcodes;
using SkiaSharp;

namespace LabelCraft.Printing.Backends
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

            if (CanvasGeometryHelper.IsArbitraryNonOrthogonalRotation(bcEl))
            {
                fallbackReason = "ZPL 原生条码指令仅支持 0°/90°/180°/270° 正交旋转，任意角度旋转已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

            if (bcEl.AnchorPoint != ElementAnchorPoint.TopLeft)
            {
                fallbackReason = "ZPL 原生条码指令不支持 9 宫格动态锚点定位，已自动整对象回退 1bpp 光栅（^GFA）。";
                return false;
            }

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

        public static (int ShiftXDots, int ShiftYDots) ComputeHardwareOriginShiftDots(PrintJobContext job, int effectiveDpi)
        {
            if (job == null || job.Template?.Page == null || effectiveDpi <= 0)
            {
                return (0, 0);
            }

            var page = job.Template.Page;
            var isLandscape = page.Orientation == PageOrientation.Landscape;
            var effectiveMargins = PageLayoutGeometry.GetEffectiveMarginsMm(page);

            var shiftXDots = 0;
            if (job.DriverPhysicalOffsetXDots > 0)
            {
                // Always use explicit backing liner left margin (never infer symmetric margin from DriverPaperWidthMm,
                // because left-aligned industrial printers like Zebra ZT410 often report 104 mm full printhead width as default paper).
                shiftXDots = PageLayoutGeometry.MmToDots(effectiveMargins.LeftMm, effectiveDpi) - job.DriverPhysicalOffsetXDots;
            }

            var shiftYDots = 0;
            if (!isLandscape && page.Rows <= 1)
            {
                shiftYDots = PageLayoutGeometry.MmToDots(effectiveMargins.TopMm, effectiveDpi) - job.DriverPhysicalOffsetYDots;
            }
            else if (job.DriverPhysicalOffsetYDots > 0)
            {
                var linerTopMm = page.HasNonZeroMargins
                    ? effectiveMargins.TopMm
                    : 0.0;
                shiftYDots = PageLayoutGeometry.MmToDots(linerTopMm, effectiveDpi) - job.DriverPhysicalOffsetYDots;
            }

            return (shiftXDots, shiftYDots);
        }

        private static bool HasTextFormattingP0Elements(LabelTemplate? template)
        {
            if (template?.Elements == null)
            {
                return false;
            }

            for (var i = 0; i < template.Elements.Count; i++)
            {
                if (template.Elements[i] is TextElement txt && txt.UsesTextFormattingP0Features)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasCanvasInteractionV13Elements(LabelTemplate? template)
        {
            if (template?.Elements == null)
            {
                return false;
            }

            for (var i = 0; i < template.Elements.Count; i++)
            {
                var el = template.Elements[i];
                if (el != null && (CanvasGeometryHelper.IsArbitraryNonOrthogonalRotation(el) || el.AnchorPoint != ElementAnchorPoint.TopLeft))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool HasTypographyV14Elements(LabelTemplate? template)
        {
            if (template?.Elements == null)
            {
                return false;
            }

            for (var i = 0; i < template.Elements.Count; i++)
            {
                var el = template.Elements[i];
                if (el is TableElement)
                {
                    return true;
                }
                if (el is TextElement txt && txt.UsesTypographyV14Features)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsElementOutOfLabelSlotMm(PageSetup page, LabelElement el, double offsetXMm, double offsetYMm)
        {
            var pageW = page.LabelWidthMm;
            var pageH = page.LabelHeightMm;

            if (el is LineElement line && line.UsesDiagonalLineFeatures)
            {
                var (sx, sy, ex, ey) = line.GetVisualEndpointsMm();
                sx += offsetXMm;
                sy += offsetYMm;
                ex += offsetXMm;
                ey += offsetYMm;
                return sx < -1e-6 || sy < -1e-6 || ex < -1e-6 || ey < -1e-6 ||
                       sx > pageW + 1e-6 || ex > pageW + 1e-6 || sy > pageH + 1e-6 || ey > pageH + 1e-6;
            }

            var left = el.XMm + offsetXMm;
            var top = el.YMm + offsetYMm;
            var right = left + Math.Max(0, el.WidthMm);
            var bottom = top + Math.Max(0, el.HeightMm);

            // 非边框条码开启 HRI 时，按正交旋转方向（与 SkiaLabelRenderer 严格同向）扩展外悬 HRI 边纳入越界检查
            if (el is BarcodeElement bc && bc.ShowHumanReadableText && !bc.BorderEnabled)
            {
                SkiaLabelRenderer.ExpandOrthogonalBarcodeHriOverhangMm(bc, ref left, ref top, ref right, ref bottom);
            }

            return left < -1e-6 ||
                   top < -1e-6 ||
                   right > pageW + 1e-6 ||
                   bottom > pageH + 1e-6;
        }

        private static bool HasOutOfCanvasElements(LabelTemplate template)
        {
            var ox = template.CalibrationOffset?.OffsetXMm ?? 0.0;
            var oy = template.CalibrationOffset?.OffsetYMm ?? 0.0;
            foreach (var el in template.Elements)
            {
                if (el == null) continue;
                if (IsElementOutOfLabelSlotMm(template.Page, el, ox, oy))
                {
                    return true;
                }
            }

            return false;
        }

        public byte[] GenerateJob(PrintJobContext job, PrinterCapability capability)
        {
            if (job == null) throw new ArgumentNullException(nameof(job));
            if (capability == null) throw new ArgumentNullException(nameof(capability));

            var dpi = capability.Dpi > 0 ? capability.Dpi : job.TargetDpi;
            var offsetXDots = SkiaLabelRenderer.MmToDots(job.Template.CalibrationOffset.OffsetXMm, dpi);
            var offsetYDots = SkiaLabelRenderer.MmToDots(job.Template.CalibrationOffset.OffsetYMm, dpi);
            var (hwShiftX, hwShiftY) = ComputeHardwareOriginShiftDots(job, dpi);
            var totalOffsetXDots = offsetXDots + hwShiftX;
            var totalOffsetYDots = offsetYDots + hwShiftY;
            if (job.Template.Page.Orientation == PageOrientation.Landscape ||
                totalOffsetXDots < 0 ||
                totalOffsetYDots < 0 ||
                HasTextFormattingP0Elements(job.Template) ||
                HasCanvasInteractionV13Elements(job.Template) ||
                HasTypographyV14Elements(job.Template) ||
                HasOutOfCanvasElements(job.Template))
            {
                // ^LH cannot express negative coordinates, and ZPL ^A0 cannot express T2.22 P0 text formatting
                // (font scale X, letter spacing, underline/strikethrough, vertical alignment, auto-fit, border, invert);
                // delegate to the unified full-fidelity 1bpp ^GFA raster pass.
                return GenerateFullFidelityJob(job, dpi);
            }

            var (gridPw, gridLl) = PageLayoutGeometry.ComputePagePixelSize(job.Template.Page, dpi, includePageMargins: false);
            var (totalPaperPw, totalPaperLl) = PageLayoutGeometry.ComputePagePixelSize(job.Template.Page, dpi, includePageMargins: true);
            var pw = job.DriverPhysicalOffsetXDots > 0
                ? Math.Max(gridPw + Math.Max(0, hwShiftX), totalPaperPw - job.DriverPhysicalOffsetXDots)
                : gridPw;
            var ll = job.DriverPhysicalOffsetYDots > 0
                ? Math.Max(gridLl + Math.Max(0, hwShiftY), totalPaperLl - job.DriverPhysicalOffsetYDots)
                : gridLl + Math.Max(0, hwShiftY);
            var lhX = totalOffsetXDots;
            var lhY = totalOffsetYDots;

            var sb = new StringBuilder();
            foreach (var row in job.Rows)
            {
                sb.AppendLine("^XA");
                sb.AppendLine($"^PW{pw}");
                sb.AppendLine($"^LL{ll}");
                sb.AppendLine($"^LH{lhX},{lhY}");

                for (var slotIdx = 0; slotIdx < row.Slots.Length; slotIdx++)
                {
                    var slot = row.Slots[slotIdx];
                    if (slot == null) continue;

                    var (gridRow, gridCol) = job.Template.Page.ComputeSlotGridPosition(slotIdx);
                    var colX = SkiaLabelRenderer.MmToDots(gridCol * (job.Template.Page.LabelWidthMm + job.Template.Page.ColumnGapMm), dpi);
                    var rowY = SkiaLabelRenderer.MmToDots(gridRow * (job.Template.Page.LabelHeightMm + job.Template.Page.RowGapMm), dpi);
                    foreach (var el in TemplateLayerResolver.GetOrderedElementsForPrint(job.Template, slot))
                    {
                        var x = colX + SkiaLabelRenderer.MmToDots(el.XMm, dpi);
                        var y = rowY + SkiaLabelRenderer.MmToDots(el.YMm, dpi);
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
                            switch (lineEl.GetVisualEffectiveOrientation())
                            {
                                case LineOrientation.Horizontal:
                                {
                                    var lineY = Math.Max(0, y + (h - stroke) / 2);
                                    sb.AppendLine($"^FO{x},{lineY}^GB{w},{stroke},{stroke}^FS");
                                    break;
                                }
                                case LineOrientation.Vertical:
                                {
                                    var lineX = Math.Max(0, x + (w - stroke) / 2);
                                    sb.AppendLine($"^FO{lineX},{y}^GB{stroke},{h},{stroke}^FS");
                                    break;
                                }
                                case LineOrientation.DiagonalTopLeftToBottomRight:
                                    sb.AppendLine($"^FO{x},{y}^GD{w},{h},{stroke},B,L^FS");
                                    break;
                                case LineOrientation.DiagonalBottomLeftToTopRight:
                                    sb.AppendLine($"^FO{x},{y}^GD{w},{h},{stroke},B,R^FS");
                                    break;
                                default:
                                {
                                    var lineY = Math.Max(0, y + (h - stroke) / 2);
                                    sb.AppendLine($"^FO{x},{lineY}^GB{w},{stroke},{stroke}^FS");
                                    break;
                                }
                            }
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

            // BarTender/Zebra ZPL behavior: compensate Windows driver hardware physical offset (PHYSICALOFFSETX/Y)
            // against backing liner margins while keeping zero-offset behavior identical to effective label grid.
            var (gridPw, _) = PageLayoutGeometry.ComputePagePixelSize(job.Template.Page, effectiveDpi, includePageMargins: false);
            var (totalPaperPw, _) = PageLayoutGeometry.ComputePagePixelSize(job.Template.Page, effectiveDpi, includePageMargins: true);
            var offsetX = SkiaLabelRenderer.MmToDots(job.Template.CalibrationOffset.OffsetXMm, effectiveDpi);
            var offsetY = SkiaLabelRenderer.MmToDots(job.Template.CalibrationOffset.OffsetYMm, effectiveDpi);
            var (hwShiftX, hwShiftY) = ComputeHardwareOriginShiftDots(job, effectiveDpi);
            var pw = job.DriverPhysicalOffsetXDots > 0
                ? Math.Max(gridPw + Math.Max(0, hwShiftX), totalPaperPw - job.DriverPhysicalOffsetXDots)
                : gridPw;
            var totalOffsetX = offsetX + hwShiftX;
            var totalOffsetY = offsetY + hwShiftY;

            var nativeBarcodes = new System.Collections.Generic.List<BarcodeElement>();
            var nativeBarcodeSet = new System.Collections.Generic.HashSet<LabelElement>();
            // When Landscape 90° page rotation is active, render all barcodes via the unified rotated 1bpp raster pass
            // to guarantee single rotation and exact pixel alignment.
            // Likewise, if a negative CalibrationOffset or hardware origin shift pushes a barcode's ^FO origin below 0
            // on any slot (since ZPL ^FO cannot represent negative coordinates), fall back that barcode to the unified
            // 1bpp raster pass so it clips consistently with surrounding raster elements instead of clamping to 0.
            if (job.Template.Page.Orientation != PageOrientation.Landscape)
            {
                foreach (var el in job.Template.Elements)
                {
                    if (el is BarcodeElement bcEl &&
                        bcEl.PrintMethod == BarcodePrintMethod.Native &&
                        CanUseNativeBarcodeCommand(bcEl, out _) &&
                        HasNonNegativeOriginAcrossAllSlots(
                            job.Template.Page,
                            bcEl,
                            job.Template.CalibrationOffset?.OffsetXMm ?? 0.0,
                            job.Template.CalibrationOffset?.OffsetYMm ?? 0.0,
                            totalOffsetX,
                            totalOffsetY,
                            effectiveDpi))
                    {
                        var owningLayer = TemplateLayerResolver.ResolveElementLayer(job.Template, bcEl);
                        if (owningLayer == null || owningLayer.PrintMode == LayerPrintMode.Never)
                        {
                            continue;
                        }
                        nativeBarcodes.Add(bcEl);
                        nativeBarcodeSet.Add(bcEl);
                    }
                }
            }

            var hasRasterElements = nativeBarcodes.Count < job.Template.Elements.Count;
            var renderOptions = new RenderOptions
            {
                Dpi = effectiveDpi,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = false,
                PostRotateOffsetXPx = hwShiftX,
                PostRotateOffsetYPx = hwShiftY,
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
                // Match BarTender/Seagull ZPL header: emit ^PW and ^LH0,0 while preserving printer's ^LS/^LT and media sensor length (no ^LS0, no ^LL).
                sb.AppendLine($"^PW{pw}");
                sb.AppendLine("^LH0,0");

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
                    for (var slotIdx = 0; slotIdx < run.Row.Slots.Length; slotIdx++)
                    {
                        var slot = run.Row.Slots[slotIdx];
                        if (slot == null) continue;

                        var (gridRow, gridCol) = job.Template.Page.ComputeSlotGridPosition(slotIdx);
                        var colX = SkiaLabelRenderer.MmToDots(gridCol * (job.Template.Page.LabelWidthMm + job.Template.Page.ColumnGapMm), effectiveDpi);
                        var rowY = SkiaLabelRenderer.MmToDots(gridRow * (job.Template.Page.LabelHeightMm + job.Template.Page.RowGapMm), effectiveDpi);
                        var activeLayerIds = new System.Collections.Generic.HashSet<string>(
                            TemplateLayerResolver.GetActiveLayerIdsForPrint(job.Template, slot.FieldValues),
                            StringComparer.Ordinal);
                        for (var b = 0; b < nativeBarcodes.Count; b++)
                        {
                            var bcEl = nativeBarcodes[b];
                            var owningLayer = TemplateLayerResolver.ResolveElementLayer(job.Template, bcEl);
                            if (owningLayer == null || !activeLayerIds.Contains(owningLayer.Id))
                            {
                                continue;
                            }
                            var x = colX + totalOffsetX + SkiaLabelRenderer.MmToDots(bcEl.XMm, effectiveDpi);
                            var y = rowY + totalOffsetY + SkiaLabelRenderer.MmToDots(bcEl.YMm, effectiveDpi);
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

        private static bool HasNonNegativeOriginAcrossAllSlots(
            PageSetup page,
            BarcodeElement bcEl,
            double calibrationOffsetXMm,
            double calibrationOffsetYMm,
            int offsetX,
            int offsetY,
            int dpi)
        {
            // T2.31: 元素（含 CalibrationOffset 及非边框外悬 HRI）超出单格标签画布边界时退回 1bpp 光栅通道统一单格裁切
            if (IsElementOutOfLabelSlotMm(page, bcEl, calibrationOffsetXMm, calibrationOffsetYMm))
            {
                return false;
            }

            var minX = offsetX + SkiaLabelRenderer.MmToDots(bcEl.XMm, dpi);
            var minY = offsetY + SkiaLabelRenderer.MmToDots(bcEl.YMm, dpi);
            return minX >= 0 && minY >= 0;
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
