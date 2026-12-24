using System;
using System.Collections.Generic;
using System.Text;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Layout;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class TextFormattingP0RenderingAndPrintTests
    {
        private static SKBitmap RenderSingleText1bpp(TextElement el, double pageW = 60, double pageH = 30, int dpi = 203, bool throwOnOverflow = false)
        {
            var tpl = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = pageW, LabelHeightMm = pageH },
                Elements = new List<LabelElement> { el }
            };
            var renderer = new SkiaLabelRenderer();
            return renderer.RenderLabel(
                tpl,
                new ExpandedLabelData(),
                new Dictionary<string, byte[]>(),
                new RenderOptions { Mode = RenderMode.Print1bpp, Dpi = dpi, ThrowOnTextOverflow = throwOnOverflow });
        }

        private static (int MinX, int MaxX, int MinY, int MaxY, int BlackCount) MeasureBlackInkBounds(SKBitmap bmp)
        {
            int minX = bmp.Width, maxX = -1, minY = bmp.Height, maxY = -1, count = 0;
            for (var y = 0; y < bmp.Height; y++)
            {
                for (var x = 0; x < bmp.Width; x++)
                {
                    var px = bmp.GetPixel(x, y);
                    // Assert strictly pure 1bpp black or white
                    var isBlack = px.Red == 0 && px.Green == 0 && px.Blue == 0;
                    var isWhite = px.Red == 255 && px.Green == 255 && px.Blue == 255;
                    Assert.True(isBlack || isWhite, $"Non-1bpp grayscale pixel at ({x},{y}): R={px.Red},G={px.Green},B={px.Blue}");
                    if (isBlack)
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
        public void TC_TXT_03_FontEnhancements_ScaleX_LetterSpacing_Underline_Strikethrough_Pure1bpp()
        {
            TextElement MakeBase() => new TextElement
            {
                Id = "t1",
                XMm = 2,
                YMm = 2,
                WidthMm = 55,
                HeightMm = 14,
                FontFamily = "Arial",
                FontSizePt = 10,
                WordWrap = false,
                Segments = new List<DataSegment> { DataSegment.Fixed("ABC123") }
            };

            using var bmpBase = RenderSingleText1bpp(MakeBase());
            var baseBounds = MeasureBlackInkBounds(bmpBase);

            var narrow = MakeBase();
            narrow.FontScaleXPercent = 60;
            using var bmpNarrow = RenderSingleText1bpp(narrow);
            var narrowBounds = MeasureBlackInkBounds(bmpNarrow);
            Assert.True((narrowBounds.MaxX - narrowBounds.MinX) < (baseBounds.MaxX - baseBounds.MinX));

            var wide = MakeBase();
            wide.LetterSpacingMm = 1.5;
            using var bmpSpaced = RenderSingleText1bpp(wide);
            var spacedBounds = MeasureBlackInkBounds(bmpSpaced);
            Assert.True((spacedBounds.MaxX - spacedBounds.MinX) > (baseBounds.MaxX - baseBounds.MinX) + 20);

            var decorated = MakeBase();
            decorated.IsUnderline = true;
            decorated.IsStrikethrough = true;
            using var bmpDeco = RenderSingleText1bpp(decorated);
            var decoBounds = MeasureBlackInkBounds(bmpDeco);
            Assert.True(decoBounds.BlackCount > baseBounds.BlackCount);
            Assert.True(decoBounds.MaxY >= baseBounds.MaxY);
        }

        [Fact]
        public void TC_TXT_04_VerticalAlignment_TopCenterBottom_PositionsInkAccurately()
        {
            TextElement Make(TextVerticalAlignment vAlign) => new TextElement
            {
                Id = "tv",
                XMm = 2,
                YMm = 2,
                WidthMm = 40,
                HeightMm = 20,
                FontFamily = "Arial",
                FontSizePt = 9,
                VerticalAlignment = vAlign,
                Segments = new List<DataSegment> { DataSegment.Fixed("ALIGN") }
            };

            using var bmpTop = RenderSingleText1bpp(Make(TextVerticalAlignment.Top));
            using var bmpCenter = RenderSingleText1bpp(Make(TextVerticalAlignment.Center));
            using var bmpBottom = RenderSingleText1bpp(Make(TextVerticalAlignment.Bottom));

            var bTop = MeasureBlackInkBounds(bmpTop);
            var bCenter = MeasureBlackInkBounds(bmpCenter);
            var bBottom = MeasureBlackInkBounds(bmpBottom);

            Assert.True(bTop.MinY < bCenter.MinY);
            Assert.True(bCenter.MinY < bBottom.MinY);
            Assert.True(bCenter.MaxY < bBottom.MaxY);
        }

        [Fact]
        public void TC_TXT_05_AutoFit_ConvergesWhenWithinFloor_AndValidatorBlocksWhenFloorExceeded()
        {
            var evaluator = new SkiaTextOverflowEvaluator();
            var validator = new LabelValidator(evaluator);
            var media = new PrinterMediaInfo { PrinterName = "P1", IsAvailable = true, DpiX = 203, DpiY = 203 };

            // Long text that overflows at 14pt in a 25x6mm box
            TextElement MakeLong(TextAutoFitMode mode, double? minPt = null, double? minScale = null) => new TextElement
            {
                Id = "af",
                XMm = 2,
                YMm = 2,
                WidthMm = 25,
                HeightMm = 6,
                FontFamily = "Arial",
                FontSizePt = 14,
                WordWrap = false,
                AutoFitMode = mode,
                AutoFitMinFontSizePt = minPt,
                AutoFitMinScaleXPercent = minScale,
                Segments = new List<DataSegment> { DataSegment.Fixed("AUTOFIT-SAMPLE-TEXT") }
            };

            // 1. AutoFit None -> overflow blocked
            var tplNone = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20 }, Elements = new List<LabelElement> { MakeLong(TextAutoFitMode.None) } };
            var resNone = validator.ValidateBeforeExpand(tplNone, media, new Dictionary<string, string>());
            Assert.Contains(resNone.Issues, i => i.ErrorCode == LabelCraftErrorCode.TextOverflow && i.ElementId == "af");

            // 2. ShrinkFontSizeThenScaleX with default floor -> converges without overflow
            var elFit = MakeLong(TextAutoFitMode.ShrinkFontSizeThenScaleX);
            var tplFit = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20 }, Elements = new List<LabelElement> { elFit } };
            var resFit = validator.ValidateBeforeExpand(tplFit, media, new Dictionary<string, string>());
            Assert.True(resFit.IsValid);
            using var bmpFit = RenderSingleText1bpp(elFit, 40, 20, 203, throwOnOverflow: true);
            Assert.True(MeasureBlackInkBounds(bmpFit).BlackCount > 0);

            // 3. Explicit floor too high (minPt=12, minScale=95) -> still overflows -> blocked by LabelValidator
            var elFloorBlocked = MakeLong(TextAutoFitMode.ShrinkFontSizeThenScaleX, minPt: 12, minScale: 95);
            var tplBlocked = new LabelTemplate { Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20 }, Elements = new List<LabelElement> { elFloorBlocked } };
            var resBlocked = validator.ValidateBeforeExpand(tplBlocked, media, new Dictionary<string, string>());
            Assert.Contains(resBlocked.Issues, i => i.ErrorCode == LabelCraftErrorCode.TextOverflow && i.ElementId == "af");
        }

        [Fact]
        public void TC_TXT_06_BorderPaddingInvertOrder_AndZplTsplRasterConsistency()
        {
            var el = new TextElement
            {
                Id = "tb",
                XMm = 2,
                YMm = 2,
                WidthMm = 40,
                HeightMm = 14,
                FontFamily = "Arial",
                FontSizePt = 10,
                Alignment = TextAlignment.Center,
                VerticalAlignment = TextVerticalAlignment.Center,
                InvertColors = true,
                BorderEnabled = true,
                BorderWidthMm = 0.5,
                BorderPaddingMm = 1.0,
                Segments = new List<DataSegment> { DataSegment.Fixed("INVERT") }
            };

            using var bmp = RenderSingleText1bpp(el, 50, 20, 203, throwOnOverflow: true);
            var bounds = MeasureBlackInkBounds(bmp);
            Assert.True(bounds.BlackCount > 1000);

            // Verify white separation band between outer border stroke and inner inverted black fill
            var x0 = SkiaLabelRenderer.MmToDots(el.XMm, 203);
            var y0 = SkiaLabelRenderer.MmToDots(el.YMm, 203);
            var strokePx = Math.Max(1, SkiaLabelRenderer.MmToDots(el.BorderWidthMm, 203));
            var paddingPx = SkiaLabelRenderer.MmToDots(el.BorderPaddingMm, 203);
            var midX = x0 + (SkiaLabelRenderer.MmToDots(el.WidthMm, 203) / 2);

            // Outer border top stroke must be black
            Assert.Equal(0, bmp.GetPixel(midX, y0 + (strokePx / 2)).Red);
            // Padding band between border and inverted box must be white
            Assert.Equal(255, bmp.GetPixel(midX, y0 + strokePx + (paddingPx / 2)).Red);
            // Inside inverted content top margin must be black
            Assert.Equal(0, bmp.GetPixel(midX, y0 + strokePx + paddingPx + 1).Red);

            // Verify ZPL delegates to full-fidelity ^GFA (not ^A0)
            var tpl = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 20 },
                Elements = new List<LabelElement> { el }
            };
            var job = new PrintJobContext
            {
                Template = tpl,
                TargetDpi = 203,
                Rows = new List<PrintRow> { new PrintRow { Slots = new ExpandedLabelData?[] { new ExpandedLabelData() } } }
            };
            var zplGen = new ZplCommandGenerator();
            var zplText = Encoding.ASCII.GetString(zplGen.GenerateJob(job, new PrinterCapability { Dpi = 203 }));
            Assert.Contains("^GFA", zplText, StringComparison.Ordinal);
            Assert.DoesNotContain("^A0", zplText, StringComparison.Ordinal);

            var tsplGen = new TsplCommandGenerator();
            var tsplBytes = tsplGen.GenerateJob(job, new PrinterCapability { Dpi = 203 });
            Assert.Contains("BITMAP", Encoding.ASCII.GetString(tsplBytes), StringComparison.Ordinal);
        }

        [Fact]
        public void TC_TXT_03b_NegativeLetterSpacing_SurrogatePairs_300Dpi_AndRotatedVerticalAlignment()
        {
            // 1. Negative letter spacing remains monotonic in MeasureLineWidth and never draws left of element X
            using (var paint = new SKPaint { Typeface = SKTypeface.FromFamilyName("Arial"), TextSize = 24f })
            {
                var w1 = TextLayoutEngine.MeasureLineWidth("W", paint, -10f);
                var w2 = TextLayoutEngine.MeasureLineWidth("Wi", paint, -10f);
                var w3 = TextLayoutEngine.MeasureLineWidth("Wiii", paint, -10f);
                Assert.True(w2 >= w1 - 1e-4f);
                Assert.True(w3 >= w2 - 1e-4f);
            }

            var negEl = new TextElement
            {
                Id = "neg",
                XMm = 5,
                YMm = 4,
                WidthMm = 40,
                HeightMm = 12,
                FontFamily = "Arial",
                FontSizePt = 10,
                LetterSpacingMm = -0.5,
                Segments = new List<DataSegment> { DataSegment.Fixed("A😀Biii") }
            };
            using var bmp300 = RenderSingleText1bpp(negEl, 60, 25, dpi: 300);
            var b300 = MeasureBlackInkBounds(bmp300);
            var xStartPx = SkiaLabelRenderer.MmToDots(negEl.XMm, 300);
            Assert.True(b300.BlackCount > 0);
            Assert.True(b300.MinX >= xStartPx - 2, $"Ink overflowed left: MinX={b300.MinX}, xStartPx={xStartPx}");

            // 2. Rotated 90° vertical alignment shifts ink along horizontal axis
            TextElement MakeRot(TextVerticalAlignment va) => new TextElement
            {
                Id = "rot",
                XMm = 5,
                YMm = 2,
                WidthMm = 20,
                HeightMm = 20,
                Rotation = RotationDegrees.Deg90,
                FontFamily = "Arial",
                FontSizePt = 9,
                VerticalAlignment = va,
                Segments = new List<DataSegment> { DataSegment.Fixed("ROT") }
            };
            using var rTop = RenderSingleText1bpp(MakeRot(TextVerticalAlignment.Top), 40, 30);
            using var rBot = RenderSingleText1bpp(MakeRot(TextVerticalAlignment.Bottom), 40, 30);
            var rbTop = MeasureBlackInkBounds(rTop);
            var rbBot = MeasureBlackInkBounds(rBot);
            Assert.NotEqual(rbTop.MinX, rbBot.MinX);
        }

        [Fact]
        public async System.Threading.Tasks.Task TC_TXT_05b_IndividualAutoFitModes_AndNet10SdkStrictNonStrictPreview()
        {
            var evaluator = new SkiaTextOverflowEvaluator();
            var validator = new LabelValidator(evaluator);
            var media = new PrinterMediaInfo { PrinterName = "P1", IsAvailable = true, DpiX = 203, DpiY = 203 };

            // ShrinkFontSize alone converges when width allows smaller font
            var elShrinkFont = new TextElement
            {
                Id = "sf",
                XMm = 2,
                YMm = 2,
                WidthMm = 26,
                HeightMm = 7,
                FontFamily = "Arial",
                FontSizePt = 14,
                WordWrap = false,
                AutoFitMode = TextAutoFitMode.ShrinkFontSize,
                Segments = new List<DataSegment> { DataSegment.Fixed("SHRINK-FONT-TEST") }
            };
            Assert.False(evaluator.IsTextOverflow(elShrinkFont, "SHRINK-FONT-TEST", 203));

            // ShrinkScaleX alone converges when horizontal squeeze suffices
            var elShrinkX = new TextElement
            {
                Id = "sx",
                XMm = 2,
                YMm = 2,
                WidthMm = 26,
                HeightMm = 7,
                FontFamily = "Arial",
                FontSizePt = 11,
                WordWrap = false,
                AutoFitMode = TextAutoFitMode.ShrinkScaleX,
                Segments = new List<DataSegment> { DataSegment.Fixed("SHRINK-SCALEX-TEST") }
            };
            Assert.False(evaluator.IsTextOverflow(elShrinkX, "SHRINK-SCALEX-TEST", 203));

            // Net10 LabelCraftClient strict vs non-strict preview on v10 template with TextOverflow (and valid required field)
            var tempDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "LabelCraft_SdkV10_" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(tempDir);
            try
            {
                var path = System.IO.Path.Combine(tempDir, "v10_overflow.albl");
                var tpl = new LabelTemplate
                {
                    Name = "SdkV10",
                    Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20 },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField { Id = "f1", DisplayName = "Code", SdkFieldName = "Code", SourceType = FieldSourceType.ManualInput, IsRequired = true }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t_ov",
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 14,
                            HeightMm = 5,
                            FontFamily = "Arial",
                            FontSizePt = 14,
                            WordWrap = false,
                            IsUnderline = true,
                            AutoFitMode = TextAutoFitMode.ShrinkFontSize,
                            AutoFitMinFontSizePt = 12,
                            Segments = new List<DataSegment> { DataSegment.Field("f1") }
                        }
                    }
                };
                var state = new TemplateRuntimeState();
                state.LastManualValues["f1"] = "INITIAL_KEEP";
                var repo = new LabelCraft.Core.Storage.AlblTemplateRepository();
                await repo.SaveTemplateAsync(path, new LabelCraft.Core.Storage.LoadedTemplate { Template = tpl, RuntimeState = state }, null, TestContext.Current.CancellationToken);

                using var client = new LabelCraft.Sdk.LabelCraftClient();
                var strictRes = await client.RenderPreviewAsync(new LabelCraft.Sdk.SdkPreviewRequest
                {
                    TemplatePath = path,
                    FieldValues = new Dictionary<string, string> { ["Code"] = "VERY-LONG-OVERFLOW-VALUE" },
                    Dpi = 203,
                    Use1bpp = true,
                    StrictValidation = true
                }, TestContext.Current.CancellationToken);
                Assert.False(strictRes.Succeeded);
                Assert.Equal(LabelCraftErrorCode.TextOverflow, strictRes.ErrorCode);

                var lenientRes = await client.RenderPreviewAsync(new LabelCraft.Sdk.SdkPreviewRequest
                {
                    TemplatePath = path,
                    FieldValues = new Dictionary<string, string> { ["Code"] = "VERY-LONG-OVERFLOW-VALUE" },
                    Dpi = 203,
                    Use1bpp = true,
                    StrictValidation = false
                }, TestContext.Current.CancellationToken);
                Assert.True(lenientRes.Succeeded);
                Assert.NotNull(lenientRes.PngBytes);
                Assert.True(lenientRes.PngBytes!.Length > 100);
                // Deduplicated: only 1 TextOverflow warning for element t_ov
                Assert.Single(lenientRes.ValidationErrors, e => e.ErrorCode == LabelCraftErrorCode.TextOverflow && e.ElementId == "t_ov");

                // Runtime state must remain untouched
                var after = await repo.LoadAsync(path, TestContext.Current.CancellationToken);
                Assert.Equal("INITIAL_KEEP", after.RuntimeState.LastManualValues["f1"]);
            }
            finally
            {
                if (System.IO.Directory.Exists(tempDir)) System.IO.Directory.Delete(tempDir, true);
            }
        }
    }
}
