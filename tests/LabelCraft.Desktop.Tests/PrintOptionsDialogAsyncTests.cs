using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using LabelCraft.Core.Models;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Views;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class PrintOptionsDialogAsyncTests
    {
        private sealed class CountingPrintBackend : IPrintBackend
        {
            private readonly Func<string, PrinterStatusInfo>? _statusFactory;
            private readonly Func<string, PrinterMediaInfo>? _mediaFactory;

            public int StatusQueryCount => Volatile.Read(ref _statusQueryCount);
            public int MediaQueryCount => Volatile.Read(ref _mediaQueryCount);
            private int _statusQueryCount;
            private int _mediaQueryCount;

            public CountingPrintBackend(
                Func<string, PrinterStatusInfo>? statusFactory = null,
                Func<string, PrinterMediaInfo>? mediaFactory = null)
            {
                _statusFactory = statusFactory;
                _mediaFactory = mediaFactory;
            }

            public string BackendName => "CountingPrintBackend";

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
            {
                Interlocked.Increment(ref _statusQueryCount);
                if (_statusFactory != null)
                {
                    return _statusFactory(printerName);
                }

                return new PrinterStatusInfo
                {
                    PrinterName = printerName,
                    IsOnline = true,
                    StatusText = "就绪"
                };
            }

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                Interlocked.Increment(ref _mediaQueryCount);
                if (_mediaFactory != null)
                {
                    return _mediaFactory(printerName);
                }

                return new PrinterMediaInfo
                {
                    PrinterName = printerName,
                    IsAvailable = true,
                    DpiX = 300,
                    DpiY = 300,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80,
                    PaperHeightMm = 50
                };
            }

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
        }

        private static LabelTemplate CreateSampleTemplate() => new()
        {
            Name = "ES3DB_80x50",
            Page = new PageSetup
            {
                LabelWidthMm = 80,
                LabelHeightMm = 50,
                Columns = 1
            }
        };

        private static void RunOnStaAsync(Func<Task> action)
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
                        await action();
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

        [Fact]
        public void PrintOptionsDialog_ConstructorDoesNotSynchronouslyQueryDriverOrSpooler()
        {
            RunOnStaAsync(() =>
            {
                var providerCalls = 0;
                var backend = new CountingPrintBackend();

                var dlg = new PrintOptionsDialog(
                    CreateSampleTemplate(),
                    new[] { "Zebra ZT410 (300 dpi)", "TSC TTP-244" },
                    currentPrinter: "Zebra ZT410 (300 dpi)",
                    initialCopies: 3,
                    isUnsavedDraft: true,
                    backend: backend,
                    installedPrintersProvider: () =>
                    {
                        Interlocked.Increment(ref providerCalls);
                        return new[] { "Zebra ZT410 (300 dpi)", "TSC TTP-244", "New USB Printer" };
                    });

                Assert.Equal(0, backend.StatusQueryCount);
                Assert.Equal(0, backend.MediaQueryCount);
                Assert.Equal(0, Volatile.Read(ref providerCalls));
                Assert.Equal("Zebra ZT410 (300 dpi)", dlg.DialogPrinterCombo.SelectedItem);
                Assert.Contains("正在检测打印机状态", dlg.DialogPrinterStatusText.Text);
                Assert.True(dlg.OpenPreferencesBtn.IsEnabled);
                Assert.True(dlg.TryConfirmSelectionForTest());
                Assert.Equal("Zebra ZT410 (300 dpi)", dlg.SelectedPrinter);
                Assert.Equal(3, dlg.SelectedCopies);

                return Task.CompletedTask;
            });
        }

        [Fact]
        public void PrintOptionsDialog_AsyncRefreshUpdatesPrinterListAndStatusOnce()
        {
            RunOnStaAsync(async () =>
            {
                var providerCalls = 0;
                var backend = new CountingPrintBackend(
                    mediaFactory: printer => new PrinterMediaInfo
                    {
                        PrinterName = printer,
                        IsAvailable = true,
                        DpiX = 300,
                        DpiY = 300,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 104.1,
                        PaperHeightMm = 101.6
                    });

                var dlg = new PrintOptionsDialog(
                    CreateSampleTemplate(),
                    new[] { "Zebra ZT410 (300 dpi)" },
                    currentPrinter: "Zebra ZT410 (300 dpi)",
                    initialCopies: 1,
                    isUnsavedDraft: false,
                    backend: backend,
                    installedPrintersProvider: () =>
                    {
                        Interlocked.Increment(ref providerCalls);
                        return new[] { "Zebra ZT410 (300 dpi)", "TSC TTP-244" };
                    });

                await dlg.RefreshSelectedPrinterStatusForTestAsync(refreshPrinterList: true);

                Assert.Equal(1, Volatile.Read(ref providerCalls));
                Assert.Equal(1, backend.StatusQueryCount);
                Assert.Equal(1, backend.MediaQueryCount);
                Assert.Equal(2, dlg.DialogPrinterCombo.Items.Count);
                Assert.Equal(2, dlg.LatestPrinters.Count);
                Assert.Equal("Zebra ZT410 (300 dpi)", dlg.DialogPrinterCombo.SelectedItem);
                Assert.Contains("状态：就绪", dlg.DialogPrinterStatusText.Text);
                Assert.Contains("104.1×101.6 mm", dlg.DialogPrinterStatusText.Text);
            });
        }

        [Fact]
        public void PrintOptionsDialog_StaleAsyncQueryDoesNotOverwriteNewerPrinterSelection()
        {
            RunOnStaAsync(async () =>
            {
                var slowEntered = new ManualResetEventSlim(false);
                var releaseSlow = new ManualResetEventSlim(false);

                var backend = new CountingPrintBackend(
                    mediaFactory: printer =>
                    {
                        if (printer == "Zebra-Slow")
                        {
                            slowEntered.Set();
                            releaseSlow.Wait(TimeSpan.FromSeconds(5));
                            return new PrinterMediaInfo
                            {
                                PrinterName = printer,
                                IsAvailable = false
                            };
                        }

                        return new PrinterMediaInfo
                        {
                            PrinterName = printer,
                            IsAvailable = true,
                            DpiX = 203,
                            DpiY = 203,
                            PaperSizeAvailable = true,
                            PaperWidthMm = 80,
                            PaperHeightMm = 50
                        };
                    });

                var dlg = new PrintOptionsDialog(
                    CreateSampleTemplate(),
                    new[] { "Zebra-Slow", "TSC-Fast" },
                    currentPrinter: "Zebra-Slow",
                    initialCopies: 1,
                    isUnsavedDraft: false,
                    backend: backend);

                var slowTask = dlg.RefreshSelectedPrinterStatusForTestAsync(refreshPrinterList: false);
                Assert.True(slowEntered.Wait(TimeSpan.FromSeconds(5)));

                // Switch to TSC-Fast while Zebra-Slow is still blocked in driver query
                dlg.DialogPrinterCombo.SelectedItem = "TSC-Fast";
                var fastTask = dlg.RefreshSelectedPrinterStatusForTestAsync(refreshPrinterList: false);
                await fastTask;

                Assert.Contains("203 dpi", dlg.DialogPrinterStatusText.Text);
                Assert.Contains("已核对", dlg.DialogPrinterStatusText.Text);

                // Release slow query and ensure it does not overwrite TSC-Fast status
                releaseSlow.Set();
                await slowTask;

                Assert.Contains("203 dpi", dlg.DialogPrinterStatusText.Text);
                Assert.Contains("已核对", dlg.DialogPrinterStatusText.Text);
            });
        }

        [Fact]
        public void PrintOptionsDialog_SwitchingPrinterDuringListRefreshDoesNotCancelListRefresh()
        {
            RunOnStaAsync(async () =>
            {
                var listEntered = new ManualResetEventSlim(false);
                var releaseList = new ManualResetEventSlim(false);
                var backend = new CountingPrintBackend();

                var dlg = new PrintOptionsDialog(
                    CreateSampleTemplate(),
                    new[] { "Zebra-A", "TSC-B" },
                    currentPrinter: "Zebra-A",
                    initialCopies: 1,
                    isUnsavedDraft: false,
                    backend: backend,
                    installedPrintersProvider: () =>
                    {
                        listEntered.Set();
                        releaseList.Wait(TimeSpan.FromSeconds(5));
                        return new[] { "Zebra-A", "TSC-B", "Brother-New" };
                    });

                var listTask = dlg.RefreshPrinterListForTestAsync();
                Assert.True(listEntered.Wait(TimeSpan.FromSeconds(5)));

                // User switches printer while spooler list enumeration is still running
                dlg.DialogPrinterCombo.SelectedItem = "TSC-B";
                await dlg.RefreshSelectedPrinterStatusForTestAsync(refreshPrinterList: false);

                releaseList.Set();
                await listTask;

                Assert.True(dlg.HasRefreshedPrinters);
                Assert.Equal(3, dlg.DialogPrinterCombo.Items.Count);
                Assert.Contains("Brother-New", dlg.LatestPrinters);
                Assert.Equal("TSC-B", dlg.DialogPrinterCombo.SelectedItem);
            });
        }

        [Fact]
        public void PrintOptionsDialog_DefersListUpdateWhileDropDownIsOpenAndAppliesOnClose()
        {
            RunOnStaAsync(async () =>
            {
                var backend = new CountingPrintBackend();
                var dlg = new PrintOptionsDialog(
                    CreateSampleTemplate(),
                    new[] { "Zebra-A", "TSC-B" },
                    currentPrinter: "Zebra-A",
                    initialCopies: 1,
                    isUnsavedDraft: false,
                    backend: backend,
                    installedPrintersProvider: () => new[] { "Zebra-A", "TSC-B", "Brother-New" });

                dlg.SetPrinterDropDownOpenForTest(true);
                await dlg.RefreshPrinterListForTestAsync();

                // While dropdown is open, existing items must remain untouched
                Assert.True(dlg.HasRefreshedPrinters);
                Assert.Equal(3, dlg.LatestPrinters.Count);
                Assert.Equal(2, dlg.DialogPrinterCombo.Items.Count);

                // User selects TSC-B and closes dropdown -> deferred list is applied while preserving TSC-B
                dlg.DialogPrinterCombo.SelectedItem = "TSC-B";
                dlg.SetPrinterDropDownOpenForTest(false);

                Assert.Equal(3, dlg.DialogPrinterCombo.Items.Count);
                Assert.Equal("TSC-B", dlg.DialogPrinterCombo.SelectedItem);
            });
        }

        [Fact]
        public void PrintOptionsDialog_EmptyRefreshedPrinterListClearsSelectionAndMarksRefreshed()
        {
            RunOnStaAsync(async () =>
            {
                var backend = new CountingPrintBackend();
                var dlg = new PrintOptionsDialog(
                    CreateSampleTemplate(),
                    new[] { "Zebra-Removed" },
                    currentPrinter: "Zebra-Removed",
                    initialCopies: 1,
                    isUnsavedDraft: false,
                    backend: backend,
                    installedPrintersProvider: () => Array.Empty<string>());

                Assert.False(dlg.HasRefreshedPrinters);

                await dlg.RefreshPrinterListForTestAsync();

                Assert.True(dlg.HasRefreshedPrinters);
                Assert.Empty(dlg.LatestPrinters);
                Assert.Empty(dlg.DialogPrinterCombo.Items);
                Assert.Null(dlg.DialogPrinterCombo.SelectedItem);
                Assert.False(dlg.OpenPreferencesBtn.IsEnabled);
                Assert.Contains("未检测到可用本机打印机", dlg.DialogPrinterStatusText.Text);
            });
        }

        [Fact]
        public void PrintOptionsDialog_ClosingDuringInFlightRefreshDoesNotThrow()
        {
            RunOnStaAsync(async () =>
            {
                var statusEntered = new ManualResetEventSlim(false);
                var releaseStatus = new ManualResetEventSlim(false);

                var backend = new CountingPrintBackend(
                    statusFactory: printer =>
                    {
                        statusEntered.Set();
                        releaseStatus.Wait(TimeSpan.FromSeconds(5));
                        return new PrinterStatusInfo { PrinterName = printer, IsOnline = true, StatusText = "就绪" };
                    });

                var dlg = new PrintOptionsDialog(
                    CreateSampleTemplate(),
                    new[] { "Zebra-A" },
                    currentPrinter: "Zebra-A",
                    initialCopies: 1,
                    isUnsavedDraft: false,
                    backend: backend);

                var refreshTask = dlg.RefreshSelectedPrinterStatusForTestAsync(refreshPrinterList: false);
                Assert.True(statusEntered.Wait(TimeSpan.FromSeconds(5)));

                // Close dialog before background driver query finishes
                dlg.Close();
                releaseStatus.Set();

                await refreshTask;
            });
        }
    }
}
