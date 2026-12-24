using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class PageMarginsAndPaperAlignmentTests
    {
        private static LabelTemplate CreateMarginTemplate(
            double left,
            double right,
            double top,
            double bottom,
            int columns = 1,
            double colGap = 0,
            bool nativeBarcode = false)
        {
            return new LabelTemplate
            {
                Name = "MarginTest",
                Page = new PageSetup
                {
                    LabelWidthMm = 80,
                    LabelHeightMm = 50,
                    Columns = columns,
                    ColumnGapMm = colGap,
                    RowGapMm = 2,
                    MarginLeftMm = left,
                    MarginRightMm = right,
                    MarginTopMm = top,
                    MarginBottomMm = bottom
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "r_top_left",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 2,
                        YMm = 2,
                        WidthMm = 10,
                        HeightMm = 5,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    },
                    new BarcodeElement
                    {
                        Id = "bc_1",
                        Symbology = BarcodeSymbology.Code128,
                        XMm = 10,
                        YMm = 12,
                        WidthMm = 40,
                        HeightMm = 14,
                        ShowHumanReadableText = true,
                        PrintMethod = nativeBarcode ? BarcodePrintMethod.Native : BarcodePrintMethod.Raster1Bpp,
                        Segments = new List<DataSegment> { DataSegment.Fixed("12345678") }
                    }
                }
            };
        }

        [Fact]
        public async Task T2_5_P2_SchemaVersionV8OnDemand_RoundTrip_AndValidationBoundaries()
        {
            var repo = new AlblTemplateRepository();
            var tempDir = Path.Combine(Path.GetTempPath(), $"labelcraft_t25p2_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                // 1) Zero margins with plain v1 elements stay v1 (backward compatible)
                var zeroTpl = new LabelTemplate
                {
                    Name = "PlainZeroMargin",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "t1", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 10,
                            FontFamily = "Arial", FontSizePt = 9,
                            Segments = new List<DataSegment> { DataSegment.Fixed("PLAIN") }
                        }
                    }
                };
                var zeroPath = Path.Combine(tempDir, "zero.albl");
                await repo.SaveTemplateAsync(zeroPath, new LoadedTemplate { Template = zeroTpl }, ct: TestContext.Current.CancellationToken);
                var loadedZero = await repo.LoadAsync(zeroPath, TestContext.Current.CancellationToken);
                Assert.Equal(TemplateManifest.CurrentSchemaVersion, loadedZero.Manifest.SchemaVersion);
                Assert.False(loadedZero.Template.Page.HasNonZeroMargins);
                Assert.Equal(80.0, loadedZero.Template.Page.TotalPaperWidthMm, 6);
                Assert.Equal(50.0, loadedZero.Template.Page.TotalPaperHeightMm, 6);

                // 2) Non-zero margins bump on-demand to v8 and survive round-trip
                var marginTpl = CreateMarginTemplate(1.0, 1.0, 1.5, 1.5);
                var marginPath = Path.Combine(tempDir, "margin.albl");
                await repo.SaveTemplateAsync(marginPath, new LoadedTemplate { Template = marginTpl }, ct: TestContext.Current.CancellationToken);
                var loadedMargin = await repo.LoadAsync(marginPath, TestContext.Current.CancellationToken);
                Assert.Equal(TemplateManifest.PageMarginsSchemaVersion, loadedMargin.Manifest.SchemaVersion);
                Assert.True(loadedMargin.Template.Page.HasNonZeroMargins);
                Assert.Equal(1.0, loadedMargin.Template.Page.MarginLeftMm, 6);
                Assert.Equal(1.0, loadedMargin.Template.Page.MarginRightMm, 6);
                Assert.Equal(1.5, loadedMargin.Template.Page.MarginTopMm, 6);
                Assert.Equal(1.5, loadedMargin.Template.Page.MarginBottomMm, 6);
                Assert.Equal(82.0, loadedMargin.Template.Page.TotalPaperWidthMm, 6);
                Assert.Equal(53.0, loadedMargin.Template.Page.TotalPaperHeightMm, 6);

                // 3) Negative or NaN margins rejected by LabelValidator
                var validator = new LabelValidator();
                var media = new PrinterMediaInfo { PrinterName = "Zebra", IsAvailable = true, DpiX = 300, DpiY = 300 };
                var badNeg = CreateMarginTemplate(-0.5, 1.0, 1.5, 1.5);
                var resNeg = validator.ValidateBeforeExpand(badNeg, media, new Dictionary<string, string>());
                Assert.False(resNeg.IsValid);
                Assert.Contains(resNeg.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

                var badNan = CreateMarginTemplate(double.NaN, 0, 0, 0);
                var resNan = validator.ValidateBeforeExpand(badNan, media, new Dictionary<string, string>());
                Assert.False(resNan.IsValid);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void T2_5_P2_RenderRow_Zpl_Tspl_Gdi_ApplyPaperMarginsAccuratelyWithoutMutatingRenderLabel()
        {
            // Asymmetric margins: 80x50 template + L=1.0, R=2.0, T=1.5, B=0.5 => Paper 83x52 mm
            var tpl = CreateMarginTemplate(left: 1.0, right: 2.0, top: 1.5, bottom: 0.5, columns: 1, nativeBarcode: true);
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var expanded = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).ToList();
            var rows = expander.PackIntoRows(expanded, 1).ToList();

            const int dpi = 300;
            var opts = new RenderOptions { Dpi = dpi, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false, ThrowOnTextOverflow = false, ThrowOnLowBarcodeClarity = false };

            // 1) RenderLabel stays template size 80x50 mm
            using (var labelBmp = renderer.RenderLabel(tpl, expanded[0], null, opts))
            {
                Assert.Equal(SkiaLabelRenderer.MmToDots(80.0, dpi), labelBmp.Width);
                Assert.Equal(SkiaLabelRenderer.MmToDots(50.0, dpi), labelBmp.Height);
            }

            // 2) RenderRow uses TotalPaperWidthMm x TotalPaperHeightMm (guarded against 1px rounding clip) and shifts elements by MarginLeft/MarginTop
            using (var rowBmp = renderer.RenderRow(tpl, rows[0], null, opts))
            {
                var expectedRowW = Math.Max(
                    SkiaLabelRenderer.MmToDots(83.0, dpi),
                    SkiaLabelRenderer.MmToDots(1.0, dpi) + SkiaLabelRenderer.MmToDots(80.0, dpi) + SkiaLabelRenderer.MmToDots(2.0, dpi));
                var expectedRowH = Math.Max(
                    SkiaLabelRenderer.MmToDots(52.0, dpi),
                    SkiaLabelRenderer.MmToDots(1.5, dpi) + SkiaLabelRenderer.MmToDots(50.0, dpi) + SkiaLabelRenderer.MmToDots(0.5, dpi));
                Assert.Equal(expectedRowW, rowBmp.Width);
                Assert.Equal(expectedRowH, rowBmp.Height);

                // Element r_top_left is at (2mm, 2mm); with L=1.0mm, T=1.5mm it starts at (3mm, 3.5mm)
                var expectedStartX = SkiaLabelRenderer.MmToDots(1.0, dpi) + SkiaLabelRenderer.MmToDots(2.0, dpi);
                var expectedStartY = SkiaLabelRenderer.MmToDots(1.5, dpi) + SkiaLabelRenderer.MmToDots(2.0, dpi);

                // Pixel strictly before expected start must be white, pixel inside rectangle must be black
                Assert.Equal(SKColors.White, rowBmp.GetPixel(expectedStartX - 2, expectedStartY));
                Assert.Equal(SKColors.White, rowBmp.GetPixel(expectedStartX, expectedStartY - 2));
                Assert.Equal(SKColors.Black, rowBmp.GetPixel(expectedStartX + 2, expectedStartY + 2));
            }

            // 3) ZPL GenerateFullFidelityJob (P0): backing liner left/right/bottom margins do NOT shift X or inflate ^PW,
            //    while portrait single-row applies MarginTopMm to Y consistently for both raster ^GFA and hybrid Native barcodes.
            var zplGen = new ZplCommandGenerator(expander, renderer);
            var job = new PrintJobContext { Template = tpl, Rows = rows, TargetDpi = dpi };
            var zplText = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(job, dpi, useRleCompression: true));
            var (expectedZplPw, _) = SkiaLabelRenderer.ComputeRowPixelSize(tpl.Page, dpi, includePageMargins: false);
            var expectedTopShiftY = SkiaLabelRenderer.MmToDots(1.5, dpi);
            Assert.Contains($"^PW{expectedZplPw}", zplText);
            var expectedNativeX = SkiaLabelRenderer.MmToDots(10.0, dpi);
            var expectedNativeY = SkiaLabelRenderer.MmToDots(12.0, dpi) + expectedTopShiftY;
            Assert.Contains($"^FO{expectedNativeX},{expectedNativeY}^BY", zplText);

            // Left/right/bottom margins do NOT affect ZPL output (only MarginTopMm shifts portrait single-row Y)
            var topOnlyMarginTpl = CreateMarginTemplate(left: 0, right: 0, top: 1.5, bottom: 0, columns: 1, nativeBarcode: true);
            var topOnlyZplText = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(
                new PrintJobContext { Template = topOnlyMarginTpl, Rows = rows, TargetDpi = dpi },
                dpi,
                useRleCompression: true));
            Assert.Equal(topOnlyZplText, zplText);

            var zeroMarginTpl = CreateMarginTemplate(left: 0, right: 0, top: 0, bottom: 0, columns: 1, nativeBarcode: true);
            var zeroZplText = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(
                new PrintJobContext { Template = zeroMarginTpl, Rows = rows, TargetDpi = dpi },
                dpi,
                useRleCompression: true));
            var zeroGfa = ParseFirstGfaField(zeroZplText);
            var marginGfa = ParseFirstGfaField(zplText);
            Assert.Equal(zeroGfa.X, marginGfa.X);
            Assert.Equal(zeroGfa.Y + expectedTopShiftY, marginGfa.Y);

            // CalibrationOffset still applies additively with MarginTopMm when non-zero margins are present
            tpl.CalibrationOffset.OffsetXMm = 1.0;
            tpl.CalibrationOffset.OffsetYMm = 0.5;
            var zplWithOffset = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(job, dpi, useRleCompression: true));
            var expectedNativeOffX = SkiaLabelRenderer.MmToDots(10.0, dpi) + SkiaLabelRenderer.MmToDots(1.0, dpi);
            var expectedNativeOffY = SkiaLabelRenderer.MmToDots(12.0, dpi) + SkiaLabelRenderer.MmToDots(0.5, dpi) + expectedTopShiftY;
            Assert.Contains($"^FO{expectedNativeOffX},{expectedNativeOffY}^BY", zplWithOffset);
            tpl.CalibrationOffset.OffsetXMm = 0;
            tpl.CalibrationOffset.OffsetYMm = 0;

            // 4) TSPL GenerateFullFidelityJob (Plan A): SIZE uses effective label grid (80x50 mm) and BITMAP does NOT shift by backing margins
            var tsplGen = new TsplCommandGenerator(expander, renderer);
            var tsplBytes = tsplGen.GenerateFullFidelityJob(job, dpi);
            var tsplAscii = Encoding.ASCII.GetString(tsplBytes);
            Assert.Contains("SIZE 80 mm, 50 mm\r\n", tsplAscii);
            var zeroTsplBytes = tsplGen.GenerateFullFidelityJob(
                new PrintJobContext { Template = zeroMarginTpl, Rows = rows, TargetDpi = dpi },
                dpi);
            Assert.Equal(zeroTsplBytes, tsplBytes);

            // 5) GDI ResolvePaperSize matches 83x52 mm
            var paper83x52 = new PaperSize("83x52", (int)Math.Round(83.0 / 25.4 * 100.0, MidpointRounding.AwayFromZero), (int)Math.Round(52.0 / 25.4 * 100.0, MidpointRounding.AwayFromZero));
            var resolved = WindowsDriverPrintBackend.ResolvePaperSize(new[] { paper83x52 }, tpl.Page.TotalPaperWidthMm, tpl.Page.TotalPaperHeightMm);
            Assert.Same(paper83x52, resolved);

            // 6) Edge-rounding regression (R4 P2): 203 DPI, label 10.07mm + left margin 0.07mm must NOT clip rightmost/bottommost pixel
            var edgeTpl = new LabelTemplate
            {
                Name = "EdgeRounding",
                Page = new PageSetup
                {
                    LabelWidthMm = 10.07,
                    LabelHeightMm = 10.07,
                    Columns = 1,
                    MarginLeftMm = 0.07,
                    MarginRightMm = 0,
                    MarginTopMm = 0.07,
                    MarginBottomMm = 0
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "full_box",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 0,
                        YMm = 0,
                        WidthMm = 10.07,
                        HeightMm = 10.07,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    }
                }
            };
            var edgeRows = expander.PackIntoRows(
                expander.Expand(edgeTpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance),
                1).ToList();
            using (var edgeBmp = renderer.RenderRow(edgeTpl, edgeRows[0], null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false, ThrowOnTextOverflow = false }))
            {
                var expectedEdgeW = SkiaLabelRenderer.MmToDots(0.07, 203) + SkiaLabelRenderer.MmToDots(10.07, 203);
                var expectedEdgeH = SkiaLabelRenderer.MmToDots(0.07, 203) + SkiaLabelRenderer.MmToDots(10.07, 203);
                Assert.True(edgeBmp.Width >= expectedEdgeW);
                Assert.True(edgeBmp.Height >= expectedEdgeH);
                Assert.Equal(SKColors.Black, edgeBmp.GetPixel(expectedEdgeW - 1, expectedEdgeH - 1));
            }

            // 7) Multi-column edge-rounding regression (R5): 203 DPI, 2 cols x 10.08mm, gap 0, left 0, right 0.07mm -> needs 81+81+1 = 163px
            var multiColEdgeTpl = new LabelTemplate
            {
                Name = "MultiColEdgeRounding",
                Page = new PageSetup
                {
                    LabelWidthMm = 10.08,
                    LabelHeightMm = 10.08,
                    Columns = 2,
                    ColumnGapMm = 0,
                    MarginLeftMm = 0,
                    MarginRightMm = 0.07,
                    MarginTopMm = 0,
                    MarginBottomMm = 0
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "full_col_box",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 0,
                        YMm = 0,
                        WidthMm = 10.08,
                        HeightMm = 10.08,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    }
                }
            };
            var multiColRows = expander.PackIntoRows(
                expander.Expand(multiColEdgeTpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 2 }, SystemClock.Instance),
                2).ToList();
            using (var multiColBmp = renderer.RenderRow(multiColEdgeTpl, multiColRows[0], null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false, ThrowOnTextOverflow = false }))
            {
                var col1OriginPx = SkiaLabelRenderer.MmToDots(10.08, 203);
                var labelWPx = SkiaLabelRenderer.MmToDots(10.08, 203);
                var rightMarginPx = SkiaLabelRenderer.MmToDots(0.07, 203);
                Assert.Equal(col1OriginPx + labelWPx + rightMarginPx, multiColBmp.Width);
                Assert.Equal(SKColors.Black, multiColBmp.GetPixel(col1OriginPx + labelWPx - 1, 10));
                Assert.Equal(SKColors.White, multiColBmp.GetPixel(multiColBmp.Width - 1, 10));

                // ZPL ^PW must match the exact multi-column rounding width without backing margins (162 px = 81 + 81)
                var (expectedMultiColZplPw, _) = SkiaLabelRenderer.ComputeRowPixelSize(multiColEdgeTpl.Page, 203, includePageMargins: false);
                Assert.Equal(col1OriginPx + labelWPx, expectedMultiColZplPw);
                var multiColJob = new PrintJobContext
                {
                    Template = multiColEdgeTpl,
                    Rows = multiColRows,
                    TargetDpi = 203
                };
                var multiColZplFull = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(multiColJob, 203));
                var multiColZplLegacy = Encoding.UTF8.GetString(zplGen.GenerateJob(multiColJob, new PrinterCapability { Dpi = 203 }));
                Assert.Contains($"^PW{expectedMultiColZplPw}", multiColZplFull);
                Assert.Contains($"^PW{expectedMultiColZplPw}", multiColZplLegacy);
            }
        }

        [Fact]
        public void T2_5_P2_PlanA_NegativeCalibrationOffset_HandlesNativeBarcodeInBoundsAndCrossBoundaryFallback()
        {
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var zplGen = new ZplCommandGenerator(expander, renderer);
            const int dpi = 300;

            // 1) In-bounds negative offset: bc_1 at (10mm, 12mm) + offset (-2mm, -1mm) => (8mm, 11mm) >= 0 -> stays Native
            var tplInBounds = CreateMarginTemplate(left: 1.0, right: 1.0, top: 1.5, bottom: 1.5, columns: 1, nativeBarcode: true);
            tplInBounds.CalibrationOffset.OffsetXMm = -2.0;
            tplInBounds.CalibrationOffset.OffsetYMm = -1.0;

            var expanded = expander.Expand(tplInBounds, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).ToList();
            var rows = expander.PackIntoRows(expanded, 1).ToList();
            var jobInBounds = new PrintJobContext { Template = tplInBounds, Rows = rows, TargetDpi = dpi };

            var zplFullInBounds = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(jobInBounds, dpi));
            var expectedX = SkiaLabelRenderer.MmToDots(10.0, dpi) + SkiaLabelRenderer.MmToDots(-2.0, dpi);
            var expectedY = SkiaLabelRenderer.MmToDots(12.0, dpi) + SkiaLabelRenderer.MmToDots(-1.0, dpi) + SkiaLabelRenderer.MmToDots(1.5, dpi);
            Assert.Contains($"^FO{expectedX},{expectedY}^BY", zplFullInBounds);

            // Legacy GenerateJob must also honor negative CalibrationOffset (delegates to full-fidelity path instead of clamping ^LH to 0)
            var zplLegacyInBounds = Encoding.UTF8.GetString(zplGen.GenerateJob(jobInBounds, new PrinterCapability { Dpi = dpi }));
            Assert.Equal(zplFullInBounds, zplLegacyInBounds);

            // 2) Cross-boundary negative offset: barcode at X=1.0mm with OffsetX=-2.0mm => final X=-1.0mm < 0
            //    Must fall back to unified 1bpp raster pass instead of emitting clamped ^FO0,...^BY that misaligns with raster elements
            var tplCross = CreateMarginTemplate(left: 1.0, right: 1.0, top: 1.5, bottom: 1.5, columns: 1, nativeBarcode: true);
            var bcCross = tplCross.Elements.OfType<BarcodeElement>().Single();
            bcCross.XMm = 1.0;
            tplCross.CalibrationOffset.OffsetXMm = -2.0;
            tplCross.CalibrationOffset.OffsetYMm = 0.0;

            var jobCross = new PrintJobContext { Template = tplCross, Rows = rows, TargetDpi = dpi };
            var zplCross = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(jobCross, dpi));
            Assert.DoesNotContain("^BY", zplCross);
            Assert.DoesNotContain("^BC", zplCross);
            Assert.Contains("^GFA,", zplCross);
        }

        [Fact]
        public void ZebraZt410_304Dpi_DriverPhysicalOffset36_ReproducesBarTenderFo8AndFo643()
        {
            const int dpi = 304;
            var tpl = new LabelTemplate
            {
                Name = "ZT410_Parity",
                Page = new PageSetup
                {
                    LabelWidthMm = 80,
                    LabelHeightMm = 50,
                    Columns = 1,
                    MarginLeftMm = 1.0,
                    MarginRightMm = 1.0,
                    MarginTopMm = 1.5,
                    MarginBottomMm = 1.5
                },
                Elements = new List<LabelElement>
                {
                    // 2.675 mm @ 304 dpi = 32 dots; 32 + 12 - 36 = 8 dots (^FO8)
                    new RectElement
                    {
                        Id = "left_marker",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 2.675,
                        YMm = 4.0,
                        WidthMm = 5.0,
                        HeightMm = 5.0,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    },
                    // 55.73 mm @ 304 dpi = 667 dots; 667 + 12 - 36 = 643 dots (^FO643)
                    new BarcodeElement
                    {
                        Id = "right_native_bc",
                        Symbology = BarcodeSymbology.Code128,
                        XMm = 55.73,
                        YMm = 10.0,
                        WidthMm = 20.0,
                        HeightMm = 12.0,
                        ShowHumanReadableText = false,
                        PrintMethod = BarcodePrintMethod.Native,
                        Segments = new List<DataSegment> { DataSegment.Fixed("ABC123") }
                    }
                }
            };

            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var zplGen = new ZplCommandGenerator(expander, renderer);
            var expanded = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).ToList();
            var rows = expander.PackIntoRows(expanded, 1).ToList();

            var job = new PrintJobContext
            {
                Template = tpl,
                Rows = rows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 36,
                DriverPhysicalOffsetYDots = 0,
                DriverPaperWidthMm = 82.0
            };

            var (shiftX, shiftY) = ZplCommandGenerator.ComputeHardwareOriginShiftDots(job, dpi);
            Assert.Equal(-24, shiftX);
            Assert.Equal(18, shiftY);

            var expectedYRect = SkiaLabelRenderer.MmToDots(4.0, dpi) + 18;
            var expectedYBc = SkiaLabelRenderer.MmToDots(10.0, dpi) + 18;
            var zplFull = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(job, dpi, useRleCompression: true));
            Assert.Contains($"^FO8,{expectedYRect}^GFA,", zplFull);
            Assert.Contains($"^FO643,{expectedYBc}^BY", zplFull);

            // GenerateJob must delegate when effective offset is negative (-24) and produce identical output
            var zplLegacy = Encoding.UTF8.GetString(zplGen.GenerateJob(job, new PrinterCapability { Dpi = dpi }));
            Assert.Equal(zplFull, zplLegacy);
        }

        [Fact]
        public void ZeroMarginTemplate_With82MmDriverPaperWidth_InfersSymmetricLinerLeftAndMatchesFo8AndFo643()
        {
            const int dpi = 304;
            var tpl = new LabelTemplate
            {
                Name = "ZT410_ZeroMargin_SymmetricDriverPaper",
                Page = new PageSetup
                {
                    LabelWidthMm = 80,
                    LabelHeightMm = 50,
                    Columns = 1
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "left_marker",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 2.675,
                        YMm = 4.0,
                        WidthMm = 5.0,
                        HeightMm = 5.0,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    },
                    new BarcodeElement
                    {
                        Id = "right_native_bc",
                        Symbology = BarcodeSymbology.Code128,
                        XMm = 55.73,
                        YMm = 10.0,
                        WidthMm = 20.0,
                        HeightMm = 12.0,
                        ShowHumanReadableText = false,
                        PrintMethod = BarcodePrintMethod.Native,
                        Segments = new List<DataSegment> { DataSegment.Fixed("ABC123") }
                    }
                }
            };

            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var zplGen = new ZplCommandGenerator(expander, renderer);
            var expanded = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).ToList();
            var rows = expander.PackIntoRows(expanded, 1).ToList();

            var job = new PrintJobContext
            {
                Template = tpl,
                Rows = rows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 36,
                DriverPhysicalOffsetYDots = 0,
                // ZT410 default full printhead stock (104 mm / 4.09 in): must NEVER infer symmetric (104-80)/2 = 12mm (+108 dots) right shift!
                DriverPaperWidthMm = 104.0
            };

            var (shiftX, shiftY) = ZplCommandGenerator.ComputeHardwareOriginShiftDots(job, dpi);
            Assert.Equal(-36, shiftX);
            Assert.Equal(0, shiftY);

            var expectedYBc = SkiaLabelRenderer.MmToDots(10.0, dpi);
            var (expectedGridPw, _) = SkiaLabelRenderer.ComputeRowPixelSize(tpl.Page, dpi, includePageMargins: false);
            var zpl = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(job, dpi, useRleCompression: true));
            Assert.Contains($"^PW{expectedGridPw}", zpl);
            Assert.Contains($"^FO631,{expectedYBc}^BY", zpl);
        }

        [Fact]
        public void ApplyZplMediaDpiResolution_ClearsPhysicalOffsetForGenericTextOnlyAndUnmeasuredDrivers()
        {
            // 1) Generic / Text Only driver must zero out physical offsets
            var genericMedia = new PrinterMediaInfo
            {
                PrinterName = "ZDesigner ZT410-300dpi ZPL",
                IsAvailable = true,
                DpiX = 304,
                DpiY = 304,
                IsHardwareDpiMeasured = true,
                PhysicalOffsetXDots = 36,
                PhysicalOffsetYDots = 12
            };
            ZebraZplPrintBackend.ApplyZplMediaDpiResolution(
                genericMedia,
                new RawPrinterInfo
                {
                    PrinterName = "ZDesigner ZT410-300dpi ZPL",
                    DriverName = "Generic / Text Only",
                    IsAvailable = true
                });
            Assert.Equal(300, genericMedia.DpiX);
            Assert.Equal(300, genericMedia.DpiY);
            Assert.Equal(0, genericMedia.PhysicalOffsetXDots);
            Assert.Equal(0, genericMedia.PhysicalOffsetYDots);

            // 2) Unavailable printer must zero out physical offsets
            var unavailableMedia = new PrinterMediaInfo
            {
                PrinterName = "MissingPrinter",
                IsAvailable = false,
                PhysicalOffsetXDots = 36,
                PhysicalOffsetYDots = 8
            };
            ZebraZplPrintBackend.ApplyZplMediaDpiResolution(
                unavailableMedia,
                new RawPrinterInfo { PrinterName = "MissingPrinter", IsAvailable = false });
            Assert.Equal(0, unavailableMedia.PhysicalOffsetXDots);
            Assert.Equal(0, unavailableMedia.PhysicalOffsetYDots);

            // 3) Real hardware-measured Zebra driver preserves PhysicalOffsetXDots/YDots
            var realZebraMedia = new PrinterMediaInfo
            {
                PrinterName = "ZDesigner ZT410-300dpi ZPL",
                IsAvailable = true,
                DpiX = 304,
                DpiY = 304,
                IsHardwareDpiMeasured = true,
                PhysicalOffsetXDots = 36,
                PhysicalOffsetYDots = 0
            };
            ZebraZplPrintBackend.ApplyZplMediaDpiResolution(
                realZebraMedia,
                new RawPrinterInfo
                {
                    PrinterName = "ZDesigner ZT410-300dpi ZPL",
                    DriverName = "ZDesigner ZT410-300dpi ZPL",
                    IsAvailable = true
                });
            Assert.Equal(304, realZebraMedia.DpiX);
            Assert.Equal(304, realZebraMedia.DpiY);
            Assert.Equal(36, realZebraMedia.PhysicalOffsetXDots);
            Assert.Equal(0, realZebraMedia.PhysicalOffsetYDots);
        }

        [Fact]
        public void HardwareOriginShift_CrossLeftBoundaryBarcodeFallsBackToRaster_AndLandscapeAppliesPostRotateHeadOffset()
        {
            const int dpi = 304;
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var zplGen = new ZplCommandGenerator(expander, renderer);

            // 1) Cross-left-boundary native barcode: X=1.0mm (12 dots) + hwShiftX(-24 dots) = -12 dots < 0 => falls back to 1bpp raster
            var tplCross = CreateMarginTemplate(left: 1.0, right: 1.0, top: 1.5, bottom: 1.5, columns: 1, nativeBarcode: true);
            var bcCross = tplCross.Elements.OfType<BarcodeElement>().Single();
            bcCross.XMm = 1.0;
            var rowsCross = expander.PackIntoRows(
                expander.Expand(tplCross, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance),
                1).ToList();
            var jobCross = new PrintJobContext
            {
                Template = tplCross,
                Rows = rowsCross,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 36,
                DriverPhysicalOffsetYDots = 0
            };
            var zplCross = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(jobCross, dpi, useRleCompression: true));
            Assert.DoesNotContain("^BY", zplCross);
            Assert.DoesNotContain("^BC", zplCross);
            Assert.Contains("^GFA,", zplCross);

            // 2) Landscape 90° clockwise rotation: PostRotateOffsetX/Y shifts strictly along final printhead X/Y axes
            var tplLand = new LabelTemplate
            {
                Name = "LandscapeHeadOffset",
                Page = new PageSetup
                {
                    LabelWidthMm = 60,
                    LabelHeightMm = 40,
                    Columns = 1,
                    Orientation = PageOrientation.Landscape,
                    MarginLeftMm = 2.0,
                    MarginRightMm = 2.0,
                    MarginTopMm = 1.0,
                    MarginBottomMm = 1.0
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "dot",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 10.0,
                        YMm = 10.0,
                        WidthMm = 4.0,
                        HeightMm = 4.0,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    }
                }
            };
            var rowsLand = expander.PackIntoRows(
                expander.Expand(tplLand, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance),
                1).ToList();

            var jobLand = new PrintJobContext
            {
                Template = tplLand,
                Rows = rowsLand,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 36,
                DriverPhysicalOffsetYDots = 10
            };
            // Landscape: linerLeftMm = MarginBottomMm (1.0mm -> 12 dots), shiftX = 12 - 36 = -24;
            // linerTopMm = MarginLeftMm (2.0mm -> 24 dots), shiftY = 24 - 10 = +14.
            var (landShiftX, landShiftY) = ZplCommandGenerator.ComputeHardwareOriginShiftDots(jobLand, dpi);
            Assert.Equal(-24, landShiftX);
            Assert.Equal(14, landShiftY);

            var baseOpts = new RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = false,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false
            };
            var shiftedOpts = new RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = false,
                PostRotateOffsetXPx = landShiftX,
                PostRotateOffsetYPx = landShiftY,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false
            };

            using (var baseBmp = renderer.RenderRow(tplLand, rowsLand[0], null, baseOpts))
            using (var shiftedBmp = renderer.RenderRow(tplLand, rowsLand[0], null, shiftedOpts))
            {
                var (baseMinX, baseMinY) = FindFirstBlackPixel(baseBmp);
                var (shiftedMinX, shiftedMinY) = FindFirstBlackPixel(shiftedBmp);
                Assert.True(baseMinX >= 0 && baseMinY >= 0);
                Assert.Equal(baseMinX + landShiftX, shiftedMinX);
                Assert.Equal(baseMinY + landShiftY, shiftedMinY);
            }
        }

        [Fact]
        public void T2_5_P2_HardwarePhysicalOffset_PositiveCompensation_DoesNotClipRightOrBottomEdgeInPortraitAndLandscape()
        {
            const int dpi = 304;
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var zplGen = new ZplCommandGenerator(expander, renderer);

            // 1) Portrait: MarginLeft=4.0mm (48 dots) > DriverPhysicalOffsetX=12 dots => hwShiftX = +36 dots.
            //    Right-edge rect at X=76..80mm must NOT be clipped on the right.
            var portraitTpl = new LabelTemplate
            {
                Name = "PositiveShiftPortrait",
                Page = new PageSetup
                {
                    LabelWidthMm = 80,
                    LabelHeightMm = 50,
                    Columns = 1,
                    MarginLeftMm = 4.0,
                    MarginRightMm = 0.0,
                    MarginTopMm = 0.0,
                    MarginBottomMm = 0.0
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "right_edge",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 76.0,
                        YMm = 10.0,
                        WidthMm = 4.0,
                        HeightMm = 10.0,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    }
                }
            };
            var rows = expander.PackIntoRows(
                expander.Expand(portraitTpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance),
                1).ToList();

            var portraitJob = new PrintJobContext
            {
                Template = portraitTpl,
                Rows = rows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 12,
                DriverPhysicalOffsetYDots = 0
            };
            var (pShiftX, pShiftY) = ZplCommandGenerator.ComputeHardwareOriginShiftDots(portraitJob, dpi);
            Assert.True(pShiftX > 0);
            Assert.Equal(0, pShiftY);

            var (gridPwPortrait, _) = SkiaLabelRenderer.ComputeRowPixelSize(portraitTpl.Page, dpi, includePageMargins: false);
            using (var bmp = renderer.RenderRow(portraitTpl, rows[0], null, new RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = false,
                PostRotateOffsetXPx = pShiftX,
                PostRotateOffsetYPx = pShiftY,
                ThrowOnMissingFont = false
            }))
            {
                Assert.Equal(gridPwPortrait + pShiftX, bmp.Width);
                // Pixels well past the unexpanded gridPwPortrait boundary must remain black (no right-edge clipping)
                var expectedInsideShiftedRightX = gridPwPortrait + pShiftX - 2;
                var midY = SkiaLabelRenderer.MmToDots(15.0, dpi);
                Assert.True(expectedInsideShiftedRightX > gridPwPortrait);
                Assert.Equal(SKColors.Black, bmp.GetPixel(expectedInsideShiftedRightX, midY));
            }

            var portraitZpl = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(portraitJob, dpi));
            Assert.Contains($"^PW{gridPwPortrait + pShiftX}", portraitZpl);

            // 2) Landscape: MarginBottom=4.0mm (48 dots) > DriverPhysicalOffsetX=12 dots => hwShiftX = +36 dots.
            //    After 90° CW rotation, unrotated top edge (Y=0..4mm) sits at the right edge of finalBitmap and must NOT be clipped.
            var landscapeTpl = new LabelTemplate
            {
                Name = "PositiveShiftLandscape",
                Page = new PageSetup
                {
                    LabelWidthMm = 40,
                    LabelHeightMm = 20,
                    Rows = 1,
                    Columns = 1,
                    MarginLeftMm = 0.0,
                    MarginRightMm = 0.0,
                    MarginTopMm = 0.0,
                    MarginBottomMm = 4.0,
                    Orientation = PageOrientation.Landscape
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "top_becomes_right",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 10.0,
                        YMm = 0.0,
                        WidthMm = 10.0,
                        HeightMm = 4.0,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    }
                }
            };
            var landscapeJob = new PrintJobContext
            {
                Template = landscapeTpl,
                Rows = rows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 12,
                DriverPhysicalOffsetYDots = 0
            };
            var (lShiftX, lShiftY) = ZplCommandGenerator.ComputeHardwareOriginShiftDots(landscapeJob, dpi);
            Assert.True(lShiftX > 0);
            Assert.Equal(0, lShiftY);

            var (gridPwLand, _) = SkiaLabelRenderer.ComputeRowPixelSize(landscapeTpl.Page, dpi, includePageMargins: false);
            using (var bmpLand = renderer.RenderRow(landscapeTpl, rows[0], null, new RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = false,
                PostRotateOffsetXPx = lShiftX,
                PostRotateOffsetYPx = lShiftY,
                ThrowOnMissingFont = false
            }))
            {
                Assert.Equal(gridPwLand + lShiftX, bmpLand.Width);
                // Unrotated Y=0 maps to final X = unrotH - 1 + lShiftX = gridPwLand + lShiftX - 1
                var expectedLandRightX = gridPwLand + lShiftX - 1;
                var expectedLandMidY = SkiaLabelRenderer.MmToDots(15.0, dpi);
                Assert.Equal(SKColors.Black, bmpLand.GetPixel(expectedLandRightX, expectedLandMidY));
            }

            var landscapeZpl = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(landscapeJob, dpi));
            Assert.Contains($"^PW{gridPwLand + lShiftX}", landscapeZpl);

            // 3) Multi-row Portrait positive Y compensation: Rows=2, MarginTop=4.0mm (48 dots) > DriverPhysicalOffsetY=12 dots => hwShiftY = +36 dots.
            //    Bottom-edge element in row 2 must NOT be clipped in RenderRow, and legacy GenerateJob must expand ^LL to cover hwShiftY.
            var multiRowTpl = new LabelTemplate
            {
                Name = "PositiveShiftMultiRowY",
                Page = new PageSetup
                {
                    LabelWidthMm = 40,
                    LabelHeightMm = 20,
                    Rows = 2,
                    Columns = 1,
                    RowGapMm = 2.0,
                    MarginLeftMm = 0.0,
                    MarginRightMm = 0.0,
                    MarginTopMm = 4.0,
                    MarginBottomMm = 0.0
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "bottom_edge",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 10.0,
                        YMm = 16.0,
                        WidthMm = 10.0,
                        HeightMm = 4.0,
                        IsFilled = true,
                        StrokeThicknessMm = 0.2
                    }
                }
            };
            var multiRows = expander.PackIntoRows(
                expander.Expand(multiRowTpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 2 }, SystemClock.Instance),
                2).ToList();
            var multiRowJob = new PrintJobContext
            {
                Template = multiRowTpl,
                Rows = multiRows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 0,
                DriverPhysicalOffsetYDots = 12
            };
            var (mShiftX, mShiftY) = ZplCommandGenerator.ComputeHardwareOriginShiftDots(multiRowJob, dpi);
            Assert.Equal(0, mShiftX);
            Assert.True(mShiftY > 0);

            var (_, gridLlMulti) = SkiaLabelRenderer.ComputeRowPixelSize(multiRowTpl.Page, dpi, includePageMargins: false);
            using (var bmpMulti = renderer.RenderRow(multiRowTpl, multiRows[0], null, new RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = false,
                PostRotateOffsetXPx = mShiftX,
                PostRotateOffsetYPx = mShiftY,
                ThrowOnMissingFont = false
            }))
            {
                Assert.Equal(gridLlMulti + mShiftY, bmpMulti.Height);
                var expectedInsideBottomY = gridLlMulti + mShiftY - 2;
                var midX = SkiaLabelRenderer.MmToDots(15.0, dpi);
                Assert.True(expectedInsideBottomY > gridLlMulti);
                Assert.Equal(SKColors.Black, bmpMulti.GetPixel(midX, expectedInsideBottomY));
            }

            var legacyMultiZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(multiRowJob, new PrinterCapability { Dpi = dpi }));
            Assert.Contains($"^LL{gridLlMulti + mShiftY}", legacyMultiZpl);
            Assert.Contains($"^LH0,{mShiftY}", legacyMultiZpl);
        }

        [Fact]
        public void T2_5_P2_P0_PortraitSingleRowZpl_AppliesMarginTopOffset_WithDriverYZeroAndNonZero_WithoutClippingOrRegressions()
        {
            const int dpi = 304;
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var zplGen = new ZplCommandGenerator(expander, renderer);

            LabelTemplate BuildTemplate(double left, double right, double top, double bottom, int rowsCount = 1, PageOrientation orientation = PageOrientation.Portrait)
            {
                return new LabelTemplate
                {
                    Name = "T2_5_P2_P0_MarginTop",
                    Page = new PageSetup
                    {
                        LabelWidthMm = 80,
                        LabelHeightMm = 50,
                        Rows = rowsCount,
                        Columns = 1,
                        RowGapMm = 2.0,
                        Orientation = orientation,
                        MarginLeftMm = left,
                        MarginRightMm = right,
                        MarginTopMm = top,
                        MarginBottomMm = bottom
                    },
                    Elements = new List<LabelElement>
                    {
                        // Top raster marker: 3.93 mm @ 304 dpi = 47 dots
                        new RectElement
                        {
                            Id = "top_ink",
                            ShapeKind = ShapeKind.Rectangle,
                            XMm = 4.0,
                            YMm = 3.93,
                            WidthMm = 10.0,
                            HeightMm = 2.0,
                            IsFilled = true,
                            StrokeThicknessMm = 0.2
                        },
                        // Bottom raster marker: Y=47.05 mm (563 dots) + H=2.0 mm (24 dots) => exclusive bottom = 587 dots (content height = 540 dots)
                        new RectElement
                        {
                            Id = "bottom_ink",
                            ShapeKind = ShapeKind.Rectangle,
                            XMm = 4.0,
                            YMm = 47.05,
                            WidthMm = 10.0,
                            HeightMm = 2.0,
                            IsFilled = true,
                            StrokeThicknessMm = 0.2
                        },
                        // Hybrid native Code128 barcode
                        new BarcodeElement
                        {
                            Id = "native_bc",
                            Symbology = BarcodeSymbology.Code128,
                            XMm = 25.0,
                            YMm = 12.0,
                            WidthMm = 30.0,
                            HeightMm = 10.0,
                            ShowHumanReadableText = false,
                            PrintMethod = BarcodePrintMethod.Native,
                            Segments = new List<DataSegment> { DataSegment.Fixed("SN123456") }
                        }
                    }
                };
            }

            // 1) Zero-margin baseline (304 dpi, DriverY=0): Y=47, exclusive bottom=587, height=540
            var zeroTpl = BuildTemplate(left: 0, right: 0, top: 0, bottom: 0);
            var zeroRows = expander.PackIntoRows(
                expander.Expand(zeroTpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance),
                1).ToList();
            var zeroJob = new PrintJobContext
            {
                Template = zeroTpl,
                Rows = zeroRows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 0,
                DriverPhysicalOffsetYDots = 0
            };

            Assert.Equal((0, 0), ZplCommandGenerator.ComputeHardwareOriginShiftDots(zeroJob, dpi));

            var (gridPw, gridLl) = SkiaLabelRenderer.ComputeRowPixelSize(zeroTpl.Page, dpi, includePageMargins: false);
            var expectedBcX = SkiaLabelRenderer.MmToDots(25.0, dpi);
            var expectedBcY0 = SkiaLabelRenderer.MmToDots(12.0, dpi);

            var zeroFullZpl = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(zeroJob, dpi, useRleCompression: true));
            Assert.DoesNotContain("^LL", zeroFullZpl);
            Assert.Contains($"^PW{gridPw}", zeroFullZpl);
            var zeroGfa = ParseFirstGfaField(zeroFullZpl);
            Assert.Equal(47, zeroGfa.Y);
            Assert.Equal(540, zeroGfa.Height);
            Assert.Equal(587, zeroGfa.Y + zeroGfa.Height);
            Assert.Contains($"^FO{expectedBcX},{expectedBcY0}^BY", zeroFullZpl);

            var zeroLegacyZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(zeroJob, new PrinterCapability { Dpi = dpi }));
            Assert.Contains($"^PW{gridPw}", zeroLegacyZpl);
            Assert.Contains($"^LL{gridLl}", zeroLegacyZpl);
            Assert.Contains("^LH0,0", zeroLegacyZpl);
            Assert.Contains($"^FO{expectedBcX},{expectedBcY0}^BY", zeroLegacyZpl);

            // 2) Portrait single-row MarginTop=1.5mm (+18 dots @ 304 dpi), DriverY=0:
            //    Y 47 -> 65, exclusive bottom 587 -> 605 (> gridLl 598, no clipping!), X & content height unchanged
            var marginTpl = BuildTemplate(left: 1.0, right: 1.0, top: 1.5, bottom: 1.5);
            var marginJob = new PrintJobContext
            {
                Template = marginTpl,
                Rows = zeroRows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 0,
                DriverPhysicalOffsetYDots = 0
            };

            Assert.Equal((0, 18), ZplCommandGenerator.ComputeHardwareOriginShiftDots(marginJob, dpi));

            var marginFullZpl = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(marginJob, dpi, useRleCompression: true));
            Assert.DoesNotContain("^LL", marginFullZpl);
            Assert.Contains($"^PW{gridPw}", marginFullZpl);
            var marginGfa = ParseFirstGfaField(marginFullZpl);
            Assert.Equal(zeroGfa.X, marginGfa.X);
            Assert.Equal(65, marginGfa.Y);
            Assert.Equal(540, marginGfa.Height);
            Assert.Equal(605, marginGfa.Y + marginGfa.Height);
            Assert.True(marginGfa.Y + marginGfa.Height > gridLl);
            Assert.Contains($"^FO{expectedBcX},{expectedBcY0 + 18}^BY", marginFullZpl);

            var marginLegacyZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(marginJob, new PrinterCapability { Dpi = dpi }));
            Assert.Contains($"^PW{gridPw}", marginLegacyZpl);
            Assert.Contains($"^LL{gridLl + 18}", marginLegacyZpl);
            Assert.Contains("^LH0,18", marginLegacyZpl);
            Assert.Contains($"^FO{expectedBcX},{expectedBcY0}^BY", marginLegacyZpl);

            // 3) Non-zero DriverPhysicalOffsetY with positive net shift (18 - 12 = +6)
            var posDriverYJob = new PrintJobContext
            {
                Template = marginTpl,
                Rows = zeroRows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 0,
                DriverPhysicalOffsetYDots = 12
            };
            Assert.Equal((0, 6), ZplCommandGenerator.ComputeHardwareOriginShiftDots(posDriverYJob, dpi));
            var posDriverYFullZpl = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(posDriverYJob, dpi, useRleCompression: true));
            Assert.DoesNotContain("^LL", posDriverYFullZpl);
            var posDriverYGfa = ParseFirstGfaField(posDriverYFullZpl);
            Assert.Equal(zeroGfa.X, posDriverYGfa.X);
            Assert.Equal(53, posDriverYGfa.Y);
            Assert.Equal(540, posDriverYGfa.Height);
            Assert.Equal(593, posDriverYGfa.Y + posDriverYGfa.Height);
            Assert.Contains($"^FO{expectedBcX},{expectedBcY0 + 6}^BY", posDriverYFullZpl);
            var posDriverYLegacyZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(posDriverYJob, new PrinterCapability { Dpi = dpi }));
            Assert.Contains("^LH0,6", posDriverYLegacyZpl);
            Assert.Contains($"^FO{expectedBcX},{expectedBcY0}^BY", posDriverYLegacyZpl);

            // 4) Non-zero DriverPhysicalOffsetY with negative net shift (18 - 30 = -12): GenerateJob delegates to full-fidelity
            var negDriverYJob = new PrintJobContext
            {
                Template = marginTpl,
                Rows = zeroRows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 0,
                DriverPhysicalOffsetYDots = 30
            };
            Assert.Equal((0, -12), ZplCommandGenerator.ComputeHardwareOriginShiftDots(negDriverYJob, dpi));
            var negDriverYFullZpl = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(negDriverYJob, dpi, useRleCompression: true));
            Assert.DoesNotContain("^LL", negDriverYFullZpl);
            var negDriverYGfa = ParseFirstGfaField(negDriverYFullZpl);
            Assert.Equal(zeroGfa.X, negDriverYGfa.X);
            Assert.Equal(35, negDriverYGfa.Y);
            Assert.Equal(540, negDriverYGfa.Height);
            Assert.Equal(575, negDriverYGfa.Y + negDriverYGfa.Height);
            Assert.Contains($"^FO{expectedBcX},{expectedBcY0 - 12}^BY", negDriverYFullZpl);
            var negDriverYLegacyZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(negDriverYJob, new PrinterCapability { Dpi = dpi }));
            Assert.Equal(negDriverYFullZpl, negDriverYLegacyZpl);

            // 5) Zero margin + non-zero DriverPhysicalOffsetY (0 - 12 = -12)
            var zeroMarginDriverYJob = new PrintJobContext
            {
                Template = zeroTpl,
                Rows = zeroRows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 0,
                DriverPhysicalOffsetYDots = 12
            };
            Assert.Equal((0, -12), ZplCommandGenerator.ComputeHardwareOriginShiftDots(zeroMarginDriverYJob, dpi));

            // 6) Multi-row and Landscape remain unchanged when DriverPhysicalOffsetY=0 (shiftY == 0)
            var multiRowTpl = BuildTemplate(left: 1.0, right: 1.0, top: 1.5, bottom: 1.5, rowsCount: 2, orientation: PageOrientation.Portrait);
            var multiRowJob = new PrintJobContext
            {
                Template = multiRowTpl,
                Rows = zeroRows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 0,
                DriverPhysicalOffsetYDots = 0
            };
            Assert.Equal((0, 0), ZplCommandGenerator.ComputeHardwareOriginShiftDots(multiRowJob, dpi));

            var landscapeTpl = BuildTemplate(left: 1.0, right: 1.0, top: 1.5, bottom: 1.5, rowsCount: 1, orientation: PageOrientation.Landscape);
            var landscapeJob = new PrintJobContext
            {
                Template = landscapeTpl,
                Rows = zeroRows,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 0,
                DriverPhysicalOffsetYDots = 0
            };
            Assert.Equal((0, 0), ZplCommandGenerator.ComputeHardwareOriginShiftDots(landscapeJob, dpi));
        }

        private static (int X, int Y, int Height) ParseFirstGfaField(string zpl)
        {
            var match = Regex.Match(zpl, @"\^FO(\d+),(\d+)\^GFA,(\d+),(\d+),(\d+),");
            Assert.True(match.Success, "Expected ^FOx,y^GFA field in ZPL output.");
            var x = int.Parse(match.Groups[1].Value);
            var y = int.Parse(match.Groups[2].Value);
            var totalBytes = int.Parse(match.Groups[3].Value);
            var bytesPerRow = int.Parse(match.Groups[5].Value);
            Assert.True(bytesPerRow > 0);
            Assert.Equal(0, totalBytes % bytesPerRow);
            return (x, y, totalBytes / bytesPerRow);
        }

        private static (int X, int Y) FindFirstBlackPixel(SKBitmap bitmap)
        {
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var c = bitmap.GetPixel(x, y);
                    if (c.Red < 128 && c.Green < 128 && c.Blue < 128)
                    {
                        return (x, y);
                    }
                }
            }

            return (-1, -1);
        }
    }
}
