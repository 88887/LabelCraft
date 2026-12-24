using System;
using System.Collections.Generic;
using System.Globalization;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Validation
{
    public enum PrintChannelKind
    {
        WindowsDriver = 0,
        ZplRaw = 1,
        TsplRaw = 2
    }

    public sealed class PrinterMediaInfo
    {
        public string PrinterName { get; set; } = string.Empty;
        public bool IsAvailable { get; set; }
        public PrintChannelKind PrintChannel { get; set; } = PrintChannelKind.WindowsDriver;
        public int DpiX { get; set; } = 203;
        public int DpiY { get; set; } = 203;
        public bool IsHardwareDpiMeasured { get; set; }
        public bool PaperSizeAvailable { get; set; }
        public double PaperWidthMm { get; set; }
        public double PaperHeightMm { get; set; }
        public int PhysicalOffsetXDots { get; set; }
        public int PhysicalOffsetYDots { get; set; }
        public double DriverPaperWidthMm => PaperSizeAvailable ? PaperWidthMm : 0.0;
    }

    public sealed class PrinterStatusInfo
    {
        public string PrinterName { get; set; } = string.Empty;
        public bool IsOnline { get; set; }
        public bool IsOutOfPaper { get; set; }
        public bool HasError { get; set; }
        public string StatusText { get; set; } = string.Empty;
    }

    public sealed class ValidationIssue
    {
        public LabelCraftErrorCode ErrorCode { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? FieldName { get; set; }
        public string? ElementId { get; set; }
    }

    public sealed class ValidationResult
    {
        public List<ValidationIssue> Issues { get; } = new List<ValidationIssue>();
        public bool IsValid => Issues.Count == 0;

        public void Add(LabelCraftErrorCode code, string message, string? fieldName = null, string? elementId = null)
        {
            Issues.Add(new ValidationIssue
            {
                ErrorCode = code,
                Message = message,
                FieldName = fieldName,
                ElementId = elementId
            });
        }
    }

    public interface ITextOverflowEvaluator
    {
        bool IsTextOverflow(TextElement element, string text, int dpi);
    }

    public interface ILabelValidator
    {
        ValidationResult ValidateBeforeExpand(
            LabelTemplate template,
            PrinterMediaInfo printerMedia,
            IReadOnlyDictionary<string, string> resolvedManualInputs,
            IReadOnlyList<string>? missingFonts = null,
            double paperToleranceMm = 1.0);
    }

    public sealed class LabelValidator : ILabelValidator
    {
        private readonly ITextOverflowEvaluator? _textOverflowEvaluator;

        public LabelValidator()
            : this(null)
        {
        }

        public LabelValidator(ITextOverflowEvaluator? textOverflowEvaluator)
        {
            _textOverflowEvaluator = textOverflowEvaluator;
        }
        public ValidationResult ValidateBeforeExpand(
            LabelTemplate template,
            PrinterMediaInfo printerMedia,
            IReadOnlyDictionary<string, string> resolvedManualInputs,
            IReadOnlyList<string>? missingFonts = null,
            double paperToleranceMm = 1.0)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (printerMedia == null) throw new ArgumentNullException(nameof(printerMedia));

            var result = new ValidationResult();

            if (missingFonts != null && missingFonts.Count > 0)
            {
                result.Add(
                    LabelCraftErrorCode.FontMissing,
                    $"本机缺少模板所用字体：{string.Join(", ", missingFonts)}，请安装字体后重试。");
            }

            var effectiveDpi = Math.Max(
                printerMedia.DpiX > 0 ? printerMedia.DpiX : 203,
                printerMedia.DpiY > 0 ? printerMedia.DpiY : 203);

            if (template.Page == null ||
                !IsFinitePositive(template.Page.LabelWidthMm) ||
                !IsFinitePositive(template.Page.LabelHeightMm) ||
                template.Page.Rows < 1 ||
                template.Page.Columns < 1 ||
                template.Page.SlotsPerPageLong > PageSetup.MaxSlotsPerPage ||
                !IsFiniteNonNegative(template.Page.ColumnGapMm) ||
                !IsFiniteNonNegative(template.Page.RowGapMm) ||
                !IsFiniteNonNegative(template.Page.MarginLeftMm) ||
                !IsFiniteNonNegative(template.Page.MarginRightMm) ||
                !IsFiniteNonNegative(template.Page.MarginTopMm) ||
                !IsFiniteNonNegative(template.Page.MarginBottomMm) ||
                !Enum.IsDefined(typeof(PageOrientation), template.Page.Orientation) ||
                !Enum.IsDefined(typeof(LabelPageShape), template.Page.LabelShape) ||
                !Enum.IsDefined(typeof(PagePrintOrder), template.Page.PrintOrder) ||
                !IsFiniteNonNegative(template.Page.CornerRadiusMm) ||
                template.Page.CornerRadiusMm > (Math.Min(template.Page.LabelWidthMm, template.Page.LabelHeightMm) / 2.0) + 1e-6 ||
                !IsFinitePositive(template.Page.TotalRowWidthMm) ||
                !IsFinitePositive(template.Page.TotalPaperWidthMm) ||
                !IsFinitePositive(template.Page.TotalPaperHeightMm) ||
                !IsFinitePositive(template.Page.EffectivePaperWidthMm) ||
                !IsFinitePositive(template.Page.EffectivePaperHeightMm) ||
                !ArePageDimensionsPixelRepresentable(template.Page, effectiveDpi))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板页面尺寸、行列数、边距、形状圆角或方向参数无效，无法执行打印。");
            }

            if (template.CalibrationOffset == null ||
                !IsFinite(template.CalibrationOffset.OffsetXMm) ||
                !IsFinite(template.CalibrationOffset.OffsetYMm) ||
                !IsOffsetPixelRepresentable(template.CalibrationOffset, effectiveDpi))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    "模板整体打印偏移参数缺失或超出可表示范围，无法执行打印。");
            }

            if (!printerMedia.IsAvailable)
            {
                result.Add(
                    LabelCraftErrorCode.PrinterInvalid,
                    "指定的打印机不存在或当前不可用。");
            }
            // Per REQ-VAL-01 (2026-12-11 Scheme B): driver paper size unavailable / mismatch is surfaced
            // as a non-blocking yellow warning in UI status/dialogs and does not block printing.

            var validFieldIds = new HashSet<string>(StringComparer.Ordinal);
            var serialRuleByFieldId = new Dictionary<string, SerialRule>(StringComparer.Ordinal);
            if (template.Fields == null)
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, "模板字段集合缺失，无法执行打印。");
            }
            else
            {
            foreach (var field in template.Fields)
            {
                if (field == null)
                {
                    result.Add(LabelCraftErrorCode.TemplateCorrupted, "模板字段集合包含空记录，无法执行打印。");
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(field.Id))
                {
                    validFieldIds.Add(field.Id);
                }

                if (field.SourceType == FieldSourceType.SerialNumber)
                {
                    if (!BatchDataExpander.ValidateSerialRule(field.SerialRule, field.DisplayName, out var serialErrCode, out var serialErrMsg))
                    {
                        result.Add(serialErrCode, serialErrMsg!, fieldName: field.DisplayName);
                    }
                    else if (!string.IsNullOrWhiteSpace(field.Id))
                    {
                        if (serialRuleByFieldId.TryGetValue(field.Id, out var existingRule))
                        {
                            if (!existingRule.RulesEqual(field.SerialRule))
                            {
                                result.Add(
                                    LabelCraftErrorCode.TemplateCorrupted,
                                    $"流水号字段「{field.DisplayName}」存在重复定义且序列化规则不一致。",
                                    fieldName: field.DisplayName);
                            }
                        }
                        else
                        {
                            serialRuleByFieldId[field.Id] = field.SerialRule!;
                        }
                    }

                    continue;
                }

                if (field.SourceType == FieldSourceType.CurrentDate || field.SourceType == FieldSourceType.CurrentTime)
                {
                    if (!string.IsNullOrWhiteSpace(field.DateTimeFormat))
                    {
                        try
                        {
                            _ = DateTime.UtcNow.ToString(field.DateTimeFormat, CultureInfo.InvariantCulture);
                        }
                        catch (FormatException)
                        {
                            result.Add(
                                LabelCraftErrorCode.TemplateCorrupted,
                                $"字段「{field.DisplayName}」的日期/时间格式「{field.DateTimeFormat}」无效。",
                                fieldName: field.DisplayName);
                        }
                    }

                    continue;
                }

                if (field.SourceType != FieldSourceType.ManualInput)
                {
                    continue;
                }

                if (field.FixedLength.HasValue && field.FixedLength.Value <= 0)
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"字段「{field.DisplayName}」的固定长度规则无效（必须为大于 0 的整数）。",
                        fieldName: field.DisplayName);
                }

                string val = string.Empty;
                if (resolvedManualInputs != null && resolvedManualInputs.TryGetValue(field.Id, out var found) && found != null)
                {
                    val = found;
                }

                if (field.IsRequired && string.IsNullOrEmpty(val))
                {
                    result.Add(
                        LabelCraftErrorCode.FieldRequiredEmpty,
                        $"必填字段「{field.DisplayName}」不能为空。",
                        fieldName: field.DisplayName);
                }

                if (field.FixedLength.HasValue && field.FixedLength.Value > 0 && !string.IsNullOrEmpty(val) && val.Length != field.FixedLength.Value)
                {
                    result.Add(
                        LabelCraftErrorCode.FieldLengthMismatch,
                        $"字段「{field.DisplayName}」长度必须恰好为 {field.FixedLength.Value} 位（当前 {val.Length} 位）。",
                        fieldName: field.DisplayName);
                }
            }
            }

            if (template.Elements == null)
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, "模板元素集合缺失，无法执行打印。");
            }
            else
            {
            // REQ-DES-12 / ADR-0009: Fail-closed validate all layer definitions & PrintWhen rules upfront
            foreach (var layerIssue in TemplateLayerResolver.ValidateLayers(template))
            {
                result.Add(layerIssue.ErrorCode, layerIssue.Message, layerIssue.FieldName, layerIssue.ElementId);
            }

            // Determine active layers for pre-expand validation (Never layers always skipped; Conditional layers evaluated with current inputs)
            var activeLayerIdsForPreCheck = new HashSet<string>(
                TemplateLayerResolver.GetActiveLayerIdsForPrint(template, resolvedManualInputs),
                StringComparer.Ordinal);

            foreach (var element in template.Elements)
            {
                if (element == null)
                {
                    result.Add(LabelCraftErrorCode.TemplateCorrupted, "模板元素集合包含空记录，无法执行打印。");
                    continue;
                }

                var owningLayer = TemplateLayerResolver.ResolveElementLayer(template, element);
                bool isLayerActiveForPrint = owningLayer != null && activeLayerIdsForPreCheck.Contains(owningLayer.Id);

                if (isLayerActiveForPrint)
                {
                    if (element is TextElement textEl)
                    {
                        ValidateTextElementParameters(textEl, effectiveDpi, result);
                    }
                    else if (element is BarcodeElement barcode)
                    {
                        ValidateBarcodeElementParameters(barcode, result);
                    }
                    else if (element is LineElement line)
                    {
                        ValidateLineElementParameters(line, result);
                    }
                    else if (element is RectElement rect)
                    {
                        ValidateRectElementParameters(rect, result);
                    }

                    if (template.Page != null &&
                        (template.Page.LabelShape == LabelPageShape.RoundedRectangle ||
                         template.Page.LabelShape == LabelPageShape.Ellipse))
                    {
                        ValidateElementWithinLabelShape(element, template.Page, result);
                    }
                }

                var hasSegmentsCollection = element is TextElement || element is BarcodeElement;
                List<DataSegment>? segments = element switch
                {
                    TextElement t => t.Segments,
                    BarcodeElement b => b.Segments,
                    _ => null
                };

                if (!hasSegmentsCollection)
                {
                    continue;
                }

                if (segments == null)
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"画布元素「{element.Id}」缺少数据段集合。",
                        elementId: element.Id);
                    continue;
                }

                foreach (var seg in segments)
                {
                    if (seg == null)
                    {
                        result.Add(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"画布元素「{element.Id}」包含空的数据段定义。",
                            elementId: element.Id);
                        continue;
                    }

                    if (seg.Kind == SegmentSourceKind.GlobalDataSource)
                    {
                        var label = !string.IsNullOrWhiteSpace(seg.GlobalDataSourceNameSnapshot)
                            ? seg.GlobalDataSourceNameSnapshot!
                            : seg.Value;
                        result.Add(
                            LabelCraftErrorCode.GlobalDataSourceNotFound,
                            $"画布元素「{element.Id}」引用的全局数据源「{label}」尚未解析或不存在。",
                            fieldName: label,
                            elementId: element.Id);
                    }
                    else if (seg.Kind == SegmentSourceKind.FieldReference &&
                        (string.IsNullOrWhiteSpace(seg.Value) || !validFieldIds.Contains(seg.Value)))
                    {
                        result.Add(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"画布元素「{element.Id}」引用了无效或不存在的字段「{seg.Value}」。",
                            fieldName: seg.Value,
                            elementId: element.Id);
                    }
                }
            }

            // REQ-DES-13/14/15/16 (T2.28): groups, guides, anchors, and arbitrary rotation validation
            foreach (var (elementId, message) in ElementGroupService.ValidateCanvasInteractionMetadata(template))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, message, elementId: elementId);
            }

            // REQ-DES-17/18/19/20 (T2.29): typography v14 and table validation
            foreach (var (elementId, message) in TypographyV14Validator.ValidateTemplate(template))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, message, elementId: elementId);
            }

            // REQ-DES-07: object-value references (missing / non-value target / self / cycles)
            foreach (var (elementId, message) in SegmentValueResolver.FindObjectReferenceIssues(template))
            {
                result.Add(LabelCraftErrorCode.ObjectReferenceInvalid, message, elementId: elementId);
            }

            // REQ-DES-08/09: transform & data type parameter validity
            foreach (var (elementId, message) in SegmentValueResolver.FindParameterIssues(template))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, message, elementId: elementId);
            }

            // T2.22: Optional text overflow pre-check (shared with SkiaLabelRenderer via ITextOverflowEvaluator)
            if (_textOverflowEvaluator != null && result.IsValid && template.Elements != null)
            {
                try
                {
                    var expander = new BatchDataExpander();
                    var manualCopy = new Dictionary<string, string>(StringComparer.Ordinal);
                    if (resolvedManualInputs != null)
                    {
                        foreach (var kv in resolvedManualInputs)
                        {
                            manualCopy[kv.Key] = kv.Value;
                        }
                    }

                    var plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.FixedContent,
                        FixedQuantity = 1,
                        ResolvedManualInputs = manualCopy
                    };
                    ExpandedLabelData? firstLabel = null;
                    foreach (var expanded in expander.Expand(template, new TemplateRuntimeState(), plan, SystemClock.Instance))
                    {
                        firstLabel = expanded;
                        break;
                    }

                    if (firstLabel != null)
                    {
                        var printableElements = TemplateLayerResolver.GetOrderedElementsForPrint(template, firstLabel);
                        foreach (var element in printableElements)
                        {
                            if (element is not TextElement txt)
                            {
                                continue;
                            }

                            var content = expander.ResolveElementContent(template, txt, firstLabel);
                            if (_textOverflowEvaluator.IsTextOverflow(txt, content, effectiveDpi))
                            {
                                var label = !string.IsNullOrWhiteSpace(txt.Name) ? txt.Name! : txt.Id;
                                result.Add(
                                    LabelCraftErrorCode.TextOverflow,
                                    $"文本元素「{label}」内容超出文本框范围，请调整字号、尺寸或自动调整下限。",
                                    elementId: txt.Id);
                            }
                        }
                    }
                }
                catch
                {
                    // Expansion-specific errors (e.g., invalid date/number/serial) are handled by BatchDataExpander during batch validation.
                }
            }
            }

            return result;
        }

        private static void ValidateTextElementParameters(TextElement text, int effectiveDpi, ValidationResult result)
        {
            if (!Enum.IsDefined(typeof(RotationDegrees), text.Rotation))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"文本元素「{text.Id}」的旋转角度枚举值无效。", elementId: text.Id);
            }
            if (!Enum.IsDefined(typeof(TextAlignment), text.Alignment))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"文本元素「{text.Id}」的水平对齐枚举值无效。", elementId: text.Id);
            }
            if (!Enum.IsDefined(typeof(TextVerticalAlignment), text.VerticalAlignment))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"文本元素「{text.Id}」的垂直对齐枚举值无效。", elementId: text.Id);
            }
            if (!Enum.IsDefined(typeof(TextAutoFitMode), text.AutoFitMode))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"文本元素「{text.Id}」的自动调整模式枚举值无效。", elementId: text.Id);
            }
            if (!Enum.IsDefined(typeof(ShapeDashStyle), text.BorderDashStyle))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"文本元素「{text.Id}」的边框虚线样式枚举值无效。", elementId: text.Id);
            }
            if (string.IsNullOrWhiteSpace(text.FontFamily))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"文本元素「{text.Id}」缺少有效字体名称。", elementId: text.Id);
            }
            if (!IsFinitePositive(text.FontSizePt))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"文本元素「{text.Id}」的字号必须大于 0。", elementId: text.Id);
            }
            if (!IsFinitePositive(text.LineSpacing))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"文本元素「{text.Id}」的行距倍数必须大于 0。", elementId: text.Id);
            }
            if (!IsFinite(text.FontScaleXPercent) ||
                text.FontScaleXPercent < TextElement.MinFontScaleXPercent ||
                text.FontScaleXPercent > TextElement.MaxFontScaleXPercent)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"文本元素「{text.Id}」的水平字宽缩放比例必须在 {TextElement.MinFontScaleXPercent:0}% 到 {TextElement.MaxFontScaleXPercent:0}% 之间。",
                    elementId: text.Id);
            }
            if (!IsFinite(text.LetterSpacingMm) ||
                text.LetterSpacingMm < TextElement.MinLetterSpacingMm ||
                text.LetterSpacingMm > TextElement.MaxLetterSpacingMm)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"文本元素「{text.Id}」的字符间距必须在 {TextElement.MinLetterSpacingMm:0} mm 到 {TextElement.MaxLetterSpacingMm:0} mm 之间。",
                    elementId: text.Id);
            }
            if (text.AutoFitMinFontSizePt.HasValue &&
                (!IsFinitePositive(text.AutoFitMinFontSizePt.Value) ||
                 (IsFinitePositive(text.FontSizePt) && text.AutoFitMinFontSizePt.Value > text.FontSizePt + 1e-6)))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"文本元素「{text.Id}」的自动调整最小字号必须大于 0 且不超过当前字号。",
                    elementId: text.Id);
            }
            if (text.AutoFitMinScaleXPercent.HasValue &&
                (!IsFinite(text.AutoFitMinScaleXPercent.Value) ||
                 text.AutoFitMinScaleXPercent.Value < TextElement.MinFontScaleXPercent ||
                 text.AutoFitMinScaleXPercent.Value > 100.0 ||
                 (IsFinite(text.FontScaleXPercent) && text.AutoFitMinScaleXPercent.Value > text.FontScaleXPercent + 1e-6)))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"文本元素「{text.Id}」的自动调整最小字宽比例必须在 25% 到 100% 之间且不超过当前字宽比例。",
                    elementId: text.Id);
            }

            if (!IsFiniteNonNegative(text.BorderWidthMm) || (text.BorderEnabled && text.BorderWidthMm <= 0))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"文本元素「{text.Id}」启用边框时线宽必须大于 0。",
                    elementId: text.Id);
            }
            if (!IsFiniteNonNegative(text.BorderPaddingMm))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"文本元素「{text.Id}」的边框内边距不能为负数。",
                    elementId: text.Id);
            }
            var minDimMm = Math.Min(text.WidthMm, text.HeightMm);
            if (!IsFiniteNonNegative(text.BorderCornerRadiusMm) ||
                (IsFinitePositive(minDimMm) && text.BorderCornerRadiusMm > (minDimMm / 2.0) + 1e-6))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"文本元素「{text.Id}」的边框圆角半径不能为负且不得超过元素短边的一半。",
                    elementId: text.Id);
            }

            // Content area collapse check (mm and target DPI dots)
            if (IsFinitePositive(text.WidthMm) && IsFinitePositive(text.HeightMm) &&
                IsFiniteNonNegative(text.BorderWidthMm) && IsFiniteNonNegative(text.BorderPaddingMm))
            {
                var insetMm = (text.BorderEnabled ? text.BorderWidthMm : 0.0) + text.BorderPaddingMm;
                var drawWMm = (text.Rotation == RotationDegrees.Deg90 || text.Rotation == RotationDegrees.Deg270) ? text.HeightMm : text.WidthMm;
                var drawHMm = (text.Rotation == RotationDegrees.Deg90 || text.Rotation == RotationDegrees.Deg270) ? text.WidthMm : text.HeightMm;
                var drawW = Math.Max(1, (int)Math.Round(drawWMm / 25.4 * effectiveDpi, MidpointRounding.AwayFromZero));
                var drawH = Math.Max(1, (int)Math.Round(drawHMm / 25.4 * effectiveDpi, MidpointRounding.AwayFromZero));
                var borderStrokePx = text.BorderEnabled
                    ? Math.Max(1, (int)Math.Round(text.BorderWidthMm / 25.4 * effectiveDpi, MidpointRounding.AwayFromZero))
                    : 0;
                var paddingPx = text.BorderPaddingMm > 0
                    ? Math.Max(0, (int)Math.Round(text.BorderPaddingMm / 25.4 * effectiveDpi, MidpointRounding.AwayFromZero))
                    : 0;
                var insetPx = borderStrokePx + paddingPx;
                if (drawWMm - (2.0 * insetMm) <= 1e-6 ||
                    drawHMm - (2.0 * insetMm) <= 1e-6 ||
                    drawW - (2 * insetPx) <= 0 ||
                    drawH - (2 * insetPx) <= 0)
                {
                    result.Add(
                        LabelCraftErrorCode.TextOverflow,
                        $"文本元素「{text.Id}」的边框线宽与内边距之和过大，有效内容区域不足。",
                        elementId: text.Id);
                }
            }
        }

        private static void ValidateBarcodeElementParameters(BarcodeElement barcode, ValidationResult result)
        {
            if (!Enum.IsDefined(typeof(BarcodeSymbology), barcode.Symbology))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的码制枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(RotationDegrees), barcode.Rotation))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的旋转角度枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(HriPosition), barcode.HriPosition))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的可读性位置枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(BarcodeHriAlignment), barcode.HriAlignment))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的可读性对齐枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(QrStartMode), barcode.QrStartMode))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 QR 开始模式枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(QrErrorCorrectionLevel), barcode.QrErrorCorrection))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 QR 纠错级别枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(BarcodeTextEncoding), barcode.TextEncoding))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的字符编码枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(DataMatrixShapeMode), barcode.DataMatrixShape))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 Data Matrix 形状枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(DataMatrixPrefixMode), barcode.DataMatrixPrefix))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 Data Matrix 前缀枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(Code128CodeSetMode), barcode.Code128CodeSet))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 Code 128 代码集枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(Itf14BearerBarMode), barcode.Itf14BearerBar))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 ITF-14 保护框枚举值无效。", elementId: barcode.Id);
            }

            if (barcode.XDimensionMm.HasValue &&
                (!IsFinite(barcode.XDimensionMm.Value) || barcode.XDimensionMm.Value <= 0 || barcode.XDimensionMm.Value > 50.0))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的尺寸(X)必须大于 0 且不超过 50 mm。",
                    elementId: barcode.Id);
            }

            if (barcode.WideToNarrowRatio.HasValue &&
                (!IsFinite(barcode.WideToNarrowRatio.Value) || barcode.WideToNarrowRatio.Value < 2.0 || barcode.WideToNarrowRatio.Value > 3.0))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的长宽比必须在 2.0 到 3.0 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.QrVersion.HasValue && (barcode.QrVersion.Value < 1 || barcode.QrVersion.Value > 40))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 QR 版本必须在 1 到 40 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.QrModel != 2)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 QR 模型仅支持标准模型 2。",
                    elementId: barcode.Id);
            }

            if (barcode.QrMaskPattern.HasValue && (barcode.QrMaskPattern.Value < 0 || barcode.QrMaskPattern.Value > 7))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 QR 掩码必须在 0 到 7 之间。",
                    elementId: barcode.Id);
            }

            // T2.27 extended barcode options validation (ADR-0004)
            if (barcode.AztecErrorCorrectionPercent < 5 || barcode.AztecErrorCorrectionPercent > 95)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 Aztec 纠错百分比必须在 5 到 95 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.AztecLayers.HasValue)
            {
                var layers = barcode.AztecLayers.Value;
                if (layers == 0 || layers < -4 || layers > 32)
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"条码元素「{barcode.Id}」的 Aztec 层数必须为自动（null）、紧凑层（-4 到 -1）或标准层（1 到 32）。",
                        elementId: barcode.Id);
                }
            }

            if (!IsValidCodabarGuardChar(barcode.CodabarStartCharSerialized, barcode.CodabarStartChar))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 Codabar 起始符仅支持 A、B、C、D。",
                    elementId: barcode.Id);
            }

            if (!IsValidCodabarGuardChar(barcode.CodabarStopCharSerialized, barcode.CodabarStopChar))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 Codabar 终止符仅支持 A、B、C、D。",
                    elementId: barcode.Id);
            }

            if (barcode.Pdf417ErrorCorrectionLevel.HasValue && (barcode.Pdf417ErrorCorrectionLevel.Value < 0 || barcode.Pdf417ErrorCorrectionLevel.Value > 8))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 PDF417 纠错级别必须在 0 到 8 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.Pdf417Columns.HasValue && (barcode.Pdf417Columns.Value < 1 || barcode.Pdf417Columns.Value > 30))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 PDF417 列数必须在 1 到 30 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.Pdf417Rows.HasValue && (barcode.Pdf417Rows.Value < 3 || barcode.Pdf417Rows.Value > 90))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 PDF417 行数必须在 3 到 90 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.Pdf417RowHeightMultiplier < 1 || barcode.Pdf417RowHeightMultiplier > 10)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 PDF417 行高倍数必须在 1 到 10 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.DataMatrixShape == DataMatrixShapeMode.FixedSize &&
                (!barcode.DataMatrixFixedWidth.HasValue || barcode.DataMatrixFixedWidth.Value <= 0 ||
                 !barcode.DataMatrixFixedHeight.HasValue || barcode.DataMatrixFixedHeight.Value <= 0))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」启用 Data Matrix 固定尺寸时必须指定有效的正整数宽高。",
                    elementId: barcode.Id);
            }
            else if ((barcode.DataMatrixFixedWidth.HasValue && barcode.DataMatrixFixedWidth.Value <= 0) ||
                     (barcode.DataMatrixFixedHeight.HasValue && barcode.DataMatrixFixedHeight.Value <= 0))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 Data Matrix 固定尺寸必须为正整数。",
                    elementId: barcode.Id);
            }

            if (!IsFinite(barcode.HriOffsetXMm) || !IsFinite(barcode.HriOffsetYMm))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的可读性偏移值无效。",
                    elementId: barcode.Id);
            }

            // T2.8-P2 validation (ADR-0004)
            if (!Enum.IsDefined(typeof(ShapeDashStyle), barcode.BorderDashStyle))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的边框线型枚举值无效。",
                    elementId: barcode.Id);
            }

            if (!Enum.IsDefined(typeof(BarcodePrintMethod), barcode.PrintMethod))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的热敏打印方式枚举值无效。",
                    elementId: barcode.Id);
            }

            if (barcode.BarWidthReductionDots < 0)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的条宽削减（BWR）点数不能为负数。",
                    elementId: barcode.Id);
            }
            else if (barcode.BarWidthReductionDots > 0 && BarcodeElement.Is2DSymbology(barcode.Symbology))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"二维条码元素「{barcode.Id}」（{barcode.Symbology}）不支持条宽削减（BWR），点数必须为 0。",
                    elementId: barcode.Id);
            }

            if (!IsFinite(barcode.BorderWidthMm) || barcode.BorderWidthMm < 0)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的边框线宽必须为不小于 0 的有限数值。",
                    elementId: barcode.Id);
            }
            else if (barcode.BorderEnabled && barcode.BorderWidthMm <= 0)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」启用边框时，边框线宽必须大于 0。",
                    elementId: barcode.Id);
            }

            if (!IsFinite(barcode.BorderPaddingMm) || barcode.BorderPaddingMm < 0)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的边框内边距必须为不小于 0 的有限数值。",
                    elementId: barcode.Id);
            }

            if (!IsFinite(barcode.BorderCornerRadiusMm) || barcode.BorderCornerRadiusMm < 0)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的边框圆角半径必须为不小于 0 的有限数值。",
                    elementId: barcode.Id);
            }
            else if (barcode.BorderCornerRadiusMm > 0)
            {
                var shortSide = Math.Min(barcode.WidthMm, barcode.HeightMm);
                if (!IsFinitePositive(shortSide) || barcode.BorderCornerRadiusMm > (shortSide / 2.0) + 1e-9)
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"条码元素「{barcode.Id}」的边框圆角半径不能超过外框短边的一半。",
                        elementId: barcode.Id);
                }
            }
        }

        private static bool IsValidCodabarGuardChar(string? rawSerialized, char resolved)
        {
            if (rawSerialized != null && rawSerialized.Length != 1)
            {
                return false;
            }
            var c = char.ToUpperInvariant(resolved);
            return c == 'A' || c == 'B' || c == 'C' || c == 'D';
        }

        private static void ValidateLineElementParameters(LineElement line, ValidationResult result)
        {
            var label = string.IsNullOrWhiteSpace(line.Name) ? line.Id : $"{line.Name}({line.Id})";

            if (!Enum.IsDefined(typeof(RotationDegrees), line.Rotation))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"分隔线元素「{label}」的旋转角度枚举值无效。", elementId: line.Id);
            }
            if (line.Orientation.HasValue && !Enum.IsDefined(typeof(LineOrientation), line.Orientation.Value))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"分隔线元素「{label}」的方向枚举值无效。", elementId: line.Id);
            }
            if (!IsFinite(line.StrokeThicknessMm) || line.StrokeThicknessMm <= 0)
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"分隔线元素「{label}」的线宽（StrokeThicknessMm）必须为大于 0 的有限数值。", elementId: line.Id);
            }
        }

        private static void ValidateRectElementParameters(RectElement rect, ValidationResult result)
        {
            var label = string.IsNullOrWhiteSpace(rect.Name) ? rect.Id : $"{rect.Name}({rect.Id})";

            if (!Enum.IsDefined(typeof(RotationDegrees), rect.Rotation))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"形状元素「{label}」的旋转角度枚举值无效。", elementId: rect.Id);
            }
            if (!Enum.IsDefined(typeof(ShapeKind), rect.ShapeKind))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"形状元素「{label}」的形状类型枚举值无效。", elementId: rect.Id);
            }
            if (!Enum.IsDefined(typeof(ShapeDashStyle), rect.DashStyle))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"形状元素「{label}」的线型枚举值无效。", elementId: rect.Id);
            }
            if (!Enum.IsDefined(typeof(ShapeArcClosure), rect.ArcClosure))
            {
                result.Add(LabelCraftErrorCode.TemplateCorrupted, $"形状元素「{label}」的圆弧闭合方式枚举值无效。", elementId: rect.Id);
            }

            var effectivelyFilled = rect.IsFilled && RectElement.ShapeSupportsFill(rect.ShapeKind, rect.ArcClosure);
            if (!IsFinite(rect.StrokeThicknessMm) ||
                (!effectivelyFilled && rect.StrokeThicknessMm <= 0) ||
                (effectivelyFilled && rect.StrokeThicknessMm < 0))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    effectivelyFilled
                        ? $"形状元素「{label}」已启用填充，描边线宽必须为不小于 0 的有限数值。"
                        : $"形状元素「{label}」未启用填充或为开放图形，描边线宽必须为大于 0 的有限数值。",
                    elementId: rect.Id);
            }

            if (!IsFinite(rect.CornerRadiusMm) || rect.CornerRadiusMm < 0)
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的边角半径必须为不小于 0 的有限数值。",
                    elementId: rect.Id);
            }

            if (rect.InnerRatio.HasValue &&
                (!IsFinite(rect.InnerRatio.Value) ||
                 rect.InnerRatio.Value < ShapeLibraryCatalog.InnerRatioMin ||
                 rect.InnerRatio.Value > ShapeLibraryCatalog.InnerRatioMax))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的内径比必须在 {ShapeLibraryCatalog.InnerRatioMin:F2} 到 {ShapeLibraryCatalog.InnerRatioMax:F2} 之间。",
                    elementId: rect.Id);
            }

            if (rect.AdjustRatio1.HasValue)
            {
                ShapeLibraryCatalog.TryGetAdjustRatio1Range(rect.ShapeKind, out var min1, out var max1, out _);
                if (!IsFinite(rect.AdjustRatio1.Value) || rect.AdjustRatio1.Value < min1 || rect.AdjustRatio1.Value > max1)
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"形状元素「{label}」的比例参数 1 必须在 {min1:F2} 到 {max1:F2} 之间。",
                        elementId: rect.Id);
                }
            }

            if (rect.AdjustRatio2.HasValue)
            {
                ShapeLibraryCatalog.TryGetAdjustRatio2Range(rect.ShapeKind, out var min2, out var max2, out _);
                if (!IsFinite(rect.AdjustRatio2.Value) || rect.AdjustRatio2.Value < min2 || rect.AdjustRatio2.Value > max2)
                {
                    result.Add(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"形状元素「{label}」的比例参数 2 必须在 {min2:F2} 到 {max2:F2} 之间。",
                        elementId: rect.Id);
                }
            }

            if (rect.Sides.HasValue &&
                (rect.Sides.Value < ShapeLibraryCatalog.SidesMin || rect.Sides.Value > ShapeLibraryCatalog.SidesMax))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的边数/角数必须在 {ShapeLibraryCatalog.SidesMin} 到 {ShapeLibraryCatalog.SidesMax} 之间。",
                    elementId: rect.Id);
            }

            if (rect.ArcStartAngleDeg.HasValue &&
                (!IsFinite(rect.ArcStartAngleDeg.Value) ||
                 rect.ArcStartAngleDeg.Value < ShapeLibraryCatalog.ArcStartAngleMin ||
                 rect.ArcStartAngleDeg.Value > ShapeLibraryCatalog.ArcStartAngleMax))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的圆弧起始角必须在 {ShapeLibraryCatalog.ArcStartAngleMin:F0}° 到 {ShapeLibraryCatalog.ArcStartAngleMax:F0}° 之间。",
                    elementId: rect.Id);
            }

            if (rect.ArcSweepAngleDeg.HasValue &&
                (!IsFinite(rect.ArcSweepAngleDeg.Value) ||
                 rect.ArcSweepAngleDeg.Value < ShapeLibraryCatalog.ArcSweepAngleMin ||
                 rect.ArcSweepAngleDeg.Value > ShapeLibraryCatalog.ArcSweepAngleMax))
            {
                result.Add(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的圆弧扫描角必须在 {ShapeLibraryCatalog.ArcSweepAngleMin:F0}° 到 {ShapeLibraryCatalog.ArcSweepAngleMax:F0}° 之间。",
                    elementId: rect.Id);
            }
        }

        private static void ValidateElementWithinLabelShape(LabelElement element, PageSetup page, ValidationResult result)
        {
            var w = page.LabelWidthMm;
            var h = page.LabelHeightMm;
            if (!IsFinitePositive(w) || !IsFinitePositive(h)) return;
            if (!IsFinite(element.XMm) || !IsFinite(element.YMm) || !IsFiniteNonNegative(element.WidthMm) || !IsFiniteNonNegative(element.HeightMm)) return;

            var x1 = element.XMm;
            var y1 = element.YMm;
            var x2 = element.XMm + element.WidthMm;
            var y2 = element.YMm + element.HeightMm;

            var corners = new (double X, double Y)[]
            {
                (x1, y1), (x2, y1), (x1, y2), (x2, y2)
            };

            const double tol = 1e-4;
            bool outOfShape = false;

            if (page.LabelShape == LabelPageShape.Ellipse)
            {
                var cx = w / 2.0;
                var cy = h / 2.0;
                var rx = w / 2.0;
                var ry = h / 2.0;
                foreach (var (px, py) in corners)
                {
                    var nx = (px - cx) / rx;
                    var ny = (py - cy) / ry;
                    if ((nx * nx) + (ny * ny) > 1.0 + tol)
                    {
                        outOfShape = true;
                        break;
                    }
                }
            }
            else if (page.LabelShape == LabelPageShape.RoundedRectangle)
            {
                var r = Math.Max(0.0, Math.Min(page.CornerRadiusMm, Math.Min(w, h) / 2.0));
                if (r > 1e-6)
                {
                    foreach (var (px, py) in corners)
                    {
                        if (px < -tol || px > w + tol || py < -tol || py > h + tol)
                        {
                            outOfShape = true;
                            break;
                        }

                        double dx = 0.0;
                        double dy = 0.0;
                        if (px < r) dx = r - px;
                        else if (px > w - r) dx = px - (w - r);

                        if (py < r) dy = r - py;
                        else if (py > h - r) dy = py - (h - r);

                        if (dx > 0.0 && dy > 0.0 && (dx * dx + dy * dy) > (r * r) + tol)
                        {
                            outOfShape = true;
                            break;
                        }
                    }
                }
            }

            if (outOfShape)
            {
                var label = string.IsNullOrWhiteSpace(element.Name) ? element.Id : element.Name;
                var shapeName = page.LabelShape == LabelPageShape.Ellipse ? "椭圆" : "圆角矩形";
                result.Add(
                    LabelCraftErrorCode.TextOverflow,
                    $"元素「{label}」外接区域超出{shapeName}标签裁切轮廓，请向内调整位置或尺寸。",
                    elementId: element.Id);
            }
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        private static bool IsFinitePositive(double v) => IsFinite(v) && v > 0;
        private static bool IsFiniteNonNegative(double v) => IsFinite(v) && v >= 0;

        private static bool ArePageDimensionsPixelRepresentable(PageSetup page, int dpi)
        {
            const double maxSafePixelExtent = int.MaxValue / 4.0;
            var totalRowPixels = page.TotalRowWidthMm * dpi / 25.4;
            var totalColHeightPixels = page.TotalColumnHeightMm * dpi / 25.4;
            var totalPaperWidthPixels = page.EffectivePaperWidthMm * dpi / 25.4;
            var totalPaperHeightPixels = page.EffectivePaperHeightMm * dpi / 25.4;
            if (!IsFinitePositive(totalRowPixels) ||
                !IsFinitePositive(totalColHeightPixels) ||
                !IsFinitePositive(totalPaperWidthPixels) ||
                !IsFinitePositive(totalPaperHeightPixels))
            {
                return false;
            }

            if (totalRowPixels > maxSafePixelExtent ||
                totalColHeightPixels > maxSafePixelExtent ||
                totalPaperWidthPixels > maxSafePixelExtent ||
                totalPaperHeightPixels > maxSafePixelExtent)
            {
                return false;
            }

            // A single physical print page cannot hold more columns/rows than its pixel extents.
            return page.Columns <= Math.Max(1.0, Math.Ceiling(totalRowPixels)) &&
                   page.Rows <= Math.Max(1.0, Math.Ceiling(totalColHeightPixels));
        }

        private static bool IsOffsetPixelRepresentable(PrintOffset offset, int dpi)
        {
            const double maxSafePixelExtent = int.MaxValue / 4.0;
            var dx = Math.Abs(offset.OffsetXMm) * dpi / 25.4;
            var dy = Math.Abs(offset.OffsetYMm) * dpi / 25.4;
            return IsFinite(dx) && IsFinite(dy) && dx <= maxSafePixelExtent && dy <= maxSafePixelExtent;
        }
    }
}
