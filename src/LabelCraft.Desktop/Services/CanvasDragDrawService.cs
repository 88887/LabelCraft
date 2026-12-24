using System;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    public readonly record struct ShapeDragDrawResult(
        double XMm,
        double YMm,
        double WidthMm,
        double HeightMm);

    public readonly record struct LineDragDrawResult(
        double StartXMm,
        double StartYMm,
        double EndXMm,
        double EndYMm,
        double XMm,
        double YMm,
        double WidthMm,
        double HeightMm,
        LineOrientation Orientation,
        double LengthMm,
        double AngleDeg,
        bool WasOrthogonalAutoSnapped,
        bool WasShiftAngleLocked);

    /// <summary>
    /// Pure geometry engine for T2.16 shape & arbitrary-direction line drag-to-draw and 2-endpoint editing.
    /// Keeps screen-pixel drag threshold decoupled from mm physical minimum size so high zoom levels behave cleanly.
    /// </summary>
    public static class CanvasDragDrawService
    {
        public const double DragThresholdPx = 4.0;
        public const double MinShapeSizeMm = 1.0;
        public const double MinLineLengthMm = 1.0;
        public const double DefaultLineBandMm = 1.0;
        public const double OrthogonalAutoSnapAngleDeg = 3.0;
        public const int CoordinateDecimalPlaces = DesignerCanvasInteractionController.CoordinateDecimalPlaces;

        public static bool IsDragBeyondThreshold(CanvasPoint startPx, CanvasPoint currentPx)
        {
            var dx = currentPx.X - startPx.X;
            var dy = currentPx.Y - startPx.Y;
            if (!double.IsFinite(dx) || !double.IsFinite(dy))
            {
                return false;
            }

            return Math.Sqrt((dx * dx) + (dy * dy)) >= DragThresholdPx;
        }

        public static double SnapCoordinateToGrid(double valueMm, CanvasSnapOptions? snapOptions)
        {
            if (snapOptions == null || !snapOptions.SnapToGrid || snapOptions.GridStepMm <= 0 || !double.IsFinite(snapOptions.GridStepMm))
            {
                return valueMm;
            }

            var step = snapOptions.GridStepMm;
            return Math.Round(valueMm / step, MidpointRounding.AwayFromZero) * step;
        }

        public static MmPoint SnapPointToGrid(MmPoint pointMm, CanvasSnapOptions? snapOptions)
        {
            return new MmPoint(
                RoundMm(SnapCoordinateToGrid(pointMm.XMm, snapOptions)),
                RoundMm(SnapCoordinateToGrid(pointMm.YMm, snapOptions)));
        }

        public static ShapeDragDrawResult ComputeShapeBoundsMm(
            MmPoint anchorMm,
            MmPoint currentMm,
            bool lockSquareShift,
            bool centerAlt,
            CanvasSnapOptions? snapOptions = null)
        {
            var start = SnapPointToGrid(anchorMm, snapOptions);
            var curr = SnapPointToGrid(currentMm, snapOptions);

            var dx = curr.XMm - start.XMm;
            var dy = curr.YMm - start.YMm;

            if (lockSquareShift)
            {
                var side = Math.Max(Math.Abs(dx), Math.Abs(dy));
                dx = (dx < 0 ? -1.0 : 1.0) * side;
                dy = (dy < 0 ? -1.0 : 1.0) * side;
            }

            double left;
            double top;
            double width;
            double height;

            if (centerAlt)
            {
                var halfW = Math.Max(MinShapeSizeMm / 2.0, Math.Abs(dx));
                var halfH = Math.Max(MinShapeSizeMm / 2.0, Math.Abs(dy));
                if (lockSquareShift)
                {
                    var halfSide = Math.Max(halfW, halfH);
                    halfW = halfSide;
                    halfH = halfSide;
                }

                width = Math.Max(MinShapeSizeMm, halfW * 2.0);
                height = Math.Max(MinShapeSizeMm, halfH * 2.0);
                left = start.XMm - (width / 2.0);
                top = start.YMm - (height / 2.0);
            }
            else
            {
                var rawW = Math.Abs(dx);
                var rawH = Math.Abs(dy);
                width = Math.Max(MinShapeSizeMm, rawW);
                height = Math.Max(MinShapeSizeMm, rawH);
                if (lockSquareShift)
                {
                    var side = Math.Max(width, height);
                    width = side;
                    height = side;
                }

                left = dx < 0 ? start.XMm - width : start.XMm;
                top = dy < 0 ? start.YMm - height : start.YMm;
            }

            return new ShapeDragDrawResult(
                XMm: RoundMm(left),
                YMm: RoundMm(top),
                WidthMm: Math.Max(MinShapeSizeMm, RoundMm(width)),
                HeightMm: Math.Max(MinShapeSizeMm, RoundMm(height)));
        }

        public static LineDragDrawResult ComputeLineGeometryMm(
            MmPoint anchorMm,
            MmPoint currentMm,
            bool lockAngleShift,
            CanvasSnapOptions? snapOptions = null,
            double orthogonalBandMm = DefaultLineBandMm,
            double minLengthMm = MinLineLengthMm,
            bool snapAnchorToGrid = true)
        {
            var band = orthogonalBandMm > 0 && double.IsFinite(orthogonalBandMm)
                ? orthogonalBandMm
                : DefaultLineBandMm;
            var minLen = minLengthMm > 0 && double.IsFinite(minLengthMm)
                ? minLengthMm
                : MinLineLengthMm;

            var useGrid = snapOptions != null && snapOptions.SnapToGrid && snapOptions.GridStepMm > 0 && double.IsFinite(snapOptions.GridStepMm);
            var startRaw = (useGrid && snapAnchorToGrid)
                ? new MmPoint(SnapCoordinateToGrid(anchorMm.XMm, snapOptions), SnapCoordinateToGrid(anchorMm.YMm, snapOptions))
                : anchorMm;
            var endRaw = useGrid
                ? new MmPoint(SnapCoordinateToGrid(currentMm.XMm, snapOptions), SnapCoordinateToGrid(currentMm.YMm, snapOptions))
                : currentMm;

            var dx = endRaw.XMm - startRaw.XMm;
            var dy = endRaw.YMm - startRaw.YMm;
            var rawLen = Math.Sqrt((dx * dx) + (dy * dy));

            var start = new MmPoint(RoundMm(startRaw.XMm), RoundMm(startRaw.YMm));
            MmPoint end;

            var wasShiftLocked = false;
            var wasAutoOrtho = false;

            if (rawLen < 1e-6)
            {
                // Degenerate zero-length drag: default to minimum horizontal line to the right.
                var ex = RoundMm(start.XMm + minLen);
                var ey = start.YMm;
                return BuildLineResult(start.XMm, start.YMm, ex, ey, LineOrientation.Horizontal, band, minLen, wasAutoOrtho: true, wasShiftLocked: lockAngleShift);
            }

            if (lockAngleShift)
            {
                wasShiftLocked = true;
                var rawAngleDeg = Math.Atan2(dy, dx) * (180.0 / Math.PI);
                var snappedAngleDeg = Math.Round(rawAngleDeg / 45.0, MidpointRounding.AwayFromZero) * 45.0;
                var snappedRad = snappedAngleDeg * (Math.PI / 180.0);
                var projectedLen = Math.Max(minLen, rawLen);
                dx = Math.Cos(snappedRad) * projectedLen;
                dy = Math.Sin(snappedRad) * projectedLen;
                if (Math.Abs(dx) < 1e-6) dx = 0;
                if (Math.Abs(dy) < 1e-6) dy = 0;
                end = new MmPoint(RoundMm(start.XMm + dx), RoundMm(start.YMm + dy));
            }
            else
            {
                var absDx = Math.Abs(dx);
                var absDy = Math.Abs(dy);
                var angleFromHorizDeg = Math.Atan2(absDy, absDx) * (180.0 / Math.PI);
                var angleFromVertDeg = 90.0 - angleFromHorizDeg;

                if (angleFromHorizDeg <= OrthogonalAutoSnapAngleDeg + 1e-6)
                {
                    wasAutoOrtho = true;
                    dy = 0;
                    if (Math.Abs(dx) < minLen)
                    {
                        dx = (dx < 0 ? -1.0 : 1.0) * minLen;
                    }
                    end = new MmPoint(RoundMm(start.XMm + dx), start.YMm);
                }
                else if (angleFromVertDeg <= OrthogonalAutoSnapAngleDeg + 1e-6)
                {
                    wasAutoOrtho = true;
                    dx = 0;
                    if (Math.Abs(dy) < minLen)
                    {
                        dy = (dy < 0 ? -1.0 : 1.0) * minLen;
                    }
                    end = new MmPoint(start.XMm, RoundMm(start.YMm + dy));
                }
                else
                {
                    if (rawLen < minLen)
                    {
                        var scale = minLen / rawLen;
                        dx *= scale;
                        dy *= scale;
                    }
                    end = new MmPoint(RoundMm(start.XMm + dx), RoundMm(start.YMm + dy));
                }
            }

            var finalDx = end.XMm - start.XMm;
            var finalDy = end.YMm - start.YMm;

            LineOrientation orientation;
            if (Math.Abs(finalDy) < 1e-6)
            {
                orientation = LineOrientation.Horizontal;
            }
            else if (Math.Abs(finalDx) < 1e-6)
            {
                orientation = LineOrientation.Vertical;
            }
            else if ((finalDx > 0 && finalDy > 0) || (finalDx < 0 && finalDy < 0))
            {
                orientation = LineOrientation.DiagonalTopLeftToBottomRight;
            }
            else
            {
                orientation = LineOrientation.DiagonalBottomLeftToTopRight;
            }

            return BuildLineResult(start.XMm, start.YMm, end.XMm, end.YMm, orientation, band, minLen, wasAutoOrtho, wasShiftLocked);
        }

        private static LineDragDrawResult BuildLineResult(
            double sx,
            double sy,
            double ex,
            double ey,
            LineOrientation orientation,
            double bandMm,
            double minLenMm,
            bool wasAutoOrtho,
            bool wasShiftLocked)
        {
            var dx = ex - sx;
            var dy = ey - sy;
            var lengthMm = RoundMm(Math.Sqrt((dx * dx) + (dy * dy)));
            var angleDeg = Math.Round(Math.Atan2(dy, dx) * (180.0 / Math.PI), 1, MidpointRounding.AwayFromZero);
            if (Math.Abs(angleDeg) < 0.05 || Math.Abs(Math.Abs(angleDeg) - 180.0) < 0.05)
            {
                angleDeg = 0.0;
            }

            double xMm;
            double yMm;
            double wMm;
            double hMm;

            switch (orientation)
            {
                case LineOrientation.Horizontal:
                    xMm = RoundMm(Math.Min(sx, ex));
                    wMm = Math.Max(minLenMm, RoundMm(Math.Abs(dx)));
                    hMm = RoundMm(bandMm);
                    yMm = RoundMm(sy - (hMm / 2.0));
                    ey = sy;
                    break;

                case LineOrientation.Vertical:
                    yMm = RoundMm(Math.Min(sy, ey));
                    hMm = Math.Max(minLenMm, RoundMm(Math.Abs(dy)));
                    wMm = RoundMm(bandMm);
                    xMm = RoundMm(sx - (wMm / 2.0));
                    ex = sx;
                    break;

                case LineOrientation.DiagonalTopLeftToBottomRight:
                case LineOrientation.DiagonalBottomLeftToTopRight:
                default:
                    xMm = RoundMm(Math.Min(sx, ex));
                    yMm = RoundMm(Math.Min(sy, ey));
                    wMm = Math.Max(DesignerCanvasInteractionController.MinPositivePrecisionStepMm, RoundMm(Math.Abs(dx)));
                    hMm = Math.Max(DesignerCanvasInteractionController.MinPositivePrecisionStepMm, RoundMm(Math.Abs(dy)));
                    break;
            }

            return new LineDragDrawResult(
                StartXMm: RoundMm(sx),
                StartYMm: RoundMm(sy),
                EndXMm: RoundMm(ex),
                EndYMm: RoundMm(ey),
                XMm: xMm,
                YMm: yMm,
                WidthMm: wMm,
                HeightMm: hMm,
                Orientation: orientation,
                LengthMm: Math.Max(minLenMm, lengthMm),
                AngleDeg: angleDeg,
                WasOrthogonalAutoSnapped: wasAutoOrtho,
                WasShiftAngleLocked: wasShiftLocked);
        }

        private static double RoundMm(double v) =>
            Math.Round(v, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);
    }
}
