using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    public enum ElementContentBindingMode
    {
        FixedText = 0,
        FieldReference = 1,
        MultiSegmentPreserved = 2
    }

    public sealed record FieldReferenceSummary(
        int TotalCount,
        int BarcodeCount,
        int TextCount,
        string DisplayText);

    public sealed record FieldValidationResult(
        bool IsValid,
        string? ErrorMessage = null,
        int? ParsedFixedLength = null,
        string? NormalizedSdkFieldName = null,
        string? PreviewText = null,
        int? ParsedDigitLength = null,
        long? ParsedInitialStart = null);

    public sealed record ElementBindingSnapshot(
        ElementContentBindingMode Mode,
        string FixedText,
        string? FieldId,
        int SegmentCount);

    public static class FieldConfigurationService
    {
        public static FieldValidationResult ValidateManualFieldInput(
            string? displayName,
            string? sdkFieldName,
            bool isRequired,
            string? fixedLengthText)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return new FieldValidationResult(false, "字段名称不能为空。");
            }

            int? parsedFixedLength = null;
            var trimmedLen = (fixedLengthText ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(trimmedLen))
            {
                if (!int.TryParse(trimmedLen, NumberStyles.Integer, CultureInfo.InvariantCulture, out var len) || len <= 0)
                {
                    return new FieldValidationResult(false, "固定长度必须为大于 0 的整数，留空表示不限制。");
                }

                parsedFixedLength = len;
            }

            var normalizedSdk = string.IsNullOrWhiteSpace(sdkFieldName) ? null : sdkFieldName!.Trim();
            var parts = new List<string>();
            parts.Add(isRequired ? "必填" : "选填");
            parts.Add(parsedFixedLength.HasValue ? $"定长 {parsedFixedLength.Value} 位" : "不限长度");
            parts.Add(normalizedSdk != null ? $"SDK: {normalizedSdk}" : "未设置 SDK 名");

            return new FieldValidationResult(
                IsValid: true,
                ErrorMessage: null,
                ParsedFixedLength: parsedFixedLength,
                NormalizedSdkFieldName: normalizedSdk,
                PreviewText: string.Join(" · ", parts));
        }

        public static string GetEffectiveDateTimeFormat(FieldSourceType sourceType, string? format)
        {
            var trimmedFormat = (format ?? string.Empty).Trim();
            if (!string.IsNullOrEmpty(trimmedFormat))
            {
                return trimmedFormat;
            }

            return sourceType == FieldSourceType.CurrentTime
                ? BatchDataExpander.DefaultTimeFormat
                : BatchDataExpander.DefaultDateFormat;
        }

        public static FieldValidationResult ValidateDateTimeFieldInput(
            string? displayName,
            FieldSourceType sourceType,
            string? format,
            DateTime referenceNow)
        {
            if (sourceType != FieldSourceType.CurrentDate && sourceType != FieldSourceType.CurrentTime)
            {
                return new FieldValidationResult(false, "数据源类型不是日期或时间字段。");
            }

            if (string.IsNullOrWhiteSpace(displayName))
            {
                return new FieldValidationResult(false, "字段名称不能为空。");
            }

            var effectiveFormat = GetEffectiveDateTimeFormat(sourceType, format);

            try
            {
                var preview = referenceNow.ToString(effectiveFormat, CultureInfo.InvariantCulture);
                return new FieldValidationResult(
                    IsValid: true,
                    ErrorMessage: null,
                    PreviewText: preview);
            }
            catch (FormatException)
            {
                return new FieldValidationResult(
                    false,
                    $"日期/时间格式「{effectiveFormat}」无效，请检查格式字符串。");
            }
        }

        public static FieldValidationResult ValidateSerialFieldInput(
            string? displayName,
            string? prefix,
            string? suffix,
            string? digitLengthText,
            string? initialStartText,
            SerialProgress? existingProgress = null,
            SerialRule? existingRule = null)
        {
            if (string.IsNullOrWhiteSpace(displayName))
            {
                return new FieldValidationResult(false, "流水号字段名称不能为空。");
            }

            var trimmedDigits = (digitLengthText ?? string.Empty).Trim();
            if (!int.TryParse(trimmedDigits, NumberStyles.Integer, CultureInfo.InvariantCulture, out var digitLength) ||
                digitLength < 1 || digitLength > 18)
            {
                return new FieldValidationResult(false, "流水号数字位数必须为 1 到 18 之间的整数。");
            }

            var radix = existingRule != null && BatchDataExpander.IsSupportedRadix(existingRule.EffectiveRadix)
                ? existingRule.EffectiveRadix
                : 10;
            var maxVal = BatchDataExpander.ComputeMaxSerialValue(digitLength, radix);
            var trimmedStart = (initialStartText ?? string.Empty).Trim();
            if (!long.TryParse(trimmedStart, NumberStyles.Integer, CultureInfo.InvariantCulture, out var initialStart) ||
                initialStart < 0 || initialStart > maxVal)
            {
                return new FieldValidationResult(
                    false,
                    $"初始起始号必须为 0 到 {maxVal} 之间的整数（符合 {digitLength} 位 {radix} 进制上限）。");
            }

            var normalizedPrefix = prefix ?? string.Empty;
            var normalizedSuffix = suffix ?? string.Empty;
            var rule = new SerialRule
            {
                Prefix = normalizedPrefix,
                Suffix = normalizedSuffix,
                DigitLength = digitLength,
                InitialStart = initialStart,
                Step = existingRule?.Step,
                DisableZeroPadding = existingRule?.DisableZeroPadding ?? false,
                ResetPolicy = existingRule?.ResetPolicy ?? SerialResetPolicy.None,
                Direction = existingRule?.Direction ?? SerialDirection.Ascending,
                Radix = existingRule?.Radix,
                ResetAt = existingRule?.ResetAt,
                CopiesPerNumber = existingRule?.CopiesPerNumber
            };

            if (!BatchDataExpander.ValidateSerialRule(rule, displayName!, out _, out var ruleErr))
            {
                return new FieldValidationResult(false, ruleErr);
            }

            var maxFormatted = BatchDataExpander.FormatSerial(rule, maxVal);
            string preview;
            if (existingProgress != null)
            {
                var tempField = new TemplateField { Id = "tmp", SourceType = FieldSourceType.SerialNumber, SerialRule = rule };
                var tempState = new TemplateRuntimeState();
                tempState.SerialProgressMap["tmp"] = existingProgress;
                var requiresConfirm = SerialRuleChangeEvaluator.RequiresManualConfirmation(tempField, tempState);

                if (requiresConfirm)
                {
                    var oldRule = new SerialRule
                    {
                        Prefix = existingProgress.RulePrefixSnapshot ?? string.Empty,
                        Suffix = existingProgress.RuleSuffixSnapshot ?? string.Empty,
                        DigitLength = Math.Max(1, Math.Min(18, existingProgress.RuleDigitLengthSnapshot)),
                        Radix = existingProgress.RuleRadixSnapshot
                    };
                    var oldLastFormatted = BatchDataExpander.FormatSerial(oldRule, existingProgress.LastUsedNumber);
                    preview = $"上次占用：{oldLastFormatted} · 规则已变更，打印前须人工核实起始号（上限 {maxFormatted}）";
                }
                else
                {
                    var lastFormatted = BatchDataExpander.FormatSerial(rule, existingProgress.LastUsedNumber);
                    long nextVal;
                    if (rule.ResetAt.HasValue && existingProgress.LastUsedNumber == rule.ResetAt.Value)
                    {
                        nextVal = rule.InitialStart;
                    }
                    else
                    {
                        nextVal = rule.Direction == SerialDirection.Descending
                            ? existingProgress.LastUsedNumber - rule.EffectiveStep
                            : existingProgress.LastUsedNumber + rule.EffectiveStep;
                    }
                    if (nextVal < 0 || nextVal > maxVal)
                    {
                        preview = $"上次占用：{lastFormatted} → 下次默认打印已超 {digitLength} 位范围（上限 {maxFormatted}）";
                    }
                    else
                    {
                        var nextFormatted = BatchDataExpander.FormatSerial(rule, nextVal);
                        preview = $"上次占用：{lastFormatted} → 下次默认打印：{nextFormatted}（上限 {maxFormatted}）";
                    }
                }
            }
            else
            {
                var initFormatted = BatchDataExpander.FormatSerial(rule, initialStart);
                preview = $"无历史进度 → 首次默认打印：{initFormatted}（上限 {maxFormatted}）";
            }

            return new FieldValidationResult(
                IsValid: true,
                ErrorMessage: null,
                PreviewText: preview,
                ParsedDigitLength: digitLength,
                ParsedInitialStart: initialStart);
        }

        public static FieldValidationResult ValidateField(
            TemplateField field,
            DateTime referenceNow,
            TemplateRuntimeState? runtimeState = null)
        {
            if (field == null)
            {
                return new FieldValidationResult(false, "字段定义不能为空。");
            }

            return field.SourceType switch
            {
                FieldSourceType.ManualInput => ValidateManualFieldInput(
                    field.DisplayName,
                    field.SdkFieldName,
                    field.IsRequired,
                    field.FixedLength.HasValue ? field.FixedLength.Value.ToString(CultureInfo.InvariantCulture) : string.Empty),
                FieldSourceType.CurrentDate or FieldSourceType.CurrentTime => ValidateDateTimeFieldInput(
                    field.DisplayName,
                    field.SourceType,
                    field.DateTimeFormat,
                    referenceNow),
                FieldSourceType.SerialNumber => ValidateSerialFieldInput(
                    field.DisplayName,
                    field.SerialRule?.Prefix,
                    field.SerialRule?.Suffix,
                    field.SerialRule != null ? field.SerialRule.DigitLength.ToString(CultureInfo.InvariantCulture) : string.Empty,
                    field.SerialRule != null ? field.SerialRule.InitialStart.ToString(CultureInfo.InvariantCulture) : string.Empty,
                    runtimeState != null && runtimeState.SerialProgressMap.TryGetValue(field.Id, out var prog) ? prog : null,
                    field.SerialRule),
                _ => new FieldValidationResult(false, "不支持的字段数据源类型。")
            };
        }

        public static FieldReferenceSummary GetFieldReferenceSummary(LabelTemplate template, string fieldId)
        {
            if (template == null || string.IsNullOrWhiteSpace(fieldId))
            {
                return new FieldReferenceSummary(0, 0, 0, "暂未被画布对象引用");
            }

            var barcodeCount = 0;
            var textCount = 0;

            foreach (var element in template.Elements)
            {
                switch (element)
                {
                    case BarcodeElement bc when bc.Segments.Any(s => s.IsFieldReference && string.Equals(s.Value, fieldId, StringComparison.Ordinal)):
                        barcodeCount++;
                        break;
                    case TextElement txt when txt.Segments.Any(s => s.IsFieldReference && string.Equals(s.Value, fieldId, StringComparison.Ordinal)):
                        textCount++;
                        break;
                }
            }

            var total = barcodeCount + textCount;
            var text = total == 0
                ? "暂未被画布对象引用"
                : $"已被 {total} 个对象引用（{barcodeCount} 个条码 · {textCount} 个文本）";

            return new FieldReferenceSummary(total, barcodeCount, textCount, text);
        }

        public static List<TemplateField> CloneFields(IEnumerable<TemplateField> fields)
        {
            var list = new List<TemplateField>();
            if (fields == null) return list;

            foreach (var f in fields)
            {
                if (f != null)
                {
                    list.Add(f.Clone());
                }
            }

            return list;
        }

        public static ElementBindingSnapshot? InspectElementBinding(LabelElement? element)
        {
            var segments = element switch
            {
                TextElement t => t.Segments,
                BarcodeElement b => b.Segments,
                _ => null
            };

            if (segments == null)
            {
                return null;
            }

            if (segments.Count == 0)
            {
                return new ElementBindingSnapshot(ElementContentBindingMode.FixedText, string.Empty, null, 0);
            }

            if (segments.Count == 1 && !segments[0].UsesExtendedFeatures)
            {
                var seg = segments[0];
                return seg.IsFieldReference
                    ? new ElementBindingSnapshot(ElementContentBindingMode.FieldReference, string.Empty, seg.Value, 1)
                    : new ElementBindingSnapshot(ElementContentBindingMode.FixedText, seg.Value ?? string.Empty, null, 1);
            }

            return new ElementBindingSnapshot(ElementContentBindingMode.MultiSegmentPreserved, string.Empty, null, segments.Count);
        }

        public static bool TryApplyElementBinding(
            LabelElement element,
            LabelTemplate template,
            ElementContentBindingMode mode,
            string? fixedText,
            string? fieldId,
            out string? errorMessage)
        {
            errorMessage = null;
            List<DataSegment>? segments = element switch
            {
                TextElement t => t.Segments,
                BarcodeElement b => b.Segments,
                _ => null
            };

            if (segments == null)
            {
                return true;
            }

            switch (mode)
            {
                case ElementContentBindingMode.FixedText:
                    segments.Clear();
                    segments.Add(DataSegment.Fixed(fixedText ?? string.Empty));
                    return true;

                case ElementContentBindingMode.FieldReference:
                    if (string.IsNullOrWhiteSpace(fieldId) ||
                        !template.Fields.Any(f => string.Equals(f.Id, fieldId, StringComparison.Ordinal)))
                    {
                        errorMessage = "请选择一个有效的模板字段作为引用数据源。";
                        return false;
                    }

                    segments.Clear();
                    segments.Add(DataSegment.Field(fieldId!));
                    return true;

                case ElementContentBindingMode.MultiSegmentPreserved:
                    return true;

                default:
                    errorMessage = "不支持的内容绑定方式。";
                    return false;
            }
        }

        public static List<DataSegment> CloneSegments(IEnumerable<DataSegment>? segments)
        {
            var result = new List<DataSegment>();
            if (segments == null) return result;
            foreach (var seg in segments)
            {
                if (seg == null) continue;
                result.Add(seg.Clone());
            }
            return result;
        }

        public static bool ValidateSegments(
            IReadOnlyList<DataSegment>? segments,
            LabelTemplate template,
            out string? errorMessage)
        {
            errorMessage = null;
            if (template == null)
            {
                errorMessage = "模板不能为空。";
                return false;
            }

            if (segments == null || segments.Count == 0)
            {
                errorMessage = "多段组合至少需要包含 1 个数据源子字符串段。";
                return false;
            }

            var fieldIds = new HashSet<string>(
                template.Fields.Where(f => !string.IsNullOrWhiteSpace(f.Id)).Select(f => f.Id),
                StringComparer.Ordinal);

            for (var i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                if (seg == null)
                {
                    errorMessage = $"第 {i + 1} 段数据无效。";
                    return false;
                }

                if (seg.Kind == SegmentSourceKind.FieldReference && (string.IsNullOrWhiteSpace(seg.Value) || !fieldIds.Contains(seg.Value)))
                {
                    errorMessage = $"第 {i + 1} 段引用了无效或不存在的字段「{seg.Value}」，请重新选择或删除该段。";
                    return false;
                }

                if (seg.Kind == SegmentSourceKind.ObjectValue &&
                    (string.IsNullOrWhiteSpace(seg.Value) ||
                     !template.Elements.Any(e => SegmentValueResolver.IsValueElement(e) && string.Equals(e.Id, seg.Value, StringComparison.Ordinal))))
                {
                    errorMessage = $"第 {i + 1} 段引用的对象不存在或不是文字/条码对象，请重新选择或删除该段。";
                    return false;
                }

                if (seg.Transform != null)
                {
                    if (seg.Transform.TruncateMode != TruncateMode.None && seg.Transform.TruncateLength <= 0)
                    {
                        errorMessage = $"第 {i + 1} 段的截断长度必须为大于 0 的整数。";
                        return false;
                    }
                    if (seg.Transform.DiscardLeftCount < 0 || seg.Transform.DiscardRightCount < 0)
                    {
                        errorMessage = $"第 {i + 1} 段的丢弃字符数不能为负数。";
                        return false;
                    }
                    if (seg.Transform.MinLength.HasValue && seg.Transform.MinLength.Value <= 0)
                    {
                        errorMessage = $"第 {i + 1} 段的最小字符数必须为大于 0 的整数。";
                        return false;
                    }
                    if (seg.Transform.MaxLength.HasValue && seg.Transform.MaxLength.Value <= 0)
                    {
                        errorMessage = $"第 {i + 1} 段的最大字符数必须为大于 0 的整数。";
                        return false;
                    }
                    if (seg.Transform.MinLength.HasValue && seg.Transform.MaxLength.HasValue && seg.Transform.MinLength.Value > seg.Transform.MaxLength.Value)
                    {
                        errorMessage = $"第 {i + 1} 段的最小字符数不能大于最大字符数。";
                        return false;
                    }
                    if (seg.Transform.PaddingDirection != PaddingDirection.None && !string.IsNullOrEmpty(seg.Transform.PaddingChar) && seg.Transform.PaddingChar!.Length != 1)
                    {
                        errorMessage = $"第 {i + 1} 段的填充字符必须为单个字符。";
                        return false;
                    }
                    if (!string.IsNullOrEmpty(seg.Transform.DateTimeOffsetFieldId))
                    {
                        if (seg.Transform.DateTimeOffsetAmount != 0)
                        {
                            errorMessage = $"第 {i + 1} 段不能同时配置固定日期偏移与变量日期偏移。";
                            return false;
                        }
                        if (!fieldIds.Contains(seg.Transform.DateTimeOffsetFieldId!))
                        {
                            errorMessage = $"第 {i + 1} 段的变量日期偏移引用了不存在的字段。";
                            return false;
                        }
                        if (seg.Kind == SegmentSourceKind.FieldReference && string.Equals(seg.Value, seg.Transform.DateTimeOffsetFieldId, StringComparison.Ordinal))
                        {
                            errorMessage = $"第 {i + 1} 段的变量日期偏移不能循环引用自身字段。";
                            return false;
                        }
                    }
                    if (seg.Transform.SearchReplace != null)
                    {
                        foreach (var r in seg.Transform.SearchReplace)
                        {
                            if (r != null && r.IsRegex && !string.IsNullOrEmpty(r.Find))
                            {
                                try
                                {
                                    _ = new System.Text.RegularExpressions.Regex(r.Find, System.Text.RegularExpressions.RegexOptions.None, SegmentValueResolver.RegexTimeout);
                                }
                                catch (ArgumentException)
                                {
                                    errorMessage = $"第 {i + 1} 段的搜索替换正则表达式语法无效。";
                                    return false;
                                }
                            }
                        }
                    }
                    if (seg.Transform.PositionEdits != null)
                    {
                        foreach (var edit in seg.Transform.PositionEdits)
                        {
                            if (edit == null || !Enum.IsDefined(typeof(PositionEditKind), edit.Kind) || edit.Index < 0)
                            {
                                errorMessage = $"第 {i + 1} 段的位置编辑配置无效。";
                                return false;
                            }
                            if (edit.Kind == PositionEditKind.Delete && (!edit.Length.HasValue || edit.Length.Value < 0))
                            {
                                errorMessage = $"第 {i + 1} 段的位置删除长度必须为大于或等于 0 的整数。";
                                return false;
                            }
                        }
                    }
                    if (seg.Transform.ConditionalSuppression != null)
                    {
                        if (!Enum.IsDefined(typeof(ConditionalSuppressionOperator), seg.Transform.ConditionalSuppression.Operator))
                        {
                            errorMessage = $"第 {i + 1} 段的条件抑制运算符无效。";
                            return false;
                        }
                        if (seg.Transform.ConditionalSuppression.Operator == ConditionalSuppressionOperator.Regex)
                        {
                            try
                            {
                                _ = new System.Text.RegularExpressions.Regex(seg.Transform.ConditionalSuppression.Operand ?? string.Empty, System.Text.RegularExpressions.RegexOptions.None, SegmentValueResolver.RegexTimeout);
                            }
                            catch (ArgumentException)
                            {
                                errorMessage = $"第 {i + 1} 段的条件抑制正则表达式语法无效。";
                                return false;
                            }
                        }
                    }
                }

                if (seg.DataType != null)
                {
                    if (!string.IsNullOrEmpty(seg.DataType.CharacterTemplate) && !string.IsNullOrEmpty(seg.DataType.InputMask))
                    {
                        errorMessage = $"第 {i + 1} 段不能同时配置字符模板与输入掩码。";
                        return false;
                    }
                    if (seg.DataType.CustomCharacterSet != null && seg.DataType.CustomCharacterSet.Length == 0)
                    {
                        errorMessage = $"第 {i + 1} 段的自定义字符集不能为空。";
                        return false;
                    }
                    var pat = !string.IsNullOrEmpty(seg.DataType.CharacterTemplate) ? seg.DataType.CharacterTemplate : seg.DataType.InputMask;
                    if (!string.IsNullOrEmpty(pat) && !SegmentValueResolver.ValidateCharacterPattern(pat!, seg.DataType.CustomCharacterSet, out var patErr))
                    {
                        errorMessage = $"第 {i + 1} 段的字符模板/输入掩码无效：{patErr}";
                        return false;
                    }
                }

                if (seg.DataType != null && (seg.DataType.ValueType == SegmentValueType.Date || seg.DataType.ValueType == SegmentValueType.Time))
                {
                    if (!string.IsNullOrWhiteSpace(seg.DataType.DateTimeFormat))
                    {
                        try
                        {
                            _ = DateTime.UtcNow.ToString(seg.DataType.DateTimeFormat, CultureInfo.InvariantCulture);
                        }
                        catch (FormatException)
                        {
                            errorMessage = $"第 {i + 1} 段的日期/时间格式「{seg.DataType.DateTimeFormat}」无效。";
                            return false;
                        }
                    }

                    if (seg.DataType.DateTimeSource == DateTimeSourceMode.SystemClock)
                    {
                        if (seg.Kind == SegmentSourceKind.ObjectValue)
                        {
                            errorMessage = $"第 {i + 1} 段：引用对象不可使用当前系统日期/时间，请改为解析数据源值。";
                            return false;
                        }
                        if (seg.Kind == SegmentSourceKind.FieldReference)
                        {
                            var field = template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                            if (field != null && (field.SourceType == FieldSourceType.ManualInput || field.SourceType == FieldSourceType.SerialNumber))
                            {
                                errorMessage = $"第 {i + 1} 段：变量或序列化子字符串不可使用当前系统日期/时间。";
                                return false;
                            }
                        }
                    }
                }

                if (seg.DataType != null && seg.DataType.ValueType == SegmentValueType.Number &&
                    (seg.DataType.DecimalPlaces < 0 || seg.DataType.DecimalPlaces > SegmentDataType.MaxDecimalPlaces))
                {
                    errorMessage = $"第 {i + 1} 段的小数位数须在 0 到 {SegmentDataType.MaxDecimalPlaces} 之间。";
                    return false;
                }

                if (seg.DataType != null &&
                    (seg.DataType.ValueType == SegmentValueType.DateTime || seg.DataType.ValueType == SegmentValueType.SerialNumber))
                {
                    if (seg.Kind == SegmentSourceKind.ObjectValue)
                    {
                        errorMessage = $"第 {i + 1} 段：引用对象不可使用日期/时间（当前时间）或流水号数据类型。";
                        return false;
                    }
                    if (seg.Kind == SegmentSourceKind.FieldReference)
                    {
                        var field = template.Fields.FirstOrDefault(f => string.Equals(f.Id, seg.Value, StringComparison.Ordinal));
                        if (field == null || field.SourceType == FieldSourceType.ManualInput)
                        {
                            errorMessage = $"第 {i + 1} 段：变量不可使用日期/时间（当前时间）或流水号数据类型。";
                            return false;
                        }
                        if (seg.DataType.ValueType == SegmentValueType.DateTime &&
                            field.SourceType != FieldSourceType.CurrentDate &&
                            field.SourceType != FieldSourceType.CurrentTime)
                        {
                            errorMessage = $"第 {i + 1} 段：数据类型与关联数据源类型不匹配。";
                            return false;
                        }
                        if (seg.DataType.ValueType == SegmentValueType.SerialNumber &&
                            field.SourceType != FieldSourceType.SerialNumber)
                        {
                            errorMessage = $"第 {i + 1} 段：数据类型与关联数据源类型不匹配。";
                            return false;
                        }
                    }
                    else
                    {
                        errorMessage = $"第 {i + 1} 段：当前时间或流水号数据类型必须关联有效的日期/时间或流水号规则。";
                        return false;
                    }
                }
            }

            return true;
        }

        public static bool TryApplyElementSegments(
            LabelElement element,
            LabelTemplate template,
            IReadOnlyList<DataSegment> segments,
            out string? errorMessage)
        {
            errorMessage = null;
            List<DataSegment>? targetSegments = element switch
            {
                TextElement t => t.Segments,
                BarcodeElement b => b.Segments,
                _ => null
            };

            if (targetSegments == null)
            {
                return true;
            }

            if (!ValidateSegments(segments, template, out errorMessage))
            {
                return false;
            }

            var previous = CloneSegments(targetSegments);
            targetSegments.Clear();
            targetSegments.AddRange(CloneSegments(segments));

            // REQ-DES-07: reject self / cyclic object-value references introduced by this edit
            var objectIssue = SegmentValueResolver.FindObjectReferenceIssues(template)
                .FirstOrDefault(issue => string.Equals(issue.ElementId, element.Id, StringComparison.Ordinal) ||
                                         issue.Message.Contains(element.Id));
            if (!string.IsNullOrEmpty(objectIssue.Message))
            {
                targetSegments.Clear();
                targetSegments.AddRange(previous);
                errorMessage = "对象值不能引用自身或形成循环引用，请重新选择引用对象。";
                return false;
            }

            return true;
        }

        public static string GetElementTypeLabel(LabelElement? element) => element switch
        {
            TextElement => "文本",
            BarcodeElement => "条码",
            ImageElement => "图片",
            LineElement => "分隔线",
            RectElement => "形状",
            _ => "对象"
        };

        /// <summary>Ensures every element in <paramref name="template"/> has a unique BarTender-style name (e.g. 文本 1, 条码 1).</summary>
        public static void EnsureElementNames(LabelTemplate? template)
        {
            if (template?.Elements == null) return;
            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in template.Elements)
            {
                if (el != null && !string.IsNullOrWhiteSpace(el.Name))
                {
                    used.Add(el.Name!.Trim());
                }
            }

            foreach (var el in template.Elements)
            {
                if (el == null) continue;
                if (!string.IsNullOrWhiteSpace(el.Name))
                {
                    el.Name = el.Name!.Trim();
                    continue;
                }

                var prefix = LocalizationService.TranslateRuntimeText(GetElementTypeLabel(el));
                var n = 1;
                string candidate;
                do
                {
                    candidate = $"{prefix} {n++}";
                }
                while (!used.Add(candidate));
                el.Name = candidate;
            }
        }

        public static string DescribeElement(LabelElement? element, LabelTemplate? template)
        {
            if (element == null) return LocalizationService.TranslateRuntimeText("（无效对象）");
            if (!string.IsNullOrWhiteSpace(element.Name))
            {
                return element.Name!.Trim();
            }

            var kind = LocalizationService.TranslateRuntimeText(GetElementTypeLabel(element));
            if (template?.Elements != null)
            {
                var ordinal = 0;
                foreach (var el in template.Elements)
                {
                    if (el != null && el.GetType() == element.GetType())
                    {
                        ordinal++;
                        if (ReferenceEquals(el, element) || string.Equals(el.Id, element.Id, StringComparison.Ordinal))
                        {
                            return $"{kind} {ordinal}";
                        }
                    }
                }
            }
            return kind;
        }

        public static string FormatSegmentDisplay(DataSegment segment, int index, LabelTemplate template)
        {
            var number = index + 1;
            var suffix = (segment.Transform != null && !segment.Transform.IsEmpty ? $" · {LocalizationService.TranslateRuntimeText("转换")}" : string.Empty) +
                         (segment.DataType != null && !segment.DataType.IsDefault ? $" · {LocalizationService.TranslateRuntimeText("类型")}" : string.Empty);

            if (segment.Kind == SegmentSourceKind.ObjectValue)
            {
                var target = template.Elements.FirstOrDefault(e => string.Equals(e.Id, segment.Value, StringComparison.Ordinal));
                return target == null
                    ? $"{number}. ⚠ {LocalizationService.TranslateRuntimeText("无效对象引用")}{suffix}"
                    : $"{number}. {LocalizationService.TranslateRuntimeText("对象值")} → {DescribeElement(target, template)}{suffix}";
            }

            if (segment.Kind == SegmentSourceKind.FixedText)
            {
                return $"{number}. \"{segment.Value}\" ({LocalizationService.TranslateRuntimeText("固定文本")}){suffix}";
            }

            var field = template.Fields.FirstOrDefault(f => string.Equals(f.Id, segment.Value, StringComparison.Ordinal));
            if (field == null)
            {
                return $"{number}. ⚠ {LocalizationService.TranslateRuntimeText("无效字段引用")} ({segment.Value}){suffix}";
            }

            var kind = LocalizationService.TranslateRuntimeText(field.SourceType switch
            {
                FieldSourceType.ManualInput => "人工输入",
                FieldSourceType.CurrentDate => "当前日期",
                FieldSourceType.CurrentTime => "当前时间",
                FieldSourceType.SerialNumber => "流水号",
                _ => "字段"
            });
            return $"{number}. {field.DisplayName} ({kind}){suffix}";
        }
    }
}
