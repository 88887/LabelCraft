using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.IO.Pipes;
using System.Linq;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;
using LabelCraft.Rendering;
using LabelCraft.Rendering.Fonts;
using Microsoft.Win32;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class ShellIntegrationAndThumbnailTests
    {
        private sealed class FakeClock : IClock
        {
            public DateTime Now { get; } = new DateTime(2026, 12, 22, 10, 0, 0);
        }

        private sealed class FakeLogger : IDiagnosticLogger
        {
            public List<string> Errors { get; } = new();
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string safeMessage, Exception? exception = null)
                => Errors.Add($"{category}:{errorCode}:{safeMessage}");
        }

        private sealed class ThrowOnTemplateNameFontChecker : IFontChecker
        {
            private readonly string _throwTemplateName;
            public ThrowOnTemplateNameFontChecker(string throwTemplateName) => _throwTemplateName = throwTemplateName;
            public bool IsFontInstalled(string fontFamily) => true;
            public IReadOnlyList<string> FindMissingFonts(LabelTemplate template)
            {
                if (string.Equals(template?.Name, _throwTemplateName, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("Simulated post-mutation failure.");
                }
                return Array.Empty<string>();
            }
        }

        private sealed class FakeBackend : IPrintBackend
        {
            public string BackendName => "FakeShellTestBackend";
            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new()
            {
                PrinterName = printerName ?? string.Empty,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };
            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new()
            {
                PrinterName = printerName ?? string.Empty,
                IsOnline = true,
                StatusText = "就绪"
            };
            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
                => Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
        }

        private static string CreateTempDir()
        {
            var dir = Path.Combine(Path.GetTempPath(), "LabelCraft_ShellTests_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static LoadedTemplate CreateSampleTemplate(string name = "ShellTestLabel", bool withSerial = false)
        {
            var tpl = new LabelTemplate
            {
                Name = name,
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1 },
                Fields = new List<TemplateField>(),
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "txt_1",
                        Name = "文本 1",
                        XMm = 5,
                        YMm = 5,
                        WidthMm = 70,
                        HeightMm = 12,
                        FontFamily = "Arial",
                        FontSizePt = 12,
                        Segments = new List<DataSegment>
                        {
                            new DataSegment { IsFieldReference = false, Value = "LABELCRAFT-THUMB-TEST" }
                        }
                    }
                }
            };

            var runtime = new TemplateRuntimeState();
            if (withSerial)
            {
                tpl.Fields.Add(new TemplateField
                {
                    Id = "fld_sn",
                    DisplayName = "SN",
                    SourceType = FieldSourceType.SerialNumber,
                    SerialRule = new SerialRule
                    {
                        Prefix = "SN",
                        DigitLength = 5,
                        Step = 1
                    }
                });
                tpl.Elements.Add(new TextElement
                {
                    Id = "txt_sn",
                    Name = "文本 2",
                    XMm = 5,
                    YMm = 22,
                    WidthMm = 70,
                    HeightMm = 12,
                    FontFamily = "Arial",
                    FontSizePt = 12,
                    Segments = new List<DataSegment>
                    {
                        new DataSegment { IsFieldReference = true, Value = "fld_sn" }
                    }
                });
                runtime.SerialProgressMap["fld_sn"] = new SerialProgress
                {
                    LastUsedNumber = 42,
                    RulePrefixSnapshot = "SN",
                    RuleSuffixSnapshot = string.Empty,
                    RuleDigitLengthSnapshot = 5
                };
            }

            return new LoadedTemplate
            {
                Manifest = new TemplateManifest { SchemaVersion = 1, TemplateId = Guid.NewGuid() },
                Template = tpl,
                RuntimeState = runtime
            };
        }

        private static byte[]? ReadZipEntry(string alblPath, string entryName)
        {
            using var zip = ZipFile.OpenRead(alblPath);
            var entry = zip.GetEntry(entryName);
            if (entry == null) return null;
            using var s = entry.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }

        private static T AwaitOnDispatcher<T>(Func<Task<T>> asyncFunc)
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var prevContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
            try
            {
                var task = asyncFunc();
                var frame = new System.Windows.Threading.DispatcherFrame();
                task.ContinueWith(_ => frame.Continue = false, TaskScheduler.Default);
                System.Windows.Threading.Dispatcher.PushFrame(frame);
                return task.GetAwaiter().GetResult();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevContext);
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
                    System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown();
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

        [Fact]
        public async Task TC_SHL_01_SaveAndMigrationDraftEmbedBoundedPreviewPngWithoutSchemaBump()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var lockProvider = new CrossProcessTemplateLockProvider();

                // 1. 直接通过生成器 & 迁移草稿保存
                var draft = CreateSampleTemplate("MigrationDraft");
                var draftPath = Path.Combine(dir, "draft.albl");
                var dummySource = Path.Combine(dir, "source.xml");
                await File.WriteAllTextAsync(dummySource, "<xml/>");

                var saved = await MigrationWizardService.SaveDraftAsync(repo, lockProvider, draftPath, draft, dummySource);
                Assert.True(saved);

                var previewBytes = ReadZipEntry(draftPath, AlblTemplateRepository.PreviewEntryName);
                Assert.NotNull(previewBytes);
                Assert.True(previewBytes!.Length > 64);

                using var bmp = SKBitmap.Decode(previewBytes);
                Assert.NotNull(bmp);
                Assert.True(bmp!.Width <= TemplateThumbnailGenerator.MaxEdgePx);
                Assert.True(bmp.Height <= TemplateThumbnailGenerator.MaxEdgePx);
                Assert.Equal(TemplateThumbnailGenerator.MaxEdgePx, Math.Max(bmp.Width, bmp.Height)); // 80mm@203dpi=639px -> 缩放至 512px

                // 1px 浅灰边框断言
                var corner = bmp.GetPixel(0, 0);
                Assert.Equal(TemplateThumbnailGenerator.BorderColor.Red, corner.Red);
                Assert.Equal(TemplateThumbnailGenerator.BorderColor.Green, corner.Green);
                Assert.Equal(TemplateThumbnailGenerator.BorderColor.Blue, corner.Blue);

                // 白底断言（底部空白区）
                var innerBg = bmp.GetPixel(bmp.Width - 5, bmp.Height - 5);
                Assert.Equal(255, innerBg.Red);
                Assert.Equal(255, innerBg.Green);
                Assert.Equal(255, innerBg.Blue);

                // Schema 不升版
                var reloaded = await repo.LoadAsync(draftPath);
                Assert.Equal(1, reloaded.Manifest.SchemaVersion);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task TC_SHL_02_PreviewGenerationDoesNotAdvanceSerialAndRuntimeSavePreservesPreview()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var sample = CreateSampleTemplate("SerialLabel", withSerial: true);
                var fpBefore = DesignerTemplateSaveService.ComputeDesignFingerprint(sample.Template, sample.Assets);
                var serialBefore = sample.RuntimeState.SerialProgressMap["fld_sn"].LastUsedNumber;

                var previewBytes = TemplateThumbnailGenerator.GeneratePreviewPng(sample, clock: new FakeClock());
                Assert.NotNull(previewBytes);
                Assert.Equal(serialBefore, sample.RuntimeState.SerialProgressMap["fld_sn"].LastUsedNumber);
                Assert.Equal(fpBefore, DesignerTemplateSaveService.ComputeDesignFingerprint(sample.Template, sample.Assets));

                var path = Path.Combine(dir, "serial.albl");
                await repo.SaveTemplateAsync(path, sample, previewPng: previewBytes);

                var initialPreview = ReadZipEntry(path, AlblTemplateRepository.PreviewEntryName);
                Assert.NotNull(initialPreview);
                Assert.Equal(previewBytes, initialPreview);

                // 模拟打印后原子更新运行态（推进流水号）
                var updatedRuntime = new TemplateRuntimeState
                {
                    SerialProgressMap =
                    {
                        ["fld_sn"] = new SerialProgress
                        {
                            LastUsedNumber = 99,
                            RulePrefixSnapshot = "SN",
                            RuleSuffixSnapshot = string.Empty,
                            RuleDigitLengthSnapshot = 5
                        }
                    }
                };
                await repo.SaveRuntimeStateAtomicAsync(path, updatedRuntime);

                var afterRuntimePreview = ReadZipEntry(path, AlblTemplateRepository.PreviewEntryName);
                Assert.Equal(initialPreview, afterRuntimePreview);

                var reloaded = await repo.LoadAsync(path);
                Assert.Equal(99, reloaded.RuntimeState.SerialProgressMap["fld_sn"].LastUsedNumber);
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task TC_SHL_03_CommandLineAndSingleInstanceForwardingAndMultiTabActivation()
        {
            var dir = CreateTempDir();
            try
            {
                var repo = new AlblTemplateRepository();
                var file1 = Path.Combine(dir, "中文 模板 A.albl");
                var file2 = Path.Combine(dir, "template B.albl");
                await repo.SaveTemplateAsync(file1, CreateSampleTemplate("A"), previewPng: TemplateThumbnailGenerator.GeneratePreviewPng(CreateSampleTemplate("A")));
                await repo.SaveTemplateAsync(file2, CreateSampleTemplate("B"), previewPng: TemplateThumbnailGenerator.GeneratePreviewPng(CreateSampleTemplate("B")));

                // 1. 命令行解析
                Assert.Equal(ShellCommandAction.RegisterShell, ShellCommandLineService.Parse(new[] { "--register-shell" }).Action);
                Assert.Equal(ShellCommandAction.UnregisterShell, ShellCommandLineService.Parse(new[] { "--unregister-shell" }).Action);
                var parsedFiles = ShellCommandLineService.Parse(new[] { $"\"{file1}\"", file2, file1 });
                Assert.Equal(ShellCommandAction.LaunchApp, parsedFiles.Action);
                Assert.Equal(2, parsedFiles.FilePaths.Count);

                // 2. 单实例 Mutex + Named Pipe 转发
                var scope = "test_" + Guid.NewGuid().ToString("N");
                var receivedTcs = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);

                using var primary = new SingleInstanceActivationService(scope);
                Assert.True(primary.TryAcquirePrimaryInstance());
                primary.StartListening(paths =>
                {
                    receivedTcs.TrySetResult(paths);
                    return Task.CompletedTask;
                });

                using var secondary = new SingleInstanceActivationService(scope);
                Assert.False(secondary.TryAcquirePrimaryInstance());
                Assert.True(secondary.TryForwardToPrimaryInstance(new[] { file1, file2 }));

                var received = await receivedTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Equal(new[] { file1, file2 }, received);

                // 3. WPF MainWindow 多标签打开与同路径激活复用
                RunOnStaThread(() =>
                {
                    var configPath = Path.Combine(dir, "config.json");
                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(configPath),
                        backend: new FakeBackend(),
                        lockProvider: new CrossProcessTemplateLockProvider(),
                        clock: new FakeClock(),
                        logger: new FakeLogger(),
                        suppressModalDialogs: true);

                    var count1 = AwaitOnDispatcher(() => window.OpenExternalTemplateFilesAsync(new[] { file1 }));
                    Assert.Equal(1, count1);
                    var tabsAfterFirst = window.OpenTabCountForTest;

                    // 打开不同路径 -> 新标签页
                    var count2 = AwaitOnDispatcher(() => window.OpenExternalTemplateFilesAsync(new[] { file2 }));
                    Assert.Equal(1, count2);
                    Assert.Equal(tabsAfterFirst + 1, window.OpenTabCountForTest);

                    // 再次打开已有路径 file1 -> 激活复用，不增加标签数
                    var count3 = AwaitOnDispatcher(() => window.OpenExternalTemplateFilesAsync(new[] { file1 }));
                    Assert.Equal(1, count3);
                    Assert.Equal(tabsAfterFirst + 1, window.OpenTabCountForTest);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public async Task TC_SHL_04_FailClosedInvalidExternalOpenAndPipeSecurityAcl()
        {
            var dir = CreateTempDir();
            try
            {
                // 1. Named Pipe ACL 仅允许当前用户 SID 且禁止继承
                var pipeSecurity = SingleInstanceActivationService.BuildCurrentUserOnlyPipeSecurity();
                Assert.True(pipeSecurity.AreAccessRulesProtected);
                var rules = pipeSecurity.GetAccessRules(true, false, typeof(SecurityIdentifier)).Cast<PipeAccessRule>().ToList();
                Assert.Single(rules);
                using var currentIdentity = WindowsIdentity.GetCurrent();
                Assert.Equal(currentIdentity.User, rules[0].IdentityReference);
                Assert.Equal(System.Security.AccessControl.AccessControlType.Allow, rules[0].AccessControlType);

                // 2. 非法转发负载拦截与超限拒绝（R1-01 / R1-02）
                Assert.False(SingleInstanceActivationService.TryParsePayload(Array.Empty<byte>(), out _));
                Assert.False(SingleInstanceActivationService.TryParsePayload(Encoding.UTF8.GetBytes("not-json"), out _));
                Assert.False(SingleInstanceActivationService.TryParsePayload(Encoding.UTF8.GetBytes("{\"FilePaths\":[\"a\\u0000b.albl\"]}"), out _));
                Assert.False(SingleInstanceActivationService.TryParsePayload(new byte[SingleInstanceActivationService.MaxPayloadBytes + 10], out _));

                // 超过 32 个路径：命令行明确标记超限、转发服务明确拒绝不静默截断
                var tooManyArgs = Enumerable.Range(1, SingleInstanceActivationService.MaxPathsPerMessage + 5)
                    .Select(i => Path.Combine(dir, $"tpl_{i}.albl"))
                    .ToArray();
                var parsedTooMany = ShellCommandLineService.Parse(tooManyArgs);
                Assert.True(parsedTooMany.ExceededArgumentLimit);

                var unownedScope = "unowned_" + Guid.NewGuid().ToString("N");
                using (var clientOnly = new SingleInstanceActivationService(unownedScope))
                {
                    Assert.False(clientOnly.TryForwardToPrimaryInstance(tooManyArgs, out var limitErr, timeoutMs: 300));
                    Assert.False(string.IsNullOrWhiteSpace(limitErr));

                    // 无主实例监听时转发失败并给出脱敏提示
                    Assert.False(clientOnly.TryForwardToPrimaryInstance(new[] { Path.Combine(dir, "a.albl") }, out var unavailableErr, timeoutMs: 300));
                    Assert.False(string.IsNullOrWhiteSpace(unavailableErr));
                }

                // 模拟主实例启动竞态：副实例先开始转发，150ms 后主实例启动监听，退避重试成功送达
                var raceScope = "race_" + Guid.NewGuid().ToString("N");
                var raceReceived = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (var primaryRace = new SingleInstanceActivationService(raceScope))
                {
                    Assert.True(primaryRace.TryAcquirePrimaryInstance());
                    var delayedStart = Task.Run(async () =>
                    {
                        await Task.Delay(150);
                        primaryRace.StartListening(paths =>
                        {
                            raceReceived.TrySetResult(paths);
                            return Task.CompletedTask;
                        });
                    });

                    using var secondaryRace = new SingleInstanceActivationService(raceScope);
                    Assert.False(secondaryRace.TryAcquirePrimaryInstance());
                    Assert.True(secondaryRace.TryForwardToPrimaryInstance(new[] { Path.Combine(dir, "race.albl") }, out var raceErr, timeoutMs: 2500));
                    Assert.Null(raceErr);

                    await delayedStart;
                    var gotRace = await raceReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Single(gotRace);
                }

                // 模拟只连不发的慢客户端不阻塞后续正常转发（R2-02）
                var busyScope = "busy_" + Guid.NewGuid().ToString("N");
                var busyReceived = new TaskCompletionSource<IReadOnlyList<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
                using (var primaryBusy = new SingleInstanceActivationService(busyScope))
                {
                    Assert.True(primaryBusy.TryAcquirePrimaryInstance());
                    primaryBusy.StartListening(paths =>
                    {
                        busyReceived.TrySetResult(paths);
                        return Task.CompletedTask;
                    });

                    using var stalledClient = new NamedPipeClientStream(".", primaryBusy.PipeName, PipeDirection.Out, PipeOptions.None);
                    stalledClient.Connect(1500);
                    // stalledClient 故意不发送也不关闭

                    using var healthySecondary = new SingleInstanceActivationService(busyScope);
                    Assert.True(healthySecondary.TryForwardToPrimaryInstance(new[] { Path.Combine(dir, "healthy.albl") }, out var healthyErr, timeoutMs: 2000));
                    Assert.Null(healthyErr);

                    var gotHealthy = await busyReceived.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Assert.Single(gotHealthy);
                }

                // 3. 构造有效、损坏与高版本 .albl 文件
                var repo = new AlblTemplateRepository();
                var validPath = Path.Combine(dir, "valid.albl");
                await repo.SaveTemplateAsync(validPath, CreateSampleTemplate("Valid"));

                var corruptPath = Path.Combine(dir, "corrupt.albl");
                await File.WriteAllBytesAsync(corruptPath, Encoding.UTF8.GetBytes("corrupt-data"));

                var futurePath = Path.Combine(dir, "future.albl");
                using (var fs = new FileStream(futurePath, FileMode.Create))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    var m = zip.CreateEntry("manifest.json");
                    using (var sw = new StreamWriter(m.Open())) sw.Write("{\"schemaVersion\":99}");
                    var t = zip.CreateEntry("template.json");
                    using (var sw = new StreamWriter(t.Open())) sw.Write("{\"schemaVersion\":99,\"name\":\"Future\"}");
                    var r = zip.CreateEntry("runtime-state.json");
                    using (var sw = new StreamWriter(r.Open())) sw.Write("{}");
                }

                var missingPath = Path.Combine(dir, "missing.albl");
                var nonAlblPath = Path.Combine(dir, "readme.txt");
                await File.WriteAllTextAsync(nonAlblPath, "hello");

                RunOnStaThread(() =>
                {
                    var logger = new FakeLogger();
                    var window = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "config.json")),
                        backend: new FakeBackend(),
                        lockProvider: new CrossProcessTemplateLockProvider(),
                        clock: new FakeClock(),
                        logger: logger,
                        suppressModalDialogs: true);

                    Assert.Equal(1, AwaitOnDispatcher(() => window.OpenExternalTemplateFilesAsync(new[] { validPath })));
                    var stableTabCount = window.OpenTabCountForTest;

                    var openedBad = AwaitOnDispatcher(() => window.OpenExternalTemplateFilesAsync(new[]
                    {
                        missingPath,
                        nonAlblPath,
                        corruptPath,
                        futurePath,
                        "bad\0path.albl"
                    }));

                    Assert.Equal(0, openedBad);
                    Assert.Equal(stableTabCount, window.OpenTabCountForTest);

                    // R6-01：状态切换后（FindMissingFonts）抛异常时，完整回滚标签页集合、活动索引与原撤销栈
                    var secondValidPath = Path.Combine(dir, "throw_after_mutate.albl");
                    repo.SaveTemplateAsync(secondValidPath, CreateSampleTemplate("ThrowAfterMutate")).GetAwaiter().GetResult();

                    var faultWindow = new MainWindow(
                        repository: repo,
                        configService: new LocalAppConfigService(Path.Combine(dir, "config_fault.json")),
                        backend: new FakeBackend(),
                        lockProvider: new CrossProcessTemplateLockProvider(),
                        clock: new FakeClock(),
                        logger: logger,
                        suppressModalDialogs: true,
                        fontChecker: new ThrowOnTemplateNameFontChecker("ThrowAfterMutate"));

                    Assert.Equal(1, AwaitOnDispatcher(() => faultWindow.OpenExternalTemplateFilesAsync(new[] { validPath })));
                    var beforeFaultTabs = faultWindow.OpenTabCountForTest;
                    var beforeFaultTitle = faultWindow.Title;

                    // 在原模板中新增元素产生脏状态与撤销记录
                    faultWindow.InvokeDailyReadOnlyGuardCheck_AddText();
                    Assert.True(faultWindow.HandleCanvasLeftClickForTest(new CanvasPoint(20, 20), new CanvasSize(400, 250), clickCount: 1));
                    Assert.True(faultWindow.CanUndoForTest);

                    var faultOpened = AwaitOnDispatcher(() => faultWindow.OpenExternalTemplateFilesAsync(new[] { secondValidPath }));
                    Assert.Equal(0, faultOpened);
                    Assert.Equal(beforeFaultTabs, faultWindow.OpenTabCountForTest);
                    Assert.Equal(beforeFaultTitle, faultWindow.Title);
                    Assert.True(faultWindow.CanUndoForTest);
                });
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_SHL_05_CurrentUserShellRegistrationRepairAndCleanUnregister()
        {
            var dir = CreateTempDir();
            var testRoot = $@"Software\LabelCraft_ShellAssocTest_{Guid.NewGuid():N}";
            var classesRoot = $@"{testRoot}\Classes";
            try
            {
                var fakeExe1 = Path.Combine(dir, "v1", "LabelCraft.Desktop.exe");
                var fakeExe2 = Path.Combine(dir, "v2", "LabelCraft.Desktop.exe");
                var fakeDll = Path.Combine(dir, "v2", WindowsShellAssociationService.ShellExtDllFileName);
                Directory.CreateDirectory(Path.GetDirectoryName(fakeExe1)!);
                Directory.CreateDirectory(Path.GetDirectoryName(fakeExe2)!);
                File.WriteAllText(fakeExe1, "exe1");
                File.WriteAllText(fakeExe2, "exe2");
                File.WriteAllText(fakeDll, "dll2");

                // 首次注册（无 DLL）
                var r1 = WindowsShellAssociationService.RegisterCurrentUser(fakeExe1, shellExtDllPath: null, classesRootSubKey: classesRoot, notifyShell: false);
                Assert.True(r1.Succeeded);
                Assert.False(r1.ThumbnailHandlerRegistered);

                using (var key = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{WindowsShellAssociationService.ProgId}\shell\open\command"))
                {
                    Assert.Equal($"\"{fakeExe1}\" \"%1\"", key?.GetValue(null));
                }

                // 重复修复（新路径 + 有 DLL）
                var r2 = WindowsShellAssociationService.RegisterCurrentUser(fakeExe2, shellExtDllPath: fakeDll, classesRootSubKey: classesRoot, notifyShell: false);
                Assert.True(r2.Succeeded);
                Assert.True(r2.ThumbnailHandlerRegistered);

                using (var cmdKey = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{WindowsShellAssociationService.ProgId}\shell\open\command"))
                using (var iconKey = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{WindowsShellAssociationService.ProgId}\DefaultIcon"))
                using (var shellExKey = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\.albl\ShellEx\{WindowsShellAssociationService.ThumbnailHandlerShellExGuid}"))
                using (var inprocKey = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\CLSID\{WindowsShellAssociationService.ThumbnailProviderClsid}\InprocServer32"))
                {
                    Assert.Equal($"\"{fakeExe2}\" \"%1\"", cmdKey?.GetValue(null));
                    Assert.Equal($"\"{fakeExe2}\",0", iconKey?.GetValue(null));
                    Assert.Equal(WindowsShellAssociationService.ThumbnailProviderClsid, shellExKey?.GetValue(null));
                    Assert.Equal(fakeDll, inprocKey?.GetValue(null));
                    Assert.Equal("Apartment", inprocKey?.GetValue("ThreadingModel"));
                }

                // 若同目录存在独立模板文件图标 LabelCraftTemplate.ico，DefaultIcon 应优先指向独立文档图标以区分软件快捷方式
                var fakeTemplateIcon = Path.Combine(Path.GetDirectoryName(fakeExe2)!, WindowsShellAssociationService.TemplateFileIconFileName);
                File.WriteAllBytes(fakeTemplateIcon, new byte[] { 0, 0, 1, 0 });
                var rWithIcon = WindowsShellAssociationService.RegisterCurrentUser(fakeExe2, shellExtDllPath: fakeDll, classesRootSubKey: classesRoot, notifyShell: false);
                Assert.True(rWithIcon.Succeeded);
                using (var iconKey2 = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{WindowsShellAssociationService.ProgId}\DefaultIcon"))
                {
                    Assert.Equal($"\"{fakeTemplateIcon}\",0", iconKey2?.GetValue(null));
                }

                // 取消关联后彻底清理本应用键（含 .albl 空键无 PerceivedType 残留，R2-01）
                var u = WindowsShellAssociationService.UnregisterCurrentUser(classesRootSubKey: classesRoot, notifyShell: false);
                Assert.True(u.Succeeded);
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\.albl"));
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{WindowsShellAssociationService.ProgId}"));
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\CLSID\{WindowsShellAssociationService.ThumbnailProviderClsid}"));
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\.albl\ShellEx\{WindowsShellAssociationService.ThumbnailHandlerShellExGuid}"));

                // R3-01：若其他程序接管 .albl 默认关联，取消本应用关联时必须保留第三方默认值与 PerceivedType
                var r3 = WindowsShellAssociationService.RegisterCurrentUser(fakeExe2, shellExtDllPath: fakeDll, classesRootSubKey: classesRoot, notifyShell: false);
                Assert.True(r3.Succeeded);
                using (var extKey = Registry.CurrentUser.CreateSubKey($@"{classesRoot}\.albl", writable: true))
                {
                    extKey.SetValue(null, "OtherVendor.AlblApp", RegistryValueKind.String);
                    extKey.SetValue("PerceivedType", "document", RegistryValueKind.String);
                }

                var u3 = WindowsShellAssociationService.UnregisterCurrentUser(classesRootSubKey: classesRoot, notifyShell: false);
                Assert.True(u3.Succeeded);
                using (var extKey = Registry.CurrentUser.OpenSubKey($@"{classesRoot}\.albl"))
                {
                    Assert.NotNull(extKey);
                    Assert.Equal("OtherVendor.AlblApp", extKey!.GetValue(null));
                    Assert.Equal("document", extKey.GetValue("PerceivedType"));
                }
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\{WindowsShellAssociationService.ProgId}"));
                Assert.Null(Registry.CurrentUser.OpenSubKey($@"{classesRoot}\CLSID\{WindowsShellAssociationService.ThumbnailProviderClsid}"));
            }
            finally
            {
                Registry.CurrentUser.DeleteSubKeyTree(testRoot, throwOnMissingSubKey: false);
                Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void TC_SHL_08_FlatBrandAssetsAreCompleteAndFlatStyled()
        {
            var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            var brandDir = Path.Combine(repoRoot, "src", "LabelCraft.Desktop", "Assets", "Brand");
            Assert.True(Directory.Exists(brandDir));

            var mainSvg = File.ReadAllText(Path.Combine(brandDir, "LabelCraft.svg"));
            var smallSvg = File.ReadAllText(Path.Combine(brandDir, "LabelCraft-small.svg"));

            // 扁平化断言：无渐变、无 y="5" 3D 底座、使用 #0066CC 与 #FFFFFF
            Assert.DoesNotContain("linearGradient", mainSvg, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("y=\"5\"", mainSvg, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("#0066CC", mainSvg, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("#FFFFFF", mainSvg, StringComparison.OrdinalIgnoreCase);

            Assert.DoesNotContain("linearGradient", smallSvg, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("#0066CC", smallSvg, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("#FFFFFF", smallSvg, StringComparison.OrdinalIgnoreCase);

            // 全部二进制资源完整存在
            foreach (var name in new[] { "LabelCraft.ico", "favicon.ico", "LabelCraft-512.png", "LabelCraft-1024.png", "tray-16.png", "tray-20.png", "tray-32.png" })
            {
                var full = Path.Combine(brandDir, name);
                Assert.True(File.Exists(full), $"Missing brand asset: {name}");
                Assert.True(new FileInfo(full).Length > 100, $"Brand asset too small: {name}");
            }

            // 验证 LabelCraft.ico 包含 8 帧
            var icoBytes = File.ReadAllBytes(Path.Combine(brandDir, "LabelCraft.ico"));
            Assert.Equal(1, BitConverter.ToUInt16(icoBytes, 2)); // type = ICO
            Assert.Equal(8, BitConverter.ToUInt16(icoBytes, 4)); // 16,20,24,32,48,64,128,256
        }
    }
}
