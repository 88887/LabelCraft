using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using LabelCraft.Core.Configuration;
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
    public sealed class PrintChannelPaperCheckUiTests
    {
        private static readonly Color OkBgColor = Color.FromRgb(240, 253, 244);
        private static readonly Color OkTextColor = Color.FromRgb(21, 128, 61);
        private static readonly Color InfoBgColor = Color.FromRgb(239, 246, 255);
        private static readonly Color InfoTextColor = Color.FromRgb(29, 78, 216);
        private static readonly Color WarnBgColor = Color.FromRgb(255, 251, 235);
        private static readonly Color WarnTextColor = Color.FromRgb(180, 83, 9);
        private static readonly Color ErrorBgColor = Color.FromRgb(254, 242, 242);
        private static readonly Color ErrorTextColorDialog = Color.FromRgb(185, 28, 28);
        private static readonly Color ErrorTextColorStatus = Color.FromRgb(220, 38, 38);

        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try
                {
                    SynchronizationContext.SetSynchronizationContext(
                        new DispatcherSynchronizationContext(Dispatcher.CurrentDispatcher));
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
                throw new Xunit.Sdk.XunitException($"STA test failed: {captured}");
            }
        }

        private static void PumpTask(Task task)
        {
            var frame = new DispatcherFrame();
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
            Dispatcher.PushFrame(frame);
            task.GetAwaiter().GetResult();
        }

        private sealed class FakeSwitchBackend : IPrintBackend
        {
            public Dictionary<string, PrinterMediaInfo> MediaByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);
            public Dictionary<string, PrinterStatusInfo> StatusByPrinter { get; } = new(StringComparer.OrdinalIgnoreCase);

            public string BackendName => "FakeSwitch";

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                return MediaByPrinter.TryGetValue(printerName, out var m)
                    ? m
                    : new PrinterMediaInfo { PrinterName = printerName, IsAvailable = false };
            }

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
            {
                return StatusByPrinter.TryGetValue(printerName, out var s)
                    ? s
                    : new PrinterStatusInfo { PrinterName = printerName, IsOnline = true, StatusText = "就绪" };
            }

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => Task.FromResult(new PrintSubmitResult { Submitted = true });
        }

        [Theory]
        [InlineData(PrintChannelKind.TsplRaw, "TSPL")]
        [InlineData(PrintChannelKind.ZplRaw, "ZPL")]
        public void TC_VAL_03_NativeRawChannel_WithDefault4x6DriverPaper_IsGreenAndNonWarning(
            PrintChannelKind channel,
            string expectedLabel)
        {
            var page = new PageSetup { LabelWidthMm = 80.01, LabelHeightMm = 50.01, Columns = 1 };
            var media = new PrinterMediaInfo
            {
                PrinterName = channel == PrintChannelKind.TsplRaw ? "TSC MF3400" : "ZDesigner ZT410-300dpi ZPL",
                IsAvailable = true,
                PrintChannel = channel,
                DpiX = 300,
                DpiY = 300,
                PaperSizeAvailable = true,
                PaperWidthMm = 104.1,
                PaperHeightMm = 152.4
            };

            var check = PageSetupService.EvaluateDriverPaperMatch(page, media);
            Assert.Equal(DriverPaperCheckState.NativeDirectPrint, check.State);
            Assert.Equal(DriverPaperVisualLevel.Ok, PageSetupService.GetVisualLevel(check.State));
            Assert.True(check.CanSubmit);
            Assert.Contains($"预计 {expectedLabel} 原生直发", check.StatusText);
            Assert.Contains("80.01×50.01", check.StatusText);
            Assert.Contains("安全回退至 Windows 驱动", check.GuidanceText);
            Assert.Contains("可能使用驱动纸张", check.GuidanceText);

            // Even when driver paper size is unavailable, available TSPL/ZPL direct print stays green
            media.PaperSizeAvailable = false;
            media.PaperWidthMm = 0;
            media.PaperHeightMm = 0;
            var checkNoDriverSize = PageSetupService.EvaluateDriverPaperMatch(page, media);
            Assert.Equal(DriverPaperCheckState.NativeDirectPrint, checkNoDriverSize.State);
            Assert.True(checkNoDriverSize.CanSubmit);
        }

        [Fact]
        public void TC_VAL_03_GdiToleranceBoundaries_DistinguishMatchedLargerAndClippingRisk()
        {
            var page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 };

            PrinterMediaInfo GdiMedia(double w, double h) => new PrinterMediaInfo
            {
                PrinterName = "Generic GDI",
                IsAvailable = true,
                PrintChannel = PrintChannelKind.WindowsDriver,
                DpiX = 300,
                DpiY = 300,
                PaperSizeAvailable = true,
                PaperWidthMm = w,
                PaperHeightMm = h
            };

            // Within and equal to ±1.0 mm tolerance -> Matched (green)
            Assert.Equal(DriverPaperCheckState.Matched, PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(80.0, 50.0)).State);
            Assert.Equal(DriverPaperCheckState.Matched, PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(81.0, 49.0)).State);
            Assert.Equal(DriverPaperCheckState.Matched, PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(79.0, 51.0)).State);

            // Driver paper larger than template (both or single dimension, neither clipped) -> DriverPaperLarger (neutral info)
            var largerBoth = PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(104.1, 152.4));
            Assert.Equal(DriverPaperCheckState.DriverPaperLarger, largerBoth.State);
            Assert.Equal(DriverPaperVisualLevel.Info, PageSetupService.GetVisualLevel(largerBoth.State));
            Assert.True(largerBoth.CanSubmit);
            Assert.Contains("可直接打印", largerBoth.StatusText);

            var largerWidthOnly = PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(81.1, 50.0));
            Assert.Equal(DriverPaperCheckState.DriverPaperLarger, largerWidthOnly.State);

            var largerHeightOnly = PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(80.0, 51.1));
            Assert.Equal(DriverPaperCheckState.DriverPaperLarger, largerHeightOnly.State);

            // Template exceeds driver on width OR height beyond tolerance -> PaperSizeMismatch (yellow clipping risk)
            var clipWidth = PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(78.9, 50.0));
            Assert.Equal(DriverPaperCheckState.PaperSizeMismatch, clipWidth.State);
            Assert.Equal(DriverPaperVisualLevel.Warning, PageSetupService.GetVisualLevel(clipWidth.State));
            Assert.True(clipWidth.CanSubmit);
            Assert.Contains("裁切", clipWidth.StatusText);

            var clipHeight = PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(104.1, 48.9));
            Assert.Equal(DriverPaperCheckState.PaperSizeMismatch, clipHeight.State);
            Assert.Contains("裁切", clipHeight.StatusText);

            // R1-02 / R2: Per-axis adaptive precision near tolerance (incl. >4 decimal places AND cross-axis larger other dimension)
            // must ALWAYS display enough digits so the displayed difference visibly exceeds tolerance.
            var sub10MicronClipPage = new PageSetup { LabelWidthMm = 81.00004, LabelHeightMm = 50.0, Columns = 1 };
            var sub10MicronClip = PageSetupService.EvaluateDriverPaperMatch(sub10MicronClipPage, GdiMedia(80.0, 50.0));
            Assert.Equal(DriverPaperCheckState.PaperSizeMismatch, sub10MicronClip.State);
            Assert.Contains("81.00004×50", sub10MicronClip.StatusText);
            Assert.Contains("80×50", sub10MicronClip.StatusText);

            // Cross-axis: height is much larger (152.4 vs 50) while width is barely clipping (81.00004 vs 80)
            var crossAxisClip = PageSetupService.EvaluateDriverPaperMatch(sub10MicronClipPage, GdiMedia(80.0, 152.4));
            Assert.Equal(DriverPaperCheckState.PaperSizeMismatch, crossAxisClip.State);
            Assert.Contains("81.00004×50", crossAxisClip.StatusText);
            Assert.Contains("80×152.4", crossAxisClip.StatusText);

            // R3: Sub-nanometer double boundary beyond tolerance+1e-9 falls back to G17 round-trip precision
            var subNanoPage = new PageSetup { LabelWidthMm = 81.00000000100002, LabelHeightMm = 50.0, Columns = 1 };
            var subNanoClip = PageSetupService.EvaluateDriverPaperMatch(subNanoPage, GdiMedia(80.0, 50.0));
            Assert.Equal(DriverPaperCheckState.PaperSizeMismatch, subNanoClip.State);
            Assert.Contains("81.00000000100002×50", subNanoClip.StatusText);
            Assert.Contains("80×50", subNanoClip.StatusText);

            var nearToleranceLarger = PageSetupService.EvaluateDriverPaperMatch(page, GdiMedia(81.00004, 50.0));
            Assert.Equal(DriverPaperCheckState.DriverPaperLarger, nearToleranceLarger.State);
            Assert.Contains("81.00004×50", nearToleranceLarger.StatusText);
            Assert.Contains("80×50", nearToleranceLarger.StatusText);

            var compactClip = PageSetupService.FormatCompactPrinterStatus(
                new PrinterStatusInfo { IsOnline = true, StatusText = "就绪" },
                GdiMedia(80.0, 152.4),
                crossAxisClip);
            Assert.Contains("81.00004×50", compactClip.Text);
            Assert.Contains("80×152.4", compactClip.Text);

            // Unavailable printer blocks even if channel is TsplRaw
            var offlineTspl = new PrinterMediaInfo
            {
                PrinterName = "TSC MF3400",
                IsAvailable = false,
                PrintChannel = PrintChannelKind.TsplRaw
            };
            var unavailable = PageSetupService.EvaluateDriverPaperMatch(page, offlineTspl);
            Assert.Equal(DriverPaperCheckState.PrinterUnavailable, unavailable.State);
            Assert.False(unavailable.CanSubmit);
            Assert.Equal(DriverPaperVisualLevel.Error, PageSetupService.GetVisualLevel(unavailable.State));

            // No printer selected blocks with error level
            var noPrinter = PageSetupService.EvaluateDriverPaperMatch(page, null);
            Assert.Equal(DriverPaperCheckState.NoPrinterSelected, noPrinter.State);
            Assert.False(noPrinter.CanSubmit);
            Assert.Equal(DriverPaperVisualLevel.Error, PageSetupService.GetVisualLevel(noPrinter.State));
        }

        [Fact]
        public void TC_UI_66_ThreeSurfaces_PageSetupPrintOptionsAndMainWindow_StayConsistentAcrossSwitches()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft_T232_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var template = new LabelTemplate
                    {
                        Name = "Y00486_61",
                        Page = new PageSetup { LabelWidthMm = 80.01, LabelHeightMm = 50.01, Columns = 1 }
                    };

                    var tplPath = Path.Combine(tempDir, "Y00486_61.albl");
                    var repo = new AlblTemplateRepository();
                    repo.SaveTemplateAsync(tplPath, new LoadedTemplate { Template = template }).GetAwaiter().GetResult();

                    var printers = new[] { "TSC MF3400", "ZDesigner ZT410", "GDI-Matched", "GDI-A4", "GDI-Small", "GDI-Unknown", "Offline-Printer" };
                    var backend = new FakeSwitchBackend();
                    backend.MediaByPrinter["TSC MF3400"] = new PrinterMediaInfo
                    {
                        PrinterName = "TSC MF3400",
                        IsAvailable = true,
                        PrintChannel = PrintChannelKind.TsplRaw,
                        DpiX = 300,
                        DpiY = 300,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 104.1,
                        PaperHeightMm = 152.4
                    };
                    backend.MediaByPrinter["ZDesigner ZT410"] = new PrinterMediaInfo
                    {
                        PrinterName = "ZDesigner ZT410",
                        IsAvailable = true,
                        PrintChannel = PrintChannelKind.ZplRaw,
                        DpiX = 300,
                        DpiY = 300,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 104.0,
                        PaperHeightMm = 152.0
                    };
                    backend.MediaByPrinter["GDI-Matched"] = new PrinterMediaInfo
                    {
                        PrinterName = "GDI-Matched",
                        IsAvailable = true,
                        PrintChannel = PrintChannelKind.WindowsDriver,
                        DpiX = 300,
                        DpiY = 300,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80.0,
                        PaperHeightMm = 50.0
                    };
                    backend.MediaByPrinter["GDI-A4"] = new PrinterMediaInfo
                    {
                        PrinterName = "GDI-A4",
                        IsAvailable = true,
                        PrintChannel = PrintChannelKind.WindowsDriver,
                        DpiX = 300,
                        DpiY = 300,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 210.0,
                        PaperHeightMm = 297.0
                    };
                    backend.MediaByPrinter["GDI-Small"] = new PrinterMediaInfo
                    {
                        PrinterName = "GDI-Small",
                        IsAvailable = true,
                        PrintChannel = PrintChannelKind.WindowsDriver,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 60.0,
                        PaperHeightMm = 40.0
                    };
                    backend.MediaByPrinter["GDI-Unknown"] = new PrinterMediaInfo
                    {
                        PrinterName = "GDI-Unknown",
                        IsAvailable = true,
                        PrintChannel = PrintChannelKind.WindowsDriver,
                        DpiX = 203,
                        DpiY = 203,
                        PaperSizeAvailable = false
                    };
                    backend.MediaByPrinter["Offline-Printer"] = new PrinterMediaInfo
                    {
                        PrinterName = "Offline-Printer",
                        IsAvailable = false,
                        PrintChannel = PrintChannelKind.TsplRaw
                    };
                    backend.StatusByPrinter["Offline-Printer"] = new PrinterStatusInfo
                    {
                        PrinterName = "Offline-Printer",
                        IsOnline = false,
                        HasError = true,
                        StatusText = "脱机"
                    };

                    var cfg = new LocalAppConfigService(Path.Combine(tempDir, "config.json"));
                    var openedPrefs = 0;
                    var mainWindow = new MainWindow(
                        repository: repo,
                        configService: cfg,
                        backend: backend,
                        installedPrintersProvider: () => printers,
                        suppressModalDialogs: true,
                        openPrinterPreferencesAction: _ => openedPrefs++);
                    Assert.True(mainWindow.OpenTemplateFileAsync(tplPath).GetAwaiter().GetResult());

                    var mainPrinterCombo = Assert.IsType<ComboBox>(mainWindow.FindName("PrinterCombo"));
                    var mainStatusBlock = Assert.IsType<TextBlock>(mainWindow.FindName("PrinterStatusText"));

                    var currentPrinter = "TSC MF3400";
                    var pageDlg = new PageSetupDialog(
                        template.Page,
                        new PrintOffset(),
                        "Y00486_61.albl",
                        queryDriverMedia: () => backend.QueryPrinterMedia(currentPrinter),
                        openPrinterPreferencesAction: () => openedPrefs++,
                        suppressModalDialogs: true);

                    var printDlg = new PrintOptionsDialog(
                        template,
                        printers,
                        "TSC MF3400",
                        1,
                        isUnsavedDraft: false,
                        backend: backend,
                        openPrinterPreferences: _ => openedPrefs++);

                    void SwitchAndSync(string printerName)
                    {
                        currentPrinter = printerName;
                        mainPrinterCombo.SelectedItem = printerName;
                        mainWindow.RefreshPrinterStatusForTest();
                        pageDlg.InvokeOpenDriverPreferencesForTest();
                        printDlg.DialogPrinterCombo.SelectedItem = printerName;
                        PumpTask(printDlg.RefreshSelectedPrinterStatusForTestAsync());
                    }

                    // 1) TSC MF3400 TSPL RAW -> Green Ok across all 3 surfaces
                    SwitchAndSync("TSC MF3400");
                    Assert.Equal(DriverPaperCheckState.NativeDirectPrint, pageDlg.LastDriverCheck?.State);
                    Assert.Equal(OkBgColor, ((SolidColorBrush)pageDlg.DriverPaperStatusBorder.Background).Color);
                    Assert.Equal(OkTextColor, ((SolidColorBrush)pageDlg.DriverPaperStatusText.Foreground).Color);
                    Assert.Contains("TSPL 原生直发", printDlg.DialogPrinterStatusText.Text);
                    Assert.Equal(OkTextColor, ((SolidColorBrush)printDlg.DialogPrinterStatusText.Foreground).Color);
                    Assert.Contains("TSPL 原生直发", mainWindow.PrinterStatusTextForTest);
                    Assert.Equal(OkTextColor, ((SolidColorBrush)mainStatusBlock.Foreground).Color);
                    Assert.True(openedPrefs >= 1);

                    // 2) ZDesigner ZT410 ZPL RAW -> Green Ok across all 3 surfaces
                    SwitchAndSync("ZDesigner ZT410");
                    Assert.Equal(DriverPaperCheckState.NativeDirectPrint, pageDlg.LastDriverCheck?.State);
                    Assert.Equal(OkBgColor, ((SolidColorBrush)pageDlg.DriverPaperStatusBorder.Background).Color);
                    Assert.Contains("ZPL 原生直发", printDlg.DialogPrinterStatusText.Text);
                    Assert.Equal(OkTextColor, ((SolidColorBrush)printDlg.DialogPrinterStatusText.Foreground).Color);
                    Assert.Contains("ZPL 原生直发", mainWindow.PrinterStatusTextForTest);
                    Assert.Equal(OkTextColor, ((SolidColorBrush)mainStatusBlock.Foreground).Color);

                    // 3) GDI-Matched -> Green Ok across all 3 surfaces
                    SwitchAndSync("GDI-Matched");
                    Assert.Equal(DriverPaperCheckState.Matched, pageDlg.LastDriverCheck?.State);
                    Assert.Equal(OkBgColor, ((SolidColorBrush)pageDlg.DriverPaperStatusBorder.Background).Color);
                    Assert.Equal(OkTextColor, ((SolidColorBrush)printDlg.DialogPrinterStatusText.Foreground).Color);
                    Assert.Equal(OkTextColor, ((SolidColorBrush)mainStatusBlock.Foreground).Color);

                    // 4) GDI-A4 (larger paper) -> Neutral blue Info across all 3 surfaces
                    SwitchAndSync("GDI-A4");
                    Assert.Equal(DriverPaperCheckState.DriverPaperLarger, pageDlg.LastDriverCheck?.State);
                    Assert.Equal(InfoBgColor, ((SolidColorBrush)pageDlg.DriverPaperStatusBorder.Background).Color);
                    Assert.Equal(InfoTextColor, ((SolidColorBrush)pageDlg.DriverPaperStatusText.Foreground).Color);
                    Assert.Contains("可直接打印", printDlg.DialogPrinterStatusText.Text);
                    Assert.Equal(InfoTextColor, ((SolidColorBrush)printDlg.DialogPrinterStatusText.Foreground).Color);
                    Assert.Contains("可直接打印", mainWindow.PrinterStatusTextForTest);
                    Assert.Equal(InfoTextColor, ((SolidColorBrush)mainStatusBlock.Foreground).Color);

                    // 5) GDI-Small (clipping risk) -> Yellow Warning across all 3 surfaces
                    SwitchAndSync("GDI-Small");
                    Assert.Equal(DriverPaperCheckState.PaperSizeMismatch, pageDlg.LastDriverCheck?.State);
                    Assert.Equal(WarnBgColor, ((SolidColorBrush)pageDlg.DriverPaperStatusBorder.Background).Color);
                    Assert.Equal(WarnTextColor, ((SolidColorBrush)pageDlg.DriverPaperStatusText.Foreground).Color);
                    Assert.Contains("可能裁切", printDlg.DialogPrinterStatusText.Text);
                    Assert.Equal(WarnTextColor, ((SolidColorBrush)printDlg.DialogPrinterStatusText.Foreground).Color);
                    Assert.Contains("可能裁切", mainWindow.PrinterStatusTextForTest);
                    Assert.Equal(WarnTextColor, ((SolidColorBrush)mainStatusBlock.Foreground).Color);

                    // 6) GDI-Unknown -> Yellow Warning (non-blocking) across all 3 surfaces
                    SwitchAndSync("GDI-Unknown");
                    Assert.Equal(DriverPaperCheckState.PaperSizeUnavailable, pageDlg.LastDriverCheck?.State);
                    Assert.Equal(WarnBgColor, ((SolidColorBrush)pageDlg.DriverPaperStatusBorder.Background).Color);
                    Assert.Contains("无法获取驱动纸张尺寸", printDlg.DialogPrinterStatusText.Text);
                    Assert.Equal(WarnTextColor, ((SolidColorBrush)printDlg.DialogPrinterStatusText.Foreground).Color);
                    Assert.Contains("无法获取驱动纸张尺寸", mainWindow.PrinterStatusTextForTest);
                    Assert.Equal(WarnTextColor, ((SolidColorBrush)mainStatusBlock.Foreground).Color);

                    // 7) Offline-Printer -> Red Error across all 3 surfaces (no stale green/blue/yellow residue)
                    SwitchAndSync("Offline-Printer");
                    Assert.Equal(DriverPaperCheckState.PrinterUnavailable, pageDlg.LastDriverCheck?.State);
                    Assert.False(pageDlg.LastDriverCheck?.CanSubmit);
                    Assert.Equal(ErrorBgColor, ((SolidColorBrush)pageDlg.DriverPaperStatusBorder.Background).Color);
                    Assert.Equal(ErrorTextColorDialog, ((SolidColorBrush)pageDlg.DriverPaperStatusText.Foreground).Color);
                    Assert.Contains("不可用", printDlg.DialogPrinterStatusText.Text);
                    Assert.Equal(ErrorTextColorStatus, ((SolidColorBrush)printDlg.DialogPrinterStatusText.Foreground).Color);
                    Assert.Contains("不可用", mainWindow.PrinterStatusTextForTest);
                    Assert.Equal(ErrorTextColorStatus, ((SolidColorBrush)mainStatusBlock.Foreground).Color);
                });
            }
            finally
            {
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }
    }
}
