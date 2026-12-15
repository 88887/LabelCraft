using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Models;
using AutoLabel.Core.Validation;

namespace AutoLabel.Desktop.Services
{
    public sealed record DailyPrintPlanValidationResult(
        bool IsValid,
        PrintExecutionPlan? Plan,
        AutoLabelErrorCode ErrorCode,
        string? ErrorMessage,
        string? FieldName = null);

    public sealed record SerialDisplayState(
        string HintText,
        string DefaultStartText,
        bool RequiresManualConfirmation = false,
        string? ConfirmationWarningText = null);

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
            bool serialRuleConfirmedByOperator = false)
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
                        AutoLabelErrorCode.QuantityInvalid,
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
                    AutoLabelErrorCode.None,
                    null);
            }

            if (!TryParseStrictPositiveInt(serialCountText, out var serialCount))
            {
                return new DailyPrintPlanValidationResult(
                    false,
                    null,
                    AutoLabelErrorCode.QuantityInvalid,
                    "流水号个数必须为大于零的整数。",
                    "流水号个数");
            }

            if (!TryParseStrictPositiveInt(copiesPerSerialText, out var copiesPerSerial))
            {
                return new DailyPrintPlanValidationResult(
                    false,
                    null,
                    AutoLabelErrorCode.QuantityInvalid,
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

            var snField = template.Fields.FirstOrDefault(f => f.SourceType == FieldSourceType.SerialNumber);
            if (snField != null)
            {
                var requiresConfirm = runtimeState != null &&
                    SerialRuleChangeEvaluator.RequiresManualConfirmation(snField, runtimeState);
                var trimmedStart = (serialStartText ?? string.Empty).Trim();

                if (requiresConfirm && (string.IsNullOrEmpty(trimmedStart) || !serialRuleConfirmedByOperator))
                {
                    return new DailyPrintPlanValidationResult(
                        false,
                        null,
                        AutoLabelErrorCode.SerialConfirmationRequired,
                        $"流水号字段「{snField.DisplayName}」规则已变更，请先人工核实并确认本次起始号。",
                        snField.DisplayName);
                }

                if (string.IsNullOrEmpty(trimmedStart))
                {
                    return new DailyPrintPlanValidationResult(
                        false,
                        null,
                        AutoLabelErrorCode.QuantityInvalid,
                        "本次起始号不能为空，请输入非负整数。",
                        snField.DisplayName);
                }

                if (trimmedStart.StartsWith("-", StringComparison.Ordinal))
                {
                    // Check if it's a negative integer -> SerialLimitExceeded, otherwise invalid integer -> QuantityInvalid
                    var unsignedPart = trimmedStart.Substring(1);
                    if (unsignedPart.Length > 0 && unsignedPart.All(c => c >= '0' && c <= '9'))
                    {
                        return new DailyPrintPlanValidationResult(
                            false,
                            null,
                            AutoLabelErrorCode.SerialLimitExceeded,
                            $"流水号字段「{snField.DisplayName}」起始号不能为负数。",
                            snField.DisplayName);
                    }

                    return new DailyPrintPlanValidationResult(
                        false,
                        null,
                        AutoLabelErrorCode.QuantityInvalid,
                        $"流水号字段「{snField.DisplayName}」起始号必须为整数。",
                        snField.DisplayName);
                }

                if (!trimmedStart.All(c => c >= '0' && c <= '9') ||
                    !long.TryParse(trimmedStart, NumberStyles.None, CultureInfo.InvariantCulture, out var startNumber))
                {
                    return new DailyPrintPlanValidationResult(
                        false,
                        null,
                        AutoLabelErrorCode.QuantityInvalid,
                        $"流水号字段「{snField.DisplayName}」起始号必须为非负整数。",
                        snField.DisplayName);
                }

                plan.ManualSerialStarts[snField.Id] = startNumber;
                if (requiresConfirm && serialRuleConfirmedByOperator && runtimeState != null)
                {
                    var confirmation = SerialRuleChangeEvaluator.CreateConfirmation(snField, runtimeState);
                    if (confirmation != null)
                    {
                        plan.SerialRuleConfirmations[snField.Id] = confirmation;
                    }
                }
            }

            return new DailyPrintPlanValidationResult(true, plan, AutoLabelErrorCode.None, null);
        }

        public static SerialDisplayState BuildSerialDisplayState(LabelTemplate template, TemplateRuntimeState runtimeState, DateTime? localNow = null)
        {
            var snField = template.Fields.FirstOrDefault(f => f.SourceType == FieldSourceType.SerialNumber);
            if (snField?.SerialRule == null)
            {
                return new SerialDisplayState("当前模板未配置流水号字段", "1");
            }

            var rule = snField.SerialRule;
            var digits = Math.Max(1, Math.Min(18, rule.DigitLength));

            if (runtimeState.SerialProgressMap.TryGetValue(snField.Id, out var progress))
            {
                if (SerialRuleChangeEvaluator.RequiresManualConfirmation(snField, runtimeState))
                {
                    var oldRule = new SerialRule
                    {
                        Prefix = progress.RulePrefixSnapshot ?? string.Empty,
                        Suffix = progress.RuleSuffixSnapshot ?? string.Empty,
                        DigitLength = Math.Max(1, Math.Min(18, progress.RuleDigitLengthSnapshot))
                    };
                    var oldFormatted = BatchDataExpander.FormatSerial(oldRule, progress.LastUsedNumber);
                    return new SerialDisplayState(
                        $"⚠ 规则已变更（上次占用：{oldFormatted}），请核实并填写新起始号",
                        string.Empty,
                        RequiresManualConfirmation: true,
                        ConfirmationWarningText: $"流水号字段「{snField.DisplayName}」规则已变更（前缀/后缀修改或位数缩短），打印前须人工核实起始号。");
                }

                var lastFormatted = BatchDataExpander.FormatSerial(rule, progress.LastUsedNumber);
                var maxVal = BatchDataExpander.ComputeMaxSerialValue(digits);
                var now = localNow ?? DateTime.Now;
                var shouldReset = BatchDataExpander.ShouldResetSerial(rule, progress, now);
                var nextNumber = shouldReset ? rule.InitialStart : progress.LastUsedNumber + rule.EffectiveStep;
                var nextStartText = rule.PreserveCharacterLength
                    ? nextNumber.ToString("D" + digits, CultureInfo.InvariantCulture)
                    : nextNumber.ToString(CultureInfo.InvariantCulture);

                if (nextNumber > maxVal)
                {
                    return new SerialDisplayState(
                        $"上次占用：{lastFormatted} · ⚠ 已达 {digits} 位上限（最大 {maxVal}）",
                        nextStartText);
                }

                var nextFormatted = BatchDataExpander.FormatSerial(rule, nextNumber);
                var resetTag = shouldReset ? "（已触发自动重置）" : string.Empty;
                return new SerialDisplayState(
                    $"上次占用：{lastFormatted} → 默认接续：{nextFormatted}{resetTag}",
                    nextStartText);
            }

            var initFormatted = BatchDataExpander.FormatSerial(rule, rule.InitialStart);
            var initStartText = rule.PreserveCharacterLength
                ? rule.InitialStart.ToString("D" + digits, CultureInfo.InvariantCulture)
                : rule.InitialStart.ToString(CultureInfo.InvariantCulture);
            return new SerialDisplayState(
                $"上次占用：无 → 初始起始号：{initFormatted}",
                initStartText);
        }

        public static string SanitizeErrorMessage(AutoLabelErrorCode errorCode, string? rawMessage)
        {
            var fallback = errorCode switch
            {
                AutoLabelErrorCode.FontMissing => "本机缺少模板所用字体，请安装缺失字体后重试。",
                AutoLabelErrorCode.PrinterInvalid => "指定的打印机不存在或当前不可用，请重新选择本机打印机。",
                AutoLabelErrorCode.PaperSizeUnavailable => "无法获取所选打印机驱动的纸张尺寸，已停止打印。",
                AutoLabelErrorCode.PaperSizeMismatch => "驱动纸张尺寸与模板设置不一致，已停止打印。",
                AutoLabelErrorCode.FieldRequiredEmpty => "必填字段不能为空，请补充后重试。",
                AutoLabelErrorCode.FieldLengthMismatch => "字段输入长度不符合固定长度规则，请检查后重试。",
                AutoLabelErrorCode.SdkFieldUnknown => "模板中不存在指定的 SDK 字段名。",
                AutoLabelErrorCode.SdkFieldDuplicateCase => "传入了大小写不同但同名的重复 SDK 字段。",
                AutoLabelErrorCode.BarcodeDataInvalid => "条码数据不符合目标码制编码规范，请检查输入内容。",
                AutoLabelErrorCode.BarcodeTooSmall => "条码在当前打印分辨率下尺寸不足以清晰输出，请缩短内容或调整条码尺寸。",
                AutoLabelErrorCode.TextOverflow => "文字内容超出设定文本框区域，请缩短输入或调整模板版式。",
                AutoLabelErrorCode.SpoolerSubmitFailed => "提交打印任务到 Windows 打印队列失败，请检查打印机连接与驱动状态。",
                AutoLabelErrorCode.SerialStateWriteFailed => "无法写入模板流水号进度（文件只读、权限不足或路径不可访问），已停止发送打印队列。",
                AutoLabelErrorCode.TemplateNotFound => "找不到指定的模板文件，请确认文件存在后重试。",
                AutoLabelErrorCode.TemplateCorrupted => "模板文件损坏或格式无效，无法加载。",
                AutoLabelErrorCode.TemplateVersionUnsupported => "模板文件版本高于当前软件支持的版本，已拒绝加载。",
                AutoLabelErrorCode.QuantityInvalid => "打印数量或起始号输入无效，请输入合法整数。",
                AutoLabelErrorCode.SerialConfirmationRequired => "流水号规则已变更，请先人工核实并确认本次起始号。",
                AutoLabelErrorCode.SerialLimitExceeded => "流水号超出设定数字位数上限，已停止打印（不自动扩位或归零）。",
                AutoLabelErrorCode.ObjectReferenceInvalid => "子字符串引用的对象不存在、不支持或存在循环引用，请在设计模式检查数据源配置。",
                AutoLabelErrorCode.DataTypeMismatch => "输入内容不符合子字符串的数据类型规则（字符过滤或数值格式），请检查后重试。",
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
