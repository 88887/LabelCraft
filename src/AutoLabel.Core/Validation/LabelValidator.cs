using System;
using System.Collections.Generic;
using System.Globalization;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Models;

namespace AutoLabel.Core.Validation
{
    public sealed class PrinterMediaInfo
    {
        public string PrinterName { get; set; } = string.Empty;
        public bool IsAvailable { get; set; }
        public int DpiX { get; set; } = 203;
        public int DpiY { get; set; } = 203;
        public bool IsHardwareDpiMeasured { get; set; }
        public bool PaperSizeAvailable { get; set; }
        public double PaperWidthMm { get; set; }
        public double PaperHeightMm { get; set; }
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
        public AutoLabelErrorCode ErrorCode { get; set; }
        public string Message { get; set; } = string.Empty;
        public string? FieldName { get; set; }
        public string? ElementId { get; set; }
    }

    public sealed class ValidationResult
    {
        public List<ValidationIssue> Issues { get; } = new List<ValidationIssue>();
        public bool IsValid => Issues.Count == 0;

        public void Add(AutoLabelErrorCode code, string message, string? fieldName = null, string? elementId = null)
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
                    AutoLabelErrorCode.FontMissing,
                    $"本机缺少模板所用字体：{string.Join(", ", missingFonts)}，请安装字体后重试。");
            }

            var effectiveDpi = Math.Max(
                printerMedia.DpiX > 0 ? printerMedia.DpiX : 203,
                printerMedia.DpiY > 0 ? printerMedia.DpiY : 203);

            if (template.Page == null ||
                !IsFinitePositive(template.Page.LabelWidthMm) ||
                !IsFinitePositive(template.Page.LabelHeightMm) ||
                template.Page.Columns < 1 ||
                !IsFiniteNonNegative(template.Page.ColumnGapMm) ||
                !IsFiniteNonNegative(template.Page.RowGapMm) ||
                !IsFinitePositive(template.Page.TotalRowWidthMm) ||
                !ArePageDimensionsPixelRepresentable(template.Page, effectiveDpi))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    "模板页面尺寸、列数或间距参数无效，无法执行打印。");
            }

            if (template.CalibrationOffset == null ||
                !IsFinite(template.CalibrationOffset.OffsetXMm) ||
                !IsFinite(template.CalibrationOffset.OffsetYMm) ||
                !IsOffsetPixelRepresentable(template.CalibrationOffset, effectiveDpi))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    "模板整体打印偏移参数缺失或超出可表示范围，无法执行打印。");
            }

            if (!printerMedia.IsAvailable)
            {
                result.Add(
                    AutoLabelErrorCode.PrinterInvalid,
                    "指定的打印机不存在或当前不可用。");
            }
            // Per REQ-VAL-01 (2026-12-11 Scheme B): driver paper size unavailable / mismatch is surfaced
            // as a non-blocking yellow warning in UI status/dialogs and does not block printing.

            var validFieldIds = new HashSet<string>(StringComparer.Ordinal);
            var serialRuleByFieldId = new Dictionary<string, SerialRule>(StringComparer.Ordinal);
            if (template.Fields == null)
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, "模板字段集合缺失，无法执行打印。");
            }
            else
            {
            foreach (var field in template.Fields)
            {
                if (field == null)
                {
                    result.Add(AutoLabelErrorCode.TemplateCorrupted, "模板字段集合包含空记录，无法执行打印。");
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
                                    AutoLabelErrorCode.TemplateCorrupted,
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
                                AutoLabelErrorCode.TemplateCorrupted,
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
                        AutoLabelErrorCode.TemplateCorrupted,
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
                        AutoLabelErrorCode.FieldRequiredEmpty,
                        $"必填字段「{field.DisplayName}」不能为空。",
                        fieldName: field.DisplayName);
                }

                if (field.FixedLength.HasValue && field.FixedLength.Value > 0 && !string.IsNullOrEmpty(val) && val.Length != field.FixedLength.Value)
                {
                    result.Add(
                        AutoLabelErrorCode.FieldLengthMismatch,
                        $"字段「{field.DisplayName}」长度必须恰好为 {field.FixedLength.Value} 位（当前 {val.Length} 位）。",
                        fieldName: field.DisplayName);
                }
            }
            }

            if (template.Elements == null)
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, "模板元素集合缺失，无法执行打印。");
            }
            else
            {
            foreach (var element in template.Elements)
            {
                if (element == null)
                {
                    result.Add(AutoLabelErrorCode.TemplateCorrupted, "模板元素集合包含空记录，无法执行打印。");
                    continue;
                }

                if (element is BarcodeElement barcode)
                {
                    ValidateBarcodeElementParameters(barcode, result);
                }
                else if (element is RectElement rect)
                {
                    ValidateRectElementParameters(rect, result);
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
                        AutoLabelErrorCode.TemplateCorrupted,
                        $"画布元素「{element.Id}」缺少数据段集合。",
                        elementId: element.Id);
                    continue;
                }

                foreach (var seg in segments)
                {
                    if (seg == null)
                    {
                        result.Add(
                            AutoLabelErrorCode.TemplateCorrupted,
                            $"画布元素「{element.Id}」包含空的数据段定义。",
                            elementId: element.Id);
                        continue;
                    }

                    if (seg.Kind == SegmentSourceKind.FieldReference &&
                        (string.IsNullOrWhiteSpace(seg.Value) || !validFieldIds.Contains(seg.Value)))
                    {
                        result.Add(
                            AutoLabelErrorCode.TemplateCorrupted,
                            $"画布元素「{element.Id}」引用了无效或不存在的字段「{seg.Value}」。",
                            fieldName: seg.Value,
                            elementId: element.Id);
                    }
                }
            }

            // REQ-DES-07: object-value references (missing / non-value target / self / cycles)
            foreach (var (elementId, message) in SegmentValueResolver.FindObjectReferenceIssues(template))
            {
                result.Add(AutoLabelErrorCode.ObjectReferenceInvalid, message, elementId: elementId);
            }

            // REQ-DES-08/09: transform & data type parameter validity
            foreach (var (elementId, message) in SegmentValueResolver.FindParameterIssues(template))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, message, elementId: elementId);
            }
            }

            return result;
        }

        private static void ValidateBarcodeElementParameters(BarcodeElement barcode, ValidationResult result)
        {
            if (!Enum.IsDefined(typeof(BarcodeSymbology), barcode.Symbology))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的码制枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(RotationDegrees), barcode.Rotation))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的旋转角度枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(HriPosition), barcode.HriPosition))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的可读性位置枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(BarcodeHriAlignment), barcode.HriAlignment))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的可读性对齐枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(QrStartMode), barcode.QrStartMode))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 QR 开始模式枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(QrErrorCorrectionLevel), barcode.QrErrorCorrection))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 QR 纠错级别枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(BarcodeTextEncoding), barcode.TextEncoding))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的字符编码枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(DataMatrixShapeMode), barcode.DataMatrixShape))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 Data Matrix 形状枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(DataMatrixPrefixMode), barcode.DataMatrixPrefix))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 Data Matrix 前缀枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(Code128CodeSetMode), barcode.Code128CodeSet))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 Code 128 代码集枚举值无效。", elementId: barcode.Id);
            }
            if (!Enum.IsDefined(typeof(Itf14BearerBarMode), barcode.Itf14BearerBar))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"条码元素「{barcode.Id}」的 ITF-14 保护框枚举值无效。", elementId: barcode.Id);
            }

            if (barcode.XDimensionMm.HasValue &&
                (!IsFinite(barcode.XDimensionMm.Value) || barcode.XDimensionMm.Value <= 0 || barcode.XDimensionMm.Value > 50.0))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的尺寸(X)必须大于 0 且不超过 50 mm。",
                    elementId: barcode.Id);
            }

            if (barcode.WideToNarrowRatio.HasValue &&
                (!IsFinite(barcode.WideToNarrowRatio.Value) || barcode.WideToNarrowRatio.Value < 2.0 || barcode.WideToNarrowRatio.Value > 3.0))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的长宽比必须在 2.0 到 3.0 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.QrVersion.HasValue && (barcode.QrVersion.Value < 1 || barcode.QrVersion.Value > 40))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 QR 版本必须在 1 到 40 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.QrModel != 2)
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 QR 模型仅支持标准模型 2。",
                    elementId: barcode.Id);
            }

            if (barcode.QrMaskPattern.HasValue && (barcode.QrMaskPattern.Value < 0 || barcode.QrMaskPattern.Value > 7))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 QR 掩码必须在 0 到 7 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.Pdf417ErrorCorrectionLevel.HasValue && (barcode.Pdf417ErrorCorrectionLevel.Value < 0 || barcode.Pdf417ErrorCorrectionLevel.Value > 8))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 PDF417 纠错级别必须在 0 到 8 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.Pdf417Columns.HasValue && (barcode.Pdf417Columns.Value < 1 || barcode.Pdf417Columns.Value > 30))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 PDF417 列数必须在 1 到 30 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.Pdf417Rows.HasValue && (barcode.Pdf417Rows.Value < 3 || barcode.Pdf417Rows.Value > 90))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 PDF417 行数必须在 3 到 90 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.Pdf417RowHeightMultiplier < 1 || barcode.Pdf417RowHeightMultiplier > 10)
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 PDF417 行高倍数必须在 1 到 10 之间。",
                    elementId: barcode.Id);
            }

            if (barcode.DataMatrixShape == DataMatrixShapeMode.FixedSize &&
                (!barcode.DataMatrixFixedWidth.HasValue || barcode.DataMatrixFixedWidth.Value <= 0 ||
                 !barcode.DataMatrixFixedHeight.HasValue || barcode.DataMatrixFixedHeight.Value <= 0))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」启用 Data Matrix 固定尺寸时必须指定有效的正整数宽高。",
                    elementId: barcode.Id);
            }
            else if ((barcode.DataMatrixFixedWidth.HasValue && barcode.DataMatrixFixedWidth.Value <= 0) ||
                     (barcode.DataMatrixFixedHeight.HasValue && barcode.DataMatrixFixedHeight.Value <= 0))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的 Data Matrix 固定尺寸必须为正整数。",
                    elementId: barcode.Id);
            }

            if (!IsFinite(barcode.HriOffsetXMm) || !IsFinite(barcode.HriOffsetYMm))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的可读性偏移值无效。",
                    elementId: barcode.Id);
            }

            // T2.8-P2 validation (ADR-0004)
            if (!Enum.IsDefined(typeof(ShapeDashStyle), barcode.BorderDashStyle))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的边框线型枚举值无效。",
                    elementId: barcode.Id);
            }

            if (!Enum.IsDefined(typeof(BarcodePrintMethod), barcode.PrintMethod))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的热敏打印方式枚举值无效。",
                    elementId: barcode.Id);
            }

            if (barcode.BarWidthReductionDots < 0)
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的条宽削减（BWR）点数不能为负数。",
                    elementId: barcode.Id);
            }
            else if (barcode.BarWidthReductionDots > 0 && BarcodeElement.Is2DSymbology(barcode.Symbology))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"二维条码元素「{barcode.Id}」（{barcode.Symbology}）不支持条宽削减（BWR），点数必须为 0。",
                    elementId: barcode.Id);
            }

            if (!IsFinite(barcode.BorderWidthMm) || barcode.BorderWidthMm < 0)
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的边框线宽必须为不小于 0 的有限数值。",
                    elementId: barcode.Id);
            }
            else if (barcode.BorderEnabled && barcode.BorderWidthMm <= 0)
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」启用边框时，边框线宽必须大于 0。",
                    elementId: barcode.Id);
            }

            if (!IsFinite(barcode.BorderPaddingMm) || barcode.BorderPaddingMm < 0)
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的边框内边距必须为不小于 0 的有限数值。",
                    elementId: barcode.Id);
            }

            if (!IsFinite(barcode.BorderCornerRadiusMm) || barcode.BorderCornerRadiusMm < 0)
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"条码元素「{barcode.Id}」的边框圆角半径必须为不小于 0 的有限数值。",
                    elementId: barcode.Id);
            }
            else if (barcode.BorderCornerRadiusMm > 0)
            {
                var shortSide = Math.Min(barcode.WidthMm, barcode.HeightMm);
                if (!IsFinitePositive(shortSide) || barcode.BorderCornerRadiusMm > (shortSide / 2.0) + 1e-9)
                {
                    result.Add(
                        AutoLabelErrorCode.TemplateCorrupted,
                        $"条码元素「{barcode.Id}」的边框圆角半径不能超过外框短边的一半。",
                        elementId: barcode.Id);
                }
            }
        }

        private static void ValidateRectElementParameters(RectElement rect, ValidationResult result)
        {
            var label = string.IsNullOrWhiteSpace(rect.Name) ? rect.Id : $"{rect.Name}({rect.Id})";

            if (!Enum.IsDefined(typeof(RotationDegrees), rect.Rotation))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"形状元素「{label}」的旋转角度枚举值无效。", elementId: rect.Id);
            }
            if (!Enum.IsDefined(typeof(ShapeKind), rect.ShapeKind))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"形状元素「{label}」的形状类型枚举值无效。", elementId: rect.Id);
            }
            if (!Enum.IsDefined(typeof(ShapeDashStyle), rect.DashStyle))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"形状元素「{label}」的线型枚举值无效。", elementId: rect.Id);
            }
            if (!Enum.IsDefined(typeof(ShapeArcClosure), rect.ArcClosure))
            {
                result.Add(AutoLabelErrorCode.TemplateCorrupted, $"形状元素「{label}」的圆弧闭合方式枚举值无效。", elementId: rect.Id);
            }

            var effectivelyFilled = rect.IsFilled && RectElement.ShapeSupportsFill(rect.ShapeKind, rect.ArcClosure);
            if (!IsFinite(rect.StrokeThicknessMm) ||
                (!effectivelyFilled && rect.StrokeThicknessMm <= 0) ||
                (effectivelyFilled && rect.StrokeThicknessMm < 0))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    effectivelyFilled
                        ? $"形状元素「{label}」已启用填充，描边线宽必须为不小于 0 的有限数值。"
                        : $"形状元素「{label}」未启用填充或为开放图形，描边线宽必须为大于 0 的有限数值。",
                    elementId: rect.Id);
            }

            if (!IsFinite(rect.CornerRadiusMm) || rect.CornerRadiusMm < 0)
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的边角半径必须为不小于 0 的有限数值。",
                    elementId: rect.Id);
            }

            if (rect.InnerRatio.HasValue &&
                (!IsFinite(rect.InnerRatio.Value) ||
                 rect.InnerRatio.Value < ShapeLibraryCatalog.InnerRatioMin ||
                 rect.InnerRatio.Value > ShapeLibraryCatalog.InnerRatioMax))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的内径比必须在 {ShapeLibraryCatalog.InnerRatioMin:F2} 到 {ShapeLibraryCatalog.InnerRatioMax:F2} 之间。",
                    elementId: rect.Id);
            }

            if (rect.AdjustRatio1.HasValue)
            {
                ShapeLibraryCatalog.TryGetAdjustRatio1Range(rect.ShapeKind, out var min1, out var max1, out _);
                if (!IsFinite(rect.AdjustRatio1.Value) || rect.AdjustRatio1.Value < min1 || rect.AdjustRatio1.Value > max1)
                {
                    result.Add(
                        AutoLabelErrorCode.TemplateCorrupted,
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
                        AutoLabelErrorCode.TemplateCorrupted,
                        $"形状元素「{label}」的比例参数 2 必须在 {min2:F2} 到 {max2:F2} 之间。",
                        elementId: rect.Id);
                }
            }

            if (rect.Sides.HasValue &&
                (rect.Sides.Value < ShapeLibraryCatalog.SidesMin || rect.Sides.Value > ShapeLibraryCatalog.SidesMax))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的边数/角数必须在 {ShapeLibraryCatalog.SidesMin} 到 {ShapeLibraryCatalog.SidesMax} 之间。",
                    elementId: rect.Id);
            }

            if (rect.ArcStartAngleDeg.HasValue &&
                (!IsFinite(rect.ArcStartAngleDeg.Value) ||
                 rect.ArcStartAngleDeg.Value < ShapeLibraryCatalog.ArcStartAngleMin ||
                 rect.ArcStartAngleDeg.Value > ShapeLibraryCatalog.ArcStartAngleMax))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的圆弧起始角必须在 {ShapeLibraryCatalog.ArcStartAngleMin:F0}° 到 {ShapeLibraryCatalog.ArcStartAngleMax:F0}° 之间。",
                    elementId: rect.Id);
            }

            if (rect.ArcSweepAngleDeg.HasValue &&
                (!IsFinite(rect.ArcSweepAngleDeg.Value) ||
                 rect.ArcSweepAngleDeg.Value < ShapeLibraryCatalog.ArcSweepAngleMin ||
                 rect.ArcSweepAngleDeg.Value > ShapeLibraryCatalog.ArcSweepAngleMax))
            {
                result.Add(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"形状元素「{label}」的圆弧扫描角必须在 {ShapeLibraryCatalog.ArcSweepAngleMin:F0}° 到 {ShapeLibraryCatalog.ArcSweepAngleMax:F0}° 之间。",
                    elementId: rect.Id);
            }
        }

        private static bool IsFinite(double v) => !double.IsNaN(v) && !double.IsInfinity(v);
        private static bool IsFinitePositive(double v) => IsFinite(v) && v > 0;
        private static bool IsFiniteNonNegative(double v) => IsFinite(v) && v >= 0;

        private static bool ArePageDimensionsPixelRepresentable(PageSetup page, int dpi)
        {
            const double maxSafePixelExtent = int.MaxValue / 4.0;
            var totalRowPixels = page.TotalRowWidthMm * dpi / 25.4;
            var heightPixels = page.LabelHeightMm * dpi / 25.4;
            if (!IsFinitePositive(totalRowPixels) || !IsFinitePositive(heightPixels))
            {
                return false;
            }

            if (totalRowPixels > maxSafePixelExtent || heightPixels > maxSafePixelExtent)
            {
                return false;
            }

            // A single physical print row cannot hold more columns than its horizontal pixel width.
            return page.Columns <= Math.Max(1.0, Math.Ceiling(totalRowPixels));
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
