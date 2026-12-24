using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Rendering;
using SkiaSharp;

namespace LabelCraft.Desktop.Services;

/// <summary>
/// 元素四边（左、上、右、下）到标签边框的距离（毫米）。
/// </summary>
public readonly record struct MarginDistancesMm(
    double LeftMm,
    double TopMm,
    double RightMm,
    double BottomMm);

/// <summary>
/// 单个元素的边框距离测量结果（包含元素外框边距与文字/条码实际渲染墨迹净边距）。
/// </summary>
public sealed record ElementMarginMeasurement(
    string ElementId,
    string ElementName,
    string ElementKind,
    double BoxLeftMm,
    double BoxTopMm,
    double BoxRightMm,
    double BoxBottomMm,
    MarginDistancesMm BoxMargins,
    bool HasDistinctInkBounds,
    double InkLeftMm,
    double InkTopMm,
    double InkRightMm,
    double InkBottomMm,
    MarginDistancesMm InkMargins);

/// <summary>
/// 画布内临时测距标尺（仅存于标签页内存会话中，不序列化、不置脏、不打印）。
/// </summary>
public sealed class TemporaryRulerLine
{
    public Guid Id { get; } = Guid.NewGuid();
    public double StartXMm { get; set; }
    public double StartYMm { get; set; }
    public double EndXMm { get; set; }
    public double EndYMm { get; set; }
    public string? StartSnapLabel { get; set; }
    public string? EndSnapLabel { get; set; }

    public double DeltaXMm => Math.Abs(EndXMm - StartXMm);
    public double DeltaYMm => Math.Abs(EndYMm - StartYMm);
    public double DistanceMm => Math.Sqrt(DeltaXMm * DeltaXMm + DeltaYMm * DeltaYMm);
}

/// <summary>
/// 边缘毫米标尺可见刻度项。
/// </summary>
public readonly record struct RulerTickItem(
    double Mm,
    double PixelPosition,
    bool IsMajor,
    bool IsMid,
    string? Label);

/// <summary>
/// 边缘毫米标尺可见刻度计算结果。
/// </summary>
public sealed record VisibleRulerTicksResult(
    double MinorStepMm,
    double MajorStepMm,
    IReadOnlyList<RulerTickItem> Ticks);

/// <summary>
/// 测距端点吸附计算结果。
/// </summary>
public readonly record struct MeasureSnapResult(
    double XMm,
    double YMm,
    bool SnappedX,
    bool SnappedY,
    string? SnapLabel);

/// <summary>
/// 画布无上限缩放步进、可见区刻度裁剪、元素/文字/条码墨迹边距计算及临时测距吸附服务。
/// </summary>
public static class CanvasMeasurementRulerService
{
    public const double MinCanvasZoom = 0.25;
    private const double InkDistinctThresholdMm = 0.05;
    private const double MaxInkMeasurePixels = 4_000_000.0;

    /// <summary>
    /// 校验并归一化画布缩放倍率：无最大上限，保留 25% 下限并拒绝 NaN/Infinity。
    /// </summary>
    public static bool TryNormalizeZoomFactor(double? requestedZoom, out double? normalizedZoom)
    {
        if (!requestedZoom.HasValue)
        {
            normalizedZoom = null;
            return true;
        }

        var v = requestedZoom.Value;
        if (!double.IsFinite(v))
        {
            normalizedZoom = null;
            return false;
        }

        var clamped = Math.Max(MinCanvasZoom, v);
        normalizedZoom = Math.Round(clamped, 2, MidpointRounding.AwayFromZero);
        return true;
    }

    /// <summary>
    /// 计算放大一步的目标倍率（低倍率 25% 步进，高倍率自动增大步进）。
    /// </summary>
    public static double ComputeZoomInTarget(double currentZoom)
    {
        if (!double.IsFinite(currentZoom) || currentZoom <= 0)
        {
            currentZoom = 1.0;
        }

        var step = GetZoomInStep(currentZoom);
        var next = Math.Floor((currentZoom + 1e-6) / step) * step + step;
        return Math.Round(Math.Max(MinCanvasZoom, next), 2, MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// 计算缩小一步的目标倍率（与放大步进对称，保底 25%）。
    /// </summary>
    public static double ComputeZoomOutTarget(double currentZoom)
    {
        if (!double.IsFinite(currentZoom) || currentZoom <= 0)
        {
            currentZoom = 1.0;
        }

        var step = GetZoomOutStep(currentZoom);
        var next = Math.Ceiling((currentZoom - 1e-6) / step) * step - step;
        return Math.Round(Math.Max(MinCanvasZoom, next), 2, MidpointRounding.AwayFromZero);
    }

    public static double GetZoomInStep(double currentZoom)
    {
        if (!double.IsFinite(currentZoom) || currentZoom < 2.0 - 1e-6) return 0.25;
        if (currentZoom < 4.0 - 1e-6) return 0.50;
        if (currentZoom < 10.0 - 1e-6) return 1.00;
        if (currentZoom < 20.0 - 1e-6) return 2.00;
        return Math.Max(2.0, Math.Round(currentZoom * 0.25, 0, MidpointRounding.AwayFromZero));
    }

    public static double GetZoomOutStep(double currentZoom)
    {
        if (!double.IsFinite(currentZoom) || currentZoom <= 2.0 + 1e-6) return 0.25;
        if (currentZoom <= 4.0 + 1e-6) return 0.50;
        if (currentZoom <= 10.0 + 1e-6) return 1.00;
        if (currentZoom <= 20.0 + 1e-6) return 2.00;
        return Math.Max(2.0, Math.Round(currentZoom * 0.20, 0, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// 仅计算当前视口可见区间内的毫米刻度，随倍率自动加密至 0.5mm / 0.1mm。
    /// </summary>
    public static VisibleRulerTicksResult ComputeVisibleRulerTicks(
        double originPx,
        double surfaceSpanPx,
        double lengthMm,
        double viewportSpanPx,
        double overscanPx = 32.0)
    {
        if (!double.IsFinite(originPx) || !double.IsFinite(surfaceSpanPx) ||
            !double.IsFinite(lengthMm) || !double.IsFinite(viewportSpanPx) ||
            surfaceSpanPx <= 0 || lengthMm <= 0 || viewportSpanPx <= 0)
        {
            return new VisibleRulerTicksResult(1.0, 10.0, Array.Empty<RulerTickItem>());
        }

        var pxPerMm = surfaceSpanPx / lengthMm;
        if (!double.IsFinite(pxPerMm) || pxPerMm <= 0)
        {
            return new VisibleRulerTicksResult(1.0, 10.0, Array.Empty<RulerTickItem>());
        }

        double minorStepMm;
        double midStepMm;
        double majorStepMm;

        if (pxPerMm < 1.8)
        {
            minorStepMm = 5.0;
            midStepMm = 10.0;
            majorStepMm = 20.0;
        }
        else if (pxPerMm < 8.0)
        {
            minorStepMm = 1.0;
            midStepMm = 5.0;
            majorStepMm = 10.0;
        }
        else if (pxPerMm < 24.0)
        {
            minorStepMm = 1.0;
            midStepMm = 5.0;
            majorStepMm = 5.0;
        }
        else if (pxPerMm < 60.0)
        {
            minorStepMm = 0.5;
            midStepMm = 1.0;
            majorStepMm = 5.0;
        }
        else if (pxPerMm < 140.0)
        {
            minorStepMm = 0.1;
            midStepMm = 0.5;
            majorStepMm = 1.0;
        }
        else
        {
            minorStepMm = 0.1;
            midStepMm = 0.5;
            majorStepMm = 0.5;
        }

        var visMinMm = Math.Max(0.0, (-overscanPx - originPx) / pxPerMm);
        var visMaxMm = Math.Min(lengthMm, (viewportSpanPx + overscanPx - originPx) / pxPerMm);
        if (visMaxMm < visMinMm - 1e-9)
        {
            return new VisibleRulerTicksResult(minorStepMm, majorStepMm, Array.Empty<RulerTickItem>());
        }

        var startIdx = Math.Max(0, (int)Math.Floor(visMinMm / minorStepMm + 1e-9));
        var endIdx = (int)Math.Floor(visMaxMm / minorStepMm + 1e-9);
        var maxAllowedIdx = (int)Math.Floor(lengthMm / minorStepMm + 1e-9);
        endIdx = Math.Min(endIdx, maxAllowedIdx);

        // 防极端异常参数产生过多刻度元素
        const int maxVisibleTicks = 800;
        var spanCount = endIdx - startIdx + 1;
        if (spanCount > maxVisibleTicks)
        {
            endIdx = startIdx + maxVisibleTicks - 1;
        }

        var midRatio = Math.Max(1, (int)Math.Round(midStepMm / minorStepMm));
        var majorRatio = Math.Max(1, (int)Math.Round(majorStepMm / minorStepMm));

        var ticks = new List<RulerTickItem>(Math.Max(0, endIdx - startIdx + 1));
        for (var idx = startIdx; idx <= endIdx; idx++)
        {
            var mm = Math.Round(idx * minorStepMm, 4);
            if (mm > lengthMm + 1e-6) break;

            var px = originPx + (mm / lengthMm) * surfaceSpanPx;
            if (px < -overscanPx - 0.5 || px > viewportSpanPx + overscanPx + 0.5) continue;

            var isMajor = idx % majorRatio == 0;
            var isMid = idx % midRatio == 0;
            string? label = isMajor ? FormatRulerMmLabel(mm) : null;
            ticks.Add(new RulerTickItem(mm, px, isMajor, isMid, label));
        }

        return new VisibleRulerTicksResult(minorStepMm, majorStepMm, ticks);
    }

    private static string FormatRulerMmLabel(double mm)
    {
        var rounded = Math.Round(mm, 2);
        return Math.Abs(rounded - Math.Round(rounded)) < 1e-4
            ? ((int)Math.Round(rounded)).ToString(CultureInfo.InvariantCulture)
            : rounded.ToString("0.#", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// 计算元素外框（考虑旋转后的可视化外接框）到标签四边框的毫米距离。
    /// </summary>
    public static (double LeftMm, double TopMm, double RightMm, double BottomMm) GetElementVisualBoxMm(
        LabelElement element,
        LabelTemplate template)
    {
        var w = element.WidthMm;
        var h = element.HeightMm;
        if (element.Rotation == RotationDegrees.Deg90 || element.Rotation == RotationDegrees.Deg270)
        {
            (w, h) = (h, w);
        }

        var left = element.XMm;
        var top = element.YMm;
        var right = left + Math.Max(0, w);
        var bottom = top + Math.Max(0, h);
        return (left, top, right, bottom);
    }

    /// <summary>
    /// 计算单个元素的外框四边距；对文字与条码额外按实际渲染墨迹（含可见 HRI）计算真实净边距。
    /// </summary>
    public static ElementMarginMeasurement MeasureElementMargins(
        LabelElement element,
        LabelTemplate effectiveTemplate,
        ExpandedLabelData? expandedData,
        IReadOnlyDictionary<string, byte[]>? assets,
        SkiaLabelRenderer? renderer)
    {
        var pageW = Math.Max(0.01, effectiveTemplate.Page.LabelWidthMm);
        var pageH = Math.Max(0.01, effectiveTemplate.Page.LabelHeightMm);

        var (boxLeft, boxTop, boxRight, boxBottom) = GetElementVisualBoxMm(element, effectiveTemplate);
        var boxMargins = new MarginDistancesMm(
            LeftMm: RoundMm(boxLeft),
            TopMm: RoundMm(boxTop),
            RightMm: RoundMm(pageW - boxRight),
            BottomMm: RoundMm(pageH - boxBottom));

        var inkLeft = boxLeft;
        var inkTop = boxTop;
        var inkRight = boxRight;
        var inkBottom = boxBottom;
        var hasDistinctInk = false;

        if ((element is TextElement || element is BarcodeElement) &&
            renderer != null &&
            expandedData != null)
        {
            if (TryMeasureRenderedInkBoundsMm(
                    element,
                    effectiveTemplate,
                    expandedData,
                    assets,
                    renderer,
                    out var measuredLeft,
                    out var measuredTop,
                    out var measuredRight,
                    out var measuredBottom))
            {
                inkLeft = measuredLeft;
                inkTop = measuredTop;
                inkRight = measuredRight;
                inkBottom = measuredBottom;

                hasDistinctInk =
                    Math.Abs(inkLeft - boxLeft) >= InkDistinctThresholdMm ||
                    Math.Abs(inkTop - boxTop) >= InkDistinctThresholdMm ||
                    Math.Abs(inkRight - boxRight) >= InkDistinctThresholdMm ||
                    Math.Abs(inkBottom - boxBottom) >= InkDistinctThresholdMm;
            }
        }

        var inkMargins = new MarginDistancesMm(
            LeftMm: RoundMm(inkLeft),
            TopMm: RoundMm(inkTop),
            RightMm: RoundMm(pageW - inkRight),
            BottomMm: RoundMm(pageH - inkBottom));

        var kind = element.GetType().Name;
        var displayName = string.IsNullOrWhiteSpace(element.Name) ? kind : element.Name;
        return new ElementMarginMeasurement(
            ElementId: element.Id,
            ElementName: displayName,
            ElementKind: kind,
            BoxLeftMm: boxLeft,
            BoxTopMm: boxTop,
            BoxRightMm: boxRight,
            BoxBottomMm: boxBottom,
            BoxMargins: boxMargins,
            HasDistinctInkBounds: hasDistinctInk,
            InkLeftMm: inkLeft,
            InkTopMm: inkTop,
            InkRightMm: inkRight,
            InkBottomMm: inkBottom,
            InkMargins: inkMargins);
    }

    /// <summary>
    /// 独立渲染单个元素并扫描非白像素，取得实际墨迹（文字笔画、条码黑条/模块及可见 HRI）在设计坐标系中的毫米包围盒。
    /// </summary>
    internal static bool TryMeasureRenderedInkBoundsMm(
        LabelElement element,
        LabelTemplate effectiveTemplate,
        ExpandedLabelData expandedData,
        IReadOnlyDictionary<string, byte[]>? assets,
        SkiaLabelRenderer renderer,
        out double inkLeftMm,
        out double inkTopMm,
        out double inkRightMm,
        out double inkBottomMm)
    {
        inkLeftMm = 0;
        inkTopMm = 0;
        inkRightMm = 0;
        inkBottomMm = 0;

        var pageW = effectiveTemplate.Page.LabelWidthMm;
        var pageH = effectiveTemplate.Page.LabelHeightMm;
        if (pageW <= 0 || pageH <= 0)
        {
            return false;
        }

        var wIn = pageW / 25.4;
        var hIn = pageH / 25.4;
        var areaSqIn = Math.Max(0.01, wIn * hIn);
        var maxSafeDpi = (int)Math.Floor(Math.Sqrt(MaxInkMeasurePixels / areaSqIn));
        var measureDpi = Math.Max(150, Math.Min(300, maxSafeDpi));

        var singleTemplate = new LabelTemplate
        {
            Name = effectiveTemplate.Name,
            Page = new PageSetup
            {
                LabelWidthMm = pageW,
                LabelHeightMm = pageH,
                Columns = 1,
                ColumnGapMm = 0
            },
            Fields = effectiveTemplate.Fields,
            Elements = new List<LabelElement> { element }
        };

        try
        {
            using var bitmap = renderer.RenderLabel(
                singleTemplate,
                expandedData,
                assets,
                new LabelCraft.Rendering.RenderOptions
                {
                    Dpi = measureDpi,
                    Mode = RenderMode.Preview,
                    ThrowOnMissingFont = false,
                    ThrowOnTextOverflow = false,
                    ThrowOnLowBarcodeClarity = false,
                    ThrowOnBarcodeDataInvalid = false
                });

            if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return false;
            }

            var width = bitmap.Width;
            var height = bitmap.Height;
            var minX = width;
            var minY = height;
            var maxX = -1;
            var maxY = -1;

            var pixels = bitmap.Pixels;
            if (pixels == null || pixels.Length < width * height)
            {
                return false;
            }

            for (var y = 0; y < height; y++)
            {
                var rowOffset = y * width;
                for (var x = 0; x < width; x++)
                {
                    var px = pixels[rowOffset + x];
                    if (px.Alpha > 10 && (px.Red < 245 || px.Green < 245 || px.Blue < 245))
                    {
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            if (maxX < minX || maxY < minY)
            {
                return false;
            }

            inkLeftMm = (minX / (double)width) * pageW;
            inkTopMm = (minY / (double)height) * pageH;
            inkRightMm = ((maxX + 1) / (double)width) * pageW;
            inkBottomMm = ((maxY + 1) / (double)height) * pageH;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 测距工具端点吸附：优先吸附标签四边框与画布元素边缘（及已测量的墨迹边缘）。
    /// </summary>
    public static MeasureSnapResult SnapMeasurePoint(
        double rawXMm,
        double rawYMm,
        LabelTemplate template,
        double snapToleranceMm,
        IReadOnlyList<ElementMarginMeasurement>? inkMeasurements = null)
    {
        var pageW = Math.Max(0.01, template.Page.LabelWidthMm);
        var pageH = Math.Max(0.01, template.Page.LabelHeightMm);

        var clampedX = Math.Clamp(rawXMm, 0.0, pageW);
        var clampedY = Math.Clamp(rawYMm, 0.0, pageH);

        var tol = Math.Max(0.01, snapToleranceMm);

        var bestX = clampedX;
        var bestDistX = tol + 1e-6;
        string? snapLabelX = null;

        void TrySnapX(double candidate, string label)
        {
            var d = Math.Abs(clampedX - candidate);
            if (d <= bestDistX)
            {
                bestDistX = d;
                bestX = candidate;
                snapLabelX = label;
            }
        }

        var bestY = clampedY;
        var bestDistY = tol + 1e-6;
        string? snapLabelY = null;

        void TrySnapY(double candidate, string label)
        {
            var d = Math.Abs(clampedY - candidate);
            if (d <= bestDistY)
            {
                bestDistY = d;
                bestY = candidate;
                snapLabelY = label;
            }
        }

        // 1. 标签四边框
        TrySnapX(0.0, "左边框");
        TrySnapX(pageW, "右边框");
        TrySnapY(0.0, "上边框");
        TrySnapY(pageH, "下边框");

        // 2. 所有元素外框边缘
        foreach (var el in template.Elements)
        {
            var (l, t, r, b) = GetElementVisualBoxMm(el, template);
            var name = string.IsNullOrWhiteSpace(el.Name) ? el.GetType().Name : el.Name;
            TrySnapX(l, $"{name}左");
            TrySnapX(r, $"{name}右");
            TrySnapY(t, $"{name}上");
            TrySnapY(b, $"{name}下");
        }

        // 3. 选中元素的墨迹边缘（若有）
        if (inkMeasurements != null)
        {
            foreach (var m in inkMeasurements)
            {
                if (!m.HasDistinctInkBounds) continue;
                TrySnapX(m.InkLeftMm, $"{m.ElementName}墨左");
                TrySnapX(m.InkRightMm, $"{m.ElementName}墨右");
                TrySnapY(m.InkTopMm, $"{m.ElementName}墨上");
                TrySnapY(m.InkBottomMm, $"{m.ElementName}墨下");
            }
        }

        var snappedX = snapLabelX != null;
        var snappedY = snapLabelY != null;
        string? combined = (snapLabelX, snapLabelY) switch
        {
            (not null, not null) => $"{snapLabelX} / {snapLabelY}",
            (not null, null) => snapLabelX,
            (null, not null) => snapLabelY,
            _ => null
        };

        return new MeasureSnapResult(
            RoundMm(bestX),
            RoundMm(bestY),
            snappedX,
            snappedY,
            combined);
    }

    /// <summary>
    /// 按 Shift 水平/垂直锁定测距终点。
    /// </summary>
    public static (double EndXMm, double EndYMm) ApplyAxisLock(
        double startXMm,
        double startYMm,
        double endXMm,
        double endYMm,
        bool lockAxis)
    {
        if (!lockAxis)
        {
            return (endXMm, endYMm);
        }

        var dx = Math.Abs(endXMm - startXMm);
        var dy = Math.Abs(endYMm - startYMm);
        return dx >= dy
            ? (endXMm, startYMm)
            : (startXMm, endYMm);
    }

    public static string FormatMm(double mm)
    {
        return $"{Math.Round(mm, 2, MidpointRounding.AwayFromZero):0.##} mm";
    }

    private static double RoundMm(double v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);
}
