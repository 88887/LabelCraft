using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Images;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class Wave3DitheringDateCodeAndThermalLanguagesTests
    {
        private sealed class FakeTransport : IRawPrinterTransport
        {
            public List<byte[]> Payloads { get; } = new List<byte[]>();
            public RawPrinterInfo QueryPrinterInfo(string printerName) => new RawPrinterInfo { PrinterName = printerName, IsAvailable = true };
            public RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default)
            {
                Payloads.Add(payload);
                return new RawWriteResult { Succeeded = true, BytesWritten = payload.Length };
            }
        }

        private sealed class FakeMedia : IPrintBackend
        {
            public string BackendName => "FakeMedia";
            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo { PrinterName = printerName, IsAvailable = true, DpiX = 203, DpiY = 203, PaperSizeAvailable = true, PaperWidthMm = 50, PaperHeightMm = 30 };
            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo { PrinterName = printerName, IsOnline = true };
            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default) => Task.FromResult(new PrintSubmitResult { Submitted = true });
        }

        [Fact]
        public void Wave3_ImageDitheringProcessor_AllModesProducePure1Bpp_PackedBytes_And_RendererIntegration()
        {
            using var src = new SKBitmap(32, 32, SKColorType.Bgra8888, SKAlphaType.Premul);
            for (var y = 0; y < 32; y++)
            {
                for (var x = 0; x < 32; x++)
                {
                    var shade = (byte)((x * 8) & 0xFF);
                    src.SetPixel(x, y, new SKColor(shade, shade, shade, 255));
                }
            }

            foreach (var mode in new[] { ImageDitheringMode.Threshold, ImageDitheringMode.FloydSteinberg, ImageDitheringMode.OrderedBayer4x4 })
            {
                using var dst = ImageDitheringProcessor.ConvertTo1Bpp(src, new ImageProcessingOptions { DitheringMode = mode, Threshold = 128 });
                int black = 0, white = 0;
                for (var y = 0; y < dst.Height; y++)
                {
                    for (var x = 0; x < dst.Width; x++)
                    {
                        var p = dst.GetPixel(x, y);
                        Assert.True(p == SKColors.Black || p == SKColors.White);
                        if (p == SKColors.Black) black++; else white++;
                    }
                }
                Assert.True(black > 100 && white > 100, $"Expected balanced 1bpp halftone for {mode}, got black={black}, white={white}");

                // True 1-bit-per-pixel packed bytes: 32px wide => 4 bytes/row * 32 rows = 128 bytes
                var packed = ImageDitheringProcessor.PackTo1BppBytes(dst, blackIsOne: true, out var bpr);
                Assert.Equal(4, bpr);
                Assert.Equal(128, packed.Length);
            }

            // Production integration: SkiaLabelRenderer.DrawImage in Print1bpp mode produces pure 1bpp dithered output
            using var pngData = src.Encode(SKEncodedImageFormat.Png, 100);
            var tpl = new LabelTemplate
            {
                Name = "ImgDitherRender",
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20 },
                Elements = new List<LabelElement>
                {
                    new ImageElement { Id = "img1", XMm = 2, YMm = 2, WidthMm = 16, HeightMm = 16, AssetFileName = "grad.png", KeepAspectRatio = true }
                }
            };
            var assets = new Dictionary<string, byte[]> { ["grad.png"] = pngData.ToArray() };
            var renderer = new SkiaLabelRenderer();
            using var rendered = renderer.RenderLabel(tpl, new ExpandedLabelData(), assets, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp });
            int rBlack = 0, rWhite = 0;
            for (var y = 0; y < rendered.Height; y++)
            {
                for (var x = 0; x < rendered.Width; x++)
                {
                    var p = rendered.GetPixel(x, y);
                    Assert.True(p == SKColors.Black || p == SKColors.White);
                    if (p == SKColors.Black) rBlack++; else rWhite++;
                }
            }
            Assert.True(rBlack > 200 && rWhite > 200);
        }

        [Fact]
        public void Wave3_DateCodeAndJobMetadataHelper_ComputesIsoWeekJulianAndMappings()
        {
            var dt = new DateTime(2026, 12, 22);
            Assert.Equal(52, DateCodeAndJobMetadataHelper.GetIso8601WeekOfYear(dt));
            Assert.Equal("356", DateCodeAndJobMetadataHelper.GetJulianDay3(dt));
            Assert.Equal("G", DateCodeAndJobMetadataHelper.MapYearCode(dt, baseYear: 2020));
            Assert.Equal("C", DateCodeAndJobMetadataHelper.MapMonthCode(dt));
            Assert.Equal("L", DateCodeAndJobMetadataHelper.MapMonthCode(dt, DateCodeAndJobMetadataHelper.DefaultAlphaMonthCodes));

            var meta = DateCodeAndJobMetadataHelper.BuildJobMetadata(2, 10, "DemoLabel", "Virtual-PDF");
            Assert.Equal("2", meta["JOB_PAGE_INDEX"]);
            Assert.Equal("10", meta["JOB_TOTAL_PAGES"]);
            Assert.Equal("DemoLabel", meta["JOB_TEMPLATE_NAME"]);
            Assert.Equal("Virtual-PDF", meta["JOB_PRINTER_NAME"]);
        }

        [Fact]
        public async Task Wave3_Epl2AndCpclBackends_EndToEndPrintPipeline_And_CutterPassthrough()
        {
            var ct = TestContext.Current.CancellationToken;
            var ctrl = new ThermalDeviceControlOptions { Darkness = 10, PrintSpeed = 4, EnableCutter = true };
            var tpl = new LabelTemplate
            {
                Name = "ThermalWave3",
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20, RowGapMm = 2 },
                Elements = new List<LabelElement>
                {
                    new RectElement { Id = "r1", XMm = 2, YMm = 2, WidthMm = 10, HeightMm = 10, IsFilled = true }
                }
            };

            // 1) EPL2 end-to-end via PrintPipeline
            var eplTransport = new FakeTransport();
            var eplBackend = new Epl2PrintBackend(transport: eplTransport, mediaBackend: new FakeMedia(), control: ctrl);
            var eplPipeline = new PrintPipeline(backend: eplBackend);
            var eplRes = await eplPipeline.ExecuteAsync(new PrintPipelineRequest
            {
                InMemoryTemplate = new LoadedTemplate { Template = tpl },
                PrinterName = "Virtual-EPL2",
                Plan = new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 3 }
            }, ct);
            Assert.True(eplRes.Submitted, eplRes.ErrorMessage);
            Assert.Single(eplTransport.Payloads);
            var eplText = Encoding.ASCII.GetString(eplTransport.Payloads[0]);
            Assert.Contains("D10\r\n", eplText);
            Assert.Contains("S4\r\n", eplText);
            Assert.Contains("OC\r\n", eplText);
            Assert.Contains("GW0,0,", eplText);
            Assert.Contains("\r\nP3\r\n", eplText);

            // 2) CPCL end-to-end via PrintPipeline (including CUT command verification)
            var cpclTransport = new FakeTransport();
            var cpclBackend = new CpclPrintBackend(transport: cpclTransport, mediaBackend: new FakeMedia(), control: ctrl);
            var cpclPipeline = new PrintPipeline(backend: cpclBackend);
            var cpclRes = await cpclPipeline.ExecuteAsync(new PrintPipelineRequest
            {
                InMemoryTemplate = new LoadedTemplate { Template = tpl },
                PrinterName = "Virtual-CPCL",
                Plan = new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 2 }
            }, ct);
            Assert.True(cpclRes.Submitted, cpclRes.ErrorMessage);
            Assert.Single(cpclTransport.Payloads);
            var cpclText = Encoding.ASCII.GetString(cpclTransport.Payloads[0]);
            Assert.StartsWith("! 0 203 203 ", cpclText);
            Assert.Contains("TONE 10\r\n", cpclText);
            Assert.Contains("SPEED 4\r\n", cpclText);
            Assert.Contains("EG ", cpclText);
            Assert.Contains("CUT\r\n", cpclText);
            Assert.EndsWith("FORM\r\nPRINT\r\n", cpclText);
        }
    }
}
