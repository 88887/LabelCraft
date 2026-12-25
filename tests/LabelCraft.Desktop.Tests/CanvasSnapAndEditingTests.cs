using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shell;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class CanvasSnapAndEditingTests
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
            public string BackendName => "FakeT24Rc4Backend";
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

        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (captured != null) ExceptionDispatchInfo.Capture(captured).Throw();
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T24RC4_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static T RequireControl<T>(FrameworkElement root, string name) where T : FrameworkElement
        {
            var ctrl = root.FindName(name) as T;
            Assert.NotNull(ctrl);
            return ctrl!;
        }

        private static LoadedTemplate BuildSampleTemplate()
        {
            var tpl = new LabelTemplate
            {
                Name = "T24_RC4_SnapEdit",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                CalibrationOffset = new PrintOffset(),
                Fields = new List<TemplateField>(),
                Elements = new List<LabelElement>
                {
                    new TextElement { Id = "el_anchor", XMm = 10, YMm = 10, WidthMm = 20, HeightMm = 8, Segments = new() { DataSegment.Fixed("ANCHOR") } },
                    new TextElement { Id = "el_move", XMm = 40, YMm = 25, WidthMm = 16, HeightMm = 8, Segments = new() { DataSegment.Fixed("MOVE") } }
                }
            };
            return new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = new TemplateRuntimeState()
            };
        }

        [Fact]
        public void TC_UI_16_SnapToGrid_AndSnapToElements_EmitGuides_AndRespectOptions()
        {
            var tpl = BuildSampleTemplate().Template;

            // 1) Snap to element left edge (anchor.XMm = 10, candidate = 10.3 within 0.5mm tolerance)
            var elemOpts = new CanvasSnapOptions
            {
                SnapToElements = true,
                SnapToGrid = false,
                SnapToleranceMm = 0.5
            };
            var elemSnap = CanvasSnapAndEditService.ComputeSnappedPosition(tpl, movingIndex: 1, candidateXMm: 10.3, candidateYMm: 22.0, elemOpts);
            Assert.True(elemSnap.SnappedX);
            Assert.Equal(10.0, elemSnap.XMm, 4);
            Assert.Equal(10.0, elemSnap.GuideVerticalXMm);
            Assert.False(elemSnap.SnappedY);
            Assert.Null(elemSnap.GuideHorizontalYMm);

            // 2) Snap to grid (step = 2.0mm, candidate = 13.7 -> 14.0, 21.2 -> 22.0)
            var gridOpts = new CanvasSnapOptions
            {
                SnapToElements = false,
                SnapToGrid = true,
                GridStepMm = 2.0,
                SnapToleranceMm = 1.0
            };
            var gridSnap = CanvasSnapAndEditService.ComputeSnappedPosition(tpl, movingIndex: 1, candidateXMm: 13.7, candidateYMm: 21.2, gridOpts);
            Assert.True(gridSnap.SnappedX);
            Assert.Equal(14.0, gridSnap.XMm, 4);
            Assert.True(gridSnap.SnappedY);
            Assert.Equal(22.0, gridSnap.YMm, 4);

            // 3) Both disabled -> unchanged, no guides
            var offSnap = CanvasSnapAndEditService.ComputeSnappedPosition(tpl, movingIndex: 1, candidateXMm: 10.3, candidateYMm: 22.1, new CanvasSnapOptions());
            Assert.False(offSnap.SnappedX);
            Assert.False(offSnap.SnappedY);
            Assert.Equal(10.3, offSnap.XMm, 4);
            Assert.Equal(22.1, offSnap.YMm, 4);
        }

        [Fact]
        public void TC_UI_16_TC_VAL_14_GridAndAlignmentGuides_NeverAppearIn1bppPrintOutput()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(dir, "snap_clean_print.albl");
                    var initial = BuildSampleTemplate();
                    repo.SaveTemplateAsync(tplPath, initial).GetAwaiter().GetResult();

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    // TC-UI-01b, TC-UI-23 & TC-UI-40: Initial default state has compact title without version, static TitleBarBrandIcon, and bottom-right VersionStatusBtn
                    var expectedShortTag = window.VersionSnapshotForTest.ShortTag;
                    Assert.Equal("空白模板 · 模板设计", window.Title);
                    Assert.DoesNotContain(expectedShortTag, window.Title);
                    var versionBtn = RequireControl<Button>(window, "VersionStatusBtn");
                    Assert.Equal(Visibility.Visible, versionBtn.Visibility);
                    Assert.Equal(expectedShortTag, versionBtn.Content);
                    window.SetDesignMode(false);
                    Assert.Equal("空白模板 · 日常打印", window.Title);
                    Assert.DoesNotContain(expectedShortTag, window.Title);
                    Assert.Equal(Visibility.Visible, versionBtn.Visibility);
                    Assert.Equal(expectedShortTag, versionBtn.Content);
                    window.SetDesignMode(true);
                    Assert.Null(window.FindName("AppVersionLogoBtn"));
                    Assert.Null(window.FindName("AppBrandIcon"));
                    var brandIcon = RequireControl<Image>(window, "TitleBarBrandIcon");
                    Assert.NotNull(brandIcon.Source);
                    Assert.Contains("Assets/Brand/LabelCraft.ico", brandIcon.Source.ToString(), StringComparison.OrdinalIgnoreCase);
                    Assert.Null(brandIcon.ToolTip);
                    Assert.False(brandIcon.IsHitTestVisible);
                    Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(brandIcon));
                    Assert.NotNull(typeof(MainWindow).Assembly.GetType("LabelCraft.Desktop.Views.AboutVersionDialog"));

                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    // TC-UI-01b & TC-UI-23: Opened template compact Title format without version & mode indicator
                    Assert.Equal("snap_clean_print.albl · 模板设计", window.Title);
                    Assert.DoesNotContain("v1.0.0", window.Title);
                    Assert.DoesNotContain("已解锁", window.Title);
                    Assert.Equal(Visibility.Collapsed, RequireControl<Border>(window, "ModeBadge").Visibility);

                    window.SetDesignMode(false);
                    Assert.Equal("snap_clean_print.albl · 日常打印", window.Title);
                    Assert.DoesNotContain("v1.0.0", window.Title);
                    window.SetDesignMode(true);
                    Assert.Equal("snap_clean_print.albl · 模板设计", window.Title);
                    Assert.DoesNotContain("已解锁", window.Title);

                    // Single-click on unselected TextElement selects without arming inline edit; clicking again when selected arms inline edit
                    var clickSurface = new CanvasSize(800, 500);
                    var anchorCenter = new CanvasPoint(20.0 / 80.0 * 800.0, 14.0 / 50.0 * 500.0);
                    window.SelectElementsForTest(new[] { 1 });
                    Assert.True(window.HandleCanvasMouseDownForTest(anchorCenter, clickSurface, isCtrlPressed: false));
                    Assert.False(window.HasPendingInlineEditCandidateForTest);
                    window.CompleteCanvasDrag();
                    Assert.True(window.HandleCanvasMouseDownForTest(anchorCenter, clickSurface, isCtrlPressed: false));
                    Assert.True(window.HasPendingInlineEditCandidateForTest);
                    window.CompleteCanvasDrag();

                    var renderer = new SkiaLabelRenderer();
                    var rowData = new ExpandedLabelData();
                    var opts = new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp };

                    // Render 1bpp baseline with grid/snap OFF
                    byte[] baselineBytes;
                    using (var bmpOff = renderer.RenderLabel(window.CurrentTemplateForTest!, rowData, new Dictionary<string, byte[]>(), opts))
                    using (var img = SKImage.FromBitmap(bmpOff))
                    using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
                    {
                        baselineBytes = data.ToArray();
                    }

                    // Turn ON grid overlay, grid snap, and element snap in designer UI
                    RequireControl<CheckBox>(window, "ShowGridCheck").IsChecked = true;
                    RequireControl<CheckBox>(window, "SnapGridCheck").IsChecked = true;
                    RequireControl<CheckBox>(window, "SnapElementsCheck").IsChecked = true;

                    var gridOverlay = RequireControl<Canvas>(window, "DesignerGridOverlay");
                    Assert.Equal(Visibility.Visible, gridOverlay.Visibility);

                    // Render 1bpp again -> MUST be byte-for-byte identical (no grid or guide pixels in print output)
                    byte[] withGridOnBytes;
                    using (var bmpOn = renderer.RenderLabel(window.CurrentTemplateForTest!, rowData, new Dictionary<string, byte[]>(), opts))
                    using (var img = SKImage.FromBitmap(bmpOn))
                    using (var data = img.Encode(SKEncodedImageFormat.Png, 100))
                    {
                        withGridOnBytes = data.ToArray();
                    }

                    Assert.Equal(baselineBytes, withGridOnBytes);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_UI_16_MultiSelectDuplicateAndDelete_SingleUndoRedo_AndDailyModeReadOnly()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(dir, "dup_del.albl");
                    repo.SaveTemplateAsync(tplPath, BuildSampleTemplate()).GetAwaiter().GetResult();

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());

                    // Copy & Delete buttons are removed from UI (replaced by Ctrl+C / Ctrl+V and Delete shortcuts)
                    Assert.Null(window.FindName("DuplicateSelectedBtn"));
                    Assert.Null(window.FindName("DeleteSelectedBtn"));

                    // Daily mode: copy, paste & delete rejected
                    window.SetDesignMode(false);
                    Assert.False(window.CopySelectedElementsForTest());
                    Assert.False(window.PasteClipboardElementsForTest());
                    Assert.False(window.DeleteSelectedElementsForTest());
                    Assert.Equal(2, window.CurrentTemplateForTest!.Elements.Count);

                    // Design mode: canvas Ctrl+click multi-select toggles elements cleanly
                    window.SetDesignMode(true);
                    Assert.True(window.IsDesignModeForTest);
                    var surface = new CanvasSize(800, 500); // 10 px/mm for 80x50mm template
                    // Click element 0 (X=10..30, Y=10..18 -> px 150, 140)
                    Assert.True(window.HandleCanvasMouseDownForTest(new CanvasPoint(150, 140), surface, isCtrlPressed: false));
                    window.CompleteCanvasDrag();
                    // Ctrl+click element 1 (X=40..56, Y=25..33 -> px 450, 290) -> now 2 selected, AlignLeftBtn enabled
                    Assert.True(window.HandleCanvasMouseDownForTest(new CanvasPoint(450, 290), surface, isCtrlPressed: true));
                    Assert.True(RequireControl<Button>(window, "AlignLeftBtn").IsEnabled);

                    // Ctrl+C copies both elements (ignored when text input focused)
                    Assert.False(window.CopySelectedElementsForTest(isTextInputFocused: true));
                    Assert.True(window.CopySelectedElementsForTest(isTextInputFocused: false));

                    // Ctrl+V pastes 2 clones (total 4) with unique IDs and +2mm offset (ignored when text input focused)
                    Assert.False(window.PasteClipboardElementsForTest(isTextInputFocused: true));
                    Assert.True(window.PasteClipboardElementsForTest(isTextInputFocused: false));
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Count);
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Select(e => e.Id).Distinct().Count());
                    Assert.Equal(12.0, window.CurrentTemplateForTest!.Elements[2].XMm, 4);
                    Assert.Equal(12.0, window.CurrentTemplateForTest!.Elements[2].YMm, 4);

                    // Second Ctrl+V cascades offset (+4mm from original) instead of stacking identically
                    Assert.True(window.PasteClipboardElementsForTest(isTextInputFocused: false));
                    Assert.Equal(6, window.CurrentTemplateForTest!.Elements.Count);
                    Assert.Equal(14.0, window.CurrentTemplateForTest!.Elements[4].XMm, 4);
                    window.UndoForTest();
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Count);

                    // Single undo restores back to 2 elements; single redo restores 4
                    window.UndoForTest();
                    Assert.Equal(2, window.CurrentTemplateForTest!.Elements.Count);
                    window.RedoForTest();
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Count);

                    // Ctrl+click on an already selected element (41mm, 26mm -> only element 1, outside clone 3 at 42..58) deselects it
                    window.SelectElementsForTest(new[] { 0, 1 });
                    Assert.True(window.HandleCanvasMouseDownForTest(new CanvasPoint(410, 260), surface, isCtrlPressed: true));
                    Assert.False(RequireControl<Button>(window, "AlignLeftBtn").IsEnabled);

                    // Multi-select delete removes both selected clones in 1 operation
                    window.SelectElementsForTest(new[] { 2, 3 });
                    Assert.True(window.DeleteSelectedElementsForTest());
                    Assert.Equal(2, window.CurrentTemplateForTest!.Elements.Count);

                    // Single undo restores both deleted clones
                    window.UndoForTest();
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Count);

                    // Delete key deletes selected elements when not focused in a text box, ignores when text input focused
                    window.SelectElementsForTest(new[] { 3 });
                    Assert.False(window.HandleDeleteKeyForTest(isTextInputFocused: true));
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Count);

                    Assert.True(window.HandleDeleteKeyForTest(isTextInputFocused: false));
                    Assert.Equal(3, window.CurrentTemplateForTest!.Elements.Count);
                    window.UndoForTest();
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Count);

                    // Right-click on unselected element selects it, and right-click context menu Delete removes it
                    window.SelectElementsForTest(new[] { 0 });
                    var rightHit = window.HandleCanvasRightClickForTest(new CanvasPoint(410, 260), surface);
                    Assert.Equal(1, rightHit);
                    Assert.NotNull(window.FindName("CanvasDeleteMenuItem"));
                    Assert.NotNull(window.FindName("TreeDeleteMenuItem"));
                    Assert.True(window.DeleteSelectedElementsForTest());
                    Assert.Equal(3, window.CurrentTemplateForTest!.Elements.Count);
                    window.UndoForTest();
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Count);

                    // Mode switch back to daily disables arrangement buttons & blocks Copy/Paste/Delete keys
                    window.SetDesignMode(false);
                    Assert.False(window.CopySelectedElementsForTest(isTextInputFocused: false));
                    Assert.False(window.PasteClipboardElementsForTest(isTextInputFocused: false));
                    Assert.False(window.HandleDeleteKeyForTest(isTextInputFocused: false));
                    Assert.Equal(4, window.CurrentTemplateForTest!.Elements.Count);
                    Assert.False(RequireControl<Button>(window, "AlignLeftBtn").IsEnabled);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void AddTextDefaults_RenderVisibleChinesePixels_AndDualRulersExist()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(dir, "text_ruler.albl");
                    repo.SaveTemplateAsync(tplPath, BuildSampleTemplate()).GetAwaiter().GetResult();

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg_tr.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    // TC-UI-01b & TC-UI-23: Initial default state (no file opened) compact Title format without version
                    Assert.Equal("空白模板 · 模板设计", window.Title);
                    Assert.DoesNotContain("v1.0.0", window.Title);
                    window.SetDesignMode(false);
                    Assert.Equal("空白模板 · 日常打印", window.Title);
                    Assert.DoesNotContain("v1.0.0", window.Title);
                    window.SetDesignMode(true);

                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    // TC-UI-01b, TC-UI-23 & TC-UI-40: Opened template compact Title format without version, bottom-right VersionStatusBtn present, no AppVersionLogoBtn, static TitleBarBrandIcon
                    var expectedShortTag = window.VersionSnapshotForTest.ShortTag;
                    Assert.Equal("text_ruler.albl · 模板设计", window.Title);
                    Assert.DoesNotContain(expectedShortTag, window.Title);
                    Assert.DoesNotContain("已解锁", window.Title);
                    var versionBtn = RequireControl<Button>(window, "VersionStatusBtn");
                    Assert.Equal(Visibility.Visible, versionBtn.Visibility);
                    Assert.Equal(expectedShortTag, versionBtn.Content);
                    Assert.Null(window.FindName("AppVersionLogoBtn"));
                    Assert.Null(window.FindName("AppBrandIcon"));
                    var brandIcon = RequireControl<Image>(window, "TitleBarBrandIcon");
                    Assert.NotNull(brandIcon.Source);
                    Assert.Contains("Assets/Brand/LabelCraft.ico", brandIcon.Source.ToString(), StringComparison.OrdinalIgnoreCase);
                    Assert.Null(brandIcon.ToolTip);
                    Assert.False(brandIcon.IsHitTestVisible);
                    Assert.False(WindowChrome.GetIsHitTestVisibleInChrome(brandIcon));
                    Assert.Equal(Visibility.Collapsed, RequireControl<Border>(window, "ModeBadge").Visibility);

                    window.SetDesignMode(false);
                    Assert.Equal("text_ruler.albl · 日常打印", window.Title);
                    Assert.DoesNotContain("v1.0.0", window.Title);
                    window.SetDesignMode(true);
                    Assert.Equal("text_ruler.albl · 模板设计", window.Title);
                    Assert.DoesNotContain("已解锁", window.Title);

                    // Single-click on unselected TextElement selects without arming inline edit; clicking again when selected arms inline edit
                    var clickSurface = new CanvasSize(800, 500);
                    var anchorCenter = new CanvasPoint(20.0 / 80.0 * 800.0, 14.0 / 50.0 * 500.0);
                    window.SelectElementsForTest(new[] { 1 });
                    Assert.True(window.HandleCanvasMouseDownForTest(anchorCenter, clickSurface, isCtrlPressed: false));
                    Assert.False(window.HasPendingInlineEditCandidateForTest);
                    window.CompleteCanvasDrag();
                    Assert.True(window.HandleCanvasMouseDownForTest(anchorCenter, clickSurface, isCtrlPressed: false));
                    Assert.True(window.HasPendingInlineEditCandidateForTest);
                    window.CompleteCanvasDrag();

                    // Dual millimeter rulers exist in UI-02 and are pinned to canvas viewport edges (outside ScrollViewer)
                    var scrollViewer = RequireControl<ScrollViewer>(window, "DesignerCanvasScrollViewer");
                    var topRuler = RequireControl<Canvas>(window, "DesignerTopRuler");
                    var leftRuler = RequireControl<Canvas>(window, "DesignerLeftRuler");
                    Assert.False(IsLogicalDescendant(topRuler, scrollViewer));
                    Assert.False(IsLogicalDescendant(leftRuler, scrollViewer));

                    // Canvas zoom controls: 100%, 200%, unbounded upper zoom (>=1000%), 25% floor, fit-to-window, without altering element coordinates
                    var zoomText = RequireControl<TextBlock>(window, "CanvasZoomPercentText");
                    Assert.Equal("适应", zoomText.Text);
                    window.SetCanvasZoomForTest(2.0);
                    Assert.Equal(2.0, window.CanvasZoomFactorForTest);
                    Assert.Equal("200%", zoomText.Text);
                    var canvasImg = RequireControl<Image>(window, "DesignerCanvasImage");
                    Assert.Equal(80 * (96.0 / 25.4) * 2.0, canvasImg.Width, 2);
                    Assert.True(double.IsNaN(topRuler.Width));
                    Assert.True(double.IsNaN(leftRuler.Height));
                    Assert.Equal(canvasImg.Width, window.TopRulerSpanWidthForTest, 2);
                    Assert.Equal(canvasImg.Height, window.LeftRulerSpanHeightForTest, 2);
                    window.SetCanvasZoomForTest(10.0);
                    Assert.Equal(10.0, window.CanvasZoomFactorForTest);
                    Assert.Equal("1000%", zoomText.Text);
                    Assert.Equal(canvasImg.Width, window.TopRulerSpanWidthForTest, 2);
                    window.SetCanvasZoomForTest(0.05);
                    Assert.Equal(0.25, window.CanvasZoomFactorForTest);
                    Assert.Equal("25%", zoomText.Text);
                    Assert.Equal(canvasImg.Width, window.TopRulerSpanWidthForTest, 2);
                    window.SetCanvasZoomForTest(null);
                    Assert.Null(window.CanvasZoomFactorForTest);
                    Assert.Equal("适应", zoomText.Text);
                    Assert.True(double.IsNaN(canvasImg.Width));
                    var (fitW, fitH, fitScale) = MainWindow.ComputeFitCanvasSize(1000, 600, 80, 50);
                    Assert.True(fitW <= 840.5 && fitW > 400);
                    Assert.True(fitH <= 516.5 && fitH > 250);
                    Assert.Equal(80.0 / 50.0, fitW / fitH, 2);
                    Assert.InRange(fitScale, 0.25, 4.0);
                    Assert.Equal(10, window.CurrentTemplateForTest!.Elements[0].XMm, 4);

                    // Click "+ 文字" -> arm placement -> click canvas to create TextElement with default visible Chinese text & Microsoft YaHei font
                    var addTextBtn = RequireControl<Button>(window, "AddTextElementBtn");
                    addTextBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(window.HandleCanvasMouseDownForTest(new CanvasPoint(50, 50), new CanvasSize(800, 500), isCtrlPressed: false));

                    var added = Assert.IsType<TextElement>(window.CurrentTemplateForTest!.Elements[^1]);
                    Assert.False(string.IsNullOrWhiteSpace(added.FontFamily));
                    Assert.Equal(10, added.FontSizePt);
                    Assert.InRange(added.WidthMm, 8.0, 18.0);
                    Assert.InRange(added.HeightMm, 4.0, 7.0);
                    Assert.Single(added.Segments);
                    Assert.Equal("新文字", added.Segments[0].Value);

                    // Double-click inline text edit: open -> modify -> commit -> auto-grows width -> single Undo restores
                    var addedIdx = window.CurrentTemplateForTest!.Elements.Count - 1;
                    var surface = new CanvasSize(800, 500);
                    Assert.True(window.BeginInlineTextEditForTest(addedIdx, surface));
                    Assert.True(window.IsInlineTextEditingForTest);
                    var inlineBox = RequireControl<TextBox>(window, "InlineCanvasTextEditor");
                    Assert.Equal(Visibility.Visible, inlineBox.Visibility);
                    Assert.Equal("新文字", inlineBox.Text);
                    var origW = added.WidthMm;

                    inlineBox.Text = "批次号测试标签文字";
                    Assert.True(window.CommitInlineTextEditForTest());
                    Assert.False(window.IsInlineTextEditingForTest);
                    Assert.Equal(Visibility.Collapsed, inlineBox.Visibility);
                    Assert.Equal("批次号测试标签文字", ((TextElement)window.CurrentTemplateForTest!.Elements[addedIdx]).Segments[0].Value);
                    Assert.True(window.CurrentTemplateForTest!.Elements[addedIdx].WidthMm > origW);

                    // Esc cancel leaves text unchanged
                    Assert.True(window.BeginInlineTextEditForTest(addedIdx, surface));
                    inlineBox.Text = "不应保存";
                    window.CancelInlineTextEditForTest();
                    Assert.False(window.IsInlineTextEditingForTest);
                    Assert.Equal("批次号测试标签文字", ((TextElement)window.CurrentTemplateForTest!.Elements[addedIdx]).Segments[0].Value);

                    // Undo restores previous text
                    window.UndoForTest();
                    Assert.Equal("新文字", ((TextElement)window.CurrentTemplateForTest!.Elements[addedIdx]).Segments[0].Value);

                    // External image paste: encodes & embeds PNG asset with aspect ratio preserved, supports Undo
                    byte[] samplePng;
                    using (var bmp = new SKBitmap(80, 40))
                    {
                        bmp.Erase(SKColors.Black);
                        using var img = SKImage.FromBitmap(bmp);
                        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
                        samplePng = data.ToArray();
                    }
                    var countBeforePasteImg = window.CurrentTemplateForTest!.Elements.Count;
                    Assert.True(window.PasteImageBytesForTest(samplePng, ".png"));
                    Assert.Equal(countBeforePasteImg + 1, window.CurrentTemplateForTest!.Elements.Count);
                    var pastedImg = Assert.IsType<ImageElement>(window.CurrentTemplateForTest!.Elements[^1]);
                    Assert.True(pastedImg.KeepAspectRatio);
                    Assert.Equal(2.0, pastedImg.WidthMm / pastedImg.HeightMm, 1);
                    window.UndoForTest();
                    Assert.Equal(countBeforePasteImg, window.CurrentTemplateForTest!.Elements.Count);

                    // Multi-template document tabs: opening a 2nd template & creating a new tab keeps all tabs independent
                    var tplPath2 = Path.Combine(dir, "second_tab.albl");
                    var secondTpl = BuildSampleTemplate();
                    secondTpl.Template.Name = "SecondTabTemplate";
                    secondTpl.Template.Page.LabelWidthMm = 100;
                    repo.SaveTemplateAsync(tplPath2, secondTpl).GetAwaiter().GetResult();

                    Assert.Equal(1, window.OpenTabCountForTest);
                    Assert.True(window.OpenTemplateFileAsync(tplPath2).GetAwaiter().GetResult());
                    Assert.Equal(2, window.OpenTabCountForTest);
                    Assert.Equal(1, window.ActiveTabIndexForTest);
                    Assert.Equal(100, window.CurrentTemplateForTest!.Page.LabelWidthMm);

                    window.CreateNewTemplateTabForTest();
                    Assert.Equal(3, window.OpenTabCountForTest);
                    Assert.Equal(2, window.ActiveTabIndexForTest);

                    // Switch back to tab 0 (80mm width) & tab 1 (100mm width)
                    Assert.True(window.SwitchToTabForTest(0));
                    Assert.Equal(80, window.CurrentTemplateForTest!.Page.LabelWidthMm);
                    Assert.True(window.SwitchToTabForTest(1));
                    Assert.Equal(100, window.CurrentTemplateForTest!.Page.LabelWidthMm);

                    // Close tab 2 -> back to 2 tabs
                    Assert.True(window.CloseTabForTest(2));
                    Assert.Equal(2, window.OpenTabCountForTest);

                    // Quick Format Bar sync & instant Rotate +90°
                    window.SelectElementsForTest(new[] { 0 });
                    Assert.True(RequireControl<ComboBox>(window, "QuickFontFamilyCombo").IsEnabled);
                    Assert.True(RequireControl<Button>(window, "QuickRotate90Btn").IsEnabled);
                    Assert.False(RequireControl<ComboBox>(window, "QuickStrokeThicknessCombo").IsEnabled);
                    window.QuickRotateSelected90ForTest();
                    Assert.Equal(RotationDegrees.Deg90, window.CurrentTemplateForTest!.Elements[0].Rotation);
                    window.UndoForTest();
                    Assert.Equal(RotationDegrees.Deg0, window.CurrentTemplateForTest!.Elements[0].Rotation);

                    // Windows shortcuts: Ctrl+A select all, Arrow nudge, Ctrl+X cut & Ctrl+V paste
                    var origX = window.CurrentTemplateForTest!.Elements[0].XMm;
                    Assert.True(window.SelectAllElementsForTest());
                    Assert.True(window.NudgeSelectedElementsForTest(0.5, -0.5));
                    Assert.Equal(origX + 0.5, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    window.UndoForTest();
                    Assert.Equal(origX, window.CurrentTemplateForTest!.Elements[0].XMm, 2);

                    var totalBeforeCut = window.CurrentTemplateForTest!.Elements.Count;
                    window.SelectElementsForTest(new[] { 0 });
                    Assert.True(window.CutSelectedElementsForTest());
                    Assert.Equal(totalBeforeCut - 1, window.CurrentTemplateForTest!.Elements.Count);
                    Assert.True(window.PasteClipboardElementsForTest());
                    Assert.Equal(totalBeforeCut, window.CurrentTemplateForTest!.Elements.Count);

                    // BarTender-style dedicated ElementPropertiesDialog: left category list, live apply, single Undo restores
                    window.SelectElementsForTest(new[] { 0 });
                    var propDlg = window.CreateElementPropertiesDialogForTest();
                    Assert.NotNull(propDlg);
                    Assert.True(propDlg!.CategoryListBox.Items.Count >= 2);
                    var prevX = window.CurrentTemplateForTest!.Elements[0].XMm;
                    propDlg.DlgXBox.Text = "22.5";
                    propDlg.DlgRotationCombo.SelectedIndex = 1; // 90 deg
                    Assert.True(propDlg.ApplyChangesForTest());
                    Assert.Equal(22.5, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal(RotationDegrees.Deg90, window.CurrentTemplateForTest!.Elements[0].Rotation);
                    window.UndoForTest();
                    Assert.Equal(prevX, window.CurrentTemplateForTest!.Elements[0].XMm, 2);

                    // Multi-segment inline editor: edit selected segment's fixed text and switch type to field reference
                    window.CurrentTemplateForTest!.Fields.Add(new TemplateField
                    {
                        Id = "pn",
                        DisplayName = "产品编号",
                        SourceType = FieldSourceType.ManualInput
                    });
                    var segDlg = window.CreateElementPropertiesDialogForTest();
                    Assert.NotNull(segDlg);
                    Assert.True(segDlg!.SelectSegmentForTest(0));
                    Assert.True(segDlg.UpdateSelectedSegmentForTest(isFieldReference: false, value: "LOT-"));
                    var el0Text = Assert.IsType<TextElement>(window.CurrentTemplateForTest!.Elements[0]);
                    Assert.False(el0Text.Segments[0].IsFieldReference);
                    Assert.Equal("LOT-", el0Text.Segments[0].Value);
                    Assert.True(segDlg.UpdateSelectedSegmentForTest(isFieldReference: true, value: "pn"));
                    el0Text = Assert.IsType<TextElement>(window.CurrentTemplateForTest!.Elements[0]);
                    Assert.True(el0Text.Segments[0].IsFieldReference);
                    Assert.Equal("pn", el0Text.Segments[0].Value);
                    window.UndoForTest();
                    window.UndoForTest();

                    // Render Chinese text with both the resolved default font and Arial (CJK fallback) -> must produce visible black pixels
                    var renderer = new SkiaLabelRenderer();
                    foreach (var family in new[] { added.FontFamily, "Arial" }.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var singleTpl = new LabelTemplate
                        {
                            Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 15, Columns = 1 },
                            CalibrationOffset = new PrintOffset(),
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    XMm = 2, YMm = 2, WidthMm = 36, HeightMm = 10,
                                    FontFamily = family, FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Fixed("新文字") }
                                }
                            }
                        };
                        using var bmp = renderer.RenderLabel(singleTpl, new ExpandedLabelData(), new Dictionary<string, byte[]>(), new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
                        var blackPixels = 0;
                        for (var y = 0; y < bmp.Height; y++)
                            for (var x = 0; x < bmp.Width; x++)
                                if (bmp.GetPixel(x, y).Red < 128) blackPixels++;
                        Assert.True(blackPixels > 20, $"Expected visible Chinese glyphs for font '{family}', got {blackPixels} black pixels.");
                    }
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void BarcodeHri_DoesNotShrinkBarcodeHeight_AndDesignModeSupportsPreviewAndPrint()
        {
            var dir = CreateTempDir();
            try
            {
                // 1) Barcode bar height in 1bpp stays identical regardless of ShowHumanReadableText (False / Bottom / Top)
                var renderer = new SkiaLabelRenderer();
                SKBitmap RenderBarcode(bool showHri, HriPosition pos)
                {
                    var tpl = new LabelTemplate
                    {
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 35, Columns = 1 },
                        CalibrationOffset = new PrintOffset(),
                        Elements = new List<LabelElement>
                        {
                            new BarcodeElement
                            {
                                XMm = 5, YMm = 10, WidthMm = 45, HeightMm = 10,
                                Symbology = BarcodeSymbology.Code128,
                                ShowHumanReadableText = showHri,
                                HriPosition = pos,
                                HriFontSizePt = 8,
                                Segments = new List<DataSegment> { DataSegment.Fixed("12345678") }
                            }
                        }
                    };
                    return renderer.RenderLabel(tpl, new ExpandedLabelData(), new Dictionary<string, byte[]>(), new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
                }

                // Measure vertical bar height inside [yStart, yStart + expectedBarH] where bars live (YMm=10mm -> ~80px, HeightMm=10mm -> ~80px)
                int CountBlackRowsInBarBand(SKBitmap bmp, int yFrom, int yTo)
                {
                    var rows = 0;
                    for (var y = yFrom; y < yTo && y < bmp.Height; y++)
                    {
                        var hasBlack = false;
                        for (var x = 0; x < bmp.Width; x++)
                        {
                            if (bmp.GetPixel(x, y).Red < 128) { hasBlack = true; break; }
                        }
                        if (hasBlack) rows++;
                    }
                    return rows;
                }

                var y0 = (int)Math.Round(10.0 / 25.4 * 203);
                var barH = (int)Math.Round(10.0 / 25.4 * 203);
                using var bmpNoHri = RenderBarcode(false, HriPosition.Bottom);
                using var bmpBottomHri = RenderBarcode(true, HriPosition.Bottom);
                using var bmpTopHri = RenderBarcode(true, HriPosition.Top);

                var rowsNoHri = CountBlackRowsInBarBand(bmpNoHri, y0, y0 + barH);
                var rowsBottomHri = CountBlackRowsInBarBand(bmpBottomHri, y0, y0 + barH);
                var rowsTopHri = CountBlackRowsInBarBand(bmpTopHri, y0, y0 + barH);
                Assert.Equal(barH, rowsNoHri);
                Assert.Equal(rowsNoHri, rowsBottomHri);
                Assert.Equal(rowsNoHri, rowsTopHri);

                // 2) Design mode shows Preview (F5) and Print (F9) toolbar buttons and allows printing directly in design mode
                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(dir, "design_print.albl");
                    repo.SaveTemplateAsync(tplPath, BuildSampleTemplate()).GetAwaiter().GetResult();

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg_dp.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    Assert.Equal(Visibility.Visible, RequireControl<Button>(window, "DesignerPreviewBtn").Visibility);
                    Assert.Equal(Visibility.Visible, RequireControl<Button>(window, "DesignerPrintBtn").Visibility);

                    window.SetDesignMode(false);
                    Assert.Equal(Visibility.Collapsed, RequireControl<Button>(window, "DesignerPreviewBtn").Visibility);
                    Assert.Equal(Visibility.Collapsed, RequireControl<Button>(window, "DesignerPrintBtn").Visibility);

                    window.SetDesignMode(true);
                    Assert.True(window.IsDesignModeForTest);
                    Assert.Equal(Visibility.Visible, RequireControl<Button>(window, "DesignerPreviewBtn").Visibility);
                    Assert.Equal(Visibility.Visible, RequireControl<Button>(window, "DesignerPrintBtn").Visibility);

                    var res = window.TriggerShortcutF9ForTestAsync().GetAwaiter().GetResult();
                    Assert.NotNull(res);
                    Assert.True(res!.Submitted);

                    // 3) Design mode also allows printing an unsaved edited template (in-memory draft) AND an unsaved brand-new template
                    window.CurrentTemplateForTest!.Elements[0].XMm += 3.5;
                    var draftRes = window.TriggerShortcutF9ForTestAsync().GetAwaiter().GetResult();
                    Assert.NotNull(draftRes);
                    Assert.True(draftRes!.Submitted);
                    Assert.False(draftRes.SerialProgressPersisted);

                    // Unsaved new template (no _currentFilePath) can also print directly in design mode
                    var newWin = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg_new.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    Assert.True(newWin.IsDesignModeForTest);
                    var unsavedRes = newWin.TriggerShortcutF9ForTestAsync().GetAwaiter().GetResult();
                    Assert.NotNull(unsavedRes);
                    Assert.True(unsavedRes!.Submitted);

                    // Default template directory is a writable user subdirectory (not a drive root like C:\ or D:\)
                    var defaultDir = newWin.ResolveDefaultTemplateDirectory();
                    Assert.False(string.IsNullOrWhiteSpace(defaultDir));
                    Assert.NotEqual(Path.GetPathRoot(defaultDir), defaultDir);

                    // 4) Design-mode PrintOptionsDialog allows selecting printer, validates copies, and syncs back to MainWindow
                    var printDlg = new LabelCraft.Desktop.Views.PrintOptionsDialog(
                        newWin.CurrentTemplateForTest!,
                        new[] { "Zebra-A", "TSC-B" },
                        currentPrinter: "Zebra-A",
                        initialCopies: 1,
                        isUnsavedDraft: true,
                        backend: new FakePrintBackend());
                    Assert.Equal(2, printDlg.DialogPrinterCombo.Items.Count);
                    Assert.Equal("Zebra-A", printDlg.DialogPrinterCombo.SelectedItem);
                    Assert.Equal(Visibility.Visible, printDlg.DraftNoticeBanner.Visibility);

                    // Switch printer and test invalid copies rejection
                    printDlg.DialogPrinterCombo.SelectedItem = "TSC-B";
                    printDlg.DialogCopiesBox.Text = "0";
                    Assert.False(printDlg.TryConfirmSelectionForTest());

                    // Valid copies -> confirms selected printer & copies and syncs to MainWindow
                    printDlg.DialogCopiesBox.Text = "3";
                    Assert.True(printDlg.TryConfirmSelectionForTest());
                    Assert.Equal("TSC-B", printDlg.SelectedPrinter);
                    Assert.Equal(3, printDlg.SelectedCopies);

                    newWin.ApplyDesignPrintDialogSelection(printDlg.SelectedPrinter, printDlg.SelectedCopies);
                    Assert.Equal("TSC-B", RequireControl<ComboBox>(newWin, "PrinterCombo").SelectedItem);
                    Assert.Equal("3", RequireControl<TextBox>(newWin, "FixedQtyBox").Text);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_UI_16a_DesignerCanvasFitMode_AutoScalesZeroLagOnContinuousViewportResize_AndPreservesManualZoom()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(dir, "fit_resize_zero_lag.albl");
                    var tpl = new LabelTemplate
                    {
                        Name = "T24_RC6_FitResize",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        CalibrationOffset = new PrintOffset(),
                        Fields = new List<TemplateField>(),
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_text",
                                XMm = 8,
                                YMm = 6,
                                WidthMm = 32,
                                HeightMm = 10,
                                FontSizePt = 11,
                                Segments = new() { DataSegment.Fixed("FIT-RESIZE-TEST") }
                            },
                            new BarcodeElement
                            {
                                Id = "el_barcode",
                                XMm = 8,
                                YMm = 22,
                                WidthMm = 56,
                                HeightMm = 16,
                                Symbology = BarcodeSymbology.Code128,
                                ShowHumanReadableText = true,
                                Segments = new() { DataSegment.Fixed("ALBL20261215") }
                            }
                        }
                    };
                    var loaded = new LoadedTemplate
                    {
                        Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                        Template = tpl,
                        RuntimeState = new TemplateRuntimeState()
                    };
                    repo.SaveTemplateAsync(tplPath, loaded).GetAwaiter().GetResult();

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg_rc6.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 15, 9, 30, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    Assert.True(window.IsDesignModeForTest);
                    Assert.Null(window.CanvasZoomFactorForTest);

                    window.SelectElementsForTest(new[] { 0 });
                    RequireControl<CheckBox>(window, "ShowGridCheck").IsChecked = true;

                    var root = (FrameworkElement)window.Content;
                    if (!root.Resources.MergedDictionaries.Contains(window.Resources))
                    {
                        root.Resources.MergedDictionaries.Add(window.Resources);
                    }

                    var scrollViewer = RequireControl<ScrollViewer>(window, "DesignerCanvasScrollViewer");
                    var canvasImg = RequireControl<Image>(window, "DesignerCanvasImage");
                    var gridOverlay = RequireControl<Canvas>(window, "DesignerGridOverlay");
                    var zoomText = RequireControl<TextBlock>(window, "CanvasZoomPercentText");
                    var selectionBox = RequireControl<Border>(window, "DesignerSelectionBox");
                    var handleTopLeft = RequireControl<Border>(window, "ResizeHandleTopLeft");
                    var handleTop = RequireControl<Border>(window, "ResizeHandleTop");
                    var handleTopRight = RequireControl<Border>(window, "ResizeHandleTopRight");
                    var handleRight = RequireControl<Border>(window, "ResizeHandleRight");
                    var handleBottomRight = RequireControl<Border>(window, "ResizeHandleBottomRight");
                    var handleBottom = RequireControl<Border>(window, "ResizeHandleBottom");
                    var handleBottomLeft = RequireControl<Border>(window, "ResizeHandleBottomLeft");
                    var handleLeft = RequireControl<Border>(window, "ResizeHandleLeft");
                    var zoom100Btn = RequireControl<Button>(window, "Zoom100Btn");
                    var zoomInBtn = RequireControl<Button>(window, "ZoomInBtn");
                    var zoomOutBtn = RequireControl<Button>(window, "ZoomOutBtn");
                    var zoomFitBtn = RequireControl<Button>(window, "ZoomFitBtn");

                    void DrainBackground()
                    {
                        var frame = new DispatcherFrame();
                        Dispatcher.CurrentDispatcher.BeginInvoke(
                            DispatcherPriority.Background,
                            new DispatcherOperationCallback(_ =>
                            {
                                frame.Continue = false;
                                return null;
                            }),
                            null);
                        Dispatcher.PushFrame(frame);
                    }

                    void LayoutAt(double w, double h)
                    {
                        root.Measure(new Size(w, h));
                        root.Arrange(new Rect(0, 0, w, h));
                        root.UpdateLayout();
                        DrainBackground();
                        root.UpdateLayout();
                    }

                    void AssertDesignCoordsUnchanged()
                    {
                        var els = window.CurrentTemplateForTest!.Elements;
                        Assert.Equal(8, els[0].XMm, 4);
                        Assert.Equal(6, els[0].YMm, 4);
                        Assert.Equal(32, els[0].WidthMm, 4);
                        Assert.Equal(10, els[0].HeightMm, 4);
                        Assert.Equal(8, els[1].XMm, 4);
                        Assert.Equal(22, els[1].YMm, 4);
                        Assert.Equal(56, els[1].WidthMm, 4);
                        Assert.Equal(16, els[1].HeightMm, 4);
                    }

                    void AssertHandleAligned(string stepLabel, string handleName, Border handle, double expectedCenterX, double expectedCenterY)
                    {
                        Assert.Equal(Visibility.Visible, handle.Visibility);
                        var actualCenterX = Canvas.GetLeft(handle) + (handle.Width / 2.0);
                        var actualCenterY = Canvas.GetTop(handle) + (handle.Height / 2.0);
                        Assert.True(
                            Math.Abs(actualCenterX - expectedCenterX) <= 1.0 && Math.Abs(actualCenterY - expectedCenterY) <= 1.0,
                            $"[{stepLabel}] {handleName} center ({actualCenterX:F1},{actualCenterY:F1}) out of sync with expected ({expectedCenterX:F1},{expectedCenterY:F1}).");
                    }

                    void AssertFitMatchesCurrentViewport(string stepLabel)
                    {
                        Assert.Equal("适应", zoomText.Text);
                        Assert.Null(window.CanvasZoomFactorForTest);

                        var outerW = scrollViewer.ActualWidth
                            - scrollViewer.BorderThickness.Left - scrollViewer.BorderThickness.Right
                            - scrollViewer.Padding.Left - scrollViewer.Padding.Right;
                        var outerH = scrollViewer.ActualHeight
                            - scrollViewer.BorderThickness.Top - scrollViewer.BorderThickness.Bottom
                            - scrollViewer.Padding.Top - scrollViewer.Padding.Bottom;

                        Assert.True(outerW > 50 && outerH > 50, $"[{stepLabel}] Expected positive viewport, got {outerW}x{outerH}.");

                        var (expectedW, expectedH, _) = MainWindow.ComputeFitCanvasSize(outerW, outerH, 80, 50);
                        Assert.False(double.IsNaN(canvasImg.Width), $"[{stepLabel}] Canvas Width should not be NaN.");
                        Assert.False(double.IsNaN(canvasImg.Height), $"[{stepLabel}] Canvas Height should not be NaN.");
                        Assert.True(
                            Math.Abs(canvasImg.Width - expectedW) <= 1.0,
                            $"[{stepLabel}] Canvas Width lag detected: actual={canvasImg.Width:F1}, expected={expectedW:F1} (outer={outerW:F1}x{outerH:F1}, vp={scrollViewer.ViewportWidth:F1}x{scrollViewer.ViewportHeight:F1}).");
                        Assert.True(
                            Math.Abs(canvasImg.Height - expectedH) <= 1.0,
                            $"[{stepLabel}] Canvas Height lag detected: actual={canvasImg.Height:F1}, expected={expectedH:F1} (outer={outerW:F1}x{outerH:F1}, vp={scrollViewer.ViewportWidth:F1}x{scrollViewer.ViewportHeight:F1}).");
                        Assert.Equal(80.0 / 50.0, canvasImg.Width / canvasImg.Height, 2);

                        Assert.True(
                            canvasImg.Width + 48.0 <= scrollViewer.ActualWidth + 0.5,
                            $"[{stepLabel}] Canvas + 48 margin ({canvasImg.Width + 48.0:F1}) exceeded scrollViewer.ActualWidth ({scrollViewer.ActualWidth:F1}).");
                        Assert.True(
                            canvasImg.Height + 48.0 <= scrollViewer.ActualHeight + 0.5,
                            $"[{stepLabel}] Canvas + 48 margin ({canvasImg.Height + 48.0:F1}) exceeded scrollViewer.ActualHeight ({scrollViewer.ActualHeight:F1}).");
                        Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedHorizontalScrollBarVisibility);
                        Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedVerticalScrollBarVisibility);

                        Assert.Equal(Visibility.Visible, gridOverlay.Visibility);
                        Assert.True(gridOverlay.Children.Count > 0, $"[{stepLabel}] Expected reference grid lines to be rendered.");
                        Assert.True(
                            Math.Abs(gridOverlay.ActualWidth - canvasImg.Width) <= 1.0 &&
                            Math.Abs(gridOverlay.ActualHeight - canvasImg.Height) <= 1.0,
                            $"[{stepLabel}] Grid overlay size ({gridOverlay.ActualWidth:F1}x{gridOverlay.ActualHeight:F1}) out of sync with canvas ({canvasImg.Width:F1}x{canvasImg.Height:F1}).");
                        var gridLines = gridOverlay.Children.OfType<System.Windows.Shapes.Line>().ToList();
                        Assert.True(gridLines.Count > 0, $"[{stepLabel}] Expected Line elements in DesignerGridOverlay.");
                        var maxGridLineX = gridLines.Max(l => Math.Max(l.X1, l.X2));
                        var maxGridLineY = gridLines.Max(l => Math.Max(l.Y1, l.Y2));
                        Assert.True(
                            Math.Abs(maxGridLineX - canvasImg.Width) <= 1.5 && Math.Abs(maxGridLineY - canvasImg.Height) <= 1.5,
                            $"[{stepLabel}] Grid lines span ({maxGridLineX:F1}x{maxGridLineY:F1}) out of sync with canvas ({canvasImg.Width:F1}x{canvasImg.Height:F1}).");

                        Assert.True(
                            Math.Abs(window.TopRulerSpanWidthForTest - canvasImg.Width) <= 1.0,
                            $"[{stepLabel}] Top ruler span ({window.TopRulerSpanWidthForTest:F1}) out of sync with canvas width ({canvasImg.Width:F1}).");
                        Assert.True(
                            Math.Abs(window.LeftRulerSpanHeightForTest - canvasImg.Height) <= 1.0,
                            $"[{stepLabel}] Left ruler span ({window.LeftRulerSpanHeightForTest:F1}) out of sync with canvas height ({canvasImg.Height:F1}).");

                        Assert.Equal(Visibility.Visible, selectionBox.Visibility);
                        var expectedSelW = 32.0 / 80.0 * canvasImg.Width;
                        var expectedSelH = 10.0 / 50.0 * canvasImg.Height;
                        Assert.True(
                            Math.Abs(selectionBox.Width - expectedSelW) <= 1.5,
                            $"[{stepLabel}] SelectionBox Width ({selectionBox.Width:F1}) out of sync with expected ({expectedSelW:F1}).");
                        Assert.True(
                            Math.Abs(selectionBox.Height - expectedSelH) <= 1.5,
                            $"[{stepLabel}] SelectionBox Height ({selectionBox.Height:F1}) out of sync with expected ({expectedSelH:F1}).");

                        var selLeft = Canvas.GetLeft(selectionBox);
                        var selTop = Canvas.GetTop(selectionBox);
                        var selRight = selLeft + selectionBox.Width;
                        var selBottom = selTop + selectionBox.Height;
                        var selMidX = selLeft + (selectionBox.Width / 2.0);
                        var selMidY = selTop + (selectionBox.Height / 2.0);
                        AssertHandleAligned(stepLabel, "TopLeft", handleTopLeft, selLeft, selTop);
                        AssertHandleAligned(stepLabel, "Top", handleTop, selMidX, selTop);
                        AssertHandleAligned(stepLabel, "TopRight", handleTopRight, selRight, selTop);
                        AssertHandleAligned(stepLabel, "Right", handleRight, selRight, selMidY);
                        AssertHandleAligned(stepLabel, "BottomRight", handleBottomRight, selRight, selBottom);
                        AssertHandleAligned(stepLabel, "Bottom", handleBottom, selMidX, selBottom);
                        AssertHandleAligned(stepLabel, "BottomLeft", handleBottomLeft, selLeft, selBottom);
                        AssertHandleAligned(stepLabel, "Left", handleLeft, selLeft, selMidY);

                        AssertDesignCoordsUnchanged();
                    }

                    // 1) Continuous resize in Fit mode: 1800x1000 -> 1120x680 -> 800x500 -> 1600x900
                    var steps = new (string Label, double W, double H)[]
                    {
                        ("1800x1000", 1800, 1000),
                        ("1120x680", 1120, 680),
                        ("800x500", 800, 500),
                        ("1600x900", 1600, 900)
                    };
                    var recordedWidths = new List<double>();
                    foreach (var (label, w, h) in steps)
                    {
                        var passesBefore = window.CanvasZoomLayoutPassCountForTest;
                        LayoutAt(w, h);
                        var passDelta = window.CanvasZoomLayoutPassCountForTest - passesBefore;
                        Assert.True(
                            passDelta > 0 && passDelta <= 6,
                            $"[{label}] Expected bounded layout pass count (1..6), got {passDelta}.");
                        AssertFitMatchesCurrentViewport(label);
                        recordedWidths.Add(canvasImg.Width);
                    }
                    // Verify widths actually shrank and grew across steps
                    Assert.True(recordedWidths[0] > recordedWidths[1], "Expected 1800x1000 canvas wider than 1120x680.");
                    Assert.True(recordedWidths[1] > recordedWidths[2], "Expected 1120x680 canvas wider than 800x500.");
                    Assert.True(recordedWidths[3] > recordedWidths[2], "Expected 1600x900 canvas wider than 800x500.");

                    // 2) Preview render DPI upgrades on demand when scaling from small viewport to large viewport with bounded render count and no loop
                    LayoutAt(650, 420);
                    DrainBackground();
                    var lowDpi = window.LastPreviewRenderDpiForTest;
                    var rendersBeforeUpgrade = window.LivePreviewRenderCountForTest;

                    LayoutAt(2400, 1400);
                    DrainBackground();
                    var highDpi = window.LastPreviewRenderDpiForTest;
                    var renderDelta = window.LivePreviewRenderCountForTest - rendersBeforeUpgrade;
                    Assert.True(highDpi > lowDpi, $"Expected preview render DPI to upgrade on large viewport (low={lowDpi}, high={highDpi}).");
                    Assert.InRange(renderDelta, 1, 2);
                    AssertFitMatchesCurrentViewport("2400x1400");

                    var rendersStable = window.LivePreviewRenderCountForTest;
                    DrainBackground();
                    root.UpdateLayout();
                    DrainBackground();
                    Assert.Equal(rendersStable, window.LivePreviewRenderCountForTest);

                    // 3) Manual zoom interactions: Zoom100Btn -> ZoomInBtn -> ZoomOutBtn -> Ctrl+Wheel (125%/150%), resize preservation, and ZoomFitBtn restore
                    LayoutAt(1600, 900);

                    zoom100Btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    DrainBackground();
                    root.UpdateLayout();
                    Assert.Equal(1.0, window.CanvasZoomFactorForTest);
                    Assert.Equal("100%", zoomText.Text);

                    zoomInBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    DrainBackground();
                    root.UpdateLayout();
                    Assert.Equal(1.25, window.CanvasZoomFactorForTest);
                    Assert.Equal("125%", zoomText.Text);

                    zoomOutBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    DrainBackground();
                    root.UpdateLayout();
                    Assert.Equal(1.0, window.CanvasZoomFactorForTest);
                    Assert.Equal("100%", zoomText.Text);

                    Assert.False(window.HandleDesignerCanvasMouseWheelForTest(120, System.Windows.Input.ModifierKeys.None));
                    Assert.Equal("100%", zoomText.Text);

                    Assert.True(window.HandleDesignerCanvasMouseWheelForTest(120, System.Windows.Input.ModifierKeys.Control));
                    DrainBackground();
                    root.UpdateLayout();
                    Assert.Equal(1.25, window.CanvasZoomFactorForTest);
                    Assert.Equal("125%", zoomText.Text);

                    Assert.True(window.HandleDesignerCanvasMouseWheelForTest(120, System.Windows.Input.ModifierKeys.Control));
                    DrainBackground();
                    root.UpdateLayout();
                    var expectedManualW = 80.0 * (96.0 / 25.4) * 1.5;
                    var expectedManualH = 50.0 * (96.0 / 25.4) * 1.5;
                    Assert.Equal(1.5, window.CanvasZoomFactorForTest);
                    Assert.Equal("150%", zoomText.Text);
                    Assert.Equal(expectedManualW, canvasImg.Width, 1);

                    LayoutAt(1120, 680);
                    Assert.Equal(1.5, window.CanvasZoomFactorForTest);
                    Assert.Equal("150%", zoomText.Text);
                    Assert.Equal(expectedManualW, canvasImg.Width, 1);
                    Assert.Equal(expectedManualH, canvasImg.Height, 1);
                    Assert.Equal(ScrollBarVisibility.Auto, scrollViewer.HorizontalScrollBarVisibility);
                    Assert.Equal(ScrollBarVisibility.Auto, scrollViewer.VerticalScrollBarVisibility);
                    Assert.True(scrollViewer.ExtentWidth >= canvasImg.Width);
                    Assert.True(scrollViewer.ExtentHeight >= canvasImg.Height);
                    Assert.True(Math.Abs(window.TopRulerSpanWidthForTest - canvasImg.Width) <= 1.0);
                    Assert.True(Math.Abs(window.LeftRulerSpanHeightForTest - canvasImg.Height) <= 1.0);
                    AssertDesignCoordsUnchanged();

                    zoomFitBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    DrainBackground();
                    root.UpdateLayout();
                    AssertFitMatchesCurrentViewport("FitRestored@1120x680");

                    LayoutAt(1500, 880);
                    AssertFitMatchesCurrentViewport("AutoFollow@1500x880");

                    // 4) Small viewport hitting MinCanvasZoom (25%) floor with scrollbars visible must converge in bounded steps with zero post-settle oscillation
                    var largeTplPath = Path.Combine(dir, "fit_min_zoom_scrollbar.albl");
                    var largeTpl = new LabelTemplate
                    {
                        Name = "T24_RC6_MinZoomFloor",
                        Page = new PageSetup { LabelWidthMm = 360, LabelHeightMm = 240, Columns = 1 },
                        CalibrationOffset = new PrintOffset(),
                        Fields = new List<TemplateField>(),
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_large_text",
                                XMm = 12,
                                YMm = 12,
                                WidthMm = 80,
                                HeightMm = 20,
                                FontSizePt = 14,
                                Segments = new() { DataSegment.Fixed("MIN-ZOOM-FLOOR") }
                            }
                        }
                    };
                    var largeLoaded = new LoadedTemplate
                    {
                        Manifest = new TemplateManifest { TemplateId = largeTpl.TemplateId },
                        Template = largeTpl,
                        RuntimeState = new TemplateRuntimeState()
                    };
                    repo.SaveTemplateAsync(largeTplPath, largeLoaded).GetAwaiter().GetResult();
                    Assert.True(window.OpenTemplateFileAsync(largeTplPath).GetAwaiter().GetResult());
                    Assert.Null(window.CanvasZoomFactorForTest);

                    var minZoomPassesBefore = window.CanvasZoomLayoutPassCountForTest;
                    LayoutAt(620, 420);
                    var minZoomPassDelta = window.CanvasZoomLayoutPassCountForTest - minZoomPassesBefore;
                    Assert.True(minZoomPassDelta > 0 && minZoomPassDelta <= 6, $"Expected bounded layout passes at MinCanvasZoom floor, got {minZoomPassDelta}.");
                    Assert.Equal("适应", zoomText.Text);
                    Assert.Null(window.CanvasZoomFactorForTest);
                    var expectedFloorW = Math.Round(360.0 * (96.0 / 25.4) * 0.25, 1);
                    Assert.Equal(expectedFloorW, canvasImg.Width, 1);
                    Assert.True(
                        canvasImg.Width + 48.0 > scrollViewer.ActualWidth ||
                        canvasImg.Height + 48.0 > scrollViewer.ActualHeight,
                        $"Expected MinCanvasZoom floor to exceed viewport so scrollbars engage (canvas={canvasImg.Width:F1}x{canvasImg.Height:F1}, sv={scrollViewer.ActualWidth:F1}x{scrollViewer.ActualHeight:F1}).");
                    Assert.True(
                        scrollViewer.ComputedHorizontalScrollBarVisibility == Visibility.Visible ||
                        scrollViewer.ComputedVerticalScrollBarVisibility == Visibility.Visible,
                        "Expected at least one scrollbar visible when MinCanvasZoom floor exceeds small viewport.");

                    var settledPasses = window.CanvasZoomLayoutPassCountForTest;
                    var settledRenders = window.LivePreviewRenderCountForTest;
                    DrainBackground();
                    root.UpdateLayout();
                    DrainBackground();
                    Assert.Equal(settledPasses, window.CanvasZoomLayoutPassCountForTest);
                    Assert.Equal(settledRenders, window.LivePreviewRenderCountForTest);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_UI_16a_FixedZoomExceedingShrunkViewport_AutoResetsToFit_WhilePreservingNonOverflowAndExpand()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(dir, "shrink_overflow_auto_fit.albl");
                    var tpl = new LabelTemplate
                    {
                        Name = "T24_RC6_ShrinkOverflow",
                        Page = new PageSetup { LabelWidthMm = 80.01, LabelHeightMm = 50.01, Columns = 1 },
                        CalibrationOffset = new PrintOffset(),
                        Fields = new List<TemplateField>(),
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_text",
                                XMm = 8,
                                YMm = 6,
                                WidthMm = 32,
                                HeightMm = 10,
                                FontSizePt = 11,
                                Segments = new() { DataSegment.Fixed("SHRINK-AUTO-FIT") }
                            }
                        }
                    };
                    var loaded = new LoadedTemplate
                    {
                        Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                        Template = tpl,
                        RuntimeState = new TemplateRuntimeState()
                    };
                    repo.SaveTemplateAsync(tplPath, loaded).GetAwaiter().GetResult();

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg_shrink_fit.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 23, 9, 15, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    window.SelectElementsForTest(new[] { 0 });
                    RequireControl<CheckBox>(window, "ShowGridCheck").IsChecked = true;

                    var root = (FrameworkElement)window.Content;
                    if (!root.Resources.MergedDictionaries.Contains(window.Resources))
                    {
                        root.Resources.MergedDictionaries.Add(window.Resources);
                    }

                    var scrollViewer = RequireControl<ScrollViewer>(window, "DesignerCanvasScrollViewer");
                    var canvasImg = RequireControl<Image>(window, "DesignerCanvasImage");
                    var zoomText = RequireControl<TextBlock>(window, "CanvasZoomPercentText");

                    void DrainBackground()
                    {
                        var frame = new DispatcherFrame();
                        Dispatcher.CurrentDispatcher.BeginInvoke(
                            DispatcherPriority.Background,
                            new DispatcherOperationCallback(_ =>
                            {
                                frame.Continue = false;
                                return null;
                            }),
                            null);
                        Dispatcher.PushFrame(frame);
                    }

                    void LayoutAt(double w, double h)
                    {
                        root.Measure(new Size(w, h));
                        root.Arrange(new Rect(0, 0, w, h));
                        root.UpdateLayout();
                        DrainBackground();
                        root.UpdateLayout();
                    }

                    // 1) User zooms to 400% in a large viewport, then shrinks the window -> must auto-reset to Fit without clipping
                    LayoutAt(1800, 1000);
                    window.SetCanvasZoomForTest(4.0);
                    DrainBackground();
                    root.UpdateLayout();
                    Assert.Equal(4.0, window.CanvasZoomFactorForTest);
                    Assert.Equal("400%", zoomText.Text);

                    LayoutAt(1120, 680);
                    Assert.Null(window.CanvasZoomFactorForTest);
                    Assert.Equal("适应", zoomText.Text);
                    var outerW1120 = scrollViewer.ActualWidth
                        - scrollViewer.BorderThickness.Left - scrollViewer.BorderThickness.Right
                        - scrollViewer.Padding.Left - scrollViewer.Padding.Right;
                    var outerH680 = scrollViewer.ActualHeight
                        - scrollViewer.BorderThickness.Top - scrollViewer.BorderThickness.Bottom
                        - scrollViewer.Padding.Top - scrollViewer.Padding.Bottom;
                    var (fitW1120, fitH680, _) = MainWindow.ComputeFitCanvasSize(outerW1120, outerH680, 80.01, 50.01);
                    Assert.True(Math.Abs(canvasImg.Width - fitW1120) <= 1.0);
                    Assert.True(Math.Abs(canvasImg.Height - fitH680) <= 1.0);
                    Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedHorizontalScrollBarVisibility);
                    Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedVerticalScrollBarVisibility);
                    Assert.True(Math.Abs(window.TopRulerSpanWidthForTest - canvasImg.Width) <= 1.0);
                    Assert.True(Math.Abs(window.LeftRulerSpanHeightForTest - canvasImg.Height) <= 1.0);

                    // 2) Manual 400% zoom at current fixed window size must stay 400% (no false reset), and expanding window also preserves 400%
                    window.SetCanvasZoomForTest(4.0);
                    DrainBackground();
                    root.UpdateLayout();
                    Assert.Equal(4.0, window.CanvasZoomFactorForTest);
                    Assert.Equal("400%", zoomText.Text);

                    LayoutAt(1600, 900);
                    Assert.Equal(4.0, window.CanvasZoomFactorForTest);
                    Assert.Equal("400%", zoomText.Text);

                    // 3) Manual 150% fits inside 1120x680 -> preserved on shrink to 1120x680, then auto-resets to Fit on further shrink to 800x500 where it overflows
                    window.SetCanvasZoomForTest(1.5);
                    DrainBackground();
                    root.UpdateLayout();
                    Assert.Equal(1.5, window.CanvasZoomFactorForTest);

                    LayoutAt(1120, 680);
                    Assert.Equal(1.5, window.CanvasZoomFactorForTest);
                    Assert.Equal("150%", zoomText.Text);

                    LayoutAt(800, 500);
                    Assert.Null(window.CanvasZoomFactorForTest);
                    Assert.Equal("适应", zoomText.Text);
                    Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedHorizontalScrollBarVisibility);
                    Assert.NotEqual(Visibility.Visible, scrollViewer.ComputedVerticalScrollBarVisibility);

                    // 4) Minimized window state must not clear user's fixed zoom factor
                    LayoutAt(1600, 900);
                    window.SetCanvasZoomForTest(4.0);
                    DrainBackground();
                    root.UpdateLayout();
                    Assert.Equal(4.0, window.CanvasZoomFactorForTest);

                    window.WindowState = WindowState.Minimized;
                    LayoutAt(800, 500);
                    Assert.Equal(4.0, window.CanvasZoomFactorForTest);
                    Assert.Equal("400%", zoomText.Text);
                    window.WindowState = WindowState.Normal;

                    // Design coordinates remain untouched throughout
                    var el = window.CurrentTemplateForTest!.Elements[0];
                    Assert.Equal(8, el.XMm, 4);
                    Assert.Equal(6, el.YMm, 4);
                    Assert.Equal(32, el.WidthMm, 4);
                    Assert.Equal(10, el.HeightMm, 4);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void DesignerLivePreview_DoesNotFreezeOnInvalidSiblingElement_NewlyAddedTextAndBarcodeRender_WhileStrictPrintRemainsFailClosed()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(dir, "preview_resilience.albl");
                    var tpl = new LabelTemplate
                    {
                        Name = "PreviewResilience",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField { Id = "f_empty", DisplayName = "EMPTY", SourceType = FieldSourceType.ManualInput }
                        },
                        Elements = new List<LabelElement>
                        {
                            // Sibling barcode bound to an empty field (previously threw BarcodeDataInvalid and froze canvas)
                            new BarcodeElement
                            {
                                XMm = 42,
                                YMm = 4,
                                WidthMm = 30,
                                HeightMm = 10,
                                Symbology = BarcodeSymbology.Code128,
                                Segments = new List<DataSegment> { DataSegment.Field("f_empty") }
                            },
                            // Sibling text with Number DataType on non-numeric value (previously threw DataTypeMismatch in strict Expand)
                            new TextElement
                            {
                                XMm = 42,
                                YMm = 16,
                                WidthMm = 30,
                                HeightMm = 5,
                                FontFamily = "Arial",
                                FontSizePt = 9,
                                Segments = new List<DataSegment>
                                {
                                    new DataSegment
                                    {
                                        IsFieldReference = false,
                                        Value = "NOT_A_NUMBER",
                                        DataType = new SegmentDataType { ValueType = SegmentValueType.Number }
                                    }
                                }
                            }
                        }
                    };
                    var loaded = new LoadedTemplate
                    {
                        Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                        Template = tpl,
                        RuntimeState = new TemplateRuntimeState()
                    };
                    repo.SaveTemplateAsync(tplPath, loaded).GetAwaiter().GetResult();

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg_preview_resilience.json")),
                        backend: new FakePrintBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 15, 9, 30, 0)),
                        suppressModalDialogs: true);
                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    var canvasImg = RequireControl<System.Windows.Controls.Image>(window, "DesignerCanvasImage");

                    // 1) Add new text -> click canvas to place -> move into empty white region -> must render dark pixels on canvas
                    var addTextBtn = RequireControl<Button>(window, "AddTextElementBtn");
                    addTextBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.True(window.HandleCanvasMouseDownForTest(new CanvasPoint(30, 30), new CanvasSize(400, 250), isCtrlPressed: false));
                    var addedText = Assert.IsType<TextElement>(window.CurrentTemplateForTest!.Elements[^1]);
                    addedText.XMm = 6;
                    addedText.YMm = 6;
                    addedText.Segments[0].Value = "abc";

                    // 2) Add new 1D barcode -> click canvas to place -> must also update canvas and render dark pixels
                    var beforeBcSrc = canvasImg.Source;
                    var addBcBtn = RequireControl<Button>(window, "AddBarcode1DElementBtn");
                    addBcBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.True(window.HandleCanvasMouseDownForTest(new CanvasPoint(25, 90), new CanvasSize(400, 250), isCtrlPressed: false));
                    var addedBc = Assert.IsType<BarcodeElement>(window.CurrentTemplateForTest!.Elements[^1]);
                    Assert.NotSame(beforeBcSrc, canvasImg.Source);

                    var bs = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(canvasImg.Source);
                    int CountDarkPixels(LabelElement el)
                    {
                        var stride = bs.PixelWidth * 4;
                        var buf = new byte[stride * bs.PixelHeight];
                        bs.CopyPixels(buf, stride, 0);
                        var sx = bs.PixelWidth / window.CurrentTemplateForTest!.Page.LabelWidthMm;
                        var sy = bs.PixelHeight / window.CurrentTemplateForTest!.Page.LabelHeightMm;
                        var x0 = Math.Max(0, (int)(el.XMm * sx));
                        var x1 = Math.Min(bs.PixelWidth, (int)((el.XMm + el.WidthMm) * sx));
                        var y0 = Math.Max(0, (int)(el.YMm * sy));
                        var y1 = Math.Min(bs.PixelHeight, (int)((el.YMm + el.HeightMm) * sy));
                        var count = 0;
                        for (var y = y0; y < y1; y++)
                            for (var x = x0; x < x1; x++)
                                if (buf[(y * stride) + (x * 4)] < 200) count++;
                        return count;
                    }

                    Assert.True(CountDarkPixels(addedText) > 50, "Newly added TextElement should render visible dark pixels even when sibling elements have invalid preview data.");
                    Assert.True(CountDarkPixels(addedBc) > 500, "Newly added BarcodeElement should render visible dark pixels even when sibling elements have invalid preview data.");

                    // 3) Strict print expansion & strict 1bpp rendering remain fail-closed
                    var expander = new BatchDataExpander();
                    var strictPlan = new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 };
                    Assert.Throws<LabelCraft.Core.Errors.LabelCraftException>(() =>
                        expander.Expand(window.CurrentTemplateForTest!, window.CurrentLoaded!.RuntimeState, strictPlan, SystemClock.Instance).First());

                    var lenientPlan = new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1, LenientElementResolution = true };
                    var expandedLenient = expander.Expand(window.CurrentTemplateForTest!, window.CurrentLoaded!.RuntimeState, lenientPlan, SystemClock.Instance).First();
                    var renderer = new SkiaLabelRenderer();
                    Assert.Throws<LabelCraft.Core.Errors.LabelCraftException>(() =>
                        renderer.RenderLabel(window.CurrentTemplateForTest!, expandedLenient, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }));
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_UI_39_AboutVersionDialog_BindsSnapshot_UsesSchemeA_CopiesAndCloses()
        {
            RunOnSta(() =>
            {
                var snapshot = AppVersionInfo.GetSnapshot(
                    typeof(MainWindow).Assembly,
                    new[]
                    {
                        typeof(AppVersionInfo).Assembly,
                        typeof(SkiaLabelRenderer).Assembly,
                        typeof(LabelCraft.Printing.PrintPipeline).Assembly
                    });

                string? copiedText = null;
                var dialog = new LabelCraft.Desktop.Views.AboutVersionDialog(snapshot, text => copiedText = text);
                try
                {
                    Assert.Equal(WindowStartupLocation.CenterOwner, dialog.WindowStartupLocation);
                    var bgBrush = Assert.IsType<System.Windows.Media.SolidColorBrush>(dialog.Background);
                    Assert.Equal("#EFF2F6", $"#{bgBrush.Color.R:X2}{bgBrush.Color.G:X2}{bgBrush.Color.B:X2}");
                    Assert.Equal(snapshot.ProductName, RequireControl<TextBlock>(dialog, "ProductNameText").Text);
                    Assert.Equal(snapshot.ShortTag, RequireControl<TextBlock>(dialog, "MainVersionText").Text);
                    Assert.StartsWith("0.", snapshot.ShortTag, StringComparison.Ordinal);
                    Assert.False(snapshot.ShortTag.StartsWith("v", StringComparison.OrdinalIgnoreCase));
                    Assert.Equal(snapshot.FileVersion, RequireControl<TextBlock>(dialog, "FileVersionText").Text);
                    Assert.Equal($".albl Schema v{snapshot.TemplateSchemaVersion}", RequireControl<TextBlock>(dialog, "SchemaVersionText").Text);
                    Assert.Equal($"{snapshot.FrameworkDescription} ({snapshot.ProcessArchitecture})", RequireControl<TextBlock>(dialog, "RuntimeText").Text);
                    Assert.Equal(snapshot.OsDescription, RequireControl<TextBlock>(dialog, "OsText").Text);

                    var componentsList = RequireControl<ItemsControl>(dialog, "ComponentsList");
                    Assert.Same(snapshot.Components, componentsList.ItemsSource);
                    Assert.True(snapshot.Components.Count >= 4);

                    var copyBtn = RequireControl<Button>(dialog, "CopyVersionBtn");
                    var copyStatus = RequireControl<TextBlock>(dialog, "CopyStatusText");
                    copyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(snapshot.ToClipboardSummary(), copiedText);
                    Assert.Equal("已复制版本信息到剪贴板", copyStatus.Text);

                    var closeBtn = RequireControl<Button>(dialog, "CloseVersionBtn");
                    Assert.True(closeBtn.IsDefault);
                    Assert.True(closeBtn.IsCancel);
                    var closed = false;
                    dialog.Closed += (_, _) => closed = true;
                    closeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.True(closed);
                }
                finally
                {
                    dialog.Close();
                }

                // Failure path: clipboard exception shows failure feedback without crashing
                var failingDialog = new LabelCraft.Desktop.Views.AboutVersionDialog(snapshot, _ => throw new InvalidOperationException("clipboard busy"));
                try
                {
                    var copyBtn = RequireControl<Button>(failingDialog, "CopyVersionBtn");
                    var copyStatus = RequireControl<TextBlock>(failingDialog, "CopyStatusText");
                    copyBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal("复制失败，请重试", copyStatus.Text);
                }
                finally
                {
                    failingDialog.Close();
                }
            });
        }

        [Fact]
        public void TC_UI_40_StatusBarVersionButton_VisibleInDualModes_AndUnclippedAtMinWidth()
        {
            RunOnSta(() =>
            {
                var window = new MainWindow(
                    installedPrintersProvider: () => new[] { "Zebra" },
                    logger: new FakeDiagnosticLogger(),
                    suppressModalDialogs: true);
                try
                {
                    var snapshot = window.VersionSnapshotForTest;
                    var versionBtn = RequireControl<Button>(window, "VersionStatusBtn");
                    var statusText = RequireControl<TextBlock>(window, "StatusBarText");
                    var shortcutText = RequireControl<TextBlock>(window, "StatusShortcutHintText");

                    Assert.Equal(snapshot.ShortTag, versionBtn.Content);
                    Assert.StartsWith("0.", snapshot.ShortTag, StringComparison.Ordinal);
                    Assert.False(snapshot.ShortTag.StartsWith("v", StringComparison.OrdinalIgnoreCase));
                    Assert.Contains(snapshot.ShortTag, versionBtn.ToolTip?.ToString() ?? string.Empty);
                    Assert.Equal(Visibility.Visible, versionBtn.Visibility);
                    Assert.True(versionBtn.IsEnabled);
                    Assert.True(versionBtn.IsHitTestVisible);
                    Assert.DoesNotContain(snapshot.ShortTag, window.Title);
                    Assert.Null(window.FindName("AppVersionLogoBtn"));

                    // Click in suppressed modal test mode must not throw or block
                    versionBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

                    // R1-01: Verify clicking VersionStatusBtn actually constructs AboutVersionDialog with snapshot & intended Owner in both modes
                    var openedDialogs = new List<LabelCraft.Desktop.Views.AboutVersionDialog>();
                    window.ShowAboutVersionDialogOverride = (dlg, owner) =>
                    {
                        openedDialogs.Add(dlg);
                        Assert.Same(window, owner);
                        Assert.Equal(WindowStartupLocation.CenterOwner, dlg.WindowStartupLocation);
                        Assert.Equal(snapshot.ShortTag, RequireControl<TextBlock>(dlg, "MainVersionText").Text);
                        Assert.Equal(snapshot.FileVersion, RequireControl<TextBlock>(dlg, "FileVersionText").Text);
                        Assert.Equal($".albl Schema v{snapshot.TemplateSchemaVersion}", RequireControl<TextBlock>(dlg, "SchemaVersionText").Text);
                        dlg.Close();
                    };

                    versionBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Single(openedDialogs);

                    // Daily print mode keeps version button visible, clickable, and opens AboutVersionDialog
                    window.SetDesignMode(false);
                    Assert.Equal(Visibility.Visible, versionBtn.Visibility);
                    Assert.True(versionBtn.IsEnabled);
                    Assert.Equal(snapshot.ShortTag, versionBtn.Content);
                    Assert.DoesNotContain(snapshot.ShortTag, window.Title);
                    versionBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(2, openedDialogs.Count);
                    window.ShowAboutVersionDialogOverride = null;

                    // Measure & arrange at minimum 1120px width with a very long status message
                    window.SetDesignMode(true);
                    statusText.Text = "正在验证超长状态栏提示文案用于测试 1120px 最小窗宽下右侧版本号按钮不会被挤压截断或与快捷键提示发生重叠 — " + new string('测', 48);
                    var layoutRoot = Assert.IsType<Grid>(window.Content);
                    layoutRoot.Measure(new System.Windows.Size(1120, 720));
                    layoutRoot.Arrange(new Rect(0, 0, 1120, 720));
                    layoutRoot.UpdateLayout();

                    Assert.True(versionBtn.ActualWidth >= 40, $"Expected unclipped VersionStatusBtn width >= 40, actual {versionBtn.ActualWidth:0.##}");
                    Assert.True(versionBtn.ActualWidth >= versionBtn.DesiredSize.Width - 0.5,
                        $"VersionStatusBtn was clipped: ActualWidth={versionBtn.ActualWidth:0.##}, DesiredWidth={versionBtn.DesiredSize.Width:0.##}");

                    var btnTopLeft = versionBtn.TranslatePoint(new System.Windows.Point(0, 0), layoutRoot);
                    var btnRight = btnTopLeft.X + versionBtn.ActualWidth;
                    Assert.True(btnRight <= 1120.5, $"VersionStatusBtn overflows 1120px right edge: {btnRight:0.##}");

                    var shortcutTopLeft = shortcutText.TranslatePoint(new System.Windows.Point(0, 0), layoutRoot);
                    var shortcutRight = shortcutTopLeft.X + shortcutText.ActualWidth;
                    Assert.True(shortcutRight <= btnTopLeft.X + 0.5,
                        $"StatusShortcutHintText ({shortcutRight:0.##}) overlaps VersionStatusBtn ({btnTopLeft.X:0.##})");
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [Fact]
        public void ArrowKeyNudge_TC_UI_54_FourDirectionsTwoStepsMultiSelectInspectorAndUndoRedo()
        {
            RunOnSta(() =>
            {
                var window = new MainWindow(
                    installedPrintersProvider: () => new[] { "Zebra" },
                    logger: new FakeDiagnosticLogger(),
                    suppressModalDialogs: true);
                try
                {
                    var tpl = new LabelTemplate
                    {
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        CalibrationOffset = new PrintOffset(),
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "t1", Name = "文本 1", XMm = 10, YMm = 12, WidthMm = 20, HeightMm = 8,
                                Segments = new List<DataSegment> { DataSegment.Fixed("A") }
                            },
                            new TextElement
                            {
                                Id = "t2", Name = "文本 2", XMm = 35, YMm = 20, WidthMm = 20, HeightMm = 8,
                                Segments = new List<DataSegment> { DataSegment.Fixed("B") }
                            }
                        }
                    };

                    window.LoadTemplateForTest(new LoadedTemplate
                    {
                        Template = tpl,
                        RuntimeState = new TemplateRuntimeState()
                    });
                    window.SetDesignMode(true);
                    window.SelectElementsForTest(new[] { 0 });

                    var canvasSurface = RequireControl<Grid>(window, "DesignerCanvasSurface");
                    var scrollViewer = RequireControl<ScrollViewer>(window, "DesignerCanvasScrollViewer");
                    var toolbarBtn = RequireControl<Button>(window, "QuickRotate90Btn");
                    var propX = RequireControl<TextBox>(window, "PropXBox");
                    var propY = RequireControl<TextBox>(window, "PropYBox");
                    var statusText = RequireControl<TextBlock>(window, "StatusBarText");

                    // Default arrow keys = 1.0 mm across canvas, scrollviewer, and regular toolbar button focus
                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, canvasSurface, canvasSurface));
                    Assert.Equal(11.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal(12.0, window.CurrentTemplateForTest!.Elements[0].YMm, 2);
                    Assert.Equal("11", propX.Text);
                    Assert.Contains("+1", statusText.Text);

                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, scrollViewer, scrollViewer));
                    Assert.Equal(11.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal(13.0, window.CurrentTemplateForTest!.Elements[0].YMm, 2);
                    Assert.Equal("13", propY.Text);

                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Left, ModifierKeys.None, toolbarBtn, toolbarBtn));
                    Assert.Equal(10.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);

                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Up, ModifierKeys.None, canvasSurface, canvasSurface));
                    Assert.Equal(12.0, window.CurrentTemplateForTest!.Elements[0].YMm, 2);

                    // Shift+Arrow = 0.1 mm precision nudge in all 4 directions
                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.Shift, canvasSurface, canvasSurface));
                    Assert.Equal(10.1, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal("10.1", propX.Text);
                    Assert.Contains("+0.1", statusText.Text);

                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.Shift, canvasSurface, canvasSurface));
                    Assert.Equal(12.1, window.CurrentTemplateForTest!.Elements[0].YMm, 2);
                    Assert.Equal("12.1", propY.Text);

                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Left, ModifierKeys.Shift, canvasSurface, canvasSurface));
                    Assert.Equal(10.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);

                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Up, ModifierKeys.Shift, canvasSurface, canvasSurface));
                    Assert.Equal(12.0, window.CurrentTemplateForTest!.Elements[0].YMm, 2);

                    // Bubble KeyDown path must NOT double-trigger arrow nudge
                    Assert.False(window.DispatchWindowShortcutForTest(Key.Right, ModifierKeys.None));
                    Assert.False(window.DispatchWindowShortcutForTest(Key.Down, ModifierKeys.Shift));
                    Assert.Equal(10.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal(12.0, window.CurrentTemplateForTest!.Elements[0].YMm, 2);

                    // Real XAML PreviewKeyDown wiring verification via UIElement.PreviewKeyDownEvent
                    var dummySource = new TestPresentationSource(window);
                    var previewArgs = new KeyEventArgs(Keyboard.PrimaryDevice, dummySource, 0, Key.Right)
                    {
                        RoutedEvent = UIElement.PreviewKeyDownEvent,
                        Source = canvasSurface
                    };
                    window.RaiseEvent(previewArgs);
                    Assert.True(previewArgs.Handled);
                    Assert.Equal(11.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    window.UndoForTest();
                    Assert.Equal(10.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);

                    // Multi-select nudge moves all selected elements together and supports Undo/Redo
                    window.SelectElementsForTest(new[] { 0, 1 });
                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, canvasSurface, canvasSurface));
                    Assert.Equal(11.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal(36.0, window.CurrentTemplateForTest!.Elements[1].XMm, 2);

                    Assert.True(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.Shift, canvasSurface, canvasSurface));
                    Assert.Equal(12.1, window.CurrentTemplateForTest!.Elements[0].YMm, 2);
                    Assert.Equal(20.1, window.CurrentTemplateForTest!.Elements[1].YMm, 2);

                    window.UndoForTest();
                    Assert.Equal(12.0, window.CurrentTemplateForTest!.Elements[0].YMm, 2);
                    Assert.Equal(20.0, window.CurrentTemplateForTest!.Elements[1].YMm, 2);

                    window.UndoForTest();
                    Assert.Equal(10.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal(35.0, window.CurrentTemplateForTest!.Elements[1].XMm, 2);

                    window.RedoForTest();
                    Assert.Equal(11.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal(36.0, window.CurrentTemplateForTest!.Elements[1].XMm, 2);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        [Fact]
        public void ArrowKeyNudge_TC_UI_55_ExcludesTreeInputsPopupsInteractionsDailyModeAndOtherModifiers()
        {
            RunOnSta(() =>
            {
                var window = new MainWindow(
                    installedPrintersProvider: () => new[] { "Zebra" },
                    logger: new FakeDiagnosticLogger(),
                    suppressModalDialogs: true);
                try
                {
                    var tpl = new LabelTemplate
                    {
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        CalibrationOffset = new PrintOffset(),
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "t1", Name = "文本 1", XMm = 15, YMm = 18, WidthMm = 20, HeightMm = 8,
                                Segments = new List<DataSegment> { DataSegment.Fixed("A") }
                            },
                            new TextElement
                            {
                                Id = "t2", Name = "文本 2", XMm = 40, YMm = 24, WidthMm = 20, HeightMm = 8,
                                Segments = new List<DataSegment> { DataSegment.Fixed("B") }
                            }
                        }
                    };

                    window.LoadTemplateForTest(new LoadedTemplate
                    {
                        Template = tpl,
                        RuntimeState = new TemplateRuntimeState()
                    });
                    window.SetDesignMode(true);
                    window.SelectElementsForTest(new[] { 0 });

                    var canvasSurface = RequireControl<Grid>(window, "DesignerCanvasSurface");
                    var treeList = RequireControl<ListBox>(window, "ElementsTreeList");
                    var dataSourcesList = RequireControl<ListBox>(window, "DataSourcesList");
                    var propSegmentsList = RequireControl<ListBox>(window, "PropSegmentsList");
                    var propX = RequireControl<TextBox>(window, "PropXBox");
                    var inlineEditor = RequireControl<TextBox>(window, "InlineCanvasTextEditor");
                    var aiPrompt = RequireControl<TextBox>(window, "AiPromptInputBox");
                    var fontCombo = RequireControl<ComboBox>(window, "QuickFontFamilyCombo");
                    var fileMenuPopup = RequireControl<Popup>(window, "FileMenuPopup");
                    var shapePickerPopup = RequireControl<Popup>(window, "ShapePickerPopup");
                    var canvasContextMenu = RequireControl<ContextMenu>(window, "CanvasContextMenu");
                    var treeContextMenu = RequireControl<ContextMenu>(window, "ElementsTreeContextMenu");

                    // 1. ElementsTreeList (and its child ListBoxItem/inner node), DataSourcesList & PropSegmentsList preserve native arrow navigation
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, treeList, treeList));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Up, ModifierKeys.Shift, treeList, treeList));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, treeList, treeList));
                    var treeChildText = new TextBlock { Text = "文本 1" };
                    var treeChildItem = new ListBoxItem { Content = treeChildText };
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, treeChildItem, treeChildText));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, dataSourcesList, dataSourcesList));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Up, ModifierKeys.None, propSegmentsList, propSegmentsList));

                    // Real PreviewKeyDown routed event on ElementsTreeList / DataSourcesList must remain unhandled
                    var dummySource = new TestPresentationSource(window);
                    var treePreviewArgs = new KeyEventArgs(Keyboard.PrimaryDevice, dummySource, 0, Key.Down)
                    {
                        RoutedEvent = UIElement.PreviewKeyDownEvent,
                        Source = treeList
                    };
                    window.RaiseEvent(treePreviewArgs);
                    Assert.False(treePreviewArgs.Handled);

                    var dsPreviewArgs = new KeyEventArgs(Keyboard.PrimaryDevice, dummySource, 0, Key.Down)
                    {
                        RoutedEvent = UIElement.PreviewKeyDownEvent,
                        Source = dataSourcesList
                    };
                    window.RaiseEvent(dsPreviewArgs);
                    Assert.False(dsPreviewArgs.Handled);

                    // 2. Text inputs, PasswordBox, ComboBox (including open dropdown & Mouse.Captured while focus stays on canvas), Slider are excluded
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, propX, propX));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Left, ModifierKeys.Shift, inlineEditor, inlineEditor));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Up, ModifierKeys.None, aiPrompt, aiPrompt));
                    var passwordBox = new PasswordBox();
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, passwordBox, passwordBox));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, fontCombo, fontCombo));
                    var comboItem = new ComboBoxItem();
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Up, ModifierKeys.None, comboItem, comboItem));
                    // R1-03: Mouse captured by ComboBox while keyboard focus remains on canvas
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, canvasSurface, canvasSurface, mouseCaptured: fontCombo));
                    var slider = new Slider();
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, slider, slider));

                    // 3. Main window FileMenuPopup open state (even when focus stays on canvas), open detached Popup (real PopupRoot tree), and ContextMenus/MenuItems are excluded
                    var fileMenuBtn = RequireControl<Button>(window, "FileMenuBtn");
                    fileMenuBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    try
                    {
                        Assert.True(window.IsFileMenuOpenForTest);
                        Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, canvasSurface, canvasSurface));
                    }
                    finally
                    {
                        window.DispatchWindowShortcutForTest(Key.Escape, ModifierKeys.None);
                        Assert.False(window.IsFileMenuOpenForTest);
                    }

                    var popupChildBtn = new Button { Content = "PopupItem" };
                    var detachedPopup = new Popup { Child = popupChildBtn, StaysOpen = true };
                    detachedPopup.IsOpen = true;
                    try
                    {
                        Assert.True(detachedPopup.IsOpen);
                        Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, popupChildBtn, popupChildBtn));
                    }
                    finally
                    {
                        detachedPopup.IsOpen = false;
                    }

                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, shapePickerPopup, shapePickerPopup));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, canvasContextMenu, canvasContextMenu));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, treeContextMenu, treeContextMenu));
                    var menuItem = new MenuItem { Header = "Action" };
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.None, menuItem, menuItem));

                    // 4. Active canvas interactions (drag/resize, drag-draw, measure tool) are excluded
                    var surfaceSize = new CanvasSize(800, 500);
                    // 4a. Drag interaction active (_canvasInteraction.IsInteracting)
                    Assert.True(window.HandleCanvasLeftClickForTest(new CanvasPoint(200, 210), surfaceSize, clickCount: 1, isCtrlPressed: false));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, canvasSurface, canvasSurface));
                    Assert.True(window.HandleWindowEscapeKeyForTest());

                    // 4b. Drag-draw active (_isDragDrawing)
                    window.SelectShapePresetForTest(ShapeLibraryCatalog.Presets[0].Id);
                    Assert.True(window.HandleDragDrawMouseDownForTest(new CanvasPoint(50, 50), surfaceSize));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, canvasSurface, canvasSurface));
                    window.CancelDragDrawForTest(updateStatus: false);
                    window.CancelPendingPlacementForTest();

                    // 4c. Measure tool active (_isMeasureToolActive)
                    window.SetMeasureToolActiveForTest(true);
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, canvasSurface, canvasSurface));
                    window.ExitMeasureToolForTest();

                    // 5. Other modifiers (Ctrl / Alt / Ctrl+Shift) are not hijacked
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.Control, canvasSurface, canvasSurface));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.Alt, canvasSurface, canvasSurface));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Left, ModifierKeys.Control | ModifierKeys.Shift, canvasSurface, canvasSurface));

                    // 6. No selection -> not handled
                    window.SelectElementsForTest(Array.Empty<int>());
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, canvasSurface, canvasSurface));

                    // 7. Daily print read-only mode -> blocked
                    window.SelectElementsForTest(new[] { 0 });
                    window.SetDesignMode(false);
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Right, ModifierKeys.None, canvasSurface, canvasSurface));
                    Assert.False(window.DispatchWindowPreviewArrowKeyForTest(Key.Down, ModifierKeys.Shift, canvasSurface, canvasSurface));

                    // Verify coordinates were never altered by any excluded case
                    Assert.Equal(15.0, window.CurrentTemplateForTest!.Elements[0].XMm, 2);
                    Assert.Equal(18.0, window.CurrentTemplateForTest!.Elements[0].YMm, 2);
                }
                finally
                {
                    window.Close();
                }
            });
        }

        private sealed class TestPresentationSource : PresentationSource
        {
            private System.Windows.Media.Visual? _rootVisual;

            public TestPresentationSource(System.Windows.Media.Visual rootVisual)
            {
                _rootVisual = rootVisual;
            }

            public override System.Windows.Media.Visual? RootVisual
            {
                get => _rootVisual;
                set => _rootVisual = value;
            }

            public override bool IsDisposed => false;

            protected override System.Windows.Media.CompositionTarget? GetCompositionTargetCore() => null;
        }

        private static bool IsLogicalDescendant(DependencyObject child, DependencyObject potentialAncestor)
        {
            var current = LogicalTreeHelper.GetParent(child);
            while (current != null)
            {
                if (ReferenceEquals(current, potentialAncestor))
                {
                    return true;
                }
                current = LogicalTreeHelper.GetParent(current);
            }
            return false;
        }
    }
}
