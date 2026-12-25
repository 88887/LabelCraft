using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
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
    public sealed class PrintingAlignmentAndZplRawTests
    {
        private sealed class FakeClock : IClock
        {
            private readonly Func<DateTime> _provider;
            public FakeClock(Func<DateTime> provider) => _provider = provider;
            public DateTime Now => _provider();
        }

        private sealed class CountingRenderer : ILabelRenderer
        {
            private readonly SkiaLabelRenderer _inner = new SkiaLabelRenderer();
            public int RenderLabelCount { get; private set; }
            public int RenderRowCount { get; private set; }

            public SKBitmap RenderLabel(LabelTemplate template, ExpandedLabelData labelData, IReadOnlyDictionary<string, byte[]>? assets, RenderOptions options)
            {
                RenderLabelCount++;
                return _inner.RenderLabel(template, labelData, assets, options);
            }

            public SKBitmap RenderRow(LabelTemplate template, PrintRow row, IReadOnlyDictionary<string, byte[]>? assets, RenderOptions options)
            {
                RenderRowCount++;
                return _inner.RenderRow(template, row, assets, options);
            }
        }

        private sealed class MockRawTransport : IRawPrinterTransport
        {
            public Dictionary<string, RawPrinterInfo> Printers { get; } = new Dictionary<string, RawPrinterInfo>(StringComparer.OrdinalIgnoreCase);
            public Func<string, string, byte[], RawWriteResult>? OnSend { get; set; }
            public List<(string Printer, string DocName, byte[] Payload)> SentJobs { get; } = new List<(string, string, byte[])>();

            public RawPrinterInfo QueryPrinterInfo(string printerName)
            {
                if (Printers.TryGetValue(printerName, out var info))
                {
                    return info;
                }
                return new RawPrinterInfo { PrinterName = printerName, IsAvailable = false };
            }

            public RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                SentJobs.Add((printerName, documentName, payload));
                if (OnSend != null)
                {
                    return OnSend(printerName, documentName, payload);
                }
                return new RawWriteResult
                {
                    Succeeded = true,
                    BytesWritten = payload.Length,
                    FailedStage = RawWriteStage.None
                };
            }
        }

        private sealed class MockGdiBackend : IPrintBackend
        {
            public string BackendName => "MockGdi";
            public int SubmitCount { get; private set; }
            public PrinterMediaInfo MediaToReturn { get; set; } = new PrinterMediaInfo
            {
                PrinterName = "Zebra",
                IsAvailable = true,
                DpiX = 300,
                DpiY = 300,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => MediaToReturn;
            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo { PrinterName = printerName, IsOnline = true, StatusText = "就绪" };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmitCount++;
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        private sealed class CapturingLogger : IDiagnosticLogger
        {
            public List<string> Entries { get; } = new List<string>();
            public void LogInfo(string source, string message) => Entries.Add($"INFO:{source}:{message}");
            public void LogError(string source, string errorCode, string message, Exception? exception = null) =>
                Entries.Add($"ERROR:{source}:{errorCode}:{message}");
        }

        private static LabelTemplate CreateRichZebraTemplate(bool includeNativeBarcode = false, int columns = 1)
        {
            var tpl = new LabelTemplate
            {
                Name = "Zebra300Test",
                Page = new PageSetup
                {
                    LabelWidthMm = 80,
                    LabelHeightMm = 50,
                    Columns = columns,
                    ColumnGapMm = columns > 1 ? 2 : 0,
                    RowGapMm = 2
                },
                CalibrationOffset = new PrintOffset { OffsetXMm = -0.5, OffsetYMm = 1.5 }
            };

            tpl.Elements.Add(new TextElement
            {
                Id = "txt_cn",
                XMm = 4,
                YMm = 3,
                WidthMm = 35,
                HeightMm = 8,
                FontFamily = "Arial",
                FontSizePt = 10,
                IsBold = true,
                Segments = new List<DataSegment> { DataSegment.Fixed("新文字中文测试") }
            });

            tpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_128",
                Symbology = BarcodeSymbology.Code128,
                XMm = 38,
                YMm = 3,
                WidthMm = 36,
                HeightMm = 14,
                ShowHumanReadableText = true,
                PrintMethod = includeNativeBarcode ? BarcodePrintMethod.Native : BarcodePrintMethod.Raster1Bpp,
                Segments = new List<DataSegment> { DataSegment.Fixed("12345678") }
            });

            tpl.Elements.Add(new BarcodeElement
            {
                Id = "bc_qr",
                Symbology = BarcodeSymbology.QrCode,
                XMm = 6,
                YMm = 16,
                WidthMm = 16,
                HeightMm = 18,
                ShowHumanReadableText = true,
                PrintMethod = BarcodePrintMethod.Raster1Bpp,
                Segments = new List<DataSegment> { DataSegment.Fixed("1111134455") }
            });

            tpl.Elements.Add(new RectElement
            {
                Id = "shp_box",
                ShapeKind = ShapeKind.RoundedRectangle,
                XMm = 45,
                YMm = 20,
                WidthMm = 24,
                HeightMm = 12,
                CornerRadiusMm = 2,
                StrokeThicknessMm = 0.4
            });

            tpl.Elements.Add(new TextElement
            {
                Id = "txt_bottom",
                XMm = 4,
                YMm = 36,
                WidthMm = 72,
                HeightMm = 12,
                FontFamily = "Arial",
                FontSizePt = 8,
                Segments = new List<DataSegment> { DataSegment.Fixed("新文字122341241234412412421412") }
            });

            return tpl;
        }

        [Fact]
        public void TC_HW_04a_ZplRleGfa_RoundTripMatches1BppPixels100PercentAndCompressesSignificantly()
        {
            var tpl = CreateRichZebraTemplate(includeNativeBarcode: false, columns: 1);
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var expanded = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).ToList();
            var rows = expander.PackIntoRows(expanded, 1).ToList();

            var job = new PrintJobContext
            {
                PrinterName = "ZDesigner ZT410-300dpi ZPL",
                DocumentName = "Test",
                Template = tpl,
                Rows = rows,
                TargetDpi = 300
            };

            var generator = new ZplCommandGenerator(expander, renderer);
            var compressedBytes = generator.GenerateFullFidelityJob(job, 300, useRleCompression: true);
            var uncompressedBytes = generator.GenerateFullFidelityJob(job, 300, useRleCompression: false);
            var zplText = Encoding.UTF8.GetString(compressedBytes);

            Assert.Contains("^PON", zplText);
            // Match BarTender/Seagull real ZPL header: emit ^PW and ^LH0,0, preserve printer's ^LS and media sensor length (no ^LS0, no ^LL)
            Assert.Contains("^PW945", zplText);
            Assert.Contains("^LH0,0", zplText);
            Assert.DoesNotContain("^LS0", zplText);
            Assert.DoesNotContain("^LL", zplText);
            Assert.Contains("^PQ1", zplText);

            var gfaMatch = Regex.Match(zplText, @"\^FO(\d+),(\d+)\^GFA,(\d+),(\d+),(\d+),([^\^]+)\^FS");
            Assert.True(gfaMatch.Success, "Expected compressed ^GFA command in ZPL output.");

            var foX = int.Parse(gfaMatch.Groups[1].Value);
            var foY = int.Parse(gfaMatch.Groups[2].Value);
            var totalBytes1 = int.Parse(gfaMatch.Groups[3].Value);
            var totalBytes2 = int.Parse(gfaMatch.Groups[4].Value);
            var bytesPerRow = int.Parse(gfaMatch.Groups[5].Value);
            var rlePayload = gfaMatch.Groups[6].Value;

            // ZPL II spec: first two numeric parameters equal uncompressed total bytes, and uppercase 'Z' is forbidden
            Assert.Equal(totalBytes1, totalBytes2);
            Assert.DoesNotContain("Z", rlePayload, StringComparison.Ordinal);

            // RLE should compress typical 300 DPI label dramatically compared to uncompressed hex
            Assert.True(compressedBytes.Length < uncompressedBytes.Length / 3,
                $"Expected RLE payload ({compressedBytes.Length} B) to be < 1/3 of uncompressed ({uncompressedBytes.Length} B).");

            // Decode RLE back to raw 1bpp bytes and compare pixel-by-pixel with SkiaLabelRenderer.RenderRow
            var decodedBytes = ZplGfaRleEncoder.DecodeRleToBytes(rlePayload, bytesPerRow, totalBytes1);
            var cropHeight = totalBytes1 / bytesPerRow;

            using var expectedBmp = renderer.RenderRow(tpl, rows[0], null, new RenderOptions
            {
                Dpi = 300,
                Mode = RenderMode.Print1bpp,
                ThrowOnMissingFont = false,
                ThrowOnTextOverflow = false,
                ThrowOnLowBarcodeClarity = false
            });

            var expectedPixels = expectedBmp.Pixels;
            var width = expectedBmp.Width;
            var height = expectedBmp.Height;

            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var c = expectedPixels[y * width + x];
                    var expectedBlack = ((c.Red * 299 + c.Green * 587 + c.Blue * 114) / 1000) < 128;

                    var inCrop = y >= foY && y < foY + cropHeight && x >= foX && x < foX + (bytesPerRow * 8);
                    var decodedBlack = false;
                    if (inCrop)
                    {
                        var cx = x - foX;
                        var cy = y - foY;
                        var b = decodedBytes[(cy * bytesPerRow) + (cx >> 3)];
                        decodedBlack = (b & (0x80 >> (cx & 7))) != 0;
                    }

                    Assert.Equal(expectedBlack, decodedBlack);
                }
            }
        }

        [Fact]
        public void TC_HW_04a_HybridNativeBarcode_EmitsNativeZplAlongsideCompressedRaster()
        {
            var tpl = CreateRichZebraTemplate(includeNativeBarcode: true, columns: 1);
            var expander = new BatchDataExpander();
            var renderer = new SkiaLabelRenderer(expander);
            var expanded = expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, SystemClock.Instance).ToList();
            var rows = expander.PackIntoRows(expanded, 1).ToList();

            var zpl = Encoding.UTF8.GetString(new ZplCommandGenerator(expander, renderer).GenerateFullFidelityJob(
                new PrintJobContext { Template = tpl, Rows = rows, TargetDpi = 300 },
                300,
                useRleCompression: true));

            Assert.Contains("^GFA,", zpl);
            Assert.Contains("^BCN,", zpl);
            Assert.Contains("^FD12345678^FS", zpl);
        }

        [Fact]
        public async Task TC_HW_04b_PreValidationDeduplication_And_RowRunCompression_HandleFixedMultiColumnSerialAndClockTick()
        {
            // 1) Fixed 100 labels (single column): pre-validation renders only 1 time, ZPL emits 1 frame with ^PQ100,0,1,Y
            var tpl = CreateRichZebraTemplate(columns: 1);
            var countingRenderer = new CountingRenderer();
            var transport = new MockRawTransport();
            transport.Printers["Zebra300"] = new RawPrinterInfo
            {
                IsAvailable = true,
                PrinterName = "Zebra300",
                DriverName = "ZDesigner ZT410-300dpi ZPL",
                PortName = "USB001"
            };
            var mockGdi = new MockGdiBackend();
            var logger = new CapturingLogger();
            var routingBackend = new AutoRoutingPrintBackend(countingRenderer, logger, null, transport, mockGdi);
            var pipeline = new PrintPipeline(renderer: countingRenderer, backend: routingBackend, logger: logger);

            var res100 = await pipeline.ExecuteAsync(new PrintPipelineRequest
            {
                InMemoryTemplate = new LoadedTemplate { Template = tpl },
                PrinterName = "Zebra300",
                Plan = new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 100 }
            }, TestContext.Current.CancellationToken);

            Assert.True(res100.Submitted, $"{res100.ErrorCode}: {res100.ErrorMessage}");
            Assert.Equal(100, res100.TotalLabelsSubmitted);
            Assert.Equal(1, countingRenderer.RenderLabelCount);
            Assert.Equal(0, mockGdi.SubmitCount);
            Assert.Single(transport.SentJobs);

            var zpl100 = Encoding.UTF8.GetString(transport.SentJobs[0].Payload);
            Assert.Single(Regex.Matches(zpl100, @"\^XA"));
            Assert.Contains("^PQ100,0,1,Y", zpl100);

            // 2) Two-column 5 fixed labels: Run 1 = [A,A] x2 (^PQ2,0,1,Y), Run 2 = [A,null] x1 (^PQ1)
            var tpl2Col = CreateRichZebraTemplate(columns: 2);
            var expander = new BatchDataExpander();
            var exp5 = expander.Expand(tpl2Col, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 5 }, SystemClock.Instance).ToList();
            var rows5 = expander.PackIntoRows(exp5, 2).ToList();
            var runs5 = PrintRowRunCompressor.Compress(tpl2Col, expander, rows5);
            Assert.Equal(2, runs5.Count);
            Assert.Equal(2, runs5[0].RepeatCount);
            Assert.NotNull(runs5[0].Row.Slots[1]);
            Assert.Equal(1, runs5[1].RepeatCount);
            Assert.Null(runs5[1].Row.Slots[1]);

            var zpl5 = Encoding.UTF8.GetString(new ZplCommandGenerator(expander).GenerateFullFidelityJob(
                new PrintJobContext { Template = tpl2Col, Rows = rows5, TargetDpi = 300 }, 300));
            Assert.Equal(2, Regex.Matches(zpl5, @"\^XA").Count);
            Assert.Contains("^PQ2,0,1,Y", zpl5);
            Assert.Contains("^PQ1", zpl5);

            // 3) Serial 3 numbers x 4 copies each: pre-validation renders 3 times, 3 ZPL frames each ^PQ4,0,1,Y
            var serialTpl = new LabelTemplate
            {
                Name = "SerialTest",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "SN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = "S", DigitLength = 4, InitialStart = 1 }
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
                        Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                    }
                }
            };
            var countingSerialRenderer = new CountingRenderer();
            var serialTransport = new MockRawTransport();
            serialTransport.Printers["Zebra300"] = transport.Printers["Zebra300"];
            var serialPipeline = new PrintPipeline(
                renderer: countingSerialRenderer,
                backend: new AutoRoutingPrintBackend(countingSerialRenderer, logger, null, serialTransport, mockGdi),
                logger: logger);

            var resSerial = await serialPipeline.ExecuteAsync(new PrintPipelineRequest
            {
                InMemoryTemplate = new LoadedTemplate { Template = serialTpl },
                PrinterName = "Zebra300",
                Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 3, CopiesPerSerial = 4 }
            }, TestContext.Current.CancellationToken);

            Assert.True(resSerial.Submitted);
            Assert.Equal(12, resSerial.TotalLabelsSubmitted);
            Assert.Equal(3, countingSerialRenderer.RenderLabelCount);
            var zplSerial = Encoding.UTF8.GetString(serialTransport.SentJobs[0].Payload);
            Assert.Equal(3, Regex.Matches(zplSerial, @"\^PQ4,0,1,Y").Count);

            // 4) Clock tick across seconds (HH:mm:ss): must NOT collapse rows with different timestamps
            var tick = 0;
            var clock = new FakeClock(() => new DateTime(2026, 12, 16, 23, 59, 58).AddSeconds(tick++));
            var timeTpl = new LabelTemplate
            {
                Name = "TimeTest",
                Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 30, Columns = 1 },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_time",
                        DisplayName = "Time",
                        SourceType = FieldSourceType.CurrentTime,
                        DateTimeFormat = "HH:mm:ss"
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t_time",
                        XMm = 4,
                        YMm = 4,
                        WidthMm = 50,
                        HeightMm = 10,
                        FontFamily = "Arial",
                        FontSizePt = 10,
                        Segments = new List<DataSegment> { DataSegment.Field("f_time") }
                    }
                }
            };
            var timeCountingRenderer = new CountingRenderer();
            var timeTransport = new MockRawTransport();
            timeTransport.Printers["Zebra300"] = transport.Printers["Zebra300"];
            var timePipeline = new PrintPipeline(
                renderer: timeCountingRenderer,
                backend: new AutoRoutingPrintBackend(timeCountingRenderer, logger, null, timeTransport, mockGdi),
                clock: clock,
                logger: logger);

            var resTime = await timePipeline.ExecuteAsync(new PrintPipelineRequest
            {
                InMemoryTemplate = new LoadedTemplate { Template = timeTpl },
                PrinterName = "Zebra300",
                Plan = new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 3 }
            }, TestContext.Current.CancellationToken);

            Assert.True(resTime.Submitted);
            Assert.Equal(3, timeCountingRenderer.RenderLabelCount);
            var zplTime = Encoding.UTF8.GetString(timeTransport.SentJobs[0].Payload);
            Assert.Equal(3, Regex.Matches(zplTime, @"\^XA").Count);
        }

        [Fact]
        public async Task TC_HW_04c_AutoRouting_Identification_SafePreWriteFallback_MidWriteNoFallback_And_SanitizedErrors()
        {
            // 1) Driver/Printer identification rules
            Assert.True(AutoRoutingPrintBackend.ShouldUseZplRaw(new RawPrinterInfo
            {
                IsAvailable = true,
                PrinterName = "包装1号机",
                DriverName = "ZDesigner ZT410-300dpi ZPL",
                PortName = "USB001"
            }));
            Assert.False(AutoRoutingPrintBackend.ShouldUseZplRaw(new RawPrinterInfo
            {
                IsAvailable = true,
                PrinterName = "ZDesigner LP 2844",
                DriverName = "ZDesigner LP 2844 (EPL)",
                PortName = "USB002"
            }));
            Assert.False(AutoRoutingPrintBackend.ShouldUseZplRaw(new RawPrinterInfo
            {
                IsAvailable = true,
                PrinterName = "TSC TE244",
                DriverName = "TSC TE244",
                PortName = "USB003"
            }));
            Assert.False(AutoRoutingPrintBackend.ShouldUseZplRaw(new RawPrinterInfo
            {
                IsAvailable = true,
                PrinterName = "Microsoft Print to PDF",
                DriverName = "Microsoft Print To PDF",
                PortName = "PORTPROMPT:"
            }));

            var tpl = CreateRichZebraTemplate();
            var expander = new BatchDataExpander();
            var rows = expander.PackIntoRows(
                expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 2 }, SystemClock.Instance),
                1).ToList();

            // 2) Pre-write failure (StartDoc failed with 0 bytes written) -> safely falls back to GDI backend
            var transportPreFail = new MockRawTransport();
            transportPreFail.Printers["ZebraV4"] = new RawPrinterInfo
            {
                IsAvailable = true,
                PrinterName = "ZebraV4",
                DriverName = "ZDesigner ZT410-300dpi ZPL",
                PortName = "USB001"
            };
            transportPreFail.OnSend = (_, _, _) => new RawWriteResult
            {
                Succeeded = false,
                BytesWritten = 0,
                Win32ErrorCode = 1804,
                FailedStage = RawWriteStage.StartDoc
            };
            var gdiFallback = new MockGdiBackend();
            var logger = new CapturingLogger();
            var routingPreFail = new AutoRoutingPrintBackend(null, logger, expander, transportPreFail, gdiFallback);

            var preFailRes = await routingPreFail.SubmitAsync(new PrintJobContext
            {
                PrinterName = "ZebraV4",
                Template = tpl,
                Rows = rows,
                TargetDpi = 300
            }, TestContext.Current.CancellationToken);
            Assert.True(preFailRes.Submitted);
            Assert.Equal(1, gdiFallback.SubmitCount);

            // 3) Mid-write failure (BytesWritten > 0) -> MUST NOT fall back to GDI, returns sanitized SpoolerSubmitFailed, preserves persisted serial
            var transportMidFail = new MockRawTransport();
            transportMidFail.Printers["ZebraMidFail"] = transportPreFail.Printers["ZebraV4"];
            transportMidFail.OnSend = (_, _, _) => new RawWriteResult
            {
                Succeeded = false,
                BytesWritten = 512,
                Win32ErrorCode = 1167,
                FailedStage = RawWriteStage.WritePrinter
            };
            var gdiNoFallback = new MockGdiBackend();
            var routingMidFail = new AutoRoutingPrintBackend(null, logger, expander, transportMidFail, gdiNoFallback);

            var tempPath = Path.Combine(Path.GetTempPath(), $"labelcraft_t42_{Guid.NewGuid():N}.albl");
            try
            {
                var serialTpl = new LabelTemplate
                {
                    Name = "SerialFailTest",
                    Page = new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 1 },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "SN",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "P", DigitLength = 4, InitialStart = 10 }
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
                            Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                        }
                    }
                };
                var repo = new AlblTemplateRepository();
                await repo.SaveTemplateAsync(tempPath, new LoadedTemplate { Template = serialTpl, RuntimeState = new TemplateRuntimeState() }, ct: TestContext.Current.CancellationToken);

                var pipeline = new PrintPipeline(repository: repo, backend: routingMidFail, logger: logger);
                var midRes = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tempPath,
                    PrinterName = "ZebraMidFail",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 2, CopiesPerSerial = 1 }
                }, TestContext.Current.CancellationToken);

                Assert.False(midRes.Submitted);
                Assert.Equal(LabelCraftErrorCode.SpoolerSubmitFailed, midRes.ErrorCode);
                Assert.True(midRes.SerialProgressPersisted);
                Assert.Equal(0, gdiNoFallback.SubmitCount);
                Assert.DoesNotContain("1167", midRes.ErrorMessage ?? string.Empty);
                Assert.DoesNotContain("Exception", midRes.ErrorMessage ?? string.Empty);
                Assert.DoesNotContain("C:\\", midRes.ErrorMessage ?? string.Empty);

                var reloaded = await repo.LoadAsync(tempPath, TestContext.Current.CancellationToken);
                Assert.Equal(11, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            }
            finally
            {
                if (File.Exists(tempPath)) File.Delete(tempPath);
            }

            // 4) Invalid printer -> PrinterInvalid
            var invalidBackend = new ZebraZplPrintBackend(transport: transportPreFail, mediaBackend: gdiNoFallback, logger: logger);
            var invalidRes = await invalidBackend.SubmitAsync(new PrintJobContext
            {
                PrinterName = "NonExistentPrinter",
                Template = tpl,
                Rows = rows,
                TargetDpi = 300
            }, TestContext.Current.CancellationToken);
            Assert.False(invalidRes.Submitted);
            Assert.Equal(LabelCraftErrorCode.PrinterInvalid, invalidRes.ErrorCode);
        }

        [Fact]
        public void TC_HW_04d_GdiHardwareDpiResolution_PaperSizeMatching_HardMarginCompensation_And_Fast1BppConversion()
        {
            // 1) When PrinterResolution returns negative (e.g. -4 = High), hardware DC DPI 300x300 takes precedence over 203 fallback
            var dpi = WindowsDriverPrintBackend.ResolveEffectiveDpi(300, 300, -4, -4);
            Assert.Equal((300, 300), dpi);

            var dpiFallback = WindowsDriverPrintBackend.ResolveEffectiveDpi(0, 0, -4, -4);
            Assert.Equal((203, 203), dpiFallback);

            // 2) PaperSize matching preserves native driver PaperSize when within 0.01 inch tolerance
            var nativeSize = new PaperSize("80x50mm", 315, 197);
            var matched = WindowsDriverPrintBackend.ResolvePaperSize(new[] { new PaperSize("A4", 827, 1169), nativeSize }, 80.0, 50.0);
            Assert.Same(nativeSize, matched);

            var custom = WindowsDriverPrintBackend.ResolvePaperSize(new[] { new PaperSize("A4", 827, 1169) }, 60.0, 40.0);
            Assert.Equal("LabelCraft", custom.PaperName);
            Assert.Equal(236, custom.Width);
            Assert.Equal(157, custom.Height);

            // 3) HardMargin / PHYSICALOFFSET negative origin compensation (without double-applying CalibrationOffset)
            var originFromDc = WindowsDriverPrintBackend.ComputePhysicalOriginOffsetPx(12, 18, 5f, 8f, 300, 300);
            Assert.Equal((-12, -18), originFromDc);

            var originFromHardMargin = WindowsDriverPrintBackend.ComputePhysicalOriginOffsetPx(null, null, 6f, 8f, 300, 300);
            Assert.Equal((-18, -24), originFromHardMargin);

            // 4) Fast Bgra8888 pointer-row ToGdiBitmap produces exact 1bpp Format1bppIndexed output
            using var skBmp = new SKBitmap(17, 5, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var canvas = new SKCanvas(skBmp))
            {
                canvas.Clear(SKColors.White);
                skBmp.SetPixel(0, 0, SKColors.Black);
                skBmp.SetPixel(8, 2, SKColors.Black);
                skBmp.SetPixel(16, 4, SKColors.Black);
            }

            using var gdiBmp = WindowsDriverPrintBackend.ToGdiBitmap(skBmp, 300);
            Assert.Equal(PixelFormat.Format1bppIndexed, gdiBmp.PixelFormat);
            Assert.Equal(300f, gdiBmp.HorizontalResolution);
            Assert.Equal(300f, gdiBmp.VerticalResolution);
            Assert.Equal(Color.Black.ToArgb(), gdiBmp.GetPixel(0, 0).ToArgb());
            Assert.Equal(Color.White.ToArgb(), gdiBmp.GetPixel(1, 0).ToArgb());
            Assert.Equal(Color.Black.ToArgb(), gdiBmp.GetPixel(8, 2).ToArgb());
            Assert.Equal(Color.Black.ToArgb(), gdiBmp.GetPixel(16, 4).ToArgb());
            Assert.Equal(Color.White.ToArgb(), gdiBmp.GetPixel(15, 4).ToArgb());

            // 5) DPI inference from driver/printer names for Generic/Text Only fallback
            Assert.Equal(300, ZebraZplPrintBackend.InferDpiFromNames("ZDesigner ZT410-300dpi ZPL", "包装1号机"));
            Assert.Equal(600, ZebraZplPrintBackend.InferDpiFromNames("Generic / Text Only", "Zebra ZT610 600DPI"));
            Assert.Equal(203, ZebraZplPrintBackend.InferDpiFromNames("Generic / Text Only", "Zebra Printer"));
        }

        [Fact]
        public void TC_HW_04a_ZplRle_Boundaries_AllWhite_NarrowWide_And_InvalidDecodeInputs()
        {
            // 1) All-white bitmap -> IsEmpty=true
            using (var whiteBmp = new SKBitmap(32, 16, SKColorType.Bgra8888, SKAlphaType.Premul))
            {
                using (var canvas = new SKCanvas(whiteBmp)) canvas.Clear(SKColors.White);
                var emptyChunk = ZplGfaRleEncoder.Encode1BppBitmap(whiteBmp, useRleCompression: true, trimWhiteMargins: true);
                Assert.True(emptyChunk.IsEmpty);
                Assert.Equal(string.Empty, emptyChunk.BuildFieldCommand());
            }

            // 2) 1px narrow bitmap -> exact round-trip
            using (var narrowBmp = new SKBitmap(1, 3, SKColorType.Bgra8888, SKAlphaType.Premul))
            {
                narrowBmp.SetPixel(0, 0, SKColors.Black);
                narrowBmp.SetPixel(0, 1, SKColors.White);
                narrowBmp.SetPixel(0, 2, SKColors.Black);
                var chunk = ZplGfaRleEncoder.Encode1BppBitmap(narrowBmp, useRleCompression: true, trimWhiteMargins: false);
                Assert.False(chunk.IsEmpty);
                Assert.Equal(1, chunk.BytesPerRow);
                Assert.Equal(3, chunk.TotalBytes);
                Assert.DoesNotContain("Z", chunk.EncodedData, StringComparison.Ordinal);
                var decoded = ZplGfaRleEncoder.DecodeRleToBytes(chunk.EncodedData, chunk.BytesPerRow, chunk.TotalBytes);
                Assert.Equal(new byte[] { 0x80, 0x00, 0x80 }, decoded);
            }

            // 3) Wide row (> 400 nibbles, testing run lengths 1,2,3,19,20,21,380,399,400,401,820 and trailing ',' / '!')
            int[] runLens = { 1, 2, 3, 19, 20, 21, 380, 399, 400, 401, 820 };
            foreach (var runLen in runLens)
            {
                var totalNibbles = runLen + 4; // e.g., leading '8' + runLen*'F' + trailing '0's
                if ((totalNibbles & 1) == 1) totalNibbles++;
                var bytesPerRow = totalNibbles / 2;
                var widthPx = bytesPerRow * 8;

                using var wideBmp = new SKBitmap(widthPx, 2, SKColorType.Bgra8888, SKAlphaType.Premul);
                using (var canvas = new SKCanvas(wideBmp)) canvas.Clear(SKColors.White);
                // Put black pixels across runLen nibbles starting at nibble 1 (x=4 .. 4 + runLen*4 - 1)
                for (var x = 4; x < 4 + (runLen * 4); x++)
                {
                    wideBmp.SetPixel(x, 0, SKColors.Black);
                    wideBmp.SetPixel(x, 1, SKColors.Black);
                }

                var chunk = ZplGfaRleEncoder.Encode1BppBitmap(wideBmp, useRleCompression: true, trimWhiteMargins: false);
                Assert.DoesNotContain("Z", chunk.EncodedData, StringComparison.Ordinal);
                Assert.EndsWith(":", chunk.EncodedData, StringComparison.Ordinal);
                var decoded = ZplGfaRleEncoder.DecodeRleToBytes(chunk.EncodedData, chunk.BytesPerRow, chunk.TotalBytes);
                Assert.Equal(chunk.TotalBytes, decoded.Length);

                // Verify row 0 and row 1 pixels match exactly
                for (var y = 0; y < 2; y++)
                {
                    for (var x = 0; x < widthPx; x++)
                    {
                        var expectedBlack = x >= 4 && x < 4 + (runLen * 4);
                        var actualBlack = (decoded[y * bytesPerRow + (x >> 3)] & (0x80 >> (x & 7))) != 0;
                        Assert.Equal(expectedBlack, actualBlack);
                    }
                }
            }

            // 4) DecodeRleToBytes MUST reject trailing overflow, forbidden 'Z', dangling repeat count, and first-row ':'
            Assert.Throws<FormatException>(() => ZplGfaRleEncoder.DecodeRleToBytes("FFFF", 1, 1));
            Assert.Throws<FormatException>(() => ZplGfaRleEncoder.DecodeRleToBytes("FFZ", 1, 1));
            Assert.Throws<FormatException>(() => ZplGfaRleEncoder.DecodeRleToBytes(",G", 1, 1));
            Assert.Throws<FormatException>(() => ZplGfaRleEncoder.DecodeRleToBytes(":", 1, 1));
        }

        [Fact]
        public async Task TC_HW_04d_GenericTextOnlyDriver_And_UnmeasuredDpi_InferNameDpiEndToEndThroughPipeline()
        {
            var tpl = CreateRichZebraTemplate(columns: 1);
            var transport = new MockRawTransport();
            transport.Printers["Zebra ZT610 600DPI"] = new RawPrinterInfo
            {
                IsAvailable = true,
                PrinterName = "Zebra ZT610 600DPI",
                DriverName = "Generic / Text Only",
                PortName = "USB001"
            };

            // Simulate Generic/Text Only returning non-isotropic 120x72 GDI DPI
            var mockGdiNonIsotropic = new MockGdiBackend
            {
                MediaToReturn = new PrinterMediaInfo
                {
                    PrinterName = "Zebra ZT610 600DPI",
                    IsAvailable = true,
                    DpiX = 120,
                    DpiY = 72,
                    IsHardwareDpiMeasured = true
                }
            };

            var logger = new CapturingLogger();
            var routing = new AutoRoutingPrintBackend(null, logger, null, transport, mockGdiNonIsotropic);
            var pipeline = new PrintPipeline(backend: routing, logger: logger);

            var res = await pipeline.ExecuteAsync(new PrintPipelineRequest
            {
                InMemoryTemplate = new LoadedTemplate { Template = tpl },
                PrinterName = "Zebra ZT610 600DPI",
                Plan = new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }
            }, TestContext.Current.CancellationToken);

            Assert.True(res.Submitted, $"{res.ErrorCode}: {res.ErrorMessage}");
            Assert.Single(transport.SentJobs);
            var zpl600 = Encoding.UTF8.GetString(transport.SentJobs[0].Payload);
            // 80mm at 600 DPI = 1890 dots; matches BarTender/Seagull header (^PW + ^LH0,0, no ^LS0 / ^LL)
            Assert.Contains("^PW1890", zpl600);
            Assert.Contains("^LH0,0", zpl600);
            Assert.DoesNotContain("^LS0", zpl600);
            Assert.DoesNotContain("^LL", zpl600);
        }

        private sealed class InMemoryTestPrintController : PrintController
        {
            public bool EndPrintCalled { get; private set; }
            public bool EndPrintCancelFlag { get; private set; }
            private Bitmap? _surface;

            public override Graphics OnStartPage(PrintDocument document, PrintPageEventArgs e)
            {
                _surface?.Dispose();
                _surface = new Bitmap(64, 64, PixelFormat.Format32bppArgb);
                _surface.SetResolution(300, 300);
                return Graphics.FromImage(_surface);
            }

            public override void OnEndPage(PrintDocument document, PrintPageEventArgs e)
            {
                e.Graphics?.Dispose();
                _surface?.Dispose();
                _surface = null;
            }

            public override void OnEndPrint(PrintDocument document, PrintEventArgs e)
            {
                EndPrintCalled = true;
                EndPrintCancelFlag = e.Cancel;
                _surface?.Dispose();
                _surface = null;
            }
        }

        private sealed class CancelingRenderer : ILabelRenderer
        {
            private readonly SkiaLabelRenderer _inner = new SkiaLabelRenderer();
            private readonly CancellationTokenSource _cts;

            public CancelingRenderer(CancellationTokenSource cts) => _cts = cts;

            public SKBitmap RenderLabel(LabelTemplate template, ExpandedLabelData labelData, IReadOnlyDictionary<string, byte[]>? assets, RenderOptions options)
                => _inner.RenderLabel(template, labelData, assets, options);

            public SKBitmap RenderRow(LabelTemplate template, PrintRow row, IReadOnlyDictionary<string, byte[]>? assets, RenderOptions options)
            {
                var bmp = _inner.RenderRow(template, row, assets, options);
                _cts.Cancel();
                return bmp;
            }
        }

        [Fact]
        public async Task TC_HW_04d_GdiMidRenderCancel_SetsPrintEventCancelTrueAndThrowsOperationCanceled()
        {
            string? anyInstalledPrinter = null;
            foreach (string p in PrinterSettings.InstalledPrinters)
            {
                var ps = new PrinterSettings { PrinterName = p };
                if (ps.IsValid)
                {
                    anyInstalledPrinter = p;
                    break;
                }
            }

            if (anyInstalledPrinter == null)
            {
                return;
            }

            var tpl = CreateRichZebraTemplate(columns: 1);
            var expander = new BatchDataExpander();
            var rows = expander.PackIntoRows(
                expander.Expand(tpl, new TemplateRuntimeState(), new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 3 }, SystemClock.Instance),
                1).ToList();

            using var cts = new CancellationTokenSource();
            var controller = new InMemoryTestPrintController();
            var backend = new WindowsDriverPrintBackend(new CancelingRenderer(cts), expander, () => controller);

            await Assert.ThrowsAsync<OperationCanceledException>(() => backend.SubmitAsync(new PrintJobContext
            {
                PrinterName = anyInstalledPrinter,
                DocumentName = "CancelTest",
                Template = tpl,
                Rows = rows,
                TargetDpi = 300
            }, cts.Token));

            Assert.True(controller.EndPrintCalled);
            Assert.True(controller.EndPrintCancelFlag);
        }
    }
}
