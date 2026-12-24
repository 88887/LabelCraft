using System.Collections.Generic;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class CanvasGroupFormatPainterAndGuidesTests
    {
        [Fact]
        public void TC_CANVAS_06_GuideSnapping_And_GuideManagement()
        {
            var tpl = new LabelTemplate
            {
                Name = "GuideSnap",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "e1", XMm = 5, YMm = 5, WidthMm = 10, HeightMm = 10 }
                }
            };

            var vGuide = CanvasFormatPainterAndOrderService.AddGuide(tpl, GuideOrientation.Vertical, 20.0);
            var hGuide = CanvasFormatPainterAndOrderService.AddGuide(tpl, GuideOrientation.Horizontal, 15.0, isLocked: true);

            // Locked guide cannot move until unlocked
            Assert.False(CanvasFormatPainterAndOrderService.MoveGuide(tpl, hGuide.Id, 25.0));
            Assert.True(CanvasFormatPainterAndOrderService.ToggleGuideLock(tpl, hGuide.Id));
            Assert.True(CanvasFormatPainterAndOrderService.MoveGuide(tpl, hGuide.Id, 25.0));
            Assert.Equal(25.0, hGuide.PositionMm);

            // Drag element near vertical guide at 20.0mm (within 0.5mm tolerance) snaps cleanly
            var snap = CanvasSnapAndEditService.ComputeSnappedPosition(
                tpl,
                movingIndex: 0,
                candidateXMm: 19.7,
                candidateYMm: 24.8,
                new CanvasSnapOptions { SnapToElements = false, SnapToGrid = false, SnapToGuides = true, SnapToleranceMm = 0.5 });

            Assert.True(snap.SnappedX);
            Assert.True(snap.SnappedY);
            Assert.Equal(20.0, snap.XMm, 3);
            Assert.Equal(25.0, snap.YMm, 3);
            Assert.Equal(20.0, snap.GuideVerticalXMm);
            Assert.Equal(25.0, snap.GuideHorizontalYMm);

            Assert.True(CanvasFormatPainterAndOrderService.RemoveGuide(tpl, vGuide.Id));
            Assert.True(CanvasFormatPainterAndOrderService.ClearGuides(tpl));
            Assert.Null(tpl.Guides);
        }

        [Fact]
        public void TC_CANVAS_07_FormatPainter_SameTypeOnly_PreservesContentPositionAndId_And_ZOrder()
        {
            var srcText = new TextElement
            {
                Id = "t_src",
                Name = "文本 1",
                XMm = 5, YMm = 5, WidthMm = 30, HeightMm = 10,
                FontFamily = "Consolas",
                FontSizePt = 14,
                IsBold = true,
                IsUnderline = true,
                InvertColors = true,
                BorderEnabled = true,
                BorderWidthMm = 0.4,
                Segments = new List<DataSegment> { DataSegment.Fixed("SOURCE_TEXT") }
            };
            var dstText = new TextElement
            {
                Id = "t_dst",
                Name = "文本 2",
                XMm = 20, YMm = 25, WidthMm = 40, HeightMm = 12,
                FontFamily = "Arial",
                FontSizePt = 9,
                Segments = new List<DataSegment> { DataSegment.Fixed("KEEP_MY_CONTENT") }
            };
            var rect = new RectElement { Id = "r1", Name = "形状 1", XMm = 10, YMm = 10, WidthMm = 15, HeightMm = 15 };

            var captured = CanvasFormatPainterAndOrderService.CaptureStyle(srcText);
            Assert.NotNull(captured);

            // Cross-type apply is rejected
            Assert.False(CanvasFormatPainterAndOrderService.TryApplyStyle(captured, rect));

            // Same-type apply copies style only, keeping Id, Name, geometry, and Segments untouched
            Assert.True(CanvasFormatPainterAndOrderService.TryApplyStyle(captured, dstText));
            Assert.Equal("t_dst", dstText.Id);
            Assert.Equal("文本 2", dstText.Name);
            Assert.Equal(20, dstText.XMm);
            Assert.Equal("KEEP_MY_CONTENT", dstText.Segments[0].Value);
            Assert.Equal("Consolas", dstText.FontFamily);
            Assert.Equal(14, dstText.FontSizePt);
            Assert.True(dstText.IsBold && dstText.IsUnderline && dstText.InvertColors && dstText.BorderEnabled);

            // Z-Order BringToFront / SendToBack / Undo roundtrip
            var tpl = new LabelTemplate
            {
                Elements = new List<LabelElement> { srcText, dstText, rect }
            };
            srcText.ZIndex = 0; dstText.ZIndex = 1; rect.ZIndex = 2;

            var undo = new UndoRedoManager();
            undo.PushSnapshot(tpl);
            Assert.True(CanvasFormatPainterAndOrderService.BringToFront(tpl, new[] { "t_src" }));
            Assert.Equal(2, srcText.ZIndex);
            Assert.Equal(0, dstText.ZIndex);
            Assert.Equal(1, rect.ZIndex);

            var restored = undo.Undo(tpl);
            Assert.NotNull(restored);
            Assert.Equal(0, restored!.Elements[0].ZIndex);
        }
    }
}
