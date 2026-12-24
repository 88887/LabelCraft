using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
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
    public sealed class ValidationAlertAndGuidanceTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class FakeDiagnosticLogger : IDiagnosticLogger
        {
            public List<(string Category, string Code, string Message, Exception? Ex)> Errors { get; } = new();
            public List<(string Category, string Message)> Infos { get; } = new();

            public void LogInfo(string category, string message) => Infos.Add((category, message));

            public void LogError(string category, string errorCode, string message, Exception? exception = null)
                => Errors.Add((category, errorCode, message, exception));
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            private readonly object _sync = new();
            public string BackendName => "FakeValidationTestBackend";
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, PrinterStatusInfo> StatusByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<PrintJobContext> SubmittedJobs { get; } = new();
            public Func<PrintJobContext, PrintSubmitResult>? SubmitHandler { get; set; }

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                if (!string.IsNullOrWhiteSpace(printerName) && MediaByPrinter.TryGetValue(printerName, out var media))
                {
                    return media;
                }

                return new PrinterMediaInfo
                {
                    PrinterName = printerName ?? string.Empty,
                    IsAvailable = false,
                    PaperSizeAvailable = false
                };
            }

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
            {
                if (!string.IsNullOrWhiteSpace(printerName) && StatusByPrinter.TryGetValue(printerName, out var status))
                {
                    return status;
                }

                return new PrinterStatusInfo
                {
                    PrinterName = printerName ?? string.Empty,
                    IsOnline = false,
                    HasError = true,
                    StatusText = "打印机不存在或不可用"
                };
            }

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                lock (_sync)
                {
                    SubmittedJobs.Add(job);
                }

                if (SubmitHandler != null)
                {
                    return Task.FromResult(SubmitHandler(job));
                }

                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        private sealed class WriteFailingRepository : ILabelTemplateRepository
        {
            private readonly ILabelTemplateRepository _inner;
            public bool FailRuntimeWrite { get; set; }
            public Exception? RuntimeWriteException { get; set; }

            public WriteFailingRepository(ILabelTemplateRepository inner) => _inner = inner;

            public Task<LoadedTemplate> LoadAsync(string filePath, CancellationToken ct = default)
                => _inner.LoadAsync(filePath, ct);

            public Task SaveTemplateAsync(string filePath, LoadedTemplate template, byte[]? previewPng = null, CancellationToken ct = default)
                => _inner.SaveTemplateAsync(filePath, template, previewPng, ct);

            public Task SaveRuntimeStateAtomicAsync(string filePath, TemplateRuntimeState state, CancellationToken ct = default)
            {
                if (FailRuntimeWrite)
                {
                    throw RuntimeWriteException ?? new LabelCraftException(
                        LabelCraftErrorCode.SerialStateWriteFailed,
                        @"无法写入共享路径 \\fileserver01\secret\lineA\tpl.albl\r\n   at LabelCraft.Core.Storage.AlblTemplateRepository.WriteArchiveAtomic()");
                }

                return _inner.SaveRuntimeStateAtomicAsync(filePath, state, ct);
            }
        }

        private static void RunOnStaDispatcher(Func<Task> asyncAction)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var frame = new DispatcherFrame();

                async void Run()
                {
                    try
                    {
                        await asyncAction();
                    }
                    catch (Exception ex)
                    {
                        captured = ex;
                    }
                    finally
                    {
                        frame.Continue = false;
                    }
                }

                dispatcher.BeginInvoke(new Action(Run));
                Dispatcher.PushFrame(frame);
                dispatcher.InvokeShutdown();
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
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp_t23rc2_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void SafeDeleteDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir))
                {
                    foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    {
                        var attrs = File.GetAttributes(file);
                        if ((attrs & FileAttributes.ReadOnly) != 0)
                        {
                            File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                        }
                    }
                    Directory.Delete(dir, true);
                }
            }
            catch
            {
                // Best-effort temp cleanup.
            }
        }

        private static string ComputeSha256(string path)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        private static void AssertNoSensitivePathOrStackLeak(params string?[] texts)
        {
            foreach (var text in texts)
            {
                if (string.IsNullOrEmpty(text)) continue;
                Assert.DoesNotContain(@"C:\", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(@"D:\", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(@"\\", text, StringComparison.Ordinal);
                Assert.DoesNotContain("   at ", text, StringComparison.Ordinal);
                Assert.DoesNotContain("Exception:", text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("StackTrace", text, StringComparison.OrdinalIgnoreCase);
            }
        }

        [Fact]
        public void TC_UI_21_TC_VAL_04_05_FieldAndBarcodeRuleErrors_LocateTarget_BlockQueue_AndSucceedAfterFix()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(tempDir, "field_barcode_val.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "FieldBarcodeVal",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField { Id = "f_pn", DisplayName = "产品编号 (PN)", SourceType = FieldSourceType.ManualInput, IsRequired = true },
                                new TemplateField { Id = "f_lot", DisplayName = "批次号 (LOTNO)", SourceType = FieldSourceType.ManualInput, FixedLength = 8 },
                                new TemplateField { Id = "f_ean", DisplayName = "EAN商品码", SourceType = FieldSourceType.ManualInput, IsRequired = true }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_pn_text",
                                    XMm = 4, YMm = 4, WidthMm = 72, HeightMm = 10,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_pn") }
                                },
                                new BarcodeElement
                                {
                                    Id = "el_code128",
                                    XMm = 4, YMm = 15, WidthMm = 72, HeightMm = 14,
                                    Symbology = BarcodeSymbology.Code128,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_pn") }
                                },
                                new BarcodeElement
                                {
                                    Id = "el_ean13",
                                    XMm = 4, YMm = 31, WidthMm = 72, HeightMm = 15,
                                    Symbology = BarcodeSymbology.Ean13,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_ean") }
                                }
                            }
                        }
                    };
                    await repo.SaveTemplateAsync(tplPath, loaded);
                    var originalHash = ComputeSha256(tplPath);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-Valid"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-Valid",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-Valid"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-Valid",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var logger = new FakeDiagnosticLogger();
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Valid" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 11, 0, 0)),
                        logger: logger,
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeFixedRadio.IsChecked = true;
                    win.FixedQtyBox.Text = "1";

                    // 1. Required PN empty + LOTNO length 7 (must be 8)
                    win.GetManualInputBox("f_pn")!.Text = string.Empty;
                    win.GetManualInputBox("f_lot")!.Text = "1234567";
                    win.GetManualInputBox("f_ean")!.Text = "6901234567892";

                    var r1 = await win.ExecutePrintAsync();
                    Assert.NotNull(r1);
                    Assert.False(r1!.Submitted);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));
                    Assert.NotNull(win.LastValidationSummary);
                    Assert.Contains(win.LastValidationSummary!.Cards, c =>
                        c.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty &&
                        c.TargetFieldId == "f_pn" &&
                        c.LocationText.Contains("产品编号 (PN)", StringComparison.Ordinal) &&
                        c.ActionKind == ValidationAlertActionKind.LocateInput);
                    Assert.Contains(win.LastValidationSummary.Cards, c =>
                        c.ErrorCode == LabelCraftErrorCode.FieldLengthMismatch &&
                        c.TargetFieldId == "f_lot" &&
                        c.LocationText.Contains("批次号 (LOTNO)", StringComparison.Ordinal));

                    // Locate action resolves the exact manual input TextBox
                    var pnCard = win.LastValidationSummary.Cards.First(c => c.ErrorCode == LabelCraftErrorCode.FieldRequiredEmpty);
                    var locatedPn = win.LocateValidationTargetForTest(pnCard);
                    Assert.Same(win.GetManualInputBox("f_pn"), locatedPn);

                    // 2. TC-VAL-05: PN with '#' is valid for Code128, but EAN-13 with 'A#123' must be rejected with element & field location
                    win.GetManualInputBox("f_pn")!.Text = "A#123";
                    win.GetManualInputBox("f_lot")!.Text = "12345678";
                    win.GetManualInputBox("f_ean")!.Text = "A#123";

                    var r2 = await win.ExecutePrintAsync();
                    Assert.NotNull(r2);
                    Assert.False(r2!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.BarcodeDataInvalid, r2.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.NotNull(win.LastValidationSummary);
                    var eanCard = Assert.Single(win.LastValidationSummary!.Cards);
                    Assert.Equal("el_ean13", eanCard.TargetElementId);
                    Assert.Equal("f_ean", eanCard.TargetFieldId);
                    Assert.Contains("EAN商品码", eanCard.LocationText, StringComparison.Ordinal);
                    Assert.Same(win.GetManualInputBox("f_ean"), win.LocateValidationTargetForTest(eanCard));

                    // 3. Fix EAN-13 value -> re-validate & print succeeds
                    win.GetManualInputBox("f_ean")!.Text = "6901234567892";
                    var r3 = await win.ExecutePrintAsync();
                    Assert.NotNull(r3);
                    Assert.True(r3!.Submitted);
                    Assert.Single(backend.SubmittedJobs);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_21_TC_VAL_01_02_03_MissingFont_InvalidPrinter_PaperUnavailableAndMismatch_BlockAndRecover()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var repo = new AlblTemplateRepository();
                    var missingFontPath = Path.Combine(tempDir, "missing_font.albl");
                    var missingFontTpl = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "MissingFontTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 2, ColumnGapMm = 2 },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_missing_font",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "NonExistentFont_XYZ_999",
                                    FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Fixed("HELLO") }
                                }
                            }
                        }
                    };
                    await repo.SaveTemplateAsync(missingFontPath, missingFontTpl);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Printer-NoPaper"] = new PrinterMediaInfo
                    {
                        PrinterName = "Printer-NoPaper",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = false
                    };
                    backend.MediaByPrinter["Printer-WrongPaper"] = new PrinterMediaInfo
                    {
                        PrinterName = "Printer-WrongPaper",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 100,
                        PaperHeightMm = 60
                    };
                    backend.MediaByPrinter["Printer-Match"] = new PrinterMediaInfo
                    {
                        PrinterName = "Printer-Match",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 162,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Printer-Match"] = new PrinterStatusInfo
                    {
                        PrinterName = "Printer-Match",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var prefInvocations = new List<string>();
                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Printer-Offline", "Printer-NoPaper", "Printer-WrongPaper", "Printer-Match" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 11, 10, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true,
                        openPrinterPreferencesAction: p => prefInvocations.Add(p));
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    // TC-VAL-01: Opening template with missing font warns immediately on open
                    Assert.True(await win.OpenTemplateFileAsync(missingFontPath));
                    Assert.Contains("NonExistentFont_XYZ_999", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.Contains(win.LastValidationIssues, i => i.ErrorCode == LabelCraftErrorCode.FontMissing);

                    // Printing with missing font + unavailable printer blocks both and submits 0 jobs
                    win.ModeFixedRadio.IsChecked = true;
                    win.FixedQtyBox.Text = "1";
                    win.PrinterCombo.SelectedItem = "Printer-Offline";
                    var rFont = await win.ExecutePrintAsync();
                    Assert.NotNull(rFont);
                    Assert.False(rFont!.Submitted);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Contains(win.LastValidationSummary!.Cards, c =>
                        c.ErrorCode == LabelCraftErrorCode.FontMissing &&
                        c.ActionKind == ValidationAlertActionKind.ShowFontGuide);
                    Assert.Contains(win.LastValidationSummary.Cards, c =>
                        c.ErrorCode == LabelCraftErrorCode.PrinterInvalid &&
                        c.ActionKind == ValidationAlertActionKind.OpenPrinterPreferences);

                    // Now open a valid-font template (162x50mm row) and test PaperSizeUnavailable & PaperSizeMismatch
                    var validFontPath = Path.Combine(tempDir, "valid_font.albl");
                    missingFontTpl.Template.Elements.OfType<TextElement>().First().FontFamily = "Arial";
                    await repo.SaveTemplateAsync(validFontPath, missingFontTpl);
                    Assert.True(await win.OpenTemplateFileAsync(validFontPath));

                    // Paper size unavailable -> non-blocking warning in status bar, print succeeds (per 2026-12-11 Scheme B)
                    win.PrinterCombo.SelectedItem = "Printer-NoPaper";
                    Assert.Contains("无法获取", win.PrinterStatusTextForTest);
                    var rNoPaper = await win.ExecutePrintAsync();
                    Assert.NotNull(rNoPaper);
                    Assert.True(rNoPaper!.Submitted);
                    Assert.Single(backend.SubmittedJobs);

                    // Paper size mismatch -> non-blocking warning in status bar, print succeeds
                    win.PrinterCombo.SelectedItem = "Printer-WrongPaper";
                    Assert.Contains("超出驱动纸张", win.PrinterStatusTextForTest);
                    var rMismatch = await win.ExecutePrintAsync();
                    Assert.NotNull(rMismatch);
                    Assert.True(rMismatch!.Submitted);
                    Assert.Equal(2, backend.SubmittedJobs.Count);

                    // Switch to matching printer and retry -> succeeds
                    win.PrinterCombo.SelectedItem = "Printer-Match";
                    var rOk = await win.ExecutePrintAsync();
                    Assert.NotNull(rOk);
                    Assert.True(rOk!.Submitted);
                    Assert.Equal(3, backend.SubmittedJobs.Count);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_21_TC_VAL_06_07_08_TextOverflowAndBarcodeClarity_BlockWithElementLocation_AndPassWhenFixed()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(tempDir, "overflow_clarity.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "OverflowClarity",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField { Id = "f_desc", DisplayName = "产品描述", SourceType = FieldSourceType.ManualInput, IsRequired = true },
                                new TemplateField { Id = "f_code", DisplayName = "条码内容", SourceType = FieldSourceType.ManualInput, IsRequired = true }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_wrap_text",
                                    XMm = 4, YMm = 4, WidthMm = 30, HeightMm = 10,
                                    FontFamily = "Arial", FontSizePt = 10, WordWrap = true,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_desc") }
                                },
                                new BarcodeElement
                                {
                                    Id = "el_narrow_bc",
                                    XMm = 4, YMm = 20, WidthMm = 15, HeightMm = 15,
                                    Symbology = BarcodeSymbology.Code128,
                                    ShowHumanReadableText = false,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_code") }
                                }
                            }
                        }
                    };
                    await repo.SaveTemplateAsync(tplPath, loaded);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-203"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-203",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-203"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-203",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-203" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 11, 20, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeFixedRadio.IsChecked = true;
                    win.FixedQtyBox.Text = "1";

                    // 1. TC-VAL-07: Word-wrap overflow on 30x10mm box
                    win.GetManualInputBox("f_desc")!.Text = "这是一段非常非常长的产品描述文字，自动换行后会明显超过十毫米文本框高度限制导致溢出拦截。";
                    win.GetManualInputBox("f_code")!.Text = "1234";
                    var rOverflow = await win.ExecutePrintAsync();
                    Assert.NotNull(rOverflow);
                    Assert.False(rOverflow!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.TextOverflow, rOverflow.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    var overflowCard = Assert.Single(win.LastValidationSummary!.Cards);
                    Assert.Equal("el_wrap_text", overflowCard.TargetElementId);
                    Assert.Equal("f_desc", overflowCard.TargetFieldId);
                    Assert.Contains("产品描述", overflowCard.LocationText, StringComparison.Ordinal);

                    // 2. TC-VAL-06: Short text passes overflow (TC-VAL-08), but 40-char Code128 in 15mm @ 203dpi fails clarity
                    win.GetManualInputBox("f_desc")!.Text = "短描述文本";
                    win.GetManualInputBox("f_code")!.Text = new string('A', 40);
                    var rClarity = await win.ExecutePrintAsync();
                    Assert.NotNull(rClarity);
                    Assert.False(rClarity!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.BarcodeTooSmall, rClarity.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    var clarityCard = Assert.Single(win.LastValidationSummary!.Cards);
                    Assert.Equal("el_narrow_bc", clarityCard.TargetElementId);
                    Assert.Equal("f_code", clarityCard.TargetFieldId);
                    Assert.Contains("条码内容", clarityCard.LocationText, StringComparison.Ordinal);

                    // 3. Short barcode content -> passes both overflow & clarity
                    win.GetManualInputBox("f_code")!.Text = "1234";
                    var rPass = await win.ExecutePrintAsync();
                    Assert.NotNull(rPass);
                    Assert.True(rPass!.Submitted);
                    Assert.Single(backend.SubmittedJobs);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_21_TC_FILE_04_05_ReadOnlyAndWriteFailure_BlockQueue_PreserveHash_RecheckAndRetrySucceeds()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var realRepo = new AlblTemplateRepository();
                    var failingRepo = new WriteFailingRepository(realRepo);
                    var tplPath = Path.Combine(tempDir, "readonly_serial.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "ReadOnlySerial",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "流水号",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "S-", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_sn",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 10,
                        RulePrefixSnapshot = "S-",
                        RuleDigitLengthSnapshot = 4
                    };
                    await realRepo.SaveTemplateAsync(tplPath, loaded);
                    var originalHash = ComputeSha256(tplPath);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-RW"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-RW",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-RW"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-RW",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var win = new MainWindow(
                        repository: failingRepo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-RW" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 11, 30, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeSerialRadio.IsChecked = true;
                    win.SerialCountBox.Text = "2";
                    win.CopiesPerSerialBox.Text = "1";

                    // 1. TC-FILE-04: Read-only file blocks queue, preserves hash & progress
                    File.SetAttributes(tplPath, File.GetAttributes(tplPath) | FileAttributes.ReadOnly);
                    var rRo = await win.ExecutePrintAsync();
                    Assert.NotNull(rRo);
                    Assert.False(rRo!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, rRo.ErrorCode);
                    Assert.False(rRo.SerialProgressPersisted);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));
                    var roCard = Assert.Single(win.LastValidationSummary!.Cards);
                    Assert.Equal(ValidationAlertActionKind.RecheckFilePermission, roCard.ActionKind);
                    AssertNoSensitivePathOrStackLeak(roCard.Title, roCard.Message, roCard.LocationText, win.StatusBarText.Text);

                    // Recheck file permission while still read-only -> reports still unwritable without mutating file
                    var checkStillRo = win.RecheckTemplateFilePermissionForTest();
                    Assert.False(checkStillRo.IsWritable);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));

                    // Clear ReadOnly -> recheck reports writable
                    File.SetAttributes(tplPath, File.GetAttributes(tplPath) & ~FileAttributes.ReadOnly);
                    var checkWritable = win.RecheckTemplateFilePermissionForTest();
                    Assert.True(checkWritable.IsWritable);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));

                    // 2. TC-FILE-05: Simulated share disconnect / write exception with raw UNC path & stack -> sanitized, 0 jobs, hash intact
                    failingRepo.FailRuntimeWrite = true;
                    var rWriteFail = await win.ExecutePrintAsync();
                    Assert.NotNull(rWriteFail);
                    Assert.False(rWriteFail!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, rWriteFail.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));
                    var wfCard = Assert.Single(win.LastValidationSummary!.Cards);
                    AssertNoSensitivePathOrStackLeak(wfCard.Title, wfCard.Message, wfCard.LocationText, win.StatusBarText.Text);

                    // 3. Recover write path -> retry succeeds and persists progress 12
                    failingRepo.FailRuntimeWrite = false;
                    var rRetry = await win.ExecutePrintAsync();
                    Assert.NotNull(rRetry);
                    Assert.True(rRetry!.Submitted);
                    Assert.True(rRetry.SerialProgressPersisted);
                    Assert.Single(backend.SubmittedJobs);

                    var after = await realRepo.LoadAsync(tplPath);
                    Assert.Equal(12, after.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_21_TC_UI_06_TC_VAL_15_QueueRejectAndException_KeepPersistedProgress_SanitizeOutput_AndAllowExplicitRetry()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(tempDir, "queue_reject.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "QueueRejectTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "流水号",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "Q-", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_sn",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 100,
                        RulePrefixSnapshot = "Q-",
                        RuleDigitLengthSnapshot = 4
                    };
                    await repo.SaveTemplateAsync(tplPath, loaded);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-Spool"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-Spool",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-Spool"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-Spool",
                        IsOnline = false,
                        HasError = true,
                        StatusText = "脱机/错误"
                    };

                    // Case A: Spooler returns rejection with sensitive path & stack trace
                    backend.SubmitHandler = _ => new PrintSubmitResult
                    {
                        Submitted = false,
                        ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                        ErrorMessage = @"Spooler error at C:\Windows\System32\spool\PRINTERS\00042.SPL\r\n   at LabelCraft.Printing.WindowsDriverPrintBackend.SubmitAsync()"
                    };

                    var logger = new FakeDiagnosticLogger();
                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Spool" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 11, 40, 0)),
                        logger: logger,
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeSerialRadio.IsChecked = true;
                    win.SerialCountBox.Text = "3";
                    win.CopiesPerSerialBox.Text = "1";

                    var rReject = await win.ExecutePrintAsync();
                    Assert.NotNull(rReject);
                    Assert.False(rReject!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.SpoolerSubmitFailed, rReject.ErrorCode);
                    Assert.True(rReject.SerialProgressPersisted);
                    Assert.Single(backend.SubmittedJobs);

                    // Persisted progress must remain 103 (NOT rolled back to 100)
                    var diskAfterReject = await repo.LoadAsync(tplPath);
                    Assert.Equal(103, diskAfterReject.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    Assert.Equal("0104", win.SerialStartBox.Text);
                    Assert.Contains("不自动回退", win.StatusBarText.Text, StringComparison.Ordinal);
                    AssertNoSensitivePathOrStackLeak(win.StatusBarText.Text, win.LastNotificationMessage);
                    Assert.Contains(logger.Errors, e => e.Code == nameof(LabelCraftErrorCode.SpoolerSubmitFailed));

                    // Case B: Backend throws unexpected exception AFTER serial progress persisted -> SerialProgressPersisted must STILL be true & sanitized
                    backend.SubmitHandler = _ => throw new InvalidOperationException(@"Driver crash in D:\drivers\zebra\zdrv.dll");
                    win.SerialStartBox.Text = "0104";
                    win.SerialCountBox.Text = "2";
                    var rThrow = await win.ExecutePrintAsync();
                    Assert.NotNull(rThrow);
                    Assert.False(rThrow!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.InternalError, rThrow.ErrorCode);
                    Assert.True(rThrow.SerialProgressPersisted);

                    var diskAfterThrow = await repo.LoadAsync(tplPath);
                    Assert.Equal(105, diskAfterThrow.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    Assert.Equal("0106", win.SerialStartBox.Text);
                    AssertNoSensitivePathOrStackLeak(rThrow.ErrorMessage, win.StatusBarText.Text, win.LastNotificationMessage);
                    Assert.Contains(logger.Errors, e => e.Code == nameof(LabelCraftErrorCode.InternalError) && e.Ex != null);

                    // Case C: Operator explicitly chooses start number 0101 to reprint after queue recovers
                    backend.SubmitHandler = job => new PrintSubmitResult
                    {
                        Submitted = true,
                        ErrorCode = LabelCraftErrorCode.None,
                        RowsSubmitted = job.Rows.Count
                    };
                    win.SerialStartBox.Text = "0101";
                    win.SerialCountBox.Text = "3";
                    var rReprint = await win.ExecutePrintAsync();
                    Assert.NotNull(rReprint);
                    Assert.True(rReprint!.Submitted);
                    Assert.Equal(3, backend.SubmittedJobs.Count);
                    var diskAfterReprint = await repo.LoadAsync(tplPath);
                    Assert.Equal(103, diskAfterReprint.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_21_ValidationAlertWindow_DisplaysUi06CardsAndSupportsActionsAndRevalidate()
        {
            RunOnStaDispatcher(() =>
            {
                var summary = new ValidationAlertSummary(
                    HeaderTitle: "打印已阻止 — 发现 4 项必须处理的问题",
                    HeaderSubtitle: "所有问题均在提交打印队列前拦截，流水号进度未发生变化",
                    Cards: new List<ValidationAlertCard>
                    {
                        new ValidationAlertCard(
                            LabelCraftErrorCode.FontMissing,
                            "字体缺失",
                            "本机缺少模板所用字体：DIN Alternate",
                            "安装缺失字体后即可继续打印。",
                            "字体：DIN Alternate",
                            ValidationAlertActionKind.ShowFontGuide,
                            "查看字体安装指引"),
                        new ValidationAlertCard(
                            LabelCraftErrorCode.PaperSizeMismatch,
                            "纸张尺寸不一致",
                            "驱动纸张尺寸与模板不匹配",
                            "请调整打印机首选项纸张尺寸或核对模板页面设置。",
                            "打印机：Zebra-203",
                            ValidationAlertActionKind.OpenPrinterPreferences,
                            "打开打印首选项",
                            expectedSpecText: "模板要求: 162.0 × 50.0 mm",
                            actualSpecText: "驱动当前: 100.0 × 60.0 mm"),
                        new ValidationAlertCard(
                            LabelCraftErrorCode.TextOverflow,
                            "内容溢出与清晰度",
                            "文字内容超出设定区域",
                            "请缩短输入或进入设计模式微调文本框尺寸。",
                            "字段：批次号 (LOTNO) · 元素：#1 文字 (el_1)",
                            ValidationAlertActionKind.LocateInput,
                            "定位到输入项",
                            targetFieldId: "f_lot",
                            targetElementId: "el_1"),
                        new ValidationAlertCard(
                            LabelCraftErrorCode.SerialStateWriteFailed,
                            "文件写入保护",
                            "流水号进度无法写入模板文件",
                            "模板文件当前为只读或网络已断开，已阻止发往打印机。",
                            "文件：Y00001_33.albl",
                            ValidationAlertActionKind.RecheckFilePermission,
                            "重新检测文件权限")
                    });

                var prefOpened = 0;
                var permissionChecked = 0;
                var alert = new ValidationAlertWindow(
                    summary,
                    onOpenPrinterPreferences: () => prefOpened++,
                    onRecheckFilePermission: () =>
                    {
                        permissionChecked++;
                        return new FileWriteCheckResult(true, "文件权限已恢复可写，可点击「重新校验并打印」。");
                    });

                Assert.Equal(4, alert.IssuesList.Items.Count);
                Assert.Contains("4 项", alert.HeaderTitleText.Text, StringComparison.Ordinal);

                // Invoke per-card actions directly
                alert.InvokeCardActionForTest(summary.Cards[0]); // Font guide
                Assert.False(string.IsNullOrWhiteSpace(summary.Cards[0].InlineFeedbackText));

                alert.InvokeCardActionForTest(summary.Cards[1]); // Printer preferences
                Assert.Equal(1, prefOpened);

                alert.InvokeCardActionForTest(summary.Cards[3]); // Recheck file permission
                Assert.Equal(1, permissionChecked);
                Assert.Contains("可写", summary.Cards[3].InlineFeedbackText, StringComparison.Ordinal);

                // Invoke RevalidateAndPrint footer button
                alert.RevalidateAndPrintBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                Assert.Equal(ValidationAlertDialogAction.RevalidateAndPrint, alert.RequestedAction);

                alert.Close();
                return Task.CompletedTask;
            });
        }

        [Fact]
        public void TC_UI_06_TC_UI_21_CancelBeforePersistence_PreservesFileAndProgress_ZeroSubmit_AndDoesNotClaimSaved()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var realRepo = new AlblTemplateRepository();
                    var cancelRepo = new WriteFailingRepository(realRepo)
                    {
                        FailRuntimeWrite = true,
                        RuntimeWriteException = new OperationCanceledException(
                            @"Canceled before commit at C:\secret\lineA\cancel_before.albl\r\n   at LabelCraft.Core.Storage.AlblTemplateRepository.SaveRuntimeStateAtomicAsync()")
                    };
                    var tplPath = Path.Combine(tempDir, "cancel_before.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "CancelBeforeTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "流水号",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "C-", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_sn",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 100,
                        RulePrefixSnapshot = "C-",
                        RuleDigitLengthSnapshot = 4
                    };
                    await realRepo.SaveTemplateAsync(tplPath, loaded);
                    var originalHash = ComputeSha256(tplPath);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-Cancel"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-Cancel",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-Cancel"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-Cancel",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var logger = new FakeDiagnosticLogger();
                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var win = new MainWindow(
                        repository: cancelRepo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Cancel" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 12, 0, 0)),
                        logger: logger,
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeSerialRadio.IsChecked = true;
                    win.SerialCountBox.Text = "3";
                    win.CopiesPerSerialBox.Text = "1";

                    var result = await win.ExecutePrintAsync();
                    Assert.NotNull(result);
                    Assert.False(result!.Submitted);
                    Assert.False(result.SubmissionAttempted);
                    Assert.False(result.SerialProgressPersisted);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));

                    var diskAfter = await realRepo.LoadAsync(tplPath);
                    Assert.Equal(100, diskAfter.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    Assert.Equal("0101", win.SerialStartBox.Text);
                    Assert.True(win.PrintNowBtn.IsEnabled);
                    Assert.Contains("取消", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("已保存", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("已保存", win.LastNotificationMessage ?? string.Empty, StringComparison.Ordinal);
                    AssertNoSensitivePathOrStackLeak(result.ErrorMessage, win.StatusBarText.Text, win.LastNotificationMessage);

                    // Recovery: clearing cancellation allows normal print
                    cancelRepo.FailRuntimeWrite = false;
                    var recovered = await win.ExecutePrintAsync();
                    Assert.NotNull(recovered);
                    Assert.True(recovered!.Submitted);
                    Assert.Single(backend.SubmittedJobs);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_06_TC_UI_21_CancelAfterPersistence_KeepsProgress_ReloadsUi_InformsUncertainSubmit_AndRestoresInteraction()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(tempDir, "cancel_after.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "CancelAfterTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "流水号",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "C-", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_sn",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 100,
                        RulePrefixSnapshot = "C-",
                        RuleDigitLengthSnapshot = 4
                    };
                    await repo.SaveTemplateAsync(tplPath, loaded);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-CancelAfter"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-CancelAfter",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-CancelAfter"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-CancelAfter",
                        IsOnline = true,
                        StatusText = "就绪"
                    };
                    backend.SubmitHandler = _ => throw new OperationCanceledException(
                        @"Canceled in D:\spool\PRINTERS\job001.spl\r\n   at LabelCraft.Printing.WindowsDriverPrintBackend.SubmitAsync()");

                    var logger = new FakeDiagnosticLogger();
                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-CancelAfter" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 12, 5, 0)),
                        logger: logger,
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeSerialRadio.IsChecked = true;
                    win.SerialCountBox.Text = "3";
                    win.CopiesPerSerialBox.Text = "1";

                    var result = await win.ExecutePrintAsync();
                    Assert.NotNull(result);
                    Assert.False(result!.Submitted);
                    Assert.True(result.SubmissionAttempted);
                    Assert.True(result.SerialProgressPersisted);
                    Assert.Single(backend.SubmittedJobs);

                    // Disk progress must remain 103 (NOT rolled back to 100) and UI must reload to 0104
                    var diskAfter = await repo.LoadAsync(tplPath);
                    Assert.Equal(103, diskAfter.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    Assert.Equal("0104", win.SerialStartBox.Text);
                    Assert.True(win.PrintNowBtn.IsEnabled);

                    // UI must clearly tell operator: submit result uncertain, progress persisted & not rolled back
                    Assert.Contains("不确定", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.Contains("已保存", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.Contains("不自动回退", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.Contains("不确定", win.LastNotificationMessage ?? string.Empty, StringComparison.Ordinal);
                    Assert.Contains("已保存", win.LastNotificationMessage ?? string.Empty, StringComparison.Ordinal);
                    AssertNoSensitivePathOrStackLeak(result.ErrorMessage, win.StatusBarText.Text, win.LastNotificationMessage);
                    Assert.NotEmpty(logger.Errors);

                    // Subsequent print works normally
                    backend.SubmitHandler = job => new PrintSubmitResult
                    {
                        Submitted = true,
                        ErrorCode = LabelCraftErrorCode.None,
                        RowsSubmitted = job.Rows.Count
                    };
                    var recovered = await win.ExecutePrintAsync();
                    Assert.NotNull(recovered);
                    Assert.True(recovered!.Submitted);
                    Assert.Equal(2, backend.SubmittedJobs.Count);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_06_CancelTokenBeforePersistence_And_PrintPipelineCancellationContract_Preserved()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(tempDir, "cancel_token_contract.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "CancelTokenContractTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "流水号",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "K-", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_sn",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 50,
                        RulePrefixSnapshot = "K-",
                        RuleDigitLengthSnapshot = 4
                    };
                    await repo.SaveTemplateAsync(tplPath, loaded);
                    var originalHash = ComputeSha256(tplPath);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-Token"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-Token",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-Token"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-Token",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var logger = new FakeDiagnosticLogger();
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Token" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 12, 10, 0)),
                        logger: logger,
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeSerialRadio.IsChecked = true;
                    win.SerialCountBox.Text = "2";
                    win.CopiesPerSerialBox.Text = "1";

                    // 1. Pre-canceled CancellationToken -> no persistence, 0 submits, UI does not claim saved
                    using (var cts = new CancellationTokenSource())
                    {
                        cts.Cancel();
                        var preCancelResult = await win.ExecutePrintAsync(cts.Token);
                        Assert.NotNull(preCancelResult);
                        Assert.False(preCancelResult!.Submitted);
                        Assert.False(preCancelResult.SerialProgressPersisted);
                    }

                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));
                    Assert.Equal("0051", win.SerialStartBox.Text);
                    Assert.True(win.PrintNowBtn.IsEnabled);
                    Assert.DoesNotContain("已保存", win.StatusBarText.Text, StringComparison.Ordinal);

                    // 2. Direct PrintPipeline call in SdkFixedSerial mode:
                    //    - Pre-canceled token -> raw OperationCanceledException (SubmissionAttempted not started, 0 submits)
                    //    - Cancel during SubmitAsync -> OperationCanceledException (PrintPipelineCanceledException with SubmissionAttempted=true, SerialProgressPersisted=false, sanitized message)
                    var pipeline = new PrintPipeline(repository: repo, backend: backend, logger: logger);
                    using (var sdkCts = new CancellationTokenSource())
                    {
                        sdkCts.Cancel();
                        var sdkPreEx = await Assert.ThrowsAsync<OperationCanceledException>(() => pipeline.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = tplPath,
                            PrinterName = "Zebra-Token",
                            PersistManualInputs = false,
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.SdkFixedSerial,
                                FixedQuantity = 1
                            }
                        }, sdkCts.Token));
                        Assert.False(sdkPreEx is PrintPipelineCanceledException);
                        Assert.Empty(backend.SubmittedJobs);
                        Assert.Equal(originalHash, ComputeSha256(tplPath));
                    }

                    backend.SubmitHandler = _ => throw new OperationCanceledException(@"SDK submit canceled at D:\spool\PRINTERS\sdk01.spl");
                    var sdkSubmitEx = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-Token",
                        PersistManualInputs = false,
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SdkFixedSerial,
                            FixedQuantity = 1
                        }
                    }, TestContext.Current.CancellationToken));
                    var sdkPipeCancel = Assert.IsType<PrintPipelineCanceledException>(sdkSubmitEx);
                    Assert.True(sdkPipeCancel.SubmissionAttempted);
                    Assert.False(sdkPipeCancel.SerialProgressPersisted);
                    AssertNoSensitivePathOrStackLeak(sdkPipeCancel.Message);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));

                    // 3. Direct PrintPipeline call in FixedContent mode during SubmitAsync -> SubmissionAttempted=true, SerialProgressPersisted=false
                    var fixedCancelEx = await Assert.ThrowsAsync<PrintPipelineCanceledException>(() => pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-Token",
                        PersistManualInputs = false,
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.FixedContent,
                            FixedQuantity = 2
                        }
                    }, TestContext.Current.CancellationToken));
                    Assert.True(fixedCancelEx.SubmissionAttempted);
                    Assert.False(fixedCancelEx.SerialProgressPersisted);
                    Assert.IsAssignableFrom<OperationCanceledException>(fixedCancelEx);
                    AssertNoSensitivePathOrStackLeak(fixedCancelEx.Message);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));

                    // 4. Direct PrintPipeline call in SerialIncrement mode during SubmitAsync -> SubmissionAttempted=true, SerialProgressPersisted=true
                    var pipeCancelEx = await Assert.ThrowsAsync<PrintPipelineCanceledException>(() => pipeline.ExecuteAsync(new PrintPipelineRequest
                    {
                        TemplatePath = tplPath,
                        PrinterName = "Zebra-Token",
                        PersistManualInputs = true,
                        Plan = new PrintExecutionPlan
                        {
                            Mode = PrintMode.SerialIncrement,
                            SerialCount = 2,
                            CopiesPerSerial = 1
                        }
                    }, TestContext.Current.CancellationToken));
                    Assert.True(pipeCancelEx.SubmissionAttempted);
                    Assert.True(pipeCancelEx.SerialProgressPersisted);
                    Assert.IsAssignableFrom<OperationCanceledException>(pipeCancelEx);
                    AssertNoSensitivePathOrStackLeak(pipeCancelEx.Message);
                    var diskAfterPipe = await repo.LoadAsync(tplPath);
                    Assert.Equal(52, diskAfterPipe.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_21_RevalidateViaDispatcherBeginInvoke_DoesNotPropagateUnhandledExceptionToDispatcher()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(tempDir, "revalidate_dispatcher.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "RevalidateDispatcherTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "流水号",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "R-", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_sn",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_sn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 10,
                        RulePrefixSnapshot = "R-",
                        RuleDigitLengthSnapshot = 4
                    };
                    await repo.SaveTemplateAsync(tplPath, loaded);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-Reval"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-Reval",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-Reval"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-Reval",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var submitDone = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    backend.SubmitHandler = _ =>
                    {
                        submitDone.TrySetResult(true);
                        throw new OperationCanceledException(@"Revalidate cancel at D:\secret\spool\r.spl");
                    };

                    var unhandled = new List<Exception>();
                    DispatcherUnhandledExceptionEventHandler handler = (_, args) =>
                    {
                        unhandled.Add(args.Exception);
                        args.Handled = true;
                    };
                    var dispatcher = Dispatcher.CurrentDispatcher;
                    dispatcher.UnhandledException += handler;
                    try
                    {
                        var logger = new FakeDiagnosticLogger();
                        var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                        var win = new MainWindow(
                            repository: repo,
                            configService: cfg,
                            backend: backend,
                            installedPrintersProvider: () => new[] { "Zebra-Reval" },
                            clock: new FixedClock(new DateTime(2026, 12, 11, 12, 15, 0)),
                            logger: logger,
                            suppressModalDialogs: true);
                        win.SetDesignMode(false);
                        Assert.False(win.IsDesignModeForTest);

                        Assert.True(await win.OpenTemplateFileAsync(tplPath));
                        win.ModeSerialRadio.IsChecked = true;
                        win.SerialCountBox.Text = "2";
                        win.CopiesPerSerialBox.Text = "1";

                        // Schedule revalidation via Dispatcher.BeginInvoke just like ValidationAlertWindow "重新校验并打印"
                        win.ScheduleRevalidatePrintForTest();
                        await submitDone.Task.WaitAsync(TimeSpan.FromSeconds(5));

                        // Pump dispatcher until post-cancel UI update & PrintNowBtn restore complete
                        var deadline = DateTime.UtcNow.AddSeconds(5);
                        while (DateTime.UtcNow < deadline && (!win.PrintNowBtn.IsEnabled || win.SerialStartBox.Text != "0013"))
                        {
                            await Task.Delay(20);
                        }

                        Assert.Empty(unhandled);
                        Assert.Single(backend.SubmittedJobs);
                        Assert.True(win.PrintNowBtn.IsEnabled);
                        Assert.Equal("0013", win.SerialStartBox.Text);
                        Assert.Contains("不确定", win.StatusBarText.Text, StringComparison.Ordinal);
                        Assert.Contains("已保存", win.StatusBarText.Text, StringComparison.Ordinal);
                        AssertNoSensitivePathOrStackLeak(win.StatusBarText.Text, win.LastNotificationMessage);
                        win.Close();
                    }
                    finally
                    {
                        dispatcher.UnhandledException -= handler;
                    }
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_06_TC_UI_21_FixedContent_CancelBeforeSubmit_ClaimsNotSubmitted_ZeroSubmit_AndRecovers()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var realRepo = new AlblTemplateRepository();
                    var cancelRepo = new WriteFailingRepository(realRepo)
                    {
                        FailRuntimeWrite = true,
                        RuntimeWriteException = new OperationCanceledException(
                            @"Canceled before submit at C:\secret\fixed\before.albl\r\n   at LabelCraft.Core.Storage.AlblTemplateRepository.SaveRuntimeStateAtomicAsync()")
                    };
                    var tplPath = Path.Combine(tempDir, "fixed_cancel_before.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "FixedCancelBeforeTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_pn",
                                    DisplayName = "料号",
                                    SourceType = FieldSourceType.ManualInput,
                                    IsRequired = true
                                },
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "流水号",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "F-", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_pn",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_pn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.LastManualValues["f_pn"] = "PN-001";
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 80,
                        RulePrefixSnapshot = "F-",
                        RuleDigitLengthSnapshot = 4
                    };
                    await realRepo.SaveTemplateAsync(tplPath, loaded);
                    var originalHash = ComputeSha256(tplPath);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-FixedBefore"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-FixedBefore",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-FixedBefore"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-FixedBefore",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var logger = new FakeDiagnosticLogger();
                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var win = new MainWindow(
                        repository: cancelRepo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-FixedBefore" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 12, 20, 0)),
                        logger: logger,
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeFixedRadio.IsChecked = true;
                    win.FixedQtyBox.Text = "2";

                    // 1. Pre-canceled token in FixedContent mode -> before SubmitAsync
                    using (var cts = new CancellationTokenSource())
                    {
                        cts.Cancel();
                        var preCancel = await win.ExecutePrintAsync(cts.Token);
                        Assert.NotNull(preCancel);
                        Assert.False(preCancel!.Submitted);
                        Assert.False(preCancel.SubmissionAttempted);
                        Assert.False(preCancel.SerialProgressPersisted);
                        Assert.Empty(backend.SubmittedJobs);
                        Assert.Equal(originalHash, ComputeSha256(tplPath));
                        Assert.True(win.PrintNowBtn.IsEnabled);
                        Assert.Contains("未提交至打印队列", win.StatusBarText.Text, StringComparison.Ordinal);
                        Assert.DoesNotContain("已保存", win.StatusBarText.Text, StringComparison.Ordinal);
                        AssertNoSensitivePathOrStackLeak(preCancel.ErrorMessage, win.StatusBarText.Text, win.LastNotificationMessage);
                    }

                    // 2. Canceled during SaveRuntimeStateAtomicAsync (PersistManualInputs) before SubmitAsync
                    var beforeSubmit = await win.ExecutePrintAsync();
                    Assert.NotNull(beforeSubmit);
                    Assert.False(beforeSubmit!.Submitted);
                    Assert.False(beforeSubmit.SubmissionAttempted);
                    Assert.False(beforeSubmit.SerialProgressPersisted);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(originalHash, ComputeSha256(tplPath));
                    Assert.True(win.PrintNowBtn.IsEnabled);
                    Assert.Contains("未提交至打印队列", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("已保存", win.StatusBarText.Text, StringComparison.Ordinal);
                    AssertNoSensitivePathOrStackLeak(beforeSubmit.ErrorMessage, win.StatusBarText.Text, win.LastNotificationMessage);

                    // 3. Recover and retry succeeds
                    cancelRepo.FailRuntimeWrite = false;
                    var recovered = await win.ExecutePrintAsync();
                    Assert.NotNull(recovered);
                    Assert.True(recovered!.Submitted);
                    Assert.False(recovered.SerialProgressPersisted);
                    Assert.Single(backend.SubmittedJobs);
                    var diskAfter = await realRepo.LoadAsync(tplPath);
                    Assert.Equal(80, diskAfter.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }

        [Fact]
        public void TC_UI_06_TC_UI_21_FixedContent_CancelDuringSubmit_WarnsUncertainQueue_NeverClaimsNotSubmitted_AndRecovers()
        {
            var tempDir = CreateTempDir();
            try
            {
                RunOnStaDispatcher(async () =>
                {
                    var repo = new AlblTemplateRepository();
                    var tplPath = Path.Combine(tempDir, "fixed_cancel_during.albl");
                    var loaded = new LoadedTemplate
                    {
                        Template = new LabelTemplate
                        {
                            Name = "FixedCancelDuringTpl",
                            Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                            Fields = new List<TemplateField>
                            {
                                new TemplateField
                                {
                                    Id = "f_pn",
                                    DisplayName = "料号",
                                    SourceType = FieldSourceType.ManualInput,
                                    IsRequired = true
                                },
                                new TemplateField
                                {
                                    Id = "f_sn",
                                    DisplayName = "流水号",
                                    SourceType = FieldSourceType.SerialNumber,
                                    SerialRule = new SerialRule { Prefix = "F-", DigitLength = 4, InitialStart = 1 }
                                }
                            },
                            Elements = new List<LabelElement>
                            {
                                new TextElement
                                {
                                    Id = "el_pn",
                                    XMm = 4, YMm = 4, WidthMm = 70, HeightMm = 12,
                                    FontFamily = "Arial", FontSizePt = 10,
                                    Segments = new List<DataSegment> { DataSegment.Field("f_pn") }
                                }
                            }
                        }
                    };
                    loaded.RuntimeState.LastManualValues["f_pn"] = "PN-002";
                    loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
                    {
                        LastUsedNumber = 100,
                        RulePrefixSnapshot = "F-",
                        RuleDigitLengthSnapshot = 4
                    };
                    await repo.SaveTemplateAsync(tplPath, loaded);

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-FixedDuring"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-FixedDuring",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    };
                    backend.StatusByPrinter["Zebra-FixedDuring"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-FixedDuring",
                        IsOnline = true,
                        StatusText = "就绪"
                    };
                    backend.SubmitHandler = _ => throw new OperationCanceledException(
                        @"Canceled in D:\spool\PRINTERS\fixed_job.spl\r\n   at LabelCraft.Printing.WindowsDriverPrintBackend.SubmitAsync()");

                    var logger = new FakeDiagnosticLogger();
                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var win = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-FixedDuring" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 12, 25, 0)),
                        logger: logger,
                        suppressModalDialogs: true);
                    win.SetDesignMode(false);
                    Assert.False(win.IsDesignModeForTest);

                    Assert.True(await win.OpenTemplateFileAsync(tplPath));
                    win.ModeFixedRadio.IsChecked = true;
                    win.FixedQtyBox.Text = "2";

                    var result = await win.ExecutePrintAsync();
                    Assert.NotNull(result);
                    Assert.False(result!.Submitted);
                    Assert.True(result.SubmissionAttempted);
                    Assert.False(result.SerialProgressPersisted);
                    Assert.Single(backend.SubmittedJobs);

                    // Serial progress must remain 100 (FixedContent never updates serial progress)
                    var diskAfter = await repo.LoadAsync(tplPath);
                    Assert.Equal(100, diskAfter.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    Assert.True(win.PrintNowBtn.IsEnabled);

                    // SubmitAsync WAS entered: UI MUST warn queue result is uncertain and prompt to check queue,
                    // MUST NOT falsely claim "未提交", and MUST NOT claim serial progress was saved!
                    Assert.Contains("不确定", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.Contains("打印机队列", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("未提交", win.StatusBarText.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("已保存", win.StatusBarText.Text, StringComparison.Ordinal);

                    Assert.Contains("不确定", win.LastNotificationMessage ?? string.Empty, StringComparison.Ordinal);
                    Assert.Contains("打印机队列", win.LastNotificationMessage ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("未提交", win.LastNotificationMessage ?? string.Empty, StringComparison.Ordinal);
                    Assert.DoesNotContain("已保存", win.LastNotificationMessage ?? string.Empty, StringComparison.Ordinal);

                    AssertNoSensitivePathOrStackLeak(result.ErrorMessage, win.StatusBarText.Text, win.LastNotificationMessage);
                    Assert.NotEmpty(logger.Errors);

                    // Recovery: subsequent fixed-content print works normally
                    backend.SubmitHandler = job => new PrintSubmitResult
                    {
                        Submitted = true,
                        ErrorCode = LabelCraftErrorCode.None,
                        RowsSubmitted = job.Rows.Count
                    };
                    var recovered = await win.ExecutePrintAsync();
                    Assert.NotNull(recovered);
                    Assert.True(recovered!.Submitted);
                    Assert.False(recovered.SerialProgressPersisted);
                    Assert.Equal(2, backend.SubmittedJobs.Count);
                    win.Close();
                });
            }
            finally
            {
                SafeDeleteDir(tempDir);
            }
        }
    }
}
