using System;
using System.Collections.Generic;
using System.Globalization;
using LabelCraft.Core.Validation;

namespace LabelCraft.Core.Models
{
    /// <summary>
    /// 旋转后沿最终纸张/打印头方向的四边距（mm）。
    /// </summary>
    public readonly struct EffectivePageMarginsMm
    {
        public double TopMm { get; }
        public double BottomMm { get; }
        public double LeftMm { get; }
        public double RightMm { get; }

        public EffectivePageMarginsMm(double topMm, double bottomMm, double leftMm, double rightMm)
        {
            TopMm = topMm;
            BottomMm = bottomMm;
            LeftMm = leftMm;
            RightMm = rightMm;
        }
    }

    /// <summary>
    /// 旋转后沿最终纸张/打印头方向的有效网格与整页纸张尺寸（mm）。
    /// </summary>
    public readonly struct EffectivePageDimensionsMm
    {
        public double GridWidthMm { get; }
        public double GridHeightMm { get; }
        public double PaperWidthMm { get; }
        public double PaperHeightMm { get; }

        public EffectivePageDimensionsMm(
            double gridWidthMm,
            double gridHeightMm,
            double paperWidthMm,
            double paperHeightMm)
        {
            GridWidthMm = gridWidthMm;
            GridHeightMm = gridHeightMm;
            PaperWidthMm = paperWidthMm;
            PaperHeightMm = paperHeightMm;
        }
    }

    /// <summary>
    /// 整页有效输出坐标系下的轴对齐毫米矩形。
    /// </summary>
    public readonly struct PageRectMm
    {
        public double XMm { get; }
        public double YMm { get; }
        public double WidthMm { get; }
        public double HeightMm { get; }
        public double RightMm => XMm + WidthMm;
        public double BottomMm => YMm + HeightMm;

        public PageRectMm(double xMm, double yMm, double widthMm, double heightMm)
        {
            XMm = xMm;
            YMm = yMm;
            WidthMm = widthMm;
            HeightMm = heightMm;
        }
    }

    /// <summary>
    /// 设备不可打印区侵入风险评估结果（非阻塞提示，仅当驱动提供可靠硬件不可打印偏移时生效）。
    /// </summary>
    public sealed class PrintableAreaRiskEvaluation
    {
        public static readonly PrintableAreaRiskEvaluation None = new PrintableAreaRiskEvaluation(
            hasReliablePrintableArea: false,
            unprintableLeftMm: 0.0,
            unprintableTopMm: 0.0,
            isLeftRisk: false,
            isTopRisk: false,
            warningText: string.Empty);

        public bool HasReliablePrintableArea { get; }
        public double UnprintableLeftMm { get; }
        public double UnprintableTopMm { get; }
        public bool IsLeftRisk { get; }
        public bool IsTopRisk { get; }
        public bool HasContentRisk => IsLeftRisk || IsTopRisk;
        public string WarningText { get; }

        public PrintableAreaRiskEvaluation(
            bool hasReliablePrintableArea,
            double unprintableLeftMm,
            double unprintableTopMm,
            bool isLeftRisk,
            bool isTopRisk,
            string warningText)
        {
            HasReliablePrintableArea = hasReliablePrintableArea;
            UnprintableLeftMm = unprintableLeftMm;
            UnprintableTopMm = unprintableTopMm;
            IsLeftRisk = isLeftRisk;
            IsTopRisk = isTopRisk;
            WarningText = warningText ?? string.Empty;
        }
    }

    /// <summary>
    /// 跨渲染、ZPL/TSPL/GDI 后端、SDK 与桌面预览共享的统一页面几何与不可打印区评估层（netstandard2.0，无 UI 依赖）。
    /// </summary>
    public static class PageLayoutGeometry
    {
        /// <summary>
        /// 不可打印区侵入判定容差（mm），避免浮点舍入或子点级误差误报。
        /// </summary>
        public const double PrintableAreaToleranceMm = 0.05;

        public static int MmToDots(double mm, int dpi)
        {
            return (int)Math.Round(mm / 25.4 * dpi, MidpointRounding.AwayFromZero);
        }

        public static EffectivePageMarginsMm GetEffectiveMarginsMm(PageSetup page)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));

            if (page.Orientation == PageOrientation.Landscape)
            {
                // 整页顺时针旋转 90°：(u, v) -> (unrotH - v, u)
                // 原左 -> 有效顶；原右 -> 有效底；原底 -> 有效左；原顶 -> 有效右
                return new EffectivePageMarginsMm(
                    topMm: page.MarginLeftMm,
                    bottomMm: page.MarginRightMm,
                    leftMm: page.MarginBottomMm,
                    rightMm: page.MarginTopMm);
            }

            return new EffectivePageMarginsMm(
                topMm: page.MarginTopMm,
                bottomMm: page.MarginBottomMm,
                leftMm: page.MarginLeftMm,
                rightMm: page.MarginRightMm);
        }

        public static EffectivePageDimensionsMm GetEffectiveDimensionsMm(PageSetup page)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));

            if (page.Orientation == PageOrientation.Landscape)
            {
                return new EffectivePageDimensionsMm(
                    gridWidthMm: page.TotalColumnHeightMm,
                    gridHeightMm: page.TotalRowWidthMm,
                    paperWidthMm: page.TotalPaperHeightMm,
                    paperHeightMm: page.TotalPaperWidthMm);
            }

            return new EffectivePageDimensionsMm(
                gridWidthMm: page.TotalRowWidthMm,
                gridHeightMm: page.TotalColumnHeightMm,
                paperWidthMm: page.TotalPaperWidthMm,
                paperHeightMm: page.TotalPaperHeightMm);
        }

        public static (int WidthPx, int HeightPx) ComputeUnrotatedPagePixelSize(
            PageSetup page,
            int dpi,
            bool includePageMargins = true)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));

            var marginLeftPx = includePageMargins ? MmToDots(page.MarginLeftMm, dpi) : 0;
            var marginRightPx = includePageMargins ? MmToDots(page.MarginRightMm, dpi) : 0;
            var marginTopPx = includePageMargins ? MmToDots(page.MarginTopMm, dpi) : 0;
            var marginBottomPx = includePageMargins ? MmToDots(page.MarginBottomMm, dpi) : 0;

            var lastColIndex = Math.Max(0, page.Columns - 1);
            var lastColOriginPx = MmToDots(lastColIndex * (page.LabelWidthMm + page.ColumnGapMm), dpi);
            var labelWidthPx = Math.Max(1, MmToDots(page.LabelWidthMm, dpi));
            var totalRowDots = Math.Max(
                Math.Max(1, MmToDots(page.TotalRowWidthMm, dpi)),
                lastColOriginPx + labelWidthPx);

            var lastRowIndex = Math.Max(0, page.Rows - 1);
            var lastRowOriginPx = MmToDots(lastRowIndex * (page.LabelHeightMm + page.RowGapMm), dpi);
            var labelHeightPx = Math.Max(1, MmToDots(page.LabelHeightMm, dpi));
            var totalColHeightDots = Math.Max(
                Math.Max(1, MmToDots(page.TotalColumnHeightMm, dpi)),
                lastRowOriginPx + labelHeightPx);

            if (!includePageMargins)
            {
                return (totalRowDots, totalColHeightDots);
            }

            var pageWidthPx = Math.Max(
                Math.Max(1, MmToDots(page.TotalPaperWidthMm, dpi)),
                marginLeftPx + totalRowDots + marginRightPx);
            var pageHeightPx = Math.Max(
                Math.Max(1, MmToDots(page.TotalPaperHeightMm, dpi)),
                marginTopPx + totalColHeightDots + marginBottomPx);

            return (pageWidthPx, pageHeightPx);
        }

        public static (int WidthPx, int HeightPx) ComputePagePixelSize(
            PageSetup page,
            int dpi,
            bool includePageMargins = true)
        {
            var (unrotW, unrotH) = ComputeUnrotatedPagePixelSize(page, dpi, includePageMargins);
            return page.Orientation == PageOrientation.Landscape
                ? (unrotH, unrotW)
                : (unrotW, unrotH);
        }

        public static PageRectMm ComputeSlotPaperRectMm(
            PageSetup page,
            int slotIndex,
            PrintOffset? calibrationOffset = null,
            bool includePageMargins = true)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));

            var (gridRow, gridCol) = page.ComputeSlotGridPosition(slotIndex);
            var marginLeft = includePageMargins ? page.MarginLeftMm : 0.0;
            var marginTop = includePageMargins ? page.MarginTopMm : 0.0;
            var offsetX = calibrationOffset?.OffsetXMm ?? 0.0;
            var offsetY = calibrationOffset?.OffsetYMm ?? 0.0;

            var u = marginLeft + (gridCol * (page.LabelWidthMm + page.ColumnGapMm)) + offsetX;
            var v = marginTop + (gridRow * (page.LabelHeightMm + page.RowGapMm)) + offsetY;
            var w = page.LabelWidthMm;
            var h = page.LabelHeightMm;

            return TransformToEffectivePageRect(page, u, v, w, h, includePageMargins);
        }

        public static PageRectMm ComputeElementPaperBoundsMm(
            PageSetup page,
            PrintOffset? calibrationOffset,
            LabelElement element,
            int slotIndex,
            bool includePageMargins = true)
        {
            if (page == null) throw new ArgumentNullException(nameof(page));
            if (element == null) throw new ArgumentNullException(nameof(element));

            var (gridRow, gridCol) = page.ComputeSlotGridPosition(slotIndex);
            var marginLeft = includePageMargins ? page.MarginLeftMm : 0.0;
            var marginTop = includePageMargins ? page.MarginTopMm : 0.0;
            var offsetX = calibrationOffset?.OffsetXMm ?? 0.0;
            var offsetY = calibrationOffset?.OffsetYMm ?? 0.0;

            // 在本项目中，LabelElement 的 XMm/YMm/WidthMm/HeightMm 已是模板画布坐标系下的外接框坐标
            var u = marginLeft + (gridCol * (page.LabelWidthMm + page.ColumnGapMm)) + offsetX + element.XMm;
            var v = marginTop + (gridRow * (page.LabelHeightMm + page.RowGapMm)) + offsetY + element.YMm;
            var w = Math.Max(0.0, element.WidthMm);
            var h = Math.Max(0.0, element.HeightMm);

            return TransformToEffectivePageRect(page, u, v, w, h, includePageMargins);
        }

        public static PrintableAreaRiskEvaluation EvaluatePrintableAreaRisk(
            PageSetup? page,
            PrintOffset? calibrationOffset,
            IReadOnlyList<LabelElement>? elements,
            PrinterMediaInfo? media)
        {
            if (page == null ||
                media == null ||
                !media.IsAvailable ||
                !media.IsHardwareDpiMeasured ||
                media.DpiX <= 0 ||
                media.DpiY <= 0 ||
                (media.PhysicalOffsetXDots <= 0 && media.PhysicalOffsetYDots <= 0))
            {
                return PrintableAreaRiskEvaluation.None;
            }

            var unprintableLeftMm = media.PhysicalOffsetXDots > 0
                ? media.PhysicalOffsetXDots * 25.4 / media.DpiX
                : 0.0;
            var unprintableTopMm = media.PhysicalOffsetYDots > 0
                ? media.PhysicalOffsetYDots * 25.4 / media.DpiY
                : 0.0;

            var checkLeft = unprintableLeftMm > 0.0;
            var checkTop = unprintableTopMm > 0.0;

            var hasValidElements = false;
            if (elements != null && elements.Count > 0)
            {
                for (var i = 0; i < elements.Count; i++)
                {
                    if (elements[i] != null)
                    {
                        hasValidElements = true;
                        break;
                    }
                }
            }

            if (!hasValidElements)
            {
                return new PrintableAreaRiskEvaluation(
                    hasReliablePrintableArea: true,
                    unprintableLeftMm: unprintableLeftMm,
                    unprintableTopMm: unprintableTopMm,
                    isLeftRisk: false,
                    isTopRisk: false,
                    warningText: string.Empty);
            }

            var isLeftRisk = false;
            var isTopRisk = false;
            var totalSlots = Math.Max(1, Math.Min(PageSetup.MaxSlotsPerPage, page.SlotsPerPage));

            for (var slotIdx = 0; slotIdx < totalSlots; slotIdx++)
            {
                for (var i = 0; i < elements!.Count; i++)
                {
                    var el = elements[i];
                    if (el == null) continue;

                    var bounds = ComputeElementPaperBoundsMm(page, calibrationOffset, el, slotIdx, includePageMargins: true);
                    if (checkLeft && bounds.XMm < unprintableLeftMm - PrintableAreaToleranceMm)
                    {
                        isLeftRisk = true;
                    }
                    if (checkTop && bounds.YMm < unprintableTopMm - PrintableAreaToleranceMm)
                    {
                        isTopRisk = true;
                    }

                    if ((!checkLeft || isLeftRisk) && (!checkTop || isTopRisk))
                    {
                        break;
                    }
                }

                if ((!checkLeft || isLeftRisk) && (!checkTop || isTopRisk))
                {
                    break;
                }
            }

            var warningText = string.Empty;
            if (isLeftRisk && isTopRisk)
            {
                warningText = string.Format(
                    CultureInfo.InvariantCulture,
                    "⚠ 当前内容进入设备不可打印区（左侧 {0:0.##} mm、顶部 {1:0.##} mm），边缘可能被物理裁切；仍可继续打印",
                    unprintableLeftMm,
                    unprintableTopMm);
            }
            else if (isLeftRisk)
            {
                warningText = string.Format(
                    CultureInfo.InvariantCulture,
                    "⚠ 当前内容进入设备不可打印区（左侧 {0:0.##} mm），边缘可能被物理裁切；仍可继续打印",
                    unprintableLeftMm);
            }
            else if (isTopRisk)
            {
                warningText = string.Format(
                    CultureInfo.InvariantCulture,
                    "⚠ 当前内容进入设备不可打印区（顶部 {0:0.##} mm），边缘可能被物理裁切；仍可继续打印",
                    unprintableTopMm);
            }

            return new PrintableAreaRiskEvaluation(
                hasReliablePrintableArea: true,
                unprintableLeftMm: unprintableLeftMm,
                unprintableTopMm: unprintableTopMm,
                isLeftRisk: isLeftRisk,
                isTopRisk: isTopRisk,
                warningText: warningText);
        }

        private static PageRectMm TransformToEffectivePageRect(
            PageSetup page,
            double u,
            double v,
            double w,
            double h,
            bool includePageMargins)
        {
            if (page.Orientation == PageOrientation.Landscape)
            {
                var unrotH = includePageMargins ? page.TotalPaperHeightMm : page.TotalColumnHeightMm;
                return new PageRectMm(
                    xMm: unrotH - (v + h),
                    yMm: u,
                    widthMm: h,
                    heightMm: w);
            }

            return new PageRectMm(u, v, w, h);
        }
    }
}
