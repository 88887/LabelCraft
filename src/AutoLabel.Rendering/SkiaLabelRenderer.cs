using System;
using System.Collections.Generic;
using System.Linq;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Models;
using AutoLabel.Rendering.Barcodes;
using AutoLabel.Rendering.Fonts;
using AutoLabel.Rendering.Layout;
using AutoLabel.Rendering.Shapes;
using SkiaSharp;

namespace AutoLabel.Rendering
{
    public enum RenderMode
    {
        Print1bpp = 0,
        Preview = 1
    }

    public sealed class RenderOptions
    {
        public int Dpi { get; set; } = 203;
        public RenderMode Mode { get; set; } = RenderMode.Print1bpp;
        public BarcodeClarityThresholds ClarityThresholds { get; set; } = new BarcodeClarityThresholds();
        public bool ThrowOnTextOverflow { get; set; } = true;
        public bool ThrowOnMissingFont { get; set; } = true;
        public bool ThrowOnLowBarcodeClarity { get; set; } = true;
        public bool ThrowOnBarcodeDataInvalid { get; set; } = true;
        public bool AllowEmptyBarcodePlaceholder { get; set; } = false;
        /// <summary>
        /// 是否在整排/整页光栅渲染中叠加底纸四边距（MarginLeft/Right/Top/Bottom）。
        /// GDI 整页驱动打印默认为 true；ZPL/TSPL 热敏卷纸直发按 BarTender 行为置为 false（底纸边距仅用于驱动纸张核对与预览，不额外平移起印坐标）。
        /// </summary>
        public bool ApplyPageMargins { get; set; } = true;
        /// <summary>
        /// 打印头级后置水平像素偏移（在页面旋转完成后沿最终打印头 X 轴施加，默认 0）。
        /// </summary>
        public int PostRotateOffsetXPx { get; set; }
        /// <summary>
        /// 打印头级后置垂直像素偏移（在页面旋转完成后沿最终打印头 Y 轴施加，默认 0）。
        /// </summary>
        public int PostRotateOffsetYPx { get; set; }
        public Action<AutoLabelErrorCode, string, string?>? OnNonFatalIssue { get; set; }
        public Func<LabelElement, bool>? ElementFilter { get; set; }

        /// <summary>
        /// REQ-DES-12 / ADR-0009: When true (design canvas preview), filters elements by layer IsVisible and applies DesignOpacity.
        /// When false (print / serial preview / SDK / MCP), filters elements by PrintMode &amp; PrintWhen and ignores IsVisible/DesignOpacity.
        /// </summary>
        public bool IsDesignCanvasPreview { get; set; }
    }

    public interface ILabelRenderer
    {
        SKBitmap RenderLabel(
            LabelTemplate template,
            ExpandedLabelData labelData,
            IReadOnlyDictionary<string, byte[]>? assets,
            RenderOptions options);

        SKBitmap RenderRow(
            LabelTemplate template,
            PrintRow row,
            IReadOnlyDictionary<string, byte[]>? assets,
            RenderOptions options);
    }

    public sealed class SkiaLabelRenderer : ILabelRenderer
    {
        private readonly IBatchDataExpander _expander;
        private readonly IBarcodeEncoder _barcodeEncoder;
        private readonly IFontChecker _fontChecker;

        public SkiaLabelRenderer(
            IBatchDataExpander? expander = null,
            IBarcodeEncoder? barcodeEncoder = null,
            IFontChecker? fontChecker = null)
        {
            _expander = expander ?? new BatchDataExpander();
            _barcodeEncoder = barcodeEncoder ?? new ZXingBarcodeEncoder();
            _fontChecker = fontChecker ?? new SkiaFontChecker();
        }

        public static int MmToDots(double mm, int dpi)
        {
            return PageLayoutGeometry.MmToDots(mm, dpi);
        }

        public SKBitmap RenderLabel(
            LabelTemplate template,
            ExpandedLabelData labelData,
            IReadOnlyDictionary<string, byte[]>? assets,
            RenderOptions options)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (labelData == null) throw new ArgumentNullException(nameof(labelData));
            if (options == null) throw new ArgumentNullException(nameof(options));
            if (options.Dpi <= 0) throw new ArgumentOutOfRangeException(nameof(options.Dpi));

            if (options.ThrowOnMissingFont)
            {
                var elementsToCheck = options.IsDesignCanvasPreview
                    ? TemplateLayerResolver.GetOrderedElementsForDesign(template, includeHidden: false)
                    : TemplateLayerResolver.GetOrderedElementsForPrint(template, labelData);
                var missingFonts = _fontChecker.FindMissingFonts(template, elementsToCheck);
                if (missingFonts.Count > 0)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.FontMissing,
                        $"本机缺少模板所用字体：{string.Join(", ", missingFonts)}。");
                }
            }

            var widthPx = Math.Max(1, MmToDots(template.Page.LabelWidthMm, options.Dpi));
            var heightPx = Math.Max(1, MmToDots(template.Page.LabelHeightMm, options.Dpi));

            var bitmap = new SKBitmap(widthPx, heightPx, SKColorType.Bgra8888, SKAlphaType.Premul);
            try
            {
                using (var canvas = new SKCanvas(bitmap))
                {
                    canvas.Clear(SKColors.White);
                    var offsetX = MmToDots(template.CalibrationOffset.OffsetXMm, options.Dpi);
                    var offsetY = MmToDots(template.CalibrationOffset.OffsetYMm, options.Dpi);
                    DrawLabelElements(canvas, template, labelData, assets, options, offsetX, offsetY);
                }

                if (options.Mode == RenderMode.Print1bpp)
                {
                    BinarizeInPlace(bitmap);
                }

                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        /// <summary>
        /// 计算整页纸张渲染像素宽高（含多行/多列、四边距、末行/末列取整兜底及 Landscape 90° 宽高交换），确保光栅画布与驱动纸张保持一致。
        /// </summary>
        public static (int WidthPx, int HeightPx) ComputeRowPixelSize(PageSetup page, int dpi)
        {
            return ComputeRowPixelSize(page, dpi, includePageMargins: true);
        }

        /// <summary>
        /// 计算整排/整页渲染像素宽高；<paramref name="includePageMargins"/> 为 false 时仅按有效标签排布区计算（用于 ZPL/TSPL 热敏直发对齐 BarTender 坐标语义）。
        /// </summary>
        public static (int WidthPx, int HeightPx) ComputeRowPixelSize(PageSetup page, int dpi, bool includePageMargins)
        {
            return PageLayoutGeometry.ComputePagePixelSize(page, dpi, includePageMargins);
        }

        private static (int WidthPx, int HeightPx) ComputeUnrotatedPagePixelSize(PageSetup page, int dpi, bool includePageMargins)
        {
            return PageLayoutGeometry.ComputeUnrotatedPagePixelSize(page, dpi, includePageMargins);
        }

        public SKBitmap RenderRow(
            LabelTemplate template,
            PrintRow row,
            IReadOnlyDictionary<string, byte[]>? assets,
            RenderOptions options)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (row == null) throw new ArgumentNullException(nameof(row));
            if (options == null) throw new ArgumentNullException(nameof(options));

            if (options.ThrowOnMissingFont)
            {
                var activeElements = new List<LabelElement>();
                var seenIds = new HashSet<string>(StringComparer.Ordinal);
                for (var slotIdx = 0; slotIdx < row.Slots.Length; slotIdx++)
                {
                    var slotData = row.Slots[slotIdx];
                    if (slotData == null) continue;
                    var slotElements = options.IsDesignCanvasPreview
                        ? TemplateLayerResolver.GetOrderedElementsForDesign(template, includeHidden: false)
                        : TemplateLayerResolver.GetOrderedElementsForPrint(template, slotData);
                    for (var i = 0; i < slotElements.Count; i++)
                    {
                        var el = slotElements[i];
                        if (seenIds.Add(el.Id))
                        {
                            activeElements.Add(el);
                        }
                    }
                }

                var missingFonts = _fontChecker.FindMissingFonts(template, activeElements);
                if (missingFonts.Count > 0)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.FontMissing,
                        $"本机缺少模板所用字体：{string.Join(", ", missingFonts)}。");
                }
            }

            var includeMargins = options.ApplyPageMargins;
            var isLandscape = template.Page.Orientation == PageOrientation.Landscape;
            var marginLeftPx = includeMargins ? MmToDots(template.Page.MarginLeftMm, options.Dpi) : 0;
            var marginTopPx = includeMargins ? MmToDots(template.Page.MarginTopMm, options.Dpi) : 0;
            var preRotatePostOffsetX = isLandscape ? 0 : options.PostRotateOffsetXPx;
            var preRotatePostOffsetY = isLandscape ? 0 : options.PostRotateOffsetYPx;
            var postExtraW = Math.Max(0, options.PostRotateOffsetXPx);
            var postExtraH = Math.Max(0, options.PostRotateOffsetYPx);
            var (unrotW, unrotH) = ComputeUnrotatedPagePixelSize(template.Page, options.Dpi, includeMargins);

            var unrotCanvasW = isLandscape ? unrotW : unrotW + postExtraW;
            var unrotCanvasH = isLandscape ? unrotH : unrotH + postExtraH;
            var unrotatedBitmap = new SKBitmap(unrotCanvasW, unrotCanvasH, SKColorType.Bgra8888, SKAlphaType.Premul);
            SKBitmap? finalBitmap = null;
            try
            {
                using (var canvas = new SKCanvas(unrotatedBitmap))
                {
                    canvas.Clear(SKColors.White);
                    var offsetX = MmToDots(template.CalibrationOffset.OffsetXMm, options.Dpi);
                    var offsetY = MmToDots(template.CalibrationOffset.OffsetYMm, options.Dpi);

                    for (var slotIdx = 0; slotIdx < row.Slots.Length; slotIdx++)
                    {
                        var slotData = row.Slots[slotIdx];
                        if (slotData == null)
                        {
                            continue; // Blank trailing slot
                        }

                        var (gridRow, gridCol) = template.Page.ComputeSlotGridPosition(slotIdx);
                        var colOriginMm = gridCol * (template.Page.LabelWidthMm + template.Page.ColumnGapMm);
                        var rowOriginMm = gridRow * (template.Page.LabelHeightMm + template.Page.RowGapMm);
                        var colOriginPx = MmToDots(colOriginMm, options.Dpi);
                        var rowOriginPx = MmToDots(rowOriginMm, options.Dpi);
                        DrawLabelElements(
                            canvas,
                            template,
                            slotData,
                            assets,
                            options,
                            marginLeftPx + colOriginPx + offsetX + preRotatePostOffsetX,
                            marginTopPx + rowOriginPx + offsetY + preRotatePostOffsetY);
                    }
                }

                if (isLandscape)
                {
                    finalBitmap = new SKBitmap(unrotH + postExtraW, unrotW + postExtraH, SKColorType.Bgra8888, SKAlphaType.Premul);
                    using (var rotCanvas = new SKCanvas(finalBitmap))
                    {
                        rotCanvas.Clear(SKColors.White);
                        rotCanvas.Translate(unrotH + options.PostRotateOffsetXPx, options.PostRotateOffsetYPx);
                        rotCanvas.RotateDegrees(90);
                        rotCanvas.DrawBitmap(unrotatedBitmap, 0, 0);
                    }
                    unrotatedBitmap.Dispose();
                    unrotatedBitmap = null!;
                }
                else
                {
                    finalBitmap = unrotatedBitmap;
                    unrotatedBitmap = null!;
                }

                if (options.Mode == RenderMode.Print1bpp)
                {
                    BinarizeInPlace(finalBitmap);
                }

                return finalBitmap;
            }
            catch
            {
                unrotatedBitmap?.Dispose();
                finalBitmap?.Dispose();
                throw;
            }
        }

        /// <summary>
        /// REQ-DES-12: Renders a compact thumbnail containing only elements belonging to the specified layer (for left layer cards).
        /// </summary>
        public SKBitmap RenderSingleLayerThumbnail(
            LabelTemplate template,
            string layerId,
            ExpandedLabelData labelData,
            IReadOnlyDictionary<string, byte[]>? assets,
            int maxWidthPx = 44,
            int maxHeightPx = 32)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (labelData == null) throw new ArgumentNullException(nameof(labelData));

            var labelW = Math.Max(1.0, template.Page.LabelWidthMm);
            var labelH = Math.Max(1.0, template.Page.LabelHeightMm);
            var scaleX = Math.Max(1, maxWidthPx) / labelW;
            var scaleY = Math.Max(1, maxHeightPx) / labelH;
            var pxPerMm = Math.Min(scaleX, scaleY);
            var dpi = Math.Max(24, (int)Math.Round(pxPerMm * 25.4, MidpointRounding.AwayFromZero));

            var widthPx = Math.Max(1, MmToDots(labelW, dpi));
            var heightPx = Math.Max(1, MmToDots(labelH, dpi));

            var options = new RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = false,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false,
                ThrowOnBarcodeDataInvalid = false,
                AllowEmptyBarcodePlaceholder = true
            };

            var layers = TemplateLayerResolver.GetEffectiveLayers(template);
            var isDefaultLayer = layers.Count > 0 && string.Equals(layers[0].Id, layerId, StringComparison.Ordinal);

            var bitmap = new SKBitmap(widthPx, heightPx, SKColorType.Bgra8888, SKAlphaType.Premul);
            try
            {
                using (var canvas = new SKCanvas(bitmap))
                {
                    canvas.Clear(SKColors.White);
                    var ordered = TemplateLayerResolver.GetOrderedElementsForDesign(template, includeHidden: true);
                    foreach (var element in ordered)
                    {
                        var matchesLayer = string.IsNullOrEmpty(element.LayerId)
                            ? isDefaultLayer
                            : string.Equals(element.LayerId, layerId, StringComparison.Ordinal);
                        if (!matchesLayer) continue;

                        DrawSingleElement(canvas, template, element, labelData, assets, options, 0, 0);
                    }
                }
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private void DrawLabelElements(
            SKCanvas canvas,
            LabelTemplate template,
            ExpandedLabelData labelData,
            IReadOnlyDictionary<string, byte[]>? assets,
            RenderOptions options,
            int originOffsetX,
            int originOffsetY)
        {
            var ordered = options.IsDesignCanvasPreview
                ? TemplateLayerResolver.GetOrderedElementsForDesign(template, includeHidden: false)
                : TemplateLayerResolver.GetOrderedElementsForPrint(template, labelData);

            foreach (var element in ordered)
            {
                if (options.ElementFilter != null && !options.ElementFilter(element))
                {
                    continue;
                }

                double layerOpacity = 1.0;
                if (options.IsDesignCanvasPreview && options.Mode == RenderMode.Preview)
                {
                    var layer = TemplateLayerResolver.ResolveElementLayer(template, element);
                    if (layer != null)
                    {
                        layerOpacity = Math.Max(LabelLayer.MinDesignOpacity, Math.Min(LabelLayer.MaxDesignOpacity, layer.DesignOpacity));
                    }
                }

                if (layerOpacity < 0.999)
                {
                    byte alpha = (byte)Math.Max(1, Math.Min(255, (int)Math.Round(layerOpacity * 255.0, MidpointRounding.AwayFromZero)));
                    using (var opacityPaint = new SKPaint { Color = new SKColor(255, 255, 255, alpha) })
                    {
                        canvas.SaveLayer(opacityPaint);
                        DrawSingleElement(canvas, template, element, labelData, assets, options, originOffsetX, originOffsetY);
                        canvas.Restore();
                    }
                }
                else
                {
                    DrawSingleElement(canvas, template, element, labelData, assets, options, originOffsetX, originOffsetY);
                }
            }
        }

        private void DrawSingleElement(
            SKCanvas canvas,
            LabelTemplate template,
            LabelElement element,
            ExpandedLabelData labelData,
            IReadOnlyDictionary<string, byte[]>? assets,
            RenderOptions options,
            int originOffsetX,
            int originOffsetY)
        {
            var x = originOffsetX + MmToDots(element.XMm, options.Dpi);
            var y = originOffsetY + MmToDots(element.YMm, options.Dpi);
            var w = Math.Max(1, MmToDots(element.WidthMm, options.Dpi));
            var h = Math.Max(1, MmToDots(element.HeightMm, options.Dpi));

            canvas.Save();
            ApplyElementRotation(canvas, x, y, w, h, element.Rotation, out var drawW, out var drawH);

            if (element is TextElement textEl)
            {
                DrawText(canvas, textEl, _expander.ResolveElementContent(template, textEl, labelData), drawW, drawH, options);
            }
            else if (element is BarcodeElement barcodeEl)
            {
                var data = _expander.ResolveElementContent(template, barcodeEl, labelData);
                var segmentValues = SegmentValueResolver.ResolveElementSegmentValues(template, barcodeEl, labelData);
                DrawBarcode(canvas, barcodeEl, data, segmentValues, drawW, drawH, options);
            }
            else if (element is ImageElement imgEl)
            {
                DrawImage(canvas, imgEl, assets, drawW, drawH, options);
            }
            else if (element is LineElement lineEl)
            {
                DrawLine(canvas, lineEl, drawW, drawH, options);
            }
            else if (element is RectElement rectEl)
            {
                DrawRect(canvas, rectEl, drawW, drawH, options);
            }

            canvas.Restore();
        }

        private static void ApplyElementRotation(
            SKCanvas canvas,
            int x,
            int y,
            int w,
            int h,
            RotationDegrees rotation,
            out int drawW,
            out int drawH)
        {
            canvas.Translate(x, y);
            switch (rotation)
            {
                case RotationDegrees.Deg90:
                    canvas.Translate(w, 0);
                    canvas.RotateDegrees(90);
                    drawW = h;
                    drawH = w;
                    break;
                case RotationDegrees.Deg180:
                    canvas.Translate(w, h);
                    canvas.RotateDegrees(180);
                    drawW = w;
                    drawH = h;
                    break;
                case RotationDegrees.Deg270:
                    canvas.Translate(0, h);
                    canvas.RotateDegrees(270);
                    drawW = h;
                    drawH = w;
                    break;
                default:
                    drawW = w;
                    drawH = h;
                    break;
            }
        }

        private void DrawText(
            SKCanvas canvas,
            TextElement element,
            string text,
            int drawW,
            int drawH,
            RenderOptions options)
        {
            var isPrint = options.Mode == RenderMode.Print1bpp;

            var hasBorder = element.BorderEnabled;
            var borderStrokePx = hasBorder ? Math.Max(1, MmToDots(element.BorderWidthMm, options.Dpi)) : 0;
            var paddingPx = element.BorderPaddingMm > 0 ? Math.Max(0, MmToDots(element.BorderPaddingMm, options.Dpi)) : 0;
            var borderRadiusPx = element.BorderCornerRadiusMm > 0 ? Math.Max(0, MmToDots(element.BorderCornerRadiusMm, options.Dpi)) : 0;
            var insetPx = borderStrokePx + paddingPx;
            var contentLeft = insetPx;
            var contentTop = insetPx;
            var contentW = drawW - (2 * insetPx);
            var contentH = drawH - (2 * insetPx);

            if (contentW <= 0 || contentH <= 0)
            {
                const string collapseMsg = "文本边框线宽与内边距之和过大，有效内容区域不足。";
                if (options.ThrowOnTextOverflow)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.TextOverflow,
                        collapseMsg,
                        elementId: element.Id);
                }

                options.OnNonFatalIssue?.Invoke(AutoLabelErrorCode.TextOverflow, collapseMsg, element.Id);
                return;
            }

            // 1. Border outer frame (1bpp pixel-aligned)
            if (hasBorder && borderStrokePx > 0)
            {
                var halfStroke = borderStrokePx / 2f;
                var borderRect = new SKRect(halfStroke, halfStroke, drawW - halfStroke, drawH - halfStroke);
                var maxRadius = Math.Min(borderRect.Width, borderRect.Height) / 2f;
                var clampedRadius = Math.Min(borderRadiusPx, maxRadius);
                using (var dashEffect = ShapeGeometryBuilder.CreateDashEffect(element.BorderDashStyle, borderStrokePx))
                using (var borderPaint = new SKPaint
                {
                    Color = SKColors.Black,
                    StrokeWidth = borderStrokePx,
                    IsAntialias = false,
                    Style = SKPaintStyle.Stroke,
                    StrokeJoin = SKStrokeJoin.Miter,
                    StrokeCap = SKStrokeCap.Butt,
                    PathEffect = dashEffect
                })
                {
                    if (clampedRadius > 0.5f)
                    {
                        canvas.DrawRoundRect(borderRect, clampedRadius, clampedRadius, borderPaint);
                    }
                    else
                    {
                        canvas.DrawRect(borderRect, borderPaint);
                    }
                }
            }

            // 2. Padding white separation band (preserved between borderStrokePx and contentRect)
            var contentRect = new SKRect(contentLeft, contentTop, contentLeft + contentW, contentTop + contentH);

            // 3. Inverted solid black background fill (if InvertColors)
            if (element.InvertColors)
            {
                var innerRadius = Math.Max(0f, borderRadiusPx - insetPx);
                var maxInnerRadius = Math.Min(contentRect.Width, contentRect.Height) / 2f;
                innerRadius = Math.Min(innerRadius, maxInnerRadius);
                using (var bgPaint = new SKPaint
                {
                    Color = SKColors.Black,
                    IsAntialias = false,
                    Style = SKPaintStyle.Fill
                })
                {
                    if (innerRadius > 0.5f)
                    {
                        canvas.DrawRoundRect(contentRect, innerRadius, innerRadius, bgPaint);
                    }
                    else
                    {
                        canvas.DrawRect(contentRect, bgPaint);
                    }
                }
            }

            // 4. Text + underline / strikethrough
            var style = new SKFontStyle(
                element.IsBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                SKFontStyleWidth.Normal,
                element.IsItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);

            using (var primaryTypeface = SKTypeface.FromFamilyName(element.FontFamily, style))
            using (var fallbackTypeface = ResolveFallbackTypefaceIfNeeded(primaryTypeface, text, style))
            using (var paint = new SKPaint
            {
                Typeface = fallbackTypeface ?? primaryTypeface,
                TextSize = (float)(element.FontSizePt / 72.0 * options.Dpi),
                TextScaleX = (float)(element.FontScaleXPercent / 100.0),
                Color = element.InvertColors ? SKColors.White : SKColors.Black,
                IsAntialias = !isPrint,
                SubpixelText = !isPrint,
                LcdRenderText = false
            })
            {
                var fit = TextLayoutEngine.LayoutWithAutoFit(element, text, paint, contentW, contentH, options.Dpi);
                var layout = fit.Layout;
                if (layout.IsOverflow)
                {
                    const string overflowMsg = "文字内容超出设定文本框区域，请缩短输入或调整模板版式。";
                    if (options.ThrowOnTextOverflow)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.TextOverflow,
                            overflowMsg,
                            elementId: element.Id);
                    }

                    options.OnNonFatalIssue?.Invoke(AutoLabelErrorCode.TextOverflow, overflowMsg, element.Id);
                }

                var letterSpacingPx = (float)(element.LetterSpacingMm / 25.4 * options.Dpi);
                var metrics = paint.FontMetrics;
                var baselineOffset = -metrics.Ascent;
                var underlineThicknessPx = Math.Max(1, (int)Math.Round(metrics.UnderlineThickness ?? (paint.TextSize * 0.07f), MidpointRounding.AwayFromZero));
                var strikeThicknessPx = Math.Max(1, (int)Math.Round(metrics.StrikeoutThickness ?? (paint.TextSize * 0.07f), MidpointRounding.AwayFromZero));
                var underlineOffset = metrics.UnderlinePosition ?? Math.Max(1f, metrics.Descent * 0.45f);
                var strikeOffset = metrics.StrikeoutPosition ?? (metrics.Ascent * 0.35f);
                var underlineExtraBottom = element.IsUnderline
                    ? Math.Max(0f, underlineOffset + (underlineThicknessPx * 0.5f) - metrics.Descent + 1f)
                    : 0f;
                var effectiveTotalHeight = layout.TotalHeightPx + underlineExtraBottom;
                var verticalOffset = element.VerticalAlignment switch
                {
                    TextVerticalAlignment.Center => (contentH - effectiveTotalHeight) / 2f,
                    TextVerticalAlignment.Bottom => contentH - effectiveTotalHeight,
                    _ => 0f
                };

                var clipToContent = hasBorder || element.InvertColors || paddingPx > 0;
                if (clipToContent)
                {
                    canvas.Save();
                    canvas.ClipRect(contentRect);
                }

                try
                {
                    var usePerGlyphSpacing = Math.Abs(letterSpacingPx) > 1e-4f;
                    SKPaint? decorationPaint = null;
                    if (element.IsUnderline || element.IsStrikethrough)
                    {
                        decorationPaint = new SKPaint
                        {
                            Color = element.InvertColors ? SKColors.White : SKColors.Black,
                            IsAntialias = false,
                            Style = SKPaintStyle.Stroke,
                            StrokeCap = SKStrokeCap.Butt
                        };
                    }

                    try
                    {
                        for (var i = 0; i < layout.Lines.Count; i++)
                        {
                            var line = layout.Lines[i];
                            var span = TextLayoutEngine.MeasureLineHorizontalSpan(line, paint, letterSpacingPx);
                            var lineW = span.Width;
                            float drawX = contentLeft;
                            if (element.Alignment == TextAlignment.Center)
                            {
                                drawX = contentLeft + ((contentW - lineW) / 2f);
                            }
                            else if (element.Alignment == TextAlignment.Right)
                            {
                                drawX = contentLeft + (contentW - lineW);
                            }

                            var drawY = contentTop + verticalOffset + baselineOffset + (i * layout.LineHeightPx);
                            if (!usePerGlyphSpacing)
                            {
                                canvas.DrawText(line, drawX, drawY, paint);
                            }
                            else
                            {
                                var graphemes = TextLayoutEngine.SplitGraphemes(line);
                                var cursorX = drawX - span.MinX;
                                for (var g = 0; g < graphemes.Count; g++)
                                {
                                    var token = graphemes[g];
                                    canvas.DrawText(token, cursorX, drawY, paint);
                                    cursorX += paint.MeasureText(token) + letterSpacingPx;
                                }
                            }

                            if (decorationPaint != null && lineW > 0.5f)
                            {
                                var xStart = (float)Math.Floor(drawX);
                                var xEnd = (float)Math.Ceiling(drawX + lineW);
                                if (element.IsUnderline)
                                {
                                    decorationPaint.StrokeWidth = underlineThicknessPx;
                                    var uY = (float)Math.Round(drawY + underlineOffset, MidpointRounding.AwayFromZero) + ((underlineThicknessPx % 2 == 1) ? 0.5f : 0f);
                                    canvas.DrawLine(xStart, uY, xEnd, uY, decorationPaint);
                                }

                                if (element.IsStrikethrough)
                                {
                                    decorationPaint.StrokeWidth = strikeThicknessPx;
                                    var sY = (float)Math.Round(drawY + strikeOffset, MidpointRounding.AwayFromZero) + ((strikeThicknessPx % 2 == 1) ? 0.5f : 0f);
                                    canvas.DrawLine(xStart, sY, xEnd, sY, decorationPaint);
                                }
                            }
                        }
                    }
                    finally
                    {
                        decorationPaint?.Dispose();
                    }
                }
                finally
                {
                    if (clipToContent)
                    {
                        canvas.Restore();
                    }
                }
            }
        }

        private static SKTypeface? ResolveFallbackTypefaceIfNeeded(SKTypeface? primary, string text, SKFontStyle style)
        {
            if (string.IsNullOrEmpty(text))
            {
                return null;
            }

            if (primary != null && primary.ContainsGlyphs(text))
            {
                return null;
            }

            foreach (var ch in text)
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

        private void DrawBarcode(
            SKCanvas canvas,
            BarcodeElement element,
            string data,
            IReadOnlyList<string>? segmentValues,
            int drawW,
            int drawH,
            RenderOptions options)
        {
            if (string.IsNullOrEmpty(data) && options.AllowEmptyBarcodePlaceholder)
            {
                options.OnNonFatalIssue?.Invoke(AutoLabelErrorCode.BarcodeDataInvalid, "条码数据不能为空。", element.Id);
                DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, "无条码数据");
                return;
            }

            // Defensive T2.8-P2 parameter validation (ADR-0004)
            var p2ParamError = ValidateBarcodeP2RenderParameters(element);
            if (p2ParamError != null)
            {
                if (options.Mode == RenderMode.Preview && !options.ThrowOnBarcodeDataInvalid)
                {
                    options.OnNonFatalIssue?.Invoke(AutoLabelErrorCode.TemplateCorrupted, p2ParamError, element.Id);
                    DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, "条码参数无效");
                    return;
                }
                throw new AutoLabelException(AutoLabelErrorCode.TemplateCorrupted, p2ParamError, elementId: element.Id);
            }

            EncodedBarcodeMatrix encoded;
            try
            {
                encoded = _barcodeEncoder.Encode(element, data);
            }
            catch (AutoLabelException) when (options.Mode == RenderMode.Preview && !options.ThrowOnBarcodeDataInvalid)
            {
                DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, string.IsNullOrEmpty(data) ? "无条码数据" : "条码数据无效");
                return;
            }

            var isPrint = options.Mode == RenderMode.Print1bpp;
            var hriText = BarcodeHriFormatter.FormatDisplayHri(element, encoded, data, segmentValues);
            var hasVisibleHri = element.ShowHumanReadableText && !string.IsNullOrEmpty(hriText);
            SKPaint? hriPaint = null;
            SKTypeface? hriTypeface = null;
            SKTypeface? hriFallbackTypeface = null;

            try
            {
                if (hasVisibleHri)
                {
                    var hriStyle = new SKFontStyle(
                        element.HriIsBold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal,
                        SKFontStyleWidth.Normal,
                        element.HriIsItalic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
                    hriTypeface = SKTypeface.FromFamilyName(element.HriFontFamily, hriStyle);
                    hriFallbackTypeface = ResolveFallbackTypefaceIfNeeded(hriTypeface, hriText, hriStyle);
                    hriPaint = new SKPaint
                    {
                        Typeface = hriFallbackTypeface ?? hriTypeface,
                        TextSize = (float)(element.HriFontSizePt / 72.0 * options.Dpi),
                        Color = element.InvertColors ? SKColors.White : SKColors.Black,
                        IsAntialias = !isPrint && !element.InvertColors,
                        SubpixelText = !isPrint && !element.InvertColors
                    };
                }

                var hasBorder = element.BorderEnabled;
                var borderStrokePx = hasBorder ? Math.Max(1, MmToDots(element.BorderWidthMm, options.Dpi)) : 0;
                var borderPaddingPx = hasBorder ? Math.Max(0, MmToDots(element.BorderPaddingMm, options.Dpi)) : 0;
                var borderRadiusPx = hasBorder ? Math.Max(0, MmToDots(element.BorderCornerRadiusMm, options.Dpi)) : 0;
                var contentInsetPx = hasBorder ? (borderStrokePx + borderPaddingPx) : 0;

                var contentLeft = contentInsetPx;
                var contentTop = contentInsetPx;
                var contentW = drawW - (2 * contentInsetPx);
                var contentH = drawH - (2 * contentInsetPx);

                if (hasBorder && (contentW <= 0 || contentH <= 0))
                {
                    ReportOrThrowBarcodeTooSmall(options, element.Id, "条码边框线宽与内边距过大，无法容纳完整条码与静区。");
                    DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, "边框空间不足");
                    return;
                }

                var hriBlockH = 0;
                var symbolTop = hasBorder ? contentTop : 0;
                var symbolH = hasBorder ? contentH : Math.Max(1, drawH);

                if (hasBorder && hriPaint != null)
                {
                    hriBlockH = (int)Math.Ceiling(-hriPaint.FontMetrics.Ascent + hriPaint.FontMetrics.Descent) + 4;
                    symbolH = contentH - hriBlockH;
                    if (element.HriPosition == HriPosition.Top)
                    {
                        symbolTop = contentTop + hriBlockH;
                    }

                    if (symbolH <= 0)
                    {
                        ReportOrThrowBarcodeTooSmall(options, element.Id, "条码外框高度不足以同时容纳边框、内边距、静区、符号与可读文本。");
                        DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, "边框空间不足");
                        return;
                    }
                }

                var fixedXMode = element.XDimensionMm.HasValue && element.XDimensionMm.Value > 0;
                var thresholds = options.ClarityThresholds ?? new BarcodeClarityThresholds();
                var isP2Layout = hasBorder || element.InvertColors;
                var bwr = element.BarWidthReductionDots;

                int renderedLeftPx;
                int renderedWidthPx;
                int renderedBottomPx = symbolTop + symbolH;
                int invBoxLeft = contentLeft;
                int invBoxRight = contentLeft + contentW;
                int invBoxTop = symbolTop;
                int invBoxBottom = symbolTop + symbolH;

                using (var blackFillPaint = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill })
                using (var barPaint = new SKPaint { Color = element.InvertColors ? SKColors.White : SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill })
                {
                    var matrix = encoded.Matrix;

                    if (!encoded.Is2D)
                    {
                        var useDualWidth = encoded.DualWidthIsWideRuns != null &&
                                           BarcodeLayoutCalculator.SupportsWideToNarrowRatio(element.Symbology);
                        var ratio = element.WideToNarrowRatio ?? 2.5;
                        var hasBearer = element.Symbology == BarcodeSymbology.Itf14 &&
                                        element.Itf14BearerBar != Itf14BearerBarMode.None;
                        var isRectBearer = hasBearer && element.Itf14BearerBar == Itf14BearerBarMode.Rectangle;

                        int modulePx;
                        int widePx;
                        int totalBarPx;

                        if (fixedXMode)
                        {
                            var exactDots = element.XDimensionMm!.Value / 25.4 * options.Dpi;
                            if (exactDots < thresholds.Min1DDotsPerModule)
                            {
                                ReportOrThrowBarcodeTooSmall(
                                    options,
                                    element.Id,
                                    $"一维码 {encoded.Symbology} 在当前分辨率下尺寸(X)过小（单模块 {exactDots:F2} dots）。");
                            }

                            modulePx = Math.Max(1, MmToDots(element.XDimensionMm.Value, options.Dpi));
                            widePx = Math.Max(modulePx + 1, (int)Math.Round(modulePx * ratio, MidpointRounding.AwayFromZero));
                            totalBarPx = useDualWidth
                                ? ComputeDualWidthTotalPx(encoded.DualWidthIsWideRuns!, modulePx, widePx)
                                : modulePx * matrix.Width;
                        }
                        else
                        {
                            var quietModules = 10;
                            var extraBearerModules = isRectBearer ? 2 : 0;
                            var totalPadModules = 2 * (quietModules + extraBearerModules);
                            var availW = isP2Layout ? contentW : drawW;
                            var effectiveW = Math.Max(1, availW - totalPadModules);
                            if (options.ThrowOnLowBarcodeClarity)
                            {
                                _barcodeEncoder.ValidateClarity(encoded, effectiveW, symbolH, thresholds, element.Id);
                            }
                            else if (options.OnNonFatalIssue != null)
                            {
                                try
                                {
                                    _barcodeEncoder.ValidateClarity(encoded, effectiveW, symbolH, thresholds, element.Id);
                                }
                                catch (AutoLabelException ex) when (ex.ErrorCode == AutoLabelErrorCode.BarcodeTooSmall)
                                {
                                    options.OnNonFatalIssue(ex.ErrorCode, ex.Message, ex.ElementId);
                                }
                            }

                            if (isRectBearer || isP2Layout)
                            {
                                var coreUnits = useDualWidth
                                    ? BarcodeLayoutCalculator.ComputeDualWidthUnits(encoded.DualWidthIsWideRuns!, ratio)
                                    : matrix.Width;
                                var totalSpanUnits = coreUnits + totalPadModules;
                                modulePx = Math.Max(1, (int)Math.Floor(availW / Math.Max(1.0, totalSpanUnits)));
                                widePx = Math.Max(modulePx + 1, (int)Math.Round(modulePx * ratio, MidpointRounding.AwayFromZero));
                                totalBarPx = useDualWidth
                                    ? ComputeDualWidthTotalPx(encoded.DualWidthIsWideRuns!, modulePx, widePx)
                                    : modulePx * matrix.Width;
                                if (useDualWidth && !element.WideToNarrowRatio.HasValue &&
                                    (totalBarPx + (totalPadModules * modulePx)) > availW)
                                {
                                    useDualWidth = false;
                                    totalBarPx = modulePx * matrix.Width;
                                }
                            }
                            else if (useDualWidth && element.WideToNarrowRatio.HasValue)
                            {
                                var totalUnits = BarcodeLayoutCalculator.ComputeDualWidthUnits(encoded.DualWidthIsWideRuns!, ratio);
                                modulePx = Math.Max(1, (int)Math.Floor(effectiveW / Math.Max(1.0, totalUnits)));
                                widePx = Math.Max(modulePx + 1, (int)Math.Round(modulePx * ratio, MidpointRounding.AwayFromZero));
                                totalBarPx = ComputeDualWidthTotalPx(encoded.DualWidthIsWideRuns!, modulePx, widePx);
                            }
                            else
                            {
                                modulePx = Math.Max(1, effectiveW / matrix.Width);
                                widePx = Math.Max(modulePx + 1, (int)Math.Round(modulePx * ratio, MidpointRounding.AwayFromZero));
                                totalBarPx = useDualWidth
                                    ? ComputeDualWidthTotalPx(encoded.DualWidthIsWideRuns!, modulePx, widePx)
                                    : modulePx * matrix.Width;
                                if (useDualWidth && totalBarPx > effectiveW)
                                {
                                    // Keep auto-fit within bounding box
                                    useDualWidth = false;
                                    totalBarPx = modulePx * matrix.Width;
                                }
                            }
                        }

                        // BWR check: every bar after reduction must be >= 1 dot and >= thresholds.Min1DDotsPerModule
                        var minReducedBarDots = Math.Max(1.0, thresholds.Min1DDotsPerModule);
                        if (bwr > 0 && (modulePx - bwr) < minReducedBarDots)
                        {
                            ReportOrThrowBarcodeTooSmall(
                                options,
                                element.Id,
                                $"一维码 {encoded.Symbology} 条宽削减（BWR={bwr} dots）后最窄实条宽度（{modulePx - bwr} dots）低于最小清晰度阈值（{minReducedBarDots:0.##} dots，当前单模块 {modulePx} dots）。");
                            DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, "BWR 削减过大");
                            return;
                        }

                        var quietPx = 10 * modulePx;
                        var quietYPx = element.InvertColors ? Math.Max(2, 2 * modulePx) : 0;
                        var bearerPx = hasBearer ? Math.Max(1, 2 * modulePx) : 0;
                        var fullRequiredW = isRectBearer
                            ? totalBarPx + (2 * (quietPx + bearerPx))
                            : totalBarPx + (2 * quietPx);

                        if (isP2Layout && fullRequiredW > contentW)
                        {
                            ReportOrThrowBarcodeTooSmall(
                                options,
                                element.Id,
                                $"一维码 {encoded.Symbology} 外框宽度不足以容纳完整条码、静区与边框/内边距（需要 {fullRequiredW} dots，可用 {contentW} dots）。");
                            DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, "条码空间不足");
                            return;
                        }

                        int startX;
                        int bearerBoxLeft;
                        int bearerBoxRight;

                        if (isRectBearer)
                        {
                            var fullBoxPx = totalBarPx + (2 * (quietPx + bearerPx));
                            bearerBoxLeft = contentLeft + Math.Max(0, (contentW - fullBoxPx) / 2);
                            startX = bearerBoxLeft + quietPx + bearerPx;
                            bearerBoxRight = bearerBoxLeft + fullBoxPx;
                        }
                        else if (isP2Layout)
                        {
                            var fullBoxLeft = contentLeft + Math.Max(0, (contentW - fullRequiredW) / 2);
                            startX = fullBoxLeft + quietPx;
                            bearerBoxLeft = startX;
                            bearerBoxRight = startX + totalBarPx;
                        }
                        else
                        {
                            startX = Math.Max(0, (drawW - totalBarPx) / 2);
                            bearerBoxLeft = startX;
                            bearerBoxRight = startX + totalBarPx;
                        }

                        renderedLeftPx = startX;
                        renderedWidthPx = totalBarPx;

                        var barTop = symbolTop + quietYPx;
                        var barBottom = symbolTop + symbolH - quietYPx;

                        if (hasBearer && (barBottom - barTop) > (bearerPx * 2 + 2))
                        {
                            barTop += bearerPx;
                            barBottom -= bearerPx;
                        }

                        if (isP2Layout && (barBottom - barTop) < Math.Max(1, modulePx))
                        {
                            ReportOrThrowBarcodeTooSmall(
                                options,
                                element.Id,
                                $"一维码 {encoded.Symbology} 外框高度不足以容纳完整条码、静区与边框/内边距。");
                            DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, "条码空间不足");
                            return;
                        }

                        var barHeight = Math.Max(1, barBottom - barTop);

                        if (element.InvertColors)
                        {
                            invBoxLeft = isRectBearer ? bearerBoxLeft : (startX - quietPx);
                            invBoxRight = isRectBearer ? bearerBoxRight : (startX + totalBarPx + quietPx);
                            invBoxTop = symbolTop;
                            invBoxBottom = symbolTop + symbolH;
                            canvas.DrawRect(invBoxLeft, invBoxTop, invBoxRight - invBoxLeft, invBoxBottom - invBoxTop, blackFillPaint);
                        }

                        var leftTrim = bwr / 2;

                        if (useDualWidth)
                        {
                            var runs = encoded.DualWidthIsWideRuns!;
                            var curX = startX;
                            for (var i = 0; i < runs.Length; i++)
                            {
                                var runPx = runs[i] ? widePx : modulePx;
                                if ((i & 1) == 0)
                                {
                                    var drawBarW = Math.Max(1, runPx - bwr);
                                    canvas.DrawRect(curX + leftTrim, barTop, drawBarW, barHeight, barPaint);
                                }
                                curX += runPx;
                            }
                        }
                        else
                        {
                            var extendGuard = element.EanUpcExtendGuardBars && IsEanOrUpc(element.Symbology);
                            var guardExtPx = extendGuard ? Math.Min(5 * modulePx, Math.Max(1, barHeight / 3)) : 0;
                            var dataBarHeight = Math.Max(1, barHeight - guardExtPx);

                            var mx = 0;
                            while (mx < matrix.Width)
                            {
                                if (!matrix[mx, 0])
                                {
                                    mx++;
                                    continue;
                                }

                                var runStart = mx;
                                var isGuard = extendGuard && IsGuardBarModule(element.Symbology, mx, matrix.Width);
                                mx++;
                                while (mx < matrix.Width && matrix[mx, 0] &&
                                       (!extendGuard || IsGuardBarModule(element.Symbology, mx, matrix.Width) == isGuard))
                                {
                                    mx++;
                                }

                                var runPx = (mx - runStart) * modulePx;
                                var drawBarW = Math.Max(1, runPx - bwr);
                                var h = isGuard ? barHeight : dataBarHeight;
                                canvas.DrawRect(startX + (runStart * modulePx) + leftTrim, barTop, drawBarW, h, barPaint);
                            }
                        }

                        if (hasBearer)
                        {
                            var boxWidth = Math.Max(1, bearerBoxRight - bearerBoxLeft);
                            var bearerTopY = symbolTop + quietYPx;
                            var bearerTotalH = Math.Max(1, symbolH - (2 * quietYPx));

                            // Top and bottom bearer bars
                            canvas.DrawRect(bearerBoxLeft, bearerTopY, boxWidth, bearerPx, barPaint);
                            canvas.DrawRect(bearerBoxLeft, bearerTopY + bearerTotalH - bearerPx, boxWidth, bearerPx, barPaint);

                            if (isRectBearer)
                            {
                                // Left and right vertical bearer bars outside the 10X quiet zone
                                canvas.DrawRect(bearerBoxLeft, bearerTopY, bearerPx, bearerTotalH, barPaint);
                                canvas.DrawRect(bearerBoxRight - bearerPx, bearerTopY, bearerPx, bearerTotalH, barPaint);
                            }
                        }
                    }
                    else
                    {
                        var rowMult = element.Symbology == BarcodeSymbology.Pdf417
                            ? Math.Max(1, Math.Min(10, element.Pdf417RowHeightMultiplier))
                            : 1;
                        var quietModules = 2;

                        int modulePx;
                        int rowHeightPx;

                        if (fixedXMode)
                        {
                            var exactDots = element.XDimensionMm!.Value / 25.4 * options.Dpi;
                            if (exactDots < thresholds.Min2DDotsPerModule)
                            {
                                ReportOrThrowBarcodeTooSmall(
                                    options,
                                    element.Id,
                                    $"二维码 {encoded.Symbology} 在当前分辨率下尺寸(X)过小（单模块 {exactDots:F2} dots）。");
                            }

                            modulePx = Math.Max(1, MmToDots(element.XDimensionMm.Value, options.Dpi));
                            rowHeightPx = modulePx * rowMult;
                        }
                        else
                        {
                            var availW = isP2Layout ? contentW : drawW;
                            var effectiveW = Math.Max(1, availW - (quietModules * 2));
                            var effectiveH = Math.Max(1, symbolH - (quietModules * 2));
                            if (options.ThrowOnLowBarcodeClarity)
                            {
                                _barcodeEncoder.ValidateClarity(encoded, effectiveW, effectiveH, thresholds, element.Id);
                            }
                            else if (options.OnNonFatalIssue != null)
                            {
                                try
                                {
                                    _barcodeEncoder.ValidateClarity(encoded, effectiveW, effectiveH, thresholds, element.Id);
                                }
                                catch (AutoLabelException ex) when (ex.ErrorCode == AutoLabelErrorCode.BarcodeTooSmall)
                                {
                                    options.OnNonFatalIssue(ex.ErrorCode, ex.Message, ex.ElementId);
                                }
                            }

                            if (isP2Layout)
                            {
                                modulePx = Math.Max(1, Math.Min(
                                    availW / Math.Max(1, matrix.Width + (quietModules * 2)),
                                    symbolH / Math.Max(1, (matrix.Height * rowMult) + (quietModules * 2))));
                            }
                            else
                            {
                                modulePx = Math.Max(1, Math.Min(effectiveW / matrix.Width, effectiveH / (matrix.Height * rowMult)));
                            }
                            rowHeightPx = modulePx * rowMult;
                        }

                        var quietPx = quietModules * modulePx;
                        var totalW = modulePx * matrix.Width;
                        var totalH = rowHeightPx * matrix.Height;
                        var fullRequiredW = totalW + (2 * quietPx);
                        var fullRequiredH = totalH + (2 * quietPx);

                        if (isP2Layout && (fullRequiredW > contentW || fullRequiredH > symbolH))
                        {
                            ReportOrThrowBarcodeTooSmall(
                                options,
                                element.Id,
                                $"二维码 {encoded.Symbology} 外框尺寸不足以容纳完整符号、静区与边框/内边距（需要 {fullRequiredW}×{fullRequiredH} dots，可用 {contentW}×{symbolH} dots）。");
                            DrawInvalidBarcodePreviewPlaceholder(canvas, drawW, drawH, "条码空间不足");
                            return;
                        }

                        var startX = contentLeft + (contentW >= totalW ? (contentW - totalW) / 2 : 0);
                        var startY = symbolTop + (symbolH >= totalH ? (symbolH - totalH) / 2 : 0);

                        renderedLeftPx = startX;
                        renderedWidthPx = totalW;
                        renderedBottomPx = Math.Max(symbolTop + symbolH, startY + totalH);

                        if (element.InvertColors)
                        {
                            invBoxLeft = startX - quietPx;
                            invBoxRight = startX + totalW + quietPx;
                            invBoxTop = startY - quietPx;
                            invBoxBottom = startY + totalH + quietPx;
                            canvas.DrawRect(invBoxLeft, invBoxTop, invBoxRight - invBoxLeft, invBoxBottom - invBoxTop, blackFillPaint);
                        }

                        for (var my = 0; my < matrix.Height; my++)
                        {
                            for (var mx = 0; mx < matrix.Width; mx++)
                            {
                                if (matrix[mx, my])
                                {
                                    canvas.DrawRect(
                                        startX + (mx * modulePx),
                                        startY + (my * rowHeightPx),
                                        modulePx,
                                        rowHeightPx,
                                        barPaint);
                                }
                            }
                        }
                    }

                    if (hasVisibleHri && hriPaint != null)
                    {
                        var textW = hriPaint.MeasureText(hriText);
                        float textX;
                        switch (element.HriAlignment)
                        {
                            case BarcodeHriAlignment.Left:
                                textX = renderedLeftPx;
                                break;
                            case BarcodeHriAlignment.Right:
                                textX = renderedLeftPx + renderedWidthPx - textW;
                                break;
                            default:
                                textX = renderedLeftPx + ((renderedWidthPx - textW) / 2f);
                                break;
                        }

                        float textY;
                        if (hasBorder)
                        {
                            var hriStripTop = element.HriPosition == HriPosition.Top
                                ? contentTop
                                : (contentTop + contentH - hriBlockH);
                            if (element.InvertColors)
                            {
                                canvas.DrawRect(invBoxLeft, hriStripTop, invBoxRight - invBoxLeft, hriBlockH, blackFillPaint);
                            }
                            textY = hriStripTop + 2 - hriPaint.FontMetrics.Ascent;
                        }
                        else
                        {
                            textY = element.HriPosition == HriPosition.Top
                                ? -hriPaint.FontMetrics.Descent - 2
                                : renderedBottomPx - hriPaint.FontMetrics.Ascent + 2;

                            if (element.InvertColors)
                            {
                                var hriH = (float)Math.Ceiling(-hriPaint.FontMetrics.Ascent + hriPaint.FontMetrics.Descent) + 4f;
                                var hriBgTop = element.HriPosition == HriPosition.Top
                                    ? invBoxTop - hriH
                                    : invBoxBottom;
                                textY = hriBgTop + 2 - hriPaint.FontMetrics.Ascent;
                                canvas.DrawRect(invBoxLeft, hriBgTop, invBoxRight - invBoxLeft, hriH, blackFillPaint);
                            }
                        }

                        textX += MmToDots(element.HriOffsetXMm, options.Dpi);
                        textY += MmToDots(element.HriOffsetYMm, options.Dpi);

                        canvas.DrawText(hriText, textX, textY, hriPaint);
                    }
                }

                if (hasBorder)
                {
                    DrawBarcodeBorder(canvas, drawW, drawH, borderStrokePx, borderRadiusPx, element.BorderDashStyle);
                }
            }
            finally
            {
                hriPaint?.Dispose();
                hriFallbackTypeface?.Dispose();
                hriTypeface?.Dispose();
            }
        }

        private static string? ValidateBarcodeP2RenderParameters(BarcodeElement element)
        {
            if (element.BarWidthReductionDots < 0)
            {
                return "条码条宽削减（BWR）点数不能为负数。";
            }
            if (element.BarWidthReductionDots > 0 && BarcodeElement.Is2DSymbology(element.Symbology))
            {
                return $"二维条码（{element.Symbology}）不支持条宽削减（BWR），点数必须为 0。";
            }
            if (!Enum.IsDefined(typeof(ShapeDashStyle), element.BorderDashStyle))
            {
                return "条码边框线型枚举值无效。";
            }
            if (!Enum.IsDefined(typeof(BarcodePrintMethod), element.PrintMethod))
            {
                return "条码热敏打印方式枚举值无效。";
            }
            if (double.IsNaN(element.BorderWidthMm) || double.IsInfinity(element.BorderWidthMm) || element.BorderWidthMm < 0)
            {
                return "条码边框线宽必须为不小于 0 的有限数值。";
            }
            if (element.BorderEnabled && element.BorderWidthMm <= 0)
            {
                return "启用条码边框时，边框线宽必须大于 0。";
            }
            if (double.IsNaN(element.BorderPaddingMm) || double.IsInfinity(element.BorderPaddingMm) || element.BorderPaddingMm < 0)
            {
                return "条码边框内边距必须为不小于 0 的有限数值。";
            }
            if (double.IsNaN(element.BorderCornerRadiusMm) || double.IsInfinity(element.BorderCornerRadiusMm) || element.BorderCornerRadiusMm < 0)
            {
                return "条码边框圆角半径必须为不小于 0 的有限数值。";
            }
            if (element.BorderCornerRadiusMm > 0)
            {
                var shortSide = Math.Min(element.WidthMm, element.HeightMm);
                if (double.IsNaN(shortSide) || double.IsInfinity(shortSide) || shortSide <= 0 ||
                    element.BorderCornerRadiusMm > (shortSide / 2.0) + 1e-9)
                {
                    return "条码边框圆角半径不能超过外框短边的一半。";
                }
            }
            return null;
        }

        private static void ReportOrThrowBarcodeTooSmall(RenderOptions options, string? elementId, string message)
        {
            if (options.ThrowOnLowBarcodeClarity)
            {
                throw new AutoLabelException(AutoLabelErrorCode.BarcodeTooSmall, message, elementId: elementId);
            }
            options.OnNonFatalIssue?.Invoke(AutoLabelErrorCode.BarcodeTooSmall, message, elementId);
        }

        private static void DrawBarcodeBorder(
            SKCanvas canvas,
            int drawW,
            int drawH,
            int strokePx,
            int radiusPx,
            ShapeDashStyle dashStyle)
        {
            var halfStroke = strokePx / 2f;
            var left = halfStroke;
            var top = halfStroke;
            var right = Math.Max(left + 0.5f, drawW - halfStroke);
            var bottom = Math.Max(top + 0.5f, drawH - halfStroke);
            var rect = new SKRect(left, top, right, bottom);

            using (var path = new SKPath())
            {
                if (radiusPx > 0)
                {
                    var maxR = Math.Min(rect.Width, rect.Height) / 2f;
                    var r = Math.Min((float)radiusPx, maxR);
                    path.AddRoundRect(rect, r, r);
                }
                else
                {
                    path.AddRect(rect);
                }

                using (var dashEffect = ShapeGeometryBuilder.CreateDashEffect(dashStyle, strokePx))
                using (var borderPaint = new SKPaint
                {
                    Color = SKColors.Black,
                    StrokeWidth = strokePx,
                    IsAntialias = false,
                    Style = SKPaintStyle.Stroke,
                    StrokeJoin = SKStrokeJoin.Miter,
                    StrokeCap = SKStrokeCap.Butt,
                    PathEffect = dashEffect
                })
                {
                    canvas.DrawPath(path, borderPaint);
                }
            }
        }

        /// <summary>
        /// Renders a single <see cref="BarcodeElement"/> to a pure 1bpp bitmap for whole-object ZPL ^GFA fallback.
        /// Returns extra top/left pixel overhang offsets so callers can align ^FO accurately when HRI extends outside the bar box.
        /// </summary>
        public SKBitmap RenderBarcodeElement1bpp(
            LabelTemplate template,
            BarcodeElement element,
            ExpandedLabelData labelData,
            int dpi,
            out int offsetXAdjustmentPx,
            out int offsetYAdjustmentPx)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (labelData == null) throw new ArgumentNullException(nameof(labelData));
            if (dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi));

            var w = Math.Max(1, MmToDots(element.WidthMm, dpi));
            var h = Math.Max(1, MmToDots(element.HeightMm, dpi));

            // Reserve overhang for non-bordered HRI so ^GFA never clips HRI text
            var extraTop = 0;
            var extraBottom = 0;
            var extraLeft = 0;
            var extraRight = 0;
            if (!element.BorderEnabled && element.ShowHumanReadableText)
            {
                var hriPad = Math.Max(8, (int)Math.Ceiling(element.HriFontSizePt / 72.0 * dpi * 1.6) + 6);
                switch (element.Rotation)
                {
                    case RotationDegrees.Deg90:
                        if (element.HriPosition == HriPosition.Top) extraRight = hriPad;
                        else extraLeft = hriPad;
                        break;
                    case RotationDegrees.Deg180:
                        if (element.HriPosition == HriPosition.Top) extraBottom = hriPad;
                        else extraTop = hriPad;
                        break;
                    case RotationDegrees.Deg270:
                        if (element.HriPosition == HriPosition.Top) extraLeft = hriPad;
                        else extraRight = hriPad;
                        break;
                    default:
                        if (element.HriPosition == HriPosition.Top) extraTop = hriPad;
                        else extraBottom = hriPad;
                        break;
                }
            }

            offsetXAdjustmentPx = -extraLeft;
            offsetYAdjustmentPx = -extraTop;

            var bmpW = Math.Max(1, w + extraLeft + extraRight);
            var bmpH = Math.Max(1, h + extraTop + extraBottom);
            var options = new RenderOptions { Dpi = dpi, Mode = RenderMode.Print1bpp };

            var data = _expander.ResolveElementContent(template, element, labelData);
            var segmentValues = SegmentValueResolver.ResolveElementSegmentValues(template, element, labelData);

            var bitmap = new SKBitmap(bmpW, bmpH, SKColorType.Bgra8888, SKAlphaType.Premul);
            try
            {
                using (var canvas = new SKCanvas(bitmap))
                {
                    canvas.Clear(SKColors.White);
                    ApplyElementRotation(canvas, extraLeft, extraTop, w, h, element.Rotation, out var drawW, out var drawH);
                    DrawBarcode(canvas, element, data, segmentValues, drawW, drawH, options);
                }

                BinarizeInPlace(bitmap);
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static void DrawInvalidBarcodePreviewPlaceholder(SKCanvas canvas, int drawW, int drawH, string label)
        {
            var rect = new SKRect(0.5f, 0.5f, Math.Max(1.5f, drawW - 0.5f), Math.Max(1.5f, drawH - 0.5f));
            using (var bgPaint = new SKPaint { Color = new SKColor(254, 242, 242), Style = SKPaintStyle.Fill })
            {
                canvas.DrawRect(rect, bgPaint);
            }
            using (var borderPaint = new SKPaint
            {
                Color = new SKColor(220, 38, 38),
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 1f,
                IsAntialias = true,
                PathEffect = SKPathEffect.CreateDash(new[] { 4f, 3f }, 0f)
            })
            {
                canvas.DrawRect(rect, borderPaint);
            }

            if (drawW >= 24 && drawH >= 14 && !string.IsNullOrEmpty(label))
            {
                using var tf = SKFontManager.Default.MatchCharacter(label[0]) ?? SKTypeface.Default;
                using var textPaint = new SKPaint
                {
                    Typeface = tf,
                    TextSize = Math.Max(9f, Math.Min(14f, drawH * 0.35f)),
                    Color = new SKColor(185, 28, 28),
                    IsAntialias = true
                };
                var tw = textPaint.MeasureText(label);
                var tx = (drawW - tw) / 2f;
                var ty = (drawH - textPaint.FontMetrics.Ascent - textPaint.FontMetrics.Descent) / 2f;
                canvas.DrawText(label, tx, ty, textPaint);
            }
        }

        private static int ComputeDualWidthTotalPx(bool[] runs, int narrowPx, int widePx)
        {
            var total = 0;
            for (var i = 0; i < runs.Length; i++)
            {
                total += runs[i] ? widePx : narrowPx;
            }
            return total;
        }

        private static bool IsEanOrUpc(BarcodeSymbology symbology) =>
            symbology == BarcodeSymbology.Ean13 ||
            symbology == BarcodeSymbology.Ean8 ||
            symbology == BarcodeSymbology.UpcA ||
            symbology == BarcodeSymbology.UpcE;

        private static bool IsGuardBarModule(BarcodeSymbology symbology, int mx, int totalWidth)
        {
            // Standard ISO/IEC 15420 guard bar positions (start, center, end)
            switch (symbology)
            {
                case BarcodeSymbology.Ean13:
                case BarcodeSymbology.UpcA:
                    // 95 modules: start 0..2, center 45..49, end 92..94
                    return mx <= 2 || (mx >= 45 && mx <= 49) || mx >= totalWidth - 3;

                case BarcodeSymbology.Ean8:
                    // 67 modules: start 0..2, center 31..35, end 64..66
                    return mx <= 2 || (mx >= 31 && mx <= 35) || mx >= totalWidth - 3;

                case BarcodeSymbology.UpcE:
                    // 51 modules: start 0..2, end 45..50
                    return mx <= 2 || mx >= totalWidth - 6;

                default:
                    return false;
            }
        }

        private static void DrawImage(
            SKCanvas canvas,
            ImageElement element,
            IReadOnlyDictionary<string, byte[]>? assets,
            int drawW,
            int drawH,
            RenderOptions options)
        {
            if (assets == null || string.IsNullOrWhiteSpace(element.AssetFileName) ||
                !assets.TryGetValue(element.AssetFileName, out var imgBytes) || imgBytes == null || imgBytes.Length == 0)
            {
                return;
            }

            using (var decoded = SKBitmap.Decode(imgBytes))
            {
                if (decoded == null || decoded.Width <= 0 || decoded.Height <= 0)
                {
                    return;
                }

                SKRect dest;
                if (element.KeepAspectRatio)
                {
                    var scale = Math.Min((float)drawW / decoded.Width, (float)drawH / decoded.Height);
                    var rw = decoded.Width * scale;
                    var rh = decoded.Height * scale;
                    dest = new SKRect((drawW - rw) / 2f, (drawH - rh) / 2f, (drawW + rw) / 2f, (drawH + rh) / 2f);
                }
                else
                {
                    dest = new SKRect(0, 0, drawW, drawH);
                }

                using (var paint = new SKPaint { IsAntialias = options.Mode != RenderMode.Print1bpp, FilterQuality = SKFilterQuality.None })
                {
                    canvas.DrawBitmap(decoded, dest, paint);
                }
            }
        }

        private static void DrawLine(SKCanvas canvas, LineElement element, int drawW, int drawH, RenderOptions options)
        {
            var strokePx = Math.Max(1, MmToDots(element.StrokeThicknessMm, options.Dpi));
            using (var paint = new SKPaint { Color = SKColors.Black, StrokeWidth = strokePx, IsAntialias = false, Style = SKPaintStyle.Stroke })
            {
                switch (element.EffectiveOrientation)
                {
                    case LineOrientation.Horizontal:
                    {
                        var cy = drawH / 2f;
                        canvas.DrawLine(0, cy, drawW, cy, paint);
                        break;
                    }
                    case LineOrientation.Vertical:
                    {
                        var cx = drawW / 2f;
                        canvas.DrawLine(cx, 0, cx, drawH, paint);
                        break;
                    }
                    case LineOrientation.DiagonalTopLeftToBottomRight:
                        canvas.DrawLine(0, 0, drawW, drawH, paint);
                        break;
                    case LineOrientation.DiagonalBottomLeftToTopRight:
                        canvas.DrawLine(0, drawH, drawW, 0, paint);
                        break;
                    default:
                    {
                        var cy = drawH / 2f;
                        canvas.DrawLine(0, cy, drawW, cy, paint);
                        break;
                    }
                }
            }
        }

        public static SKBitmap RenderShapeElement1bpp(RectElement element, int dpi)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));
            if (dpi <= 0) throw new ArgumentOutOfRangeException(nameof(dpi));

            var w = Math.Max(1, MmToDots(element.WidthMm, dpi));
            var h = Math.Max(1, MmToDots(element.HeightMm, dpi));
            var options = new RenderOptions { Dpi = dpi, Mode = RenderMode.Print1bpp };

            var bitmap = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            try
            {
                using (var canvas = new SKCanvas(bitmap))
                {
                    canvas.Clear(SKColors.White);
                    ApplyElementRotation(canvas, 0, 0, w, h, element.Rotation, out var drawW, out var drawH);
                    DrawRect(canvas, element, drawW, drawH, options);
                }

                BinarizeInPlace(bitmap);
                return bitmap;
            }
            catch
            {
                bitmap.Dispose();
                throw;
            }
        }

        private static void DrawRect(SKCanvas canvas, RectElement element, int drawW, int drawH, RenderOptions options)
        {
            var canFill = RectElement.ShapeSupportsFill(element.ShapeKind, element.ArcClosure);
            var shouldFill = element.IsFilled && canFill;
            var strokePx = element.StrokeThicknessMm > 0
                ? Math.Max(1, MmToDots(element.StrokeThicknessMm, options.Dpi))
                : 0;
            var shouldStroke = strokePx > 0 || !shouldFill;
            var effectiveStrokePx = shouldStroke ? Math.Max(1, strokePx) : 0;

            using (var path = ShapeGeometryBuilder.BuildPath(element, drawW, drawH, effectiveStrokePx, options.Dpi))
            {
                if (shouldFill)
                {
                    using (var fillPaint = new SKPaint
                    {
                        Color = SKColors.Black,
                        Style = SKPaintStyle.Fill,
                        IsAntialias = false
                    })
                    {
                        canvas.DrawPath(path, fillPaint);
                    }
                }

                if (shouldStroke)
                {
                    using (var dashEffect = ShapeGeometryBuilder.CreateDashEffect(element.DashStyle, effectiveStrokePx))
                    using (var strokePaint = new SKPaint
                    {
                        Color = SKColors.Black,
                        StrokeWidth = effectiveStrokePx,
                        IsAntialias = false,
                        Style = SKPaintStyle.Stroke,
                        StrokeJoin = SKStrokeJoin.Miter,
                        StrokeCap = SKStrokeCap.Butt,
                        PathEffect = dashEffect
                    })
                    {
                        canvas.DrawPath(path, strokePaint);
                    }
                }
            }
        }

        public static void BinarizeInPlace(SKBitmap bitmap)
        {
            if (bitmap == null) throw new ArgumentNullException(nameof(bitmap));

            var width = bitmap.Width;
            var height = bitmap.Height;
            if (width <= 0 || height <= 0)
            {
                return;
            }

            if (bitmap.ColorType == SKColorType.Bgra8888)
            {
                var basePtr = bitmap.GetPixels();
                if (basePtr != IntPtr.Zero)
                {
                    var rowBytes = bitmap.RowBytes;
                    var rowBuffer = new byte[rowBytes];
                    for (var y = 0; y < height; y++)
                    {
                        var rowPtr = IntPtr.Add(basePtr, y * rowBytes);
                        System.Runtime.InteropServices.Marshal.Copy(rowPtr, rowBuffer, 0, rowBytes);
                        for (var x = 0; x < width; x++)
                        {
                            var idx = x << 2;
                            var b = rowBuffer[idx];
                            var g = rowBuffer[idx + 1];
                            var r = rowBuffer[idx + 2];
                            // Luminance threshold at 128 -> strictly pure black or pure white (1bpp fidelity)
                            var lum = (r * 299 + g * 587 + b * 114) / 1000;
                            var v = lum < 128 ? (byte)0 : (byte)255;
                            rowBuffer[idx] = v;
                            rowBuffer[idx + 1] = v;
                            rowBuffer[idx + 2] = v;
                            rowBuffer[idx + 3] = 255;
                        }
                        System.Runtime.InteropServices.Marshal.Copy(rowBuffer, 0, rowPtr, rowBytes);
                    }
                    bitmap.NotifyPixelsChanged();
                    return;
                }
            }

            var pixels = bitmap.Pixels;
            for (var i = 0; i < pixels.Length; i++)
            {
                var c = pixels[i];
                // Luminance threshold at 128 -> strictly pure black or pure white (1bpp fidelity)
                var lum = (c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000;
                pixels[i] = lum < 128 ? SKColors.Black : SKColors.White;
            }
            bitmap.Pixels = pixels;
        }
    }
}
