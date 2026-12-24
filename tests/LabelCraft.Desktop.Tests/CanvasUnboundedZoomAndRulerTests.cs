using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop;
using LabelCraft.Desktop.Services;
using LabelCraft.Rendering;
using Xunit;

namespace LabelCraft.Desktop.Tests;

[Collection("WpfDesktopUi")]
public sealed class CanvasUnboundedZoomAndRulerTests
{
    private static void RunInSta(Action action)
    {
        Exception? caught = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                caught = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (caught != null)
        {
            throw new InvalidOperationException("STA test failed.", caught);
        }
    }

    private static T RequireControl<T>(FrameworkElement root, string name) where T : class
    {
        var found = root.FindName(name) as T;
        Assert.NotNull(found);
        return found!;
    }

    private static void DrainDispatcher(Dispatcher dispatcher)
    {
        dispatcher.Invoke(() => { }, DispatcherPriority.Loaded);
        dispatcher.Invoke(() => { }, DispatcherPriority.Background);
    }

    private static string SaveTempTemplate(string dir, string name, LabelTemplate template)
    {
        var path = Path.Combine(dir, name);
        var repo = new AlblTemplateRepository();
        repo.SaveTemplateAsync(path, new LoadedTemplate { Template = template, RuntimeState = new TemplateRuntimeState() }).GetAwaiter().GetResult();
        return path;
    }

    private static string ComputeSha256(string path)
    {
        using var sha = SHA256.Create();
        return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(path)));
    }

    [Fact]
    public void TC_UI_29_UnboundedCanvasZoom_AdaptiveSteps_MinFloor_SmallLabelFit_AndFiniteGuard()
    {
        RunInSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_T2_14_TC29_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var tpl = new LabelTemplate
                {
                    Name = "SmallLabel",
                    Page = new PageSetup { LabelWidthMm = 20, LabelHeightMm = 10 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "txt1",
                            Name = "文本 1",
                            XMm = 3.5,
                            YMm = 2.0,
                            WidthMm = 12.0,
                            HeightMm = 5.0,
                            Segments = new List<DataSegment> { DataSegment.Fixed("HI") }
                        }
                    }
                };
                var path = SaveTempTemplate(dir, "small.albl", tpl);

                var window = new MainWindow();
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1400, 900));
                root.Arrange(new Rect(0, 0, 1400, 900));
                root.UpdateLayout();

                Assert.True(window.OpenTemplateFileAsync(path).GetAwaiter().GetResult());
                DrainDispatcher(window.Dispatcher);

                var zoomText = RequireControl<TextBlock>(window, "CanvasZoomPercentText");
                var zoomInBtn = RequireControl<Button>(window, "ZoomInBtn");
                var zoomOutBtn = RequireControl<Button>(window, "ZoomOutBtn");
                var zoom100Btn = RequireControl<Button>(window, "Zoom100Btn");
                var canvasImg = RequireControl<Image>(window, "DesignerCanvasImage");

                // 1) Small label Fit mode can exceed 400% (unbounded fit)
                var (fitW, fitH, fitScale) = MainWindow.ComputeFitCanvasSize(1200, 700, 20, 10);
                Assert.True(fitScale > 4.0, $"Expected small label fitScale > 4.0, got {fitScale:F2}");
                Assert.True(double.IsFinite(fitW) && double.IsFinite(fitH));

                // 2) Button + Ctrl+Wheel zoom from 100% past 400% up to >= 1200% with adaptive step growth
                zoom100Btn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(1.0, window.CanvasZoomFactorForTest);
                Assert.Equal("100%", zoomText.Text);

                var steps = new List<double>();
                var prev = 1.0;
                for (var i = 0; i < 16 && prev < 12.0; i++)
                {
                    if (i % 2 == 0)
                    {
                        zoomInBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    }
                    else
                    {
                        Assert.True(window.HandleDesignerCanvasMouseWheelForTest(120, ModifierKeys.Control));
                    }
                    var cur = window.CanvasZoomFactorForTest!.Value;
                    steps.Add(Math.Round(cur - prev, 2));
                    prev = cur;
                }

                Assert.True(prev >= 12.0, $"Expected zoom >= 1200%, got {prev * 100:0}%");
                Assert.True(steps.Max() > steps.Min(), $"Expected larger step at high zoom, got [{string.Join(",", steps)}]");
                Assert.Equal($"{Math.Round(prev * 100):0}%", zoomText.Text);
                Assert.True(double.IsNaN(zoomText.Width), "CanvasZoomPercentText should auto-expand rather than clip at fixed Width.");

                // 3) Non-finite zoom inputs are safely rejected without corrupting canvas size
                var validZoomBefore = window.CanvasZoomFactorForTest!.Value;
                var validWidthBefore = canvasImg.Width;
                window.SetCanvasZoomForTest(double.NaN);
                window.SetCanvasZoomForTest(double.PositiveInfinity);
                window.SetCanvasZoomForTest(double.NegativeInfinity);
                Assert.Equal(validZoomBefore, window.CanvasZoomFactorForTest);
                Assert.Equal(validWidthBefore, canvasImg.Width, 2);

                // 4) Zoom out down to 25% floor and keep clicking -> stays clamped at 25%
                for (var i = 0; i < 40; i++)
                {
                    zoomOutBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                }
                Assert.Equal(0.25, window.CanvasZoomFactorForTest);
                Assert.Equal("25%", zoomText.Text);
                zoomOutBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(0.25, window.CanvasZoomFactorForTest);

                // 5) Design coordinates remain untouched
                var el = window.CurrentTemplateForTest!.Elements[0];
                Assert.Equal(3.5, el.XMm, 4);
                Assert.Equal(2.0, el.YMm, 4);
                Assert.Equal(12.0, el.WidthMm, 4);
                Assert.Equal(5.0, el.HeightMm, 4);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void TC_UI_30_HighZoomRulerVisibleRangeCulling_FineSubMmTicks_AndPreviewPixelCap()
    {
        RunInSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_T2_14_TC30_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var tpl = new LabelTemplate
                {
                    Name = "LargeLabel",
                    Page = new PageSetup { LabelWidthMm = 200, LabelHeightMm = 120 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1",
                            Name = "文本 1",
                            XMm = 10,
                            YMm = 10,
                            WidthMm = 60,
                            HeightMm = 15,
                            Segments = new List<DataSegment> { DataSegment.Fixed("HIGH ZOOM") }
                        }
                    }
                };
                var path = SaveTempTemplate(dir, "large.albl", tpl);

                var window = new MainWindow();
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1280, 760));
                root.Arrange(new Rect(0, 0, 1280, 760));
                root.UpdateLayout();

                Assert.True(window.OpenTemplateFileAsync(path).GetAwaiter().GetResult());
                DrainDispatcher(window.Dispatcher);

                // Zoom to 2000% on a 200x120mm label (~75.6 px/mm -> 0.1 mm sub-ticks)
                window.SetCanvasZoomForTest(20.0);
                root.UpdateLayout();
                DrainDispatcher(window.Dispatcher);

                Assert.Equal(20.0, window.CanvasZoomFactorForTest);
                Assert.Equal(0.1, window.TopRulerMinorStepMmForTest, 4);
                Assert.True(window.TopRulerTickCountForTest > 0 && window.TopRulerTickCountForTest < 300,
                    $"Expected visible-range culled tick count (<300 instead of 2000+), got {window.TopRulerTickCountForTest}");

                // Direct pure-math check on scrolled visible range
                var scrolledTicks = CanvasMeasurementRulerService.ComputeVisibleRulerTicks(
                    originPx: -4000.0,
                    surfaceSpanPx: 200.0 * (96.0 / 25.4) * 20.0,
                    lengthMm: 200.0,
                    viewportSpanPx: 900.0);
                Assert.Equal(0.1, scrolledTicks.MinorStepMm, 4);
                Assert.True(scrolledTicks.Ticks.Count > 20 && scrolledTicks.Ticks.Count < 250);
                Assert.All(scrolledTicks.Ticks, t => Assert.InRange(t.PixelPosition, -32.5, 932.5));

                // Preview bitmap must stay within 12,000,000 pixels cap
                var canvasImg = RequireControl<Image>(window, "DesignerCanvasImage");
                var bmp = Assert.IsAssignableFrom<BitmapSource>(canvasImg.Source);
                var totalPixels = (long)bmp.PixelWidth * bmp.PixelHeight;
                Assert.True(totalPixels > 0 && totalPixels <= 12_000_000L,
                    $"Expected preview bitmap <= 12M pixels, got {totalPixels:N0} ({bmp.PixelWidth}x{bmp.PixelHeight})");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void TC_UI_31_AutoMarginRuler_SingleAndMultiSelect_UpdatesOnMoveResize_AndHidesWhenOff()
    {
        RunInSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_T2_14_TC31_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var tpl = new LabelTemplate
                {
                    Name = "MarginBoxTest",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                    Elements = new List<LabelElement>
                    {
                        new RectElement
                        {
                            Id = "rect1",
                            Name = "边框 1",
                            XMm = 10,
                            YMm = 8,
                            WidthMm = 20,
                            HeightMm = 12,
                            StrokeThicknessMm = 0.5
                        },
                        new RectElement
                        {
                            Id = "rect2",
                            Name = "边框 2",
                            XMm = 45,
                            YMm = 20,
                            WidthMm = 15,
                            HeightMm = 10,
                            StrokeThicknessMm = 0.5
                        }
                    }
                };
                var path = SaveTempTemplate(dir, "margins.albl", tpl);

                var window = new MainWindow();
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1400, 900));
                root.Arrange(new Rect(0, 0, 1400, 900));
                root.UpdateLayout();

                Assert.True(window.OpenTemplateFileAsync(path).GetAwaiter().GetResult());
                DrainDispatcher(window.Dispatcher);

                var overlay = RequireControl<Canvas>(window, "DesignerMarginRulerOverlay");
                window.SelectElementsForTest(new[] { 0 });
                window.SetShowMarginRulerForTest(true);
                DrainDispatcher(window.Dispatcher);

                Assert.Equal(Visibility.Visible, overlay.Visibility);
                Assert.Single(window.LastMarginMeasurementsForTest);
                var m0 = window.LastMarginMeasurementsForTest[0];
                Assert.Equal(10.0, m0.BoxMargins.LeftMm, 2);
                Assert.Equal(8.0, m0.BoxMargins.TopMm, 2);
                Assert.Equal(50.0, m0.BoxMargins.RightMm, 2);
                Assert.Equal(30.0, m0.BoxMargins.BottomMm, 2);

                // Multi-select both elements -> measurements for both
                window.SelectElementsForTest(new[] { 0, 1 });
                DrainDispatcher(window.Dispatcher);
                Assert.Equal(2, window.LastMarginMeasurementsForTest.Count);
                Assert.Equal(45.0, window.LastMarginMeasurementsForTest[1].BoxMargins.LeftMm, 2);
                Assert.Equal(20.0, window.LastMarginMeasurementsForTest[1].BoxMargins.RightMm, 2);

                // Move & resize first element -> margin updates live
                window.CurrentTemplateForTest!.Elements[0].XMm = 14.5;
                window.CurrentTemplateForTest.Elements[0].WidthMm = 25.5;
                window.SelectElementsForTest(new[] { 0 });
                DrainDispatcher(window.Dispatcher);
                var mMoved = window.LastMarginMeasurementsForTest[0];
                Assert.Equal(14.5, mMoved.BoxMargins.LeftMm, 2);
                Assert.Equal(40.0, mMoved.BoxMargins.RightMm, 2);

                // Turn off ruler -> overlay collapses and clears
                window.SetShowMarginRulerForTest(false);
                Assert.Equal(Visibility.Collapsed, overlay.Visibility);
                Assert.Empty(overlay.Children);
                Assert.Empty(window.LastMarginMeasurementsForTest);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void TC_UI_32_TextAndBarcodeInkMargins_IncludeVisibleHri_AndDistinguishFromBoxMargins()
    {
        var renderer = new SkiaLabelRenderer();
        var expander = new BatchDataExpander();
        var clock = new FixedClock(new DateTime(2026, 12, 17, 10, 0, 0));

        // 1) Text with wide box padding (short text "A" inside 40x20mm box)
        var textEl = new TextElement
        {
            Id = "txt-pad",
            Name = "文本 1",
            XMm = 5,
            YMm = 5,
            WidthMm = 40,
            HeightMm = 20,
            FontFamily = "Arial",
            FontSizePt = 10,
            Segments = new List<DataSegment> { DataSegment.Fixed("A") }
        };

        // 2) 1D Barcode (Code 128) with HRI visible vs hidden
        var bc1DWithHri = new BarcodeElement
        {
            Id = "bc-1d",
            Name = "条码 1",
            Symbology = BarcodeSymbology.Code128,
            XMm = 10,
            YMm = 10,
            WidthMm = 50,
            HeightMm = 22,
            ShowHumanReadableText = true,
            HriPosition = HriPosition.Bottom,
            HriFontSizePt = 10,
            XDimensionMm = 0.35,
            Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
        };

        var bc1DNoHri = new BarcodeElement
        {
            Id = "bc-1d-nohri",
            Name = "条码 2",
            Symbology = BarcodeSymbology.Code128,
            XMm = 10,
            YMm = 10,
            WidthMm = 50,
            HeightMm = 22,
            ShowHumanReadableText = false,
            XDimensionMm = 0.35,
            Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
        };

        // 3) 2D Barcode (QR Code) inside a wider box
        var bc2D = new BarcodeElement
        {
            Id = "bc-2d",
            Name = "条码 3",
            Symbology = BarcodeSymbology.QrCode,
            XMm = 10,
            YMm = 10,
            WidthMm = 40,
            HeightMm = 25,
            ShowHumanReadableText = false,
            XDimensionMm = 0.5,
            Segments = new List<DataSegment> { DataSegment.Fixed("QR-TEST") }
        };

        var tpl = new LabelTemplate
        {
            Name = "InkBoundsTpl",
            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
            Elements = new List<LabelElement> { textEl, bc1DWithHri, bc1DNoHri, bc2D }
        };

        var expanded = expander.Expand(
            tpl,
            new TemplateRuntimeState(),
            new PrintExecutionPlan { FixedQuantity = 1, LenientElementResolution = true },
            clock).First();

        var textMeas = CanvasMeasurementRulerService.MeasureElementMargins(textEl, tpl, expanded, null, renderer);
        Assert.True(textMeas.HasDistinctInkBounds, "Short text inside large box should have distinct ink bounds.");
        Assert.True(textMeas.InkMargins.RightMm > textMeas.BoxMargins.RightMm + 10.0,
            $"Expected ink right margin ({textMeas.InkMargins.RightMm}) >> box right margin ({textMeas.BoxMargins.RightMm}).");

        // Increasing font size reduces right/bottom ink margin
        textEl.FontSizePt = 28;
        var textLargerMeas = CanvasMeasurementRulerService.MeasureElementMargins(textEl, tpl, expanded, null, renderer);
        Assert.True(textLargerMeas.InkMargins.RightMm < textMeas.InkMargins.RightMm,
            "Larger font size should shrink right ink margin.");

        // 1D Barcode: HRI enabled extends ink further downward than HRI disabled
        var bcWithHriMeas = CanvasMeasurementRulerService.MeasureElementMargins(bc1DWithHri, tpl, expanded, null, renderer);
        var bcNoHriMeas = CanvasMeasurementRulerService.MeasureElementMargins(bc1DNoHri, tpl, expanded, null, renderer);
        Assert.True(bcWithHriMeas.InkBottomMm > bcNoHriMeas.InkBottomMm + 0.5,
            $"Expected HRI-enabled ink bottom ({bcWithHriMeas.InkBottomMm:F2}mm) > HRI-disabled ({bcNoHriMeas.InkBottomMm:F2}mm).");
        Assert.True(bcWithHriMeas.InkMargins.BottomMm < bcNoHriMeas.InkMargins.BottomMm);

        // 2D Barcode inside wider box has distinct ink bounds
        var bc2DMeas = CanvasMeasurementRulerService.MeasureElementMargins(bc2D, tpl, expanded, null, renderer);
        Assert.True(bc2DMeas.HasDistinctInkBounds, "QR code inside oversized box should distinguish ink bounds from box bounds.");
        Assert.True(bc2DMeas.InkMargins.RightMm > bc2DMeas.BoxMargins.RightMm);

        // 4) Boundary cases: rotated 90° text, blank whitespace text, and out-of-bounds element
        var rotatedText = new TextElement
        {
            Id = "txt-rot90",
            Name = "旋转文本",
            XMm = 15,
            YMm = 10,
            WidthMm = 25,
            HeightMm = 8,
            Rotation = RotationDegrees.Deg90,
            FontFamily = "Arial",
            FontSizePt = 10,
            Segments = new List<DataSegment> { DataSegment.Fixed("ROT") }
        };
        var blankText = new TextElement
        {
            Id = "txt-blank",
            Name = "空白文本",
            XMm = 10,
            YMm = 10,
            WidthMm = 20,
            HeightMm = 10,
            Segments = new List<DataSegment> { DataSegment.Fixed("   ") }
        };
        var outOfBoundsEl = new RectElement
        {
            Id = "rect-oob",
            Name = "越界框",
            XMm = -4.0,
            YMm = 5.0,
            WidthMm = 20.0,
            HeightMm = 10.0
        };
        var edgeTpl = new LabelTemplate
        {
            Name = "EdgeCasesTpl",
            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
            Elements = new List<LabelElement> { rotatedText, blankText, outOfBoundsEl }
        };
        var edgeExpanded = expander.Expand(edgeTpl, new TemplateRuntimeState(), new PrintExecutionPlan { FixedQuantity = 1, LenientElementResolution = true }, clock).First();

        var rotMeas = CanvasMeasurementRulerService.MeasureElementMargins(rotatedText, edgeTpl, edgeExpanded, null, renderer);
        Assert.Equal(15.0, rotMeas.BoxLeftMm, 2);
        Assert.Equal(23.0, rotMeas.BoxRightMm, 2); // 90° swaps W/H -> 15 + 8 = 23
        Assert.Equal(35.0, rotMeas.BoxBottomMm, 2); // 10 + 25 = 35
        Assert.True(rotMeas.HasDistinctInkBounds);

        var blankMeas = CanvasMeasurementRulerService.MeasureElementMargins(blankText, edgeTpl, edgeExpanded, null, renderer);
        Assert.False(blankMeas.HasDistinctInkBounds);
        Assert.Equal(blankMeas.BoxMargins, blankMeas.InkMargins);

        var oobMeas = CanvasMeasurementRulerService.MeasureElementMargins(outOfBoundsEl, edgeTpl, edgeExpanded, null, renderer);
        Assert.Equal(-4.0, oobMeas.BoxMargins.LeftMm, 2);
        Assert.Equal(64.0, oobMeas.BoxMargins.RightMm, 2);
    }

    [Fact]
    public void TC_UI_33_ManualMeasureTool_Snap_AxisLock_MultiRulers_DeleteClear_AndExit()
    {
        RunInSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_T2_14_TC33_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var tpl = new LabelTemplate
                {
                    Name = "MeasureToolTest",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "el1",
                            Name = "文本 1",
                            XMm = 20,
                            YMm = 15,
                            WidthMm = 30,
                            HeightMm = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("HELLO") }
                        }
                    }
                };
                var path = SaveTempTemplate(dir, "measure.albl", tpl);

                var window = new MainWindow();
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1400, 900));
                root.Arrange(new Rect(0, 0, 1400, 900));
                root.UpdateLayout();

                Assert.True(window.OpenTemplateFileAsync(path).GetAwaiter().GetResult());
                DrainDispatcher(window.Dispatcher);

                window.SetCanvasZoomForTest(2.0);
                root.UpdateLayout();
                var surfaceSize = new CanvasSize(80 * (96.0 / 25.4) * 2.0, 50 * (96.0 / 25.4) * 2.0);
                double MmToPxX(double mm) => (mm / 80.0) * surfaceSize.Width;
                double MmToPxY(double mm) => (mm / 50.0) * surfaceSize.Height;

                window.SetMeasureToolActiveForTest(true);
                Assert.True(window.IsMeasureToolActiveForTest);

                // Ruler 1: Snap from near left border (0.3mm -> 0mm) to near element left edge (19.8mm -> 20mm) with horizontal lock
                Assert.True(window.StartMeasureDragForTest(new CanvasPoint(MmToPxX(0.3), MmToPxY(20.0)), surfaceSize));
                Assert.True(window.MoveMeasureDragForTest(new CanvasPoint(MmToPxX(19.8), MmToPxY(22.5)), surfaceSize, lockAxis: true));
                Assert.True(window.CompleteMeasureDragForTest());

                Assert.Single(window.TemporaryRulersForTest);
                var r1 = window.TemporaryRulersForTest[0];
                Assert.Equal(0.0, r1.StartXMm, 2);
                Assert.Equal(20.0, r1.EndXMm, 2);
                Assert.Equal(0.0, r1.DeltaYMm, 2);
                Assert.Equal(20.0, r1.DistanceMm, 2);

                // Ruler 2: Vertical measure from top border (0mm) to element top edge (15mm)
                Assert.True(window.StartMeasureDragForTest(new CanvasPoint(MmToPxX(30.0), MmToPxY(0.2)), surfaceSize));
                Assert.True(window.MoveMeasureDragForTest(new CanvasPoint(MmToPxX(31.5), MmToPxY(14.8)), surfaceSize, lockAxis: true));
                Assert.True(window.CompleteMeasureDragForTest());
                Assert.Equal(2, window.TemporaryRulersForTest.Count);
                var r2 = window.TemporaryRulersForTest[1];
                Assert.Equal(15.0, r2.DistanceMm, 2);

                // Ruler 3 (B1 fix): With ShowMarginRuler=false and NO element selected, measure tool still snaps to unselected text's ink edge
                window.SetShowMarginRulerForTest(false);
                window.SelectElementsForTest(Array.Empty<int>());
                Assert.False(window.ShowMarginRulerForTest);
                var expectedInk = CanvasMeasurementRulerService.MeasureElementMargins(
                    window.CurrentTemplateForTest!.Elements[0],
                    window.CurrentTemplateForTest!,
                    window.LastPreviewLabelDataForTest,
                    null,
                    new SkiaLabelRenderer());
                Assert.True(expectedInk.HasDistinctInkBounds, "Text box (30mm) for 'HELLO' should have distinct right ink edge.");

                var nearInkRightMm = expectedInk.InkRightMm + 0.15;
                Assert.True(window.StartMeasureDragForTest(new CanvasPoint(MmToPxX(nearInkRightMm), MmToPxY(20.0)), surfaceSize));
                Assert.True(window.MoveMeasureDragForTest(new CanvasPoint(MmToPxX(79.8), MmToPxY(20.2)), surfaceSize, lockAxis: true));
                Assert.True(window.CompleteMeasureDragForTest());
                Assert.Equal(3, window.TemporaryRulersForTest.Count);
                var r3 = window.TemporaryRulersForTest[2];
                Assert.Equal(Math.Round(expectedInk.InkRightMm, 2), r3.StartXMm, 2);
                Assert.Equal(80.0, r3.EndXMm, 2);
                Assert.Contains("墨右", r3.StartSnapLabel ?? string.Empty);

                // Delete single ruler (r1) -> r2 & r3 remain
                Assert.True(window.DeleteTemporaryRulerForTest(r1.Id));
                Assert.Equal(2, window.TemporaryRulersForTest.Count);
                Assert.Equal(r2.Id, window.TemporaryRulersForTest[0].Id);
                Assert.Equal(r3.Id, window.TemporaryRulersForTest[1].Id);

                // Clear all rulers
                window.ClearTemporaryRulersForTest();
                Assert.Empty(window.TemporaryRulersForTest);

                // Right-click exits measure tool
                window.HandleCanvasRightClickForTest(new CanvasPoint(MmToPxX(40), MmToPxY(25)), surfaceSize);
                Assert.False(window.IsMeasureToolActiveForTest);

                // Re-enter and exit with Esc
                window.SetMeasureToolActiveForTest(true);
                Assert.True(window.IsMeasureToolActiveForTest);
                Assert.True(window.DispatchWindowShortcutForTest(Key.Escape, ModifierKeys.None));
                Assert.False(window.IsMeasureToolActiveForTest);

                // After exit, StartMeasureDragForTest returns false
                Assert.False(window.StartMeasureDragForTest(new CanvasPoint(MmToPxX(10), MmToPxY(10)), surfaceSize));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        });
    }

    [Fact]
    public void TC_UI_34_TabIsolation_NoDirty_NotSaved_NotPrinted_AndDailyModeReadOnly()
    {
        RunInSta(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_T2_14_TC34_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var tplA = new LabelTemplate
                {
                    Name = "TabA",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "a1",
                            Name = "文本 1",
                            XMm = 10,
                            YMm = 10,
                            WidthMm = 30,
                            HeightMm = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("TAB A") }
                        }
                    }
                };
                var tplB = new LabelTemplate
                {
                    Name = "TabB",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                    Elements = new List<LabelElement>
                    {
                        new RectElement
                        {
                            Id = "b1",
                            Name = "边框 1",
                            XMm = 5,
                            YMm = 5,
                            WidthMm = 20,
                            HeightMm = 15
                        }
                    }
                };

                var pathA = SaveTempTemplate(dir, "tabA.albl", tplA);
                var pathB = SaveTempTemplate(dir, "tabB.albl", tplB);
                var hashABefore = ComputeSha256(pathA);

                var window = new MainWindow();
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(1400, 900));
                root.Arrange(new Rect(0, 0, 1400, 900));
                root.UpdateLayout();

                Assert.True(window.OpenTemplateFileAsync(pathA).GetAwaiter().GetResult());
                DrainDispatcher(window.Dispatcher);

                // Enable margin ruler & add a temporary ruler on Tab A
                window.SelectElementsForTest(new[] { 0 });
                window.SetShowMarginRulerForTest(true);
                window.SetMeasureToolActiveForTest(true);
                var surfaceSize = new CanvasSize(300, 180);
                Assert.True(window.StartMeasureDragForTest(new CanvasPoint(0, 50), surfaceSize));
                Assert.True(window.MoveMeasureDragForTest(new CanvasPoint(100, 50), surfaceSize, lockAxis: true));
                Assert.True(window.CompleteMeasureDragForTest());
                Assert.True(window.ShowMarginRulerForTest);
                Assert.Single(window.TemporaryRulersForTest);

                // Must NOT mark Tab A dirty
                Assert.DoesNotContain("*", window.Title);

                // Open Tab B -> isolated state (off, 0 rulers)
                Assert.True(window.OpenTemplateFileAsync(pathB).GetAwaiter().GetResult());
                DrainDispatcher(window.Dispatcher);
                Assert.False(window.ShowMarginRulerForTest);
                Assert.Empty(window.TemporaryRulersForTest);

                // Switch back to Tab A -> Tab A's ruler state is preserved in memory
                Assert.True(window.OpenTemplateFileAsync(pathA).GetAwaiter().GetResult());
                DrainDispatcher(window.Dispatcher);
                Assert.True(window.ShowMarginRulerForTest);
                Assert.Single(window.TemporaryRulersForTest);

                // Render print output -> completely unaffected by memory-only rulers
                var renderer = new SkiaLabelRenderer();
                var expander = new BatchDataExpander();
                var clock = new FixedClock(new DateTime(2026, 12, 17, 10, 0, 0));
                var expandedA = expander.Expand(window.CurrentTemplateForTest!, new TemplateRuntimeState(), new PrintExecutionPlan { FixedQuantity = 1, LenientElementResolution = true }, clock).First();
                using var bmpWithRulers = renderer.RenderLabel(window.CurrentTemplateForTest!, expandedA, null, new LabelCraft.Rendering.RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
                window.ClearTemporaryRulersForTest();
                window.SetShowMarginRulerForTest(false);
                using var bmpWithoutRulers = renderer.RenderLabel(window.CurrentTemplateForTest!, expandedA, null, new LabelCraft.Rendering.RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
                Assert.Equal(bmpWithRulers.Bytes, bmpWithoutRulers.Bytes);

                // Re-enable ruler, then switch to Daily Print mode (UI-01) -> hidden & read-only
                window.SetShowMarginRulerForTest(true);
                window.SetMeasureToolActiveForTest(true);
                var designerPanel = RequireControl<Grid>(window, "DesignerPanel");
                var switchDailyBtn = RequireControl<Button>(window, "ToggleModeBtn");
                switchDailyBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.False(window.IsDesignModeForTest);
                Assert.False(window.IsMeasureToolActiveForTest);
                Assert.Equal(Visibility.Collapsed, designerPanel.Visibility);

                // Re-open in fresh MainWindow (simulating close & reopen) -> rulers discarded, file untouched
                Assert.Equal(hashABefore, ComputeSha256(pathA));
                var reopenedWindow = new MainWindow();
                var reopenedRoot = (FrameworkElement)reopenedWindow.Content;
                reopenedRoot.Measure(new Size(1400, 900));
                reopenedRoot.Arrange(new Rect(0, 0, 1400, 900));
                reopenedRoot.UpdateLayout();
                Assert.True(reopenedWindow.OpenTemplateFileAsync(pathA).GetAwaiter().GetResult());
                Assert.False(reopenedWindow.ShowMarginRulerForTest);
                Assert.Empty(reopenedWindow.TemporaryRulersForTest);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        });
    }

    private sealed class FixedClock : IClock
    {
        public FixedClock(DateTime now) => Now = now;
        public DateTime Now { get; }
    }
}
