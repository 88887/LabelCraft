using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    public sealed record MultiColumnSlotPreview(
        int ColumnIndex,
        bool IsBlank,
        string LabelText);

    public sealed record MultiColumnRowPreview(
        long RowNumber,
        IReadOnlyList<MultiColumnSlotPreview> Slots);

    public sealed record MultiColumnLayoutPreviewResult(
        bool IsMultiColumn,
        bool IsValid,
        int Columns,
        int DisplayedColumns,
        bool HasOmittedTrailingColumns,
        long TotalLabels,
        long TotalRows,
        int TrailingBlankSlots,
        bool HasOmittedMiddleRows,
        string HeaderText,
        string RuleNoteText,
        IReadOnlyList<MultiColumnRowPreview> Rows);

    public static class MultiColumnLayoutPreviewService
    {
        public const int MaxPreviewHeadRows = 4;
        public const int MaxDirectExpandRows = 6;
        public const int MaxDisplayColumns = 6;
        public const string DefaultRuleNote = "规则：同号连续排布 · 末排不足自动留空 · 下次新任务从新排第 1 列起打";

        public static MultiColumnLayoutPreviewResult BuildPreview(
            LabelTemplate? template,
            TemplateRuntimeState? runtimeState,
            bool isSerialMode,
            IReadOnlyDictionary<string, string> manualInputs,
            string? fixedQtyText,
            string? serialStartText,
            string? serialCountText,
            string? copiesPerSerialText,
            IClock clock,
            IReadOnlyDictionary<string, string>? additionalSerialStartTexts = null)
        {
            if (template?.Page == null || template.Page.Columns <= 1)
            {
                var cols = template?.Page?.Columns ?? 1;
                return new MultiColumnLayoutPreviewResult(
                    IsMultiColumn: false,
                    IsValid: true,
                    Columns: cols,
                    DisplayedColumns: cols,
                    HasOmittedTrailingColumns: false,
                    TotalLabels: 0,
                    TotalRows: 0,
                    TrailingBlankSlots: 0,
                    HasOmittedMiddleRows: false,
                    HeaderText: string.Empty,
                    RuleNoteText: DefaultRuleNote,
                    Rows: Array.Empty<MultiColumnRowPreview>());
            }

            var columns = template.Page.Columns;
            var displayedCols = Math.Min(columns, MaxDisplayColumns);
            var hasOmittedCols = columns > MaxDisplayColumns;
            var safeState = runtimeState ?? new TemplateRuntimeState();
            var validated = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                template,
                isSerialMode,
                manualInputs ?? new Dictionary<string, string>(),
                fixedQtyText,
                serialStartText,
                serialCountText,
                copiesPerSerialText,
                safeState,
                true,
                clock.Now,
                additionalSerialStartTexts);

            if (!validated.IsValid || validated.Plan == null)
            {
                return InvalidBatch(columns, displayedCols, hasOmittedCols, $"多列落位示意（{columns} 列 · 等待有效打印数量/起始号）");
            }

            var plan = validated.Plan;
            long totalLabels;
            try
            {
                totalLabels = checked(plan.Mode == PrintMode.SerialIncrement
                    ? (long)plan.SerialCount * plan.CopiesPerSerial
                    : plan.FixedQuantity);
            }
            catch (OverflowException)
            {
                return InvalidBatch(columns, displayedCols, hasOmittedCols);
            }

            if (totalLabels <= 0)
            {
                return InvalidBatch(columns, displayedCols, hasOmittedCols);
            }

            // Validate serial upper limit before synthesizing rows (matches BatchDataExpander.Expand)
            if (plan.Mode == PrintMode.SerialIncrement)
            {
                foreach (var sf in template.Fields.Where(f => f != null && f.SourceType == FieldSourceType.SerialNumber && f.SerialRule != null))
                {
                    var rule = sf.SerialRule!;
                    if (!BatchDataExpander.ValidateSerialRule(rule, sf.DisplayName, out _, out _))
                    {
                        return InvalidBatch(columns, displayedCols, hasOmittedCols);
                    }

                    var (startNum, initialCopiesUsed) = ResolveStartState(plan, sf, safeState, clock.Now);
                    var maxVal = BatchDataExpander.ComputeMaxSerialValue(rule.DigitLength, rule.EffectiveRadix);
                    var stepSize = rule.EffectiveStep;
                    if (startNum < 0 || startNum > maxVal)
                    {
                        return InvalidBatch(columns, displayedCols, hasOmittedCols, $"多列落位示意（{columns} 列 · 流水号超出位数上限，打印将被阻止）");
                    }

                    if (!rule.ResetAt.HasValue)
                    {
                        var effectiveM = BatchDataExpander.GetEffectiveCopiesPerNumber(rule, plan.CopiesPerSerial);
                        var remainingOnFirst = effectiveM - initialCopiesUsed;
                        long advances = totalLabels <= remainingOnFirst
                            ? 0
                            : 1 + ((totalLabels - remainingOnFirst - 1) / effectiveM);
                        if (rule.Direction == SerialDirection.Ascending)
                        {
                            if (advances > (maxVal - startNum) / stepSize)
                            {
                                return InvalidBatch(columns, displayedCols, hasOmittedCols, $"多列落位示意（{columns} 列 · 流水号超出位数上限，打印将被阻止）");
                            }
                        }
                        else
                        {
                            if (advances > startNum / stepSize)
                            {
                                return InvalidBatch(columns, displayedCols, hasOmittedCols, $"多列落位示意（{columns} 列 · 流水号递减低于 0，打印将被阻止）");
                            }
                        }
                    }
                }
            }

            var totalRows = (totalLabels + columns - 1) / columns;
            var trailingBlanks = (int)((totalRows * columns) - totalLabels);
            var primarySerialField = template.Fields.FirstOrDefault(f => f != null && f.SourceType == FieldSourceType.SerialNumber);

            var rows = new List<MultiColumnRowPreview>();
            var hasOmittedRows = totalRows > MaxDirectExpandRows;

            if (!hasOmittedRows && !hasOmittedCols)
            {
                // Normal small multi-column batch: directly use BatchDataExpander.Expand + PackIntoRows
                try
                {
                    var expander = new BatchDataExpander();
                    var expanded = expander.Expand(template, safeState, plan, clock);
                    var packed = expander.PackIntoRows(expanded, columns);
                    foreach (var row in packed)
                    {
                        rows.Add(ToRowPreview(row.RowIndex + 1, row.Slots, displayedCols, primarySerialField, isSerialMode));
                    }
                }
                catch
                {
                    return InvalidBatch(columns, displayedCols, hasOmittedCols);
                }
            }
            else
            {
                // Bounded O(MaxPreviewHeadRows * MaxDisplayColumns) synthesis for >6 rows or >6 columns (prevents UI freeze/OOM)
                var headRowCount = hasOmittedRows ? MaxPreviewHeadRows : (int)totalRows;
                for (var r = 0; r < headRowCount; r++)
                {
                    rows.Add(BuildBoundedRow(r, columns, displayedCols, totalLabels, plan, primarySerialField, safeState, clock.Now));
                }

                if (hasOmittedRows)
                {
                    rows.Add(BuildBoundedRow(totalRows - 1, columns, displayedCols, totalLabels, plan, primarySerialField, safeState, clock.Now));
                }
            }

            var colTruncNote = hasOmittedCols ? $" · 仅示意前 {displayedCols} 列，共 {columns} 列" : string.Empty;
            var header = $"多列落位示意（{columns} 列 · 共 {totalLabels} 张 / {totalRows} 排 · 末排留空 {trailingBlanks} 位{colTruncNote}）";
            return new MultiColumnLayoutPreviewResult(
                IsMultiColumn: true,
                IsValid: true,
                Columns: columns,
                DisplayedColumns: displayedCols,
                HasOmittedTrailingColumns: hasOmittedCols,
                TotalLabels: totalLabels,
                TotalRows: totalRows,
                TrailingBlankSlots: trailingBlanks,
                HasOmittedMiddleRows: hasOmittedRows,
                HeaderText: header,
                RuleNoteText: DefaultRuleNote,
                Rows: rows);
        }

        private static MultiColumnRowPreview BuildBoundedRow(
            long zeroBasedRowIndex,
            int columns,
            int displayedCols,
            long totalLabels,
            PrintExecutionPlan plan,
            TemplateField? primarySerialField,
            TemplateRuntimeState state,
            DateTime localNow)
        {
            var rowStartSeq = zeroBasedRowIndex * columns;
            var slots = new List<MultiColumnSlotPreview>(displayedCols);
            for (var c = 0; c < displayedCols; c++)
            {
                var seq = rowStartSeq + c;
                if (seq >= totalLabels)
                {
                    slots.Add(new MultiColumnSlotPreview(c, IsBlank: true, LabelText: "留空"));
                }
                else
                {
                    var labelText = FormatBoundedLabelText(plan, primarySerialField, state, seq, localNow);
                    slots.Add(new MultiColumnSlotPreview(c, IsBlank: false, LabelText: labelText));
                }
            }

            return new MultiColumnRowPreview(zeroBasedRowIndex + 1, slots);
        }

        private static MultiColumnRowPreview ToRowPreview(
            long rowNumber,
            ExpandedLabelData?[] slots,
            int displayedCols,
            TemplateField? primarySerialField,
            bool isSerialMode)
        {
            var count = Math.Min(slots.Length, displayedCols);
            var list = new List<MultiColumnSlotPreview>(count);
            for (var c = 0; c < count; c++)
            {
                var item = slots[c];
                if (item == null)
                {
                    list.Add(new MultiColumnSlotPreview(c, IsBlank: true, LabelText: "留空"));
                }
                else
                {
                    string labelText;
                    if (isSerialMode &&
                        primarySerialField != null &&
                        item.FieldValues.TryGetValue(primarySerialField.Id, out var snText) &&
                        !string.IsNullOrEmpty(snText))
                    {
                        labelText = snText;
                    }
                    else
                    {
                        labelText = $"第 {item.SequenceIndex + 1} 张";
                    }

                    list.Add(new MultiColumnSlotPreview(c, IsBlank: false, LabelText: labelText));
                }
            }

            return new MultiColumnRowPreview(rowNumber, list);
        }

        private static (long StartNumber, int InitialCopiesUsed) ResolveStartState(
            PrintExecutionPlan plan,
            TemplateField serialField,
            TemplateRuntimeState state,
            DateTime localNow)
        {
            if (plan.ManualSerialStarts != null && plan.ManualSerialStarts.TryGetValue(serialField.Id, out var manualStart))
            {
                return (manualStart, 0);
            }

            var rule = serialField.SerialRule!;
            state.SerialProgressMap.TryGetValue(serialField.Id, out var progress);
            var defaultState = BatchDataExpander.ResolveDefaultSerialStart(rule, progress, localNow, plan.CopiesPerSerial);
            return (defaultState.StartNumber, defaultState.InitialCopiesUsed);
        }

        private static string FormatBoundedLabelText(
            PrintExecutionPlan plan,
            TemplateField? primarySerialField,
            TemplateRuntimeState state,
            long sequenceIndex,
            DateTime localNow)
        {
            if (plan.Mode == PrintMode.SerialIncrement && primarySerialField?.SerialRule != null)
            {
                var rule = primarySerialField.SerialRule;
                var (startNum, initialCopiesUsed) = ResolveStartState(plan, primarySerialField, state, localNow);
                var effectiveM = BatchDataExpander.GetEffectiveCopiesPerNumber(rule, plan.CopiesPerSerial);
                var effectivePos = sequenceIndex + initialCopiesUsed;
                var stepOffset = effectivePos / effectiveM;
                long num;
                if (rule.ResetAt.HasValue)
                {
                    var resetAt = rule.ResetAt.Value;
                    var step = rule.EffectiveStep;
                    var firstCycleSteps = rule.Direction == SerialDirection.Descending
                        ? ((startNum - resetAt) / step) + 1
                        : ((resetAt - startNum) / step) + 1;
                    var fullCycleSteps = rule.Direction == SerialDirection.Descending
                        ? ((rule.InitialStart - resetAt) / step) + 1
                        : ((resetAt - rule.InitialStart) / step) + 1;
                    if (stepOffset < firstCycleSteps)
                    {
                        num = rule.Direction == SerialDirection.Descending
                            ? startNum - (stepOffset * step)
                            : startNum + (stepOffset * step);
                    }
                    else
                    {
                        var cycleOffset = (stepOffset - firstCycleSteps) % Math.Max(1, fullCycleSteps);
                        num = rule.Direction == SerialDirection.Descending
                            ? rule.InitialStart - (cycleOffset * step)
                            : rule.InitialStart + (cycleOffset * step);
                    }
                }
                else
                {
                    num = rule.Direction == SerialDirection.Descending
                        ? startNum - (stepOffset * rule.EffectiveStep)
                        : startNum + (stepOffset * rule.EffectiveStep);
                }

                return BatchDataExpander.FormatSerial(rule, num);
            }

            return $"第 {sequenceIndex + 1} 张";
        }

        private static MultiColumnLayoutPreviewResult InvalidBatch(
            int columns,
            int displayedCols,
            bool hasOmittedCols,
            string? customHeader = null)
            => new MultiColumnLayoutPreviewResult(
                IsMultiColumn: true,
                IsValid: false,
                Columns: columns,
                DisplayedColumns: displayedCols,
                HasOmittedTrailingColumns: hasOmittedCols,
                TotalLabels: 0,
                TotalRows: 0,
                TrailingBlankSlots: 0,
                HasOmittedMiddleRows: false,
                HeaderText: customHeader ?? $"多列落位示意（{columns} 列 · 批次参数超出有效范围）",
                RuleNoteText: DefaultRuleNote,
                Rows: Array.Empty<MultiColumnRowPreview>());
    }
}
