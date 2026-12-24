using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Desktop.Services;
using LabelCraft.Desktop.Views;
using Velopack.Sources;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class AutoUpdateServiceAndUiTests
    {
        private sealed class FakeUpdateEngine : IAppUpdateEngine
        {
            public int CheckCallCount { get; private set; }
            public int DownloadCallCount { get; private set; }
            public int ApplyCallCount { get; private set; }
            public ResolvedUpdateSource? LastCheckedSource { get; private set; }
            public Func<ResolvedUpdateSource, CancellationToken, Task<EngineUpdateCheckOutput>>? CheckHandler { get; set; }
            public Func<ResolvedUpdateSource, object, Action<int>?, CancellationToken, Task>? DownloadHandler { get; set; }
            public Action<ResolvedUpdateSource, object>? ApplyHandler { get; set; }

            public Task<EngineUpdateCheckOutput> CheckForUpdatesAsync(ResolvedUpdateSource source, CancellationToken ct)
            {
                CheckCallCount++;
                LastCheckedSource = source;
                if (CheckHandler != null)
                {
                    return CheckHandler(source, ct);
                }

                return Task.FromResult(new EngineUpdateCheckOutput
                {
                    IsInstalled = true,
                    CurrentVersion = "0.14.0",
                    HasUpdate = false
                });
            }

            public Task DownloadUpdatesAsync(ResolvedUpdateSource source, object nativeHandle, Action<int>? onProgress, CancellationToken ct)
            {
                DownloadCallCount++;
                if (DownloadHandler != null)
                {
                    return DownloadHandler(source, nativeHandle, onProgress, ct);
                }

                onProgress?.Invoke(50);
                onProgress?.Invoke(100);
                return Task.CompletedTask;
            }

            public void ApplyUpdatesAndRestart(ResolvedUpdateSource source, object nativeHandle)
            {
                ApplyCallCount++;
                ApplyHandler?.Invoke(source, nativeHandle);
            }
        }

        [Fact]
        public void TC_UPD_01_ResolveSource_SupportsFourModes_AndRejectsInvalidInputs()
        {
            var gh = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.GitHub,
                GitHubRepositoryUrl = "https://github.com/88887/LabelCraft"
            });
            Assert.True(gh.IsValid);
            Assert.False(gh.IsDisabled);
            Assert.IsType<GithubSource>(gh.VelopackSource);

            var http = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.Http,
                HttpFeedUrl = "http://10.0.0.10:8080/labelcraft/updates"
            });
            Assert.True(http.IsValid);
            Assert.IsType<SimpleWebSource>(http.VelopackSource);

            var unc = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.LocalDirectory,
                LocalFeedPath = @"\\fileserver\LabelCraft\updates"
            });
            Assert.True(unc.IsValid);
            Assert.IsType<SimpleFileSource>(unc.VelopackSource);

            var localDir = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.LocalDirectory,
                LocalFeedPath = @"D:\Updates\LabelCraft"
            });
            Assert.True(localDir.IsValid);
            Assert.IsType<SimpleFileSource>(localDir.VelopackSource);

            var disabled = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.Disabled
            });
            Assert.True(disabled.IsValid);
            Assert.True(disabled.IsDisabled);
            Assert.Null(disabled.VelopackSource);

            // Invalid inputs fail-closed
            var badHttp = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.Http,
                HttpFeedUrl = "ftp://10.0.0.10/updates"
            });
            Assert.False(badHttp.IsValid);

            var credHttp = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.Http,
                HttpFeedUrl = "http://user:secret@10.0.0.10/updates"
            });
            Assert.False(credHttp.IsValid);

            var relativeDir = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.LocalDirectory,
                LocalFeedPath = @"relative\updates"
            });
            Assert.False(relativeDir.IsValid);

            var badGh = AppUpdateService.ResolveSource(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.GitHub,
                GitHubRepositoryUrl = "https://github.com/only-owner"
            });
            Assert.False(badGh.IsValid);
        }

        [Fact]
        public async Task TC_UPD_01_And_02_Disabled_Offline_And_NotInstalled_DegradeSafelyWithoutSensitiveLeak()
        {
            var engine = new FakeUpdateEngine();
            var service = new AppUpdateService(engine);

            // Disabled: never calls engine
            var disabledResult = await service.CheckForUpdatesAsync(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.Disabled
            });
            Assert.Equal(AppUpdateStatusKind.Disabled, disabledResult.Status);
            Assert.Equal(0, engine.CheckCallCount);

            // NotInstalled: degrades cleanly
            engine.CheckHandler = (_, _) => Task.FromResult(new EngineUpdateCheckOutput
            {
                IsInstalled = false,
                CurrentVersion = "0.14.0.0",
                HasUpdate = false
            });
            var notInstalled = await service.CheckForUpdatesAsync(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.GitHub
            }, isSilentBackground: true);
            Assert.Equal(AppUpdateStatusKind.NotInstalled, notInstalled.Status);
            Assert.False(notInstalled.IsInstalled);

            // Network/IO error: sanitized, no raw path or stack trace
            const string sensitivePath = @"C:\Users\SecretOperator\PrivateShare\releases.win.json";
            engine.CheckHandler = (_, _) => throw new FileNotFoundException($"Could not find file '{sensitivePath}'", sensitivePath);
            var failed = await service.CheckForUpdatesAsync(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.LocalDirectory,
                LocalFeedPath = @"D:\Updates\LabelCraft"
            });
            Assert.Equal(AppUpdateStatusKind.Failed, failed.Status);
            Assert.DoesNotContain("SecretOperator", failed.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("at LabelCraft", failed.Message, StringComparison.OrdinalIgnoreCase);

            engine.CheckHandler = (_, _) => throw new HttpRequestException("Host unreachable: https://internal-secret-host/token=abc");
            var netFailed = await service.CheckForUpdatesAsync(new AppUpdateSettings
            {
                SourceMode = AppUpdateSourceMode.Http,
                HttpFeedUrl = "http://10.0.0.10:8080/updates"
            });
            Assert.Equal(AppUpdateStatusKind.Failed, netFailed.Status);
            Assert.DoesNotContain("token=abc", netFailed.Message, StringComparison.OrdinalIgnoreCase);
        }

        [Fact]
        public void TC_UPD_03_LocalAppConfig_BackwardCompatible_And_FourModesRoundTrip()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-UpdCfg-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var configPath = Path.Combine(tempDir, "config.json");
                // Legacy config without "update" node
                File.WriteAllText(configPath, """
                {
                  "templatePrinterBindings": { "t1": "Zebra ZT411" },
                  "recentTemplates": [ "D:\\Templates\\demo.albl" ]
                }
                """);

                var svc = new LocalAppConfigService(configPath);
                var loaded = svc.Load();
                Assert.NotNull(loaded.Update);
                Assert.Equal(AppUpdateSourceMode.GitHub, loaded.Update.SourceMode);
                Assert.True(loaded.Update.AutoCheckOnStartup);
                Assert.Equal(AppUpdateSettings.DefaultGitHubRepositoryUrl, loaded.Update.GitHubRepositoryUrl);
                Assert.Equal("Zebra ZT411", loaded.TemplatePrinterBindings["t1"]);

                // Round-trip HTTP
                svc.SaveUpdateSettings(new AppUpdateSettings
                {
                    SourceMode = AppUpdateSourceMode.Http,
                    AutoCheckOnStartup = false,
                    HttpFeedUrl = "http://192.168.1.50:8088/labelcraft"
                });
                var reloadedHttp = svc.Load();
                Assert.Equal(AppUpdateSourceMode.Http, reloadedHttp.Update.SourceMode);
                Assert.False(reloadedHttp.Update.AutoCheckOnStartup);
                Assert.Equal("http://192.168.1.50:8088/labelcraft", reloadedHttp.Update.HttpFeedUrl);
                Assert.Equal("Zebra ZT411", reloadedHttp.TemplatePrinterBindings["t1"]);

                // Round-trip LocalDirectory (UNC)
                svc.SaveUpdateSettings(new AppUpdateSettings
                {
                    SourceMode = AppUpdateSourceMode.LocalDirectory,
                    AutoCheckOnStartup = true,
                    LocalFeedPath = @"\\192.168.1.50\share\LabelCraft"
                });
                var reloadedUnc = svc.Load();
                Assert.Equal(AppUpdateSourceMode.LocalDirectory, reloadedUnc.Update.SourceMode);
                Assert.Equal(@"\\192.168.1.50\share\LabelCraft", reloadedUnc.Update.LocalFeedPath);

                // Round-trip Disabled
                svc.SaveUpdateSettings(new AppUpdateSettings
                {
                    SourceMode = AppUpdateSourceMode.Disabled,
                    AutoCheckOnStartup = false
                });
                var reloadedDisabled = svc.Load();
                Assert.Equal(AppUpdateSourceMode.Disabled, reloadedDisabled.Update.SourceMode);

                // Invalid settings rejected
                var ex = Assert.Throws<LabelCraftException>(() => svc.SaveUpdateSettings(new AppUpdateSettings
                {
                    SourceMode = AppUpdateSourceMode.Http,
                    HttpFeedUrl = "not-a-url"
                }));
                Assert.Equal(LabelCraftErrorCode.InvalidArgument, ex.ErrorCode);
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public async Task TC_UPD_04_RestartGuard_BlocksDuringPrintingOrUnsavedChanges_AndAllowsWhenClean()
        {
            var engine = new FakeUpdateEngine
            {
                CheckHandler = (_, _) => Task.FromResult(new EngineUpdateCheckOutput
                {
                    IsInstalled = true,
                    CurrentVersion = "0.14.0",
                    HasUpdate = true,
                    TargetVersion = "0.15.0",
                    ReleaseNotesSummary = "新增自动更新",
                    NativeHandle = new object()
                })
            };

            var service = new AppUpdateService(engine);
            var check = await service.CheckForUpdatesAsync(new AppUpdateSettings { SourceMode = AppUpdateSourceMode.GitHub });
            Assert.Equal(AppUpdateStatusKind.UpdateAvailable, check.Status);

            var progressValues = new List<int>();
            var download = await service.DownloadPendingUpdateAsync(p => progressValues.Add(p));
            Assert.Equal(AppUpdateStatusKind.ReadyToRestart, download.Status);
            Assert.Contains(100, progressValues);

            // Blocked while printing
            var blockedPrint = service.TryApplyUpdateAndRestart(isPrinting: true, hasUnsavedChanges: false);
            Assert.False(blockedPrint.CanRestart);
            Assert.Contains("打印", blockedPrint.Message);
            Assert.Equal(0, engine.ApplyCallCount);

            // Blocked while unsaved changes exist
            var blockedDirty = service.TryApplyUpdateAndRestart(isPrinting: false, hasUnsavedChanges: true);
            Assert.False(blockedDirty.CanRestart);
            Assert.Contains("未保存", blockedDirty.Message);
            Assert.Equal(0, engine.ApplyCallCount);

            // Allowed when clean
            var allowed = service.TryApplyUpdateAndRestart(isPrinting: false, hasUnsavedChanges: false);
            Assert.True(allowed.CanRestart);
            Assert.Equal(1, engine.ApplyCallCount);
        }

        [Fact]
        public void TC_UPD_06_LifecycleShellCallbacks_InvokeRegisterAndUnregisterSafely()
        {
            var registered = 0;
            var unregistered = 0;

            Assert.True(Program.HandleLifecycleShellRegistration("after-install", "0.14.0", register: true, () =>
            {
                registered++;
                return new ShellAssociationResult { Succeeded = true, ThumbnailHandlerRegistered = true };
            }));
            Assert.True(Program.HandleLifecycleShellRegistration("after-update", "0.15.0", register: true, () =>
            {
                registered++;
                return new ShellAssociationResult { Succeeded = true, ThumbnailHandlerRegistered = true };
            }));
            Assert.True(Program.HandleLifecycleShellRegistration("before-uninstall", "0.15.0", register: false, () =>
            {
                unregistered++;
                return new ShellAssociationResult { Succeeded = true };
            }));

            Assert.Equal(2, registered);
            Assert.Equal(1, unregistered);

            // Exception inside shell registration must be swallowed safely
            Assert.False(Program.HandleLifecycleShellRegistration("after-update", "0.15.0", register: true, () =>
                throw new InvalidOperationException("simulated registry error")));
        }

        [Fact]
        public void TC_UPD_02_DiagnosticLog_RotatesBySize_AndCleansExpiredRetentionLogs()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-UpdLog-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var now = new DateTime(2026, 12, 23, 15, 0, 0);
                var expiredLog = Path.Combine(tempDir, "updater-20261201.log");
                var recentLog = Path.Combine(tempDir, "updater-20261220.log");
                File.WriteAllText(expiredLog, "old-log");
                File.WriteAllText(recentLog, "recent-log");

                // Write first entry above small test threshold to trigger rotation on second write
                AppUpdateService.WriteSanitizedDiagnosticLogToDirectory(
                    tempDir, "check", new string('a', 120), now, maxFileBytes: 100, retentionDays: 14);
                AppUpdateService.WriteSanitizedDiagnosticLogToDirectory(
                    tempDir, "check", "after-rotate", now.AddSeconds(1), maxFileBytes: 100, retentionDays: 14);

                Assert.False(File.Exists(expiredLog));
                Assert.True(File.Exists(recentLog));
                Assert.True(File.Exists(Path.Combine(tempDir, "updater-20261223.log")));
                Assert.True(File.Exists(Path.Combine(tempDir, "updater-20261223.1.log")));
                Assert.Contains("after-rotate", File.ReadAllText(Path.Combine(tempDir, "updater-20261223.log")));
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }
        }

        [Fact]
        public void TC_UPD_05_WpfUi_Menu_Badge_SettingsDialog_And_RestartGuard()
        {
            RunOnSta(() =>
            {
                var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraft-UpdUi-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    var configPath = Path.Combine(tempDir, "config.json");
                    var configService = new LocalAppConfigService(configPath);
                    var engine = new FakeUpdateEngine
                    {
                        CheckHandler = (_, _) => Task.FromResult(new EngineUpdateCheckOutput
                        {
                            IsInstalled = true,
                            CurrentVersion = "0.14.0",
                            HasUpdate = true,
                            TargetVersion = "0.15.0",
                            ReleaseNotesSummary = "测试更新说明",
                            NativeHandle = new object()
                        })
                    };
                    var updateService = new AppUpdateService(engine);
                    var window = new MainWindow(
                        configService: configService,
                        installedPrintersProvider: () => Array.Empty<string>(),
                        suppressModalDialogs: true,
                        updateService: updateService);

                    // Menu entry exists
                    Assert.NotNull(window.FindName("CheckUpdatesMenuBtn"));

                    // Silent startup check reveals gentle bottom badge without forcing restart
                    var silentResult = RunTaskPumpingDispatcher(window.RunSilentStartupUpdateCheckAsync());
                    Assert.NotNull(silentResult);
                    Assert.Equal(AppUpdateStatusKind.UpdateAvailable, silentResult!.Status);

                    var badgeBtn = Assert.IsType<System.Windows.Controls.Button>(window.FindName("UpdateAvailableBadgeBtn"));
                    Assert.Equal(Visibility.Visible, badgeBtn.Visibility);
                    Assert.Contains("0.15.0", badgeBtn.Content?.ToString());
                    Assert.Equal(0, engine.ApplyCallCount);

                    // Open UpdateSettingsDialog via MainWindow hook and test save/cancel/guard
                    var openedDialog = false;
                    window.ShowUpdateSettingsDialogOverride = (dlg, _) =>
                    {
                        openedDialog = true;
                        // Initial check result carried into dialog
                        Assert.Equal(Visibility.Visible, dlg.DownloadUpdateBtn.Visibility);

                        // Switch to LocalDirectory with invalid path -> rejected
                        dlg.SourceModeCombo.SelectedIndex = 2;
                        dlg.LocalFeedPathBox.Text = "relative/path";
                        Assert.False(dlg.TrySaveCurrentSettings());
                        Assert.Equal(Visibility.Visible, dlg.ValidationErrorBanner.Visibility);

                        // Valid UNC path -> saved
                        dlg.LocalFeedPathBox.Text = @"\\fileserver\LabelCraft\updates";
                        Assert.True(dlg.TrySaveCurrentSettings());
                        Assert.Equal(AppUpdateSourceMode.LocalDirectory, configService.Load().Update.SourceMode);

                        // Download then test printing guard
                        var dl = RunTaskPumpingDispatcher(dlg.DownloadPendingUpdateFromUiAsync());
                        Assert.Equal(AppUpdateStatusKind.ReadyToRestart, dl.Status);
                        Assert.Equal(Visibility.Visible, dlg.RestartUpdateBtn.Visibility);

                        window.IsPrintingForTest = true;
                        var blocked = dlg.TryRestartToApplyUpdate();
                        Assert.False(blocked.CanRestart);
                        Assert.Equal(Visibility.Visible, dlg.GuardWarningBanner.Visibility);
                        window.IsPrintingForTest = false;
                    };

                    window.OpenUpdateSettingsDialog();
                    Assert.True(openedDialog);
                    window.Close();
                }
                finally
                {
                    try { Directory.Delete(tempDir, recursive: true); } catch { }
                }
            });
        }

        private static T RunTaskPumpingDispatcher<T>(Task<T> task)
        {
            if (!task.IsCompleted)
            {
                var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                var frame = new System.Windows.Threading.DispatcherFrame();
                task.ContinueWith(_ => dispatcher.BeginInvoke(() => frame.Continue = false), TaskScheduler.Default);
                if (!task.IsCompleted)
                {
                    System.Windows.Threading.Dispatcher.PushFrame(frame);
                }
            }

            return task.GetAwaiter().GetResult();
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
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();

            if (captured != null)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(captured).Throw();
            }
        }
    }
}
