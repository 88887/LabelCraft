using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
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
    public sealed class TsplAndPrinterProfileTests
    {
        private sealed class MockRawTransport : IRawPrinterTransport
        {
            public Dictionary<string, RawPrinterInfo> Printers { get; } = new Dictionary<string, RawPrinterInfo>(StringComparer.OrdinalIgnoreCase);
            public Func<string, string, byte[], RawWriteResult>? OnSend { get; set; }
            public List<(string Printer, string DocName, byte[] Payload)> SentJobs { get; } = new List<(string, string, byte[])>();

            public RawPrinterInfo QueryPrinterInfo(string printerName)
            {
                return Printers.TryGetValue(printerName, out var info)
                    ? info
                    : new RawPrinterInfo { PrinterName = printerName, IsAvailable = false };
            }

            public RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                SentJobs.Add((printerName, documentName, payload));
                return OnSend != null
                    ? OnSend(printerName, documentName, payload)
                    : new RawWriteResult { Succeeded = true, BytesWritten = payload.Length, FailedStage = RawWriteStage.None };
            }
        }

        private sealed class CapturingGdiBackend : IPrintBackend
        {
            public string BackendName => "CapturingGdi";
            public int SubmitCount { get; private set; }
            public PrintJobContext? LastJob { get; private set; }
            public PrinterMediaInfo Media { get; set; } = new PrinterMediaInfo
            {
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                IsHardwareDpiMeasured = true,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = Media.IsAvailable,
                DpiX = Media.DpiX,
                DpiY = Media.DpiY,
                IsHardwareDpiMeasured = Media.IsHardwareDpiMeasured,
                PaperSizeAvailable = Media.PaperSizeAvailable,
                PaperWidthMm = Media.PaperWidthMm,
                PaperHeightMm = Media.PaperHeightMm
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) =>
                new PrinterStatusInfo { PrinterName = printerName, IsOnline = true, StatusText = "就绪" };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmitCount++;
                LastJob = job;
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        private sealed class SilentLogger : IDiagnosticLogger
        {
            public void LogInfo(string source, string message) { }
            public void LogError(string source, string errorCode, string message, Exception? exception = null) { }
        }

        private static LabelTemplate CreateSampleTemplate(double rowGapMm = 2.0, double offsetX = 0.5, double offsetY = -0.5)
        {
            return new LabelTemplate
            {
                Name = "TscSample",
                Page = new PageSetup
                {
                    LabelWidthMm = 60,
                    LabelHeightMm = 40,
                    Columns = 1,
                    RowGapMm = rowGapMm
                },
                CalibrationOffset = new PrintOffset { OffsetXMm = offsetX, OffsetYMm = offsetY },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "SN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = "T", DigitLength = 4, InitialStart = 1 }
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t1",
                        XMm = 4,
                        YMm = 4,
                        WidthMm = 50,
                        HeightMm = 10,
                        FontFamily = "Arial",
                        FontSizePt = 10,
                        Segments = new List<DataSegment> { DataSegment.Fixed("TSC-"), DataSegment.Field("f_sn") }
                    },
                    new BarcodeElement
                    {
                        Id = "b1",
                        Symbology = BarcodeSymbology.Code128,
                        XMm = 4,
                        YMm = 16,
                        WidthMm = 50,
                        HeightMm = 16,
                        ShowHumanReadableText = true,
                        Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                    }
                }
            };
        }

        [Fact]
        public void TC_HW_04f_TsplBitmapPolarity_NonMultipleOf8Padding_BinaryIntegrity_GapAndContinuousMedia_AndRunCoalescing()
        {
            // 1) Polarity red line: TSPL2 0 = black (printed), 1 = white (blank), non-8-multiple trailing bits MUST be 1 (white)
            using (var bmp = new SKBitmap(10, 2, SKColorType.Bgra8888, SKAlphaType.Premul))
            {
                using (var c = new SKCanvas(bmp)) c.Clear(SKColors.White);
                // Row 0: pixel 0 black, pixel 7 black, pixel 9 black -> byte0 = 0b01111110 = 0x7E, byte1 = 0b10111111 = 0xBF (bits 10..15 padded white=1)
                bmp.SetPixel(0, 0, SKColors.Black);
                bmp.SetPixel(7, 0, SKColors.Black);
                bmp.SetPixel(9, 0, SKColors.Black);
                // Row 1: all 10 pixels black -> byte0 = 0x00, byte1 = 0b00111111 = 0x3F (bits 10..15 strictly 1=white!)
                for (var x = 0; x < 10; x++) bmp.SetPixel(x, 1, SKColors.Black);

                var chunk = TsplCommandGenerator.Encode1BppBitmap(bmp, trimWhiteMargins: false);
                Assert.False(chunk.IsEmpty);
                Assert.Equal(2, chunk.WidthBytes);
                Assert.Equal(2, chunk.HeightDots);
                Assert.Equal(new byte[] { 0x7E, 0xBF, 0x00, 0x3F }, chunk.RawBytes);
            }

            // 2) Special raw binary bytes (0x00, 0x0A, 0x0D, 0x80, 0xFF) preserved verbatim without UTF-8 corruption
            using (var specialBmp = new SKBitmap(8, 1, SKColorType.Bgra8888, SKAlphaType.Premul))
            {
                // Make pixel 0 white (1), pixels 1..7 black (0) -> 0x80 (high-bit byte that UTF-8 would corrupt into 2 bytes if treated as string!)
                using (var c = new SKCanvas(specialBmp)) c.Clear(SKColors.Black);
                specialBmp.SetPixel(0, 0, SKColors.White);
                var specialChunk = TsplCommandGenerator.Encode1BppBitmap(specialBmp, trimWhiteMargins: false);
                Assert.Single(specialChunk.RawBytes);
                Assert.Equal(0x80, specialChunk.RawBytes[0]);
            }

            // 3) Gap media vs default RowGapMm <= 0 (omit GAP to preserve printer sensor, align with Zebra) vs explicit GapMmOverride (0 or > 0), SET TEAR ON, plus PRINT n,1 run coalescing
            var expander = new BatchDataExpander();
            var gen = new TsplCommandGenerator(expander);

            var tplGap = CreateSampleTemplate(rowGapMm: 2.5);
            var rowsFixed5 = expander.PackIntoRows(
                expander.Expand(tplGap, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 5 }, SystemClock.Instance),
                1).ToList();

            var payloadGap = gen.GenerateFullFidelityJob(new PrintJobContext { Template = tplGap, Rows = rowsFixed5, TargetDpi = 203 }, 203, gapMmOverride: null);
            var asciiGap = Encoding.ASCII.GetString(payloadGap);
            Assert.Contains("SIZE 60 mm, 40 mm\r\n", asciiGap);
            Assert.Contains("GAP 2.5 mm, 0 mm\r\n", asciiGap);
            Assert.Contains("DIRECTION 1,0\r\n", asciiGap);
            Assert.Contains("REFERENCE 0,0\r\n", asciiGap);
            Assert.Contains("SET TEAR ON\r\n", asciiGap);
            Assert.Contains("CLS\r\n", asciiGap);
            Assert.Contains("BITMAP ", asciiGap);
            Assert.Contains("\r\nPRINT 5,1\r\n", asciiGap);

            // Default RowGapMm == 0 without GapMmOverride must NOT emit GAP (preserve printer's calibrated gap/mark sensor instead of forcing continuous mode)
            var tplDefaultGap = CreateSampleTemplate(rowGapMm: 0);
            var payloadDefault = gen.GenerateFullFidelityJob(new PrintJobContext { Template = tplDefaultGap, Rows = rowsFixed5.Take(1).ToList(), TargetDpi = 203 }, 203, gapMmOverride: null);
            var asciiDefault = Encoding.ASCII.GetString(payloadDefault);
            Assert.DoesNotContain("GAP ", asciiDefault);
            Assert.Contains("SET TEAR ON\r\n", asciiDefault);

            // Explicit GapMmOverride == 0 emits GAP 0 mm, 0 mm for explicit continuous media
            var payloadExplicitContinuous = gen.GenerateFullFidelityJob(new PrintJobContext { Template = tplDefaultGap, Rows = rowsFixed5.Take(1).ToList(), TargetDpi = 203 }, 203, gapMmOverride: 0.0);
            Assert.Contains("GAP 0 mm, 0 mm\r\n", Encoding.ASCII.GetString(payloadExplicitContinuous));

            // Positive Gap override takes precedence over template RowGapMm
            var payloadOverride = gen.GenerateFullFidelityJob(new PrintJobContext { Template = tplDefaultGap, Rows = rowsFixed5.Take(1).ToList(), TargetDpi = 203 }, 203, gapMmOverride: 3.0);
            Assert.Contains("GAP 3 mm, 0 mm\r\n", Encoding.ASCII.GetString(payloadOverride));

            // Dynamic serial rows MUST break runs: 2 serials x 3 copies -> two CLS/PRINT 3,1 blocks
            var rowsSerial = expander.PackIntoRows(
                expander.Expand(tplGap, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 2, CopiesPerSerial = 3 }, SystemClock.Instance),
                1).ToList();
            var payloadSerial = gen.GenerateFullFidelityJob(new PrintJobContext { Template = tplGap, Rows = rowsSerial, TargetDpi = 203 }, 203);
            var asciiSerial = Encoding.ASCII.GetString(payloadSerial);
            Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(asciiSerial, @"PRINT 3,1\r\n").Count);
        }

        [Fact]
        public async Task TC_HW_04g_LocalConfigBackwardCompat_CaseInsensitiveProfile_DpiAndOffsetPrecedence_AndTemplateIsolation()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), $"labelcraft_t42p2_{Guid.NewGuid():N}");
            Directory.CreateDirectory(tempDir);
            try
            {
                var cfgPath = Path.Combine(tempDir, "config.json");

                // 1) Old config.json without printerProfiles loads cleanly
                File.WriteAllText(cfgPath, "{\"recentTemplates\":[\"a.albl\"]}", Encoding.UTF8);
                var cfgSvc = new LocalAppConfigService(cfgPath);
                var oldCfg = cfgSvc.Load();
                Assert.NotNull(oldCfg.PrinterProfiles);
                Assert.Empty(oldCfg.PrinterProfiles);

                // 2) Case-insensitive lookup + invalid values sanitized cleanly
                File.WriteAllText(cfgPath, @"{
                  ""printerProfiles"": {
                    ""TSC TE244"": {
                      ""channelOverride"": ""TsplRaw"",
                      ""deviceOffsetXMm"": 1.25,
                      ""deviceOffsetYMm"": -0.75,
                      ""dpiOverride"": 300,
                      ""gapMmOverride"": 2.5
                    },
                    ""BadPrinter"": {
                      ""channelOverride"": ""WindowsDriver"",
                      ""deviceOffsetXMm"": 0.5,
                      ""deviceOffsetYMm"": 0.5,
                      ""dpiOverride"": -100,
                      ""gapMmOverride"": -5
                    }
                  }
                }", Encoding.UTF8);

                var tscProfile = cfgSvc.TryGetPrinterProfile("tsc te244");
                Assert.NotNull(tscProfile);
                Assert.Equal(PrinterChannelOverride.TsplRaw, tscProfile!.ChannelOverride);
                Assert.Equal(1.25, tscProfile.DeviceOffsetXMm);
                Assert.Equal(-0.75, tscProfile.DeviceOffsetYMm);
                Assert.Equal(300, tscProfile.DpiOverride);
                Assert.Equal(2.5, tscProfile.GapMmOverride);

                var badProfile = cfgSvc.TryGetPrinterProfile("BADPRINTER");
                Assert.NotNull(badProfile);
                Assert.Null(badProfile!.DpiOverride);
                Assert.Null(badProfile.GapMmOverride);

                // 3) DPI override takes precedence before PrintPipeline validation, and device offset adds to template offset WITHOUT mutating original template or .albl
                var tpl = CreateSampleTemplate(rowGapMm: 2.0, offsetX: 1.0, offsetY: 2.0);
                var alblPath = Path.Combine(tempDir, "tpl.albl");
                var repo = new AlblTemplateRepository();
                await repo.SaveTemplateAsync(alblPath, new LoadedTemplate { Template = tpl }, ct: TestContext.Current.CancellationToken);

                var transport = new MockRawTransport();
                transport.Printers["OfficeGeneric"] = new RawPrinterInfo
                {
                    IsAvailable = true,
                    PrinterName = "OfficeGeneric",
                    DriverName = "Some Generic Driver",
                    PortName = "USB001"
                };

                var capturingGdi = new CapturingGdiBackend
                {
                    Media = new PrinterMediaInfo { IsAvailable = true, DpiX = 203, DpiY = 203, IsHardwareDpiMeasured = true }
                };

                var routing = new AutoRoutingPrintBackend(
                    logger: new SilentLogger(),
                    transport: transport,
                    gdiBackend: capturingGdi,
                    profileProvider: _ => new PrinterProfile
                    {
                        ChannelOverride = PrinterChannelOverride.WindowsDriver,
                        DeviceOffsetXMm = 0.5,
                        DeviceOffsetYMm = -1.5,
                        DpiOverride = 300
                    });

                var media = routing.QueryPrinterMedia("OfficeGeneric");
                Assert.Equal(300, media.DpiX);
                Assert.Equal(300, media.DpiY);

                var pipeline = new PrintPipeline(repository: repo, backend: routing, logger: new SilentLogger());
                var res = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = "OfficeGeneric",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 2 }
                }, TestContext.Current.CancellationToken);

                Assert.True(res.Submitted, $"{res.ErrorCode}: {res.ErrorMessage}");
                Assert.Equal(1, capturingGdi.SubmitCount);
                Assert.NotNull(capturingGdi.LastJob);
                Assert.Equal(300, capturingGdi.LastJob!.TargetDpi);
                Assert.Equal(1.5, capturingGdi.LastJob.Template.CalibrationOffset.OffsetXMm, 6);
                Assert.Equal(0.5, capturingGdi.LastJob.Template.CalibrationOffset.OffsetYMm, 6);

                // Original in-memory template & .albl file MUST remain untouched
                Assert.Equal(1.0, tpl.CalibrationOffset.OffsetXMm, 6);
                Assert.Equal(2.0, tpl.CalibrationOffset.OffsetYMm, 6);
                var reloaded = await repo.LoadAsync(alblPath, TestContext.Current.CancellationToken);
                Assert.Equal(1.0, reloaded.Template.CalibrationOffset.OffsetXMm, 6);
                Assert.Equal(2.0, reloaded.Template.CalibrationOffset.OffsetYMm, 6);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public async Task TC_HW_04h_RoutingPriority_ProtocolConflict_VirtualPortExclusion_ZeroByteFallback_AndMidWriteNoFallback()
        {
            // 1) Brand & explicit protocol & conflict routing
            Assert.Equal(PrintRouteTarget.TsplRaw, AutoRoutingPrintBackend.ResolveRoute(
                new RawPrinterInfo { IsAvailable = true, PrinterName = "产线1号", DriverName = "TSC TE244", PortName = "USB001" }, null));
            Assert.Equal(PrintRouteTarget.TsplRaw, AutoRoutingPrintBackend.ResolveRoute(
                new RawPrinterInfo { IsAvailable = true, PrinterName = "佳博条码机", DriverName = "Gprinter GP-1324D", PortName = "USB002" }, null));
            Assert.Equal(PrintRouteTarget.TsplRaw, AutoRoutingPrintBackend.ResolveRoute(
                new RawPrinterInfo { IsAvailable = true, PrinterName = "汉印", DriverName = "HPRT HT300", PortName = "USB003" }, null));
            Assert.Equal(PrintRouteTarget.ZplRaw, AutoRoutingPrintBackend.ResolveRoute(
                new RawPrinterInfo { IsAvailable = true, PrinterName = "TSC ZPL Mode", DriverName = "TSC ZPL Driver", PortName = "USB004" }, null));

            // Conflicting ZPL + TSPL -> never guess, fall back to WindowsDriver
            Assert.Equal(PrintRouteTarget.WindowsDriver, AutoRoutingPrintBackend.ResolveRoute(
                new RawPrinterInfo { IsAvailable = true, PrinterName = "DualMode", DriverName = "Hybrid ZPL TSPL Driver", PortName = "USB005" }, null));

            // Explicit profile override resolves ambiguity on real port
            Assert.Equal(PrintRouteTarget.TsplRaw, AutoRoutingPrintBackend.ResolveRoute(
                new RawPrinterInfo { IsAvailable = true, PrinterName = "DualMode", DriverName = "Hybrid ZPL TSPL Driver", PortName = "USB005" },
                new PrinterProfile { ChannelOverride = PrinterChannelOverride.TsplRaw }));

            // Virtual PDF / FILE: port safety exclusion CANNOT be bypassed even by explicit RAW override
            Assert.Equal(PrintRouteTarget.WindowsDriver, AutoRoutingPrintBackend.ResolveRoute(
                new RawPrinterInfo { IsAvailable = true, PrinterName = "Microsoft Print to PDF", DriverName = "Microsoft Print To PDF", PortName = "PORTPROMPT:" },
                new PrinterProfile { ChannelOverride = PrinterChannelOverride.TsplRaw }));
            Assert.Equal(PrintRouteTarget.WindowsDriver, AutoRoutingPrintBackend.ResolveRoute(
                new RawPrinterInfo { IsAvailable = true, PrinterName = "TSC File", DriverName = "TSC TE244", PortName = "FILE:" },
                new PrinterProfile { ChannelOverride = PrinterChannelOverride.TsplRaw }));

            // 2) TSPL zero-byte StartDoc failure -> safely falls back to GDI
            var tpl = CreateSampleTemplate();
            var expander = new BatchDataExpander();
            var rows = expander.PackIntoRows(
                expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 2 }, SystemClock.Instance),
                1).ToList();

            var transportZeroFail = new MockRawTransport();
            transportZeroFail.Printers["TSC_V4"] = new RawPrinterInfo
            {
                IsAvailable = true,
                PrinterName = "TSC_V4",
                DriverName = "TSC TE244",
                PortName = "USB001"
            };
            transportZeroFail.OnSend = (_, _, _) => new RawWriteResult
            {
                Succeeded = false,
                BytesWritten = 0,
                Win32ErrorCode = 1804,
                FailedStage = RawWriteStage.StartDoc
            };
            var gdiFallback = new CapturingGdiBackend();
            var routingZeroFail = new AutoRoutingPrintBackend(null, new SilentLogger(), expander, transportZeroFail, gdiFallback, profileProvider: _ => null);
            var zeroRes = await routingZeroFail.SubmitAsync(new PrintJobContext { PrinterName = "TSC_V4", Template = tpl, Rows = rows, TargetDpi = 203 }, TestContext.Current.CancellationToken);
            Assert.True(zeroRes.Submitted);
            Assert.Equal(1, gdiFallback.SubmitCount);

            // 2b) TSPL zero-byte StartPage failure (before WritePrinter is ever called) -> safely falls back to GDI
            var transportStartPageFail = new MockRawTransport();
            transportStartPageFail.Printers["TSC_StartPage"] = transportZeroFail.Printers["TSC_V4"];
            transportStartPageFail.OnSend = (_, _, _) => new RawWriteResult
            {
                Succeeded = false,
                BytesWritten = 0,
                Win32ErrorCode = 1804,
                FailedStage = RawWriteStage.StartPage
            };
            var gdiStartPageFallback = new CapturingGdiBackend();
            var routingStartPageFail = new AutoRoutingPrintBackend(null, new SilentLogger(), expander, transportStartPageFail, gdiStartPageFallback, profileProvider: _ => null);
            var startPageRes = await routingStartPageFail.SubmitAsync(new PrintJobContext { PrinterName = "TSC_StartPage", Template = tpl, Rows = rows, TargetDpi = 203 }, TestContext.Current.CancellationToken);
            Assert.True(startPageRes.Submitted);
            Assert.Equal(1, gdiStartPageFallback.SubmitCount);

            // 2c) TSPL WritePrinter failure even with BytesWritten == 0 -> MUST NOT fall back to GDI (duplicate-label protection)
            var transportWriteZeroFail = new MockRawTransport();
            transportWriteZeroFail.Printers["TSC_WriteZero"] = transportZeroFail.Printers["TSC_V4"];
            transportWriteZeroFail.OnSend = (_, _, _) => new RawWriteResult
            {
                Succeeded = false,
                BytesWritten = 0,
                Win32ErrorCode = 1167,
                FailedStage = RawWriteStage.WritePrinter
            };
            var gdiWriteZeroNoFallback = new CapturingGdiBackend();
            var routingWriteZeroFail = new AutoRoutingPrintBackend(null, new SilentLogger(), expander, transportWriteZeroFail, gdiWriteZeroNoFallback, profileProvider: _ => null);
            var writeZeroRes = await routingWriteZeroFail.SubmitAsync(new PrintJobContext { PrinterName = "TSC_WriteZero", Template = tpl, Rows = rows, TargetDpi = 203 }, TestContext.Current.CancellationToken);
            Assert.False(writeZeroRes.Submitted);
            Assert.Equal(LabelCraftErrorCode.SpoolerSubmitFailed, writeZeroRes.ErrorCode);
            Assert.Equal(0, gdiWriteZeroNoFallback.SubmitCount);

            // 3) TSPL mid-write failure (BytesWritten > 0) -> MUST NOT fall back to GDI, returns sanitized SpoolerSubmitFailed
            var transportMidFail = new MockRawTransport();
            transportMidFail.Printers["TSC_Mid"] = transportZeroFail.Printers["TSC_V4"];
            transportMidFail.OnSend = (_, _, _) => new RawWriteResult
            {
                Succeeded = false,
                BytesWritten = 1024,
                Win32ErrorCode = 1167,
                FailedStage = RawWriteStage.WritePrinter
            };
            var gdiNoFallback = new CapturingGdiBackend();
            var routingMidFail = new AutoRoutingPrintBackend(null, new SilentLogger(), expander, transportMidFail, gdiNoFallback, profileProvider: _ => null);
            var midRes = await routingMidFail.SubmitAsync(new PrintJobContext { PrinterName = "TSC_Mid", Template = tpl, Rows = rows, TargetDpi = 203 }, TestContext.Current.CancellationToken);
            Assert.False(midRes.Submitted);
            Assert.Equal(LabelCraftErrorCode.SpoolerSubmitFailed, midRes.ErrorCode);
            Assert.Equal(0, gdiNoFallback.SubmitCount);
            Assert.DoesNotContain("1167", midRes.ErrorMessage ?? string.Empty);
        }
    }
}
