using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;
using LabelCraft.Rendering.Shapes;

namespace LabelCraft.Desktop
{
    public partial class MainWindow
    {
        private bool _isDragDrawing;
        private CanvasPlacementTool _dragDrawTool = CanvasPlacementTool.None;
        private CanvasPoint _dragDrawStartPx;
        private CanvasPoint _dragDrawCurrentPx;
        private CanvasSize _dragDrawSurfaceSize;
        private MmPoint _dragDrawStartMm;
        private bool _dragDrawExceededThreshold;
        private ShapeDragDrawResult? _lastShapeDragDraw;
        private LineDragDrawResult? _lastLineDragDraw;
        private string? _lastShapePreviewSvgDataForTest;
        private string? _lastDragDrawBadgeTextForTest;

        internal bool IsDragDrawingForTest => _isDragDrawing;
        internal bool DragDrawExceededThresholdForTest => _dragDrawExceededThreshold;
        internal string? LastShapePreviewSvgDataForTest => _lastShapePreviewSvgDataForTest;
        internal string? LastDragDrawBadgeTextForTest => _lastDragDrawBadgeTextForTest;
        internal ShapeDragDrawResult? LastShapeDragDrawForTest => _lastShapeDragDraw;
        internal LineDragDrawResult? LastLineDragDrawForTest => _lastLineDragDraw;

        internal bool HandleDragDrawMouseDownForTest(CanvasPoint pos, CanvasSize surfaceSize)
            => TryBeginDragDraw(pos, surfaceSize, captureMouse: false);

        internal bool HandleDragDrawMouseMoveForTest(CanvasPoint pos, CanvasSize surfaceSize, bool isShiftPressed = false, bool isAltPressed = false)
            => TryUpdateDragDraw(pos, surfaceSize, isShiftPressed, isAltPressed);

        internal bool HandleDragDrawMouseUpForTest(CanvasPoint pos, CanvasSize surfaceSize, bool isShiftPressed = false, bool isAltPressed = false)
            => TryCompleteDragDraw(pos, surfaceSize, isShiftPressed, isAltPressed);

        internal void CancelDragDrawForTest(bool updateStatus = false)
            => CancelDragDraw(updateStatus);

        private static bool SupportsDragDraw(CanvasPlacementTool tool)
            => tool == CanvasPlacementTool.Rect || tool == CanvasPlacementTool.Line;

        private bool TryBeginDragDraw(CanvasPoint pos, CanvasSize surfaceSize, bool captureMouse)
        {
            if (!_isDesignMode || _currentLoaded == null || !SupportsDragDraw(_pendingPlacementTool))
            {
                return false;
            }

            if (!DesignerCanvasInteractionController.IsPointWithinCanvas(pos, surfaceSize))
            {
                return false;
            }

            _canvasInteraction.CancelInteraction();

            var tpl = _currentLoaded.Template;
            var visualMm = _canvasInteraction.CanvasToMm(pos, surfaceSize, tpl.Page);
            var rawMm = new MmPoint(
                visualMm.XMm - tpl.CalibrationOffset.OffsetXMm,
                visualMm.YMm - tpl.CalibrationOffset.OffsetYMm);

            _isDragDrawing = true;
            _dragDrawTool = _pendingPlacementTool;
            _dragDrawStartPx = pos;
            _dragDrawCurrentPx = pos;
            _dragDrawSurfaceSize = surfaceSize;
            _dragDrawStartMm = rawMm;
            _dragDrawExceededThreshold = false;
            _lastShapeDragDraw = null;
            _lastLineDragDraw = null;
            _lastShapePreviewSvgDataForTest = null;
            _lastDragDrawBadgeTextForTest = null;

            ClearDragDrawOverlay();

            if (captureMouse)
            {
                CaptureCanvasMouse();
            }

            return true;
        }

        private bool TryUpdateDragDraw(CanvasPoint pos, CanvasSize surfaceSize, bool isShiftPressed, bool isAltPressed)
        {
            if (!_isDragDrawing || !_isDesignMode || _currentLoaded == null)
            {
                return false;
            }

            _dragDrawCurrentPx = pos;
            _dragDrawSurfaceSize = surfaceSize;

            _dragDrawExceededThreshold = CanvasDragDrawService.IsDragBeyondThreshold(_dragDrawStartPx, pos);

            if (!_dragDrawExceededThreshold)
            {
                ClearDragDrawOverlay();
                return true;
            }

            var tpl = _currentLoaded.Template;
            var visualMm = _canvasInteraction.CanvasToMm(pos, surfaceSize, tpl.Page);
            var currentMm = new MmPoint(
                visualMm.XMm - tpl.CalibrationOffset.OffsetXMm,
                visualMm.YMm - tpl.CalibrationOffset.OffsetYMm);

            if (_dragDrawTool == CanvasPlacementTool.Rect)
            {
                var shapeRes = CanvasDragDrawService.ComputeShapeBoundsMm(
                    _dragDrawStartMm,
                    currentMm,
                    lockSquareShift: isShiftPressed,
                    centerAlt: isAltPressed,
                    snapOptions: _canvasInteraction.SnapOptions);
                _lastShapeDragDraw = shapeRes;
                RenderShapeDragDrawOverlay(tpl, shapeRes, surfaceSize);
                if (StatusBarText != null)
                {
                    var preset = _selectedShapePreset ?? ShapeLibraryCatalog.Presets[0];
                    StatusBarText.Text = $"绘制形状（{preset.DisplayName}）：X={shapeRes.XMm:0.##} mm, Y={shapeRes.YMm:0.##} mm, W={shapeRes.WidthMm:0.##} mm, H={shapeRes.HeightMm:0.##} mm";
                }
            }
            else if (_dragDrawTool == CanvasPlacementTool.Line)
            {
                var lineRes = CanvasDragDrawService.ComputeLineGeometryMm(
                    _dragDrawStartMm,
                    currentMm,
                    lockAngleShift: isShiftPressed,
                    snapOptions: _canvasInteraction.SnapOptions);
                _lastLineDragDraw = lineRes;
                RenderLineDragDrawOverlay(tpl, lineRes, surfaceSize);
                if (StatusBarText != null)
                {
                    var snapTag = lineRes.WasShiftAngleLocked
                        ? " [Shift 锁定]"
                        : (lineRes.WasOrthogonalAutoSnapped ? " [正交吸附]" : string.Empty);
                    StatusBarText.Text = $"绘制分隔线：长度 {lineRes.LengthMm:0.##} mm · 角度 {lineRes.AngleDeg:0.#}°{snapTag}";
                }
            }

            return true;
        }

        private bool TryCompleteDragDraw(CanvasPoint pos, CanvasSize surfaceSize, bool isShiftPressed, bool isAltPressed)
        {
            if (!_isDragDrawing)
            {
                return false;
            }

            var tool = _dragDrawTool;
            var startPx = _dragDrawStartPx;
            var startMm = _dragDrawStartMm;
            var exceeded = CanvasDragDrawService.IsDragBeyondThreshold(startPx, pos);

            ClearDragDrawOverlay();
            ResetDragDrawState();

            if (IsCanvasMouseCaptured)
            {
                ReleaseCanvasMouseCapture();
            }

            if (!_isDesignMode || _currentLoaded == null)
            {
                CancelPendingPlacement(updateStatus: false);
                return false;
            }

            if (!exceeded)
            {
                // Click-to-place fallback (< 4 px screen displacement)
                return PlacePendingElementAtCanvasPoint(startPx, surfaceSize);
            }

            var tpl = _currentLoaded.Template;
            var visualMm = _canvasInteraction.CanvasToMm(pos, surfaceSize, tpl.Page);
            var currentMm = new MmPoint(
                visualMm.XMm - tpl.CalibrationOffset.OffsetXMm,
                visualMm.YMm - tpl.CalibrationOffset.OffsetYMm);

            if (tool == CanvasPlacementTool.Rect)
            {
                var shapeRes = CanvasDragDrawService.ComputeShapeBoundsMm(
                    startMm,
                    currentMm,
                    lockSquareShift: isShiftPressed,
                    centerAlt: isAltPressed,
                    snapOptions: _canvasInteraction.SnapOptions);
                var preset = _selectedShapePreset ?? ShapeLibraryCatalog.Presets[0];
                _undoRedo.PushSnapshot(tpl);
                var shapeEl = ShapeLibraryCatalog.CreateElement(preset, shapeRes.XMm, shapeRes.YMm);
                shapeEl.WidthMm = shapeRes.WidthMm;
                shapeEl.HeightMm = shapeRes.HeightMm;
                tpl.Elements.Add(shapeEl);

                FinalizeDragDrawnElement(tool, tpl,
                    $"已绘制{GetPlacementToolDisplayName(tool)}：X={shapeEl.XMm:0.##} mm, Y={shapeEl.YMm:0.##} mm, W={shapeEl.WidthMm:0.##} mm, H={shapeEl.HeightMm:0.##} mm");
                return true;
            }

            if (tool == CanvasPlacementTool.Line)
            {
                var lineRes = CanvasDragDrawService.ComputeLineGeometryMm(
                    startMm,
                    currentMm,
                    lockAngleShift: isShiftPressed,
                    snapOptions: _canvasInteraction.SnapOptions);
                _undoRedo.PushSnapshot(tpl);
                var lineEl = new LineElement
                {
                    Name = LocalizationService.TranslateRuntimeText("分隔线"),
                    XMm = lineRes.XMm,
                    YMm = lineRes.YMm,
                    WidthMm = lineRes.WidthMm,
                    HeightMm = lineRes.HeightMm,
                    StrokeThicknessMm = 0.2
                };
                lineEl.SetOrientation(lineRes.Orientation);
                tpl.Elements.Add(lineEl);

                FinalizeDragDrawnElement(tool, tpl,
                    $"已绘制分隔线：长度 {lineRes.LengthMm:0.##} mm · 角度 {lineRes.AngleDeg:0.#}°");
                return true;
            }

            return false;
        }

        private void FinalizeDragDrawnElement(CanvasPlacementTool tool, LabelTemplate tpl, string statusText)
        {
            CancelPendingPlacement(updateStatus: false);
            _suppressNextPlacementDoubleClick = true;
            var newIndex = tpl.Elements.Count - 1;
            RefreshElementsTree(newIndex);
            RefreshLivePreview();
            UpdateUndoRedoButtonStates();
            RefreshTemplateTabsBar();
            if (StatusBarText != null)
            {
                StatusBarText.Text = statusText;
            }
        }

        private void CancelDragDraw(bool updateStatus = false)
        {
            var wasDrawing = _isDragDrawing;
            ClearDragDrawOverlay();
            ResetDragDrawState();

            if (IsCanvasMouseCaptured)
            {
                ReleaseCanvasMouseCapture();
            }

            if (wasDrawing && updateStatus && StatusBarText != null)
            {
                StatusBarText.Text = "已取消绘制，恢复选择模式。";
            }
        }

        private void ResetDragDrawState()
        {
            _isDragDrawing = false;
            _dragDrawTool = CanvasPlacementTool.None;
            _dragDrawStartPx = default;
            _dragDrawCurrentPx = default;
            _dragDrawSurfaceSize = default;
            _dragDrawStartMm = default;
            _dragDrawExceededThreshold = false;
        }

        private void ClearDragDrawOverlay()
        {
            if (DesignerDragDrawOverlay != null)
            {
                DesignerDragDrawOverlay.Children.Clear();
            }
        }

        private void RenderShapeDragDrawOverlay(LabelTemplate tpl, ShapeDragDrawResult shapeRes, CanvasSize surfaceSize)
        {
            if (DesignerDragDrawOverlay == null || surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                tpl.Page.LabelWidthMm <= 0 || tpl.Page.LabelHeightMm <= 0)
            {
                return;
            }

            DesignerDragDrawOverlay.Children.Clear();

            var scaleX = surfaceSize.Width / tpl.Page.LabelWidthMm;
            var scaleY = surfaceSize.Height / tpl.Page.LabelHeightMm;
            var xPx = (shapeRes.XMm + tpl.CalibrationOffset.OffsetXMm) * scaleX;
            var yPx = (shapeRes.YMm + tpl.CalibrationOffset.OffsetYMm) * scaleY;
            var wPx = Math.Max(2.0, shapeRes.WidthMm * scaleX);
            var hPx = Math.Max(2.0, shapeRes.HeightMm * scaleY);

            var preset = _selectedShapePreset ?? ShapeLibraryCatalog.Presets[0];
            var previewEl = ShapeLibraryCatalog.CreateElement(preset, shapeRes.XMm, shapeRes.YMm);
            previewEl.WidthMm = shapeRes.WidthMm;
            previewEl.HeightMm = shapeRes.HeightMm;

            var effectiveDpi = Math.Max(72, (int)Math.Round(scaleX * 25.4));
            var strokePx = Math.Max(1.25f, (float)(Math.Max(0.25, previewEl.StrokeThicknessMm) * scaleX));
            var svgData = ShapeGeometryBuilder.BuildSvgPathData(previewEl, (float)wPx, (float)hPx, strokePx, effectiveDpi);
            _lastShapePreviewSvgDataForTest = svgData;

            var accentBrush = new SolidColorBrush(Color.FromRgb(0, 102, 204));
            var fillBrush = previewEl.IsFilled
                ? new SolidColorBrush(Color.FromArgb(72, 0, 102, 204))
                : new SolidColorBrush(Color.FromArgb(24, 0, 102, 204));

            if (!string.IsNullOrWhiteSpace(svgData))
            {
                var path = new Path
                {
                    Data = Geometry.Parse(svgData),
                    Stroke = accentBrush,
                    StrokeThickness = Math.Max(1.5, Math.Min(3.0, strokePx)),
                    Fill = fillBrush,
                    IsHitTestVisible = false
                };
                if (previewEl.DashStyle != ShapeDashStyle.Solid)
                {
                    path.StrokeDashArray = previewEl.DashStyle switch
                    {
                        ShapeDashStyle.Dash => new DoubleCollection { 4, 2 },
                        ShapeDashStyle.Dot => new DoubleCollection { 1, 2 },
                        ShapeDashStyle.DashDot => new DoubleCollection { 4, 2, 1, 2 },
                        _ => null
                    };
                }
                Canvas.SetLeft(path, xPx);
                Canvas.SetTop(path, yPx);
                DesignerDragDrawOverlay.Children.Add(path);
            }

            var badgeText = $"{shapeRes.WidthMm:0.##} × {shapeRes.HeightMm:0.##} mm";
            _lastDragDrawBadgeTextForTest = badgeText;
            AddDragDrawBadge(badgeText, xPx, yPx >= 24 ? yPx - 24 : yPx + hPx + 6, surfaceSize);
        }

        private void RenderLineDragDrawOverlay(LabelTemplate tpl, LineDragDrawResult lineRes, CanvasSize surfaceSize)
        {
            if (DesignerDragDrawOverlay == null || surfaceSize.Width <= 0 || surfaceSize.Height <= 0 ||
                tpl.Page.LabelWidthMm <= 0 || tpl.Page.LabelHeightMm <= 0)
            {
                return;
            }

            DesignerDragDrawOverlay.Children.Clear();

            var ox = tpl.CalibrationOffset.OffsetXMm;
            var oy = tpl.CalibrationOffset.OffsetYMm;
            var p1 = _canvasInteraction.MmToCanvas(new MmPoint(lineRes.StartXMm + ox, lineRes.StartYMm + oy), surfaceSize, tpl.Page);
            var p2 = _canvasInteraction.MmToCanvas(new MmPoint(lineRes.EndXMm + ox, lineRes.EndYMm + oy), surfaceSize, tpl.Page);

            var accentBrush = new SolidColorBrush(Color.FromRgb(0, 102, 204));

            var previewLine = new Line
            {
                X1 = p1.X,
                Y1 = p1.Y,
                X2 = p2.X,
                Y2 = p2.Y,
                Stroke = accentBrush,
                StrokeThickness = 2.0,
                IsHitTestVisible = false
            };
            DesignerDragDrawOverlay.Children.Add(previewLine);

            AddLineEndpointDot(p1, accentBrush);
            AddLineEndpointDot(p2, accentBrush);

            var orientTag = lineRes.Orientation switch
            {
                LineOrientation.Horizontal => LocalizationService.TranslateRuntimeText("水平"),
                LineOrientation.Vertical => LocalizationService.TranslateRuntimeText("垂直"),
                _ => $"{lineRes.AngleDeg:0.#}°"
            };
            var badgeText = $"{lineRes.LengthMm:0.##} mm · {orientTag}";
            _lastDragDrawBadgeTextForTest = badgeText;

            var midX = (p1.X + p2.X) / 2.0;
            var midY = Math.Min(p1.Y, p2.Y);
            AddDragDrawBadge(badgeText, midX - 42, midY >= 26 ? midY - 24 : Math.Max(p1.Y, p2.Y) + 8, surfaceSize);
        }

        private void AddLineEndpointDot(CanvasPoint pt, Brush stroke)
        {
            var dot = new Ellipse
            {
                Width = 8,
                Height = 8,
                Fill = Brushes.White,
                Stroke = stroke,
                StrokeThickness = 1.8,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, pt.X - 4);
            Canvas.SetTop(dot, pt.Y - 4);
            DesignerDragDrawOverlay.Children.Add(dot);
        }

        private void AddDragDrawBadge(string text, double left, double top, CanvasSize surfaceSize)
        {
            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(0, 102, 204)),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(7, 2, 7, 2),
                IsHitTestVisible = false,
                Child = new TextBlock
                {
                    Text = text,
                    Foreground = Brushes.White,
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold
                }
            };
            Canvas.SetLeft(badge, Math.Max(0, Math.Min(left, Math.Max(0, surfaceSize.Width - 130))));
            Canvas.SetTop(badge, Math.Max(0, top));
            DesignerDragDrawOverlay.Children.Add(badge);
        }
    }
}
