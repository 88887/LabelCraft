using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class MultiColumnLayoutTests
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

        private sealed class RecordingPrintBackend : IPrintBackend
        {
            public string BackendName => "RecordingT22Rc2Backend";
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, PrinterStatusInfo> StatusByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public List<List<PrintRow>> SubmittedJobs { get; } = new();

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
                => MediaByPrinter.TryGetValue(printerName, out var m)
                    ? m
                    : new PrinterMediaInfo { PrinterName = printerName, IsAvailable = false, PaperSizeAvailable = false };

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
                => StatusByPrinter.TryGetValue(printerName, out var s)
                    ? s
                    : new PrinterStatusInfo { PrinterName = printerName, IsOnline = false, HasError = true, StatusText = "离线" };

            public System.Threading.Tasks.Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                SubmittedJobs.Add(job.Rows.ToList());
                return System.Threading.Tasks.Task.FromResult(new PrintSubmitResult
                {
                    Submitted = true,
                    ErrorCode = LabelCraft.Core.Errors.LabelCraftErrorCode.None,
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
            var dir = Path.Combine(AppContext.BaseDirectory, "_test_tmp", "LabelCraft_T22RC2_" + Guid.NewGuid().ToString("N"));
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

        private static LoadedTemplate BuildMultiColumnTemplate(int columns = 2, long? lastUsedNumber = null)
        {
            var tpl = new LabelTemplate
            {
                Name = "T22_MultiCol_Test",
                Page = new PageSetup
                {
                    LabelWidthMm = 40,
                    LabelHeightMm = 30,
                    Columns = columns,
                    ColumnGapMm = 2,
                    RowGapMm = 0
                },
                CalibrationOffset = new PrintOffset { OffsetXMm = 0, OffsetYMm = 0 },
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
                        XMm = 2,
                        YMm = 4,
                        WidthMm = 36,
                        HeightMm = 10,
                        FontFamily = "Arial",
                        FontSizePt = 9,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { IsFieldReference = true, Value = "f_pn" },
                            new DataSegment { IsFieldReference = false, Value = "-" },
                            new DataSegment { IsFieldReference = true, Value = "f_sn" }
                        }
                    }
                }
            };

            var state = new TemplateRuntimeState();
            state.LastManualValues["f_pn"] = "PN100";
            if (lastUsedNumber.HasValue)
            {
                state.SerialProgressMap["f_sn"] = new SerialProgress
                {
                    LastUsedNumber = lastUsedNumber.Value,
                    RulePrefixSnapshot = "SN",
                    RuleSuffixSnapshot = "",
                    RuleDigitLengthSnapshot = 4
                };
            }

            return new LoadedTemplate
            {
                Manifest = new TemplateManifest(),
                Template = tpl,
                RuntimeState = state
            };
        }

        private static (MainWindow Window, RecordingPrintBackend Backend, AlblTemplateRepository Repo, string TemplatePath)
            CreateHarness(string dir, LoadedTemplate initial, string printerName = "Zebra-2Col")
        {
            var repo = new AlblTemplateRepository();
            var tplPath = Path.Combine(dir, "multicol.albl");
            repo.SaveTemplateAsync(tplPath, initial).GetAwaiter().GetResult();

            var config = new LocalAppConfigService(Path.Combine(dir, "config.json"));
            var backend = new RecordingPrintBackend();
            backend.MediaByPrinter[printerName] = new PrinterMediaInfo
            {
                PrinterName = printerName,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = initial.Template.Page.TotalRowWidthMm,
                PaperHeightMm = initial.Template.Page.LabelHeightMm
            };
            backend.StatusByPrinter[printerName] = new PrinterStatusInfo
            {
                PrinterName = printerName,
                IsOnline = true,
                StatusText = "就绪"
            };

            var window = new MainWindow(
                repository: repo,
                configService: config,
                backend: backend,
                installedPrintersProvider: () => new[] { printerName },
                clock: new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)),
                logger: new FakeDiagnosticLogger(),
                suppressModalDialogs: true);
            window.SetDesignMode(false);
            Assert.False(window.IsDesignModeForTest);

            Assert.True(window.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());
            return (window, backend, repo, tplPath);
        }

        [Fact]
        public void TC_UI_15_TC_BATCH_09_TwoColumns_TwoSerialsThreeCopiesEach_SchematicMatchesActualPrintOutput()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var (window, backend, repo, tplPath) = CreateHarness(dir, BuildMultiColumnTemplate(columns: 2));
                    var hashBefore = ComputeSha256(tplPath);

                    RequireControl<RadioButton>(window, "ModeSerialRadio").IsChecked = true;
                    RequireControl<TextBox>(window, "SerialStartBox").Text = "1";
                    RequireControl<TextBox>(window, "SerialCountBox").Text = "2";
                    RequireControl<TextBox>(window, "CopiesPerSerialBox").Text = "3";

                    // Schematic is visible, matches [SN0001,SN0001], [SN0001,SN0002], [SN0002,SN0002], and does NOT touch .albl
                    var card = RequireControl<Border>(window, "MultiColumnLayoutCard");
                    Assert.Equal(Visibility.Visible, card.Visibility);

                    var schematic = window.LastMultiColumnPreview;
                    Assert.NotNull(schematic);
                    Assert.True(schematic!.IsMultiColumn);
                    Assert.True(schematic.IsValid);
                    Assert.Equal(6, schematic.TotalLabels);
                    Assert.Equal(3, schematic.TotalRows);
                    Assert.Equal(0, schematic.TrailingBlankSlots);
                    Assert.Equal(3, schematic.Rows.Count);
                    Assert.Equal(new[] { "SN0001", "SN0001" }, schematic.Rows[0].Slots.Select(s => s.LabelText).ToArray());
                    Assert.Equal(new[] { "SN0001", "SN0002" }, schematic.Rows[1].Slots.Select(s => s.LabelText).ToArray());
                    Assert.Equal(new[] { "SN0002", "SN0002" }, schematic.Rows[2].Slots.Select(s => s.LabelText).ToArray());
                    Assert.Equal(hashBefore, ComputeSha256(tplPath));

                    // Execute real print and compare submitted rows slot-by-slot with schematic
                    var result = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.NotNull(result);
                    Assert.True(result!.Submitted);
                    Assert.Single(backend.SubmittedJobs);

                    var printedRows = backend.SubmittedJobs[0];
                    Assert.Equal(3, printedRows.Count);
                    for (var r = 0; r < 3; r++)
                    {
                        for (var c = 0; c < 2; c++)
                        {
                            var actualVal = printedRows[r].Slots[c]!.FieldValues["f_sn"];
                            Assert.Equal(schematic.Rows[r].Slots[c].LabelText, actualVal);
                        }
                    }

                    Assert.Equal(2, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_UI_15_TC_BATCH_10_11_TwoColumns_FiveLabelsLeaveTrailingBlank_AndNextJobStartsNewRow()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var (window, backend, repo, tplPath) = CreateHarness(dir, BuildMultiColumnTemplate(columns: 2));

                    RequireControl<RadioButton>(window, "ModeSerialRadio").IsChecked = true;
                    RequireControl<TextBox>(window, "SerialStartBox").Text = "1";
                    RequireControl<TextBox>(window, "SerialCountBox").Text = "5";
                    RequireControl<TextBox>(window, "CopiesPerSerialBox").Text = "1";

                    // Job 1 schematic: 5 labels across 2 columns -> 3 rows, last slot blank
                    var s1 = window.LastMultiColumnPreview!;
                    Assert.True(s1.IsValid);
                    Assert.Equal(5, s1.TotalLabels);
                    Assert.Equal(3, s1.TotalRows);
                    Assert.Equal(1, s1.TrailingBlankSlots);
                    Assert.Equal("SN0005", s1.Rows[2].Slots[0].LabelText);
                    Assert.False(s1.Rows[2].Slots[0].IsBlank);
                    Assert.True(s1.Rows[2].Slots[1].IsBlank);

                    // Submit Job 1
                    var r1 = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(r1!.Submitted);
                    var job1Rows = backend.SubmittedJobs[0];
                    Assert.Equal(3, job1Rows.Count);
                    Assert.Equal("SN0001", job1Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal("SN0002", job1Rows[0].Slots[1]!.FieldValues["f_sn"]);
                    Assert.Equal("SN0003", job1Rows[1].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal("SN0004", job1Rows[1].Slots[1]!.FieldValues["f_sn"]);
                    Assert.Equal("SN0005", job1Rows[2].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Null(job1Rows[2].Slots[1]); // Trailing blank slot

                    // After Job 1, start box advances to 6; Job 2 (2 serials) must start from Row 0 Col 0 (new row!)
                    RequireControl<TextBox>(window, "SerialCountBox").Text = "2";
                    var s2 = window.LastMultiColumnPreview!;
                    Assert.True(s2.IsValid);
                    Assert.Equal(1, s2.TotalRows);
                    Assert.Equal(0, s2.TrailingBlankSlots);
                    Assert.Equal(new[] { "SN0006", "SN0007" }, s2.Rows[0].Slots.Select(s => s.LabelText).ToArray());

                    var r2 = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(r2!.Submitted);
                    Assert.Equal(2, backend.SubmittedJobs.Count);
                    var job2Rows = backend.SubmittedJobs[1];
                    Assert.Single(job2Rows);
                    Assert.Equal(0, job2Rows[0].RowIndex);
                    Assert.Equal("SN0006", job2Rows[0].Slots[0]!.FieldValues["f_sn"]);
                    Assert.Equal("SN0007", job2Rows[0].Slots[1]!.FieldValues["f_sn"]);

                    Assert.Equal(7, repo.LoadAsync(tplPath).GetAwaiter().GetResult().RuntimeState.SerialProgressMap["f_sn"].LastUsedNumber);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void FixedModeMultiColumn_SingleColumnHidden_LargeBatchBounded_AndInvalidQuantitySafe()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    // 1) Fixed mode 2 columns x 5 labels -> 3 rows, 1 trailing blank, matches print output
                    var (window, backend, _, _) = CreateHarness(dir, BuildMultiColumnTemplate(columns: 2));
                    RequireControl<RadioButton>(window, "ModeFixedRadio").IsChecked = true;
                    RequireControl<TextBox>(window, "FixedQtyBox").Text = "5";

                    var fixedPreview = window.LastMultiColumnPreview!;
                    Assert.True(fixedPreview.IsMultiColumn);
                    Assert.True(fixedPreview.IsValid);
                    Assert.Equal(5, fixedPreview.TotalLabels);
                    Assert.Equal(3, fixedPreview.TotalRows);
                    Assert.Equal(1, fixedPreview.TrailingBlankSlots);
                    Assert.True(fixedPreview.Rows[2].Slots[1].IsBlank);

                    var fixedRes = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(fixedRes!.Submitted);
                    Assert.Equal(3, backend.SubmittedJobs[0].Count);
                    Assert.Null(backend.SubmittedJobs[0][2].Slots[1]);

                    // 2) Large batch (10001 labels on 2 columns = 5001 rows) stays bounded & accurate
                    RequireControl<TextBox>(window, "FixedQtyBox").Text = "10001";
                    var largePreview = window.LastMultiColumnPreview!;
                    Assert.True(largePreview.IsValid);
                    Assert.Equal(10001, largePreview.TotalLabels);
                    Assert.Equal(5001, largePreview.TotalRows);
                    Assert.Equal(1, largePreview.TrailingBlankSlots);
                    Assert.True(largePreview.HasOmittedMiddleRows);
                    Assert.True(largePreview.Rows.Count <= 6);
                    Assert.True(largePreview.Rows[^1].Slots[1].IsBlank);

                    // 3) Invalid quantity produces safe non-valid preview without throwing
                    RequireControl<TextBox>(window, "FixedQtyBox").Text = "-3";
                    var invalidPreview = window.LastMultiColumnPreview!;
                    Assert.True(invalidPreview.IsMultiColumn);
                    Assert.False(invalidPreview.IsValid);
                    Assert.Empty(invalidPreview.Rows);
                });

                // 4) Single column template hides the multi-column layout card
                var singleDir = Path.Combine(dir, "single");
                Directory.CreateDirectory(singleDir);
                RunOnSta(() =>
                {
                    var (window, _, _, _) = CreateHarness(singleDir, BuildMultiColumnTemplate(columns: 1));
                    var card = RequireControl<Border>(window, "MultiColumnLayoutCard");
                    Assert.Equal(Visibility.Collapsed, card.Visibility);
                    Assert.NotNull(window.LastMultiColumnPreview);
                    Assert.False(window.LastMultiColumnPreview!.IsMultiColumn);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void OverSixColumns_ShowsExplicitTruncationNoticeAndEllipsis_AndExtremeColumnsStayBounded()
        {
            var dir = CreateTempDir();
            try
            {
                RunOnSta(() =>
                {
                    var (window, backend, _, _) = CreateHarness(dir, BuildMultiColumnTemplate(columns: 8));
                    RequireControl<RadioButton>(window, "ModeFixedRadio").IsChecked = true;
                    RequireControl<TextBox>(window, "FixedQtyBox").Text = "9";

                    var preview = window.LastMultiColumnPreview!;
                    Assert.True(preview.IsMultiColumn);
                    Assert.True(preview.IsValid);
                    Assert.Equal(8, preview.Columns);
                    Assert.Equal(6, preview.DisplayedColumns);
                    Assert.True(preview.HasOmittedTrailingColumns);
                    Assert.Equal(9, preview.TotalLabels);
                    Assert.Equal(2, preview.TotalRows);
                    Assert.Equal(7, preview.TrailingBlankSlots);
                    Assert.Contains("仅示意前 6 列，共 8 列", preview.HeaderText);

                    var headerText = RequireControl<TextBlock>(window, "MultiColumnHeaderText").Text;
                    Assert.Contains("仅示意前 6 列，共 8 列", headerText);

                    var rowsPanel = RequireControl<StackPanel>(window, "MultiColumnRowsPanel");
                    Assert.Equal(2, rowsPanel.Children.Count);
                    var firstRowDock = Assert.IsType<DockPanel>(rowsPanel.Children[0]);
                    var ellipsisBorder = firstRowDock.Children.OfType<Border>().FirstOrDefault();
                    Assert.NotNull(ellipsisBorder);
                    Assert.Equal("… +2 列", ((TextBlock)ellipsisBorder!.Child).Text);

                    // Print output still packs all 8 columns accurately
                    var printRes = window.ExecutePrintAsync().GetAwaiter().GetResult();
                    Assert.True(printRes!.Submitted);
                    Assert.Equal(2, backend.SubmittedJobs[0].Count);
                    Assert.Equal(8, backend.SubmittedJobs[0][0].Slots.Length);
                    Assert.All(backend.SubmittedJobs[0][0].Slots, Assert.NotNull);
                    Assert.NotNull(backend.SubmittedJobs[0][1].Slots[0]);
                    Assert.Equal(7, backend.SubmittedJobs[0][1].Slots.Count(s => s == null));
                });

                // D2: Extreme column count (50,000 columns x 100,001 labels) stays O(1) bounded without OOM/freeze
                var extremeTpl = BuildMultiColumnTemplate(columns: 50000);
                var extremePreview = MultiColumnLayoutPreviewService.BuildPreview(
                    extremeTpl.Template,
                    extremeTpl.RuntimeState,
                    isSerialMode: false,
                    new Dictionary<string, string> { ["f_pn"] = "PN100" },
                    fixedQtyText: "100001",
                    serialStartText: "1",
                    serialCountText: "1",
                    copiesPerSerialText: "1",
                    new FixedClock(new DateTime(2026, 12, 11, 10, 0, 0)));

                Assert.True(extremePreview.IsValid);
                Assert.True(extremePreview.HasOmittedTrailingColumns);
                Assert.Equal(6, extremePreview.DisplayedColumns);
                Assert.Equal(3, extremePreview.TotalRows);
                Assert.Equal(49999, extremePreview.TrailingBlankSlots);
                Assert.True(extremePreview.Rows.Count <= MultiColumnLayoutPreviewService.MaxDirectExpandRows);
                Assert.All(extremePreview.Rows, r => Assert.Equal(6, r.Slots.Count));
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }
    }
}
