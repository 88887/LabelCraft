using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Migration;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Sdk;
using SkiaSharp;

namespace LabelCraft.Sdk.Net472Tests
{
    internal static class Program
    {
        private sealed class FakePrintBackend : IPrintBackend
        {
            public bool FailOnSubmit { get; set; }
            public bool CancelOnSubmit { get; set; }
            public int SubmitCalls { get; private set; }
            public string BackendName => "FakeTestBackend";

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                if (string.Equals(printerName, "INVALID_PRINTER", StringComparison.OrdinalIgnoreCase))
                {
                    return new PrinterMediaInfo { PrinterName = printerName, IsAvailable = false };
                }

                return new PrinterMediaInfo
                {
                    PrinterName = printerName,
                    IsAvailable = true,
                    DpiX = 203,
                    DpiY = 203,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80.0,
                    PaperHeightMm = 50.0
                };
            }

            public PrinterStatusInfo QueryPrinterStatus(string printerName) =>
                new PrinterStatusInfo { PrinterName = printerName, IsOnline = true, StatusText = "就绪" };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmitCalls++;
                ct.ThrowIfCancellationRequested();
                if (CancelOnSubmit)
                {
                    throw new OperationCanceledException("模拟打印队列提交取消", ct);
                }

                if (FailOnSubmit)
                {
                    return Task.FromResult(new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                        ErrorMessage = "模拟打印队列拒绝接收"
                    });
                }

                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        private sealed class StepClock : IClock
        {
            private int _tick;
            public DateTime Now
            {
                get
                {
                    var n = Interlocked.Increment(ref _tick);
                    return n <= 2
                        ? new DateTime(2026, 12, 10, 23, 59, 59)
                        : new DateTime(2026, 12, 11, 0, 0, 1);
                }
            }
        }

        private static int Main(string[] args)
        {
            try
            {
                var arch = IntPtr.Size == 4 ? "x86" : "x64";
                var nativeOk = SdkRuntimeProbe.VerifyNativeRuntime();
                Console.WriteLine($"[NET472-{arch}] IntPtr.Size={IntPtr.Size}, VerifyNativeRuntime={nativeOk}");
                if (!nativeOk) return 1;

                RunAllSdkAndPipelineTestsAsync(arch).GetAwaiter().GetResult();
                RunLayerSdkTestsAsync(arch).GetAwaiter().GetResult();
                RunDataSourceDescriptionSdkTestsAsync(arch).GetAwaiter().GetResult();
                RunExtendedBarcodesSdkTestsAsync(arch).GetAwaiter().GetResult();
                Console.WriteLine($"[NET472-{arch}] ALL SDK & PIPELINE TESTS PASSED (TC-SDK-01~16 + TC-UI-06 + TC-LYR-08 + TC-GDS-12 + TC-BC-24).");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"[NET472] TEST FAILED: {ex}");
                return 1;
            }
        }

        private static async Task RunAllSdkAndPipelineTestsAsync(string arch)
        {
            var scratch = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sdk-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(scratch, "sdk_sample.albl");
                await repo.SaveTemplateAsync(tplPath, CreateSdkTemplate());

                var backend = new FakePrintBackend();
                var logger = new FileDiagnosticLogger(Path.Combine(scratch, "logs"));
                using (var client = new LabelCraftClient(repo, new CrossProcessTemplateLockProvider(), backend, new StepClock(), logger: logger))
                {
                    // TC-SDK-01 & 02: GetTemplateFields returns all fields including same-named SDK fields individually
                    var fields = await client.GetTemplateFieldsAsync(tplPath);
                    Assert(fields.Count == 5, $"Expected 5 fields, got {fields.Count}");
                    Assert(fields.Count(f => f.SdkFieldName == "Lot") == 2, "Expected 2 fields sharing SDK name 'Lot'");

                    // TC-SDK-03: Case-insensitive matching
                    var r3 = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 2,
                        FieldValues = new Dictionary<string, string> { ["productcode"] = "P001", ["lot"] = "12345678" }
                    });
                    Assert(r3.Submitted && r3.TotalLabelsSubmitted == 2, "TC-SDK-03 failed: " + r3.ErrorMessage);

                    // TC-SDK-04: Duplicate case keys rejected
                    var r4 = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string> { ["ProductCode"] = "A", ["productcode"] = "B" }
                    });
                    Assert(!r4.Submitted && r4.ErrorCode == LabelCraftErrorCode.SdkFieldDuplicateCase, "TC-SDK-04 failed");

                    // TC-SDK-05: Unknown SDK field name rejected
                    var r5 = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string> { ["UnknownKey"] = "X" }
                    });
                    Assert(!r5.Submitted && r5.ErrorCode == LabelCraftErrorCode.SdkFieldUnknown, "TC-SDK-05 failed");

                    // TC-SDK-06: Same-named fields validated independently (field B requires length 8)
                    var r6 = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string> { ["ProductCode"] = "P001", ["Lot"] = "12345" }
                    });
                    Assert(!r6.Submitted && r6.ErrorCode == LabelCraftErrorCode.FieldLengthMismatch, "TC-SDK-06 failed");

                    // TC-SDK-07: Omitted field uses saved LastManualValue; empty required fails
                    var r7 = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string>() // ProductCode has saved "OLD_PN", Lot is required & empty
                    });
                    Assert(!r7.Submitted && r7.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty, "TC-SDK-07 failed");

                    // TC-SDK-08 & 09: Explicit SDK value NOT written back; Serial stays 100 and NOT incremented/written back
                    var beforeWrite = File.GetLastWriteTimeUtc(tplPath);
                    var resolved = new List<PrintedLabelValues>();
                    var r89 = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 5,
                        ResultBatchSize = 2,
                        FieldValues = new Dictionary<string, string> { ["ProductCode"] = "NEW_PN", ["Lot"] = "87654321" }
                    }, batch => resolved.AddRange(batch));
                    Assert(r89.Submitted && resolved.Count == 5, "TC-SDK-08/09 print failed");
                    Assert(resolved.All(x => x.FieldValues["f_sn"] == "A-0100"), "TC-SDK-09 serial must stay A-0100");
                    var afterLoad = await repo.LoadAsync(tplPath);
                    Assert(afterLoad.RuntimeState.LastManualValues["f_pn"] == "OLD_PN", "TC-SDK-08 must NOT write back");
                    Assert(afterLoad.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber == 100, "TC-SDK-09 serial must NOT increment");
                    Assert(File.GetLastWriteTimeUtc(tplPath) == beforeWrite, "TC-SDK-09 template file must NOT be modified");

                    // TC-DS-08b (net472): variable with configured DefaultValue "DEF_A" and different LastManualValue "MANUAL_C"
                    var defTplPath = Path.Combine(scratch, "sdk_var_default.albl");
                    var defLoaded = CreateSdkTemplate();
                    defLoaded.Template.Fields[0].DefaultValue = "DEF_A";
                    defLoaded.RuntimeState.LastManualValues["f_pn"] = "MANUAL_C";
                    await repo.SaveTemplateAsync(defTplPath, defLoaded);
                    var defFields = await client.GetTemplateFieldsAsync(defTplPath);
                    Assert(defFields[0].DefaultValue == "DEF_A", "TC-DS-08b GetTemplateFieldsAsync must return DefaultValue");

                    var omittedBatch = new List<PrintedLabelValues>();
                    var rDefOmit = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = defTplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string> { ["Lot"] = "12345678" }
                    }, b => omittedBatch.AddRange(b));
                    Assert(rDefOmit.Submitted && omittedBatch.Single().FieldValues["f_pn"] == "DEF_A", "TC-DS-08b omitted variable must use DefaultValue DEF_A, not MANUAL_C");

                    var passedBatch = new List<PrintedLabelValues>();
                    var rDefPass = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = defTplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string> { ["ProductCode"] = "SDK_B", ["Lot"] = "12345678" }
                    }, b => passedBatch.AddRange(b));
                    Assert(rDefPass.Submitted && passedBatch.Single().FieldValues["f_pn"] == "SDK_B", "TC-DS-08b explicit value SDK_B must override DefaultValue");

                    // TC-SDK-10: Concurrent requests to same template; failure in #1 does not block #2 and #3
                    var t1 = client.PrintAsync(new SdkPrintRequest { TemplatePath = tplPath, PrinterName = "Zebra_Test", Quantity = 1, FieldValues = new Dictionary<string, string> { ["Lot"] = "BAD" } });
                    var t2 = client.PrintAsync(new SdkPrintRequest { TemplatePath = tplPath, PrinterName = "Zebra_Test", Quantity = 1, FieldValues = new Dictionary<string, string> { ["Lot"] = "11111111" } });
                    var t3 = client.PrintAsync(new SdkPrintRequest { TemplatePath = tplPath, PrinterName = "Zebra_Test", Quantity = 1, FieldValues = new Dictionary<string, string> { ["Lot"] = "22222222" } });
                    var results = await Task.WhenAll(t1, t2, t3);
                    Assert(!results[0].Submitted && results[1].Submitted && results[2].Submitted, "TC-SDK-10 failed");

                    // TC-SDK-11: Batched callback + cross-midnight dates preserved per label
                    var batchCalls = 0;
                    var batchItems = new List<PrintedLabelValues>();
                    var r11 = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 4,
                        ResultBatchSize = 2,
                        FieldValues = new Dictionary<string, string> { ["Lot"] = "12345678" }
                    }, b => { batchCalls++; batchItems.AddRange(b); });
                    Assert(r11.Submitted && batchCalls == 2 && batchItems.Count == 4, "TC-SDK-11 failed");

                    // TC-UI-06: Pipeline persists serial BEFORE submit, and does NOT roll back when spooler rejects!
                    backend.FailOnSubmit = true;
                    var pipe = new PrintPipeline(repo, new CrossProcessTemplateLockProvider(), backend: backend, logger: logger);
                    var failPipeRes = await pipe.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SerialIncrement,
                            SerialCount = 3,
                            CopiesPerSerial = 1,
                            ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "P001", ["f_lot1"] = "12345678", ["f_lot2"] = "12345678" }
                        }
                    });
                    Assert(!failPipeRes.Submitted && failPipeRes.ErrorCode == LabelCraftErrorCode.SpoolerSubmitFailed && failPipeRes.SerialProgressPersisted, "TC-UI-06 pipeline result mismatch");
                    var afterSpoolFail = await repo.LoadAsync(tplPath);
                    Assert(afterSpoolFail.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber == 103, "TC-UI-06 serial progress must stay 103 (no rollback)");

                    // SDK cancellation contract: pre-canceled token & submit cancellation MUST still propagate OperationCanceledException
                    backend.FailOnSubmit = false;
                    backend.CancelOnSubmit = false;
                    var sdkPreCanceled = false;
                    using (var preCts = new CancellationTokenSource())
                    {
                        preCts.Cancel();
                        try
                        {
                            await client.PrintAsync(new SdkPrintRequest
                            {
                                TemplatePath = tplPath,
                                PrinterName = "Zebra_Test",
                                Quantity = 1,
                                FieldValues = new Dictionary<string, string> { ["Lot"] = "12345678" }
                            }, ct: preCts.Token);
                        }
                        catch (OperationCanceledException ex)
                        {
                            sdkPreCanceled = !(ex is PrintPipelineCanceledException);
                        }
                    }
                    Assert(sdkPreCanceled, "SDK PrintAsync pre-canceled token must propagate raw OperationCanceledException");

                    backend.CancelOnSubmit = true;
                    var sdkSubmitCanceled = false;
                    try
                    {
                        await client.PrintAsync(new SdkPrintRequest
                        {
                            TemplatePath = tplPath,
                            PrinterName = "Zebra_Test",
                            Quantity = 1,
                            FieldValues = new Dictionary<string, string> { ["Lot"] = "12345678" }
                        });
                    }
                    catch (OperationCanceledException ex)
                    {
                        sdkSubmitCanceled = ex is PrintPipelineCanceledException pce &&
                            pce.SubmissionAttempted &&
                            !pce.SerialProgressPersisted &&
                            !pce.Message.Contains(":\\");
                    }
                    Assert(sdkSubmitCanceled, "SDK PrintAsync submit cancellation must still propagate OperationCanceledException with SubmissionAttempted=true, SerialProgressPersisted=false and sanitized message");

                    // Pipeline FixedContent submit cancellation: SubmissionAttempted=true, SerialProgressPersisted=false
                    var pipeFixedCancel = false;
                    try
                    {
                        await pipe.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = tplPath,
                            PrinterName = "Zebra_Test",
                            PersistManualInputs = false,
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.FixedContent,
                                FixedQuantity = 2,
                                ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "P001", ["f_lot1"] = "12345678", ["f_lot2"] = "12345678" }
                            }
                        });
                    }
                    catch (PrintPipelineCanceledException ex)
                    {
                        pipeFixedCancel = ex.SubmissionAttempted && !ex.SerialProgressPersisted;
                    }
                    Assert(pipeFixedCancel, "Pipeline FixedContent submit cancel must throw PrintPipelineCanceledException with SubmissionAttempted=true and SerialProgressPersisted=false");

                    // Pipeline post-persistence cancellation: throws PrintPipelineCanceledException (subclass of OperationCanceledException) with SubmissionAttempted=true and SerialProgressPersisted=true
                    var pipeCanceledAfterPersist = false;
                    try
                    {
                        await pipe.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = tplPath,
                            PrinterName = "Zebra_Test",
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.SerialIncrement,
                                SerialCount = 2,
                                CopiesPerSerial = 1,
                                ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "P001", ["f_lot1"] = "12345678", ["f_lot2"] = "12345678" }
                            }
                        });
                    }
                    catch (PrintPipelineCanceledException ex)
                    {
                        pipeCanceledAfterPersist = ex.SubmissionAttempted && ex.SerialProgressPersisted;
                    }
                    Assert(pipeCanceledAfterPersist, "Pipeline post-persistence cancel must throw PrintPipelineCanceledException with SubmissionAttempted=true and SerialProgressPersisted=true");
                    var afterCancelPersist = await repo.LoadAsync(tplPath);
                    Assert(afterCancelPersist.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber == 105, "Post-persistence cancel must keep persisted serial 105");
                    backend.CancelOnSubmit = false;

                    // TC-BC-08 (net472 x86/x64): Shift-JIS & GB2312 QR Code + Macro 06 Data Matrix + CodeSetC Code 128
                    var bcTplPath = Path.Combine(scratch, "sdk_t28_barcode.albl");
                    var bcLoaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "SDK_T28_Barcode",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField { Id = "f_code", DisplayName = "Code", SourceType = FieldSourceType.ManualInput, SdkFieldName = "Code", DefaultValue = "123456" }
                            },
                            Elements = new List<LabelElement>
                            {
                                new BarcodeElement
                                {
                                    Id = "bc_qr_sjis",
                                    XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20,
                                    Symbology = BarcodeSymbology.QrCode,
                                    ShowHumanReadableText = false,
                                    XDimensionMm = 0.40,
                                    QrStartMode = QrStartMode.Binary,
                                    QrErrorCorrection = QrErrorCorrectionLevel.L,
                                    TextEncoding = BarcodeTextEncoding.ShiftJis,
                                    Segments = new List<DataSegment> { DataSegment.Fixed("テスト123") }
                                },
                                new BarcodeElement
                                {
                                    Id = "bc_qr_gb",
                                    XMm = 28, YMm = 4, WidthMm = 20, HeightMm = 20,
                                    Symbology = BarcodeSymbology.QrCode,
                                    ShowHumanReadableText = false,
                                    XDimensionMm = 0.40,
                                    QrStartMode = QrStartMode.Binary,
                                    QrErrorCorrection = QrErrorCorrectionLevel.M,
                                    TextEncoding = BarcodeTextEncoding.Gb2312,
                                    Segments = new List<DataSegment> { DataSegment.Fixed("中文标签") }
                                },
                                new BarcodeElement
                                {
                                    Id = "bc_dm_m06",
                                    XMm = 54, YMm = 4, WidthMm = 18, HeightMm = 18,
                                    Symbology = BarcodeSymbology.DataMatrix,
                                    ShowHumanReadableText = false,
                                    XDimensionMm = 0.40,
                                    DataMatrixPrefix = DataMatrixPrefixMode.Macro06,
                                    Segments = new List<DataSegment> { DataSegment.Fixed("1P98765") }
                                },
                                new BarcodeElement
                                {
                                    Id = "bc_c128_c",
                                    XMm = 4, YMm = 30, WidthMm = 45, HeightMm = 12,
                                    Symbology = BarcodeSymbology.Code128,
                                    ShowHumanReadableText = true,
                                    XDimensionMm = 0.35,
                                    Code128CodeSet = Code128CodeSetMode.CodeSetC,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_code") }
                                }
                            }
                        }
                    };
                    await repo.SaveTemplateAsync(bcTplPath, bcLoaded);

                    var rBcOk = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = bcTplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1
                    });
                    Assert(rBcOk.Submitted && rBcOk.TotalLabelsSubmitted == 1, $"TC-BC-08 (net472-{arch}) valid print failed: {rBcOk.ErrorCode} {rBcOk.ErrorMessage}");

                    var rBcBad = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = bcTplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1,
                        FieldValues = new Dictionary<string, string> { ["Code"] = "12345" } // odd length invalid for CodeSetC
                    });
                    Assert(!rBcBad.Submitted && rBcBad.ErrorCode == LabelCraftErrorCode.BarcodeDataInvalid, $"TC-BC-08 (net472-{arch}) invalid CodeSetC must be rejected with BarcodeDataInvalid");

                    // 17. TC-BC-12: New 4 2D barcodes default ISO-8859-1 across net472 x86/x64 (ASCII/Extended Latin ok, Chinese intercepted, explicit UTF-8 ok)
                    var bc12Cases = new[]
                    {
                        new { Sym = BarcodeSymbology.QrCode, QrMode = QrStartMode.Binary, Ascii = "QR-ASCII-01", Latin = "CAFÉ-01", Chinese = "中文QR" },
                        new { Sym = BarcodeSymbology.DataMatrix, QrMode = QrStartMode.Auto, Ascii = "DM-ASCII-01", Latin = "CAFÉ-02", Chinese = "中文DM" },
                        new { Sym = BarcodeSymbology.Gs1DataMatrix, QrMode = QrStartMode.Auto, Ascii = "(01)09501101530003(10)ABC1", Latin = "(01)09501101530003(10)CAFÉ", Chinese = "(01)09501101530003(10)中文" },
                        new { Sym = BarcodeSymbology.Pdf417, QrMode = QrStartMode.Auto, Ascii = "PDF-ASCII-01", Latin = "CAFÉ-04", Chinese = "中文PDF" }
                    };

                    foreach (var c in bc12Cases)
                    {
                        var p = Path.Combine(scratch, $"tc_bc_12_{c.Sym}.albl");
                        var el = BarcodeElement.CreateNew(c.Sym);
                        Assert(el.TextEncoding == BarcodeTextEncoding.Iso8859_1, $"TC-BC-12 (net472-{arch}) CreateNew({c.Sym}) must default to Iso8859_1");
                        el.Id = $"bc12_{c.Sym}";
                        el.XMm = 4;
                        el.YMm = 4;
                        el.WidthMm = 60;
                        el.HeightMm = 35;
                        el.XDimensionMm = 0.40;
                        el.QrStartMode = c.QrMode;
                        el.Segments = new List<DataSegment> { DataSegment.Field("f_val") };

                        var tpl = new LoadedTemplate
                        {
                            Template = new LabelTemplate
                            {
                                Name = $"BC12_{c.Sym}",
                                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                                Fields = new List<TemplateField>
                                {
                                    new TemplateField { Id = "f_val", DisplayName = "Val", SourceType = FieldSourceType.ManualInput, SdkFieldName = "Val", DefaultValue = c.Ascii }
                                },
                                Elements = new List<LabelElement> { el }
                            }
                        };
                        await repo.SaveTemplateAsync(p, tpl);

                        var rAscii = await client.PrintAsync(new SdkPrintRequest { TemplatePath = p, PrinterName = "Zebra_Test", Quantity = 1, FieldValues = new Dictionary<string, string> { ["Val"] = c.Ascii } });
                        Assert(rAscii.Submitted, $"TC-BC-12 (net472-{arch}) {c.Sym} ASCII failed: {rAscii.ErrorCode} {rAscii.ErrorMessage}");

                        var rLatin = await client.PrintAsync(new SdkPrintRequest { TemplatePath = p, PrinterName = "Zebra_Test", Quantity = 1, FieldValues = new Dictionary<string, string> { ["Val"] = c.Latin } });
                        Assert(rLatin.Submitted, $"TC-BC-12 (net472-{arch}) {c.Sym} Extended Latin failed: {rLatin.ErrorCode} {rLatin.ErrorMessage}");

                        var rZhBad = await client.PrintAsync(new SdkPrintRequest { TemplatePath = p, PrinterName = "Zebra_Test", Quantity = 1, FieldValues = new Dictionary<string, string> { ["Val"] = c.Chinese } });
                        Assert(!rZhBad.Submitted && rZhBad.ErrorCode == LabelCraftErrorCode.BarcodeDataInvalid, $"TC-BC-12 (net472-{arch}) {c.Sym} Chinese under ISO-8859-1 must fail with BarcodeDataInvalid");

                        el.TextEncoding = BarcodeTextEncoding.Utf8;
                        await repo.SaveTemplateAsync(p, tpl);
                        var rZhOk = await client.PrintAsync(new SdkPrintRequest { TemplatePath = p, PrinterName = "Zebra_Test", Quantity = 1, FieldValues = new Dictionary<string, string> { ["Val"] = c.Chinese } });
                        Assert(rZhOk.Submitted, $"TC-BC-12 (net472-{arch}) {c.Sym} explicit UTF-8 Chinese failed: {rZhOk.ErrorCode} {rZhOk.ErrorMessage}");
                    }

                    // 18. TC-SHP-08 (net472 x86/x64): v4 shape library template (all 18 ShapeKind + styles + rotations)
                    var shpTplPath = Path.Combine(scratch, "sdk_t29_shapes_v4.albl");
                    var shpElements = new List<LabelElement>();
                    var allShapeKinds = (ShapeKind[])Enum.GetValues(typeof(ShapeKind));
                    Assert(allShapeKinds.Length == 18, $"TC-SHP-08 (net472-{arch}) expected 18 ShapeKind values");
                    for (var i = 0; i < allShapeKinds.Length; i++)
                    {
                        var colIdx = i % 6;
                        var rowIdx = i / 6;
                        var kind = allShapeKinds[i];
                        shpElements.Add(new RectElement
                        {
                            Id = $"shp_{i}_{kind}",
                            Name = $"形状 {i + 1}",
                            XMm = 2 + (colIdx * 12.5),
                            YMm = 2 + (rowIdx * 15.0),
                            WidthMm = 11.0,
                            HeightMm = 11.0,
                            ShapeKind = kind,
                            DashStyle = (ShapeDashStyle)(i % 4),
                            IsFilled = (i % 2 == 0) && RectElement.ShapeSupportsFill(kind),
                            StrokeThicknessMm = 0.4,
                            CornerRadiusMm = kind == ShapeKind.RoundedRectangle || kind == ShapeKind.ChamferedRectangle ? 1.5 : 0.0,
                            Rotation = (RotationDegrees)((i % 4) * 90),
                            IsDoubleArrow = kind == ShapeKind.LineArrow || kind == ShapeKind.BlockArrow
                        });
                    }

                    var shpLoaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "SDK_T29_Shapes_V4",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Elements = shpElements
                        }
                    };
                    await repo.SaveTemplateAsync(shpTplPath, shpLoaded);
                    var shpReopened = await repo.LoadAsync(shpTplPath);
                    Assert(shpReopened.Manifest.SchemaVersion == 4, $"TC-SHP-08 (net472-{arch}) expected schemaVersion=4, got {shpReopened.Manifest.SchemaVersion}");

                    var rShpOk = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = shpTplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1
                    });
                    Assert(rShpOk.Submitted && rShpOk.TotalLabelsSubmitted == 1, $"TC-SHP-08 (net472-{arch}) v4 shape print failed: {rShpOk.ErrorCode} {rShpOk.ErrorMessage}");

                    var renderer = new SkiaLabelRenderer();
                    using (var bmp = renderer.RenderLabel(shpReopened.Template, new ExpandedLabelData(), null, new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp, ThrowOnMissingFont = false }))
                    {
                        var blackCount = 0;
                        foreach (var px in bmp.Pixels)
                        {
                            if (px == SKColors.Black) blackCount++;
                            else Assert(px == SKColors.White, $"TC-SHP-08 (net472-{arch}) rendered 1bpp pixel must be strictly black or white");
                        }
                        Assert(blackCount > 0, $"TC-SHP-08 (net472-{arch}) rendered v4 shape template must have non-empty black pixels");
                    }

                    // Cross-framework pixel-for-pixel 1bpp equivalence across all 18 ShapeKind x 3 styles x 4 rotations (216 bitmaps)
                    string matrixSha256;
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                    using (var ms = new MemoryStream())
                    {
                        var rotations = new[] { RotationDegrees.Deg0, RotationDegrees.Deg90, RotationDegrees.Deg180, RotationDegrees.Deg270 };
                        var styles = new[]
                        {
                            new { Dash = ShapeDashStyle.Solid, Filled = false },
                            new { Dash = ShapeDashStyle.Dash, Filled = false },
                            new { Dash = ShapeDashStyle.Solid, Filled = true }
                        };
                        foreach (var kind in allShapeKinds)
                        {
                            foreach (var st in styles)
                            {
                                foreach (var rot in rotations)
                                {
                                    var el = new RectElement
                                    {
                                        XMm = 2,
                                        YMm = 2,
                                        WidthMm = 14,
                                        HeightMm = 10,
                                        ShapeKind = kind,
                                        DashStyle = st.Dash,
                                        IsFilled = st.Filled && RectElement.ShapeSupportsFill(kind),
                                        StrokeThicknessMm = 0.4,
                                        CornerRadiusMm = kind == ShapeKind.RoundedRectangle || kind == ShapeKind.ChamferedRectangle ? 1.5 : 0.0,
                                        Rotation = rot,
                                        IsDoubleArrow = kind == ShapeKind.LineArrow || kind == ShapeKind.BlockArrow
                                    };
                                    using (var bmp = SkiaLabelRenderer.RenderShapeElement1bpp(el, 203))
                                    {
                                        var wBytes = BitConverter.GetBytes(bmp.Width);
                                        var hBytes = BitConverter.GetBytes(bmp.Height);
                                        ms.Write(wBytes, 0, wBytes.Length);
                                        ms.Write(hBytes, 0, hBytes.Length);
                                        foreach (var px in bmp.Pixels)
                                        {
                                            Assert(px == SKColors.Black || px == SKColors.White, $"TC-SHP-08 (net472-{arch}) 1bpp matrix pixel must be pure black or white");
                                            ms.WriteByte(px == SKColors.Black ? (byte)1 : (byte)0);
                                        }
                                    }
                                }
                            }
                        }
                        matrixSha256 = BitConverter.ToString(sha.ComputeHash(ms.ToArray())).Replace("-", string.Empty);
                    }
                    const string expectedCrossFrameworkMatrixSha256 = "1EF8C7EDBA188D44D08E047DE771E45C780EC3550B85412DB54ACC83581D0E50";
                    Assert(string.Equals(matrixSha256, expectedCrossFrameworkMatrixSha256, StringComparison.Ordinal),
                        $"TC-SHP-08 (net472-{arch}) 216-case 1bpp matrix SHA-256 mismatch: expected {expectedCrossFrameworkMatrixSha256}, actual {matrixSha256}");
                    Console.WriteLine($"[INFO] TC-SHP-08 (net472-{arch}) 216-case 1bpp matrix SHA-256 = {matrixSha256}");

                    var badShpPath = Path.Combine(scratch, "sdk_t29_shapes_bad.albl");
                    var badShpLoaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "SDK_T29_BadShape",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Elements = new List<LabelElement>
                            {
                                new RectElement { Id = "bad_star", XMm = 4, YMm = 4, WidthMm = 16, HeightMm = 16, ShapeKind = ShapeKind.Star, Sides = 99 }
                            }
                        }
                    };
                    await repo.SaveTemplateAsync(badShpPath, badShpLoaded);
                    var rShpBad = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = badShpPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 1
                    });
                    Assert(!rShpBad.Submitted && rShpBad.ErrorCode == LabelCraftErrorCode.TemplateCorrupted, $"TC-SHP-08 (net472-{arch}) invalid shape must fail closed with TemplateCorrupted");
                }

                // 19) TC-SDK-13~16: SDK RenderPreviewAsync (single PNG, thumbnail scaling, strict/non-strict, read-only & concurrency)
                {
                    var previewPath = Path.Combine(scratch, "sdk_preview.albl");
                    var previewTpl = CreateSdkTemplate();
                    previewTpl.Template.Fields[0].DefaultValue = "DEF_PN_01";
                    // Add a legacy field (DefaultValue=null) with LastManualValues fallback
                    previewTpl.Template.Fields.Add(new TemplateField
                    {
                        Id = "f_legacy_p",
                        DisplayName = "旧模板字段",
                        SourceType = FieldSourceType.ManualInput,
                        SdkFieldName = "LegacyField",
                        IsRequired = true,
                        DefaultValue = null
                    });
                    previewTpl.RuntimeState.LastManualValues["f_legacy_p"] = "LEGACY_SAVED_VAL";
                    await repo.SaveTemplateAsync(previewPath, previewTpl);
                    var beforePreviewBytes = File.ReadAllBytes(previewPath);

                    // No printer backend needed for preview
                    var previewLock = new CrossProcessTemplateLockProvider();
                    var previewClock = new StepClock();
                    using (var previewClient = new LabelCraftClient(repository: repo, lockProvider: previewLock, clock: previewClock, logger: logger))
                    using (var printClient = new LabelCraftClient(repository: repo, lockProvider: previewLock, backend: backend, clock: previewClock, logger: logger))
                    {
                        // TC-SDK-13: default + case-insensitive explicit + DefaultValue priority + legacy fallback + 1bpp
                        var pRes = await previewClient.RenderPreviewAsync(new SdkPreviewRequest
                        {
                            TemplatePath = previewPath,
                            FieldValues = new Dictionary<string, string> { ["lot"] = "LOT12345" }
                        });
                        Assert(pRes.Succeeded && pRes.ErrorCode == LabelCraftErrorCode.None, $"TC-SDK-13 (net472-{arch}) default preview failed: {pRes.ErrorCode} {pRes.ErrorMessage}");
                        Assert(pRes.PngBytes != null && pRes.PngBytes.Length > 0, $"TC-SDK-13 (net472-{arch}) PNG bytes missing");
                        Assert(pRes.ResolvedFieldValues["f_pn"] == "DEF_PN_01", $"TC-SDK-13 (net472-{arch}) DefaultValue priority failed");
                        Assert(pRes.ResolvedFieldValues["f_legacy_p"] == "LEGACY_SAVED_VAL", $"TC-SDK-13 (net472-{arch}) legacy LastManualValues fallback failed");
                        Assert(pRes.ResolvedFieldValues["f_sn"] == "A-0100", $"TC-SDK-13 (net472-{arch}) serial read-only failed");
                        using (var bmp = SKBitmap.Decode(pRes.PngBytes))
                        {
                            Assert(bmp != null && bmp.Width == pRes.WidthPx && bmp.Height == pRes.HeightPx, $"TC-SDK-13 (net472-{arch}) PNG dimensions mismatch");
                        }

                        // TC-SDK-14: thumbnail scaling + 1bpp pure B&W + no upscale
                        var thumbRes = await previewClient.RenderPreviewAsync(new SdkPreviewRequest
                        {
                            TemplatePath = previewPath,
                            MaxWidthPx = 220,
                            MaxHeightPx = 120,
                            Use1bpp = true,
                            FieldValues = new Dictionary<string, string> { ["LOT"] = "LOT12345" }
                        });
                        Assert(thumbRes.Succeeded && thumbRes.WidthPx <= 220 && thumbRes.HeightPx <= 120, $"TC-SDK-14 (net472-{arch}) thumbnail bounds violated");
                        using (var bmp1bpp = SKBitmap.Decode(thumbRes.PngBytes))
                        {
                            Assert(bmp1bpp != null && bmp1bpp.Width == thumbRes.WidthPx && bmp1bpp.Height == thumbRes.HeightPx, $"TC-SDK-14 (net472-{arch}) 1bpp thumb decode mismatch");
                            var px = bmp1bpp!.Pixels;
                            for (var i = 0; i < px.Length; i++)
                            {
                                var c = px[i];
                                var isBw = (c.Red == 0 && c.Green == 0 && c.Blue == 0 && c.Alpha == 255)
                                    || (c.Red == 255 && c.Green == 255 && c.Blue == 255 && c.Alpha == 255);
                                Assert(isBw, $"TC-SDK-14 (net472-{arch}) scaled 1bpp pixel not pure B&W");
                            }
                        }

                        var noUpscaleRes = await previewClient.RenderPreviewAsync(new SdkPreviewRequest
                        {
                            TemplatePath = previewPath,
                            MaxWidthPx = pRes.WidthPx * 3,
                            MaxHeightPx = pRes.HeightPx * 3,
                            FieldValues = new Dictionary<string, string> { ["LOT"] = "LOT12345" }
                        });
                        Assert(noUpscaleRes.Succeeded && noUpscaleRes.WidthPx == pRes.WidthPx && noUpscaleRes.HeightPx == pRes.HeightPx, $"TC-SDK-14 (net472-{arch}) must never upscale beyond source dimensions");

                        // TC-SDK-15: strict vs non-strict + INVALID_ARGUMENT + missing dir no .lock side-effect
                        var badArg = await previewClient.RenderPreviewAsync(new SdkPreviewRequest { TemplatePath = previewPath, Dpi = 0 });
                        Assert(!badArg.Succeeded && badArg.ErrorCode == LabelCraftErrorCode.InvalidArgument && badArg.PngBytes == null, $"TC-SDK-15 (net472-{arch}) invalid DPI must return InvalidArgument");

                        var missingNestedDir = Path.Combine(scratch, "no_such_dir_" + arch);
                        var missingNestedPath = Path.Combine(missingNestedDir, "missing.albl");
                        var missingRes = await previewClient.RenderPreviewAsync(new SdkPreviewRequest { TemplatePath = missingNestedPath, StrictValidation = false });
                        Assert(!missingRes.Succeeded && missingRes.ErrorCode == LabelCraftErrorCode.TemplateNotFound && !Directory.Exists(missingNestedDir), $"TC-SDK-15 (net472-{arch}) missing path must return TemplateNotFound without creating dir/lock");

                        var strictMissing = await previewClient.RenderPreviewAsync(new SdkPreviewRequest
                        {
                            TemplatePath = previewPath,
                            StrictValidation = true
                        });
                        Assert(!strictMissing.Succeeded && strictMissing.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty && strictMissing.PngBytes == null, $"TC-SDK-15 (net472-{arch}) strict required missing must fail");

                        var relaxedMissing = await previewClient.RenderPreviewAsync(new SdkPreviewRequest
                        {
                            TemplatePath = previewPath,
                            StrictValidation = false
                        });
                        Assert(relaxedMissing.Succeeded && relaxedMissing.PngBytes != null && relaxedMissing.ValidationErrors.Any(v => v.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty), $"TC-SDK-15 (net472-{arch}) non-strict required missing should render with warning");

                        // TC-SDK-16: read-only & concurrent preview + print
                        var previewTasks = new List<Task<SdkPreviewResult>>();
                        for (var c = 0; c < 4; c++)
                        {
                            previewTasks.Add(previewClient.RenderPreviewAsync(new SdkPreviewRequest
                            {
                                TemplatePath = previewPath,
                                MaxWidthPx = 200,
                                FieldValues = new Dictionary<string, string> { ["Lot"] = "LOT12345" }
                            }));
                        }
                        var printTask = printClient.PrintAsync(new SdkPrintRequest
                        {
                            TemplatePath = previewPath,
                            PrinterName = "FAKE_PRINTER",
                            Quantity = 1,
                            FieldValues = new Dictionary<string, string> { ["Lot"] = "LOT12345" }
                        });
                        await Task.WhenAll(previewTasks.Cast<Task>().Concat(new Task[] { printTask }));
                        foreach (var pt in previewTasks)
                        {
                            Assert(pt.Result.Succeeded && pt.Result.PngBytes != null, $"TC-SDK-16 (net472-{arch}) concurrent preview failed");
                        }
                        Assert(printTask.Result.Submitted, $"TC-SDK-16 (net472-{arch}) concurrent print failed");
                    }

                    var afterPreviewBytes = File.ReadAllBytes(previewPath);
                    Assert(beforePreviewBytes.SequenceEqual(afterPreviewBytes), $"TC-SDK-16 (net472-{arch}) preview must not modify template file bytes");
                    Assert(!File.Exists(previewPath + ".lock"), $"TC-FILE-08 (net472-{arch}) must not create sidecar .lock file in template directory");

                    // 20. TC-DS-26 (net472 x86/x64): T2.7-P2 v5 template valid & invalid consistency without UI or progress mutation
                    var p2Path = Path.Combine(scratch, "sdk_p2_v5.albl");
                    var p2CodeField = new TemplateField { Id = "f_p2_code", DisplayName = "Code", SdkFieldName = "Code", SourceType = FieldSourceType.ManualInput, DefaultValue = "12-AB-P" };
                    var p2DaysField = new TemplateField { Id = "f_p2_days", DisplayName = "Days", SdkFieldName = "Days", SourceType = FieldSourceType.ManualInput, DefaultValue = "5" };
                    var p2SnField = new TemplateField
                    {
                        Id = "f_p2_sn",
                        DisplayName = "SN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { DigitLength = 2, InitialStart = 18, Radix = 34, CopiesPerNumber = 3 } // 18 -> 0J
                    };
                    var p2Loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "SDK_P2_V5",
                            Page = new PageSetup { LabelWidthMm = 70, LabelHeightMm = 40, Columns = 1 },
                            Fields = new List<TemplateField> { p2CodeField, p2DaysField, p2SnField },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_p2",
                                    XMm = 3, YMm = 3, WidthMm = 64, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 9,
                                    Segments = new List<DataSegment>
                                    {
                                        new DataSegment
                                        {
                                            IsFieldReference = true,
                                            Value = p2CodeField.Id,
                                            DataType = new SegmentDataType { InputMask = "99-AA-X", CustomCharacterSet = "PQ" },
                                            Transform = new SegmentTransform
                                            {
                                                SearchReplace = new List<SearchReplaceRule> { new SearchReplaceRule { Find = "-", Replace = "", IsRegex = true } },
                                                PositionEdits = new List<PositionEditRule> { new PositionEditRule { Kind = PositionEditKind.Insert, Index = 0, Text = "[" } },
                                                ConditionalSuppression = new ConditionalSuppressionRule { Operator = ConditionalSuppressionOperator.Equal, Operand = "SKIP" }
                                            }
                                        },
                                        DataSegment.Fixed("] "),
                                        new DataSegment
                                        {
                                            IsFieldReference = false,
                                            Value = "",
                                            DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock, DateTimeFormat = "yyyyMMdd" },
                                            Transform = new SegmentTransform { DateTimeOffsetFieldId = p2DaysField.Id, DateTimeOffsetUnit = DateTimeOffsetUnit.Days }
                                        },
                                        DataSegment.Fixed(" "),
                                        DataSegment.Field(p2SnField.Id)
                                    }
                                }
                            }
                        }
                    };
                    await repo.SaveTemplateAsync(p2Path, p2Loaded);
                    var p2Reopened = await repo.LoadAsync(p2Path);
                    Assert(p2Reopened.Manifest.SchemaVersion == 5, $"TC-DS-26 (net472-{arch}) P2 template must save as schema v5");
                    var p2BytesBefore = File.ReadAllBytes(p2Path);

                    var p2Backend = new FakePrintBackend();
                    var p2Callback = new List<PrintedLabelValues>();
                    using (var p2Client = new LabelCraftClient(repository: repo, backend: p2Backend, clock: new StepClock()))
                    {
                        var rP2Ok = await p2Client.PrintAsync(new SdkPrintRequest
                        {
                            TemplatePath = p2Path,
                            PrinterName = "Zebra_Test",
                            Quantity = 1,
                            FieldValues = new Dictionary<string, string> { ["Code"] = "34-CD-Q", ["Days"] = "5" }
                        }, batch => p2Callback.AddRange(batch));
                        Assert(rP2Ok.Submitted && rP2Ok.TotalLabelsSubmitted == 1, $"TC-DS-26 (net472-{arch}) valid P2 print failed: {rP2Ok.ErrorCode} {rP2Ok.ErrorMessage}");
                        Assert(p2Callback.Count == 1 && p2Callback[0].FieldValues[p2CodeField.Id] == "34-CD-Q", $"TC-DS-26 (net472-{arch}) SDK must return raw field value");

                        var rP2Bad = await p2Client.PrintAsync(new SdkPrintRequest
                        {
                            TemplatePath = p2Path,
                            PrinterName = "Zebra_Test",
                            Quantity = 1,
                            FieldValues = new Dictionary<string, string> { ["Code"] = "INVALID", ["Days"] = "5" }
                        });
                        Assert(!rP2Bad.Submitted && rP2Bad.ErrorCode == LabelCraftErrorCode.DataTypeMismatch, $"TC-DS-26 (net472-{arch}) invalid mask must return DataTypeMismatch");
                    }
                    Assert(p2BytesBefore.SequenceEqual(File.ReadAllBytes(p2Path)), $"TC-DS-26 (net472-{arch}) SDK print must not mutate template file or serial progress");
                }

                // TC-BC-20 (net472 x86/x64): T2.8-P2 barcode v5 (segmented HRI + invert + BWR + border + print method) + ZPL ^GFA fallback
                {
                    var bcP2Path = Path.Combine(scratch, "sdk_t28_p2_v5.albl");
                    var bcP2El = new BarcodeElement
                    {
                        Id = "bc_p2_net472",
                        XMm = 4, YMm = 4, WidthMm = 68, HeightMm = 28,
                        Symbology = BarcodeSymbology.Code128,
                        XDimensionMm = 0.35,
                        ShowHumanReadableText = true,
                        InvertColors = true,
                        BarWidthReductionDots = 1,
                        BorderEnabled = true,
                        BorderWidthMm = 0.4,
                        BorderDashStyle = ShapeDashStyle.Dash,
                        BorderCornerRadiusMm = 1.5,
                        BorderPaddingMm = 1.5,
                        PrintMethod = BarcodePrintMethod.Native,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { Value = "PRE-", HriVisible = false },
                            new DataSegment { Value = "NET472", HriVisible = true }
                        }
                    };
                    var bcP2Loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "SDK_T28_P2_V5",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 40, Columns = 1 },
                            Elements = new List<LabelElement> { bcP2El }
                        }
                    };
                    await repo.SaveTemplateAsync(bcP2Path, bcP2Loaded);
                    var bcP2Reopened = await repo.LoadAsync(bcP2Path);
                    Assert(bcP2Reopened.Manifest.SchemaVersion == 5, $"TC-BC-20 (net472-{arch}) expected schemaVersion=5, got {bcP2Reopened.Manifest.SchemaVersion}");

                    var bcP2Backend = new FakePrintBackend();
                    using (var bcP2Client = new LabelCraftClient(repository: repo, backend: bcP2Backend, clock: new StepClock()))
                    {
                        var rPrev = await bcP2Client.RenderPreviewAsync(new SdkPreviewRequest { TemplatePath = bcP2Path, Dpi = 203 });
                        Assert(rPrev.Succeeded && rPrev.PngBytes != null && rPrev.PngBytes.Length > 0, $"TC-BC-20 (net472-{arch}) preview failed: {rPrev.ErrorCode} {rPrev.ErrorMessage}");

                        var rPrint = await bcP2Client.PrintAsync(new SdkPrintRequest
                        {
                            TemplatePath = bcP2Path,
                            PrinterName = "Zebra_Test",
                            Quantity = 1
                        });
                        Assert(rPrint.Submitted && rPrint.TotalLabelsSubmitted == 1, $"TC-BC-20 (net472-{arch}) print failed: {rPrint.ErrorCode} {rPrint.ErrorMessage}");
                    }

                    // Verify ZPL fallback emits whole-object ^GFA for Native with P2 features
                    var expander = new BatchDataExpander();
                    var expandedLabels = expander.Expand(bcP2Reopened.Template, bcP2Reopened.RuntimeState, new PrintExecutionPlan { Mode = PrintMode.FixedContent, FixedQuantity = 1 }, new StepClock()).ToList();
                    var zplJob = new PrintJobContext
                    {
                        Template = bcP2Reopened.Template,
                        TargetDpi = 203,
                        Rows = expander.PackIntoRows(expandedLabels, 1).ToList()
                    };
                    var zplGen = new ZplCommandGenerator();
                    var zplBytes = zplGen.GenerateJob(zplJob, new PrinterCapability { Dpi = 203 });
                    var zplText = System.Text.Encoding.UTF8.GetString(zplBytes);
                    Assert(zplText.Contains("^GFA,"), $"TC-BC-20 (net472-{arch}) ZPL must fallback to ^GFA for P2 features");
                    Assert(!zplText.Contains("^BC"), $"TC-BC-20 (net472-{arch}) ZPL must not emit native ^BC when P2 features require fallback");

                    // Verify 2D + BWR > 0 is rejected fail-closed
                    var bad2dBwrPath = Path.Combine(scratch, "sdk_t28_p2_bad_2d_bwr.albl");
                    await repo.SaveTemplateAsync(bad2dBwrPath, new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "Bad2DBwr",
                            Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 40, Columns = 1 },
                            Elements = new List<LabelElement>
                            {
                                new BarcodeElement
                                {
                                    Id = "qr_bad_bwr", XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20,
                                    Symbology = BarcodeSymbology.QrCode, BarWidthReductionDots = 1,
                                    Segments = new List<DataSegment> { DataSegment.Fixed("TEST") }
                                }
                            }
                        }
                    });
                    using (var bcBadClient = new LabelCraftClient(repository: repo, backend: new FakePrintBackend(), clock: new StepClock()))
                    {
                        var rBad = await bcBadClient.PrintAsync(new SdkPrintRequest { TemplatePath = bad2dBwrPath, PrinterName = "Zebra_Test", Quantity = 1 });
                        Assert(!rBad.Submitted && rBad.ErrorCode == LabelCraftErrorCode.TemplateCorrupted,
                            $"TC-BC-20 (net472-{arch}) 2D BWR > 0 must return TemplateCorrupted, got {rBad.ErrorCode}");
                    }

                    // TC-HW-04d (T4.2): Verify ZPL full-fidelity RLE, P/Invoke PRINTER_INFO_2 alignment and AutoRoutingPrintBackend under net472 x86/x64
                    var fullFidelityBytes = zplGen.GenerateFullFidelityJob(
                        new PrintJobContext
                        {
                            Template = bcP2Reopened.Template,
                            TargetDpi = 300,
                            Rows = new[] { zplJob.Rows[0], zplJob.Rows[0], zplJob.Rows[0] }
                        },
                        300,
                        useRleCompression: true);
                    var fullFidelityZpl = System.Text.Encoding.UTF8.GetString(fullFidelityBytes);
                    Assert(fullFidelityZpl.Contains("^PW") && fullFidelityZpl.Contains("^LH0,0") && !fullFidelityZpl.Contains("^LS0") && !fullFidelityZpl.Contains("^LL") && fullFidelityZpl.Contains("^PQ3,0,1,Y"),
                        $"TC-HW-04d (net472-{arch}) full-fidelity ZPL must match BarTender header (^PW/^LH0,0, no ^LS0/^LL) and emit ^PQ3");
                    Assert(fullFidelityZpl.Contains("^GFA,"), $"TC-HW-04d (net472-{arch}) full-fidelity ZPL missing ^GFA");

                    // Probe real winspool.drv GetPrinterW Level 2 on installed printers (if any) to verify x86/x64 struct layout
                    var realRawTransport = new WinspoolRawPrinterTransport();
                    var missingRawInfo = realRawTransport.QueryPrinterInfo("__LabelCraft_NonExistent_Printer__");
                    Assert(!missingRawInfo.IsAvailable, $"TC-HW-04d (net472-{arch}) missing printer must report IsAvailable=false");
                    foreach (string installedPrinter in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
                    {
                        var probed = realRawTransport.QueryPrinterInfo(installedPrinter);
                        Assert(probed != null, $"TC-HW-04d (net472-{arch}) QueryPrinterInfo returned null");
                        break;
                    }

                    // Verify AutoRoutingPrintBackend with mock RAW transport routes Zebra ZPL without falling back to GDI
                    var mockRaw = new SimpleMockRawTransport("Zebra_Net472_300", "ZDesigner ZT410-300dpi ZPL");
                    var mockGdi = new FakePrintBackend();
                    var autoBackend = new AutoRoutingPrintBackend(null, logger, expander, mockRaw, mockGdi);
                    var autoSubmit = await autoBackend.SubmitAsync(new PrintJobContext
                    {
                        PrinterName = "Zebra_Net472_300",
                        DocumentName = "Net472ZplTest",
                        Template = bcP2Reopened.Template,
                        Rows = new[] { zplJob.Rows[0], zplJob.Rows[0] },
                        TargetDpi = 300
                    });
                    Assert(autoSubmit.Submitted && autoSubmit.RowsSubmitted == 2 && mockRaw.SentCount == 1 && mockGdi.SubmitCalls == 0,
                        $"TC-HW-04d (net472-{arch}) AutoRoutingPrintBackend must route Zebra ZPL directly via RAW");

                    // TC-HW-04f/04h (T4.2-P2): Verify TSPL2 RAW command generation & TSC auto-routing under net472 x86/x64
                    var mockTscRaw = new SimpleMockRawTransport("TSC_Net472", "TSC TE244");
                    var mockTscGdi = new FakePrintBackend();
                    var autoTscBackend = new AutoRoutingPrintBackend(null, logger, expander, mockTscRaw, mockTscGdi, profileProvider: _ => null);
                    var tsplSubmit = await autoTscBackend.SubmitAsync(new PrintJobContext
                    {
                        PrinterName = "TSC_Net472",
                        DocumentName = "Net472TsplTest",
                        Template = bcP2Reopened.Template,
                        Rows = new[] { zplJob.Rows[0], zplJob.Rows[0] },
                        TargetDpi = 203
                    });
                    Assert(tsplSubmit.Submitted && tsplSubmit.RowsSubmitted == 2 && mockTscRaw.SentCount == 1 && mockTscGdi.SubmitCalls == 0,
                        $"TC-HW-04f/04h (net472-{arch}) AutoRoutingPrintBackend must route TSC directly via TSPL RAW");

                    // T2.5-P2 (net472 x86/x64): Verify v8 non-zero page margins round-trip & RenderRow total paper size
                    var marginPath = Path.Combine(scratch, "sdk_t25_p2_margins.albl");
                    var marginLoaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "MarginV8",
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
                                new TextElement
                                {
                                    Id = "t_m", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 10,
                                    FontFamily = "Arial", FontSizePt = 9,
                                    Segments = new List<DataSegment> { DataSegment.Fixed("MARGIN-V8") }
                                }
                            }
                        }
                    };
                    await repo.SaveTemplateAsync(marginPath, marginLoaded);
                    var reopenedMargin = await repo.LoadAsync(marginPath);
                    Assert(reopenedMargin.Manifest.SchemaVersion == TemplateManifest.PageMarginsSchemaVersion,
                        $"T2.5-P2 (net472-{arch}) expected schemaVersion=8, got {reopenedMargin.Manifest.SchemaVersion}");
                    Assert(Math.Abs(reopenedMargin.Template.Page.TotalPaperWidthMm - 82.0) < 1e-6 &&
                           Math.Abs(reopenedMargin.Template.Page.TotalPaperHeightMm - 53.0) < 1e-6,
                        $"T2.5-P2 (net472-{arch}) TotalPaper dimensions mismatch");

                    // TC-TXT-08 (net472 x86/x64): Verify v10 Text P0 round-trip, strict/non-strict preview & runtime state immutability
                    var txtV10Path = Path.Combine(scratch, "sdk_t222_text_p0_v10.albl");
                    var txtV10State = new TemplateRuntimeState();
                    txtV10State.LastManualValues["f_txt"] = "KEEP_NET472";
                    var txtV10Loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "TextP0V10",
                            Page = new PageSetup { LabelWidthMm = 50, LabelHeightMm = 20 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField { Id = "f_txt", DisplayName = "Label", SdkFieldName = "Label", SourceType = FieldSourceType.ManualInput, IsRequired = true }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "t_p0",
                                    XMm = 2,
                                    YMm = 2,
                                    WidthMm = 14,
                                    HeightMm = 6,
                                    FontFamily = "Arial",
                                    FontSizePt = 14,
                                    WordWrap = false,
                                    IsUnderline = true,
                                    FontScaleXPercent = 85,
                                    LetterSpacingMm = 0.2,
                                    InvertColors = true,
                                    VerticalAlignment = TextVerticalAlignment.Center,
                                    AutoFitMode = TextAutoFitMode.ShrinkFontSize,
                                    AutoFitMinFontSizePt = 12,
                                    BorderEnabled = true,
                                    BorderWidthMm = 0.4,
                                    BorderPaddingMm = 0.5,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_txt") }
                                }
                            }
                        },
                        RuntimeState = txtV10State
                    };
                    await repo.SaveTemplateAsync(txtV10Path, txtV10Loaded);
                    var reopenedTxtV10 = await repo.LoadAsync(txtV10Path);
                    Assert(reopenedTxtV10.Manifest.SchemaVersion == TemplateManifest.TextFormattingP0SchemaVersion,
                        $"TC-TXT-08 (net472-{arch}) expected schemaVersion=10, got {reopenedTxtV10.Manifest.SchemaVersion}");

                    using (var txtClient = new LabelCraftClient())
                    {
                        var strictTxtPrev = await txtClient.RenderPreviewAsync(new SdkPreviewRequest
                        {
                            TemplatePath = txtV10Path,
                            FieldValues = new Dictionary<string, string> { ["Label"] = "VERY-LONG-NET472-OVERFLOW" },
                            Dpi = 203,
                            Use1bpp = true,
                            StrictValidation = true
                        });
                        Assert(!strictTxtPrev.Succeeded && strictTxtPrev.ErrorCode == LabelCraftErrorCode.TextOverflow,
                            $"TC-TXT-08 (net472-{arch}) strict preview must block AutoFit floor overflow with TextOverflow");

                        var lenientTxtPrev = await txtClient.RenderPreviewAsync(new SdkPreviewRequest
                        {
                            TemplatePath = txtV10Path,
                            FieldValues = new Dictionary<string, string> { ["Label"] = "VERY-LONG-NET472-OVERFLOW" },
                            Dpi = 203,
                            Use1bpp = true,
                            StrictValidation = false
                        });
                        Assert(lenientTxtPrev.Succeeded && lenientTxtPrev.PngBytes != null && lenientTxtPrev.PngBytes.Length > 100,
                            $"TC-TXT-08 (net472-{arch}) non-strict preview must return PNG with TextOverflow warning");
                        Assert(lenientTxtPrev.ValidationErrors.Count(e => e.ErrorCode == LabelCraftErrorCode.TextOverflow && e.ElementId == "t_p0") == 1,
                            $"TC-TXT-08 (net472-{arch}) non-strict preview must deduplicate TextOverflow warning");
                    }

                    var afterTxtPrev = await repo.LoadAsync(txtV10Path);
                    Assert(afterTxtPrev.RuntimeState.LastManualValues["f_txt"] == "KEEP_NET472",
                        $"TC-TXT-08 (net472-{arch}) preview must not mutate template runtime state");
                }

                Console.WriteLine($"[NET472-{arch}] Verified 25/25 SDK & Pipeline assertions (incl. TC-SDK-13~16, TC-BC-08, TC-BC-12, TC-BC-20, TC-SHP-08, TC-DS-26, TC-HW-04d/f/h, T2.5-P2, TC-TXT-08).");
            }
            finally
            {
                if (Directory.Exists(scratch))
                {
                    try { Directory.Delete(scratch, recursive: true); } catch { }
                }
            }
        }

        private static async Task RunLayerSdkTestsAsync(string arch)
        {
            var scratch = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "sdk-lyr-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(scratch);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(scratch, "layered_v11.albl");
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "SDK_Layered_V11",
                        Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField { Id = "f_show", DisplayName = "ShowBadge", SdkFieldName = "ShowBadge", SourceType = FieldSourceType.ManualInput, DefaultValue = "NO" }
                        },
                        Layers = new List<LabelLayer>
                        {
                            new LabelLayer { Id = "l_never", Name = "预印参考", PrintMode = LayerPrintMode.Never, DesignOpacity = 0.5 },
                            new LabelLayer
                            {
                                Id = "l_cond",
                                Name = "条件徽章",
                                PrintMode = LayerPrintMode.Conditional,
                                PrintWhen = new LayerConditionGroup
                                {
                                    LogicalOperator = LayerConditionLogicalOperator.And,
                                    Rules = new List<LayerConditionRule>
                                    {
                                        new LayerConditionRule { SourceName = "ShowBadge", Operator = LayerConditionOperator.Equals, CompareValue = "YES", IgnoreCase = true }
                                    }
                                }
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new RectElement { Id = "r_never", LayerId = "l_never", XMm = 2, YMm = 2, WidthMm = 12, HeightMm = 12, IsFilled = true, StrokeThicknessMm = 0.5 },
                            new RectElement { Id = "r_cond", LayerId = "l_cond", XMm = 22, YMm = 2, WidthMm = 12, HeightMm = 12, IsFilled = true, StrokeThicknessMm = 0.5 }
                        }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, loaded);
                var reloaded = await repo.LoadAsync(tplPath);
                Assert(reloaded.Manifest.SchemaVersion == 11, $"Expected schema v11, got {reloaded.Manifest.SchemaVersion}");

                var backend = new FakePrintBackend();
                var logger = new FileDiagnosticLogger(Path.Combine(scratch, "logs"));
                using (var client = new LabelCraftClient(repo, new CrossProcessTemplateLockProvider(), backend, new StepClock(), logger: logger))
                {
                    var prevNo = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = tplPath,
                        Dpi = 203,
                        StrictValidation = true,
                        FieldValues = new Dictionary<string, string> { ["ShowBadge"] = "NO" }
                    });
                    Assert(prevNo.Succeeded && prevNo.PngBytes != null && prevNo.PngBytes.Length > 0, "TC-LYR-08 preview NO failed: " + prevNo.ErrorMessage);

                    var prevYes = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = tplPath,
                        Dpi = 203,
                        StrictValidation = true,
                        FieldValues = new Dictionary<string, string> { ["ShowBadge"] = "YES" }
                    });
                    Assert(prevYes.Succeeded && prevYes.PngBytes != null && prevYes.PngBytes.Length > 0, "TC-LYR-08 preview YES failed: " + prevYes.ErrorMessage);

                    using (var bmpNo = SKBitmap.Decode(prevNo.PngBytes))
                    using (var bmpYes = SKBitmap.Decode(prevYes.PngBytes))
                    {
                        var pxNeverNo = bmpNo.GetPixel(SkiaLabelRenderer.MmToDots(6, 203), SkiaLabelRenderer.MmToDots(6, 203));
                        var pxCondNo = bmpNo.GetPixel(SkiaLabelRenderer.MmToDots(26, 203), SkiaLabelRenderer.MmToDots(6, 203));
                        var pxCondYes = bmpYes.GetPixel(SkiaLabelRenderer.MmToDots(26, 203), SkiaLabelRenderer.MmToDots(6, 203));
                        Assert(pxNeverNo.Red == 255, "TC-LYR-08: Never layer leaked into SDK preview");
                        Assert(pxCondNo.Red == 255, "TC-LYR-08: False conditional layer leaked into SDK preview");
                        Assert(pxCondYes.Red == 0, "TC-LYR-08: True conditional layer missing from SDK preview");
                    }

                    var prtRes = await client.PrintAsync(new SdkPrintRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra_Test",
                        Quantity = 2,
                        FieldValues = new Dictionary<string, string> { ["ShowBadge"] = "YES" }
                    });
                    Assert(prtRes.Submitted && prtRes.TotalLabelsSubmitted == 2, "TC-LYR-08 SDK print failed: " + prtRes.ErrorMessage);
                }
                Console.WriteLine($"[NET472-{arch}] TC-LYR-08 PASSED.");

                // TC-MIG-06 (T4.4-RC1): Pure-managed native editable .btw export runtime check under net472 x86/x64
                {
                    var nativeBtwPath = Path.Combine(scratch, "net472_native_export.btw");
                    var nativeLoaded = CreateSdkTemplate();
                    nativeLoaded.Template.Elements.Add(new TextElement
                    {
                        Id = "net472_t1",
                        Name = "Net472Title",
                        XMm = 5, YMm = 5, WidthMm = 50, HeightMm = 10,
                        FontFamily = "Arial", FontSizePt = 11, IsBold = true,
                        Segments = new List<DataSegment> { DataSegment.Fixed("NET472 Native BTW 中文") }
                    });
                    nativeLoaded.Template.Elements.Add(new BarcodeElement
                    {
                        Id = "net472_b1",
                        Name = "Net472Code128",
                        Symbology = BarcodeSymbology.Code128,
                        XMm = 5, YMm = 18, WidthMm = 45, HeightMm = 12,
                        Segments = new List<DataSegment> { DataSegment.Fixed("N472-C128-OK") }
                    });
                    var expRes = await AlblToBtwExportService.ExportFromLoadedTemplateAsync(
                        loaded: nativeLoaded,
                        sourceAlblPath: null,
                        outputBtwPath: nativeBtwPath,
                        renderPngProvider: null,
                        options: new AlblToBtwExportOptions { TargetVersion = BarTenderTargetVersion.Version2016R1 });
                    Assert(!expRes.IsStaticRasterImageOnly, $"TC-MIG-06 (net472-{arch}) must produce native editable btw");
                    Assert(expRes.ActualFormatVersionLabel == "2016 R1", $"TC-MIG-06 (net472-{arch}) actualFormatVersion must be 2016 R1");
                    Assert(File.Exists(nativeBtwPath), $"TC-MIG-06 (net472-{arch}) btw file not created");
                    var btwBytes = File.ReadAllBytes(nativeBtwPath);
                    using (var ms = new MemoryStream(btwBytes, writable: false))
                    {
                        Assert(LocalBarTender2016SdkProbe.HasBarTenderBinaryHeader(ms), $"TC-MIG-06 (net472-{arch}) invalid btw binary header");
                    }
                    Console.WriteLine($"[NET472-{arch}] TC-MIG-06 PASSED (btw={btwBytes.Length} bytes).");
                }
            }
            finally
            {
                try { if (Directory.Exists(scratch)) Directory.Delete(scratch, true); } catch { }
            }
        }

        private static LoadedTemplate CreateSdkTemplate()
        {
            return new LoadedTemplate
            {
                Template = new LabelTemplate
                {
                    Name = "SDK_Sample",
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                    Fields = new List<TemplateField>
                    {
                        new TemplateField { Id = "f_pn", DisplayName = "产品编号", SourceType = FieldSourceType.ManualInput, SdkFieldName = "ProductCode", IsRequired = true },
                        new TemplateField { Id = "f_lot1", DisplayName = "批次A", SourceType = FieldSourceType.ManualInput, SdkFieldName = "Lot", IsRequired = true },
                        new TemplateField { Id = "f_lot2", DisplayName = "批次B", SourceType = FieldSourceType.ManualInput, SdkFieldName = "Lot", FixedLength = 8 },
                        new TemplateField { Id = "f_date", DisplayName = "日期", SourceType = FieldSourceType.CurrentDate, DateTimeFormat = "yyyyMMdd" },
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "流水号",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "A-", DigitLength = 4, InitialStart = 1 }
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 10,
                            FontFamily = "Arial", FontSizePt = 9,
                            Segments = new List<DataSegment> { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") }
                        },
                        new BarcodeElement
                        {
                            XMm = 4, YMm = 16, WidthMm = 70, HeightMm = 20,
                            Symbology = BarcodeSymbology.Code128,
                            ShowHumanReadableText = false,
                            Segments = new List<DataSegment> { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") }
                        }
                    }
                },
                RuntimeState = new TemplateRuntimeState
                {
                    LastManualValues = new Dictionary<string, string> { ["f_pn"] = "OLD_PN" },
                    SerialProgressMap = new Dictionary<string, SerialProgress>
                    {
                        ["f_sn"] = new SerialProgress
                        {
                            LastUsedNumber = 100,
                            RulePrefixSnapshot = "A-",
                            RuleSuffixSnapshot = string.Empty,
                            RuleDigitLengthSnapshot = 4
                        }
                    }
                }
            };
        }

        private sealed class SimpleMockRawTransport : IRawPrinterTransport
        {
            private readonly string _printerName;
            private readonly string _driverName;
            public int SentCount { get; private set; }

            public SimpleMockRawTransport(string printerName, string driverName)
            {
                _printerName = printerName;
                _driverName = driverName;
            }

            public RawPrinterInfo QueryPrinterInfo(string printerName)
            {
                if (string.Equals(printerName, _printerName, StringComparison.OrdinalIgnoreCase))
                {
                    return new RawPrinterInfo
                    {
                        IsAvailable = true,
                        PrinterName = _printerName,
                        DriverName = _driverName,
                        PortName = "USB001"
                    };
                }
                return new RawPrinterInfo { IsAvailable = false, PrinterName = printerName };
            }

            public RawWriteResult SendRawBytes(string printerName, string documentName, byte[] payload, CancellationToken ct = default)
            {
                SentCount++;
                return new RawWriteResult { Succeeded = true, BytesWritten = payload.Length, FailedStage = RawWriteStage.None };
            }
        }

        private static async Task RunDataSourceDescriptionSdkTestsAsync(string arch)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_Net472_DsDesc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var repo = new AlblTemplateRepository();
                var globalPath = Path.Combine(tempDir, "global.json");
                var globalStore = new FileGlobalDataSourceStore(globalPath);
                await globalStore.SaveAsync(new GlobalDataSourceDocument
                {
                    DataSources = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "g_desc",
                            DisplayName = "C_PLANT",
                            SdkFieldName = "C_PLANT",
                            SourceType = FieldSourceType.ManualInput,
                            Description = "全局厂区描述"
                        }
                    }
                }, globalPath);

                var tplPath = Path.Combine(tempDir, "desc_net472.albl");
                await repo.SaveTemplateAsync(tplPath, new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "Net472Desc",
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_local",
                                DisplayName = "QTY",
                                SdkFieldName = "QTY",
                                SourceType = FieldSourceType.ManualInput,
                                Description = "数量说明\n第二行"
                            },
                            new TemplateField
                            {
                                Id = "f_empty",
                                DisplayName = "EMPTY",
                                SdkFieldName = "EMPTY",
                                SourceType = FieldSourceType.ManualInput,
                                Description = "   "
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "t1",
                                XMm = 2, YMm = 2, WidthMm = 40, HeightMm = 8,
                                Segments = new List<DataSegment> { DataSegment.GlobalDataSource("g_desc", "C_PLANT") }
                            }
                        }
                    }
                });

                using (var client = new LabelCraftClient(
                    globalDataSourceStore: globalStore,
                    globalDataSourceStorePath: globalPath))
                {
                    var fields = await client.GetTemplateFieldsAsync(tplPath);
                    var localField = fields.Single(f => f.FieldId == "f_local");
                    var emptyField = fields.Single(f => f.FieldId == "f_empty");
                    var globalField = fields.Single(f => f.FieldId == "g_desc");

                    Assert(localField.Description == "数量说明\n第二行", "TC-GDS-12 net472: local description mismatch");
                    Assert(emptyField.Description == null, "TC-GDS-12 net472: whitespace description should normalize to null");
                    Assert(globalField.IsGlobal && globalField.Description == "全局厂区描述", "TC-GDS-12 net472: global description mismatch");
                }

                Console.WriteLine($"[NET472-{arch}] TC-GDS-12 PASSED.");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static async Task RunExtendedBarcodesSdkTestsAsync(string arch)
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_Net472_T227_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(tempDir, "extended_7_barcodes_v12.albl");
                var tpl = new LabelTemplate
                {
                    Name = "T227_Net472_All7",
                    Page = new PageSetup { LabelWidthMm = 100, LabelHeightMm = 80, Columns = 1 },
                    Elements = new List<LabelElement>
                    {
                        new BarcodeElement { Id = "b1", XMm = 4, YMm = 4, WidthMm = 20, HeightMm = 20, Symbology = BarcodeSymbology.Gs1QrCode, XDimensionMm = 0.40, ShowHumanReadableText = false, Segments = new List<DataSegment> { DataSegment.Fixed("(01)09501101530003") } },
                        new BarcodeElement { Id = "b2", XMm = 30, YMm = 4, WidthMm = 20, HeightMm = 20, Symbology = BarcodeSymbology.Aztec, XDimensionMm = 0.40, AztecErrorCorrectionPercent = 30, ShowHumanReadableText = false, Segments = new List<DataSegment> { DataSegment.Fixed("AZTEC-NET472") } },
                        new BarcodeElement { Id = "b3", XMm = 4, YMm = 28, WidthMm = 42, HeightMm = 10, Symbology = BarcodeSymbology.Interleaved2Of5, XDimensionMm = 0.30, ItfIncludeCheckDigit = true, Segments = new List<DataSegment> { DataSegment.Fixed("12345") } },
                        new BarcodeElement { Id = "b4", XMm = 50, YMm = 28, WidthMm = 42, HeightMm = 10, Symbology = BarcodeSymbology.Code93, XDimensionMm = 0.30, Segments = new List<DataSegment> { DataSegment.Fixed("CODE93") } },
                        new BarcodeElement { Id = "b5", XMm = 4, YMm = 42, WidthMm = 42, HeightMm = 10, Symbology = BarcodeSymbology.Codabar, XDimensionMm = 0.30, CodabarStartChar = 'B', CodabarStopChar = 'D', Segments = new List<DataSegment> { DataSegment.Fixed("12345") } },
                        new BarcodeElement { Id = "b6", XMm = 50, YMm = 42, WidthMm = 42, HeightMm = 10, Symbology = BarcodeSymbology.Msi, XDimensionMm = 0.30, Segments = new List<DataSegment> { DataSegment.Fixed("123456") } },
                        new BarcodeElement { Id = "b7", XMm = 4, YMm = 56, WidthMm = 65, HeightMm = 10, Symbology = BarcodeSymbology.Plessey, XDimensionMm = 0.25, Segments = new List<DataSegment> { DataSegment.Fixed("1234AB") } }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, new LoadedTemplate { Template = tpl });
                var reloaded = await repo.LoadAsync(tplPath);
                Assert(reloaded.Manifest.SchemaVersion == 12, "TC-BC-24 net472: expected schemaVersion 12");

                using (var client = new LabelCraftClient())
                {
                    var preview = await client.RenderPreviewAsync(new SdkPreviewRequest
                    {
                        TemplatePath = tplPath,
                        Dpi = 300,
                        StrictValidation = true
                    });
                    Assert(preview.Succeeded && preview.PngBytes != null && preview.PngBytes.Length > 500, "TC-BC-24 net472: expected non-empty PNG bytes");
                }

                Console.WriteLine($"[NET472-{arch}] TC-BC-24 PASSED.");
            }
            finally
            {
                try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
            }
        }

        private static void Assert(bool condition, string message)
        {
            if (!condition)
            {
                throw new InvalidOperationException(message);
            }
        }
    }
}
