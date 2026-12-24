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
    public sealed class DataSourceP2RenderingAndSdkTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class CapturingBackend : IPrintBackend
        {
            public string BackendName => "CapturingTestBackend";
            public bool FailOnSubmit { get; set; }
            public int SubmitCount { get; private set; }
            public List<PrintRow> LastRows { get; } = new List<PrintRow>();

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 160,
                PaperHeightMm = 50
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo
            {
                PrinterName = printerName,
                IsOnline = true,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext context, CancellationToken ct = default)
            {
                SubmitCount++;
                LastRows.Clear();
                LastRows.AddRange(context.Rows);
                if (FailOnSubmit)
                {
                    return Task.FromResult(new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                        ErrorMessage = "模拟打印队列拒绝"
                    });
                }

                return Task.FromResult(new PrintSubmitResult { Submitted = true });
            }
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_P2_Rend_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public async Task TC_DS_24_MultiFieldDifferentM_MultiColumn_SpoolerFailureNoRollback_AndConcurrentPipeline()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "multi_m_2col.albl");
                var clock = new FixedClock(new DateTime(2026, 12, 16, 14, 0, 0, DateTimeKind.Local));

                var snA = new TemplateField
                {
                    Id = "snA",
                    DisplayName = "SN_A",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule { DigitLength = 3, InitialStart = 1, CopiesPerNumber = 3 } // M=3
                };
                var snB = new TemplateField
                {
                    Id = "snB",
                    DisplayName = "SN_B",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule { DigitLength = 3, InitialStart = 10, CopiesPerNumber = null } // inherits batch
                };

                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "MultiM2Col",
                        Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 30, Columns = 2, ColumnGapMm = 2 },
                        Fields = new List<TemplateField> { snA, snB },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el1",
                                XMm = 2, YMm = 2, WidthMm = 44, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 9,
                                Segments = new List<DataSegment>
                                {
                                    DataSegment.Field(snA.Id),
                                    DataSegment.Fixed("-"),
                                    DataSegment.Field(snA.Id), // same field referenced twice -> identical value on same label
                                    DataSegment.Fixed("/"),
                                    DataSegment.Field(snB.Id)
                                }
                            }
                        }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                var backend = new CapturingBackend();
                var pipeline = new PrintPipeline(repository: repo, backend: backend, clock: clock);

                // Batch 1: SerialCount=3, CopiesPerSerial=1 -> 3 logical labels -> 2 rows in 2-col (row 0: [0,1], row 1: [2, null])
                var res1 = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 3, CopiesPerSerial = 1 }
                }, TestContext.Current.CancellationToken);

                Assert.True(res1.Submitted);
                Assert.True(res1.SerialProgressPersisted);
                Assert.Equal(2, backend.LastRows.Count);
                Assert.Equal("001-001/010", backend.LastRows[0].Slots[0]!.ElementValues["el1"]);
                Assert.Equal("001-001/011", backend.LastRows[0].Slots[1]!.ElementValues["el1"]);
                Assert.Equal("001-001/012", backend.LastRows[1].Slots[0]!.ElementValues["el1"]);
                Assert.Null(backend.LastRows[1].Slots[1]); // trailing blank

                // Batch 2: 2 labels -> snA advances to 002 with CopiesUsed=2; inject spooler failure -> progress MUST NOT roll back!
                backend.FailOnSubmit = true;
                var res2 = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 2, CopiesPerSerial = 1 }
                }, TestContext.Current.CancellationToken);
                Assert.False(res2.Submitted);
                Assert.Equal(LabelCraftErrorCode.SpoolerSubmitFailed, res2.ErrorCode);
                Assert.True(res2.SerialProgressPersisted);

                var afterFail = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                Assert.Equal(2, afterFail.RuntimeState.SerialProgressMap[snA.Id].LastUsedNumber);
                Assert.Equal(2, afterFail.RuntimeState.SerialProgressMap[snA.Id].CopiesUsed);
                Assert.Equal(14, afterFail.RuntimeState.SerialProgressMap[snB.Id].LastUsedNumber);

                // SDK fixed serial MUST NOT advance or write back progress
                backend.FailOnSubmit = false;
                var fileBytesBeforeSdk = File.ReadAllBytes(tplPath);
                using (var sdk = new LabelCraftClient(repository: repo, backend: backend, clock: clock))
                {
                    var sdkRes = await sdk.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra",
                        Quantity = 2
                    }, ct: TestContext.Current.CancellationToken);
                    Assert.True(sdkRes.Submitted);
                }
                Assert.Equal(fileBytesBeforeSdk, File.ReadAllBytes(tplPath));

                // Concurrent PrintPipeline calls on same template: no duplicate consumption
                var p1 = new PrintPipeline(repository: repo, backend: new CapturingBackend(), clock: clock);
                var p2 = new PrintPipeline(repository: repo, backend: new CapturingBackend(), clock: clock);
                var t1 = p1.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 2, CopiesPerSerial = 1 }
                }, TestContext.Current.CancellationToken);
                var t2 = p2.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.SerialIncrement, SerialCount = 2, CopiesPerSerial = 1 }
                }, TestContext.Current.CancellationToken);

                var results = await Task.WhenAll(t1, t2);
                Assert.All(results, r => Assert.True(r.Submitted));

                // Before concurrent calls: snA=(2, used=2), snB=14.
                // 4 more labels total -> snA: (2,3), (3,1), (3,2), (3,3) => LastUsedNumber=3, CopiesUsed=3; snB: 15,16,17,18 => 18.
                var afterConcurrent = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                Assert.Equal(3, afterConcurrent.RuntimeState.SerialProgressMap[snA.Id].LastUsedNumber);
                Assert.Equal(3, afterConcurrent.RuntimeState.SerialProgressMap[snA.Id].CopiesUsed);
                Assert.Equal(18, afterConcurrent.RuntimeState.SerialProgressMap[snB.Id].LastUsedNumber);
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TC_DS_26_DesktopAndSdkConsistency_ValidAndInvalidP2Templates()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "p2_sdk_consistency.albl");
                var clock = new FixedClock(new DateTime(2026, 6, 15, 9, 0, 0, DateTimeKind.Local));

                var codeField = new TemplateField
                {
                    Id = "f_code",
                    DisplayName = "Code",
                    SdkFieldName = "Code",
                    SourceType = FieldSourceType.ManualInput,
                    DefaultValue = "12-AB-P"
                };
                var offsetField = new TemplateField
                {
                    Id = "f_days",
                    DisplayName = "Days",
                    SdkFieldName = "Days",
                    SourceType = FieldSourceType.ManualInput,
                    DefaultValue = "10"
                };
                var snField = new TemplateField
                {
                    Id = "f_sn",
                    DisplayName = "SN",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule { DigitLength = 2, InitialStart = 18, Radix = 34 } // 18 -> 0J
                };

                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "P2SdkConsistency",
                        Page = new PageSetup { LabelWidthMm = 70, LabelHeightMm = 40, Columns = 1 },
                        Fields = new List<TemplateField> { codeField, offsetField, snField },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_main",
                                XMm = 3, YMm = 3, WidthMm = 64, HeightMm = 12,
                                FontFamily = "Arial", FontSizePt = 9,
                                Segments = new List<DataSegment>
                                {
                                    new DataSegment
                                    {
                                        IsFieldReference = true,
                                        Value = codeField.Id,
                                        DataType = new SegmentDataType { InputMask = "99-AA-X", CustomCharacterSet = "PQ" },
                                        Transform = new SegmentTransform
                                        {
                                            SearchReplace = new List<SearchReplaceRule> { new SearchReplaceRule { Find = "-", Replace = "", IsRegex = true } },
                                            PositionEdits = new List<PositionEditRule> { new PositionEditRule { Kind = PositionEditKind.Insert, Index = 0, Text = "[" } }
                                        }
                                    },
                                    DataSegment.Fixed("] "),
                                    new DataSegment
                                    {
                                        IsFieldReference = false,
                                        Value = "",
                                        DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock, DateTimeFormat = "yyyyMMdd" },
                                        Transform = new SegmentTransform { DateTimeOffsetFieldId = offsetField.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days }
                                    },
                                    DataSegment.Fixed(" "),
                                    DataSegment.Field(snField.Id)
                                }
                            }
                        }
                    }
                };

                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);

                var desktopBackend = new CapturingBackend();
                var desktopPipeline = new PrintPipeline(repository: repo, backend: desktopBackend, clock: clock);
                var desktopRes = await desktopPipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    PersistManualInputs = false,
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.FixedContent,
                        FixedQuantity = 1,
                        ResolvedManualInputs = new Dictionary<string, string>
                        {
                            [codeField.Id] = "34-CD-Q",
                            [offsetField.Id] = "5"
                        }
                    }
                }, TestContext.Current.CancellationToken);
                Assert.True(desktopRes.Submitted);
                var desktopRendered = desktopBackend.LastRows[0].Slots[0]!.ElementValues["el_main"];
                Assert.Equal("[34CDQ] 20260620 0J", desktopRendered);

                var sdkBackend = new CapturingBackend();
                var sdkRawCallbackValues = new List<PrintedLabelValues>();
                var fileBytesBefore = File.ReadAllBytes(tplPath);
                using (var sdk = new LabelCraftClient(repository: repo, backend: sdkBackend, clock: clock))
                {
                    var sdkRes = await sdk.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string>
                        {
                            ["Code"] = "34-CD-Q",
                            ["Days"] = "5"
                        }
                    }, batch => sdkRawCallbackValues.AddRange(batch), TestContext.Current.CancellationToken);

                    Assert.True(sdkRes.Submitted);
                    Assert.Equal(desktopRendered, sdkBackend.LastRows[0].Slots[0]!.ElementValues["el_main"]);
                    // SDK callback returns raw field value (before transform)
                    Assert.Equal("34-CD-Q", sdkRawCallbackValues[0].FieldValues[codeField.Id]);

                    // Invalid mask input -> both Desktop & SDK return DataTypeMismatch
                    var sdkBad = await sdk.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string> { ["Code"] = "BAD", ["Days"] = "5" }
                    }, ct: TestContext.Current.CancellationToken);
                    Assert.False(sdkBad.Submitted);
                    Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, sdkBad.ErrorCode);
                }

                // File untouched by SDK
                Assert.Equal(fileBytesBefore, File.ReadAllBytes(tplPath));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task P1_02_VariableOffset_IndirectCycle_PrintPipelineAndSdk_FailClosed_ZeroQueue_NoProgressChange()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "p2_var_offset_cycle.albl");
                var clock = new FixedClock(new DateTime(2026, 6, 15, 9, 0, 0, DateTimeKind.Local));

                var daysField = new TemplateField
                {
                    Id = "f_days",
                    DisplayName = "Days",
                    SdkFieldName = "Days",
                    SourceType = FieldSourceType.ManualInput,
                    DefaultValue = "7"
                };
                var snField = new TemplateField
                {
                    Id = "f_sn",
                    DisplayName = "SN",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule { DigitLength = 4, InitialStart = 1 }
                };

                // Mixed ObjectValue + VariableOffset indirect cycle:
                // el_a (FieldReference f_days + ObjectValue el_b) -> el_b (DateTimeOffsetFieldId f_days) -> el_a
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "VarOffsetCyclePipelineSdk",
                        Page = new PageSetup { LabelWidthMm = 70, LabelHeightMm = 40, Columns = 1 },
                        Fields = new List<TemplateField> { daysField, snField },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_a",
                                XMm = 3, YMm = 3, WidthMm = 60, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 9,
                                Segments = new List<DataSegment> { DataSegment.Field(daysField.Id), new DataSegment { IsObjectReference = true, Value = "el_b" } }
                            },
                            new TextElement
                            {
                                Id = "el_b",
                                XMm = 3, YMm = 15, WidthMm = 60, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 9,
                                Segments = new List<DataSegment>
                                {
                                    new DataSegment
                                    {
                                        IsFieldReference = false,
                                        Value = "",
                                        DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock, DateTimeFormat = "yyyy-MM-dd" },
                                        Transform = new SegmentTransform { DateTimeOffsetFieldId = daysField.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days }
                                    }
                                }
                            },
                            new TextElement
                            {
                                Id = "el_sn",
                                XMm = 3, YMm = 27, WidthMm = 60, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 9,
                                Segments = new List<DataSegment> { DataSegment.Field(snField.Id) }
                            }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        SerialProgressMap =
                        {
                            [snField.Id] = new SerialProgress
                            {
                                LastUsedNumber = 10,
                                RuleDigitLengthSnapshot = 4,
                                LastUsedDateLocal = "2026-06-15"
                            }
                        }
                    }
                };

                await repo.SaveTemplateAsync(tplPath, loaded, ct: TestContext.Current.CancellationToken);
                var fileBytesBefore = File.ReadAllBytes(tplPath);

                // 1. PrintPipeline must fail-closed with ObjectReferenceInvalid, 0 submitted, progress unchanged
                var desktopBackend = new CapturingBackend();
                var pipeline = new PrintPipeline(repository: repo, backend: desktopBackend, clock: clock);
                var desktopRes = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    PersistManualInputs = false,
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { [daysField.Id] = "7" }
                    }
                }, TestContext.Current.CancellationToken);

                Assert.False(desktopRes.Submitted);
                Assert.Equal(LabelCraftErrorCode.ObjectReferenceInvalid, desktopRes.ErrorCode);
                Assert.Equal(0, desktopBackend.SubmitCount);
                Assert.Equal(fileBytesBefore, File.ReadAllBytes(tplPath));

                var reloadedAfterDesktop = await repo.LoadAsync(tplPath, TestContext.Current.CancellationToken);
                Assert.Equal(10, reloadedAfterDesktop.RuntimeState.SerialProgressMap[snField.Id].LastUsedNumber);

                // 2. SDK must fail-closed with ObjectReferenceInvalid, 0 submitted, file untouched
                var sdkBackend = new CapturingBackend();
                using (var sdk = new LabelCraftClient(repository: repo, backend: sdkBackend, clock: clock))
                {
                    var sdkRes = await sdk.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string> { ["Days"] = "7" }
                    }, ct: TestContext.Current.CancellationToken);

                    Assert.False(sdkRes.Submitted);
                    Assert.Equal(LabelCraftErrorCode.ObjectReferenceInvalid, sdkRes.ErrorCode);
                    Assert.Equal(0, sdkBackend.SubmitCount);
                }

                Assert.Equal(fileBytesBefore, File.ReadAllBytes(tplPath));
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
        }
    }
}
