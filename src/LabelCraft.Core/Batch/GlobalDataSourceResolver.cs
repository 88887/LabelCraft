using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;

namespace LabelCraft.Core.Batch
{
    public sealed class MissingGlobalDataSourceReference
    {
        public string GlobalDataSourceId { get; set; } = string.Empty;
        public string? NameSnapshot { get; set; }
        public string? ElementId { get; set; }
        public string? ElementName { get; set; }

        public string DisplayLabel => !string.IsNullOrWhiteSpace(NameSnapshot)
            ? NameSnapshot!
            : GlobalDataSourceId;
    }

    public sealed class ProjectedTemplateContext
    {
        public LabelTemplate EffectiveTemplate { get; set; } = new LabelTemplate();
        public TemplateRuntimeState EffectiveRuntimeState { get; set; } = new TemplateRuntimeState();
        public bool HasGlobalReferences { get; set; }
        public List<MissingGlobalDataSourceReference> MissingReferences { get; } = new List<MissingGlobalDataSourceReference>();

        /// <summary>Projected internal field ID -> original global data source ID.</summary>
        public Dictionary<string, string> ProjectedToGlobalId { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>Original global data source ID -> projected internal field ID.</summary>
        public Dictionary<string, string> GlobalToProjectedId { get; } = new Dictionary<string, string>(StringComparer.Ordinal);
    }

    /// <summary>
    /// Projects global data source references onto a transient effective template &amp; runtime state
    /// so validation, batch expansion, rendering, printing, SDK and MCP share one identical evaluation pipeline
    /// while keeping .albl and global-data-sources.json storage strictly separated (ADR-0008).
    /// </summary>
    public static class GlobalDataSourceResolver
    {
        public const string ProjectedGlobalIdPrefix = "__gds__:";

        public static bool IsProjectedGlobalFieldId(string? fieldId)
            => !string.IsNullOrEmpty(fieldId) && fieldId!.StartsWith(ProjectedGlobalIdPrefix, StringComparison.Ordinal);

        public static string ToProjectedFieldId(string globalId) => ProjectedGlobalIdPrefix + globalId;

        public static string FromProjectedFieldId(string projectedFieldId)
            => IsProjectedGlobalFieldId(projectedFieldId)
                ? projectedFieldId.Substring(ProjectedGlobalIdPrefix.Length)
                : projectedFieldId;

        public static bool HasGlobalReferences(LabelTemplate? template)
        {
            if (template?.Elements == null) return false;
            foreach (var element in template.Elements)
            {
                var segments = SegmentValueResolver.GetSegments(element);
                if (segments == null) continue;
                foreach (var seg in segments)
                {
                    if (seg != null && seg.IsGlobalDataSourceReference)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        public static List<string> CollectReferencedGlobalIds(LabelTemplate? template)
        {
            var result = new List<string>();
            if (template?.Elements == null) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var element in template.Elements)
            {
                var segments = SegmentValueResolver.GetSegments(element);
                if (segments == null) continue;
                foreach (var seg in segments)
                {
                    if (seg != null && seg.IsGlobalDataSourceReference && !string.IsNullOrWhiteSpace(seg.Value))
                    {
                        var id = seg.Value.Trim();
                        if (seen.Add(id))
                        {
                            result.Add(id);
                        }
                    }
                }
            }

            return result;
        }

        public static List<MissingGlobalDataSourceReference> FindMissingReferences(
            LabelTemplate? template,
            GlobalDataSourceDocument? globalStore)
        {
            var missing = new List<MissingGlobalDataSourceReference>();
            if (template?.Elements == null) return missing;

            var byId = (globalStore?.DataSources ?? new List<TemplateField>())
                .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Id))
                .ToDictionary(f => f.Id, StringComparer.Ordinal);

            foreach (var element in template.Elements)
            {
                var segments = SegmentValueResolver.GetSegments(element);
                if (segments == null) continue;
                foreach (var seg in segments)
                {
                    if (seg == null || !seg.IsGlobalDataSourceReference) continue;
                    var id = (seg.Value ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(id) || !byId.ContainsKey(id))
                    {
                        missing.Add(new MissingGlobalDataSourceReference
                        {
                            GlobalDataSourceId = id,
                            NameSnapshot = seg.GlobalDataSourceNameSnapshot,
                            ElementId = element.Id,
                            ElementName = element.Name
                        });
                    }
                }
            }

            return missing;
        }

        public static ProjectedTemplateContext Project(
            LabelTemplate template,
            TemplateRuntimeState? localRuntimeState,
            GlobalDataSourceDocument? globalStore)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));

            var context = new ProjectedTemplateContext();
            var hasGlobal = HasGlobalReferences(template);
            context.HasGlobalReferences = hasGlobal;

            if (!hasGlobal)
            {
                context.EffectiveTemplate = template;
                context.EffectiveRuntimeState = localRuntimeState ?? new TemplateRuntimeState();
                return context;
            }

            var globalById = (globalStore?.DataSources ?? new List<TemplateField>())
                .Where(f => f != null && !string.IsNullOrWhiteSpace(f.Id))
                .ToDictionary(f => f.Id, StringComparer.Ordinal);

            var projectedTemplate = new LabelTemplate
            {
                SchemaVersion = template.SchemaVersion,
                TemplateId = template.TemplateId,
                Name = template.Name,
                Page = template.Page,
                CalibrationOffset = template.CalibrationOffset,
                Fields = template.Fields?.Select(f => f.Clone()).ToList() ?? new List<TemplateField>(),
                Elements = new List<LabelElement>(template.Elements?.Count ?? 0)
            };

            var projectedRuntime = GlobalDataSourceDocument.CloneRuntimeState(localRuntimeState);

            var addedGlobalIds = new HashSet<string>(StringComparer.Ordinal);
            if (template.Elements != null)
            {
                foreach (var element in template.Elements)
                {
                    if (element is TextElement textEl)
                    {
                        var clone = new TextElement
                        {
                            Id = textEl.Id,
                            Name = textEl.Name,
                            XMm = textEl.XMm,
                            YMm = textEl.YMm,
                            WidthMm = textEl.WidthMm,
                            HeightMm = textEl.HeightMm,
                            Rotation = textEl.Rotation,
                            ZIndex = textEl.ZIndex,
                            FontFamily = textEl.FontFamily,
                            FontSizePt = textEl.FontSizePt,
                            IsBold = textEl.IsBold,
                            IsItalic = textEl.IsItalic,
                            Alignment = textEl.Alignment,
                            LineSpacing = textEl.LineSpacing,
                            WordWrap = textEl.WordWrap,
                            Segments = ProjectSegments(textEl, textEl.Segments, globalById, globalStore?.RuntimeState, projectedTemplate.Fields, projectedRuntime, addedGlobalIds, context)
                        };
                        projectedTemplate.Elements.Add(clone);
                    }
                    else if (element is BarcodeElement bcEl)
                    {
                        var clone = CloneBarcodeWithProjectedSegments(
                            bcEl,
                            ProjectSegments(bcEl, bcEl.Segments, globalById, globalStore?.RuntimeState, projectedTemplate.Fields, projectedRuntime, addedGlobalIds, context));
                        projectedTemplate.Elements.Add(clone);
                    }
                    else if (element != null)
                    {
                        projectedTemplate.Elements.Add(element);
                    }
                }
            }

            context.EffectiveTemplate = projectedTemplate;
            context.EffectiveRuntimeState = projectedRuntime;
            return context;
        }

        public static List<ValidationIssue> BuildMissingValidationIssues(IEnumerable<MissingGlobalDataSourceReference> missingRefs)
        {
            var issues = new List<ValidationIssue>();
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var item in missingRefs)
            {
                var dedupeKey = $"{item.ElementId}|{item.GlobalDataSourceId}";
                if (!seen.Add(dedupeKey)) continue;

                var label = item.DisplayLabel;
                issues.Add(new ValidationIssue
                {
                    ErrorCode = LabelCraftErrorCode.GlobalDataSourceNotFound,
                    FieldName = label,
                    ElementId = item.ElementId,
                    Message = $"模板引用的全局数据源「{label}」在本机全局数据源库中不存在，请先导入或在设计器中补建/转为当前标签数据源。"
                });
            }

            return issues;
        }

        /// <summary>
        /// Splits an updated effective runtime state back into template-local runtime state and global store runtime state.
        /// Returns whether local state changed and whether global state changed.
        /// </summary>
        public static void SplitUpdatedRuntimeState(
            ProjectedTemplateContext context,
            TemplateRuntimeState updatedEffectiveState,
            TemplateRuntimeState originalLocalState,
            GlobalDataSourceDocument originalGlobalStore,
            out TemplateRuntimeState nextLocalState,
            out bool localChanged,
            out GlobalDataSourceDocument nextGlobalStore,
            out bool globalChanged)
        {
            nextLocalState = GlobalDataSourceDocument.CloneRuntimeState(originalLocalState);
            nextGlobalStore = originalGlobalStore.Clone();
            localChanged = false;
            globalChanged = false;

            if (updatedEffectiveState.LastManualValues != null)
            {
                foreach (var kv in updatedEffectiveState.LastManualValues)
                {
                    if (context.ProjectedToGlobalId.TryGetValue(kv.Key, out var globalId))
                    {
                        if (!nextGlobalStore.RuntimeState.LastManualValues.TryGetValue(globalId, out var prev) ||
                            !string.Equals(prev, kv.Value, StringComparison.Ordinal))
                        {
                            nextGlobalStore.RuntimeState.LastManualValues[globalId] = kv.Value;
                            globalChanged = true;
                        }
                    }
                    else
                    {
                        if (!nextLocalState.LastManualValues.TryGetValue(kv.Key, out var prev) ||
                            !string.Equals(prev, kv.Value, StringComparison.Ordinal))
                        {
                            nextLocalState.LastManualValues[kv.Key] = kv.Value;
                            localChanged = true;
                        }
                    }
                }
            }

            if (updatedEffectiveState.SerialProgressMap != null)
            {
                foreach (var kv in updatedEffectiveState.SerialProgressMap)
                {
                    if (kv.Value == null) continue;
                    var clonedProgress = kv.Value.Clone();

                    if (context.ProjectedToGlobalId.TryGetValue(kv.Key, out var globalId))
                    {
                        if (!nextGlobalStore.RuntimeState.SerialProgressMap.TryGetValue(globalId, out var prev) ||
                            !SerialProgressEquals(prev, clonedProgress))
                        {
                            nextGlobalStore.RuntimeState.SerialProgressMap[globalId] = clonedProgress;
                            globalChanged = true;
                        }
                    }
                    else
                    {
                        if (!nextLocalState.SerialProgressMap.TryGetValue(kv.Key, out var prev) ||
                            !SerialProgressEquals(prev, clonedProgress))
                        {
                            nextLocalState.SerialProgressMap[kv.Key] = clonedProgress;
                            localChanged = true;
                        }
                    }
                }
            }
        }

        private static bool SerialProgressEquals(SerialProgress? a, SerialProgress? b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            return a.LastUsedNumber == b.LastUsedNumber &&
                   a.RequiresManualConfirmation == b.RequiresManualConfirmation &&
                   string.Equals(a.LastUsedDateLocal, b.LastUsedDateLocal, StringComparison.Ordinal) &&
                   a.CopiesUsed == b.CopiesUsed &&
                   string.Equals(a.RulePrefixSnapshot ?? string.Empty, b.RulePrefixSnapshot ?? string.Empty, StringComparison.Ordinal) &&
                   string.Equals(a.RuleSuffixSnapshot ?? string.Empty, b.RuleSuffixSnapshot ?? string.Empty, StringComparison.Ordinal) &&
                   a.RuleDigitLengthSnapshot == b.RuleDigitLengthSnapshot &&
                   a.RuleDirectionSnapshot == b.RuleDirectionSnapshot &&
                   a.RuleRadixSnapshot == b.RuleRadixSnapshot &&
                   a.RuleResetAtSnapshot == b.RuleResetAtSnapshot &&
                   a.RuleCopiesPerNumberSnapshot == b.RuleCopiesPerNumberSnapshot;
        }

        private static List<DataSegment> ProjectSegments(
            LabelElement element,
            List<DataSegment>? segments,
            Dictionary<string, TemplateField> globalById,
            TemplateRuntimeState? globalRuntime,
            List<TemplateField> targetFields,
            TemplateRuntimeState targetRuntime,
            HashSet<string> addedGlobalIds,
            ProjectedTemplateContext context)
        {
            var projected = new List<DataSegment>(segments?.Count ?? 0);
            if (segments == null) return projected;

            foreach (var seg in segments)
            {
                if (seg == null) continue;
                var clone = seg.Clone();
                if (clone.IsGlobalDataSourceReference)
                {
                    var globalId = (clone.Value ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(globalId) || !globalById.TryGetValue(globalId, out var globalField))
                    {
                        context.MissingReferences.Add(new MissingGlobalDataSourceReference
                        {
                            GlobalDataSourceId = globalId,
                            NameSnapshot = clone.GlobalDataSourceNameSnapshot,
                            ElementId = element.Id,
                            ElementName = element.Name
                        });
                        // Replace with empty fixed segment in lenient preview; strict validation rejects via MissingReferences.
                        clone.IsGlobalDataSourceReference = false;
                        clone.IsFieldReference = false;
                        clone.IsObjectReference = false;
                        clone.Value = string.Empty;
                    }
                    else
                    {
                        var projectedId = ToProjectedFieldId(globalId);
                        if (addedGlobalIds.Add(globalId))
                        {
                            var fieldCopy = globalField.Clone();
                            fieldCopy.Id = projectedId;
                            targetFields.Add(fieldCopy);
                            context.ProjectedToGlobalId[projectedId] = globalId;
                            context.GlobalToProjectedId[globalId] = projectedId;

                            if (globalRuntime?.LastManualValues != null &&
                                globalRuntime.LastManualValues.TryGetValue(globalId, out var lastManual))
                            {
                                targetRuntime.LastManualValues[projectedId] = lastManual;
                            }

                            if (globalRuntime?.SerialProgressMap != null &&
                                globalRuntime.SerialProgressMap.TryGetValue(globalId, out var serialProgress) &&
                                serialProgress != null)
                            {
                                targetRuntime.SerialProgressMap[projectedId] = serialProgress.Clone();
                            }
                        }

                        clone.IsGlobalDataSourceReference = false;
                        clone.IsFieldReference = true;
                        clone.Value = projectedId;
                    }
                }

                projected.Add(clone);
            }

            return projected;
        }

        private static BarcodeElement CloneBarcodeWithProjectedSegments(BarcodeElement src, List<DataSegment> projectedSegments)
            => src.ShallowCloneWithSegments(projectedSegments);
    }
}
