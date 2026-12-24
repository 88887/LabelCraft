using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Views;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class DataSourceSubstringUiAndPipelineTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? ex = null) { }
        }

        private sealed class CapturingBackend : IPrintBackend
        {
            public string BackendName => "CapturingTestBackend";
            public List<PrintJobContext> SubmittedJobs { get; } = new List<PrintJobContext>();

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName ?? string.Empty,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo
            {
                PrinterName = printerName ?? string.Empty,
                IsOnline = true,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmittedJobs.Add(job);
                return Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
            }
        }

        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (captured != null) ExceptionDispatchInfo.Capture(captured).Throw();
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_DS_UI_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        [Fact]
        public void TC_DS_07_ElementPropertiesDialog_SubstringTree_AutoField_CopyPaste_ObjectRef_Transform_DataType_AndUndo()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    ElementPropertiesDialog.ClearSegmentClipboardForTest();
                    var repo = new AlblTemplateRepository();
                    var backend = new CapturingBackend();
                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg.json")),
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 12, 11, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.IsDesignModeForTest);
                    var tpl = window.CurrentTemplateForTest!;
                    tpl.Elements.Add(new TextElement { Id = "el_text_a", XMm = 4, YMm = 4, WidthMm = 60, HeightMm = 10, Segments = new() { DataSegment.Fixed("init") } });
                    tpl.Elements.Add(new BarcodeElement { Id = "el_bc_b", XMm = 4, YMm = 18, WidthMm = 68, HeightMm = 16, Symbology = BarcodeSymbology.Code128, Segments = new() { DataSegment.Fixed("BC") } });
                    window.RefreshDesignerFromTemplateForTest();

                    // Open properties on el_text_a
                    window.SelectElementsForTest(new[] { 0 });
                    var dlgA = window.CreateElementPropertiesDialogForTest()!;
                    Assert.NotNull(dlgA);

                    // Left navigation shows Data Source root + child substring
                    Assert.Contains(dlgA.NavigationItemsForTest, n => n.Key == "datasource");
                    Assert.Contains(dlgA.NavigationItemsForTest, n => n.Key == "segment" && n.SegmentIndex == 0);

                    // Add Manual / Date / Time / Serial -> auto-creates shared template fields
                    Assert.True(dlgA.AddSegmentForTest(ElementPropertiesDialog.KindManual));
                    Assert.True(dlgA.AddSegmentForTest(ElementPropertiesDialog.KindDate));
                    Assert.True(dlgA.AddSegmentForTest(ElementPropertiesDialog.KindTime));
                    Assert.True(dlgA.AddSegmentForTest(ElementPropertiesDialog.KindSerial));
                    Assert.Equal(4, tpl.Fields.Count);
                    Assert.Equal(5, ((TextElement)tpl.Elements[0]).Segments.Count);

                    // Configure transform & data type on segment 0 ("init")
                    Assert.True(dlgA.SelectSegmentForTest(0));
                    Assert.True(dlgA.SetSelectedFixedTextForTest("ab-12"));
                    Assert.True(dlgA.SetSelectedTransformForTest(new SegmentTransform { CaseMode = TextCaseMode.Upper, Prefix = "[" }));
                    Assert.True(dlgA.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.Text, CharacterFilter = SegmentCharacterFilter.All }));

                    // Move segment 0 down to index 1, then copy it
                    Assert.True(dlgA.MoveSelectedSegmentForTest(1));
                    Assert.Equal("ab-12", ((TextElement)tpl.Elements[0]).Segments[1].Value);
                    Assert.True(dlgA.CopySelectedSegmentForTest());

                    // Delete segment 1 -> back to 4 segments; single Undo restores it
                    Assert.True(dlgA.DeleteSelectedSegmentForTest());
                    Assert.Equal(4, ((TextElement)window.CurrentTemplateForTest!.Elements[0]).Segments.Count);
                    window.UndoForTest();
                    Assert.Equal(5, ((TextElement)window.CurrentTemplateForTest!.Elements[0]).Segments.Count);

                    // Open properties on el_bc_b: paste copied substring across objects & add ObjectValue referencing el_text_a
                    window.SelectElementsForTest(new[] { 1 });
                    var dlgB = window.CreateElementPropertiesDialogForTest()!;
                    Assert.True(dlgB.PasteSegmentsForTest());
                    Assert.Contains(((BarcodeElement)window.CurrentTemplateForTest!.Elements[1]).Segments, s => s.Value == "ab-12" && s.Transform?.CaseMode == TextCaseMode.Upper);

                    // Candidate list for el_bc_b includes el_text_a and excludes self (el_bc_b)
                    Assert.Contains("el_text_a", dlgB.ReferenceableObjectIdsForTest);
                    Assert.DoesNotContain("el_bc_b", dlgB.ReferenceableObjectIdsForTest);
                    Assert.True(dlgB.AddSegmentForTest(ElementPropertiesDialog.KindObject));
                    Assert.Contains(((BarcodeElement)window.CurrentTemplateForTest!.Elements[1]).Segments, s => s.IsObjectReference && s.Value == "el_text_a");

                    // Now el_text_a must exclude el_bc_b from referenceable candidates (would form a cycle)
                    window.SelectElementsForTest(new[] { 0 });
                    var dlgA2 = window.CreateElementPropertiesDialogForTest()!;
                    Assert.DoesNotContain("el_bc_b", dlgA2.ReferenceableObjectIdsForTest);

                    // BarTender-style decoupled Name/Type: naming an embedded fixed text promotes it to a shared data source & preserves default value;
                    // editing embedded data updates LastManualValues; unsharing reverts to fixed text preserving value; control chars round-trip
                    Assert.True(dlgA2.AddSegmentForTest(ElementPropertiesDialog.KindFixed));
                    Assert.True(dlgA2.SetSelectedFixedTextForTest("«RS»06«GS»1P«EOT»"));
                    var ctrlSeg = ((TextElement)window.CurrentTemplateForTest!.Elements[0]).Segments[^1];
                    Assert.Equal("\u001E06\u001D1P\u0004", ctrlSeg.Value);
                    Assert.Equal("«RS»06«GS»1P«EOT»", ElementPropertiesDialog.FormatVisibleControlChars(ctrlSeg.Value));

                    Assert.True(dlgA2.ShareEmbeddedSegmentWithNameForTest("LOTNO"));
                    var lotField = window.CurrentTemplateForTest!.Fields.Single(f => f.DisplayName == "LOTNO");
                    Assert.Equal("\u001E06\u001D1P\u0004", lotField.DefaultValue);
                    Assert.True(dlgA2.SetSelectedFixedTextForTest("BO001026"));
                    Assert.Equal("BO001026", window.CurrentTemplateForTest!.Fields.Single(f => f.Id == lotField.Id).DefaultValue);
                    Assert.True(dlgA2.UnshareManualSegmentToFixedForTest());
                    var unsharedSeg = ((TextElement)window.CurrentTemplateForTest!.Elements[0]).Segments[^1];
                    Assert.False(unsharedSeg.IsFieldReference);
                    Assert.Equal("BO001026", unsharedSeg.Value);

                    // Daily mode cannot open ElementPropertiesDialog
                    window.SetDesignMode(false);
                    Assert.Null(window.CreateElementPropertiesDialogForTest());
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task TC_DS_08_DesktopPipelineAndSdk_ProduceIdenticalValues_PreserveRawInputsAndProgress_AndBlockOnError()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "ds_pipeline_sdk.albl");
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "DsConsistency",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput, SdkFieldName = "PN", IsRequired = true },
                            new TemplateField { Id = "f_sn", DisplayName = "SN", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Prefix = "S", DigitLength = 4, InitialStart = 10 } }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_pn",
                                XMm = 4, YMm = 4, WidthMm = 60, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment>
                                {
                                    new DataSegment
                                    {
                                        IsFieldReference = true,
                                        Value = "f_pn",
                                        Transform = new SegmentTransform { CaseMode = TextCaseMode.Upper, Prefix = "PN-" },
                                        DataType = new SegmentDataType { ValueType = SegmentValueType.Text, CharacterFilter = SegmentCharacterFilter.Alphanumeric }
                                    }
                                }
                            },
                            new BarcodeElement
                            {
                                Id = "el_bc",
                                XMm = 4, YMm = 18, WidthMm = 70, HeightMm = 18,
                                Symbology = BarcodeSymbology.Code128,
                                Segments = new List<DataSegment>
                                {
                                    DataSegment.ObjectRef("el_pn"),
                                    DataSegment.Fixed("-"),
                                    DataSegment.Field("f_sn")
                                }
                            }
                        }
                    }
                };
                var ct = TestContext.Current.CancellationToken;
                loaded.RuntimeState.LastManualValues["f_pn"] = "abc123";
                await repo.SaveTemplateAsync(tplPath, loaded, ct: ct);

                var clock = new FixedClock(new DateTime(2026, 12, 12, 11, 30, 0));
                var renderer = new SkiaLabelRenderer();

                // 1) Desktop PrintPipeline (FixedContent)
                var desktopBackend = new CapturingBackend();
                var pipeline = new PrintPipeline(repository: repo, lockProvider: new CrossProcessTemplateLockProvider(), renderer: renderer, backend: desktopBackend, clock: clock, logger: new FakeLogger());
                var deskRes = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.FixedContent,
                        FixedQuantity = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "abc123" }
                    },
                    PersistManualInputs = true
                }, ct);
                Assert.True(deskRes.Submitted);
                var deskSlot = desktopBackend.SubmittedJobs.Single().Rows.Single().Slots[0]!;
                Assert.Equal("PN-ABC123", deskSlot.ElementValues["el_pn"]);
                Assert.Equal("PN-ABC123-S0010", deskSlot.ElementValues["el_bc"]);

                // Raw LastManualValues preserved (not overwritten by transformed "PN-ABC123")
                var afterDesk = await repo.LoadAsync(tplPath, ct);
                Assert.Equal("abc123", afterDesk.RuntimeState.LastManualValues["f_pn"]);

                // 2) SDK PrintMode (SdkFixedSerial + SdkFieldValues) on the exact same v2 template
                var sdkBackend = new CapturingBackend();
                var sdkPipeline = new PrintPipeline(repository: repo, lockProvider: new CrossProcessTemplateLockProvider(), renderer: renderer, backend: sdkBackend, clock: clock, logger: new FakeLogger());
                var resolvedBatches = new List<ExpandedLabelData>();
                var sdkRes = await sdkPipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.SdkFixedSerial, FixedQuantity = 1 },
                    SdkFieldValues = new Dictionary<string, string> { ["PN"] = "abc123" },
                    PersistManualInputs = false,
                    OnLabelBatchResolved = batch => resolvedBatches.AddRange(batch)
                }, ct);
                Assert.True(sdkRes.Submitted);
                var sdkSlot = sdkBackend.SubmittedJobs.Single().Rows.Single().Slots[0]!;
                Assert.Equal(deskSlot.ElementValues["el_pn"], sdkSlot.ElementValues["el_pn"]);
                Assert.Equal(deskSlot.ElementValues["el_bc"], sdkSlot.ElementValues["el_bc"]);
                // SDK batch callback receives raw (pre-transform) field value
                Assert.Equal("abc123", resolvedBatches.Single().FieldValues["f_pn"]);

                // 3) DataTypeMismatch blocks BEFORE serial progress persistence and queue submission
                var failBackend = new CapturingBackend();
                var failPipeline = new PrintPipeline(repository: repo, lockProvider: new CrossProcessTemplateLockProvider(), renderer: renderer, backend: failBackend, clock: clock, logger: new FakeLogger());
                var failRes = await failPipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "bad-symbol!" }
                    },
                    PersistManualInputs = true
                }, ct);
                Assert.False(failRes.Submitted);
                Assert.Equal(LabelCraftErrorCode.DataTypeMismatch, failRes.ErrorCode);
                Assert.Empty(failBackend.SubmittedJobs);
                var afterFail = await repo.LoadAsync(tplPath, ct);
                Assert.Empty(afterFail.RuntimeState.SerialProgressMap);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_DS_07c_07d_SourceClassification_DataTypes_HideFixedInput_AndRejectInvalidCombos()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    ElementPropertiesDialog.ClearSegmentClipboardForTest();
                    var repo = new AlblTemplateRepository();
                    var backend = new CapturingBackend();
                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg.json")),
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 14, 14, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.IsDesignModeForTest);
                    var tpl = window.CurrentTemplateForTest!;
                    tpl.Elements.Add(new TextElement { Id = "el_a", XMm = 4, YMm = 4, WidthMm = 60, HeightMm = 10, Segments = new() { DataSegment.Fixed("FIX") } });
                    tpl.Elements.Add(new BarcodeElement { Id = "el_b", XMm = 4, YMm = 18, WidthMm = 68, HeightMm = 16, Symbology = BarcodeSymbology.Code128, Segments = new() { DataSegment.Fixed("BC") } });
                    window.RefreshDesignerFromTemplateForTest();

                    window.SelectElementsForTest(new[] { 0 });
                    var dlg = window.CreateElementPropertiesDialogForTest()!;
                    Assert.NotNull(dlg);

                    // TC-DS-09 / TC-DS-07c: 3 sources + 4 BarTender data types (文本 / 日期 / 时间 / 数字)
                    Assert.Equal(new[] { "一般数据", "变量", "引用对象" }, dlg.SourceOptionsForTest);
                    Assert.True(dlg.SelectSegmentForTest(0));
                    Assert.Equal(ElementPropertiesDialog.KindFixed, dlg.SelectedSourceKeyForTest);
                    Assert.True(dlg.IsFixedValueInputVisibleForTest);
                    Assert.Equal(new[] { "文本", "日期", "时间", "数字" }, dlg.DataTypeOptionsForTest.Select(o => o.Label).ToArray());
                    Assert.All(dlg.DataTypeOptionsForTest, opt => Assert.True(opt.IsEnabled));
                    Assert.False(dlg.IsOffsetRowVisibleForTest);
                    Assert.Equal("<无>", dlg.TransformSummariesForTest["Suppression"]);
                    Assert.Equal("<无>", dlg.TransformSummariesForTest["Serial"]);

                    // On 一般数据: selecting 日期 (SystemClock) hides fixed value input and shows 偏移 row
                    Assert.True(dlg.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock, DateTimeFormat = "yyyy-MM-dd" }));
                    Assert.Equal(ElementPropertiesDialog.KindFixed, dlg.SelectedSourceKeyForTest);
                    Assert.Equal(1, dlg.SelectedDataTypeIndexForTest);
                    Assert.False(dlg.IsFixedValueInputVisibleForTest);
                    Assert.True(dlg.IsOffsetRowVisibleForTest);

                    // Enabling Serialization (via legacy SerialNumber hook) hides fixed value input and marks Serial enabled in Transforms
                    Assert.True(dlg.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.SerialNumber }));
                    Assert.Equal(ElementPropertiesDialog.KindFixed, dlg.SelectedSourceKeyForTest);
                    Assert.True(dlg.IsSerialEnabledForTest);
                    Assert.False(dlg.IsFixedValueInputVisibleForTest);
                    Assert.NotEqual("<无>", dlg.TransformSummariesForTest["Serial"]);

                    // Switching back to Text restores fixed value input
                    Assert.True(dlg.SetSelectedSegmentKindForTest(ElementPropertiesDialog.KindFixed));
                    Assert.True(dlg.IsFixedValueInputVisibleForTest);

                    // Variable source: allows 日期/时间 with DataSourceValue, rejects SystemClock and SerialNumber
                    Assert.True(dlg.AddSegmentForTest(ElementPropertiesDialog.KindManual));
                    Assert.Equal(ElementPropertiesDialog.KindManual, dlg.SelectedSourceKeyForTest);
                    Assert.True(dlg.IsFixedValueInputVisibleForTest);
                    Assert.False(dlg.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock }));
                    Assert.True(dlg.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.DataSourceValue, DateTimeFormat = "yyyy-MM-dd" }));
                    Assert.True(dlg.IsOffsetRowVisibleForTest);
                    Assert.False(dlg.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.SerialNumber }));

                    // Object reference excludes self, rejects SystemClock and SerialNumber
                    Assert.Contains("el_b", dlg.ReferenceableObjectIdsForTest);
                    Assert.DoesNotContain("el_a", dlg.ReferenceableObjectIdsForTest);
                    Assert.True(dlg.AddSegmentForTest(ElementPropertiesDialog.KindObject));
                    Assert.Equal(ElementPropertiesDialog.KindObject, dlg.SelectedSourceKeyForTest);
                    Assert.False(dlg.IsFixedValueInputVisibleForTest);
                    Assert.False(dlg.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.Time, DateTimeSource = DateTimeSourceMode.SystemClock }));
                    Assert.False(dlg.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.SerialNumber }));

                    // Save-time segment validation rejects the same invalid combinations
                    var varField = window.CurrentTemplateForTest!.Fields.First(f => f.SourceType == FieldSourceType.ManualInput);
                    Assert.False(LabelCraft.Desktop.Services.FieldConfigurationService.ValidateSegments(
                        new[] { new DataSegment { IsFieldReference = true, Value = varField.Id, DataType = new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock } } },
                        window.CurrentTemplateForTest!,
                        out _));
                    Assert.False(LabelCraft.Desktop.Services.FieldConfigurationService.ValidateSegments(
                        new[] { new DataSegment { IsObjectReference = true, Value = "el_b", DataType = new SegmentDataType { ValueType = SegmentValueType.SerialNumber } } },
                        window.CurrentTemplateForTest!,
                        out _));
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task TC_DS_08b_SdkOmittedVariableUsesDefaultValueNotLastManualValue_AndSurvivesOverwriteSave()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "var_sdk_default.albl");
                var loaded = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "VarSdkDefault",
                        Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField
                            {
                                Id = "f_pn",
                                DisplayName = "PN",
                                SdkFieldName = "PN",
                                SourceType = FieldSourceType.ManualInput,
                                DefaultValue = "DEF-A",
                                IsRequired = true
                            }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement
                            {
                                Id = "el_pn", XMm = 4, YMm = 4, WidthMm = 60, HeightMm = 10,
                                FontFamily = "Arial", FontSizePt = 10,
                                Segments = new List<DataSegment> { DataSegment.Field("f_pn") }
                            }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        LastManualValues = new Dictionary<string, string> { ["f_pn"] = "MANUAL-C" }
                    }
                };
                var ct = TestContext.Current.CancellationToken;
                await repo.SaveTemplateAsync(tplPath, loaded, ct: ct);

                var clock = new FixedClock(new DateTime(2026, 12, 14, 14, 30, 0));
                var renderer = new SkiaLabelRenderer();

                // 1) SDK omits variable -> uses configured DefaultValue "DEF-A", NOT LastManualValues "MANUAL-C"
                var omitBackend = new CapturingBackend();
                var pipeline1 = new PrintPipeline(repository: repo, lockProvider: new CrossProcessTemplateLockProvider(), renderer: renderer, backend: omitBackend, clock: clock, logger: new FakeLogger());
                var omitBatches = new List<ExpandedLabelData>();
                var omitRes = await pipeline1.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.SdkFixedSerial, FixedQuantity = 1 },
                    SdkFieldValues = new Dictionary<string, string>(),
                    PersistManualInputs = false,
                    OnLabelBatchResolved = b => omitBatches.AddRange(b)
                }, ct);
                Assert.True(omitRes.Submitted, omitRes.ErrorMessage);
                Assert.Equal("DEF-A", omitBatches.Single().FieldValues["f_pn"]);
                Assert.Equal("DEF-A", omitBackend.SubmittedJobs.Single().Rows.Single().Slots[0]!.ElementValues["el_pn"]);

                // 2) SDK explicitly passes "SDK-B" -> uses "SDK-B" and writes back neither DefaultValue nor LastManualValues
                var passBackend = new CapturingBackend();
                var pipeline2 = new PrintPipeline(repository: repo, lockProvider: new CrossProcessTemplateLockProvider(), renderer: renderer, backend: passBackend, clock: clock, logger: new FakeLogger());
                var passBatches = new List<ExpandedLabelData>();
                var passRes = await pipeline2.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = tplPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan { Mode = PrintMode.SdkFixedSerial, FixedQuantity = 1 },
                    SdkFieldValues = new Dictionary<string, string> { ["PN"] = "SDK-B" },
                    PersistManualInputs = false,
                    OnLabelBatchResolved = b => passBatches.AddRange(b)
                }, ct);
                Assert.True(passRes.Submitted, passRes.ErrorMessage);
                Assert.Equal("SDK-B", passBatches.Single().FieldValues["f_pn"]);

                var afterSdk = await repo.LoadAsync(tplPath, ct);
                Assert.Equal("DEF-A", afterSdk.Template.Fields[0].DefaultValue);
                Assert.Equal("MANUAL-C", afterSdk.RuntimeState.LastManualValues["f_pn"]);

                // 3) Overwrite save preserves updated DefaultValue in template.json while keeping disk LastManualValues
                var fp = LabelCraft.Desktop.Services.DesignerTemplateSaveService.ComputeDesignFingerprint(afterSdk.Template, afterSdk.Assets);
                var working = await repo.LoadAsync(tplPath, ct);
                working.Template.Fields[0].DefaultValue = "DEF-A2";
                var merged = LabelCraft.Desktop.Services.DesignerTemplateSaveService.BuildMergedOverwritePayload(working, afterSdk, fp);
                await repo.SaveTemplateAsync(tplPath, merged, ct: ct);

                var reopened = await repo.LoadAsync(tplPath, ct);
                Assert.Equal("DEF-A2", reopened.Template.Fields[0].DefaultValue);
                Assert.Equal("MANUAL-C", reopened.RuntimeState.LastManualValues["f_pn"]);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_DS_07_LegacyDistinctSdkFieldName_PreservedWhenEditingRequiredOrFixedLength_SyncedOnRename()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    ElementPropertiesDialog.ClearSegmentClipboardForTest();
                    var repo = new AlblTemplateRepository();
                    var backend = new CapturingBackend();
                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg.json")),
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 14, 15, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.IsDesignModeForTest);
                    var tpl = window.CurrentTemplateForTest!;
                    tpl.Fields.Clear();
                    tpl.Elements.Clear();
                    tpl.Fields.Add(new TemplateField
                    {
                        Id = "f_pn",
                        DisplayName = "产品编号 (PN)",
                        SdkFieldName = "PN",
                        SourceType = FieldSourceType.ManualInput,
                        IsRequired = true,
                        FixedLength = null,
                        DefaultValue = null
                    });
                    tpl.Elements.Add(new TextElement
                    {
                        Id = "el_pn",
                        XMm = 4, YMm = 4, WidthMm = 60, HeightMm = 10,
                        Segments = new List<DataSegment> { DataSegment.Field("f_pn") }
                    });
                    window.RefreshDesignerFromTemplateForTest();

                    window.SelectElementsForTest(new[] { 0 });
                    var dlg = window.CreateElementPropertiesDialogForTest()!;
                    Assert.NotNull(dlg);
                    Assert.True(dlg.SelectSegmentForTest(0));

                    // 1) Toggle IsRequired only -> must preserve legacy distinct SdkFieldName ("PN")
                    dlg.SegRequiredCheck.IsChecked = false;
                    dlg.SegRequiredCheck.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    var fieldAfterReq = window.CurrentTemplateForTest!.Fields.Single(f => f.Id == "f_pn");
                    Assert.False(fieldAfterReq.IsRequired);
                    Assert.Equal("产品编号 (PN)", fieldAfterReq.DisplayName);
                    Assert.Equal("PN", fieldAfterReq.SdkFieldName);

                    // 2) Edit FixedLength only -> must still preserve legacy distinct SdkFieldName ("PN")
                    dlg.SegFixedLengthBox.Text = "10";
                    dlg.SegFixedLengthBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice,
                        new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters()),
                        0,
                        System.Windows.Input.Key.Enter)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    });
                    var fieldAfterLen = window.CurrentTemplateForTest!.Fields.Single(f => f.Id == "f_pn");
                    Assert.Equal(10, fieldAfterLen.FixedLength);
                    Assert.Equal("产品编号 (PN)", fieldAfterLen.DisplayName);
                    Assert.Equal("PN", fieldAfterLen.SdkFieldName);

                    // 3) Commit name box without changing text -> must still preserve "PN"
                    dlg.SegFieldNameBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice,
                        new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters()),
                        0,
                        System.Windows.Input.Key.Enter)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    });
                    var fieldAfterNoopName = window.CurrentTemplateForTest!.Fields.Single(f => f.Id == "f_pn");
                    Assert.Equal("产品编号 (PN)", fieldAfterNoopName.DisplayName);
                    Assert.Equal("PN", fieldAfterNoopName.SdkFieldName);

                    // 4) Explicitly rename DisplayName -> must sync SdkFieldName to new DisplayName (REQ-DES-04/SDK-03)
                    dlg.SegFieldNameBox.Text = "产品代码";
                    dlg.SegFieldNameBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                        System.Windows.Input.Keyboard.PrimaryDevice,
                        new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters()),
                        0,
                        System.Windows.Input.Key.Enter)
                    {
                        RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                    });
                    var fieldAfterRename = window.CurrentTemplateForTest!.Fields.Single(f => f.Id == "f_pn");
                    Assert.Equal("产品代码", fieldAfterRename.DisplayName);
                    Assert.Equal("产品代码", fieldAfterRename.SdkFieldName);
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_DS_09_13_14_B1_B2_B4_B5_ReviewBlockersRegression()
        {
            // B1-1: DesignerTemplateSaveService.ReconcileRuntimeState preserves LastUsedDateLocal
            var tpl = new LabelTemplate
            {
                Name = "B1Test",
                Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 20, Columns = 2, ColumnGapMm = 2 },
                Fields =
                {
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "SN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule
                        {
                            DigitLength = 4,
                            InitialStart = 1,
                            Step = 5,
                            ResetPolicy = SerialResetPolicy.Daily,
                            PreserveCharacterLength = false
                        }
                    },
                    new TemplateField
                    {
                        Id = "f_var",
                        DisplayName = "批次",
                        SdkFieldName = "LOT",
                        SourceType = FieldSourceType.ManualInput,
                        FixedLength = 10,
                        DefaultValue = "1234567890"
                    }
                },
                Elements =
                {
                    new TextElement { Id = "el_sn", Name = "文本 1", XMm = 2, YMm = 2, WidthMm = 30, HeightMm = 8, Segments = { DataSegment.Field("f_sn") } },
                    new TextElement { Id = "el_var", Name = "文本 2", XMm = 2, YMm = 11, WidthMm = 30, HeightMm = 8, Segments = { DataSegment.Field("f_var") } }
                }
            };

            var state = new TemplateRuntimeState
            {
                SerialProgressMap =
                {
                    ["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 10,
                        RuleDigitLengthSnapshot = 4,
                        LastUsedDateLocal = "2026-12-14"
                    }
                }
            };

            var reconciled = LabelCraft.Desktop.Services.DesignerTemplateSaveService.ReconcileRuntimeState(tpl, state);
            Assert.Equal("2026-12-14", reconciled.SerialProgressMap["f_sn"].LastUsedDateLocal);

            // B1-2: DailyPrintWorkbenchService.BuildSerialDisplayState respects Step=5, Daily reset, and PreserveCharacterLength=false
            var sameDayDisplay = LabelCraft.Desktop.Services.DailyPrintWorkbenchService.BuildSerialDisplayState(tpl, state, new DateTime(2026, 12, 14, 18, 0, 0));
            Assert.Equal("15", sameDayDisplay.DefaultStartText);
            var nextDayDisplay = LabelCraft.Desktop.Services.DailyPrintWorkbenchService.BuildSerialDisplayState(tpl, state, new DateTime(2026, 12, 15, 8, 0, 0));
            Assert.Equal("1", nextDayDisplay.DefaultStartText);
            Assert.Contains("自动重置", nextDayDisplay.HintText);

            // B1-3: MultiColumnLayoutPreviewService respects Step=5 and upper-bound overflow
            var overflowPreview = LabelCraft.Desktop.Services.MultiColumnLayoutPreviewService.BuildPreview(
                tpl,
                state,
                isSerialMode: true,
                manualInputs: new Dictionary<string, string>(),
                fixedQtyText: "1",
                serialStartText: "15",
                serialCountText: "2001",
                copiesPerSerialText: "1",
                clock: new FixedClock(new DateTime(2026, 12, 14, 18, 0, 0)));
            Assert.False(overflowPreview.IsValid);

            // B2 + B4 + B5 via WPF STA dialog
            RunOnSta(() =>
            {
                var resetFired = false;
                var dlgVar = new ElementPropertiesDialog(
                    tpl,
                    elementIndex: 1,
                    fontChecker: new StubFontChecker(),
                    onBeforeMutate: () => { },
                    onMutated: () => { },
                    runtimeState: state,
                    onRuntimeStateChanged: () => resetFired = true);

                // B2: Editing Prefix on variable with FixedLength=10 must NOT write MinLength/MaxLength, bump to v3, or mutate field.FixedLength
                Assert.True(dlgVar.SelectSegmentForTest(0));
                dlgVar.SegPrefixBox.Text = "L:";
                dlgVar.SegPrefixBox.RaiseEvent(new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    new System.Windows.Interop.HwndSource(new System.Windows.Interop.HwndSourceParameters()),
                    0,
                    System.Windows.Input.Key.Enter)
                {
                    RoutedEvent = System.Windows.UIElement.PreviewKeyDownEvent
                });
                var varSeg = ((TextElement)tpl.Elements[1]).Segments[0];
                Assert.Equal("L:", varSeg.Transform!.Prefix);
                Assert.Null(varSeg.Transform.MinLength);
                Assert.Null(varSeg.Transform.MaxLength);
                Assert.Equal(10, tpl.Fields[1].FixedLength);
                Assert.False(varSeg.UsesRc3Features);

                // B4 & B5 on serial element
                var dlgSn = new ElementPropertiesDialog(
                    tpl,
                    elementIndex: 0,
                    fontChecker: new StubFontChecker(),
                    onBeforeMutate: () => { },
                    onMutated: () => { },
                    runtimeState: state,
                    onRuntimeStateChanged: () => resetFired = true);
                Assert.True(dlgSn.SelectSegmentForTest(0));
                // B5: Serialized segment rejects Date (SystemClock)
                Assert.False(dlgSn.SetSelectedDataTypeForTest(new SegmentDataType { ValueType = SegmentValueType.Date, DateTimeSource = DateTimeSourceMode.SystemClock }));
                // B4: Immediate reset clears SerialProgressMap and fires callback
                Assert.True(dlgSn.ResetSelectedSerialProgressForTest());
                Assert.True(resetFired);
                Assert.False(state.SerialProgressMap.ContainsKey("f_sn"));
            });
        }

        [Fact]
        public async Task TC_DS_09_14_R2B1_ImmediateResetPersistsAtomicallyToDisk_SurvivesOverwriteSaveAndReopen()
        {
            var ct = TestContext.Current.CancellationToken;
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_R2B1_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                var tplPath = Path.Combine(dir, "serial_reset.albl");
                var repo = new AlblTemplateRepository();
                var initial = new LoadedTemplate
                {
                    Template = new LabelTemplate
                    {
                        Name = "SerialResetDisk",
                        Fields =
                        {
                            new TemplateField
                            {
                                Id = "f_sn",
                                DisplayName = "SN",
                                SourceType = FieldSourceType.SerialNumber,
                                SerialRule = new SerialRule { DigitLength = 4, InitialStart = 1, Step = 5, ResetPolicy = SerialResetPolicy.Daily }
                            }
                        },
                        Elements =
                        {
                            new TextElement { Id = "el_sn", Name = "文本 1", XMm = 2, YMm = 2, WidthMm = 40, HeightMm = 10, Segments = { DataSegment.Field("f_sn") } }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState
                    {
                        SerialProgressMap =
                        {
                            ["f_sn"] = new SerialProgress { LastUsedNumber = 25, RuleDigitLengthSnapshot = 4, LastUsedDateLocal = "2026-12-14" }
                        }
                    }
                };
                await repo.SaveTemplateAsync(tplPath, initial, ct: ct);

                var saveAsPath = Path.Combine(dir, "serial_reset_saveas.albl");
                RunOnSta(() =>
                {
                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg.json")),
                        backend: new CapturingBackend(),
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 14, 15, 0, 0)),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);
                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    Assert.True(window.IsDesignModeForTest);
                    window.SelectElementsForTest(new[] { 0 });

                    var dlg = window.CreateElementPropertiesDialogForTest()!;
                    Assert.True(dlg.SelectSegmentForTest(0));
                    Assert.True(dlg.ResetSelectedSerialProgressForTest());

                    // Overwrite save & SaveAs must NOT resurrect old disk progress
                    Assert.True(window.SaveCurrentTemplateForTestAsync(ct).GetAwaiter().GetResult());
                    Assert.True(window.SaveAsTemplateForTestAsync(saveAsPath, ct).GetAwaiter().GetResult());
                });

                // Reopen both overwritten and SaveAs files from disk and confirm progress stays reset
                var reopened = await repo.LoadAsync(tplPath, ct);
                Assert.False(reopened.RuntimeState.SerialProgressMap.ContainsKey("f_sn"));
                var reopenedSaveAs = await repo.LoadAsync(saveAsPath, ct);
                Assert.False(reopenedSaveAs.RuntimeState.SerialProgressMap.ContainsKey("f_sn"));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        private sealed class StubFontChecker : LabelCraft.Rendering.Fonts.IFontChecker
        {
            public bool IsFontInstalled(string fontFamily) => true;
            public IReadOnlyList<string> FindMissingFonts(LabelTemplate template) => Array.Empty<string>();
        }
    }
}
