using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Models;
using AutoLabel.Desktop.Services;

namespace AutoLabel.Desktop;

public partial class MainWindow
{
    private bool _isUpdatingMeasurementUi;
    private bool _isMeasureToolActive;
    private bool _isDraggingMeasureRuler;
    private TemporaryRulerLine? _draftMeasureRuler;
    private List<ElementMarginMeasurement> _lastMarginMeasurements = new();
    private List<ElementMarginMeasurement> _measureSnapInkCache = new();

    internal bool ShowMarginRulerForTest => GetActiveTab()?.ShowMarginRuler ?? false;
    internal bool IsMeasureToolActiveForTest => _isMeasureToolActive;
    internal IReadOnlyList<ElementMarginMeasurement> LastMarginMeasurementsForTest => _lastMarginMeasurements;
    internal IReadOnlyList<TemporaryRulerLine> TemporaryRulersForTest
        => GetActiveTab()?.TemporaryRulers ?? (IReadOnlyList<TemporaryRulerLine>)Array.Empty<TemporaryRulerLine>();

    internal void SetShowMarginRulerForTest(bool enabled)
    {
        if (!_isDesignMode) return;
        var tab = GetActiveTab();
        if (tab == null) return;
        tab.ShowMarginRuler = enabled;
        RefreshMeasurementRulerUi();
    }

    internal void SetMeasureToolActiveForTest(bool active)
    {
        if (!_isDesignMode && active) return;
        SetMeasureToolActive(active, updateStatus: false);
    }

    internal bool StartMeasureDragForTest(CanvasPoint pos, CanvasSize surfaceSize)
        => TryHandleMeasureToolLeftDown(pos, surfaceSize, captureMouse: false);

    internal bool MoveMeasureDragForTest(CanvasPoint pos, CanvasSize surfaceSize, bool lockAxis)
        => TryHandleMeasureToolMouseMove(pos, surfaceSize, lockAxis);

    internal bool CompleteMeasureDragForTest()
        => TryHandleMeasureToolLeftUp();

    internal bool DeleteTemporaryRulerForTest(Guid rulerId)
        => RemoveTemporaryRuler(rulerId);

    internal void ClearTemporaryRulersForTest()
        => ClearAllTemporaryRulers();

    internal void ExitMeasureToolForTest()
        => ExitMeasureTool(updateStatus: false);

    private OpenTemplateTab? GetActiveTab()
    {
        if (_activeTabIndex >= 0 && _activeTabIndex < _openTabs.Count)
        {
            return _openTabs[_activeTabIndex];
        }
        return null;
    }

    private void OnShowMarginRulerChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingMeasurementUi || !_isDesignMode) return;
        var tab = GetActiveTab();
        if (tab == null) return;
        tab.ShowMarginRuler = ShowMarginRulerCheck?.IsChecked == true;
        RefreshMeasurementOverlays();
    }

    private void OnMeasureToolChanged(object sender, RoutedEventArgs e)
    {
        if (_isUpdatingMeasurementUi) return;
        if (!_isDesignMode)
        {
            ExitMeasureTool(updateStatus: false);
            return;
        }

        var active = MeasureToolCheck?.IsChecked == true;
        SetMeasureToolActive(active, updateStatus: true);
    }

    private void OnClearRulersClick(object sender, RoutedEventArgs e)
    {
        if (!_isDesignMode) return;
        ClearAllTemporaryRulers();
    }

    private void SetMeasureToolActive(bool active, bool updateStatus)
    {
        if (active)
        {
            if (_pendingPlacementTool != CanvasPlacementTool.None)
            {
                CancelPendingPlacement(updateStatus: false);
            }

            _isMeasureToolActive = true;
            _isDraggingMeasureRuler = false;
            _draftMeasureRuler = null;
            RebuildMeasureSnapInkCache();
            if (DesignerCanvasSurface != null)
            {
                DesignerCanvasSurface.Cursor = Cursors.Cross;
            }
            if (updateStatus && StatusBarText != null)
            {
                StatusBarText.Text = "测距模式：在画布拖拽拉出临时标尺（自动吸附边框与元素边缘，按 Shift 水平/垂直锁定，Esc 或右键退出；关闭不保存）";
            }
        }
        else
        {
            ExitMeasureTool(updateStatus);
            return;
        }

        SyncMeasurementToolbarChecks();
        RefreshManualRulerOverlay();
    }

    private void ExitMeasureTool(bool updateStatus)
    {
        var wasActive = _isMeasureToolActive || _isDraggingMeasureRuler;
        _isMeasureToolActive = false;
        _isDraggingMeasureRuler = false;
        _draftMeasureRuler = null;
        _measureSnapInkCache.Clear();

        if (DesignerCanvasSurface != null && DesignerCanvasSurface.IsMouseCaptured)
        {
            DesignerCanvasSurface.ReleaseMouseCapture();
        }
        if (DesignerCanvasSurface != null && _pendingPlacementTool == CanvasPlacementTool.None)
        {
            DesignerCanvasSurface.Cursor = Cursors.Arrow;
        }

        SyncMeasurementToolbarChecks();
        RefreshManualRulerOverlay();

        if (wasActive && updateStatus && StatusBarText != null)
        {
            StatusBarText.Text = "已退出测距模式。";
        }
    }

    private void SyncMeasurementToolbarChecks()
    {
        _isUpdatingMeasurementUi = true;
        try
        {
            var tab = GetActiveTab();
            if (ShowMarginRulerCheck != null)
            {
                ShowMarginRulerCheck.IsChecked = _isDesignMode && tab?.ShowMarginRuler == true;
            }
            if (MeasureToolCheck != null)
            {
                MeasureToolCheck.IsChecked = _isDesignMode && _isMeasureToolActive;
            }
            if (ClearRulersBtn != null)
            {
                var hasRulers = _isDesignMode && tab != null && tab.TemporaryRulers.Count > 0;
                ClearRulersBtn.Visibility = hasRulers ? Visibility.Visible : Visibility.Collapsed;
            }
        }
        finally
        {
            _isUpdatingMeasurementUi = false;
        }
    }

    private void RefreshMeasurementRulerUi()
    {
        if (!_isDesignMode)
        {
            _isMeasureToolActive = false;
            _isDraggingMeasureRuler = false;
            _draftMeasureRuler = null;
            _measureSnapInkCache.Clear();
        }
        else if (_isMeasureToolActive)
        {
            RebuildMeasureSnapInkCache();
        }

        SyncMeasurementToolbarChecks();
        RefreshMeasurementOverlays();
    }

    private void RebuildMeasureSnapInkCache()
    {
        _measureSnapInkCache = new List<ElementMarginMeasurement>();
        if (!_isDesignMode || _currentLoaded?.Template?.Page == null)
        {
            return;
        }

        var projected = GlobalDataSourceResolver.Project(_currentLoaded.Template, _currentLoaded.RuntimeState, _globalDataSourceDoc);
        var effectiveTemplate = projected.EffectiveTemplate;
        var expanded = GetOrExpandCurrentPreviewData(effectiveTemplate, projected.EffectiveRuntimeState);
        if (expanded == null)
        {
            return;
        }

        foreach (var el in effectiveTemplate.Elements)
        {
            if (el is not TextElement && el is not BarcodeElement) continue;
            var m = CanvasMeasurementRulerService.MeasureElementMargins(
                el,
                effectiveTemplate,
                expanded,
                _currentLoaded.Assets,
                _renderer);
            if (m.HasDistinctInkBounds)
            {
                _measureSnapInkCache.Add(m);
            }
        }
    }

    private ExpandedLabelData? GetOrExpandCurrentPreviewData(LabelTemplate effectiveTemplate, TemplateRuntimeState effectiveRuntimeState)
    {
        if (LastPreviewLabelDataForTest != null)
        {
            return LastPreviewLabelDataForTest;
        }

        try
        {
            var plan = BuildCurrentPlan();
            plan.FixedQuantity = Math.Max(1, plan.FixedQuantity);
            plan.SerialCount = Math.Max(1, plan.SerialCount);
            plan.CopiesPerSerial = Math.Max(1, plan.CopiesPerSerial);
            plan.LenientElementResolution = true;
            return _expander.Expand(effectiveTemplate, effectiveRuntimeState, plan, _clock).FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private void RefreshMeasurementOverlays()
    {
        RefreshMarginRulerOverlay();
        RefreshManualRulerOverlay();
    }

    private bool RemoveTemporaryRuler(Guid rulerId)
    {
        var tab = GetActiveTab();
        if (tab == null) return false;
        var idx = tab.TemporaryRulers.FindIndex(r => r.Id == rulerId);
        if (idx < 0) return false;
        tab.TemporaryRulers.RemoveAt(idx);
        SyncMeasurementToolbarChecks();
        RefreshManualRulerOverlay();
        return true;
    }

    private void ClearAllTemporaryRulers()
    {
        var tab = GetActiveTab();
        if (tab == null) return;
        tab.TemporaryRulers.Clear();
        _draftMeasureRuler = null;
        _isDraggingMeasureRuler = false;
        SyncMeasurementToolbarChecks();
        RefreshManualRulerOverlay();
    }

    private (double SurfaceW, double SurfaceH) GetCurrentCanvasSurfaceMetrics()
    {
        if (DesignerCanvasImage == null) return (0, 0);
        var w = (!double.IsNaN(DesignerCanvasImage.Width) && DesignerCanvasImage.Width > 0)
            ? DesignerCanvasImage.Width
            : DesignerCanvasImage.ActualWidth;
        var h = (!double.IsNaN(DesignerCanvasImage.Height) && DesignerCanvasImage.Height > 0)
            ? DesignerCanvasImage.Height
            : DesignerCanvasImage.ActualHeight;
        return (w, h);
    }

    private void RefreshMarginRulerOverlay()
    {
        if (DesignerMarginRulerOverlay == null) return;
        DesignerMarginRulerOverlay.Children.Clear();
        _lastMarginMeasurements = new List<ElementMarginMeasurement>();

        var tab = GetActiveTab();
        if (!_isDesignMode || _currentLoaded?.Template?.Page == null || tab == null || !tab.ShowMarginRuler)
        {
            DesignerMarginRulerOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var selectedIndices = GetSelectedElementIndices();
        var (surfaceW, surfaceH) = GetCurrentCanvasSurfaceMetrics();
        var page = _currentLoaded.Template.Page;
        if (selectedIndices.Count == 0 || surfaceW <= 0 || surfaceH <= 0 || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0)
        {
            DesignerMarginRulerOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        DesignerMarginRulerOverlay.Visibility = Visibility.Visible;

        var projected = GlobalDataSourceResolver.Project(_currentLoaded.Template, _currentLoaded.RuntimeState, _globalDataSourceDoc);
        var effectiveTemplate = projected.EffectiveTemplate;
        var expanded = GetOrExpandCurrentPreviewData(effectiveTemplate, projected.EffectiveRuntimeState);

        var pxPerMmX = surfaceW / page.LabelWidthMm;
        var pxPerMmY = surfaceH / page.LabelHeightMm;

        var boxBrush = new SolidColorBrush(Color.FromRgb(0, 102, 204));
        var inkBrush = new SolidColorBrush(Color.FromRgb(220, 38, 38));

        foreach (var idx in selectedIndices)
        {
            if (idx < 0 || idx >= effectiveTemplate.Elements.Count) continue;
            var el = effectiveTemplate.Elements[idx];
            var measurement = CanvasMeasurementRulerService.MeasureElementMargins(
                el,
                effectiveTemplate,
                expanded,
                _currentLoaded.Assets,
                _renderer);
            _lastMarginMeasurements.Add(measurement);

            var boxLeftPx = measurement.BoxLeftMm * pxPerMmX;
            var boxTopPx = measurement.BoxTopMm * pxPerMmY;
            var boxRightPx = measurement.BoxRightMm * pxPerMmX;
            var boxBottomPx = measurement.BoxBottomMm * pxPerMmY;
            var boxMidX = (boxLeftPx + boxRightPx) * 0.5;
            var boxMidY = (boxTopPx + boxBottomPx) * 0.5;

            if (measurement.HasDistinctInkBounds)
            {
                // 区分显示：外框参考边距（蓝色虚线）+ 实际墨迹净边距（红色实线）
                var inkLeftPx = measurement.InkLeftMm * pxPerMmX;
                var inkTopPx = measurement.InkTopMm * pxPerMmY;
                var inkRightPx = measurement.InkRightMm * pxPerMmX;
                var inkBottomPx = measurement.InkBottomMm * pxPerMmY;
                var inkMidX = (inkLeftPx + inkRightPx) * 0.5;
                var inkMidY = (inkTopPx + inkBottomPx) * 0.5;

                // 实际墨迹包围盒虚框
                var inkBox = new Rectangle
                {
                    Width = Math.Max(1, inkRightPx - inkLeftPx),
                    Height = Math.Max(1, inkBottomPx - inkTopPx),
                    Stroke = inkBrush,
                    StrokeThickness = 1,
                    StrokeDashArray = new DoubleCollection { 2, 2 },
                    IsHitTestVisible = false
                };
                Canvas.SetLeft(inkBox, inkLeftPx);
                Canvas.SetTop(inkBox, inkTopPx);
                DesignerMarginRulerOverlay.Children.Add(inkBox);

                // 外框四边距（偏置错开，避免与墨迹线重叠）
                DrawMarginGuide(DesignerMarginRulerOverlay, 0, Math.Max(6, boxMidY - 12), boxLeftPx, Math.Max(6, boxMidY - 12),
                    $"框左 {CanvasMeasurementRulerService.FormatMm(measurement.BoxMargins.LeftMm)}", boxBrush, dashed: true);
                DrawMarginGuide(DesignerMarginRulerOverlay, boxRightPx, Math.Max(6, boxMidY - 12), surfaceW, Math.Max(6, boxMidY - 12),
                    $"框右 {CanvasMeasurementRulerService.FormatMm(measurement.BoxMargins.RightMm)}", boxBrush, dashed: true);
                DrawMarginGuide(DesignerMarginRulerOverlay, Math.Max(6, boxMidX - 24), 0, Math.Max(6, boxMidX - 24), boxTopPx,
                    $"框上 {CanvasMeasurementRulerService.FormatMm(measurement.BoxMargins.TopMm)}", boxBrush, dashed: true);
                DrawMarginGuide(DesignerMarginRulerOverlay, Math.Max(6, boxMidX - 24), boxBottomPx, Math.Max(6, boxMidX - 24), surfaceH,
                    $"框下 {CanvasMeasurementRulerService.FormatMm(measurement.BoxMargins.BottomMm)}", boxBrush, dashed: true);

                // 实际墨迹四边净边距（红色主标）
                DrawMarginGuide(DesignerMarginRulerOverlay, 0, inkMidY + 8, inkLeftPx, inkMidY + 8,
                    $"墨左 {CanvasMeasurementRulerService.FormatMm(measurement.InkMargins.LeftMm)}", inkBrush, dashed: false);
                DrawMarginGuide(DesignerMarginRulerOverlay, inkRightPx, inkMidY + 8, surfaceW, inkMidY + 8,
                    $"墨右 {CanvasMeasurementRulerService.FormatMm(measurement.InkMargins.RightMm)}", inkBrush, dashed: false);
                DrawMarginGuide(DesignerMarginRulerOverlay, inkMidX + 24, 0, inkMidX + 24, inkTopPx,
                    $"墨上 {CanvasMeasurementRulerService.FormatMm(measurement.InkMargins.TopMm)}", inkBrush, dashed: false);
                DrawMarginGuide(DesignerMarginRulerOverlay, inkMidX + 24, inkBottomPx, inkMidX + 24, surfaceH,
                    $"墨下 {CanvasMeasurementRulerService.FormatMm(measurement.InkMargins.BottomMm)}", inkBrush, dashed: false);
            }
            else
            {
                DrawMarginGuide(DesignerMarginRulerOverlay, 0, boxMidY, boxLeftPx, boxMidY,
                    $"左 {CanvasMeasurementRulerService.FormatMm(measurement.BoxMargins.LeftMm)}", boxBrush, dashed: false);
                DrawMarginGuide(DesignerMarginRulerOverlay, boxRightPx, boxMidY, surfaceW, boxMidY,
                    $"右 {CanvasMeasurementRulerService.FormatMm(measurement.BoxMargins.RightMm)}", boxBrush, dashed: false);
                DrawMarginGuide(DesignerMarginRulerOverlay, boxMidX, 0, boxMidX, boxTopPx,
                    $"上 {CanvasMeasurementRulerService.FormatMm(measurement.BoxMargins.TopMm)}", boxBrush, dashed: false);
                DrawMarginGuide(DesignerMarginRulerOverlay, boxMidX, boxBottomPx, boxMidX, surfaceH,
                    $"下 {CanvasMeasurementRulerService.FormatMm(measurement.BoxMargins.BottomMm)}", boxBrush, dashed: false);
            }
        }
    }

    private static void DrawMarginGuide(
        Canvas target,
        double x1,
        double y1,
        double x2,
        double y2,
        string labelText,
        Brush strokeBrush,
        bool dashed)
    {
        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = strokeBrush,
            StrokeThickness = dashed ? 1.0 : 1.3,
            IsHitTestVisible = false
        };
        if (dashed)
        {
            line.StrokeDashArray = new DoubleCollection { 3, 2 };
        }
        target.Children.Add(line);

        // 端点短刻度
        var isHorizontal = Math.Abs(y2 - y1) <= Math.Abs(x2 - x1);
        const double cap = 3.5;
        if (isHorizontal)
        {
            target.Children.Add(new Line { X1 = x1, Y1 = y1 - cap, X2 = x1, Y2 = y1 + cap, Stroke = strokeBrush, StrokeThickness = 1.1, IsHitTestVisible = false });
            target.Children.Add(new Line { X1 = x2, Y1 = y2 - cap, X2 = x2, Y2 = y2 + cap, Stroke = strokeBrush, StrokeThickness = 1.1, IsHitTestVisible = false });
        }
        else
        {
            target.Children.Add(new Line { X1 = x1 - cap, Y1 = y1, X2 = x1 + cap, Y2 = y1, Stroke = strokeBrush, StrokeThickness = 1.1, IsHitTestVisible = false });
            target.Children.Add(new Line { X1 = x2 - cap, Y1 = y2, X2 = x2 + cap, Y2 = y2, Stroke = strokeBrush, StrokeThickness = 1.1, IsHitTestVisible = false });
        }

        var badge = new Border
        {
            Background = Brushes.White,
            BorderBrush = strokeBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(3),
            Padding = new Thickness(4, 1, 4, 1),
            IsHitTestVisible = false,
            Child = new TextBlock
            {
                Text = labelText,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = strokeBrush
            }
        };

        var midX = (x1 + x2) * 0.5;
        var midY = (y1 + y2) * 0.5;
        Canvas.SetLeft(badge, midX - 24);
        Canvas.SetTop(badge, midY - 9);
        target.Children.Add(badge);
    }

    private void RefreshManualRulerOverlay()
    {
        if (DesignerManualRulerOverlay == null) return;
        DesignerManualRulerOverlay.Children.Clear();

        var tab = GetActiveTab();
        if (!_isDesignMode || _currentLoaded?.Template?.Page == null || tab == null)
        {
            DesignerManualRulerOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var (surfaceW, surfaceH) = GetCurrentCanvasSurfaceMetrics();
        var page = _currentLoaded.Template.Page;
        if (surfaceW <= 0 || surfaceH <= 0 || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0)
        {
            DesignerManualRulerOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var hasAny = tab.TemporaryRulers.Count > 0 || _draftMeasureRuler != null;
        if (!hasAny)
        {
            DesignerManualRulerOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        DesignerManualRulerOverlay.Visibility = Visibility.Visible;
        var pxPerMmX = surfaceW / page.LabelWidthMm;
        var pxPerMmY = surfaceH / page.LabelHeightMm;

        foreach (var ruler in tab.TemporaryRulers)
        {
            DrawTemporaryRulerItem(ruler, pxPerMmX, pxPerMmY, isDraft: false);
        }

        if (_draftMeasureRuler != null)
        {
            DrawTemporaryRulerItem(_draftMeasureRuler, pxPerMmX, pxPerMmY, isDraft: true);
        }
    }

    private void DrawTemporaryRulerItem(TemporaryRulerLine ruler, double pxPerMmX, double pxPerMmY, bool isDraft)
    {
        var x1 = ruler.StartXMm * pxPerMmX;
        var y1 = ruler.StartYMm * pxPerMmY;
        var x2 = ruler.EndXMm * pxPerMmX;
        var y2 = ruler.EndYMm * pxPerMmY;

        var stroke = isDraft
            ? new SolidColorBrush(Color.FromRgb(234, 88, 12))
            : new SolidColorBrush(Color.FromRgb(124, 58, 237));

        var line = new Line
        {
            X1 = x1,
            Y1 = y1,
            X2 = x2,
            Y2 = y2,
            Stroke = stroke,
            StrokeThickness = 1.6,
            IsHitTestVisible = false
        };
        if (isDraft)
        {
            line.StrokeDashArray = new DoubleCollection { 4, 2 };
        }
        DesignerManualRulerOverlay.Children.Add(line);

        void AddEndpointDot(double px, double py)
        {
            var dot = new Ellipse
            {
                Width = 6,
                Height = 6,
                Fill = Brushes.White,
                Stroke = stroke,
                StrokeThickness = 1.6,
                IsHitTestVisible = false
            };
            Canvas.SetLeft(dot, px - 3);
            Canvas.SetTop(dot, py - 3);
            DesignerManualRulerOverlay.Children.Add(dot);
        }

        AddEndpointDot(x1, y1);
        AddEndpointDot(x2, y2);

        string text;
        if (ruler.DeltaYMm < 0.01)
        {
            text = $"↔ {CanvasMeasurementRulerService.FormatMm(ruler.DeltaXMm)}";
        }
        else if (ruler.DeltaXMm < 0.01)
        {
            text = $"↕ {CanvasMeasurementRulerService.FormatMm(ruler.DeltaYMm)}";
        }
        else
        {
            text = $"{CanvasMeasurementRulerService.FormatMm(ruler.DistanceMm)} (ΔX {ruler.DeltaXMm:0.##}, ΔY {ruler.DeltaYMm:0.##})";
        }

        var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        row.Children.Add(new TextBlock
        {
            Text = text,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Foreground = stroke,
            VerticalAlignment = VerticalAlignment.Center
        });

        if (!isDraft)
        {
            var rulerId = ruler.Id;
            var delBtn = new Button
            {
                Content = "×",
                Width = 15,
                Height = 15,
                Margin = new Thickness(4, 0, 0, 0),
                Padding = new Thickness(0),
                FontSize = 10,
                FontWeight = FontWeights.Bold,
                Foreground = stroke,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand,
                ToolTip = "删除此条测距标尺"
            };
            delBtn.Click += (_, ev) =>
            {
                ev.Handled = true;
                RemoveTemporaryRuler(rulerId);
            };
            row.Children.Add(delBtn);
        }

        var chip = new Border
        {
            Background = Brushes.White,
            BorderBrush = stroke,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(5, 1.5, 5, 1.5),
            Child = row,
            IsHitTestVisible = !isDraft
        };

        Canvas.SetLeft(chip, (x1 + x2) * 0.5 - 28);
        Canvas.SetTop(chip, (y1 + y2) * 0.5 - 12);
        DesignerManualRulerOverlay.Children.Add(chip);
    }

    private bool TryConvertCanvasPointToMm(CanvasPoint pos, CanvasSize surfaceSize, out double xMm, out double yMm, out double snapTolMm)
    {
        xMm = 0;
        yMm = 0;
        snapTolMm = 1.0;

        var page = _currentLoaded?.Template?.Page;
        if (page == null || page.LabelWidthMm <= 0 || page.LabelHeightMm <= 0 || surfaceSize.Width <= 0 || surfaceSize.Height <= 0)
        {
            return false;
        }

        xMm = (pos.X / surfaceSize.Width) * page.LabelWidthMm;
        yMm = (pos.Y / surfaceSize.Height) * page.LabelHeightMm;
        var pxPerMm = Math.Min(surfaceSize.Width / page.LabelWidthMm, surfaceSize.Height / page.LabelHeightMm);
        snapTolMm = Math.Max(0.15, 8.0 / Math.Max(0.1, pxPerMm));
        return true;
    }

    private bool TryHandleMeasureToolLeftDown(CanvasPoint pos, CanvasSize surfaceSize, bool captureMouse)
    {
        if (!_isDesignMode || !_isMeasureToolActive || _currentLoaded?.Template == null)
        {
            return false;
        }

        if (!TryConvertCanvasPointToMm(pos, surfaceSize, out var rawX, out var rawY, out var snapTolMm))
        {
            return true;
        }

        RebuildMeasureSnapInkCache();
        var snap = CanvasMeasurementRulerService.SnapMeasurePoint(
            rawX,
            rawY,
            _currentLoaded.Template,
            snapTolMm,
            _measureSnapInkCache);

        _draftMeasureRuler = new TemporaryRulerLine
        {
            StartXMm = snap.XMm,
            StartYMm = snap.YMm,
            EndXMm = snap.XMm,
            EndYMm = snap.YMm,
            StartSnapLabel = snap.SnapLabel
        };
        _isDraggingMeasureRuler = true;

        if (captureMouse)
        {
            DesignerCanvasSurface?.CaptureMouse();
        }

        RefreshManualRulerOverlay();
        return true;
    }

    private bool TryHandleMeasureToolMouseMove(CanvasPoint pos, CanvasSize surfaceSize, bool lockAxis)
    {
        if (!_isDesignMode || !_isMeasureToolActive || !_isDraggingMeasureRuler || _draftMeasureRuler == null || _currentLoaded?.Template == null)
        {
            return false;
        }

        if (!TryConvertCanvasPointToMm(pos, surfaceSize, out var rawX, out var rawY, out var snapTolMm))
        {
            return true;
        }

        var snap = CanvasMeasurementRulerService.SnapMeasurePoint(
            rawX,
            rawY,
            _currentLoaded.Template,
            snapTolMm,
            _measureSnapInkCache);

        var (endX, endY) = CanvasMeasurementRulerService.ApplyAxisLock(
            _draftMeasureRuler.StartXMm,
            _draftMeasureRuler.StartYMm,
            snap.XMm,
            snap.YMm,
            lockAxis);

        _draftMeasureRuler.EndXMm = endX;
        _draftMeasureRuler.EndYMm = endY;
        _draftMeasureRuler.EndSnapLabel = snap.SnapLabel;

        RefreshManualRulerOverlay();
        if (StatusBarText != null)
        {
            StatusBarText.Text = $"测距：距离 {CanvasMeasurementRulerService.FormatMm(_draftMeasureRuler.DistanceMm)}（ΔX {_draftMeasureRuler.DeltaXMm:0.##} mm, ΔY {_draftMeasureRuler.DeltaYMm:0.##} mm）";
        }
        return true;
    }

    private bool TryHandleMeasureToolLeftUp()
    {
        if (!_isDraggingMeasureRuler)
        {
            return false;
        }

        _isDraggingMeasureRuler = false;
        if (DesignerCanvasSurface != null && DesignerCanvasSurface.IsMouseCaptured)
        {
            DesignerCanvasSurface.ReleaseMouseCapture();
        }

        var draft = _draftMeasureRuler;
        _draftMeasureRuler = null;

        var tab = GetActiveTab();
        if (tab != null && draft != null && draft.DistanceMm >= 0.05)
        {
            tab.TemporaryRulers.Add(draft);
        }

        SyncMeasurementToolbarChecks();
        RefreshManualRulerOverlay();
        return true;
    }
}
