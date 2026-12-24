using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Sdk;
using Xunit;

namespace LabelCraft.Rendering.Tests
{
    public sealed class GlobalDataSourcePipelineAndSdkTests : IDisposable
    {
        private readonly string _tempDir;

        public GlobalDataSourcePipelineAndSdkTests()
        {
            _tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_GdsPipe_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_tempDir);
        }

        public void Dispose()
        {
            try
            {
                if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true);
            }
            catch { }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeBackend";
            public bool ShouldFailSubmit { get; set; }
            public List<PrintJobContext> SubmittedJobs { get; } = new List<PrintJobContext>();

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo
            {
                PrinterName = printerName,
                IsOnline = true,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                if (ShouldFailSubmit)
                {
                    return Task.FromResult(new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                        ErrorMessage = "模拟打印队列拒绝"
                    });
                }

                lock (SubmittedJobs)
                {
                    SubmittedJobs.Add(job);
                }

                return Task.FromResult(new PrintSubmitResult { Submitted = true });
            }
        }

        private async Task<string> CreateTemplateReferencingGlobalAsync(string fileName, string globalSerialId, string? globalVarId = null)
        {
            var repo = new AlblTemplateRepository();
            var segments = new List<DataSegment> { DataSegment.GlobalDataSource(globalSerialId, "全厂号") };
            if (!string.IsNullOrWhiteSpace(globalVarId))
            {
                segments.Add(DataSegment.Fixed("-"));
                segments.Add(DataSegment.GlobalDataSource(globalVarId!, "公司名"));
            }

            var tpl = new LabelTemplate
            {
                Name = fileName,
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "t1",
                        Name = "文本 1",
                        XMm = 5,
                        YMm = 5,
                        WidthMm = 70,
                        HeightMm = 15,
                        FontFamily = "Arial",
                        FontSizePt = 10,
                        Segments = segments
                    }
                }
            };
            var path = Path.Combine(_tempDir, fileName);
            await repo.SaveTemplateAsync(path, new LoadedTemplate { Template = tpl });
            return path;
        }

        [Fact]
        public async Task TC_GDS_05_CrossLabelGlobalSerial_SharedProgressAndNoRollbackOnSpoolerFail()
        {
            var globalPath = Path.Combine(_tempDir, "global.json");
            var store = new FileGlobalDataSourceStore();
            await store.SaveAsync(new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "g_sn",
                        DisplayName = "全厂流水号",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = "SN", DigitLength = 4, InitialStart = 1 }
                    }
                }
            }, globalPath);

            var tplA = await CreateTemplateReferencingGlobalAsync("labelA.albl", "g_sn");
            var tplB = await CreateTemplateReferencingGlobalAsync("labelB.albl", "g_sn");

            var backend = new FakePrintBackend();
            var pipeline = new PrintPipeline(backend: backend, globalDataSourceStore: store);

            // Print 3 labels on Template A -> consumes 1, 2, 3
            var resA = await pipeline.ExecuteAsync(new PrintPipelineRequest
            {
                TemplatePath = tplA,
                GlobalDataSourceStorePath = globalPath,
                PrinterName = "FakePrinter",
                Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 3, CopiesPerSerial = 1 }
            });
            Assert.True(resA.Submitted);
            Assert.True(resA.SerialProgressPersisted);

            // Print 2 labels on Template B -> must continue from 4, 5!
            var resB = await pipeline.ExecuteAsync(new PrintPipelineRequest
            {
                TemplatePath = tplB,
                GlobalDataSourceStorePath = globalPath,
                PrinterName = "FakePrinter",
                Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 2, CopiesPerSerial = 1 }
            });
            Assert.True(resB.Submitted);
            Assert.Equal("SN0004", backend.SubmittedJobs[1].Rows[0].Slots[0]!.ElementValues["t1"]);
            Assert.Equal("SN0005", backend.SubmittedJobs[1].Rows[1].Slots[0]!.ElementValues["t1"]);

            // Spooler failure must NOT roll back persisted global serial progress (6, 7)
            backend.ShouldFailSubmit = true;
            var resFail = await pipeline.ExecuteAsync(new PrintPipelineRequest
            {
                TemplatePath = tplA,
                GlobalDataSourceStorePath = globalPath,
                PrinterName = "FakePrinter",
                Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 2, CopiesPerSerial = 1 }
            });
            Assert.False(resFail.Submitted);
            Assert.Equal(LabelCraftErrorCode.SpoolerSubmitFailed, resFail.ErrorCode);
            Assert.True(resFail.SerialProgressPersisted);

            var afterFail = await store.LoadAsync(globalPath);
            Assert.Equal(7, afterFail.RuntimeState.SerialProgressMap["g_sn"].LastUsedNumber);
        }

        [Fact]
        public async Task TC_GDS_07_Sdk_FieldsPreviewAndPrint_DoesNotMutateGlobalState()
        {
            var globalPath = Path.Combine(_tempDir, "sdk_global.json");
            var store = new FileGlobalDataSourceStore();
            await store.SaveAsync(new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "g_sn",
                        DisplayName = "GlobalSN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = "G", DigitLength = 4, InitialStart = 1 }
                    },
                    new TemplateField
                    {
                        Id = "g_var",
                        DisplayName = "Company",
                        SdkFieldName = "Company",
                        SourceType = FieldSourceType.ManualInput,
                        DefaultValue = "DEFAULT_CO"
                    }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    SerialProgressMap = { ["g_sn"] = new SerialProgress { LastUsedNumber = 10, RulePrefixSnapshot = "G", RuleDigitLengthSnapshot = 4 } }
                }
            }, globalPath);

            var tplPath = await CreateTemplateReferencingGlobalAsync("sdk_tpl.albl", "g_sn", "g_var");
            var backend = new FakePrintBackend();
            using var client = new LabelCraftClient(backend: backend, globalDataSourceStore: store, globalDataSourceStorePath: globalPath);

            var fields = await client.GetTemplateFieldsAsync(tplPath);
            Assert.Equal(2, fields.Count);
            Assert.All(fields, f => Assert.True(f.IsGlobal));

            var preview = await client.RenderPreviewAsync(new SdkPreviewRequest
            {
                TemplatePath = tplPath,
                GlobalDataSourceStorePath = globalPath,
                FieldValues = new Dictionary<string, string> { ["company"] = "SDK_OVERRIDE" },
                Dpi = 203
            });
            Assert.True(preview.Succeeded);
            Assert.NotNull(preview.PngBytes);
            Assert.Equal("SDK_OVERRIDE", preview.ResolvedFieldValues["g_var"]);
            Assert.Equal("G0010", preview.ResolvedFieldValues["g_sn"]);

            var printRes = await client.PrintAsync(new SdkPrintRequest
            {
                TemplatePath = tplPath,
                GlobalDataSourceStorePath = globalPath,
                PrinterName = "FakePrinter",
                Quantity = 2,
                FieldValues = new Dictionary<string, string> { ["COMPANY"] = "SDK_PRINT_VAL" }
            });
            Assert.True(printRes.Submitted);
            Assert.Equal("G0010-SDK_PRINT_VAL", backend.SubmittedJobs[0].Rows[0].Slots[0]!.ElementValues["t1"]);

            // Global serial & manual values must remain untouched by SDK
            var afterDoc = await store.LoadAsync(globalPath);
            Assert.Equal(10, afterDoc.RuntimeState.SerialProgressMap["g_sn"].LastUsedNumber);
            Assert.False(afterDoc.RuntimeState.LastManualValues.ContainsKey("g_var"));
        }

        [Fact]
        public async Task TC_GDS_10_CrossMachineMissingGlobal_FailClosedAndRecoverByImport()
        {
            var machineAStore = Path.Combine(_tempDir, "machineA.json");
            var machineBStore = Path.Combine(_tempDir, "machineB.json");
            var exportFile = Path.Combine(_tempDir, "export.json");
            var store = new FileGlobalDataSourceStore();

            await store.SaveAsync(new GlobalDataSourceDocument
            {
                DataSources = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "g_sn",
                        DisplayName = "全厂号",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = "M", DigitLength = 4, InitialStart = 1 }
                    }
                }
            }, machineAStore);
            await store.ExportToFileAsync(exportFile, includeRuntimeState: false, storePath: machineAStore);

            var tplPath = await CreateTemplateReferencingGlobalAsync("cross_machine.albl", "g_sn");
            var backend = new FakePrintBackend();
            using var clientB = new LabelCraftClient(backend: backend, globalDataSourceStore: store, globalDataSourceStorePath: machineBStore);

            // Strict preview on Machine B (missing global store) -> GLOBAL_DATA_SOURCE_NOT_FOUND
            var strictPrev = await clientB.RenderPreviewAsync(new SdkPreviewRequest
            {
                TemplatePath = tplPath,
                GlobalDataSourceStorePath = machineBStore,
                StrictValidation = true
            });
            Assert.False(strictPrev.Succeeded);
            Assert.Equal(LabelCraftErrorCode.GlobalDataSourceNotFound, strictPrev.ErrorCode);

            // Non-strict preview returns image + GlobalDataSourceNotFound error
            var lenientPrev = await clientB.RenderPreviewAsync(new SdkPreviewRequest
            {
                TemplatePath = tplPath,
                GlobalDataSourceStorePath = machineBStore,
                StrictValidation = false
            });
            Assert.True(lenientPrev.Succeeded);
            Assert.Contains(lenientPrev.ValidationErrors, e => e.ErrorCode == LabelCraftErrorCode.GlobalDataSourceNotFound);

            // Print on Machine B blocked without submitting to spooler
            var printBlocked = await clientB.PrintAsync(new SdkPrintRequest
            {
                TemplatePath = tplPath,
                GlobalDataSourceStorePath = machineBStore,
                PrinterName = "FakePrinter",
                Quantity = 1
            });
            Assert.False(printBlocked.Submitted);
            Assert.Equal(LabelCraftErrorCode.GlobalDataSourceNotFound, printBlocked.ErrorCode);
            Assert.Empty(backend.SubmittedJobs);

            // Import global data sources on Machine B -> now succeeds!
            await store.ImportFromFileAsync(exportFile, storePath: machineBStore);
            var printOk = await clientB.PrintAsync(new SdkPrintRequest
            {
                TemplatePath = tplPath,
                GlobalDataSourceStorePath = machineBStore,
                PrinterName = "FakePrinter",
                Quantity = 1
            });
            Assert.True(printOk.Submitted);
            Assert.Single(backend.SubmittedJobs);
        }
    }
}
