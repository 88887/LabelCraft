using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using LabelCraft.Core.Models;
using LabelCraft.Rendering.Fonts;
using SkiaSharp;

namespace LabelCraft.Desktop.Services
{
    public sealed record SymbologyOptionItem(BarcodeSymbology Value, string RawLabel, bool Is2D)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record TextAlignmentOptionItem(TextAlignment Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record TextVerticalAlignmentOptionItem(TextVerticalAlignment Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record TextAutoFitModeOptionItem(TextAutoFitMode Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record HriPositionOptionItem(HriPosition Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record BarcodeHriAlignmentOptionItem(BarcodeHriAlignment Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record LineOrientationOptionItem(LineOrientation Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
        public bool IsHorizontal => Value == LineOrientation.Horizontal;
    }
    public sealed record FontFamilyOptionItem(string FamilyName, string Label, bool IsInstalled);
    public sealed record NullableDoubleOptionItem(double? Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record NullableIntOptionItem(int? Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record IntOptionItem(int Value, string Label);
    public sealed record BoolOptionItem(bool Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record QrStartModeOptionItem(QrStartMode Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record QrErrorCorrectionOptionItem(QrErrorCorrectionLevel Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record BarcodeTextEncodingOptionItem(BarcodeTextEncoding Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record DataMatrixSizeOptionItem(DataMatrixShapeMode Shape, int? FixedWidth, int? FixedHeight, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record DataMatrixPrefixOptionItem(DataMatrixPrefixMode Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record Code128CodeSetOptionItem(Code128CodeSetMode Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record Itf14BearerBarOptionItem(Itf14BearerBarMode Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record ShapeKindOptionItem(ShapeKind Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record ShapeDashStyleOptionItem(ShapeDashStyle Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }
    public sealed record ShapeArcClosureOptionItem(ShapeArcClosure Value, string RawLabel)
    {
        public string Label => LocalizationService.TranslateRuntimeText(RawLabel);
    }

    public sealed record ShapeParameterUiSpec(
        bool UsesCornerRadius,
        string? CornerRadiusLabel,
        bool UsesInnerRatio,
        string? InnerRatioLabel,
        bool UsesAdjustRatio1,
        string? AdjustRatio1Label,
        bool UsesAdjustRatio2,
        string? AdjustRatio2Label,
        bool UsesSides,
        string? SidesLabel,
        bool UsesArcAngles,
        bool UsesDoubleArrow,
        string HintText);

    public sealed record ElementPropertyEditInput(
        string XText,
        string YText,
        string WText,
        string HText,
        RotationDegrees Rotation,
        // Text
        string? FontFamily,
        string? FontSizePtText,
        bool IsBold,
        bool IsItalic,
        TextAlignment Alignment,
        string? LineSpacingText,
        bool WordWrap,
        // Barcode
        BarcodeSymbology Symbology,
        bool ShowHumanReadableText,
        HriPosition HriPosition,
        string? HriFontSizePtText,
        string? HriFontFamily,
        // Image
        bool KeepAspectRatio,
        // Line
        bool LineIsHorizontal,
        string? LineStrokeThicknessText,
        // Rect / Shape
        string? RectStrokeThicknessText,
        string? RectCornerRadiusText,
        ShapeKind? RectShapeKind = null,
        ShapeDashStyle? RectDashStyle = null,
        bool? RectIsFilled = null,
        string? RectInnerRatioText = null,
        string? RectAdjustRatio1Text = null,
        string? RectAdjustRatio2Text = null,
        string? RectSidesText = null,
        string? RectArcStartAngleText = null,
        string? RectArcSweepAngleText = null,
        ShapeArcClosure? RectArcClosure = null,
        bool? RectIsDoubleArrow = null,
        LineOrientation? LineOrientation = null,
        // T2.22 P0 Text extensions
        bool? TextIsUnderline = null,
        bool? TextIsStrikethrough = null,
        string? TextFontScaleXPercentText = null,
        string? TextLetterSpacingMmText = null,
        bool? TextInvertColors = null,
        TextVerticalAlignment? TextVerticalAlignment = null,
        TextAutoFitMode? TextAutoFitMode = null,
        string? TextAutoFitMinFontSizePtText = null,
        string? TextAutoFitMinScaleXPercentText = null,
        bool? TextBorderEnabled = null,
        string? TextBorderWidthMmText = null,
        ShapeDashStyle? TextBorderDashStyle = null,
        string? TextBorderCornerRadiusMmText = null,
        string? TextBorderPaddingMmText = null);

    public sealed record ValidatedElementPropertyPatch(
        double XMm,
        double YMm,
        double WidthMm,
        double HeightMm,
        RotationDegrees? Rotation,
        // Text
        string? FontFamily = null,
        double? FontSizePt = null,
        bool? IsBold = null,
        bool? IsItalic = null,
        TextAlignment? Alignment = null,
        double? LineSpacing = null,
        bool? WordWrap = null,
        // Barcode
        BarcodeSymbology? Symbology = null,
        bool? ShowHumanReadableText = null,
        HriPosition? HriPosition = null,
        double? HriFontSizePt = null,
        string? HriFontFamily = null,
        // Image
        bool? KeepAspectRatio = null,
        // Line
        bool? LineIsHorizontal = null,
        double? LineStrokeThicknessMm = null,
        // Rect / Shape
        double? RectStrokeThicknessMm = null,
        double? RectCornerRadiusMm = null,
        ShapeKind? RectShapeKind = null,
        ShapeDashStyle? RectDashStyle = null,
        bool? RectIsFilled = null,
        double? RectInnerRatio = null,
        double? RectAdjustRatio1 = null,
        double? RectAdjustRatio2 = null,
        int? RectSides = null,
        double? RectArcStartAngleDeg = null,
        double? RectArcSweepAngleDeg = null,
        ShapeArcClosure? RectArcClosure = null,
        bool? RectIsDoubleArrow = null,
        LineOrientation? LineOrientation = null,
        // T2.22 P0 Text extensions
        bool? TextIsUnderline = null,
        bool? TextIsStrikethrough = null,
        double? TextFontScaleXPercent = null,
        double? TextLetterSpacingMm = null,
        bool? TextInvertColors = null,
        TextVerticalAlignment? TextVerticalAlignment = null,
        TextAutoFitMode? TextAutoFitMode = null,
        bool HasTextAutoFitMinFontSizePt = false,
        double? TextAutoFitMinFontSizePt = null,
        bool HasTextAutoFitMinScaleXPercent = false,
        double? TextAutoFitMinScaleXPercent = null,
        bool? TextBorderEnabled = null,
        double? TextBorderWidthMm = null,
        ShapeDashStyle? TextBorderDashStyle = null,
        double? TextBorderCornerRadiusMm = null,
        double? TextBorderPaddingMm = null);

    public static class ElementPropertyService
    {
        public static IReadOnlyList<SymbologyOptionItem> SymbologyOptions { get; } = new[]
        {
            new SymbologyOptionItem(BarcodeSymbology.Code128, "Code 128 (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Code39, "Code 39 (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Ean13, "EAN-13 (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Ean8, "EAN-8 (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.UpcA, "UPC-A (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.UpcE, "UPC-E (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Itf14, "ITF-14 (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Gs1_128, "GS1-128 (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.QrCode, "QR Code (二维)", true),
            new SymbologyOptionItem(BarcodeSymbology.Gs1QrCode, "GS1 QR Code (二维)", true),
            new SymbologyOptionItem(BarcodeSymbology.Aztec, "Aztec Code (二维)", true),
            new SymbologyOptionItem(BarcodeSymbology.DataMatrix, "Data Matrix (二维)", true),
            new SymbologyOptionItem(BarcodeSymbology.Gs1DataMatrix, "GS1 DataMatrix (二维)", true),
            new SymbologyOptionItem(BarcodeSymbology.Pdf417, "PDF417 (二维)", true),
            new SymbologyOptionItem(BarcodeSymbology.Interleaved2Of5, "Interleaved 2-of-5 (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Code93, "Code 93 (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Codabar, "Codabar (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Msi, "MSI Plessey (一维)", false),
            new SymbologyOptionItem(BarcodeSymbology.Plessey, "UK Plessey (一维)", false)
        };

        public static IReadOnlyList<TextAlignmentOptionItem> TextAlignmentOptions { get; } = new[]
        {
            new TextAlignmentOptionItem(TextAlignment.Left, "左对齐"),
            new TextAlignmentOptionItem(TextAlignment.Center, "居中"),
            new TextAlignmentOptionItem(TextAlignment.Right, "右对齐")
        };

        public static IReadOnlyList<TextVerticalAlignmentOptionItem> TextVerticalAlignmentOptions { get; } = new[]
        {
            new TextVerticalAlignmentOptionItem(TextVerticalAlignment.Top, "顶对齐"),
            new TextVerticalAlignmentOptionItem(TextVerticalAlignment.Center, "垂直居中"),
            new TextVerticalAlignmentOptionItem(TextVerticalAlignment.Bottom, "底对齐")
        };

        public static IReadOnlyList<TextAutoFitModeOptionItem> TextAutoFitModeOptions { get; } = new[]
        {
            new TextAutoFitModeOptionItem(TextAutoFitMode.None, "关闭（超框时拦截）"),
            new TextAutoFitModeOptionItem(TextAutoFitMode.ShrinkFontSize, "仅缩小字号"),
            new TextAutoFitModeOptionItem(TextAutoFitMode.ShrinkScaleX, "仅压缩字宽"),
            new TextAutoFitModeOptionItem(TextAutoFitMode.ShrinkFontSizeThenScaleX, "先缩字号再压字宽")
        };

        public static IReadOnlyList<HriPositionOptionItem> HriPositionOptions { get; } = new[]
        {
            new HriPositionOptionItem(HriPosition.Bottom, "条码下方"),
            new HriPositionOptionItem(HriPosition.Top, "条码上方")
        };

        public static IReadOnlyList<BarcodeHriAlignmentOptionItem> BarcodeHriAlignmentOptions { get; } = new[]
        {
            new BarcodeHriAlignmentOptionItem(BarcodeHriAlignment.Center, "居中"),
            new BarcodeHriAlignmentOptionItem(BarcodeHriAlignment.Left, "左对齐"),
            new BarcodeHriAlignmentOptionItem(BarcodeHriAlignment.Right, "右对齐")
        };

        public static IReadOnlyList<NullableDoubleOptionItem> WideToNarrowRatioOptions { get; } = BuildWideToNarrowRatioOptions();
        public static IReadOnlyList<NullableIntOptionItem> QrVersionOptions { get; } = BuildQrVersionOptions();
        public static IReadOnlyList<NullableIntOptionItem> QrMaskOptions { get; } = BuildQrMaskOptions();

        public static IReadOnlyList<QrStartModeOptionItem> QrStartModeOptions { get; } = new[]
        {
            new QrStartModeOptionItem(QrStartMode.Auto, "自动"),
            new QrStartModeOptionItem(QrStartMode.Numeric, "数字"),
            new QrStartModeOptionItem(QrStartMode.Alphanumeric, "字母数字"),
            new QrStartModeOptionItem(QrStartMode.Binary, "二进制"),
            new QrStartModeOptionItem(QrStartMode.Kanji, "日本汉字")
        };

        public static IReadOnlyList<QrErrorCorrectionOptionItem> QrErrorCorrectionOptions { get; } = new[]
        {
            new QrErrorCorrectionOptionItem(QrErrorCorrectionLevel.L, "L - 恢复 7%"),
            new QrErrorCorrectionOptionItem(QrErrorCorrectionLevel.M, "M - 恢复 15%"),
            new QrErrorCorrectionOptionItem(QrErrorCorrectionLevel.Q, "Q - 恢复 25%"),
            new QrErrorCorrectionOptionItem(QrErrorCorrectionLevel.H, "H - 恢复 30%")
        };

        public static IReadOnlyList<BarcodeTextEncodingOptionItem> BarcodeTextEncodingOptions { get; } = new[]
        {
            new BarcodeTextEncodingOptionItem(BarcodeTextEncoding.Utf8, "Unicode (UTF-8)"),
            new BarcodeTextEncodingOptionItem(BarcodeTextEncoding.Gb2312, "简体中文 (GB2312, 936)"),
            new BarcodeTextEncodingOptionItem(BarcodeTextEncoding.ShiftJis, "日语 (SHIFT-JIS, 932)"),
            new BarcodeTextEncodingOptionItem(BarcodeTextEncoding.Iso8859_1, "西欧 (ISO-8859-1)")
        };

        public static IReadOnlyList<DataMatrixSizeOptionItem> DataMatrixSizeOptions { get; } = BuildDataMatrixSizeOptions();

        public static IReadOnlyList<DataMatrixPrefixOptionItem> DataMatrixPrefixOptions { get; } = new[]
        {
            new DataMatrixPrefixOptionItem(DataMatrixPrefixMode.None, "无"),
            new DataMatrixPrefixOptionItem(DataMatrixPrefixMode.Macro05, "Macro 05"),
            new DataMatrixPrefixOptionItem(DataMatrixPrefixMode.Macro06, "Macro 06"),
            new DataMatrixPrefixOptionItem(DataMatrixPrefixMode.Gs1Fnc1, "GS1 FNC1"),
            new DataMatrixPrefixOptionItem(DataMatrixPrefixMode.ReaderProgramming, "阅读器初始化")
        };

        public static IReadOnlyList<NullableIntOptionItem> Pdf417ErrorCorrectionOptions { get; } = BuildNullableRangeOptions(0, 8);
        public static IReadOnlyList<NullableIntOptionItem> Pdf417ColumnOptions { get; } = BuildNullableRangeOptions(1, 30);
        public static IReadOnlyList<NullableIntOptionItem> Pdf417RowOptions { get; } = BuildNullableRangeOptions(3, 90);
        public static IReadOnlyList<IntOptionItem> Pdf417RowHeightOptions { get; } = Enumerable.Range(1, 10)
            .Select(v => new IntOptionItem(v, $"{v}X"))
            .ToArray();

        public static IReadOnlyList<Code128CodeSetOptionItem> Code128CodeSetOptions { get; } = new[]
        {
            new Code128CodeSetOptionItem(Code128CodeSetMode.Auto, "自动"),
            new Code128CodeSetOptionItem(Code128CodeSetMode.CodeSetA, "代码集 A"),
            new Code128CodeSetOptionItem(Code128CodeSetMode.CodeSetB, "代码集 B"),
            new Code128CodeSetOptionItem(Code128CodeSetMode.CodeSetC, "代码集 C")
        };

        public static IReadOnlyList<BoolOptionItem> Code39CharSetOptions { get; } = new[]
        {
            new BoolOptionItem(false, "Code 39 - Regular"),
            new BoolOptionItem(true, "Code 39 - Full ASCII")
        };

        public static IReadOnlyList<Itf14BearerBarOptionItem> Itf14BearerBarOptions { get; } = new[]
        {
            new Itf14BearerBarOptionItem(Itf14BearerBarMode.None, "无"),
            new Itf14BearerBarOptionItem(Itf14BearerBarMode.TopBottom, "顶部和底部横线"),
            new Itf14BearerBarOptionItem(Itf14BearerBarMode.Rectangle, "矩形保护框")
        };

        public static IReadOnlyList<NullableIntOptionItem> AztecLayersOptions { get; } = BuildAztecLayersOptions();

        public static IReadOnlyList<string> CodabarGuardCharOptions { get; } = new[] { "A", "B", "C", "D" };

        private static IReadOnlyList<NullableIntOptionItem> BuildAztecLayersOptions()
        {
            var list = new List<NullableIntOptionItem> { new NullableIntOptionItem(null, "自动") };
            for (var c = 1; c <= 4; c++)
            {
                list.Add(new NullableIntOptionItem(-c, $"紧凑层 {c} (-{c})"));
            }
            for (var s = 1; s <= 32; s++)
            {
                list.Add(new NullableIntOptionItem(s, $"标准层 {s}"));
            }
            return list;
        }

        private static IReadOnlyList<NullableDoubleOptionItem> BuildWideToNarrowRatioOptions()
        {
            var list = new List<NullableDoubleOptionItem> { new NullableDoubleOptionItem(null, "自动") };
            for (var tenth = 20; tenth <= 30; tenth++)
            {
                var r = tenth / 10.0;
                list.Add(new NullableDoubleOptionItem(r, $"{r:0.0}:1"));
            }
            return list;
        }

        private static IReadOnlyList<NullableIntOptionItem> BuildQrVersionOptions()
        {
            var list = new List<NullableIntOptionItem> { new NullableIntOptionItem(null, "自动") };
            for (var v = 1; v <= 40; v++)
            {
                var dim = 17 + (4 * v);
                list.Add(new NullableIntOptionItem(v, $"版本 {v} ({dim}×{dim})"));
            }
            return list;
        }

        private static IReadOnlyList<NullableIntOptionItem> BuildQrMaskOptions()
        {
            var list = new List<NullableIntOptionItem> { new NullableIntOptionItem(null, "自动") };
            for (var m = 0; m <= 7; m++)
            {
                list.Add(new NullableIntOptionItem(m, m.ToString(CultureInfo.InvariantCulture)));
            }
            return list;
        }

        private static IReadOnlyList<NullableIntOptionItem> BuildNullableRangeOptions(int min, int max)
        {
            var list = new List<NullableIntOptionItem> { new NullableIntOptionItem(null, "自动") };
            for (var i = min; i <= max; i++)
            {
                list.Add(new NullableIntOptionItem(i, i.ToString(CultureInfo.InvariantCulture)));
            }
            return list;
        }

        private static IReadOnlyList<DataMatrixSizeOptionItem> BuildDataMatrixSizeOptions()
        {
            var list = new List<DataMatrixSizeOptionItem>
            {
                new DataMatrixSizeOptionItem(DataMatrixShapeMode.AutoSquare, null, null, "自动 - 正方形"),
                new DataMatrixSizeOptionItem(DataMatrixShapeMode.AutoRectangle, null, null, "自动 - 矩形")
            };

            int[] squares = { 10, 12, 14, 16, 18, 20, 22, 24, 26, 32, 36, 40, 44, 48, 52, 64, 72, 80, 88, 96, 104, 120, 132, 144 };
            foreach (var s in squares)
            {
                list.Add(new DataMatrixSizeOptionItem(DataMatrixShapeMode.FixedSize, s, s, $"{s}×{s}"));
            }

            (int h, int w)[] rects = { (8, 18), (8, 32), (12, 26), (12, 36), (16, 36), (16, 48) };
            foreach (var (h, w) in rects)
            {
                list.Add(new DataMatrixSizeOptionItem(DataMatrixShapeMode.FixedSize, w, h, $"{h}×{w} (矩形)"));
            }

            return list;
        }

        public static IReadOnlyList<LineOrientationOptionItem> LineOrientationOptions { get; } = new[]
        {
            new LineOrientationOptionItem(LineOrientation.Horizontal, "水平"),
            new LineOrientationOptionItem(LineOrientation.Vertical, "垂直"),
            new LineOrientationOptionItem(LineOrientation.DiagonalTopLeftToBottomRight, "左上到右下 (↘)"),
            new LineOrientationOptionItem(LineOrientation.DiagonalBottomLeftToTopRight, "左下到右上 (↗)")
        };

        public static IReadOnlyList<ShapeKindOptionItem> ShapeKindOptions { get; } = new[]
        {
            new ShapeKindOptionItem(ShapeKind.Rectangle, "矩形"),
            new ShapeKindOptionItem(ShapeKind.RoundedRectangle, "圆角矩形"),
            new ShapeKindOptionItem(ShapeKind.ChamferedRectangle, "斜角矩形"),
            new ShapeKindOptionItem(ShapeKind.Ellipse, "椭圆 / 圆形"),
            new ShapeKindOptionItem(ShapeKind.Ring, "圆环"),
            new ShapeKindOptionItem(ShapeKind.IsoscelesTriangle, "等腰三角形"),
            new ShapeKindOptionItem(ShapeKind.RightTriangle, "直角三角形"),
            new ShapeKindOptionItem(ShapeKind.Trapezoid, "梯形"),
            new ShapeKindOptionItem(ShapeKind.Parallelogram, "平行四边形"),
            new ShapeKindOptionItem(ShapeKind.Cross, "十字形"),
            new ShapeKindOptionItem(ShapeKind.Prohibition, "禁止符"),
            new ShapeKindOptionItem(ShapeKind.CornerBrackets, "角标"),
            new ShapeKindOptionItem(ShapeKind.LineArrow, "线箭头"),
            new ShapeKindOptionItem(ShapeKind.BlockArrow, "块箭头"),
            new ShapeKindOptionItem(ShapeKind.Arc, "圆弧 / 扇形"),
            new ShapeKindOptionItem(ShapeKind.Diamond, "菱形"),
            new ShapeKindOptionItem(ShapeKind.RegularPolygon, "正多边形"),
            new ShapeKindOptionItem(ShapeKind.Star, "星形 (五角星)")
        };

        public static IReadOnlyList<ShapeDashStyleOptionItem> ShapeDashStyleOptions { get; } = new[]
        {
            new ShapeDashStyleOptionItem(ShapeDashStyle.Solid, "实线"),
            new ShapeDashStyleOptionItem(ShapeDashStyle.Dash, "虚线"),
            new ShapeDashStyleOptionItem(ShapeDashStyle.Dot, "点线"),
            new ShapeDashStyleOptionItem(ShapeDashStyle.DashDot, "点划线")
        };

        public static IReadOnlyList<ShapeArcClosureOptionItem> ShapeArcClosureOptions { get; } = new[]
        {
            new ShapeArcClosureOptionItem(ShapeArcClosure.Chord, "弦形（半圆）"),
            new ShapeArcClosureOptionItem(ShapeArcClosure.Pie, "扇形（圆心闭合）"),
            new ShapeArcClosureOptionItem(ShapeArcClosure.Open, "开放圆弧（不闭合）")
        };

        public static ShapeParameterUiSpec GetShapeParameterUiSpec(ShapeKind kind) => kind switch
        {
            ShapeKind.Rectangle => new ShapeParameterUiSpec(
                UsesCornerRadius: true, CornerRadiusLabel: "圆角半径 (mm)",
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: false, AdjustRatio1Label: null,
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "圆角半径 ≥ 0 mm（0 表示直角矩形，超出宽高一半时渲染自动安全钳位）。"),
            ShapeKind.RoundedRectangle => new ShapeParameterUiSpec(
                UsesCornerRadius: true, CornerRadiusLabel: "圆角半径 (mm)",
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: false, AdjustRatio1Label: null,
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "圆角半径 ≥ 0 mm，超出宽高一半时渲染自动安全钳位。"),
            ShapeKind.ChamferedRectangle => new ShapeParameterUiSpec(
                UsesCornerRadius: true, CornerRadiusLabel: "斜角半径 (mm)",
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: false, AdjustRatio1Label: null,
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "斜角切边半径 ≥ 0 mm，超出宽高一半时渲染自动安全钳位。"),
            ShapeKind.Ring => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: true, InnerRatioLabel: "内径比例 (0.10~0.90)",
                UsesAdjustRatio1: false, AdjustRatio1Label: null,
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "圆环内径与外径之比，合法范围 0.10 ~ 0.90（默认 0.50），中空区域严格留白。"),
            ShapeKind.Trapezoid => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: true, AdjustRatio1Label: "上底缩进比例 (0.00~0.45)",
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "梯形上底左右单侧缩进比例，合法范围 0.00 ~ 0.45（默认 0.20）。"),
            ShapeKind.Parallelogram => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: true, AdjustRatio1Label: "倾斜比例 (0.00~0.45)",
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "平行四边形水平斜切比例，合法范围 0.00 ~ 0.45（默认 0.20）。"),
            ShapeKind.Cross => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: true, AdjustRatio1Label: "臂宽比例 (0.10~0.80)",
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "十字形横竖臂宽占外框比例，合法范围 0.10 ~ 0.80（默认 0.34）。"),
            ShapeKind.Prohibition => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: true, AdjustRatio1Label: "环杠宽比例 (0.05~0.35)",
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "禁止符外环与 45° 斜杠宽度比例，合法范围 0.05 ~ 0.35（默认 0.16）。"),
            ShapeKind.CornerBrackets => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: true, AdjustRatio1Label: "角臂长比例 (0.05~0.45)",
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "四角定位框臂长比例，合法范围 0.05 ~ 0.45（默认 0.25）；开放图形仅支持描边。"),
            ShapeKind.LineArrow => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: true, AdjustRatio1Label: "箭头长比例 (0.10~0.60)",
                UsesAdjustRatio2: true, AdjustRatio2Label: "箭头宽比例 (0.15~1.00)",
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: true,
                HintText: "线箭头支持单向/双向切换及箭头长宽比例微调；开放图形仅支持描边。"),
            ShapeKind.BlockArrow => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: true, AdjustRatio1Label: "箭杆宽比例 (0.15~0.85)",
                UsesAdjustRatio2: true, AdjustRatio2Label: "箭头长比例 (0.15~0.70)",
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: true,
                HintText: "块箭头支持单向/双向切换、箭杆宽与箭头长比例微调及 1bpp 黑白填充。"),
            ShapeKind.RegularPolygon => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: false, AdjustRatio1Label: null,
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: true, SidesLabel: "边数 (3~12)",
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "正多边形边数为 3 ~ 12 的整数（默认 6 边形）。"),
            ShapeKind.Star => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: true, InnerRatioLabel: "内径比例 (0.10~0.90)",
                UsesAdjustRatio1: false, AdjustRatio1Label: null,
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: true, SidesLabel: "角数 (3~12)",
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "星形角数为 3 ~ 12 的整数（默认 5），内径比例 0.10 ~ 0.90（默认 0.40）。"),
            ShapeKind.Arc => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: false, AdjustRatio1Label: null,
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: true, UsesDoubleArrow: false,
                HintText: "起始角 0~360°（默认 180°）、扫描角 1~360°（默认 180°）；开放圆弧不支持实心填充。"),
            _ => new ShapeParameterUiSpec(
                UsesCornerRadius: false, CornerRadiusLabel: null,
                UsesInnerRatio: false, InnerRatioLabel: null,
                UsesAdjustRatio1: false, AdjustRatio1Label: null,
                UsesAdjustRatio2: false, AdjustRatio2Label: null,
                UsesSides: false, SidesLabel: null,
                UsesArcAngles: false, UsesDoubleArrow: false,
                HintText: "该形状无额外几何参数，可直接调整外框宽高、四向旋转与 1bpp 线条/填充样式。")
        };

        public static bool SupportsRotation(LabelElement? element)
            => element != null;

        public static IReadOnlyList<FontFamilyOptionItem> BuildFontFamilyOptions(
            string? currentFontFamily,
            IFontChecker? fontChecker = null)
        {
            var installed = SKFontManager.Default.FontFamilies
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();

            var options = new List<FontFamilyOptionItem>(installed.Count + 1);
            var trimmedCurrent = (currentFontFamily ?? string.Empty).Trim();

            if (!string.IsNullOrEmpty(trimmedCurrent))
            {
                var isInstalled = fontChecker != null
                    ? fontChecker.IsFontInstalled(trimmedCurrent)
                    : installed.Contains(trimmedCurrent, StringComparer.OrdinalIgnoreCase);

                if (!installed.Contains(trimmedCurrent, StringComparer.OrdinalIgnoreCase))
                {
                    var label = isInstalled ? trimmedCurrent : $"{trimmedCurrent} (本机未安装)";
                    options.Add(new FontFamilyOptionItem(trimmedCurrent, label, isInstalled));
                }
            }

            foreach (var fam in installed)
            {
                options.Add(new FontFamilyOptionItem(fam, fam, true));
            }

            return options;
        }

        public static bool TryValidate(
            LabelElement element,
            ElementPropertyEditInput input,
            out ValidatedElementPropertyPatch? patch,
            out string? errorMessage)
        {
            patch = null;
            errorMessage = null;

            if (element == null)
            {
                errorMessage = "未选中可编辑的元素。";
                return false;
            }

            if (!TryParseFinite(input.XText, out var x) ||
                !TryParseFinite(input.YText, out var y) ||
                !TryParseFinite(input.WText, out var w) || w <= 0 ||
                !TryParseFinite(input.HText, out var h) || h <= 0)
            {
                errorMessage = "请输入有效的毫米坐标和正数尺寸。";
                return false;
            }

            RotationDegrees? rotation = SupportsRotation(element) ? input.Rotation : null;

            switch (element)
            {
                case TextElement existingText:
                {
                    var fontFamily = (input.FontFamily ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(fontFamily))
                    {
                        errorMessage = "请选择文字字体。";
                        return false;
                    }

                    if (!TryParseFinite(input.FontSizePtText, out var fontSizePt) || fontSizePt <= 0)
                    {
                        errorMessage = "文字字号（pt）必须为大于 0 的有效数值。";
                        return false;
                    }

                    if (!TryParseFinite(input.LineSpacingText, out var lineSpacing) || lineSpacing <= 0)
                    {
                        errorMessage = "行距倍数必须为大于 0 的有效数值。";
                        return false;
                    }

                    var scaleX = existingText.FontScaleXPercent;
                    if (input.TextFontScaleXPercentText != null)
                    {
                        if (!TryParseFinite(input.TextFontScaleXPercentText, out scaleX) ||
                            scaleX < TextElement.MinFontScaleXPercent ||
                            scaleX > TextElement.MaxFontScaleXPercent)
                        {
                            errorMessage = $"水平字宽缩放比例必须在 {TextElement.MinFontScaleXPercent:0}% 到 {TextElement.MaxFontScaleXPercent:0}% 之间。";
                            return false;
                        }
                    }

                    var letterSpacingMm = existingText.LetterSpacingMm;
                    if (input.TextLetterSpacingMmText != null)
                    {
                        if (!TryParseFinite(input.TextLetterSpacingMmText, out letterSpacingMm) ||
                            letterSpacingMm < TextElement.MinLetterSpacingMm ||
                            letterSpacingMm > TextElement.MaxLetterSpacingMm)
                        {
                            errorMessage = $"字符间距（mm）必须在 {TextElement.MinLetterSpacingMm:0} 到 {TextElement.MaxLetterSpacingMm:0} 之间。";
                            return false;
                        }
                    }

                    var hasMinFont = input.TextAutoFitMinFontSizePtText != null;
                    double? minFontPt = existingText.AutoFitMinFontSizePt;
                    if (hasMinFont)
                    {
                        var trimmedMinFont = input.TextAutoFitMinFontSizePtText!.Trim();
                        if (string.IsNullOrEmpty(trimmedMinFont))
                        {
                            minFontPt = null;
                        }
                        else if (!TryParseFinite(trimmedMinFont, out var parsedMinFont) || parsedMinFont <= 0 || parsedMinFont > fontSizePt + 1e-6)
                        {
                            errorMessage = "自动调整最小字号（pt）必须大于 0 且不超过当前字号（留空则采用默认 4 pt）。";
                            return false;
                        }
                        else
                        {
                            minFontPt = parsedMinFont;
                        }
                    }
                    else if (minFontPt.HasValue && minFontPt.Value > fontSizePt + 1e-6)
                    {
                        // Clamp existing AutoFit floor down when fontSizePt is reduced from quick inspector
                        minFontPt = fontSizePt;
                        hasMinFont = true;
                    }

                    var hasMinScale = input.TextAutoFitMinScaleXPercentText != null;
                    double? minScaleX = existingText.AutoFitMinScaleXPercent;
                    if (hasMinScale)
                    {
                        var trimmedMinScale = input.TextAutoFitMinScaleXPercentText!.Trim();
                        if (string.IsNullOrEmpty(trimmedMinScale))
                        {
                            minScaleX = null;
                        }
                        else if (!TryParseFinite(trimmedMinScale, out var parsedMinScale) ||
                                 parsedMinScale < TextElement.MinFontScaleXPercent ||
                                 parsedMinScale > 100.0 ||
                                 parsedMinScale > scaleX + 1e-6)
                        {
                            errorMessage = "自动调整最小字宽比例（%）必须在 25% 到 100% 之间且不超过当前字宽比例（留空则采用默认 25%）。";
                            return false;
                        }
                        else
                        {
                            minScaleX = parsedMinScale;
                        }
                    }
                    else if (minScaleX.HasValue && minScaleX.Value > scaleX + 1e-6)
                    {
                        minScaleX = Math.Max(TextElement.MinFontScaleXPercent, Math.Min(100.0, scaleX));
                        hasMinScale = true;
                    }

                    var borderEnabled = input.TextBorderEnabled ?? existingText.BorderEnabled;
                    var borderWidthMm = existingText.BorderWidthMm;
                    if (input.TextBorderWidthMmText != null)
                    {
                        if (!TryParseFinite(input.TextBorderWidthMmText, out borderWidthMm) || borderWidthMm < 0)
                        {
                            errorMessage = "文本边框线宽（mm）必须为不小于 0 的有效数值。";
                            return false;
                        }
                    }
                    if (borderEnabled && borderWidthMm <= 0)
                    {
                        errorMessage = "启用文本边框时，线宽（mm）必须大于 0。";
                        return false;
                    }

                    var borderPaddingMm = existingText.BorderPaddingMm;
                    if (input.TextBorderPaddingMmText != null)
                    {
                        if (!TryParseFinite(input.TextBorderPaddingMmText, out borderPaddingMm) || borderPaddingMm < 0)
                        {
                            errorMessage = "文本边框内边距（mm）必须为不小于 0 的有效数值。";
                            return false;
                        }
                    }

                    var borderRadiusMm = existingText.BorderCornerRadiusMm;
                    if (input.TextBorderCornerRadiusMmText != null)
                    {
                        if (!TryParseFinite(input.TextBorderCornerRadiusMmText, out borderRadiusMm) || borderRadiusMm < 0)
                        {
                            errorMessage = "文本边框圆角半径（mm）必须为不小于 0 的有效数值。";
                            return false;
                        }
                    }

                    var shortSideMm = Math.Min(w, h);
                    if (borderRadiusMm > (shortSideMm / 2.0) + 1e-6)
                    {
                        errorMessage = $"文本边框圆角半径不能超过元素短边的一半（最大 {shortSideMm / 2.0:0.##} mm）。";
                        return false;
                    }

                    var insetMm = (borderEnabled ? borderWidthMm : 0.0) + borderPaddingMm;
                    if (w - (2.0 * insetMm) <= 1e-6 || h - (2.0 * insetMm) <= 1e-6)
                    {
                        errorMessage = "文本边框线宽与内边距之和过大，有效内容区域不足。";
                        return false;
                    }

                    patch = new ValidatedElementPropertyPatch(
                        XMm: x,
                        YMm: y,
                        WidthMm: w,
                        HeightMm: h,
                        Rotation: rotation,
                        FontFamily: fontFamily,
                        FontSizePt: fontSizePt,
                        IsBold: input.IsBold,
                        IsItalic: input.IsItalic,
                        Alignment: input.Alignment,
                        LineSpacing: lineSpacing,
                        WordWrap: input.WordWrap,
                        TextIsUnderline: input.TextIsUnderline ?? existingText.IsUnderline,
                        TextIsStrikethrough: input.TextIsStrikethrough ?? existingText.IsStrikethrough,
                        TextFontScaleXPercent: scaleX,
                        TextLetterSpacingMm: letterSpacingMm,
                        TextInvertColors: input.TextInvertColors ?? existingText.InvertColors,
                        TextVerticalAlignment: input.TextVerticalAlignment ?? existingText.VerticalAlignment,
                        TextAutoFitMode: input.TextAutoFitMode ?? existingText.AutoFitMode,
                        HasTextAutoFitMinFontSizePt: hasMinFont,
                        TextAutoFitMinFontSizePt: minFontPt,
                        HasTextAutoFitMinScaleXPercent: hasMinScale,
                        TextAutoFitMinScaleXPercent: minScaleX,
                        TextBorderEnabled: borderEnabled,
                        TextBorderWidthMm: borderWidthMm,
                        TextBorderDashStyle: input.TextBorderDashStyle ?? existingText.BorderDashStyle,
                        TextBorderCornerRadiusMm: borderRadiusMm,
                        TextBorderPaddingMm: borderPaddingMm);
                    return true;
                }

                case BarcodeElement bc:
                {
                    if (!Enum.IsDefined(typeof(BarcodeSymbology), input.Symbology))
                    {
                        errorMessage = "请选择有效的条码码制。";
                        return false;
                    }

                    var hriFontSize = bc.HriFontSizePt;
                    var hriFontFamily = bc.HriFontFamily;
                    var hriPosition = bc.HriPosition;

                    if (input.ShowHumanReadableText)
                    {
                        if (!TryParseFinite(input.HriFontSizePtText, out var parsedHriSize) || parsedHriSize <= 0)
                        {
                            errorMessage = "HRI 人眼可读文字字号（pt）必须为大于 0 的有效数值。";
                            return false;
                        }

                        var trimmedHriFont = (input.HriFontFamily ?? string.Empty).Trim();
                        if (string.IsNullOrEmpty(trimmedHriFont))
                        {
                            errorMessage = "请选择 HRI 人眼可读文字字体。";
                            return false;
                        }

                        hriFontSize = parsedHriSize;
                        hriFontFamily = trimmedHriFont;
                        hriPosition = input.HriPosition;
                    }

                    patch = new ValidatedElementPropertyPatch(
                        XMm: x,
                        YMm: y,
                        WidthMm: w,
                        HeightMm: h,
                        Rotation: rotation,
                        Symbology: input.Symbology,
                        ShowHumanReadableText: input.ShowHumanReadableText,
                        HriPosition: hriPosition,
                        HriFontSizePt: hriFontSize,
                        HriFontFamily: hriFontFamily);
                    return true;
                }

                case ImageElement:
                {
                    patch = new ValidatedElementPropertyPatch(
                        XMm: x,
                        YMm: y,
                        WidthMm: w,
                        HeightMm: h,
                        Rotation: rotation,
                        KeepAspectRatio: input.KeepAspectRatio);
                    return true;
                }

                case LineElement:
                {
                    if (!TryParseFinite(input.LineStrokeThicknessText, out var strokeMm) || strokeMm <= 0)
                    {
                        errorMessage = "分隔线线宽（mm）必须为大于 0 的有效数值。";
                        return false;
                    }

                    patch = new ValidatedElementPropertyPatch(
                        XMm: x,
                        YMm: y,
                        WidthMm: w,
                        HeightMm: h,
                        Rotation: rotation,
                        LineIsHorizontal: input.LineOrientation.HasValue
                            ? input.LineOrientation.Value == LineOrientation.Horizontal
                            : input.LineIsHorizontal,
                        LineStrokeThicknessMm: strokeMm,
                        LineOrientation: input.LineOrientation ?? (input.LineIsHorizontal ? LineOrientation.Horizontal : LineOrientation.Vertical));
                    return true;
                }

                case RectElement rect:
                {
                    var shapeKind = input.RectShapeKind ?? rect.ShapeKind;
                    if (!Enum.IsDefined(typeof(ShapeKind), shapeKind))
                    {
                        errorMessage = "请选择有效的形状类型。";
                        return false;
                    }

                    var dashStyle = input.RectDashStyle ?? rect.DashStyle;
                    if (!Enum.IsDefined(typeof(ShapeDashStyle), dashStyle))
                    {
                        errorMessage = "请选择有效的虚线样式。";
                        return false;
                    }

                    var arcClosure = input.RectArcClosure ?? rect.ArcClosure;
                    if (!Enum.IsDefined(typeof(ShapeArcClosure), arcClosure))
                    {
                        errorMessage = "请选择有效的圆弧闭合方式。";
                        return false;
                    }

                    var supportsFill = RectElement.ShapeSupportsFill(shapeKind, arcClosure);
                    var isFilled = supportsFill && (input.RectIsFilled ?? rect.IsFilled);

                    if (!TryParseFinite(input.RectStrokeThicknessText, out var strokeMm) ||
                        (!isFilled && strokeMm <= 0) ||
                        (isFilled && strokeMm < 0))
                    {
                        errorMessage = isFilled
                            ? "实心填充时形状线宽（mm）必须为大于或等于 0 的有效数值。"
                            : "无填充时形状线宽（mm）必须为大于 0 的有效数值。";
                        return false;
                    }

                    var spec = GetShapeParameterUiSpec(shapeKind);

                    double radiusMm = rect.CornerRadiusMm;
                    if (spec.UsesCornerRadius || input.RectCornerRadiusText != null)
                    {
                        var radiusText = input.RectCornerRadiusText ?? rect.CornerRadiusMm.ToString("0.##", CultureInfo.InvariantCulture);
                        if (!TryParseFinite(radiusText, out radiusMm) || radiusMm < 0)
                        {
                            errorMessage = "形状圆角/斜角半径（mm）必须为大于或等于 0 的有效数值。";
                            return false;
                        }
                    }

                    double? innerRatio = null;
                    if (spec.UsesInnerRatio)
                    {
                        if (input.RectInnerRatioText != null)
                        {
                            if (!TryParseFinite(input.RectInnerRatioText, out var parsedInner) ||
                                parsedInner < ShapeLibraryCatalog.InnerRatioMin ||
                                parsedInner > ShapeLibraryCatalog.InnerRatioMax)
                            {
                                errorMessage = $"内径比例必须为 {ShapeLibraryCatalog.InnerRatioMin:0.00} 到 {ShapeLibraryCatalog.InnerRatioMax:0.00} 之间的有效数值。";
                                return false;
                            }
                            innerRatio = parsedInner;
                        }
                        else if (rect.ShapeKind == shapeKind && rect.InnerRatio.HasValue)
                        {
                            innerRatio = rect.InnerRatio.Value;
                        }
                    }

                    double? adjustRatio1 = null;
                    if (spec.UsesAdjustRatio1 && ShapeLibraryCatalog.TryGetAdjustRatio1Range(shapeKind, out var min1, out var max1, out _))
                    {
                        if (input.RectAdjustRatio1Text != null)
                        {
                            if (!TryParseFinite(input.RectAdjustRatio1Text, out var parsed1) || parsed1 < min1 || parsed1 > max1)
                            {
                                errorMessage = $"{spec.AdjustRatio1Label ?? "几何比例参数 1"}必须为 {min1:0.00} 到 {max1:0.00} 之间的有效数值。";
                                return false;
                            }
                            adjustRatio1 = parsed1;
                        }
                        else if (rect.ShapeKind == shapeKind && rect.AdjustRatio1.HasValue)
                        {
                            adjustRatio1 = rect.AdjustRatio1.Value;
                        }
                    }

                    double? adjustRatio2 = null;
                    if (spec.UsesAdjustRatio2 && ShapeLibraryCatalog.TryGetAdjustRatio2Range(shapeKind, out var min2, out var max2, out _))
                    {
                        if (input.RectAdjustRatio2Text != null)
                        {
                            if (!TryParseFinite(input.RectAdjustRatio2Text, out var parsed2) || parsed2 < min2 || parsed2 > max2)
                            {
                                errorMessage = $"{spec.AdjustRatio2Label ?? "几何比例参数 2"}必须为 {min2:0.00} 到 {max2:0.00} 之间的有效数值。";
                                return false;
                            }
                            adjustRatio2 = parsed2;
                        }
                        else if (rect.ShapeKind == shapeKind && rect.AdjustRatio2.HasValue)
                        {
                            adjustRatio2 = rect.AdjustRatio2.Value;
                        }
                    }

                    int? sides = null;
                    if (spec.UsesSides)
                    {
                        if (input.RectSidesText != null)
                        {
                            var trimmedSides = input.RectSidesText.Trim();
                            if (!int.TryParse(trimmedSides, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedSides) ||
                                parsedSides < ShapeLibraryCatalog.SidesMin ||
                                parsedSides > ShapeLibraryCatalog.SidesMax)
                            {
                                errorMessage = $"{spec.SidesLabel ?? "边数/角数"}必须为 {ShapeLibraryCatalog.SidesMin} 到 {ShapeLibraryCatalog.SidesMax} 之间的整数。";
                                return false;
                            }
                            sides = parsedSides;
                        }
                        else if (rect.ShapeKind == shapeKind && rect.Sides.HasValue)
                        {
                            sides = rect.Sides.Value;
                        }
                    }

                    double? arcStart = null;
                    double? arcSweep = null;
                    if (spec.UsesArcAngles)
                    {
                        if (input.RectArcStartAngleText != null)
                        {
                            if (!TryParseFinite(input.RectArcStartAngleText, out var parsedStart) ||
                                parsedStart < ShapeLibraryCatalog.ArcStartAngleMin ||
                                parsedStart > ShapeLibraryCatalog.ArcStartAngleMax)
                            {
                                errorMessage = $"圆弧起始角必须为 {ShapeLibraryCatalog.ArcStartAngleMin:0} 到 {ShapeLibraryCatalog.ArcStartAngleMax:0} 度之间的有效数值。";
                                return false;
                            }
                            arcStart = parsedStart;
                        }
                        else if (rect.ShapeKind == shapeKind && rect.ArcStartAngleDeg.HasValue)
                        {
                            arcStart = rect.ArcStartAngleDeg.Value;
                        }

                        if (input.RectArcSweepAngleText != null)
                        {
                            if (!TryParseFinite(input.RectArcSweepAngleText, out var parsedSweep) ||
                                parsedSweep < ShapeLibraryCatalog.ArcSweepAngleMin ||
                                parsedSweep > ShapeLibraryCatalog.ArcSweepAngleMax)
                            {
                                errorMessage = $"圆弧扫描角必须为 {ShapeLibraryCatalog.ArcSweepAngleMin:0} 到 {ShapeLibraryCatalog.ArcSweepAngleMax:0} 度之间的有效数值。";
                                return false;
                            }
                            arcSweep = parsedSweep;
                        }
                        else if (rect.ShapeKind == shapeKind && rect.ArcSweepAngleDeg.HasValue)
                        {
                            arcSweep = rect.ArcSweepAngleDeg.Value;
                        }
                    }

                    var isDoubleArrow = spec.UsesDoubleArrow && (input.RectIsDoubleArrow ?? (rect.ShapeKind == shapeKind && rect.IsDoubleArrow));

                    patch = new ValidatedElementPropertyPatch(
                        XMm: x,
                        YMm: y,
                        WidthMm: w,
                        HeightMm: h,
                        Rotation: rotation,
                        RectStrokeThicknessMm: strokeMm,
                        RectCornerRadiusMm: spec.UsesCornerRadius ? radiusMm : 0.0,
                        RectShapeKind: shapeKind,
                        RectDashStyle: dashStyle,
                        RectIsFilled: isFilled,
                        RectInnerRatio: innerRatio,
                        RectAdjustRatio1: adjustRatio1,
                        RectAdjustRatio2: adjustRatio2,
                        RectSides: sides,
                        RectArcStartAngleDeg: arcStart,
                        RectArcSweepAngleDeg: arcSweep,
                        RectArcClosure: spec.UsesArcAngles ? arcClosure : ShapeArcClosure.Chord,
                        RectIsDoubleArrow: isDoubleArrow);
                    return true;
                }

                default:
                    patch = new ValidatedElementPropertyPatch(x, y, w, h, rotation);
                    return true;
            }
        }

        public static void ApplyPatch(LabelElement element, ValidatedElementPropertyPatch patch)
        {
            var oldW = element.WidthMm;
            var oldH = element.HeightMm;

            element.XMm = patch.XMm;
            element.YMm = patch.YMm;
            element.WidthMm = patch.WidthMm;
            element.HeightMm = patch.HeightMm;

            if (patch.Rotation.HasValue && SupportsRotation(element))
            {
                var oldRot = element.Rotation;
                var newRot = patch.Rotation.Value;
                if ((element is LineElement or RectElement or BarcodeElement) &&
                    ((oldRot is RotationDegrees.Deg90 or RotationDegrees.Deg270) != (newRot is RotationDegrees.Deg90 or RotationDegrees.Deg270)) &&
                    Math.Abs(oldW - patch.WidthMm) < 1e-6 &&
                    Math.Abs(oldH - patch.HeightMm) < 1e-6)
                {
                    // Swap bounding box W/H when rotating Line/Rect/Barcode across 90°/270° so visual frame follows rotation naturally
                    (element.WidthMm, element.HeightMm) = (element.HeightMm, element.WidthMm);
                }
                element.Rotation = newRot;
            }

            switch (element)
            {
                case TextElement t:
                    if (patch.FontFamily != null) t.FontFamily = patch.FontFamily;
                    if (patch.FontSizePt.HasValue) t.FontSizePt = patch.FontSizePt.Value;
                    if (patch.IsBold.HasValue) t.IsBold = patch.IsBold.Value;
                    if (patch.IsItalic.HasValue) t.IsItalic = patch.IsItalic.Value;
                    if (patch.Alignment.HasValue) t.Alignment = patch.Alignment.Value;
                    if (patch.LineSpacing.HasValue) t.LineSpacing = patch.LineSpacing.Value;
                    if (patch.WordWrap.HasValue) t.WordWrap = patch.WordWrap.Value;
                    if (patch.TextIsUnderline.HasValue) t.IsUnderline = patch.TextIsUnderline.Value;
                    if (patch.TextIsStrikethrough.HasValue) t.IsStrikethrough = patch.TextIsStrikethrough.Value;
                    if (patch.TextFontScaleXPercent.HasValue) t.FontScaleXPercent = patch.TextFontScaleXPercent.Value;
                    if (patch.TextLetterSpacingMm.HasValue) t.LetterSpacingMm = patch.TextLetterSpacingMm.Value;
                    if (patch.TextInvertColors.HasValue) t.InvertColors = patch.TextInvertColors.Value;
                    if (patch.TextVerticalAlignment.HasValue) t.VerticalAlignment = patch.TextVerticalAlignment.Value;
                    if (patch.TextAutoFitMode.HasValue) t.AutoFitMode = patch.TextAutoFitMode.Value;
                    if (patch.HasTextAutoFitMinFontSizePt) t.AutoFitMinFontSizePt = patch.TextAutoFitMinFontSizePt;
                    if (patch.HasTextAutoFitMinScaleXPercent) t.AutoFitMinScaleXPercent = patch.TextAutoFitMinScaleXPercent;
                    if (patch.TextBorderEnabled.HasValue) t.BorderEnabled = patch.TextBorderEnabled.Value;
                    if (patch.TextBorderWidthMm.HasValue) t.BorderWidthMm = patch.TextBorderWidthMm.Value;
                    if (patch.TextBorderDashStyle.HasValue) t.BorderDashStyle = patch.TextBorderDashStyle.Value;
                    if (patch.TextBorderCornerRadiusMm.HasValue) t.BorderCornerRadiusMm = patch.TextBorderCornerRadiusMm.Value;
                    if (patch.TextBorderPaddingMm.HasValue) t.BorderPaddingMm = patch.TextBorderPaddingMm.Value;
                    break;

                case BarcodeElement b:
                    if (patch.Symbology.HasValue) b.Symbology = patch.Symbology.Value;
                    if (patch.ShowHumanReadableText.HasValue) b.ShowHumanReadableText = patch.ShowHumanReadableText.Value;
                    if (patch.HriPosition.HasValue) b.HriPosition = patch.HriPosition.Value;
                    if (patch.HriFontSizePt.HasValue) b.HriFontSizePt = patch.HriFontSizePt.Value;
                    if (patch.HriFontFamily != null) b.HriFontFamily = patch.HriFontFamily;
                    break;

                case ImageElement img:
                    if (patch.KeepAspectRatio.HasValue) img.KeepAspectRatio = patch.KeepAspectRatio.Value;
                    break;

                case LineElement line:
                    if (patch.LineOrientation.HasValue)
                    {
                        line.SetOrientation(patch.LineOrientation.Value);
                    }
                    else if (patch.LineIsHorizontal.HasValue)
                    {
                        line.SetOrientation(patch.LineIsHorizontal.Value ? LineOrientation.Horizontal : LineOrientation.Vertical);
                    }
                    if (patch.LineStrokeThicknessMm.HasValue) line.StrokeThicknessMm = patch.LineStrokeThicknessMm.Value;
                    break;

                case RectElement rect:
                    if (patch.RectShapeKind.HasValue) rect.ShapeKind = patch.RectShapeKind.Value;
                    if (patch.RectDashStyle.HasValue) rect.DashStyle = patch.RectDashStyle.Value;
                    if (patch.RectArcClosure.HasValue) rect.ArcClosure = patch.RectArcClosure.Value;
                    if (patch.RectIsFilled.HasValue)
                    {
                        rect.IsFilled = patch.RectIsFilled.Value && RectElement.ShapeSupportsFill(rect.ShapeKind, rect.ArcClosure);
                    }
                    if (patch.RectStrokeThicknessMm.HasValue) rect.StrokeThicknessMm = patch.RectStrokeThicknessMm.Value;
                    if (patch.RectCornerRadiusMm.HasValue) rect.CornerRadiusMm = patch.RectCornerRadiusMm.Value;

                    var rectSpec = GetShapeParameterUiSpec(rect.ShapeKind);
                    rect.InnerRatio = rectSpec.UsesInnerRatio ? patch.RectInnerRatio : null;
                    rect.AdjustRatio1 = rectSpec.UsesAdjustRatio1 ? patch.RectAdjustRatio1 : null;
                    rect.AdjustRatio2 = rectSpec.UsesAdjustRatio2 ? patch.RectAdjustRatio2 : null;
                    rect.Sides = rectSpec.UsesSides ? patch.RectSides : null;
                    rect.ArcStartAngleDeg = rectSpec.UsesArcAngles ? patch.RectArcStartAngleDeg : null;
                    rect.ArcSweepAngleDeg = rectSpec.UsesArcAngles ? patch.RectArcSweepAngleDeg : null;
                    if (!rectSpec.UsesArcAngles) rect.ArcClosure = ShapeArcClosure.Chord;
                    rect.IsDoubleArrow = rectSpec.UsesDoubleArrow && (patch.RectIsDoubleArrow ?? false);
                    break;
            }
        }

        private static bool TryParseFinite(string? text, out double value)
        {
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value))
            {
                return true;
            }

            value = 0;
            return false;
        }
    }
}
