using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Services;
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class DesignerCanvasResizeTests
    {
        private static byte[] CreateSolidBlackPng(int width, int height)
        {
            using var bmp = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(bmp))
            {
                canvas.Clear(SKColors.Black);
            }
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static LoadedTemplate CreateResizeTestLoadedTemplate()
        {
            var loaded = new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "TC-UI-11 八点缩放模板",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "el_text",
                            XMm = 10, YMm = 6, WidthMm = 30, HeightMm = 10, ZIndex = 0,
                            FontFamily = "Arial", FontSizePt = 9,
                            Segments = new List<DataSegment> { DataSegment.Fixed("TEXT-RESIZE") }
                        },
                        new BarcodeElement
                        {
                            Id = "el_barcode",
                            XMm = 12, YMm = 20, WidthMm = 40, HeightMm = 16, ZIndex = 1,
                            Symbology = BarcodeSymbology.Code128,
                            Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
                        }
                    }
                }
            };

            var pngBytes = CreateSolidBlackPng(40, 20); // 2:1 aspect ratio
            var assetName = loaded.AddOrDeduplicateImageAsset(pngBytes, ".png");
            loaded.Template.Elements.Add(new ImageElement
            {
                Id = "el_image",
                XMm = 56, YMm = 10, WidthMm = 16, HeightMm = 8, ZIndex = 2,
                AssetFileName = assetName,
                KeepAspectRatio = true
            });

            return loaded;
        }

        private static void RunOnStaThread(Action action)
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
                finally
                {
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }

        private static void RaiseLostMouseCapture(UIElement target)
        {
            var args = new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount)
            {
                RoutedEvent = UIElement.LostMouseCaptureEvent,
                Source = target
            };
            target.RaiseEvent(args);
        }

        private static (int MinX, int MinY, int MaxX, int MaxY) FindDarkPixelBounds(SKBitmap bmp)
        {
            var minX = bmp.Width;
            var minY = bmp.Height;
            var maxX = -1;
            var maxY = -1;
            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    var p = bmp.GetPixel(x, y);
                    if (p.Red < 200 || p.Green < 200 || p.Blue < 200)
                    {
                        if (x < minX) minX = x;
                        if (y < minY) minY = y;
                        if (x > maxX) maxX = x;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            return (minX, minY, maxX, maxY);
        }

        [Theory]
        [InlineData(ResizeHandle.Right, 50, 40, 10, 6, 35, 10)]       // E: +5mm W only, X/Y/H fixed
        [InlineData(ResizeHandle.Left, -40, 30, 6, 6, 34, 10)]        // W: -4mm X -> +4mm W, right=40 fixed, Y/H fixed
        [InlineData(ResizeHandle.Bottom, 30, 40, 10, 6, 30, 14)]      // S: +4mm H only, X/Y/W fixed
        [InlineData(ResizeHandle.Top, 20, -30, 10, 3, 30, 13)]        // N: -3mm Y -> +3mm H, bottom=16 fixed, X/W fixed
        [InlineData(ResizeHandle.BottomRight, 60, 50, 10, 6, 36, 15)] // SE: +6mm W, +5mm H, top-left fixed
        [InlineData(ResizeHandle.TopRight, 40, -20, 10, 4, 34, 12)]   // NE: +4mm W, -2mm Y/+2mm H, bottom-left fixed
        [InlineData(ResizeHandle.BottomLeft, -50, 30, 5, 6, 35, 13)]  // SW: -5mm X/+5mm W, +3mm H, top-right fixed
        [InlineData(ResizeHandle.TopLeft, -30, -20, 7, 4, 33, 12)]    // NW: -3mm X/+3mm W, -2mm Y/+2mm H, bottom-right fixed
        public void EightHandles_ResizeExpectedAxes_AndAnchorOppositeSide(
            ResizeHandle handle,
            double dxDip,
            double dyDip,
            double expectedX,
            double expectedY,
            double expectedW,
            double expectedH)
        {
            var loaded = CreateResizeTestLoadedTemplate();
            var template = loaded.Template;
            var el = template.Elements[0]; // X=10, Y=6, W=30, H=10
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500); // 10 DIP/mm

            var centers = controller.GetResizeHandleCenters(el, template, surface);
            Assert.Equal(8, centers.Count);
            var start = centers[handle];

            Assert.Equal(handle, controller.HitTestResizeHandle(template, 0, start, surface));

            var down = controller.PointerDown(template, true, start, surface, undoRedo, selectedElementIndex: 0);
            Assert.True(down.Handled);
            Assert.Equal(0, down.SelectedIndex);
            Assert.Equal(handle, down.ActiveHandle);
            Assert.True(controller.IsResizing);
            Assert.True(controller.IsInteracting);

            var move = controller.PointerMove(template, true, new CanvasPoint(start.X + dxDip, start.Y + dyDip), surface);
            Assert.True(move.Moved);
            Assert.Equal(expectedX, el.XMm, 2);
            Assert.Equal(expectedY, el.YMm, 2);
            Assert.Equal(expectedW, el.WidthMm, 2);
            Assert.Equal(expectedH, el.HeightMm, 2);

            var up = controller.PointerUp(template, undoRedo);
            Assert.True(up.Committed);
            Assert.False(controller.IsResizing);
            Assert.False(controller.IsInteracting);
            Assert.True(undoRedo.CanUndo);
        }

        [Fact]
        public void ImageElement_RespectsKeepAspectRatioOnCornerHandles_AndEdgeHandlesRemainSingleAxis()
        {
            var loaded = CreateResizeTestLoadedTemplate();
            var template = loaded.Template;
            var img = Assert.IsType<ImageElement>(template.Elements[2]); // X=56, Y=10, W=16, H=8 (2:1), KeepAspectRatio=true
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500); // 10 DIP/mm

            // 1. Corner SE with KeepAspectRatio=true: drag +80 DIP X (+8mm -> W=24), +10 DIP Y (+1mm) -> dominant X scale 1.5 => W=24, H=12
            var seStart = controller.GetResizeHandleCenters(img, template, surface)[ResizeHandle.BottomRight];
            controller.PointerDown(template, true, seStart, surface, undoRedo, selectedElementIndex: 2);
            controller.PointerMove(template, true, new CanvasPoint(seStart.X + 80, seStart.Y + 10), surface);
            controller.PointerUp(template, undoRedo);

            Assert.Equal(56.0, img.XMm, 2);
            Assert.Equal(10.0, img.YMm, 2);
            Assert.Equal(24.0, img.WidthMm, 2);
            Assert.Equal(12.0, img.HeightMm, 2);
            Assert.Equal(2.0, img.WidthMm / img.HeightMm, 2);

            // 2. Corner NW with KeepAspectRatio=true: keeps bottom-right (80, 22) anchored
            var nwStart = controller.GetResizeHandleCenters(img, template, surface)[ResizeHandle.TopLeft];
            controller.PointerDown(template, true, nwStart, surface, undoRedo, selectedElementIndex: 2);
            controller.PointerMove(template, true, new CanvasPoint(nwStart.X + 60, nwStart.Y + 10), surface); // shrink W by 6mm -> W=18, H=9
            controller.PointerUp(template, undoRedo);

            Assert.Equal(18.0, img.WidthMm, 2);
            Assert.Equal(9.0, img.HeightMm, 2);
            Assert.Equal(80.0, img.XMm + img.WidthMm, 2);
            Assert.Equal(22.0, img.YMm + img.HeightMm, 2);

            // 3. Edge handle Right on KeepAspectRatio=true only changes WidthMm, not HeightMm
            var eStart = controller.GetResizeHandleCenters(img, template, surface)[ResizeHandle.Right];
            controller.PointerDown(template, true, eStart, surface, undoRedo, selectedElementIndex: 2);
            controller.PointerMove(template, true, new CanvasPoint(eStart.X + 20, eStart.Y + 50), surface);
            controller.PointerUp(template, undoRedo);

            Assert.Equal(20.0, img.WidthMm, 2);
            Assert.Equal(9.0, img.HeightMm, 2);

            // 4. When KeepAspectRatio=false, corner handle resizes X and Y independently
            img.KeepAspectRatio = false;
            var seFree = controller.GetResizeHandleCenters(img, template, surface)[ResizeHandle.BottomRight];
            controller.PointerDown(template, true, seFree, surface, undoRedo, selectedElementIndex: 2);
            controller.PointerMove(template, true, new CanvasPoint(seFree.X + 50, seFree.Y + 10), surface);
            controller.PointerUp(template, undoRedo);

            Assert.Equal(25.0, img.WidthMm, 2);
            Assert.Equal(10.0, img.HeightMm, 2);
        }

        [Fact]
        public void ResizeBeyondZeroOrReversed_ClampsToPositiveMinSize_AndKeepsOppositeAnchor()
        {
            var loaded = CreateResizeTestLoadedTemplate();
            var template = loaded.Template;
            var barcode = template.Elements[1]; // X=12, Y=20, W=40, H=16 (right=52, bottom=36)
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500); // 10 DIP/mm

            // Drag Left handle far past Right edge (+600 DIP = +60mm)
            var leftStart = controller.GetResizeHandleCenters(barcode, template, surface)[ResizeHandle.Left];
            controller.PointerDown(template, true, leftStart, surface, undoRedo, selectedElementIndex: 1);
            controller.PointerMove(template, true, new CanvasPoint(leftStart.X + 600, leftStart.Y), surface);
            controller.PointerUp(template, undoRedo);

            Assert.True(barcode.WidthMm > 0);
            Assert.True(barcode.WidthMm < 0.1);
            Assert.Equal(52.0, barcode.XMm + barcode.WidthMm, 2);
            Assert.True(barcode.XMm < 52.0);
            Assert.Equal(20.0, barcode.YMm, 2);
            Assert.Equal(16.0, barcode.HeightMm, 2);

            // Drag TopLeft handle far past BottomRight corner
            var text = template.Elements[0]; // X=10, Y=6, W=30, H=10 (right=40, bottom=16)
            var nwStart = controller.GetResizeHandleCenters(text, template, surface)[ResizeHandle.TopLeft];
            controller.PointerDown(template, true, nwStart, surface, undoRedo, selectedElementIndex: 0);
            controller.PointerMove(template, true, new CanvasPoint(nwStart.X + 500, nwStart.Y + 300), surface);
            controller.PointerUp(template, undoRedo);

            Assert.True(text.WidthMm > 0 && text.WidthMm < 0.1);
            Assert.True(text.HeightMm > 0 && text.HeightMm < 0.1);
            Assert.Equal(40.0, text.XMm + text.WidthMm, 2);
            Assert.Equal(16.0, text.YMm + text.HeightMm, 2);
            Assert.True(text.XMm < 40.0 && text.YMm < 16.0);

            // Undo restores original dimensions before reversed drag
            var undone = undoRedo.Undo(template);
            Assert.NotNull(undone);
            Assert.Equal(10.0, undone!.Elements[0].XMm, 2);
            Assert.Equal(6.0, undone.Elements[0].YMm, 2);
            Assert.Equal(30.0, undone.Elements[0].WidthMm, 2);
            Assert.Equal(10.0, undone.Elements[0].HeightMm, 2);
        }

        [Fact]
        public void Resize_AllowsLegalSub05AndSub01MmElements_WithoutUnconfirmedFloor()
        {
            var template = new LabelTemplate
            {
                Name = "Sub-0.5mm / Sub-0.1mm Legal Elements",
                Page = new PageSetup { LabelWidthMm = 10, LabelHeightMm = 10, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_sub05",
                        XMm = 2.0, YMm = 2.0, WidthMm = 0.30, HeightMm = 0.20, ZIndex = 0,
                        Segments = new List<DataSegment> { DataSegment.Fixed("A") }
                    },
                    new LineElement
                    {
                        Id = "el_sub01",
                        XMm = 4.0, YMm = 4.0, WidthMm = 0.08, HeightMm = 0.05, ZIndex = 1,
                        StrokeThicknessMm = 0.02, IsHorizontal = true
                    },
                    new ImageElement
                    {
                        Id = "el_sub01_img",
                        XMm = 6.0, YMm = 6.0, WidthMm = 0.08, HeightMm = 0.04, ZIndex = 2,
                        KeepAspectRatio = true
                    },
                    new RectElement
                    {
                        Id = "el_ultra_small",
                        XMm = 8.0, YMm = 8.0, WidthMm = 0.005, HeightMm = 0.004, ZIndex = 3,
                        StrokeThicknessMm = 0.001
                    }
                }
            };

            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(1000, 1000); // 100 DIP/mm -> 1 DIP = 0.01 mm

            // 1. Legal < 0.5 mm element can be shrunk below 0.1 mm (0.30 -> 0.05 mm) without hitting 0.5/0.1 floor
            var sub05 = template.Elements[0];
            var sub05Right = controller.GetResizeHandleCenters(sub05, template, surface)[ResizeHandle.Right];
            controller.PointerDown(template, true, sub05Right, surface, undoRedo, selectedElementIndex: 0);
            controller.PointerMove(template, true, new CanvasPoint(sub05Right.X - 25, sub05Right.Y), surface); // -0.25mm => 0.05mm
            var up05 = controller.PointerUp(template, undoRedo);

            Assert.True(up05.Committed);
            Assert.Equal(2.0, sub05.XMm, 2);
            Assert.Equal(0.05, sub05.WidthMm, 2);
            Assert.Equal(0.20, sub05.HeightMm, 2);

            // 2. Legal < 0.1 mm LineElement can be resized via its LineEnd endpoint handle to another < 0.1 mm value (0.08 -> 0.03 mm) without jumping to 0.1 mm
            var sub01 = template.Elements[1];
            var sub01End = controller.GetResizeHandleCenters(sub01, template, surface)[ResizeHandle.LineEnd];
            controller.PointerDown(template, true, sub01End, surface, undoRedo, selectedElementIndex: 1);
            controller.PointerMove(template, true, new CanvasPoint(sub01End.X - 5, sub01End.Y), surface); // -0.05mm => 0.03mm
            var up01 = controller.PointerUp(template, undoRedo);

            Assert.True(up01.Committed);
            Assert.Equal(0.03, sub01.WidthMm, 2);
            Assert.Equal(0.05, sub01.HeightMm, 2);

            // 3. Legal < 0.1 mm ImageElement with KeepAspectRatio=true preserves 2:1 ratio on shrink & reversed drag
            var subImg = Assert.IsType<ImageElement>(template.Elements[2]);
            var imgSe = controller.GetResizeHandleCenters(subImg, template, surface)[ResizeHandle.BottomRight];
            controller.PointerDown(template, true, imgSe, surface, undoRedo, selectedElementIndex: 2);
            controller.PointerMove(template, true, new CanvasPoint(imgSe.X - 4, imgSe.Y - 1), surface); // rawW=0.04 (0.5x) => 0.04 x 0.02
            controller.PointerUp(template, undoRedo);

            Assert.Equal(0.04, subImg.WidthMm, 2);
            Assert.Equal(0.02, subImg.HeightMm, 2);
            Assert.Equal(2.0, subImg.WidthMm / subImg.HeightMm, 2);

            // Reversed corner drag on KeepAspectRatio=true clamps to positive 2:1 (0.02 x 0.01) without flipping
            var imgNw = controller.GetResizeHandleCenters(subImg, template, surface)[ResizeHandle.TopLeft];
            var origRight = subImg.XMm + subImg.WidthMm;
            var origBottom = subImg.YMm + subImg.HeightMm;
            controller.PointerDown(template, true, imgNw, surface, undoRedo, selectedElementIndex: 2);
            controller.PointerMove(template, true, new CanvasPoint(imgNw.X + 200, imgNw.Y + 200), surface);
            controller.PointerUp(template, undoRedo);

            Assert.True(subImg.WidthMm > 0 && subImg.WidthMm < 0.1);
            Assert.True(subImg.HeightMm > 0 && subImg.HeightMm < 0.1);
            Assert.Equal(2.0, subImg.WidthMm / subImg.HeightMm, 2);
            Assert.Equal(origRight, subImg.XMm + subImg.WidthMm, 2);
            Assert.Equal(origBottom, subImg.YMm + subImg.HeightMm, 2);

            // 4. Existing ultra-small positive element (< 0.01 mm, valid via property input) does not jump to 0.1/0.5 mm on reversed drag
            var ultra = template.Elements[3]; // 0.005 x 0.004
            var ultraRight = controller.GetResizeHandleCenters(ultra, template, surface)[ResizeHandle.Right];
            controller.PointerDown(template, true, ultraRight, surface, undoRedo, selectedElementIndex: 3);
            controller.PointerMove(template, true, new CanvasPoint(ultraRight.X - 100, ultraRight.Y), surface);
            controller.PointerUp(template, undoRedo);

            Assert.True(ultra.WidthMm > 0);
            Assert.Equal(0.005, ultra.WidthMm, 4);
            Assert.Equal(8.0, ultra.XMm, 4);

            // 5. Property inspector formatting stays consistent with positive-only input for both >= 0.01 mm and < 0.01 mm
            Assert.Equal("0.05", MainWindow.FormatMmForInspector(0.05));
            Assert.Equal("0.01", MainWindow.FormatMmForInspector(0.01));
            var formattedUltra = MainWindow.FormatMmForInspector(0.005);
            Assert.True(double.TryParse(formattedUltra, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedUltra));
            Assert.Equal(0.005, parsedUltra, 4);
            Assert.True(parsedUltra > 0);
        }

        [Fact]
        public void Resize_AcrossWindowSizesAndCalibrationOffset_MapsMmAccuratelyWithoutMutatingOffset()
        {
            var loaded = CreateResizeTestLoadedTemplate();
            var template = loaded.Template;
            template.CalibrationOffset = new PrintOffset { OffsetXMm = 2.0, OffsetYMm = -1.0 };
            var barcode = template.Elements[1]; // X=12, Y=20, W=40, H=16
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();

            // Window size 1: 800x500 (10 DIP/mm) -> visual X=14, Y=19, right=54 (540 DIP), bottom=35 (350 DIP)
            var size1 = new CanvasSize(800, 500);
            var centers1 = controller.GetResizeHandleCenters(barcode, template, size1);
            Assert.Equal(540, centers1[ResizeHandle.BottomRight].X, 2);
            Assert.Equal(350, centers1[ResizeHandle.BottomRight].Y, 2);

            controller.PointerDown(template, true, centers1[ResizeHandle.BottomRight], size1, undoRedo, selectedElementIndex: 1);
            controller.PointerMove(template, true, new CanvasPoint(590, 390), size1); // +5mm W, +4mm H
            controller.PointerUp(template, undoRedo);

            Assert.Equal(12.0, barcode.XMm, 2);
            Assert.Equal(20.0, barcode.YMm, 2);
            Assert.Equal(45.0, barcode.WidthMm, 2);
            Assert.Equal(20.0, barcode.HeightMm, 2);

            // Window resized to 400x250 (5 DIP/mm)
            var size2 = new CanvasSize(400, 250);
            var centers2 = controller.GetResizeHandleCenters(barcode, template, size2);
            // Visual right = (12 + 45 + 2) * 5 = 295, visual bottom = (20 + 20 - 1) * 5 = 195
            Assert.Equal(295, centers2[ResizeHandle.BottomRight].X, 2);
            Assert.Equal(195, centers2[ResizeHandle.BottomRight].Y, 2);

            controller.PointerDown(template, true, centers2[ResizeHandle.Left], size2, undoRedo, selectedElementIndex: 1);
            controller.PointerMove(template, true, new CanvasPoint(centers2[ResizeHandle.Left].X - 25, centers2[ResizeHandle.Left].Y), size2); // -5mm X, +5mm W
            controller.PointerUp(template, undoRedo);

            Assert.Equal(7.0, barcode.XMm, 2);
            Assert.Equal(50.0, barcode.WidthMm, 2);
            Assert.Equal(2.0, template.CalibrationOffset.OffsetXMm, 2);
            Assert.Equal(-1.0, template.CalibrationOffset.OffsetYMm, 2);
        }

        [Fact]
        public async Task Resize_SupportsSingleUndoRedo_Cancel_ReturnToOrigin_ReadOnlyPrintMode_AndSaveReopen()
        {
            var loaded = CreateResizeTestLoadedTemplate();
            var template = loaded.Template;
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500);

            // 1. Daily print mode is strictly read-only even on handle coordinates
            var seHandle = controller.GetResizeHandleCenters(template.Elements[0], template, surface)[ResizeHandle.BottomRight];
            var roDown = controller.PointerDown(template, isDesignMode: false, seHandle, surface, undoRedo, selectedElementIndex: 0);
            Assert.False(roDown.Handled);
            Assert.Equal(ResizeHandle.None, roDown.ActiveHandle);
            Assert.Equal(30.0, template.Elements[0].WidthMm, 2);
            Assert.Equal(10.0, template.Elements[0].HeightMm, 2);

            // 2. Resize away and back to original -> no undo entry
            controller.PointerDown(template, true, seHandle, surface, undoRedo, selectedElementIndex: 0);
            controller.PointerMove(template, true, new CanvasPoint(seHandle.X + 50, seHandle.Y + 30), surface);
            controller.PointerMove(template, true, seHandle, surface);
            var backUp = controller.PointerUp(template, undoRedo);
            Assert.False(backUp.Committed);
            Assert.False(undoRedo.CanUndo);

            // 3. Cancel mid-resize reverts X/Y/W/H and pushes nothing
            var nwHandle = controller.GetResizeHandleCenters(template.Elements[0], template, surface)[ResizeHandle.TopLeft];
            controller.PointerDown(template, true, nwHandle, surface, undoRedo, selectedElementIndex: 0);
            controller.PointerMove(template, true, new CanvasPoint(nwHandle.X - 30, nwHandle.Y - 20), surface);
            Assert.True(controller.IsResizing);
            controller.CancelInteraction(template, revert: true);
            Assert.False(controller.IsResizing);
            Assert.Equal(10.0, template.Elements[0].XMm, 2);
            Assert.Equal(6.0, template.Elements[0].YMm, 2);
            Assert.Equal(30.0, template.Elements[0].WidthMm, 2);
            Assert.Equal(10.0, template.Elements[0].HeightMm, 2);
            Assert.False(undoRedo.CanUndo);

            // 4. Multi-step single resize -> ONE undo/redo entry
            controller.PointerDown(template, true, nwHandle, surface, undoRedo, selectedElementIndex: 0);
            controller.PointerMove(template, true, new CanvasPoint(nwHandle.X - 10, nwHandle.Y - 10), surface);
            controller.PointerMove(template, true, new CanvasPoint(nwHandle.X - 40, nwHandle.Y - 20), surface);
            Assert.False(undoRedo.CanUndo);
            var up = controller.PointerUp(template, undoRedo);
            Assert.True(up.Committed);
            Assert.True(undoRedo.CanUndo);
            Assert.Equal(6.0, template.Elements[0].XMm, 2);
            Assert.Equal(4.0, template.Elements[0].YMm, 2);
            Assert.Equal(34.0, template.Elements[0].WidthMm, 2);
            Assert.Equal(12.0, template.Elements[0].HeightMm, 2);

            var undone = undoRedo.Undo(template);
            Assert.NotNull(undone);
            Assert.Equal(10.0, undone!.Elements[0].XMm, 2);
            Assert.Equal(6.0, undone.Elements[0].YMm, 2);
            Assert.Equal(30.0, undone.Elements[0].WidthMm, 2);
            Assert.Equal(10.0, undone.Elements[0].HeightMm, 2);
            Assert.False(undoRedo.CanUndo);

            var redone = undoRedo.Redo(undone);
            Assert.NotNull(redone);
            Assert.Equal(6.0, redone!.Elements[0].XMm, 2);
            Assert.Equal(4.0, redone.Elements[0].YMm, 2);
            Assert.Equal(34.0, redone.Elements[0].WidthMm, 2);
            Assert.Equal(12.0, redone.Elements[0].HeightMm, 2);

            // 5. Save and reopen preserves resized dimensions for Text, Barcode, and Image
            loaded.Template = redone;
            var bcSe = controller.GetResizeHandleCenters(loaded.Template.Elements[1], loaded.Template, surface)[ResizeHandle.BottomRight];
            controller.PointerDown(loaded.Template, true, bcSe, surface, undoRedo, selectedElementIndex: 1);
            controller.PointerMove(loaded.Template, true, new CanvasPoint(bcSe.X + 50, bcSe.Y + 40), surface);
            controller.PointerUp(loaded.Template, undoRedo);

            var imgSe = controller.GetResizeHandleCenters(loaded.Template.Elements[2], loaded.Template, surface)[ResizeHandle.BottomRight];
            controller.PointerDown(loaded.Template, true, imgSe, surface, undoRedo, selectedElementIndex: 2);
            controller.PointerMove(loaded.Template, true, new CanvasPoint(imgSe.X + 40, imgSe.Y + 20), surface);
            controller.PointerUp(loaded.Template, undoRedo);

            var tempDir = Path.Combine(AppContext.BaseDirectory, "t24rc2-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var filePath = Path.Combine(tempDir, "resize-test.albl");
            var ct = TestContext.Current.CancellationToken;
            try
            {
                var repo = new AlblTemplateRepository();
                await repo.SaveTemplateAsync(filePath, loaded, null, ct);
                var reopened = await repo.LoadAsync(filePath, ct);

                Assert.Equal(6.0, reopened.Template.Elements[0].XMm, 2);
                Assert.Equal(4.0, reopened.Template.Elements[0].YMm, 2);
                Assert.Equal(34.0, reopened.Template.Elements[0].WidthMm, 2);
                Assert.Equal(12.0, reopened.Template.Elements[0].HeightMm, 2);

                Assert.Equal(45.0, reopened.Template.Elements[1].WidthMm, 2);
                Assert.Equal(20.0, reopened.Template.Elements[1].HeightMm, 2);

                Assert.Equal(20.0, reopened.Template.Elements[2].WidthMm, 2);
                Assert.Equal(10.0, reopened.Template.Elements[2].HeightMm, 2);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }

        [Fact]
        public void PreviewRender_MatchesResizedTextBarcodeAndImage_IncludingSmallBarcodePreview()
        {
            var loaded = CreateResizeTestLoadedTemplate();
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer();
            var controller = new DesignerCanvasInteractionController();
            var undoRedo = new UndoRedoManager();
            var surface = new CanvasSize(800, 500);

            var previewOpts = new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false
            };

            // Isolate ImageElement resize preview check
            var imgOnly = new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "ImgPreview",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    Elements = new List<LabelElement> { loaded.Template.Elements[2] }
                },
                Assets = new Dictionary<string, byte[]>(loaded.Assets, StringComparer.OrdinalIgnoreCase)
            };
            var firstData = expander.Expand(imgOnly.Template, imgOnly.RuntimeState, new PrintExecutionPlan { FixedQuantity = 1 }, SystemClock.Instance).First();

            using var beforeImgBmp = renderer.RenderLabel(imgOnly.Template, firstData, imgOnly.Assets, previewOpts);
            var beforeBounds = FindDarkPixelBounds(beforeImgBmp);

            var seImg = controller.GetResizeHandleCenters(imgOnly.Template.Elements[0], imgOnly.Template, surface)[ResizeHandle.BottomRight];
            controller.PointerDown(imgOnly.Template, true, seImg, surface, undoRedo, selectedElementIndex: 0);
            controller.PointerMove(imgOnly.Template, true, new CanvasPoint(seImg.X + 80, seImg.Y + 40), surface); // 16x8 -> 24x12
            controller.PointerUp(imgOnly.Template, undoRedo);

            using var afterImgBmp = renderer.RenderLabel(imgOnly.Template, firstData, imgOnly.Assets, previewOpts);
            var afterBounds = FindDarkPixelBounds(afterImgBmp);

            Assert.True(afterBounds.MaxX > beforeBounds.MaxX);
            Assert.True(afterBounds.MaxY > beforeBounds.MaxY);

            // Shrink BarcodeElement to small width: preview mode must still render without throwing
            var bcOnly = new LabelTemplate
            {
                Name = "BarcodePreview",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement> { loaded.Template.Elements[1] }
            };
            var bcSe = controller.GetResizeHandleCenters(bcOnly.Elements[0], bcOnly, surface)[ResizeHandle.BottomRight];
            controller.PointerDown(bcOnly, true, bcSe, surface, undoRedo, selectedElementIndex: 0);
            controller.PointerMove(bcOnly, true, new CanvasPoint(bcSe.X - 300, bcSe.Y - 80), surface); // 40x16 -> 10x8
            controller.PointerUp(bcOnly, undoRedo);

            using var smallBcBmp = renderer.RenderLabel(bcOnly, firstData, null, previewOpts);
            Assert.True(smallBcBmp.Width > 0 && smallBcBmp.Height > 0);
        }

        [Fact]
        public void MainWindow_EightHandlesSyncInspectorUndoAndCancelOnModeSwitchOrEscape()
        {
            RunOnStaThread(() =>
            {
                var window = new MainWindow();
                window.LoadDemoSampleTemplateForTest();
                window.SetDesignMode(true);

                var template = window.CurrentLoaded!.Template;
                var el = template.Elements[0]; // X=4, Y=4, W=72, H=10
                var origX = el.XMm;
                var origY = el.YMm;
                var origW = el.WidthMm;
                var origH = el.HeightMm;
                var surface = new CanvasSize(800, 500);

                window.ElementsTreeList.SelectedIndex = 0;

                var captured = true;
                var lostCaptureRaised = false;
                window.IsCanvasMouseCapturedOverride = () => captured;
                window.ReleaseCanvasMouseCaptureOverride = () =>
                {
                    if (!captured) return;
                    captured = false;
                    lostCaptureRaised = true;
                    RaiseLostMouseCapture(window.DesignerCanvasSurface);
                };

                // 1. Resize via BottomRight handle and commit
                var seStart = window.CanvasInteraction.GetResizeHandleCenters(el, template, surface)[ResizeHandle.BottomRight];
                var down = window.CanvasInteraction.PointerDown(template, true, seStart, surface, window.UndoRedo, selectedElementIndex: 0);
                Assert.Equal(ResizeHandle.BottomRight, down.ActiveHandle);

                var move = window.CanvasInteraction.PointerMove(template, true, new CanvasPoint(seStart.X - 100, seStart.Y + 50), surface);
                Assert.True(move.Moved);

                window.CompleteCanvasDrag();

                Assert.True(lostCaptureRaised);
                Assert.Equal(origX, el.XMm, 2);
                Assert.Equal(origY, el.YMm, 2);
                Assert.Equal(origW - 10.0, el.WidthMm, 2);
                Assert.Equal(origH + 5.0, el.HeightMm, 2);
                Assert.Equal((origW - 10.0).ToString("0.##", CultureInfo.InvariantCulture), window.PropWBox.Text);
                Assert.Equal((origH + 5.0).ToString("0.##", CultureInfo.InvariantCulture), window.PropHBox.Text);
                Assert.True(window.UndoRedo.CanUndo);
                Assert.True(window.UndoBtn.IsEnabled);

                // 2. Start another resize, then cancel via Escape/CancelActiveCanvasInteraction -> reverts without committing
                var preCancelW = el.WidthMm;
                var preCancelH = el.HeightMm;
                captured = true;
                lostCaptureRaised = false;
                var eStart = window.CanvasInteraction.GetResizeHandleCenters(el, template, surface)[ResizeHandle.Right];
                window.CanvasInteraction.PointerDown(template, true, eStart, surface, window.UndoRedo, selectedElementIndex: 0);
                window.CanvasInteraction.PointerMove(template, true, new CanvasPoint(eStart.X + 50, eStart.Y), surface);
                Assert.True(window.CanvasInteraction.IsResizing);

                window.CancelActiveCanvasInteraction();

                Assert.True(lostCaptureRaised);
                Assert.False(window.CanvasInteraction.IsResizing);
                Assert.Equal(preCancelW, el.WidthMm, 2);
                Assert.Equal(preCancelH, el.HeightMm, 2);
                Assert.Equal(preCancelW.ToString("0.##", CultureInfo.InvariantCulture), window.PropWBox.Text);

                // 3. Start another resize, then switch to daily print mode -> cancels & reverts without committing
                captured = true;
                lostCaptureRaised = false;
                var nwStart = window.CanvasInteraction.GetResizeHandleCenters(el, template, surface)[ResizeHandle.TopLeft];
                window.CanvasInteraction.PointerDown(template, true, nwStart, surface, window.UndoRedo, selectedElementIndex: 0);
                window.CanvasInteraction.PointerMove(template, true, new CanvasPoint(nwStart.X + 40, nwStart.Y + 20), surface);
                Assert.True(window.CanvasInteraction.IsResizing);

                window.SetDesignMode(false);

                Assert.True(lostCaptureRaised);
                Assert.False(window.CanvasInteraction.IsResizing);
                Assert.Equal(origX, el.XMm, 2);
                Assert.Equal(origY, el.YMm, 2);
                Assert.Equal(preCancelW, el.WidthMm, 2);
                Assert.Equal(preCancelH, el.HeightMm, 2);
                Assert.Equal(preCancelW.ToString("0.##", CultureInfo.InvariantCulture), window.PropWBox.Text);
                Assert.Equal(preCancelH.ToString("0.##", CultureInfo.InvariantCulture), window.PropHBox.Text);
                Assert.Equal(Visibility.Collapsed, window.ResizeHandleTopLeft.Visibility);
                Assert.Equal(Visibility.Collapsed, window.ResizeHandleBottomRight.Visibility);
            });
        }
    }
}
