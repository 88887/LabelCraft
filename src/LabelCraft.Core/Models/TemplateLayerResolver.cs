using System;
using System.Collections.Generic;
using System.Globalization;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;

namespace LabelCraft.Core.Models
{
    public readonly struct LayerValidationIssue
    {
        public LabelCraftErrorCode ErrorCode { get; }
        public string Message { get; }
        public string? FieldName { get; }
        public string? ElementId { get; }

        public LayerValidationIssue(LabelCraftErrorCode errorCode, string message, string? fieldName = null, string? elementId = null)
        {
            ErrorCode = errorCode;
            Message = message;
            FieldName = fieldName;
            ElementId = elementId;
        }
    }

    /// <summary>
    /// REQ-DES-12 / ADR-0009: Unified layer resolver for design, rendering, validation, printing, SDK, MCP, and AI.
    /// Layers list index 0 is bottommost; higher index is topmost.
    /// </summary>
    public static class TemplateLayerResolver
    {
        private static readonly LabelLayer[] ImplicitDefaultLayers = new[] { LabelLayer.CreateImplicitDefault() };

        public static bool UsesLayerFeatures(LabelTemplate? template)
        {
            if (template == null)
            {
                return false;
            }

            if (template.Layers != null)
            {
                if (template.Layers.Count > 1)
                {
                    return true;
                }

                if (template.Layers.Count == 1)
                {
                    var onlyLayer = template.Layers[0];
                    if (onlyLayer == null || onlyLayer.HasNonDefaultProperties)
                    {
                        return true;
                    }
                }
            }

            if (template.Elements != null)
            {
                foreach (var element in template.Elements)
                {
                    if (element != null && !string.IsNullOrEmpty(element.LayerId))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        /// <summary>
        /// Returns effective layers without mutating the template (preserves clean state for v1-v10 templates).
        /// </summary>
        public static IReadOnlyList<LabelLayer> GetEffectiveLayers(LabelTemplate? template)
        {
            if (template?.Layers == null || template.Layers.Count == 0)
            {
                return ImplicitDefaultLayers;
            }

            return template.Layers;
        }

        public static LabelLayer? ResolveElementLayer(LabelTemplate template, LabelElement element)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (element == null) throw new ArgumentNullException(nameof(element));

            var layers = GetEffectiveLayers(template);
            if (string.IsNullOrEmpty(element.LayerId))
            {
                return layers.Count > 0 ? layers[0] : null;
            }

            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (layer != null && string.Equals(layer.Id, element.LayerId, StringComparison.Ordinal))
                {
                    return layer;
                }
            }

            return null;
        }

        public static int GetElementLayerOrderIndex(LabelTemplate template, LabelElement element)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (element == null) throw new ArgumentNullException(nameof(element));

            var layers = GetEffectiveLayers(template);
            if (string.IsNullOrEmpty(element.LayerId))
            {
                return 0;
            }

            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (layer != null && string.Equals(layer.Id, element.LayerId, StringComparison.Ordinal))
                {
                    return i;
                }
            }

            return 0;
        }

        public static bool IsElementEditableOnCanvas(LabelTemplate template, LabelElement element)
        {
            var layer = ResolveElementLayer(template, element);
            if (layer == null)
            {
                return false;
            }

            return layer.IsVisible && !layer.IsLocked;
        }

        /// <summary>
        /// Returns elements ordered bottom-to-top by (layerIndex, ZIndex, originalIndex) for design rendering.
        /// Hidden layers are excluded unless includeHidden is true.
        /// </summary>
        public static List<LabelElement> GetOrderedElementsForDesign(LabelTemplate template, bool includeHidden = false)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            var result = new List<(LabelElement Element, int LayerIndex, int OriginalIndex)>();
            if (template.Elements == null || template.Elements.Count == 0)
            {
                return new List<LabelElement>();
            }

            var layers = GetEffectiveLayers(template);
            var layerIndexById = BuildLayerIndexMap(layers);

            for (int i = 0; i < template.Elements.Count; i++)
            {
                var el = template.Elements[i];
                if (el == null) continue;

                int layerIdx = ResolveLayerIndex(el.LayerId, layerIndexById);
                if (layerIdx < 0 || layerIdx >= layers.Count) continue;

                var layer = layers[layerIdx];
                if (layer == null) continue;
                if (!includeHidden && !layer.IsVisible) continue;

                result.Add((el, layerIdx, i));
            }

            result.Sort((a, b) =>
            {
                int cmp = a.LayerIndex.CompareTo(b.LayerIndex);
                if (cmp != 0) return cmp;
                cmp = a.Element.ZIndex.CompareTo(b.Element.ZIndex);
                if (cmp != 0) return cmp;
                return a.OriginalIndex.CompareTo(b.OriginalIndex);
            });

            var ordered = new List<LabelElement>(result.Count);
            for (int i = 0; i < result.Count; i++)
            {
                ordered.Add(result[i].Element);
            }
            return ordered;
        }

        /// <summary>
        /// Returns elements ordered bottom-to-top for printing/serial-preview, filtered strictly by PrintMode &amp; PrintWhen (ignoring IsVisible).
        /// </summary>
        public static List<LabelElement> GetOrderedElementsForPrint(
            LabelTemplate template,
            IReadOnlyDictionary<string, string>? resolvedValues = null)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            if (template.Elements == null || template.Elements.Count == 0)
            {
                return new List<LabelElement>();
            }

            var layers = GetEffectiveLayers(template);
            var layerIndexById = BuildLayerIndexMap(layers);
            var activeIndices = new HashSet<int>();
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (layer != null && EvaluateLayerPrintCondition(template, layer, resolvedValues))
                {
                    activeIndices.Add(i);
                }
            }

            var result = new List<(LabelElement Element, int LayerIndex, int OriginalIndex)>();
            for (int i = 0; i < template.Elements.Count; i++)
            {
                var el = template.Elements[i];
                if (el == null) continue;

                int layerIdx = ResolveLayerIndex(el.LayerId, layerIndexById);
                if (layerIdx < 0 || !activeIndices.Contains(layerIdx)) continue;

                result.Add((el, layerIdx, i));
            }

            result.Sort((a, b) =>
            {
                int cmp = a.LayerIndex.CompareTo(b.LayerIndex);
                if (cmp != 0) return cmp;
                cmp = a.Element.ZIndex.CompareTo(b.Element.ZIndex);
                if (cmp != 0) return cmp;
                return a.OriginalIndex.CompareTo(b.OriginalIndex);
            });

            var ordered = new List<LabelElement>(result.Count);
            for (int i = 0; i < result.Count; i++)
            {
                ordered.Add(result[i].Element);
            }
            return ordered;
        }

        public static List<LabelElement> GetOrderedElementsForPrint(
            LabelTemplate template,
            ExpandedLabelData? labelData)
        {
            return GetOrderedElementsForPrint(template, labelData?.FieldValues);
        }

        public static IReadOnlyList<string> GetActiveLayerIdsForPrint(
            LabelTemplate template,
            IReadOnlyDictionary<string, string>? resolvedValues = null)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            var layers = GetEffectiveLayers(template);
            var active = new List<string>(layers.Count);
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (layer != null && EvaluateLayerPrintCondition(template, layer, resolvedValues))
                {
                    active.Add(layer.Id);
                }
            }
            return active;
        }

        public static string GetActiveLayerSignatureForPrint(
            LabelTemplate template,
            IReadOnlyDictionary<string, string>? resolvedValues = null)
        {
            var activeIds = GetActiveLayerIdsForPrint(template, resolvedValues);
            return activeIds.Count == 0 ? string.Empty : string.Join("\u001F", activeIds);
        }

        public static bool EvaluateLayerPrintCondition(
            LabelLayer layer,
            IReadOnlyDictionary<string, string>? resolvedValues)
        {
            return EvaluateLayerPrintCondition(null, layer, resolvedValues);
        }

        public static bool EvaluateLayerPrintCondition(
            LabelTemplate? template,
            LabelLayer layer,
            IReadOnlyDictionary<string, string>? resolvedValues)
        {
            if (layer == null) return false;

            switch (layer.PrintMode)
            {
                case LayerPrintMode.Always:
                    return true;
                case LayerPrintMode.Never:
                    return false;
                case LayerPrintMode.Conditional:
                    return EvaluateConditionGroup(template, layer.PrintWhen, resolvedValues);
                default:
                    return false;
            }
        }

        private static bool EvaluateConditionGroup(
            LabelTemplate? template,
            LayerConditionGroup? group,
            IReadOnlyDictionary<string, string>? resolvedValues)
        {
            if (group == null || group.Rules == null || group.Rules.Count == 0)
            {
                return false;
            }

            if (group.LogicalOperator == LayerConditionLogicalOperator.Or)
            {
                foreach (var rule in group.Rules)
                {
                    if (rule != null && EvaluateConditionRule(template, rule, resolvedValues))
                    {
                        return true;
                    }
                }
                return false;
            }

            // Default: And
            foreach (var rule in group.Rules)
            {
                if (rule == null || !EvaluateConditionRule(template, rule, resolvedValues))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool EvaluateConditionRule(
            LabelTemplate? template,
            LayerConditionRule rule,
            IReadOnlyDictionary<string, string>? resolvedValues)
        {
            var actual = ResolveConditionSourceValue(template, rule.SourceName, resolvedValues);
            var compare = rule.CompareValue ?? string.Empty;
            var comparison = rule.IgnoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

            switch (rule.Operator)
            {
                case LayerConditionOperator.Equals:
                    return string.Equals(actual, compare, comparison);
                case LayerConditionOperator.NotEquals:
                    return !string.Equals(actual, compare, comparison);
                case LayerConditionOperator.Contains:
                    return actual.IndexOf(compare, comparison) >= 0;
                case LayerConditionOperator.NotContains:
                    return actual.IndexOf(compare, comparison) < 0;
                case LayerConditionOperator.IsEmpty:
                    return string.IsNullOrEmpty(actual);
                case LayerConditionOperator.IsNotEmpty:
                    return !string.IsNullOrEmpty(actual);
                case LayerConditionOperator.GreaterThan:
                    return TryParseFiniteNumber(actual, out var aGt) && TryParseFiniteNumber(compare, out var cGt) && aGt > cGt;
                case LayerConditionOperator.GreaterThanOrEqual:
                    return TryParseFiniteNumber(actual, out var aGe) && TryParseFiniteNumber(compare, out var cGe) && aGe >= cGe;
                case LayerConditionOperator.LessThan:
                    return TryParseFiniteNumber(actual, out var aLt) && TryParseFiniteNumber(compare, out var cLt) && aLt < cLt;
                case LayerConditionOperator.LessThanOrEqual:
                    return TryParseFiniteNumber(actual, out var aLe) && TryParseFiniteNumber(compare, out var cLe) && aLe <= cLe;
                default:
                    return false;
            }
        }

        private static string ResolveConditionSourceValue(
            LabelTemplate? template,
            string? sourceName,
            IReadOnlyDictionary<string, string>? resolvedValues)
        {
            if (string.IsNullOrWhiteSpace(sourceName))
            {
                return string.Empty;
            }

            var safeName = sourceName!;

            // 1. Direct lookup in resolvedValues (by field Id or name)
            if (resolvedValues != null)
            {
                if (resolvedValues.TryGetValue(safeName, out var directVal))
                {
                    return directVal ?? string.Empty;
                }
            }

            // 2. Resolve via template.Fields (match Id, SdkFieldName, or DisplayName)
            if (template?.Fields != null)
            {
                var matchedField = FindMatchingField(template.Fields, sourceName);
                if (matchedField != null)
                {
                    if (resolvedValues != null &&
                        !string.IsNullOrEmpty(matchedField.Id) &&
                        resolvedValues.TryGetValue(matchedField.Id, out var fieldVal))
                    {
                        return fieldVal ?? string.Empty;
                    }

                    if (resolvedValues != null &&
                        !string.IsNullOrWhiteSpace(matchedField.SdkFieldName) &&
                        resolvedValues.TryGetValue(matchedField.SdkFieldName!, out var sdkVal))
                    {
                        return sdkVal ?? string.Empty;
                    }

                    if (resolvedValues != null &&
                        !string.IsNullOrWhiteSpace(matchedField.DisplayName) &&
                        resolvedValues.TryGetValue(matchedField.DisplayName, out var dispVal))
                    {
                        return dispVal ?? string.Empty;
                    }

                    if (matchedField.SourceType == FieldSourceType.ManualInput)
                    {
                        return matchedField.DefaultValue ?? string.Empty;
                    }
                }
            }

            // 3. Fallback case-insensitive direct lookup in resolvedValues
            if (resolvedValues != null)
            {
                foreach (var kv in resolvedValues)
                {
                    if (string.Equals(kv.Key, sourceName, StringComparison.OrdinalIgnoreCase))
                    {
                        return kv.Value ?? string.Empty;
                    }
                }
            }

            return string.Empty;
        }

        public static TemplateField? FindMatchingField(IReadOnlyList<TemplateField>? fields, string? sourceName)
        {
            if (fields == null || string.IsNullOrWhiteSpace(sourceName))
            {
                return null;
            }

            // Pass 1: exact Ordinal match on Id, SdkFieldName, DisplayName
            for (int i = 0; i < fields.Count; i++)
            {
                var f = fields[i];
                if (f == null) continue;
                if (string.Equals(f.Id, sourceName, StringComparison.Ordinal) ||
                    (!string.IsNullOrWhiteSpace(f.SdkFieldName) && string.Equals(f.SdkFieldName, sourceName, StringComparison.Ordinal)) ||
                    (!string.IsNullOrWhiteSpace(f.DisplayName) && string.Equals(f.DisplayName, sourceName, StringComparison.Ordinal)))
                {
                    return f;
                }
            }

            // Pass 2: case-insensitive match on SdkFieldName or DisplayName
            for (int i = 0; i < fields.Count; i++)
            {
                var f = fields[i];
                if (f == null) continue;
                if ((!string.IsNullOrWhiteSpace(f.SdkFieldName) && string.Equals(f.SdkFieldName, sourceName, StringComparison.OrdinalIgnoreCase)) ||
                    (!string.IsNullOrWhiteSpace(f.DisplayName) && string.Equals(f.DisplayName, sourceName, StringComparison.OrdinalIgnoreCase)))
                {
                    return f;
                }
            }

            return null;
        }

        public static bool IsNumericOperator(LayerConditionOperator op) =>
            op == LayerConditionOperator.GreaterThan ||
            op == LayerConditionOperator.GreaterThanOrEqual ||
            op == LayerConditionOperator.LessThan ||
            op == LayerConditionOperator.LessThanOrEqual;

        public static bool TryParseFiniteNumber(string? text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            return double.TryParse(
                       text!.Trim(),
                       NumberStyles.Float | NumberStyles.AllowThousands,
                       CultureInfo.InvariantCulture,
                       out value) &&
                   !double.IsNaN(value) &&
                   !double.IsInfinity(value);
        }

        /// <summary>
        /// Validates layer definitions, element LayerId references, DesignOpacity, and PrintWhen rules.
        /// Shared by AlblTemplateRepository (load fail-closed) and LabelValidator (pre-print fail-closed).
        /// </summary>
        public static List<LayerValidationIssue> ValidateLayers(LabelTemplate template)
        {
            var issues = new List<LayerValidationIssue>();
            if (template == null)
            {
                return issues;
            }

            var layerIds = new HashSet<string>(StringComparer.Ordinal);

            if (template.Layers != null)
            {
                for (int i = 0; i < template.Layers.Count; i++)
                {
                    var layer = template.Layers[i];
                    if (layer == null)
                    {
                        issues.Add(new LayerValidationIssue(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"模板图层集合包含空记录（索引 {i}），文件已损坏。"));
                        continue;
                    }

                    if (string.IsNullOrWhiteSpace(layer.Id))
                    {
                        issues.Add(new LayerValidationIssue(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"图层「{layer.Name}」的 ID 不能为空。"));
                    }
                    else if (!layerIds.Add(layer.Id))
                    {
                        issues.Add(new LayerValidationIssue(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"模板存在重复的图层 ID「{layer.Id}」。"));
                    }

                    if (string.IsNullOrWhiteSpace(layer.Name))
                    {
                        issues.Add(new LayerValidationIssue(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"图层「{layer.Id}」的名称不能为空。"));
                    }

                    if (!Enum.IsDefined(typeof(LayerPrintMode), layer.PrintMode))
                    {
                        issues.Add(new LayerValidationIssue(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"图层「{layer.Name}」的打印模式枚举值无效。"));
                    }

                    if (double.IsNaN(layer.DesignOpacity) ||
                        double.IsInfinity(layer.DesignOpacity) ||
                        layer.DesignOpacity < LabelLayer.MinDesignOpacity - 1e-9 ||
                        layer.DesignOpacity > LabelLayer.MaxDesignOpacity + 1e-9)
                    {
                        issues.Add(new LayerValidationIssue(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"图层「{layer.Name}」的设计态不透明度必须在 10%（0.1）到 100%（1.0）之间。"));
                    }

                    if (layer.PrintMode == LayerPrintMode.Conditional)
                    {
                        if (layer.PrintWhen == null || layer.PrintWhen.Rules == null || layer.PrintWhen.Rules.Count == 0)
                        {
                            issues.Add(new LayerValidationIssue(
                                LabelCraftErrorCode.TemplateCorrupted,
                                $"条件打印图层「{layer.Name}」缺少有效的打印条件规则。"));
                        }
                        else
                        {
                            ValidateConditionGroup(template, layer, layer.PrintWhen, issues);
                        }
                    }
                    else if (layer.PrintWhen != null)
                    {
                        if (layer.PrintWhen.Rules == null)
                        {
                            issues.Add(new LayerValidationIssue(
                                LabelCraftErrorCode.TemplateCorrupted,
                                $"图层「{layer.Name}」的条件规则集合无效。"));
                        }
                        else
                        {
                            ValidateConditionGroup(template, layer, layer.PrintWhen, issues);
                        }
                    }
                }
            }

            if (template.Elements != null)
            {
                bool hasExplicitLayers = template.Layers != null && template.Layers.Count > 0;
                foreach (var element in template.Elements)
                {
                    if (element == null) continue;
                    if (element.LayerId == null) continue;

                    if (string.IsNullOrWhiteSpace(element.LayerId))
                    {
                        issues.Add(new LayerValidationIssue(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"元素「{element.Id}」的图层引用（LayerId）不能为空白字符串。",
                            elementId: element.Id));
                        continue;
                    }

                    if (hasExplicitLayers)
                    {
                        if (!layerIds.Contains(element.LayerId))
                        {
                            issues.Add(new LayerValidationIssue(
                                LabelCraftErrorCode.TemplateCorrupted,
                                $"元素「{element.Id}」引用了不存在的图层「{element.LayerId}」。",
                                elementId: element.Id));
                        }
                    }
                    else if (!string.Equals(element.LayerId, LabelLayer.DefaultLayerId, StringComparison.Ordinal))
                    {
                        issues.Add(new LayerValidationIssue(
                            LabelCraftErrorCode.TemplateCorrupted,
                            $"元素「{element.Id}」引用了不存在的图层「{element.LayerId}」。",
                            elementId: element.Id));
                    }
                }
            }

            return issues;
        }

        private static void ValidateConditionGroup(
            LabelTemplate template,
            LabelLayer layer,
            LayerConditionGroup group,
            List<LayerValidationIssue> issues)
        {
            if (!Enum.IsDefined(typeof(LayerConditionLogicalOperator), group.LogicalOperator))
            {
                issues.Add(new LayerValidationIssue(
                    LabelCraftErrorCode.TemplateCorrupted,
                    $"条件打印图层「{layer.Name}」的逻辑组合方式无效。"));
            }

            for (int i = 0; i < group.Rules.Count; i++)
            {
                var rule = group.Rules[i];
                if (rule == null)
                {
                    issues.Add(new LayerValidationIssue(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"条件打印图层「{layer.Name}」包含空的条件规则项。"));
                    continue;
                }

                if (!Enum.IsDefined(typeof(LayerConditionOperator), rule.Operator))
                {
                    issues.Add(new LayerValidationIssue(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"条件打印图层「{layer.Name}」的条件规则操作符无效。"));
                    continue;
                }

                if (string.IsNullOrWhiteSpace(rule.SourceName))
                {
                    issues.Add(new LayerValidationIssue(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"条件打印图层「{layer.Name}」的第 {i + 1} 条规则缺少数据源名称。"));
                }
                else if (FindMatchingField(template.Fields, rule.SourceName) == null)
                {
                    issues.Add(new LayerValidationIssue(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"条件打印图层「{layer.Name}」引用的数据源「{rule.SourceName}」不存在。",
                        fieldName: rule.SourceName));
                }

                if (IsNumericOperator(rule.Operator) && !TryParseFiniteNumber(rule.CompareValue, out _))
                {
                    issues.Add(new LayerValidationIssue(
                        LabelCraftErrorCode.TemplateCorrupted,
                        $"条件打印图层「{layer.Name}」的数值比较规则（{rule.Operator}）需要有效的数字比较值。",
                        fieldName: rule.SourceName));
                }
            }
        }

        private static Dictionary<string, int> BuildLayerIndexMap(IReadOnlyList<LabelLayer> layers)
        {
            var map = new Dictionary<string, int>(layers.Count, StringComparer.Ordinal);
            for (int i = 0; i < layers.Count; i++)
            {
                var layer = layers[i];
                if (layer != null && !string.IsNullOrEmpty(layer.Id) && !map.ContainsKey(layer.Id))
                {
                    map[layer.Id] = i;
                }
            }
            return map;
        }

        private static int ResolveLayerIndex(string? layerId, Dictionary<string, int> layerIndexById)
        {
            if (string.IsNullOrEmpty(layerId))
            {
                return 0;
            }

            return layerIndexById.TryGetValue(layerId!, out var idx) ? idx : -1;
        }
    }
}
