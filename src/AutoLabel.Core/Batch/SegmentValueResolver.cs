using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using AutoLabel.Core.Errors;
using AutoLabel.Core.Models;

namespace AutoLabel.Core.Batch
{
    /// <summary>
    /// Shared data-source substring resolver (REQ-DES-06~09, ADR-0003, extended in T2.7-RC3).
    /// 3-stage pipeline per substring:
    ///   Stage 1 (Source): FixedText / FieldReference / ObjectValue (+ legacy Transform.DefaultValue fallback)
    ///   Stage 2 (DataType): Text / Date / Time (with SystemClock or parsed DataSourceValue, TimeZone, Offset) / Number (decimals, thousands, leading zero, negative format)
    ///   Stage 3 (Transforms): CharacterFilter -> Search/Replace (FirstOnly/All) -> Case -> Truncation (Trim/Discard/Keep) -> CharacterCount & Padding -> Prefix/Suffix (with SelfEmpty suppression)
    ///   Post-pass: Adjacent Suppression (WhenPreviousEmpty / WhenNextEmpty) -> Concatenate.
    /// Strict mode (print expansion) throws stable <see cref="AutoLabelException"/>; lenient mode (design preview) never throws.
    /// </summary>
    public static class SegmentValueResolver
    {
        public const string DefaultDateFormat = "yyyy-MM-dd";
        public const string DefaultTimeFormat = "HH:mm:ss";

        private static readonly string[] SupportedDateTimeParseFormats =
        {
            "yyyy-MM-dd",
            "yyyyMMdd",
            "yyyy/MM/dd",
            "yyyy.MM.dd",
            "yyyy-MM-dd HH:mm:ss",
            "yyyy-MM-dd HH:mm",
            "yyyy/MM/dd HH:mm:ss",
            "yyyy/MM/dd HH:mm",
            "yyyyMMddHHmmss",
            "yyyy-MM-ddTHH:mm:ss",
            "yyyy-MM-ddTHH:mm:ssZ",
            "yyyy-MM-ddTHH:mm:ss.fffZ",
            "HH:mm:ss",
            "HH:mm",
            "HHmmss",
            "HHmm"
        };

        public static List<DataSegment>? GetSegments(LabelElement? element) => element switch
        {
            TextElement t => t.Segments,
            BarcodeElement b => b.Segments,
            _ => null
        };

        public static bool IsValueElement(LabelElement? element) => element is TextElement || element is BarcodeElement;

        /// <summary>Resolves the final content of every text/barcode element (element Id -> content).</summary>
        public static Dictionary<string, string> ResolveElementValues(
            LabelTemplate template,
            IReadOnlyDictionary<string, string>? fieldValues,
            bool strict,
            DateTime? timestampSnapshot = null,
            Action<AutoLabelErrorCode, string, string?>? onNonFatalLengthMismatch = null)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            var byId = BuildElementIndex(template);
            var fieldsById = BuildFieldIndex(template);
            var snapshot = timestampSnapshot ?? DateTime.Now;
            var results = new Dictionary<string, string>(StringComparer.Ordinal);
            var visiting = new HashSet<string>(StringComparer.Ordinal);

            if (template.Elements != null)
            {
                foreach (var element in template.Elements)
                {
                    if (element == null || !IsValueElement(element) || string.IsNullOrEmpty(element.Id)) continue;
                    ResolveElement(element, byId, fieldsById, fieldValues, strict, snapshot, results, visiting, onNonFatalLengthMismatch);
                }
            }

            return results;
        }

        /// <summary>Resolves an ordered segment list without object-value context (object segments resolve to empty).</summary>
        public static string ResolveSegmentsLenient(
            IReadOnlyList<DataSegment>? segments,
            IReadOnlyDictionary<string, string>? fieldValues,
            DateTime? timestampSnapshot = null)
        {
            if (segments == null || segments.Count == 0) return string.Empty;
            var snapshot = timestampSnapshot ?? DateTime.Now;
            var pass1 = new string[segments.Count];
            for (var i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                if (seg == null)
                {
                    pass1[i] = string.Empty;
                    continue;
                }
                string raw;
                switch (seg.Kind)
                {
                    case SegmentSourceKind.FieldReference:
                        raw = fieldValues != null && fieldValues.TryGetValue(seg.Value ?? string.Empty, out var v) && v != null ? v : string.Empty;
                        break;
                    case SegmentSourceKind.ObjectValue:
                        raw = string.Empty;
                        break;
                    default:
                        raw = seg.Value ?? string.Empty;
                        break;
                }
                pass1[i] = ApplySegmentPipeline(raw, seg, strict: false, elementId: null, timestampSnapshot: snapshot, linkedField: null);
            }

            return ConcatenateWithAdjacentSuppression(segments, pass1);
        }

        /// <summary>Applies Stage 2 (DataType + Offset) and Stage 3 (Transforms) to a raw source value.</summary>
        public static string ApplySegmentPipeline(
            string? rawValue,
            DataSegment segment,
            bool strict,
            string? elementId,
            DateTime? timestampSnapshot = null,
            TemplateField? linkedField = null,
            Action<AutoLabelErrorCode, string, string?>? onNonFatalLengthMismatch = null)
        {
            var value = rawValue ?? string.Empty;
            var transform = segment?.Transform;
            var dataType = segment?.DataType;
            var snapshot = timestampSnapshot ?? DateTime.Now;

            // Legacy v2 fallback default value (read-only compat)
            if (value.Length == 0 && transform != null && !string.IsNullOrEmpty(transform.DefaultValue))
            {
                value = transform.DefaultValue!;
            }

            // Stage 2: DataType parsing, offset, and formatting
            if (dataType != null)
            {
                value = ApplyDataType(value, dataType, transform, strict, elementId, snapshot, linkedField);
            }
            else if (linkedField != null &&
                     (linkedField.SourceType == FieldSourceType.CurrentDate || linkedField.SourceType == FieldSourceType.CurrentTime) &&
                     transform != null && transform.DateTimeOffsetAmount != 0)
            {
                // Legacy CurrentDate/CurrentTime field with RC3 offset added
                var effectiveDt = new SegmentDataType
                {
                    ValueType = linkedField.SourceType == FieldSourceType.CurrentTime ? SegmentValueType.Time : SegmentValueType.Date,
                    DateTimeSource = DateTimeSourceMode.SystemClock,
                    DateTimeFormat = linkedField.DateTimeFormat
                };
                value = ApplyDateTimeType(value, effectiveDt, transform, strict, elementId, snapshot, linkedField);
            }

            // Stage 3: Transforms (deterministic order)
            // 3.1 Character Filter (Transform.CharacterFilter takes precedence; legacy DataType.CharacterFilter honored if Transform is All)
            var effectiveFilter = transform != null && transform.CharacterFilter != SegmentCharacterFilter.All
                ? transform.CharacterFilter
                : (dataType != null ? dataType.CharacterFilter : SegmentCharacterFilter.All);

            if (effectiveFilter != SegmentCharacterFilter.All && value.Length > 0 && !PassesFilter(value, effectiveFilter))
            {
                if (strict)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.DataTypeMismatch,
                        $"画布元素「{elementId}」的子字符串值「{value}」不符合字符筛选规则（{DescribeFilter(effectiveFilter)}）。",
                        elementId: elementId);
                }
            }

            if (transform != null)
            {
                // 3.1b Search & Replace (ordered; FirstOnly or All) — runs before Case & Truncate to preserve v2 TC-DS-04 compatibility
                if (transform.SearchReplace != null)
                {
                    foreach (var rule in transform.SearchReplace)
                    {
                        if (rule == null || string.IsNullOrEmpty(rule.Find)) continue;
                        var replacement = rule.Replace ?? string.Empty;
                        if (rule.FirstOnly)
                        {
                            var idx = value.IndexOf(rule.Find, StringComparison.Ordinal);
                            if (idx >= 0)
                            {
                                value = value.Substring(0, idx) + replacement + value.Substring(idx + rule.Find.Length);
                            }
                        }
                        else
                        {
                            value = value.Replace(rule.Find, replacement);
                        }
                    }
                }

                // 3.2 Case conversion
                value = transform.CaseMode switch
                {
                    TextCaseMode.Upper => value.ToUpperInvariant(),
                    TextCaseMode.Lower => value.ToLowerInvariant(),
                    _ => value
                };

                // 3.3 Truncation: Trim -> Discard -> Keep
                if (transform.TrimLeft) value = value.TrimStart();
                if (transform.TrimRight) value = value.TrimEnd();

                if (transform.DiscardLeftCount > 0)
                {
                    value = transform.DiscardLeftCount >= value.Length
                        ? string.Empty
                        : value.Substring(transform.DiscardLeftCount);
                }

                if (transform.DiscardRightCount > 0)
                {
                    value = transform.DiscardRightCount >= value.Length
                        ? string.Empty
                        : value.Substring(0, value.Length - transform.DiscardRightCount);
                }

                if (transform.TruncateMode != TruncateMode.None && transform.TruncateLength > 0 && value.Length > transform.TruncateLength)
                {
                    value = transform.TruncateMode == TruncateMode.KeepLeft
                        ? value.Substring(0, transform.TruncateLength)
                        : value.Substring(value.Length - transform.TruncateLength);
                }

                // 3.4 Character Count & Padding
                if (transform.MinLength.HasValue && transform.MinLength.Value > 0 && value.Length > 0 && value.Length < transform.MinLength.Value)
                {
                    if (transform.PaddingDirection != PaddingDirection.None)
                    {
                        var padChar = !string.IsNullOrEmpty(transform.PaddingChar) ? transform.PaddingChar![0] : '0';
                        value = transform.PaddingDirection == PaddingDirection.Left
                            ? value.PadLeft(transform.MinLength.Value, padChar)
                            : value.PadRight(transform.MinLength.Value, padChar);
                    }
                    else if (strict)
                    {
                        var msg = $"画布元素「{elementId}」的子字符串长度不足最小要求 {transform.MinLength.Value} 位（当前 {value.Length} 位）。";
                        if (onNonFatalLengthMismatch != null)
                        {
                            onNonFatalLengthMismatch(AutoLabelErrorCode.FieldLengthMismatch, msg, elementId);
                        }
                        else
                        {
                            throw new AutoLabelException(
                                AutoLabelErrorCode.FieldLengthMismatch,
                                msg,
                                elementId: elementId);
                        }
                    }
                }

                if (transform.MaxLength.HasValue && transform.MaxLength.Value > 0 && value.Length > transform.MaxLength.Value)
                {
                    if (strict)
                    {
                        var msg = $"画布元素「{elementId}」的子字符串长度超出最大限制 {transform.MaxLength.Value} 位（当前 {value.Length} 位）。";
                        if (onNonFatalLengthMismatch != null)
                        {
                            onNonFatalLengthMismatch(AutoLabelErrorCode.FieldLengthMismatch, msg, elementId);
                        }
                        else
                        {
                            throw new AutoLabelException(
                                AutoLabelErrorCode.FieldLengthMismatch,
                                msg,
                                elementId: elementId);
                        }
                    }
                }

                // 3.5 Prefix & Suffix (with WhenSelfEmptySuppressAffixes support)
                var suppressAffixes = transform.SuppressionMode == SuppressionMode.WhenSelfEmptySuppressAffixes && value.Length == 0;
                if (!suppressAffixes)
                {
                    value = (transform.Prefix ?? string.Empty) + value + (transform.Suffix ?? string.Empty);
                }
            }

            return value;
        }

        /// <summary>Static object-reference checks: missing target, non-value target, self or indirect cycles.</summary>
        public static List<(string ElementId, string Message)> FindObjectReferenceIssues(LabelTemplate template)
        {
            var issues = new List<(string, string)>();
            if (template?.Elements == null) return issues;
            var byId = BuildElementIndex(template);

            foreach (var element in template.Elements)
            {
                var segments = GetSegments(element);
                if (element == null || segments == null) continue;
                foreach (var seg in segments)
                {
                    if (seg == null || !seg.IsObjectReference) continue;
                    var targetId = seg.Value ?? string.Empty;
                    if (string.Equals(targetId, element.Id, StringComparison.Ordinal))
                    {
                        issues.Add((element.Id, $"画布元素「{element.Id}」的对象值子字符串引用了自身。"));
                    }
                    else if (!byId.TryGetValue(targetId, out var target))
                    {
                        issues.Add((element.Id, $"画布元素「{element.Id}」的对象值子字符串引用了不存在的对象「{targetId}」。"));
                    }
                    else if (!IsValueElement(target))
                    {
                        issues.Add((element.Id, $"画布元素「{element.Id}」的对象值子字符串只能引用文字或条码对象。"));
                    }
                }
            }

            var state = new Dictionary<string, int>(StringComparer.Ordinal);
            var reported = new HashSet<string>(StringComparer.Ordinal);
            foreach (var element in template.Elements)
            {
                if (element == null || !IsValueElement(element) || string.IsNullOrEmpty(element.Id)) continue;
                DetectCycle(element.Id, byId, state, new Stack<string>(), issues, reported);
            }

            return issues;
        }

        /// <summary>Returns element Ids that may be referenced by <paramref name="sourceElementId"/> without creating a cycle.</summary>
        public static List<LabelElement> GetReferenceableElements(LabelTemplate template, string sourceElementId)
        {
            var result = new List<LabelElement>();
            if (template?.Elements == null) return result;
            var byId = BuildElementIndex(template);
            foreach (var candidate in template.Elements)
            {
                if (candidate == null || !IsValueElement(candidate)) continue;
                if (string.Equals(candidate.Id, sourceElementId, StringComparison.Ordinal)) continue;
                if (DependsOn(candidate.Id, sourceElementId, byId, new HashSet<string>(StringComparer.Ordinal))) continue;
                result.Add(candidate);
            }
            return result;
        }

        /// <summary>Static parameter validity for transform / data type (TemplateCorrupted on violation).</summary>
        public static List<(string ElementId, string Message)> FindParameterIssues(LabelTemplate template)
        {
            var issues = new List<(string, string)>();
            if (template?.Elements == null) return issues;
            var fieldsById = BuildFieldIndex(template);

            foreach (var element in template.Elements)
            {
                var segments = GetSegments(element);
                if (element == null || segments == null) continue;
                foreach (var seg in segments)
                {
                    if (seg == null) continue;
                    var tr = seg.Transform;
                    if (tr != null)
                    {
                        if (tr.TruncateMode != TruncateMode.None && tr.TruncateLength <= 0)
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串截断长度必须为大于 0 的整数。"));
                        }
                        if (tr.DiscardLeftCount < 0 || tr.DiscardRightCount < 0)
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串丢弃字符数不能为负数。"));
                        }
                        if (tr.MinLength.HasValue && tr.MinLength.Value <= 0)
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串最小字符数必须为大于 0 的整数。"));
                        }
                        if (tr.MaxLength.HasValue && tr.MaxLength.Value <= 0)
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串最大字符数必须为大于 0 的整数。"));
                        }
                        if (tr.MinLength.HasValue && tr.MaxLength.HasValue && tr.MinLength.Value > tr.MaxLength.Value)
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串最小字符数（{tr.MinLength.Value}）不能大于最大字符数（{tr.MaxLength.Value}）。"));
                        }
                        if (tr.PaddingDirection != PaddingDirection.None && !string.IsNullOrEmpty(tr.PaddingChar) && tr.PaddingChar!.Length != 1)
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串填充字符必须为单个字符。"));
                        }
                    }

                    var dt = seg.DataType;
                    if (dt != null)
                    {
                        if (dt.ValueType == SegmentValueType.Number &&
                            (dt.DecimalPlaces < 0 || dt.DecimalPlaces > SegmentDataType.MaxDecimalPlaces))
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串小数位数须在 0 到 {SegmentDataType.MaxDecimalPlaces} 之间。"));
                        }

                        if (dt.ValueType == SegmentValueType.Date || dt.ValueType == SegmentValueType.Time)
                        {
                            if (!string.IsNullOrWhiteSpace(dt.DateTimeFormat))
                            {
                                try
                                {
                                    _ = DateTime.UtcNow.ToString(dt.DateTimeFormat, CultureInfo.InvariantCulture);
                                }
                                catch (FormatException)
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的日期/时间格式「{dt.DateTimeFormat}」无效。"));
                                }
                            }

                            if (dt.DateTimeSource == DateTimeSourceMode.SystemClock)
                            {
                                if (seg.IsObjectReference)
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的引用对象子字符串不可使用当前系统日期/时间，请改为解析数据源值。"));
                                }
                                else if (seg.IsFieldReference &&
                                         fieldsById.TryGetValue(seg.Value ?? string.Empty, out var f) &&
                                         (f.SourceType == FieldSourceType.ManualInput || f.SourceType == FieldSourceType.SerialNumber))
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的变量或序列化子字符串不可使用当前系统日期/时间。"));
                                }
                            }
                        }

                        // Legacy RC2 ValueType checks preserved
                        if (dt.ValueType == SegmentValueType.DateTime || dt.ValueType == SegmentValueType.SerialNumber)
                        {
                            if (seg.IsObjectReference)
                            {
                                issues.Add((element.Id, $"画布元素「{element.Id}」的引用对象子字符串不可使用日期/时间（当前时间）或流水号数据类型。"));
                            }
                            else if (seg.IsFieldReference)
                            {
                                if (!fieldsById.TryGetValue(seg.Value ?? string.Empty, out var f) || f.SourceType == FieldSourceType.ManualInput)
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的变量子字符串不可使用日期/时间（当前时间）或流水号数据类型。"));
                                }
                                else if (dt.ValueType == SegmentValueType.DateTime &&
                                         f.SourceType != FieldSourceType.CurrentDate &&
                                         f.SourceType != FieldSourceType.CurrentTime)
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串数据类型与关联字段类型不匹配。"));
                                }
                                else if (dt.ValueType == SegmentValueType.SerialNumber &&
                                         f.SourceType != FieldSourceType.SerialNumber)
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串数据类型与关联字段类型不匹配。"));
                                }
                            }
                            else
                            {
                                issues.Add((element.Id, $"画布元素「{element.Id}」的当前时间或流水号数据类型必须关联有效的日期/时间或流水号规则。"));
                            }
                        }
                    }
                }
            }
            return issues;
        }

        private static string ApplyDataType(
            string value,
            SegmentDataType dataType,
            SegmentTransform? transform,
            bool strict,
            string? elementId,
            DateTime timestampSnapshot,
            TemplateField? linkedField)
        {
            if (dataType.ValueType == SegmentValueType.Date ||
                dataType.ValueType == SegmentValueType.Time ||
                dataType.ValueType == SegmentValueType.DateTime)
            {
                return ApplyDateTimeType(value, dataType, transform, strict, elementId, timestampSnapshot, linkedField);
            }

            if (dataType.ValueType == SegmentValueType.Number)
            {
                if (value.Length == 0) return value;
                if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                {
                    if (strict)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.DataTypeMismatch,
                            $"画布元素「{elementId}」的子字符串值「{value}」不是有效数值。",
                            elementId: elementId);
                    }
                    return value;
                }

                var places = Math.Max(0, Math.Min(SegmentDataType.MaxDecimalPlaces, dataType.DecimalPlaces));
                var rounded = Math.Round(number, places, MidpointRounding.AwayFromZero);
                var isNegative = rounded < 0;
                var absVal = Math.Abs(rounded);

                string intPartFormat;
                if (dataType.SuppressLeadingZero && absVal < 1m && places > 0)
                {
                    intPartFormat = string.Empty;
                }
                else
                {
                    intPartFormat = dataType.UseThousandsSeparator ? "#,0" : "0";
                }

                var fracPartFormat = places > 0 ? "." + new string('0', places) : string.Empty;
                var formattedAbs = absVal.ToString(intPartFormat + fracPartFormat, CultureInfo.InvariantCulture);

                if (isNegative)
                {
                    return dataType.NegativeFormat == NegativeNumberFormat.Parentheses
                        ? $"({formattedAbs})"
                        : $"-{formattedAbs}";
                }
                return formattedAbs;
            }

            return value;
        }

        private static string ApplyDateTimeType(
            string value,
            SegmentDataType dataType,
            SegmentTransform? transform,
            bool strict,
            string? elementId,
            DateTime timestampSnapshot,
            TemplateField? linkedField)
        {
            var isLegacyClockField = linkedField != null &&
                (linkedField.SourceType == FieldSourceType.CurrentDate || linkedField.SourceType == FieldSourceType.CurrentTime);

            DateTime dt;
            if (dataType.DateTimeSource == DateTimeSourceMode.SystemClock || dataType.ValueType == SegmentValueType.DateTime)
            {
                // If legacy CurrentDate/CurrentTime with no RC3 format/timezone/offset, keep field-formatted value directly
                if (isLegacyClockField &&
                    string.IsNullOrEmpty(dataType.DateTimeFormat) &&
                    dataType.TimeZone == DateTimeTimeZoneMode.Local &&
                    (transform == null || transform.DateTimeOffsetAmount == 0))
                {
                    return value;
                }

                dt = dataType.TimeZone == DateTimeTimeZoneMode.Utc
                    ? timestampSnapshot.ToUniversalTime()
                    : (timestampSnapshot.Kind == DateTimeKind.Utc ? timestampSnapshot.ToLocalTime() : timestampSnapshot);
            }
            else
            {
                if (value.Length == 0) return string.Empty;
                if (!TryParseDateTimeValue(value, out dt))
                {
                    if (strict)
                    {
                        throw new AutoLabelException(
                            AutoLabelErrorCode.DataTypeMismatch,
                            $"画布元素「{elementId}」的子字符串值「{value}」不是有效的日期/时间格式。",
                            elementId: elementId);
                    }
                    return value;
                }

                if (dataType.TimeZone == DateTimeTimeZoneMode.Utc && dt.Kind != DateTimeKind.Utc)
                {
                    dt = dt.Kind == DateTimeKind.Local ? dt.ToUniversalTime() : DateTime.SpecifyKind(dt, DateTimeKind.Local).ToUniversalTime();
                }
            }

            if (transform != null && transform.DateTimeOffsetAmount != 0)
            {
                dt = ApplyDateTimeOffset(dt, transform.DateTimeOffsetAmount, transform.DateTimeOffsetUnit);
            }

            var fmt = !string.IsNullOrWhiteSpace(dataType.DateTimeFormat)
                ? dataType.DateTimeFormat!
                : (!string.IsNullOrWhiteSpace(linkedField?.DateTimeFormat)
                    ? linkedField!.DateTimeFormat!
                    : (dataType.ValueType == SegmentValueType.Time ? DefaultTimeFormat : DefaultDateFormat));

            try
            {
                return dt.ToString(fmt, CultureInfo.InvariantCulture);
            }
            catch (FormatException)
            {
                if (strict)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.TemplateCorrupted,
                        $"画布元素「{elementId}」的日期/时间格式「{fmt}」无效。",
                        elementId: elementId);
                }
                return value;
            }
        }

        public static bool TryParseDateTimeValue(string input, out DateTime result)
        {
            if (DateTime.TryParseExact(
                input.Trim(),
                SupportedDateTimeParseFormats,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal,
                out result))
            {
                return true;
            }

            return DateTime.TryParse(input.Trim(), CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeLocal, out result);
        }

        public static DateTime ApplyDateTimeOffset(DateTime dt, int amount, DateTimeOffsetUnit unit) => unit switch
        {
            DateTimeOffsetUnit.Years => dt.AddYears(amount),
            DateTimeOffsetUnit.Months => dt.AddMonths(amount),
            DateTimeOffsetUnit.Days => dt.AddDays(amount),
            DateTimeOffsetUnit.Hours => dt.AddHours(amount),
            DateTimeOffsetUnit.Minutes => dt.AddMinutes(amount),
            DateTimeOffsetUnit.Seconds => dt.AddSeconds(amount),
            _ => dt
        };

        public static string DescribeFilter(SegmentCharacterFilter filter) => filter switch
        {
            SegmentCharacterFilter.Digits => "仅数字",
            SegmentCharacterFilter.Letters => "仅字母",
            SegmentCharacterFilter.Alphanumeric => "仅字母与数字",
            _ => "不限"
        };

        private static bool PassesFilter(string value, SegmentCharacterFilter filter)
        {
            foreach (var ch in value)
            {
                var isDigit = ch >= '0' && ch <= '9';
                var isLetter = (ch >= 'A' && ch <= 'Z') || (ch >= 'a' && ch <= 'z');
                var ok = filter switch
                {
                    SegmentCharacterFilter.Digits => isDigit,
                    SegmentCharacterFilter.Letters => isLetter,
                    SegmentCharacterFilter.Alphanumeric => isDigit || isLetter,
                    _ => true
                };
                if (!ok) return false;
            }
            return true;
        }

        private static string ConcatenateWithAdjacentSuppression(IReadOnlyList<DataSegment> segments, string[] pass1Values)
        {
            var sb = new StringBuilder();
            for (var i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                var val = pass1Values[i];
                if (seg?.Transform != null)
                {
                    if (seg.Transform.SuppressionMode == SuppressionMode.WhenPreviousEmpty && i > 0 && string.IsNullOrEmpty(pass1Values[i - 1]))
                    {
                        continue;
                    }
                    if (seg.Transform.SuppressionMode == SuppressionMode.WhenNextEmpty && i < segments.Count - 1 && string.IsNullOrEmpty(pass1Values[i + 1]))
                    {
                        continue;
                    }
                }
                sb.Append(val);
            }
            return sb.ToString();
        }

        private static Dictionary<string, LabelElement> BuildElementIndex(LabelTemplate template)
        {
            var byId = new Dictionary<string, LabelElement>(StringComparer.Ordinal);
            if (template.Elements == null) return byId;
            foreach (var el in template.Elements)
            {
                if (el != null && !string.IsNullOrEmpty(el.Id) && !byId.ContainsKey(el.Id))
                {
                    byId[el.Id] = el;
                }
            }
            return byId;
        }

        private static Dictionary<string, TemplateField> BuildFieldIndex(LabelTemplate template)
        {
            var byId = new Dictionary<string, TemplateField>(StringComparer.Ordinal);
            if (template.Fields == null) return byId;
            foreach (var f in template.Fields)
            {
                if (f != null && !string.IsNullOrEmpty(f.Id) && !byId.ContainsKey(f.Id))
                {
                    byId[f.Id] = f;
                }
            }
            return byId;
        }

        private static string ResolveElement(
            LabelElement element,
            Dictionary<string, LabelElement> byId,
            Dictionary<string, TemplateField> fieldsById,
            IReadOnlyDictionary<string, string>? fieldValues,
            bool strict,
            DateTime timestampSnapshot,
            Dictionary<string, string> results,
            HashSet<string> visiting,
            Action<AutoLabelErrorCode, string, string?>? onNonFatalLengthMismatch = null)
        {
            if (results.TryGetValue(element.Id, out var cached)) return cached;

            if (!visiting.Add(element.Id))
            {
                if (strict)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.ObjectReferenceInvalid,
                        $"画布元素「{element.Id}」存在对象值循环引用。",
                        elementId: element.Id);
                }
                return string.Empty;
            }

            var resolved = string.Empty;
            var segments = GetSegments(element);
            if (segments != null && segments.Count > 0)
            {
                var pass1 = new string[segments.Count];
                for (var i = 0; i < segments.Count; i++)
                {
                    var seg = segments[i];
                    if (seg == null)
                    {
                        pass1[i] = string.Empty;
                        continue;
                    }
                    string raw;
                    TemplateField? linkedField = null;
                    switch (seg.Kind)
                    {
                        case SegmentSourceKind.FieldReference:
                            fieldsById.TryGetValue(seg.Value ?? string.Empty, out linkedField);
                            raw = fieldValues != null && fieldValues.TryGetValue(seg.Value ?? string.Empty, out var fv) && fv != null ? fv : string.Empty;
                            break;
                        case SegmentSourceKind.ObjectValue:
                            raw = ResolveObjectReference(element, seg, byId, fieldsById, fieldValues, strict, timestampSnapshot, results, visiting, onNonFatalLengthMismatch);
                            break;
                        default:
                            raw = seg.Value ?? string.Empty;
                            break;
                    }
                    pass1[i] = ApplySegmentPipeline(raw, seg, strict, element.Id, timestampSnapshot, linkedField, onNonFatalLengthMismatch);
                }

                resolved = ConcatenateWithAdjacentSuppression(segments, pass1);
            }

            visiting.Remove(element.Id);
            results[element.Id] = resolved;
            return resolved;
        }

        private static string ResolveObjectReference(
            LabelElement owner,
            DataSegment seg,
            Dictionary<string, LabelElement> byId,
            Dictionary<string, TemplateField> fieldsById,
            IReadOnlyDictionary<string, string>? fieldValues,
            bool strict,
            DateTime timestampSnapshot,
            Dictionary<string, string> results,
            HashSet<string> visiting,
            Action<AutoLabelErrorCode, string, string?>? onNonFatalLengthMismatch = null)
        {
            var targetId = seg.Value ?? string.Empty;
            if (!byId.TryGetValue(targetId, out var target) || !IsValueElement(target))
            {
                if (strict)
                {
                    throw new AutoLabelException(
                        AutoLabelErrorCode.ObjectReferenceInvalid,
                        $"画布元素「{owner.Id}」的对象值子字符串引用了不存在或不支持的对象「{targetId}」。",
                        elementId: owner.Id);
                }
                return string.Empty;
            }

            return ResolveElement(target, byId, fieldsById, fieldValues, strict, timestampSnapshot, results, visiting, onNonFatalLengthMismatch);
        }

        private static void DetectCycle(
            string elementId,
            Dictionary<string, LabelElement> byId,
            Dictionary<string, int> state,
            Stack<string> path,
            List<(string, string)> issues,
            HashSet<string> reported)
        {
            if (state.TryGetValue(elementId, out var s))
            {
                if (s == 1)
                {
                    var cycle = path.Reverse().SkipWhile(id => !string.Equals(id, elementId, StringComparison.Ordinal)).ToList();
                    cycle.Add(elementId);
                    if (reported.Add(elementId))
                    {
                        issues.Add((elementId, $"画布元素存在对象值循环引用：{string.Join(" → ", cycle)}。"));
                    }
                }
                return;
            }

            if (!byId.TryGetValue(elementId, out var element)) return;
            state[elementId] = 1;
            path.Push(elementId);
            var segments = GetSegments(element);
            if (segments != null)
            {
                foreach (var seg in segments)
                {
                    if (seg == null || !seg.IsObjectReference) continue;
                    var target = seg.Value ?? string.Empty;
                    if (string.Equals(target, elementId, StringComparison.Ordinal)) continue;
                    if (byId.TryGetValue(target, out var t) && IsValueElement(t))
                    {
                        DetectCycle(target, byId, state, path, issues, reported);
                    }
                }
            }
            path.Pop();
            state[elementId] = 2;
        }

        private static bool DependsOn(string fromId, string targetId, Dictionary<string, LabelElement> byId, HashSet<string> seen)
        {
            if (!seen.Add(fromId)) return false;
            if (!byId.TryGetValue(fromId, out var element)) return false;
            var segments = GetSegments(element);
            if (segments == null) return false;
            foreach (var seg in segments)
            {
                if (seg == null || !seg.IsObjectReference) continue;
                if (string.Equals(seg.Value, targetId, StringComparison.Ordinal)) return true;
                if (DependsOn(seg.Value ?? string.Empty, targetId, byId, seen)) return true;
            }
            return false;
        }
    }
}
