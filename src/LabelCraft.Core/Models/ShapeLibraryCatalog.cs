using System;
using System.Collections.Generic;

namespace LabelCraft.Core.Models
{
    public enum ShapeCategory
    {
        Basic = 0,
        TriangleAndQuad = 1,
        IndustrialMark = 2,
        ArrowAndArc = 3,
        PolygonAndStar = 4
    }

    public sealed class ShapePreset
    {
        public string Id { get; }
        public string DisplayName { get; }
        public ShapeCategory Category { get; }
        public ShapeKind ShapeKind { get; }
        public bool IsEqualAspect { get; }
        public double DefaultWidthMm { get; }
        public double DefaultHeightMm { get; }
        public double DefaultCornerRadiusMm { get; }

        public ShapePreset(
            string id,
            string displayName,
            ShapeCategory category,
            ShapeKind shapeKind,
            bool isEqualAspect,
            double defaultWidthMm,
            double defaultHeightMm,
            double defaultCornerRadiusMm = 0.0)
        {
            Id = id;
            DisplayName = displayName;
            Category = category;
            ShapeKind = shapeKind;
            IsEqualAspect = isEqualAspect;
            DefaultWidthMm = defaultWidthMm;
            DefaultHeightMm = defaultHeightMm;
            DefaultCornerRadiusMm = defaultCornerRadiusMm;
        }
    }

    /// <summary>
    /// Single source of truth for T2.9 shape presets (5 categories, 20 presets -> 18 orthogonal ShapeKind values)
    /// and ADR-0005 parameter defaults and legal ranges.
    /// </summary>
    public static class ShapeLibraryCatalog
    {
        public const double InnerRatioMin = 0.10;
        public const double InnerRatioMax = 0.90;
        public const int SidesMin = 3;
        public const int SidesMax = 12;
        public const double ArcStartAngleMin = 0.0;
        public const double ArcStartAngleMax = 360.0;
        public const double ArcSweepAngleMin = 1.0;
        public const double ArcSweepAngleMax = 360.0;
        public const double DefaultArcStartAngleDeg = 180.0;
        public const double DefaultArcSweepAngleDeg = 180.0;

        public static IReadOnlyList<ShapePreset> Presets { get; } = new[]
        {
            // 1. Basic (7)
            new ShapePreset("rectangle", "矩形", ShapeCategory.Basic, ShapeKind.Rectangle, false, 24.0, 14.0),
            new ShapePreset("square", "正方形", ShapeCategory.Basic, ShapeKind.Rectangle, true, 16.0, 16.0),
            new ShapePreset("rounded-rectangle", "圆角矩形", ShapeCategory.Basic, ShapeKind.RoundedRectangle, false, 24.0, 14.0, 2.0),
            new ShapePreset("chamfered-rectangle", "斜角矩形", ShapeCategory.Basic, ShapeKind.ChamferedRectangle, false, 24.0, 14.0, 2.0),
            new ShapePreset("ellipse", "椭圆", ShapeCategory.Basic, ShapeKind.Ellipse, false, 24.0, 14.0),
            new ShapePreset("circle", "圆形", ShapeCategory.Basic, ShapeKind.Ellipse, true, 16.0, 16.0),
            new ShapePreset("ring", "圆环", ShapeCategory.Basic, ShapeKind.Ring, true, 16.0, 16.0),

            // 2. Triangle & Quad (5)
            new ShapePreset("isosceles-triangle", "等腰三角形", ShapeCategory.TriangleAndQuad, ShapeKind.IsoscelesTriangle, false, 18.0, 16.0),
            new ShapePreset("right-triangle", "直角三角形", ShapeCategory.TriangleAndQuad, ShapeKind.RightTriangle, false, 18.0, 16.0),
            new ShapePreset("trapezoid", "梯形", ShapeCategory.TriangleAndQuad, ShapeKind.Trapezoid, false, 24.0, 14.0),
            new ShapePreset("parallelogram", "平行四边形", ShapeCategory.TriangleAndQuad, ShapeKind.Parallelogram, false, 24.0, 14.0),
            new ShapePreset("diamond", "菱形", ShapeCategory.TriangleAndQuad, ShapeKind.Diamond, false, 18.0, 18.0),

            // 3. Industrial Mark (3)
            new ShapePreset("cross", "十字形", ShapeCategory.IndustrialMark, ShapeKind.Cross, true, 16.0, 16.0),
            new ShapePreset("prohibition", "禁止符", ShapeCategory.IndustrialMark, ShapeKind.Prohibition, true, 16.0, 16.0),
            new ShapePreset("corner-brackets", "角标", ShapeCategory.IndustrialMark, ShapeKind.CornerBrackets, false, 24.0, 14.0),

            // 4. Arrow & Arc (3)
            new ShapePreset("line-arrow", "线箭头", ShapeCategory.ArrowAndArc, ShapeKind.LineArrow, false, 24.0, 10.0),
            new ShapePreset("block-arrow", "块箭头", ShapeCategory.ArrowAndArc, ShapeKind.BlockArrow, false, 24.0, 12.0),
            new ShapePreset("arc", "圆弧 / 扇形", ShapeCategory.ArrowAndArc, ShapeKind.Arc, false, 20.0, 14.0),

            // 5. Polygon & Star (2)
            new ShapePreset("regular-polygon", "正多边形", ShapeCategory.PolygonAndStar, ShapeKind.RegularPolygon, true, 18.0, 18.0),
            new ShapePreset("star", "星形", ShapeCategory.PolygonAndStar, ShapeKind.Star, true, 18.0, 18.0)
        };

        public static RectElement CreateElement(ShapePreset preset, double xMm = 0.0, double yMm = 0.0)
        {
            if (preset == null) throw new ArgumentNullException(nameof(preset));

            var element = new RectElement
            {
                XMm = xMm,
                YMm = yMm,
                WidthMm = preset.DefaultWidthMm,
                HeightMm = preset.DefaultHeightMm,
                StrokeThicknessMm = 0.2,
                CornerRadiusMm = preset.DefaultCornerRadiusMm,
                ShapeKind = preset.ShapeKind
            };

            return element;
        }

        public static double GetDefaultInnerRatio(ShapeKind kind)
        {
            return kind == ShapeKind.Star ? 0.40 : 0.50;
        }

        public static int GetDefaultSides(ShapeKind kind)
        {
            return kind == ShapeKind.Star ? 5 : 6;
        }

        public static bool TryGetAdjustRatio1Range(ShapeKind kind, out double min, out double max, out double defaultValue)
        {
            switch (kind)
            {
                case ShapeKind.Trapezoid:
                    min = 0.00; max = 0.45; defaultValue = 0.20; return true;
                case ShapeKind.Parallelogram:
                    min = 0.00; max = 0.45; defaultValue = 0.20; return true;
                case ShapeKind.Cross:
                    min = 0.10; max = 0.80; defaultValue = 0.34; return true;
                case ShapeKind.Prohibition:
                    min = 0.05; max = 0.35; defaultValue = 0.16; return true;
                case ShapeKind.CornerBrackets:
                    min = 0.05; max = 0.45; defaultValue = 0.25; return true;
                case ShapeKind.LineArrow:
                    min = 0.10; max = 0.60; defaultValue = 0.28; return true;
                case ShapeKind.BlockArrow:
                    min = 0.15; max = 0.85; defaultValue = 0.45; return true;
                default:
                    min = 0.0; max = 1.0; defaultValue = 0.0; return false;
            }
        }

        public static bool TryGetAdjustRatio2Range(ShapeKind kind, out double min, out double max, out double defaultValue)
        {
            switch (kind)
            {
                case ShapeKind.LineArrow:
                    min = 0.15; max = 1.00; defaultValue = 0.45; return true;
                case ShapeKind.BlockArrow:
                    min = 0.15; max = 0.70; defaultValue = 0.35; return true;
                default:
                    min = 0.0; max = 1.0; defaultValue = 0.0; return false;
            }
        }
    }
}
