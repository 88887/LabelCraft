using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Batch
{
    /// <summary>
    /// Shared data-source substring resolver (REQ-DES-06~09, ADR-0003, extended in T2.7-RC3 and T2.7-P2).
    /// Fixed 12-step pipeline per substring (ADR-0003 §7):
    ///   1. Source + legacy Transform.DefaultValue fallback
    ///   2. Date/Time parsing &amp; fixed or variable offset
    ///   3. DataType (Number) &amp; CharacterTemplate / InputMask / CustomCharacterSet validation
    ///   4. CharacterFilter
    ///   5. Ordered Search/Replace (literal or Regex with finite timeout)
    ///   6. Ordered PositionEdits (UTF-16 0-based Insert/Delete, surrogate-safe)
    ///   7. Case conversion
    ///   8. Truncation (Trim -&gt; Discard -&gt; Keep)
    ///   9. CharacterCount &amp; Padding
    ///  10. Prefix/Suffix (with WhenSelfEmptySuppressAffixes)
    ///  11. ConditionalSuppression (Equal/NotEqual/Contains/StartsWith/EndsWith/Regex)
    ///  12. Single-pass Adjacent Suppression (WhenPreviousEmpty / WhenNextEmpty) -&gt; Concatenate.
    /// Strict mode (print/SDK expansion) throws stable <see cref="LabelCraftException"/>; lenient mode (design preview) never throws.
    /// </summary>
    public static class SegmentValueResolver
    {
        public const string DefaultDateFormat = "yyyy-MM-dd";
        public const string DefaultTimeFormat = "HH:mm:ss";
        public static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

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
            Action<LabelCraftErrorCode, string, string?>? onNonFatalLengthMismatch = null)
        {
            return ResolveElementValues(template, fieldValues, strict, timestampSnapshot, onNonFatalLengthMismatch, segmentValuesOut: null);
        }

        /// <summary>Resolves the final content and optional per-segment post-suppression values of every text/barcode element.</summary>
        public static Dictionary<string, string> ResolveElementValues(
            LabelTemplate template,
            IReadOnlyDictionary<string, string>? fieldValues,
            bool strict,
            DateTime? timestampSnapshot,
            Action<LabelCraftErrorCode, string, string?>? onNonFatalLengthMismatch,
            Dictionary<string, IReadOnlyList<string>>? segmentValuesOut)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (strict)
            {
                var refIssues = FindObjectReferenceIssues(template);
                if (refIssues.Count > 0)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.ObjectReferenceInvalid,
                        refIssues[0].Message,
                        elementId: refIssues[0].ElementId);
                }
            }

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
                    ResolveElement(element, byId, fieldsById, fieldValues, strict, snapshot, results, visiting, onNonFatalLengthMismatch, segmentValuesOut);
                }
            }

            return results;
        }

        /// <summary>Resolves per-segment post-suppression values for an element (uses cached ExpandedLabelData when available).</summary>
        public static IReadOnlyList<string> ResolveElementSegmentValues(
            LabelTemplate? template,
            LabelElement element,
            ExpandedLabelData? labelData)
        {
            if (element == null) return Array.Empty<string>();
            if (labelData?.ElementSegmentValues != null &&
                !string.IsNullOrEmpty(element.Id) &&
                labelData.ElementSegmentValues.TryGetValue(element.Id, out var cached) &&
                cached != null)
            {
                return cached;
            }

            var fieldValues = labelData?.FieldValues;
            if (template == null)
            {
                var segments = GetSegments(element);
                if (segments == null || segments.Count == 0) return Array.Empty<string>();
                var snapshot = labelData?.TimestampSnapshot ?? DateTime.Now;
                var pass1 = new string[segments.Count];
                for (var i = 0; i < segments.Count; i++)
                {
                    var seg = segments[i];
                    if (seg == null)
                    {
                        pass1[i] = string.Empty;
                        continue;
                    }
                    var raw = seg.Kind == SegmentSourceKind.FieldReference
                        ? (fieldValues != null && fieldValues.TryGetValue(seg.Value ?? string.Empty, out var v) && v != null ? v : string.Empty)
                        : (seg.Kind == SegmentSourceKind.ObjectValue ? string.Empty : (seg.Value ?? string.Empty));
                    pass1[i] = ApplySegmentPipeline(raw, seg, strict: false, elementId: element.Id, timestampSnapshot: snapshot, linkedField: null, fieldValues: fieldValues);
                }
                ConcatenateWithAdjacentSuppression(segments, pass1, out var effective);
                return effective;
            }

            var segMap = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            var resolvedMap = ResolveElementValues(template, fieldValues, strict: false, timestampSnapshot: labelData?.TimestampSnapshot, onNonFatalLengthMismatch: null, segmentValuesOut: segMap);
            if (labelData != null)
            {
                foreach (var kv in resolvedMap)
                {
                    labelData.ElementValues[kv.Key] = kv.Value;
                }
                foreach (var kv in segMap)
                {
                    labelData.ElementSegmentValues[kv.Key] = kv.Value;
                }
            }

            return !string.IsNullOrEmpty(element.Id) && segMap.TryGetValue(element.Id, out var list)
                ? list
                : Array.Empty<string>();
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
                pass1[i] = ApplySegmentPipeline(raw, seg, strict: false, elementId: null, timestampSnapshot: snapshot, linkedField: null, fieldValues: fieldValues);
            }

            return ConcatenateWithAdjacentSuppression(segments, pass1);
        }

        /// <summary>Applies the ADR-0003 12-step pipeline (steps 1b..11) to a raw source value.</summary>
        public static string ApplySegmentPipeline(
            string? rawValue,
            DataSegment segment,
            bool strict,
            string? elementId,
            DateTime? timestampSnapshot = null,
            TemplateField? linkedField = null,
            Action<LabelCraftErrorCode, string, string?>? onNonFatalLengthMismatch = null,
            IReadOnlyDictionary<string, string>? fieldValues = null)
        {
            var value = rawValue ?? string.Empty;
            var transform = segment?.Transform;
            var dataType = segment?.DataType;
            var snapshot = timestampSnapshot ?? DateTime.Now;

            // Step 1: Legacy v2 fallback default value (read-only compat)
            if (value.Length == 0 && transform != null && !string.IsNullOrEmpty(transform.DefaultValue))
            {
                value = transform.DefaultValue!;
            }

            // Step 2 & Step 3a: DataType parsing, fixed/variable offset, and formatting
            if (dataType != null)
            {
                value = ApplyDataType(value, dataType, transform, strict, elementId, snapshot, linkedField, fieldValues);
            }
            else if (linkedField != null &&
                     (linkedField.SourceType == FieldSourceType.CurrentDate || linkedField.SourceType == FieldSourceType.CurrentTime) &&
                     transform != null &&
                     (transform.DateTimeOffsetAmount != 0 || !string.IsNullOrEmpty(transform.DateTimeOffsetFieldId)))
            {
                // Legacy CurrentDate/CurrentTime field with RC3/P2 offset added
                var effectiveDt = new SegmentDataType
                {
                    ValueType = linkedField.SourceType == FieldSourceType.CurrentTime ? SegmentValueType.Time : SegmentValueType.Date,
                    DateTimeSource = DateTimeSourceMode.SystemClock,
                    DateTimeFormat = linkedField.DateTimeFormat
                };
                value = ApplyDateTimeType(value, effectiveDt, transform, strict, elementId, snapshot, linkedField, fieldValues);
            }

            // Step 3b: Character template / Input mask / Custom character set validation
            if (dataType != null && dataType.UsesP2Features)
            {
                ApplyCharacterTemplateOrMask(value, dataType, strict, elementId);
            }

            // Step 4: Character Filter (Transform.CharacterFilter takes precedence; legacy DataType.CharacterFilter honored if Transform is All)
            var effectiveFilter = transform != null && transform.CharacterFilter != SegmentCharacterFilter.All
                ? transform.CharacterFilter
                : (dataType != null ? dataType.CharacterFilter : SegmentCharacterFilter.All);

            if (effectiveFilter != SegmentCharacterFilter.All && value.Length > 0 && !PassesFilter(value, effectiveFilter))
            {
                if (strict)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.DataTypeMismatch,
                        $"画布元素「{elementId}」的子字符串值「{value}」不符合字符筛选规则（{DescribeFilter(effectiveFilter)}）。",
                        elementId: elementId);
                }
            }

            if (transform != null)
            {
                // Step 5: Ordered Search & Replace (literal or regex; FirstOnly or All)
                if (transform.SearchReplace != null)
                {
                    foreach (var rule in transform.SearchReplace)
                    {
                        if (rule == null || string.IsNullOrEmpty(rule.Find)) continue;
                        var replacement = rule.Replace ?? string.Empty;
                        if (rule.IsRegex)
                        {
                            Regex regex;
                            try
                            {
                                regex = new Regex(rule.Find, RegexOptions.None, RegexTimeout);
                            }
                            catch (ArgumentException)
                            {
                                if (strict)
                                {
                                    throw new LabelCraftException(
                                        LabelCraftErrorCode.TemplateCorrupted,
                                        $"画布元素「{elementId}」的搜索替换正则表达式语法无效。",
                                        elementId: elementId);
                                }
                                continue;
                            }

                            try
                            {
                                value = rule.FirstOnly
                                    ? regex.Replace(value, replacement, 1)
                                    : regex.Replace(value, replacement);
                            }
                            catch (RegexMatchTimeoutException)
                            {
                                if (strict)
                                {
                                    throw new LabelCraftException(
                                        LabelCraftErrorCode.DataTypeMismatch,
                                        $"画布元素「{elementId}」的搜索替换正则表达式执行超时。",
                                        elementId: elementId);
                                }
                            }
                        }
                        else if (rule.FirstOnly)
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

                // Step 6: Ordered Position Edits (0-based UTF-16 index; surrogate-safe)
                if (transform.PositionEdits != null && transform.PositionEdits.Count > 0)
                {
                    value = ApplyPositionEdits(value, transform.PositionEdits, strict, elementId);
                }

                // Step 7: Case conversion
                value = transform.CaseMode switch
                {
                    TextCaseMode.Upper => value.ToUpperInvariant(),
                    TextCaseMode.Lower => value.ToLowerInvariant(),
                    _ => value
                };

                // Step 8: Truncation: Trim -> Discard -> Keep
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

                // Step 9: Character Count & Padding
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
                            onNonFatalLengthMismatch(LabelCraftErrorCode.FieldLengthMismatch, msg, elementId);
                        }
                        else
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.FieldLengthMismatch,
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
                            onNonFatalLengthMismatch(LabelCraftErrorCode.FieldLengthMismatch, msg, elementId);
                        }
                        else
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.FieldLengthMismatch,
                                msg,
                                elementId: elementId);
                        }
                    }
                }

                // Step 10: Prefix & Suffix (with WhenSelfEmptySuppressAffixes support)
                var suppressAffixes = transform.SuppressionMode == SuppressionMode.WhenSelfEmptySuppressAffixes && value.Length == 0;
                if (!suppressAffixes)
                {
                    value = (transform.Prefix ?? string.Empty) + value + (transform.Suffix ?? string.Empty);
                }

                // Step 11: Conditional Suppression (ordinal, case-sensitive; suppresses only this segment)
                if (transform.ConditionalSuppression != null)
                {
                    if (EvaluateConditionalSuppression(value, transform.ConditionalSuppression, strict, elementId))
                    {
                        value = string.Empty;
                    }
                }
            }

            return value;
        }

        /// <summary>Static object-reference and variable-offset dependency checks: missing target, non-value target, self or indirect cycles.</summary>
        public static List<(string ElementId, string Message)> FindObjectReferenceIssues(LabelTemplate template)
        {
            var issues = new List<(string, string)>();
            if (template?.Elements == null) return issues;
            var byId = BuildElementIndex(template);
            var reportedCycles = new HashSet<string>(StringComparer.Ordinal);

            foreach (var element in template.Elements)
            {
                var segments = GetSegments(element);
                if (element == null || segments == null) continue;
                foreach (var seg in segments)
                {
                    if (seg == null) continue;
                    if (seg.IsObjectReference)
                    {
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

                    var offsetFieldId = seg.Transform?.DateTimeOffsetFieldId;
                    if (!string.IsNullOrEmpty(offsetFieldId) &&
                        seg.IsFieldReference &&
                        string.Equals(seg.Value, offsetFieldId, StringComparison.Ordinal))
                    {
                        reportedCycles.Add(element.Id);
                        issues.Add((element.Id, $"画布元素「{element.Id}」的变量日期偏移不能循环引用自身字段「{offsetFieldId}」。"));
                    }
                }
            }

            // Unified element dependency graph: ObjectValue edges + DateTimeOffsetFieldId -> elements referencing that field
            var elementAdj = BuildElementDependencyAdjacency(template, byId);
            var state = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var element in template.Elements)
            {
                if (element == null || !IsValueElement(element) || string.IsNullOrEmpty(element.Id)) continue;
                DetectCycle(element.Id, elementAdj, state, new Stack<string>(), issues, reportedCycles);
            }

            // Field-level variable-offset dependency graph (catches intra-element or cross-element field offset cycles)
            var fieldAdj = BuildFieldOffsetDependencyAdjacency(template);
            var fieldState = new Dictionary<string, int>(StringComparer.Ordinal);
            var reportedFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var fieldId in fieldAdj.Keys)
            {
                DetectFieldOffsetCycle(fieldId, fieldAdj, fieldState, new Stack<(string FieldId, string ElementId)>(), issues, reportedCycles, reportedFields);
            }

            return issues;
        }

        /// <summary>Returns element Ids that may be referenced by <paramref name="sourceElementId"/> without creating a cycle.</summary>
        public static List<LabelElement> GetReferenceableElements(LabelTemplate template, string sourceElementId)
        {
            var result = new List<LabelElement>();
            if (template?.Elements == null) return result;
            var byId = BuildElementIndex(template);
            var elementAdj = BuildElementDependencyAdjacency(template, byId);
            foreach (var candidate in template.Elements)
            {
                if (candidate == null || !IsValueElement(candidate)) continue;
                if (string.Equals(candidate.Id, sourceElementId, StringComparison.Ordinal)) continue;
                if (DependsOn(candidate.Id, sourceElementId, elementAdj, new HashSet<string>(StringComparer.Ordinal))) continue;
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

                        // T2.7-P2: variable date/time offset
                        if (!string.IsNullOrEmpty(tr.DateTimeOffsetFieldId))
                        {
                            if (tr.DateTimeOffsetAmount != 0)
                            {
                                issues.Add((element.Id, $"画布元素「{element.Id}」的子字符串不能同时配置固定日期偏移与变量日期偏移。"));
                            }
                            if (!fieldsById.ContainsKey(tr.DateTimeOffsetFieldId!))
                            {
                                issues.Add((element.Id, $"画布元素「{element.Id}」的变量日期偏移引用了不存在的字段「{tr.DateTimeOffsetFieldId}」。"));
                            }
                        }

                        // T2.7-P2: regex search/replace
                        if (tr.SearchReplace != null)
                        {
                            foreach (var rule in tr.SearchReplace)
                            {
                                if (rule != null && rule.IsRegex && !string.IsNullOrEmpty(rule.Find))
                                {
                                    try
                                    {
                                        _ = new Regex(rule.Find, RegexOptions.None, RegexTimeout);
                                    }
                                    catch (ArgumentException)
                                    {
                                        issues.Add((element.Id, $"画布元素「{element.Id}」的搜索替换正则表达式语法无效。"));
                                    }
                                }
                            }
                        }

                        // T2.7-P2: position edits
                        if (tr.PositionEdits != null)
                        {
                            foreach (var edit in tr.PositionEdits)
                            {
                                if (edit == null)
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的位置编辑列表包含空项。"));
                                    continue;
                                }
                                if (!Enum.IsDefined(typeof(PositionEditKind), edit.Kind))
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的位置编辑类型无效。"));
                                    continue;
                                }
                                if (edit.Index < 0)
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的位置编辑索引不能为负数。"));
                                }
                                if (edit.Kind == PositionEditKind.Delete && (!edit.Length.HasValue || edit.Length.Value < 0))
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的位置删除长度必须为大于或等于 0 的整数。"));
                                }
                            }
                        }

                        // T2.7-P2: conditional suppression
                        if (tr.ConditionalSuppression != null)
                        {
                            if (!Enum.IsDefined(typeof(ConditionalSuppressionOperator), tr.ConditionalSuppression.Operator))
                            {
                                issues.Add((element.Id, $"画布元素「{element.Id}」的条件抑制运算符无效。"));
                            }
                            else if (tr.ConditionalSuppression.Operator == ConditionalSuppressionOperator.Regex)
                            {
                                try
                                {
                                    _ = new Regex(tr.ConditionalSuppression.Operand ?? string.Empty, RegexOptions.None, RegexTimeout);
                                }
                                catch (ArgumentException)
                                {
                                    issues.Add((element.Id, $"画布元素「{element.Id}」的条件抑制正则表达式语法无效。"));
                                }
                            }
                        }
                    }

                    // T2.7-P2: segment-level SerialRule consistency check
                    if (seg.SerialRule != null)
                    {
                        if (!seg.IsFieldReference ||
                            !fieldsById.TryGetValue(seg.Value ?? string.Empty, out var serialField) ||
                            serialField.SourceType != FieldSourceType.SerialNumber ||
                            serialField.SerialRule == null)
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的非流水号子字符串不能附加序列化规则。"));
                        }
                        else if (!seg.SerialRule.RulesEqual(serialField.SerialRule))
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」引用的共享流水号字段「{serialField.DisplayName}」序列化规则不一致。"));
                        }
                    }

                    var dt = seg.DataType;
                    if (dt != null)
                    {
                        // T2.7-P2: character template / input mask / custom character set
                        if (!string.IsNullOrEmpty(dt.CharacterTemplate) && !string.IsNullOrEmpty(dt.InputMask))
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」不能同时配置字符模板与输入掩码。"));
                        }
                        if (dt.CustomCharacterSet != null && dt.CustomCharacterSet.Length == 0)
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的自定义字符集不能为空。"));
                        }
                        var pattern = !string.IsNullOrEmpty(dt.CharacterTemplate) ? dt.CharacterTemplate : dt.InputMask;
                        if (!string.IsNullOrEmpty(pattern) && !ValidateCharacterPattern(pattern!, dt.CustomCharacterSet, out var patternError))
                        {
                            issues.Add((element.Id, $"画布元素「{element.Id}」的字符模板/输入掩码无效：{patternError}"));
                        }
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
            TemplateField? linkedField,
            IReadOnlyDictionary<string, string>? fieldValues)
        {
            if (dataType.ValueType == SegmentValueType.Date ||
                dataType.ValueType == SegmentValueType.Time ||
                dataType.ValueType == SegmentValueType.DateTime)
            {
                return ApplyDateTimeType(value, dataType, transform, strict, elementId, timestampSnapshot, linkedField, fieldValues);
            }

            if (dataType.ValueType == SegmentValueType.Number)
            {
                if (value.Length == 0) return value;
                if (!decimal.TryParse(value, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var number))
                {
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.DataTypeMismatch,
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
            TemplateField? linkedField,
            IReadOnlyDictionary<string, string>? fieldValues)
        {
            var isLegacyClockField = linkedField != null &&
                (linkedField.SourceType == FieldSourceType.CurrentDate || linkedField.SourceType == FieldSourceType.CurrentTime);

            var hasVariableOffset = transform != null && !string.IsNullOrEmpty(transform.DateTimeOffsetFieldId);
            var hasFixedOffset = transform != null && transform.DateTimeOffsetAmount != 0;

            DateTime dt;
            if (dataType.DateTimeSource == DateTimeSourceMode.SystemClock || dataType.ValueType == SegmentValueType.DateTime)
            {
                // If legacy CurrentDate/CurrentTime with no RC3/P2 format/timezone/offset, keep field-formatted value directly
                if (isLegacyClockField &&
                    string.IsNullOrEmpty(dataType.DateTimeFormat) &&
                    dataType.TimeZone == DateTimeTimeZoneMode.Local &&
                    !hasFixedOffset &&
                    !hasVariableOffset)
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
                        throw new LabelCraftException(
                            LabelCraftErrorCode.DataTypeMismatch,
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

            if (hasVariableOffset && hasFixedOffset)
            {
                if (strict)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"画布元素「{elementId}」不能同时配置固定日期偏移与变量日期偏移。",
                        elementId: elementId);
                }
            }
            else if (hasVariableOffset)
            {
                var offsetFieldId = transform!.DateTimeOffsetFieldId!;
                if (linkedField != null && string.Equals(linkedField.Id, offsetFieldId, StringComparison.Ordinal))
                {
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.ObjectReferenceInvalid,
                            $"画布元素「{elementId}」的变量日期偏移不能循环引用自身字段。",
                            elementId: elementId);
                    }
                }
                else if (fieldValues == null || !fieldValues.TryGetValue(offsetFieldId, out var offsetRaw) || string.IsNullOrWhiteSpace(offsetRaw))
                {
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.DataTypeMismatch,
                            $"画布元素「{elementId}」的变量日期偏移引用字段值缺失或为空。",
                            elementId: elementId);
                    }
                }
                else if (!int.TryParse(offsetRaw.Trim(), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var varOffset))
                {
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.DataTypeMismatch,
                            $"画布元素「{elementId}」的变量日期偏移值「{offsetRaw}」不是有效整数。",
                            elementId: elementId);
                    }
                }
                else if (varOffset != 0)
                {
                    try
                    {
                        dt = ApplyDateTimeOffset(dt, varOffset, transform.DateTimeOffsetUnit);
                    }
                    catch (ArgumentOutOfRangeException)
                    {
                        if (strict)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.DataTypeMismatch,
                                $"画布元素「{elementId}」的变量日期偏移计算结果超出有效日期范围。",
                                elementId: elementId);
                        }
                    }
                }
            }
            else if (hasFixedOffset)
            {
                try
                {
                    dt = ApplyDateTimeOffset(dt, transform!.DateTimeOffsetAmount, transform.DateTimeOffsetUnit);
                }
                catch (ArgumentOutOfRangeException)
                {
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.DataTypeMismatch,
                            $"画布元素「{elementId}」的日期偏移计算结果超出有效日期范围。",
                            elementId: elementId);
                    }
                }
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
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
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

        public static bool ValidateCharacterPattern(string pattern, string? customCharacterSet, out string? errorMessage)
        {
            return TryParseCharacterPattern(pattern, customCharacterSet, out _, out errorMessage);
        }

        private enum PatternTokenKind
        {
            Digit,
            Letter,
            CustomSet,
            Literal
        }

        private readonly struct PatternToken
        {
            public PatternToken(PatternTokenKind kind, int literalCodePoint = 0)
            {
                Kind = kind;
                LiteralCodePoint = literalCodePoint;
            }

            public PatternTokenKind Kind { get; }
            public int LiteralCodePoint { get; }
        }

        private static bool TryParseCharacterPattern(
            string pattern,
            string? customCharacterSet,
            out List<PatternToken> tokens,
            out string? errorMessage)
        {
            tokens = new List<PatternToken>();
            errorMessage = null;
            if (string.IsNullOrEmpty(pattern))
            {
                return true;
            }

            var codePoints = ToUnicodeCodePoints(pattern);
            var usesCustomSet = false;
            for (var i = 0; i < codePoints.Count; i++)
            {
                var cp = codePoints[i];
                if (cp == '\\')
                {
                    if (i + 1 >= codePoints.Count)
                    {
                        errorMessage = "存在悬空的反斜杠转义符（\\）。";
                        return false;
                    }
                    tokens.Add(new PatternToken(PatternTokenKind.Literal, codePoints[++i]));
                }
                else if (cp == '9')
                {
                    tokens.Add(new PatternToken(PatternTokenKind.Digit));
                }
                else if (cp == 'A')
                {
                    tokens.Add(new PatternToken(PatternTokenKind.Letter));
                }
                else if (cp == 'X')
                {
                    usesCustomSet = true;
                    tokens.Add(new PatternToken(PatternTokenKind.CustomSet));
                }
                else
                {
                    tokens.Add(new PatternToken(PatternTokenKind.Literal, cp));
                }
            }

            if (usesCustomSet && string.IsNullOrEmpty(customCharacterSet))
            {
                errorMessage = "模板/掩码使用了自定义占位符 X，但未配置有效的自定义字符集。";
                return false;
            }

            return true;
        }

        private static void ApplyCharacterTemplateOrMask(
            string value,
            SegmentDataType dataType,
            bool strict,
            string? elementId)
        {
            if (!string.IsNullOrEmpty(dataType.CharacterTemplate) && !string.IsNullOrEmpty(dataType.InputMask))
            {
                if (strict)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"画布元素「{elementId}」不能同时配置字符模板与输入掩码。",
                        elementId: elementId);
                }
                return;
            }

            if (dataType.CustomCharacterSet != null && dataType.CustomCharacterSet.Length == 0)
            {
                if (strict)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"画布元素「{elementId}」的自定义字符集不能为空。",
                        elementId: elementId);
                }
                return;
            }

            var pattern = !string.IsNullOrEmpty(dataType.CharacterTemplate) ? dataType.CharacterTemplate : dataType.InputMask;
            if (!string.IsNullOrEmpty(pattern))
            {
                if (!TryParseCharacterPattern(pattern!, dataType.CustomCharacterSet, out var tokens, out var parseError))
                {
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"画布元素「{elementId}」的字符模板/输入掩码无效：{parseError}",
                            elementId: elementId);
                    }
                    return;
                }

                if (value.Length == 0) return;

                var valuePoints = ToUnicodeCodePoints(value);
                if (valuePoints.Count != tokens.Count)
                {
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.DataTypeMismatch,
                            $"画布元素「{elementId}」的子字符串值长度不符合字符模板/输入掩码要求（期望 {tokens.Count} 个字符，实际 {valuePoints.Count} 个字符）。",
                            elementId: elementId);
                    }
                    return;
                }

                HashSet<int>? customSet = null;
                if (!string.IsNullOrEmpty(dataType.CustomCharacterSet))
                {
                    customSet = new HashSet<int>(ToUnicodeCodePoints(dataType.CustomCharacterSet!));
                }

                for (var i = 0; i < tokens.Count; i++)
                {
                    var cp = valuePoints[i];
                    var token = tokens[i];
                    var matched = token.Kind switch
                    {
                        PatternTokenKind.Digit => cp >= '0' && cp <= '9',
                        PatternTokenKind.Letter => (cp >= 'A' && cp <= 'Z') || (cp >= 'a' && cp <= 'z'),
                        PatternTokenKind.CustomSet => customSet != null && customSet.Contains(cp),
                        PatternTokenKind.Literal => cp == token.LiteralCodePoint,
                        _ => false
                    };
                    if (!matched)
                    {
                        if (strict)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.DataTypeMismatch,
                                $"画布元素「{elementId}」的子字符串值「{value}」在第 {i + 1} 位不符合字符模板/输入掩码规则。",
                                elementId: elementId);
                        }
                        return;
                    }
                }
            }
            else if (!string.IsNullOrEmpty(dataType.CustomCharacterSet) && value.Length > 0)
            {
                var customSet = new HashSet<int>(ToUnicodeCodePoints(dataType.CustomCharacterSet!));
                foreach (var cp in ToUnicodeCodePoints(value))
                {
                    if (!customSet.Contains(cp))
                    {
                        if (strict)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.DataTypeMismatch,
                                $"画布元素「{elementId}」的子字符串值「{value}」包含自定义字符集之外的字符。",
                                elementId: elementId);
                        }
                        return;
                    }
                }
            }
        }

        private static List<int> ToUnicodeCodePoints(string text)
        {
            var result = new List<int>(text.Length);
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (char.IsHighSurrogate(ch) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]))
                {
                    result.Add(char.ConvertToUtf32(ch, text[i + 1]));
                    i++;
                }
                else
                {
                    result.Add(ch);
                }
            }
            return result;
        }

        private static bool IsSplittingSurrogate(string text, int index)
        {
            return index > 0 &&
                   index < text.Length &&
                   char.IsHighSurrogate(text[index - 1]) &&
                   char.IsLowSurrogate(text[index]);
        }

        private static string ApplyPositionEdits(
            string value,
            List<PositionEditRule> edits,
            bool strict,
            string? elementId)
        {
            foreach (var edit in edits)
            {
                if (edit == null) continue;
                if (!Enum.IsDefined(typeof(PositionEditKind), edit.Kind) || edit.Index < 0)
                {
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"画布元素「{elementId}」的位置编辑规则无效。",
                            elementId: elementId);
                    }
                    continue;
                }

                if (edit.Kind == PositionEditKind.Insert)
                {
                    if (edit.Index > value.Length || IsSplittingSurrogate(value, edit.Index))
                    {
                        if (strict)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.DataTypeMismatch,
                                $"画布元素「{elementId}」的位置插入索引（{edit.Index}）越界或拆分了代理项字符。",
                                elementId: elementId);
                        }
                        continue;
                    }
                    value = value.Insert(edit.Index, edit.Text ?? string.Empty);
                }
                else
                {
                    if (!edit.Length.HasValue || edit.Length.Value < 0)
                    {
                        if (strict)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.TemplateCorrupted,
                                $"画布元素「{elementId}」的位置删除长度无效。",
                                elementId: elementId);
                        }
                        continue;
                    }

                    var len = edit.Length.Value;
                    if (edit.Index > value.Length ||
                        len > value.Length - edit.Index ||
                        IsSplittingSurrogate(value, edit.Index) ||
                        IsSplittingSurrogate(value, edit.Index + len))
                    {
                        if (strict)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.DataTypeMismatch,
                                $"画布元素「{elementId}」的位置删除范围（索引 {edit.Index}、长度 {len}）越界或拆分了代理项字符。",
                                elementId: elementId);
                        }
                        continue;
                    }

                    if (len > 0)
                    {
                        value = value.Remove(edit.Index, len);
                    }
                }
            }
            return value;
        }

        private static bool EvaluateConditionalSuppression(
            string value,
            ConditionalSuppressionRule rule,
            bool strict,
            string? elementId)
        {
            var operand = rule.Operand ?? string.Empty;
            switch (rule.Operator)
            {
                case ConditionalSuppressionOperator.Equal:
                    return string.Equals(value, operand, StringComparison.Ordinal);
                case ConditionalSuppressionOperator.NotEqual:
                    return !string.Equals(value, operand, StringComparison.Ordinal);
                case ConditionalSuppressionOperator.Contains:
                    return value.IndexOf(operand, StringComparison.Ordinal) >= 0;
                case ConditionalSuppressionOperator.StartsWith:
                    return value.StartsWith(operand, StringComparison.Ordinal);
                case ConditionalSuppressionOperator.EndsWith:
                    return value.EndsWith(operand, StringComparison.Ordinal);
                case ConditionalSuppressionOperator.Regex:
                    Regex regex;
                    try
                    {
                        regex = new Regex(operand, RegexOptions.None, RegexTimeout);
                    }
                    catch (ArgumentException)
                    {
                        if (strict)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.TemplateCorrupted,
                                $"画布元素「{elementId}」的条件抑制正则表达式语法无效。",
                                elementId: elementId);
                        }
                        return false;
                    }

                    try
                    {
                        return regex.IsMatch(value);
                    }
                    catch (RegexMatchTimeoutException)
                    {
                        if (strict)
                        {
                            throw new LabelCraftException(
                                LabelCraftErrorCode.DataTypeMismatch,
                                $"画布元素「{elementId}」的条件抑制正则表达式执行超时。",
                                elementId: elementId);
                        }
                        return false;
                    }
                default:
                    if (strict)
                    {
                        throw new LabelCraftException(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"画布元素「{elementId}」的条件抑制运算符无效。",
                            elementId: elementId);
                    }
                    return false;
            }
        }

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
            return ConcatenateWithAdjacentSuppression(segments, pass1Values, out _);
        }

        private static string ConcatenateWithAdjacentSuppression(
            IReadOnlyList<DataSegment> segments,
            string[] pass1Values,
            out string[] effectiveValues)
        {
            effectiveValues = new string[segments.Count];
            var sb = new StringBuilder();
            for (var i = 0; i < segments.Count; i++)
            {
                var seg = segments[i];
                var val = pass1Values[i] ?? string.Empty;
                if (seg?.Transform != null)
                {
                    if (seg.Transform.SuppressionMode == SuppressionMode.WhenPreviousEmpty && i > 0 && string.IsNullOrEmpty(pass1Values[i - 1]))
                    {
                        effectiveValues[i] = string.Empty;
                        continue;
                    }
                    if (seg.Transform.SuppressionMode == SuppressionMode.WhenNextEmpty && i < segments.Count - 1 && string.IsNullOrEmpty(pass1Values[i + 1]))
                    {
                        effectiveValues[i] = string.Empty;
                        continue;
                    }
                }
                effectiveValues[i] = val;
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
            Action<LabelCraftErrorCode, string, string?>? onNonFatalLengthMismatch = null,
            Dictionary<string, IReadOnlyList<string>>? segmentValuesOut = null)
        {
            if (results.TryGetValue(element.Id, out var cached)) return cached;

            if (!visiting.Add(element.Id))
            {
                if (strict)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.ObjectReferenceInvalid,
                        $"画布元素「{element.Id}」存在对象值循环引用。",
                        elementId: element.Id);
                }
                return string.Empty;
            }

            var resolved = string.Empty;
            string[] effectiveSegments = Array.Empty<string>();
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
                            raw = ResolveObjectReference(element, seg, byId, fieldsById, fieldValues, strict, timestampSnapshot, results, visiting, onNonFatalLengthMismatch, segmentValuesOut);
                            break;
                        default:
                            raw = seg.Value ?? string.Empty;
                            break;
                    }
                    pass1[i] = ApplySegmentPipeline(raw, seg, strict, element.Id, timestampSnapshot, linkedField, onNonFatalLengthMismatch, fieldValues);
                }

                resolved = ConcatenateWithAdjacentSuppression(segments, pass1, out effectiveSegments);
            }

            visiting.Remove(element.Id);
            results[element.Id] = resolved;
            if (segmentValuesOut != null)
            {
                segmentValuesOut[element.Id] = effectiveSegments;
            }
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
            Action<LabelCraftErrorCode, string, string?>? onNonFatalLengthMismatch = null,
            Dictionary<string, IReadOnlyList<string>>? segmentValuesOut = null)
        {
            var targetId = seg.Value ?? string.Empty;
            if (!byId.TryGetValue(targetId, out var target) || !IsValueElement(target))
            {
                if (strict)
                {
                    throw new LabelCraftException(
                        LabelCraftErrorCode.ObjectReferenceInvalid,
                        $"画布元素「{owner.Id}」的对象值子字符串引用了不存在或不支持的对象「{targetId}」。",
                        elementId: owner.Id);
                }
                return string.Empty;
            }

            return ResolveElement(target, byId, fieldsById, fieldValues, strict, timestampSnapshot, results, visiting, onNonFatalLengthMismatch, segmentValuesOut);
        }

        private static Dictionary<string, List<string>> BuildElementDependencyAdjacency(
            LabelTemplate template,
            Dictionary<string, LabelElement> byId)
        {
            var fieldToElements = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (template.Elements != null)
            {
                foreach (var el in template.Elements)
                {
                    if (el == null || !IsValueElement(el) || string.IsNullOrEmpty(el.Id)) continue;
                    var segments = GetSegments(el);
                    if (segments == null) continue;
                    foreach (var seg in segments)
                    {
                        if (seg == null || !seg.IsFieldReference || string.IsNullOrEmpty(seg.Value)) continue;
                        if (!fieldToElements.TryGetValue(seg.Value!, out var owners))
                        {
                            owners = new List<string>();
                            fieldToElements[seg.Value!] = owners;
                        }
                        if (!owners.Contains(el.Id))
                        {
                            owners.Add(el.Id);
                        }
                    }
                }
            }

            var adj = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            if (template.Elements == null) return adj;

            foreach (var el in template.Elements)
            {
                if (el == null || !IsValueElement(el) || string.IsNullOrEmpty(el.Id)) continue;
                var neighbors = new List<string>();
                var neighborSet = new HashSet<string>(StringComparer.Ordinal);
                var segments = GetSegments(el);
                if (segments != null)
                {
                    foreach (var seg in segments)
                    {
                        if (seg == null) continue;
                        if (seg.IsObjectReference)
                        {
                            var target = seg.Value ?? string.Empty;
                            if (!string.Equals(target, el.Id, StringComparison.Ordinal) &&
                                byId.TryGetValue(target, out var t) &&
                                IsValueElement(t) &&
                                neighborSet.Add(target))
                            {
                                neighbors.Add(target);
                            }
                        }

                        var offsetFieldId = seg.Transform?.DateTimeOffsetFieldId;
                        if (!string.IsNullOrEmpty(offsetFieldId) &&
                            fieldToElements.TryGetValue(offsetFieldId!, out var owners))
                        {
                            foreach (var ownerId in owners)
                            {
                                if (!string.Equals(ownerId, el.Id, StringComparison.Ordinal) &&
                                    neighborSet.Add(ownerId))
                                {
                                    neighbors.Add(ownerId);
                                }
                            }
                        }
                    }
                }
                adj[el.Id] = neighbors;
            }

            return adj;
        }

        private static Dictionary<string, List<(string TargetFieldId, string ElementId)>> BuildFieldOffsetDependencyAdjacency(
            LabelTemplate template)
        {
            var adj = new Dictionary<string, List<(string TargetFieldId, string ElementId)>>(StringComparer.Ordinal);
            if (template.Elements == null) return adj;

            foreach (var el in template.Elements)
            {
                if (el == null || !IsValueElement(el) || string.IsNullOrEmpty(el.Id)) continue;
                var segments = GetSegments(el);
                if (segments == null) continue;
                foreach (var seg in segments)
                {
                    if (seg == null || !seg.IsFieldReference || string.IsNullOrEmpty(seg.Value)) continue;
                    var offsetFieldId = seg.Transform?.DateTimeOffsetFieldId;
                    if (string.IsNullOrEmpty(offsetFieldId) || string.Equals(seg.Value, offsetFieldId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!adj.TryGetValue(seg.Value!, out var list))
                    {
                        list = new List<(string, string)>();
                        adj[seg.Value!] = list;
                    }
                    list.Add((offsetFieldId!, el.Id));
                }
            }

            return adj;
        }

        private static void DetectCycle(
            string elementId,
            Dictionary<string, List<string>> adj,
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
                        issues.Add((elementId, $"画布元素存在循环引用：{string.Join(" → ", cycle)}。"));
                    }
                }
                return;
            }

            if (!adj.TryGetValue(elementId, out var neighbors)) return;
            state[elementId] = 1;
            path.Push(elementId);
            foreach (var target in neighbors)
            {
                DetectCycle(target, adj, state, path, issues, reported);
            }
            path.Pop();
            state[elementId] = 2;
        }

        private static void DetectFieldOffsetCycle(
            string fieldId,
            Dictionary<string, List<(string TargetFieldId, string ElementId)>> fieldAdj,
            Dictionary<string, int> state,
            Stack<(string FieldId, string ElementId)> path,
            List<(string, string)> issues,
            HashSet<string> reportedElements,
            HashSet<string> reportedFields)
        {
            if (state.TryGetValue(fieldId, out var s))
            {
                if (s == 1)
                {
                    var cycleNodes = path.Reverse().SkipWhile(n => !string.Equals(n.FieldId, fieldId, StringComparison.Ordinal)).ToList();
                    var cycleFieldNames = cycleNodes.Select(n => n.FieldId).ToList();
                    cycleFieldNames.Add(fieldId);
                    var ownerElementId = cycleNodes.Count > 0 ? cycleNodes[0].ElementId : string.Empty;
                    if (reportedFields.Add(fieldId) && (string.IsNullOrEmpty(ownerElementId) || reportedElements.Add(ownerElementId)))
                    {
                        issues.Add((ownerElementId, $"变量日期偏移存在循环引用：{string.Join(" → ", cycleFieldNames)}。"));
                    }
                }
                return;
            }

            if (!fieldAdj.TryGetValue(fieldId, out var edges)) return;
            state[fieldId] = 1;
            foreach (var (targetFieldId, elementId) in edges)
            {
                path.Push((fieldId, elementId));
                DetectFieldOffsetCycle(targetFieldId, fieldAdj, state, path, issues, reportedElements, reportedFields);
                path.Pop();
            }
            state[fieldId] = 2;
        }

        private static bool DependsOn(
            string fromId,
            string targetId,
            Dictionary<string, List<string>> adj,
            HashSet<string> seen)
        {
            if (!seen.Add(fromId)) return false;
            if (!adj.TryGetValue(fromId, out var neighbors)) return false;
            foreach (var neighbor in neighbors)
            {
                if (string.Equals(neighbor, targetId, StringComparison.Ordinal)) return true;
                if (DependsOn(neighbor, targetId, adj, seen)) return true;
            }
            return false;
        }
    }
}
