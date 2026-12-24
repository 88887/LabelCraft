using System;
using LabelCraft.Core.Models;
using SkiaSharp;

namespace LabelCraft.Rendering.Shapes
{
    /// <summary>
    /// Unified vector path builder for all 18 orthogonal <see cref="ShapeKind"/> geometries (ADR-0005 / T2.9).
    /// Used by preview, 1bpp desktop printing, ZPL raster fallback, and SDK rendering.
    /// </summary>
    public static class ShapeGeometryBuilder
    {
        public static SKPath BuildPath(RectElement element, float widthPx, float heightPx, float strokePx, int dpi)
        {
            if (element == null) throw new ArgumentNullException(nameof(element));

            var safeW = Math.Max(1f, widthPx);
            var safeH = Math.Max(1f, heightPx);
            var inset = strokePx > 0f ? Math.Min(strokePx / 2f, Math.Min(safeW, safeH) / 2f - 0.25f) : 0f;
            if (inset < 0f) inset = 0f;

            var left = inset;
            var top = inset;
            var right = Math.Max(left + 0.5f, safeW - inset);
            var bottom = Math.Max(top + 0.5f, safeH - inset);
            var bounds = new SKRect(left, top, right, bottom);
            var w = bounds.Width;
            var h = bounds.Height;
            var cx = bounds.MidX;
            var cy = bounds.MidY;
            var rx = w / 2f;
            var ry = h / 2f;

            var path = new SKPath();

            switch (element.ShapeKind)
            {
                case ShapeKind.Rectangle:
                case ShapeKind.RoundedRectangle:
                    BuildRectangleOrRounded(path, bounds, element.CornerRadiusMm, dpi);
                    break;

                case ShapeKind.ChamferedRectangle:
                    BuildChamferedRectangle(path, bounds, element.CornerRadiusMm, dpi);
                    break;

                case ShapeKind.Ellipse:
                    path.AddOval(bounds);
                    break;

                case ShapeKind.Ring:
                    BuildRing(path, bounds, cx, cy, rx, ry, element.InnerRatio);
                    break;

                case ShapeKind.IsoscelesTriangle:
                    path.MoveTo(cx, top);
                    path.LineTo(right, bottom);
                    path.LineTo(left, bottom);
                    path.Close();
                    break;

                case ShapeKind.RightTriangle:
                    path.MoveTo(left, top);
                    path.LineTo(right, bottom);
                    path.LineTo(left, bottom);
                    path.Close();
                    break;

                case ShapeKind.Trapezoid:
                    BuildTrapezoid(path, bounds, element.AdjustRatio1);
                    break;

                case ShapeKind.Parallelogram:
                    BuildParallelogram(path, bounds, element.AdjustRatio1);
                    break;

                case ShapeKind.Cross:
                    BuildCross(path, bounds, cx, cy, element.AdjustRatio1);
                    break;

                case ShapeKind.Prohibition:
                    BuildProhibition(path, bounds, cx, cy, rx, ry, element.AdjustRatio1);
                    break;

                case ShapeKind.CornerBrackets:
                    BuildCornerBrackets(path, bounds, element.AdjustRatio1);
                    break;

                case ShapeKind.LineArrow:
                    BuildLineArrow(path, bounds, cy, element.AdjustRatio1, element.AdjustRatio2, element.IsDoubleArrow);
                    break;

                case ShapeKind.BlockArrow:
                    BuildBlockArrow(path, bounds, cy, element.AdjustRatio1, element.AdjustRatio2, element.IsDoubleArrow);
                    break;

                case ShapeKind.Arc:
                    BuildArc(path, bounds, cx, cy, element.ArcStartAngleDeg, element.ArcSweepAngleDeg, element.ArcClosure);
                    break;

                case ShapeKind.Diamond:
                    path.MoveTo(cx, top);
                    path.LineTo(right, cy);
                    path.LineTo(cx, bottom);
                    path.LineTo(left, cy);
                    path.Close();
                    break;

                case ShapeKind.RegularPolygon:
                    BuildRegularPolygon(path, cx, cy, rx, ry, element.Sides);
                    break;

                case ShapeKind.Star:
                    BuildStar(path, cx, cy, rx, ry, element.Sides, element.InnerRatio);
                    break;

                default:
                    path.AddRect(bounds);
                    break;
            }

            return path;
        }

        /// <summary>
        /// Builds an SVG path-data string from the exact same <see cref="BuildPath"/> geometry used by Skia rendering.
        /// Used by the desktop designer drag-to-draw overlay so the live preview contour matches final rendering 1:1.
        /// </summary>
        public static string BuildSvgPathData(RectElement element, float widthPx, float heightPx, float strokePx, int dpi = 96)
        {
            using (var path = BuildPath(element, widthPx, heightPx, strokePx, dpi))
            {
                return path.ToSvgPathData() ?? string.Empty;
            }
        }

        public static SKPathEffect? CreateDashEffect(ShapeDashStyle dashStyle, float strokePx)
        {
            var s = Math.Max(1f, (float)Math.Round(strokePx, MidpointRounding.AwayFromZero));
            switch (dashStyle)
            {
                case ShapeDashStyle.Dash:
                    return SKPathEffect.CreateDash(new[] { 4f * s, 2f * s }, 0f);
                case ShapeDashStyle.Dot:
                    return SKPathEffect.CreateDash(new[] { 1f * s, 2f * s }, 0f);
                case ShapeDashStyle.DashDot:
                    return SKPathEffect.CreateDash(new[] { 4f * s, 2f * s, 1f * s, 2f * s }, 0f);
                default:
                    return null;
            }
        }

        private static void BuildRectangleOrRounded(SKPath path, SKRect bounds, double cornerRadiusMm, int dpi)
        {
            var radiusPx = Clamp((float)SkiaLabelRenderer.MmToDots(Math.Max(0.0, cornerRadiusMm), dpi), 0f, Math.Min(bounds.Width, bounds.Height) / 2f);
            if (radiusPx > 0.001f)
            {
                path.AddRoundRect(bounds, radiusPx, radiusPx);
            }
            else
            {
                path.AddRect(bounds);
            }
        }

        private static void BuildChamferedRectangle(SKPath path, SKRect bounds, double cornerRadiusMm, int dpi)
        {
            var chamfer = Clamp((float)SkiaLabelRenderer.MmToDots(Math.Max(0.0, cornerRadiusMm), dpi), 0f, Math.Min(bounds.Width, bounds.Height) / 2f);
            if (chamfer <= 0.001f)
            {
                path.AddRect(bounds);
                return;
            }

            var l = bounds.Left;
            var t = bounds.Top;
            var r = bounds.Right;
            var b = bounds.Bottom;

            path.MoveTo(l + chamfer, t);
            path.LineTo(r - chamfer, t);
            path.LineTo(r, t + chamfer);
            path.LineTo(r, b - chamfer);
            path.LineTo(r - chamfer, b);
            path.LineTo(l + chamfer, b);
            path.LineTo(l, b - chamfer);
            path.LineTo(l, t + chamfer);
            path.Close();
        }

        private static void BuildRing(SKPath path, SKRect bounds, float cx, float cy, float rx, float ry, double? innerRatioOpt)
        {
            path.FillType = SKPathFillType.EvenOdd;
            var ratio = (float)Clamp(innerRatioOpt ?? ShapeLibraryCatalog.GetDefaultInnerRatio(ShapeKind.Ring),
                ShapeLibraryCatalog.InnerRatioMin, ShapeLibraryCatalog.InnerRatioMax);
            path.AddOval(bounds);

            var irx = rx * ratio;
            var iry = ry * ratio;
            if (irx > 0.25f && iry > 0.25f)
            {
                path.AddOval(new SKRect(cx - irx, cy - iry, cx + irx, cy + iry));
            }
        }

        private static void BuildTrapezoid(SKPath path, SKRect bounds, double? ratioOpt)
        {
            ShapeLibraryCatalog.TryGetAdjustRatio1Range(ShapeKind.Trapezoid, out var min, out var max, out var def);
            var ratio = (float)Clamp(ratioOpt ?? def, min, max);
            var dx = bounds.Width * ratio;

            path.MoveTo(bounds.Left + dx, bounds.Top);
            path.LineTo(bounds.Right - dx, bounds.Top);
            path.LineTo(bounds.Right, bounds.Bottom);
            path.LineTo(bounds.Left, bounds.Bottom);
            path.Close();
        }

        private static void BuildParallelogram(SKPath path, SKRect bounds, double? ratioOpt)
        {
            ShapeLibraryCatalog.TryGetAdjustRatio1Range(ShapeKind.Parallelogram, out var min, out var max, out var def);
            var ratio = (float)Clamp(ratioOpt ?? def, min, max);
            var dx = bounds.Width * ratio;

            path.MoveTo(bounds.Left + dx, bounds.Top);
            path.LineTo(bounds.Right, bounds.Top);
            path.LineTo(bounds.Right - dx, bounds.Bottom);
            path.LineTo(bounds.Left, bounds.Bottom);
            path.Close();
        }

        private static void BuildCross(SKPath path, SKRect bounds, float cx, float cy, double? ratioOpt)
        {
            ShapeLibraryCatalog.TryGetAdjustRatio1Range(ShapeKind.Cross, out var min, out var max, out var def);
            var ratio = (float)Clamp(ratioOpt ?? def, min, max);
            var halfArmW = (bounds.Width * ratio) / 2f;
            var halfArmH = (bounds.Height * ratio) / 2f;

            var x1 = cx - halfArmW;
            var x2 = cx + halfArmW;
            var y1 = cy - halfArmH;
            var y2 = cy + halfArmH;

            path.MoveTo(x1, bounds.Top);
            path.LineTo(x2, bounds.Top);
            path.LineTo(x2, y1);
            path.LineTo(bounds.Right, y1);
            path.LineTo(bounds.Right, y2);
            path.LineTo(x2, y2);
            path.LineTo(x2, bounds.Bottom);
            path.LineTo(x1, bounds.Bottom);
            path.LineTo(x1, y2);
            path.LineTo(bounds.Left, y2);
            path.LineTo(bounds.Left, y1);
            path.LineTo(x1, y1);
            path.Close();
        }

        private static void BuildProhibition(SKPath path, SKRect bounds, float cx, float cy, float rx, float ry, double? ratioOpt)
        {
            path.FillType = SKPathFillType.EvenOdd;
            ShapeLibraryCatalog.TryGetAdjustRatio1Range(ShapeKind.Prohibition, out var min, out var max, out var def);
            var ratio = (float)Clamp(ratioOpt ?? def, min, max);

            path.AddOval(bounds);

            var thickness = Math.Max(1f, Math.Min(bounds.Width, bounds.Height) * ratio);
            var innerRx = rx - thickness;
            var innerRy = ry - thickness;

            if (innerRx > 0.5f && innerRy > 0.5f)
            {
                using (var innerOval = new SKPath())
                using (var slashBar = new SKPath())
                {
                    innerOval.AddOval(new SKRect(cx - innerRx, cy - innerRy, cx + innerRx, cy + innerRy));

                    var diagLen = Math.Max(bounds.Width, bounds.Height) * 2f;
                    var halfT = thickness / 2f;
                    slashBar.AddRect(new SKRect(cx - diagLen / 2f, cy - halfT, cx + diagLen / 2f, cy + halfT));
                    slashBar.Transform(SKMatrix.CreateRotationDegrees(45f, cx, cy));

                    using (var hollowCutouts = innerOval.Op(slashBar, SKPathOp.Difference))
                    {
                        if (hollowCutouts != null && !hollowCutouts.IsEmpty)
                        {
                            path.AddPath(hollowCutouts);
                        }
                    }
                }
            }
        }

        private static void BuildCornerBrackets(SKPath path, SKRect bounds, double? ratioOpt)
        {
            ShapeLibraryCatalog.TryGetAdjustRatio1Range(ShapeKind.CornerBrackets, out var min, out var max, out var def);
            var ratio = (float)Clamp(ratioOpt ?? def, min, max);
            var ax = bounds.Width * ratio;
            var ay = bounds.Height * ratio;

            // Top-left
            path.MoveTo(bounds.Left, bounds.Top + ay);
            path.LineTo(bounds.Left, bounds.Top);
            path.LineTo(bounds.Left + ax, bounds.Top);

            // Top-right
            path.MoveTo(bounds.Right - ax, bounds.Top);
            path.LineTo(bounds.Right, bounds.Top);
            path.LineTo(bounds.Right, bounds.Top + ay);

            // Bottom-right
            path.MoveTo(bounds.Right, bounds.Bottom - ay);
            path.LineTo(bounds.Right, bounds.Bottom);
            path.LineTo(bounds.Right - ax, bounds.Bottom);

            // Bottom-left
            path.MoveTo(bounds.Left + ax, bounds.Bottom);
            path.LineTo(bounds.Left, bounds.Bottom);
            path.LineTo(bounds.Left, bounds.Bottom - ay);
        }

        private static void BuildLineArrow(SKPath path, SKRect bounds, float cy, double? ratio1Opt, double? ratio2Opt, bool isDoubleArrow)
        {
            ShapeLibraryCatalog.TryGetAdjustRatio1Range(ShapeKind.LineArrow, out var min1, out var max1, out var def1);
            ShapeLibraryCatalog.TryGetAdjustRatio2Range(ShapeKind.LineArrow, out var min2, out var max2, out var def2);

            var headLenRatio = (float)Clamp(ratio1Opt ?? def1, min1, max1);
            var headWidthRatio = (float)Clamp(ratio2Opt ?? def2, min2, max2);

            var headLen = bounds.Width * headLenRatio;
            if (isDoubleArrow)
            {
                headLen = Math.Min(headLen, bounds.Width * 0.45f);
            }
            var halfHeadH = (bounds.Height * headWidthRatio) / 2f;

            // Shaft
            path.MoveTo(bounds.Left, cy);
            path.LineTo(bounds.Right, cy);

            // Right arrowhead
            path.MoveTo(bounds.Right - headLen, cy - halfHeadH);
            path.LineTo(bounds.Right, cy);
            path.LineTo(bounds.Right - headLen, cy + halfHeadH);

            if (isDoubleArrow)
            {
                // Left arrowhead
                path.MoveTo(bounds.Left + headLen, cy - halfHeadH);
                path.LineTo(bounds.Left, cy);
                path.LineTo(bounds.Left + headLen, cy + halfHeadH);
            }
        }

        private static void BuildBlockArrow(SKPath path, SKRect bounds, float cy, double? ratio1Opt, double? ratio2Opt, bool isDoubleArrow)
        {
            ShapeLibraryCatalog.TryGetAdjustRatio1Range(ShapeKind.BlockArrow, out var min1, out var max1, out var def1);
            ShapeLibraryCatalog.TryGetAdjustRatio2Range(ShapeKind.BlockArrow, out var min2, out var max2, out var def2);

            var shaftWidthRatio = (float)Clamp(ratio1Opt ?? def1, min1, max1);
            var headLenRatio = (float)Clamp(ratio2Opt ?? def2, min2, max2);

            var halfShaftH = (bounds.Height * shaftWidthRatio) / 2f;
            var headLen = bounds.Width * headLenRatio;

            if (!isDoubleArrow)
            {
                var neckX = bounds.Right - headLen;
                path.MoveTo(bounds.Left, cy - halfShaftH);
                path.LineTo(neckX, cy - halfShaftH);
                path.LineTo(neckX, bounds.Top);
                path.LineTo(bounds.Right, cy);
                path.LineTo(neckX, bounds.Bottom);
                path.LineTo(neckX, cy + halfShaftH);
                path.LineTo(bounds.Left, cy + halfShaftH);
                path.Close();
            }
            else
            {
                headLen = Math.Min(headLen, bounds.Width * 0.45f);
                var leftNeckX = bounds.Left + headLen;
                var rightNeckX = bounds.Right - headLen;

                path.MoveTo(bounds.Left, cy);
                path.LineTo(leftNeckX, bounds.Top);
                path.LineTo(leftNeckX, cy - halfShaftH);
                path.LineTo(rightNeckX, cy - halfShaftH);
                path.LineTo(rightNeckX, bounds.Top);
                path.LineTo(bounds.Right, cy);
                path.LineTo(rightNeckX, bounds.Bottom);
                path.LineTo(rightNeckX, cy + halfShaftH);
                path.LineTo(leftNeckX, cy + halfShaftH);
                path.LineTo(leftNeckX, bounds.Bottom);
                path.Close();
            }
        }

        private static void BuildArc(
            SKPath path,
            SKRect bounds,
            float cx,
            float cy,
            double? startAngleOpt,
            double? sweepAngleOpt,
            ShapeArcClosure closure)
        {
            var startAngle = (float)Clamp(startAngleOpt ?? ShapeLibraryCatalog.DefaultArcStartAngleDeg,
                ShapeLibraryCatalog.ArcStartAngleMin, ShapeLibraryCatalog.ArcStartAngleMax);
            var sweepAngle = (float)Clamp(sweepAngleOpt ?? ShapeLibraryCatalog.DefaultArcSweepAngleDeg,
                ShapeLibraryCatalog.ArcSweepAngleMin, ShapeLibraryCatalog.ArcSweepAngleMax);

            if (sweepAngle >= 359.999f)
            {
                path.AddOval(bounds);
                return;
            }

            switch (closure)
            {
                case ShapeArcClosure.Open:
                    path.AddArc(bounds, startAngle, sweepAngle);
                    break;

                case ShapeArcClosure.Pie:
                    path.MoveTo(cx, cy);
                    path.ArcTo(bounds, startAngle, sweepAngle, forceMoveTo: false);
                    path.Close();
                    break;

                default: // Chord
                    path.AddArc(bounds, startAngle, sweepAngle);
                    path.Close();
                    break;
            }
        }

        private static void BuildRegularPolygon(SKPath path, float cx, float cy, float rx, float ry, int? sidesOpt)
        {
            var sides = ClampInt(sidesOpt ?? ShapeLibraryCatalog.GetDefaultSides(ShapeKind.RegularPolygon),
                ShapeLibraryCatalog.SidesMin, ShapeLibraryCatalog.SidesMax);

            for (var i = 0; i < sides; i++)
            {
                var angle = (-Math.PI / 2.0) + (2.0 * Math.PI * i / sides);
                var px = cx + (float)(rx * Math.Cos(angle));
                var py = cy + (float)(ry * Math.Sin(angle));
                if (i == 0) path.MoveTo(px, py);
                else path.LineTo(px, py);
            }
            path.Close();
        }

        private static void BuildStar(SKPath path, float cx, float cy, float rx, float ry, int? pointsOpt, double? innerRatioOpt)
        {
            var points = ClampInt(pointsOpt ?? ShapeLibraryCatalog.GetDefaultSides(ShapeKind.Star),
                ShapeLibraryCatalog.SidesMin, ShapeLibraryCatalog.SidesMax);
            var innerRatio = Clamp(innerRatioOpt ?? ShapeLibraryCatalog.GetDefaultInnerRatio(ShapeKind.Star),
                ShapeLibraryCatalog.InnerRatioMin, ShapeLibraryCatalog.InnerRatioMax);

            var totalVertices = points * 2;
            for (var i = 0; i < totalVertices; i++)
            {
                var angle = (-Math.PI / 2.0) + (Math.PI * i / points);
                var scale = (i % 2 == 0) ? 1.0 : innerRatio;
                var px = cx + (float)(rx * scale * Math.Cos(angle));
                var py = cy + (float)(ry * scale * Math.Sin(angle));
                if (i == 0) path.MoveTo(px, py);
                else path.LineTo(px, py);
            }
            path.Close();
        }

        private static float Clamp(float value, float min, float max) =>
            value < min ? min : (value > max ? max : value);

        private static double Clamp(double value, double min, double max) =>
            value < min ? min : (value > max ? max : value);

        private static int ClampInt(int value, int min, int max) =>
            value < min ? min : (value > max ? max : value);
    }
}
