using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LabelCraft.Core.Models
{
    public sealed class TemplateManifest
    {
        /// <summary>Base schema version written when no v2 capability is used.</summary>
        public const int CurrentSchemaVersion = 1;

        /// <summary>Schema version required by data-source substrings (object value / transform / data type), ADR-0003.</summary>
        public const int ExtendedSchemaVersion = 2;

        /// <summary>Schema version required by T2.7-RC3 BarTender-aligned data types, transforms, and serialization rules.</summary>
        public const int Rc3SchemaVersion = 3;

        /// <summary>Schema version required by T2.9 shape library extension (ADR-0005).</summary>
        public const int ShapeSchemaVersion = 4;

        /// <summary>Schema version required by T2.7-P2 data source transforms and serialization (ADR-0003).</summary>
        public const int DataSourceP2SchemaVersion = 5;

        /// <summary>Schema version required by T2.13 global data source references (ADR-0008).</summary>
        public const int GlobalDataSourceSchemaVersion = 6;

        /// <summary>Schema version required by T2.16 diagonal / arbitrary-angle line orientations.</summary>
        public const int DiagonalLineSchemaVersion = 7;

        /// <summary>Schema version required by T2.5-P2 non-zero paper/liner page margins.</summary>
        public const int PageMarginsSchemaVersion = 8;

        /// <summary>Schema version required by T2.20-P2 multi-row, orientation, label shape, and print order page layout features.</summary>
        public const int PageLayoutP2SchemaVersion = 9;

        /// <summary>Schema version required by T2.22 P0 text formatting (font scale/spacing/underline/strikethrough/invert, vertical alignment, auto-fit, 1bpp border).</summary>
        public const int TextFormattingP0SchemaVersion = 10;

        /// <summary>Schema version required by T2.23 label layers and conditional printing (ADR-0009).</summary>
        public const int LayersSchemaVersion = 11;

        /// <summary>Schema version required by T2.27 extended ZXing.Net barcode symbologies and options (ADR-0004).</summary>
        public const int ExtendedBarcodesSchemaVersion = 12;

        /// <summary>Schema version required by T2.28 canvas interaction features (groups, 9-point anchor, guides, arbitrary rotation).</summary>
        public const int CanvasInteractionSchemaVersion = 13;

        /// <summary>Schema version required by T2.29 typography and table features (justify/indents/vertical text, TableElement, rich text, arc text).</summary>
        public const int TypographyV14SchemaVersion = 14;

        /// <summary>Highest schema version this software can read; higher versions fail-closed.</summary>
        public const int MaxSupportedSchemaVersion = TypographyV14SchemaVersion;

        public int SchemaVersion { get; set; } = CurrentSchemaVersion;
        public Guid TemplateId { get; set; } = Guid.NewGuid();
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;

        /// <summary>On-demand version bump (ADR-0003 / ADR-0005): v5 for T2.7-P2 features, v4 for extended shapes, v3 for RC3/T2.8 features, v2 for v2 features, v1 otherwise.</summary>
        public static int ComputeRequiredSchemaVersion(LabelTemplate? template)
        {
            if (template == null) return CurrentSchemaVersion;

            var requiredVersion = CurrentSchemaVersion;
            if (ElementGroupService.UsesGroupOrGuideFeatures(template))
            {
                requiredVersion = Math.Max(requiredVersion, CanvasInteractionSchemaVersion);
            }
            if (TemplateLayerResolver.UsesLayerFeatures(template))
            {
                requiredVersion = Math.Max(requiredVersion, LayersSchemaVersion);
            }
            if (template.Page != null)
            {
                if (template.Page.HasP2LayoutFeatures)
                {
                    requiredVersion = Math.Max(requiredVersion, PageLayoutP2SchemaVersion);
                }
                if (template.Page.HasNonZeroMargins)
                {
                    requiredVersion = Math.Max(requiredVersion, PageMarginsSchemaVersion);
                }
            }
            if (template.Fields != null)
            {
                foreach (var field in template.Fields)
                {
                    if (field?.SerialRule != null)
                    {
                        if (field.SerialRule.UsesP2Features)
                        {
                            requiredVersion = Math.Max(requiredVersion, DataSourceP2SchemaVersion);
                        }
                        if (field.SerialRule.UsesRc3Features)
                        {
                            requiredVersion = Math.Max(requiredVersion, Rc3SchemaVersion);
                        }
                    }
                }
            }

            if (template.Elements != null)
            {
                foreach (var element in template.Elements)
                {
                    if (element == null) continue;
                    if (element.UsesCanvasInteractionV13Features)
                    {
                        requiredVersion = Math.Max(requiredVersion, CanvasInteractionSchemaVersion);
                    }

                    if (element is LineElement line && line.UsesDiagonalLineFeatures)
                    {
                        requiredVersion = Math.Max(requiredVersion, DiagonalLineSchemaVersion);
                    }

                    if (element is RectElement rect && rect.UsesExtendedShapeFeatures)
                    {
                        requiredVersion = Math.Max(requiredVersion, ShapeSchemaVersion);
                    }

                    if (element is TableElement)
                    {
                        requiredVersion = Math.Max(requiredVersion, TypographyV14SchemaVersion);
                    }

                    if (element is TextElement textEl)
                    {
                        if (textEl.UsesTypographyV14Features)
                        {
                            requiredVersion = Math.Max(requiredVersion, TypographyV14SchemaVersion);
                        }
                        if (textEl.UsesTextFormattingP0Features)
                        {
                            requiredVersion = Math.Max(requiredVersion, TextFormattingP0SchemaVersion);
                        }
                    }

                    if (element is BarcodeElement bc)
                    {
                        if (bc.UsesExtendedBarcodeFeatures)
                        {
                            requiredVersion = Math.Max(requiredVersion, ExtendedBarcodesSchemaVersion);
                        }
                        if (bc.UsesBarcodeP2Features)
                        {
                            requiredVersion = Math.Max(requiredVersion, DataSourceP2SchemaVersion);
                        }
                        if (bc.UsesBtBarcodeFeatures)
                        {
                            requiredVersion = Math.Max(requiredVersion, Rc3SchemaVersion);
                        }
                    }

                    var segments = element switch
                    {
                        TextElement t => t.Segments,
                        BarcodeElement b => b.Segments,
                        _ => null
                    };
                    if (segments == null) continue;
                    foreach (var seg in segments)
                    {
                        if (seg == null) continue;
                        if (seg.IsGlobalDataSourceReference)
                        {
                            requiredVersion = Math.Max(requiredVersion, GlobalDataSourceSchemaVersion);
                        }
                        if (seg.UsesP2Features)
                        {
                            requiredVersion = Math.Max(requiredVersion, DataSourceP2SchemaVersion);
                        }
                        else if (seg.UsesRc3Features)
                        {
                            requiredVersion = Math.Max(requiredVersion, Rc3SchemaVersion);
                        }
                        else if (seg.UsesExtendedFeatures)
                        {
                            requiredVersion = Math.Max(requiredVersion, ExtendedSchemaVersion);
                        }
                    }
                }
            }

            return requiredVersion;
        }
    }

    public sealed class LabelTemplate
    {
        public int SchemaVersion { get; set; } = TemplateManifest.CurrentSchemaVersion;
        public Guid TemplateId { get; set; } = Guid.NewGuid();
        public string Name { get; set; } = string.Empty;
        public PageSetup Page { get; set; } = new PageSetup();
        public PrintOffset CalibrationOffset { get; set; } = new PrintOffset();
        public List<TemplateField> Fields { get; set; } = new List<TemplateField>();
        public List<LabelElement> Elements { get; set; } = new List<LabelElement>();

        /// <summary>REQ-DES-12 / ADR-0009: Ordered label layers (index 0 = bottommost). Omitted when null for v1-v10 compatibility.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<LabelLayer>? Layers { get; set; }

        /// <summary>REQ-DES-13 (T2.28): Optional element groups metadata. Omitted when null for v1-v12 compatibility.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<ElementGroup>? Groups { get; set; }

        /// <summary>REQ-DES-15 (T2.28): Optional design-time canvas guides. Omitted when null for v1-v12 compatibility.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<CanvasGuide>? Guides { get; set; }
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PageOrientation
    {
        Portrait = 0,
        Landscape = 1
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum LabelPageShape
    {
        Rectangle = 0,
        RoundedRectangle = 1,
        Ellipse = 2
    }

    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum PagePrintOrder
    {
        TopLeftHorizontal = 0,
        TopRightHorizontal = 1,
        BottomLeftHorizontal = 2,
        BottomRightHorizontal = 3,
        TopLeftVertical = 4,
        TopRightVertical = 5,
        BottomLeftVertical = 6,
        BottomRightVertical = 7
    }

    public sealed class PageSetup
    {
        public double LabelWidthMm { get; set; } = 80.0;
        public double LabelHeightMm { get; set; } = 50.0;
        public int Rows { get; set; } = 1;
        public int Columns { get; set; } = 1;
        public double ColumnGapMm { get; set; } = 0.0;
        public double RowGapMm { get; set; } = 0.0;
        public double MarginLeftMm { get; set; } = 0.0;
        public double MarginRightMm { get; set; } = 0.0;
        public double MarginTopMm { get; set; } = 0.0;
        public double MarginBottomMm { get; set; } = 0.0;
        public PageOrientation Orientation { get; set; } = PageOrientation.Portrait;
        public LabelPageShape LabelShape { get; set; } = LabelPageShape.Rectangle;
        public double CornerRadiusMm { get; set; } = 0.0;
        public PagePrintOrder PrintOrder { get; set; } = PagePrintOrder.TopLeftHorizontal;

        public double TotalRowWidthMm =>
            Columns <= 1 ? LabelWidthMm : (LabelWidthMm * Columns) + (ColumnGapMm * (Columns - 1));

        [JsonIgnore]
        public double TotalColumnHeightMm =>
            Rows <= 1 ? LabelHeightMm : (LabelHeightMm * Rows) + (RowGapMm * (Rows - 1));

        public const int MaxSlotsPerPage = 10000;

        [JsonIgnore]
        public long SlotsPerPageLong => (long)Math.Max(1, Rows) * Math.Max(1, Columns);

        [JsonIgnore]
        public int SlotsPerPage => (int)Math.Min(int.MaxValue, SlotsPerPageLong);

        [JsonIgnore]
        public bool HasNonZeroMargins =>
            MarginLeftMm > 0.0 || MarginRightMm > 0.0 || MarginTopMm > 0.0 || MarginBottomMm > 0.0;

        [JsonIgnore]
        public bool HasP2LayoutFeatures =>
            Rows > 1 ||
            Orientation != PageOrientation.Portrait ||
            LabelShape != LabelPageShape.Rectangle ||
            CornerRadiusMm > 0.0 ||
            PrintOrder != PagePrintOrder.TopLeftHorizontal;

        [JsonIgnore]
        public double TotalPaperWidthMm => TotalRowWidthMm + MarginLeftMm + MarginRightMm;

        [JsonIgnore]
        public double TotalPaperHeightMm => TotalColumnHeightMm + MarginTopMm + MarginBottomMm;

        [JsonIgnore]
        public double EffectivePaperWidthMm =>
            Orientation == PageOrientation.Landscape ? TotalPaperHeightMm : TotalPaperWidthMm;

        [JsonIgnore]
        public double EffectivePaperHeightMm =>
            Orientation == PageOrientation.Landscape ? TotalPaperWidthMm : TotalPaperHeightMm;

        public (int Row, int Col) ComputeSlotGridPosition(int slotIndex)
        {
            var rows = Math.Max(1, Rows);
            var cols = Math.Max(1, Columns);
            if (slotIndex < 0) slotIndex = 0;

            bool isVertical =
                PrintOrder == PagePrintOrder.TopLeftVertical ||
                PrintOrder == PagePrintOrder.TopRightVertical ||
                PrintOrder == PagePrintOrder.BottomLeftVertical ||
                PrintOrder == PagePrintOrder.BottomRightVertical;

            bool startRight =
                PrintOrder == PagePrintOrder.TopRightHorizontal ||
                PrintOrder == PagePrintOrder.BottomRightHorizontal ||
                PrintOrder == PagePrintOrder.TopRightVertical ||
                PrintOrder == PagePrintOrder.BottomRightVertical;

            bool startBottom =
                PrintOrder == PagePrintOrder.BottomLeftHorizontal ||
                PrintOrder == PagePrintOrder.BottomRightHorizontal ||
                PrintOrder == PagePrintOrder.BottomLeftVertical ||
                PrintOrder == PagePrintOrder.BottomRightVertical;

            int r, c;
            if (isVertical)
            {
                c = slotIndex / rows;
                r = slotIndex % rows;
            }
            else
            {
                r = slotIndex / cols;
                c = slotIndex % cols;
            }

            if (startRight) c = (cols - 1) - c;
            if (startBottom) r = (rows - 1) - r;
            return (Math.Max(0, Math.Min(rows - 1, r)), Math.Max(0, Math.Min(cols - 1, c)));
        }

        public PageSetup Clone() => new PageSetup
        {
            LabelWidthMm = LabelWidthMm,
            LabelHeightMm = LabelHeightMm,
            Rows = Rows,
            Columns = Columns,
            ColumnGapMm = ColumnGapMm,
            RowGapMm = RowGapMm,
            MarginLeftMm = MarginLeftMm,
            MarginRightMm = MarginRightMm,
            MarginTopMm = MarginTopMm,
            MarginBottomMm = MarginBottomMm,
            Orientation = Orientation,
            LabelShape = LabelShape,
            CornerRadiusMm = CornerRadiusMm,
            PrintOrder = PrintOrder
        };
    }

    public sealed class PrintOffset
    {
        public double OffsetXMm { get; set; }
        public double OffsetYMm { get; set; }
    }

    public enum FieldSourceType
    {
        ManualInput = 0,
        CurrentDate = 1,
        CurrentTime = 2,
        SerialNumber = 3
    }

    public sealed class TemplateField
    {
        private string? _description;

        public string Id { get; set; } = Guid.NewGuid().ToString("N");
        public string DisplayName { get; set; } = string.Empty;
        public FieldSourceType SourceType { get; set; } = FieldSourceType.ManualInput;

        /// <summary>REQ-DES-04 / REQ-DES-06 (T2.26): optional data source description/remarks; whitespace-only values normalize to null.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Description
        {
            get => _description;
            set => _description = NormalizeDescription(value);
        }

        // ManualInput (变量)
        public string? SdkFieldName { get; set; }
        public bool IsRequired { get; set; }
        public int? FixedLength { get; set; }

        /// <summary>REQ-DES-04 / REQ-SDK-03 (T2.7-RC2): configured variable default value, persisted in template.json independently of runtime LastManualValues.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DefaultValue { get; set; }

        // CurrentDate / CurrentTime
        public string? DateTimeFormat { get; set; }

        // SerialNumber
        public SerialRule? SerialRule { get; set; }

        public static string? NormalizeDescription(string? value)
        {
            return string.IsNullOrWhiteSpace(value) ? null : value;
        }

        public TemplateField Clone() => new TemplateField
        {
            Id = Id,
            DisplayName = DisplayName,
            SourceType = SourceType,
            Description = Description,
            SdkFieldName = SdkFieldName,
            IsRequired = IsRequired,
            FixedLength = FixedLength,
            DefaultValue = DefaultValue,
            DateTimeFormat = DateTimeFormat,
            SerialRule = SerialRule?.Clone()
        };
    }

    public enum SerialResetPolicy
    {
        None = 0,
        Daily = 1,
        Monthly = 2
    }

    public enum SerialDirection
    {
        Ascending = 0,
        Descending = 1
    }

    public sealed class SerialRule
    {
        public string Prefix { get; set; } = string.Empty;
        public string Suffix { get; set; } = string.Empty;
        public int DigitLength { get; set; } = 4;
        public long InitialStart { get; set; } = 1;

        /// <summary>RC3: positive integer increment step (null means default 1; omitted from JSON for v1/v2 compat).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Step { get; set; }

        /// <summary>RC3: when true, does not zero-pad to DigitLength (default false matches v1/v2 behavior).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool DisableZeroPadding { get; set; }

        /// <summary>RC3: automatic calendar reset policy (None / Daily / Monthly).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public SerialResetPolicy ResetPolicy { get; set; } = SerialResetPolicy.None;

        /// <summary>T2.7-P2: serial progression direction (Ascending default / Descending).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public SerialDirection Direction { get; set; } = SerialDirection.Ascending;

        /// <summary>T2.7-P2: output radix (null/10 default, 36 = 0-9A-Z, 34 = 0-9A-Z excluding I and O).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Radix { get; set; }

        /// <summary>T2.7-P2: optional target value at which serial resets to InitialStart after completing copies.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? ResetAt { get; set; }

        /// <summary>T2.7-P2 (Scheme 2): optional copies per serial number (null or 1 inherits batch CopiesPerSerial; M > 1 overrides).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CopiesPerNumber { get; set; }

        [JsonIgnore]
        public int EffectiveStep => Step ?? 1;

        [JsonIgnore]
        public int EffectiveRadix => Radix ?? 10;

        [JsonIgnore]
        public int EffectiveCopiesPerNumber => CopiesPerNumber ?? 1;

        [JsonIgnore]
        public bool PreserveCharacterLength
        {
            get => !DisableZeroPadding;
            set => DisableZeroPadding = !value;
        }

        [JsonIgnore]
        public bool UsesRc3Features =>
            (Step.HasValue && Step.Value != 1) ||
            DisableZeroPadding ||
            ResetPolicy != SerialResetPolicy.None;

        [JsonIgnore]
        public bool UsesP2Features =>
            Direction != SerialDirection.Ascending ||
            (Radix.HasValue && Radix.Value != 10) ||
            ResetAt.HasValue ||
            (CopiesPerNumber.HasValue && CopiesPerNumber.Value != 1);

        public SerialRule Clone() => new SerialRule
        {
            Prefix = Prefix,
            Suffix = Suffix,
            DigitLength = DigitLength,
            InitialStart = InitialStart,
            Step = Step,
            DisableZeroPadding = DisableZeroPadding,
            ResetPolicy = ResetPolicy,
            Direction = Direction,
            Radix = Radix,
            ResetAt = ResetAt,
            CopiesPerNumber = CopiesPerNumber
        };

        public bool RulesEqual(SerialRule? other)
        {
            if (other == null) return false;
            return string.Equals(Prefix ?? string.Empty, other.Prefix ?? string.Empty, StringComparison.Ordinal) &&
                   string.Equals(Suffix ?? string.Empty, other.Suffix ?? string.Empty, StringComparison.Ordinal) &&
                   DigitLength == other.DigitLength &&
                   InitialStart == other.InitialStart &&
                   EffectiveStep == other.EffectiveStep &&
                   DisableZeroPadding == other.DisableZeroPadding &&
                   ResetPolicy == other.ResetPolicy &&
                   Direction == other.Direction &&
                   EffectiveRadix == other.EffectiveRadix &&
                   ResetAt == other.ResetAt &&
                   EffectiveCopiesPerNumber == other.EffectiveCopiesPerNumber;
        }
    }

    public sealed class TemplateRuntimeState
    {
        public Dictionary<string, string> LastManualValues { get; set; } = new Dictionary<string, string>(StringComparer.Ordinal);
        public Dictionary<string, SerialProgress> SerialProgressMap { get; set; } = new Dictionary<string, SerialProgress>(StringComparer.Ordinal);
    }

    public sealed class SerialProgress
    {
        public long LastUsedNumber { get; set; }
        public string RulePrefixSnapshot { get; set; } = string.Empty;
        public string RuleSuffixSnapshot { get; set; } = string.Empty;
        public int RuleDigitLengthSnapshot { get; set; } = 4;
        public bool RequiresManualConfirmation { get; set; }

        /// <summary>RC3: local calendar date (yyyy-MM-dd) when LastUsedNumber was persisted, used for Daily/Monthly reset.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LastUsedDateLocal { get; set; }

        /// <summary>T2.7-P2: copies already consumed for LastUsedNumber (null means legacy/completed, resume at next number).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? CopiesUsed { get; set; }

        /// <summary>T2.7-P2: rule snapshots to detect P2 configuration changes without silent reset.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SerialDirection? RuleDirectionSnapshot { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? RuleRadixSnapshot { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public long? RuleResetAtSnapshot { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? RuleCopiesPerNumberSnapshot { get; set; }

        public SerialProgress Clone() => new SerialProgress
        {
            LastUsedNumber = LastUsedNumber,
            RulePrefixSnapshot = RulePrefixSnapshot ?? string.Empty,
            RuleSuffixSnapshot = RuleSuffixSnapshot ?? string.Empty,
            RuleDigitLengthSnapshot = RuleDigitLengthSnapshot,
            RequiresManualConfirmation = RequiresManualConfirmation,
            LastUsedDateLocal = LastUsedDateLocal,
            CopiesUsed = CopiesUsed,
            RuleDirectionSnapshot = RuleDirectionSnapshot,
            RuleRadixSnapshot = RuleRadixSnapshot,
            RuleResetAtSnapshot = RuleResetAtSnapshot,
            RuleCopiesPerNumberSnapshot = RuleCopiesPerNumberSnapshot
        };
    }
}
