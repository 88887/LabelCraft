using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Batch
{
    public sealed class BatchDataExpander : IBatchDataExpander
    {
        public const string DefaultDateFormat = "yyyyMMdd";
        public const string DefaultTimeFormat = "HH:mm:ss";
        public const string Radix10Alphabet = "0123456789";
        public const string Radix36Alphabet = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        public const string Radix34Alphabet = "0123456789ABCDEFGHJKLMNPQRSTUVWXYZ";

        private sealed class SerialFieldState
        {
            public string FieldId { get; set; } = string.Empty;
            public string FieldName { get; set; } = string.Empty;
            public SerialRule Rule { get; set; } = null!;
            public long MaxVal { get; set; }
            public int EffectiveM { get; set; }
            public long CurrentNumber { get; set; }
            public int CopiesUsed { get; set; }
        }

        public static bool IsSupportedRadix(int radix) => radix == 10 || radix == 36 || radix == 34;

        public static bool ValidateSerialRule(
            SerialRule? rule,
            string fieldName,
            out LabelCraftErrorCode errorCode,
            out string? errorMessage)
        {
            errorCode = LabelCraftErrorCode.None;
            errorMessage = null;

            if (rule == null || rule.DigitLength <= 0 || rule.DigitLength > 18)
            {
                errorCode = LabelCraftErrorCode.TemplateCorrupted;
                errorMessage = $"流水号字段「{fieldName}」规则无效（数字位数须在 1 到 18 之间）。";
                return false;
            }

            if (!Enum.IsDefined(typeof(SerialDirection), rule.Direction))
            {
                errorCode = LabelCraftErrorCode.TemplateCorrupted;
                errorMessage = $"流水号字段「{fieldName}」序列化方向无效。";
                return false;
            }

            if (!IsSupportedRadix(rule.EffectiveRadix))
            {
                errorCode = LabelCraftErrorCode.TemplateCorrupted;
                errorMessage = $"流水号字段「{fieldName}」进制仅支持 10、36 或 34 进制。";
                return false;
            }

            if (rule.Step.HasValue && rule.Step.Value <= 0)
            {
                errorCode = LabelCraftErrorCode.TemplateCorrupted;
                errorMessage = $"流水号字段「{fieldName}」步长必须为大于 0 的整数。";
                return false;
            }

            if (rule.CopiesPerNumber.HasValue && rule.CopiesPerNumber.Value <= 0)
            {
                errorCode = LabelCraftErrorCode.TemplateCorrupted;
                errorMessage = $"流水号字段「{fieldName}」每序号份数必须为大于 0 的整数。";
                return false;
            }

            var maxVal = ComputeMaxSerialValue(rule.DigitLength, rule.EffectiveRadix);
            if (rule.InitialStart < 0 || rule.InitialStart > maxVal)
            {
                errorCode = LabelCraftErrorCode.SerialLimitExceeded;
                errorMessage = $"流水号字段「{fieldName}」初始起始号超出 {rule.DigitLength} 位（{rule.EffectiveRadix} 进制）范围（0 ~ {maxVal}）。";
                return false;
            }

            if (rule.ResetAt.HasValue)
            {
                var resetAt = rule.ResetAt.Value;
                if (resetAt < 0 || resetAt > maxVal)
                {
                    errorCode = LabelCraftErrorCode.SerialLimitExceeded;
                    errorMessage = $"流水号字段「{fieldName}」到达重置值超出 {rule.DigitLength} 位（{rule.EffectiveRadix} 进制）范围（0 ~ {maxVal}）。";
                    return false;
                }

                var step = (ulong)rule.EffectiveStep;
                if (rule.Direction == SerialDirection.Ascending)
                {
                    if (resetAt < rule.InitialStart)
                    {
                        errorCode = LabelCraftErrorCode.TemplateCorrupted;
                        errorMessage = $"流水号字段「{fieldName}」递增模式下到达重置值（{resetAt}）不能小于初始起始号（{rule.InitialStart}）。";
                        return false;
                    }

                    if (((ulong)resetAt - (ulong)rule.InitialStart) % step != 0)
                    {
                        errorCode = LabelCraftErrorCode.TemplateCorrupted;
                        errorMessage = $"流水号字段「{fieldName}」步长（{rule.EffectiveStep}）将跨过到达重置值（{resetAt}），配置不可达。";
                        return false;
                    }
                }
                else
                {
                    if (resetAt > rule.InitialStart)
                    {
                        errorCode = LabelCraftErrorCode.TemplateCorrupted;
                        errorMessage = $"流水号字段「{fieldName}」递减模式下到达重置值（{resetAt}）不能大于初始起始号（{rule.InitialStart}）。";
                        return false;
                    }

                    if (((ulong)rule.InitialStart - (ulong)resetAt) % step != 0)
                    {
                        errorCode = LabelCraftErrorCode.TemplateCorrupted;
                        errorMessage = $"流水号字段「{fieldName}」步长（{rule.EffectiveStep}）将跨过到达重置值（{resetAt}），配置不可达。";
                        return false;
                    }
                }
            }

            return true;
        }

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
                    if (!ValidateSerialRule(field.SerialRule, field.DisplayName, out var errCode, out var errMsg))
                    {
                        throw new LabelCraftException(errCode, errMsg!, fieldName: field.DisplayName);
                    }
                    serialFields.Add(field);
                }
            }

            var fieldStates = new Dictionary<string, SerialFieldState>(StringComparer.Ordinal);
            long totalLabels;

            if (plan.Mode == PrintMode.SerialIncrement)
            {
                try
                {
                    totalLabels = checked((long)plan.SerialCount * plan.CopiesPerSerial);
                }
                catch (OverflowException)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.QuantityInvalid,
                        "流水号个数与每号份数乘积超出有效整数范围。");
                }

                var now = clock.Now;
                foreach (var sf in serialFields)
                {
                    var rule = sf.SerialRule!;
                    var maxVal = ComputeMaxSerialValue(rule.DigitLength, rule.EffectiveRadix);
                    var hasProgress = state.SerialProgressMap.TryGetValue(sf.Id, out var progress);

                    // Always detect rule changes against saved progress snapshot even if caller did not pre-run evaluator
                    var requiresConfirmation = SerialRuleChangeEvaluator.RequiresManualConfirmation(sf, state);

                    SerialRuleConfirmation? confirmation = null;
                    var hasConfirmation = plan.SerialRuleConfirmations != null &&
                                          plan.SerialRuleConfirmations.TryGetValue(sf.Id, out confirmation);

                    if (requiresConfirmation)
                    {
                        if (!plan.ManualSerialStarts.ContainsKey(sf.Id) ||
                            !hasConfirmation ||
                            !SerialRuleChangeEvaluator.MatchesConfirmation(sf, state, confirmation))
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.SerialConfirmationRequired,
                                $"流水号字段「{sf.DisplayName}」规则或进度已变更，请先人工核实当前规则并确认新起始号。",
                                fieldName: sf.DisplayName);
                        }
                    }
                    else if (hasConfirmation && !SerialRuleChangeEvaluator.MatchesConfirmation(sf, state, confirmation))
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialConfirmationRequired,
                            $"流水号字段「{sf.DisplayName}」在途进度或规则已变更，旧确认已失效，请重新核实当前规则与起始号。",
                            fieldName: sf.DisplayName);
                    }

                    var effectiveM = GetEffectiveCopiesPerNumber(rule, plan.CopiesPerSerial);
                    var stepSize = rule.EffectiveStep;
                    long startNumber;
                    int initialCopiesUsed;

                    if (plan.ManualSerialStarts.TryGetValue(sf.Id, out var manualStart))
                    {
                        startNumber = manualStart;
                        initialCopiesUsed = 0;
                    }
                    else if (hasProgress && !ShouldResetSerial(rule, progress!, now))
                    {
                        if (progress!.CopiesUsed.HasValue && progress.CopiesUsed.Value > 0 && progress.CopiesUsed.Value < effectiveM)
                        {
                            startNumber = progress.LastUsedNumber;
                            initialCopiesUsed = progress.CopiesUsed.Value;
                        }
                        else
                        {
                            startNumber = AdvanceOneStep(rule, progress.LastUsedNumber, maxVal, sf.DisplayName);
                            initialCopiesUsed = 0;
                        }
                    }
                    else
                    {
                        startNumber = rule.InitialStart;
                        initialCopiesUsed = 0;
                    }

                    if (startNumber < 0)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialLimitExceeded,
                            $"流水号字段「{sf.DisplayName}」起始号不能为负数。",
                            fieldName: sf.DisplayName);
                    }

                    if (startNumber > maxVal)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialLimitExceeded,
                            $"流水号字段「{sf.DisplayName}」超出 {rule.DigitLength} 位上限（最大 {maxVal}），已停止打印。",
                            fieldName: sf.DisplayName);
                    }

                    if (rule.ResetAt.HasValue)
                    {
                        var resetAt = rule.ResetAt.Value;
                        if (rule.Direction == SerialDirection.Ascending)
                        {
                            if (startNumber > resetAt)
                            {
                                throw new LabelCraftException(
                                    LabelCraftErrorCode.SerialLimitExceeded,
                                    $"流水号字段「{sf.DisplayName}」起始号（{startNumber}）已超过到达重置值（{resetAt}），不可达。",
                                    fieldName: sf.DisplayName);
                            }

                            if (((ulong)resetAt - (ulong)startNumber) % (ulong)stepSize != 0)
                            {
                                throw new LabelCraftException(
                                    LabelCraftErrorCode.TemplateCorrupted,
                                    $"流水号字段「{sf.DisplayName}」步长（{stepSize}）从起始号（{startNumber}）出发将跨过到达重置值（{resetAt}）。",
                                    fieldName: sf.DisplayName);
                            }
                        }
                        else
                        {
                            if (startNumber < resetAt)
                            {
                                throw new LabelCraftException(
                                    LabelCraftErrorCode.SerialLimitExceeded,
                                    $"流水号字段「{sf.DisplayName}」递减起始号（{startNumber}）低于到达重置值（{resetAt}），不可达。",
                                    fieldName: sf.DisplayName);
                            }

                            if (((ulong)startNumber - (ulong)resetAt) % (ulong)stepSize != 0)
                            {
                                throw new LabelCraftException(
                                    LabelCraftErrorCode.TemplateCorrupted,
                                    $"流水号字段「{sf.DisplayName}」步长（{stepSize}）从递减起始号（{startNumber}）出发将跨过到达重置值（{resetAt}）。",
                                    fieldName: sf.DisplayName);
                            }
                        }
                    }
                    else
                    {
                        var remainingOnFirst = effectiveM - initialCopiesUsed;
                        long advances = totalLabels <= remainingOnFirst
                            ? 0
                            : 1 + ((totalLabels - remainingOnFirst - 1) / effectiveM);

                        try
                        {
                            var totalDelta = checked(advances * stepSize);
                            if (rule.Direction == SerialDirection.Ascending)
                            {
                                var lastNumber = checked(startNumber + totalDelta);
                                if (lastNumber > maxVal)
                                {
                                    throw new LabelCraftException(
                                        LabelCraftErrorCode.SerialLimitExceeded,
                                        $"流水号字段「{sf.DisplayName}」超出 {rule.DigitLength} 位数字上限（最大 {maxVal}），已停止打印。",
                                        fieldName: sf.DisplayName);
                                }
                            }
                            else
                            {
                                var lastNumber = checked(startNumber - totalDelta);
                                if (lastNumber < 0)
                                {
                                    throw new LabelCraftException(
                                        LabelCraftErrorCode.SerialLimitExceeded,
                                        $"流水号字段「{sf.DisplayName}」递减低于 0，已停止打印。",
                                        fieldName: sf.DisplayName);
                                }
                            }
                        }
                        catch (OverflowException)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.SerialLimitExceeded,
                                $"流水号字段「{sf.DisplayName}」超出 {rule.DigitLength} 位数字上限，已停止打印。",
                                fieldName: sf.DisplayName);
                        }
                    }

                    fieldStates[sf.Id] = new SerialFieldState
                    {
                        FieldId = sf.Id,
                        FieldName = sf.DisplayName,
                        Rule = rule,
                        MaxVal = maxVal,
                        EffectiveM = effectiveM,
                        CurrentNumber = startNumber,
                        CopiesUsed = initialCopiesUsed
                    };
                }
            }
            else
            {
                totalLabels = plan.FixedQuantity;
                // FixedContent or SdkFixedSerial: use saved LastUsedNumber (or InitialStart if none), no increment, still validate bounds
                foreach (var sf in serialFields)
                {
                    var rule = sf.SerialRule!;
                    var maxVal = ComputeMaxSerialValue(rule.DigitLength, rule.EffectiveRadix);
                    var hasProgress = state.SerialProgressMap.TryGetValue(sf.Id, out var progress);

                    if (plan.Mode == PrintMode.FixedContent && hasProgress &&
                        SerialRuleChangeEvaluator.RequiresManualConfirmation(sf, state))
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialConfirmationRequired,
                            $"流水号字段「{sf.DisplayName}」规则已变更，请先人工核实起始号。",
                            fieldName: sf.DisplayName);
                    }

                    var current = hasProgress ? progress!.LastUsedNumber : rule.InitialStart;
                    if (current < 0 || current > maxVal)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialLimitExceeded,
                            $"流水号字段「{sf.DisplayName}」当前值超出 {rule.DigitLength} 位有效范围。",
                            fieldName: sf.DisplayName);
                    }

                    fieldStates[sf.Id] = new SerialFieldState
                    {
                        FieldId = sf.Id,
                        FieldName = sf.DisplayName,
                        Rule = rule,
                        MaxVal = maxVal,
                        EffectiveM = 1,
                        CurrentNumber = current,
                        CopiesUsed = progress?.CopiesUsed ?? 0
                    };
                }
            }

            return ExpandIterator(template, state, plan, clock, totalLabels, fieldStates);
        }

        public IEnumerable<PrintRow> PackIntoRows(IEnumerable<ExpandedLabelData> labels, int columns)
        {
            if (labels == null) throw new ArgumentNullException(nameof(labels));
            if (columns <= 0)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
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

            var segMap = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var lenient = SegmentValueResolver.ResolveElementValues(template, fieldValues, strict: false, timestampSnapshot: labelData?.TimestampSnapshot, onNonFatalLengthMismatch: null, segmentValuesOut: segMap);
            if (labelData != null)
            {
                foreach (var kv in lenient)
                {
                    labelData.ElementValues[kv.Key] = kv.Value;
                }
                foreach (var kv in segMap)
                {
                    labelData.ElementSegmentValues[kv.Key] = kv.Value;
                }
            }

            return !string.IsNullOrEmpty(element.Id) && lenient.TryGetValue(element.Id, out var v)
                ? v
                : SegmentValueResolver.ResolveSegmentsLenient(SegmentValueResolver.GetSegments(element), fieldValues);
        }

        public readonly struct DefaultSerialStartResult
        {
            public DefaultSerialStartResult(
                long startNumber,
                int initialCopiesUsed,
                bool isReset,
                bool isResumingPartial,
                bool isOutOfBounds)
            {
                StartNumber = startNumber;
                InitialCopiesUsed = initialCopiesUsed;
                IsReset = isReset;
                IsResumingPartial = isResumingPartial;
                IsOutOfBounds = isOutOfBounds;
            }

            public long StartNumber { get; }
            public int InitialCopiesUsed { get; }
            public bool IsReset { get; }
            public bool IsResumingPartial { get; }
            public bool IsOutOfBounds { get; }
        }

        public static DefaultSerialStartResult ResolveDefaultSerialStart(
            SerialRule rule,
            SerialProgress? progress,
            DateTime localNow,
            int batchCopiesPerSerial = 1)
        {
            if (rule == null) throw new ArgumentNullException(nameof(rule));

            var digits = Math.Max(1, Math.Min(18, rule.DigitLength));
            var radix = IsSupportedRadix(rule.EffectiveRadix) ? rule.EffectiveRadix : 10;
            var maxVal = ComputeMaxSerialValue(digits, radix);
            var effectiveM = GetEffectiveCopiesPerNumber(rule, batchCopiesPerSerial);

            if (progress == null)
            {
                var init = rule.InitialStart;
                return new DefaultSerialStartResult(
                    startNumber: init,
                    initialCopiesUsed: 0,
                    isReset: false,
                    isResumingPartial: false,
                    isOutOfBounds: init < 0 || init > maxVal);
            }

            if (ShouldResetSerial(rule, progress, localNow))
            {
                var resetInit = rule.InitialStart;
                return new DefaultSerialStartResult(
                    startNumber: resetInit,
                    initialCopiesUsed: 0,
                    isReset: true,
                    isResumingPartial: false,
                    isOutOfBounds: resetInit < 0 || resetInit > maxVal);
            }

            if (progress.CopiesUsed.HasValue &&
                progress.CopiesUsed.Value > 0 &&
                progress.CopiesUsed.Value < effectiveM)
            {
                var resumeNum = progress.LastUsedNumber;
                return new DefaultSerialStartResult(
                    startNumber: resumeNum,
                    initialCopiesUsed: progress.CopiesUsed.Value,
                    isReset: false,
                    isResumingPartial: true,
                    isOutOfBounds: resumeNum < 0 || resumeNum > maxVal);
            }

            if (rule.ResetAt.HasValue && progress.LastUsedNumber == rule.ResetAt.Value)
            {
                var wrappedInit = rule.InitialStart;
                return new DefaultSerialStartResult(
                    startNumber: wrappedInit,
                    initialCopiesUsed: 0,
                    isReset: false,
                    isResumingPartial: false,
                    isOutOfBounds: wrappedInit < 0 || wrappedInit > maxVal);
            }

            var step = rule.EffectiveStep;
            long nextNumber;
            bool outOfBounds;
            try
            {
                if (rule.Direction == SerialDirection.Descending)
                {
                    nextNumber = checked(progress.LastUsedNumber - step);
                    outOfBounds = nextNumber < 0 || nextNumber > maxVal ||
                                  (rule.ResetAt.HasValue && nextNumber < rule.ResetAt.Value);
                }
                else
                {
                    nextNumber = checked(progress.LastUsedNumber + step);
                    outOfBounds = nextNumber < 0 || nextNumber > maxVal ||
                                  (rule.ResetAt.HasValue && nextNumber > rule.ResetAt.Value);
                }
            }
            catch (OverflowException)
            {
                nextNumber = rule.Direction == SerialDirection.Descending ? -1 : long.MaxValue;
                outOfBounds = true;
            }

            return new DefaultSerialStartResult(
                startNumber: nextNumber,
                initialCopiesUsed: 0,
                isReset: false,
                isResumingPartial: false,
                isOutOfBounds: outOfBounds);
        }

        public static int GetEffectiveCopiesPerNumber(SerialRule rule, int batchCopiesPerSerial)
        {
            if (rule != null && rule.CopiesPerNumber.HasValue && rule.CopiesPerNumber.Value > 1)
            {
                return rule.CopiesPerNumber.Value;
            }
            return Math.Max(1, batchCopiesPerSerial);
        }

        public static long AdvanceOneStep(SerialRule rule, long current, long maxVal, string fieldName)
        {
            if (rule.ResetAt.HasValue && current == rule.ResetAt.Value)
            {
                return rule.InitialStart;
            }

            try
            {
                if (rule.Direction == SerialDirection.Ascending)
                {
                    var next = checked(current + rule.EffectiveStep);
                    if (next > maxVal)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialLimitExceeded,
                            $"流水号字段「{fieldName}」超出 {rule.DigitLength} 位上限（最大 {maxVal}），已停止打印。",
                            fieldName: fieldName);
                    }
                    if (rule.ResetAt.HasValue && next > rule.ResetAt.Value)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"流水号字段「{fieldName}」步长（{rule.EffectiveStep}）跨过到达重置值（{rule.ResetAt.Value}）。",
                            fieldName: fieldName);
                    }
                    return next;
                }
                else
                {
                    var next = checked(current - rule.EffectiveStep);
                    if (next < 0)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.SerialLimitExceeded,
                            $"流水号字段「{fieldName}」递减低于 0，已停止打印。",
                            fieldName: fieldName);
                    }
                    if (rule.ResetAt.HasValue && next < rule.ResetAt.Value)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"流水号字段「{fieldName}」步长（{rule.EffectiveStep}）跨过到达重置值（{rule.ResetAt.Value}）。",
                            fieldName: fieldName);
                    }
                    return next;
                }
            }
            catch (OverflowException)
            {
                throw new LabelCraftException(
                    LabelCraftErrorCode.SerialLimitExceeded,
                    $"流水号字段「{fieldName}」超出有效数值范围，已停止打印。",
                    fieldName: fieldName);
            }
        }

        public static string FormatSerialDigits(long number, int radix, int digitLength, bool padZeros)
        {
            if (number < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(number), "Serial number must be non-negative.");
            }

            string digits;
            if (radix == 10)
            {
                digits = number.ToString(CultureInfo.InvariantCulture);
            }
            else
            {
                var alphabet = radix == 34 ? Radix34Alphabet : (radix == 36 ? Radix36Alphabet : throw new ArgumentOutOfRangeException(nameof(radix)));
                if (number == 0)
                {
                    digits = "0";
                }
                else
                {
                    var chars = new char[24];
                    var pos = chars.Length;
                    var remaining = number;
                    while (remaining > 0)
                    {
                        var rem = (int)(remaining % radix);
                        chars[--pos] = alphabet[rem];
                        remaining /= radix;
                    }
                    digits = new string(chars, pos, chars.Length - pos);
                }
            }

            if (padZeros && digitLength > 0 && digits.Length < digitLength)
            {
                digits = digits.PadLeft(digitLength, '0');
            }

            return digits;
        }

        public static string FormatSerial(SerialRule rule, long number)
        {
            var digits = FormatSerialDigits(number, rule.EffectiveRadix, rule.DigitLength, rule.PreserveCharacterLength);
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
                throw new LabelCraftException(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"字段「{fieldName}」的日期/时间格式「{format}」无效。",
                    fieldName: fieldName);
            }
        }

        public static long ComputeMaxSerialValue(int digitLength) => ComputeMaxSerialValue(digitLength, 10);

        public static long ComputeMaxSerialValue(int digitLength, int radix)
        {
            if (digitLength <= 0 || digitLength > 18)
            {
                throw new ArgumentOutOfRangeException(nameof(digitLength), "DigitLength must be between 1 and 18.");
            }

            if (!IsSupportedRadix(radix))
            {
                throw new ArgumentOutOfRangeException(nameof(radix), "Radix must be 10, 36, or 34.");
            }

            long max = 0;
            for (var i = 0; i < digitLength; i++)
            {
                if (max > (long.MaxValue - (radix - 1)) / radix)
                {
                    return long.MaxValue;
                }
                max = (max * radix) + (radix - 1);
            }
            return max;
        }

        private static void ValidatePlanQuantities(PrintExecutionPlan plan)
        {
            if (plan.Mode == PrintMode.SerialIncrement)
            {
                if (plan.SerialCount <= 0 || plan.CopiesPerSerial <= 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.QuantityInvalid,
                        "流水号个数和每号份数均须为大于零的整数。");
                }
            }
            else
            {
                if (plan.FixedQuantity <= 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.QuantityInvalid,
                        "打印数量必须为大于零的整数。");
                }
            }
        }

        private static IEnumerable<ExpandedLabelData> ExpandIterator(
            LabelTemplate template,
            TemplateRuntimeState state,
            PrintExecutionPlan plan,
            IClock clock,
            long totalLabels,
            Dictionary<string, SerialFieldState> fieldStates)
        {
            var isSerialIncrement = plan.Mode == PrintMode.SerialIncrement;
            for (long seq = 0; seq < totalLabels; seq++)
            {
                if (isSerialIncrement)
                {
                    foreach (var fs in fieldStates.Values)
                    {
                        if (fs.CopiesUsed >= fs.EffectiveM)
                        {
                            fs.CurrentNumber = AdvanceOneStep(fs.Rule, fs.CurrentNumber, fs.MaxVal, fs.FieldName);
                            fs.CopiesUsed = 0;
                        }
                        fs.CopiesUsed++;
                    }
                }

                yield return BuildSingleLabel(template, state, plan, clock.Now, (int)seq, fieldStates, isSerialIncrement);
            }
        }

        private static ExpandedLabelData BuildSingleLabel(
            LabelTemplate template,
            TemplateRuntimeState state,
            PrintExecutionPlan plan,
            DateTime timestampSnapshot,
            int sequenceIndex,
            Dictionary<string, SerialFieldState> fieldStates,
            bool isSerialIncrement)
        {
            var values = new Dictionary<string, string>(StringComparer.Ordinal);
            var serialsUsed = new Dictionary<string, long>(StringComparer.Ordinal);
            var serialCopiesUsed = new Dictionary<string, int>(StringComparer.Ordinal);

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
                        var fs = fieldStates[field.Id];
                        values[field.Id] = FormatSerial(fs.Rule, fs.CurrentNumber);
                        serialsUsed[field.Id] = fs.CurrentNumber;
                        if (isSerialIncrement)
                        {
                            serialCopiesUsed[field.Id] = fs.CopiesUsed;
                        }
                        break;
                }
            }

            var elementSegmentValues = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var elementValues = SegmentValueResolver.ResolveElementValues(
                template,
                values,
                strict: !plan.LenientElementResolution,
                timestampSnapshot: timestampSnapshot,
                onNonFatalLengthMismatch: plan.OnNonFatalElementLengthMismatch,
                segmentValuesOut: elementSegmentValues);

            return new ExpandedLabelData
            {
                SequenceIndex = sequenceIndex,
                TimestampSnapshot = timestampSnapshot,
                FieldValues = values,
                SerialNumbersUsed = serialsUsed,
                SerialCopiesUsed = serialCopiesUsed,
                // Strict by default (print/SDK fail-closed); lenient only when explicitly requested by live preview
                ElementValues = elementValues,
                ElementSegmentValues = elementSegmentValues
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
