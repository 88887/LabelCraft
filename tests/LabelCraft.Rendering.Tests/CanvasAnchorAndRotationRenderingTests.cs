using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class CanvasAnchorAndRotationRenderingTests
    {
        private static (int MinX, int MaxX, int MinY, int MaxY, int DarkCount) FindDarkBounds(SKBitmap bmp)
        {
            int minX = bmp.Width, maxX = -1, minY = bmp.Height, maxY = -1, count = 0;
            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    var p = bmp.GetPixel(x, y);
                    if (p.Red < 128 && p.Green < 128 && p.Blue < 128)
                    {
                        count++;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }
            return (minX, maxX, minY, maxY, count);
        }

        [Fact]
        public void TC_CANVAS_03_NinePointAnchor_PinsBarcodeRightEdge_WhenDynamicContentGrows()
        {
            var renderer = new SkiaLabelRenderer();
            var tpl = new LabelTemplate
            {
                Name = "AnchorRightBarcode",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 30 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_code", DisplayName = "CODE", SourceType = FieldSourceType.ManualInput }
                },
                Elements = new List<LabelElement>
                {
                    new BarcodeElement
                    {
                        Id = "bc1",
                        XMm = 40,
                        YMm = 5,
                        WidthMm = 30,
                        HeightMm = 12,
                        AnchorPoint = ElementAnchorPoint.TopRight,
                        Symbology = BarcodeSymbology.Code128,
                        XDimensionMm = 0.25,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Field("f_code") }
                    }
                }
            };

            var shortData = new ExpandedLabelData { FieldValues = { ["f_code"] = "1234" } };
            var longData = new ExpandedLabelData { FieldValues = { ["f_code"] = "123456789012" } };

            using var bmpShort = renderer.RenderLabel(tpl, shortData, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
            using var bmpLong = renderer.RenderLabel(tpl, longData, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });

            var bShort = FindDarkBounds(bmpShort);
            var bLong = FindDarkBounds(bmpLong);

            Assert.True(bShort.DarkCount > 50 && bLong.DarkCount > bShort.DarkCount);
            // Right edge stays pinned near anchor right (70mm), while left edge expands leftward!
            Assert.True(Math.Abs(bShort.MaxX - bLong.MaxX) <= 12, $"Expected right edge pinned: short={bShort.MaxX}, long={bLong.MaxX}");
            Assert.True(bLong.MinX < bShort.MinX - 20, $"Expected left edge to grow leftward: short={bShort.MinX}, long={bLong.MinX}");
        }

        [Fact]
        public void TC_CANVAS_05_ArbitraryRotation_Pure1bpp_And_ZplAutoFallbackToRaster()
        {
            var renderer = new SkiaLabelRenderer();
            var expander = new BatchDataExpander();

            var tpl = new LabelTemplate
            {
                Name = "ArbRotPrint",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40 },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "r_rot",
                        XMm = 20,
                        YMm = 12,
                        WidthMm = 20,
                        HeightMm = 10,
                        StrokeThicknessMm = 0.6,
                        IsFilled = true,
                        RotationAngleDeg = 30.0
                    },
                    new BarcodeElement
                    {
                        Id = "bc_rot",
                        XMm = 10,
                        YMm = 24,
                        WidthMm = 30,
                        HeightMm = 10,
                        Symbology = BarcodeSymbology.Code128,
                        XDimensionMm = 0.25,
                        PrintMethod = BarcodePrintMethod.Native,
                        RotationAngleDeg = 15.0,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("ROT15") }
                    }
                }
            };

            // 1) Pure 1bpp output without gray anti-aliasing pixels
            using (var bmp = renderer.RenderLabel(tpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
            {
                for (var y = 0; y < bmp.Height; y++)
                {
                    for (var x = 0; x < bmp.Width; x++)
                    {
                        var p = bmp.GetPixel(x, y);
                        Assert.True(p == SKColors.Black || p == SKColors.White, $"Non-1bpp pixel at ({x},{y}): {p}");
                    }
                }
                Assert.True(FindDarkBounds(bmp).DarkCount > 100);
            }

            // 2) ZPL native barcode check falls back to 1bpp raster for arbitrary rotation
            var bc = (BarcodeElement)tpl.Elements[1];
            Assert.False(ZplCommandGenerator.CanUseNativeBarcodeCommand(bc, out var reason));
            Assert.Contains("光栅", reason);

            // 3) ZPL job falls back cleanly to ^GFA
            var expanded = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).ToList();
            var rows = expander.PackIntoRows(expanded, 1).ToList();
            var zplBytes = new ZplCommandGenerator(expander, renderer).GenerateJob(
                new PrintJobContext { Template = tpl, Rows = rows, TargetDpi = 203 },
                new PrinterCapability { Dpi = 203 });
            var zpl = Encoding.ASCII.GetString(zplBytes);
            Assert.Contains("^GFA", zpl);
        }

        [Fact]
        public void TC_CANVAS_06_Guides_NeverPollutePrint1bppBitmap()
        {
            var renderer = new SkiaLabelRenderer();
            var tplWithoutGuides = new LabelTemplate
            {
                Name = "NoGuides",
                Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "r1", XMm = 10, YMm = 10, WidthMm = 15, HeightMm = 10, StrokeThicknessMm = 0.5 }
                }
            };
            var tplWithGuides = new LabelTemplate
            {
                Name = "WithGuides",
                Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30 },
                Guides = new List<CanvasGuide>
                {
                    new CanvasGuide { Id = "g1", Orientation = GuideOrientation.Horizontal, PositionMm = 15.0 },
                    new CanvasGuide { Id = "g2", Orientation = GuideOrientation.Vertical, PositionMm = 20.0, IsLocked = true }
                },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "r1", XMm = 10, YMm = 10, WidthMm = 15, HeightMm = 10, StrokeThicknessMm = 0.5 }
                }
            };

            using var bmpA = renderer.RenderLabel(tplWithoutGuides, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
            using var bmpB = renderer.RenderLabel(tplWithGuides, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });

            Assert.Equal(bmpA.Width, bmpB.Width);
            Assert.Equal(bmpA.Height, bmpB.Height);
            Assert.Equal(bmpA.Bytes, bmpB.Bytes);
        }
    }
}
