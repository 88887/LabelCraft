using System;
using System.Globalization;
using AutoLabel.Core.Models;
using AutoLabel.Core.Validation;

namespace AutoLabel.Desktop.Services
{
    public enum DriverPaperCheckState
    {
        NoPrinterSelected = 0,
        PrinterUnavailable = 1,
        PaperSizeUnavailable = 2,
        PaperSizeMismatch = 3,
        Matched = 4
    }

    public sealed record PageSetupValidationResult(
        bool IsValid,
        PageSetup? Page,
        PrintOffset? Offset,
        string? ErrorMessage);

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
            if (!TryParseFiniteDouble(widthText, out var width) || width <= 0)
            {
                return Invalid("单张标签宽度必须为大于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDouble(heightText, out var height) || height <= 0)
            {
                return Invalid("单张标签高度必须为大于 0 的有效数值（mm）。");
            }

            if (!TryParseStrictPositiveInt(columnsText, out var columns))
            {
                return Invalid("列数必须为大于或等于 1 的整数。");
            }

            if (!TryParseFiniteDouble(columnGapText, out var colGap) || colGap < 0)
            {
                return Invalid("列间距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDouble(rowGapText, out var rowGap) || rowGap < 0)
            {
                return Invalid("行间距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!TryParseFiniteDouble(offsetXText, out var offsetX))
            {
                return Invalid("水平打印偏移 X 必须为有效数值（可正可负，单位 mm）。");
            }

            if (!TryParseFiniteDouble(offsetYText, out var offsetY))
            {
                return Invalid("垂直打印偏移 Y 必须为有效数值（可正可负，单位 mm）。");
            }

            var page = new PageSetup
            {
                LabelWidthMm = width,
                LabelHeightMm = height,
                Columns = columns,
                ColumnGapMm = colGap,
                RowGapMm = rowGap
            };

            var offset = new PrintOffset
            {
                OffsetXMm = offsetX,
                OffsetYMm = offsetY
            };

            return ValidateModel(page, offset);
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

            if (page.Columns < 1)
            {
                return Invalid("列数必须为大于或等于 1 的整数。");
            }

            if (!IsFiniteNonNegative(page.ColumnGapMm))
            {
                return Invalid("列间距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!IsFiniteNonNegative(page.RowGapMm))
            {
                return Invalid("行间距必须为大于或等于 0 的有效数值（mm）。");
            }

            if (!double.IsFinite(page.TotalRowWidthMm) || page.TotalRowWidthMm <= 0)
            {
                return Invalid("整排纸张宽度超出有效范围，请检查单张宽度、列数与列间距。");
            }

            const double referenceMaxDpi = 1200.0;
            const double maxSafePixelExtent = int.MaxValue / 4.0;
            var totalRowPixelsAtRefDpi = page.TotalRowWidthMm * referenceMaxDpi / 25.4;
            var heightPixelsAtRefDpi = page.LabelHeightMm * referenceMaxDpi / 25.4;
            if (!double.IsFinite(totalRowPixelsAtRefDpi) ||
                !double.IsFinite(heightPixelsAtRefDpi) ||
                totalRowPixelsAtRefDpi > maxSafePixelExtent ||
                heightPixelsAtRefDpi > maxSafePixelExtent ||
                page.Columns > Math.Max(1.0, Math.Ceiling(totalRowPixelsAtRefDpi)))
            {
                return Invalid("页面尺寸或列数超出可渲染像素安全范围，请检查单张宽度、高度与列数。");
            }

            if (!double.IsFinite(offset.OffsetXMm) ||
                !double.IsFinite(offset.OffsetYMm) ||
                Math.Abs(offset.OffsetXMm) * referenceMaxDpi / 25.4 > maxSafePixelExtent ||
                Math.Abs(offset.OffsetYMm) * referenceMaxDpi / 25.4 > maxSafePixelExtent)
            {
                return Invalid("打印偏移 X / Y 必须为有效且在可渲染范围内的数值（单位 mm）。");
            }

            var clonedPage = new PageSetup
            {
                LabelWidthMm = page.LabelWidthMm,
                LabelHeightMm = page.LabelHeightMm,
                Columns = page.Columns,
                ColumnGapMm = page.ColumnGapMm,
                RowGapMm = page.RowGapMm
            };
            var clonedOffset = new PrintOffset
            {
                OffsetXMm = offset.OffsetXMm,
                OffsetYMm = offset.OffsetYMm
            };

            return new PageSetupValidationResult(true, clonedPage, clonedOffset, null);
        }

        public static DriverPaperCheckResult EvaluateDriverPaperMatch(
            PageSetup page,
            PrinterMediaInfo? media,
            double toleranceMm = 1.0)
        {
            var expectedW = page.TotalRowWidthMm;
            var expectedH = page.LabelHeightMm;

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

            if (!media.PaperSizeAvailable || !IsFinitePositive(media.PaperWidthMm) || !IsFinitePositive(media.PaperHeightMm))
            {
                return new DriverPaperCheckResult(
                    DriverPaperCheckState.PaperSizeUnavailable,
                    CanSubmit: true,
                    PrinterHeaderText: header,
                    StatusText: $"无法获取驱动纸张尺寸（模板整排 {expectedW:0.#}×{expectedH:0.#} mm，仅提示，不阻止打印）",
                    GuidanceText: "如需按标签纸规格出纸，可点击「打开驱动首选项」调整纸张规格；当前状态不阻止直接打印。",
                    ExpectedTotalRowWidthMm: expectedW,
                    ExpectedHeightMm: expectedH);
            }

            if (Math.Abs(media.PaperWidthMm - expectedW) > toleranceMm ||
                Math.Abs(media.PaperHeightMm - expectedH) > toleranceMm)
            {
                return new DriverPaperCheckResult(
                    DriverPaperCheckState.PaperSizeMismatch,
                    CanSubmit: true,
                    PrinterHeaderText: header,
                    StatusText: $"驱动纸张（{media.PaperWidthMm:0.#}×{media.PaperHeightMm:0.#} mm）与模板整排（{expectedW:0.#}×{expectedH:0.#} mm）不一致（仅提示，不阻止打印）",
                    GuidanceText: "可按需点击「打开驱动首选项」调整纸张规格，或直接继续打印。",
                    ExpectedTotalRowWidthMm: expectedW,
                    ExpectedHeightMm: expectedH);
            }

            return new DriverPaperCheckResult(
                DriverPaperCheckState.Matched,
                CanSubmit: true,
                PrinterHeaderText: header,
                StatusText: $"驱动纸张 {media.PaperWidthMm:0.#}×{media.PaperHeightMm:0.#} mm 与模板整排尺寸 {expectedW:0.#}×{expectedH:0.#} mm 一致（容差待现场实机定标）",
                GuidanceText: "当前驱动纸张核对通过，打印偏移不会修改画布元素设计坐标。",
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
