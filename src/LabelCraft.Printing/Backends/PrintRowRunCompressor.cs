using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;

namespace LabelCraft.Printing.Backends
{
    /// <summary>
    /// Represents one or more consecutive identical physical print rows that can be collapsed
    /// into hardware copies (^PQn / driver Copies) or cached bitmap reuse.
    /// </summary>
    public sealed class PrintRowRun
    {
        public PrintRowRun(PrintRow row, int repeatCount)
        {
            Row = row ?? throw new ArgumentNullException(nameof(row));
            if (repeatCount <= 0) throw new ArgumentOutOfRangeException(nameof(repeatCount));
            RepeatCount = repeatCount;
        }

        public PrintRow Row { get; }
        public int RepeatCount { get; internal set; }
    }

    public static class PrintRowRunCompressor
    {
        /// <summary>
        /// Computes a deterministic signature of all dynamic rendered content for a single label.
        /// Identical signatures guarantee identical 1bpp rendered output for the same template and assets.
        /// </summary>
        public static string ComputeLabelContentSignature(
            LabelTemplate template,
            IBatchDataExpander expander,
            ExpandedLabelData labelData)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (expander == null) throw new ArgumentNullException(nameof(expander));
            if (labelData == null) throw new ArgumentNullException(nameof(labelData));

            var sb = new StringBuilder(128);
            var activeLayerSig = TemplateLayerResolver.GetActiveLayerSignatureForPrint(template, labelData.FieldValues);
            sb.Append('L')
              .Append(activeLayerSig.Length.ToString(CultureInfo.InvariantCulture))
              .Append(':')
              .Append(activeLayerSig)
              .Append(';');

            var elements = TemplateLayerResolver.GetOrderedElementsForPrint(template, labelData);
            if (elements.Count == 0)
            {
                return sb.ToString();
            }

            for (var i = 0; i < elements.Count; i++)
            {
                var el = elements[i];
                if (el is TextElement textEl)
                {
                    var text = expander.ResolveElementContent(template, textEl, labelData) ?? string.Empty;
                    AppendLengthPrefixed(sb, 'T', textEl.Id, text);
                }
                else if (el is BarcodeElement bcEl)
                {
                    var data = expander.ResolveElementContent(template, bcEl, labelData) ?? string.Empty;
                    AppendLengthPrefixed(sb, 'B', bcEl.Id, data);

                    var segVals = SegmentValueResolver.ResolveElementSegmentValues(template, bcEl, labelData);
                    if (segVals != null && segVals.Count > 0)
                    {
                        sb.Append('S').Append(segVals.Count.ToString(CultureInfo.InvariantCulture)).Append(':');
                        for (var s = 0; s < segVals.Count; s++)
                        {
                            var sv = segVals[s] ?? string.Empty;
                            sb.Append(sv.Length.ToString(CultureInfo.InvariantCulture))
                              .Append(':')
                              .Append(sv)
                              .Append(';');
                        }
                    }
                }
            }

            return sb.ToString();
        }

        public static string ComputeRowContentSignature(
            LabelTemplate template,
            IBatchDataExpander expander,
            PrintRow row)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (expander == null) throw new ArgumentNullException(nameof(expander));
            if (row == null) throw new ArgumentNullException(nameof(row));

            var slots = row.Slots;
            var sb = new StringBuilder(slots.Length * 64 + 16);
            sb.Append('C').Append(slots.Length.ToString(CultureInfo.InvariantCulture)).Append('|');
            for (var col = 0; col < slots.Length; col++)
            {
                var slot = slots[col];
                if (slot == null)
                {
                    sb.Append("N|");
                }
                else
                {
                    var sig = ComputeLabelContentSignature(template, expander, slot);
                    sb.Append('V')
                      .Append(sig.Length.ToString(CultureInfo.InvariantCulture))
                      .Append(':')
                      .Append(sig)
                      .Append('|');
                }
            }

            return sb.ToString();
        }

        public static IReadOnlyList<PrintRowRun> Compress(
            LabelTemplate template,
            IBatchDataExpander expander,
            IReadOnlyList<PrintRow> rows)
        {
            if (template == null) throw new ArgumentNullException(nameof(template));
            if (expander == null) throw new ArgumentNullException(nameof(expander));
            if (rows == null) throw new ArgumentNullException(nameof(rows));

            var runs = new List<PrintRowRun>();
            if (rows.Count == 0)
            {
                return runs;
            }

            string? lastSignature = null;
            PrintRowRun? currentRun = null;

            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                var sig = ComputeRowContentSignature(template, expander, row);
                if (currentRun != null && string.Equals(lastSignature, sig, StringComparison.Ordinal))
                {
                    currentRun.RepeatCount++;
                }
                else
                {
                    currentRun = new PrintRowRun(row, 1);
                    runs.Add(currentRun);
                    lastSignature = sig;
                }
            }

            return runs;
        }

        private static void AppendLengthPrefixed(StringBuilder sb, char tag, string? id, string value)
        {
            var safeId = id ?? string.Empty;
            sb.Append(tag)
              .Append(safeId.Length.ToString(CultureInfo.InvariantCulture))
              .Append(':')
              .Append(safeId)
              .Append('=')
              .Append(value.Length.ToString(CultureInfo.InvariantCulture))
              .Append(':')
              .Append(value)
              .Append(';');
        }
    }
}
