using System;
using System.Collections.Generic;
using System.Linq;
using LabelCraft.Core.Models;

namespace LabelCraft.Desktop.Services
{
    public readonly record struct CanvasPoint(double X, double Y);
    public readonly record struct CanvasSize(double Width, double Height);
    public readonly record struct CanvasRect(double X, double Y, double Width, double Height);
    public readonly record struct MmPoint(double XMm, double YMm);

    public enum ResizeHandle
    {
        None = 0,
        TopLeft = 1,
        Top = 2,
        TopRight = 3,
        Right = 4,
        BottomRight = 5,
        Bottom = 6,
        BottomLeft = 7,
        Left = 8,
        LineStart = 9,
        LineEnd = 10
    }

    public readonly record struct PointerDownResult(
        bool Handled,
        int SelectedIndex,
        bool DragStarted,
        ResizeHandle ActiveHandle = ResizeHandle.None);

    public readonly record struct PointerMoveResult(
        bool Moved,
        int ElementIndex,
        double NewXMm,
        double NewYMm,
        double NewWidthMm = 0,
        double NewHeightMm = 0,
        ResizeHandle ActiveHandle = ResizeHandle.None);

    public readonly record struct PointerUpResult(
        bool Committed,
        int ElementIndex,
        bool WasResize = false,
        ResizeHandle CompletedHandle = ResizeHandle.None);

    /// <summary>
    /// Handles design-mode canvas hit-testing, mm coordinate mapping, single-element drag,
    /// and 8-point resize lifecycle. Read-only in daily print mode.
    /// </summary>
    public sealed class DesignerCanvasInteractionController
    {
        public const int CoordinateDecimalPlaces = 2;

        /// <summary>
        /// Numerical precision step (0.01 mm) matching 2-decimal coordinate rounding; not a business minimum size threshold.
        /// Existing elements with positive size smaller than this step retain their positive floor without being forced upward.
        /// </summary>
        public const double MinPositivePrecisionStepMm = 0.01;
        private const double MinThinHitSizeMm = 2.5;
        private const double DragStartThresholdDip = 0.5;
        private const double HandleHitHalfSizeDip = 6.0;

        private bool _isDragging;
        private bool _isResizing;
        private ResizeHandle _activeHandle = ResizeHandle.None;
        private int _dragElementIndex = -1;
        private CanvasPoint _dragStartPoint;
        private double _dragInitialXMm;
        private double _dragInitialYMm;
        private double _dragInitialWidthMm;
        private double _dragInitialHeightMm;
        private LineOrientation? _dragInitialLineOrientation;
        private bool _dragInitialLineIsHorizontal;
        private RotationDegrees _dragInitialRotation;
        private MmPoint _dragLineFixedEndpointMm;
        private string? _preDragSnapshot;
        private bool _hasMoved;

        public bool IsDragging => _isDragging;
        public bool IsResizing => _isResizing;
        public bool IsInteracting => _isDragging || _isResizing;
        public ResizeHandle ActiveResizeHandle => _activeHandle;
        public int DraggingElementIndex => _dragElementIndex;
        public CanvasSnapOptions SnapOptions { get; set; } = new CanvasSnapOptions();
        public double? ActiveGuideVerticalXMm { get; private set; }
        public double? ActiveGuideHorizontalYMm { get; private set; }

        public MmPoint CanvasToMm(CanvasPoint point, CanvasSize surfaceSize, PageSetup page)
        {
            if (surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                page == null || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0)
            {
                return new MmPoint(0, 0);
            }

            var xMm = (point.X / surfaceSize.Width) * page.LabelWidthMm;
            var yMm = (point.Y / surfaceSize.Height) * page.LabelHeightMm;
            return new MmPoint(xMm, yMm);
        }

        public CanvasPoint MmToCanvas(MmPoint mm, CanvasSize surfaceSize, PageSetup page)
        {
            if (surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                page == null || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0)
            {
                return new CanvasPoint(0, 0);
            }

            var x = (mm.XMm / page.LabelWidthMm) * surfaceSize.Width;
            var y = (mm.YMm / page.LabelHeightMm) * surfaceSize.Height;
            return new CanvasPoint(x, y);
        }

        public static bool IsPointWithinCanvas(CanvasPoint point, CanvasSize surfaceSize)
        {
            return surfaceSize.Width > 0 &&
                   surfaceSize.Height > 0 &&
                   double.IsFinite(point.X) &&
                   double.IsFinite(point.Y) &&
                   point.X >= 0 &&
                   point.X <= surfaceSize.Width &&
                   point.Y >= 0 &&
                   point.Y <= surfaceSize.Height;
        }

        public MmPoint ComputePlacementPositionMm(
            LabelTemplate template,
            CanvasPoint clickPoint,
            CanvasSize surfaceSize,
            double elementWidthMm,
            double elementHeightMm)
        {
            if (template == null ||
                surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                template.Page == null || template.Page.LabelWidthMm <= 0 || template.Page.LabelHeightMm <= 0)
            {
                return new MmPoint(0, 0);
            }

            var visualMm = CanvasToMm(clickPoint, surfaceSize, template.Page);
            var rawX = Math.Round(visualMm.XMm - template.CalibrationOffset.OffsetXMm, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);
            var rawY = Math.Round(visualMm.YMm - template.CalibrationOffset.OffsetYMm, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);

            if (SnapOptions != null && (SnapOptions.SnapToElements || SnapOptions.SnapToGrid))
            {
                var snapped = CanvasSnapAndEditService.ComputeSnappedPositionForNewElement(
                    template,
                    rawX,
                    rawY,
                    elementWidthMm,
                    elementHeightMm,
                    SnapOptions);
                rawX = Math.Round(snapped.XMm, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);
                rawY = Math.Round(snapped.YMm, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);
            }

            return new MmPoint(rawX, rawY);
        }

        public CanvasRect GetElementVisualRectOnCanvas(LabelElement element, LabelTemplate template, CanvasSize surfaceSize)
        {
            if (element == null || template == null ||
                surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                template.Page.LabelWidthMm <= 0 || template.Page.LabelHeightMm <= 0)
            {
                return new CanvasRect(0, 0, 0, 0);
            }

            var scaleX = surfaceSize.Width / template.Page.LabelWidthMm;
            var scaleY = surfaceSize.Height / template.Page.LabelHeightMm;
            var visualXMm = element.XMm + template.CalibrationOffset.OffsetXMm;
            var visualYMm = element.YMm + template.CalibrationOffset.OffsetYMm;

            return new CanvasRect(
                visualXMm * scaleX,
                visualYMm * scaleY,
                Math.Max(0, element.WidthMm) * scaleX,
                Math.Max(0, element.HeightMm) * scaleY);
        }

        public IReadOnlyDictionary<ResizeHandle, CanvasPoint> GetResizeHandleCenters(
            LabelElement element,
            LabelTemplate template,
            CanvasSize surfaceSize)
        {
            var result = new Dictionary<ResizeHandle, CanvasPoint>(8);
            if (element == null || template == null ||
                surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                template.Page.LabelWidthMm <= 0 || template.Page.LabelHeightMm <= 0)
            {
                return result;
            }

            if (element is LineElement line)
            {
                var (sx, sy, ex, ey) = line.GetVisualEndpointsMm();
                var ox = template.CalibrationOffset.OffsetXMm;
                var oy = template.CalibrationOffset.OffsetYMm;
                result[ResizeHandle.LineStart] = MmToCanvas(new MmPoint(sx + ox, sy + oy), surfaceSize, template.Page);
                result[ResizeHandle.LineEnd] = MmToCanvas(new MmPoint(ex + ox, ey + oy), surfaceSize, template.Page);
                return result;
            }

            var rect = GetElementVisualRectOnCanvas(element, template, surfaceSize);
            var left = rect.X;
            var top = rect.Y;
            var width = Math.Max(4, rect.Width);
            var height = Math.Max(4, rect.Height);
            var right = left + width;
            var bottom = top + height;
            var midX = left + (width / 2.0);
            var midY = top + (height / 2.0);

            result[ResizeHandle.TopLeft] = new CanvasPoint(left, top);
            result[ResizeHandle.Top] = new CanvasPoint(midX, top);
            result[ResizeHandle.TopRight] = new CanvasPoint(right, top);
            result[ResizeHandle.Right] = new CanvasPoint(right, midY);
            result[ResizeHandle.BottomRight] = new CanvasPoint(right, bottom);
            result[ResizeHandle.Bottom] = new CanvasPoint(midX, bottom);
            result[ResizeHandle.BottomLeft] = new CanvasPoint(left, bottom);
            result[ResizeHandle.Left] = new CanvasPoint(left, midY);

            return result;
        }

        public ResizeHandle HitTestResizeHandle(
            LabelTemplate template,
            int selectedElementIndex,
            CanvasPoint point,
            CanvasSize surfaceSize)
        {
            if (template == null || selectedElementIndex < 0 || selectedElementIndex >= template.Elements.Count ||
                surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                template.Page.LabelWidthMm <= 0 || template.Page.LabelHeightMm <= 0)
            {
                return ResizeHandle.None;
            }

            if (!TemplateLayerResolver.IsElementEditableOnCanvas(template, template.Elements[selectedElementIndex]))
            {
                return ResizeHandle.None;
            }

            var centers = GetResizeHandleCenters(template.Elements[selectedElementIndex], template, surfaceSize);
            var bestHandle = ResizeHandle.None;
            var bestDistSq = double.MaxValue;

            foreach (var kv in centers)
            {
                var dx = point.X - kv.Value.X;
                var dy = point.Y - kv.Value.Y;
                if (Math.Abs(dx) <= HandleHitHalfSizeDip && Math.Abs(dy) <= HandleHitHalfSizeDip)
                {
                    var distSq = (dx * dx) + (dy * dy);
                    if (distSq < bestDistSq)
                    {
                        bestDistSq = distSq;
                        bestHandle = kv.Key;
                    }
                }
            }

            return bestHandle;
        }

        public int HitTestElementIndex(LabelTemplate template, CanvasPoint point, CanvasSize surfaceSize)
        {
            if (template == null || template.Elements.Count == 0 ||
                surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                template.Page.LabelWidthMm <= 0 || template.Page.LabelHeightMm <= 0)
            {
                return -1;
            }

            var mm = CanvasToMm(point, surfaceSize, template.Page);
            var offsetX = template.CalibrationOffset.OffsetXMm;
            var offsetY = template.CalibrationOffset.OffsetYMm;

            // Match SkiaLabelRenderer draw order (layer order -> ZIndex -> original index), skipping hidden/locked layers, then hit-test topmost first
            var ordered = template.Elements
                .Select((element, index) => (element, index))
                .Where(item => item.element != null && TemplateLayerResolver.IsElementEditableOnCanvas(template, item.element))
                .OrderBy(item => TemplateLayerResolver.GetElementLayerOrderIndex(template, item.element))
                .ThenBy(item => item.element.ZIndex)
                .ThenBy(item => item.index)
                .ToList();

            // Pass 1: exact element bounds (for diagonal lines, test distance to the actual segment rather than whole bounding box)
            for (var i = ordered.Count - 1; i >= 0; i--)
            {
                var el = ordered[i].element;
                if (el is LineElement lineEl && lineEl.UsesDiagonalLineFeatures)
                {
                    var (sx, sy, ex, ey) = lineEl.GetVisualEndpointsMm();
                    var tol = Math.Max(MinThinHitSizeMm / 2.0, Math.Max(0.3, lineEl.StrokeThicknessMm) / 2.0);
                    if (DistancePointToSegmentMm(mm.XMm, mm.YMm, sx + offsetX, sy + offsetY, ex + offsetX, ey + offsetY) <= tol)
                    {
                        return ordered[i].index;
                    }
                    continue;
                }

                var left = el.XMm + offsetX;
                var top = el.YMm + offsetY;
                var right = left + Math.Max(0, el.WidthMm);
                var bottom = top + Math.Max(0, el.HeightMm);

                if (mm.XMm >= left && mm.XMm <= right && mm.YMm >= top && mm.YMm <= bottom)
                {
                    return ordered[i].index;
                }
            }

            // Pass 2: expanded tolerance for thin elements (e.g. horizontal/vertical lines)
            for (var i = ordered.Count - 1; i >= 0; i--)
            {
                var el = ordered[i].element;
                if (el is LineElement lineEl && lineEl.UsesDiagonalLineFeatures)
                {
                    continue;
                }
                var padX = el.WidthMm < MinThinHitSizeMm ? (MinThinHitSizeMm - el.WidthMm) / 2.0 : 0.0;
                var padY = el.HeightMm < MinThinHitSizeMm ? (MinThinHitSizeMm - el.HeightMm) / 2.0 : 0.0;
                if (padX <= 0 && padY <= 0) continue;

                var left = el.XMm + offsetX - padX;
                var top = el.YMm + offsetY - padY;
                var right = el.XMm + offsetX + Math.Max(0, el.WidthMm) + padX;
                var bottom = el.YMm + offsetY + Math.Max(0, el.HeightMm) + padY;

                if (mm.XMm >= left && mm.XMm <= right && mm.YMm >= top && mm.YMm <= bottom)
                {
                    return ordered[i].index;
                }
            }

            return -1;
        }

        public PointerDownResult PointerDown(
            LabelTemplate template,
            bool isDesignMode,
            CanvasPoint point,
            CanvasSize surfaceSize,
            UndoRedoManager? undoRedo = null,
            int selectedElementIndex = -1)
        {
            if (!isDesignMode || template == null)
            {
                CancelInteraction();
                return new PointerDownResult(Handled: false, SelectedIndex: -1, DragStarted: false);
            }

            // 1. Check 8 resize handles of the currently selected element first
            if (selectedElementIndex >= 0 && selectedElementIndex < template.Elements.Count)
            {
                var handle = HitTestResizeHandle(template, selectedElementIndex, point, surfaceSize);
                if (handle != ResizeHandle.None)
                {
                    var selectedEl = template.Elements[selectedElementIndex];
                    _isDragging = false;
                    _isResizing = true;
                    _activeHandle = handle;
                    _dragElementIndex = selectedElementIndex;
                    _dragStartPoint = point;
                    _dragInitialXMm = selectedEl.XMm;
                    _dragInitialYMm = selectedEl.YMm;
                    _dragInitialWidthMm = selectedEl.WidthMm;
                    _dragInitialHeightMm = selectedEl.HeightMm;
                    _dragInitialRotation = selectedEl.Rotation;
                    if (selectedEl is LineElement selectedLine)
                    {
                        _dragInitialLineOrientation = selectedLine.Orientation;
                        _dragInitialLineIsHorizontal = selectedLine.IsHorizontal;
                        var (sx, sy, ex, ey) = selectedLine.GetVisualEndpointsMm();
                        _dragLineFixedEndpointMm = handle == ResizeHandle.LineStart
                            ? new MmPoint(ex, ey)
                            : new MmPoint(sx, sy);
                    }
                    _preDragSnapshot = (undoRedo ?? new UndoRedoManager()).CaptureSnapshot(template);
                    _hasMoved = false;

                    return new PointerDownResult(
                        Handled: true,
                        SelectedIndex: selectedElementIndex,
                        DragStarted: true,
                        ActiveHandle: handle);
                }
            }

            // 2. Otherwise hit-test elements for selection / move-drag
            var hitIndex = HitTestElementIndex(template, point, surfaceSize);
            if (hitIndex < 0)
            {
                CancelInteraction();
                return new PointerDownResult(Handled: true, SelectedIndex: -1, DragStarted: false);
            }

            var element = template.Elements[hitIndex];
            _isDragging = true;
            _isResizing = false;
            _activeHandle = ResizeHandle.None;
            _dragElementIndex = hitIndex;
            _dragStartPoint = point;
            _dragInitialXMm = element.XMm;
            _dragInitialYMm = element.YMm;
            _dragInitialWidthMm = element.WidthMm;
            _dragInitialHeightMm = element.HeightMm;
            _preDragSnapshot = (undoRedo ?? new UndoRedoManager()).CaptureSnapshot(template);
            _hasMoved = false;

            return new PointerDownResult(Handled: true, SelectedIndex: hitIndex, DragStarted: true);
        }

        public PointerMoveResult PointerMove(
            LabelTemplate template,
            bool isDesignMode,
            CanvasPoint point,
            CanvasSize surfaceSize,
            bool isShiftPressed = false)
        {
            if (!isDesignMode || template == null)
            {
                CancelInteraction(template, revert: true);
                return new PointerMoveResult(Moved: false, ElementIndex: -1, NewXMm: 0, NewYMm: 0);
            }

            if (!IsInteracting || _dragElementIndex < 0 || _dragElementIndex >= template.Elements.Count ||
                surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                template.Page.LabelWidthMm <= 0 || template.Page.LabelHeightMm <= 0)
            {
                return new PointerMoveResult(Moved: false, ElementIndex: -1, NewXMm: 0, NewYMm: 0);
            }

            var dxDip = point.X - _dragStartPoint.X;
            var dyDip = point.Y - _dragStartPoint.Y;
            if (!_hasMoved && Math.Abs(dxDip) < DragStartThresholdDip && Math.Abs(dyDip) < DragStartThresholdDip)
            {
                return new PointerMoveResult(
                    Moved: false,
                    ElementIndex: _dragElementIndex,
                    NewXMm: _dragInitialXMm,
                    NewYMm: _dragInitialYMm,
                    NewWidthMm: _dragInitialWidthMm,
                    NewHeightMm: _dragInitialHeightMm,
                    ActiveHandle: _activeHandle);
            }

            var deltaXMm = (dxDip / surfaceSize.Width) * template.Page.LabelWidthMm;
            var deltaYMm = (dyDip / surfaceSize.Height) * template.Page.LabelHeightMm;
            var element = template.Elements[_dragElementIndex];
            _hasMoved = true;

            if (_isResizing && _activeHandle != ResizeHandle.None)
            {
                if ((_activeHandle == ResizeHandle.LineStart || _activeHandle == ResizeHandle.LineEnd) &&
                    element is LineElement lineEl)
                {
                    return ApplyLineEndpointMove(template, lineEl, point, surfaceSize, isShiftPressed);
                }

                return ApplyResizeMove(element, deltaXMm, deltaYMm);
            }

            var rawXMm = _dragInitialXMm + deltaXMm;
            var rawYMm = _dragInitialYMm + deltaYMm;
            if (SnapOptions != null && (SnapOptions.SnapToElements || SnapOptions.SnapToGrid))
            {
                var snapped = CanvasSnapAndEditService.ComputeSnappedPosition(template, _dragElementIndex, rawXMm, rawYMm, SnapOptions);
                rawXMm = snapped.XMm;
                rawYMm = snapped.YMm;
                ActiveGuideVerticalXMm = snapped.GuideVerticalXMm;
                ActiveGuideHorizontalYMm = snapped.GuideHorizontalYMm;
            }
            else
            {
                ActiveGuideVerticalXMm = null;
                ActiveGuideHorizontalYMm = null;
            }

            var newXMm = Math.Round(rawXMm, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);
            var newYMm = Math.Round(rawYMm, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);

            if (Math.Abs(element.XMm - newXMm) < 1e-9 && Math.Abs(element.YMm - newYMm) < 1e-9)
            {
                return new PointerMoveResult(
                    Moved: false,
                    ElementIndex: _dragElementIndex,
                    NewXMm: element.XMm,
                    NewYMm: element.YMm,
                    NewWidthMm: element.WidthMm,
                    NewHeightMm: element.HeightMm);
            }

            element.XMm = newXMm;
            element.YMm = newYMm;
            return new PointerMoveResult(
                Moved: true,
                ElementIndex: _dragElementIndex,
                NewXMm: newXMm,
                NewYMm: newYMm,
                NewWidthMm: element.WidthMm,
                NewHeightMm: element.HeightMm);
        }

        private PointerMoveResult ApplyLineEndpointMove(
            LabelTemplate template,
            LineElement line,
            CanvasPoint pointerCanvas,
            CanvasSize surfaceSize,
            bool isShiftPressed)
        {
            var visualMm = CanvasToMm(pointerCanvas, surfaceSize, template.Page);
            var targetMm = new MmPoint(
                visualMm.XMm - template.CalibrationOffset.OffsetXMm,
                visualMm.YMm - template.CalibrationOffset.OffsetYMm);

            var bandMm = _dragInitialLineIsHorizontal
                ? (_dragInitialHeightMm > 0 ? _dragInitialHeightMm : CanvasDragDrawService.DefaultLineBandMm)
                : (_dragInitialWidthMm > 0 ? _dragInitialWidthMm : CanvasDragDrawService.DefaultLineBandMm);
            if (_dragInitialLineOrientation == LineOrientation.DiagonalTopLeftToBottomRight ||
                _dragInitialLineOrientation == LineOrientation.DiagonalBottomLeftToTopRight)
            {
                bandMm = Math.Max(CanvasDragDrawService.DefaultLineBandMm, Math.Max(0.3, line.StrokeThicknessMm));
            }

            var geo = CanvasDragDrawService.ComputeLineGeometryMm(
                _dragLineFixedEndpointMm,
                targetMm,
                lockAngleShift: isShiftPressed,
                snapOptions: SnapOptions,
                orthogonalBandMm: bandMm,
                minLengthMm: MinPositivePrecisionStepMm,
                snapAnchorToGrid: false);

            var changed =
                Math.Abs(line.XMm - geo.XMm) > 1e-9 ||
                Math.Abs(line.YMm - geo.YMm) > 1e-9 ||
                Math.Abs(line.WidthMm - geo.WidthMm) > 1e-9 ||
                Math.Abs(line.HeightMm - geo.HeightMm) > 1e-9 ||
                line.EffectiveOrientation != geo.Orientation ||
                line.Rotation != RotationDegrees.Deg0;

            if (!changed)
            {
                return new PointerMoveResult(
                    Moved: false,
                    ElementIndex: _dragElementIndex,
                    NewXMm: line.XMm,
                    NewYMm: line.YMm,
                    NewWidthMm: line.WidthMm,
                    NewHeightMm: line.HeightMm,
                    ActiveHandle: _activeHandle);
            }

            line.XMm = geo.XMm;
            line.YMm = geo.YMm;
            line.WidthMm = geo.WidthMm;
            line.HeightMm = geo.HeightMm;
            line.Rotation = RotationDegrees.Deg0;
            line.SetOrientation(geo.Orientation);

            return new PointerMoveResult(
                Moved: true,
                ElementIndex: _dragElementIndex,
                NewXMm: line.XMm,
                NewYMm: line.YMm,
                NewWidthMm: line.WidthMm,
                NewHeightMm: line.HeightMm,
                ActiveHandle: _activeHandle);
        }

        private static double DistancePointToSegmentMm(double px, double py, double x1, double y1, double x2, double y2)
        {
            var dx = x2 - x1;
            var dy = y2 - y1;
            var lenSq = (dx * dx) + (dy * dy);
            if (lenSq < 1e-9)
            {
                return Math.Sqrt(((px - x1) * (px - x1)) + ((py - y1) * (py - y1)));
            }

            var t = ((px - x1) * dx + (py - y1) * dy) / lenSq;
            if (t < 0) t = 0;
            else if (t > 1) t = 1;
            var projX = x1 + t * dx;
            var projY = y1 + t * dy;
            return Math.Sqrt(((px - projX) * (px - projX)) + ((py - projY) * (py - projY)));
        }

        private PointerMoveResult ApplyResizeMove(LabelElement element, double deltaXMm, double deltaYMm)
        {
            var initX = _dragInitialXMm;
            var initY = _dragInitialYMm;
            var initW = _dragInitialWidthMm;
            var initH = _dragInitialHeightMm;
            var initRight = initX + initW;
            var initBottom = initY + initH;

            var minW = initW > 0 ? Math.Min(MinPositivePrecisionStepMm, initW) : MinPositivePrecisionStepMm;
            var minH = initH > 0 ? Math.Min(MinPositivePrecisionStepMm, initH) : MinPositivePrecisionStepMm;

            var affectsLeft = _activeHandle == ResizeHandle.Left || _activeHandle == ResizeHandle.TopLeft || _activeHandle == ResizeHandle.BottomLeft;
            var affectsRight = _activeHandle == ResizeHandle.Right || _activeHandle == ResizeHandle.TopRight || _activeHandle == ResizeHandle.BottomRight;
            var affectsTop = _activeHandle == ResizeHandle.Top || _activeHandle == ResizeHandle.TopLeft || _activeHandle == ResizeHandle.TopRight;
            var affectsBottom = _activeHandle == ResizeHandle.Bottom || _activeHandle == ResizeHandle.BottomLeft || _activeHandle == ResizeHandle.BottomRight;
            var isCorner = (affectsLeft || affectsRight) && (affectsTop || affectsBottom);

            var newX = initX;
            var newY = initY;
            var newW = initW;
            var newH = initH;

            if (isCorner && element is ImageElement img && img.KeepAspectRatio && initW > 0 && initH > 0)
            {
                var rawW = affectsRight ? (initW + deltaXMm) : (initW - deltaXMm);
                var rawH = affectsBottom ? (initH + deltaYMm) : (initH - deltaYMm);

                var scaleX = rawW / initW;
                var scaleY = rawH / initH;
                var scale = Math.Abs(scaleX - 1.0) >= Math.Abs(scaleY - 1.0) ? scaleX : scaleY;

                var minScale = Math.Max(minW / initW, minH / initH);
                scale = Math.Max(minScale, scale);

                newW = ClampAndRoundPositiveSize(initW * scale, minW);
                newH = ClampAndRoundPositiveSize(initH * scale, minH);

                newX = affectsLeft ? ComputeAnchoredOrigin(initRight, newW) : initX;
                newY = affectsTop ? ComputeAnchoredOrigin(initBottom, newH) : initY;
            }
            else
            {
                if (affectsRight)
                {
                    newW = ClampAndRoundPositiveSize(initW + deltaXMm, minW);
                    newX = initX;
                }
                else if (affectsLeft)
                {
                    newW = ClampAndRoundPositiveSize(initW - deltaXMm, minW);
                    newX = ComputeAnchoredOrigin(initRight, newW);
                }

                if (affectsBottom)
                {
                    newH = ClampAndRoundPositiveSize(initH + deltaYMm, minH);
                    newY = initY;
                }
                else if (affectsTop)
                {
                    newH = ClampAndRoundPositiveSize(initH - deltaYMm, minH);
                    newY = ComputeAnchoredOrigin(initBottom, newH);
                }
            }

            if (Math.Abs(element.XMm - newX) < 1e-9 &&
                Math.Abs(element.YMm - newY) < 1e-9 &&
                Math.Abs(element.WidthMm - newW) < 1e-9 &&
                Math.Abs(element.HeightMm - newH) < 1e-9)
            {
                return new PointerMoveResult(
                    Moved: false,
                    ElementIndex: _dragElementIndex,
                    NewXMm: element.XMm,
                    NewYMm: element.YMm,
                    NewWidthMm: element.WidthMm,
                    NewHeightMm: element.HeightMm,
                    ActiveHandle: _activeHandle);
            }

            element.XMm = newX;
            element.YMm = newY;
            element.WidthMm = newW;
            element.HeightMm = newH;

            return new PointerMoveResult(
                Moved: true,
                ElementIndex: _dragElementIndex,
                NewXMm: newX,
                NewYMm: newY,
                NewWidthMm: newW,
                NewHeightMm: newH,
                ActiveHandle: _activeHandle);
        }

        private static double ClampAndRoundPositiveSize(double rawSize, double minPositiveSize)
        {
            if (!double.IsFinite(rawSize) || rawSize <= minPositiveSize)
            {
                return minPositiveSize;
            }

            var rounded = Math.Round(rawSize, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);
            return rounded < minPositiveSize ? minPositiveSize : rounded;
        }

        private static double ComputeAnchoredOrigin(double oppositeEdge, double newSize)
        {
            var rawOrigin = oppositeEdge - newSize;
            return newSize < MinPositivePrecisionStepMm
                ? rawOrigin
                : Math.Round(rawOrigin, CoordinateDecimalPlaces, MidpointRounding.AwayFromZero);
        }

        public PointerUpResult PointerUp(LabelTemplate template, UndoRedoManager undoRedo)
        {
            if (!IsInteracting)
            {
                return new PointerUpResult(Committed: false, ElementIndex: -1, WasResize: false);
            }

            var idx = _dragElementIndex;
            var moved = _hasMoved;
            var wasResize = _isResizing;
            var completedHandle = _activeHandle;
            var snapshot = _preDragSnapshot;
            var initX = _dragInitialXMm;
            var initY = _dragInitialYMm;
            var initW = _dragInitialWidthMm;
            var initH = _dragInitialHeightMm;
            var initLineOrient = _dragInitialLineOrientation;
            var initLineHoriz = _dragInitialLineIsHorizontal;
            var initRotation = _dragInitialRotation;

            ResetDragState();

            if (moved && template != null && idx >= 0 && idx < template.Elements.Count && !string.IsNullOrEmpty(snapshot))
            {
                var element = template.Elements[idx];
                var lineChanged = element is LineElement ln &&
                    (ln.Orientation != initLineOrient || ln.IsHorizontal != initLineHoriz || ln.Rotation != initRotation);
                if (Math.Abs(element.XMm - initX) > 1e-9 ||
                    Math.Abs(element.YMm - initY) > 1e-9 ||
                    Math.Abs(element.WidthMm - initW) > 1e-9 ||
                    Math.Abs(element.HeightMm - initH) > 1e-9 ||
                    lineChanged)
                {
                    undoRedo.PushCapturedSnapshot(snapshot);
                    return new PointerUpResult(Committed: true, ElementIndex: idx, WasResize: wasResize, CompletedHandle: completedHandle);
                }
            }

            return new PointerUpResult(Committed: false, ElementIndex: idx, WasResize: wasResize, CompletedHandle: completedHandle);
        }

        public void CancelDrag(LabelTemplate? template = null, bool revertPosition = false)
        {
            CancelInteraction(template, revertPosition);
        }

        public void CancelInteraction(LabelTemplate? template = null, bool revert = false)
        {
            if (IsInteracting && revert && template != null &&
                _dragElementIndex >= 0 && _dragElementIndex < template.Elements.Count)
            {
                var el = template.Elements[_dragElementIndex];
                el.XMm = _dragInitialXMm;
                el.YMm = _dragInitialYMm;
                el.WidthMm = _dragInitialWidthMm;
                el.HeightMm = _dragInitialHeightMm;
                el.Rotation = _dragInitialRotation;
                if (el is LineElement ln)
                {
                    ln.Orientation = _dragInitialLineOrientation;
                    ln.IsHorizontal = _dragInitialLineIsHorizontal;
                }
            }

            ResetDragState();
        }

        private void ResetDragState()
        {
            _isDragging = false;
            _isResizing = false;
            _activeHandle = ResizeHandle.None;
            _dragElementIndex = -1;
            _dragStartPoint = default;
            _dragInitialXMm = 0;
            _dragInitialYMm = 0;
            _dragInitialWidthMm = 0;
            _dragInitialHeightMm = 0;
            _dragInitialLineOrientation = null;
            _dragInitialLineIsHorizontal = true;
            _dragInitialRotation = RotationDegrees.Deg0;
            _dragLineFixedEndpointMm = default;
            _preDragSnapshot = null;
            _hasMoved = false;
            ActiveGuideVerticalXMm = null;
            ActiveGuideHorizontalYMm = null;
        }
    }
}
