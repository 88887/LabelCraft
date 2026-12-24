using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class DesignModeAndTemplateSaveTests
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

        private sealed class TrackingTemplateLockProvider : ITemplateLockProvider
        {
            private readonly ITemplateLockProvider _inner = new CrossProcessTemplateLockProvider();
            public List<string> AcquiredPaths { get; } = new();

            public async Task<IDisposable> AcquireAsync(string templatePath, TimeSpan timeout, CancellationToken ct = default)
            {
                var lease = await _inner.AcquireAsync(templatePath, timeout, ct);
                AcquiredPaths.Add(Path.GetFullPath(templatePath));
                return lease;
            }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeTestBackend";
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, PrinterStatusInfo> StatusByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<PrintJobContext> SubmittedJobs { get; } = new();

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
                SubmittedJobs.Add(job);
                return Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraftErrorCode.None,
                    RowsSubmitted = job.Rows.Count
                });
            }
        }

        private static void RunOnStaThread(Func<Task> asyncAction)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                var dispatcher = Dispatcher.CurrentDispatcher;
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(dispatcher));
                var frame = new DispatcherFrame();

                async void Execute()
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

                dispatcher.BeginInvoke(new Action(Execute));
                Dispatcher.PushFrame(frame);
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
            var dir = Path.Combine(AppContext.BaseDirectory, "test-scratch", "T2_1_RC1_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static void SafeDeleteDir(string dir)
        {
            if (!Directory.Exists(dir)) return;
            try
            {
                foreach (var file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(dir, recursive: true);
            }
            catch
            {
            }
        }

        private static string ComputeSha256Hex(string filePath)
        {
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(filePath);
            return Convert.ToHexString(sha.ComputeHash(fs));
        }

        private static LoadedTemplate BuildSampleTemplate(string name = "T21Sample", string lastPn = "PN-1001", long lastSerial = 100)
        {
            var tplId = Guid.NewGuid();
            var loaded = new LoadedTemplate
            {
                Manifest = new TemplateManifest
                {
                    SchemaVersion = TemplateManifest.CurrentSchemaVersion,
                    TemplateId = tplId
                },
                Template = new LabelTemplate
                {
                    SchemaVersion = TemplateManifest.CurrentSchemaVersion,
                    TemplateId = tplId,
                    Name = name,
                    Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1, ColumnGapMm = 0 },
                    CalibrationOffset = new PrintOffset { OffsetXMm = 0.5, OffsetYMm = -0.3 },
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
                            Id = "f_sn",
                            DisplayName = "流水号",
                            SourceType = FieldSourceType.SerialNumber,
                            SerialRule = new SerialRule
                            {
                                Prefix = "A-",
                                Suffix = string.Empty,
                                DigitLength = 4,
                                InitialStart = 1
                            }
                        }
                    },
                    Elements = new List<LabelElement>
                    {
                        new TextElement
                        {
                            Id = "el_pn",
                            XMm = 4,
                            YMm = 4,
                            WidthMm = 70,
                            HeightMm = 10,
                            FontFamily = "Arial",
                            FontSizePt = 10,
                            Segments = new List<DataSegment> { DataSegment.Fixed("PN: "), DataSegment.Field("f_pn") }
                        },
                        new BarcodeElement
                        {
                            Id = "el_bc",
                            XMm = 4,
                            YMm = 18,
                            WidthMm = 70,
                            HeightMm = 18,
                            Symbology = BarcodeSymbology.Code128,
                            Segments = new List<DataSegment> { DataSegment.Field("f_pn"), DataSegment.Fixed("-"), DataSegment.Field("f_sn") }
                        }
                    }
                }
            };

            loaded.RuntimeState.LastManualValues["f_pn"] = lastPn;
            loaded.RuntimeState.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = lastSerial,
                RulePrefixSnapshot = "A-",
                RuleSuffixSnapshot = string.Empty,
                RuleDigitLengthSnapshot = 4
            };

            return loaded;
        }

        private static byte[] CreateMinimalPngBytes()
        {
            using var bmp = new SkiaSharp.SKBitmap(8, 8);
            bmp.Erase(SkiaSharp.SKColors.Black);
            using var img = SkiaSharp.SKImage.FromBitmap(bmp);
            using var data = img.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        [Fact]
        public void TC_UI_01a_02a_DefaultDesignMode_PasswordlessToggle_DailyReadOnlyAndUnsavedPrintGate()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgPath = Path.Combine(dir, "config.json");
                    var cfgSvc = new LocalAppConfigService(cfgPath);
                    var repo = new AlblTemplateRepository();
                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra-A"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-A",
                        IsAvailable = true,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50,
                        DpiX = 203,
                        DpiY = 203
                    };
                    backend.StatusByPrinter["Zebra-A"] = new PrinterStatusInfo
                    {
                        PrinterName = "Zebra-A",
                        IsOnline = true,
                        StatusText = "就绪"
                    };

                    var tplPath = Path.Combine(dir, "A.albl");
                    await repo.SaveTemplateAsync(tplPath, BuildSampleTemplate());
                    var originalHash = ComputeSha256Hex(tplPath);

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        // TC-UI-01a: Default startup directly enters Design Mode without password
                        Assert.True(win.IsDesignModeForTest);
                        Assert.Equal(Visibility.Visible, win.DesignerPanel.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.DailyPrintPanel.Visibility);
                        Assert.Equal(Visibility.Visible, win.NewTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.SaveTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.SaveAsBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.PageSetupBtn.Visibility);
                        Assert.Null(win.FindName("FieldManagerBtn"));
                        Assert.Equal(Visibility.Visible, win.LeftDataSourceManageBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.MigrationWizardBtn.Visibility);
                        Assert.Equal("模板设计模式", win.ModeBadgeText.Text);
                        Assert.Equal("返回日常打印", win.ToggleModeBtn.Content as string);
                        Assert.Contains("模板设计", win.Title);
                        Assert.DoesNotContain("已解锁", win.Title);
                        Assert.DoesNotContain("免登录", win.Title);
                        Assert.DoesNotContain("需密码", win.Title);

                        Assert.True(await win.OpenTemplateFileAsync(tplPath));
                        var initialElementCount = win.CurrentLoaded!.Template.Elements.Count;

                        // TC-UI-02a: Click ToggleModeBtn -> switch to Daily Print Mode (read-only)
                        win.ToggleModeBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Assert.False(win.IsDesignModeForTest);
                        Assert.Equal(Visibility.Visible, win.DailyPrintPanel.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.DesignerPanel.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.SaveTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.SaveAsBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, win.PageSetupBtn.Visibility);
                        Assert.Equal("日常打印模式", win.ModeBadgeText.Text);
                        Assert.Equal("进入设计模式", win.ToggleModeBtn.Content as string);

                        // Read-only guard in daily mode
                        win.InvokeDailyReadOnlyGuardCheck_AddText();
                        Assert.Equal(initialElementCount, win.CurrentLoaded.Template.Elements.Count);
                        Assert.False(await win.SaveCurrentTemplateForTestAsync());
                        Assert.False(await win.SaveAsTemplateForTestAsync(Path.Combine(dir, "blocked.albl")));
                        Assert.False(File.Exists(Path.Combine(dir, "blocked.albl")));
                        Assert.Equal(originalHash, ComputeSha256Hex(tplPath));

                        // Click ToggleModeBtn again -> passwordless switch back to Design Mode
                        win.ToggleModeBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Assert.True(win.IsDesignModeForTest);
                        Assert.Equal(Visibility.Collapsed, win.DailyPrintPanel.Visibility);
                        Assert.Equal(Visibility.Visible, win.DesignerPanel.Visibility);
                        Assert.Equal(Visibility.Visible, win.SaveTemplateBtn.Visibility);
                        Assert.Equal(Visibility.Visible, win.SaveAsBtn.Visibility);
                        Assert.Equal("模板设计模式", win.ModeBadgeText.Text);
                        Assert.Equal("返回日常打印", win.ToggleModeBtn.Content as string);

                        // Make an unsaved design modification, switch to daily mode -> ExecutePrintAsync blocked by save gate
                        win.InvokeDailyReadOnlyGuardCheck_AddText();
                        Assert.True(win.HandleCanvasMouseDownForTest(new LabelCraft.Desktop.Services.CanvasPoint(25, 25), new LabelCraft.Desktop.Services.CanvasSize(400, 250), isCtrlPressed: false));
                        Assert.Equal(initialElementCount + 1, win.CurrentLoaded.Template.Elements.Count);
                        win.ToggleModeBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Assert.False(win.IsDesignModeForTest);

                        var blockedPrint = await win.ExecutePrintAsync();
                        Assert.NotNull(blockedPrint);
                        Assert.False(blockedPrint!.Submitted);
                        Assert.Empty(backend.SubmittedJobs);
                        Assert.Contains("未保存", win.LastNotificationMessage ?? string.Empty);

                        // Switch back to Design Mode passwordless and save the edit cleanly
                        win.ToggleModeBtn.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                        Assert.True(win.IsDesignModeForTest);
                        Assert.True(await win.SaveCurrentTemplateForTestAsync());
                        Assert.NotEqual(originalHash, ComputeSha256Hex(tplPath));
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_FILE_01_06_SaveWithEmbeddedImage_ManualValuesAndSerialProgress_AcquiresLockAndReopensAfterOriginalImageDeleted()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var repo = new AlblTemplateRepository();
                    var lockProvider = new TrackingTemplateLockProvider();
                    var backend = new FakePrintBackend();
                    var tplPath = Path.Combine(dir, "A.albl");
                    await repo.SaveTemplateAsync(tplPath, BuildSampleTemplate("ImgTpl", "PN-SAVE-01", 100));

                    var logoPath = Path.Combine(dir, "logo.png");
                    var pngBytes = CreateMinimalPngBytes();
                    File.WriteAllBytes(logoPath, pngBytes);

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        lockProvider: lockProvider,
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(await win.OpenTemplateFileAsync(tplPath));
                        Assert.True(win.IsDesignModeForTest);

                        // Import logo twice to verify deduplication & UI element creation
                        Assert.True(win.ImportImageElementFromFileForTest(logoPath));
                        Assert.Single(win.CurrentLoaded!.Assets);
                        var assetName = win.CurrentLoaded.Assets.Keys.Single();

                        // Save overwrites A.albl through cross-process lock
                        lockProvider.AcquiredPaths.Clear();
                        Assert.True(await win.SaveCurrentTemplateForTestAsync());
                        Assert.Contains(Path.GetFullPath(tplPath), lockProvider.AcquiredPaths, StringComparer.OrdinalIgnoreCase);
                        Assert.Empty(Directory.GetFiles(dir, "*.albl.tmp"));

                        // Delete external logo and copy A.albl to another directory
                        File.Delete(logoPath);
                        var copiedDir = Path.Combine(dir, "other-pc");
                        Directory.CreateDirectory(copiedDir);
                        var copiedPath = Path.Combine(copiedDir, "A_copied.albl");
                        File.Copy(tplPath, copiedPath);

                        // Reopen copied .albl in a fresh MainWindow in daily print mode
                        var win2 = new MainWindow(
                            repository: repo,
                            configService: new LocalAppConfigService(Path.Combine(copiedDir, "config-b.json")),
                            backend: backend,
                            installedPrintersProvider: () => new[] { "Zebra-B" },
                            clock: new FixedClock(new DateTime(2026, 12, 11, 10, 5, 0)),
                            logger: new FakeDiagnosticLogger(),
                            suppressModalDialogs: true);

                        try
                        {
                            Assert.True(await win2.OpenTemplateFileAsync(copiedPath));
                            Assert.Single(win2.CurrentLoaded!.Assets);
                            Assert.True(win2.CurrentLoaded.Assets.ContainsKey(assetName));
                            Assert.Equal(pngBytes, win2.CurrentLoaded.Assets[assetName]);
                            Assert.Equal("PN-SAVE-01", win2.GetManualInputBox("f_pn")!.Text);
                            Assert.Equal("0101", win2.SerialStartBox.Text);
                            Assert.Equal(100, win2.CurrentLoaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                            Assert.Contains(win2.CurrentLoaded.Template.Elements, e => e is ImageElement img && img.AssetFileName == assetName);
                        }
                        finally
                        {
                            win2.Close();
                        }
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_FILE_02_03_07_SaveAsIndependentCopy_LocalPrinterMemoryDoesNotPolluteTemplate_AndRenamePreservesState()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgPathA = Path.Combine(dir, "config-pc-a.json");
                    var cfgA = new LocalAppConfigService(cfgPathA);
                    var repo = new AlblTemplateRepository();
                    var lockProvider = new TrackingTemplateLockProvider();
                    var backend = new FakePrintBackend();
                    foreach (var p in new[] { "Zebra-A", "TSC-B" })
                    {
                        backend.MediaByPrinter[p] = new PrinterMediaInfo
                        {
                            PrinterName = p,
                            IsAvailable = true,
                            PaperSizeAvailable = true,
                            PaperWidthMm = 80,
                            PaperHeightMm = 50,
                            DpiX = 203,
                            DpiY = 203
                        };
                        backend.StatusByPrinter[p] = new PrinterStatusInfo
                        {
                            PrinterName = p,
                            IsOnline = true,
                            StatusText = "就绪"
                        };
                    }

                    var fileA = Path.Combine(dir, "A.albl");
                    var fileCopy = Path.Combine(dir, "A_copy.albl");
                    await repo.SaveTemplateAsync(fileA, BuildSampleTemplate("OrigTpl", "PN-ORIG", 100));

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgA,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A", "TSC-B" },
                        lockProvider: lockProvider,
                        clock: new FixedClock(new DateTime(2026, 12, 11, 11, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        var origTemplateId = win.CurrentLoaded!.Template.TemplateId;

                        // Print once in daily print mode with default selected Zebra-A (FixedContent so serial progress stays 100)
                        // -> Zebra-A must be remembered in local config even when already index 0, and NOT inside .albl
                        win.SetDesignMode(false);
                        Assert.Equal("Zebra-A", win.PrinterCombo.SelectedItem as string);
                        win.ModeFixedRadio.IsChecked = true;
                        win.FixedQtyBox.Text = "1";
                        var origPrint = await win.ExecutePrintAsync();
                        Assert.NotNull(origPrint);
                        Assert.True(origPrint!.Submitted);
                        Assert.Equal("Zebra-A", cfgA.GetRememberedPrinter(origTemplateId.ToString("N")));

                        // Switch to Design Mode and Save As A_copy.albl
                        win.SetDesignMode(true);
                        Assert.True(win.IsDesignModeForTest);
                        lockProvider.AcquiredPaths.Clear();
                        Assert.True(await win.SaveAsTemplateForTestAsync(fileCopy));
                        Assert.Contains(Path.GetFullPath(fileCopy), lockProvider.AcquiredPaths, StringComparer.OrdinalIgnoreCase);
                        Assert.Contains("A_copy.albl", win.Title, StringComparison.OrdinalIgnoreCase);

                        // Save As copy must have an independent TemplateId so local printer binding does not collide with A.albl
                        var copyTemplateId = win.CurrentLoaded!.Template.TemplateId;
                        Assert.NotEqual(origTemplateId, copyTemplateId);

                        // Verify neither A.albl nor A_copy.albl contains local printer names
                        foreach (var path in new[] { fileA, fileCopy })
                        {
                            using var zip = ZipFile.OpenRead(path);
                            foreach (var entry in zip.Entries.Where(e => e.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase)))
                            {
                                using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
                                var text = reader.ReadToEnd();
                                Assert.DoesNotContain("Zebra-A", text, StringComparison.OrdinalIgnoreCase);
                                Assert.DoesNotContain("TSC-B", text, StringComparison.OrdinalIgnoreCase);
                            }
                        }

                        // Switch back to daily print mode on A_copy.albl, pick TSC-B, and print 2 serial labels (101, 102)
                        win.SetDesignMode(false);
                        win.PrinterCombo.SelectedItem = "TSC-B";
                        win.ModeSerialRadio.IsChecked = true;
                        win.SerialStartBox.Text = "0101";
                        win.SerialCountBox.Text = "2";
                        win.CopiesPerSerialBox.Text = "1";

                        var printRes = await win.ExecutePrintAsync();
                        Assert.NotNull(printRes);
                        Assert.True(printRes!.Submitted);

                        // Verify A_copy.albl progress is 102, while A.albl progress is still 100 and printer is still Zebra-A
                        var reloadedCopy = await repo.LoadAsync(fileCopy);
                        var reloadedOrig = await repo.LoadAsync(fileA);
                        Assert.Equal(102, reloadedCopy.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.Equal(100, reloadedOrig.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.Equal("Zebra-A", cfgA.GetRememberedPrinter(origTemplateId.ToString("N")));
                        Assert.Equal("TSC-B", cfgA.GetRememberedPrinter(copyTemplateId.ToString("N")));

                        // TC-FILE-02: Rename and move A.albl -> B.albl on same PC preserves serial progress, inputs, offset, and printer
                        var movedDir = Path.Combine(dir, "moved");
                        Directory.CreateDirectory(movedDir);
                        var movedPath = Path.Combine(movedDir, "B.albl");
                        File.Move(fileA, movedPath);

                        Assert.True(await win.OpenTemplateFileAsync(movedPath));
                        Assert.Equal("0101", win.SerialStartBox.Text);
                        Assert.Equal("PN-ORIG", win.GetManualInputBox("f_pn")!.Text);
                        Assert.Equal(0.5, win.CurrentLoaded!.Template.CalibrationOffset.OffsetXMm);
                        Assert.Equal(-0.3, win.CurrentLoaded.Template.CalibrationOffset.OffsetYMm);
                        Assert.Equal("Zebra-A", win.PrinterCombo.SelectedItem as string);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_FILE_09_ExternalOverwrite_DirectlyAdoptsNewProgressAndInputsWithoutConfirmationBlock()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var repo = new AlblTemplateRepository();
                    var backend = new FakePrintBackend();
                    var fileA = Path.Combine(dir, "A.albl");

                    await repo.SaveTemplateAsync(fileA, BuildSampleTemplate("ExtTpl", "OLD-PN", 100));

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 11, 10, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        Assert.Equal("OLD-PN", win.GetManualInputBox("f_pn")!.Text);
                        Assert.Equal("0101", win.SerialStartBox.Text);

                        // External replacement overwrites A.albl with progress 250 and new manual input
                        await repo.SaveTemplateAsync(fileA, BuildSampleTemplate("ExtTpl", "EXT-PN-250", 250));

                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        Assert.Equal("EXT-PN-250", win.GetManualInputBox("f_pn")!.Text);
                        Assert.Equal("0251", win.SerialStartBox.Text);
                        Assert.Equal(Visibility.Collapsed, win.SerialRuleConfirmBanner.Visibility);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void TC_FILE_04_05_06_SaveAndSaveAsFailure_PreservesOriginalFileHash_DoesNotClaimSuccess_AndSanitizesError()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var repo = new AlblTemplateRepository();
                    var backend = new FakePrintBackend();
                    var fileA = Path.Combine(dir, "A.albl");
                    var fileB = Path.Combine(dir, "B_readonly.albl");

                    await repo.SaveTemplateAsync(fileA, BuildSampleTemplate("SafeA", "PN-A", 100));
                    await repo.SaveTemplateAsync(fileB, BuildSampleTemplate("SafeB", "PN-B", 200));

                    var hashA = ComputeSha256Hex(fileA);
                    var hashB = ComputeSha256Hex(fileB);

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 11, 20, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        var origId = win.CurrentLoaded!.Template.TemplateId;
                        Assert.True(win.IsDesignModeForTest);
                        var origTitle = win.Title;

                        // 1. Read-only overwrite Save must fail cleanly, preserve fileA hash, and NOT claim success
                        File.SetAttributes(fileA, FileAttributes.ReadOnly);
                        Assert.False(await win.SaveCurrentTemplateForTestAsync());
                        Assert.Equal(hashA, ComputeSha256Hex(fileA));
                        Assert.DoesNotContain("已覆盖保存", win.StatusBarText.Text);
                        Assert.Contains("保存失败", win.StatusBarText.Text);
                        Assert.DoesNotContain(dir, win.LastNotificationMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                        // 2. Read-only Save As target must fail cleanly, preserve fileB hash, and NOT switch current file/TemplateId/Title
                        File.SetAttributes(fileB, FileAttributes.ReadOnly);
                        Assert.False(await win.SaveAsTemplateForTestAsync(fileB));
                        Assert.Equal(hashB, ComputeSha256Hex(fileB));
                        Assert.Equal(origId, win.CurrentLoaded.Template.TemplateId);
                        Assert.Equal(origTitle, win.Title);
                        Assert.DoesNotContain("已另存为", win.StatusBarText.Text);
                        Assert.Contains("另存为失败", win.StatusBarText.Text);
                        Assert.DoesNotContain(dir, win.LastNotificationMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        private static FakePrintBackend CreateReadyBackend(params string[] printers)
        {
            var backend = new FakePrintBackend();
            foreach (var p in printers)
            {
                backend.MediaByPrinter[p] = new PrinterMediaInfo
                {
                    PrinterName = p,
                    IsAvailable = true,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80,
                    PaperHeightMm = 50,
                    DpiX = 203,
                    DpiY = 203
                };
                backend.StatusByPrinter[p] = new PrinterStatusInfo
                {
                    PrinterName = p,
                    IsOnline = true,
                    StatusText = "就绪"
                };
            }
            return backend;
        }

        private static void WriteHigherSchemaVersionAlbl(string filePath, int schemaVersion)
        {
            using var fs = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false);
            var manifestEntry = zip.CreateEntry("manifest.json");
            using (var w = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
            {
                w.Write($"{{\"schemaVersion\":{schemaVersion},\"templateId\":\"{Guid.NewGuid()}\"}}");
            }
            var templateEntry = zip.CreateEntry("template.json");
            using (var w = new StreamWriter(templateEntry.Open(), new UTF8Encoding(false)))
            {
                w.Write($"{{\"schemaVersion\":{schemaVersion},\"templateId\":\"{Guid.NewGuid()}\",\"name\":\"Future\"}}");
            }
        }

        [Fact]
        public void T2_1_RC1_DesignerOverwriteSave_PreservesConcurrentPrintProgress_42To43_AndSamePathSaveAs()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var repo = new AlblTemplateRepository();
                    var lockProvider = new TrackingTemplateLockProvider();
                    var backend = CreateReadyBackend("Zebra-A");
                    var clock = new FixedClock(new DateTime(2026, 12, 11, 12, 0, 0));
                    var logger = new FakeDiagnosticLogger();

                    var fileA = Path.Combine(dir, "A.albl");
                    var initial = BuildSampleTemplate("ConcurrentTpl", "PN-OLD", 42);
                    var origId = initial.Template.TemplateId;
                    await repo.SaveTemplateAsync(fileA, initial);

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        lockProvider: lockProvider,
                        clock: clock,
                        logger: logger,
                        suppressModalDialogs: true);

                    try
                    {
                        // A loads template at progress 42 and unlocks Design Mode
                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        Assert.Equal(42, win.CurrentLoaded!.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.True(win.IsDesignModeForTest);

                        // B simulates concurrent locked print advancing progress 42 -> 43 and updating LastManualValues
                        var otherPipeline = new PrintPipeline(
                            repository: repo,
                            lockProvider: lockProvider,
                            backend: backend,
                            clock: clock,
                            logger: logger);
                        var printB1 = await otherPipeline.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = fileA,
                            PrinterName = "Zebra-A",
                            PersistManualInputs = true,
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.SerialIncrement,
                                SerialCount = 1,
                                CopiesPerSerial = 1,
                                ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "PN-FROM-B" }
                            }
                        });
                        Assert.True(printB1.Submitted);

                        var afterB1 = await repo.LoadAsync(fileA);
                        Assert.Equal(43, afterB1.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                        // A modifies design and overwrites via SaveCurrentTemplateAsync
                        win.CurrentLoaded!.Template.Elements.Add(new TextElement
                        {
                            Id = "el_added_by_a",
                            XMm = 4,
                            YMm = 38,
                            WidthMm = 40,
                            HeightMm = 8,
                            FontFamily = "Arial",
                            FontSizePt = 9,
                            Segments = new List<DataSegment> { DataSegment.Fixed("DESIGN-EDIT-1") }
                        });
                        Assert.True(await win.SaveCurrentTemplateForTestAsync());

                        var afterSaveA1 = await repo.LoadAsync(fileA);
                        Assert.Equal(origId, afterSaveA1.Manifest.TemplateId);
                        Assert.Contains(afterSaveA1.Template.Elements, e => e.Id == "el_added_by_a");
                        Assert.Equal(43, afterSaveA1.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.Equal("PN-FROM-B", afterSaveA1.RuntimeState.LastManualValues["f_pn"]);
                        Assert.Equal(43, win.CurrentLoaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                        // B prints again advancing 43 -> 44
                        var printB2 = await otherPipeline.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = fileA,
                            PrinterName = "Zebra-A",
                            PersistManualInputs = true,
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.SerialIncrement,
                                SerialCount = 1,
                                CopiesPerSerial = 1,
                                ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "PN-FROM-B2" }
                            }
                        });
                        Assert.True(printB2.Submitted);

                        // A modifies design and uses Save As targeting the SAME path
                        win.CurrentLoaded.Template.Elements.Add(new TextElement
                        {
                            Id = "el_added_by_a2",
                            XMm = 46,
                            YMm = 38,
                            WidthMm = 30,
                            HeightMm = 8,
                            FontFamily = "Arial",
                            FontSizePt = 9,
                            Segments = new List<DataSegment> { DataSegment.Fixed("DESIGN-EDIT-2") }
                        });
                        Assert.True(await win.SaveAsTemplateForTestAsync(fileA));

                        var afterSamePathSaveAs = await repo.LoadAsync(fileA);
                        Assert.Equal(origId, afterSamePathSaveAs.Manifest.TemplateId);
                        Assert.Contains(afterSamePathSaveAs.Template.Elements, e => e.Id == "el_added_by_a2");
                        Assert.Equal(44, afterSamePathSaveAs.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.Equal("PN-FROM-B2", afterSamePathSaveAs.RuntimeState.LastManualValues["f_pn"]);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void T2_1_RC1_DesignerOverwriteSave_PreservesManuallyLoweredSerialProgress_42To10_NoMaxHeuristic()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var repo = new AlblTemplateRepository();
                    var lockProvider = new TrackingTemplateLockProvider();
                    var backend = CreateReadyBackend("Zebra-A");
                    var clock = new FixedClock(new DateTime(2026, 12, 11, 12, 5, 0));
                    var logger = new FakeDiagnosticLogger();

                    var fileA = Path.Combine(dir, "A_lower.albl");
                    await repo.SaveTemplateAsync(fileA, BuildSampleTemplate("LowerTpl", "PN-OLD", 42));

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        lockProvider: lockProvider,
                        clock: clock,
                        logger: logger,
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        Assert.True(win.IsDesignModeForTest);

                        // B prints with manually lowered start number 10 (per REQ-PRT-02 lower start overwrites disk progress to 10)
                        var otherPipeline = new PrintPipeline(
                            repository: repo,
                            lockProvider: lockProvider,
                            backend: backend,
                            clock: clock,
                            logger: logger);
                        var printB = await otherPipeline.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = fileA,
                            PrinterName = "Zebra-A",
                            PersistManualInputs = true,
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.SerialIncrement,
                                SerialCount = 1,
                                CopiesPerSerial = 1,
                                ManualSerialStarts = new Dictionary<string, long> { ["f_sn"] = 10 },
                                ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "PN-REPRINT" }
                            }
                        });
                        Assert.True(printB.Submitted);

                        win.CurrentLoaded!.Template.CalibrationOffset.OffsetXMm = 1.25;
                        Assert.True(await win.SaveCurrentTemplateForTestAsync());

                        var reloaded = await repo.LoadAsync(fileA);
                        Assert.Equal(1.25, reloaded.Template.CalibrationOffset.OffsetXMm);
                        Assert.Equal(10, reloaded.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.Equal("PN-REPRINT", reloaded.RuntimeState.LastManualValues["f_pn"]);
                        Assert.Equal("0011", win.SerialStartBox.Text);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void T2_1_RC1_DesignerOverwriteSave_ReconcilesLastManualValues_FieldChanges_AndSerialRuleChange()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var repo = new AlblTemplateRepository();
                    var lockProvider = new TrackingTemplateLockProvider();
                    var backend = CreateReadyBackend("Zebra-A");
                    var clock = new FixedClock(new DateTime(2026, 12, 11, 12, 10, 0));
                    var logger = new FakeDiagnosticLogger();

                    var fileA = Path.Combine(dir, "A_fields.albl");
                    var initial = BuildSampleTemplate("FieldsTpl", "PN-INIT", 42);
                    initial.Template.Fields.Add(new TemplateField
                    {
                        Id = "f_lot",
                        DisplayName = "批次号",
                        SourceType = FieldSourceType.ManualInput,
                        IsRequired = false
                    });
                    initial.Template.Fields.Add(new TemplateField
                    {
                        Id = "f_sn2",
                        DisplayName = "副流水号",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule { Prefix = "B-", DigitLength = 4, InitialStart = 1 }
                    });
                    initial.RuntimeState.LastManualValues["f_lot"] = "LOT-INIT";
                    initial.RuntimeState.SerialProgressMap["f_sn2"] = new SerialProgress
                    {
                        LastUsedNumber = 7,
                        RulePrefixSnapshot = "B-",
                        RuleSuffixSnapshot = string.Empty,
                        RuleDigitLengthSnapshot = 4
                    };
                    await repo.SaveTemplateAsync(fileA, initial);

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        lockProvider: lockProvider,
                        clock: clock,
                        logger: logger,
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        Assert.True(win.IsDesignModeForTest);

                        // B prints updating f_pn, f_lot, f_sn (->43), f_sn2 (->8)
                        var otherPipeline = new PrintPipeline(
                            repository: repo,
                            lockProvider: lockProvider,
                            backend: backend,
                            clock: clock,
                            logger: logger);
                        var printB = await otherPipeline.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = fileA,
                            PrinterName = "Zebra-A",
                            PersistManualInputs = true,
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.SerialIncrement,
                                SerialCount = 1,
                                CopiesPerSerial = 1,
                                ResolvedManualInputs = new Dictionary<string, string>
                                {
                                    ["f_pn"] = "PN-FROM-B",
                                    ["f_lot"] = "LOT-FROM-B"
                                }
                            }
                        });
                        Assert.True(printB.Submitted);

                        // A modifies fields: removes f_lot & f_sn2, adds f_extra, changes f_sn prefix A- -> Z-
                        var updatedFields = win.CurrentLoaded!.Template.Fields
                            .Where(f => f.Id != "f_lot" && f.Id != "f_sn2")
                            .ToList();
                        updatedFields.Add(new TemplateField
                        {
                            Id = "f_extra",
                            DisplayName = "备注",
                            SourceType = FieldSourceType.ManualInput,
                            IsRequired = false
                        });
                        var snField = updatedFields.Single(f => f.Id == "f_sn");
                        snField.SerialRule!.Prefix = "Z-";
                        Assert.True(win.ApplyFieldDefinitionsForTest(updatedFields));

                        Assert.True(await win.SaveCurrentTemplateForTestAsync());

                        var reloaded = await repo.LoadAsync(fileA);
                        Assert.Equal("PN-FROM-B", reloaded.RuntimeState.LastManualValues["f_pn"]);
                        Assert.False(reloaded.RuntimeState.LastManualValues.ContainsKey("f_lot"));
                        Assert.False(reloaded.RuntimeState.LastManualValues.ContainsKey("f_extra"));
                        Assert.False(reloaded.RuntimeState.SerialProgressMap.ContainsKey("f_sn2"));

                        Assert.True(reloaded.RuntimeState.SerialProgressMap.TryGetValue("f_sn", out var snProg));
                        Assert.Equal(43, snProg!.LastUsedNumber);
                        Assert.Equal("A-", snProg.RulePrefixSnapshot);
                        Assert.True(SerialRuleChangeEvaluator.RequiresManualConfirmation(
                            reloaded.Template.Fields.Single(f => f.Id == "f_sn"),
                            reloaded.RuntimeState));
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void T2_1_RC1_DesignerOverwriteSave_ExternalReplaceOrCorruptedOrHigherVersion_FailsClosedAndPreservesDiskFile()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var repo = new AlblTemplateRepository();
                    var lockProvider = new TrackingTemplateLockProvider();
                    var backend = CreateReadyBackend("Zebra-A");
                    var clock = new FixedClock(new DateTime(2026, 12, 11, 12, 15, 0));
                    var logger = new FakeDiagnosticLogger();

                    var fileA = Path.Combine(dir, "A_ext.albl");
                    var initial = BuildSampleTemplate("OrigA", "PN-A", 42);
                    var origId = initial.Template.TemplateId;
                    await repo.SaveTemplateAsync(fileA, initial);

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        lockProvider: lockProvider,
                        clock: clock,
                        logger: logger,
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        Assert.True(win.IsDesignModeForTest);
                        win.CurrentLoaded!.Template.CalibrationOffset.OffsetXMm = 2.0;

                        // 1. External replacement with DIFFERENT TemplateId (REQ-FILE-02) must fail-closed on Save AND same-path Save As
                        await repo.SaveTemplateAsync(fileA, BuildSampleTemplate("ExternalOther", "PN-EXT", 250));
                        var hashExtDiffId = ComputeSha256Hex(fileA);

                        Assert.False(await win.SaveCurrentTemplateForTestAsync());
                        Assert.Equal(hashExtDiffId, ComputeSha256Hex(fileA));
                        Assert.Contains("保存失败", win.StatusBarText.Text);
                        Assert.DoesNotContain(dir, win.LastNotificationMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                        Assert.False(await win.SaveAsTemplateForTestAsync(fileA));
                        Assert.Equal(hashExtDiffId, ComputeSha256Hex(fileA));

                        // 2. External design modification with SAME TemplateId must also fail-closed
                        var sameIdModifiedDesign = BuildSampleTemplate("OrigA_ModifiedExternally", "PN-A", 42);
                        sameIdModifiedDesign.Manifest.TemplateId = origId;
                        sameIdModifiedDesign.Template.TemplateId = origId;
                        sameIdModifiedDesign.Template.Page.LabelWidthMm = 90;
                        await repo.SaveTemplateAsync(fileA, sameIdModifiedDesign);
                        var hashExtSameId = ComputeSha256Hex(fileA);

                        Assert.False(await win.SaveCurrentTemplateForTestAsync());
                        Assert.Equal(hashExtSameId, ComputeSha256Hex(fileA));

                        // 3. External corruption must fail-closed and preserve bytes
                        File.WriteAllText(fileA, "NOT-A-VALID-ZIP-FILE");
                        var hashCorrupt = ComputeSha256Hex(fileA);

                        Assert.False(await win.SaveCurrentTemplateForTestAsync());
                        Assert.Equal(hashCorrupt, ComputeSha256Hex(fileA));
                        Assert.DoesNotContain(dir, win.LastNotificationMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);

                        // 4. External higher schemaVersion must fail-closed and preserve bytes
                        WriteHigherSchemaVersionAlbl(fileA, 99);
                        var hashFuture = ComputeSha256Hex(fileA);

                        Assert.False(await win.SaveCurrentTemplateForTestAsync());
                        Assert.Equal(hashFuture, ComputeSha256Hex(fileA));
                        Assert.Contains("TemplateVersionUnsupported", win.StatusBarText.Text);
                        Assert.DoesNotContain(dir, win.LastNotificationMessage ?? string.Empty, StringComparison.OrdinalIgnoreCase);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }

        [Fact]
        public void T2_1_RC1_SaveAsDifferentPath_InheritsLatestDiskProgress_KeepsIdentityIsolation_AndCorruptSourceFailsClosed()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnStaThread(async () =>
                {
                    var cfgSvc = new LocalAppConfigService(Path.Combine(dir, "config.json"));
                    var repo = new AlblTemplateRepository();
                    var lockProvider = new TrackingTemplateLockProvider();
                    var backend = CreateReadyBackend("Zebra-A");
                    var clock = new FixedClock(new DateTime(2026, 12, 11, 12, 20, 0));
                    var logger = new FakeDiagnosticLogger();

                    var fileA = Path.Combine(dir, "A_src.albl");
                    var fileCopy = Path.Combine(dir, "A_copy.albl");
                    var fileBlockedCopy = Path.Combine(dir, "A_blocked_copy.albl");

                    var initial = BuildSampleTemplate("SrcTpl", "PN-OLD", 42);
                    var origId = initial.Template.TemplateId;
                    await repo.SaveTemplateAsync(fileA, initial);

                    var win = new MainWindow(
                        repository: repo,
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-A" },
                        lockProvider: lockProvider,
                        clock: clock,
                        logger: logger,
                        suppressModalDialogs: true);

                    try
                    {
                        Assert.True(await win.OpenTemplateFileAsync(fileA));
                        Assert.True(win.IsDesignModeForTest);

                        // B prints A_src.albl advancing 42 -> 43 and updating PN
                        var otherPipeline = new PrintPipeline(
                            repository: repo,
                            lockProvider: lockProvider,
                            backend: backend,
                            clock: clock,
                            logger: logger);
                        var printB = await otherPipeline.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = fileA,
                            PrinterName = "Zebra-A",
                            PersistManualInputs = true,
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.SerialIncrement,
                                SerialCount = 1,
                                CopiesPerSerial = 1,
                                ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "PN-LATEST" }
                            }
                        });
                        Assert.True(printB.Submitted);
                        var hashABeforeSaveAs = ComputeSha256Hex(fileA);

                        // A modifies design and Save As to different path A_copy.albl
                        win.CurrentLoaded!.Template.CalibrationOffset.OffsetYMm = 0.8;
                        Assert.True(await win.SaveAsTemplateForTestAsync(fileCopy));

                        // Original A_src.albl untouched
                        Assert.Equal(hashABeforeSaveAs, ComputeSha256Hex(fileA));

                        // Copy has independent TemplateId, A's design edit, and latest saved progress 43 + PN-LATEST
                        var reloadedCopy = await repo.LoadAsync(fileCopy);
                        Assert.NotEqual(origId, reloadedCopy.Manifest.TemplateId);
                        Assert.Equal(0.8, reloadedCopy.Template.CalibrationOffset.OffsetYMm);
                        Assert.Equal(43, reloadedCopy.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.Equal("PN-LATEST", reloadedCopy.RuntimeState.LastManualValues["f_pn"]);

                        // Printing A_copy.albl advances A_copy to 44 without touching A_src (still 43)
                        var printCopy = await otherPipeline.ExecuteAsync(new PrintPipelineRequest
                        {
                            TemplatePath = fileCopy,
                            PrinterName = "Zebra-A",
                            PersistManualInputs = true,
                            Plan = new PrintExecutionPlan
                            {
                                Mode = PrintMode.SerialIncrement,
                                SerialCount = 1,
                                CopiesPerSerial = 1,
                                ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "PN-COPY" }
                            }
                        });
                        Assert.True(printCopy.Submitted);
                        Assert.Equal(44, (await repo.LoadAsync(fileCopy)).RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                        Assert.Equal(43, (await repo.LoadAsync(fileA)).RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                        // Corrupt current source file (A_copy.albl) -> Save As to new path must fail-closed and not create target
                        File.WriteAllText(fileCopy, "CORRUPT-SOURCE");
                        var corruptHash = ComputeSha256Hex(fileCopy);
                        Assert.False(await win.SaveAsTemplateForTestAsync(fileBlockedCopy));
                        Assert.False(File.Exists(fileBlockedCopy));
                        Assert.Equal(corruptHash, ComputeSha256Hex(fileCopy));
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                SafeDeleteDir(dir);
            }
        }
    }
}
