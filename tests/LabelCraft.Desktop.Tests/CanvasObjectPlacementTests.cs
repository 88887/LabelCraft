using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    /// <summary>
    /// T2.4-RC8: BarTender-style click-to-place object creation & custom placement cursors (TC-UI-16e ~ TC-UI-16h).
    /// </summary>
    public sealed class CanvasObjectPlacementTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeDiagnosticLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? ex = null) { }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeT24Rc8Backend";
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

        private static string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_CanvasPlacement_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string CreateValidPngFile(string dir, string fileName = "sample.png", int width = 64, int height = 32)
        {
            var path = Path.Combine(dir, fileName);
            using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.White);
                using var paint = new SKPaint { Color = SKColors.Black, Style = SKPaintStyle.Fill };
                canvas.DrawRect(4, 4, width - 8, height - 8, paint);
            }
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
            return path;
        }

        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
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
                throw new Exception("STA UI test failed: " + captured.Message, captured);
            }
        }

        private static T RequireControl<T>(MainWindow window, string name) where T : class
        {
            var ctrl = window.FindName(name) as T;
            Assert.NotNull(ctrl);
            return ctrl!;
        }

        private static MainWindow CreateWindow(string tempDir)
        {
            var repo = new AlblTemplateRepository();
            var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
            var win = new MainWindow(
                repository: repo,
                configService: cfg,
                backend: new FakePrintBackend(),
                installedPrintersProvider: () => new[] { "Zebra" },
                clock: new FixedClock(new DateTime(2026, 12, 15, 10, 0, 0)),
                logger: new FakeDiagnosticLogger(),
                suppressModalDialogs: true);
            win.SetDesignMode(true);
            return win;
        }

        private static void ClickButton(Button btn)
            => btn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        [Fact]
        public void TC_UI_16e_SixCreationTools_Highlight_CustomCursor_And_ClickToPlace()
        {
            var tempDir = CreateTempDir();
            try
            {
                var pngPath = CreateValidPngFile(tempDir);
                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    var surface = new CanvasSize(400, 250); // 80x50 mm => 5 DIP/mm

                    var textBtn = RequireControl<Button>(win, "AddTextElementBtn");
                    var bc1DBtn = RequireControl<Button>(win, "AddBarcode1DElementBtn");
                    var bc2DBtn = RequireControl<Button>(win, "AddBarcode2DElementBtn");
                    var imgBtn = RequireControl<Button>(win, "AddImageElementBtn");
                    var lineBtn = RequireControl<Button>(win, "AddLineElementBtn");
                    var rectBtn = RequireControl<Button>(win, "AddRectElementBtn");
                    var tree = RequireControl<ListBox>(win, "ElementsTreeList");

                    // Switching directly between tools updates active highlight and pending tool
                    ClickButton(textBtn);
                    Assert.Equal(CanvasPlacementTool.Text, win.PendingPlacementToolForTest);
                    Assert.Equal("Active", textBtn.Tag);
                    Assert.Null(bc1DBtn.Tag);

                    ClickButton(bc1DBtn);
                    Assert.Equal(CanvasPlacementTool.Barcode1D, win.PendingPlacementToolForTest);
                    Assert.Null(textBtn.Tag);
                    Assert.Equal("Active", bc1DBtn.Tag);

                    // Hover inside vs outside canvas updates cursor
                    win.UpdateCanvasHoverCursorForTest(new CanvasPoint(100, 75), surface);
                    var bc1DCursor = win.DesignerCanvasCursorForTest;
                    Assert.NotNull(bc1DCursor);
                    Assert.NotEqual(Cursors.Arrow, bc1DCursor);
                    Assert.Same(CanvasPlacementCursorFactory.GetCursor(CanvasPlacementTool.Barcode1D), bc1DCursor);

                    win.UpdateCanvasHoverCursorForTest(new CanvasPoint(-5, 75), surface);
                    Assert.Equal(Cursors.Arrow, win.DesignerCanvasCursorForTest);

                    // Place all 6 object types at distinct coordinates and verify cursor, highlight, creation, selection
                    var placements = new (CanvasPlacementTool Tool, Action Arm, Button Btn, CanvasPoint Click, double ExpX, double ExpY, Type ExpectedType)[]
                    {
                        (CanvasPlacementTool.Text, () => ClickButton(textBtn), textBtn, new CanvasPoint(50, 40), 10.0, 8.0, typeof(TextElement)),
                        (CanvasPlacementTool.Barcode1D, () => ClickButton(bc1DBtn), bc1DBtn, new CanvasPoint(75, 60), 15.0, 12.0, typeof(BarcodeElement)),
                        (CanvasPlacementTool.Barcode2D, () => ClickButton(bc2DBtn), bc2DBtn, new CanvasPoint(200, 100), 40.0, 20.0, typeof(BarcodeElement)),
                        (CanvasPlacementTool.Image, () => Assert.True(win.ArmImagePlacementFromFileForTest(pngPath)), imgBtn, new CanvasPoint(125, 125), 25.0, 25.0, typeof(ImageElement)),
                        (CanvasPlacementTool.Line, () => ClickButton(lineBtn), lineBtn, new CanvasPoint(30, 150), 6.0, 30.0, typeof(LineElement)),
                        (CanvasPlacementTool.Rect, () => ClickButton(rectBtn), rectBtn, new CanvasPoint(10, 15), 2.0, 3.0, typeof(RectElement))
                    };

                    var cursorsSeen = new HashSet<Cursor>();
                    win.CancelPendingPlacementForTest();

                    foreach (var p in placements)
                    {
                        var beforeCount = win.CurrentLoaded!.Template.Elements.Count;
                        p.Arm();
                        Assert.Equal(p.Tool, win.PendingPlacementToolForTest);
                        Assert.Equal("Active", p.Btn.Tag);

                        win.UpdateCanvasHoverCursorForTest(p.Click, surface);
                        Assert.NotNull(win.DesignerCanvasCursorForTest);
                        Assert.NotEqual(Cursors.Arrow, win.DesignerCanvasCursorForTest);
                        Assert.Same(CanvasPlacementCursorFactory.GetCursor(p.Tool), win.DesignerCanvasCursorForTest);
                        cursorsSeen.Add(win.DesignerCanvasCursorForTest!);

                        Assert.True(win.HandleCanvasMouseDownForTest(p.Click, surface, isCtrlPressed: false));

                        // Auto-exits placement, clears highlight, restores Arrow cursor
                        Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                        Assert.Null(p.Btn.Tag);
                        Assert.Equal(Cursors.Arrow, win.DesignerCanvasCursorForTest);

                        // Exactly 1 element added at exact mm position and selected in tree
                        var elements = win.CurrentLoaded.Template.Elements;
                        Assert.Equal(beforeCount + 1, elements.Count);
                        var added = elements[^1];
                        Assert.IsType(p.ExpectedType, added);
                        Assert.Equal(p.ExpX, added.XMm, 2);
                        Assert.Equal(p.ExpY, added.YMm, 2);
                        Assert.Equal(elements.Count - 1, tree.SelectedIndex);
                    }

                    // All 6 tools produce distinct custom cursor instances
                    Assert.Equal(6, cursorsSeen.Count);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_UI_16f_ZoomScroll_CalibrationOffset_Snap_And_EdgeOversizePlacement()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    var tpl = win.CurrentLoaded!.Template;
                    tpl.Elements.Clear();
                    tpl.Elements.Add(new TextElement
                    {
                        XMm = 20.0,
                        YMm = 15.0,
                        WidthMm = 18.0,
                        HeightMm = 6.0,
                        Segments = new List<DataSegment> { DataSegment.Fixed("Anchor") }
                    });

                    // 1. Positive calibration offset + non-100% scaled surface (e.g. 640x400 for 80x50 mm => 8 DIP/mm), snap OFF
                    tpl.CalibrationOffset = new PrintOffset { OffsetXMm = 2.5, OffsetYMm = -1.5 };
                    var scaledSurface = new CanvasSize(640, 400);

                    var textBtn = RequireControl<Button>(win, "AddTextElementBtn");
                    ClickButton(textBtn);
                    // Visual click at (160, 80) DIP => (20.0, 10.0) mm visual => minus (+2.5, -1.5) => (17.5, 11.5) mm model
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(160, 80), scaledSurface, isCtrlPressed: false));
                    var placed1 = tpl.Elements[^1];
                    Assert.Equal(17.5, placed1.XMm, 2);
                    Assert.Equal(11.5, placed1.YMm, 2);
                    // Calibration offset must not be mutated
                    Assert.Equal(2.5, tpl.CalibrationOffset.OffsetXMm, 2);
                    Assert.Equal(-1.5, tpl.CalibrationOffset.OffsetYMm, 2);

                    // 2. Click outside canvas bounds does NOT create element
                    ClickButton(textBtn);
                    var countBeforeOutside = tpl.Elements.Count;
                    Assert.False(win.HandleCanvasMouseDownForTest(new CanvasPoint(650, 80), scaledSurface, isCtrlPressed: false));
                    Assert.False(win.HandleCanvasMouseDownForTest(new CanvasPoint(-1, 80), scaledSurface, isCtrlPressed: false));
                    Assert.Equal(countBeforeOutside, tpl.Elements.Count);
                    win.CancelPendingPlacementForTest();

                    // 3. Snap enabled: element snap takes priority over grid snap (reusing CanvasSnapAndEditService)
                    tpl.CalibrationOffset = new PrintOffset { OffsetXMm = 0, OffsetYMm = 0 };
                    var snapGridCheck = RequireControl<CheckBox>(win, "SnapGridCheck");
                    var snapElementsCheck = RequireControl<CheckBox>(win, "SnapElementsCheck");
                    snapGridCheck.IsChecked = true;
                    snapElementsCheck.IsChecked = true;

                    // Add an element at X=20.3 (not on 1mm grid) so element snap beats grid snap
                    tpl.Elements[0].XMm = 20.3;
                    tpl.Elements[0].YMm = 15.3;

                    ClickButton(textBtn);
                    // Click at (20.4, 15.4) mm => within 0.5mm of both element (20.3, 15.3) and grid (20.0, 15.0); element snap must win!
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(20.4 * 8.0, 15.4 * 8.0), scaledSurface, isCtrlPressed: false));
                    var snappedEl = tpl.Elements[^1];
                    Assert.Equal(20.3, snappedEl.XMm, 2);
                    Assert.Equal(15.3, snappedEl.YMm, 2);

                    // Turn off element snap, keep grid snap => snaps to 1mm grid
                    snapElementsCheck.IsChecked = false;
                    ClickButton(textBtn);
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(30.2 * 8.0, 25.3 * 8.0), scaledSurface, isCtrlPressed: false));
                    var gridSnappedEl = tpl.Elements[^1];
                    Assert.Equal(30.0, gridSnappedEl.XMm, 2);
                    Assert.Equal(25.0, gridSnappedEl.YMm, 2);

                    // 4. Near right/bottom edge with oversize default Rect (24x14) & Line (76x0.5): NO silent clamping or size mutation
                    snapGridCheck.IsChecked = false;
                    var rectBtn = RequireControl<Button>(win, "AddRectElementBtn");
                    ClickButton(rectBtn);
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(65.0 * 8.0, 42.0 * 8.0), scaledSurface, isCtrlPressed: false));
                    var edgeRect = Assert.IsType<RectElement>(tpl.Elements[^1]);
                    Assert.Equal(65.0, edgeRect.XMm, 2);
                    Assert.Equal(42.0, edgeRect.YMm, 2);
                    Assert.Equal(24.0, edgeRect.WidthMm, 2);
                    Assert.Equal(14.0, edgeRect.HeightMm, 2);

                    var lineBtn = RequireControl<Button>(win, "AddLineElementBtn");
                    ClickButton(lineBtn);
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(70.0 * 8.0, 48.0 * 8.0), scaledSurface, isCtrlPressed: false));
                    var edgeLine = Assert.IsType<LineElement>(tpl.Elements[^1]);
                    Assert.Equal(70.0, edgeLine.XMm, 2);
                    Assert.Equal(48.0, edgeLine.YMm, 2);
                    Assert.Equal(76.0, edgeLine.WidthMm, 2);
                    Assert.Equal(0.5, edgeLine.HeightMm, 2);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_UI_16g_AllCancelTriggers_And_ImageSelectionFlow()
        {
            var tempDir = CreateTempDir();
            try
            {
                var validPng = CreateValidPngFile(tempDir, "valid.png");
                var corruptPng = Path.Combine(tempDir, "corrupt.png");
                File.WriteAllBytes(corruptPng, new byte[] { 1, 2, 3, 4 });

                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    var surface = new CanvasSize(400, 250);
                    var textBtn = RequireControl<Button>(win, "AddTextElementBtn");
                    var undoBtn = RequireControl<Button>(win, "UndoBtn");
                    var redoBtn = RequireControl<Button>(win, "RedoBtn");
                    var newTemplateBtn = RequireControl<Button>(win, "NewTemplateBtn");

                    var initialCount = win.CurrentLoaded!.Template.Elements.Count;

                    // 1. Esc cancels placement
                    ClickButton(textBtn);
                    Assert.Equal(CanvasPlacementTool.Text, win.PendingPlacementToolForTest);
                    Assert.True(win.HandleWindowEscapeKeyForTest());
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    Assert.Null(textBtn.Tag);
                    Assert.Equal(Cursors.Arrow, win.DesignerCanvasCursorForTest);
                    Assert.Equal(initialCount, win.CurrentLoaded.Template.Elements.Count);

                    // 2a. Canvas right-click cancels placement and suppresses that context menu; next normal right-click allows context menu
                    ClickButton(textBtn);
                    win.HandleCanvasRightClickForTest(new CanvasPoint(100, 100), surface);
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    Assert.False(win.HandleCanvasContextMenuOpeningForTest()); // suppressed once
                    win.HandleCanvasRightClickForTest(new CanvasPoint(100, 100), surface);
                    Assert.True(win.HandleCanvasContextMenuOpeningForTest());  // normal context menu works again

                    // 2b. Even if WPF never raises ContextMenuOpening for the cancel right-click, the NEXT normal right-click must NOT be blocked
                    ClickButton(textBtn);
                    win.HandleCanvasRightClickForTest(new CanvasPoint(100, 100), surface);
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    // Simulate next normal right-click without an intervening ContextMenuOpening
                    win.HandleCanvasRightClickForTest(new CanvasPoint(100, 100), surface);
                    Assert.True(win.HandleCanvasContextMenuOpeningForTest());

                    // 3. Clicking same active tool button again cancels placement
                    ClickButton(textBtn);
                    Assert.Equal(CanvasPlacementTool.Text, win.PendingPlacementToolForTest);
                    ClickButton(textBtn);
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);

                    // 4. Switching to Daily Print mode cancels placement
                    ClickButton(textBtn);
                    win.SetDesignMode(false);
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    win.SetDesignMode(true);

                    // 5. Window Deactivated cancels placement
                    ClickButton(textBtn);
                    win.SimulateWindowDeactivatedForTest();
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);

                    // 6. Undo / Redo cancels placement
                    ClickButton(textBtn);
                    ClickButton(undoBtn);
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    ClickButton(textBtn);
                    ClickButton(redoBtn);
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);

                    // 7. New template / Switch tab / Close tab cancels placement
                    ClickButton(textBtn);
                    ClickButton(newTemplateBtn);
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);

                    ClickButton(textBtn);
                    Assert.True(win.SwitchToTabForTest(0));
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);

                    ClickButton(textBtn);
                    Assert.True(win.CloseTabForTest(1));
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);

                    // 8. Image selection: corrupt or missing file does NOT arm placement or add element
                    var countBeforeImg = win.CurrentLoaded.Template.Elements.Count;
                    Assert.False(win.ArmImagePlacementFromFileForTest(corruptPng));
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    Assert.False(win.ArmImagePlacementFromFileForTest(Path.Combine(tempDir, "missing.png")));
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    Assert.Equal(countBeforeImg, win.CurrentLoaded.Template.Elements.Count);

                    // 9. Valid image arms placement and places on canvas click
                    Assert.True(win.ArmImagePlacementFromFileForTest(validPng));
                    Assert.Equal(CanvasPlacementTool.Image, win.PendingPlacementToolForTest);
                    Assert.True(win.HandleCanvasMouseDownForTest(new CanvasPoint(150, 100), surface, isCtrlPressed: false));
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    Assert.Equal(countBeforeImg + 1, win.CurrentLoaded.Template.Elements.Count);
                    var placedImg = Assert.IsType<ImageElement>(win.CurrentLoaded.Template.Elements[^1]);
                    Assert.Equal(30.0, placedImg.XMm, 2);
                    Assert.Equal(20.0, placedImg.YMm, 2);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_UI_16h_SingleStepUndoRedo_SaveReopen_ExistingElementHitPriority_And_ReadOnlyCompat()
        {
            var tempDir = CreateTempDir();
            try
            {
                var pngPath = CreateValidPngFile(tempDir, "paste.png");
                var savePath = Path.Combine(tempDir, "placed_roundtrip.albl");

                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    var surface = new CanvasSize(400, 250); // 80x50 mm => 5 DIP/mm
                    var tpl = win.CurrentLoaded!.Template;
                    tpl.Elements.Clear();
                    var existing = new TextElement
                    {
                        XMm = 10.0,
                        YMm = 10.0,
                        WidthMm = 30.0,
                        HeightMm = 10.0,
                        Segments = new List<DataSegment> { DataSegment.Fixed("Existing") }
                    };
                    tpl.Elements.Add(existing);

                    // 1. Placement priority when clicking directly on top of an existing element, plus double-click suppression
                    var bc1DBtn = RequireControl<Button>(win, "AddBarcode1DElementBtn");
                    ClickButton(bc1DBtn);
                    // Click #1 inside existing element bounds (20 mm, 14 mm) => (100, 70) DIP
                    Assert.True(win.HandleCanvasLeftClickForTest(new CanvasPoint(100, 70), surface, clickCount: 1));
                    Assert.Equal(2, tpl.Elements.Count);
                    Assert.True(win.IsPlacementDoubleClickSuppressedForTest);
                    // Immediate Click #2 (rapid double-click during placement) must be suppressed without opening properties or adding a second element
                    Assert.True(win.HandleCanvasLeftClickForTest(new CanvasPoint(100, 70), surface, clickCount: 2));
                    Assert.False(win.IsPlacementDoubleClickSuppressedForTest);
                    Assert.Equal(2, tpl.Elements.Count);
                    // Existing element untouched
                    Assert.Equal(10.0, tpl.Elements[0].XMm, 2);
                    Assert.Equal(10.0, tpl.Elements[0].YMm, 2);
                    Assert.False(win.HasPendingInlineEditCandidateForTest);
                    // New barcode placed at clicked point
                    var placedBc = Assert.IsType<BarcodeElement>(tpl.Elements[1]);
                    Assert.Equal(20.0, placedBc.XMm, 2);
                    Assert.Equal(14.0, placedBc.YMm, 2);

                    // 2. Single-step Undo & Redo
                    var undoBtn = RequireControl<Button>(win, "UndoBtn");
                    var redoBtn = RequireControl<Button>(win, "RedoBtn");
                    ClickButton(undoBtn);
                    Assert.Single(win.CurrentLoaded.Template.Elements);
                    ClickButton(redoBtn);
                    Assert.Equal(2, win.CurrentLoaded.Template.Elements.Count);
                    var redoneBc = Assert.IsType<BarcodeElement>(win.CurrentLoaded.Template.Elements[1]);
                    Assert.Equal(20.0, redoneBc.XMm, 2);
                    Assert.Equal(14.0, redoneBc.YMm, 2);

                    // 3. Save & Reopen roundtrip preserves placed element & coordinates
                    var repo = new AlblTemplateRepository();
                    repo.SaveTemplateAsync(savePath, win.CurrentLoaded).GetAwaiter().GetResult();
                    var reopened = repo.LoadAsync(savePath).GetAwaiter().GetResult();
                    Assert.Equal(2, reopened.Template.Elements.Count);
                    var reopenedBc = Assert.IsType<BarcodeElement>(reopened.Template.Elements[1]);
                    Assert.Equal(20.0, reopenedBc.XMm, 2);
                    Assert.Equal(14.0, reopenedBc.YMm, 2);

                    // 4. Daily Print read-only guard: cannot arm placement or add elements
                    win.SetDesignMode(false);
                    var countInDaily = win.CurrentLoaded.Template.Elements.Count;
                    win.InvokeDailyReadOnlyGuardCheck_AddText();
                    Assert.Equal(CanvasPlacementTool.None, win.PendingPlacementToolForTest);
                    Assert.Equal(countInDaily, win.CurrentLoaded.Template.Elements.Count);

                    // 5. Backward-compatible image paste & direct import helpers still work in design mode
                    win.SetDesignMode(true);
                    Assert.True(win.ImportImageElementFromFileForTest(pngPath));
                    Assert.True(win.PasteImageBytesForTest(File.ReadAllBytes(pngPath), ".png"));
                    Assert.Equal(countInDaily + 2, win.CurrentLoaded.Template.Elements.Count);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
    }
}
