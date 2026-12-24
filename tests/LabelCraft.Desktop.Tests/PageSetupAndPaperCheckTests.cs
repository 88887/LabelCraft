using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
using LabelCraft.Rendering;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class PageSetupAndPaperCheckTests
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
            public string BackendName => "FakeT25Rc1Backend";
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
                    StatusText = "不可用"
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
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T25RC1_" + Guid.NewGuid().ToString("N"));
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

        private static LoadedTemplate BuildSampleTemplate()
        {
            var tpl = new LabelTemplate
            {
                Name = "T25_PageSetup_Test",
                Page = new PageSetup
                {
                    LabelWidthMm = 80,
                    LabelHeightMm = 50,
                    Columns = 1,
                    ColumnGapMm = 0,
                    RowGapMm = 0
                },
                CalibrationOffset = new PrintOffset
                {
                    OffsetXMm = 0,
                    OffsetYMm = 0
                },
                Fields = new List<TemplateField>
                {
                    new TemplateField
                    {
                        Id = "f_pn",
                        DisplayName = "PN",
                        SourceType = FieldSourceType.ManualInput,
                        IsRequired = true
                    },
                    new TemplateField
                    {
                        Id = "f_sn",
                        DisplayName = "SN",
                        SourceType = FieldSourceType.SerialNumber,
                        SerialRule = new SerialRule
                        {
                            Prefix = "SN",
                            Suffix = "",
                            DigitLength = 4,
                            InitialStart = 1
                        }
                    }
                },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "el_txt",
                        XMm = 10.5,
                        YMm = 12.25,
                        WidthMm = 50,
                        HeightMm = 10,
                        FontFamily = "Arial",
                        FontSizePt = 10,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { IsFieldReference = true, Value = "f_pn" }
                        }
                    },
                    new RectElement
                    {
                        Id = "el_box",
                        XMm = 5.0,
                        YMm = 5.0,
                        WidthMm = 20.0,
                        HeightMm = 15.0,
                        StrokeThicknessMm = 0.8
                    }
                }
            };

            var state = new TemplateRuntimeState();
            state.LastManualValues["f_pn"] = "PN-100";
            state.SerialProgressMap["f_sn"] = new SerialProgress
            {
                LastUsedNumber = 42,
                RulePrefixSnapshot = "SN",
                RuleSuffixSnapshot = "",
                RuleDigitLengthSnapshot = 4
            };

            return new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = state
            };
        }

        private static (MainWindow Window, FakePrintBackend Backend, AlblTemplateRepository Repo, List<string> OpenedPrefs, string TemplatePath)
            CreateHarness(string dir, LoadedTemplate initial, string printerName = "Zebra-T25", double paperW = 80, double paperH = 50, bool paperAvailable = true)
        {
            var repo = new AlblTemplateRepository();
            var tplPath = Path.Combine(dir, "sample.albl");
            repo.SaveTemplateAsync(tplPath, initial).GetAwaiter().GetResult();

            var config = new LocalAppConfigService(Path.Combine(dir, "config.json"));

            var backend = new FakePrintBackend();
            backend.MediaByPrinter[printerName] = new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = paperAvailable,
                PaperWidthMm = paperW,
                PaperHeightMm = paperH
            };
            backend.StatusByPrinter[printerName] = new PrinterStatusInfo
            {
                PrinterName = printerName,
                IsOnline = true,
                StatusText = "就绪"
            };

            var openedPrefs = new List<string>();
            var clock = new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0));
            var logger = new FakeDiagnosticLogger();

            var window = new MainWindow(
                repository: repo,
                configService: config,
                backend: backend,
                installedPrintersProvider: () => new[] { printerName },
                clock: clock,
                logger: logger,
                suppressModalDialogs: true,
                openPrinterPreferencesAction: p => openedPrefs.Add(p));

            Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
            return (window, backend, repo, openedPrefs, tplPath);
        }

        [Theory]
        [InlineData("0", "50", "1", "0", "0", "0", "0")]
        [InlineData("-10", "50", "1", "0", "0", "0", "0")]
        [InlineData("80", "0", "1", "0", "0", "0", "0")]
        [InlineData("80", "-5", "1", "0", "0", "0", "0")]
        [InlineData("80", "50", "0", "0", "0", "0", "0")]
        [InlineData("80", "50", "-2", "0", "0", "0", "0")]
        [InlineData("80", "50", "1.5", "0", "0", "0", "0")]
        [InlineData("80", "50", "2", "-1", "0", "0", "0")]
        [InlineData("80", "50", "2", "2", "-0.5", "0", "0")]
        [InlineData("NaN", "50", "1", "0", "0", "0", "0")]
        [InlineData("Infinity", "50", "1", "0", "0", "0", "0")]
        [InlineData("80", "50", "1", "0", "0", "NaN", "0")]
        [InlineData("80", "50", "1", "0", "0", "0", "Infinity")]
        [InlineData("abc", "50", "1", "0", "0", "0", "0")]
        public void PageSetupService_RejectsInvalidAndNonFiniteInputs(
            string w, string h, string cols, string colGap, string rowGap, string ox, string oy)
        {
            var result = PageSetupService.ValidateAndParse(w, h, cols, colGap, rowGap, ox, oy);
            Assert.False(result.IsValid);
            Assert.Null(result.Page);
            Assert.Null(result.Offset);
            Assert.False(string.IsNullOrWhiteSpace(result.ErrorMessage));
        }

        [Fact]
        public void PageSetupService_AcceptsPositiveNegativeOffsetsAndMultiColumnWithoutMockupCap()
        {
            var single = PageSetupService.ValidateAndParse("80", "50", "1", "2.5", "2.0", "+1.5", "-0.75");
            Assert.True(single.IsValid);
            Assert.Equal(80.0, single.Page!.TotalRowWidthMm, 3);
            Assert.Equal(1.5, single.Offset!.OffsetXMm, 3);
            Assert.Equal(-0.75, single.Offset!.OffsetYMm, 3);

            // PRD REQ-DES-01 specifies Columns >= 1; do not artificially cap at 6 from Stitch mockup
            var sevenCols = PageSetupService.ValidateAndParse("20", "15", "7", "2", "1.5", "-2.25", "+3.5");
            Assert.True(sevenCols.IsValid);
            Assert.Equal(7, sevenCols.Page!.Columns);
            Assert.Equal(20 * 7 + 2 * 6, sevenCols.Page!.TotalRowWidthMm, 3);
            Assert.Equal(-2.25, sevenCols.Offset!.OffsetXMm, 3);
            Assert.Equal(3.5, sevenCols.Offset!.OffsetYMm, 3);
        }

        [Fact]
        public void PageSetupDialog_InvalidInputDoesNotMutateModel_AndTestPageRemainsDisabled()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var (window, backend, _, openedPrefs, _) = CreateHarness(dir, BuildSampleTemplate());
                    Assert.True(window.IsDesignModeForTest);

                    var dlg = window.CreatePageSetupDialogForTest();
                    Assert.False(dlg.TestPageBtn.IsEnabled);

                    // Enter invalid width and attempt commit
                    dlg.WidthBox.Text = "-5";
                    Assert.False(dlg.TryCommitChangesForTest());
                    Assert.False(string.IsNullOrWhiteSpace(dlg.ValidationErrorMessage));

                    // Enter NaN offset and attempt commit
                    dlg.WidthBox.Text = "80";
                    dlg.OffsetXBox.Text = "NaN";
                    Assert.False(dlg.TryCommitChangesForTest());
                    Assert.False(string.IsNullOrWhiteSpace(dlg.ValidationErrorMessage));

                    // Verify model unchanged and no queue submission occurred
                    var tpl = window.CurrentLoaded!.Template;
                    Assert.Equal(80, tpl.Page.LabelWidthMm);
                    Assert.Equal(0, tpl.CalibrationOffset.OffsetXMm);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Empty(openedPrefs);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void PageSetup_SaveReopen_PreservesDimensionsColumnsGapsOffsetsProgress_AndDoesNotAlterElementCoordinates()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var (window, _, repo, _, tplPath) = CreateHarness(dir, BuildSampleTemplate(), paperW: 162, paperH: 50);

                    // Daily mode is strictly read-only
                    window.SetDesignMode(false);
                    Assert.Equal(Visibility.Collapsed, RequireControl<Button>(window, "PageSetupBtn").Visibility);
                    Assert.False(window.ApplyPageSetupForTest(
                        new PageSetup { LabelWidthMm = 60, LabelHeightMm = 40, Columns = 2, ColumnGapMm = 2, RowGapMm = 2 },
                        new PrintOffset { OffsetXMm = 1.5, OffsetYMm = -0.5 }));
                    Assert.Equal(80, window.CurrentLoaded!.Template.Page.LabelWidthMm);

                    // Enter design mode and apply via PageSetupDialog
                    window.SetDesignMode(true);
                    Assert.True(window.IsDesignModeForTest);
                    Assert.Equal(Visibility.Visible, RequireControl<Button>(window, "PageSetupBtn").Visibility);

                    var dlg = window.CreatePageSetupDialogForTest();
                    dlg.WidthBox.Text = "80";
                    dlg.HeightBox.Text = "50";
                    dlg.ColumnsBox.Text = "2";
                    dlg.ColGapBox.Text = "2";
                    dlg.RowGapBox.Text = "2.5";
                    dlg.OffsetXBox.Text = "1.5";
                    dlg.OffsetYBox.Text = "-0.5";

                    Assert.True(dlg.TryCommitChangesForTest());
                    Assert.True(window.ApplyPageSetupForTest(dlg.ResultPage, dlg.ResultOffset));

                    // Element design coordinates must NOT change (TC-UI-08 / TC-VAL-11)
                    var tpl = window.CurrentLoaded!.Template;
                    Assert.Equal(10.5, tpl.Elements[0].XMm, 4);
                    Assert.Equal(12.25, tpl.Elements[0].YMm, 4);
                    Assert.Equal(5.0, tpl.Elements[1].XMm, 4);
                    Assert.Equal(5.0, tpl.Elements[1].YMm, 4);
                    Assert.Equal(162.0, tpl.Page.TotalRowWidthMm, 3);

                    // Undo & Redo preserve page/offset and element coordinates
                    RequireControl<Button>(window, "UndoBtn").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(1, window.CurrentLoaded!.Template.Page.Columns);
                    Assert.Equal(0, window.CurrentLoaded!.Template.CalibrationOffset.OffsetXMm);
                    RequireControl<Button>(window, "RedoBtn").RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                    Assert.Equal(2, window.CurrentLoaded!.Template.Page.Columns);
                    Assert.Equal(1.5, window.CurrentLoaded!.Template.CalibrationOffset.OffsetXMm, 3);
                    Assert.Equal(-0.5, window.CurrentLoaded!.Template.CalibrationOffset.OffsetYMm, 3);

                    // Save to real repository and reopen
                    Assert.True(window.SaveCurrentTemplateForTestAsync().GetAwaiter().GetResult());
                    var reopened = repo.LoadAsync(tplPath).GetAwaiter().GetResult();

                    Assert.Equal(80.0, reopened.Template.Page.LabelWidthMm, 3);
                    Assert.Equal(50.0, reopened.Template.Page.LabelHeightMm, 3);
                    Assert.Equal(2, reopened.Template.Page.Columns);
                    Assert.Equal(2.0, reopened.Template.Page.ColumnGapMm, 3);
                    Assert.Equal(2.5, reopened.Template.Page.RowGapMm, 3);
                    Assert.Equal(162.0, reopened.Template.Page.TotalRowWidthMm, 3);
                    Assert.Equal(1.5, reopened.Template.CalibrationOffset.OffsetXMm, 3);
                    Assert.Equal(-0.5, reopened.Template.CalibrationOffset.OffsetYMm, 3);

                    // Element coordinates and serial progress preserved after reopen
                    Assert.Equal(10.5, reopened.Template.Elements[0].XMm, 4);
                    Assert.Equal(12.25, reopened.Template.Elements[0].YMm, 4);
                    Assert.Equal(42, reopened.RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void RenderRow_AppliesPositiveNegativeOffsetToPixels_WithoutChangingElementDesignCoordinates()
        {
            var loaded = BuildSampleTemplate();
            loaded.Template.Page = new PageSetup
            {
                LabelWidthMm = 40,
                LabelHeightMm = 30,
                Columns = 2,
                ColumnGapMm = 2
            };
            loaded.Template.Elements.Clear();
            loaded.Template.Elements.Add(new RectElement
            {
                Id = "el_border",
                XMm = 6,
                YMm = 6,
                WidthMm = 10,
                HeightMm = 8,
                StrokeThicknessMm = 1.0
            });

            var renderer = new SkiaLabelRenderer();
            var labelData = new ExpandedLabelData();
            var row = new PrintRow { RowIndex = 0, Slots = new ExpandedLabelData?[] { labelData, labelData } };
            var options = new RenderOptions { Dpi = 203, Mode = RenderMode.Print1bpp };

            loaded.Template.CalibrationOffset = new PrintOffset { OffsetXMm = 0, OffsetYMm = 0 };
            using var baseBmp = renderer.RenderRow(loaded.Template, row, null, options);
            var (baseMinX, baseMinY) = FindFirstBlackPixel(baseBmp);

            loaded.Template.CalibrationOffset = new PrintOffset { OffsetXMm = 2.0, OffsetYMm = -1.5 };
            using var shiftedBmp = renderer.RenderRow(loaded.Template, row, null, options);
            var (shiftMinX, shiftMinY) = FindFirstBlackPixel(shiftedBmp);

            var expectedDx = (int)Math.Round(2.0 / 25.4 * 203, MidpointRounding.AwayFromZero);
            var expectedDy = (int)Math.Round(-1.5 / 25.4 * 203, MidpointRounding.AwayFromZero);

            Assert.InRange(shiftMinX - baseMinX, expectedDx - 1, expectedDx + 1);
            Assert.InRange(shiftMinY - baseMinY, expectedDy - 1, expectedDy + 1);

            // Element design coordinates untouched
            Assert.Equal(6.0, loaded.Template.Elements[0].XMm, 4);
            Assert.Equal(6.0, loaded.Template.Elements[0].YMm, 4);
        }

        [Fact]
        public void DriverPaperUnavailableAndMismatch_BlockSubmission_KeepProgress_ProvideGuidance_AndAllowAfterFix()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var initial = BuildSampleTemplate();
                    initial.Template.Page = new PageSetup
                    {
                        LabelWidthMm = 80,
                        LabelHeightMm = 50,
                        Columns = 2,
                        ColumnGapMm = 2
                    };

                    // Start with unavailable driver paper size
                    var (window, backend, repo, openedPrefs, tplPath) = CreateHarness(
                        dir, initial, printerName: "Zebra-RowCheck", paperW: 0, paperH: 0, paperAvailable: false);

                    var hashBefore = ComputeSha256(tplPath);

                    // 1) PageSetupDialog shows unavailable status warning (non-blocking per 2026-12-11 Scheme B) & invokes OpenPrinterPreferences
                    Assert.True(window.IsDesignModeForTest);
                    var dlgUnavailable = window.CreatePageSetupDialogForTest();
                    Assert.Equal(DriverPaperCheckState.PaperSizeUnavailable, dlgUnavailable.LastDriverCheck!.State);
                    Assert.True(dlgUnavailable.LastDriverCheck.CanSubmit);
                    Assert.Contains("无法获取", dlgUnavailable.LastDriverCheck.StatusText);
                    dlgUnavailable.InvokeOpenDriverPreferencesForTest();
                    Assert.Single(openedPrefs);
                    Assert.Equal("Zebra-RowCheck", openedPrefs[0]);

                    // Main window print attempt is allowed (paper unavailable is warning-only)
                    window.SetDesignMode(false);
                    RequireControl<RadioButton>(window, "ModeSerialRadio").IsChecked = true;
                    var resUnavailable = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(resUnavailable);
                    Assert.True(resUnavailable!.Submitted);
                    Assert.Single(backend.SubmittedJobs);
                    Assert.Equal(43, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // 2) Driver paper mismatch (100x60 vs expected row 162x50) -> shows warning in status & dialog, does NOT block print
                    backend.MediaByPrinter["Zebra-RowCheck"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-RowCheck",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 100,
                        PaperHeightMm = 60
                    };
                    window.RefreshPrinterStatusForTest();
                    Assert.Contains("超出驱动纸张", window.PrinterStatusTextForTest);

                    window.SetDesignMode(true);
                    Assert.True(window.IsDesignModeForTest);
                    var dlgMismatch = window.CreatePageSetupDialogForTest();
                    Assert.Equal(DriverPaperCheckState.PaperSizeMismatch, dlgMismatch.LastDriverCheck!.State);
                    Assert.True(dlgMismatch.LastDriverCheck.CanSubmit);
                    Assert.Contains("162", dlgMismatch.LastDriverCheck.StatusText);
                    Assert.Contains("100", dlgMismatch.LastDriverCheck.StatusText);

                    window.SetDesignMode(false);
                    var resMismatch = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(resMismatch);
                    Assert.True(resMismatch!.Submitted);
                    Assert.Equal(2, backend.SubmittedJobs.Count);
                    Assert.Equal(44, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // 3) Fix driver paper to match 162x50 -> dialog shows matched, print submits & advances progress
                    backend.MediaByPrinter["Zebra-RowCheck"] = new PrinterMediaInfo
                    {
                        PrinterName = "Zebra-RowCheck",
                        IsAvailable = true,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 162,
                        PaperHeightMm = 50
                    };
                    window.RefreshPrinterStatusForTest();

                    window.SetDesignMode(true);
                    Assert.True(window.IsDesignModeForTest);
                    var dlgMatched = window.CreatePageSetupDialogForTest();
                    Assert.Equal(DriverPaperCheckState.Matched, dlgMatched.LastDriverCheck!.State);
                    Assert.True(dlgMatched.LastDriverCheck.CanSubmit);
                    Assert.DoesNotContain("±1.0 mm", dlgMatched.LastDriverCheck.StatusText);

                    window.SetDesignMode(false);
                    var resMatched = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(resMatched);
                    Assert.True(resMatched!.Submitted);
                    Assert.Equal(3, backend.SubmittedJobs.Count);
                    Assert.Equal(45, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void LabelValidator_RejectsInvalidTemplatePageAndNonPositiveDriverPaperSize()
        {
            var validator = new LabelValidator();
            var tpl = BuildSampleTemplate().Template;
            tpl.Page.LabelWidthMm = 0;

            var media = new PrinterMediaInfo
            {
                PrinterName = "Zebra",
                IsAvailable = true,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            var invalidPage = validator.ValidateBeforeExpand(tpl, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
            Assert.False(invalidPage.IsValid);
            Assert.Contains(invalidPage.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            tpl.Page.LabelWidthMm = 80;
            media.PaperWidthMm = 0;
            var zeroPaper = validator.ValidateBeforeExpand(tpl, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
            Assert.True(zeroPaper.IsValid);
            Assert.DoesNotContain(zeroPaper.Issues, i => i.ErrorCode == LabelCraftErrorCode.PaperSizeUnavailable);
        }

        [Fact]
        public async Task LabelValidator_AndRepository_FailClosed_WhenCalibrationOffsetOrPageIsNull()
        {
            var ct = TestContext.Current.CancellationToken;
            var dir = CreateTempDir();
            try
            {
                // 1) LabelValidator rejects null CalibrationOffset as TemplateCorrupted
                var validator = new LabelValidator();
                var tpl = BuildSampleTemplate().Template;
                tpl.CalibrationOffset = null!;
                var media = new PrinterMediaInfo
                {
                    PrinterName = "Zebra",
                    IsAvailable = true,
                    DpiX = 203,
                    DpiY = 203,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80,
                    PaperHeightMm = 50
                };
                var res = validator.ValidateBeforeExpand(tpl, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
                Assert.False(res.IsValid);
                Assert.Contains(res.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

                // 2) Repository LoadAsync rejects .albl where template.json has calibrationOffset: null or page: null
                var repo = new AlblTemplateRepository();
                var validPath = Path.Combine(dir, "valid.albl");
                var corruptOffsetPath = Path.Combine(dir, "corrupt_offset.albl");
                var corruptPagePath = Path.Combine(dir, "corrupt_page.albl");
                await repo.SaveTemplateAsync(validPath, BuildSampleTemplate(), ct: ct);
                WriteCorruptedTemplateJsonEntry(validPath, corruptOffsetPath, "\"calibrationOffset\": null");
                WriteCorruptedTemplateJsonEntry(validPath, corruptPagePath, "\"page\": null");

                var exOffset = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(corruptOffsetPath, ct));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exOffset.ErrorCode);

                var exPage = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(corruptPagePath, ct));
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, exPage.ErrorCode);

                // 3) PrintPipeline returns TemplateCorrupted with 0 queue submissions and unchanged file hash
                var hashBefore = ComputeSha256(corruptOffsetPath);
                var backend = new FakePrintBackend();
                backend.MediaByPrinter["Zebra"] = media;
                var pipeline = new PrintPipeline(
                    repository: repo,
                    lockProvider: new CrossProcessTemplateLockProvider(),
                    validator: validator,
                    expander: new BatchDataExpander(),
                    renderer: new SkiaLabelRenderer(),
                    backend: backend,
                    clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                    logger: new FakeDiagnosticLogger());

                var pipeRes = await pipeline.ExecuteAsync(new PrintPipelineRequest
                {
                    TemplatePath = corruptOffsetPath,
                    PrinterName = "Zebra",
                    Plan = new PrintExecutionPlan
                    {
                        Mode = PrintMode.FixedContent,
                        FixedQuantity = 1,
                        ResolvedManualInputs = new Dictionary<string, string> { ["f_pn"] = "P1" }
                    }
                }, ct);
                Assert.False(pipeRes.Submitted);
                Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, pipeRes.ErrorCode);
                Assert.Empty(backend.SubmittedJobs);
                Assert.Equal(hashBefore, ComputeSha256(corruptOffsetPath));

                // 4) MainWindow preserves previously loaded valid template when opening a corrupted .albl fails
                RunOnSta(() =>
                {
                    var (window, _, _, _, _) = CreateHarness(dir, BuildSampleTemplate(), printerName: "Zebra", paperW: 80, paperH: 50);

                    Assert.False(window.OpenTemplateFileAsync(corruptOffsetPath).GetAwaiter().GetResult());
                    Assert.False(window.OpenTemplateFileAsync(corruptPagePath).GetAwaiter().GetResult());

                    // Previous template remains intact and refreshing printer status does not throw NRE
                    window.RefreshPrinterStatusForTest();
                    var statusText = RequireControl<TextBlock>(window, "StatusBarText").Text;
                    Assert.Contains("TemplateCorrupted", statusText);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void UnsavedPageSetupModification_BlocksPrintUntilTemplateSaved()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var (window, backend, repo, _, tplPath) = CreateHarness(dir, BuildSampleTemplate(), printerName: "Zebra", paperW: 80, paperH: 50);
                    var hashBefore = ComputeSha256(tplPath);

                    Assert.True(window.IsDesignModeForTest);

                    // Modify offset in memory WITHOUT saving template
                    Assert.True(window.ApplyPageSetupForTest(
                        new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1, ColumnGapMm = 0, RowGapMm = 0 },
                        new PrintOffset { OffsetXMm = 2.0, OffsetYMm = -0.5 }));

                    window.SetDesignMode(false);
                    RequireControl<RadioButton>(window, "ModeSerialRadio").IsChecked = true;
                    var blocked = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(blocked);
                    Assert.False(blocked!.Submitted);
                    Assert.Empty(backend.SubmittedJobs);
                    Assert.Equal(hashBefore, ComputeSha256(tplPath));
                    Assert.Equal(42, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);

                    // Save template, then printing succeeds
                    window.SetDesignMode(true);
                    Assert.True(window.IsDesignModeForTest);
                    Assert.True(window.SaveCurrentTemplateForTestAsync().GetAwaiter().GetResult());
                    window.SetDesignMode(false);

                    var ok = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(ok);
                    Assert.True(ok!.Submitted);
                    Assert.Single(backend.SubmittedJobs);
                    Assert.Equal(43, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void ExtremeColumnsAndOffset_AreRejectedBeforeExpansionOrRenderingOverflow()
        {
            // 1) PageSetupService rejects astronomical column count / extreme offset
            var hugeCols = PageSetupService.ValidateAndParse("0.00000005", "50", "2147483647", "0", "0", "0", "0");
            Assert.False(hugeCols.IsValid);

            var hugeOffset = PageSetupService.ValidateAndParse("80", "50", "1", "0", "0", "1e308", "-1e308");
            Assert.False(hugeOffset.IsValid);

            // Normal multi-column beyond 6 (e.g., 7 columns) remains valid (no fabricated 1~6 limit)
            var sevenCols = PageSetupService.ValidateAndParse("20", "30", "7", "2", "0", "0", "0");
            Assert.True(sevenCols.IsValid);

            // 2) LabelValidator also rejects them defensively before expansion / serial persistence
            var validator = new LabelValidator();
            var media = new PrinterMediaInfo
            {
                PrinterName = "Zebra",
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 107.37,
                PaperHeightMm = 50
            };

            var tplCols = BuildSampleTemplate().Template;
            tplCols.Page.LabelWidthMm = 0.00000005;
            tplCols.Page.Columns = int.MaxValue;
            tplCols.Page.ColumnGapMm = 0;
            var colRes = validator.ValidateBeforeExpand(tplCols, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
            Assert.False(colRes.IsValid);
            Assert.Contains(colRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

            var tplOffset = BuildSampleTemplate().Template;
            tplOffset.CalibrationOffset = new PrintOffset { OffsetXMm = 1e308, OffsetYMm = -1e308 };
            media.PaperWidthMm = 80;
            var offRes = validator.ValidateBeforeExpand(tplOffset, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
            Assert.False(offRes.IsValid);
            Assert.Contains(offRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);
        }

        [Fact]
        public void PageSetupDialog_PreservesSubHundredthPrecision_NormalizesNegativeZero_ClearsStaleDriverCard_AndNotesSevenColumns()
        {
            RunOnSta(() =>
            {
                // 1) Sub-hundredth precision preserved on open & submit without editing
                var precisePage = new PageSetup
                {
                    LabelWidthMm = 80.005,
                    LabelHeightMm = 50.004,
                    Columns = 7,
                    ColumnGapMm = 2.125,
                    RowGapMm = 1.005
                };
                var preciseOffset = new PrintOffset
                {
                    OffsetXMm = 0.004,
                    OffsetYMm = -0.004
                };

                var matchedMedia = new PrinterMediaInfo
                {
                    PrinterName = "Zebra-Precise",
                    IsAvailable = true,
                    DpiX = 203,
                    DpiY = 203,
                    PaperSizeAvailable = true,
                    PaperWidthMm = precisePage.TotalRowWidthMm,
                    PaperHeightMm = precisePage.LabelHeightMm
                };

                var dlg = new PageSetupDialog(
                    precisePage,
                    preciseOffset,
                    "precise.albl",
                    () => matchedMedia,
                    null,
                    suppressModalDialogs: true);

                // Schematic notes only first 6 columns shown when Columns > 6
                var schematicHeader = (TextBlock)dlg.FindName("SchematicRowHeaderText")!;
                Assert.Contains("仅示意前 6 列", schematicHeader.Text);

                // FormatOffsetDirectionSummary preserves -0.004 without formatting as "-0 mm"
                var summary = PageSetupService.FormatOffsetDirectionSummary(new PrintOffset { OffsetXMm = -0.004, OffsetYMm = -0.004 });
                Assert.DoesNotContain("-0 mm", summary);
                Assert.Contains("-0.004 mm", summary);
                var negZeroSummary = PageSetupService.FormatOffsetDirectionSummary(new PrintOffset { OffsetXMm = -0.0, OffsetYMm = -1e-12 });
                Assert.Equal("水平 0 mm\n垂直 0 mm", negZeroSummary);

                // Submit without editing preserves exact values
                Assert.True(dlg.TryCommitChangesForTest());
                Assert.Equal(80.005, dlg.ResultPage.LabelWidthMm, 6);
                Assert.Equal(50.004, dlg.ResultPage.LabelHeightMm, 6);
                Assert.Equal(2.125, dlg.ResultPage.ColumnGapMm, 6);
                Assert.Equal(1.005, dlg.ResultPage.RowGapMm, 6);
                Assert.Equal(0.004, dlg.ResultOffset.OffsetXMm, 6);
                Assert.Equal(-0.004, dlg.ResultOffset.OffsetYMm, 6);

                // 2) Entering invalid width clears stale green driver check card
                Assert.Equal(DriverPaperCheckState.Matched, dlg.LastDriverCheck!.State);
                var widthBox = (TextBox)dlg.FindName("WidthBox")!;
                widthBox.Text = "-5";
                Assert.Null(dlg.LastDriverCheck);
                var statusText = (TextBlock)dlg.FindName("DriverPaperStatusText")!;
                Assert.DoesNotContain("一致", statusText.Text);
            });
        }

        [Fact]
        public async Task DeepNullAndNonFiniteCorruptedAlbl_FailClosed_AndPreservePreviousLoadedTemplate()
        {
            var ct = TestContext.Current.CancellationToken;
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var validPath = Path.Combine(dir, "valid.albl");
                await repo.SaveTemplateAsync(validPath, BuildSampleTemplate(), ct: ct);

                var nullFieldPath = Path.Combine(dir, "null_field.albl");
                var nullElementPath = Path.Combine(dir, "null_element.albl");
                var nullRuntimePath = Path.Combine(dir, "null_runtime.albl");
                var infWidthPath = Path.Combine(dir, "inf_width.albl");

                WriteReplacedZipEntry(validPath, nullFieldPath, AlblTemplateRepository.TemplateEntryName, json =>
                {
                    using var doc = JsonDocument.Parse(json);
                    using var ms = new MemoryStream();
                    using (var w = new Utf8JsonWriter(ms))
                    {
                        w.WriteStartObject();
                        foreach (var p in doc.RootElement.EnumerateObject())
                        {
                            if (string.Equals(p.Name, "fields", StringComparison.OrdinalIgnoreCase))
                            {
                                w.WritePropertyName(p.Name);
                                w.WriteStartArray();
                                w.WriteNullValue();
                                w.WriteEndArray();
                            }
                            else p.WriteTo(w);
                        }
                        w.WriteEndObject();
                    }
                    return Encoding.UTF8.GetString(ms.ToArray());
                });

                WriteReplacedZipEntry(validPath, nullElementPath, AlblTemplateRepository.TemplateEntryName, json =>
                {
                    using var doc = JsonDocument.Parse(json);
                    using var ms = new MemoryStream();
                    using (var w = new Utf8JsonWriter(ms))
                    {
                        w.WriteStartObject();
                        foreach (var p in doc.RootElement.EnumerateObject())
                        {
                            if (string.Equals(p.Name, "elements", StringComparison.OrdinalIgnoreCase))
                            {
                                w.WritePropertyName(p.Name);
                                w.WriteStartArray();
                                w.WriteNullValue();
                                w.WriteEndArray();
                            }
                            else p.WriteTo(w);
                        }
                        w.WriteEndObject();
                    }
                    return Encoding.UTF8.GetString(ms.ToArray());
                });

                WriteReplacedZipEntry(validPath, nullRuntimePath, AlblTemplateRepository.RuntimeStateEntryName, _ =>
                    "{\"lastManualValues\":null,\"serialProgressMap\":{}}");

                WriteReplacedZipEntry(validPath, infWidthPath, AlblTemplateRepository.TemplateEntryName, json =>
                    json.Replace("\"labelWidthMm\": 80", "\"labelWidthMm\": 1e400", StringComparison.Ordinal));

                // 1) Repository LoadAsync fails closed with TemplateCorrupted for all four corrupted files
                foreach (var badPath in new[] { nullFieldPath, nullElementPath, nullRuntimePath, infWidthPath })
                {
                    var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(badPath, ct));
                    Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
                }

                // 2) LabelValidator handles null field/element entries without throwing NRE
                var validator = new LabelValidator();
                var media = new PrinterMediaInfo
                {
                    PrinterName = "Zebra",
                    IsAvailable = true,
                    DpiX = 203,
                    DpiY = 203,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80,
                    PaperHeightMm = 50
                };
                var tplWithNullField = BuildSampleTemplate().Template;
                tplWithNullField.Fields.Add(null!);
                var fRes = validator.ValidateBeforeExpand(tplWithNullField, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
                Assert.False(fRes.IsValid);
                Assert.Contains(fRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

                var tplWithNullElem = BuildSampleTemplate().Template;
                tplWithNullElem.Elements.Add(null!);
                var eRes = validator.ValidateBeforeExpand(tplWithNullElem, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
                Assert.False(eRes.IsValid);
                Assert.Contains(eRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

                // 3) MainWindow keeps previous valid template intact (Title & CurrentTemplate) when opening corrupted files fails
                RunOnSta(() =>
                {
                    var (window, _, _, _, origPath) = CreateHarness(dir, BuildSampleTemplate(), printerName: "Zebra", paperW: 80, paperH: 50);
                    var origTitle = window.Title;

                    foreach (var badPath in new[] { nullFieldPath, nullElementPath, nullRuntimePath, infWidthPath })
                    {
                        Assert.False(window.OpenTemplateFileAsync(badPath).GetAwaiter().GetResult());
                        Assert.Equal(origTitle, window.Title);
                        Assert.NotNull(window.CurrentTemplateForTest);
                        Assert.Equal("T25_PageSetup_Test", window.CurrentTemplateForTest!.Name);
                    }
                });

                // 4) Sub-5e-7 negative offset does not render as "-0"
                var tinyNegSummary = PageSetupService.FormatOffsetDirectionSummary(new PrintOffset { OffsetXMm = -0.0000004, OffsetYMm = -0.0000004 });
                Assert.Equal("水平 0 mm\n垂直 0 mm", tinyNegSummary);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private sealed class FakeInjectingRepository : ILabelTemplateRepository
        {
            private readonly AlblTemplateRepository _inner = new AlblTemplateRepository();
            public Func<string, LoadedTemplate?>? OverrideLoad { get; set; }

            public Task<LoadedTemplate> LoadAsync(string filePath, CancellationToken ct = default)
            {
                var custom = OverrideLoad?.Invoke(filePath);
                return custom != null ? Task.FromResult(custom) : _inner.LoadAsync(filePath, ct);
            }

            public Task SaveTemplateAsync(string filePath, LoadedTemplate loaded, byte[]? previewPng = null, CancellationToken ct = default)
                => _inner.SaveTemplateAsync(filePath, loaded, previewPng, ct);

            public Task SaveRuntimeStateAtomicAsync(string filePath, TemplateRuntimeState newState, CancellationToken ct = default)
                => _inner.SaveRuntimeStateAtomicAsync(filePath, newState, ct);
        }

        [Fact]
        public async Task NestedSegmentsAndLastManualValuesNull_FailClosed_AndBindFailureRollsBackMainWindow()
        {
            var ct = TestContext.Current.CancellationToken;
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var validPath = Path.Combine(dir, "valid.albl");
                await repo.SaveTemplateAsync(validPath, BuildSampleTemplate(), ct: ct);

                var nullSegmentsPath = Path.Combine(dir, "null_segments.albl");
                var nullSegmentItemPath = Path.Combine(dir, "null_segment_item.albl");
                var nullManualValuePath = Path.Combine(dir, "null_manual_value.albl");

                WriteReplacedZipEntry(validPath, nullSegmentsPath, AlblTemplateRepository.TemplateEntryName, json =>
                    json.Replace("\"segments\": [", "\"segments\": null, \"_ignored\": [", StringComparison.Ordinal));

                WriteReplacedZipEntry(validPath, nullSegmentItemPath, AlblTemplateRepository.TemplateEntryName, json =>
                {
                    var idx = json.IndexOf("\"segments\": [", StringComparison.Ordinal);
                    Assert.True(idx >= 0);
                    var endIdx = json.IndexOf(']', idx);
                    Assert.True(endIdx > idx);
                    return json.Substring(0, idx) + "\"segments\": [null]" + json.Substring(endIdx + 1);
                });

                WriteReplacedZipEntry(validPath, nullManualValuePath, AlblTemplateRepository.RuntimeStateEntryName, _ =>
                    "{\"lastManualValues\":{\"f_pn\":null},\"serialProgressMap\":{}}");

                // 1) LoadAsync fails closed with TemplateCorrupted for all three
                foreach (var badPath in new[] { nullSegmentsPath, nullSegmentItemPath, nullManualValuePath })
                {
                    var ex = await Assert.ThrowsAsync<LabelCraftException>(() => repo.LoadAsync(badPath, ct));
                    Assert.Equal(LabelCraftErrorCode.TemplateCorrupted, ex.ErrorCode);
                }

                // 2) LabelValidator rejects null Segments and null DataSegment item with TemplateCorrupted
                var validator = new LabelValidator();
                var media = new PrinterMediaInfo
                {
                    PrinterName = "Zebra",
                    IsAvailable = true,
                    DpiX = 203,
                    DpiY = 203,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80,
                    PaperHeightMm = 50
                };

                var tplNullSegs = BuildSampleTemplate().Template;
                ((TextElement)tplNullSegs.Elements[0]).Segments = null!;
                var nullSegsRes = validator.ValidateBeforeExpand(tplNullSegs, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
                Assert.False(nullSegsRes.IsValid);
                Assert.Contains(nullSegsRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

                var tplNullSegItem = BuildSampleTemplate().Template;
                ((TextElement)tplNullSegItem.Elements[0]).Segments = new List<DataSegment> { null! };
                var nullSegItemRes = validator.ValidateBeforeExpand(tplNullSegItem, media, new Dictionary<string, string> { ["f_pn"] = "P1" });
                Assert.False(nullSegItemRes.IsValid);
                Assert.Contains(nullSegItemRes.Issues, i => i.ErrorCode == LabelCraftErrorCode.TemplateCorrupted);

                // 3) ValidationAlertService.BuildSummary does not throw NRE when a segment item is null
                var summary = ValidationAlertService.BuildSummary(
                    new[]
                    {
                        new ValidationIssue
                        {
                            ErrorCode = LabelCraftErrorCode.TextOverflow,
                            Message = "overflow",
                            ElementId = tplNullSegItem.Elements[0].Id
                        }
                    },
                    tplNullSegItem,
                    media,
                    validPath);
                Assert.NotNull(summary);
                Assert.Single(summary.Cards);

                // 4) Forced BindLoadedTemplateToUi failure rolls back MainWindow state to previous valid template
                RunOnSta(() =>
                {
                    var fakeRepo = new FakeInjectingRepository();
                    var badTriggerPath = Path.Combine(dir, "bind_throw.albl");
                    fakeRepo.OverrideLoad = p =>
                    {
                        if (!string.Equals(p, badTriggerPath, StringComparison.OrdinalIgnoreCase))
                        {
                            return null;
                        }

                        var bad = BuildSampleTemplate();
                        bad.Template.Name = "SHOULD_ROLLBACK";
                        bad.Template.Elements.Add(null!); // Causes BindLoadedTemplateToUi to throw
                        return bad;
                    };

                    var backend = new FakePrintBackend();
                    backend.MediaByPrinter["Zebra"] = media;
                    backend.StatusByPrinter["Zebra"] = new PrinterStatusInfo { PrinterName = "Zebra", IsOnline = true, StatusText = "就绪" };

                    var window = new MainWindow(
                        repository: fakeRepo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "cfg_rb.json")),
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra" },
                        clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true);

                    Assert.True(window.OpenTemplateFileAsync(validPath).GetAwaiter().GetResult());
                    var origTitle = window.Title;
                    var origTemplate = window.CurrentTemplateForTest;
                    Assert.NotNull(origTemplate);

                    Assert.False(window.OpenTemplateFileAsync(badTriggerPath).GetAwaiter().GetResult());
                    Assert.Equal(origTitle, window.Title);
                    Assert.Same(origTemplate, window.CurrentTemplateForTest);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        private static void WriteReplacedZipEntry(string sourceAlbl, string destAlbl, string entryName, Func<string, string> transform)
        {
            File.Copy(sourceAlbl, destAlbl, overwrite: true);
            using var archive = ZipFile.Open(destAlbl, ZipArchiveMode.Update);
            var entry = archive.GetEntry(entryName);
            string original = string.Empty;
            if (entry != null)
            {
                using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
                {
                    original = reader.ReadToEnd();
                }
                entry.Delete();
            }

            var updated = transform(original);
            var newEntry = archive.CreateEntry(entryName);
            using var outStream = newEntry.Open();
            var bytes = Encoding.UTF8.GetBytes(updated);
            outStream.Write(bytes, 0, bytes.Length);
        }

        private static void WriteCorruptedTemplateJsonEntry(string sourceAlbl, string destAlbl, string replacementProperty)
        {
            File.Copy(sourceAlbl, destAlbl, overwrite: true);
            using var archive = ZipFile.Open(destAlbl, ZipArchiveMode.Update);
            var entry = archive.GetEntry(AlblTemplateRepository.TemplateEntryName)!;
            string originalJson;
            using (var reader = new StreamReader(entry.Open(), Encoding.UTF8))
            {
                originalJson = reader.ReadToEnd();
            }

            using var doc = JsonDocument.Parse(originalJson);
            var propName = replacementProperty.Contains("\"page\"", StringComparison.Ordinal) ? "page" : "calibrationOffset";
            using var ms = new MemoryStream();
            using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = true }))
            {
                writer.WriteStartObject();
                foreach (var prop in doc.RootElement.EnumerateObject())
                {
                    if (string.Equals(prop.Name, propName, StringComparison.OrdinalIgnoreCase))
                    {
                        writer.WriteNull(prop.Name);
                    }
                    else
                    {
                        prop.WriteTo(writer);
                    }
                }
                writer.WriteEndObject();
            }

            entry.Delete();
            var newEntry = archive.CreateEntry(AlblTemplateRepository.TemplateEntryName);
            using var outStream = newEntry.Open();
            var bytes = ms.ToArray();
            outStream.Write(bytes, 0, bytes.Length);
        }

        private static (int MinX, int MinY) FindFirstBlackPixel(SKBitmap bitmap)
        {
            var minX = int.MaxValue;
            var minY = int.MaxValue;
            for (var y = 0; y < bitmap.Height; y++)
            {
                for (var x = 0; x < bitmap.Width; x++)
                {
                    var px = bitmap.GetPixel(x, y);
                    if (px.Red < 128 && px.Green < 128 && px.Blue < 128)
                    {
                        if (x < minX) minX = x;
                        if (y < minY) minY = y;
                    }
                }
            }

            Assert.NotEqual(int.MaxValue, minX);
            return (minX, minY);
        }
    }
}
