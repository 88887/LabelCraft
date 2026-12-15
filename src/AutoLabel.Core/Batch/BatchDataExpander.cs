using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Models;

namespace AutoLabel.Core.Batch
{
    public sealed class BatchDataExpander : IBatchDataExpander
    {
        public const string DefaultDateFormat = "yyyyMMdd";
        public const string DefaultTimeFormat = "HH:mm:ss";

        public IEnumerable<ExpandedLabelData> Expand(
            LabelTemplate template,
            TemplateRuntimeState state,
            PrintExecutionPlan plan,
            IClock clock)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (plan == null) throw new ArgumentNullException(nameof(plan));
            if (clock == null) throw new ArgumentNullException(nameof(clock));

            ValidatePlanQuantities(plan);

            var serialFields = new List<TemplateField>();
            foreach (var field in template.Fields)
            {
                if (field.SourceType == FieldSourceType.SerialNumber)
                {
                    if (field.SerialRule == null || field.SerialRule.DigitLength <= 0 || field.SerialRule.DigitLength > 18)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.TemplateCorrupted,
                            "流水号字段规则无效（数字位数须在 1 到 18 之间）。",
                            fieldName: field.DisplayName);
                    }
                    if (field.SerialRule.Step.HasValue && field.SerialRule.Step.Value <= 0)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.TemplateCorrupted,
                            "流水号字段步长必须为大于 0 的整数。",
                            fieldName: field.DisplayName);
                    }
                    serialFields.Add(field);
                }
            }

            // Pre-validate serial starts, confirmation flags, and digit-length upper bounds BEFORE emitting any label
            var serialStartByFieldId = new Dictionary<string, long>(StringComparer.Ordinal);
            if (plan.Mode == PrintMode.SerialIncrement)
            {
                foreach (var sf in serialFields)
                {
                    var rule = sf.SerialRule!;
                    var maxVal = ComputeMaxSerialValue(rule.DigitLength);
                    var hasProgress = state.SerialProgressMap.TryGetValue(sf.Id, out var progress);

                    // Always detect rule changes against saved progress snapshot even if caller did not pre-run evaluator
                    var requiresConfirmation = hasProgress && (
                        progress!.RequiresManualConfirmation ||
                        !string.Equals(progress.RulePrefixSnapshot ?? string.Empty, rule.Prefix ?? string.Empty, StringComparison.Ordinal) ||
                        !string.Equals(progress.RuleSuffixSnapshot ?? string.Empty, rule.Suffix ?? string.Empty, StringComparison.Ordinal) ||
                        rule.DigitLength < progress.RuleDigitLengthSnapshot);

                    SerialRuleConfirmation? confirmation = null;
                    var hasConfirmation = plan.SerialRuleConfirmations != null &&
                                          plan.SerialRuleConfirmations.TryGetValue(sf.Id, out confirmation);

                    if (requiresConfirmation)
                    {
                        if (!plan.ManualSerialStarts.ContainsKey(sf.Id) ||
                            !hasConfirmation ||
                            !SerialRuleChangeEvaluator.MatchesConfirmation(sf, state, confirmation))
                        {
                            throw new AutoLabelException(
                                AutoLabelErrorCode.SerialConfirmationRequired,
                                $"流水号字段「{sf.DisplayName}」规则或进度已变更，请先人工核实当前规则并确认新起始号。",
                                fieldName: sf.DisplayName);
                        }
                    }
                    else if (hasConfirmation && !SerialRuleChangeEvaluator.MatchesConfirmation(sf, state, confirmation))
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.SerialConfirmationRequired,
                            $"流水号字段「{sf.DisplayName}」在途进度或规则已变更，旧确认已失效，请重新核实当前规则与起始号。",
                            fieldName: sf.DisplayName);
                    }

                    var stepSize = rule.EffectiveStep;
                    long startNumber;
                    long lastNumber;
                    try
                    {
                        if (plan.ManualSerialStarts.TryGetValue(sf.Id, out var manualStart))
                        {
                            startNumber = manualStart;
                        }
                        else if (hasProgress && !ShouldResetSerial(rule, progress!, clock.Now))
                        {
                            startNumber = checked(progress!.LastUsedNumber + stepSize);
                        }
                        else
                        {
                            startNumber = rule.InitialStart;
                        }

                        if (startNumber < 0)
                        {
                            throw new AutoLabelException(
                                AutoLabelErrorCode.SerialLimitExceeded,
                                $"流水号字段「{sf.DisplayName}」起始号不能为负数。",
                                fieldName: sf.DisplayName);
                        }

                        lastNumber = checked(startNumber + checked((long)(plan.SerialCount - 1) * stepSize));
                    }
                    catch (OverflowException)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.SerialLimitExceeded,
                            $"流水号字段「{sf.DisplayName}」超出 {rule.DigitLength} 位数字上限，已停止打印。",
                            fieldName: sf.DisplayName);
                    }

                    if (startNumber > maxVal || lastNumber > maxVal)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.SerialLimitExceeded,
                            $"流水号字段「{sf.DisplayName}」超出 {rule.DigitLength} 位数字上限（最大 {maxVal}），已停止打印。",
                            fieldName: sf.DisplayName);
                    }

                    serialStartByFieldId[sf.Id] = startNumber;
                }
            }
            else
            {
                // FixedContent or SdkFixedSerial: use saved LastUsedNumber (or InitialStart if none), no increment, still validate bounds
                foreach (var sf in serialFields)
                {
                    var rule = sf.SerialRule!;
                    var maxVal = ComputeMaxSerialValue(rule.DigitLength);
                    var hasProgress = state.SerialProgressMap.TryGetValue(sf.Id, out var progress);

                    if (plan.Mode == PrintMode.FixedContent && hasProgress)
                    {
                        var fixedNeedsConfirm =
                            progress!.RequiresManualConfirmation ||
                            !string.Equals(progress.RulePrefixSnapshot ?? string.Empty, rule.Prefix ?? string.Empty, StringComparison.Ordinal) ||
                            !string.Equals(progress.RuleSuffixSnapshot ?? string.Empty, rule.Suffix ?? string.Empty, StringComparison.Ordinal) ||
                            rule.DigitLength < progress.RuleDigitLengthSnapshot;

                        if (fixedNeedsConfirm)
                        {
                            throw new AutoLabelException(
                                AutoLabelErrorCode.SerialConfirmationRequired,
                                $"流水号字段「{sf.DisplayName}」规则已变更，请先人工核实起始号。",
                                fieldName: sf.DisplayName);
                        }
                    }

                    var current = hasProgress ? progress!.LastUsedNumber : rule.InitialStart;
                    if (current < 0 || current > maxVal)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.SerialLimitExceeded,
                            $"流水号字段「{sf.DisplayName}」当前值超出 {rule.DigitLength} 位数字有效范围。",
                            fieldName: sf.DisplayName);
                    }

                    serialStartByFieldId[sf.Id] = current;
                }
            }

            return ExpandIterator(template, state, plan, clock, serialStartByFieldId);
        }

        public IEnumerable<PrintRow> PackIntoRows(IEnumerable<ExpandedLabelData> labels, int columns)
        {
            if (labels == null) throw new ArgumentNullException(nameof(labels));
            if (columns <= 0)
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.TemplateCorrupted,
                    "模板列数必须为大于零的整数。");
            }

            return PackIntoRowsIterator(labels, columns);
        }

        public string ResolveSegments(IReadOnlyList<DataSegment> segments, IReadOnlyDictionary<string, string> fieldValues)
            => SegmentValueResolver.ResolveSegmentsLenient(segments, fieldValues);

        public string ResolveElementContent(LabelTemplate template, LabelElement element, ExpandedLabelData labelData)
        {
            if (element == null) return string.Empty;
            if (labelData?.ElementValues != null &&
                !string.IsNullOrEmpty(element.Id) &&
                labelData.ElementValues.TryGetValue(element.Id, out var precomputed))
            {
                return precomputed ?? string.Empty;
            }

            var fieldValues = labelData?.FieldValues;
            if (template == null)
            {
                return SegmentValueResolver.ResolveSegmentsLenient(SegmentValueResolver.GetSegments(element), fieldValues);
            }

            var lenient = SegmentValueResolver.ResolveElementValues(template, fieldValues, strict: false, timestampSnapshot: labelData?.TimestampSnapshot);
            if (labelData != null)
            {
                foreach (var kv in lenient)
                {
                    labelData.ElementValues[kv.Key] = kv.Value;
                }
            }

            return !string.IsNullOrEmpty(element.Id) && lenient.TryGetValue(element.Id, out var v)
                ? v
                : SegmentValueResolver.ResolveSegmentsLenient(SegmentValueResolver.GetSegments(element), fieldValues);
        }

        public static string FormatSerial(SerialRule rule, long number)
        {
            var digits = rule.PreserveCharacterLength
                ? number.ToString("D" + rule.DigitLength, CultureInfo.InvariantCulture)
                : number.ToString(CultureInfo.InvariantCulture);
            return (rule.Prefix ?? string.Empty) + digits + (rule.Suffix ?? string.Empty);
        }

        public static bool ShouldResetSerial(SerialRule rule, SerialProgress progress, DateTime localNow)
        {
            if (rule == null || progress == null || rule.ResetPolicy == SerialResetPolicy.None) return false;
            if (string.IsNullOrWhiteSpace(progress.LastUsedDateLocal)) return false;
            if (!DateTime.TryParseExact(progress.LastUsedDateLocal, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var lastDate))
            {
                return false;
            }

            return rule.ResetPolicy switch
            {
                SerialResetPolicy.Daily => lastDate.Date != localNow.Date,
                SerialResetPolicy.Monthly => lastDate.Year != localNow.Year || lastDate.Month != localNow.Month,
                _ => false
            };
        }

        private static string FormatDateTimeSafely(DateTime timestamp, string format, string fieldName)
        {
            try
            {
                return timestamp.ToString(format, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                throw new AutoLabelException(
                    AutoLabelErrorCode.TemplateCorrupted,
                    $"字段「{fieldName}」的日期/时间格式「{format}」无效。",
                    fieldName: fieldName);
            }
        }

        public static long ComputeMaxSerialValue(int digitLength)
        {
            if (digitLength <= 0 || digitLength > 18)
            {
                throw new ArgumentOutOfRangeException(nameof(digitLength), "DigitLength must be between 1 and 18.");
            }

            long max = 0;
            for (var i = 0; i < digitLength; i++)
            {
                max = (max * 10) + 9;
            }
            return max;
        }

        private static void ValidatePlanQuantities(PrintExecutionPlan plan)
        {
            if (plan.Mode == PrintMode.SerialIncrement)
            {
                if (plan.SerialCount <= 0 || plan.CopiesPerSerial <= 0)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.QuantityInvalid,
                        "流水号个数和每号份数均须为大于零的整数。");
                }
            }
            else
            {
                if (plan.FixedQuantity <= 0)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.QuantityInvalid,
                        "打印数量必须为大于零的整数。");
                }
            }
        }

        private static IEnumerable<ExpandedLabelData> ExpandIterator(
            LabelTemplate template,
            TemplateRuntimeState state,
            PrintExecutionPlan plan,
            IClock clock,
            Dictionary<string, long> serialStartByFieldId)
        {
            var seq = 0;
            if (plan.Mode == PrintMode.SerialIncrement)
            {
                for (var step = 0; step < plan.SerialCount; step++)
                {
                    for (var copy = 0; copy < plan.CopiesPerSerial; copy++)
                    {
                        yield return BuildSingleLabel(template, state, plan, clock.Now, seq++, step, serialStartByFieldId);
                    }
                }
            }
            else
            {
                for (var i = 0; i < plan.FixedQuantity; i++)
                {
                    yield return BuildSingleLabel(template, state, plan, clock.Now, seq++, 0, serialStartByFieldId);
                }
            }
        }

        private static ExpandedLabelData BuildSingleLabel(
            LabelTemplate template,
            TemplateRuntimeState state,
            PrintExecutionPlan plan,
            DateTime timestampSnapshot,
            int sequenceIndex,
            int serialStepOffset,
            Dictionary<string, long> serialStartByFieldId)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var serialsUsed = new Dictionary<string, long>(StringComparer.Ordinal);

            foreach (var field in template.Fields)
            {
                switch (field.SourceType)
                {
                    case FieldSourceType.ManualInput:
                        if (plan.ResolvedManualInputs.TryGetValue(field.Id, out var manualVal))
                        {
                            values[field.Id] = manualVal ?? string.Empty;
                        }
                        else if (plan.Mode == PrintMode.SdkFixedSerial && field.DefaultValue != null)
                        {
                            values[field.Id] = field.DefaultValue;
                        }
                        else if (state.LastManualValues.TryGetValue(field.Id, out var savedVal))
                        {
                            values[field.Id] = savedVal ?? string.Empty;
                        }
                        else if (field.DefaultValue != null)
                        {
                            values[field.Id] = field.DefaultValue;
                        }
                        else
                        {
                            values[field.Id] = string.Empty;
                        }
                        break;

                    case FieldSourceType.CurrentDate:
                        var dateFmt = string.IsNullOrWhiteSpace(field.DateTimeFormat) ? DefaultDateFormat : field.DateTimeFormat!;
                        values[field.Id] = FormatDateTimeSafely(timestampSnapshot, dateFmt, field.DisplayName);
                        break;

                    case FieldSourceType.CurrentTime:
                        var timeFmt = string.IsNullOrWhiteSpace(field.DateTimeFormat) ? DefaultTimeFormat : field.DateTimeFormat!;
                        values[field.Id] = FormatDateTimeSafely(timestampSnapshot, timeFmt, field.DisplayName);
                        break;

                    case FieldSourceType.SerialNumber:
                        var rule = field.SerialRule!;
                        var num = serialStartByFieldId[field.Id] + ((long)serialStepOffset * rule.EffectiveStep);
                        values[field.Id] = FormatSerial(rule, num);
                        serialsUsed[field.Id] = num;
                        break;
                }
            }

            return new ExpandedLabelData
            {
                SequenceIndex = sequenceIndex,
                TimestampSnapshot = timestampSnapshot,
                FieldValues = values,
                SerialNumbersUsed = serialsUsed,
                // Strict by default (print/SDK fail-closed); lenient only when explicitly requested by live preview
                ElementValues = SegmentValueResolver.ResolveElementValues(
                    template,
                    values,
                    strict: !plan.LenientElementResolution,
                    timestampSnapshot: timestampSnapshot,
                    onNonFatalLengthMismatch: plan.OnNonFatalElementLengthMismatch)
            };
        }

        private static IEnumerable<PrintRow> PackIntoRowsIterator(IEnumerable<ExpandedLabelData> labels, int columns)
        {
            var rowIndex = 0;
            var currentSlots = new ExpandedLabelData?[columns];
            var col = 0;

            foreach (var label in labels)
            {
                currentSlots[col++] = label;
                if (col == columns)
                {
                    yield return new PrintRow { RowIndex = rowIndex++, Slots = currentSlots };
                    currentSlots = new ExpandedLabelData?[columns];
                    col = 0;
                }
            }

            if (col > 0)
            {
                // Remaining slots in the last row stay null (blank)
                yield return new PrintRow { RowIndex = rowIndex, Slots = currentSlots };
            }
        }
    }
}
