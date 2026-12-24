using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Desktop.Services;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class DesignerCanvasInteractionTests
    {
        private static LabelTemplate CreateMultiElementTemplate()
        {
            return new LabelTemplate
            {
                Name = "TC-UI-10 模板",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_text",
                        XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 10, ZIndex = 0,
                        Segments = new List<DataSegment> { DataSegment.Fixed("PN: 123") }
                    },
                    new BarcodeElement
                    {
                        Id = "el_barcode",
                        XMm = 10, YMm = 18, WidthMm = 50, HeightMm = 20, ZIndex = 1,
                        Symbology = BarcodeSymbology.Code128,
                        Segments = new List<DataSegment> { DataSegment.Fixed("123456") }
                    },
                    new LineElement
                    {
                        Id = "el_line",
                        XMm = 2, YMm = 42, WidthMm = 76, HeightMm = 0.5, ZIndex = 2,
                        IsHorizontal = true
                    }
                }
            };
        }

        [Fact]
        public void HitTest_SelectsCorrectElement_AndRespectsZOrderAndEmptySpace()
        {
            var template = CreateMultiElementTemplate();
            // Add an overlapping element on top of el_text with higher ZIndex
            template.Elements.Add(new RectElement
            {
                Id = "el_top",
                XMm = 10, YMm = 6, WidthMm = 20, HeightMm = 6, ZIndex = 5
            });

            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500); // 10 DIP per mm

            // Click on non-overlapping part of el_text (x=6mm, y=6mm -> 60, 60)
            Assert.Equal(0, controller.HitTestElementIndex(template, new CanvasPoint(60, 60), surface));

            // Click on overlap between el_text and el_top (x=15mm, y=8mm -> 150, 80) -> topmost wins
            Assert.Equal(3, controller.HitTestElementIndex(template, new CanvasPoint(150, 80), surface));

            // Click on barcode (x=30mm, y=25mm -> 300, 250)
            Assert.Equal(1, controller.HitTestElementIndex(template, new CanvasPoint(300, 250), surface));

            // Click on thin line (y=42.25mm, slightly off by 0.6mm -> y=43mm -> 430)
            Assert.Equal(2, controller.HitTestElementIndex(template, new CanvasPoint(200, 430), surface));

            // Click on empty space (x=75mm, y=25mm -> 750, 250)
            Assert.Equal(-1, controller.HitTestElementIndex(template, new CanvasPoint(750, 250), surface));
        }

        [Fact]
        public void HitTest_AndVisualRect_RespectCalibrationOffsetWithoutMutatingElementCoords()
        {
            var template = CreateMultiElementTemplate();
            template.CalibrationOffset = new PrintOffset { OffsetXMm = 2.0, OffsetYMm = -1.0 };

            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500); // 10 DIP/mm

            // el_text is at X=4, Y=4; visually at X=6, Y=3 -> rect X=60, Y=30, W=400, H=100
            var rect = controller.GetElementVisualRectOnCanvas(template.Elements[0], template, surface);
            Assert.Equal(60, rect.X, 4);
            Assert.Equal(30, rect.Y, 4);
            Assert.Equal(400, rect.Width, 4);
            Assert.Equal(100, rect.Height, 4);

            // Click at visual left edge x=6.5mm, y=3.5mm -> hits el_text
            Assert.Equal(0, controller.HitTestElementIndex(template, new CanvasPoint(65, 35), surface));
            // Original design coords untouched
            Assert.Equal(4, template.Elements[0].XMm);
            Assert.Equal(4, template.Elements[0].YMm);
        }

        [Fact]
        public void DragElement_ConvertsMmAccurately_AcrossWindowResize()
        {
            var template = CreateMultiElementTemplate();
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();

            // Window size 1: 800x500 (10 DIP/mm)
            var size1 = new CanvasSize(800, 500);
            var down1 = controller.PointerDown(template, isDesignMode: true, new CanvasPoint(200, 250), size1);
            Assert.True(down1.Handled);
            Assert.True(down1.DragStarted);
            Assert.Equal(1, down1.SelectedIndex);

            // Drag +125 DIP X (+12.5mm), -30 DIP Y (-3.0mm)
            var move1 = controller.PointerMove(template, isDesignMode: true, new CanvasPoint(325, 220), size1);
            Assert.True(move1.Moved);
            Assert.Equal(22.5, template.Elements[1].XMm, 2);
            Assert.Equal(15.0, template.Elements[1].YMm, 2);

            var up1 = controller.PointerUp(template, undoRedo);
            Assert.True(up1.Committed);

            // Window resized to 400x250 (5 DIP/mm)
            var size2 = new CanvasSize(400, 250);
            // Barcode is now at X=22.5..72.5, Y=15..35 -> click at X=30mm (150 DIP), Y=20mm (100 DIP)
            var down2 = controller.PointerDown(template, isDesignMode: true, new CanvasPoint(150, 100), size2);
            Assert.Equal(1, down2.SelectedIndex);
            Assert.True(down2.DragStarted);

            // Drag -25 DIP X (-5.0mm), +15 DIP Y (+3.0mm)
            var move2 = controller.PointerMove(template, isDesignMode: true, new CanvasPoint(125, 115), size2);
            Assert.True(move2.Moved);
            Assert.Equal(17.5, template.Elements[1].XMm, 2);
            Assert.Equal(18.0, template.Elements[1].YMm, 2);

            var up2 = controller.PointerUp(template, undoRedo);
            Assert.True(up2.Committed);
        }

        [Fact]
        public void SingleDrag_ProducesSingleUndoAndRedo_AndClickWithoutDragPushesNothing()
        {
            var template = CreateMultiElementTemplate();
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500);

            // 1. Click without moving -> no undo entry
            var clickDown = controller.PointerDown(template, true, new CanvasPoint(100, 80), surface);
            Assert.Equal(0, clickDown.SelectedIndex);
            var clickUp = controller.PointerUp(template, undoRedo);
            Assert.False(clickUp.Committed);
            Assert.False(undoRedo.CanUndo);

            // 2. Single drag with multiple moves -> exactly ONE undo entry
            controller.PointerDown(template, true, new CanvasPoint(100, 80), surface);
            controller.PointerMove(template, true, new CanvasPoint(130, 90), surface);
            controller.PointerMove(template, true, new CanvasPoint(160, 110), surface);
            controller.PointerMove(template, true, new CanvasPoint(200, 140), surface);
            Assert.False(undoRedo.CanUndo); // Not pushed until release

            var dragUp = controller.PointerUp(template, undoRedo);
            Assert.True(dragUp.Committed);
            Assert.True(undoRedo.CanUndo);
            Assert.Equal(14.0, template.Elements[0].XMm, 2);
            Assert.Equal(10.0, template.Elements[0].YMm, 2);

            // Undo once restores original (4, 4) and empties undo stack
            var undone = undoRedo.Undo(template);
            Assert.NotNull(undone);
            Assert.Equal(4.0, undone!.Elements[0].XMm, 2);
            Assert.Equal(4.0, undone.Elements[0].YMm, 2);
            Assert.False(undoRedo.CanUndo);
            Assert.True(undoRedo.CanRedo);

            // Redo once restores dragged (14, 10)
            var redone = undoRedo.Redo(undone);
            Assert.NotNull(redone);
            Assert.Equal(14.0, redone!.Elements[0].XMm, 2);
            Assert.Equal(10.0, redone.Elements[0].YMm, 2);
            Assert.False(undoRedo.CanRedo);
        }

        [Fact]
        public void DailyPrintMode_IsStrictlyReadOnly()
        {
            var template = CreateMultiElementTemplate();
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500);

            var down = controller.PointerDown(template, isDesignMode: false, new CanvasPoint(100, 80), surface);
            Assert.False(down.Handled);
            Assert.False(down.DragStarted);
            Assert.Equal(-1, down.SelectedIndex);

            var move = controller.PointerMove(template, isDesignMode: false, new CanvasPoint(200, 180), surface);
            Assert.False(move.Moved);

            var up = controller.PointerUp(template, undoRedo);
            Assert.False(up.Committed);
            Assert.Equal(4.0, template.Elements[0].XMm);
            Assert.Equal(4.0, template.Elements[0].YMm);
            Assert.False(undoRedo.CanUndo);
        }

        [Fact]
        public void DragBackToOrigin_AndCancelOnModeSwitch_DoNotCommitUndo()
        {
            var template = CreateMultiElementTemplate();
            var undoRedo = new UndoRedoManager();
            var controller = new DesignerCanvasInteractionController();
            var surface = new CanvasSize(800, 500);

            // Drag away then back to origin -> no undo entry
            controller.PointerDown(template, true, new CanvasPoint(100, 80), surface, undoRedo);
            controller.PointerMove(template, true, new CanvasPoint(200, 120), surface);
            controller.PointerMove(template, true, new CanvasPoint(100, 80), surface);
            var up = controller.PointerUp(template, undoRedo);
            Assert.False(up.Committed);
            Assert.False(undoRedo.CanUndo);
            Assert.Equal(4.0, template.Elements[0].XMm, 2);
            Assert.Equal(4.0, template.Elements[0].YMm, 2);

            // Drag in progress, then mode switches to daily print -> reverts & cancels
            controller.PointerDown(template, true, new CanvasPoint(100, 80), surface, undoRedo);
            controller.PointerMove(template, true, new CanvasPoint(180, 130), surface);
            Assert.True(controller.IsDragging);
            controller.CancelDrag(template, revertPosition: true);
            Assert.False(controller.IsDragging);
            Assert.Equal(4.0, template.Elements[0].XMm, 2);
            Assert.Equal(4.0, template.Elements[0].YMm, 2);
            Assert.False(undoRedo.CanUndo);
        }

        [Fact]
        public async Task DraggedPosition_PersistsAcrossSaveAndReopen()
        {
            var tempDir = Path.Combine(AppContext.BaseDirectory, "t24rc1-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var filePath = Path.Combine(tempDir, "drag-test.albl");
            var ct = TestContext.Current.CancellationToken;
            try
            {
                var loaded = new LoadedTemplate { Template = CreateMultiElementTemplate() };
                var undoRedo = new UndoRedoManager();
                var controller = new DesignerCanvasInteractionController();
                var surface = new CanvasSize(800, 500);

                controller.PointerDown(loaded.Template, true, new CanvasPoint(200, 250), surface, undoRedo);
                controller.PointerMove(loaded.Template, true, new CanvasPoint(285, 295), surface);
                var up = controller.PointerUp(loaded.Template, undoRedo);
                Assert.True(up.Committed);

                var repo = new AlblTemplateRepository();
                await repo.SaveTemplateAsync(filePath, loaded, null, ct);

                var reopened = await repo.LoadAsync(filePath, ct);
                Assert.Equal(18.5, reopened.Template.Elements[1].XMm, 2);
                Assert.Equal(22.5, reopened.Template.Elements[1].YMm, 2);
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    Directory.Delete(tempDir, recursive: true);
                }
            }
        }
    }
}
