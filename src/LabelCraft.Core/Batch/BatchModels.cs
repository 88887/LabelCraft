using System;
using System.Collections.Generic;

namespace LabelCraft.Core.Batch
{
    public enum PrintMode
    {
        FixedContent = 0,
        SerialIncrement = 1,
        SdkFixedSerial = 2
    }

    public sealed class PrintExecutionPlan
    {
        public PrintMode Mode { get; set; } = PrintMode.FixedContent;

        /// <summary>Used in FixedContent and SdkFixedSerial modes; must be &gt; 0.</summary>
        public int FixedQuantity { get; set; } = 1;

        /// <summary>Used in SerialIncrement mode; number of distinct serial values, must be &gt; 0.</summary>
        public int SerialCount { get; set; } = 1;

        /// <summary>Used in SerialIncrement mode; copies per serial value, must be &gt; 0.</summary>
        public int CopiesPerSerial { get; set; } = 1;

        /// <summary>
        /// Optional operator-specified starting serial numbers keyed by TemplateField.Id.
        /// If omitted, defaults to LastUsedNumber + 1 (or SerialRule.InitialStart if no prior progress).
        /// Providing a manual start alone does NOT confirm a serial rule change.
        /// </summary>
        public Dictionary<string, long> ManualSerialStarts { get; set; } = new Dictionary<string, long>(StringComparer.Ordinal);

        /// <summary>
        /// Explicit operator confirmations for serial rule changes, keyed by TemplateField.Id.
        /// Each confirmation binds to the exact locked serial rule and runtime progress state verified by the operator.
        /// </summary>
        public Dictionary<string, SerialRuleConfirmation> SerialRuleConfirmations { get; set; } =
            new Dictionary<string, SerialRuleConfirmation>(StringComparer.Ordinal);

        /// <summary>Resolved manual input field values keyed by TemplateField.Id.</summary>
        public Dictionary<string, string> ResolvedManualInputs { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>
        /// When true (design/live preview only), substring data-type/filter/object-ref resolution runs leniently
        /// so one incomplete element does not freeze the entire canvas. Print and SDK paths keep false (strict fail-closed).
        /// </summary>
        public bool LenientElementResolution { get; set; }

        /// <summary>
        /// Optional callback used by non-strict SDK preview to collect renderable substring length-mismatch issues
        /// while keeping data-type and object-reference validation strictly fail-closed.
        /// </summary>
        public Action<LabelCraft.Core.Errors.LabelCraftErrorCode, string, string?>? OnNonFatalElementLengthMismatch { get; set; }
    }

    public sealed class SerialRuleConfirmation
    {
        public string RulePrefix { get; set; } = string.Empty;
        public string RuleSuffix { get; set; } = string.Empty;
        public int RuleDigitLength { get; set; }
        public LabelCraft.Core.Models.SerialDirection RuleDirection { get; set; } = LabelCraft.Core.Models.SerialDirection.Ascending;
        public int RuleRadix { get; set; } = 10;
        public long? RuleResetAt { get; set; }
        public int RuleCopiesPerNumber { get; set; } = 1;

        public long ProgressLastUsedNumber { get; set; }
        public string ProgressRulePrefixSnapshot { get; set; } = string.Empty;
        public string ProgressRuleSuffixSnapshot { get; set; } = string.Empty;
        public int ProgressRuleDigitLengthSnapshot { get; set; }
        public bool ProgressRequiresManualConfirmation { get; set; }
        public int? ProgressCopiesUsed { get; set; }
        public LabelCraft.Core.Models.SerialDirection? ProgressRuleDirectionSnapshot { get; set; }
        public int? ProgressRuleRadixSnapshot { get; set; }
        public long? ProgressRuleResetAtSnapshot { get; set; }
        public int? ProgressRuleCopiesPerNumberSnapshot { get; set; }
    }

    public sealed class ExpandedLabelData
    {
        public int SequenceIndex { get; set; }
        public DateTime TimestampSnapshot { get; set; }
        public Dictionary<string, string> FieldValues { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, long> SerialNumbersUsed { get; set; } = new Dictionary<string, long>(StringComparer.Ordinal);

        /// <summary>T2.7-P2 (Scheme 2): copies consumed for the current serial number on this logical label, keyed by field Id.</summary>
        public Dictionary<string, int> SerialCopiesUsed { get; set; } = new Dictionary<string, int>(StringComparer.Ordinal);

        /// <summary>Final content per text/barcode element Id (REQ-DES-07~09); computed strictly during expansion.</summary>
        public Dictionary<string, string> ElementValues { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);

        /// <summary>T2.8-P2: per-segment final post-suppression strings keyed by element Id (used for barcode segmented HRI).</summary>
        public Dictionary<string, IReadOnlyList<string>> ElementSegmentValues { get; set; } = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
    }

    public sealed class PrintRow
    {
        public int RowIndex { get; set; }
        public ExpandedLabelData?[] Slots { get; set; } = Array.Empty<ExpandedLabelData?>();
    }
}
