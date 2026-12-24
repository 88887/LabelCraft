using System.Collections.Generic;
using LabelCraft.Core.Models;

namespace LabelCraft.Core.Batch
{
    public interface IBatchDataExpander
    {
        IEnumerable<ExpandedLabelData> Expand(
            LabelTemplate template,
            TemplateRuntimeState state,
            PrintExecutionPlan plan,
            IClock clock);

        IEnumerable<PrintRow> PackIntoRows(
            IEnumerable<ExpandedLabelData> labels,
            int columns);

        string ResolveSegments(
            IReadOnlyList<DataSegment> segments,
            IReadOnlyDictionary<string, string> fieldValues);

        /// <summary>
        /// Final content of a text/barcode element for one label (object values, transforms and data types applied).
        /// Uses <see cref="ExpandedLabelData.ElementValues"/> computed strictly during expansion when available;
        /// otherwise resolves leniently (design-time preview) without throwing.
        /// </summary>
        string ResolveElementContent(
            LabelTemplate template,
            LabelElement element,
            ExpandedLabelData labelData);
    }
}
