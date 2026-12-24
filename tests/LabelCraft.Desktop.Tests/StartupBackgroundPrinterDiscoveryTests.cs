using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;
using System.Windows.Threading;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Printing.Backends;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class StartupBackgroundPrinterDiscoveryTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; } = new DateTime(2026, 12, 23, 8, 40, 0);
        }

        private sealed class FakeDiagnosticLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogWarning(string category, string errorCode, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? exception = null) { }
        }

        private sealed class CountingPrintBackend : IPrintBackend
        {
            private readonly Func<string, PrinterMediaInfo>? _mediaFactory;
            public int StatusQueryCount;
            public int MediaQueryCount;
            public string? LastQueriedPrinter;

            public CountingPrintBackend(Func<string, PrinterMediaInfo>? mediaFactory = null)
            {
                _mediaFactory = mediaFactory;
            }

            public string BackendName => "CountingFakeBackend";

            public PrinterStatusInfo QueryPrinterStatus(string printerName)
            {
                Interlocked.Increment(ref StatusQueryCount);
                LastQueriedPrinter = printerName;
                return new PrinterStatusInfo
                {
                    PrinterName = printerName ?? string.Empty,
                    IsOnline = true,
                    StatusText = "就绪"
                };
            }

            public PrinterMediaInfo QueryPrinterMedia(string printerName)
            {
                Interlocked.Increment(ref MediaQueryCount);
                LastQueriedPrinter = printerName;
                if (_mediaFactory != null)
                {
                    return _mediaFactory(printerName ?? string.Empty);
                }

                return new PrinterMediaInfo
                {
                    PrinterName = printerName ?? string.Empty,
                    IsAvailable = true,
                    DpiX = 300,
                    DpiY = 300,
                    PaperSizeAvailable = true,
                    PaperWidthMm = 80,
                    PaperHeightMm = 50
                };
            }

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = 1 });
        }

        private static void RunOnSta(Action action)
        {
            Exception? caught = null;
            var thread = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    caught = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (caught != null)
            {
                throw new AggregateException(caught);
            }
        }

        private static void PumpDispatcherUntil(Func<bool> condition, int timeoutMs = 5000)
        {
            var deadline = Environment.TickCount64 + timeoutMs;
            while (!condition())
            {
                if (Environment.TickCount64 > deadline)
                {
                    throw new TimeoutException("Timed out waiting for background printer discovery.");
                }

                var frame = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(
                    DispatcherPriority.Background,
                    new DispatcherOperationCallback(_ =>
                    {
                        frame.Continue = false;
                        return null;
                    }),
                    null);
                Dispatcher.PushFrame(frame);
                Thread.Sleep(5);
            }
        }

        private static string CreateTempConfigPath()
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_StartupPerf_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, "config.json");
        }

        [Fact]
        public void DeferredStartup_DoesNotQueryPrintersInConstructor_AndRunsSingleBackgroundQuery()
        {
            var cfgPath = CreateTempConfigPath();
            try
            {
                RunOnSta(() =>
                {
                    var enumerateCount = 0;
                    var backend = new CountingPrintBackend();
                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(cfgPath),
                        backend: backend,
                        installedPrintersProvider: () =>
                        {
                            Interlocked.Increment(ref enumerateCount);
                            return new[] { "Zebra-Fast-300", "PDF-Lite" };
                        },
                        clock: new FixedClock(),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true,
                        deferInitialPrinterQuery: true);
                    try
                    {
                        // Constructor must not block on printer enumeration or driver query
                        Assert.True(win.IsInitialPrinterDiscoveryPendingForTest);
                        Assert.Equal(0, Volatile.Read(ref enumerateCount));
                        Assert.Equal(0, Volatile.Read(ref backend.StatusQueryCount));
                        Assert.Equal(0, Volatile.Read(ref backend.MediaQueryCount));
                        Assert.Contains("正在后台检测本机打印机", win.PrinterStatusTextForTest);
                        // Startup preview should only render once (not duplicated between Bind and SetDesignMode)
                        Assert.Equal(1, win.LivePreviewRenderCountForTest);

                        win.TriggerDeferredPrinterDiscoveryForTest();
                        Assert.NotNull(win.InitialPrinterDiscoveryTaskForTest);
                        PumpDispatcherUntil(() => win.InitialPrinterDiscoveryTaskForTest!.IsCompleted);
                        win.InitialPrinterDiscoveryTaskForTest!.GetAwaiter().GetResult();

                        Assert.False(win.IsInitialPrinterDiscoveryPendingForTest);
                        Assert.Equal(1, Volatile.Read(ref enumerateCount));
                        Assert.Equal(1, Volatile.Read(ref backend.StatusQueryCount));
                        Assert.Equal(1, Volatile.Read(ref backend.MediaQueryCount));
                        var combo = (ComboBox)win.FindName("PrinterCombo")!;
                        Assert.Equal(2, combo.Items.Count);
                        Assert.Equal("Zebra-Fast-300", combo.SelectedItem);
                        Assert.Contains("300 dpi", win.PrinterStatusTextForTest);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(cfgPath)!, recursive: true); } catch { }
            }
        }

        [Fact]
        public void DeferredStartup_EmptyPrinterList_UpdatesWarningStatus()
        {
            var cfgPath = CreateTempConfigPath();
            try
            {
                RunOnSta(() =>
                {
                    var backend = new CountingPrintBackend();
                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(cfgPath),
                        backend: backend,
                        installedPrintersProvider: () => Array.Empty<string>(),
                        clock: new FixedClock(),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true,
                        deferInitialPrinterQuery: true);
                    try
                    {
                        win.TriggerDeferredPrinterDiscoveryForTest();
                        PumpDispatcherUntil(() => win.InitialPrinterDiscoveryTaskForTest!.IsCompleted);
                        win.InitialPrinterDiscoveryTaskForTest!.GetAwaiter().GetResult();

                        Assert.False(win.IsInitialPrinterDiscoveryPendingForTest);
                        Assert.Equal(0, Volatile.Read(ref backend.StatusQueryCount));
                        Assert.Equal(0, Volatile.Read(ref backend.MediaQueryCount));
                        Assert.Contains("未检测到可用本机打印机", win.PrinterStatusTextForTest);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(cfgPath)!, recursive: true); } catch { }
            }
        }

        [Fact]
        public void DeferredStartup_ManualRefreshPreemptsSlowBackgroundDiscovery_WithoutStaleOverwrite()
        {
            var cfgPath = CreateTempConfigPath();
            try
            {
                RunOnSta(() =>
                {
                    using var gate = new ManualResetEventSlim(false);
                    var callIndex = 0;
                    var backend = new CountingPrintBackend(name => new PrinterMediaInfo
                    {
                        PrinterName = name,
                        IsAvailable = true,
                        DpiX = name == "Fresh-Printer" ? 600 : 203,
                        DpiY = name == "Fresh-Printer" ? 600 : 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    });

                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(cfgPath),
                        backend: backend,
                        installedPrintersProvider: () =>
                        {
                            var idx = Interlocked.Increment(ref callIndex);
                            if (idx == 1)
                            {
                                gate.Wait(TimeSpan.FromSeconds(5));
                                return new[] { "Stale-Printer" };
                            }

                            return new[] { "Fresh-Printer" };
                        },
                        clock: new FixedClock(),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true,
                        deferInitialPrinterQuery: true);
                    try
                    {
                        win.TriggerDeferredPrinterDiscoveryForTest();
                        // User opens dropdown / refreshes synchronously before background finishes
                        win.RefreshInstalledPrintersPreservingSelectionForTest();

                        var combo = (ComboBox)win.FindName("PrinterCombo")!;
                        Assert.Equal("Fresh-Printer", combo.SelectedItem);
                        Assert.Contains("600 dpi", win.PrinterStatusTextForTest);

                        // Unblock stale background task and ensure it does not overwrite current UI state
                        gate.Set();
                        PumpDispatcherUntil(() => win.InitialPrinterDiscoveryTaskForTest!.IsCompleted);
                        win.InitialPrinterDiscoveryTaskForTest!.GetAwaiter().GetResult();

                        Assert.Equal("Fresh-Printer", combo.SelectedItem);
                        Assert.Contains("600 dpi", win.PrinterStatusTextForTest);
                    }
                    finally
                    {
                        gate.Set();
                        win.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(cfgPath)!, recursive: true); } catch { }
            }
        }

        [Fact]
        public void SynchronousStartup_QueriesPrinterOnlyOnceInsteadOfTwice()
        {
            var cfgPath = CreateTempConfigPath();
            try
            {
                RunOnSta(() =>
                {
                    var backend = new CountingPrintBackend();
                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(cfgPath),
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Sync" },
                        clock: new FixedClock(),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true,
                        deferInitialPrinterQuery: false);
                    try
                    {
                        Assert.Equal(1, Volatile.Read(ref backend.StatusQueryCount));
                        Assert.Equal(1, Volatile.Read(ref backend.MediaQueryCount));
                        Assert.Equal(1, win.LivePreviewRenderCountForTest);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(cfgPath)!, recursive: true); } catch { }
            }
        }

        [Fact]
        public void DeferredStartup_StatusRefreshWhilePending_DoesNotAbortDiscoveryOrShowFalseNoPrinter()
        {
            var cfgPath = CreateTempConfigPath();
            try
            {
                RunOnSta(() =>
                {
                    using var gate = new ManualResetEventSlim(false);
                    var backend = new CountingPrintBackend();
                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(cfgPath),
                        backend: backend,
                        installedPrintersProvider: () =>
                        {
                            gate.Wait(TimeSpan.FromSeconds(5));
                            return new[] { "Zebra-After-StatusRefresh" };
                        },
                        clock: new FixedClock(),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true,
                        deferInitialPrinterQuery: true);
                    try
                    {
                        win.TriggerDeferredPrinterDiscoveryForTest();

                        // Simulate non-list status refresh while Phase 1 discovery is still pending (e.g., PageSetup canceled)
                        win.RefreshPrinterStatusForTest();
                        Assert.True(win.IsInitialPrinterDiscoveryPendingForTest);
                        Assert.Contains("正在后台检测本机打印机", win.PrinterStatusTextForTest);
                        Assert.DoesNotContain("未检测到可用本机打印机", win.PrinterStatusTextForTest);

                        gate.Set();
                        PumpDispatcherUntil(() => win.InitialPrinterDiscoveryTaskForTest!.IsCompleted);
                        win.InitialPrinterDiscoveryTaskForTest!.GetAwaiter().GetResult();

                        Assert.False(win.IsInitialPrinterDiscoveryPendingForTest);
                        var combo = (ComboBox)win.FindName("PrinterCombo")!;
                        Assert.Single(combo.Items);
                        Assert.Equal("Zebra-After-StatusRefresh", combo.SelectedItem);
                        Assert.Contains("300 dpi", win.PrinterStatusTextForTest);
                    }
                    finally
                    {
                        gate.Set();
                        win.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(cfgPath)!, recursive: true); } catch { }
            }
        }

        [Fact]
        public void DeferredStartup_DesignPrintDialogSyncAndFirstItemSelection_ClearsPendingAndPreventsStaleOverwrite()
        {
            var cfgPath = CreateTempConfigPath();
            try
            {
                RunOnSta(() =>
                {
                    using var gate = new ManualResetEventSlim(false);
                    var cfgSvc = new LocalAppConfigService(cfgPath);
                    var backend = new CountingPrintBackend(name => new PrinterMediaInfo
                    {
                        PrinterName = name,
                        IsAvailable = true,
                        DpiX = name == "Dialog-First-Printer" ? 600 : 203,
                        DpiY = name == "Dialog-First-Printer" ? 600 : 203,
                        PaperSizeAvailable = true,
                        PaperWidthMm = 80,
                        PaperHeightMm = 50
                    });

                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: cfgSvc,
                        backend: backend,
                        installedPrintersProvider: () =>
                        {
                            gate.Wait(TimeSpan.FromSeconds(5));
                            return new[] { "Slow-Background-Printer" };
                        },
                        clock: new FixedClock(),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true,
                        deferInitialPrinterQuery: true);
                    try
                    {
                        win.TriggerDeferredPrinterDiscoveryForTest();

                        // User clicks Print in design mode before background discovery completes and picks the 1st printer
                        win.SyncMainWindowPrinterListForTest(
                            new[] { "Dialog-First-Printer", "Dialog-Second-Printer" },
                            hasRefreshedPrinters: true);
                        win.ApplyDesignPrintDialogSelection("Dialog-First-Printer", copies: 2);

                        Assert.False(win.IsInitialPrinterDiscoveryPendingForTest);
                        var combo = (ComboBox)win.FindName("PrinterCombo")!;
                        Assert.Equal("Dialog-First-Printer", combo.SelectedItem);
                        Assert.Contains("600 dpi", win.PrinterStatusTextForTest);

                        var tplKey = win.CurrentLoaded!.Template.TemplateId.ToString("N");
                        Assert.Equal("Dialog-First-Printer", cfgSvc.GetRememberedPrinter(tplKey));

                        // Unblock slow background task; it must NOT overwrite dialog selection
                        gate.Set();
                        PumpDispatcherUntil(() => win.InitialPrinterDiscoveryTaskForTest!.IsCompleted);
                        win.InitialPrinterDiscoveryTaskForTest!.GetAwaiter().GetResult();

                        Assert.False(win.IsInitialPrinterDiscoveryPendingForTest);
                        Assert.Equal("Dialog-First-Printer", combo.SelectedItem);
                        Assert.Contains("600 dpi", win.PrinterStatusTextForTest);
                    }
                    finally
                    {
                        gate.Set();
                        win.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(cfgPath)!, recursive: true); } catch { }
            }
        }

        [Fact]
        public void DeferredStartup_CancelDialogDuringPhase2AndSelectionChange_PreservesStatusConsistency()
        {
            var cfgPath = CreateTempConfigPath();
            try
            {
                RunOnSta(() =>
                {
                    using var phase2Entered = new ManualResetEventSlim(false);
                    using var phase2Gate = new ManualResetEventSlim(false);
                    var backend = new CountingPrintBackend(name =>
                    {
                        if (name == "Zebra-Phase2")
                        {
                            phase2Entered.Set();
                            phase2Gate.Wait(TimeSpan.FromSeconds(5));
                        }

                        return new PrinterMediaInfo
                        {
                            PrinterName = name,
                            IsAvailable = true,
                            DpiX = name == "Zebra-Phase2" ? 300 : 600,
                            DpiY = name == "Zebra-Phase2" ? 300 : 600,
                            PaperSizeAvailable = true,
                            PaperWidthMm = 80,
                            PaperHeightMm = 50
                        };
                    });

                    var win = new MainWindow(
                        repository: new AlblTemplateRepository(),
                        configService: new LocalAppConfigService(cfgPath),
                        backend: backend,
                        installedPrintersProvider: () => new[] { "Zebra-Phase2" },
                        clock: new FixedClock(),
                        logger: new FakeDiagnosticLogger(),
                        suppressModalDialogs: true,
                        deferInitialPrinterQuery: true);
                    try
                    {
                        win.TriggerDeferredPrinterDiscoveryForTest();
                        // Pump until Phase 1 finishes and Phase 2 enters QueryPrinterMedia
                        PumpDispatcherUntil(() => phase2Entered.IsSet);
                        Assert.False(win.IsInitialPrinterDiscoveryPendingForTest);

                        // Simulate user canceling PrintOptionsDialog after list refresh (same selected printer)
                        win.SyncMainWindowPrinterListForTest(new[] { "Zebra-Phase2", "PDF-New" }, hasRefreshedPrinters: true);

                        // Unblock Phase 2; it must NOT have been killed by SyncMainWindowPrinterList
                        phase2Gate.Set();
                        PumpDispatcherUntil(() => win.InitialPrinterDiscoveryTaskForTest!.IsCompleted);
                        win.InitialPrinterDiscoveryTaskForTest!.GetAwaiter().GetResult();

                        Assert.Contains("300 dpi", win.PrinterStatusTextForTest);
                        Assert.DoesNotContain("正在后台检测", win.PrinterStatusTextForTest);

                        // Now simulate dialog refresh where previous printer was removed -> selection changes to new printer
                        win.SyncMainWindowPrinterListForTest(new[] { "Replacement-600" }, hasRefreshedPrinters: true);
                        var combo = (ComboBox)win.FindName("PrinterCombo")!;
                        Assert.Equal("Replacement-600", combo.SelectedItem);
                        Assert.Contains("600 dpi", win.PrinterStatusTextForTest);
                    }
                    finally
                    {
                        phase2Gate.Set();
                        win.Close();
                    }
                });
            }
            finally
            {
                try { Directory.Delete(Path.GetDirectoryName(cfgPath)!, recursive: true); } catch { }
            }
        }
    }
}
