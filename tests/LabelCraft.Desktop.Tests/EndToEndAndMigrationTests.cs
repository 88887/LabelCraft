using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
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
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class EndToEndAndMigrationTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeDiagnosticLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? ex = null) { }
        }

        private sealed class ControllableBackend : IPrintBackend
        {
            public string BackendName => "ControllableE2EBackend";
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, PrinterStatusInfo> StatusByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<List<PrintRow>> SubmittedJobs { get; } = new();
            public bool RejectNextSubmit { get; set; }

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
                => MediaByPrinter.TryGetValue(printerName, out var m)
                    ? m
                    : new PrinterMediaInfo { PrinterName = printerName ?? string.Empty, IsAvailable = false, PaperSizeAvailable = false };

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
                => StatusByPrinter.TryGetValue(printerName, out var s)
                    ? s
                    : new PrinterStatusInfo { PrinterName = printerName ?? string.Empty, IsOnline = false, HasError = true, StatusText = "离线" };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                if (RejectNextSubmit)
                {
                    RejectNextSubmit = false;
                    return Task.FromResult(new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                        ErrorMessage = "Spooler rejected print job."
                    });
                }

                SubmittedJobs.Add(job.Rows.ToList());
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
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T43_E2E_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string ComputeSha256(string path)
        {
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(File.ReadAllBytes(path)));
        }

        private static T RequireControl<T>(FrameworkElement root, string name) where T : FrameworkElement
        {
            var ctrl = root.FindName(name) as T;
            Assert.NotNull(ctrl);
            return ctrl!;
        }

        private sealed class RecordingLockProvider : ITemplateLockProvider
        {
            private readonly ITemplateLockProvider _inner = new CrossProcessTemplateLockProvider();
            public List<string> AcquiredPaths { get; } = new();

            public Task<IDisposable> AcquireAsync(string templateFilePath, TimeSpan timeout, CancellationToken ct = default)
            {
                AcquiredPaths.Add(templateFilePath);
                return _inner.AcquireAsync(templateFilePath, timeout, ct);
            }
        }

        [Fact]
        public void TC_UI_22_MigrationWizard_ReadOnlySource_FlagsRisks_RequiresConfirmation_AcquiresLock_AndGeneratesValidDraft()
        {
            var dir = CreateTempDir();
            try
            {
                // Prepare a realistic BTXML probe response copy with VBScript + MultiSegment objects
                var btxmlPath = Path.Combine(dir, "Y00001_33_copy.xml");
                var btxml = @"<?xml version=""1.0"" encoding=""utf-8""?>
<Response>
  <Command>
    <FormatSetup>
      <Object Name=""Text_PN"" Type=""Text"">
        <SubString Type=""Embedded"" Sharename=""PN""><Value>PN-001</Value></SubString>
      </Object>
      <Object Name=""Barcode_Main"" Type=""Barcode"" Subtype=""Code 128"">
        <SubString Type=""Embedded"" Sharename=""PN""><Value>PN-001</Value></SubString>
        <SubString Type=""Visual Basic Script""><Value>-VBS-</Value></SubString>
        <SubString Type=""Label Object String""><Value>0001</Value></SubString>
      </Object>
    </FormatSetup>
  </Command>
</Response>";
                File.WriteAllText(btxmlPath, btxml, Encoding.UTF8);
                var btxmlHashBefore = ComputeSha256(btxmlPath);

                // Also prepare a binary .btw copy (without BarTender 2016 installed)
                var btwCopyPath = Path.Combine(dir, "M00001_15_copy.btw");
                File.WriteAllBytes(btwCopyPath, new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1 });
                var btwHashBefore = ComputeSha256(btwCopyPath);

                var draftOutPath = Path.Combine(dir, "Y00001_33_draft.albl");

                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var lockProvider = new RecordingLockProvider();
                    var backend = new ControllableBackend();
                    backend.MediaByPrinter["Zebra"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra", IsAvailable = true, DpiX = 203, DpiY = 203,
                        PaperSizeAvailable = true, PaperWidthMm = 80, PaperHeightMm = 50
                    };
                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg.json")),
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra" },
                        lockProvider: lockProvider,
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    // Daily mode hides MigrationWizardBtn
                    Assert.Equal(Visibility.Visible, RequireControl<Button>(window, "MigrationWizardBtn").Visibility);
                    window.SetDesignMode(false);
                    Assert.Equal(Visibility.Collapsed, RequireControl<Button>(window, "MigrationWizardBtn").Visibility);
                    window.SetDesignMode(true);
                    Assert.True(window.IsDesignModeForTest);
                    Assert.Equal(Visibility.Visible, RequireControl<Button>(window, "MigrationWizardBtn").Visibility);

                    var dlg = window.CreateMigrationWizardDialogForTest();
                    var saveBesideCheck = RequireControl<CheckBox>(dlg, "SaveBesideSourceCheck");
                    var includeSerialCheck = RequireControl<CheckBox>(dlg, "IncludeSerialCheck");

                    // 1) Binary .btw without BarTender explicitly flags BinaryBtwRequiresBarTender & leaves file untouched
                    Assert.True(dlg.LoadAndAnalyzeSourceForTest(btwCopyPath));
                    Assert.Contains(dlg.CurrentReport!.DraftResult.Risks, r => r.RiskType == "BinaryBtwRequiresBarTender");
                    Assert.Equal(btwHashBefore, ComputeSha256(btwCopyPath));

                    // 2) Analyze BTXML copy -> lists extracted data sources/objects, flags VBScript & MultiSegment
                    Assert.True(dlg.LoadAndAnalyzeSourceForTest(btxmlPath));
                    Assert.Equal(1, dlg.CurrentReport!.DraftResult.TextObjectCount);
                    Assert.Equal(1, dlg.CurrentReport.DraftResult.BarcodeObjectCount);
                    Assert.Contains("PN", dlg.CurrentReport.DraftResult.ExtractedNamedDataSources);
                    var extractedList = RequireControl<ListBox>(dlg, "ExtractedItemsListBox").Items.Cast<string>().ToList();
                    Assert.Contains(extractedList, s => s.Contains("PN", StringComparison.Ordinal));
                    Assert.Contains(extractedList, s => s.Contains("Text", StringComparison.Ordinal));
                    Assert.Contains(extractedList, s => s.Contains("Barcode", StringComparison.Ordinal));
                    Assert.Contains(dlg.CurrentReport.DraftResult.Risks, r => r.RiskType == "VBScript");
                    Assert.Contains(dlg.CurrentReport.DraftResult.Risks, r => r.RiskType == "MultiSegment");

                    // 3) Without checking SaveBesideSourceCheck: directly builds draft in memory (no confirmation checkbox required) and opens in editor
                    saveBesideCheck.IsChecked = false;
                    includeSerialCheck.IsChecked = false;
                    Assert.True(dlg.CompleteMigrationToEditorForTestAsync().GetAwaiter().GetResult());
                    Assert.Null(dlg.GeneratedOutputPath);
                    Assert.NotNull(dlg.GeneratedDraft);
                    window.OpenMigratedDraftInNewTabForTest(dlg.GeneratedDraft!);
                    Assert.Equal(2, window.CurrentTemplateForTest!.Elements.Count);
                    Assert.Contains(window.CurrentTemplateForTest.Fields, f => string.Equals(f.DisplayName, "PN", StringComparison.OrdinalIgnoreCase));

                    // 4) Checking SaveBesideSourceCheck auto-saves a new .albl file beside the source file without touching the source
                    saveBesideCheck.IsChecked = true;
                    Assert.True(dlg.CompleteMigrationToEditorForTestAsync().GetAwaiter().GetResult());
                    Assert.False(string.IsNullOrWhiteSpace(dlg.GeneratedOutputPath));
                    Assert.Equal(dir, Path.GetDirectoryName(dlg.GeneratedOutputPath));
                    Assert.True(File.Exists(dlg.GeneratedOutputPath));
                    Assert.Equal(btxmlHashBefore, ComputeSha256(btxmlPath));

                    // 5) Invalid dimensions, digits, and serial start overflow MUST still be rejected
                    includeSerialCheck.IsChecked = true;
                    RequireControl<TextBox>(dlg, "WidthBox").Text = "-5";
                    Assert.False(dlg.TryGenerateAndSaveDraftForTestAsync(draftOutPath).GetAwaiter().GetResult());
                    Assert.False(File.Exists(draftOutPath));

                    RequireControl<TextBox>(dlg, "WidthBox").Text = "75";
                    RequireControl<TextBox>(dlg, "SerialDigitsBox").Text = "19";
                    Assert.False(dlg.TryGenerateAndSaveDraftForTestAsync(draftOutPath).GetAwaiter().GetResult());
                    Assert.False(File.Exists(draftOutPath));

                    RequireControl<TextBox>(dlg, "SerialDigitsBox").Text = "4";
                    RequireControl<TextBox>(dlg, "SerialStartBox").Text = "10000";
                    Assert.False(dlg.TryGenerateAndSaveDraftForTestAsync(draftOutPath).GetAwaiter().GetResult());
                    Assert.False(File.Exists(draftOutPath));

                    // 6) Overwriting source path is forbidden
                    RequireControl<TextBox>(dlg, "SerialStartBox").Text = "500";
                    Assert.False(dlg.TryGenerateAndSaveDraftForTestAsync(btxmlPath).GetAwaiter().GetResult());
                    Assert.Equal(btxmlHashBefore, ComputeSha256(btxmlPath));

                    // 7) Explicit save acquires cross-process lock, saves to new .albl path, and reopens with full fields & elements
                    RequireControl<TextBox>(dlg, "HeightBox").Text = "45";
                    Assert.True(dlg.TryGenerateAndSaveDraftForTestAsync(draftOutPath).GetAwaiter().GetResult());
                    Assert.True(File.Exists(draftOutPath));
                    Assert.Contains(lockProvider.AcquiredPaths, p => string.Equals(p, draftOutPath, StringComparison.OrdinalIgnoreCase));
                    Assert.Equal(btxmlHashBefore, ComputeSha256(btxmlPath)); // Source untouched

                    Assert.True(window.OpenTemplateFileAsync(draftOutPath).GetAwaiter().GetResult());
                    var opened = window.CurrentTemplateForTest!;
                    Assert.Equal(75, opened.Page.LabelWidthMm, 4);
                    Assert.Equal(45, opened.Page.LabelHeightMm, 4);
                    Assert.Contains(opened.Fields, f => string.Equals(f.DisplayName, "PN", StringComparison.OrdinalIgnoreCase));
                    Assert.Equal(2, opened.Elements.Count);
                    Assert.Contains(opened.Elements, e => e is TextElement);
                    Assert.Contains(opened.Elements, e => e is BarcodeElement);
                    var snField = opened.Fields.FirstOrDefault(f => f.SourceType == FieldSourceType.SerialNumber);
                    Assert.NotNull(snField);
                    Assert.Equal(500, snField!.SerialRule!.InitialStart);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task TC_E2E_01_02_AutomatedMockQueue_NormalAndExceptionCrossModuleLoop()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var tplPath = Path.Combine(dir, "e2e_2col.albl");
                var initial = new LoadedTemplate
                {
                    Manifest = new TemplateManifest(),
                    Template = new LabelTemplate
                    {
                        Name = "E2E_2Col",
                        Page = new PageSetup { LabelWidthMm = 40, LabelHeightMm = 30, Columns = 2, ColumnGapMm = 2 },
                        CalibrationOffset = new PrintOffset { OffsetXMm = 0.5, OffsetYMm = -0.5 },
                        Fields = new List<TemplateField>
                        {
                            new TemplateField { Id = "f_pn", DisplayName = "PN", SourceType = FieldSourceType.ManualInput, IsRequired = true, FixedLength = 5 },
                            new TemplateField { Id = "f_sn", DisplayName = "SN", SourceType = FieldSourceType.SerialNumber, SerialRule = new SerialRule { Prefix = "SN", DigitLength = 4, InitialStart = 1 } }
                        },
                        Elements = new List<LabelElement>
                        {
                            new TextElement { Id = "el_t", XMm = 2, YMm = 3, WidthMm = 36, HeightMm = 8, FontFamily = "Arial", FontSizePt = 9, Segments = new() { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") } }
                        }
                    },
                    RuntimeState = new TemplateRuntimeState()
                };
                initial.RuntimeState.LastManualValues["f_pn"] = "PN001";
                await repo.SaveTemplateAsync(tplPath, initial, ct: TestContext.Current.CancellationToken);

                RunOnSta(() =>
                {
                    var backend = new ControllableBackend();
                    backend.MediaByPrinter["Zebra-E2E"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-E2E", IsAvailable = true, DpiX = 203, DpiY = 203,
                        PaperSizeAvailable = true, PaperWidthMm = 82, PaperHeightMm = 30
                    };
                    backend.StatusByPrinter["Zebra-E2E"] = new PrinterStatusInfo { PrinterName = "Zebra-E2E", IsOnline = true, StatusText = "就绪" };

                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg_e2e.json")),
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-E2E" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
                    RequireControl<RadioButton>(window, "ModeSerialRadio").IsChecked = true;
                    RequireControl<TextBox>(window, "SerialStartBox").Text = "1";
                    RequireControl<TextBox>(window, "SerialCountBox").Text = "2";
                    RequireControl<TextBox>(window, "CopiesPerSerialBox").Text = "3";

                    // TC-E2E-01: Preview does not advance progress, then submit 2 serials x 3 copies across 2 columns
                    var hashBefore = ComputeSha256(tplPath);
                    var previewResult = window.LastMultiColumnPreview!;
                    Assert.Equal(6, previewResult.TotalLabels);
                    Assert.Equal(3, previewResult.TotalRows);
                    Assert.Equal(hashBefore, ComputeSha256(tplPath));

                    var normalRes = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(normalRes!.Submitted);
                    Assert.Single(backend.SubmittedJobs);
                    Assert.Equal(3, backend.SubmittedJobs[0].Count);
                    Assert.Equal("SN0001", backend.SubmittedJobs[0][0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal("SN0001", backend.SubmittedJobs[0][0].Slots[1]!.FieldValues["f_sn"]);
                    Assert.Equal("SN0001", backend.SubmittedJobs[0][1].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal("SN0002", backend.SubmittedJobs[0][1].Slots[1]!.FieldValues["f_sn"]);
                    Assert.Equal(2, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // TC-E2E-02 (1): Unavailable printer blocks submission, queue unchanged, progress stays 2
                    backend.MediaByPrinter["Zebra-E2E"].IsAvailable = false;
                    var unavailableHash = ComputeSha256(tplPath);
                    var unavailableRes = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(unavailableRes!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.PrinterInvalid, unavailableRes.ErrorCode);
                    Assert.Single(backend.SubmittedJobs);
                    Assert.Equal(unavailableHash, ComputeSha256(tplPath));

                    // Restore printer, then TC-E2E-02 (2): Spooler rejects AFTER persistence -> progress advances to 4 and does NOT roll back
                    backend.MediaByPrinter["Zebra-E2E"].IsAvailable = true;
                    backend.RejectNextSubmit = true;
                    var rejectRes = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.False(rejectRes!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SpoolerSubmitFailed, rejectRes.ErrorCode);
                    Assert.DoesNotContain(dir, rejectRes.ErrorMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    Assert.Equal(4, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void RealBtwSample_Y00486_61_ReadOnlyImport_ExtractsFieldsObjectsDimensions_AndPreservesSourceSha256()
        {
            var samplePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "docs", "reference", "samples", "Y00486_61.btw"));
            var sdkInstalled = File.Exists(@"C:\Program Files\Seagull\BarTender Suite\SDK\Assemblies\Seagull.BarTender.Print.dll")
                || File.Exists(@"C:\Program Files (x86)\Seagull\BarTender Suite\SDK\Assemblies\Seagull.BarTender.Print.dll");
            if (!File.Exists(samplePath) || !sdkInstalled)
            {
                return;
            }

            var shaBefore = ComputeSha256(samplePath);
            var report = MigrationWizardService.AnalyzeSourceReadOnly(samplePath);
            var shaAfter = ComputeSha256(samplePath);

            // Original .btw file MUST remain byte-for-byte untouched
            Assert.Equal(shaBefore, shaAfter);
            Assert.Equal(shaBefore, report.SourceSha256);

            // Real extraction from Y00486_61.btw via local BarTender 2016 SDK
            Assert.True(report.DraftResult.ExtractedNamedDataSources.Count >= 10,
                $"Expected >=10 named data sources from Y00486_61.btw, got {report.DraftResult.ExtractedNamedDataSources.Count}.");
            Assert.True(report.DraftResult.DraftTemplate.Template.Elements.Count > 0,
                "Expected non-empty extracted text/barcode elements from Y00486_61.btw.");
            Assert.InRange(report.DraftResult.DraftTemplate.Template.Page.LabelWidthMm, 79.0, 81.0);
            Assert.InRange(report.DraftResult.DraftTemplate.Template.Page.LabelHeightMm, 49.0, 51.0);
            Assert.NotEmpty(report.DraftResult.DraftTemplate.RuntimeState.LastManualValues);

            // Build confirmed draft & verify non-blank render
            var build = MigrationWizardService.BuildConfirmedDraft(report, new MigrationDraftConfirmation
            {
                TemplateName = "Y00486_61",
                LabelWidthMm = report.DraftResult.DraftTemplate.Template.Page.LabelWidthMm,
                LabelHeightMm = report.DraftResult.DraftTemplate.Template.Page.LabelHeightMm,
                IncludeSerialField = true,
                SerialFieldName = "SEQ",
                SerialPrefix = "",
                SerialDigitLength = 5,
                ConfirmedFirstSerialStart = 2616,
                RisksAndSerialConfirmedByOperator = true
            });
            Assert.True(build.IsValid, build.ErrorMessage);
            Assert.NotNull(build.Draft);
            Assert.True(build.Draft!.Template.Elements.Count > 0);
            Assert.NotEmpty(build.Draft.RuntimeState.LastManualValues);
        }

        [Fact]
        public void MigrationWizardDialog_ShowsBlankTemplateWarningWhenFallbackUnparsedBtwLoaded()
        {
            var dir = CreateTempDir();
            try
            {
                var fakeBtw = Path.Combine(dir, "unparsed_sample.btw");
                File.WriteAllBytes(fakeBtw, Encoding.ASCII.GetBytes("NOT_A_VALID_BARTENDER_BINARY"));

                RunOnSta(() =>
                {
                    var repo = new AlblTemplateRepository();
                    var locks = new CrossProcessTemplateLockProvider();
                    var dlg = new MigrationWizardDialog(repo, locks, suppressModalDialogs: true);
                    var ok = dlg.LoadAndAnalyzeSourceForTest(fakeBtw);
                    Assert.True(ok);

                    var warningBanner = RequireControl<Border>(dlg, "WarningBanner");
                    var loadingBanner = RequireControl<Border>(dlg, "LoadingBanner");
                    Assert.Equal(Visibility.Visible, warningBanner.Visibility);
                    Assert.Equal(Visibility.Collapsed, loadingBanner.Visibility);
                    Assert.Contains("空白模板", dlg.LastWarningMessage);
                });
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }
    }
}
