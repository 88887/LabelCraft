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
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class DailyPrintWorkbenchTests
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
            public string BackendName => "FakeTestBackend";
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, PrinterStatusInfo> StatusByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<PrintJobContext> SubmittedJobs { get; } = new();
            public Func<PrintJobContext, PrintSubmitResult>? SubmitHandler { get; set; }
            public Func<PrintJobContext, CancellationToken, Task<PrintSubmitResult>>? SubmitAsyncHandler { get; set; }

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

                if (SubmitAsyncHandler != null)
                {
                    return SubmitAsyncHandler(job, ct);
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

        private sealed class TestPresentationSource : PresentationSource
        {
            private Visual? _rootVisual;

            public TestPresentationSource(Visual rootVisual)
            {
                _rootVisual = rootVisual;
            }

            public override Visual? RootVisual
            {
                get => _rootVisual;
                set => _rootVisual = value;
            }

            public override bool IsDisposed => false;

            protected override CompositionTarget? GetCompositionTargetCore() => null;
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

        private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
            while (!condition())
            {
                if (DateTime.UtcNow >= deadline)
                {
                    throw new TimeoutException("Timed out waiting for expected UI/async state.");
                }

                await Task.Delay(15);
            }
        }

        private static void RunOnStaThread(Action action)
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
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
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
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T22RC1_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static string ComputeSha256(string filePath)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(filePath);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        private static LoadedTemplate CreateTestTemplate(long lastUsedSerial = 100)
        {
            var tpl = new LabelTemplate
            {
                Name = "DailyWorkbenchTest",
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1, ColumnGapMm = 0 },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_pn",
                        DisplayName = "产品编号 (PN)",
                        SourceType = FieldSourceType.ManualInput,
                        SdkFieldName = "PN",
                        IsRequired = true
                    },
                    new TemplateField
                    {
                        Id = "f_lot",
                        DisplayName = "批次号 (LOTNO)",
                        SourceType = FieldSourceType.ManualInput,
                        SdkFieldName = "LOTNO",
                        IsRequired = true,
                        FixedLength = 8
                    },
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "流水号",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule
                        {
                            Prefix = "A-",
                            DigitLength = 4,
                            Suffix = "-X",
                            InitialStart = 1
                        }
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_pn",
                        XMm = 4, YMm = 4, WidthMm = 72, HeightMm = 10,
                        FontFamily = "Arial", FontSizePt = 10,
                        Segments = new List<DataSegment> { DataSegment.Fixed("PN: "), DataSegment.Field("f_pn") }
                    },
                    new TextElement
                    {
                        Id = "el_lot",
                        XMm = 4, YMm = 16, WidthMm = 72, HeightMm = 10,
                        FontFamily = "Arial", FontSizePt = 10,
                        Segments = new List<DataSegment> { DataSegment.Fixed("LOT: "), DataSegment.Field("f_lot") }
                    },
                    new TextElement
                    {
                        Id = "el_sn",
                        XMm = 4, YMm = 28, WidthMm = 72, HeightMm = 10,
                        FontFamily = "Arial", FontSizePt = 10,
                        Segments = new List<DataSegment> { DataSegment.Fixed("SN: "), DataSegment.Field("f_sn") }
                    }
                }
            };

            var loaded = new LoadedTemplate { Template = tpl };
            loaded.RuntimeState.LastManualValues["f_pn"] = "P123-8801A";
            loaded.RuntimeState.LastManualValues["f_lot"] = "261210A1";
            loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = lastUsedSerial,
                RulePrefixSnapshot = "A-",
                RuleDigitLengthSnapshot = 4,
                RuleSuffixSnapshot = "-X"
            };
            return loaded;
        }

        private static FakePrintBackend CreateReadyBackend(params string[] printerNames)
        {
            var backend = new FakePrintBackend();
            foreach (var name in printerNames)
            {
                backend.MediaByPrinter[name] = new PrinterMediaInfo
                {
                    PrinterName = name,
                    IsAvailable = true,
                    DpiX = 203,
                    DpiY = 203,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80,
                    PaperHeightMm = 50
                };
                backend.StatusByPrinter[name] = new PrinterStatusInfo
                {
                    PrinterName = name,
                    IsOnline = true,
                    IsOutOfPaper = false,
                    HasError = false,
                    StatusText = "就绪"
                };
            }
            return backend;
        }

        private static MainWindow CreateWindow(
            FakePrintBackend backend,
            LocalAppConfigService configService,
            IReadOnlyList<string> installedPrinters,
            FakeDiagnosticLogger? logger = null,
            bool dailyMode = true)
        {
            var win = new MainWindow(
                configService: configService,
                backend: backend,
                installedPrintersProvider: () => installedPrinters,
                clock: new FixedClock(new DateTime(2026, 12, 11, 9, 0, 0)),
                logger: logger ?? new FakeDiagnosticLogger(),
                suppressModalDialogs: true);
            if (dailyMode)
            {
                win.SetDesignMode(false);
            }
            return win;
        }

        [Fact]
        public void DefaultStartup_EntersDesignMode_AndSwitchingToDailyPrintModeIsReadOnly()
        {
            // TC-UI-01a / TC-UI-02a & REQ-AUTH-01 / REQ-AUTH-02
            var tempDir = CreateTempDir();
            try
            {
                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");

                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backend, config, new[] { "Zebra-Line1" }, dailyMode: false);
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();

                    // Default startup enters Design Mode directly
                    Assert.True(window.IsDesignModeForTest);
                    Assert.Equal(Visibility.Visible, window.DesignerPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.DailyPrintPanel.Visibility);
                    Assert.Equal("模板设计模式", window.ModeBadgeText.Text);
                    Assert.Equal(Visibility.Visible, window.NewTemplateBtn.Visibility);
                    Assert.Equal(Visibility.Visible, window.SaveTemplateBtn.Visibility);
                    Assert.Equal(Visibility.Visible, window.SaveAsBtn.Visibility);
                    Assert.Equal(Visibility.Visible, window.PageSetupBtn.Visibility);
                    Assert.Equal(Visibility.Visible, window.UndoBtn.Visibility);
                    Assert.Equal(Visibility.Visible, window.RedoBtn.Visibility);

                    // Switch to Daily Print Mode -> design controls hidden & layout is strictly read-only
                    window.SetDesignMode(false);
                    Assert.False(window.IsDesignModeForTest);
                    Assert.Equal(Visibility.Visible, window.DailyPrintPanel.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.DesignerPanel.Visibility);
                    Assert.Equal("日常打印模式", window.ModeBadgeText.Text);
                    Assert.Equal(Visibility.Collapsed, window.NewTemplateBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.SaveTemplateBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.SaveAsBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.PageSetupBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.UndoBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, window.RedoBtn.Visibility);

                    var template = window.CurrentLoaded!.Template;
                    var originalCount = template.Elements.Count;
                    var originalX = template.Elements[0].XMm;
                    var originalY = template.Elements[0].YMm;
                    var originalWidth = template.Page.LabelWidthMm;

                    // Canvas pointer down in daily print mode must not start drag or mutate
                    var down = window.CanvasInteraction.PointerDown(
                        template,
                        isDesignMode: false,
                        new CanvasPoint(100, 60),
                        new CanvasSize(800, 500),
                        window.UndoRedo);
                    Assert.False(down.Handled);
                    Assert.False(down.DragStarted);

                    // Even if designer buttons' handlers are invoked while not in design mode, template stays untouched
                    window.InvokeDailyReadOnlyGuardCheck_AddText();
                    Assert.Equal(originalCount, template.Elements.Count);
                    Assert.Equal(originalX, template.Elements[0].XMm);
                    Assert.Equal(originalY, template.Elements[0].YMm);
                    Assert.Equal(originalWidth, template.Page.LabelWidthMm);
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task OpenTemplate_RestoresLastManualValuesAndRememberedPrinter_AndBlocksUnavailableRememberedPrinter()
        {
            // TC-UI-14 & TC-UI-04 & REQ-FILE-03
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "line1.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 100);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);

                var configPath = Path.Combine(tempDir, "config.json");
                var config = new LocalAppConfigService(configPath);
                config.RememberPrinterForTemplate(loaded.Template.TemplateId.ToString("N"), "Zebra-Line2");

                // Part 1: Remembered printer IS installed and available
                var backendAvailable = CreateReadyBackend("Zebra-Line1", "Zebra-Line2");
                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backendAvailable, config, new[] { "Zebra-Line1", "Zebra-Line2" });
                    window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();

                    Assert.Equal("Zebra-Line2", window.PrinterCombo.SelectedItem as string);
                    Assert.Equal("P123-8801A", window.GetManualInputBox("f_pn")!.Text);
                    Assert.Equal("261210A1", window.GetManualInputBox("f_lot")!.Text);
                    Assert.Equal("0101", window.SerialStartBox.Text);
                    Assert.Contains("就绪", window.PrinterStatusText.Text);
                });

                // Part 2: Remembered printer is uninstalled/unavailable -> must NOT silently select Zebra-Line1, must prompt & block print
                var hashBefore = ComputeSha256(templatePath);
                var backendMissing = CreateReadyBackend("Zebra-Line1");
                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backendMissing, config, new[] { "Zebra-Line1" });
                    window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();

                    Assert.Null(window.PrinterCombo.SelectedItem);
                    Assert.Contains("Zebra-Line2", window.PrinterStatusText.Text);
                    Assert.Contains("不可用", window.PrinterStatusText.Text);

                    var result = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(result);
                    Assert.False(result!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.PrinterInvalid, result.ErrorCode);
                    Assert.Empty(backendMissing.SubmittedJobs);
                    Assert.Equal(hashBefore, ComputeSha256(templatePath));
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task ScannerEnterKey_AdvancesFocusSequentially_AndF9PrintsWithoutPreview()
        {
            // TC-UI-03 & TC-UI-14 & REQ-PRT-01
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "scanner.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 50);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");

                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                    window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();

                    var pnBox = window.GetManualInputBox("f_pn")!;
                    var lotBox = window.GetManualInputBox("f_lot")!;
                    pnBox.Text = "PN-NEW-01";
                    lotBox.Text = "261211B2";

                    // Simulate scanner Enter on first manual input -> jumps to second manual input
                    var nextAfterFirst = window.HandleManualInputEnterForTest(pnBox);
                    Assert.Same(lotBox, nextAfterFirst);

                    // Simulate scanner Enter on last manual input -> moves to active quantity box without submitting
                    var nextAfterLast = window.HandleManualInputEnterForTest(lotBox);
                    Assert.Same(window.FixedQtyBox, nextAfterLast);
                    Assert.Empty(backend.SubmittedJobs);

                    // Press F9 directly without preview
                    window.FixedQtyBox.Text = "2";
                    var result = window.TriggerShortcutF9ForTestAsync().GetAwaiter().GetResult();

                    Assert.NotNull(result);
                    Assert.True(result!.Submitted);
                    Assert.Equal(2, result.TotalLabelsSubmitted);
                    Assert.Single(backend.SubmittedJobs);
                    Assert.Contains("已发送", window.StatusBarText.Text);
                    Assert.Contains("就绪", window.StatusBarText.Text);
                });

                // Verify last manual inputs persisted and serial progress NOT incremented in fixed mode
                var reopened = await repo.LoadAsync(templatePath, TestContext.Current.CancellationToken);
                Assert.Equal("PN-NEW-01", reopened.RuntimeState.LastManualValues["f_pn"]);
                Assert.Equal("261211B2", reopened.RuntimeState.LastManualValues["f_lot"]);
                Assert.Equal(50L, reopened.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task SerialMode_ManualStartOverrideSmallerThanProgress_UpdatesProgressAndNextDefault()
        {
            // TC-BATCH-03 & TC-UI-14 & REQ-PRT-02
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "serial-override.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 100);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");

                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                    window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();

                    window.ModeSerialRadio.IsChecked = true;
                    window.SerialStartBox.Text = "0042";
                    window.SerialCountBox.Text = "1";
                    window.CopiesPerSerialBox.Text = "1";

                    var result = window.ExecutePrintAsync().GetAwaiter().GetResult();

                    Assert.NotNull(result);
                    Assert.True(result!.Submitted);
                    Assert.True(result.SerialProgressPersisted);
                    Assert.Single(backend.SubmittedJobs);
                    Assert.Equal("A-0042-X", backend.SubmittedJobs[0].Rows[0].Slots[0]!.FieldValues["f_sn"]);

                    // UI immediately reflects persisted progress 0042 -> next default 0043
                    Assert.Equal("0043", window.SerialStartBox.Text);
                    Assert.Contains("A-0042-X", window.SerialProgressHint.Text);
                    Assert.Contains("A-0043-X", window.SerialProgressHint.Text);
                    Assert.Contains("已发送", window.StatusBarText.Text);
                });

                var reopened = await repo.LoadAsync(templatePath, TestContext.Current.CancellationToken);
                Assert.Equal(42L, reopened.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Theory]
        [InlineData("0")]
        [InlineData("-1")]
        [InlineData("1.5")]
        [InlineData("abc")]
        [InlineData("")]
        public async Task InvalidFixedQuantity_BlocksBeforeSubmitAndLeavesTemplateUnchanged(string invalidQty)
        {
            // TC-UI-14 & TC-BATCH-08
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "invalid-fixed.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 100);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);
                var hashBefore = ComputeSha256(templatePath);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");

                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                    window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();

                    window.ModeFixedRadio.IsChecked = true;
                    window.FixedQtyBox.Text = invalidQty;

                    var result = window.ExecutePrintAsync().GetAwaiter().GetResult();

                    Assert.NotNull(result);
                    Assert.False(result!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.QuantityInvalid, result.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(hashBefore, ComputeSha256(templatePath));
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Theory]
        [InlineData("0042", "0", "1", LabelCraftErrorCode.QuantityInvalid)]
        [InlineData("0042", "-2", "1", LabelCraftErrorCode.QuantityInvalid)]
        [InlineData("0042", "abc", "1", LabelCraftErrorCode.QuantityInvalid)]
        [InlineData("0042", "1", "0", LabelCraftErrorCode.QuantityInvalid)]
        [InlineData("0042", "1", "-1", LabelCraftErrorCode.QuantityInvalid)]
        [InlineData("0042", "1", "1.5", LabelCraftErrorCode.QuantityInvalid)]
        [InlineData("-1", "1", "1", LabelCraftErrorCode.SerialLimitExceeded)]
        [InlineData("abc", "1", "1", LabelCraftErrorCode.QuantityInvalid)]
        [InlineData("1.5", "1", "1", LabelCraftErrorCode.QuantityInvalid)]
        [InlineData("", "1", "1", LabelCraftErrorCode.QuantityInvalid)]
        public async Task InvalidSerialInputs_BlockBeforeSubmitAndDoNotFallbackToDefaultStart(
            string startInput,
            string countInput,
            string copiesInput,
            LabelCraftErrorCode expectedCode)
        {
            // TC-UI-14 & TC-BATCH-08: invalid serial start/count/copies MUST NOT silently fall back or submit
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "invalid-serial.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 100);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);
                var hashBefore = ComputeSha256(templatePath);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");

                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                    window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();

                    window.ModeSerialRadio.IsChecked = true;
                    window.SerialStartBox.Text = startInput;
                    window.SerialCountBox.Text = countInput;
                    window.CopiesPerSerialBox.Text = copiesInput;

                    var result = window.ExecutePrintAsync().GetAwaiter().GetResult();

                    Assert.NotNull(result);
                    Assert.False(result!.Submitted);
                    Assert.Equal(expectedCode, result.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(hashBefore, ComputeSha256(templatePath));
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task SpoolerRejection_PreservesPersistedSerialProgress_ReloadsUiAndSanitizesErrors()
        {
            // TC-UI-06 & REQ-PRT-02 & Error Sanitization red line
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "spooler-reject.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 100);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");
                backend.StatusByPrinter["Zebra-Line1"] = new PrinterStatusInfo
                {
                    PrinterName = "Zebra-Line1",
                    IsOnline = false,
                    HasError = true,
                    StatusText = "脱机/缺纸"
                };
                backend.SubmitHandler = _ => new PrintSubmitResult
                {
                    Submitted = false,
                    ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                    ErrorMessage = @"Spooler failed at C:\Users\secret\spool.tmp\n   at LabelCraft.Printing.Internal.Send()"
                };

                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                    window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();

                    window.ModeSerialRadio.IsChecked = true;
                    window.SerialStartBox.Text = "0101";
                    window.SerialCountBox.Text = "3";
                    window.CopiesPerSerialBox.Text = "1";

                    var result = window.ExecutePrintAsync().GetAwaiter().GetResult();

                    Assert.NotNull(result);
                    Assert.False(result!.Submitted);
                    Assert.True(result.SerialProgressPersisted);
                    Assert.Equal(LabelCraftErrorCode.SpoolerSubmitFailed, result.ErrorCode);

                    // UI MUST reload persisted progress (0103 -> next 0104), NOT show stale 0101!
                    Assert.Equal("0104", window.SerialStartBox.Text);
                    Assert.Contains("A-0103-X", window.SerialProgressHint.Text);
                    Assert.Contains("发送失败", window.StatusBarText.Text);
                    Assert.Contains("脱机/缺纸", window.StatusBarText.Text);

                    // Error sanitization: no sensitive paths or stack traces in UI
                    Assert.DoesNotContain(@"C:\Users\secret", window.StatusBarText.Text, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("at LabelCraft.Printing", window.StatusBarText.Text, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain(@"C:\Users\secret", window.LastNotificationMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    Assert.DoesNotContain("at LabelCraft.Printing", window.LastNotificationMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                    // Operator decides to manually re-enter 0101 after fixing printer
                    backend.StatusByPrinter["Zebra-Line1"].IsOnline = true;
                    backend.StatusByPrinter["Zebra-Line1"].HasError = false;
                    backend.StatusByPrinter["Zebra-Line1"].StatusText = "就绪";
                    backend.SubmitHandler = job => new PrintSubmitResult
                    {
                        Submitted = true,
                        ErrorCode = LabelCraftErrorCode.None,
                        RowsSubmitted = job.Rows.Count
                    };

                    window.SerialStartBox.Text = "0101";
                    var retry = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(retry);
                    Assert.True(retry!.Submitted);
                    Assert.Contains("已发送", window.StatusBarText.Text);
                    Assert.Contains("就绪", window.StatusBarText.Text);
                });

                // File on disk must have progress 103
                var reopened = await repo.LoadAsync(templatePath, TestContext.Current.CancellationToken);
                Assert.Equal(103L, reopened.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task ValidationFailuresAndUnavailableSelectedPrinter_BlockBeforeSubmitAndLeaveFileUnchanged()
        {
            // TC-UI-14 & TC-UI-04: required/fixed-length field failure + unavailable selected printer + read-only file
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "validation-block.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 100);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);
                var hashBefore = ComputeSha256(templatePath);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");
                backend.MediaByPrinter["Offline-Printer"] = new PrinterMediaInfo
                {
                    PrinterName = "Offline-Printer",
                    IsAvailable = false,
                    PaperSizeAvailable = false
                };
                backend.StatusByPrinter["Offline-Printer"] = new PrinterStatusInfo
                {
                    PrinterName = "Offline-Printer",
                    IsOnline = false,
                    HasError = true,
                    StatusText = "脱机/不可用"
                };

                RunOnStaThread(() =>
                {
                    var window = CreateWindow(backend, config, new[] { "Zebra-Line1", "Offline-Printer" });
                    window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();

                    // 1. Empty required field PN -> FieldRequiredEmpty, no submit, file unchanged
                    window.GetManualInputBox("f_pn")!.Text = string.Empty;
                    var r1 = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(r1);
                    Assert.False(r1!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.FieldRequiredEmpty, r1.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(hashBefore, ComputeSha256(templatePath));

                    // 2. Wrong fixed length for LOTNO -> FieldLengthMismatch, no submit, file unchanged
                    window.GetManualInputBox("f_pn")!.Text = "P123-8801A";
                    window.GetManualInputBox("f_lot")!.Text = "1234567"; // 7 chars, needs 8
                    var r2 = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(r2);
                    Assert.False(r2!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.FieldLengthMismatch, r2.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(hashBefore, ComputeSha256(templatePath));

                    // 3. Unavailable selected printer -> PrinterInvalid, no submit, file unchanged
                    window.GetManualInputBox("f_lot")!.Text = "261210A1";
                    window.PrinterCombo.SelectedItem = "Offline-Printer";
                    Assert.Contains("不可用", window.PrinterStatusText.Text);
                    var r3 = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(r3);
                    Assert.False(r3!.Submitted);
                    Assert.Equal(LabelCraftErrorCode.PrinterInvalid, r3.ErrorCode);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(hashBefore, ComputeSha256(templatePath));
                });

                // 4. Read-only .albl file -> SerialStateWriteFailed, no submit, file unchanged
                File.SetAttributes(templatePath, FileAttributes.ReadOnly);
                try
                {
                    RunOnStaThread(() =>
                    {
                        var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                        window.OpenTemplateFileAsync(templatePath).GetAwaiter().GetResult();
                        window.PrinterCombo.SelectedItem = "Zebra-Line1";
                        window.ModeSerialRadio.IsChecked = true;
                        window.SerialStartBox.Text = "0101";
                        window.SerialCountBox.Text = "2";
                        window.CopiesPerSerialBox.Text = "1";

                        var r4 = window.ExecutePrintAsync().GetAwaiter().GetResult();
                        Assert.NotNull(r4);
                        Assert.False(r4!.Submitted);
                        Assert.False(r4.SerialProgressPersisted);
                        Assert.Equal(LabelCraftErrorCode.SerialStateWriteFailed, r4.ErrorCode);
                        Assert.Empty(backend.SubmittedJobs);
                        Assert.Equal(hashBefore, ComputeSha256(templatePath));
                        Assert.DoesNotContain(tempDir, window.StatusBarText.Text, StringComparison.OrdinalIgnoreCase);
                    });
                }
                finally
                {
                    File.SetAttributes(templatePath, FileAttributes.Normal);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public async Task Reentrancy_WhilePrintInFlight_DuplicateButtonClickAndF9_SubmitsOnlyOneJobWithManualStart()
        {
            // T2.2-RC1 review fix: REQ-PRT-02 & TC-UI-14
            // While ExecutePrintAsync is awaiting an in-flight print job, duplicate PrintNowBtn clicks
            // and F9 key events MUST NOT re-enter and submit a second job with the same manual start number.
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "reentrancy.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 100);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");

                var firstJobEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseFirstJob = new TaskCompletionSource<PrintSubmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                var submitCalls = 0;

                backend.SubmitAsyncHandler = async (job, ct) =>
                {
                    var callNum = Interlocked.Increment(ref submitCalls);
                    if (callNum == 1)
                    {
                        firstJobEntered.TrySetResult(true);
                        return await releaseFirstJob.Task;
                    }

                    return new PrintSubmitResult
                    {
                        Submitted = true,
                        ErrorCode = LabelCraftErrorCode.None,
                        RowsSubmitted = job.Rows.Count
                    };
                };

                try
                {
                    RunOnStaDispatcher(async () =>
                    {
                        var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                        await window.OpenTemplateFileAsync(templatePath);

                        window.ModeSerialRadio.IsChecked = true;
                        window.SerialStartBox.Text = "0042";
                        window.SerialCountBox.Text = "2";
                        window.CopiesPerSerialBox.Text = "1";

                        // Trigger first print via real WPF PrintNowBtn Click routed event
                        window.PrintNowBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, window.PrintNowBtn));

                        // Wait until first print reaches backend.SubmitAsync (still unfinished)
                        await firstJobEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        var buttonEnabledWhilePrinting = window.PrintNowBtn.IsEnabled;

                        // While first print is still in-flight, trigger duplicate PrintNowBtn click, real F9 KeyDown, and direct ExecutePrintAsync
                        window.PrintNowBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, window.PrintNowBtn));
                        var source = new TestPresentationSource(window);
                        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F9)
                        {
                            RoutedEvent = UIElement.KeyDownEvent
                        });
                        var duplicateDirect = await window.ExecutePrintAsync();

                        // Release first print job and wait for UI completion & restoration
                        releaseFirstJob.SetResult(new PrintSubmitResult
                        {
                            Submitted = true,
                            ErrorCode = LabelCraftErrorCode.None,
                            RowsSubmitted = 2
                        });

                        await WaitUntilAsync(() => window.PrintNowBtn.IsEnabled && window.SerialStartBox.Text == "0044");
                        // Give any erroneously queued second job time to hit backend if reentrancy had occurred
                        await Task.Delay(80);

                        Assert.False(buttonEnabledWhilePrinting);
                        Assert.Null(duplicateDirect);
                        Assert.Single(backend.SubmittedJobs);
                        Assert.Equal("A-0042-X", backend.SubmittedJobs[0].Rows[0].Slots[0]!.FieldValues["f_sn"]);
                        Assert.Equal("A-0043-X", backend.SubmittedJobs[0].Rows[1].Slots[0]!.FieldValues["f_sn"]);
                        Assert.True(window.PrintNowBtn.IsEnabled);
                        Assert.Contains("已发送", window.StatusBarText.Text);

                        // After first print completes, a subsequent F9 press works and prints next serial 0044
                        window.SerialCountBox.Text = "1";
                        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F9)
                        {
                            RoutedEvent = UIElement.KeyDownEvent
                        });
                        await WaitUntilAsync(() => backend.SubmittedJobs.Count == 2 && window.PrintNowBtn.IsEnabled && window.SerialStartBox.Text == "0045");
                        Assert.Equal("A-0044-X", backend.SubmittedJobs[1].Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    });

                    var reopened = await repo.LoadAsync(templatePath, TestContext.Current.CancellationToken);
                    Assert.Equal(44L, reopened.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                }
                finally
                {
                    releaseFirstJob.TrySetCanceled(TestContext.Current.CancellationToken);
                    await Task.Delay(30, TestContext.Current.CancellationToken);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch (IOException) { }
                }
            }
        }

        [Fact]
        public async Task Reentrancy_SpoolerRejectionAndException_RestoreInteraction_AndPreserveSerialProgress()
        {
            // T2.2-RC1 review fix: verify completion/failure/exception paths all restore PrintNowBtn & reentrancy guard,
            // while keeping serial progress persisted on spooler rejection (REQ-PRT-02, TC-UI-06).
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var templatePath = Path.Combine(tempDir, "reentrancy-fail.albl");
                var loaded = CreateTestTemplate(lastUsedSerial: 100);
                await repo.SaveTemplateAsync(templatePath, loaded, null, TestContext.Current.CancellationToken);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");

                // Part 1: Spooler rejection path
                var rejectEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseReject = new TaskCompletionSource<PrintSubmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                backend.SubmitAsyncHandler = async (job, ct) =>
                {
                    rejectEntered.TrySetResult(true);
                    return await releaseReject.Task;
                };

                try
                {
                    RunOnStaDispatcher(async () =>
                    {
                        var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                        await window.OpenTemplateFileAsync(templatePath);

                        window.ModeSerialRadio.IsChecked = true;
                        window.SerialStartBox.Text = "0042";
                        window.SerialCountBox.Text = "1";
                        window.CopiesPerSerialBox.Text = "1";

                        var source = new TestPresentationSource(window);
                        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F9)
                        {
                            RoutedEvent = UIElement.KeyDownEvent
                        });

                        await rejectEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        var buttonEnabledWhilePrinting = window.PrintNowBtn.IsEnabled;

                        // Second F9 while first is blocked must be ignored
                        window.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.F9)
                        {
                            RoutedEvent = UIElement.KeyDownEvent
                        });

                        releaseReject.SetResult(new PrintSubmitResult
                        {
                            Submitted = false,
                            ErrorCode = LabelCraftErrorCode.SpoolerSubmitFailed,
                            ErrorMessage = "Spooler rejected"
                        });

                        await WaitUntilAsync(() => window.PrintNowBtn.IsEnabled && window.SerialStartBox.Text == "0043");
                        await Task.Delay(50);

                        Assert.False(buttonEnabledWhilePrinting);
                        Assert.Single(backend.SubmittedJobs);
                        Assert.True(window.PrintNowBtn.IsEnabled);
                        Assert.Equal("0043", window.SerialStartBox.Text);
                        Assert.Contains("发送失败", window.StatusBarText.Text);

                        // Part 2: Post-persistence cancellation path (SubmitAsync throws OperationCanceledException after persisting 0043)
                        backend.SubmitAsyncHandler = (_, _) => Task.FromException<PrintSubmitResult>(new OperationCanceledException("Simulated cancellation"));
                        var canceledResult = await window.ExecutePrintAsync();
                        Assert.NotNull(canceledResult);
                        Assert.False(canceledResult!.Submitted);
                        Assert.True(canceledResult.SerialProgressPersisted);
                        Assert.True(window.PrintNowBtn.IsEnabled);
                        Assert.Equal("0044", window.SerialStartBox.Text);
                        Assert.Contains("不确定", window.StatusBarText.Text);
                        Assert.Contains("已保存", window.StatusBarText.Text);

                        // Verify printing works again after exception recovery
                        backend.SubmitAsyncHandler = (job, _) => Task.FromResult(new PrintSubmitResult
                        {
                            Submitted = true,
                            ErrorCode = LabelCraftErrorCode.None,
                            RowsSubmitted = job.Rows.Count
                        });
                        var recovered = await window.ExecutePrintAsync();
                        Assert.NotNull(recovered);
                        Assert.True(recovered!.Submitted);
                        Assert.True(window.PrintNowBtn.IsEnabled);
                    });
                }
                finally
                {
                    releaseReject.TrySetCanceled(TestContext.Current.CancellationToken);
                    await Task.Delay(30, TestContext.Current.CancellationToken);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch (IOException) { }
                }
            }
        }

        [Fact]
        public async Task TemplateSwitchDuringInFlightPrint_DoesNotOverwriteNewTemplateUiOrState()
        {
            // T2.2-RC1 review fix: switching templates while an async print is in-flight MUST NOT
            // overwrite the newly active template's UI/runtime state after await returns.
            var tempDir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var pathA = Path.Combine(tempDir, "templateA.albl");
                var loadedA = CreateTestTemplate(lastUsedSerial: 100);
                loadedA.Template.Name = "TemplateA";
                loadedA.RuntimeState.LastManualValues["f_pn"] = "PN-AAA";
                await repo.SaveTemplateAsync(pathA, loadedA, null, TestContext.Current.CancellationToken);

                var pathB = Path.Combine(tempDir, "templateB.albl");
                var loadedB = CreateTestTemplate(lastUsedSerial: 500);
                loadedB.Template.Name = "TemplateB";
                loadedB.RuntimeState.LastManualValues["f_pn"] = "PN-BBB";
                await repo.SaveTemplateAsync(pathB, loadedB, null, TestContext.Current.CancellationToken);

                var config = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                var backend = CreateReadyBackend("Zebra-Line1");

                var jobAEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var releaseJobA = new TaskCompletionSource<PrintSubmitResult>(TaskCreationOptions.RunContinuationsAsynchronously);
                backend.SubmitAsyncHandler = async (job, ct) =>
                {
                    jobAEntered.TrySetResult(true);
                    return await releaseJobA.Task;
                };

                try
                {
                    RunOnStaDispatcher(async () =>
                    {
                        var window = CreateWindow(backend, config, new[] { "Zebra-Line1" });
                    Assert.Empty(window.CurrentLoaded!.Template.Elements);
                    Assert.Empty(window.CurrentLoaded.Template.Fields);
                    window.LoadDemoSampleTemplateForTest();
                        await window.OpenTemplateFileAsync(pathA);

                        window.ModeSerialRadio.IsChecked = true;
                        window.SerialStartBox.Text = "0101";
                        window.SerialCountBox.Text = "2";
                        window.CopiesPerSerialBox.Text = "1";

                        var printATask = window.ExecutePrintAsync();
                        await jobAEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        var buttonEnabledWhilePrinting = window.PrintNowBtn.IsEnabled;

                        // Switch to Template B while Template A's print is still awaiting backend
                        var openedB = await window.OpenTemplateFileAsync(pathB);
                        Assert.True(openedB);
                        Assert.Equal("TemplateB", window.CurrentLoaded!.Template.Name);
                        Assert.Equal("PN-BBB", window.GetManualInputBox("f_pn")!.Text);
                        Assert.Equal("0501", window.SerialStartBox.Text);

                        // Complete Template A's print
                        releaseJobA.SetResult(new PrintSubmitResult
                        {
                            Submitted = true,
                            ErrorCode = LabelCraftErrorCode.None,
                            RowsSubmitted = 2
                        });
                        var resultA = await printATask;
                        Assert.NotNull(resultA);
                        Assert.True(resultA!.Submitted);

                        // Template B MUST remain active and untouched in UI!
                        Assert.False(buttonEnabledWhilePrinting);
                        Assert.True(window.PrintNowBtn.IsEnabled);
                        Assert.Equal("TemplateB", window.CurrentLoaded!.Template.Name);
                        Assert.Equal("PN-BBB", window.GetManualInputBox("f_pn")!.Text);
                        Assert.Equal("0501", window.SerialStartBox.Text);
                    });

                    // Template A on disk persisted 102; Template B on disk remains 500
                    var diskA = await repo.LoadAsync(pathA, TestContext.Current.CancellationToken);
                    var diskB = await repo.LoadAsync(pathB, TestContext.Current.CancellationToken);
                    Assert.Equal(102L, diskA.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                    Assert.Equal(500L, diskB.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                }
                finally
                {
                    releaseJobA.TrySetCanceled(TestContext.Current.CancellationToken);
                    await Task.Delay(30, TestContext.Current.CancellationToken);
                }
            }
            finally
            {
                if (Directory.Exists(tempDir))
                {
                    try { Directory.Delete(tempDir, true); } catch (IOException) { }
                }
            }
        }
    }
}
