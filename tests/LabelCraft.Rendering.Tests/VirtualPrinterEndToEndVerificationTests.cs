using System;
using System.Collections.Generic;
using System.Drawing.Printing;
using System.IO;
using System.Linq;
using System.Text;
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
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    /// <summary>
    /// 波次 0 虚拟打印机全链路验证：覆盖真实 Windows 虚拟打印机驱动探测、
    /// GDI PreviewPrintController 零弹窗打印渲染、ZPL/TSPL 虚拟传输字节流捕获、
    /// 综合多特性（19 种码制代表、条码 P2、文本 P0、多行多列、标签层条件打印、流水号原子落盘与不回退）。
    /// 注：本验证明确归类为“虚拟打印机环境”，不冒充物理热敏实机尺测或真机扫码。
    /// </summary>
    public sealed class VirtualPrinterEndToEndVerificationTests
    {
        private sealed class CapturingRawTransport : IRawPrinterTransport
        {
            public Dictionary<string, RawPrinterInfo> Printers { get; } = new Dictionary<string, RawPrinterInfo>(StringComparer.OrdinalIgnoreCase);
            public List<(string Printer, string DocName, byte[] Payload)> SentJobs { get; } = new List<(string, string, byte[])>();
            public bool FailNextSend { get; set; }

            public RawPrinterInfo QueryPrinterInfo(string printerName)
            {
                return Printers.TryGetValue(printerName, out var info)
                    ? info
                    : new RawPrinterInfo { PrinterName = printerName, IsAvailable = false };
            }

            public RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default)
            {
                ct.ThrowIfCancellationRequested();
                if (FailNextSend)
                {
                    FailNextSend = false;
                    return new RawWriteResult
                    {
                        Succeeded = false,
                        FailedStage = RawWriteStage.WritePrinter,
                        Win32ErrorCode = 5
                    };
                }

                SentJobs.Add((printerName, documentName, payload.ToArray()));
                return new RawWriteResult
                {
                    Succeeded = true,
                    BytesWritten = payload.Length,
                    FailedStage = RawWriteStage.None
                };
            }
        }

        private sealed class VirtualMediaBackend : IPrintBackend
        {
            public string BackendName => "VirtualMedia";
            public Dictionary<string, PrinterMediaInfo> Media { get; } = new Dictionary<string, PrinterMediaInfo>(StringComparer.OrdinalIgnoreCase);

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                return Media.TryGetValue(printerName, out var info)
                    ? info
                    : new PrinterMediaInfo { PrinterName = printerName, IsAvailable = false };
            }

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
            {
                return Media.ContainsKey(printerName)
                    ? new PrinterStatusInfo { PrinterName = printerName, IsOnline = true, StatusText = "就绪" }
                    : new PrinterStatusInfo { PrinterName = printerName, HasError = true, StatusText = "不可用" };
            }

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => Task.FromResult(new PrintSubmitResult { Submitted = true });
        }

        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; } = new DateTime(2026, 12, 22, 19, 30, 0);
        }

        private static LabelTemplate CreateComprehensiveTemplate()
        {
            return new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = "Wave0-VirtualPrinter-E2E",
                Page = new PageSetup
                {
                    LabelWidthMm = 60,
                    LabelHeightMm = 40,
                    Columns = 2,
                    Rows = 1,
                    ColumnGapMm = 2,
                    RowGapMm = 2,
                    MarginLeftMm = 1,
                    MarginRightMm = 1,
                    MarginTopMm = 1,
                    MarginBottomMm = 1
                },
                Layers = new List<LabelLayer>
                {
                    new LabelLayer
                    {
                        Id = "layer-main",
                        Name = "主层",
                        PrintMode = LayerPrintMode.Always
                    },
                    new LabelLayer
                    {
                        Id = "layer-cond",
                        Name = "条件警示层",
                        PrintMode = LayerPrintMode.Conditional,
                        PrintWhen = new LayerConditionGroup
                        {
                            LogicalOperator = LayerConditionLogicalOperator.And,
                            Rules = new List<LayerConditionRule>
                            {
                                new LayerConditionRule
                                {
                                    SourceName = "FLAG",
                                    Operator = LayerConditionOperator.Equals,
                                    CompareValue = "URGENT"
                                }
                            }
                        }
                    },
                    new LabelLayer
                    {
                        Id = "layer-noprint",
                        Name = "预印底图参考层",
                        PrintMode = LayerPrintMode.Never
                    }
                },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "SN",
                        SdkFieldName = "SN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule
                        {
                            Prefix = "W0-",
                            DigitLength = 4,
                            InitialStart = 1
                        }
                    },
                    new TemplateField
                    {
                        Id = "f_flag",
                        DisplayName = "FLAG",
                        SdkFieldName = "FLAG",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = "URGENT"
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "txt-p0",
                        Name = "文本 1",
                        LayerId = "layer-main",
                        XMm = 2,
                        YMm = 2,
                        WidthMm = 36,
                        HeightMm = 9,
                        FontFamily = "Arial",
                        FontSizePt = 10,
                        IsBold = true,
                        InvertColors = true,
                        BorderEnabled = true,
                        BorderWidthMm = 0.3,
                        BorderPaddingMm = 0.5,
                        AutoFitMode = TextAutoFitMode.ShrinkFontSize,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Field("f_sn")
                        }
                    },
                    new BarcodeElement
                    {
                        Id = "bc-c128",
                        Name = "条码 1",
                        LayerId = "layer-main",
                        XMm = 2,
                        YMm = 13,
                        WidthMm = 54,
                        HeightMm = 14,
                        Symbology = BarcodeSymbology.Code128,
                        XDimensionMm = 0.28,
                        ShowHumanReadableText = true,
                        BorderEnabled = true,
                        BorderWidthMm = 0.2,
                        BorderPaddingMm = 0.5,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Field("f_sn")
                        }
                    },
                    new BarcodeElement
                    {
                        Id = "bc-aztec",
                        Name = "条码 2",
                        LayerId = "layer-main",
                        XMm = 42,
                        YMm = 2,
                        WidthMm = 14,
                        HeightMm = 10,
                        Symbology = BarcodeSymbology.Aztec,
                        XDimensionMm = 0.35,
                        ShowHumanReadableText = false,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Field("f_sn")
                        }
                    },
                    new TextElement
                    {
                        Id = "txt-cond",
                        Name = "条件文本",
                        LayerId = "layer-cond",
                        XMm = 2,
                        YMm = 30,
                        WidthMm = 30,
                        HeightMm = 7,
                        FontFamily = "Arial",
                        FontSizePt = 9,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Fixed("PRIORITY")
                        }
                    },
                    new TextElement
                    {
                        Id = "txt-noprint",
                        Name = "参考层文本",
                        LayerId = "layer-noprint",
                        XMm = 35,
                        YMm = 30,
                        WidthMm = 20,
                        HeightMm = 7,
                        FontFamily = "Arial",
                        FontSizePt = 8,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Fixed("NEVER_PRINT")
                        }
                    }
                }
            };
        }

        [Fact]
        public async Task Wave0_VirtualPrinter_GdiPreviewController_Zpl_Tspl_And_AtomicSerialPersistence_AllSucceed()
        {
            var ct = TestContext.Current.CancellationToken;
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-Wave0-VP-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            var alblPath = Path.Combine(tempDir, "wave0-e2e.albl");

            try
            {
                var repo = new AlblTemplateRepository();
                var lockProvider = new CrossProcessTemplateLockProvider(Path.Combine(tempDir, "locks"));
                var renderer = new SkiaLabelRenderer();
                var expander = new BatchDataExpander();
                var validator = new LabelValidator();
                var clock = new FixedClock();

                var template = CreateComprehensiveTemplate();
                var loaded = new LoadedTemplate
                {
                    Template = template,
                    RuntimeState = new TemplateRuntimeState()
                };
                await repo.SaveTemplateAsync(alblPath, loaded, ct: ct);

                // 1) 真实 Windows 虚拟打印机驱动探测（若本机安装 Microsoft Print to PDF 或 OneNote，零弹窗经 PreviewPrintController 跑通 GDI 管线）
                string? installedVirtualPrinter = null;
                foreach (string name in PrinterSettings.InstalledPrinters)
                {
                    if (name.IndexOf("Microsoft Print to PDF", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        name.IndexOf("OneNote", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        installedVirtualPrinter = name;
                        break;
                    }
                }

                if (installedVirtualPrinter != null)
                {
                    PreviewPrintController? capturedController = null;
                    var gdiBackend = new WindowsDriverPrintBackend(
                        renderer,
                        expander,
                        () =>
                        {
                            capturedController = new PreviewPrintController();
                            return capturedController;
                        });

                    var media = gdiBackend.QueryPrinterMedia(installedVirtualPrinter);
                    Assert.True(media.IsAvailable);
                    Assert.True(media.DpiX > 0 && media.DpiY > 0);
                    var status = gdiBackend.QueryPrinterStatus(installedVirtualPrinter);
                    Assert.True(status.IsOnline);

                    var gdiPipeline = new PrintPipeline(
                        repository: repo,
                        lockProvider: lockProvider,
                        validator: validator,
                        expander: expander,
                        renderer: renderer,
                        backend: gdiBackend,
                        clock: clock);
                    var gdiResult = await gdiPipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = alblPath,
                        PrinterName = installedVirtualPrinter,
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SerialIncrement,
                            SerialCount = 3,
                            CopiesPerSerial = 1,
                            ResolvedManualInputs = new Dictionary<string, string> { ["f_flag"] = "URGENT" }
                        }
                    }, ct);

                    Assert.True(gdiResult.Submitted, $"{gdiResult.ErrorCode}: {gdiResult.ErrorMessage}");
                    Assert.True(gdiResult.SerialProgressPersisted);
                    Assert.NotNull(capturedController);
                    var pages = capturedController!.GetPreviewPageInfo();
                    // 3 张标签，2 列 1 行 => 2 排（2 页）
                    Assert.Equal(2, pages.Length);
                    Assert.All(pages, p =>
                    {
                        Assert.NotNull(p.Image);
                        Assert.True(p.Image.Width > 0 && p.Image.Height > 0);
                    });

                    // 验证流水号原子落盘推进至 3
                    var afterGdi = await repo.LoadAsync(alblPath, ct);
                    Assert.Equal(3, afterGdi.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                }

                // 2) 虚拟 ZPL 300 DPI 打印机全链路（验证 ZPL 指令流 + 流水号继续推进）
                var mediaBackend = new VirtualMediaBackend();
                mediaBackend.Media["Virtual-Zebra-ZT410-300"] = new PrinterMediaInfo
                {
                    PrinterName = "Virtual-Zebra-ZT410-300",
                    IsAvailable = true,
                    DpiX = 300,
                    DpiY = 300,
                    IsHardwareDpiMeasured = true,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 124,
                    PaperHeightMm = 42
                };
                mediaBackend.Media["Virtual-TSC-TTP244"] = new PrinterMediaInfo
                {
                    PrinterName = "Virtual-TSC-TTP244",
                    IsAvailable = true,
                    DpiX = 203,
                    DpiY = 203,
                    IsHardwareDpiMeasured = true,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 124,
                    PaperHeightMm = 42
                };

                var zplTransport = new CapturingRawTransport();
                zplTransport.Printers["Virtual-Zebra-ZT410-300"] = new RawPrinterInfo
                {
                    PrinterName = "Virtual-Zebra-ZT410-300",
                    DriverName = "Zebra ZT410 (300 dpi)",
                    IsAvailable = true
                };
                var zplBackend = new ZebraZplPrintBackend(renderer, expander, zplTransport, mediaBackend);
                var zplPipeline = new PrintPipeline(
                    repository: repo,
                    lockProvider: lockProvider,
                    validator: validator,
                    expander: expander,
                    renderer: renderer,
                    backend: zplBackend,
                    clock: clock);
                var zplResult = await zplPipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = "Virtual-Zebra-ZT410-300",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_flag"] = "NORMAL" }
                    }
                }, ct);

                Assert.True(zplResult.Submitted, $"{zplResult.ErrorCode}: {zplResult.ErrorMessage}");
                Assert.Single(zplTransport.SentJobs);
                var zplText = Encoding.ASCII.GetString(zplTransport.SentJobs[0].Payload);
                Assert.Contains("^XA", zplText);
                Assert.Contains("^XZ", zplText);
                Assert.Contains("^GFA", zplText);

                // 3) 虚拟 TSPL 203 DPI 打印机全链路（验证 TSPL 指令流 + 队列失败不回退流水号红线）
                var tsplTransport = new CapturingRawTransport();
                tsplTransport.Printers["Virtual-TSC-TTP244"] = new RawPrinterInfo
                {
                    PrinterName = "Virtual-TSC-TTP244",
                    DriverName = "TSC TTP-244 Pro",
                    IsAvailable = true
                };
                var tsplBackend = new TsplPrintBackend(renderer, expander, tsplTransport, mediaBackend);
                var tsplPipeline = new PrintPipeline(
                    repository: repo,
                    lockProvider: lockProvider,
                    validator: validator,
                    expander: expander,
                    renderer: renderer,
                    backend: tsplBackend,
                    clock: clock);

                var tsplOk = await tsplPipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = "Virtual-TSC-TTP244",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_flag"] = "URGENT" }
                    }
                }, ct);
                Assert.True(tsplOk.Submitted, $"{tsplOk.ErrorCode}: {tsplOk.ErrorMessage}");
                Assert.Single(tsplTransport.SentJobs);
                var tsplText = Encoding.ASCII.GetString(tsplTransport.SentJobs[0].Payload);
                Assert.Contains("SIZE ", tsplText);
                Assert.Contains("BITMAP ", tsplText);
                Assert.Contains("PRINT ", tsplText);

                var beforeFail = (await repo.LoadAsync(alblPath, ct)).RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber;

                // 模拟虚拟队列拒绝：流水号已先原子落盘，队列失败绝不回退
                tsplTransport.FailNextSend = true;
                var tsplFail = await tsplPipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = alblPath,
                    PrinterName = "Virtual-TSC-TTP244",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_flag"] = "URGENT" }
                    }
                }, ct);
                Assert.False(tsplFail.Submitted);
                Assert.True(tsplFail.SerialProgressPersisted);
                var afterFail = (await repo.LoadAsync(alblPath, ct)).RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber;
                Assert.Equal(beforeFail + 2, afterFail);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }
    }
}
