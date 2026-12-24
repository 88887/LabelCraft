using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class TypographyV14RenderingAndPrintTests
    {
        private static int CountBlackPixelsAndAssertPure1bpp(SKBitmap bmp)
        {
            var black = 0;
            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    var p = bmp.GetPixel(x, y);
                    Assert.True(p == SKColors.Black || p == SKColors.White, $"Non-1bpp pixel at ({x},{y}): {p}");
                    if (p == SKColors.Black) black++;
                }
            }
            return black;
        }

        [Fact]
        public void TC_TYPO_02_03_ParagraphJustifyIndentsAndOverflowStrategies_Consistent1bpp()
        {
            var renderer = new SkiaLabelRenderer();

            // 1) Justify + indents + paragraph spacing renders pure 1bpp
            var paraTpl = new LabelTemplate
            {
                Name = "ParaJustify",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 35 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t_para",
                        XMm = 3, YMm = 3, WidthMm = 54, HeightMm = 28,
                        FontFamily = "Arial", FontSizePt = 8,
                        Alignment = TextAlignment.Justify,
                        FirstLineIndentMm = 3.0, LeftIndentMm = 1.0, RightIndentMm = 1.0, ParagraphSpacingMm = 2.0,
                        WordWrap = true,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Fixed("LabelCraft industrial thermal label printing system supports justified paragraphs.\nSecond paragraph starts here.")
                        }
                    }
                }
            };
            using (var bmp = renderer.RenderLabel(paraTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
            {
                Assert.True(CountBlackPixelsAndAssertPure1bpp(bmp) > 200);
            }

            // 2) OverflowStrategy.Error throws TEXT_OVERFLOW, while Clip and Ellipsis succeed without throwing
            var overflowBase = new TextElement
            {
                Id = "t_ov",
                XMm = 2, YMm = 2, WidthMm = 20, HeightMm = 5,
                FontFamily = "Arial", FontSizePt = 10,
                Alignment = TextAlignment.Justify,
                WordWrap = true,
                OverflowStrategy = TextOverflowStrategy.Error,
                Segments = new List<DataSegment> { DataSegment.Fixed("THIS IS A VERY LONG TEXT THAT WILL DEFINITELY OVERFLOW A TINY 20x5MM BOX") }
            };
            var ovTpl = new LabelTemplate
            {
                Name = "OvTest",
                Page = new PageSetup { LabelWidthMm = 30, LabelHeightMm = 15 },
                Elements = new List<LabelElement> { overflowBase }
            };

            var ex = Assert.Throws<LabelCraftException>(() =>
                renderer.RenderLabel(ovTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnTextOverflow = true }));
            Assert.Equal(LabelCraftErrorCode.TextOverflow, ex.ErrorCode);

            overflowBase.OverflowStrategy = TextOverflowStrategy.Ellipsis;
            using (var bmpEll = renderer.RenderLabel(ovTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnTextOverflow = true }))
            {
                Assert.True(CountBlackPixelsAndAssertPure1bpp(bmpEll) > 50);
            }

            overflowBase.OverflowStrategy = TextOverflowStrategy.Clip;
            using (var bmpClip = renderer.RenderLabel(ovTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnTextOverflow = true }))
            {
                Assert.True(CountBlackPixelsAndAssertPure1bpp(bmpClip) > 50);
            }
        }

        [Fact]
        public void TC_TYPO_04_05_06_07_08_VerticalText_Table_RichText_ArcText_And_ZplRasterFallback()
        {
            var renderer = new SkiaLabelRenderer();
            var expander = new BatchDataExpander();

            var tpl = new LabelTemplate
            {
                Name = "TypoV14AllInOne",
                Page = new PageSetup { LabelWidthMm = 90, LabelHeightMm = 70 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput, DefaultValue = "PN-9001" }
                },
                Elements = new List<LabelElement>
                {
                    // Vertical East Asian text
                    new TextElement
                    {
                        Id = "t_vert",
                        XMm = 2, YMm = 2, WidthMm = 14, HeightMm = 26,
                        FontFamily = "Arial", FontSizePt = 9,
                        IsVerticalText = true,
                        Segments = new List<DataSegment> { DataSegment.Fixed("ABCD\n1234") }
                    },
                    // Rich text with mixed bold/underline/superscript
                    new TextElement
                    {
                        Id = "t_rich",
                        XMm = 20, YMm = 2, WidthMm = 40, HeightMm = 12,
                        FontFamily = "Arial", FontSizePt = 9,
                        RichTextEnabled = true,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { Value = "H", StyleOverride = new SegmentStyleOverride { IsBold = true } },
                            new DataSegment { Value = "2", StyleOverride = new SegmentStyleOverride { BaselineShift = SegmentBaselineShift.Subscript } },
                            new DataSegment { Value = "O ", StyleOverride = new SegmentStyleOverride { IsUnderline = true } },
                            new DataSegment { Value = "TM", StyleOverride = new SegmentStyleOverride { BaselineShift = SegmentBaselineShift.Superscript } }
                        }
                    },
                    // Arc text
                    new TextElement
                    {
                        Id = "t_arc",
                        XMm = 62, YMm = 2, WidthMm = 26, HeightMm = 26,
                        FontFamily = "Arial", FontSizePt = 8,
                        ArcText = new ArcTextOptions
                        {
                            RadiusMm = 10.0,
                            StartAngleDeg = -60.0,
                            Direction = ArcTextDirection.Clockwise,
                            Placement = ArcTextPlacement.Outside
                        },
                        Segments = new List<DataSegment> { DataSegment.Fixed("LABELCRAFT") }
                    },
                    // Table with merged header, invert fill, and field binding
                    new TableElement
                    {
                        Id = "tbl_main",
                        XMm = 2, YMm = 32, WidthMm = 84, HeightMm = 30,
                        ColumnWidthsMm = new List<double> { 24, 60 },
                        RowHeightsMm = new List<double> { 10, 10, 10 },
                        DefaultBorderWidthMm = 0.3,
                        Cells = new List<TableCell>
                        {
                            new TableCell { Row = 0, Column = 0, ColSpan = 2, InvertColors = true, IsBold = true, Alignment = TextAlignment.Center, Segments = new List<DataSegment> { DataSegment.Fixed("SPECIFICATION") } },
                            new TableCell { Row = 1, Column = 0, Segments = new List<DataSegment> { DataSegment.Fixed("PART NO") } },
                            new TableCell { Row = 1, Column = 1, Segments = new List<DataSegment> { DataSegment.Field("f_pn") } }
                        }
                    }
                }
            };

            var expanded = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).ToList();
            using (var bmp = renderer.RenderLabel(tpl, expanded[0], null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
            {
                var black = CountBlackPixelsAndAssertPure1bpp(bmp);
                Assert.True(black > 1000, $"Expected rich v14 elements to render substantial 1bpp ink, got {black}");
            }

            // ZPL automatically falls back to full-fidelity 1bpp ^GFA raster (never silently downgrades to ^A0)
            var rows = expander.PackIntoRows(expanded, 1).ToList();
            var zplBytes = new ZplCommandGenerator(expander, renderer).GenerateJob(
                new PrintJobContext { Template = tpl, Rows = rows, TargetDpi = 203 },
                new PrinterCapability { Dpi = 203 });
            var zpl = Encoding.ASCII.GetString(zplBytes);
            Assert.Contains("^GFA", zpl);
            Assert.DoesNotContain("^A0", zpl);
        }

        [Fact]
        public void TC_TYPO_06_RichText_EnforcesOverflowError_Ellipsis_And_RightAlignment()
        {
            var renderer = new SkiaLabelRenderer();
            var richEl = new TextElement
            {
                Id = "t_rich_ov",
                XMm = 2, YMm = 2, WidthMm = 18, HeightMm = 5,
                FontFamily = "Arial", FontSizePt = 10,
                RichTextEnabled = true,
                OverflowStrategy = TextOverflowStrategy.Error,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "VERY LONG RICH ", StyleOverride = new SegmentStyleOverride { IsBold = true } },
                    new DataSegment { Value = "TEXT THAT MUST OVERFLOW TINY BOX", StyleOverride = new SegmentStyleOverride { IsUnderline = true } }
                }
            };
            var tpl = new LabelTemplate
            {
                Name = "RichOv",
                Page = new PageSetup { LabelWidthMm = 30, LabelHeightMm = 15 },
                Elements = new List<LabelElement> { richEl }
            };

            // Error strategy must throw TextOverflow (never silently clip)
            var ex = Assert.Throws<LabelCraftException>(() =>
                renderer.RenderLabel(tpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnTextOverflow = true }));
            Assert.Equal(LabelCraftErrorCode.TextOverflow, ex.ErrorCode);

            // Large FontSizePt override inside a small base-font box must also trigger TextOverflow
            var largeSegTpl = new LabelTemplate
            {
                Name = "RichLargeSegOv",
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t_large_seg",
                        XMm = 2, YMm = 2, WidthMm = 30, HeightMm = 5,
                        FontFamily = "Arial", FontSizePt = 8,
                        RichTextEnabled = true,
                        OverflowStrategy = TextOverflowStrategy.Error,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { Value = "BIG", StyleOverride = new SegmentStyleOverride { FontSizePt = 24 } }
                        }
                    }
                }
            };
            var largeEx = Assert.Throws<LabelCraftException>(() =>
                renderer.RenderLabel(largeSegTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnTextOverflow = true }));
            Assert.Equal(LabelCraftErrorCode.TextOverflow, largeEx.ErrorCode);

            // ParagraphSpacing causing 2nd paragraph to overflow must make Ellipsis differ from Clip (proving ellipsis glyph is drawn)
            var paraOvEl = new TextElement
            {
                Id = "t_para_ov",
                XMm = 2, YMm = 2, WidthMm = 30, HeightMm = 8,
                FontFamily = "Arial", FontSizePt = 8,
                ParagraphSpacingMm = 5.0,
                RichTextEnabled = true,
                OverflowStrategy = TextOverflowStrategy.Clip,
                Segments = new List<DataSegment> { DataSegment.Fixed("LINE1\nLINE2") }
            };
            var paraOvTpl = new LabelTemplate
            {
                Name = "RichParaOv",
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20 },
                Elements = new List<LabelElement> { paraOvEl }
            };
            byte[] clipBytes;
            using (var bmpClip = renderer.RenderLabel(paraOvTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnTextOverflow = true }))
            {
                CountBlackPixelsAndAssertPure1bpp(bmpClip);
                clipBytes = bmpClip.Bytes;
            }
            paraOvEl.OverflowStrategy = TextOverflowStrategy.Ellipsis;
            using (var bmpEll = renderer.RenderLabel(paraOvTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnTextOverflow = true }))
            {
                Assert.True(CountBlackPixelsAndAssertPure1bpp(bmpEll) > 20);
                Assert.NotEqual(clipBytes, bmpEll.Bytes);
            }

            // Right alignment places ink in the right half of the box
            var alignedEl = new TextElement
            {
                Id = "t_rich_right",
                XMm = 2, YMm = 2, WidthMm = 40, HeightMm = 10,
                FontFamily = "Arial", FontSizePt = 9,
                RichTextEnabled = true,
                Alignment = TextAlignment.Right,
                Segments = new List<DataSegment>
                {
                    new DataSegment { Value = "OK", StyleOverride = new SegmentStyleOverride { IsBold = true } }
                }
            };
            var alignedTpl = new LabelTemplate
            {
                Name = "RichAlign",
                Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 20 },
                Elements = new List<LabelElement> { alignedEl }
            };
            using (var bmpRight = renderer.RenderLabel(alignedTpl, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp }))
            {
                CountBlackPixelsAndAssertPure1bpp(bmpRight);
                var minX = bmpRight.Width;
                for (var y = 0; y < bmpRight.Height; y++)
                    for (var x = 0; x < bmpRight.Width; x++)
                        if (bmpRight.GetPixel(x, y) == SKColors.Black && x < minX) minX = x;
                Assert.True(minX > bmpRight.Width / 2, $"Expected right-aligned rich text ink in right half, got minX={minX}, width={bmpRight.Width}");
            }
        }
    }
}
