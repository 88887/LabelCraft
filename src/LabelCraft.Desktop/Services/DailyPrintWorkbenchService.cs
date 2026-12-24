using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;

namespace LabelCraft.Desktop.Services
{
    public sealed record DailyPrintPlanValidationResult(
        bool IsValid,
        PrintExecutionPlan? Plan,
        LabelCraftErrorCode ErrorCode,
        string? ErrorMessage,
        string? FieldName = null);

    public sealed record SerialFieldDisplayItem(
        string FieldId,
        string DisplayName,
        string HintText,
        string DefaultStartText,
        bool RequiresManualConfirmation,
        string? ConfirmationWarningText,
        string? ChangeReasonText = null,
        string? SuggestedStartText = null);

    public sealed record SerialDisplayState(
        string HintText,
        string DefaultStartText,
        bool RequiresManualConfirmation = false,
        string? ConfirmationWarningText = null,
        IReadOnlyList<SerialFieldDisplayItem>? Fields = null);

    public static class DailyPrintWorkbenchService
    {
        private static readonly Regex WindowsPathRegex = new(
            @"(?:[A-Za-z]:\\|\\\\)[^\r\n""'<>|]+",
            RegexOptions.Compiled);

        private static readonly Regex StackFrameRegex = new(
            @"(?im)^\s*(?:at|在)\s+[\w\.<>`\[\], ]+\(.*$",
            RegexOptions.Compiled);

        public static DailyPrintPlanValidationResult TryBuildValidatedPlan(
            LabelTemplate template,
            bool isSerialMode,
            IReadOnlyDictionary<string, string> manualInputs,
            string? fixedQtyText,
            string? serialStartText,
            string? serialCountText,
            string? copiesPerSerialText,
            TemplateRuntimeState? runtimeState = null,
            bool serialRuleConfirmedByOperator = false,
            DateTime? localNow = null,
            IReadOnlyDictionary<string, string>? additionalSerialStartTexts = null,
            IReadOnlyDictionary<string, bool>? perFieldSerialRuleConfirmations = null)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            var resolvedInputs = manualInputs != null
                ? new Dictionary<string, string>(manualInputs, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);

            if (!isSerialMode)
            {
                if (!TryParseStrictPositiveInt(fixedQtyText, out var fixedQty))
                {
                    return new DailyPrintPlanValidationResult(
                        false,
                        null,
                        LabelCraftErrorCode.QuantityInvalid,
                        "打印份数必须为大于零的整数。",
                        "打印份数");
                }

                return new DailyPrintPlanValidationResult(
                    true,
                    new PrintExecutionPlan
                    {
                        Mode = PrintMode.FixedContent,
                        ResolvedManualInputs = resolvedInputs,
                        FixedQuantity = fixedQty
                    },
                    LabelCraftErrorCode.None,
                    null);
            }

            if (!TryParseStrictPositiveInt(serialCountText, out var serialCount))
            {
                return new DailyPrintPlanValidationResult(
                    false,
                    null,
                    LabelCraftErrorCode.QuantityInvalid,
                    "流水号个数必须为大于零的整数。",
                    "流水号个数");
            }

            if (!TryParseStrictPositiveInt(copiesPerSerialText, out var copiesPerSerial))
            {
                return new DailyPrintPlanValidationResult(
                    false,
                    null,
                    LabelCraftErrorCode.QuantityInvalid,
                    "每号份数必须为大于零的整数。",
                    "每号份数");
            }

            var plan = new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                ResolvedManualInputs = resolvedInputs,
                SerialCount = serialCount,
                CopiesPerSerial = copiesPerSerial
            };

            var serialFields = template.Fields
                .Where(f => f.SourceType == FieldSourceType.SerialNumber)
                .ToList();

            if (serialFields.Count > 0)
            {
                string? ResolveRawStartText(TemplateField field, int index)
                {
                    if (additionalSerialStartTexts != null &&
                        additionalSerialStartTexts.TryGetValue(field.Id, out var perFieldText))
                    {
                        return perFieldText;
                    }

                    return index == 0 ? serialStartText : null;
                }

                bool IsFieldConfirmed(TemplateField field)
                {
                    if (perFieldSerialRuleConfirmations != null &&
                        perFieldSerialRuleConfirmations.TryGetValue(field.Id, out var explicitConfirmed))
                    {
                        return explicitConfirmed;
                    }

                    return serialRuleConfirmedByOperator;
                }

                // First pass: collect ALL serial fields requiring manual confirmation that are not yet confirmed or missing start value
                var unconfirmedFields = new List<TemplateField>();
                for (int i = 0; i < serialFields.Count; i++)
                {
                    var snField = serialFields[i];
                    var requiresConfirm = runtimeState != null &&
                        SerialRuleChangeEvaluator.RequiresManualConfirmation(snField, runtimeState);
                    if (!requiresConfirm)
                    {
                        continue;
                    }

                    var trimmedStart = (ResolveRawStartText(snField, i) ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(trimmedStart) || !IsFieldConfirmed(snField))
                    {
                        unconfirmedFields.Add(snField);
                    }
                }

                if (unconfirmedFields.Count > 0)
                {
                    var joinedNames = string.Join("」、「", unconfirmedFields.Select(f => f.DisplayName));
                    return new DailyPrintPlanValidationResult(
                        false,
                        null,
                        LabelCraftErrorCode.SerialConfirmationRequired,
                        $"流水号字段「{joinedNames}」规则已变更，请先人工核实并确认本次起始号。",
                        unconfirmedFields[0].DisplayName);
                }

                // Second pass: validate numeric start values and populate ManualSerialStarts / SerialRuleConfirmations
                var effectiveNow = localNow ?? DateTime.Now;
                for (int i = 0; i < serialFields.Count; i++)
                {
                    var snField = serialFields[i];
                    var requiresConfirm = runtimeState != null &&
                        SerialRuleChangeEvaluator.RequiresManualConfirmation(snField, runtimeState);
                    var rawStart = ResolveRawStartText(snField, i);
                    var trimmedStart = (rawStart ?? string.Empty).Trim();

                    // For secondary unchanged serial fields with no explicit input, do not inject ManualSerialStarts
                    // so BatchDataExpander preserves disk SerialProgress (including CopiesUsed and cross-process advances).
                    if (!requiresConfirm && i > 0 && string.IsNullOrEmpty(trimmedStart))
                    {
                        continue;
                    }

                    if (string.IsNullOrEmpty(trimmedStart))
                    {
                        return new DailyPrintPlanValidationResult(
                            false,
                            null,
                            LabelCraftErrorCode.QuantityInvalid,
                            "本次起始号不能为空，请输入非负整数。",
                            snField.DisplayName);
                    }

                    if (trimmedStart.StartsWith("-", StringComparison.Ordinal))
                    {
                        var unsignedPart = trimmedStart.Substring(1);
                        if (unsignedPart.Length > 0 && unsignedPart.All(c => c >= '0' && c <= '9'))
                        {
                            return new DailyPrintPlanValidationResult(
                                false,
                                null,
                                LabelCraftErrorCode.SerialLimitExceeded,
                                $"流水号字段「{snField.DisplayName}」起始号不能为负数。",
                                snField.DisplayName);
                        }

                        return new DailyPrintPlanValidationResult(
                            false,
                            null,
                            LabelCraftErrorCode.QuantityInvalid,
                            $"流水号字段「{snField.DisplayName}」起始号必须为整数。",
                            snField.DisplayName);
                    }

                    if (!trimmedStart.All(c => c >= '0' && c <= '9') ||
                        !long.TryParse(trimmedStart, NumberStyles.None, CultureInfo.InvariantCulture, out var startNumber))
                    {
                        return new DailyPrintPlanValidationResult(
                            false,
                            null,
                            LabelCraftErrorCode.QuantityInvalid,
                            $"流水号字段「{snField.DisplayName}」起始号必须为非负整数。",
                            snField.DisplayName);
                    }

                    var isDefaultContinuation = false;
                    if (!requiresConfirm && snField.SerialRule != null)
                    {
                        SerialProgress? progress = null;
                        runtimeState?.SerialProgressMap.TryGetValue(snField.Id, out progress);
                        var defaultState = BatchDataExpander.ResolveDefaultSerialStart(
                            snField.SerialRule,
                            progress,
                            effectiveNow,
                            copiesPerSerial);
                        isDefaultContinuation = startNumber == defaultState.StartNumber;
                    }

                    // Only pass ManualSerialStarts when operator explicitly overrides the default continuation
                    // or confirms a rule change; otherwise let BatchDataExpander re-read latest disk SerialProgress
                    // (preserving CopiesUsed and cross-process advances).
                    if (!isDefaultContinuation)
                    {
                        plan.ManualSerialStarts[snField.Id] = startNumber;
                    }

                    if (requiresConfirm && IsFieldConfirmed(snField) && runtimeState != null)
                    {
                        var confirmation = SerialRuleChangeEvaluator.CreateConfirmation(snField, runtimeState);
                        if (confirmation != null)
                        {
                            plan.SerialRuleConfirmations[snField.Id] = confirmation;
                        }
                    }
                }
            }

            return new DailyPrintPlanValidationResult(true, plan, LabelCraftErrorCode.None, null);
        }

        public static SerialDisplayState BuildSerialDisplayState(
            LabelTemplate template,
            TemplateRuntimeState runtimeState,
            DateTime? localNow = null,
            int batchCopiesPerSerial = 1)
        {
            var serialFields = template.Fields
                .Where(f => f.SourceType == FieldSourceType.SerialNumber && f.SerialRule != null)
                .ToList();
            if (serialFields.Count == 0)
            {
                return new SerialDisplayState("当前模板未配置流水号字段", "1", Fields: Array.Empty<SerialFieldDisplayItem>());
            }

            var now = localNow ?? DateTime.Now;
            var effectiveBatchCopies = Math.Max(1, batchCopiesPerSerial);
            var items = new List<SerialFieldDisplayItem>(serialFields.Count);
            foreach (var snField in serialFields)
            {
                items.Add(BuildSingleSerialFieldDisplayItem(snField, runtimeState, now, effectiveBatchCopies));
            }

            var first = items[0];
            if (items.Count == 1)
            {
                return new SerialDisplayState(
                    first.HintText,
                    first.DefaultStartText,
                    first.RequiresManualConfirmation,
                    first.ConfirmationWarningText,
                    items);
            }

            var confirmItems = items.Where(i => i.RequiresManualConfirmation).ToList();
            var anyRequiresConfirm = confirmItems.Count > 0;
            var summaryHint = string.Join("\n", items.Select(i => $"[{i.DisplayName}] {i.HintText}"));
            string? summaryWarning = null;
            if (anyRequiresConfirm)
            {
                var lines = confirmItems.Select(i =>
                    $"• {i.DisplayName}：{i.ChangeReasonText ?? "规则已变更"}（建议起始号：{i.SuggestedStartText ?? "1"}）");
                summaryWarning = "以下流水号字段规则已变更，打印前须人工核实起始号并勾选确认：\n" + string.Join("\n", lines);
            }

            return new SerialDisplayState(
                summaryHint,
                first.DefaultStartText,
                anyRequiresConfirm,
                summaryWarning,
                items);
        }

        private static SerialFieldDisplayItem BuildSingleSerialFieldDisplayItem(
            TemplateField snField,
            TemplateRuntimeState runtimeState,
            DateTime now,
            int batchCopiesPerSerial)
        {
            var rule = snField.SerialRule!;
            var digits = Math.Max(1, Math.Min(18, rule.DigitLength));
            var radix = BatchDataExpander.IsSupportedRadix(rule.EffectiveRadix) ? rule.EffectiveRadix : 10;

            if (runtimeState.SerialProgressMap.TryGetValue(snField.Id, out var progress))
            {
                if (SerialRuleChangeEvaluator.RequiresManualConfirmation(snField, runtimeState))
                {
                    var oldRule = new SerialRule
                    {
                        Prefix = progress.RulePrefixSnapshot ?? string.Empty,
                        Suffix = progress.RuleSuffixSnapshot ?? string.Empty,
                        DigitLength = Math.Max(1, Math.Min(18, progress.RuleDigitLengthSnapshot)),
                        Radix = progress.RuleRadixSnapshot
                    };
                    var oldFormatted = BatchDataExpander.FormatSerial(oldRule, progress.LastUsedNumber);
                    var reason = DescribeRuleChangeReasons(snField, progress);
                    var suggestedStartText = rule.PreserveCharacterLength && radix == 10
                        ? rule.InitialStart.ToString("D" + digits, CultureInfo.InvariantCulture)
                        : rule.InitialStart.ToString(CultureInfo.InvariantCulture);

                    return new SerialFieldDisplayItem(
                        snField.Id,
                        snField.DisplayName,
                        $"⚠ 规则已变更（{reason}，上次占用：{oldFormatted}，建议起始号：{suggestedStartText}），请核实并填写新起始号",
                        string.Empty,
                        RequiresManualConfirmation: true,
                        ConfirmationWarningText: $"流水号字段「{snField.DisplayName}」规则已变更（{reason}，建议起始号：{suggestedStartText}），打印前须人工核实起始号。",
                        ChangeReasonText: reason,
                        SuggestedStartText: suggestedStartText);
                }

                var lastFormatted = BatchDataExpander.FormatSerial(rule, progress.LastUsedNumber);
                var maxVal = BatchDataExpander.ComputeMaxSerialValue(digits, radix);
                var defaultState = BatchDataExpander.ResolveDefaultSerialStart(rule, progress, now, batchCopiesPerSerial);
                var nextNumber = defaultState.StartNumber;
                var shouldReset = defaultState.IsReset;
                var isResumingPartial = defaultState.IsResumingPartial;

                var nextStartText = rule.PreserveCharacterLength && radix == 10 && nextNumber >= 0
                    ? nextNumber.ToString("D" + digits, CultureInfo.InvariantCulture)
                    : nextNumber.ToString(CultureInfo.InvariantCulture);

                if (defaultState.IsOutOfBounds)
                {
                    return new SerialFieldDisplayItem(
                        snField.Id,
                        snField.DisplayName,
                        $"上次占用：{lastFormatted} · ⚠ 已达 {digits} 位范围上限（0 ~ {maxVal}）",
                        nextStartText,
                        RequiresManualConfirmation: false,
                        ConfirmationWarningText: null,
                        SuggestedStartText: nextStartText);
                }

                var nextFormatted = BatchDataExpander.FormatSerial(rule, nextNumber);
                var effectiveCopies = rule.CopiesPerNumber is > 1 ? rule.CopiesPerNumber.Value : Math.Max(1, batchCopiesPerSerial);
                var tag = shouldReset
                    ? "（已触发自动重置）"
                    : (isResumingPartial ? $"（余 {effectiveCopies - defaultState.InitialCopiesUsed} 份待续）" : string.Empty);
                return new SerialFieldDisplayItem(
                    snField.Id,
                    snField.DisplayName,
                    $"上次占用：{lastFormatted} → 默认接续：{nextFormatted}{tag}",
                    nextStartText,
                    RequiresManualConfirmation: false,
                    ConfirmationWarningText: null,
                    SuggestedStartText: nextStartText);
            }

            var initFormatted = BatchDataExpander.FormatSerial(rule, rule.InitialStart);
            var initStartText = rule.PreserveCharacterLength && radix == 10
                ? rule.InitialStart.ToString("D" + digits, CultureInfo.InvariantCulture)
                : rule.InitialStart.ToString(CultureInfo.InvariantCulture);
            return new SerialFieldDisplayItem(
                snField.Id,
                snField.DisplayName,
                $"上次占用：无 → 初始起始号：{initFormatted}",
                initStartText,
                RequiresManualConfirmation: false,
                ConfirmationWarningText: null,
                SuggestedStartText: initStartText);
        }

        private static string DescribeRuleChangeReasons(TemplateField snField, SerialProgress progress)
        {
            var rule = snField.SerialRule!;
            var reasons = new List<string>();
            if (!string.Equals(progress.RulePrefixSnapshot ?? string.Empty, rule.Prefix ?? string.Empty, StringComparison.Ordinal))
            {
                reasons.Add("前缀修改");
            }

            if (!string.Equals(progress.RuleSuffixSnapshot ?? string.Empty, rule.Suffix ?? string.Empty, StringComparison.Ordinal))
            {
                reasons.Add("后缀修改");
            }

            if (rule.DigitLength < progress.RuleDigitLengthSnapshot)
            {
                reasons.Add("位数缩短");
            }

            var oldDirection = progress.RuleDirectionSnapshot ?? SerialDirection.Ascending;
            if (rule.Direction != oldDirection)
            {
                reasons.Add("方向变更");
            }

            var oldRadix = progress.RuleRadixSnapshot ?? 10;
            if (rule.EffectiveRadix != oldRadix)
            {
                reasons.Add("进制变更");
            }

            if (rule.ResetAt != progress.RuleResetAtSnapshot)
            {
                reasons.Add("到达重置值变更");
            }

            var oldCopiesPerNumber = progress.RuleCopiesPerNumberSnapshot ?? 1;
            if (rule.EffectiveCopiesPerNumber != oldCopiesPerNumber)
            {
                reasons.Add("每序号份数变更");
            }

            return reasons.Count > 0 ? string.Join("、", reasons) : "规则已变更";
        }

        public static PrintExecutionPlan BuildDesignerPreviewPlan(
            LabelTemplate template,
            TemplateRuntimeState runtimeState,
            DateTime localNow,
            IReadOnlyDictionary<string, string>? manualInputs = null)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (runtimeState == null) throw new ArgumentNullException(nameof(runtimeState));

            var resolvedInputs = manualInputs != null
                ? new Dictionary<string, string>(manualInputs, StringComparer.Ordinal)
                : new Dictionary<string, string>(StringComparer.Ordinal);

            // In Design Mode, preview reflects configured variable DefaultValue (if present) without mutating LastManualValues.
            foreach (var mf in template.Fields.Where(f => f.SourceType == FieldSourceType.ManualInput && f.DefaultValue != null))
            {
                resolvedInputs[mf.Id] = mf.DefaultValue!;
            }

            var plan = new PrintExecutionPlan
            {
                Mode = PrintMode.SerialIncrement,
                ResolvedManualInputs = resolvedInputs,
                SerialCount = 1,
                CopiesPerSerial = 1,
                LenientElementResolution = true
            };

            foreach (var sf in template.Fields.Where(f => f.SourceType == FieldSourceType.SerialNumber && f.SerialRule != null))
            {
                var rule = sf.SerialRule!;
                if (rule.DigitLength < 1 || rule.DigitLength > 18 || !BatchDataExpander.IsSupportedRadix(rule.EffectiveRadix))
                {
                    continue;
                }

                var maxVal = BatchDataExpander.ComputeMaxSerialValue(rule.DigitLength, rule.EffectiveRadix);
                runtimeState.SerialProgressMap.TryGetValue(sf.Id, out var progress);
                var defaultState = BatchDataExpander.ResolveDefaultSerialStart(rule, progress, localNow, plan.CopiesPerSerial);
                var requiresConfirm = SerialRuleChangeEvaluator.RequiresManualConfirmation(sf, runtimeState);

                if (requiresConfirm || defaultState.IsOutOfBounds)
                {
                    var safeCandidate = !defaultState.IsOutOfBounds && (!requiresConfirm || !rule.ResetAt.HasValue)
                        ? defaultState.StartNumber
                        : rule.InitialStart;
                    plan.ManualSerialStarts[sf.Id] = Math.Max(0, Math.Min(safeCandidate, maxVal));

                    if (requiresConfirm)
                    {
                        var previewConfirmation = SerialRuleChangeEvaluator.CreateConfirmation(sf, runtimeState);
                        if (previewConfirmation != null)
                        {
                            plan.SerialRuleConfirmations[sf.Id] = previewConfirmation;
                        }
                    }
                }
            }

            return plan;
        }

        public static string SanitizeErrorMessage(LabelCraftErrorCode errorCode, string? rawMessage)
        {
            var fallback = errorCode switch
            {
                LabelCraftErrorCode.FontMissing => "本机缺少模板所用字体，请安装缺失字体后重试。",
                LabelCraftErrorCode.PrinterInvalid => "指定的打印机不存在或当前不可用，请重新选择本机打印机。",
                LabelCraftErrorCode.PaperSizeUnavailable => "无法获取所选打印机驱动的纸张尺寸，已停止打印。",
                LabelCraftErrorCode.PaperSizeMismatch => "驱动纸张尺寸与模板设置不一致，已停止打印。",
                LabelCraftErrorCode.FieldRequiredEmpty => "必填字段不能为空，请补充后重试。",
                LabelCraftErrorCode.FieldLengthMismatch => "字段输入长度不符合固定长度规则，请检查后重试。",
                LabelCraftErrorCode.SdkFieldUnknown => "模板中不存在指定的 SDK 字段名。",
                LabelCraftErrorCode.SdkFieldDuplicateCase => "传入了大小写不同但同名的重复 SDK 字段。",
                LabelCraftErrorCode.BarcodeDataInvalid => "条码数据不符合目标码制编码规范，请检查输入内容。",
                LabelCraftErrorCode.BarcodeTooSmall => "条码在当前打印分辨率下尺寸不足以清晰输出，请缩短内容或调整条码尺寸。",
                LabelCraftErrorCode.TextOverflow => "文字内容超出设定文本框区域，请缩短输入或调整模板版式。",
                LabelCraftErrorCode.SpoolerSubmitFailed => "提交打印任务到 Windows 打印队列失败，请检查打印机连接与驱动状态。",
                LabelCraftErrorCode.SerialStateWriteFailed => "无法写入模板流水号进度（文件只读、权限不足或路径不可访问），已停止发送打印队列。",
                LabelCraftErrorCode.TemplateNotFound => "找不到指定的模板文件，请确认文件存在后重试。",
                LabelCraftErrorCode.TemplateCorrupted => "模板文件损坏或格式无效，无法加载。",
                LabelCraftErrorCode.TemplateVersionUnsupported => "模板文件版本高于当前软件支持的版本，已拒绝加载。",
                LabelCraftErrorCode.QuantityInvalid => "打印数量或起始号输入无效，请输入合法整数。",
                LabelCraftErrorCode.SerialConfirmationRequired => "流水号规则已变更，请先人工核实并确认本次起始号。",
                LabelCraftErrorCode.SerialLimitExceeded => "流水号超出设定数字位数上限，已停止打印（不自动扩位或归零）。",
                LabelCraftErrorCode.ObjectReferenceInvalid => "子字符串引用的对象不存在、不支持或存在循环引用，请在设计模式检查数据源配置。",
                LabelCraftErrorCode.DataTypeMismatch => "输入内容不符合子字符串的数据类型规则（字符过滤或数值格式），请检查后重试。",
                _ => "操作未能完成，请查看本地诊断日志。"
            };

            if (string.IsNullOrWhiteSpace(rawMessage))
            {
                return fallback;
            }

            var normalized = rawMessage.Replace("\\r\\n", "\n").Replace("\\n", "\n");
            if (WindowsPathRegex.IsMatch(normalized) ||
                StackFrameRegex.IsMatch(normalized) ||
                normalized.Contains("Exception:", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("StackTrace", StringComparison.OrdinalIgnoreCase) ||
                normalized.Contains("   at ", StringComparison.Ordinal))
            {
                return fallback;
            }

            var singleLine = normalized.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault()?.Trim();
            return string.IsNullOrWhiteSpace(singleLine) ? fallback : singleLine;
        }

        private static bool TryParseStrictPositiveInt(string? raw, out int value)
        {
            value = 0;
            var trimmed = (raw ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(trimmed) || !trimmed.All(c => c >= '0' && c <= '9'))
            {
                return false;
            }

            return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value > 0;
        }
    }
}
