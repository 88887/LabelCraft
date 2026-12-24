#pragma warning disable xUnit1051
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Shapes;
using LabelCraft.Sdk;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class DiagonalLineAndShapeContourTests : IDisposable
    {
        private readonly string _tempDir;

        public DiagonalLineAndShapeContourTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_T216_Render_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true); } catch { }
        }

        [Fact]
        public void TC_DRAW_06_All20ShapePresets_ProduceNonEmptyContourSvgPaths()
        {
            Assert.Equal(20, ShapeLibraryCatalog.Presets.Count);
            foreach (var preset in ShapeLibraryCatalog.Presets)
            {
                var el = ShapeLibraryCatalog.CreateElement(preset, 10, 10);
                el.WidthMm = 24;
                el.HeightMm = 16;
                var svg = ShapeGeometryBuilder.BuildSvgPathData(el, 120f, 80f, 2f, 203);
                Assert.False(string.IsNullOrWhiteSpace(svg), $"Preset {preset.Id} returned empty SVG path.");
            }
        }

        [Fact]
        public void TC_DRAW_06_FourLineOrientations_Render1bpp_Tspl_And_ZplNativeAndGfa()
        {
            var seLine = new LineElement { Id = "l_se", XMm = 5, YMm = 5, WidthMm = 20, HeightMm = 20, StrokeThicknessMm = 0.6 };
            seLine.SetOrientation(LineOrientation.DiagonalTopLeftToBottomRight);

            var neLine = new LineElement { Id = "l_ne", XMm = 35, YMm = 5, WidthMm = 20, HeightMm = 20, StrokeThicknessMm = 0.6 };
            neLine.SetOrientation(LineOrientation.DiagonalBottomLeftToTopRight);

            var hLine = new LineElement { Id = "l_h", XMm = 5, YMm = 32, WidthMm = 50, HeightMm = 1, StrokeThicknessMm = 0.5, IsHorizontal = true };
            var vLine = new LineElement { Id = "l_v", XMm = 62, YMm = 5, WidthMm = 1, HeightMm = 30, StrokeThicknessMm = 0.5, IsHorizontal = false };

            var tpl = new LabelTemplate
            {
                Name = "FourOrientations",
                Page = new PageSetup { LabelWidthMm = 70, LabelHeightMm = 40, Columns = 1 },
                Elements = new List<LabelElement> { seLine, neLine, hLine, vLine }
            };

            var renderer = new SkiaLabelRenderer();
            var row = new PrintRow
            {
                RowIndex = 0,
                Slots = new ExpandedLabelData?[] { new ExpandedLabelData() }
            };

            // 1) Skia 1bpp binary verification: black pixels lie on the actual diagonals and NOT on opposite corners
            using var bmp = renderer.RenderRow(tpl, row, null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
            Assert.True(HasBlackPixelNear(bmp, MmToPx(15, 203), MmToPx(15, 203), 3), "SE diagonal midpoint should be black.");
            Assert.False(HasBlackPixelNear(bmp, MmToPx(23, 203), MmToPx(7, 203), 2), "SE diagonal off-corner should stay white.");

            Assert.True(HasBlackPixelNear(bmp, MmToPx(45, 203), MmToPx(15, 203), 3), "NE diagonal midpoint should be black.");
            Assert.False(HasBlackPixelNear(bmp, MmToPx(37, 203), MmToPx(7, 203), 2), "NE diagonal off-corner should stay white.");

            // Strictly pure 1bpp black/white check
            for (var y = 0; y < bmp.Height; y += 2)
            {
                for (var x = 0; x < bmp.Width; x += 2)
                {
                    var px = bmp.GetPixel(x, y);
                    var isBlack = px.Red == 0 && px.Green == 0 && px.Blue == 0;
                    var isWhite = px.Red == 255 && px.Green == 255 && px.Blue == 255;
                    Assert.True(isBlack || isWhite, $"Non-binary 1bpp pixel at ({x},{y}): {px}");
                }
            }

            // 2) ZPL native command generator emits ^GD with L (SE) and R (NE) + ^GB centered on visual midpoint for H/V
            var zplGen = new ZplCommandGenerator();
            var jobCtx = new PrintJobContext { Template = tpl, Rows = new List<PrintRow> { row }, TargetDpi = 203 };
            var nativeZpl = Encoding.UTF8.GetString(zplGen.GenerateJob(jobCtx, new PrinterCapability { Dpi = 203 }));
            Assert.Contains("^GD", nativeZpl);
            Assert.Contains(",B,L^FS", nativeZpl);
            Assert.Contains(",B,R^FS", nativeZpl);
            var hX = SkiaLabelRenderer.MmToDots(hLine.XMm, 203);
            var hY = SkiaLabelRenderer.MmToDots(hLine.YMm, 203);
            var hW = SkiaLabelRenderer.MmToDots(hLine.WidthMm, 203);
            var hH = SkiaLabelRenderer.MmToDots(hLine.HeightMm, 203);
            var hStroke = Math.Max(1, SkiaLabelRenderer.MmToDots(hLine.StrokeThicknessMm, 203));
            var expectedHy = Math.Max(0, hY + (hH - hStroke) / 2);
            Assert.Contains($"^FO{hX},{expectedHy}^GB{hW},{hStroke},{hStroke}^FS", nativeZpl);

            var vX = SkiaLabelRenderer.MmToDots(vLine.XMm, 203);
            var vY = SkiaLabelRenderer.MmToDots(vLine.YMm, 203);
            var vW = SkiaLabelRenderer.MmToDots(vLine.WidthMm, 203);
            var vH = SkiaLabelRenderer.MmToDots(vLine.HeightMm, 203);
            var vStroke = Math.Max(1, SkiaLabelRenderer.MmToDots(vLine.StrokeThicknessMm, 203));
            var expectedVx = Math.Max(0, vX + (vW - vStroke) / 2);
            Assert.Contains($"^FO{expectedVx},{vY}^GB{vStroke},{vH},{vStroke}^FS", nativeZpl);

            // 3) ZPL full-fidelity ^GFA job succeeds and contains bitmap payload
            var gfaZpl = Encoding.UTF8.GetString(zplGen.GenerateFullFidelityJob(jobCtx, 203));
            Assert.Contains("^GFA,", gfaZpl);

            // 4) TSPL2 BITMAP job succeeds and emits BITMAP payload
            var tsplGen = new TsplCommandGenerator();
            var tsplBytes = tsplGen.GenerateFullFidelityJob(jobCtx, 203);
            var tsplHeader = Encoding.ASCII.GetString(tsplBytes);
            Assert.Contains("BITMAP ", tsplHeader);
            Assert.Contains("PRINT 1,1", tsplHeader);
        }

        [Fact]
        public async Task TC_DRAW_07_SdkPreviewAndThumbnail_RendersV7DiagonalLines_WithoutMutatingFile()
        {
            var diagLine = new LineElement { Id = "d_sdk", XMm = 8, YMm = 8, WidthMm = 24, HeightMm = 16, StrokeThicknessMm = 0.6 };
            diagLine.SetOrientation(LineOrientation.DiagonalBottomLeftToTopRight);

            var tpl = new LabelTemplate
            {
                Name = "SdkDiagV7",
                Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30, Columns = 1 },
                Elements = new List<LabelElement> { diagLine }
            };

            var path = Path.Combine(_tempDir, "sdk_v7.albl");
            var repo = new AlblTemplateRepository();
            await repo.SaveTemplateAsync(path, new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = new TemplateRuntimeState()
            });
            var beforeBytes = File.ReadAllBytes(path);

            using var client = new LabelCraftClient();
            var preview = await client.RenderPreviewAsync(new SdkPreviewRequest
            {
                TemplatePath = path,
                Dpi = 203
            });
            Assert.True(preview.Succeeded, preview.ErrorMessage);
            Assert.NotNull(preview.PngBytes);
            Assert.True(preview.PngBytes!.Length > 100);

            var thumb = await client.RenderPreviewAsync(new SdkPreviewRequest
            {
                TemplatePath = path,
                Dpi = 203,
                MaxWidthPx = 200,
                MaxHeightPx = 120
            });
            Assert.True(thumb.Succeeded, thumb.ErrorMessage);
            Assert.NotNull(thumb.PngBytes);
            Assert.True(thumb.PngBytes!.Length > 50);

            // File must remain byte-identical (no writeback)
            Assert.Equal(beforeBytes, File.ReadAllBytes(path));
        }

        private static int MmToPx(double mm, int dpi) => (int)Math.Round(mm / 25.4 * dpi);

        private static bool HasBlackPixelNear(SKBitmap bmp, int cx, int cy, int radius)
        {
            for (var dy = -radius; dy <= radius; dy++)
            {
                for (var dx = -radius; dx <= radius; dx++)
                {
                    var x = cx + dx;
                    var y = cy + dy;
                    if (x < 0 || y < 0 || x >= bmp.Width || y >= bmp.Height) continue;
                    var px = bmp.GetPixel(x, y);
                    if (px.Red < 128 && px.Green < 128 && px.Blue < 128) return true;
                }
            }
            return false;
        }
    }
}
