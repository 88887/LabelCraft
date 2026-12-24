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
using LabelCraft.Rendering.Fonts;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class LayerRenderingAndPrintBackendTests
    {
        private static int CountDarkPixels(SKBitmap bmp)
        {
            int count = 0;
            for (int y = 0; y < bmp.Height; y++)
            {
                for (int x = 0; x < bmp.Width; x++)
                {
                    var c = bmp.GetPixel(x, y);
                    if (c.Red < 128 && c.Green < 128 && c.Blue < 128)
                    {
                        count++;
                    }
                }
            }
            return count;
        }

        [Fact]
        public void TC_LYR_07_DesignPreviewVsPrint1bpp_RespectsVisibilityOpacityAndNeverPrint()
        {
            var tpl = new LabelTemplate
            {
                Name = "LayerRenderTest",
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20, Columns = 1 },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer { Id = "l_preprint", Name = "预印层", IsVisible = true, PrintMode = LayerPrintMode.Never, DesignOpacity = 0.5 },
                    new LabelLayer { Id = "l_hidden_always", Name = "隐藏但打印层", IsVisible = false, PrintMode = LayerPrintMode.Always, DesignOpacity = 1.0 }
                },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "r_pre", LayerId = "l_preprint", XMm = 2, YMm = 2, WidthMm = 12, HeightMm = 12, IsFilled = true, StrokeThicknessMm = 0.5 },
                    new RectElement { Id = "r_prt", LayerId = "l_hidden_always", XMm = 22, YMm = 2, WidthMm = 12, HeightMm = 12, IsFilled = true, StrokeThicknessMm = 0.5 }
                }
            };

            var renderer = new SkiaLabelRenderer();
            var data = new ExpandedLabelData();

            // 1. Design canvas preview: l_preprint is visible (at 50% opacity -> gray ~127), l_hidden_always is hidden (white)
            using (var designBmp = renderer.RenderLabel(tpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Preview,
                IsDesignCanvasPreview = true,
                ThrowOnMissingFont = false
            }))
            {
                var prePixel = designBmp.GetPixel(SkiaLabelRenderer.MmToDots(6, 203), SkiaLabelRenderer.MmToDots(6, 203));
                var prtPixel = designBmp.GetPixel(SkiaLabelRenderer.MmToDots(26, 203), SkiaLabelRenderer.MmToDots(6, 203));
                Assert.InRange(prePixel.Red, 80, 180); // 50% opacity gray on white background
                Assert.Equal(255, prtPixel.Red);       // hidden layer not drawn in design preview
            }

            // 2. Print1bpp: l_preprint (Never) is skipped, l_hidden_always (Always) is printed pure black 1bpp!
            using (var printBmp = renderer.RenderLabel(tpl, data, null, new RenderOptions
            {
                Dpi = 203,
                Mode = RenderMode.Print1bpp,
                IsDesignCanvasPreview = false,
                ThrowOnMissingFont = false
            }))
            {
                var prePixel = printBmp.GetPixel(SkiaLabelRenderer.MmToDots(6, 203), SkiaLabelRenderer.MmToDots(6, 203));
                var prtPixel = printBmp.GetPixel(SkiaLabelRenderer.MmToDots(26, 203), SkiaLabelRenderer.MmToDots(6, 203));
                Assert.Equal(255, prePixel.Red); // Never layer skipped in print
                Assert.Equal(0, prtPixel.Red);   // Always layer printed even when IsVisible=false
            }

            // 3. Single layer thumbnail renders only the requested layer
            using (var thumb = renderer.RenderSingleLayerThumbnail(tpl, "l_preprint", data, null, 44, 32))
            {
                Assert.True(thumb.Width > 0 && thumb.Height > 0);
                Assert.True(CountDarkPixels(thumb) > 0);
            }
        }

        [Fact]
        public void TC_LYR_10_ConditionalNativeBarcode_DoesNotLeakInZpl_AndRowCompressorDoesNotMergeDifferentActiveLayers()
        {
            var tpl = new LabelTemplate
            {
                Name = "CondNativeBarcode",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_flag", DisplayName = "Flag", SdkFieldName = "Flag", SourceType = FieldSourceType.ManualInput }
                },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer { Id = "l_base", Name = "基础层", PrintMode = LayerPrintMode.Always },
                    new LabelLayer { Id = "l_never", Name = "预印条码层", PrintMode = LayerPrintMode.Never },
                    new LabelLayer
                    {
                        Id = "l_cond", Name = "条件条码层", PrintMode = LayerPrintMode.Conditional,
                        PrintWhen = new LayerConditionGroup
                        {
                            Rules = new List<LayerConditionRule>
                            {
                                new LayerConditionRule { SourceName = "Flag", Operator = LayerConditionOperator.Equals, CompareValue = "ON" }
                            }
                        }
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_base", LayerId = "l_base", XMm = 4, YMm = 2, WidthMm = 40, HeightMm = 6,
                        FontFamily = "Arial", FontSizePt = 9, Segments = new List<DataSegment> { DataSegment.Fixed("COMMON") }
                    },
                    new BarcodeElement
                    {
                        Id = "bc_never", LayerId = "l_never", XMm = 4, YMm = 10, WidthMm = 40, HeightMm = 12,
                        Symbology = BarcodeSymbology.Code128, PrintMethod = BarcodePrintMethod.Native, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("NEVER-LEAK") }
                    },
                    new BarcodeElement
                    {
                        Id = "bc_cond", LayerId = "l_cond", XMm = 4, YMm = 10, WidthMm = 40, HeightMm = 12,
                        Symbology = BarcodeSymbology.Code128, PrintMethod = BarcodePrintMethod.Native, ShowHumanReadableText = false,
                        Segments = new List<DataSegment> { DataSegment.Fixed("COND-NATIVE-123") }
                    }
                }
            };

            var rowOn = new PrintRow
            {
                RowIndex = 0,
                Slots = new[] { new ExpandedLabelData { SequenceIndex = 0, FieldValues = new Dictionary<string, string> { ["f_flag"] = "ON" } } }
            };
            var rowOff = new PrintRow
            {
                RowIndex = 1,
                Slots = new[] { new ExpandedLabelData { SequenceIndex = 1, FieldValues = new Dictionary<string, string> { ["f_flag"] = "OFF" } } }
            };
            var rowOff2 = new PrintRow
            {
                RowIndex = 2,
                Slots = new[] { new ExpandedLabelData { SequenceIndex = 2, FieldValues = new Dictionary<string, string> { ["f_flag"] = "OFF" } } }
            };

            // 1. PrintRowRunCompressor MUST NOT merge rowOn and rowOff, MUST merge rowOff and rowOff2
            var expander = new BatchDataExpander();
            var runs = PrintRowRunCompressor.Compress(tpl, expander, new[] { rowOn, rowOff, rowOff2 });
            Assert.Equal(2, runs.Count);
            Assert.Equal(1, runs[0].RepeatCount);
            Assert.Equal(2, runs[1].RepeatCount);

            // 2. ZPL FullFidelityJob: Never barcode never emitted; Conditional native barcode emitted ONLY on rowOn!
            var zplGen = new ZplCommandGenerator(expander);
            var job = new PrintJobContext
            {
                Template = tpl,
                TargetDpi = 203,
                Rows = new[] { rowOn, rowOff }
            };
            var zplText = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(job, 203));
            Assert.DoesNotContain("NEVER-LEAK", zplText, StringComparison.Ordinal);

            // Split into two ^XA..^XZ blocks
            var blocks = zplText.Split(new[] { "^XA" }, StringSplitOptions.RemoveEmptyEntries);
            Assert.Equal(2, blocks.Length);
            Assert.Contains("COND-NATIVE-123", blocks[0], StringComparison.Ordinal);
            Assert.DoesNotContain("COND-NATIVE-123", blocks[1], StringComparison.Ordinal);

            // 3. TSPL also produces 2 distinct PRINT commands (no wrong coalescing)
            var tsplGen = new TsplCommandGenerator(expander);
            var tsplText = Encoding.ASCII.GetString(tsplGen.GenerateFullFidelityJob(job, 203));
            int printCount = tsplText.Split(new[] { "PRINT 1,1" }, StringSplitOptions.None).Length - 1;
            Assert.Equal(2, printCount);
        }

        [Fact]
        public void TC_LYR_11_MissingFontOnNeverOrFalseConditionalLayer_DoesNotBlockRendering()
        {
            var tpl = new LabelTemplate
            {
                Name = "FontLayerTest",
                Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 25, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_show", DisplayName = "Show", SdkFieldName = "Show", SourceType = FieldSourceType.ManualInput }
                },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer { Id = "l_ok", Name = "正常层", PrintMode = LayerPrintMode.Always },
                    new LabelLayer { Id = "l_never", Name = "预印缺字体层", PrintMode = LayerPrintMode.Never },
                    new LabelLayer
                    {
                        Id = "l_cond", Name = "条件缺字体层", PrintMode = LayerPrintMode.Conditional,
                        PrintWhen = new LayerConditionGroup
                        {
                            Rules = new List<LayerConditionRule>
                            {
                                new LayerConditionRule { SourceName = "Show", Operator = LayerConditionOperator.Equals, CompareValue = "YES" }
                            }
                        }
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_ok", LayerId = "l_ok", XMm = 2, YMm = 2, WidthMm = 40, HeightMm = 8,
                        FontFamily = "Arial", FontSizePt = 9, Segments = new List<DataSegment> { DataSegment.Fixed("OK") }
                    },
                    new TextElement
                    {
                        Id = "el_never", LayerId = "l_never", XMm = 2, YMm = 12, WidthMm = 40, HeightMm = 8,
                        FontFamily = "NonExistentFont_XYZ_Never", FontSizePt = 9, Segments = new List<DataSegment> { DataSegment.Fixed("NEVER") }
                    },
                    new TextElement
                    {
                        Id = "el_cond", LayerId = "l_cond", XMm = 2, YMm = 12, WidthMm = 40, HeightMm = 8,
                        FontFamily = "NonExistentFont_XYZ_Cond", FontSizePt = 9, Segments = new List<DataSegment> { DataSegment.Fixed("COND") }
                    }
                }
            };

            var renderer = new SkiaLabelRenderer();

            // Show = NO -> both missing-font layers skipped -> renders without throwing FontMissing
            var dataNo = new ExpandedLabelData { FieldValues = new Dictionary<string, string> { ["f_show"] = "NO" } };
            using (var bmp = renderer.RenderLabel(tpl, dataNo, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = true }))
            {
                Assert.True(bmp.Width > 0);
            }

            // Show = YES -> conditional layer active -> throws FontMissing!
            var dataYes = new ExpandedLabelData { FieldValues = new Dictionary<string, string> { ["f_show"] = "YES" } };
            var ex = Assert.Throws<LabelCraftException>(() =>
                renderer.RenderLabel(tpl, dataYes, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = true }));
            Assert.Equal(LabelCraftErrorCode.FontMissing, ex.ErrorCode);
        }
    }
}
