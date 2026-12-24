using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace LabelCraft.Core.Models
{
    public enum RotationDegrees
    {
        Deg0 = 0,
        Deg90 = 90,
        Deg180 = 180,
        Deg270 = 270
    }

    public enum TextAlignment
    {
        Left = 0,
        Center = 1,
        Right = 2,
        Justify = 3
    }

    public enum TextVerticalAlignment
    {
        Top = 0,
        Center = 1,
        Bottom = 2
    }

    public enum TextAutoFitMode
    {
        None = 0,
        ShrinkFontSize = 1,
        ShrinkScaleX = 2,
        ShrinkFontSizeThenScaleX = 3
    }

    public enum HriPosition
    {
        Bottom = 0,
        Top = 1
    }

    public enum BarcodeSymbology
    {
        Code128 = 0,
        Code39 = 1,
        Ean13 = 2,
        Ean8 = 3,
        UpcA = 4,
        UpcE = 5,
        Itf14 = 6,
        Gs1_128 = 7,
        QrCode = 8,
        DataMatrix = 9,
        Gs1DataMatrix = 10,
        Pdf417 = 11,
        Gs1QrCode = 12,
        Aztec = 13,
        Interleaved2Of5 = 14,
        Code93 = 15,
        Codabar = 16,
        Msi = 17,
        Plessey = 18
    }

    public enum QrStartMode
    {
        Auto = 0,
        Numeric = 1,
        Alphanumeric = 2,
        Binary = 3,
        Kanji = 4
    }

    public enum QrErrorCorrectionLevel
    {
        M = 0,
        L = 1,
        Q = 2,
        H = 3
    }

    public enum BarcodeTextEncoding
    {
        Utf8 = 0,
        Gb2312 = 1,
        ShiftJis = 2,
        Iso8859_1 = 3
    }

    public enum DataMatrixShapeMode
    {
        AutoSquare = 0,
        AutoRectangle = 1,
        FixedSize = 2
    }

    public enum DataMatrixPrefixMode
    {
        None = 0,
        Macro05 = 1,
        Macro06 = 2,
        Gs1Fnc1 = 3,
        ReaderProgramming = 4
    }

    public enum Code128CodeSetMode
    {
        Auto = 0,
        CodeSetA = 1,
        CodeSetB = 2,
        CodeSetC = 3
    }

    public enum Itf14BearerBarMode
    {
        None = 0,
        TopBottom = 1,
        Rectangle = 2
    }

    public enum BarcodeHriAlignment
    {
        Center = 0,
        Left = 1,
        Right = 2
    }

    /// <summary>T2.8-P2: thermal print method selection (ADR-0004).</summary>
    public enum BarcodePrintMethod
    {
        Raster1Bpp = 0,
        Native = 1
    }

    public enum SegmentSourceKind
    {
        FixedText = 0,
        FieldReference = 1,
        ObjectValue = 2,
        GlobalDataSource = 3
    }

    public enum TextCaseMode
    {
        None = 0,
        Upper = 1,
        Lower = 2
    }

    public enum TruncateMode
    {
        None = 0,
        KeepLeft = 1,
        KeepRight = 2
    }

    public enum SegmentValueType
    {
        Text = 0,
        Number = 1,
        /// <summary>Legacy RC2 combined date/time value type; mapped to Date/Time in RC3.</summary>
        DateTime = 2,
        /// <summary>Legacy RC2 serial number value type; mapped to Serialization transform in RC3.</summary>
        SerialNumber = 3,
        /// <summary>RC3 BarTender-aligned Date data type.</summary>
        Date = 4,
        /// <summary>RC3 BarTender-aligned Time data type.</summary>
        Time = 5
    }

    public enum SegmentCharacterFilter
    {
        All = 0,
        Digits = 1,
        Letters = 2,
        Alphanumeric = 3
    }

    public enum DateTimeSourceMode
    {
        SystemClock = 0,
        DataSourceValue = 1
    }

    public enum DateTimeTimeZoneMode
    {
        Local = 0,
        Utc = 1
    }

    public enum DateTimeOffsetUnit
    {
        Days = 0,
        Months = 1,
        Years = 2,
        Hours = 3,
        Minutes = 4,
        Seconds = 5
    }

    public enum NegativeNumberFormat
    {
        Minus = 0,
        Parentheses = 1
    }

    public enum SuppressionMode
    {
        None = 0,
        WhenSelfEmptySuppressAffixes = 1,
        WhenPreviousEmpty = 2,
        WhenNextEmpty = 3
    }

    public enum PaddingDirection
    {
        None = 0,
        Left = 1,
        Right = 2
    }

    public enum ConditionalSuppressionOperator
    {
        Equal = 0,
        NotEqual = 1,
        Contains = 2,
        StartsWith = 3,
        EndsWith = 4,
        Regex = 5
    }

    public sealed class ConditionalSuppressionRule
    {
        public ConditionalSuppressionOperator Operator { get; set; } = ConditionalSuppressionOperator.Equal;
        public string Operand { get; set; } = string.Empty;

        public ConditionalSuppressionRule Clone() => new ConditionalSuppressionRule
        {
            Operator = Operator,
            Operand = Operand
        };
    }

    public enum PositionEditKind
    {
        Insert = 0,
        Delete = 1
    }

    public sealed class PositionEditRule
    {
        public PositionEditKind Kind { get; set; } = PositionEditKind.Insert;
        public int Index { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Text { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Length { get; set; }

        public PositionEditRule Clone() => new PositionEditRule
        {
            Kind = Kind,
            Index = Index,
            Text = Text,
            Length = Length
        };
    }

    public sealed class SearchReplaceRule
    {
        public string Find { get; set; } = string.Empty;
        public string Replace { get; set; } = string.Empty;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool FirstOnly { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsRegex { get; set; }
    }

    /// <summary>REQ-DES-08: per-substring post-processing (ADR-0003, extended in T2.7-RC3 and T2.7-P2).</summary>
    public sealed class SegmentTransform
    {
        /// <summary>Legacy v2 fallback default value (preserved read-only for backward compatibility).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DefaultValue { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<SearchReplaceRule>? SearchReplace { get; set; }

        public TextCaseMode CaseMode { get; set; } = TextCaseMode.None;
        public TruncateMode TruncateMode { get; set; } = TruncateMode.None;
        public int TruncateLength { get; set; }
        public string Prefix { get; set; } = string.Empty;
        public string Suffix { get; set; } = string.Empty;

        // RC3 Transforms (omitted from JSON when default so v2 payload stays unchanged)
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public SuppressionMode SuppressionMode { get; set; } = SuppressionMode.None;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int DateTimeOffsetAmount { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public DateTimeOffsetUnit DateTimeOffsetUnit { get; set; } = DateTimeOffsetUnit.Days;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public SegmentCharacterFilter CharacterFilter { get; set; } = SegmentCharacterFilter.All;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool TrimLeft { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool TrimRight { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int DiscardLeftCount { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int DiscardRightCount { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? MinLength { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? MaxLength { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public PaddingDirection PaddingDirection { get; set; } = PaddingDirection.None;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? PaddingChar { get; set; }

        // T2.7-P2 Transforms (omitted from JSON when null/default so v1-v4 payloads stay unchanged)
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ConditionalSuppressionRule? ConditionalSuppression { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DateTimeOffsetFieldId { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public List<PositionEditRule>? PositionEdits { get; set; }

        [JsonIgnore]
        public bool UsesRc3Features =>
            SuppressionMode != SuppressionMode.None ||
            DateTimeOffsetAmount != 0 ||
            CharacterFilter != SegmentCharacterFilter.All ||
            TrimLeft ||
            TrimRight ||
            DiscardLeftCount != 0 ||
            DiscardRightCount != 0 ||
            MinLength.HasValue ||
            MaxLength.HasValue ||
            PaddingDirection != PaddingDirection.None ||
            !string.IsNullOrEmpty(PaddingChar) ||
            (SearchReplace != null && SearchReplace.Any(r => r != null && r.FirstOnly));

        [JsonIgnore]
        public bool UsesP2Features =>
            ConditionalSuppression != null ||
            !string.IsNullOrEmpty(DateTimeOffsetFieldId) ||
            (PositionEdits != null && PositionEdits.Count > 0) ||
            (SearchReplace != null && SearchReplace.Any(r => r != null && r.IsRegex));

        [JsonIgnore]
        public bool IsEmpty =>
            string.IsNullOrEmpty(DefaultValue) &&
            (SearchReplace == null || SearchReplace.Count == 0) &&
            CaseMode == TextCaseMode.None &&
            TruncateMode == TruncateMode.None &&
            string.IsNullOrEmpty(Prefix) &&
            string.IsNullOrEmpty(Suffix) &&
            !UsesRc3Features &&
            !UsesP2Features;

        public SegmentTransform Clone() => new SegmentTransform
        {
            DefaultValue = DefaultValue,
            SearchReplace = SearchReplace?.Select(r => new SearchReplaceRule { Find = r.Find, Replace = r.Replace, FirstOnly = r.FirstOnly, IsRegex = r.IsRegex }).ToList(),
            CaseMode = CaseMode,
            TruncateMode = TruncateMode,
            TruncateLength = TruncateLength,
            Prefix = Prefix,
            Suffix = Suffix,
            SuppressionMode = SuppressionMode,
            DateTimeOffsetAmount = DateTimeOffsetAmount,
            DateTimeOffsetUnit = DateTimeOffsetUnit,
            CharacterFilter = CharacterFilter,
            TrimLeft = TrimLeft,
            TrimRight = TrimRight,
            DiscardLeftCount = DiscardLeftCount,
            DiscardRightCount = DiscardRightCount,
            MinLength = MinLength,
            MaxLength = MaxLength,
            PaddingDirection = PaddingDirection,
            PaddingChar = PaddingChar,
            ConditionalSuppression = ConditionalSuppression?.Clone(),
            DateTimeOffsetFieldId = DateTimeOffsetFieldId,
            PositionEdits = PositionEdits?.Select(p => p.Clone()).ToList()
        };
    }

    /// <summary>REQ-DES-09: per-substring value constraint / formatting (ADR-0003, extended in T2.7-RC3 and T2.7-P2).</summary>
    public sealed class SegmentDataType
    {
        public const int MaxDecimalPlaces = 10;

        public SegmentValueType ValueType { get; set; } = SegmentValueType.Text;
        /// <summary>Legacy v2 character filter (still honored on read; new edits store under SegmentTransform.CharacterFilter).</summary>
        public SegmentCharacterFilter CharacterFilter { get; set; } = SegmentCharacterFilter.All;
        public int DecimalPlaces { get; set; }
        public bool UseThousandsSeparator { get; set; }

        // RC3 Number options
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool SuppressLeadingZero { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public NegativeNumberFormat NegativeFormat { get; set; } = NegativeNumberFormat.Minus;

        // RC3 Date / Time options
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public DateTimeSourceMode DateTimeSource { get; set; } = DateTimeSourceMode.SystemClock;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? DateTimeFormat { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public DateTimeTimeZoneMode TimeZone { get; set; } = DateTimeTimeZoneMode.Local;

        // T2.7-P2 Character template / Custom character set / Input mask
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CharacterTemplate { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CustomCharacterSet { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? InputMask { get; set; }

        [JsonIgnore]
        public bool UsesRc3Features =>
            ValueType == SegmentValueType.Date ||
            ValueType == SegmentValueType.Time ||
            SuppressLeadingZero ||
            NegativeFormat != NegativeNumberFormat.Minus ||
            DateTimeSource != DateTimeSourceMode.SystemClock ||
            !string.IsNullOrEmpty(DateTimeFormat) ||
            TimeZone != DateTimeTimeZoneMode.Local;

        [JsonIgnore]
        public bool UsesP2Features =>
            !string.IsNullOrEmpty(CharacterTemplate) ||
            CustomCharacterSet != null ||
            !string.IsNullOrEmpty(InputMask);

        [JsonIgnore]
        public bool IsDefault =>
            ValueType == SegmentValueType.Text &&
            CharacterFilter == SegmentCharacterFilter.All &&
            !UsesRc3Features &&
            !UsesP2Features;

        public SegmentDataType Clone() => new SegmentDataType
        {
            ValueType = ValueType,
            CharacterFilter = CharacterFilter,
            DecimalPlaces = DecimalPlaces,
            UseThousandsSeparator = UseThousandsSeparator,
            SuppressLeadingZero = SuppressLeadingZero,
            NegativeFormat = NegativeFormat,
            DateTimeSource = DateTimeSource,
            DateTimeFormat = DateTimeFormat,
            TimeZone = TimeZone,
            CharacterTemplate = CharacterTemplate,
            CustomCharacterSet = CustomCharacterSet,
            InputMask = InputMask
        };
    }

    public sealed class DataSegment
    {
        public bool IsFieldReference { get; set; }

        /// <summary>REQ-DES-07: when true, <see cref="Value"/> is the referenced element Id (takes precedence).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsObjectReference { get; set; }

        /// <summary>REQ-DES-11 (T2.13): when true, <see cref="Value"/> is the referenced global data source Id (requires schemaVersion=6).</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsGlobalDataSourceReference { get; set; }

        /// <summary>REQ-DES-11 (T2.13): optional read-only display name snapshot saved for missing-reference hints and recovery; never silently overrides Id resolution.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? GlobalDataSourceNameSnapshot { get; set; }

        public string Value { get; set; } = string.Empty;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SegmentTransform? Transform { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SegmentDataType? DataType { get; set; }

        /// <summary>Optional segment-level serial rule declaration; if specified, must match the referenced SerialNumber field's rule.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SerialRule? SerialRule { get; set; }

        private bool? _hriVisible;

        /// <summary>T2.8-P2: whether this substring is included in barcode HRI display (default true; omitted from JSON when true).</summary>
        [JsonIgnore]
        public bool HriVisible
        {
            get => _hriVisible ?? true;
            set => _hriVisible = value ? (bool?)null : false;
        }

        [JsonPropertyName("hriVisible")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? HriVisibleSerialized
        {
            get => _hriVisible;
            set => _hriVisible = value == true ? (bool?)null : value;
        }

        [JsonIgnore]
        public SegmentSourceKind Kind => IsObjectReference
            ? SegmentSourceKind.ObjectValue
            : (IsGlobalDataSourceReference
                ? SegmentSourceKind.GlobalDataSource
                : (IsFieldReference ? SegmentSourceKind.FieldReference : SegmentSourceKind.FixedText));

        /// <summary>True when this segment uses any schema v5 (T2.7-P2 / T2.8-P2) capability.</summary>
        [JsonIgnore]
        public bool UsesP2Features =>
            !HriVisible ||
            (Transform != null && Transform.UsesP2Features) ||
            (DataType != null && DataType.UsesP2Features) ||
            (SerialRule != null && SerialRule.UsesP2Features);

        /// <summary>True when this segment uses any schema v3 (T2.7-RC3) capability.</summary>
        [JsonIgnore]
        public bool UsesRc3Features =>
            (Transform != null && Transform.UsesRc3Features) ||
            (DataType != null && DataType.UsesRc3Features) ||
            (SerialRule != null && SerialRule.UsesRc3Features);

        /// <summary>True when this segment uses any schema v2 capability (ADR-0003).</summary>
        [JsonIgnore]
        public bool UsesExtendedFeatures =>
            IsObjectReference ||
            (Transform != null && !Transform.IsEmpty) ||
            (DataType != null && !DataType.IsDefault) ||
            SerialRule != null;

        public static DataSegment Fixed(string text) => new DataSegment { IsFieldReference = false, Value = text };
        public static DataSegment Field(string fieldId) => new DataSegment { IsFieldReference = true, Value = fieldId };
        public static DataSegment ObjectRef(string elementId) => new DataSegment { IsObjectReference = true, Value = elementId };
        public static DataSegment GlobalDataSource(string globalId, string? nameSnapshot = null) => new DataSegment
        {
            IsGlobalDataSourceReference = true,
            Value = globalId ?? string.Empty,
            GlobalDataSourceNameSnapshot = string.IsNullOrWhiteSpace(nameSnapshot) ? null : nameSnapshot
        };

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public SegmentStyleOverride? StyleOverride { get; set; }

        public DataSegment Clone() => new DataSegment
        {
            IsFieldReference = IsFieldReference,
            IsObjectReference = IsObjectReference,
            IsGlobalDataSourceReference = IsGlobalDataSourceReference,
            GlobalDataSourceNameSnapshot = GlobalDataSourceNameSnapshot,
            Value = Value,
            Transform = Transform?.Clone(),
            DataType = DataType?.Clone(),
            SerialRule = SerialRule?.Clone(),
            HriVisible = HriVisible,
            StyleOverride = StyleOverride?.Clone()
        };
    }

    [JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
    [JsonDerivedType(typeof(TextElement), "text")]
    [JsonDerivedType(typeof(BarcodeElement), "barcode")]
    [JsonDerivedType(typeof(ImageElement), "image")]
    [JsonDerivedType(typeof(LineElement), "line")]
    [JsonDerivedType(typeof(RectElement), "rect")]
    [JsonDerivedType(typeof(TableElement), "table")]
    public abstract class LabelElement
    {
        public string Id { get; set; } = Guid.NewGuid().ToString("N");

        /// <summary>Human-readable unique object name (e.g. "文本 1", "条码 1"), BarTender-style.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Name { get; set; }

        public double XMm { get; set; }
        public double YMm { get; set; }
        public double WidthMm { get; set; }
        public double HeightMm { get; set; }
        public RotationDegrees Rotation { get; set; } = RotationDegrees.Deg0;
        public int ZIndex { get; set; }

        /// <summary>REQ-DES-12 / ADR-0009: Optional owning layer ID. Null maps to the bottommost/default layer for v1-v10 compatibility.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? LayerId { get; set; }

        /// <summary>REQ-DES-14 (T2.28): 9-point layout anchor on unrotated box. Default TopLeft omitted in JSON.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ElementAnchorPoint AnchorPoint { get; set; } = ElementAnchorPoint.TopLeft;

        /// <summary>REQ-DES-16 (T2.28): Optional arbitrary clockwise rotation angle in [0, 360). Omitted for orthogonal 0/90/180/270.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? RotationAngleDeg { get; set; }

        [JsonIgnore]
        public bool UsesCanvasInteractionV13Features =>
            AnchorPoint != ElementAnchorPoint.TopLeft ||
            RotationAngleDeg.HasValue;
    }

    public sealed class TextElement : LabelElement
    {
        public const double DefaultFontScaleXPercent = 100.0;
        public const double MinFontScaleXPercent = 25.0;
        public const double MaxFontScaleXPercent = 400.0;
        public const double MinLetterSpacingMm = -5.0;
        public const double MaxLetterSpacingMm = 20.0;
        public const double DefaultAutoFitMinFontSizePt = 4.0;
        public const double DefaultAutoFitMinScaleXPercent = 25.0;

        public List<DataSegment> Segments { get; set; } = new List<DataSegment>();
        public string FontFamily { get; set; } = "Arial";
        public double FontSizePt { get; set; } = 9.0;
        public bool IsBold { get; set; }
        public bool IsItalic { get; set; }
        public TextAlignment Alignment { get; set; } = TextAlignment.Left;
        public double LineSpacing { get; set; } = 1.0;
        public bool WordWrap { get; set; } = true;

        // T2.22 P0: Font enhancements (default values omitted from JSON so v1-v9 payloads stay unchanged)
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsUnderline { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsStrikethrough { get; set; }

        private double? _fontScaleXPercent;

        [JsonIgnore]
        public double FontScaleXPercent
        {
            get => _fontScaleXPercent ?? DefaultFontScaleXPercent;
            set => _fontScaleXPercent = (!double.IsNaN(value) && !double.IsInfinity(value) && Math.Abs(value - DefaultFontScaleXPercent) <= 1e-9)
                ? (double?)null
                : value;
        }

        [JsonPropertyName("fontScaleXPercent")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? FontScaleXPercentSerialized
        {
            get => _fontScaleXPercent;
            set => _fontScaleXPercent = (value.HasValue && !double.IsNaN(value.Value) && !double.IsInfinity(value.Value) && Math.Abs(value.Value - DefaultFontScaleXPercent) <= 1e-9)
                ? (double?)null
                : value;
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double LetterSpacingMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool InvertColors { get; set; }

        // T2.22 P0: Text format & Auto Fit
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public TextVerticalAlignment VerticalAlignment { get; set; } = TextVerticalAlignment.Top;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public TextAutoFitMode AutoFitMode { get; set; } = TextAutoFitMode.None;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? AutoFitMinFontSizePt { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? AutoFitMinScaleXPercent { get; set; }

        // T2.22 P0: 1bpp Border (aligned with BarcodeElement)
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool BorderEnabled { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double BorderWidthMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ShapeDashStyle BorderDashStyle { get; set; } = ShapeDashStyle.Solid;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double BorderCornerRadiusMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double BorderPaddingMm { get; set; }

        /// <summary>True when this text element uses any T2.22 P0 capability (triggers schema v10).</summary>
        [JsonIgnore]
        public bool UsesTextFormattingP0Features =>
            IsUnderline ||
            IsStrikethrough ||
            _fontScaleXPercent.HasValue ||
            double.IsNaN(LetterSpacingMm) || double.IsInfinity(LetterSpacingMm) || Math.Abs(LetterSpacingMm) > 1e-9 ||
            InvertColors ||
            VerticalAlignment != TextVerticalAlignment.Top ||
            AutoFitMode != TextAutoFitMode.None ||
            AutoFitMinFontSizePt.HasValue ||
            AutoFitMinScaleXPercent.HasValue ||
            BorderEnabled ||
            double.IsNaN(BorderWidthMm) || double.IsInfinity(BorderWidthMm) || Math.Abs(BorderWidthMm) > 1e-9 ||
            BorderDashStyle != ShapeDashStyle.Solid ||
            double.IsNaN(BorderCornerRadiusMm) || double.IsInfinity(BorderCornerRadiusMm) || Math.Abs(BorderCornerRadiusMm) > 1e-9 ||
            double.IsNaN(BorderPaddingMm) || double.IsInfinity(BorderPaddingMm) || Math.Abs(BorderPaddingMm) > 1e-9;

        // T2.29 Typography v14 enhancements (REQ-DES-17/19/20, default omitted in JSON)
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double FirstLineIndentMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double LeftIndentMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double RightIndentMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double ParagraphSpacingMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public TextOverflowStrategy OverflowStrategy { get; set; } = TextOverflowStrategy.Error;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsVerticalText { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool RichTextEnabled { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ArcTextOptions? ArcText { get; set; }

        /// <summary>True when this text element uses any T2.29 v14 capability (triggers schema v14).</summary>
        [JsonIgnore]
        public bool UsesTypographyV14Features =>
            Alignment == TextAlignment.Justify ||
            double.IsNaN(FirstLineIndentMm) || double.IsInfinity(FirstLineIndentMm) || Math.Abs(FirstLineIndentMm) > 1e-9 ||
            double.IsNaN(LeftIndentMm) || double.IsInfinity(LeftIndentMm) || Math.Abs(LeftIndentMm) > 1e-9 ||
            double.IsNaN(RightIndentMm) || double.IsInfinity(RightIndentMm) || Math.Abs(RightIndentMm) > 1e-9 ||
            double.IsNaN(ParagraphSpacingMm) || double.IsInfinity(ParagraphSpacingMm) || Math.Abs(ParagraphSpacingMm) > 1e-9 ||
            OverflowStrategy != TextOverflowStrategy.Error ||
            IsVerticalText ||
            RichTextEnabled ||
            ArcText != null ||
            (Segments != null && Segments.Exists(s => s?.StyleOverride != null && s.StyleOverride.HasAnyOverride));
    }

    public sealed class BarcodeElement : LabelElement
    {
        public BarcodeSymbology Symbology { get; set; } = BarcodeSymbology.Code128;
        public List<DataSegment> Segments { get; set; } = new List<DataSegment>();
        public bool ShowHumanReadableText { get; set; } = true;
        public HriPosition HriPosition { get; set; } = HriPosition.Bottom;
        public double HriFontSizePt { get; set; } = 8.0;
        public string HriFontFamily { get; set; } = "Arial";

        // T2.8 BarTender 2016 alignment: Dimension (X) & aspect ratio (ADR-0004)
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? XDimensionMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? WideToNarrowRatio { get; set; }

        // QR Code options
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? QrVersion { get; set; }

        private int? _qrModel;

        [JsonIgnore]
        public int QrModel
        {
            get => _qrModel ?? 2;
            set => _qrModel = value == 2 ? (int?)null : value;
        }

        [JsonPropertyName("qrModel")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? QrModelSerialized
        {
            get => _qrModel;
            set => _qrModel = value == 2 ? (int?)null : value;
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? QrMaskPattern { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public QrStartMode QrStartMode { get; set; } = QrStartMode.Auto;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public QrErrorCorrectionLevel QrErrorCorrection { get; set; } = QrErrorCorrectionLevel.M;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public BarcodeTextEncoding TextEncoding { get; set; } = BarcodeTextEncoding.Utf8;

        // Data Matrix / GS1 DataMatrix options
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public DataMatrixShapeMode DataMatrixShape { get; set; } = DataMatrixShapeMode.AutoSquare;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? DataMatrixFixedWidth { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? DataMatrixFixedHeight { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public DataMatrixPrefixMode DataMatrixPrefix { get; set; } = DataMatrixPrefixMode.None;

        // PDF417 options
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Pdf417ErrorCorrectionLevel { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Pdf417Columns { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Pdf417Rows { get; set; }

        private int? _pdf417RowHeightMultiplier;

        [JsonIgnore]
        public int Pdf417RowHeightMultiplier
        {
            get => _pdf417RowHeightMultiplier ?? 3;
            set => _pdf417RowHeightMultiplier = value == 3 ? (int?)null : value;
        }

        [JsonPropertyName("pdf417RowHeightMultiplier")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Pdf417RowHeightMultiplierSerialized
        {
            get => _pdf417RowHeightMultiplier;
            set => _pdf417RowHeightMultiplier = value == 3 ? (int?)null : value;
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Pdf417Compact { get; set; }

        // 1D options
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Code128CodeSetMode Code128CodeSet { get; set; } = Code128CodeSetMode.Auto;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Code39FullAscii { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Code39IncludeCheckDigit { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public Itf14BearerBarMode Itf14BearerBar { get; set; } = Itf14BearerBarMode.None;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool EanUpcExtendGuardBars { get; set; }

        // T2.27 extended barcode options (ADR-0004; default values omitted from JSON so v1-v11 payloads stay unchanged)
        private int? _aztecErrorCorrectionPercent;

        [JsonIgnore]
        public int AztecErrorCorrectionPercent
        {
            get => _aztecErrorCorrectionPercent ?? 23;
            set => _aztecErrorCorrectionPercent = value == 23 ? (int?)null : value;
        }

        [JsonPropertyName("aztecErrorCorrectionPercent")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? AztecErrorCorrectionPercentSerialized
        {
            get => _aztecErrorCorrectionPercent;
            set => _aztecErrorCorrectionPercent = value == 23 ? (int?)null : value;
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? AztecLayers { get; set; }

        private string? _codabarStartChar;

        [JsonIgnore]
        public char CodabarStartChar
        {
            get => string.IsNullOrEmpty(_codabarStartChar) ? 'A' : _codabarStartChar![0];
            set
            {
                var upper = char.ToUpperInvariant(value);
                _codabarStartChar = upper == 'A' ? null : upper.ToString();
            }
        }

        [JsonPropertyName("codabarStartChar")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CodabarStartCharSerialized
        {
            get => _codabarStartChar;
            set
            {
                if (string.IsNullOrEmpty(value))
                {
                    _codabarStartChar = null;
                }
                else
                {
                    var normalized = value!.Trim();
                    _codabarStartChar = normalized.Length == 1 && char.ToUpperInvariant(normalized[0]) == 'A'
                        ? null
                        : normalized.ToUpperInvariant();
                }
            }
        }

        private string? _codabarStopChar;

        [JsonIgnore]
        public char CodabarStopChar
        {
            get => string.IsNullOrEmpty(_codabarStopChar) ? 'A' : _codabarStopChar![0];
            set
            {
                var upper = char.ToUpperInvariant(value);
                _codabarStopChar = upper == 'A' ? null : upper.ToString();
            }
        }

        [JsonPropertyName("codabarStopChar")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? CodabarStopCharSerialized
        {
            get => _codabarStopChar;
            set
            {
                if (string.IsNullOrEmpty(value))
                {
                    _codabarStopChar = null;
                }
                else
                {
                    var normalized = value!.Trim();
                    _codabarStopChar = normalized.Length == 1 && char.ToUpperInvariant(normalized[0]) == 'A'
                        ? null
                        : normalized.ToUpperInvariant();
                }
            }
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool ItfIncludeCheckDigit { get; set; }

        // HRI extensions
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public BarcodeHriAlignment HriAlignment { get; set; } = BarcodeHriAlignment.Center;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double HriOffsetXMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double HriOffsetYMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool HriIsBold { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool HriIsItalic { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool HriHideCheckDigit { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool HriShowStartStop { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool HriGs1Parentheses { get; set; }

        // T2.8-P2 enhancements (ADR-0004; default values omitted from JSON so v1-v4 payloads stay unchanged)
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool InvertColors { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int BarWidthReductionDots { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool BorderEnabled { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double BorderWidthMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ShapeDashStyle BorderDashStyle { get; set; } = ShapeDashStyle.Solid;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double BorderCornerRadiusMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double BorderPaddingMm { get; set; }

        internal BarcodeElement ShallowCloneWithSegments(List<DataSegment> segments)
        {
            var copy = (BarcodeElement)MemberwiseClone();
            copy.Segments = segments;
            return copy;
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public BarcodePrintMethod PrintMethod { get; set; } = BarcodePrintMethod.Raster1Bpp;

        public static bool Is2DSymbology(BarcodeSymbology symbology) =>
            symbology == BarcodeSymbology.QrCode ||
            symbology == BarcodeSymbology.Gs1QrCode ||
            symbology == BarcodeSymbology.Aztec ||
            symbology == BarcodeSymbology.DataMatrix ||
            symbology == BarcodeSymbology.Gs1DataMatrix ||
            symbology == BarcodeSymbology.Pdf417;

        public static bool IsExtendedBarcodeSymbology(BarcodeSymbology symbology) =>
            symbology == BarcodeSymbology.Gs1QrCode ||
            symbology == BarcodeSymbology.Aztec ||
            symbology == BarcodeSymbology.Interleaved2Of5 ||
            symbology == BarcodeSymbology.Code93 ||
            symbology == BarcodeSymbology.Codabar ||
            symbology == BarcodeSymbology.Msi ||
            symbology == BarcodeSymbology.Plessey;

        public static BarcodeTextEncoding GetDefaultNewTextEncoding(BarcodeSymbology symbology) =>
            Is2DSymbology(symbology) ? BarcodeTextEncoding.Iso8859_1 : BarcodeTextEncoding.Utf8;

        public static BarcodeElement CreateNew(BarcodeSymbology symbology)
        {
            var is2D = Is2DSymbology(symbology);
            return new BarcodeElement
            {
                Symbology = symbology,
                ShowHumanReadableText = !is2D,
                TextEncoding = GetDefaultNewTextEncoding(symbology),
                DataMatrixPrefix = symbology == BarcodeSymbology.Gs1DataMatrix
                    ? DataMatrixPrefixMode.Gs1Fnc1
                    : DataMatrixPrefixMode.None,
                HriGs1Parentheses = symbology == BarcodeSymbology.Gs1_128 ||
                    symbology == BarcodeSymbology.Gs1DataMatrix ||
                    symbology == BarcodeSymbology.Gs1QrCode
            };
        }

        [JsonIgnore]
        public bool UsesBtBarcodeFeatures =>
            XDimensionMm.HasValue ||
            WideToNarrowRatio.HasValue ||
            QrVersion.HasValue ||
            QrModel != 2 ||
            QrMaskPattern.HasValue ||
            QrStartMode != QrStartMode.Auto ||
            QrErrorCorrection != QrErrorCorrectionLevel.M ||
            TextEncoding != BarcodeTextEncoding.Utf8 ||
            DataMatrixShape != DataMatrixShapeMode.AutoSquare ||
            DataMatrixFixedWidth.HasValue ||
            DataMatrixFixedHeight.HasValue ||
            DataMatrixPrefix != DataMatrixPrefixMode.None ||
            Pdf417ErrorCorrectionLevel.HasValue ||
            Pdf417Columns.HasValue ||
            Pdf417Rows.HasValue ||
            Pdf417RowHeightMultiplier != 3 ||
            Pdf417Compact ||
            Code128CodeSet != Code128CodeSetMode.Auto ||
            Code39FullAscii ||
            Code39IncludeCheckDigit ||
            Itf14BearerBar != Itf14BearerBarMode.None ||
            EanUpcExtendGuardBars ||
            HriAlignment != BarcodeHriAlignment.Center ||
            Math.Abs(HriOffsetXMm) > 1e-9 ||
            Math.Abs(HriOffsetYMm) > 1e-9 ||
            HriIsBold ||
            HriIsItalic ||
            HriHideCheckDigit ||
            HriShowStartStop ||
            HriGs1Parentheses;

        /// <summary>True when this barcode uses any T2.8-P2 capability (triggers schema v5 per ADR-0004).</summary>
        [JsonIgnore]
        public bool UsesBarcodeP2Features =>
            InvertColors ||
            BarWidthReductionDots != 0 ||
            BorderEnabled ||
            double.IsNaN(BorderWidthMm) || Math.Abs(BorderWidthMm) > 1e-9 ||
            BorderDashStyle != ShapeDashStyle.Solid ||
            double.IsNaN(BorderCornerRadiusMm) || Math.Abs(BorderCornerRadiusMm) > 1e-9 ||
            double.IsNaN(BorderPaddingMm) || Math.Abs(BorderPaddingMm) > 1e-9 ||
            PrintMethod != BarcodePrintMethod.Raster1Bpp ||
            (Segments != null && Segments.Any(s => s != null && !s.HriVisible));

        /// <summary>True when this barcode uses any T2.27 extended symbology or option (triggers schema v12 per ADR-0004).</summary>
        [JsonIgnore]
        public bool UsesExtendedBarcodeFeatures =>
            IsExtendedBarcodeSymbology(Symbology) ||
            AztecErrorCorrectionPercent != 23 ||
            AztecLayers.HasValue ||
            !string.IsNullOrEmpty(_codabarStartChar) ||
            !string.IsNullOrEmpty(_codabarStopChar) ||
            ItfIncludeCheckDigit;
    }

    public sealed class ImageElement : LabelElement
    {
        public string AssetFileName { get; set; } = string.Empty;
        public bool KeepAspectRatio { get; set; } = true;
    }

    public enum LineOrientation
    {
        Horizontal = 0,
        Vertical = 1,
        DiagonalTopLeftToBottomRight = 2,
        DiagonalBottomLeftToTopRight = 3
    }

    public sealed class LineElement : LabelElement
    {
        public double StrokeThicknessMm { get; set; } = 0.2;
        public bool IsHorizontal { get; set; } = true;

        private LineOrientation? _orientation;

        /// <summary>
        /// T2.16: Optional explicit line orientation. Null falls back to <see cref="IsHorizontal"/> so legacy horizontal/vertical lines remain v1-compatible.
        /// Diagonal orientations require .albl schemaVersion >= 7.
        /// Setting Horizontal/Vertical keeps <see cref="IsHorizontal"/> synchronized so older readers never diverge.
        /// </summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public LineOrientation? Orientation
        {
            get => _orientation;
            set
            {
                _orientation = value;
                if (value == LineOrientation.Horizontal)
                {
                    IsHorizontal = true;
                }
                else if (value == LineOrientation.Vertical)
                {
                    IsHorizontal = false;
                }
            }
        }

        [JsonIgnore]
        public LineOrientation EffectiveOrientation =>
            Orientation ?? (IsHorizontal ? LineOrientation.Horizontal : LineOrientation.Vertical);

        [JsonIgnore]
        public bool UsesDiagonalLineFeatures =>
            EffectiveOrientation == LineOrientation.DiagonalTopLeftToBottomRight ||
            EffectiveOrientation == LineOrientation.DiagonalBottomLeftToTopRight;

        /// <summary>
        /// Sets the line orientation while keeping legacy horizontal/vertical serialization minimal (Orientation = null).
        /// </summary>
        public void SetOrientation(LineOrientation orientation)
        {
            switch (orientation)
            {
                case LineOrientation.Horizontal:
                    IsHorizontal = true;
                    Orientation = null;
                    break;
                case LineOrientation.Vertical:
                    IsHorizontal = false;
                    Orientation = null;
                    break;
                case LineOrientation.DiagonalTopLeftToBottomRight:
                case LineOrientation.DiagonalBottomLeftToTopRight:
                    IsHorizontal = false;
                    Orientation = orientation;
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(orientation), orientation, "Unsupported line orientation.");
            }
        }

        /// <summary>
        /// Returns the visual start and end points in template mm coordinates (accounting for element Rotation).
        /// </summary>
        public (double StartXMm, double StartYMm, double EndXMm, double EndYMm) GetVisualEndpointsMm()
        {
            var effective = GetVisualEffectiveOrientation();
            switch (effective)
            {
                case LineOrientation.Horizontal:
                {
                    var cy = YMm + HeightMm / 2.0;
                    return (XMm, cy, XMm + WidthMm, cy);
                }
                case LineOrientation.Vertical:
                {
                    var cx = XMm + WidthMm / 2.0;
                    return (cx, YMm, cx, YMm + HeightMm);
                }
                case LineOrientation.DiagonalTopLeftToBottomRight:
                    return (XMm, YMm, XMm + WidthMm, YMm + HeightMm);
                case LineOrientation.DiagonalBottomLeftToTopRight:
                    return (XMm, YMm + HeightMm, XMm + WidthMm, YMm);
                default:
                {
                    var cy = YMm + HeightMm / 2.0;
                    return (XMm, cy, XMm + WidthMm, cy);
                }
            }
        }

        /// <summary>
        /// Effective visual orientation inside the element's outer (XMm, YMm, WidthMm, HeightMm) bounding box after applying Rotation (0/90/180/270).
        /// </summary>
        public LineOrientation GetVisualEffectiveOrientation()
        {
            var quarterTurns = (((int)Rotation / 90) % 4 + 4) % 4;
            var baseOrientation = EffectiveOrientation;
            if (quarterTurns % 2 == 0)
            {
                return baseOrientation;
            }

            return baseOrientation switch
            {
                LineOrientation.Horizontal => LineOrientation.Vertical,
                LineOrientation.Vertical => LineOrientation.Horizontal,
                LineOrientation.DiagonalTopLeftToBottomRight => LineOrientation.DiagonalBottomLeftToTopRight,
                LineOrientation.DiagonalBottomLeftToTopRight => LineOrientation.DiagonalTopLeftToBottomRight,
                _ => baseOrientation
            };
        }
    }

    public enum ShapeKind
    {
        Rectangle = 0,
        RoundedRectangle = 1,
        ChamferedRectangle = 2,
        Ellipse = 3,
        Ring = 4,
        IsoscelesTriangle = 5,
        RightTriangle = 6,
        Trapezoid = 7,
        Parallelogram = 8,
        Cross = 9,
        Prohibition = 10,
        CornerBrackets = 11,
        LineArrow = 12,
        BlockArrow = 13,
        Arc = 14,
        Diamond = 15,
        RegularPolygon = 16,
        Star = 17
    }

    public enum ShapeDashStyle
    {
        Solid = 0,
        Dash = 1,
        Dot = 2,
        DashDot = 3
    }

    public enum ShapeArcClosure
    {
        Chord = 0,
        Pie = 1,
        Open = 2
    }

    public sealed class RectElement : LabelElement
    {
        public double StrokeThicknessMm { get; set; } = 0.2;
        public double CornerRadiusMm { get; set; } = 0.0;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ShapeKind ShapeKind { get; set; } = ShapeKind.Rectangle;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ShapeDashStyle DashStyle { get; set; } = ShapeDashStyle.Solid;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsFilled { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? InnerRatio { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? AdjustRatio1 { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? AdjustRatio2 { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? Sides { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? ArcStartAngleDeg { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? ArcSweepAngleDeg { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public ShapeArcClosure ArcClosure { get; set; } = ShapeArcClosure.Chord;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsDoubleArrow { get; set; }

        [JsonIgnore]
        public bool UsesExtendedShapeFeatures =>
            ShapeKind != ShapeKind.Rectangle ||
            DashStyle != ShapeDashStyle.Solid ||
            IsFilled ||
            InnerRatio.HasValue ||
            AdjustRatio1.HasValue ||
            AdjustRatio2.HasValue ||
            Sides.HasValue ||
            ArcStartAngleDeg.HasValue ||
            ArcSweepAngleDeg.HasValue ||
            ArcClosure != ShapeArcClosure.Chord ||
            IsDoubleArrow;

        public static bool ShapeSupportsFill(ShapeKind kind, ShapeArcClosure arcClosure = ShapeArcClosure.Chord) =>
            kind != ShapeKind.CornerBrackets &&
            kind != ShapeKind.LineArrow &&
            !(kind == ShapeKind.Arc && arcClosure == ShapeArcClosure.Open);
    }
}
