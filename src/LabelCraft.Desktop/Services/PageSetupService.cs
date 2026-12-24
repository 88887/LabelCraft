using System;
using System.Globalization;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;

namespace LabelCraft.Desktop.Services
{
    public enum DriverPaperCheckState
    {
        NoPrinterSelected = 0,
        PrinterUnavailable = 1,
        PaperSizeUnavailable = 2,
        PaperSizeMismatch = 3,
        Matched = 4,
        NativeDirectPrint = 5,
        DriverPaperLarger = 6
    }

    public enum DriverPaperVisualLevel
    {
        Ok = 0,
        Info = 1,
        Warning = 2,
        Error = 3
    }

    public sealed record PageSetupValidationResult(
        bool IsValid,
        PageSetup? Page,
        PrintOffset? Offset,
        string? ErrorMessage);

    public enum PageSetupFocusTarget
    {
        None = 0,
        LabelWidth = 1,
        LabelHeight = 2,
        PaperWidth = 3,
        PaperHeight = 4,
        MarginTop = 5,
        MarginBottom = 6,
        MarginLeft = 7,
        MarginRight = 8,
        ColumnGap = 9,
        RowGap = 10,
        OffsetX = 11,
        OffsetY = 12
    }

    public sealed record SchematicRulerDescriptor(
        PageSetupFocusTarget Target,
        string LabelText,
        double ValueMm,
        bool IsEffective,
        string HintText);

    public sealed record DriverPaperCheckResult(
        DriverPaperCheckState State,
        bool CanSubmit,
        string PrinterHeaderText,
        string StatusText,
        string GuidanceText,
        double ExpectedTotalRowWidthMm,
        double ExpectedHeightMm);

    public static class PageSetupService
    {
        public static PageSetupValidationResult ValidateAndParse(
            string? widthText,
            string? heightText,
            string? columnsText,
            string? columnGapText,
            string? rowGapText,
            string? offsetXText,
            string? offsetYText)
        {
            return ValidateAndParse(
                widthText,
                heightText,
                columnsText,
                columnGapText,
                rowGapText,
                offsetXText,
                offsetYText,
                "0",
                "0",
                "0",
                "0");
        }

        public static PageSetupValidationResult ValidateAndParse(
            string? widthText,
            string? heightText,
            string? columnsText,
            string? columnGapText,
            string? rowGapText,
            string? offsetXText,
            string? offsetYText,
            string? marginLeftText,
            string? marginRightText,
            string? marginTopText,
            string? marginBottomText)
        {
            return ValidateAndParseWithMode(
                manualTemplateSize: true,
                labelWidthText: widthText,
                labelHeightText: heightText,
                paperWidthText: null,
                paperHeightText: null,
                columnsText: columnsText,
                columnGapText: columnGapText,
                rowGapText: rowGapText,
                offsetXText: offsetXText,
                offsetYText: offsetYText,
                marginLeftText: marginLeftText,
                marginRightText: marginRightText,
                marginTopText: marginTopText,
                marginBottomText: marginBottomText);
        }

        public static PageSetupValidationResult ValidateAndParseWithMode(
            bool manualTemplateSize,
            string? labelWidthText,
            string? labelHeightText,
            string? paperWidthText,
            string? paperHeightText,
            string? columnsText,
            string? columnGapText,
            string? rowGapText,
            string? offsetXText,
            string? offsetYText,
            string? marginLeftText,
            string? marginRightText,
            string? marginTopText,
            string? marginBottomText)
        {
            return ValidateAndParseWithMode(
                manualTemplateSize,
                labelWidthText,
                labelHeightText,
                paperWidthText,
                paperHeightText,
                rowsText: "1",
                columnsText: columnsText,
                columnGapText: columnGapText,
                rowGapText: rowGapText,
                offsetXText: offsetXText,
                offsetYText: offsetYText,
                marginLeftText: marginLeftText,
                marginRightText: marginRightText,
                marginTopText: marginTopText,
                marginBottomText: marginBottomText,
                orientation: PageOrientation.Portrait,
                labelShape: LabelPageShape.Rectangle,
                cornerRadiusText: "0",
                printOrder: PagePrintOrder.TopLeftHorizontal);
        }

        public static PageSetupValidationResult ValidateAndParseWithMode(
            bool manualTemplateSize,
            string? labelWidthText,
            string? labelHeightText,
            string? paperWidthText,
            string? paperHeightText,
            string? rowsText,
            string? columnsText,
            string? columnGapText,
            string? rowGapText,
            string? offsetXText,
            string? offsetYText,
            string? marginLeftText,
            string? marginRightText,
            string? marginTopText,
            string? marginBottomText,
            PageOrientation orientation,
            LabelPageShape labelShape,
            string? cornerRadiusText,
            PagePrintOrder printOrder)
        {
            if (!TryParseStrictPositiveInt(rowsText, out var rows))
            {
                return Invalid("行数必须为大于或等于 1 的整数。");
            }

            if (!TryParseStrictPositiveInt(columnsText, out var columns))
            {
                return Invalid("列数必须为大于或等于 1 的整数。");
            }

            if (!TryParseFiniteDoubleOrZero(columnGapText, out var colGap) || colGap < 0)
            {
                return Invalid("列间距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDoubleOrZero(rowGapText, out var rowGap) || rowGap < 0)
            {
                return Invalid("行间距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDoubleOrZero(marginLeftText, out var marginLeft) || marginLeft < 0)
            {
                return Invalid("左边距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDoubleOrZero(marginRightText, out var marginRight) || marginRight < 0)
            {
                return Invalid("右边距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDoubleOrZero(marginTopText, out var marginTop) || marginTop < 0)
            {
                return Invalid("上边距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDoubleOrZero(marginBottomText, out var marginBottom) || marginBottom < 0)
            {
                return Invalid("下边距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDoubleOrZero(offsetXText, out var offsetX))
            {
                return Invalid("水平打印偏移 X 必须为有效数值（可正可负，单位 mm）。");
            }

            if (!TryParseFiniteDoubleOrZero(offsetYText, out var offsetY))
            {
                return Invalid("垂直打印偏移 Y 必须为有效数值（可正可负，单位 mm）。");
            }

            if (!Enum.IsDefined(typeof(PageOrientation), orientation))
            {
                return Invalid("页面方向设置无效。");
            }

            if (!Enum.IsDefined(typeof(LabelPageShape), labelShape))
            {
                return Invalid("标签外框形状设置无效。");
            }

            if (!Enum.IsDefined(typeof(PagePrintOrder), printOrder))
            {
                return Invalid("打印顺序设置无效。");
            }

            var cornerRadius = 0.0;
            if (labelShape == LabelPageShape.RoundedRectangle)
            {
                if (!TryParseFiniteDoubleOrZero(cornerRadiusText, out cornerRadius) || cornerRadius < 0)
                {
                    return Invalid("圆角半径必须为大于或等于 0 的有效数值（mm）。");
                }
            }

            double width;
            double height;
            if (manualTemplateSize)
            {
                if (!TryParseFiniteDouble(labelWidthText, out width) || width <= 0)
                {
                    return Invalid("单张标签宽度必须为大于 0 的有效数值（mm）。");
                }

                if (!TryParseFiniteDouble(labelHeightText, out height) || height <= 0)
                {
                    return Invalid("单张标签高度必须为大于 0 的有效数值（mm）。");
                }
            }
            else
            {
                if (!TryParseFiniteDouble(paperWidthText, out var paperWidth) || paperWidth <= 0)
                {
                    return Invalid("纸张总宽度必须为大于 0 的有效数值（mm）。");
                }

                if (!TryParseFiniteDouble(paperHeightText, out var paperHeight) || paperHeight <= 0)
                {
                    return Invalid("纸张总高度必须为大于 0 的有效数值（mm）。");
                }

                if (!TryComputeTemplateSizeFromPaper(
                    paperWidth,
                    paperHeight,
                    rows,
                    columns,
                    colGap,
                    rowGap,
                    marginLeft,
                    marginRight,
                    marginTop,
                    marginBottom,
                    out width,
                    out height,
                    out var reverseError))
                {
                    return Invalid(reverseError ?? "纸张尺寸不足以容纳当前边距与行列间距，请增大纸张尺寸或减小边距/间距。");
                }
            }

            var page = new PageSetup
            {
                LabelWidthMm = width,
                LabelHeightMm = height,
                Rows = rows,
                Columns = columns,
                ColumnGapMm = colGap,
                RowGapMm = rowGap,
                MarginLeftMm = marginLeft,
                MarginRightMm = marginRight,
                MarginTopMm = marginTop,
                MarginBottomMm = marginBottom,
                Orientation = orientation,
                LabelShape = labelShape,
                CornerRadiusMm = labelShape == LabelPageShape.RoundedRectangle ? cornerRadius : 0.0,
                PrintOrder = printOrder
            };

            var offset = new PrintOffset
            {
                OffsetXMm = offsetX,
                OffsetYMm = offsetY
            };

            return ValidateModel(page, offset);
        }

        public static (double PaperWidthMm, double PaperHeightMm) ComputePaperSizeFromTemplate(
            double labelWidthMm,
            double labelHeightMm,
            int columns,
            double columnGapMm,
            double marginLeftMm,
            double marginRightMm,
            double marginTopMm,
            double marginBottomMm)
        {
            return ComputePaperSizeFromTemplate(
                labelWidthMm,
                labelHeightMm,
                rows: 1,
                columns: columns,
                columnGapMm: columnGapMm,
                rowGapMm: 0.0,
                marginLeftMm: marginLeftMm,
                marginRightMm: marginRightMm,
                marginTopMm: marginTopMm,
                marginBottomMm: marginBottomMm);
        }

        public static (double PaperWidthMm, double PaperHeightMm) ComputePaperSizeFromTemplate(
            double labelWidthMm,
            double labelHeightMm,
            int rows,
            int columns,
            double columnGapMm,
            double rowGapMm,
            double marginLeftMm,
            double marginRightMm,
            double marginTopMm,
            double marginBottomMm)
        {
            var effectiveRows = Math.Max(1, rows);
            var effectiveCols = Math.Max(1, columns);
            var rowWidth = effectiveCols <= 1
                ? labelWidthMm
                : (labelWidthMm * effectiveCols) + (columnGapMm * (effectiveCols - 1));
            var colHeight = effectiveRows <= 1
                ? labelHeightMm
                : (labelHeightMm * effectiveRows) + (rowGapMm * (effectiveRows - 1));
            return (rowWidth + marginLeftMm + marginRightMm, colHeight + marginTopMm + marginBottomMm);
        }

        public static bool TryComputeTemplateSizeFromPaper(
            double paperWidthMm,
            double paperHeightMm,
            int columns,
            double columnGapMm,
            double marginLeftMm,
            double marginRightMm,
            double marginTopMm,
            double marginBottomMm,
            out double labelWidthMm,
            out double labelHeightMm,
            out string? errorMessage)
        {
            return TryComputeTemplateSizeFromPaper(
                paperWidthMm,
                paperHeightMm,
                rows: 1,
                columns: columns,
                columnGapMm: columnGapMm,
                rowGapMm: 0.0,
                marginLeftMm: marginLeftMm,
                marginRightMm: marginRightMm,
                marginTopMm: marginTopMm,
                marginBottomMm: marginBottomMm,
                out labelWidthMm,
                out labelHeightMm,
                out errorMessage);
        }

        public static bool TryComputeTemplateSizeFromPaper(
            double paperWidthMm,
            double paperHeightMm,
            int rows,
            int columns,
            double columnGapMm,
            double rowGapMm,
            double marginLeftMm,
            double marginRightMm,
            double marginTopMm,
            double marginBottomMm,
            out double labelWidthMm,
            out double labelHeightMm,
            out string? errorMessage)
        {
            labelWidthMm = 0;
            labelHeightMm = 0;

            if (!IsFinitePositive(paperWidthMm) || !IsFinitePositive(paperHeightMm))
            {
                errorMessage = "纸张总宽高必须为大于 0 的有效数值（mm）。";
                return false;
            }

            if (rows < 1)
            {
                errorMessage = "行数必须为大于或等于 1 的整数。";
                return false;
            }

            if (columns < 1)
            {
                errorMessage = "列数必须为大于或等于 1 的整数。";
                return false;
            }

            if (!IsFiniteNonNegative(columnGapMm) ||
                !IsFiniteNonNegative(rowGapMm) ||
                !IsFiniteNonNegative(marginLeftMm) ||
                !IsFiniteNonNegative(marginRightMm) ||
                !IsFiniteNonNegative(marginTopMm) ||
                !IsFiniteNonNegative(marginBottomMm))
            {
                errorMessage = "底纸边距与行列间距必须为大于或等于 0 的有效数值（mm）。";
                return false;
            }

            var totalColGapWidth = columns <= 1 ? 0.0 : columnGapMm * (columns - 1);
            var totalRowGapHeight = rows <= 1 ? 0.0 : rowGapMm * (rows - 1);
            var netWidth = paperWidthMm - marginLeftMm - marginRightMm - totalColGapWidth;
            var netHeight = paperHeightMm - marginTopMm - marginBottomMm - totalRowGapHeight;
            var computedW = Math.Round(netWidth / columns, 6, MidpointRounding.AwayFromZero);
            var computedH = Math.Round(netHeight / rows, 6, MidpointRounding.AwayFromZero);

            if (!double.IsFinite(computedW) || computedW <= 0)
            {
                errorMessage = "纸张总宽度不足以扣除左右边距与列间距（反算单张模板宽度 ≤ 0 mm），请增大纸张宽度或减小边距/列间距。";
                return false;
            }

            if (!double.IsFinite(computedH) || computedH <= 0)
            {
                errorMessage = "纸张总高度不足以扣除上下边距与行间距（反算单张模板高度 ≤ 0 mm），请增大纸张高度或减小边距/行间距。";
                return false;
            }

            labelWidthMm = computedW;
            labelHeightMm = computedH;
            errorMessage = null;
            return true;
        }

        public static bool AreMarginsSymmetric(PageSetup? page)
        {
            if (page == null)
            {
                return true;
            }

            return Math.Abs(page.MarginTopMm - page.MarginBottomMm) < 1e-6 &&
                   Math.Abs(page.MarginLeftMm - page.MarginRightMm) < 1e-6;
        }

        public static SchematicRulerDescriptor BuildRulerDescriptor(
            PageSetupFocusTarget target,
            PageSetup page,
            PrintOffset offset)
        {
            static string Fmt(double v)
            {
                var n = Math.Abs(v) < 5e-7 ? 0.0 : v;
                return n.ToString("0.##", CultureInfo.InvariantCulture);
            }

            static string FmtSigned(double v)
            {
                if (Math.Abs(v) < 5e-7) return "0";
                return (v > 0 ? "+" : "") + v.ToString("0.##", CultureInfo.InvariantCulture);
            }

            return target switch
            {
                PageSetupFocusTarget.MarginLeft => new SchematicRulerDescriptor(
                    target, $"左 {Fmt(page.MarginLeftMm)} mm", page.MarginLeftMm, true, "底纸左边缘到首列标签左边缘距离"),
                PageSetupFocusTarget.MarginRight => new SchematicRulerDescriptor(
                    target, $"右 {Fmt(page.MarginRightMm)} mm", page.MarginRightMm, true, "末列标签右边缘到底纸右边缘距离"),
                PageSetupFocusTarget.MarginTop => new SchematicRulerDescriptor(
                    target, $"上 {Fmt(page.MarginTopMm)} mm", page.MarginTopMm, true, "单排纸张上边缘到标签上边缘距离"),
                PageSetupFocusTarget.MarginBottom => new SchematicRulerDescriptor(
                    target, $"下 {Fmt(page.MarginBottomMm)} mm", page.MarginBottomMm, true, "标签下边缘到单排纸张下边缘距离"),
                PageSetupFocusTarget.ColumnGap => new SchematicRulerDescriptor(
                    target,
                    page.Columns > 1 ? $"列间距 {Fmt(page.ColumnGapMm)} mm" : $"列间距 {Fmt(page.ColumnGapMm)} mm（单列不生效）",
                    page.ColumnGapMm,
                    page.Columns > 1,
                    page.Columns > 1 ? "相邻两列标签之间的水平间隙" : "当前为单列，列间距不参与宽度计算"),
                PageSetupFocusTarget.RowGap => new SchematicRulerDescriptor(
                    target,
                    $"行间距 {Fmt(page.RowGapMm)} mm",
                    page.RowGapMm,
                    true,
                    page.Rows > 1 ? "相邻两行标签之间的垂直间隙" : "相邻标签排之间的走纸间隙（单行不计入纸高）"),
                PageSetupFocusTarget.LabelWidth => new SchematicRulerDescriptor(
                    target, $"模板宽 {Fmt(page.LabelWidthMm)} mm", page.LabelWidthMm, true, "单张标签可打印宽度"),
                PageSetupFocusTarget.LabelHeight => new SchematicRulerDescriptor(
                    target, $"模板高 {Fmt(page.LabelHeightMm)} mm", page.LabelHeightMm, true, "单张标签可打印高度"),
                PageSetupFocusTarget.PaperWidth => new SchematicRulerDescriptor(
                    target, $"纸张宽 {Fmt(page.TotalPaperWidthMm)} mm", page.TotalPaperWidthMm, true, "含左右边距与多列间距的整排纸张总宽度"),
                PageSetupFocusTarget.PaperHeight => new SchematicRulerDescriptor(
                    target, $"纸张高 {Fmt(page.TotalPaperHeightMm)} mm", page.TotalPaperHeightMm, true, "含上下边距的单排纸张总高度"),
                PageSetupFocusTarget.OffsetX => new SchematicRulerDescriptor(
                    target, $"偏移 X {FmtSigned(offset.OffsetXMm)} mm", offset.OffsetXMm, true, "打印时整体水平微调，不改变元素坐标"),
                PageSetupFocusTarget.OffsetY => new SchematicRulerDescriptor(
                    target, $"偏移 Y {FmtSigned(offset.OffsetYMm)} mm", offset.OffsetYMm, true, "打印时整体垂直微调，不改变元素坐标"),
                _ => new SchematicRulerDescriptor(
                    PageSetupFocusTarget.None, string.Empty, 0.0, false, "聚焦任意尺寸、边距或间距框查看标尺")
            };
        }

        public static PageSetupValidationResult ValidateModel(PageSetup? page, PrintOffset? offset)
        {
            if (page == null)
            {
                return Invalid("页面设置不能为空。");
            }

            if (offset == null)
            {
                return Invalid("打印偏移设置不能为空。");
            }

            if (!IsFinitePositive(page.LabelWidthMm))
            {
                return Invalid("单张标签宽度必须为大于 0 的有效数值（mm）。");
            }

            if (!IsFinitePositive(page.LabelHeightMm))
            {
                return Invalid("单张标签高度必须为大于 0 的有效数值（mm）。");
            }

            if (page.Rows < 1)
            {
                return Invalid("行数必须为大于或等于 1 的整数。");
            }

            if (page.Columns < 1)
            {
                return Invalid("列数必须为大于或等于 1 的整数。");
            }

            if (page.SlotsPerPageLong > PageSetup.MaxSlotsPerPage)
            {
                return Invalid($"单页总标签数（行数 × 列数）不能超过 {PageSetup.MaxSlotsPerPage}。");
            }

            if (!Enum.IsDefined(typeof(PageOrientation), page.Orientation) ||
                !Enum.IsDefined(typeof(LabelPageShape), page.LabelShape) ||
                !Enum.IsDefined(typeof(PagePrintOrder), page.PrintOrder))
            {
                return Invalid("页面方向、标签形状或打印顺序枚举值无效。");
            }

            if (!IsFiniteNonNegative(page.CornerRadiusMm) ||
                page.CornerRadiusMm > (Math.Min(page.LabelWidthMm, page.LabelHeightMm) / 2.0) + 1e-6)
            {
                return Invalid("圆角半径必须为大于或等于 0 且不超过单张标签短边一半的有效数值（mm）。");
            }

            if (!IsFiniteNonNegative(page.ColumnGapMm))
            {
                return Invalid("列间距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!IsFiniteNonNegative(page.RowGapMm))
            {
                return Invalid("行间距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!IsFiniteNonNegative(page.MarginLeftMm) ||
                !IsFiniteNonNegative(page.MarginRightMm) ||
                !IsFiniteNonNegative(page.MarginTopMm) ||
                !IsFiniteNonNegative(page.MarginBottomMm))
            {
                return Invalid("底纸上/下/左/右边距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!double.IsFinite(page.TotalRowWidthMm) || page.TotalRowWidthMm <= 0 ||
                !double.IsFinite(page.TotalPaperWidthMm) || page.TotalPaperWidthMm <= 0 ||
                !double.IsFinite(page.TotalPaperHeightMm) || page.TotalPaperHeightMm <= 0)
            {
                return Invalid("整排纸张尺寸超出有效范围，请检查单张宽高、列数、列间距与底纸边距。");
            }

            const double referenceMaxDpi = 1200.0;
            const double maxSafePixelExtent = int.MaxValue / 4.0;
            var totalRowPixelsAtRefDpi = page.TotalRowWidthMm * referenceMaxDpi / 25.4;
            var totalPaperWidthPixelsAtRefDpi = page.TotalPaperWidthMm * referenceMaxDpi / 25.4;
            var totalPaperHeightPixelsAtRefDpi = page.TotalPaperHeightMm * referenceMaxDpi / 25.4;
            if (!double.IsFinite(totalRowPixelsAtRefDpi) ||
                !double.IsFinite(totalPaperWidthPixelsAtRefDpi) ||
                !double.IsFinite(totalPaperHeightPixelsAtRefDpi) ||
                totalRowPixelsAtRefDpi > maxSafePixelExtent ||
                totalPaperWidthPixelsAtRefDpi > maxSafePixelExtent ||
                totalPaperHeightPixelsAtRefDpi > maxSafePixelExtent ||
                page.Columns > Math.Max(1.0, Math.Ceiling(totalRowPixelsAtRefDpi)))
            {
                return Invalid("页面尺寸、底纸边距或列数超出可渲染像素安全范围，请检查单张宽高、边距与列数。");
            }

            if (!double.IsFinite(offset.OffsetXMm) ||
                !double.IsFinite(offset.OffsetYMm) ||
                Math.Abs(offset.OffsetXMm) * referenceMaxDpi / 25.4 > maxSafePixelExtent ||
                Math.Abs(offset.OffsetYMm) * referenceMaxDpi / 25.4 > maxSafePixelExtent)
            {
                return Invalid("打印偏移 X / Y 必须为有效且在可渲染范围内的数值（单位 mm）。");
            }

            var clonedPage = page.Clone();
            var clonedOffset = new PrintOffset
            {
                OffsetXMm = offset.OffsetXMm,
                OffsetYMm = offset.OffsetYMm
            };

            return new PageSetupValidationResult(true, clonedPage, clonedOffset, null);
        }

        public static DriverPaperVisualLevel GetVisualLevel(DriverPaperCheckState state)
        {
            return state switch
            {
                DriverPaperCheckState.Matched or DriverPaperCheckState.NativeDirectPrint => DriverPaperVisualLevel.Ok,
                DriverPaperCheckState.DriverPaperLarger => DriverPaperVisualLevel.Info,
                DriverPaperCheckState.NoPrinterSelected or DriverPaperCheckState.PrinterUnavailable => DriverPaperVisualLevel.Error,
                _ => DriverPaperVisualLevel.Warning
            };
        }

        private static (string ExpectedText, string DriverText) FormatAxisPairMm(
            double expected,
            double driver,
            double toleranceMm)
        {
            const double eps = 1e-9;
            var actualDiff = Math.Abs(expected - driver);
            if (actualDiff <= toleranceMm + eps)
            {
                return (
                    expected.ToString("0.##", CultureInfo.InvariantCulture),
                    driver.ToString("0.##", CultureInfo.InvariantCulture));
            }

            for (var decimals = 2; decimals <= 6; decimals++)
            {
                if (Math.Abs(Math.Round(expected, decimals) - Math.Round(driver, decimals)) > toleranceMm + eps)
                {
                    var fmt = "0." + new string('#', decimals);
                    return (
                        expected.ToString(fmt, CultureInfo.InvariantCulture),
                        driver.ToString(fmt, CultureInfo.InvariantCulture));
                }
            }

            return (
                expected.ToString("R", CultureInfo.InvariantCulture),
                driver.ToString("R", CultureInfo.InvariantCulture));
        }

        private static (string ExpectedDim, string DriverDim) FormatComparisonDimensionsMm(
            double expectedW,
            double expectedH,
            double driverW,
            double driverH,
            double toleranceMm)
        {
            var (expW, drvW) = FormatAxisPairMm(expectedW, driverW, toleranceMm);
            var (expH, drvH) = FormatAxisPairMm(expectedH, driverH, toleranceMm);
            return ($"{expW}×{expH}", $"{drvW}×{drvH}");
        }

        private static string FormatDimMm(double w, double h)
        {
            return $"{w.ToString("0.##", CultureInfo.InvariantCulture)}×{h.ToString("0.##", CultureInfo.InvariantCulture)}";
        }

        public static (string Text, DriverPaperVisualLevel Level) FormatCompactPrinterStatus(
            PrinterStatusInfo status,
            PrinterMediaInfo media,
            DriverPaperCheckResult check,
            bool includeMatchedSuffix = false,
            double toleranceMm = 1.0)
        {
            if (!media.IsAvailable)
            {
                return ($"⚠ 打印机不可用（{status.StatusText}），请重新选择本机打印机。", DriverPaperVisualLevel.Error);
            }

            var channelLabel = media.PrintChannel == PrintChannelKind.TsplRaw ? "TSPL" : "ZPL";
            var dpiPart = media.DpiX > 0 ? $" ({media.DpiX} dpi)" : string.Empty;
            var effectiveTolerance = Math.Max(0.0, toleranceMm);
            var (expectedDim, driverDim) =
                (check.State == DriverPaperCheckState.PaperSizeMismatch ||
                 check.State == DriverPaperCheckState.DriverPaperLarger)
                    ? FormatComparisonDimensionsMm(
                        check.ExpectedTotalRowWidthMm,
                        check.ExpectedHeightMm,
                        media.PaperWidthMm,
                        media.PaperHeightMm,
                        effectiveTolerance)
                    : (FormatDimMm(check.ExpectedTotalRowWidthMm, check.ExpectedHeightMm),
                       FormatDimMm(media.PaperWidthMm, media.PaperHeightMm));

            var text = check.State switch
            {
                DriverPaperCheckState.NativeDirectPrint =>
                    $"状态：{status.StatusText} · 预计 {channelLabel} 原生直发{dpiPart} · 按模板 {expectedDim} mm 下发",
                DriverPaperCheckState.PaperSizeUnavailable =>
                    $"状态：{status.StatusText} · ⚠ 无法获取驱动纸张尺寸（仅提示，不阻止打印）",
                DriverPaperCheckState.PaperSizeMismatch =>
                    $"状态：{status.StatusText} · ⚠ 模板整排 {expectedDim} mm 超出驱动纸张 {driverDim} mm，可能裁切（仅提示，不阻止打印）",
                DriverPaperCheckState.DriverPaperLarger =>
                    $"状态：{status.StatusText} · 驱动纸张 {driverDim} mm 大于模板 {expectedDim} mm（可直接打印）",
                _ => includeMatchedSuffix
                    ? $"状态：{status.StatusText} · 驱动纸张：{driverDim} mm{dpiPart} · 已核对"
                    : $"状态：{status.StatusText} · 驱动纸张：{driverDim} mm{dpiPart}"
            };

            var level = GetVisualLevel(check.State);
            if (level != DriverPaperVisualLevel.Error &&
                (status.HasError || status.IsOutOfPaper || !status.IsOnline))
            {
                level = DriverPaperVisualLevel.Warning;
            }

            return (text, level);
        }

        public static DriverPaperCheckResult EvaluateDriverPaperMatch(
            PageSetup page,
            PrinterMediaInfo? media,
            double toleranceMm = 1.0)
        {
            var expectedW = page.EffectivePaperWidthMm;
            var expectedH = page.EffectivePaperHeightMm;

            if (media == null || string.IsNullOrWhiteSpace(media.PrinterName))
            {
                return new DriverPaperCheckResult(
                    DriverPaperCheckState.NoPrinterSelected,
                    CanSubmit: false,
                    PrinterHeaderText: "未选择本机打印机",
                    StatusText: "尚未选择打印机，无法核对驱动纸张尺寸（打印前将被阻止）",
                    GuidanceText: "请先在主界面选择可用的本机打印机。",
                    ExpectedTotalRowWidthMm: expectedW,
                    ExpectedHeightMm: expectedH);
            }

            var dpiLabel = media.DpiX > 0 ? $" ({media.DpiX} dpi)" : string.Empty;
            var header = media.IsAvailable ? $"{media.PrinterName}{dpiLabel}" : $"{media.PrinterName}（不可用）";

            if (!media.IsAvailable)
            {
                return new DriverPaperCheckResult(
                    DriverPaperCheckState.PrinterUnavailable,
                    CanSubmit: false,
                    PrinterHeaderText: header,
                    StatusText: "所选打印机不存在或当前不可用，打印前将被阻止",
                    GuidanceText: "请在主界面重新选择可用打印机，或检查 Windows 打印机驱动状态。",
                    ExpectedTotalRowWidthMm: expectedW,
                    ExpectedHeightMm: expectedH);
            }

            if (media.PrintChannel == PrintChannelKind.TsplRaw || media.PrintChannel == PrintChannelKind.ZplRaw)
            {
                var channelLabel = media.PrintChannel == PrintChannelKind.TsplRaw ? "TSPL" : "ZPL";
                var expectedDim = FormatDimMm(expectedW, expectedH);
                return new DriverPaperCheckResult(
                    DriverPaperCheckState.NativeDirectPrint,
                    CanSubmit: true,
                    PrinterHeaderText: header,
                    StatusText: $"预计 {channelLabel} 原生直发 · 按模板整排（{expectedDim} mm）自动下发尺寸",
                    GuidanceText: "当前预计走热敏原生指令通道，通常无需调整驱动纸张；若提交前发生安全回退至 Windows 驱动（此时可能使用驱动纸张）或需调整浓度/速度/传感器模式，可点击「打开驱动首选项」。",
                    ExpectedTotalRowWidthMm: expectedW,
                    ExpectedHeightMm: expectedH);
            }

            if (!media.PaperSizeAvailable || !IsFinitePositive(media.PaperWidthMm) || !IsFinitePositive(media.PaperHeightMm))
            {
                var expectedDim = FormatDimMm(expectedW, expectedH);
                return new DriverPaperCheckResult(
                    DriverPaperCheckState.PaperSizeUnavailable,
                    CanSubmit: true,
                    PrinterHeaderText: header,
                    StatusText: $"无法获取驱动纸张尺寸（模板整排 {expectedDim} mm，仅提示，不阻止打印）",
                    GuidanceText: "如需按标签纸规格出纸，可点击「打开驱动首选项」调整纸张规格；当前状态不阻止直接打印。",
                    ExpectedTotalRowWidthMm: expectedW,
                    ExpectedHeightMm: expectedH);
            }

            var effectiveTolerance = Math.Max(0.0, toleranceMm);
            const double eps = 1e-9;
            var withinWidth = Math.Abs(media.PaperWidthMm - expectedW) <= effectiveTolerance + eps;
            var withinHeight = Math.Abs(media.PaperHeightMm - expectedH) <= effectiveTolerance + eps;

            if (withinWidth && withinHeight)
            {
                var expectedDim = FormatDimMm(expectedW, expectedH);
                var driverDim = FormatDimMm(media.PaperWidthMm, media.PaperHeightMm);
                return new DriverPaperCheckResult(
                    DriverPaperCheckState.Matched,
                    CanSubmit: true,
                    PrinterHeaderText: header,
                    StatusText: $"驱动纸张 {driverDim} mm 与模板整排尺寸 {expectedDim} mm 一致（容差待现场实机定标）",
                    GuidanceText: "当前驱动纸张核对通过，打印偏移不会修改画布元素设计坐标。",
                    ExpectedTotalRowWidthMm: expectedW,
                    ExpectedHeightMm: expectedH);
            }

            var (expDim, drvDim) = FormatComparisonDimensionsMm(
                expectedW,
                expectedH,
                media.PaperWidthMm,
                media.PaperHeightMm,
                effectiveTolerance);

            var exceedsWidth = expectedW - media.PaperWidthMm > effectiveTolerance + eps;
            var exceedsHeight = expectedH - media.PaperHeightMm > effectiveTolerance + eps;
            if (exceedsWidth || exceedsHeight)
            {
                return new DriverPaperCheckResult(
                    DriverPaperCheckState.PaperSizeMismatch,
                    CanSubmit: true,
                    PrinterHeaderText: header,
                    StatusText: $"模板整排（{expDim} mm）超出驱动纸张（{drvDim} mm），部分驱动可能裁切（仅提示，不阻止打印）",
                    GuidanceText: "建议点击「打开驱动首选项」将纸张调整为不小于模板整排尺寸，或直接继续打印。",
                    ExpectedTotalRowWidthMm: expectedW,
                    ExpectedHeightMm: expectedH);
            }

            return new DriverPaperCheckResult(
                DriverPaperCheckState.DriverPaperLarger,
                CanSubmit: true,
                PrinterHeaderText: header,
                StatusText: $"驱动纸张（{drvDim} mm）大于模板整排（{expDim} mm），可直接打印",
                GuidanceText: "打印时将自动按模板尺寸下发；若个别驱动走纸长度异常，可点击「打开驱动首选项」调整纸张规格。",
                ExpectedTotalRowWidthMm: expectedW,
                ExpectedHeightMm: expectedH);
        }

        public static string FormatOffsetDirectionSummary(PrintOffset offset)
        {
            var x = Math.Abs(offset.OffsetXMm) < 5e-7 ? 0.0 : offset.OffsetXMm;
            var y = Math.Abs(offset.OffsetYMm) < 5e-7 ? 0.0 : offset.OffsetYMm;
            var hText = x == 0.0
                ? "水平 0 mm"
                : (x > 0
                    ? $"向右 +{x.ToString("0.######", CultureInfo.InvariantCulture)} mm"
                    : $"向左 {x.ToString("0.######", CultureInfo.InvariantCulture)} mm");
            var vText = y == 0.0
                ? "垂直 0 mm"
                : (y > 0
                    ? $"向下 +{y.ToString("0.######", CultureInfo.InvariantCulture)} mm"
                    : $"向上 {y.ToString("0.######", CultureInfo.InvariantCulture)} mm");
            return $"{hText}\n{vText}";
        }

        private static PageSetupValidationResult Invalid(string message)
            => new PageSetupValidationResult(false, null, null, message);

        private static bool TryParseFiniteDouble(string? text, out double value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && double.IsFinite(value);
        }

        private static bool TryParseFiniteDoubleOrZero(string? text, out double value)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                value = 0.0;
                return true;
            }

            return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && double.IsFinite(value);
        }

        private static bool TryParseStrictPositiveInt(string? text, out int value)
        {
            value = 0;
            if (string.IsNullOrWhiteSpace(text))
            {
                return false;
            }

            var trimmed = text.Trim();
            if (trimmed.StartsWith("+", StringComparison.Ordinal))
            {
                trimmed = trimmed.Substring(1);
            }

            if (trimmed.Length == 0)
            {
                return false;
            }

            foreach (var ch in trimmed)
            {
                if (ch < '0' || ch > '9')
                {
                    return false;
                }
            }

            return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value >= 1;
        }

        private static bool IsFinitePositive(double v) => double.IsFinite(v) && v > 0;
        private static bool IsFiniteNonNegative(double v) => double.IsFinite(v) && v >= 0;
    }
}
