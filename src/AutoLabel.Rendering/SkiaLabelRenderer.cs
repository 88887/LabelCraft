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
        public Action<AutoLabelErrorCode, string, string?>? OnNonFatalIssue { get; set; }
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
            return (int)Math.Round(mm / 25.4 * dpi, MidpointRounding.AwayFromZero);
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
                var missingFonts = _fontChecker.FindMissingFonts(template);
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
                var missingFonts = _fontChecker.FindMissingFonts(template);
                if (missingFonts.Count > 0)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.FontMissing,
                        $"本机缺少模板所用字体：{string.Join(", ", missingFonts)}。");
                }
            }

            var rowWidthPx = Math.Max(1, MmToDots(template.Page.TotalRowWidthMm, options.Dpi));
            var rowHeightPx = Math.Max(1, MmToDots(template.Page.LabelHeightMm, options.Dpi));

            var bitmap = new SKBitmap(rowWidthPx, rowHeightPx, SKColorType.Bgra8888, SKAlphaType.Premul);
            try
            {
                using (var canvas = new SKCanvas(bitmap))
                {
                    canvas.Clear(SKColors.White);
                    var offsetX = MmToDots(template.CalibrationOffset.OffsetXMm, options.Dpi);
                    var offsetY = MmToDots(template.CalibrationOffset.OffsetYMm, options.Dpi);

                    for (var col = 0; col < row.Slots.Length; col++)
                    {
                        var slotData = row.Slots[col];
                        if (slotData == null)
                        {
                            continue; // Blank trailing column
                        }

                        var colOriginMm = col * (template.Page.LabelWidthMm + template.Page.ColumnGapMm);
                        var colOriginPx = MmToDots(colOriginMm, options.Dpi);
                        DrawLabelElements(canvas, template, slotData, assets, options, colOriginPx + offsetX, offsetY);
                    }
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

        private void DrawLabelElements(
            SKCanvas canvas,
            LabelTemplate template,
            ExpandedLabelData labelData,
            IReadOnlyDictionary<string, byte[]>? assets,
            RenderOptions options,
            int originOffsetX,
            int originOffsetY)
        {
            var ordered = template.Elements.OrderBy(e => e.ZIndex).ToList();
            foreach (var element in ordered)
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
                    DrawBarcode(canvas, barcodeEl, _expander.ResolveElementContent(template, barcodeEl, labelData), drawW, drawH, options);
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
                Color = SKColors.Black,
                IsAntialias = !isPrint,
                SubpixelText = !isPrint,
                LcdRenderText = false
            })
            {
                var layout = TextLayoutEngine.LayoutText(text, paint, drawW, drawH, element.LineSpacing, element.WordWrap);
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

                var baselineOffset = -paint.FontMetrics.Ascent;
                for (var i = 0; i < layout.Lines.Count; i++)
                {
                    var line = layout.Lines[i];
                    var lineW = paint.MeasureText(line);
                    float drawX = 0f;
                    if (element.Alignment == TextAlignment.Center)
                    {
                        drawX = (drawW - lineW) / 2f;
                    }
                    else if (element.Alignment == TextAlignment.Right)
                    {
                        drawX = drawW - lineW;
                    }

                    var drawY = baselineOffset + (i * layout.LineHeightPx);
                    canvas.DrawText(line, drawX, drawY, paint);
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
            var hriText = string.IsNullOrEmpty(encoded.DisplayHriText) ? data : encoded.DisplayHriText;
            SKPaint? hriPaint = null;
            SKTypeface? hriTypeface = null;
            SKTypeface? hriFallbackTypeface = null;

            try
            {
                if (element.ShowHumanReadableText)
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
                        Color = SKColors.Black,
                        IsAntialias = !isPrint,
                        SubpixelText = !isPrint
                    };
                }

                var symbolH = Math.Max(1, drawH);
                var symbolTop = 0;
                var fixedXMode = element.XDimensionMm.HasValue && element.XDimensionMm.Value > 0;
                var thresholds = options.ClarityThresholds ?? new BarcodeClarityThresholds();

                int renderedLeftPx;
                int renderedWidthPx;
                int renderedBottomPx = symbolH;

                using (var barPaint = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill })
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
                                var msg = $"一维码 {encoded.Symbology} 在当前分辨率下尺寸(X)过小（单模块 {exactDots:F2} dots）。";
                                if (options.ThrowOnLowBarcodeClarity)
                                {
                                    throw new AutoLabelException(
                                        AutoLabelErrorCode.BarcodeTooSmall,
                                        msg,
                                        elementId: element.Id);
                                }

                                options.OnNonFatalIssue?.Invoke(AutoLabelErrorCode.BarcodeTooSmall, msg, element.Id);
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
                            var effectiveW = Math.Max(1, drawW - totalPadModules);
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

                            if (isRectBearer)
                            {
                                var coreUnits = useDualWidth
                                    ? BarcodeLayoutCalculator.ComputeDualWidthUnits(encoded.DualWidthIsWideRuns!, ratio)
                                    : matrix.Width;
                                var totalSpanUnits = coreUnits + totalPadModules;
                                modulePx = Math.Max(1, (int)Math.Floor(drawW / Math.Max(1.0, totalSpanUnits)));
                                widePx = Math.Max(modulePx + 1, (int)Math.Round(modulePx * ratio, MidpointRounding.AwayFromZero));
                                totalBarPx = useDualWidth
                                    ? ComputeDualWidthTotalPx(encoded.DualWidthIsWideRuns!, modulePx, widePx)
                                    : modulePx * matrix.Width;
                                if (useDualWidth && !element.WideToNarrowRatio.HasValue &&
                                    (totalBarPx + (totalPadModules * modulePx)) > drawW)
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

                        var quietPx = 10 * modulePx;
                        var bearerPx = hasBearer ? Math.Max(1, 2 * modulePx) : 0;
                        int startX;
                        int bearerBoxLeft;
                        int bearerBoxRight;

                        if (isRectBearer)
                        {
                            var fullBoxPx = totalBarPx + (2 * (quietPx + bearerPx));
                            bearerBoxLeft = Math.Max(0, (drawW - fullBoxPx) / 2);
                            startX = bearerBoxLeft + quietPx + bearerPx;
                            bearerBoxRight = bearerBoxLeft + fullBoxPx;
                        }
                        else
                        {
                            startX = Math.Max(0, (drawW - totalBarPx) / 2);
                            bearerBoxLeft = startX;
                            bearerBoxRight = startX + totalBarPx;
                        }

                        renderedLeftPx = startX;
                        renderedWidthPx = totalBarPx;

                        var barTop = symbolTop;
                        var barBottom = symbolTop + symbolH;

                        if (hasBearer && symbolH > (bearerPx * 2 + 2))
                        {
                            barTop += bearerPx;
                            barBottom -= bearerPx;
                        }

                        var barHeight = Math.Max(1, barBottom - barTop);

                        if (useDualWidth)
                        {
                            var runs = encoded.DualWidthIsWideRuns!;
                            var curX = startX;
                            for (var i = 0; i < runs.Length; i++)
                            {
                                var runPx = runs[i] ? widePx : modulePx;
                                if ((i & 1) == 0)
                                {
                                    canvas.DrawRect(curX, barTop, runPx, barHeight, barPaint);
                                }
                                curX += runPx;
                            }
                        }
                        else
                        {
                            var extendGuard = element.EanUpcExtendGuardBars && IsEanOrUpc(element.Symbology);
                            var guardExtPx = extendGuard ? Math.Min(5 * modulePx, Math.Max(1, barHeight / 3)) : 0;
                            var dataBarHeight = Math.Max(1, barHeight - guardExtPx);

                            for (var mx = 0; mx < matrix.Width; mx++)
                            {
                                if (matrix[mx, 0])
                                {
                                    var h = (extendGuard && IsGuardBarModule(element.Symbology, mx, matrix.Width))
                                        ? barHeight
                                        : dataBarHeight;
                                    canvas.DrawRect(startX + (mx * modulePx), barTop, modulePx, h, barPaint);
                                }
                            }
                        }

                        if (hasBearer)
                        {
                            var boxWidth = Math.Max(1, bearerBoxRight - bearerBoxLeft);

                            // Top and bottom bearer bars
                            canvas.DrawRect(bearerBoxLeft, symbolTop, boxWidth, bearerPx, barPaint);
                            canvas.DrawRect(bearerBoxLeft, symbolTop + symbolH - bearerPx, boxWidth, bearerPx, barPaint);

                            if (isRectBearer)
                            {
                                // Left and right vertical bearer bars outside the 10X quiet zone
                                canvas.DrawRect(bearerBoxLeft, symbolTop, bearerPx, symbolH, barPaint);
                                canvas.DrawRect(bearerBoxRight - bearerPx, symbolTop, bearerPx, symbolH, barPaint);
                            }
                        }
                    }
                    else
                    {
                        var rowMult = element.Symbology == BarcodeSymbology.Pdf417
                            ? Math.Max(1, Math.Min(10, element.Pdf417RowHeightMultiplier))
                            : 1;

                        int modulePx;
                        int rowHeightPx;

                        if (fixedXMode)
                        {
                            var exactDots = element.XDimensionMm!.Value / 25.4 * options.Dpi;
                            if (exactDots < thresholds.Min2DDotsPerModule)
                            {
                                var msg = $"二维码 {encoded.Symbology} 在当前分辨率下尺寸(X)过小（单模块 {exactDots:F2} dots）。";
                                if (options.ThrowOnLowBarcodeClarity)
                                {
                                    throw new AutoLabelException(
                                        AutoLabelErrorCode.BarcodeTooSmall,
                                        msg,
                                        elementId: element.Id);
                                }

                                options.OnNonFatalIssue?.Invoke(AutoLabelErrorCode.BarcodeTooSmall, msg, element.Id);
                            }

                            modulePx = Math.Max(1, MmToDots(element.XDimensionMm.Value, options.Dpi));
                            rowHeightPx = modulePx * rowMult;
                        }
                        else
                        {
                            var quietModules = 2;
                            var effectiveW = Math.Max(1, drawW - (quietModules * 2));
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

                            modulePx = Math.Max(1, Math.Min(effectiveW / matrix.Width, effectiveH / (matrix.Height * rowMult)));
                            rowHeightPx = modulePx * rowMult;
                        }

                        var totalW = modulePx * matrix.Width;
                        var totalH = rowHeightPx * matrix.Height;
                        var startX = drawW >= totalW ? (drawW - totalW) / 2 : 0;
                        var startY = symbolH >= totalH ? symbolTop + ((symbolH - totalH) / 2) : symbolTop;

                        renderedLeftPx = startX;
                        renderedWidthPx = totalW;
                        renderedBottomPx = Math.Max(symbolH, startY + totalH);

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
                }

                if (element.ShowHumanReadableText && hriPaint != null)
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

                    var textY = element.HriPosition == HriPosition.Top
                        ? -hriPaint.FontMetrics.Descent - 2
                        : renderedBottomPx - hriPaint.FontMetrics.Ascent + 2;

                    textX += MmToDots(element.HriOffsetXMm, options.Dpi);
                    textY += MmToDots(element.HriOffsetYMm, options.Dpi);

                    canvas.DrawText(hriText, textX, textY, hriPaint);
                }
            }
            finally
            {
                hriPaint?.Dispose();
                hriFallbackTypeface?.Dispose();
                hriTypeface?.Dispose();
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
                if (element.IsHorizontal)
                {
                    var cy = drawH / 2f;
                    canvas.DrawLine(0, cy, drawW, cy, paint);
                }
                else
                {
                    var cx = drawW / 2f;
                    canvas.DrawLine(cx, 0, cx, drawH, paint);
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
