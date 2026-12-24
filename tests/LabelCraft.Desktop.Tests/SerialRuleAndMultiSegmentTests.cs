using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class SerialRuleAndMultiSegmentTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeDiagnosticLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? exception = null) { }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeSerialMultiSegmentBackend";
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, PrinterStatusInfo> StatusByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<PrintJobContext> SubmittedJobs { get; } = new();

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                if (!string.IsNullOrWhiteSpace(printerName) && MediaByPrinter.TryGetValue(printerName, out var media))
                {
                    return media;
                }
                return new PrinterMediaInfo { PrinterName = printerName ?? string.Empty, IsAvailable = false, PaperSizeAvailable = false };
            }

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
            {
                if (!string.IsNullOrWhiteSpace(printerName) && StatusByPrinter.TryGetValue(printerName, out var status))
                {
                    return status;
                }
                return new PrinterStatusInfo { PrinterName = printerName ?? string.Empty, IsOnline = false, HasError = true, StatusText = "不可用" };
            }

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmittedJobs.Add(job);
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    captured = ex;
                }
                finally
                {
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T26RC2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static FakePrintBackend CreateReadyBackend(string printerName = "Zebra-Test", double widthMm = 80, double heightMm = 50)
        {
            var backend = new FakePrintBackend();
            backend.MediaByPrinter[printerName] = new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = widthMm,
                PaperHeightMm = heightMm
            };
            backend.StatusByPrinter[printerName] = new PrinterStatusInfo
            {
                PrinterName = printerName,
                IsOnline = true,
                IsOutOfPaper = false,
                HasError = false,
                StatusText = "就绪"
            };
            return backend;
        }

        [Fact]
        public void TC_UI_20_FieldConfigurationService_ValidatesSerialRulesAndMultiSegments()
        {
            // Valid serial rule
            var ok = FieldConfigurationService.ValidateSerialFieldInput(
                displayName: "SERIAL",
                prefix: "A-",
                suffix: "-X",
                digitLengthText: "4",
                initialStartText: "100");
            Assert.True(ok.IsValid);
            Assert.Equal(4, ok.ParsedDigitLength);
            Assert.Equal(100L, ok.ParsedInitialStart);

            // Empty display name rejected
            Assert.False(FieldConfigurationService.ValidateSerialFieldInput(" ", "A-", "", "4", "1").IsValid);

            // Invalid digit lengths rejected (<= 0, > 18, non-integer)
            foreach (var badDigits in new[] { "", "0", "-2", "19", "4.5", "abc" })
            {
                var res = FieldConfigurationService.ValidateSerialFieldInput("SERIAL", "A-", "", badDigits, "1");
                Assert.False(res.IsValid, $"Expected digitLength '{badDigits}' to be rejected.");
            }

            // Invalid initial start rejected (negative, non-integer, exceeds digit max)
            foreach (var badStart in new[] { "", "-1", "10000", "abc" })
            {
                var res = FieldConfigurationService.ValidateSerialFieldInput("SERIAL", "A-", "", "4", badStart);
                Assert.False(res.IsValid, $"Expected initialStart '{badStart}' to be rejected for 4 digits.");
            }

            // Multi-segment validation: empty & invalid field reference rejected
            var tpl = new LabelTemplate
            {
                Fields = new List<TemplateField>
                {
                    new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput },
                    new TemplateField { Id = "f_sn", DisplayName = "SERIAL", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { DigitLength = 4, InitialStart = 1 } }
                }
            };

            Assert.False(FieldConfigurationService.ValidateSegments(Array.Empty<DataSegment>(), tpl, out _));
            Assert.False(FieldConfigurationService.ValidateSegments(
                new[] { DataSegment.Field("f_pn"), DataSegment.Field("f_does_not_exist") },
                tpl,
                out var invalidErr));
            Assert.Contains("无效", invalidErr ?? string.Empty);

            Assert.True(FieldConfigurationService.ValidateSegments(
                new[] { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") },
                tpl,
                out _));
        }

        [Fact]
        public void TC_UI_20_FieldManagementDialog_ConfiguresSerialRule_CancelPreservesOriginal_InvalidBlocked()
        {
            RunOnSta(() =>
            {
                var fixedClock = new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0));
                var template = new LabelTemplate
                {
                    Name = "SerialDlgTest",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput, IsRequired = true, SdkFieldName = "PN" },
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "SERIAL",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "A-", Suffix = "-X", DigitLength = 4, InitialStart = 1 }
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new BarcodeElement { Id = "e_bc", Segments = new List<DataSegment> { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") } },
                        new TextElement { Id = "e_tx", Segments = new List<DataSegment> { DataSegment.Field("f_sn") } }
                    }
                };
                var state = new TemplateRuntimeState();
                state.SerialProgressMap["f_sn"] = new SerialProgress
                {
                    LastUsedNumber = 100,
                    RulePrefixSnapshot = "A-",
                    RuleSuffixSnapshot = "-X",
                    RuleDigitLengthSnapshot = 4
                };

                // 1) Open dialog, edit serial rule, then CANCEL (do not apply) -> original template & progress untouched
                var cancelDlg = new FieldManagementDialog(template, fixedClock, suppressModalDialogs: true, runtimeState: state);
                cancelDlg.FieldListBox.SelectedIndex = 1; // f_sn
                cancelDlg.SerialPrefixBox.Text = "Z-";
                cancelDlg.SerialDigitLengthBox.Text = "6";
                cancelDlg.Close();

                Assert.Equal("A-", template.Fields[1].SerialRule!.Prefix);
                Assert.Equal(4, template.Fields[1].SerialRule!.DigitLength);
                Assert.Equal(100, state.SerialProgressMap["f_sn"].LastUsedNumber);
                Assert.False(state.SerialProgressMap["f_sn"].RequiresManualConfirmation);

                // 2) Open dialog, verify reference count, invalid rule blocked, valid edit applied
                var dlg = new FieldManagementDialog(template, fixedClock, suppressModalDialogs: true, runtimeState: state);
                dlg.FieldListBox.SelectedIndex = 1;
                Assert.Contains("2", dlg.ReferenceCountText.Text);
                Assert.Contains("A-0100-X", dlg.LivePreviewValueText.Text);
                Assert.Contains("A-0101-X", dlg.LivePreviewValueText.Text);

                // Cannot delete referenced serial field
                dlg.InvokeDeleteSelectedFieldForTest();
                Assert.Contains("引用", dlg.LastValidationMessage ?? string.Empty);
                Assert.Equal(2, dlg.WorkingFieldsCountForTest);

                // Invalid digit length blocks apply
                dlg.SerialDigitLengthBox.Text = "0";
                Assert.False(dlg.TryApplyForTest());
                Assert.Contains("位数", dlg.LastValidationMessage ?? string.Empty);

                // InitialStart exceeding digit max blocks apply
                dlg.SerialDigitLengthBox.Text = "3";
                dlg.SerialInitialStartBox.Text = "1000";
                Assert.False(dlg.TryApplyForTest());
                Assert.Contains("初始", dlg.LastValidationMessage ?? string.Empty);

                // Valid edit: prefix B-, suffix -Y, digits 5, initialStart 50 -> live preview notes rule change confirmation
                dlg.SerialPrefixBox.Text = "B-";
                dlg.SerialSuffixBox.Text = "-Y";
                dlg.SerialDigitLengthBox.Text = "5";
                dlg.SerialInitialStartBox.Text = "50";
                Assert.Contains("核实", dlg.LivePreviewValueText.Text);

                // Add a new unreferenced serial field and delete it
                dlg.InvokeAddSerialFieldForTest();
                Assert.Equal(3, dlg.WorkingFieldsCountForTest);
                dlg.InvokeDeleteSelectedFieldForTest();
                Assert.Equal(2, dlg.WorkingFieldsCountForTest);

                Assert.True(dlg.TryApplyForTest(), dlg.LastValidationMessage ?? "Expected valid serial rule apply to succeed.");
                var editedSn = dlg.ResultFields.Single(f => f.Id == "f_sn");
                Assert.Equal("B-", editedSn.SerialRule!.Prefix);
                Assert.Equal("-Y", editedSn.SerialRule.Suffix);
                Assert.Equal(5, editedSn.SerialRule.DigitLength);
                Assert.Equal(50, editedSn.SerialRule.InitialStart);

                // Historical progress was NOT modified by FieldManagementDialog
                Assert.Equal(100, state.SerialProgressMap["f_sn"].LastUsedNumber);
                Assert.Equal("A-", state.SerialProgressMap["f_sn"].RulePrefixSnapshot);
            });
        }

        [Fact]
        public void TC_UI_20_And_TC_VAL_13_MultiSegmentEditor_AddDeleteReorderReuseInvalidAndCancel_SaveAndReopen()
        {
            var tempDir = CreateTempDir();
            try
            {
                var filePath = Path.Combine(tempDir, "multi-segment.albl");
                var configPath = Path.Combine(tempDir, "config.json");
                var fixedClock = new FixedClock(new DateTime(2026, 12, 11, 15, 0, 0));

                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var cfg = new LocalAppConfigService(configPath);
                    var backend = CreateReadyBackend();
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Test" },
                        clock: fixedClock,
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    // Daily mode is read-only for multi-segment edits
                    win.SetDesignMode(false);
                    Assert.False(win.ApplyElementSegmentsViaInspectorForTest(0, new[] { DataSegment.Fixed("HACK") }));

                    win.SetDesignMode(true);
                    var tpl = win.CurrentLoaded!.Template;
                    tpl.Elements.Clear();
                    tpl.Elements.Add(new BarcodeElement { Id = "el_bc", XMm = 4, YMm = 14, WidthMm = 70, HeightMm = 18, Symbology = BarcodeSymbology.Code128, Segments = new List<DataSegment> { DataSegment.Fixed("INIT") } });
                    tpl.Elements.Add(new TextElement { Id = "el_sn_text", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 8, Segments = new List<DataSegment> { DataSegment.Field("f_sn") } });
                    win.RefreshDesignerFromTemplateForTest();

                    // Build multi-segment on barcode via inspector UI operations:
                    // Add SERIAL, Add "-", Add PN, then reorder to PN + "-" + SERIAL, plus add & delete a temporary segment
                    win.SelectElementForTest(0);
                    win.SwitchInspectorToMultiSegmentModeForTest();
                    win.ClearWorkingSegmentsForTest();
                    win.AddFieldSegmentInInspectorForTest("f_sn");
                    win.AddFixedSegmentInInspectorForTest("-");
                    win.AddFieldSegmentInInspectorForTest("f_pn");
                    win.AddFixedSegmentInInspectorForTest("TEMP");
                    win.RemoveSegmentInInspectorForTest(3); // remove "TEMP"

                    // Move f_pn (index 2) up to index 0, and f_sn (index 1) down to index 2 -> PN, "-", SERIAL
                    win.MoveSegmentUpInInspectorForTest(2); // f_sn, f_pn, "-"
                    win.MoveSegmentUpInInspectorForTest(1); // f_pn, f_sn, "-"
                    win.MoveSegmentDownInInspectorForTest(1); // f_pn, "-", f_sn

                    Assert.True(win.CommitInspectorChangesForTest());

                    var bc = (BarcodeElement)win.CurrentLoaded.Template.Elements[0];
                    Assert.Equal(3, bc.Segments.Count);
                    Assert.True(bc.Segments[0].IsFieldReference);
                    Assert.Equal("f_pn", bc.Segments[0].Value);
                    Assert.False(bc.Segments[1].IsFieldReference);
                    Assert.Equal("-", bc.Segments[1].Value);
                    Assert.True(bc.Segments[2].IsFieldReference);
                    Assert.Equal("f_sn", bc.Segments[2].Value);

                    // Invalid field reference segment is blocked and leaves original segments intact
                    Assert.False(win.ApplyElementSegmentsViaInspectorForTest(0, new[] { DataSegment.Field("f_invalid_id") }));
                    Assert.Equal(3, bc.Segments.Count);
                    Assert.Equal("f_pn", bc.Segments[0].Value);

                    // Cancel unapplied edits in inspector preserves original segments
                    win.SelectElementForTest(0);
                    win.AddFixedSegmentInInspectorForTest("-UNSAVED");
                    win.CancelInspectorEditsForTest();
                    Assert.Equal(3, bc.Segments.Count);

                    // Save to real repository and reopen in fresh MainWindow
                    repo.SaveTemplateAsync(filePath, win.CurrentLoaded).GetAwaiter().GetResult();

                    var reopenedWin = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Test" },
                        clock: fixedClock,
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(reopenedWin.OpenTemplateFileAsync(filePath).GetAwaiter().GetResult());
                    var reopenedTpl = reopenedWin.CurrentLoaded!.Template;
                    var reopenedBc = (BarcodeElement)reopenedTpl.Elements[0];
                    var reopenedTx = (TextElement)reopenedTpl.Elements[1];

                    Assert.Equal(3, reopenedBc.Segments.Count);
                    Assert.Equal("f_pn", reopenedBc.Segments[0].Value);
                    Assert.Equal("-", reopenedBc.Segments[1].Value);
                    Assert.Equal("f_sn", reopenedBc.Segments[2].Value);

                    // Shared serial field referenced by both Barcode and Text (2 objects)
                    var snRefs = FieldConfigurationService.GetFieldReferenceSummary(reopenedTpl, "f_sn");
                    Assert.Equal(2, snRefs.TotalCount);
                    Assert.Equal(1, snRefs.BarcodeCount);
                    Assert.Equal(1, snRefs.TextCount);

                    // Expand 2 serial labels and verify combined barcode & independent text match TC-VAL-13
                    var expander = new BatchDataExpander();
                    var labels = expander.Expand(reopenedTpl, reopenedWin.CurrentLoaded.RuntimeState, new PrintExecutionPlan
                    {
                        Mode = PrintMode.SerialIncrement,
                        SerialCount = 2,
                        CopiesPerSerial = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "P123" }
                    }, fixedClock).ToList();

                    Assert.Equal("P123-A-0001", expander.ResolveSegments(reopenedBc.Segments, labels[0].FieldValues));
                    Assert.Equal("P123-A-0002", expander.ResolveSegments(reopenedBc.Segments, labels[1].FieldValues));
                    Assert.Equal("A-0001", expander.ResolveSegments(reopenedTx.Segments, labels[0].FieldValues));
                    Assert.Equal("A-0002", expander.ResolveSegments(reopenedTx.Segments, labels[1].FieldValues));
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_UI_20_And_TC_BATCH_01_02_04_05_06_RuleChanges_HistoricalProgress_Confirmation_Overflow_SaveReopenAndPrint()
        {
            var tempDir = CreateTempDir();
            try
            {
                var filePath = Path.Combine(tempDir, "serial-lifecycle.albl");
                var newTemplatePath = Path.Combine(tempDir, "serial-new.albl");
                var configPath = Path.Combine(tempDir, "config.json");
                var fixedClock = new FixedClock(new DateTime(2026, 12, 11, 11, 30, 0));

                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var cfg = new LocalAppConfigService(configPath);
                    var backend = CreateReadyBackend();

                    // Seed a template with existing historical progress = 100 (A-0100-X)
                    var seeded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "SerialLifecycle",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput, IsRequired = true, SdkFieldName = "PN" },
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "SERIAL",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "A-", Suffix = "-X", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement { Id = "e_t", XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 8, Segments = new List<DataSegment> { DataSegment.Field("f_sn") } },
                                new BarcodeElement { Id = "e_b", XMm = 4, YMm = 16, WidthMm = 70, HeightMm = 18, Symbology = BarcodeSymbology.Code128, Segments = new List<DataSegment> { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") } }
                            }
                        }
                    };
                    seeded.RuntimeState.LastManualValues["f_pn"] = "P123";
                    seeded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 100,
                        RulePrefixSnapshot = "A-",
                        RuleSuffixSnapshot = "-X",
                        RuleDigitLengthSnapshot = 4,
                        RequiresManualConfirmation = false
                    };
                    repo.SaveTemplateAsync(filePath, seeded).GetAwaiter().GetResult();

                    MainWindow OpenFreshWindow(string path)
                    {
                        var w = new MainWindow(
                            repository: repo,
                            configService: cfg,
                            backend: backend,
                            installedPrintersProvider: () => new[] { "Zebra-Test" },
                            clock: fixedClock,
                            logger: new FakeDiagnosticLogger(),
                            suppressModalDialogs: true);
                        Assert.True(w.OpenTemplateFileAsync(path).GetAwaiter().GetResult());
                        return w;
                    }

                    // === 1. TC-BATCH-04 (2): Change InitialStart ONLY on template WITH progress -> progress NOT reset ===
                    var win1 = OpenFreshWindow(filePath);
                    win1.SetDesignMode(true);
                    var dlg1 = new FieldManagementDialog(win1.CurrentLoaded!.Template, fixedClock, suppressModalDialogs: true, runtimeState: win1.CurrentLoaded.RuntimeState);
                    dlg1.FieldListBox.SelectedIndex = 1;
                    dlg1.SerialInitialStartBox.Text = "500";
                    Assert.True(dlg1.TryApplyForTest());
                    Assert.True(win1.ApplyFieldDefinitionsForTest(dlg1.ResultFields));
                    repo.SaveTemplateAsync(filePath, win1.CurrentLoaded).GetAwaiter().GetResult();

                    var win1Reopen = OpenFreshWindow(filePath);
                    Assert.Equal(100, win1Reopen.CurrentLoaded!.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    Assert.Equal(500, win1Reopen.CurrentLoaded.Template.Fields[1].SerialRule!.InitialStart);
                    Assert.Equal(Visibility.Collapsed, win1Reopen.SerialRuleConfirmBanner.Visibility);
                    win1Reopen.ModeSerialRadio.IsChecked = true;
                    Assert.Equal("0101", win1Reopen.SerialStartBox.Text);
                    win1Reopen.SerialCountBox.Text = "2";
                    win1Reopen.CopiesPerSerialBox.Text = "1";
                    var res1 = win1Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(res1);
                    Assert.True(res1!.Submitted);
                    Assert.Equal("A-0101-X", backend.SubmittedJobs.Last().Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal("A-0102-X", backend.SubmittedJobs.Last().Rows[1].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal(102, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // === 1b. InitialStart DOES take effect on a brand-new template with NO progress ===
                    var newTpl = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "NewSerialTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField { Id = "f_sn", DisplayName = "SERIAL", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Prefix = "N-", DigitLength = 4, InitialStart = 500 } }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement { Id = "e_t", XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 10, Segments = new List<DataSegment> { DataSegment.Field("f_sn") } }
                            }
                        }
                    };
                    repo.SaveTemplateAsync(newTemplatePath, newTpl).GetAwaiter().GetResult();
                    var winNew = OpenFreshWindow(newTemplatePath);
                    winNew.ModeSerialRadio.IsChecked = true;
                    Assert.Equal("0500", winNew.SerialStartBox.Text);
                    winNew.SerialCountBox.Text = "1";
                    var resNew = winNew.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(resNew!.Submitted);
                    Assert.Equal("N-0500", backend.SubmittedJobs.Last().Rows[0].Slots[0]!.FieldValues["f_sn"]);

                    // === 2. TC-BATCH-05: Increase digit length ONLY (4 -> 5) -> continues progress & zero-pads without confirmation ===
                    var win2 = OpenFreshWindow(filePath);
                    win2.SetDesignMode(true);
                    var dlg2 = new FieldManagementDialog(win2.CurrentLoaded!.Template, fixedClock, suppressModalDialogs: true, runtimeState: win2.CurrentLoaded.RuntimeState);
                    dlg2.FieldListBox.SelectedIndex = 1;
                    dlg2.SerialDigitLengthBox.Text = "5";
                    Assert.True(dlg2.TryApplyForTest());
                    Assert.True(win2.ApplyFieldDefinitionsForTest(dlg2.ResultFields));
                    repo.SaveTemplateAsync(filePath, win2.CurrentLoaded).GetAwaiter().GetResult();

                    var win2Reopen = OpenFreshWindow(filePath);
                    Assert.Equal(Visibility.Collapsed, win2Reopen.SerialRuleConfirmBanner.Visibility);
                    win2Reopen.ModeSerialRadio.IsChecked = true;
                    Assert.Equal("00103", win2Reopen.SerialStartBox.Text);
                    win2Reopen.SerialCountBox.Text = "1";
                    var res2 = win2Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(res2!.Submitted);
                    Assert.Equal("A-00103-X", backend.SubmittedJobs.Last().Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal(103, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // === 3. TC-BATCH-04 (1): Change Prefix (A- -> B-) -> requires manual confirmation; cancel/unconfirmed blocked ===
                    var win3 = OpenFreshWindow(filePath);
                    win3.SetDesignMode(true);
                    var dlg3 = new FieldManagementDialog(win3.CurrentLoaded!.Template, fixedClock, suppressModalDialogs: true, runtimeState: win3.CurrentLoaded.RuntimeState);
                    dlg3.FieldListBox.SelectedIndex = 1;
                    dlg3.SerialPrefixBox.Text = "B-";
                    Assert.True(dlg3.TryApplyForTest());
                    Assert.True(win3.ApplyFieldDefinitionsForTest(dlg3.ResultFields));
                    repo.SaveTemplateAsync(filePath, win3.CurrentLoaded).GetAwaiter().GetResult();

                    // Progress on disk is still 103 (rule edit did NOT modify progress!)
                    Assert.Equal(103, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    var win3Reopen = OpenFreshWindow(filePath);
                    win3Reopen.ModeSerialRadio.IsChecked = true;
                    Assert.Equal(Visibility.Visible, win3Reopen.SerialRuleConfirmBanner.Visibility);
                    Assert.Equal(string.Empty, win3Reopen.SerialStartBox.Text);

                    var jobsBeforePrefix = backend.SubmittedJobs.Count;

                    // Attempt print with empty start & unconfirmed -> blocked
                    var res3Empty = win3Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(res3Empty!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, res3Empty.ErrorCode);
                    Assert.Equal(jobsBeforePrefix, backend.SubmittedJobs.Count);

                    // Enter start=200 but DO NOT confirm (cancelled confirmation) -> blocked, progress stays 103
                    win3Reopen.SerialStartBox.Text = "200";
                    win3Reopen.SerialRuleConfirmedCheck.IsChecked = false;
                    var res3Unconfirmed = win3Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(res3Unconfirmed!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, res3Unconfirmed.ErrorCode);
                    Assert.Equal(jobsBeforePrefix, backend.SubmittedJobs.Count);
                    Assert.Equal(103, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // Confirm start=200 -> succeeds and updates progress to 200
                    win3Reopen.SerialRuleConfirmedCheck.IsChecked = true;
                    win3Reopen.SerialCountBox.Text = "1";
                    var res3Ok = win3Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(res3Ok!.Submitted);
                    Assert.Equal("B-00200-X", backend.SubmittedJobs.Last().Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal(200, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // === 4. TC-BATCH-04 (1b): Change Suffix (-X -> -Y) -> requires manual confirmation ===
                    var win4 = OpenFreshWindow(filePath);
                    win4.SetDesignMode(true);
                    var dlg4 = new FieldManagementDialog(win4.CurrentLoaded!.Template, fixedClock, suppressModalDialogs: true, runtimeState: win4.CurrentLoaded.RuntimeState);
                    dlg4.FieldListBox.SelectedIndex = 1;
                    dlg4.SerialSuffixBox.Text = "-Y";
                    Assert.True(dlg4.TryApplyForTest());
                    Assert.True(win4.ApplyFieldDefinitionsForTest(dlg4.ResultFields));
                    repo.SaveTemplateAsync(filePath, win4.CurrentLoaded).GetAwaiter().GetResult();

                    var win4Reopen = OpenFreshWindow(filePath);
                    win4Reopen.ModeSerialRadio.IsChecked = true;
                    Assert.Equal(Visibility.Visible, win4Reopen.SerialRuleConfirmBanner.Visibility);
                    var res4Blocked = win4Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(res4Blocked!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, res4Blocked.ErrorCode);

                    win4Reopen.SerialStartBox.Text = "201";
                    win4Reopen.SerialRuleConfirmedCheck.IsChecked = true;
                    var res4Ok = win4Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(res4Ok!.Submitted);
                    Assert.Equal("B-00201-Y", backend.SubmittedJobs.Last().Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal(201, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // === 5. TC-BATCH-06 & TC-BATCH-02: Decrease digit length (5 -> 3) -> confirmation + overflow blocked ===
                    var win5 = OpenFreshWindow(filePath);
                    win5.SetDesignMode(true);
                    var dlg5 = new FieldManagementDialog(win5.CurrentLoaded!.Template, fixedClock, suppressModalDialogs: true, runtimeState: win5.CurrentLoaded.RuntimeState);
                    dlg5.FieldListBox.SelectedIndex = 1;
                    dlg5.SerialDigitLengthBox.Text = "3";
                    dlg5.SerialInitialStartBox.Text = "1";
                    Assert.True(dlg5.TryApplyForTest());
                    Assert.True(win5.ApplyFieldDefinitionsForTest(dlg5.ResultFields));
                    repo.SaveTemplateAsync(filePath, win5.CurrentLoaded).GetAwaiter().GetResult();

                    var win5Reopen = OpenFreshWindow(filePath);
                    win5Reopen.ModeSerialRadio.IsChecked = true;
                    Assert.Equal(Visibility.Visible, win5Reopen.SerialRuleConfirmBanner.Visibility);

                    var jobsBeforeShrink = backend.SubmittedJobs.Count;

                    // Start = 1000 exceeds 3-digit max (999) -> blocked with SerialLimitExceeded, progress stays 201
                    win5Reopen.SerialStartBox.Text = "1000";
                    win5Reopen.SerialRuleConfirmedCheck.IsChecked = true;
                    win5Reopen.SerialCountBox.Text = "1";
                    var res5Over1 = win5Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(res5Over1!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, res5Over1.ErrorCode);
                    Assert.Equal(jobsBeforeShrink, backend.SubmittedJobs.Count);
                    Assert.Equal(201, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // Start = 999 with SerialCount = 2 -> reaches 1000 -> blocked with SerialLimitExceeded, progress stays 201
                    win5Reopen.SerialStartBox.Text = "999";
                    win5Reopen.SerialCountBox.Text = "2";
                    var res5Over2 = win5Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(res5Over2!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialLimitExceeded, res5Over2.ErrorCode);
                    Assert.Equal(jobsBeforeShrink, backend.SubmittedJobs.Count);
                    Assert.Equal(201, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // Start = 101 with SerialCount = 2 -> succeeds, outputs B-101-Y, B-102-Y, progress becomes 102
                    win5Reopen.SerialStartBox.Text = "101";
                    win5Reopen.SerialCountBox.Text = "2";
                    var res5Ok = win5Reopen.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(res5Ok!.Submitted);
                    Assert.Equal("B-101-Y", backend.SubmittedJobs.Last().Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal("B-102-Y", backend.SubmittedJobs.Last().Rows[1].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal(102, repo.LoadAsync(filePath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_BATCH_04_05_06_ExternalRuleAndInFlightProgressChange_CannotBypassConfirmationWithStaleManualStartOrOldConfirmation()
        {
            var tempDir = CreateTempDir();
            try
            {
                var configPath = Path.Combine(tempDir, "config.json");
                var fixedClock = new FixedClock(new DateTime(2026, 12, 11, 14, 0, 0));

                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var cfg = new LocalAppConfigService(configPath);

                    LoadedTemplate CreateSeededTemplate(string prefix = "A-", string suffix = "-X", int digits = 4, long lastUsed = 100)
                    {
                        var seeded = new LoadedTemplate
                        {
                            Template = new LabelTemplate
                            {
                                Name = "SerialRaceGuard",
                                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                                Fields = new List<TemplateField>
                                {
                                    new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput, IsRequired = true, SdkFieldName = "PN" },
                                    new TemplateField
                                    {
                                        Id = "f_sn",
                                        DisplayName = "SERIAL",
                                        SourceType = FieldSourceType.SerialNumber,
                                        SerialRule = new SerialRule { Prefix = prefix, Suffix = suffix, DigitLength = digits, InitialStart = 1 }
                                    }
                                },
                                Elements = new List<LabelElement>
                                {
                                    new TextElement { Id = "e_t", XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 8, Segments = new List<DataSegment> { DataSegment.Field("f_sn") } },
                                    new BarcodeElement { Id = "e_b", XMm = 4, YMm = 16, WidthMm = 70, HeightMm = 18, Symbology = BarcodeSymbology.Code128, Segments = new List<DataSegment> { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") } }
                                }
                            }
                        };
                        seeded.RuntimeState.LastManualValues["f_pn"] = "P123";
                        seeded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                        {
                            LastUsedNumber = lastUsed,
                            RulePrefixSnapshot = prefix,
                            RuleSuffixSnapshot = suffix,
                            RuleDigitLengthSnapshot = digits,
                            RequiresManualConfirmation = false
                        };
                        return seeded;
                    }

                    MainWindow OpenFreshWindow(string path, FakePrintBackend backend)
                    {
                        var w = new MainWindow(
                            repository: repo,
                            configService: cfg,
                            backend: backend,
                            installedPrintersProvider: () => new[] { "Zebra-Test" },
                            clock: fixedClock,
                            logger: new FakeDiagnosticLogger(),
                            suppressModalDialogs: true);
                        Assert.True(w.OpenTemplateFileAsync(path).GetAwaiter().GetResult());
                        return w;
                    }

                    // === 1. External prefix, suffix, and digit-shrink changes after UI loaded old rule/progress ===
                    var ruleChangeCases = new (string CaseName, Action<SerialRule> MutateRule)[]
                    {
                        ("prefix", r => r.Prefix = "B-"),
                        ("suffix", r => r.Suffix = "-Y"),
                        ("shrink", r => r.DigitLength = 3)
                    };

                    foreach (var (caseName, mutateRule) in ruleChangeCases)
                    {
                        var path = Path.Combine(tempDir, $"race-{caseName}.albl");
                        repo.SaveTemplateAsync(path, CreateSeededTemplate()).GetAwaiter().GetResult();

                        var backend = CreateReadyBackend();
                        var win = OpenFreshWindow(path, backend);
                        win.ModeSerialRadio.IsChecked = true;
                        Assert.Equal(Visibility.Collapsed, win.SerialRuleConfirmBanner.Visibility);
                        Assert.Equal("0101", win.SerialStartBox.Text);

                        // External editor modifies rule on disk after UI cached old rule/progress
                        var external = repo.LoadAsync(path).GetAwaiter().GetResult();
                        mutateRule(external.Template.Fields.Single(f => f.Id == "f_sn").SerialRule!);
                        repo.SaveTemplateAsync(path, external).GetAwaiter().GetResult();

                        // UI still carries stale manual start "0101" and submits print -> MUST block inside lock
                        win.SerialCountBox.Text = "1";
                        win.CopiesPerSerialBox.Text = "1";
                        var res = win.ExecutePrintAsync().GetAwaiter().GetResult();
                        Assert.NotNull(res);
                        Assert.False(res!.Submitted, $"Case '{caseName}': stale manual start must NOT bypass confirmation.");
                        Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, res.ErrorCode);
                        Assert.False(res.SerialProgressPersisted);
                        Assert.Empty(backend.SubmittedJobs);

                        var diskAfter = repo.LoadAsync(path).GetAwaiter().GetResult();
                        Assert.Equal(100, diskAfter.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.Equal("A-", diskAfter.RuntimeState.SerialProgressMap["f_sn"].RulePrefixSnapshot);
                        Assert.Equal("-X", diskAfter.RuntimeState.SerialProgressMap["f_sn"].RuleSuffixSnapshot);
                        Assert.Equal(4, diskAfter.RuntimeState.SerialProgressMap["f_sn"].RuleDigitLengthSnapshot);
                    }

                    // === 2. In-flight progress changes cannot reuse an old operator confirmation ===
                    var inFlightPath = Path.Combine(tempDir, "race-inflight.albl");
                    var inFlightSeed = CreateSeededTemplate(prefix: "A-", suffix: "-X", digits: 4, lastUsed: 100);
                    inFlightSeed.Template.Fields.Single(f => f.Id == "f_sn").SerialRule!.Prefix = "B-"; // requires confirmation
                    repo.SaveTemplateAsync(inFlightPath, inFlightSeed).GetAwaiter().GetResult();

                    var cachedForConfirm = repo.LoadAsync(inFlightPath).GetAwaiter().GetResult();
                    var validatedOldConfirm = DailyPrintWorkbenchService.TryBuildValidatedPlan(
                        cachedForConfirm.Template,
                        isSerialMode: true,
                        manualInputs: new Dictionary<string, string> { ["f_pn"] = "P123" },
                        fixedQtyText: "1",
                        serialStartText: "200",
                        serialCountText: "1",
                        copiesPerSerialText: "1",
                        runtimeState: cachedForConfirm.RuntimeState,
                        serialRuleConfirmedByOperator: true);
                    Assert.True(validatedOldConfirm.IsValid);
                    Assert.NotNull(validatedOldConfirm.Plan);

                    var inFlightBackend = CreateReadyBackend();
                    var pipeline = new PrintPipeline(
                        repository: repo,
                        backend: inFlightBackend,
                        clock: fixedClock,
                        logger: new FakeDiagnosticLogger());

                    // 2a. Progress changes in-flight (100 -> 150) while confirmation still required -> old confirmation rejected
                    var mutatedProgress = repo.LoadAsync(inFlightPath).GetAwaiter().GetResult();
                    mutatedProgress.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber = 150;
                    repo.SaveRuntimeStateAtomicAsync(inFlightPath, mutatedProgress.RuntimeState).GetAwaiter().GetResult();

                    var staleProgRes = pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = inFlightPath,
                        PrinterName = "Zebra-Test",
                        Plan = validatedOldConfirm.Plan!,
                        PersistManualInputs = true
                    }).GetAwaiter().GetResult();
                    Assert.False(staleProgRes.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, staleProgRes.ErrorCode);
                    Assert.Empty(inFlightBackend.SubmittedJobs);
                    Assert.Equal(150, repo.LoadAsync(inFlightPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // 2b. Another print completes in-flight (150 -> 200, snapshot updated to B-) -> old confirmation still rejected
                    var completedInFlight = repo.LoadAsync(inFlightPath).GetAwaiter().GetResult();
                    completedInFlight.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber = 200;
                    completedInFlight.RuntimeState.SerialProgressMap["f_sn"].RulePrefixSnapshot = "B-";
                    completedInFlight.RuntimeState.SerialProgressMap["f_sn"].RequiresManualConfirmation = false;
                    repo.SaveRuntimeStateAtomicAsync(inFlightPath, completedInFlight.RuntimeState).GetAwaiter().GetResult();

                    var staleCompletedRes = pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = inFlightPath,
                        PrinterName = "Zebra-Test",
                        Plan = validatedOldConfirm.Plan!,
                        PersistManualInputs = true
                    }).GetAwaiter().GetResult();
                    Assert.False(staleCompletedRes.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, staleCompletedRes.ErrorCode);
                    Assert.Empty(inFlightBackend.SubmittedJobs);
                    Assert.Equal(200, repo.LoadAsync(inFlightPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // === 3. Explicit verification on current locked rule/progress succeeds ===
                    var confirmPath = Path.Combine(tempDir, "race-confirm-ok.albl");
                    repo.SaveTemplateAsync(confirmPath, CreateSeededTemplate(prefix: "A-", suffix: "-X", digits: 4, lastUsed: 100)).GetAwaiter().GetResult();
                    var confirmBackend = CreateReadyBackend();
                    var confirmWin = OpenFreshWindow(confirmPath, confirmBackend);
                    confirmWin.ModeSerialRadio.IsChecked = true;

                    // External actor changes prefix to B-
                    var extConfirm = repo.LoadAsync(confirmPath).GetAwaiter().GetResult();
                    extConfirm.Template.Fields.Single(f => f.Id == "f_sn").SerialRule!.Prefix = "B-";
                    repo.SaveTemplateAsync(confirmPath, extConfirm).GetAwaiter().GetResult();

                    // First print blocked with SerialConfirmationRequired
                    var blockedFirst = confirmWin.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(blockedFirst!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, blockedFirst.ErrorCode);
                    Assert.Empty(confirmBackend.SubmittedJobs);

                    // Operator explicitly verifies current rule (B-) and enters new start 250 + checks confirm -> succeeds
                    Assert.Equal(Visibility.Visible, confirmWin.SerialRuleConfirmBanner.Visibility);
                    confirmWin.SerialStartBox.Text = "250";
                    confirmWin.SerialRuleConfirmedCheck.IsChecked = true;
                    confirmWin.SerialCountBox.Text = "1";
                    var verifiedOk = confirmWin.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(verifiedOk!.Submitted);
                    Assert.Single(confirmBackend.SubmittedJobs);
                    Assert.Equal("B-0250-X", confirmBackend.SubmittedJobs[0].Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal(250, repo.LoadAsync(confirmPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // === 4. Digit-length increase alone (4 -> 5) continues without confirmation ===
                    var expandPath = Path.Combine(tempDir, "race-expand-digits.albl");
                    repo.SaveTemplateAsync(expandPath, CreateSeededTemplate(prefix: "A-", suffix: "-X", digits: 4, lastUsed: 100)).GetAwaiter().GetResult();
                    var expandBackend = CreateReadyBackend();
                    var expandWin = OpenFreshWindow(expandPath, expandBackend);
                    expandWin.ModeSerialRadio.IsChecked = true;

                    var extExpand = repo.LoadAsync(expandPath).GetAwaiter().GetResult();
                    extExpand.Template.Fields.Single(f => f.Id == "f_sn").SerialRule!.DigitLength = 5;
                    repo.SaveTemplateAsync(expandPath, extExpand).GetAwaiter().GetResult();

                    expandWin.SerialCountBox.Text = "1";
                    var expandRes = expandWin.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(expandRes!.Submitted);
                    Assert.Single(expandBackend.SubmittedJobs);
                    Assert.Equal("A-00101-X", expandBackend.SubmittedJobs[0].Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal(101, repo.LoadAsync(expandPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // === 5. FixedContent mode regression: external rule change still blocks with SerialConfirmationRequired ===
                    var fixedPath = Path.Combine(tempDir, "race-fixed.albl");
                    repo.SaveTemplateAsync(fixedPath, CreateSeededTemplate(prefix: "A-", suffix: "-X", digits: 4, lastUsed: 100)).GetAwaiter().GetResult();
                    var fixedBackend = CreateReadyBackend();
                    var fixedWin = OpenFreshWindow(fixedPath, fixedBackend);
                    fixedWin.ModeFixedRadio.IsChecked = true;
                    fixedWin.FixedQtyBox.Text = "2";

                    var extFixed = repo.LoadAsync(fixedPath).GetAwaiter().GetResult();
                    extFixed.Template.Fields.Single(f => f.Id == "f_sn").SerialRule!.Prefix = "C-";
                    repo.SaveTemplateAsync(fixedPath, extFixed).GetAwaiter().GetResult();

                    var fixedRes = fixedWin.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(fixedRes!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialConfirmationRequired, fixedRes.ErrorCode);
                    Assert.Empty(fixedBackend.SubmittedJobs);
                    Assert.Equal(100, repo.LoadAsync(fixedPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // === 6. SDK contract regression (SdkFixedSerial): uses saved current value, does not increment or write back ===
                    var sdkBackend = CreateReadyBackend();
                    var sdkPipeline = new PrintPipeline(
                        repository: repo,
                        backend: sdkBackend,
                        clock: fixedClock,
                        logger: new FakeDiagnosticLogger());
                    var sdkRes = sdkPipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = fixedPath,
                        PrinterName = "Zebra-Test",
                        SdkFieldValues = new Dictionary<string, string> { ["PN"] = "SDK999" },
                        PersistManualInputs = false,
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SdkFixedSerial,
                            FixedQuantity = 2
                        }
                    }).GetAwaiter().GetResult();
                    Assert.True(sdkRes.Submitted);
                    Assert.False(sdkRes.SerialProgressPersisted);
                    Assert.Single(sdkBackend.SubmittedJobs);
                    Assert.All(sdkBackend.SubmittedJobs[0].Rows, r => Assert.Equal("C-0100-X", r.Slots[0]!.FieldValues["f_sn"]));
                    var sdkDisk = repo.LoadAsync(fixedPath).GetAwaiter().GetResult();
                    Assert.Equal(100, sdkDisk.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    Assert.Equal("P123", sdkDisk.RuntimeState.LastManualValues["f_pn"]);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
    }
}
