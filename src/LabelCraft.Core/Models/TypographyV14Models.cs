using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LabelCraft.Core.Models
{
    /// <summary>
    /// REQ-DES-17 (T2.29): Explicit text overflow handling strategy.
    /// Default is Error (0) preserving legacy TEXT_OVERFLOW fail-closed validation.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum TextOverflowStrategy
    {
        Error = 0,
        Clip = 1,
        Ellipsis = 2
    }

    /// <summary>
    /// REQ-DES-19 (T2.29): Rich-text per-segment vertical baseline shift.
    /// </summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum SegmentBaselineShift
    {
        Normal = 0,
        Superscript = 1,
        Subscript = 2
    }

    /// <summary>
    /// REQ-DES-19 (T2.29): Optional per-segment rich-text style override.
    /// Null fields inherit the parent TextElement style.
    /// </summary>
    public sealed class SegmentStyleOverride
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? FontFamily { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? FontSizePt { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsBold { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsItalic { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsUnderline { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public bool? IsStrikethrough { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public SegmentBaselineShift BaselineShift { get; set; } = SegmentBaselineShift.Normal;

        [JsonIgnore]
        public bool HasAnyOverride =>
            !string.IsNullOrWhiteSpace(FontFamily) ||
            FontSizePt.HasValue ||
            IsBold.HasValue ||
            IsItalic.HasValue ||
            IsUnderline.HasValue ||
            IsStrikethrough.HasValue ||
            BaselineShift != SegmentBaselineShift.Normal;

        public SegmentStyleOverride Clone() => new SegmentStyleOverride
        {
            FontFamily = FontFamily,
            FontSizePt = FontSizePt,
            IsBold = IsBold,
            IsItalic = IsItalic,
            IsUnderline = IsUnderline,
            IsStrikethrough = IsStrikethrough,
            BaselineShift = BaselineShift
        };
    }

    /// <summary>REQ-DES-20 (T2.29): Arc text sweep direction.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ArcTextDirection
    {
        Clockwise = 0,
        CounterClockwise = 1
    }

    /// <summary>REQ-DES-20 (T2.29): Arc text placement relative to circle circumference.</summary>
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum ArcTextPlacement
    {
        Outside = 0,
        Inside = 1
    }

    /// <summary>
    /// REQ-DES-20 (T2.29): Curved / arc text layout options.
    /// StartAngleDeg = 0° corresponds to 12 o'clock (top) increasing clockwise.
    /// </summary>
    public sealed class ArcTextOptions
    {
        public double RadiusMm { get; set; } = 15.0;
        public double StartAngleDeg { get; set; } = 0.0;
        public ArcTextDirection Direction { get; set; } = ArcTextDirection.Clockwise;
        public ArcTextPlacement Placement { get; set; } = ArcTextPlacement.Outside;

        public ArcTextOptions Clone() => new ArcTextOptions
        {
            RadiusMm = RadiusMm,
            StartAngleDeg = StartAngleDeg,
            Direction = Direction,
            Placement = Placement
        };
    }

    /// <summary>
    /// REQ-DES-18 (T2.29): Single cell inside a TableElement grid (supports merging, borders, invert, and data segments).
    /// </summary>
    public sealed class TableCell
    {
        public int Row { get; set; }
        public int Column { get; set; }
        public int RowSpan { get; set; } = 1;
        public int ColSpan { get; set; } = 1;

        public List<DataSegment> Segments { get; set; } = new List<DataSegment>();

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? FontFamily { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? FontSizePt { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsBold { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool IsItalic { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public TextAlignment Alignment { get; set; } = TextAlignment.Left;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public TextVerticalAlignment VerticalAlignment { get; set; } = TextVerticalAlignment.Center;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public double PaddingMm { get; set; } = 0.5;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool InvertColors { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public double? BorderWidthMm { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public ShapeDashStyle? BorderDashStyle { get; set; }
    }

    /// <summary>
    /// REQ-DES-18 (T2.29): Table / layout grid element for compliance labels and industrial nameplates.
    /// </summary>
    public sealed class TableElement : LabelElement
    {
        public List<double> ColumnWidthsMm { get; set; } = new List<double> { 20.0, 20.0 };
        public List<double> RowHeightsMm { get; set; } = new List<double> { 8.0, 8.0 };
        public double DefaultBorderWidthMm { get; set; } = 0.25;
        public ShapeDashStyle DefaultBorderDashStyle { get; set; } = ShapeDashStyle.Solid;
        public string DefaultFontFamily { get; set; } = "Arial";
        public double DefaultFontSizePt { get; set; } = 8.0;
        public List<TableCell> Cells { get; set; } = new List<TableCell>();
    }

    /// <summary>
    /// REQ-DES-17~20 (T2.29): Fail-closed validator for v14 typography and table elements.
    /// </summary>
    public static class TypographyV14Validator
    {
        public static List<(string? ElementId, string Message)> ValidateTemplate(LabelTemplate? template)
        {
            var issues = new List<(string? ElementId, string Message)>();
            if (template?.Elements == null) return issues;

            foreach (var el in template.Elements)
            {
                if (el is TextElement txt)
                {
                    ValidateTextV14(txt, issues);
                }
                else if (el is TableElement tbl)
                {
                    ValidateTableV14(tbl, issues);
                }
            }

            return issues;
        }

        private static void ValidateTextV14(TextElement txt, List<(string? ElementId, string Message)> issues)
        {
            var name = txt.Name ?? txt.Id;
            if (!Enum.IsDefined(typeof(TextAlignment), txt.Alignment))
            {
                issues.Add((txt.Id, $"文本「{name}」的水平对齐方式无效。"));
            }
            if (!Enum.IsDefined(typeof(TextOverflowStrategy), txt.OverflowStrategy))
            {
                issues.Add((txt.Id, $"文本「{name}」的溢出截断策略无效。"));
            }

            if (!CanvasGeometryHelper.IsFinite(txt.FirstLineIndentMm) || txt.FirstLineIndentMm < 0 ||
                !CanvasGeometryHelper.IsFinite(txt.LeftIndentMm) || txt.LeftIndentMm < 0 ||
                !CanvasGeometryHelper.IsFinite(txt.RightIndentMm) || txt.RightIndentMm < 0 ||
                !CanvasGeometryHelper.IsFinite(txt.ParagraphSpacingMm) || txt.ParagraphSpacingMm < 0)
            {
                issues.Add((txt.Id, $"文本「{name}」的段落缩进或段间距必须为非负有限数值。"));
            }
            else if (txt.LeftIndentMm + txt.RightIndentMm > 0 &&
                     txt.WidthMm - txt.LeftIndentMm - txt.RightIndentMm - (txt.BorderEnabled ? 2 * (txt.BorderWidthMm + txt.BorderPaddingMm) : 0) <= 0.1)
            {
                issues.Add((txt.Id, $"文本「{name}」的左右缩进过大，导致可用排版宽度不足。"));
            }

            if (txt.IsVerticalText && txt.ArcText != null)
            {
                issues.Add((txt.Id, $"文本「{name}」不支持同时启用东亚竖排与圆弧路径排版。"));
            }

            if (txt.ArcText != null)
            {
                if (!CanvasGeometryHelper.IsFinite(txt.ArcText.RadiusMm) || txt.ArcText.RadiusMm <= 0)
                {
                    issues.Add((txt.Id, $"文本「{name}」的圆弧半径必须为大于 0 的有限数值。"));
                }
                if (!CanvasGeometryHelper.IsFinite(txt.ArcText.StartAngleDeg))
                {
                    issues.Add((txt.Id, $"文本「{name}」的圆弧起始角必须为有限数值。"));
                }
                if (!Enum.IsDefined(typeof(ArcTextDirection), txt.ArcText.Direction) ||
                    !Enum.IsDefined(typeof(ArcTextPlacement), txt.ArcText.Placement))
                {
                    issues.Add((txt.Id, $"文本「{name}」的圆弧方向或内外弧配置无效。"));
                }
            }

            if (txt.Segments != null)
            {
                foreach (var seg in txt.Segments)
                {
                    if (seg?.StyleOverride == null) continue;
                    var ov = seg.StyleOverride;
                    if (ov.FontSizePt.HasValue && (!CanvasGeometryHelper.IsFinite(ov.FontSizePt.Value) || ov.FontSizePt.Value <= 0))
                    {
                        issues.Add((txt.Id, $"文本「{name}」富文本段字号覆写必须为大于 0 的有限数值。"));
                    }
                    if (!Enum.IsDefined(typeof(SegmentBaselineShift), ov.BaselineShift))
                    {
                        issues.Add((txt.Id, $"文本「{name}」富文本段上下标设置无效。"));
                    }
                }
            }
        }

        private static void ValidateTableV14(TableElement tbl, List<(string? ElementId, string Message)> issues)
        {
            var name = tbl.Name ?? tbl.Id;
            if (tbl.ColumnWidthsMm == null || tbl.ColumnWidthsMm.Count == 0 ||
                tbl.RowHeightsMm == null || tbl.RowHeightsMm.Count == 0)
            {
                issues.Add((tbl.Id, $"表格「{name}」必须至少包含 1 行 1 列。"));
                return;
            }

            foreach (var cw in tbl.ColumnWidthsMm)
            {
                if (!CanvasGeometryHelper.IsFinite(cw) || cw <= 0)
                {
                    issues.Add((tbl.Id, $"表格「{name}」的列宽必须为大于 0 的有限数值。"));
                    return;
                }
            }

            foreach (var rh in tbl.RowHeightsMm)
            {
                if (!CanvasGeometryHelper.IsFinite(rh) || rh <= 0)
                {
                    issues.Add((tbl.Id, $"表格「{name}」的行高必须为大于 0 的有限数值。"));
                    return;
                }
            }

            if (!CanvasGeometryHelper.IsFinite(tbl.DefaultBorderWidthMm) || tbl.DefaultBorderWidthMm < 0 ||
                !CanvasGeometryHelper.IsFinite(tbl.DefaultFontSizePt) || tbl.DefaultFontSizePt <= 0 ||
                !Enum.IsDefined(typeof(ShapeDashStyle), tbl.DefaultBorderDashStyle))
            {
                issues.Add((tbl.Id, $"表格「{name}」的默认边框或字体参数无效。"));
                return;
            }

            var rows = tbl.RowHeightsMm.Count;
            var cols = tbl.ColumnWidthsMm.Count;
            var occupied = new bool[rows, cols];

            if (tbl.Cells == null) return;
            foreach (var cell in tbl.Cells)
            {
                if (cell == null)
                {
                    issues.Add((tbl.Id, $"表格「{name}」包含空的单元格定义。"));
                    continue;
                }
                if (cell.Row < 0 || cell.Column < 0 || cell.RowSpan <= 0 || cell.ColSpan <= 0 ||
                    cell.Row + cell.RowSpan > rows || cell.Column + cell.ColSpan > cols)
                {
                    issues.Add((tbl.Id, $"表格「{name}」单元格 ({cell.Row},{cell.Column}) 跨度越界。"));
                    continue;
                }
                if (!CanvasGeometryHelper.IsFinite(cell.PaddingMm) || cell.PaddingMm < 0 ||
                    (cell.BorderWidthMm.HasValue && (!CanvasGeometryHelper.IsFinite(cell.BorderWidthMm.Value) || cell.BorderWidthMm.Value < 0)) ||
                    (cell.FontSizePt.HasValue && (!CanvasGeometryHelper.IsFinite(cell.FontSizePt.Value) || cell.FontSizePt.Value <= 0)))
                {
                    issues.Add((tbl.Id, $"表格「{name}」单元格 ({cell.Row},{cell.Column}) 内边距、边框或字号无效。"));
                    continue;
                }

                for (var r = cell.Row; r < cell.Row + cell.RowSpan; r++)
                {
                    for (var c = cell.Column; c < cell.Column + cell.ColSpan; c++)
                    {
                        if (occupied[r, c])
                        {
                            issues.Add((tbl.Id, $"表格「{name}」存在重叠的合并单元格（位于行 {r} 列 {c}）。"));
                            return;
                        }
                        occupied[r, c] = true;
                    }
                }
            }
        }
    }
}
