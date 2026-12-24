using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class PageLayoutP2PipelineAndMigrationTests
    {
        [Fact]
        public void TC_PAGE_03_DefaultsCloneAndMultiRowFormula()
        {
            var def = new PageSetup();
            Assert.Equal(1, def.Rows);
            Assert.Equal(1, def.Columns);
            Assert.Equal(PageOrientation.Portrait, def.Orientation);
            Assert.Equal(LabelPageShape.Rectangle, def.LabelShape);
            Assert.Equal(0.0, def.CornerRadiusMm, 6);
            Assert.Equal(PagePrintOrder.TopLeftHorizontal, def.PrintOrder);
            Assert.False(def.HasP2LayoutFeatures);

            var multi = new PageSetup
            {
                LabelWidthMm = 40,
                LabelHeightMm = 30,
                Rows = 3,
                Columns = 2,
                ColumnGapMm = 2,
                RowGapMm = 1.5,
                MarginLeftMm = 1,
                MarginRightMm = 1,
                MarginTopMm = 2,
                MarginBottomMm = 2,
                Orientation = PageOrientation.Landscape,
                LabelShape = LabelPageShape.RoundedRectangle,
                CornerRadiusMm = 3.0,
                PrintOrder = PagePrintOrder.BottomRightVertical
            };

            Assert.Equal(6, multi.SlotsPerPage);
            Assert.Equal(84.0, multi.TotalPaperWidthMm, 6); // 1 + 40*2 + 2 + 1
            Assert.Equal(97.0, multi.TotalPaperHeightMm, 6); // 2 + 30*3 + 1.5*2 + 2
            Assert.Equal(97.0, multi.EffectivePaperWidthMm, 6); // Landscape swaps output W/H
            Assert.Equal(84.0, multi.EffectivePaperHeightMm, 6);

            var cloned = multi.Clone();
            cloned.Rows = 5;
            cloned.CornerRadiusMm = 1.0;
            Assert.Equal(3, multi.Rows);
            Assert.Equal(3.0, multi.CornerRadiusMm, 6);
        }

        [Fact]
        public async Task TC_PAGE_04_SchemaV9OnDemandBump_AndFailClosedOnVersionMismatchOrFutureVersion()
        {
            // Software version matches latest schema version (0.11.0.0)
            var snap = AppVersionInfo.GetSnapshot();
            Assert.Equal(TemplateManifest.TypographyV14SchemaVersion, TemplateManifest.MaxSupportedSchemaVersion);
            Assert.True(TemplateManifest.MaxSupportedSchemaVersion >= TemplateManifest.PageLayoutP2SchemaVersion);
            Assert.Equal(TemplateManifest.MaxSupportedSchemaVersion, snap.TemplateSchemaVersion);
            Assert.StartsWith($"0.{TemplateManifest.MaxSupportedSchemaVersion}.", snap.FileVersion);

            // Each of the 5 P2 layout features individually bumps schema to v9
            var p2Variants = new[]
            {
                new PageSetup { Rows = 2 },
                new PageSetup { Orientation = PageOrientation.Landscape },
                new PageSetup { LabelShape = LabelPageShape.Ellipse },
                new PageSetup { LabelShape = LabelPageShape.RoundedRectangle, CornerRadiusMm = 2.0 },
                new PageSetup { PrintOrder = PagePrintOrder.TopRightHorizontal }
            };

            foreach (var p in p2Variants)
            {
                var tpl = new LabelTemplate { Name = "p2", Page = p };
                Assert.Equal(TemplateManifest.PageLayoutP2SchemaVersion, TemplateManifest.ComputeRequiredSchemaVersion(tpl));
            }

            // Default P1/v1 stays v1; non-zero margin without P2 stays v8
            Assert.Equal(1, TemplateManifest.ComputeRequiredSchemaVersion(new LabelTemplate()));
            Assert.Equal(8, TemplateManifest.ComputeRequiredSchemaVersion(new LabelTemplate { Page = new PageSetup { MarginLeftMm = 1.0 } }));

            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_P2_V9_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var repo = new AlblTemplateRepository();
                var v9Path = Path.Combine(tempDir, "layout_v9.albl");
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "layout_v9",
                        Page = new PageSetup
                        {
                            LabelWidthMm = 40,
                            LabelHeightMm = 30,
                            Rows = 2,
                            Columns = 2,
                            RowGapMm = 2,
                            ColumnGapMm = 2,
                            Orientation = PageOrientation.Landscape,
                            LabelShape = LabelPageShape.RoundedRectangle,
                            CornerRadiusMm = 2.5,
                            PrintOrder = PagePrintOrder.BottomLeftVertical
                        }
                    }
                };

                await repo.SaveTemplateAsync(v9Path, loaded);
                var reopened = await repo.LoadAsync(v9Path);
                Assert.Equal(9, reopened.Manifest.SchemaVersion);
                Assert.Equal(2, reopened.Template.Page.Rows);
                Assert.Equal(PageOrientation.Landscape, reopened.Template.Page.Orientation);
                Assert.Equal(LabelPageShape.RoundedRectangle, reopened.Template.Page.LabelShape);
                Assert.Equal(2.5, reopened.Template.Page.CornerRadiusMm, 6);
                Assert.Equal(PagePrintOrder.BottomLeftVertical, reopened.Template.Page.PrintOrder);

                // Tamper manifest+template to future version (MaxSupportedSchemaVersion + 1) -> fail-closed TemplateVersionUnsupported
                var futureVer = TemplateManifest.MaxSupportedSchemaVersion + 1;
                var futurePath = Path.Combine(tempDir, $"future_v{futureVer}.albl");
                File.Copy(v9Path, futurePath, true);
                RewriteZipText(futurePath, "manifest.json", s => s.Replace("\"schemaVersion\": 9", $"\"schemaVersion\": {futureVer}"));
                RewriteZipText(futurePath, "template.json", s => s.Replace("\"schemaVersion\": 9", $"\"schemaVersion\": {futureVer}"));

                var exFuture = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(futurePath));
                Assert.Equal(LabelCraftErrorCode.TemplateVersionUnsupported, exFuture.ErrorCode);

                // Tamper manifest+template down to v8 while keeping Rows=2 -> fail-closed TemplateCorrupted
                var downgradePath = Path.Combine(tempDir, "downgraded_v8.albl");
                File.Copy(v9Path, downgradePath, true);
                RewriteZipText(downgradePath, "manifest.json", s => s.Replace("\"schemaVersion\": 9", "\"schemaVersion\": 8"));
                RewriteZipText(downgradePath, "template.json", s => s.Replace("\"schemaVersion\": 9", "\"schemaVersion\": 8"));

                var exDowngrade = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(downgradePath));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exDowngrade.ErrorCode);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_PAGE_05_InvalidEnumsRowsRadiusAndNonFinite_RejectedByValidator()
        {
            var validator = new LabelValidator();
            var media = new PrinterMediaInfo { PrinterName = "Test", IsAvailable = true, DpiX = 300, DpiY = 300, PaperSizeAvailable = true, PaperWidthMm = 80, PaperHeightMm = 50 };

            var badPages = new[]
            {
                new PageSetup { Rows = 0 },
                new PageSetup { Rows = 100000, Columns = 100000 }, // product overflow / exceeds MaxSlotsPerPage
                new PageSetup { Orientation = (PageOrientation)99 },
                new PageSetup { LabelShape = (LabelPageShape)99 },
                new PageSetup { PrintOrder = (PagePrintOrder)99 },
                new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20, LabelShape = LabelPageShape.RoundedRectangle, CornerRadiusMm = 12.0 }, // > min(40,20)/2 = 10
                new PageSetup { LabelShape = LabelPageShape.RoundedRectangle, CornerRadiusMm = -1.0 },
                new PageSetup { LabelShape = LabelPageShape.RoundedRectangle, CornerRadiusMm = double.NaN }
            };

            foreach (var bad in badPages)
            {
                var res = validator.ValidateBeforeExpand(new LabelTemplate { Page = bad }, media, new Dictionary<string, string>());
                Assert.False(res.IsValid);
                Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);
            }
        }

        [Fact]
        public void TC_PAGE_06_AllEightPrintOrders_MapSlotsAccuratelyInNonSquareAndSingleRowColGrids()
        {
            // 2 rows x 3 cols = 6 slots
            var page = new PageSetup { Rows = 2, Columns = 3 };

            var expected = new Dictionary<PagePrintOrder, (int R, int C)[]>
            {
                [PagePrintOrder.TopLeftHorizontal]     = new[] { (0,0), (0,1), (0,2), (1,0), (1,1), (1,2) },
                [PagePrintOrder.TopRightHorizontal]    = new[] { (0,2), (0,1), (0,0), (1,2), (1,1), (1,0) },
                [PagePrintOrder.BottomLeftHorizontal]  = new[] { (1,0), (1,1), (1,2), (0,0), (0,1), (0,2) },
                [PagePrintOrder.BottomRightHorizontal] = new[] { (1,2), (1,1), (1,0), (0,2), (0,1), (0,0) },
                [PagePrintOrder.TopLeftVertical]       = new[] { (0,0), (1,0), (0,1), (1,1), (0,2), (1,2) },
                [PagePrintOrder.TopRightVertical]      = new[] { (0,2), (1,2), (0,1), (1,1), (0,0), (1,0) },
                [PagePrintOrder.BottomLeftVertical]    = new[] { (1,0), (0,0), (1,1), (0,1), (1,2), (0,2) },
                [PagePrintOrder.BottomRightVertical]   = new[] { (1,2), (0,2), (1,1), (0,1), (1,0), (0,0) }
            };

            foreach (var kv in expected)
            {
                page.PrintOrder = kv.Key;
                for (var s = 0; s < 6; s++)
                {
                    Assert.Equal(kv.Value[s], page.ComputeSlotGridPosition(s));
                }
            }

            // Pack 5 labels into 2x3 page -> 1 page with 6 slots, last slot null (blank trailing)
            var expander = new BatchDataExpander();
            var expanded = Enumerable.Range(0, 5)
                .Select(i => new ExpandedLabelData { FieldValues = new Dictionary<string, string> { ["SN"] = i.ToString() } })
                .ToList();
            var pages = expander.PackIntoRows(expanded, page.SlotsPerPage).ToList();
            Assert.Single(pages);
            Assert.Equal(6, pages[0].Slots.Length);
            Assert.Null(pages[0].Slots[5]);
        }

        [Fact]
        public void TC_PAGE_07_LandscapeRotationAndMultiRowTsplZplDimensionsAlign()
        {
            var tpl = new LabelTemplate
            {
                Name = "p2_rot",
                Page = new PageSetup
                {
                    LabelWidthMm = 40,
                    LabelHeightMm = 20,
                    Rows = 2,
                    Columns = 1,
                    RowGapMm = 2,
                    MarginLeftMm = 1,
                    MarginRightMm = 1,
                    MarginTopMm = 1,
                    MarginBottomMm = 1,
                    Orientation = PageOrientation.Landscape
                },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "r1", XMm = 2, YMm = 2, WidthMm = 10, HeightMm = 5 }
                }
            };

            // Unrotated paper: 42 x 44 mm -> Landscape swaps to 44 x 42 mm
            Assert.Equal(44.0, tpl.Page.EffectivePaperWidthMm, 6);
            Assert.Equal(42.0, tpl.Page.EffectivePaperHeightMm, 6);

            var renderer = new SkiaLabelRenderer();
            var (pw, ph) = SkiaLabelRenderer.ComputeRowPixelSize(tpl.Page, 203);
            var row = new PrintRow { Slots = new ExpandedLabelData?[] { new ExpandedLabelData(), new ExpandedLabelData() } };
            using (var bmp = renderer.RenderRow(tpl, row, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false }))
            {
                Assert.Equal(pw, bmp.Width);
                Assert.Equal(ph, bmp.Height);
                Assert.True(bmp.Width > bmp.Height); // 44mm > 42mm
            }

            // TSPL multi-row (Plan A): SIZE uses effective swapped label-grid dimensions (42 x 40 mm, excluding backing margins)
            // and omits GAP without explicit override (intra-page RowGapMm not leaked, printer sensor preserved) while enabling SET TEAR ON
            var tsplGen = new TsplCommandGenerator(new BatchDataExpander(), renderer);
            var job = new PrintJobContext { PrinterName = "TSC", Template = tpl, Rows = new[] { row }, TargetDpi = 203 };
            var tsplText = Encoding.ASCII.GetString(tsplGen.GenerateFullFidelityJob(job, 203));
            Assert.Contains("SIZE 42 mm, 40 mm", tsplText);
            Assert.DoesNotContain("GAP ", tsplText);
            Assert.Contains("SET TEAR ON\r\n", tsplText);

            // ZPL Landscape (Plan A): ^PW matches rotated label-grid width (excluding backing margins)
            var (zplPw, _) = SkiaLabelRenderer.ComputeRowPixelSize(tpl.Page, 203, includePageMargins: false);
            var zplGen = new ZplCommandGenerator(new BatchDataExpander(), renderer);
            var zplText = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(job, 203));
            Assert.Contains($"^PW{zplPw}", zplText);
        }

        [Theory]
        [InlineData(203)]
        [InlineData(300)]
        public void TC_PAGE_07_Gdi_Landscape2x3_AsymmetricMarginsGapsCalibrationAndOrigin_InkAndBlankSlotAlign(int dpi)
        {
            var (tpl, pages) = CreateLandscape2x3Fixture();
            const int driverOffsetX = 10;
            const int driverOffsetY = 6;

            // Independent paper geometry:
            // Unrotated grid: W = 3*30 + 2*2.5 = 95.0 mm, H = 2*20 + 3.5 = 43.5 mm
            // Unrotated paper: W = 1.5 + 95.0 + 2.5 = 99.0 mm, H = 3.0 + 43.5 + 4.0 = 50.5 mm
            // Landscape 90° CW swaps paper to 50.5 x 99.0 mm
            Assert.Equal(50.5, tpl.Page.EffectivePaperWidthMm, 6);
            Assert.Equal(99.0, tpl.Page.EffectivePaperHeightMm, 6);

            var expectedGridW = Math.Max(
                IndependentMmToDots(95.0, dpi),
                IndependentMmToDots(2 * (30.0 + 2.5), dpi) + IndependentMmToDots(30.0, dpi));
            var expectedGridH = Math.Max(
                IndependentMmToDots(43.5, dpi),
                IndependentMmToDots(1 * (20.0 + 3.5), dpi) + IndependentMmToDots(20.0, dpi));
            var expectedUnrotPaperW = Math.Max(
                IndependentMmToDots(99.0, dpi),
                IndependentMmToDots(1.5, dpi) + expectedGridW + IndependentMmToDots(2.5, dpi));
            var expectedUnrotPaperH = Math.Max(
                IndependentMmToDots(50.5, dpi),
                IndependentMmToDots(3.0, dpi) + expectedGridH + IndependentMmToDots(4.0, dpi));
            var expectedFullW = expectedUnrotPaperH;
            var expectedFullH = expectedUnrotPaperW;

            // GDI ResolvePaperSize uses swapped EffectivePaperWidthMm x EffectivePaperHeightMm once
            var matchingPaper = new PaperSize(
                "50.5x99",
                (int)Math.Round(50.5 / 25.4 * 100.0, MidpointRounding.AwayFromZero),
                (int)Math.Round(99.0 / 25.4 * 100.0, MidpointRounding.AwayFromZero));
            var resolvedPaper = WindowsDriverPrintBackend.ResolvePaperSize(
                new[] { matchingPaper },
                tpl.Page.EffectivePaperWidthMm,
                tpl.Page.EffectivePaperHeightMm);
            Assert.Same(matchingPaper, resolvedPaper);

            // GDI physical origin cancels driver hardware physical offset
            var gdiOrigin = WindowsDriverPrintBackend.ComputePhysicalOriginOffsetPx(
                driverOffsetX,
                driverOffsetY,
                hardMarginXHundredthsInch: 0f,
                hardMarginYHundredthsInch: 0f,
                dpiX: dpi,
                dpiY: dpi);
            Assert.Equal((-driverOffsetX, -driverOffsetY), gdiOrigin);

            var renderer = new SkiaLabelRenderer();
            var opts = new RenderOptions
            {
                Dpi = dpi,
                Mode = RenderMode.Print1bpp,
                ApplyPageMargins = true,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false
            };

            var expectedInkW = IndependentMmToDots(4.0, dpi); // unrotated H=4mm becomes rotated W
            var expectedInkH = IndependentMmToDots(8.0, dpi); // unrotated W=8mm becomes rotated H
            var expectedSlot0 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 0, gridCol: 0, dpi, includePageMargins: true, postOffsetX: 0, postOffsetY: 0);
            var expectedSlot4 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 1, gridCol: 1, dpi, includePageMargins: true, postOffsetX: 0, postOffsetY: 0);
            var expectedSlot5 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 1, gridCol: 2, dpi, includePageMargins: true, postOffsetX: 0, postOffsetY: 0);

            // Page 0 (full 6 slots): verify dimensions, single 90° CW rotation, first & last slot ink, and ToGdiBitmap preservation
            using (var fullBmp = renderer.RenderRow(tpl, pages[0], null, opts))
            {
                Assert.Equal(expectedFullW, fullBmp.Width);
                Assert.Equal(expectedFullH, fullBmp.Height);

                var slot0Ink = FindInkBoundsInRegion(
                    (x, y) => IsSkBlack(fullBmp, x, y),
                    expectedSlot0.MinX - 4, expectedSlot0.MinY - 4, expectedSlot0.MaxX + 4, expectedSlot0.MaxY + 4,
                    fullBmp.Width, fullBmp.Height);
                Assert.True(slot0Ink.Found);
                Assert.Equal(expectedSlot0, (slot0Ink.MinX, slot0Ink.MinY, slot0Ink.MaxX, slot0Ink.MaxY));
                Assert.Equal(expectedInkW, slot0Ink.MaxX - slot0Ink.MinX + 1);
                Assert.Equal(expectedInkH, slot0Ink.MaxY - slot0Ink.MinY + 1);

                var slot5Ink = FindInkBoundsInRegion(
                    (x, y) => IsSkBlack(fullBmp, x, y),
                    expectedSlot5.MinX - 4, expectedSlot5.MinY - 4, expectedSlot5.MaxX + 4, expectedSlot5.MaxY + 4,
                    fullBmp.Width, fullBmp.Height);
                Assert.True(slot5Ink.Found);
                Assert.Equal(expectedSlot5, (slot5Ink.MinX, slot5Ink.MinY, slot5Ink.MaxX, slot5Ink.MaxY));
                Assert.Equal(expectedInkW, slot5Ink.MaxX - slot5Ink.MinX + 1);
                Assert.Equal(expectedInkH, slot5Ink.MaxY - slot5Ink.MinY + 1);

                // ToGdiBitmap must keep exact dimensions and ink coordinates without rotating a second time
                using var gdiBmp = WindowsDriverPrintBackend.ToGdiBitmap(fullBmp, dpi);
                Assert.Equal(expectedFullW, gdiBmp.Width);
                Assert.Equal(expectedFullH, gdiBmp.Height);
                Assert.Equal(System.Drawing.Imaging.PixelFormat.Format1bppIndexed, gdiBmp.PixelFormat);
                Assert.True(gdiBmp.GetPixel(expectedSlot0.MinX, expectedSlot0.MinY).R < 128);
                Assert.True(gdiBmp.GetPixel(expectedSlot5.MaxX, expectedSlot5.MaxY).R < 128);
                Assert.True(gdiBmp.GetPixel(expectedSlot0.MinX - 1, expectedSlot0.MinY).R >= 128);
            }

            // Page 1 (partial 5 slots + trailing blank slot 5): slot 0 & slot 4 inked, slot 5 completely blank
            using (var partialBmp = renderer.RenderRow(tpl, pages[1], null, opts))
            {
                Assert.Equal(expectedFullW, partialBmp.Width);
                Assert.Equal(expectedFullH, partialBmp.Height);

                var slot0Ink = FindInkBoundsInRegion(
                    (x, y) => IsSkBlack(partialBmp, x, y),
                    expectedSlot0.MinX - 4, expectedSlot0.MinY - 4, expectedSlot0.MaxX + 4, expectedSlot0.MaxY + 4,
                    partialBmp.Width, partialBmp.Height);
                Assert.Equal((true, expectedSlot0.MinX, expectedSlot0.MinY, expectedSlot0.MaxX, expectedSlot0.MaxY), slot0Ink);

                var slot4Ink = FindInkBoundsInRegion(
                    (x, y) => IsSkBlack(partialBmp, x, y),
                    expectedSlot4.MinX - 4, expectedSlot4.MinY - 4, expectedSlot4.MaxX + 4, expectedSlot4.MaxY + 4,
                    partialBmp.Width, partialBmp.Height);
                Assert.Equal((true, expectedSlot4.MinX, expectedSlot4.MinY, expectedSlot4.MaxX, expectedSlot4.MaxY), slot4Ink);

                var slot5Blank = FindInkBoundsInRegion(
                    (x, y) => IsSkBlack(partialBmp, x, y),
                    expectedSlot5.MinX - 4, expectedSlot5.MinY - 4, expectedSlot5.MaxX + 4, expectedSlot5.MaxY + 4,
                    partialBmp.Width, partialBmp.Height);
                Assert.False(slot5Blank.Found);
            }
        }

        [Theory]
        [InlineData(203)]
        [InlineData(300)]
        public void TC_PAGE_07_Tspl_Landscape2x3_EffectiveGridGapAndInk_ExcludesMarginsAndDriverOffset(int dpi)
        {
            var (tpl, pages) = CreateLandscape2x3Fixture();
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var tsplGen = new TsplCommandGenerator(expander, renderer);

            var job = new PrintJobContext
            {
                PrinterName = "TSC",
                Template = tpl,
                Rows = pages,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 10,
                DriverPhysicalOffsetYDots = 6
            };

            var tsplBytes = tsplGen.GenerateFullFidelityJob(job, dpi);
            var tsplAscii = Encoding.ASCII.GetString(tsplBytes);

            // TSPL uses swapped effective label grid (43.5 x 95 mm, excluding backing margins)
            // and omits GAP without explicit override (intra-page RowGapMm=3.5 must NOT leak into inter-page GAP, preserving printer sensor)
            Assert.Contains("SIZE 43.5 mm, 95 mm\r\n", tsplAscii);
            Assert.DoesNotContain("GAP ", tsplAscii);
            Assert.Contains("SET TEAR ON\r\n", tsplAscii);

            var bitmaps = ParseTsplBitmaps(tsplBytes);
            Assert.Equal(2, bitmaps.Count);

            var expectedGridW = IndependentMmToDots(43.5, dpi);
            var expectedGridH = IndependentMmToDots(95.0, dpi);
            var expectedInkW = IndependentMmToDots(4.0, dpi);
            var expectedInkH = IndependentMmToDots(8.0, dpi);

            var expectedSlot0 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 0, gridCol: 0, dpi, includePageMargins: false, postOffsetX: 0, postOffsetY: 0);
            var expectedSlot4 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 1, gridCol: 1, dpi, includePageMargins: false, postOffsetX: 0, postOffsetY: 0);
            var expectedSlot5 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 1, gridCol: 2, dpi, includePageMargins: false, postOffsetX: 0, postOffsetY: 0);

            // Page 0 (full 6 slots): verify exact ink bounds for first & last slot on effective grid (no margins, no driver offset)
            var page0 = bitmaps[0];
            Assert.True(page0.OffsetX + page0.WidthBytes * 8 <= expectedGridW + 7);
            Assert.True(page0.OffsetY + page0.HeightDots <= expectedGridH);

            var p0Slot0 = FindInkBoundsInRegion(
                page0.IsBlack,
                expectedSlot0.MinX - 4, expectedSlot0.MinY - 4, expectedSlot0.MaxX + 4, expectedSlot0.MaxY + 4,
                expectedGridW, expectedGridH);
            Assert.Equal((true, expectedSlot0.MinX, expectedSlot0.MinY, expectedSlot0.MaxX, expectedSlot0.MaxY), p0Slot0);
            Assert.Equal(expectedInkW, p0Slot0.MaxX - p0Slot0.MinX + 1);
            Assert.Equal(expectedInkH, p0Slot0.MaxY - p0Slot0.MinY + 1);

            var p0Slot5 = FindInkBoundsInRegion(
                page0.IsBlack,
                expectedSlot5.MinX - 4, expectedSlot5.MinY - 4, expectedSlot5.MaxX + 4, expectedSlot5.MaxY + 4,
                expectedGridW, expectedGridH);
            Assert.Equal((true, expectedSlot5.MinX, expectedSlot5.MinY, expectedSlot5.MaxX, expectedSlot5.MaxY), p0Slot5);
            Assert.Equal(expectedInkW, p0Slot5.MaxX - p0Slot5.MinX + 1);
            Assert.Equal(expectedInkH, p0Slot5.MaxY - p0Slot5.MinY + 1);

            // Page 1 (partial 5 slots + trailing blank slot 5): slot 5 blank, slot 0 & slot 4 inked
            var page1 = bitmaps[1];
            var p1Slot0 = FindInkBoundsInRegion(
                page1.IsBlack,
                expectedSlot0.MinX - 4, expectedSlot0.MinY - 4, expectedSlot0.MaxX + 4, expectedSlot0.MaxY + 4,
                expectedGridW, expectedGridH);
            Assert.Equal((true, expectedSlot0.MinX, expectedSlot0.MinY, expectedSlot0.MaxX, expectedSlot0.MaxY), p1Slot0);

            var p1Slot4 = FindInkBoundsInRegion(
                page1.IsBlack,
                expectedSlot4.MinX - 4, expectedSlot4.MinY - 4, expectedSlot4.MaxX + 4, expectedSlot4.MaxY + 4,
                expectedGridW, expectedGridH);
            Assert.Equal((true, expectedSlot4.MinX, expectedSlot4.MinY, expectedSlot4.MaxX, expectedSlot4.MaxY), p1Slot4);

            var p1Slot5Blank = FindInkBoundsInRegion(
                page1.IsBlack,
                expectedSlot5.MinX - 4, expectedSlot5.MinY - 4, expectedSlot5.MaxX + 4, expectedSlot5.MaxY + 4,
                expectedGridW, expectedGridH);
            Assert.False(p1Slot5Blank.Found);
        }

        [Theory]
        [InlineData(203)]
        [InlineData(300)]
        public void TC_PAGE_07_Zpl_Landscape2x3_RasterEffectiveCoordsDriverOffsetAndBlankSlotAlign(int dpi)
        {
            var (tpl, pages) = CreateLandscape2x3Fixture();
            const int driverOffsetX = 10;
            const int driverOffsetY = 6;

            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var zplGen = new ZplCommandGenerator(expander, renderer);

            var job = new PrintJobContext
            {
                PrinterName = "Zebra",
                Template = tpl,
                Rows = pages,
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = driverOffsetX,
                DriverPhysicalOffsetYDots = driverOffsetY
            };

            // Independent hardware origin shift in Landscape 90° CW:
            // Rotated left liner margin = MarginBottomMm (4.0mm); rotated top liner margin = MarginLeftMm (1.5mm)
            var expectedHwShiftX = IndependentMmToDots(4.0, dpi) - driverOffsetX;
            var expectedHwShiftY = IndependentMmToDots(1.5, dpi) - driverOffsetY;
            Assert.True(expectedHwShiftX > 0);
            Assert.True(expectedHwShiftY > 0);
            Assert.Equal((expectedHwShiftX, expectedHwShiftY), ZplCommandGenerator.ComputeHardwareOriginShiftDots(job, dpi));

            // GenerateJob delegates Landscape cleanly to GenerateFullFidelityJob (single rotation)
            var zplRle = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(job, dpi, useRleCompression: true));
            var zplLegacy = Encoding.UTF8.GetString(zplGen.GenerateJob(job, new PrinterCapability { Dpi = dpi }));
            Assert.Equal(zplRle, zplLegacy);

            // Uncompressed ^GFA for exact pixel-level coordinate verification
            var zplHex = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(job, dpi, useRleCompression: false));
            var expectedGridPw = IndependentMmToDots(43.5, dpi);
            var expectedTotalPaperPw = IndependentMmToDots(50.5, dpi);
            var expectedPw = Math.Max(expectedGridPw + expectedHwShiftX, expectedTotalPaperPw - driverOffsetX);
            Assert.Contains($"^PW{expectedPw}", zplHex);
            Assert.Contains("^LH0,0", zplHex);
            Assert.DoesNotContain("^LL", zplHex);

            var gfaPages = ParseZplUncompressedGfaFields(zplHex);
            Assert.Equal(2, gfaPages.Count);

            var expectedInkW = IndependentMmToDots(4.0, dpi);
            var expectedInkH = IndependentMmToDots(8.0, dpi);
            var expectedSlot0 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 0, gridCol: 0, dpi, includePageMargins: false, postOffsetX: expectedHwShiftX, postOffsetY: expectedHwShiftY);
            var expectedSlot4 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 1, gridCol: 1, dpi, includePageMargins: false, postOffsetX: expectedHwShiftX, postOffsetY: expectedHwShiftY);
            var expectedSlot5 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 1, gridCol: 2, dpi, includePageMargins: false, postOffsetX: expectedHwShiftX, postOffsetY: expectedHwShiftY);

            // Physical alignment check: ZPL effective coords match GDI full-page ink shifted by (-driverOffsetX, -driverOffsetY)
            var gdiSlot0 = ComputeIndependentRotatedSlotInkBounds(tpl, gridRow: 0, gridCol: 0, dpi, includePageMargins: true, postOffsetX: 0, postOffsetY: 0);
            Assert.Equal((gdiSlot0.MinX - driverOffsetX, gdiSlot0.MinY - driverOffsetY), (expectedSlot0.MinX, expectedSlot0.MinY));

            var canvasW = expectedGridPw + expectedHwShiftX + 8;
            var canvasH = IndependentMmToDots(95.0, dpi) + expectedHwShiftY + 8;

            // Page 0 (full 6 slots): verify exact ink bounds for first & last slot
            var p0Slot0 = FindInkBoundsInRegion(
                gfaPages[0].IsBlack,
                expectedSlot0.MinX - 4, expectedSlot0.MinY - 4, expectedSlot0.MaxX + 4, expectedSlot0.MaxY + 4,
                canvasW, canvasH);
            Assert.Equal((true, expectedSlot0.MinX, expectedSlot0.MinY, expectedSlot0.MaxX, expectedSlot0.MaxY), p0Slot0);
            Assert.Equal(expectedInkW, p0Slot0.MaxX - p0Slot0.MinX + 1);
            Assert.Equal(expectedInkH, p0Slot0.MaxY - p0Slot0.MinY + 1);

            var p0Slot5 = FindInkBoundsInRegion(
                gfaPages[0].IsBlack,
                expectedSlot5.MinX - 4, expectedSlot5.MinY - 4, expectedSlot5.MaxX + 4, expectedSlot5.MaxY + 4,
                canvasW, canvasH);
            Assert.Equal((true, expectedSlot5.MinX, expectedSlot5.MinY, expectedSlot5.MaxX, expectedSlot5.MaxY), p0Slot5);
            Assert.Equal(expectedInkW, p0Slot5.MaxX - p0Slot5.MinX + 1);
            Assert.Equal(expectedInkH, p0Slot5.MaxY - p0Slot5.MinY + 1);

            // Page 1 (partial 5 slots + trailing blank slot 5): slot 5 blank, slot 0 & slot 4 inked
            var p1Slot0 = FindInkBoundsInRegion(
                gfaPages[1].IsBlack,
                expectedSlot0.MinX - 4, expectedSlot0.MinY - 4, expectedSlot0.MaxX + 4, expectedSlot0.MaxY + 4,
                canvasW, canvasH);
            Assert.Equal((true, expectedSlot0.MinX, expectedSlot0.MinY, expectedSlot0.MaxX, expectedSlot0.MaxY), p1Slot0);

            var p1Slot4 = FindInkBoundsInRegion(
                gfaPages[1].IsBlack,
                expectedSlot4.MinX - 4, expectedSlot4.MinY - 4, expectedSlot4.MaxX + 4, expectedSlot4.MaxY + 4,
                canvasW, canvasH);
            Assert.Equal((true, expectedSlot4.MinX, expectedSlot4.MinY, expectedSlot4.MaxX, expectedSlot4.MaxY), p1Slot4);

            var p1Slot5Blank = FindInkBoundsInRegion(
                gfaPages[1].IsBlack,
                expectedSlot5.MinX - 4, expectedSlot5.MinY - 4, expectedSlot5.MaxX + 4, expectedSlot5.MaxY + 4,
                canvasW, canvasH);
            Assert.False(p1Slot5Blank.Found);
        }

        [Fact]
        public void TC_PAGE_08_ShapeBoundsValidation_AndAuxiliaryContourDoesNotEnter1bppPrint()
        {
            var validator = new LabelValidator();
            var media = new PrinterMediaInfo { PrinterName = "Test", IsAvailable = true, DpiX = 203, DpiY = 203, PaperSizeAvailable = true, PaperWidthMm = 40, PaperHeightMm = 40 };

            // 1. Ellipse (40x40 circle): element at corner (0,0,5,5) is outside circle -> rejected with TextOverflow
            var ellipseOut = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 40, LabelShape = LabelPageShape.Ellipse },
                Elements = new List<LabelElement> { new RectElement { Id = "c1", Name = "角标", XMm = 0.5, YMm = 0.5, WidthMm = 4, HeightMm = 4 } }
            };
            var resOut = validator.ValidateBeforeExpand(ellipseOut, media, new Dictionary<string, string>());
            Assert.False(resOut.IsValid);
            Assert.Contains(resOut.Issues, i => i.ErrorCode == LabelCraftErrorCode.TextOverflow);

            // Element centered inside inscribed square of circle (10,10,20,20) -> valid
            var ellipseIn = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 40, LabelShape = LabelPageShape.Ellipse },
                Elements = new List<LabelElement> { new RectElement { Id = "c2", XMm = 10, YMm = 10, WidthMm = 20, HeightMm = 20 } }
            };
            Assert.True(validator.ValidateBeforeExpand(ellipseIn, media, new Dictionary<string, string>()).IsValid);

            // 2. RoundedRectangle (40x40, R=8): corner (0.5,0.5) is outside rounded corner arc -> rejected
            var rrOut = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 40, LabelShape = LabelPageShape.RoundedRectangle, CornerRadiusMm = 8 },
                Elements = new List<LabelElement> { new RectElement { Id = "rr1", XMm = 0.5, YMm = 0.5, WidthMm = 4, HeightMm = 4 } }
            };
            Assert.Contains(validator.ValidateBeforeExpand(rrOut, media, new Dictionary<string, string>()).Issues, i => i.ErrorCode == LabelCraftErrorCode.TextOverflow);

            // 3. Auxiliary shape contour must NOT draw black pixels onto 1bpp print output of an empty ellipse template
            var emptyEllipse = new LabelTemplate
            {
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 40, LabelShape = LabelPageShape.Ellipse }
            };
            var renderer = new SkiaLabelRenderer();
            using var bmp = renderer.RenderRow(emptyEllipse, new PrintRow { Slots = new ExpandedLabelData?[] { new ExpandedLabelData() } }, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false });
            for (var y = 0; y < bmp.Height; y += 7)
            {
                for (var x = 0; x < bmp.Width; x += 7)
                {
                    Assert.Equal(SKColors.White, bmp.GetPixel(x, y));
                }
            }
        }

        [Fact]
        public void TC_PAGE_09_BtwXmlMigrationExtractsLayoutFields_FlagsMissingAndPreservesOriginalReadOnlyHash()
        {
            var xml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Response Version=""2.0"">
  <Command Name=""Export"">
    <Summary>
      <LabelWidth>1575</LabelWidth>
      <LabelHeight>1181</LabelHeight>
    </Summary>
    <PageSetup>
      <LabelRows>2</LabelRows>
      <LabelColumns>3</LabelColumns>
      <MarginLeft Units=""Millimeters"">1.5</MarginLeft>
      <MarginRight Units=""Millimeters"">1.5</MarginRight>
      <MarginTop Units=""Millimeters"">2.0</MarginTop>
      <MarginBottom Units=""Millimeters"">2.0</MarginBottom>
      <HorizontalGap Units=""Millimeters"">2.0</HorizontalGap>
      <VerticalGap Units=""Millimeters"">1.5</VerticalGap>
      <Orientation>Landscape</Orientation>
      <LabelShape>RoundedRectangle</LabelShape>
      <CornerRadius Units=""Millimeters"">3.0</CornerRadius>
    </PageSetup>
  </Command>
</Response>";

            var tempFile = Path.Combine(Path.GetTempPath(), "LabelCraft_P2_Mig_" + Guid.NewGuid().ToString("N") + ".xml");
            File.WriteAllText(tempFile, xml, Encoding.UTF8);
            try
            {
                var beforeHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tempFile)));
                var analyzer = new BtwXmlMigrationAnalyzer();
                using (var fs = File.OpenRead(tempFile))
                {
                    var draft = analyzer.AnalyzeBtxmlResponseStream(fs, Path.GetFileName(tempFile));
                    var p = draft.DraftTemplate.Template.Page;
                    Assert.Equal(2, p.Rows);
                    Assert.Equal(3, p.Columns);
                    Assert.Equal(1.5, p.MarginLeftMm, 3);
                    Assert.Equal(2.0, p.MarginTopMm, 3);
                    Assert.Equal(2.0, p.ColumnGapMm, 3);
                    Assert.Equal(1.5, p.RowGapMm, 3);
                    Assert.Equal(PageOrientation.Landscape, p.Orientation);
                    Assert.Equal(LabelPageShape.RoundedRectangle, p.LabelShape);
                    Assert.Equal(3.0, p.CornerRadiusMm, 3);
                    Assert.DoesNotContain(draft.Risks, r => r.RiskType == "PageLayoutDefaulted");
                }
                var afterHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(tempFile)));
                Assert.Equal(beforeHash, afterHash);

                // Missing layout fields -> safe defaults + explicit PageLayoutDefaulted risk item
                using var msMinimal = new MemoryStream(Encoding.UTF8.GetBytes("<Response><Summary><LabelWidth>3150</LabelWidth><LabelHeight>1969</LabelHeight></Summary></Response>"));
                var minimalDraft = analyzer.AnalyzeBtxmlResponseStream(msMinimal, "minimal.xml");
                Assert.Equal(1, minimalDraft.DraftTemplate.Template.Page.Rows);
                Assert.Equal(1, minimalDraft.DraftTemplate.Template.Page.Columns);
                Assert.Contains(minimalDraft.Risks, r => r.RiskType == "PageLayoutDefaulted");

                // Partial margins / missing gaps -> still flags PageLayoutDefaulted (R1 fix)
                using var msPartial = new MemoryStream(Encoding.UTF8.GetBytes(
                    "<Response><Summary><LabelWidth>3150</LabelWidth><LabelHeight>1969</LabelHeight></Summary>" +
                    "<PageSetup><LabelRows>1</LabelRows><LabelColumns>2</LabelColumns><MarginLeft Units=\"Millimeters\">1.0</MarginLeft><Orientation>Portrait</Orientation><LabelShape>Rectangle</LabelShape></PageSetup></Response>"));
                var partialDraft = analyzer.AnalyzeBtxmlResponseStream(msPartial, "partial.xml");
                Assert.Equal(1.0, partialDraft.DraftTemplate.Template.Page.MarginLeftMm, 3);
                Assert.Contains(partialDraft.Risks, r => r.RiskType == "PageLayoutDefaulted");
            }
            finally
            {
                if (File.Exists(tempFile)) File.Delete(tempFile);
            }
        }

        private static (LabelTemplate Template, List<PrintRow> Pages) CreateLandscape2x3Fixture()
        {
            var tpl = new LabelTemplate
            {
                Name = "tc_page_07_landscape_2x3",
                Page = new PageSetup
                {
                    LabelWidthMm = 30.0,
                    LabelHeightMm = 20.0,
                    Rows = 2,
                    Columns = 3,
                    ColumnGapMm = 2.5,
                    RowGapMm = 3.5,
                    MarginLeftMm = 1.5,
                    MarginRightMm = 2.5,
                    MarginTopMm = 3.0,
                    MarginBottomMm = 4.0,
                    Orientation = PageOrientation.Landscape,
                    PrintOrder = PagePrintOrder.TopLeftHorizontal
                },
                CalibrationOffset = new PrintOffset
                {
                    OffsetXMm = 1.0,
                    OffsetYMm = 0.5
                },
                Elements = new List<LabelElement>
                {
                    new RectElement
                    {
                        Id = "asym_marker",
                        ShapeKind = ShapeKind.Rectangle,
                        XMm = 2.0,
                        YMm = 3.0,
                        WidthMm = 8.0,
                        HeightMm = 4.0,
                        IsFilled = true,
                        StrokeThicknessMm = 0.0
                    }
                }
            };

            // 11 labels across 2x3 (6 slots/page) => page 0 full (6 slots), page 1 partial (5 slots + trailing blank slot 5)
            var expander = new BatchDataExpander();
            var expanded = Enumerable.Range(0, 11).Select(_ => new ExpandedLabelData()).ToList();
            var pages = expander.PackIntoRows(expanded, tpl.Page.SlotsPerPage).ToList();
            Assert.Equal(2, pages.Count);
            Assert.NotNull(pages[0].Slots[5]);
            Assert.Null(pages[1].Slots[5]);
            return (tpl, pages);
        }

        private static int IndependentMmToDots(double mm, int dpi)
            => (int)Math.Round(mm / 25.4 * dpi, MidpointRounding.AwayFromZero);

        private static (int MinX, int MinY, int MaxX, int MaxY) ComputeIndependentRotatedSlotInkBounds(
            LabelTemplate tpl,
            int gridRow,
            int gridCol,
            int dpi,
            bool includePageMargins,
            int postOffsetX,
            int postOffsetY)
        {
            var p = tpl.Page;
            var el = (RectElement)tpl.Elements[0];

            var marginLeftPx = includePageMargins ? IndependentMmToDots(p.MarginLeftMm, dpi) : 0;
            var marginTopPx = includePageMargins ? IndependentMmToDots(p.MarginTopMm, dpi) : 0;
            var marginBottomPx = includePageMargins ? IndependentMmToDots(p.MarginBottomMm, dpi) : 0;

            var gridHeightPx = Math.Max(
                IndependentMmToDots(p.Rows * p.LabelHeightMm + (p.Rows - 1) * p.RowGapMm, dpi),
                IndependentMmToDots((p.Rows - 1) * (p.LabelHeightMm + p.RowGapMm), dpi) + IndependentMmToDots(p.LabelHeightMm, dpi));
            var unrotH = includePageMargins
                ? Math.Max(IndependentMmToDots(p.TotalPaperHeightMm, dpi), marginTopPx + gridHeightPx + marginBottomPx)
                : gridHeightPx;

            var colOriginPx = IndependentMmToDots(gridCol * (p.LabelWidthMm + p.ColumnGapMm), dpi);
            var rowOriginPx = IndependentMmToDots(gridRow * (p.LabelHeightMm + p.RowGapMm), dpi);
            var calX = IndependentMmToDots(tpl.CalibrationOffset.OffsetXMm, dpi);
            var calY = IndependentMmToDots(tpl.CalibrationOffset.OffsetYMm, dpi);

            var rx0 = marginLeftPx + colOriginPx + calX + IndependentMmToDots(el.XMm, dpi);
            var ry0 = marginTopPx + rowOriginPx + calY + IndependentMmToDots(el.YMm, dpi);
            var rw = IndependentMmToDots(el.WidthMm, dpi);
            var rh = IndependentMmToDots(el.HeightMm, dpi);

            // 90° CW rotation: unrotated [rx0, rx0 + rw) x [ry0, ry0 + rh)
            // maps to X in [unrotH - (ry0 + rh), unrotH - ry0), Y in [rx0, rx0 + rw)
            var minX = unrotH - (ry0 + rh) + postOffsetX;
            var maxX = unrotH - ry0 - 1 + postOffsetX;
            var minY = rx0 + postOffsetY;
            var maxY = rx0 + rw - 1 + postOffsetY;
            return (minX, minY, maxX, maxY);
        }

        private static bool IsSkBlack(SKBitmap bmp, int x, int y)
        {
            var c = bmp.GetPixel(x, y);
            return c.Red < 128 && c.Green < 128 && c.Blue < 128;
        }

        private static (bool Found, int MinX, int MinY, int MaxX, int MaxY) FindInkBoundsInRegion(
            Func<int, int, bool> isBlack,
            int x0,
            int y0,
            int x1,
            int y1,
            int limitW,
            int limitH)
        {
            var sx = Math.Max(0, x0);
            var sy = Math.Max(0, y0);
            var ex = Math.Min(limitW - 1, x1);
            var ey = Math.Min(limitH - 1, y1);

            var found = false;
            var minX = int.MaxValue;
            var minY = int.MaxValue;
            var maxX = int.MinValue;
            var maxY = int.MinValue;

            for (var y = sy; y <= ey; y++)
            {
                for (var x = sx; x <= ex; x++)
                {
                    if (isBlack(x, y))
                    {
                        found = true;
                        if (x < minX) minX = x;
                        if (x > maxX) maxX = x;
                        if (y < minY) minY = y;
                        if (y > maxY) maxY = y;
                    }
                }
            }

            return (found, minX, minY, maxX, maxY);
        }

        private sealed class DecodedRasterField
        {
            public int OffsetX { get; init; }
            public int OffsetY { get; init; }
            public int WidthBytes { get; init; }
            public int HeightDots { get; init; }
            public byte[] RawBytes { get; init; } = Array.Empty<byte>();
            public bool ZeroBitIsBlack { get; init; }

            public bool IsBlack(int x, int y)
            {
                var rx = x - OffsetX;
                var ry = y - OffsetY;
                if (rx < 0 || ry < 0 || ry >= HeightDots || (rx >> 3) >= WidthBytes)
                {
                    return false;
                }

                var b = RawBytes[ry * WidthBytes + (rx >> 3)];
                var bitSet = (b & (0x80 >> (rx & 7))) != 0;
                return ZeroBitIsBlack ? !bitSet : bitSet;
            }
        }

        private static List<DecodedRasterField> ParseTsplBitmaps(byte[] tsplBytes)
        {
            var marker = Encoding.ASCII.GetBytes("BITMAP ");
            var results = new List<DecodedRasterField>();
            var i = 0;
            while (i <= tsplBytes.Length - marker.Length)
            {
                var matched = true;
                for (var m = 0; m < marker.Length; m++)
                {
                    if (tsplBytes[i + m] != marker[m])
                    {
                        matched = false;
                        break;
                    }
                }

                if (!matched)
                {
                    i++;
                    continue;
                }

                var headerStart = i + marker.Length;
                var commas = 0;
                var pos = headerStart;
                while (pos < tsplBytes.Length && commas < 5)
                {
                    if (tsplBytes[pos] == (byte)',') commas++;
                    pos++;
                }

                Assert.Equal(5, commas);
                var headerText = Encoding.ASCII.GetString(tsplBytes, headerStart, pos - headerStart - 1);
                var parts = headerText.Split(',');
                Assert.Equal(5, parts.Length);

                var ox = int.Parse(parts[0]);
                var oy = int.Parse(parts[1]);
                var wBytes = int.Parse(parts[2]);
                var hDots = int.Parse(parts[3]);
                Assert.Equal("0", parts[4]);

                var payloadLen = wBytes * hDots;
                Assert.True(pos + payloadLen <= tsplBytes.Length);
                var raw = new byte[payloadLen];
                Buffer.BlockCopy(tsplBytes, pos, raw, 0, payloadLen);

                results.Add(new DecodedRasterField
                {
                    OffsetX = ox,
                    OffsetY = oy,
                    WidthBytes = wBytes,
                    HeightDots = hDots,
                    RawBytes = raw,
                    ZeroBitIsBlack = true
                });

                i = pos + payloadLen;
            }

            return results;
        }

        private static List<DecodedRasterField> ParseZplUncompressedGfaFields(string zplText)
        {
            var results = new List<DecodedRasterField>();
            foreach (Match m in Regex.Matches(zplText, @"\^FO(\d+),(\d+)\^GFA,(\d+),(\d+),(\d+),([0-9A-Fa-f]+)\^FS"))
            {
                var ox = int.Parse(m.Groups[1].Value);
                var oy = int.Parse(m.Groups[2].Value);
                var totalBytes = int.Parse(m.Groups[3].Value);
                var bytesPerRow = int.Parse(m.Groups[5].Value);
                var hex = m.Groups[6].Value;

                Assert.Equal(0, totalBytes % bytesPerRow);
                Assert.Equal(totalBytes * 2, hex.Length);

                var raw = new byte[totalBytes];
                for (var b = 0; b < totalBytes; b++)
                {
                    raw[b] = Convert.ToByte(hex.Substring(b * 2, 2), 16);
                }

                results.Add(new DecodedRasterField
                {
                    OffsetX = ox,
                    OffsetY = oy,
                    WidthBytes = bytesPerRow,
                    HeightDots = totalBytes / bytesPerRow,
                    RawBytes = raw,
                    ZeroBitIsBlack = false
                });
            }

            return results;
        }

        private static void RewriteZipText(string zipPath, string entryName, Func<string, string> transform)
        {
            using var archive = ZipFile.Open(zipPath, ZipArchiveMode.Update);
            var entry = archive.GetEntry(entryName)!;
            string content;
            using (var sr = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                content = sr.ReadToEnd();
            }
            entry.Delete();
            var next = archive.CreateEntry(entryName);
            using var sw = new StreamWriter(next.Open(), new UTF8Encoding(false));
            sw.Write(transform(content));
        }

        [Fact]
        public void TC_PAGE_10_PageLayoutGeometry_EffectiveMarginsDimensionsAndAllPrintOrders()
        {
            var portraitPage = new PageSetup
            {
                LabelWidthMm = 40,
                LabelHeightMm = 25,
                Rows = 2,
                Columns = 3,
                ColumnGapMm = 2,
                RowGapMm = 3,
                MarginLeftMm = 1.0,
                MarginRightMm = 2.0,
                MarginTopMm = 3.0,
                MarginBottomMm = 4.0,
                Orientation = PageOrientation.Portrait
            };

            var pMargins = PageLayoutGeometry.GetEffectiveMarginsMm(portraitPage);
            Assert.Equal(3.0, pMargins.TopMm, 6);
            Assert.Equal(4.0, pMargins.BottomMm, 6);
            Assert.Equal(1.0, pMargins.LeftMm, 6);
            Assert.Equal(2.0, pMargins.RightMm, 6);

            var pDims = PageLayoutGeometry.GetEffectiveDimensionsMm(portraitPage);
            Assert.Equal(124.0, pDims.GridWidthMm, 6);   // 40*3 + 2*2
            Assert.Equal(53.0, pDims.GridHeightMm, 6);   // 25*2 + 3*1
            Assert.Equal(127.0, pDims.PaperWidthMm, 6);  // 124 + 1 + 2
            Assert.Equal(60.0, pDims.PaperHeightMm, 6);  // 53 + 3 + 4

            var landscapePage = portraitPage.Clone();
            landscapePage.Orientation = PageOrientation.Landscape;

            // 顺时针 90°: Top=MarginLeft, Bottom=MarginRight, Left=MarginBottom, Right=MarginTop
            var lMargins = PageLayoutGeometry.GetEffectiveMarginsMm(landscapePage);
            Assert.Equal(1.0, lMargins.TopMm, 6);
            Assert.Equal(2.0, lMargins.BottomMm, 6);
            Assert.Equal(4.0, lMargins.LeftMm, 6);
            Assert.Equal(3.0, lMargins.RightMm, 6);

            var lDims = PageLayoutGeometry.GetEffectiveDimensionsMm(landscapePage);
            Assert.Equal(53.0, lDims.GridWidthMm, 6);
            Assert.Equal(124.0, lDims.GridHeightMm, 6);
            Assert.Equal(60.0, lDims.PaperWidthMm, 6);
            Assert.Equal(127.0, lDims.PaperHeightMm, 6);

            // 验证全部 8 种打印顺序下 2×3 网格槽位覆盖唯一且与顺时针 90° 变换一致
            var offset = new PrintOffset { OffsetXMm = 0.5, OffsetYMm = -0.25 };
            var el = new TextElement { Id = "t1", XMm = 2.0, YMm = 1.5, WidthMm = 10.0, HeightMm = 5.0 };

            foreach (PagePrintOrder order in Enum.GetValues(typeof(PagePrintOrder)))
            {
                var p = portraitPage.Clone();
                p.PrintOrder = order;
                var l = landscapePage.Clone();
                l.PrintOrder = order;

                var visited = new HashSet<(int, int)>();
                for (var s = 0; s < p.SlotsPerPage; s++)
                {
                    var (r, c) = p.ComputeSlotGridPosition(s);
                    Assert.True(visited.Add((r, c)), $"Duplicate slot grid position for {order} slot {s}");

                    var pSlot = PageLayoutGeometry.ComputeSlotPaperRectMm(p, s, offset, includePageMargins: true);
                    var expectedU = p.MarginLeftMm + c * (p.LabelWidthMm + p.ColumnGapMm) + offset.OffsetXMm;
                    var expectedV = p.MarginTopMm + r * (p.LabelHeightMm + p.RowGapMm) + offset.OffsetYMm;
                    Assert.Equal(expectedU, pSlot.XMm, 6);
                    Assert.Equal(expectedV, pSlot.YMm, 6);
                    Assert.Equal(p.LabelWidthMm, pSlot.WidthMm, 6);
                    Assert.Equal(p.LabelHeightMm, pSlot.HeightMm, 6);

                    var lSlot = PageLayoutGeometry.ComputeSlotPaperRectMm(l, s, offset, includePageMargins: true);
                    Assert.Equal(l.TotalPaperHeightMm - (expectedV + p.LabelHeightMm), lSlot.XMm, 6);
                    Assert.Equal(expectedU, lSlot.YMm, 6);
                    Assert.Equal(p.LabelHeightMm, lSlot.WidthMm, 6);
                    Assert.Equal(p.LabelWidthMm, lSlot.HeightMm, 6);

                    var pEl = PageLayoutGeometry.ComputeElementPaperBoundsMm(p, offset, el, s, includePageMargins: true);
                    Assert.Equal(expectedU + el.XMm, pEl.XMm, 6);
                    Assert.Equal(expectedV + el.YMm, pEl.YMm, 6);

                    var lEl = PageLayoutGeometry.ComputeElementPaperBoundsMm(l, offset, el, s, includePageMargins: true);
                    Assert.Equal(l.TotalPaperHeightMm - (expectedV + el.YMm + el.HeightMm), lEl.XMm, 6);
                    Assert.Equal(expectedU + el.XMm, lEl.YMm, 6);
                    Assert.Equal(el.HeightMm, lEl.WidthMm, 6);
                    Assert.Equal(el.WidthMm, lEl.HeightMm, 6);
                }

                Assert.Equal(6, visited.Count);
            }
        }

        [Fact]
        public void TC_PAGE_10_PrintableAreaRiskEvaluation_ReliableUnreliableAndToleranceBoundaries()
        {
            // Zebra ZT410 304 DPI, PhysicalOffsetX = 36 dots (~3.0079 mm)
            var zt410Media = new PrinterMediaInfo
            {
                PrinterName = "ZDesigner ZT410-300dpi ZPL",
                IsAvailable = true,
                IsHardwareDpiMeasured = true,
                DpiX = 304,
                DpiY = 304,
                PhysicalOffsetXDots = 36,
                PhysicalOffsetYDots = 0
            };

            var elements = new List<LabelElement>
            {
                new TextElement { Id = "t1", XMm = 2.5, YMm = 5.0, WidthMm = 30.0, HeightMm = 8.0 }
            };

            // 1. L=1.0 mm + 元素 X=2.5 mm => 3.5 mm > 3.0079 mm => 安全无风险
            var safePage = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, MarginLeftMm = 1.0, MarginRightMm = 1.0 };
            var safeEval = PageLayoutGeometry.EvaluatePrintableAreaRisk(safePage, new PrintOffset(), elements, zt410Media);
            Assert.True(safeEval.HasReliablePrintableArea);
            Assert.False(safeEval.HasContentRisk);
            Assert.False(safeEval.IsLeftRisk);
            Assert.False(safeEval.IsTopRisk);
            Assert.Equal(string.Empty, safeEval.WarningText);

            // 2. L=0 mm + 元素 X=2.5 mm => 2.5 mm < 3.0079 mm - 0.05 => 触发左侧风险
            var riskPage = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, MarginLeftMm = 0.0 };
            var riskEval = PageLayoutGeometry.EvaluatePrintableAreaRisk(riskPage, new PrintOffset(), elements, zt410Media);
            Assert.True(riskEval.HasReliablePrintableArea);
            Assert.True(riskEval.HasContentRisk);
            Assert.True(riskEval.IsLeftRisk);
            Assert.False(riskEval.IsTopRisk);
            Assert.Contains("左侧", riskEval.WarningText);
            Assert.Contains("仍可继续打印", riskEval.WarningText);

            // 3. 容差边界 0.05 mm：UnprintableLeftMm = 3.0 mm (304 DPI, 36 dots = 3.00789 mm)
            // 使用 254 DPI, PhysicalOffsetX = 30 dots => 精确 3.000 mm
            var exactMedia = new PrinterMediaInfo
            {
                PrinterName = "Exact254",
                IsAvailable = true,
                IsHardwareDpiMeasured = true,
                DpiX = 254,
                DpiY = 254,
                PhysicalOffsetXDots = 30, // 3.0 mm
                PhysicalOffsetYDots = 20  // 2.0 mm
            };
            var withinToleranceEl = new List<LabelElement>
            {
                new TextElement { Id = "tol", XMm = 2.96, YMm = 1.96, WidthMm = 20, HeightMm = 10 }
            };
            var tolSafe = PageLayoutGeometry.EvaluatePrintableAreaRisk(riskPage, new PrintOffset(), withinToleranceEl, exactMedia);
            Assert.False(tolSafe.HasContentRisk);

            var beyondToleranceEl = new List<LabelElement>
            {
                new TextElement { Id = "over", XMm = 2.94, YMm = 1.94, WidthMm = 20, HeightMm = 10 }
            };
            var tolRisk = PageLayoutGeometry.EvaluatePrintableAreaRisk(riskPage, new PrintOffset(), beyondToleranceEl, exactMedia);
            Assert.True(tolRisk.HasContentRisk);
            Assert.True(tolRisk.IsLeftRisk);
            Assert.True(tolRisk.IsTopRisk);
            Assert.Contains("左侧 3 mm、顶部 2 mm", tolRisk.WarningText);

            // 4. 空元素列表（如新建空白模板）无内容侵入，不误报风险提示
            var emptyElRisk = PageLayoutGeometry.EvaluatePrintableAreaRisk(riskPage, new PrintOffset(), Array.Empty<LabelElement>(), exactMedia);
            Assert.True(emptyElRisk.HasReliablePrintableArea);
            Assert.False(emptyElRisk.HasContentRisk);
            Assert.False(emptyElRisk.IsLeftRisk);
            Assert.False(emptyElRisk.IsTopRisk);
            Assert.Equal(string.Empty, emptyElRisk.WarningText);

            // 5. 不可靠媒体（null、离线、未实测硬件 DPI、零物理偏移）全部返回 HasReliablePrintableArea = false 且无提示
            var unreliableCases = new PrinterMediaInfo?[]
            {
                null,
                new PrinterMediaInfo { PrinterName = "Offline", IsAvailable = false, IsHardwareDpiMeasured = true, DpiX = 304, DpiY = 304, PhysicalOffsetXDots = 36 },
                new PrinterMediaInfo { PrinterName = "Generic / Text Only", IsAvailable = true, IsHardwareDpiMeasured = false, DpiX = 203, DpiY = 203, PhysicalOffsetXDots = 36 },
                new PrinterMediaInfo { PrinterName = "ZeroOffset", IsAvailable = true, IsHardwareDpiMeasured = true, DpiX = 203, DpiY = 203, PhysicalOffsetXDots = 0, PhysicalOffsetYDots = 0 }
            };

            foreach (var media in unreliableCases)
            {
                var eval = PageLayoutGeometry.EvaluatePrintableAreaRisk(riskPage, new PrintOffset(), elements, media);
                Assert.False(eval.HasReliablePrintableArea);
                Assert.False(eval.HasContentRisk);
                Assert.Equal(string.Empty, eval.WarningText);
            }
        }

        [Fact]
        public void TC_PAGE_10_PageLayoutGeometry_MatchesSkiaZplTsplAndGdi()
        {
            var page = new PageSetup
            {
                LabelWidthMm = 50,
                LabelHeightMm = 30,
                Rows = 2,
                Columns = 2,
                ColumnGapMm = 2,
                RowGapMm = 2,
                MarginLeftMm = 1.5,
                MarginRightMm = 2.0,
                MarginTopMm = 1.0,
                MarginBottomMm = 2.5,
                Orientation = PageOrientation.Landscape
            };

            const int dpi = 304;
            Assert.Equal(PageLayoutGeometry.MmToDots(12.34, dpi), SkiaLabelRenderer.MmToDots(12.34, dpi));
            Assert.Equal(
                PageLayoutGeometry.ComputePagePixelSize(page, dpi, includePageMargins: true),
                SkiaLabelRenderer.ComputeRowPixelSize(page, dpi, includePageMargins: true));
            Assert.Equal(
                PageLayoutGeometry.ComputePagePixelSize(page, dpi, includePageMargins: false),
                SkiaLabelRenderer.ComputeRowPixelSize(page, dpi, includePageMargins: false));

            var template = new LabelTemplate
            {
                Name = "geom_sync",
                Page = page,
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "r1", XMm = 4, YMm = 4, WidthMm = 15, HeightMm = 10, StrokeThicknessMm = 0.5 }
                }
            };
            var row = new PrintRow
            {
                RowIndex = 0,
                Slots = new ExpandedLabelData?[] { new ExpandedLabelData(), null, null, null }
            };

            // ZPL 硬件偏移使用 PageLayoutGeometry.GetEffectiveMarginsMm
            var zplJob = new PrintJobContext
            {
                Template = template,
                Rows = new[] { row },
                TargetDpi = dpi,
                DriverPhysicalOffsetXDots = 24,
                DriverPhysicalOffsetYDots = 12
            };
            var effMargins = PageLayoutGeometry.GetEffectiveMarginsMm(page);
            var (shiftX, shiftY) = ZplCommandGenerator.ComputeHardwareOriginShiftDots(zplJob, dpi);
            Assert.Equal(PageLayoutGeometry.MmToDots(effMargins.LeftMm, dpi) - 24, shiftX);
            Assert.Equal(PageLayoutGeometry.MmToDots(effMargins.TopMm, dpi) - 12, shiftY);

            // TSPL SIZE 头使用 PageLayoutGeometry.GetEffectiveDimensionsMm
            var tsplGen = new TsplCommandGenerator();
            var tsplBytes = tsplGen.GenerateFullFidelityJob(zplJob, dpi);
            var tsplText = Encoding.ASCII.GetString(tsplBytes);
            var effDims = PageLayoutGeometry.GetEffectiveDimensionsMm(page);
            Assert.Contains($"SIZE {effDims.GridWidthMm:0.##} mm, {effDims.GridHeightMm:0.##} mm", tsplText);

            // GDI 纸张匹配使用有效整页纸张尺寸
            Assert.Equal(effDims.PaperWidthMm, page.EffectivePaperWidthMm, 6);
            Assert.Equal(effDims.PaperHeightMm, page.EffectivePaperHeightMm, 6);
        }
    }
}
