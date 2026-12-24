using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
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
    public sealed class FieldConfigurationTests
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
            public string BackendName => "FakeFieldTestBackend";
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
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T26RC1_" + Guid.NewGuid().ToString("N"));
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
        public void TC_UI_19_FieldConfigurationService_ValidatesManualAndDateTimeRulesAndRejectsInvalidOnes()
        {
            var fixedNow = new DateTime(2026, 12, 11, 14, 35, 9);

            // Valid manual field
            var validManual = FieldConfigurationService.ValidateManualFieldInput(
                displayName: "批次号",
                sdkFieldName: "LOTNO",
                isRequired: true,
                fixedLengthText: "8");
            Assert.True(validManual.IsValid);
            Assert.Equal(8, validManual.ParsedFixedLength);
            Assert.Equal("LOTNO", validManual.NormalizedSdkFieldName);

            // Empty display name rejected
            var emptyName = FieldConfigurationService.ValidateManualFieldInput("   ", "PN", true, "");
            Assert.False(emptyName.IsValid);
            Assert.Contains("名称", emptyName.ErrorMessage);

            // Invalid fixed lengths rejected
            foreach (var badLen in new[] { "0", "-5", "abc", "4.5" })
            {
                var invalidLen = FieldConfigurationService.ValidateManualFieldInput("批次号", "LOTNO", false, badLen);
                Assert.False(invalidLen.IsValid);
                Assert.Contains("固定长度", invalidLen.ErrorMessage);
            }

            // Valid custom date and time formats
            var validDate = FieldConfigurationService.ValidateDateTimeFieldInput("生产日期", FieldSourceType.CurrentDate, "yyyy-MM-dd", fixedNow);
            Assert.True(validDate.IsValid);
            Assert.Equal("2026-12-11", validDate.PreviewText);

            var validTime = FieldConfigurationService.ValidateDateTimeFieldInput("打印时间", FieldSourceType.CurrentTime, "HH:mm:ss", fixedNow);
            Assert.True(validTime.IsValid);
            Assert.Equal("14:35:09", validTime.PreviewText);

            // Null/blank date and time formats fall back to BatchDataExpander defaults (yyyyMMdd / HH:mm:ss)
            foreach (var blankFmt in new string?[] { null, "", "   " })
            {
                var defaultDate = FieldConfigurationService.ValidateDateTimeFieldInput("生产日期", FieldSourceType.CurrentDate, blankFmt, fixedNow);
                Assert.True(defaultDate.IsValid);
                Assert.Equal("20261211", defaultDate.PreviewText);

                var defaultTime = FieldConfigurationService.ValidateDateTimeFieldInput("打印时间", FieldSourceType.CurrentTime, blankFmt, fixedNow);
                Assert.True(defaultTime.IsValid);
                Assert.Equal("14:35:09", defaultTime.PreviewText);
            }

            // Invalid date/time formats rejected
            foreach (var badFmt in new[] { "q", "yyyy'MM" })
            {
                var invalidFmt = FieldConfigurationService.ValidateDateTimeFieldInput("生产日期", FieldSourceType.CurrentDate, badFmt, fixedNow);
                Assert.False(invalidFmt.IsValid);
                Assert.False(string.IsNullOrWhiteSpace(invalidFmt.ErrorMessage));
            }
        }

        [Fact]
        public void TC_UI_19_FieldManagementDialog_ConfiguresManualDateTime_RejectsInvalidAndPreservesSerialReadOnly()
        {
            RunOnSta(() =>
            {
                var fixedClock = new FixedClock(new DateTime(2026, 12, 11, 9, 8, 7));
                var template = new LabelTemplate
                {
                    Name = "FieldDlgTest",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput, IsRequired = true, SdkFieldName = "PN" },
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "SERIAL",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule { Prefix = "A-", DigitLength = 4, Suffix = "-X", InitialStart = 10 }
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement { Id = "e_t1", Segments = new List<DataSegment> { DataSegment.Field("f_pn") } },
                        new BarcodeElement { Id = "e_b1", Segments = new List<DataSegment> { DataSegment.Field("f_pn") } }
                    }
                };

                var dlg = new FieldManagementDialog(template, fixedClock, suppressModalDialogs: true);

                // Reference count for f_pn shows 2 objects (1 barcode, 1 text)
                Assert.Contains("2", dlg.ReferenceCountText.Text);
                Assert.Contains("1 个条码", dlg.ReferenceCountText.Text);
                Assert.Contains("1 个文本", dlg.ReferenceCountText.Text);

                // Attempting to delete referenced field f_pn is blocked
                dlg.InvokeDeleteSelectedFieldForTest();
                Assert.Contains("引用", dlg.LastValidationMessage ?? string.Empty);
                Assert.Equal(2, dlg.WorkingFieldsCountForTest);

                // Add manual field LOTNO with required + fixed length 8 + SDK name
                dlg.InvokeAddManualFieldForTest();
                dlg.DisplayNameBox.Text = "批次号";
                dlg.SdkFieldNameBox.Text = "LOTNO";
                dlg.IsRequiredCheck.IsChecked = true;
                dlg.FixedLengthBox.Text = "0"; // Invalid first!

                Assert.False(dlg.TryApplyForTest());
                Assert.Contains("固定长度", dlg.LastValidationMessage ?? string.Empty);

                // Fix fixed length to 8
                dlg.FixedLengthBox.Text = "8";

                // Add CurrentDate field with invalid format first, then fix
                dlg.InvokeAddDateFieldForTest();
                dlg.DisplayNameBox.Text = "生产日期";
                dlg.DateTimeFormatBox.Text = "q";
                Assert.False(dlg.TryApplyForTest());
                Assert.Contains("格式", dlg.LastValidationMessage ?? string.Empty);

                dlg.DateTimeFormatBox.Text = "yyyy/MM/dd";
                Assert.Contains("2026/12/11", dlg.LivePreviewValueText.Text);

                // Add CurrentTime field
                dlg.InvokeAddTimeFieldForTest();
                dlg.DisplayNameBox.Text = "打印时间";
                dlg.DateTimeFormatBox.Text = "HH:mm";
                Assert.Contains("09:08", dlg.LivePreviewValueText.Text);

                // Apply succeeds
                Assert.True(dlg.TryApplyForTest());
                var result = dlg.ResultFields;
                Assert.Equal(5, result.Count);

                var lot = result.Single(f => f.SdkFieldName == "LOTNO");
                Assert.Equal("批次号", lot.DisplayName);
                Assert.True(lot.IsRequired);
                Assert.Equal(8, lot.FixedLength);

                var dt = result.Single(f => f.SourceType == FieldSourceType.CurrentDate);
                Assert.Equal("yyyy/MM/dd", dt.DateTimeFormat);

                var tm = result.Single(f => f.SourceType == FieldSourceType.CurrentTime);
                Assert.Equal("HH:mm", tm.DateTimeFormat);

                // Existing SerialNumber field preserved untouched
                var sn = result.Single(f => f.Id == "f_sn");
                Assert.NotNull(sn.SerialRule);
                Assert.Equal("A-", sn.SerialRule!.Prefix);
                Assert.Equal(4, sn.SerialRule.DigitLength);
                Assert.Equal("-X", sn.SerialRule.Suffix);
                Assert.Equal(10, sn.SerialRule.InitialStart);
            });
        }

        [Fact]
        public void TC_UI_19_And_TC_VAL_13_MultiObjectReuse_FixedValue_DateTime_SaveAndReopen()
        {
            var tempDir = CreateTempDir();
            try
            {
                var filePath = Path.Combine(tempDir, "field-reuse.albl");
                var configPath = Path.Combine(tempDir, "config.json");
                var fixedClock = new FixedClock(new DateTime(2026, 12, 11, 16, 42, 30));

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

                    win.SetDesignMode(true);

                    // Configure fields via UI-04 dialog + apply to designer
                    var tpl = win.CurrentLoaded!.Template;
                    var dlg = new FieldManagementDialog(tpl, fixedClock, suppressModalDialogs: true);
                    dlg.InvokeAddManualFieldForTest();
                    dlg.DisplayNameBox.Text = "批次号";
                    dlg.SdkFieldNameBox.Text = "LOTNO";
                    dlg.IsRequiredCheck.IsChecked = true;
                    dlg.FixedLengthBox.Text = "8";

                    dlg.InvokeAddDateFieldForTest();
                    dlg.DisplayNameBox.Text = "日期";
                    dlg.DateTimeFormatBox.Text = "yyyy-MM-dd";

                    dlg.InvokeAddTimeFieldForTest();
                    dlg.DisplayNameBox.Text = "时间";
                    dlg.DateTimeFormatBox.Text = "HHmmss";

                    Assert.True(dlg.TryApplyForTest());
                    Assert.True(win.ApplyFieldDefinitionsForTest(dlg.ResultFields));

                    var lotField = win.CurrentLoaded.Template.Fields.Single(f => f.SdkFieldName == "LOTNO");
                    var dateField = win.CurrentLoaded.Template.Fields.Single(f => f.SourceType == FieldSourceType.CurrentDate);
                    var timeField = win.CurrentLoaded.Template.Fields.Single(f => f.SourceType == FieldSourceType.CurrentTime);

                    // Add elements and bind:
                    // 1) TextElement -> LOTNO (shared manual field)
                    // 2) BarcodeElement -> LOTNO (same shared manual field!)
                    // 3) TextElement -> Fixed value "FIXED-HEAD"
                    // 4) TextElement -> CurrentDate
                    // 5) TextElement -> CurrentTime
                    win.CurrentLoaded.Template.Elements.Clear();
                    win.CurrentLoaded.Template.Elements.Add(new TextElement { Id = "el_text_lot", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 8 });
                    win.CurrentLoaded.Template.Elements.Add(new BarcodeElement { Id = "el_bc_lot", XMm = 4, YMm = 14, WidthMm = 60, HeightMm = 14, Symbology = BarcodeSymbology.Code128 });
                    win.CurrentLoaded.Template.Elements.Add(new TextElement { Id = "el_fixed", XMm = 4, YMm = 30, WidthMm = 40, HeightMm = 6 });
                    win.CurrentLoaded.Template.Elements.Add(new TextElement { Id = "el_date", XMm = 4, YMm = 37, WidthMm = 35, HeightMm = 6 });
                    win.CurrentLoaded.Template.Elements.Add(new TextElement { Id = "el_time", XMm = 42, YMm = 37, WidthMm = 30, HeightMm = 6 });
                    win.RefreshDesignerFromTemplateForTest();

                    // Bind element 0 (Text) to LOTNO via property inspector
                    Assert.True(win.ApplyElementBindingViaInspectorForTest(0, ElementContentBindingMode.FieldReference, fieldId: lotField.Id));
                    // Bind element 1 (Barcode) to the SAME LOTNO field
                    Assert.True(win.ApplyElementBindingViaInspectorForTest(1, ElementContentBindingMode.FieldReference, fieldId: lotField.Id));
                    // Bind element 2 (Text) to fixed value
                    Assert.True(win.ApplyElementBindingViaInspectorForTest(2, ElementContentBindingMode.FixedText, fixedText: "FIXED-HEAD"));
                    // Bind element 3 (Text) to CurrentDate
                    Assert.True(win.ApplyElementBindingViaInspectorForTest(3, ElementContentBindingMode.FieldReference, fieldId: dateField.Id));
                    // Bind element 4 (Text) to CurrentTime
                    Assert.True(win.ApplyElementBindingViaInspectorForTest(4, ElementContentBindingMode.FieldReference, fieldId: timeField.Id));

                    // Save to .albl
                    repo.SaveTemplateAsync(filePath, win.CurrentLoaded).GetAwaiter().GetResult();

                    // Reopen in a fresh MainWindow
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

                    // Verify field definitions persisted
                    var reopenedLot = reopenedTpl.Fields.Single(f => f.SdkFieldName == "LOTNO");
                    Assert.Equal("批次号", reopenedLot.DisplayName);
                    Assert.True(reopenedLot.IsRequired);
                    Assert.Equal(8, reopenedLot.FixedLength);

                    var reopenedDate = reopenedTpl.Fields.Single(f => f.SourceType == FieldSourceType.CurrentDate);
                    Assert.Equal("yyyy-MM-dd", reopenedDate.DateTimeFormat);

                    var reopenedTime = reopenedTpl.Fields.Single(f => f.SourceType == FieldSourceType.CurrentTime);
                    Assert.Equal("HHmmss", reopenedTime.DateTimeFormat);

                    // Verify multi-object references persisted and resolve identically
                    var refSummary = FieldConfigurationService.GetFieldReferenceSummary(reopenedTpl, reopenedLot.Id);
                    Assert.Equal(2, refSummary.TotalCount);
                    Assert.Equal(1, refSummary.TextCount);
                    Assert.Equal(1, refSummary.BarcodeCount);

                    var expander = new BatchDataExpander();
                    var plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.FixedContent,
                        FixedQuantity = 1,
                        ResolvedManualInputs = new Dictionary<string, string>
                        {
                            ["f_pn"] = "PN-001",
                            [reopenedLot.Id] = "L261211A"
                        }
                    };
                    var expanded = expander.Expand(reopenedTpl, reopenedWin.CurrentLoaded.RuntimeState, plan, fixedClock).Single();

                    var tLot = (TextElement)reopenedTpl.Elements[0];
                    var bLot = (BarcodeElement)reopenedTpl.Elements[1];
                    var tFixed = (TextElement)reopenedTpl.Elements[2];
                    var tDate = (TextElement)reopenedTpl.Elements[3];
                    var tTime = (TextElement)reopenedTpl.Elements[4];

                    Assert.Equal("L261211A", expander.ResolveSegments(tLot.Segments, expanded.FieldValues));
                    Assert.Equal("L261211A", expander.ResolveSegments(bLot.Segments, expanded.FieldValues));
                    Assert.Equal("FIXED-HEAD", expander.ResolveSegments(tFixed.Segments, expanded.FieldValues));
                    Assert.Equal("2026-12-11", expander.ResolveSegments(tDate.Segments, expanded.FieldValues));
                    Assert.Equal("164230", expander.ResolveSegments(tTime.Segments, expanded.FieldValues));
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_VAL_04_And_TC_VAL_05_RequiredFixedLengthAndSpecialSymbolVsBarcodeSymbology()
        {
            var tempDir = CreateTempDir();
            try
            {
                var code128Path = Path.Combine(tempDir, "val-code128.albl");
                var ean13Path = Path.Combine(tempDir, "val-ean13.albl");
                var configPath = Path.Combine(tempDir, "config.json");
                var fixedClock = new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0));

                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var cfg = new LocalAppConfigService(configPath);
                    var backend = CreateReadyBackend();

                    LoadedTemplate BuildTemplate(BarcodeSymbology symbology) => new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "ValTest_" + symbology,
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput, IsRequired = true, SdkFieldName = "PN" },
                                new TemplateField { Id = "f_lot", DisplayName = "LOTNO", SourceType = FieldSourceType.ManualInput, IsRequired = false, FixedLength = 8, SdkFieldName = "LOTNO" }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement { Id = "e_t", XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 8, FontFamily = "Arial", FontSizePt = 9, Segments = new List<DataSegment> { DataSegment.Field("f_pn") } },
                                new BarcodeElement { Id = "e_b", XMm = 4, YMm = 16, WidthMm = 70, HeightMm = 20, Symbology = symbology, Segments = new List<DataSegment> { DataSegment.Field("f_pn") } }
                            }
                        }
                    };

                    repo.SaveTemplateAsync(code128Path, BuildTemplate(BarcodeSymbology.Code128)).GetAwaiter().GetResult();
                    repo.SaveTemplateAsync(ean13Path, BuildTemplate(BarcodeSymbology.Ean13)).GetAwaiter().GetResult();

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Test" },
                        clock: fixedClock,
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(win.OpenTemplateFileAsync(code128Path).GetAwaiter().GetResult());

                    // TC-VAL-04: empty required PN blocked
                    win.GetManualInputBox("f_pn")!.Text = "";
                    win.GetManualInputBox("f_lot")!.Text = "12345678";
                    var emptyRes = win.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(emptyRes);
                    Assert.False(emptyRes!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.FieldRequiredEmpty, emptyRes.ErrorCode);
                    Assert.Contains("PN", emptyRes.ErrorMessage ?? string.Empty);
                    Assert.Empty(backend.SubmittedJobs);

                    // TC-VAL-04: 7-char LOTNO blocked
                    win.GetManualInputBox("f_pn")!.Text = "A#123";
                    win.GetManualInputBox("f_lot")!.Text = "1234567";
                    var shortRes = win.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(shortRes);
                    Assert.False(shortRes!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.FieldLengthMismatch, shortRes.ErrorCode);
                    Assert.Contains("LOTNO", shortRes.ErrorMessage ?? string.Empty);
                    Assert.Contains("8", shortRes.ErrorMessage ?? string.Empty);
                    Assert.Empty(backend.SubmittedJobs);

                    // TC-VAL-04: 9-char LOTNO blocked
                    win.GetManualInputBox("f_lot")!.Text = "123456789";
                    var longRes = win.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(longRes);
                    Assert.False(longRes!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.FieldLengthMismatch, longRes.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);

                    // TC-VAL-05: special symbol "A#123" allowed by manual field and Code128 succeeds
                    win.GetManualInputBox("f_pn")!.Text = "A#123";
                    win.GetManualInputBox("f_lot")!.Text = "12345678";
                    var code128Res = win.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(code128Res);
                    Assert.True(code128Res!.Submitted);
                    Assert.Single(backend.SubmittedJobs);

                    // TC-VAL-05: same "A#123" bound to EAN-13 rejected by barcode symbology validation (not manual field)
                    Assert.True(win.OpenTemplateFileAsync(ean13Path).GetAwaiter().GetResult());
                    win.GetManualInputBox("f_pn")!.Text = "A#123";
                    win.GetManualInputBox("f_lot")!.Text = "12345678";
                    var eanRes = win.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(eanRes);
                    Assert.False(eanRes!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, eanRes.ErrorCode);
                    Assert.Single(backend.SubmittedJobs); // No new job submitted
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void DailyMode_CannotEditFieldsOrElementBindings_AndPreservesMultiSegmentInDesigner()
        {
            var tempDir = CreateTempDir();
            try
            {
                var configPath = Path.Combine(tempDir, "config.json");
                RunOnSta(() =>
                {
                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(configPath),
                        backend: CreateReadyBackend(),
                        installedPrintersProvider: () => new[] { "Zebra-Test" },
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    // Top title bar no longer duplicates data source management; left designer panel hosts the entry
                    Assert.Null(win.FindName("FieldManagerBtn"));
                    Assert.Equal(Visibility.Visible, win.DesignerPanel.Visibility);
                    Assert.Equal(Visibility.Visible, win.LeftDataSourceManageBtn.Visibility);
                    win.SetDesignMode(false);
                    Assert.Equal(Visibility.Collapsed, win.DesignerPanel.Visibility);

                    var initialFieldCount = win.CurrentLoaded!.Template.Fields.Count;
                    var mutated = new List<TemplateField>(win.CurrentLoaded.Template.Fields)
                    {
                        new TemplateField { Id = "f_illegal", DisplayName = "非法新增", SourceType = FieldSourceType.ManualInput }
                    };

                    // Daily mode blocks field definition mutation and element binding mutation
                    Assert.False(win.ApplyFieldDefinitionsForTest(mutated));
                    Assert.Equal(initialFieldCount, win.CurrentLoaded.Template.Fields.Count);

                    Assert.False(win.ApplyElementBindingViaInspectorForTest(0, ElementContentBindingMode.FixedText, fixedText: "TAMPERED"));
                    var firstText = (TextElement)win.CurrentLoaded.Template.Elements[0];
                    Assert.Equal(2, firstText.Segments.Count); // Original multi-segment untouched

                    // Enter Design Mode: designer panel visible, and applying geometry on multi-segment element preserves its segments
                    win.SetDesignMode(true);
                    Assert.Equal(Visibility.Visible, win.DesignerPanel.Visibility);
                    Assert.Equal(Visibility.Visible, win.LeftDataSourceManageBtn.Visibility);

                    Assert.True(win.ApplyElementBindingViaInspectorForTest(0, ElementContentBindingMode.MultiSegmentPreserved));
                    Assert.Equal(2, ((TextElement)win.CurrentLoaded.Template.Elements[0]).Segments.Count);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void LegacyTemplate_WithNullOrBlankDateTimeFormat_CanEditOtherFields_SaveReopenAndExpandWithDefaults()
        {
            var tempDir = CreateTempDir();
            try
            {
                var filePath = Path.Combine(tempDir, "legacy-blank-datetime.albl");
                var configPath = Path.Combine(tempDir, "config.json");
                var fixedClock = new FixedClock(new DateTime(2026, 12, 11, 14, 35, 9));

                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var cfg = new LocalAppConfigService(configPath);
                    var backend = CreateReadyBackend();

                    // Persist a valid legacy template whose CurrentDate has null format and CurrentTime has whitespace format
                    var legacy = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "LegacyBlankDateTime",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_pn",
                                    DisplayName = "PN",
                                    SourceType = FieldSourceType.ManualInput,
                                    IsRequired = false,
                                    SdkFieldName = "PN"
                                },
                                new TemplateField
                                {
                                    Id = "f_legacy_date",
                                    DisplayName = "旧日期",
                                    SourceType = FieldSourceType.CurrentDate,
                                    DateTimeFormat = null
                                },
                                new TemplateField
                                {
                                    Id = "f_legacy_time",
                                    DisplayName = "旧时间",
                                    SourceType = FieldSourceType.CurrentTime,
                                    DateTimeFormat = "   "
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement { Id = "el_pn", XMm = 4, YMm = 4, WidthMm = 40, HeightMm = 8, Segments = new List<DataSegment> { DataSegment.Field("f_pn") } },
                                new TextElement { Id = "el_date", XMm = 4, YMm = 14, WidthMm = 35, HeightMm = 8, Segments = new List<DataSegment> { DataSegment.Field("f_legacy_date") } },
                                new TextElement { Id = "el_time", XMm = 42, YMm = 14, WidthMm = 30, HeightMm = 8, Segments = new List<DataSegment> { DataSegment.Field("f_legacy_time") } }
                            }
                        }
                    };
                    repo.SaveTemplateAsync(filePath, legacy).GetAwaiter().GetResult();

                    // Load legacy template from real repository into MainWindow and enter design mode
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Test" },
                        clock: fixedClock,
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(win.OpenTemplateFileAsync(filePath).GetAwaiter().GetResult());
                    win.SetDesignMode(true);

                    // Open FieldManagementDialog, edit ONLY f_pn (index 0), do not touch legacy date/time fields
                    var dlg = new FieldManagementDialog(win.CurrentLoaded!.Template, fixedClock, suppressModalDialogs: true);
                    dlg.FieldListBox.SelectedIndex = 0;
                    dlg.DisplayNameBox.Text = "产品编号";
                    dlg.IsRequiredCheck.IsChecked = true;
                    dlg.FixedLengthBox.Text = "6";

                    // Apply must succeed without being blocked by legacy null/blank date/time formats
                    Assert.True(dlg.TryApplyForTest(), dlg.LastValidationMessage ?? "Expected legacy template apply to succeed.");
                    Assert.True(win.ApplyFieldDefinitionsForTest(dlg.ResultFields));

                    // Save and reopen via real repository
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

                    // Edited manual field persisted
                    var reopenedPn = reopenedTpl.Fields.Single(f => f.Id == "f_pn");
                    Assert.Equal("产品编号", reopenedPn.DisplayName);
                    Assert.True(reopenedPn.IsRequired);
                    Assert.Equal(6, reopenedPn.FixedLength);

                    // Legacy date/time references remain intact
                    Assert.Equal(1, FieldConfigurationService.GetFieldReferenceSummary(reopenedTpl, "f_legacy_date").TotalCount);
                    Assert.Equal(1, FieldConfigurationService.GetFieldReferenceSummary(reopenedTpl, "f_legacy_time").TotalCount);

                    // Validation before expand passes
                    var validator = new LabelValidator();
                    var valRes = validator.ValidateBeforeExpand(
                        reopenedTpl,
                        backend.QueryPrinterMedia("Zebra-Test"),
                        new Dictionary<string, string> { ["f_pn"] = "AB1234" });
                    Assert.True(valRes.IsValid);

                    // Expansion still outputs default formats (yyyyMMdd / HH:mm:ss) and preserves original behavior
                    var expander = new BatchDataExpander();
                    var plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.FixedContent,
                        FixedQuantity = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "AB1234" }
                    };
                    var expanded = expander.Expand(reopenedTpl, reopenedWin.CurrentLoaded.RuntimeState, plan, fixedClock).Single();

                    Assert.Equal("AB1234", expander.ResolveSegments(((TextElement)reopenedTpl.Elements[0]).Segments, expanded.FieldValues));
                    Assert.Equal("20261211", expander.ResolveSegments(((TextElement)reopenedTpl.Elements[1]).Segments, expanded.FieldValues));
                    Assert.Equal("14:35:09", expander.ResolveSegments(((TextElement)reopenedTpl.Elements[2]).Segments, expanded.FieldValues));
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
        private sealed class StubFontChecker : LabelCraft.Rendering.Fonts.IFontChecker
        {
            public bool IsFontInstalled(string fontFamily) => true;
            public IReadOnlyList<string> FindMissingFonts(LabelTemplate template) => Array.Empty<string>();
        }

        [Fact]
        public void TC_UI_19a_MainWindow_FieldManagerBtn_DisplaysDataSourceManagementCopyAndVisibilityByMode()
        {
            var tempDir = CreateTempDir();
            try
            {
                var configPath = Path.Combine(tempDir, "config.json");
                var fixedClock = new FixedClock(new DateTime(2026, 12, 15, 8, 30, 0));
                RunOnSta(() =>
                {
                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(configPath),
                        backend: CreateReadyBackend(),
                        installedPrintersProvider: () => new[] { "Zebra-Test" },
                        clock: fixedClock,
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.LoadDemoSampleTemplateForTest();

                    // TC-UI-19a: Top title bar removes duplicate FieldManagerBtn; left Data Sources panel provides the single management entry
                    Assert.Null(win.FindName("FieldManagerBtn"));
                    Assert.Equal("管理...", win.LeftDataSourceManageBtn.Content?.ToString());
                    Assert.Equal("管理共享数据源、日期/时间与流水号规则", win.LeftDataSourceManageBtn.ToolTip?.ToString());

                    FieldManagementDialog? capturedDialog = null;
                    int launchCount = 0;
                    const string updatedDisplayName = "料号（数据源更新）";
                    const string updatedSdkFieldName = "PN_UPDATED";
                    win.FieldManagementDialogLauncherForTest = dlg =>
                    {
                        launchCount++;
                        capturedDialog = dlg;
                        dlg.FieldListBox.SelectedIndex = 0;
                        dlg.DisplayNameBox.Text = updatedDisplayName;
                        dlg.SdkFieldNameBox.Text = updatedSdkFieldName;
                        Assert.True(dlg.TryApplyForTest(), dlg.LastValidationMessage ?? "Expected FieldManagementDialog apply to succeed.");
                        return true;
                    };

                    // Default startup is Design Mode (designer panel & left entry visible)
                    Assert.Equal(Visibility.Visible, win.DesignerPanel.Visibility);
                    Assert.Equal(Visibility.Visible, win.LeftDataSourceManageBtn.Visibility);

                    // Daily print mode hides designer panel and blocks opening the dialog even if ClickEvent is raised
                    win.SetDesignMode(false);
                    Assert.Equal(Visibility.Collapsed, win.DesignerPanel.Visibility);
                    win.LeftDataSourceManageBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    Assert.Equal(0, launchCount);
                    Assert.Null(capturedDialog);

                    // Design mode reveals designer panel and clicking left manage button launches FieldManagementDialog and writes back edits
                    win.SetDesignMode(true);
                    Assert.Equal(Visibility.Visible, win.DesignerPanel.Visibility);
                    Assert.Equal(Visibility.Visible, win.LeftDataSourceManageBtn.Visibility);
                    var expectedFieldCount = win.CurrentLoaded!.Template.Fields.Count;
                    var expectedDialogTitle = $"数据源 — {win.CurrentLoaded.Template.Name}";

                    win.LeftDataSourceManageBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

                    Assert.Equal(1, launchCount);
                    Assert.NotNull(capturedDialog);
                    Assert.Equal(expectedDialogTitle, capturedDialog!.Title);
                    Assert.Equal(expectedFieldCount, capturedDialog.WorkingFieldsCountForTest);
                    Assert.Equal(updatedDisplayName, win.CurrentLoaded.Template.Fields[0].DisplayName);
                    Assert.Equal(updatedSdkFieldName, win.CurrentLoaded.Template.Fields[0].SdkFieldName);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_DS_13_ElementPropertiesDialog_FixedLengthCompatHint_UsesDataSourceManagementCopy()
        {
            RunOnSta(() =>
            {
                var tpl = new LabelTemplate
                {
                    Name = "FixedLengthCompatHintCopyTest",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_lot",
                            DisplayName = "批次号",
                            SourceType = FieldSourceType.ManualInput,
                            FixedLength = 10
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "el_lot",
                            Name = "文本 1",
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 40,
                            HeightMm = 10,
                            Segments = new List<DataSegment> { DataSegment.Field("f_lot") }
                        }
                    }
                };

                var dlg = new ElementPropertiesDialog(
                    tpl,
                    elementIndex: 0,
                    fontChecker: new StubFontChecker(),
                    onBeforeMutate: () => { },
                    onMutated: () => { });

                Assert.True(dlg.SelectSegmentForTest(0));
                Assert.Equal(Visibility.Visible, dlg.SegFixedLengthCompatHintText.Visibility);
                Assert.Contains("来自旧模板或数据源管理", dlg.SegFixedLengthCompatHintText.Text);
                Assert.DoesNotContain("字段管理", dlg.SegFixedLengthCompatHintText.Text);
            });
        }

        [Fact]
        public void TC_UI_20_ElementPropertiesDialog_SyncFieldPanel_SerialSummary_UsesDataSourceManagementCopy()
        {
            RunOnSta(() =>
            {
                var tpl = new LabelTemplate
                {
                    Name = "SyncFieldPanelCopyTest",
                    Fields = new List<TemplateField>
                    {
                        new TemplateField
                        {
                            Id = "f_sn",
                            DisplayName = "流水号",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule
                            {
                                Prefix = "SN-",
                                DigitLength = 4,
                                Suffix = "",
                                InitialStart = 1
                            }
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "el_sn",
                            Name = "文本 1",
                            XMm = 2,
                            YMm = 2,
                            WidthMm = 40,
                            HeightMm = 10,
                            Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                        }
                    }
                };

                var dlg = new ElementPropertiesDialog(
                    tpl,
                    elementIndex: 0,
                    fontChecker: new StubFontChecker(),
                    onBeforeMutate: () => { },
                    onMutated: () => { });

                var syncFieldPanel = typeof(ElementPropertiesDialog).GetMethod(
                    "SyncFieldPanel",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.NotNull(syncFieldPanel);

                syncFieldPanel!.Invoke(dlg, new object?[] { ElementPropertiesDialog.KindSerial, "f_sn" });

                Assert.Equal(Visibility.Visible, dlg.SegSerialSummaryText.Visibility);
                Assert.Contains("请在主界面「数据源管理」中修改。", dlg.SegSerialSummaryText.Text);
                Assert.DoesNotContain("字段管理", dlg.SegSerialSummaryText.Text);
            });
        }
    }
}
