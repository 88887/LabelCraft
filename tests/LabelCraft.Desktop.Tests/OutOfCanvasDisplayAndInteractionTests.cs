using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop;
using LabelCraft.Desktop.Services;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public class OutOfCanvasDisplayAndInteractionTests
    {
        private static void RunSta(Action action)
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
                throw new Exception("STA UI test failed.", captured);
            }
        }

        private static LoadedTemplate CreateOutOfCanvasLoadedTemplate()
        {
            var tpl = new LabelTemplate
            {
                Name = "DesktopOverflowTest",
                Page = new PageSetup
                {
                    LabelWidthMm = 60,
                    LabelHeightMm = 40
                }
            };
            tpl.Elements.Add(new TextElement
            {
                Id = "el-outside-text",
                Segments = new List<DataSegment> { DataSegment.Fixed("OUTSIDE_CONTENT") },
                XMm = 15,
                YMm = -10,
                WidthMm = 20,
                HeightMm = 7,
                FontSizePt = 10
            });
            tpl.Elements.Add(new RectElement
            {
                Id = "el-inside-rect",
                XMm = 10,
                YMm = 10,
                WidthMm = 15,
                HeightMm = 10,
                StrokeThicknessMm = 0.4
            });
            return new LoadedTemplate
            {
                Template = tpl,
                RuntimeState = new TemplateRuntimeState(),
                Assets = new Dictionary<string, byte[]>()
            };
        }

        [Fact]
        public void TC_UI_64_OutOfCanvasElement_DisplaysVisible_ExpandsWorkspaceMargin_AndSupportsFullInteraction()
        {
            RunSta(() =>
            {
                var win = new MainWindow(suppressModalDialogs: true);
                try
                {
                    var loaded = CreateOutOfCanvasLoadedTemplate();
                    win.LoadTemplateForTest(loaded);
                    win.SetDesignModeForTest(true);

                    // 1. Visual tree & overflow rendering state
                    var workspaceHost = Assert.IsType<Grid>(win.FindName("DesignerCanvasWorkspaceHost"));
                    var canvasSurface = Assert.IsType<Grid>(win.FindName("DesignerCanvasSurface"));
                    var canvasImage = Assert.IsType<Image>(win.FindName("DesignerCanvasImage"));
                    var overflowImage = Assert.IsType<Image>(win.FindName("DesignerOverflowCanvasImage"));

                    Assert.NotNull(workspaceHost.ContextMenu);
                    Assert.Equal("CanvasContextMenu", workspaceHost.ContextMenu.Name);
                    Assert.Equal("#FFFFFF", ((SolidColorBrush)canvasSurface.Background).Color.ToString().Substring(3).Insert(0, "#"));

                    // Use explicit 100% zoom so DesignerCanvasImage has deterministic non-zero DIP dimensions in headless STA test
                    win.SetCanvasZoomForTest(1.0);
                    var surfaceSize = new CanvasSize(canvasImage.Width, canvasImage.Height);
                    Assert.True(surfaceSize.Width > 0 && surfaceSize.Height > 0);
                    Assert.True(win.HasDesignCanvasOverflowForTest);
                    Assert.Equal(Visibility.Visible, overflowImage.Visibility);
                    Assert.NotNull(overflowImage.Source);
                    Assert.Equal(0.0, canvasImage.Opacity);
                    Assert.True(Canvas.GetTop(overflowImage) < 0,
                        $"Expected overflow image Canvas.Top < 0, got {Canvas.GetTop(overflowImage)}.");
                    Assert.True(win.DesignerCanvasSurfaceMarginForTest.Top > 24.0,
                        $"Expected expanded top margin > 24 DIP, got {win.DesignerCanvasSurfaceMarginForTest.Top}.");

                    // 2. Out-of-canvas left-click selection (element center at X=25mm, Y=-6.5mm)
                    var outsideCenter = win.CanvasInteraction.MmToCanvas(new MmPoint(25, -6.5), surfaceSize, loaded.Template.Page);
                    Assert.True(outsideCenter.Y < 0);
                    Assert.True(win.HandleCanvasLeftClickForTest(outsideCenter, surfaceSize, clickCount: 1));
                    Assert.Equal(0, win.ElementsTreeList.SelectedIndex);

                    // 2b. Ctrl+Click multi-select combining out-of-canvas and in-canvas elements
                    var insideCenter = win.CanvasInteraction.MmToCanvas(new MmPoint(17.5, 15), surfaceSize, loaded.Template.Page);
                    Assert.True(win.HandleCanvasLeftClickForTest(insideCenter, surfaceSize, clickCount: 1, isCtrlPressed: true));
                    Assert.Equal(2, win.ElementsTreeList.SelectedItems.Count);

                    // 2c. Hover cursor over out-of-canvas element and its resize handle updates both surface and workspace host
                    Assert.True(win.HandleCanvasLeftClickForTest(outsideCenter, surfaceSize, clickCount: 1));
                    win.UpdateCanvasHoverCursorForTest(outsideCenter, surfaceSize);
                    Assert.Equal(Cursors.SizeAll, win.DesignerCanvasCursorForTest);
                    Assert.Equal(Cursors.SizeAll, win.DesignerCanvasWorkspaceHostCursorForTest);

                    var handleCenters = win.CanvasInteraction.GetResizeHandleCenters(loaded.Template.Elements[0], loaded.Template, surfaceSize);
                    var brHandle = handleCenters[ResizeHandle.BottomRight];
                    win.UpdateCanvasHoverCursorForTest(brHandle, surfaceSize);
                    Assert.Equal(Cursors.SizeNWSE, win.DesignerCanvasCursorForTest);
                    Assert.Equal(Cursors.SizeNWSE, win.DesignerCanvasWorkspaceHostCursorForTest);

                    // 2d. 8-point resize handle interaction on out-of-canvas element
                    Assert.True(win.HandleCanvasMouseDownForTest(brHandle, surfaceSize, isCtrlPressed: false));
                    var resizedTarget = new CanvasPoint(brHandle.X + 20, brHandle.Y + 10);
                    var resizeRes = win.CanvasInteraction.PointerMove(loaded.Template, isDesignMode: true, resizedTarget, surfaceSize);
                    Assert.True(resizeRes.Moved);
                    Assert.Equal(ResizeHandle.BottomRight, resizeRes.ActiveHandle);
                    Assert.True(loaded.Template.Elements[0].WidthMm > 20.0);
                    win.CanvasInteraction.CancelInteraction(loaded.Template, revert: true);
                    Assert.Equal(20.0, loaded.Template.Elements[0].WidthMm, 2);

                    // 3. Out-of-canvas right-click selects element and enables properties/copy/delete context menu
                    win.ElementsTreeList.SelectedIndex = -1;
                    var rightHit = win.HandleCanvasRightClickForTest(outsideCenter, surfaceSize);
                    Assert.Equal(0, rightHit);
                    Assert.Equal(0, win.ElementsTreeList.SelectedIndex);
                    Assert.True(win.HandleCanvasContextMenuOpeningForTest());

                    // 4. Out-of-canvas double-click hits element (opens properties); double-click blank outside opens Page Setup
                    var doubleClickHit = win.HandleCanvasDoubleClickForTest(outsideCenter, surfaceSize);
                    Assert.Equal(0, doubleClickHit);

                    var prevPageSetupCount = win.PageSetupOpenAttemptCountForTest;
                    var blankOutside = win.CanvasInteraction.MmToCanvas(new MmPoint(5, -8), surfaceSize, loaded.Template.Page);
                    Assert.True(win.HandleCanvasLeftClickForTest(blankOutside, surfaceSize, clickCount: 2));
                    Assert.Equal(prevPageSetupCount + 1, win.PageSetupOpenAttemptCountForTest);

                    // 5. Out-of-canvas drag move: Margin stays frozen during active drag (no positive-feedback drift), then updates on release
                    var marginBeforeDrag = win.DesignerCanvasSurfaceMarginForTest;
                    Assert.True(win.HandleCanvasMouseDownForTest(outsideCenter, surfaceSize, isCtrlPressed: false));
                    var furtherUpTarget = win.CanvasInteraction.MmToCanvas(new MmPoint(25, -16.5), surfaceSize, loaded.Template.Page);
                    var movedUp = win.CanvasInteraction.PointerMove(loaded.Template, isDesignMode: true, furtherUpTarget, surfaceSize);
                    Assert.True(movedUp.Moved);
                    Assert.Equal(-20.0, loaded.Template.Elements[0].YMm, 2);
                    win.RefreshLivePreviewForTest();
                    Assert.Equal(marginBeforeDrag, win.DesignerCanvasSurfaceMarginForTest);

                    // Release drag -> margin unfreezes and expands to accommodate Y=-20mm
                    win.CompleteCanvasDragForTest();
                    Assert.True(win.DesignerCanvasSurfaceMarginForTest.Top > marginBeforeDrag.Top,
                        $"Expected top margin to expand after drag release (> {marginBeforeDrag.Top}), got {win.DesignerCanvasSurfaceMarginForTest.Top}.");

                    // Drag back inside canvas and verify cancellation restores original coordinates
                    var movedUpCenter = win.CanvasInteraction.MmToCanvas(new MmPoint(25, -16.5), surfaceSize, loaded.Template.Page);
                    Assert.True(win.HandleCanvasMouseDownForTest(movedUpCenter, surfaceSize, isCtrlPressed: false));
                    var insideTarget = win.CanvasInteraction.MmToCanvas(new MmPoint(25, 13.5), surfaceSize, loaded.Template.Page);
                    var movedInside = win.CanvasInteraction.PointerMove(
                        loaded.Template,
                        isDesignMode: true,
                        insideTarget,
                        surfaceSize);
                    Assert.True(movedInside.Moved);
                    Assert.Equal(10.0, loaded.Template.Elements[0].YMm, 2);
                    win.CanvasInteraction.CancelInteraction(loaded.Template, revert: true);
                    Assert.Equal(-20.0, loaded.Template.Elements[0].YMm, 2);
                    loaded.Template.Elements[0].YMm = -10.0;
                    win.RefreshLivePreviewForTest();

                    // 5b. Coord badge follows negative-X out-of-canvas element without clamping to 0
                    canvasImage.Measure(new Size(surfaceSize.Width, surfaceSize.Height));
                    canvasImage.Arrange(new Rect(0, 0, surfaceSize.Width, surfaceSize.Height));
                    loaded.Template.Elements[0].XMm = -12;
                    win.ElementsTreeList.SelectedIndex = 0;
                    win.RefreshLivePreviewForTest();
                    var coordBadge = Assert.IsType<Border>(win.FindName("DesignerCoordBadge"));
                    Assert.True(Canvas.GetLeft(coordBadge) < 0, $"Expected coord badge Canvas.Left < 0 for X=-12mm, got {Canvas.GetLeft(coordBadge)}.");
                    loaded.Template.Elements[0].XMm = 15;
                    win.RefreshLivePreviewForTest();

                    // 5c. LivePreviewImage (daily print preview) must strictly exclude out-of-canvas element pixels
                    var onlyOutsideTpl = new LabelTemplate
                    {
                        Name = "OnlyOutsideDailyPreviewTest",
                        Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 }
                    };
                    onlyOutsideTpl.Elements.Add(new RectElement
                    {
                        Id = "only_outside_rect",
                        XMm = 10,
                        YMm = -12,
                        WidthMm = 20,
                        HeightMm = 8,
                        IsFilled = true
                    });
                    win.LoadTemplateForTest(new LoadedTemplate { Template = onlyOutsideTpl, RuntimeState = new TemplateRuntimeState(), Assets = new Dictionary<string, byte[]>() });
                    var livePreviewImg = Assert.IsType<Image>(win.FindName("LivePreviewImage"));
                    var liveBmp = Assert.IsAssignableFrom<System.Windows.Media.Imaging.BitmapSource>(livePreviewImg.Source);
                    var stride = liveBmp.PixelWidth * 4;
                    var pixels = new byte[stride * liveBmp.PixelHeight];
                    liveBmp.CopyPixels(pixels, stride, 0);
                    var darkCount = 0;
                    for (var i = 0; i < pixels.Length; i += 4)
                    {
                        if (pixels[i] < 128 && pixels[i + 1] < 128 && pixels[i + 2] < 128 && pixels[i + 3] >= 200)
                        {
                            darkCount++;
                        }
                    }
                    Assert.Equal(0, darkCount);

                    // 5d. Hidden/locked layer filtering for out-of-canvas elements
                    var hiddenLayer = new LabelLayer { Id = "layer_hidden", Name = "Hidden", IsVisible = false, IsLocked = false };
                    var lockedLayer = new LabelLayer { Id = "layer_locked", Name = "Locked", IsVisible = true, IsLocked = true };
                    onlyOutsideTpl.Layers = new List<LabelLayer> { hiddenLayer, lockedLayer };
                    onlyOutsideTpl.Elements[0].LayerId = hiddenLayer.Id;
                    win.LoadTemplateForTest(new LoadedTemplate { Template = onlyOutsideTpl, RuntimeState = new TemplateRuntimeState(), Assets = new Dictionary<string, byte[]>() });
                    win.SetCanvasZoomForTest(1.0);
                    Assert.False(win.HasDesignCanvasOverflowForTest);
                    var hiddenOutsideCenter = win.CanvasInteraction.MmToCanvas(new MmPoint(20, -8), new CanvasSize(canvasImage.Width, canvasImage.Height), onlyOutsideTpl.Page);
                    Assert.Equal(-1, win.CanvasInteraction.HitTestElementIndex(onlyOutsideTpl, hiddenOutsideCenter, new CanvasSize(canvasImage.Width, canvasImage.Height)));

                    onlyOutsideTpl.Elements[0].LayerId = lockedLayer.Id;
                    win.LoadTemplateForTest(new LoadedTemplate { Template = onlyOutsideTpl, RuntimeState = new TemplateRuntimeState(), Assets = new Dictionary<string, byte[]>() });
                    win.SetCanvasZoomForTest(1.0);
                    Assert.True(win.HasDesignCanvasOverflowForTest);
                    Assert.Equal(-1, win.CanvasInteraction.HitTestElementIndex(onlyOutsideTpl, hiddenOutsideCenter, new CanvasSize(canvasImage.Width, canvasImage.Height)));

                    // Restore original template before daily mode switch check
                    win.LoadTemplateForTest(loaded);
                    win.SetCanvasZoomForTest(1.0);

                    // 6. Switching to Daily Print mode hides overflow layer, restores white paper margin, resets cursor, and enforces read-only
                    win.SetDesignModeForTest(false);
                    Assert.False(win.HasDesignCanvasOverflowForTest);
                    Assert.Equal(Visibility.Collapsed, overflowImage.Visibility);
                    Assert.Equal(1.0, canvasImage.Opacity);
                    Assert.Equal(new Thickness(24), win.DesignerCanvasSurfaceMarginForTest);
                    Assert.Equal(Cursors.Arrow, win.DesignerCanvasWorkspaceHostCursorForTest);
                    Assert.False(win.HandleCanvasLeftClickForTest(outsideCenter, surfaceSize, clickCount: 1));
                    Assert.Equal(-1, win.HandleCanvasRightClickForTest(outsideCenter, surfaceSize));
                }
                finally
                {
                    win.Close();
                }
            });
        }
    }
}
