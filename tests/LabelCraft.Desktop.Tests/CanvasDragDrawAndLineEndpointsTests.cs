using System;
using System.IO;
using System.Threading;
using System.Windows;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering.Fonts;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class CanvasDragDrawAndLineEndpointsTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? ex = null) { }
        }

        private sealed class FakeBackend : IPrintBackend
        {
            public string BackendName => "FakeT216Backend";
            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new()
            {
                PrinterName = printerName ?? string.Empty,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };
            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new()
            {
                PrinterName = printerName ?? string.Empty,
                IsOnline = true,
                StatusText = "就绪"
            };
            public System.Threading.Tasks.Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => System.Threading.Tasks.Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
        }

        [Fact]
        public void TC_DRAW_01_DragThreshold_399PxVs400Px_AndShapeModifiers()
        {
            Assert.False(CanvasDragDrawService.IsDragBeyondThreshold(new CanvasPoint(10, 10), new CanvasPoint(13.99, 10)));
            Assert.True(CanvasDragDrawService.IsDragBeyondThreshold(new CanvasPoint(10, 10), new CanvasPoint(14.0, 10)));

            // Four-direction drag + minimum 1.0 mm floor
            var tiny = CanvasDragDrawService.ComputeShapeBoundsMm(new MmPoint(20, 20), new MmPoint(19.7, 19.8), lockSquareShift: false, centerAlt: false);
            Assert.Equal(1.0, tiny.WidthMm);
            Assert.Equal(1.0, tiny.HeightMm);
            Assert.Equal(19.0, tiny.XMm);
            Assert.Equal(19.0, tiny.YMm);

            // Shift locks 1:1
            var sq = CanvasDragDrawService.ComputeShapeBoundsMm(new MmPoint(10, 10), new MmPoint(30, 18), lockSquareShift: true, centerAlt: false);
            Assert.Equal(20.0, sq.WidthMm);
            Assert.Equal(20.0, sq.HeightMm);

            // Alt expands symmetrically from anchor
            var centered = CanvasDragDrawService.ComputeShapeBoundsMm(new MmPoint(25, 25), new MmPoint(35, 30), lockSquareShift: false, centerAlt: true);
            Assert.Equal(15.0, centered.XMm);
            Assert.Equal(20.0, centered.YMm);
            Assert.Equal(20.0, centered.WidthMm);
            Assert.Equal(10.0, centered.HeightMm);

            // Shift + Alt combined
            var centeredSq = CanvasDragDrawService.ComputeShapeBoundsMm(new MmPoint(25, 25), new MmPoint(35, 30), lockSquareShift: true, centerAlt: true);
            Assert.Equal(15.0, centeredSq.XMm);
            Assert.Equal(15.0, centeredSq.YMm);
            Assert.Equal(20.0, centeredSq.WidthMm);
            Assert.Equal(20.0, centeredSq.HeightMm);
        }

        [Fact]
        public void TC_DRAW_03_LineAutoOrthogonalSnap3Deg_AndShiftAngleLock()
        {
            // Exactly 3.0° from horizontal -> auto snaps to Horizontal
            var dx = 20.0;
            var dyAt3Deg = dx * Math.Tan(3.0 * Math.PI / 180.0);
            var snap3 = CanvasDragDrawService.ComputeLineGeometryMm(new MmPoint(10, 10), new MmPoint(10 + dx, 10 + dyAt3Deg), lockAngleShift: false);
            Assert.Equal(LineOrientation.Horizontal, snap3.Orientation);
            Assert.True(snap3.WasOrthogonalAutoSnapped);

            // 3.5° from horizontal -> stays diagonal (no auto-snap)
            var dyAt35Deg = dx * Math.Tan(3.5 * Math.PI / 180.0);
            var free35 = CanvasDragDrawService.ComputeLineGeometryMm(new MmPoint(10, 10), new MmPoint(10 + dx, 10 + dyAt35Deg), lockAngleShift: false);
            Assert.Equal(LineOrientation.DiagonalTopLeftToBottomRight, free35.Orientation);
            Assert.False(free35.WasOrthogonalAutoSnapped);

            // Reverse-upward diagonal -> DiagonalBottomLeftToTopRight (↗)
            var diagNe = CanvasDragDrawService.ComputeLineGeometryMm(new MmPoint(10, 30), new MmPoint(30, 10), lockAngleShift: false);
            Assert.Equal(LineOrientation.DiagonalBottomLeftToTopRight, diagNe.Orientation);

            // Shift lock near 45° -> exact 45° diagonal
            var shift45 = CanvasDragDrawService.ComputeLineGeometryMm(new MmPoint(10, 10), new MmPoint(30, 26), lockAngleShift: true);
            Assert.Equal(LineOrientation.DiagonalTopLeftToBottomRight, shift45.Orientation);
            Assert.True(shift45.WasShiftAngleLocked);
            Assert.Equal(45.0, shift45.AngleDeg, 1);
        }

        [Fact]
        public void TC_DRAW_03_LineElement_ExposesOnlyTwoEndpointHandles_AndDragsFreely()
        {
            var tpl = new LabelTemplate
            {
                Name = "LineHandles",
                Page = new PageSetup { LabelWidthMm = 100, LabelHeightMm = 50 }
            };
            var line = new LineElement { Id = "ln1", XMm = 10, YMm = 20, WidthMm = 40, HeightMm = 1, IsHorizontal = true };
            tpl.Elements.Add(line);

            var ctrl = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(500, 250); // 5 px per mm
            var handles = ctrl.GetResizeHandleCenters(line, tpl, surface);

            Assert.Equal(2, handles.Count);
            Assert.True(handles.ContainsKey(ResizeHandle.LineStart));
            Assert.True(handles.ContainsKey(ResizeHandle.LineEnd));
            Assert.False(handles.ContainsKey(ResizeHandle.TopLeft));

            // Drag LineEnd downward-right to convert horizontal line into a diagonal line
            var endPt = handles[ResizeHandle.LineEnd];
            var undo = new UndoRedoManager();
            var down = ctrl.PointerDown(tpl, isDesignMode: true, endPt, surface, undo, selectedElementIndex: 0);
            Assert.True(down.DragStarted);
            Assert.Equal(ResizeHandle.LineEnd, down.ActiveHandle);

            // Move end point to (60mm, 40mm) -> (300px, 200px)
            var move = ctrl.PointerMove(tpl, isDesignMode: true, new CanvasPoint(300, 200), surface, isShiftPressed: false);
            Assert.True(move.Moved);
            Assert.Equal(LineOrientation.DiagonalTopLeftToBottomRight, line.EffectiveOrientation);

            var up = ctrl.PointerUp(tpl, undo);
            Assert.True(up.Committed);
            Assert.True(undo.CanUndo);
        }

        [Fact]
        public void TC_DRAW_03_LineEndpointDrag_WithGridSnap_DoesNotMoveOffGridFixedEndpoint()
        {
            var tpl = new LabelTemplate
            {
                Name = "OffGridAnchor",
                Page = new PageSetup { LabelWidthMm = 100, LabelHeightMm = 50 }
            };
            // Start endpoint is intentionally off a 5 mm grid: (7.3, 12.6) -> (30.0, 25.0)
            var line = new LineElement { Id = "ln_off", XMm = 7.3, YMm = 12.6, WidthMm = 22.7, HeightMm = 12.4 };
            line.SetOrientation(LineOrientation.DiagonalTopLeftToBottomRight);
            tpl.Elements.Add(line);

            var ctrl = new DesignerCanvasInteractionController
            {
                SnapOptions = new CanvasSnapOptions { SnapToGrid = true, GridStepMm = 5.0, SnapToElements = false }
            };
            var surface = new CanvasSize(500, 250); // 5 px per mm
            var handles = ctrl.GetResizeHandleCenters(line, tpl, surface);
            var endPt = handles[ResizeHandle.LineEnd];

            var undo = new UndoRedoManager();
            var down = ctrl.PointerDown(tpl, isDesignMode: true, endPt, surface, undo, selectedElementIndex: 0);
            Assert.True(down.DragStarted);
            Assert.Equal(ResizeHandle.LineEnd, down.ActiveHandle);

            // Drag end point near (41.2 mm, 34.4 mm) -> snapped to (40 mm, 35 mm); start must stay at (7.3, 12.6)
            var move = ctrl.PointerMove(tpl, isDesignMode: true, new CanvasPoint(41.2 * 5, 34.4 * 5), surface, isShiftPressed: false);
            Assert.True(move.Moved);

            var (sx, sy, ex, ey) = line.GetVisualEndpointsMm();
            Assert.Equal(7.3, sx, 2);
            Assert.Equal(12.6, sy, 2);
            Assert.Equal(40.0, ex, 2);
            Assert.Equal(35.0, ey, 2);
        }

        [Fact]
        public void TC_DRAW_01_02_03_WpfMainWindow_ShapeContourDragDraw_ClickFallback_AndCancel()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_T216_UI_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnStaThread(() =>
                {
                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(Path.Combine(tempDir, "config.json")),
                        backend: new FakeBackend(),
                        installedPrintersProvider: () => new[] { "FakePrinter-203" },
                        lockProvider: new CrossProcessTemplateLockProvider(),
                        clock: new FixedClock(new DateTime(2026, 12, 17, 10, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true,
                        fontChecker: new SkiaFontChecker());
                    try
                    {
                        win.SetDesignMode(true);
                        var tpl = win.CurrentLoaded!.Template;
                        var initialCount = tpl.Elements.Count;
                        var surface = new CanvasSize(400, 250);

                        // 1) Arm Shape tool and drag-draw across canvas -> live concrete contour SVG + single Undo
                        win.SelectShapePresetForTest(ShapeLibraryCatalog.Presets[4].Id);
                        Assert.True(win.HandleDragDrawMouseDownForTest(new CanvasPoint(40, 40), surface));
                        Assert.True(win.HandleDragDrawMouseMoveForTest(new CanvasPoint(160, 120), surface, isShiftPressed: false, isAltPressed: false));
                        Assert.True(win.DragDrawExceededThresholdForTest);
                        Assert.False(string.IsNullOrWhiteSpace(win.LastShapePreviewSvgDataForTest));
                        Assert.Contains("×", win.LastDragDrawBadgeTextForTest);

                        Assert.True(win.HandleDragDrawMouseUpForTest(new CanvasPoint(160, 120), surface, isShiftPressed: false, isAltPressed: false));
                        Assert.Equal(initialCount + 1, tpl.Elements.Count);
                        Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);

                        // 2) Short click (< 4px) falls back to default size placement
                        win.SelectShapePresetForTest(ShapeLibraryCatalog.Presets[0].Id);
                        Assert.True(win.HandleDragDrawMouseDownForTest(new CanvasPoint(80, 80), surface));
                        Assert.True(win.HandleDragDrawMouseMoveForTest(new CanvasPoint(82, 81), surface));
                        Assert.False(win.DragDrawExceededThresholdForTest);
                        Assert.True(win.HandleDragDrawMouseUpForTest(new CanvasPoint(82, 81), surface));
                        Assert.Equal(initialCount + 2, tpl.Elements.Count);

                        // 2b) Drag out beyond 4px then drag back within < 4px before release -> falls back to default size placement
                        win.SelectShapePresetForTest(ShapeLibraryCatalog.Presets[0].Id);
                        Assert.True(win.HandleDragDrawMouseDownForTest(new CanvasPoint(80, 80), surface));
                        Assert.True(win.HandleDragDrawMouseMoveForTest(new CanvasPoint(180, 160), surface));
                        Assert.True(win.DragDrawExceededThresholdForTest);
                        Assert.True(win.HandleDragDrawMouseMoveForTest(new CanvasPoint(81, 81), surface));
                        Assert.False(win.DragDrawExceededThresholdForTest);
                        Assert.True(win.HandleDragDrawMouseUpForTest(new CanvasPoint(81, 81), surface));
                        Assert.Equal(initialCount + 3, tpl.Elements.Count);
                        var returnedRect = Assert.IsType<RectElement>(tpl.Elements[^1]);
                        Assert.Equal(ShapeLibraryCatalog.Presets[0].DefaultWidthMm, returnedRect.WidthMm, 2);
                        Assert.Equal(ShapeLibraryCatalog.Presets[0].DefaultHeightMm, returnedRect.HeightMm, 2);

                        // 3) Cancel mid-drag leaves element count untouched
                        win.SelectShapePresetForTest(ShapeLibraryCatalog.Presets[2].Id);
                        Assert.True(win.HandleDragDrawMouseDownForTest(new CanvasPoint(50, 50), surface));
                        Assert.True(win.HandleDragDrawMouseMoveForTest(new CanvasPoint(150, 150), surface));
                        win.CancelDragDrawForTest(updateStatus: true);
                        Assert.False(win.IsDragDrawingForTest);
                        Assert.Equal(initialCount + 3, tpl.Elements.Count);

                        // 4) Real mouse-capture order guard: completing click-fallback while releasing capture must NOT clear pending tool before PlacePendingElementAtCanvasPoint
                        win.SelectShapePresetForTest(ShapeLibraryCatalog.Presets[1].Id);
                        var countBeforeCaptureClick = tpl.Elements.Count;
                        Assert.True(win.HandleDragDrawMouseDownForTest(new CanvasPoint(100, 100), surface));
                        // Simulate LostMouseCapture firing only AFTER ResetDragDrawState inside TryCompleteDragDraw
                        Assert.True(win.HandleDragDrawMouseUpForTest(new CanvasPoint(101, 101), surface));
                        Assert.Equal(countBeforeCaptureClick + 1, tpl.Elements.Count);
                        Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void RunOnStaThread(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    if (Application.Current == null)
                    {
                        _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    }
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (captured != null)
            {
                throw new Exception("STA test failed.", captured);
            }
        }
    }
}
