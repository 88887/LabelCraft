using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using LabelCraft.Core.Batch;
using LabelCraft.Core.Configuration;
using LabelCraft.Core.Diagnostics;
using LabelCraft.Core.Errors;
using LabelCraft.Core.Models;
using LabelCraft.Core.Storage;
using LabelCraft.Core.Validation;
using LabelCraft.Desktop.Services;
using LabelCraft.Printing.Backends;
using SkiaSharp;
using Xunit;

namespace LabelCraft.Desktop.Tests
{
    public sealed class TemplateFileDropTests
    {
        private sealed class FixedClock : IClock
        {
            public DateTime Now { get; }
            public FixedClock(DateTime now) => Now = now;
        }

        private sealed class NoOpLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogWarning(string category, string errorCode, string message) { }
            public void LogError(string category, string errorCode, string message, Exception? exception = null) { }
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public string BackendName => "FakeTemplateDropBackend";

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

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken cancellationToken = default)
                => Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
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

        private static DragEventArgs CreateWpfDragEventArgs(
            RoutedEvent routedEvent,
            string[] filePaths,
            DependencyObject target)
        {
            var dataObject = new DataObject(DataFormats.FileDrop, filePaths);
            var ctor = typeof(DragEventArgs).GetConstructor(
                BindingFlags.Instance | BindingFlags.NonPublic,
                binder: null,
                types: new[]
                {
                    typeof(IDataObject),
                    typeof(DragDropKeyStates),
                    typeof(DragDropEffects),
                    typeof(DependencyObject),
                    typeof(Point)
                },
                modifiers: null);
            Assert.NotNull(ctor);
            var args = (DragEventArgs)ctor!.Invoke(new object[]
            {
                dataObject,
                DragDropKeyStates.None,
                DragDropEffects.All,
                target,
                new Point(10, 10)
            });
            args.RoutedEvent = routedEvent;
            args.Source = target;
            return args;
        }

        private static DragEventArgs DispatchWpfDragOver(UIElement target, string[] filePaths)
        {
            var previewArgs = CreateWpfDragEventArgs(DragDrop.PreviewDragOverEvent, filePaths, target);
            target.RaiseEvent(previewArgs);
            if (previewArgs.Handled)
            {
                return previewArgs;
            }

            var bubbleArgs = CreateWpfDragEventArgs(DragDrop.DragOverEvent, filePaths, target);
            target.RaiseEvent(bubbleArgs);
            return bubbleArgs;
        }

        private static DragEventArgs DispatchWpfDrop(UIElement target, string[] filePaths)
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var prevContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
            try
            {
                var previewArgs = CreateWpfDragEventArgs(DragDrop.PreviewDropEvent, filePaths, target);
                target.RaiseEvent(previewArgs);
                DragEventArgs result = previewArgs;
                if (!previewArgs.Handled)
                {
                    var bubbleArgs = CreateWpfDragEventArgs(DragDrop.DropEvent, filePaths, target);
                    target.RaiseEvent(bubbleArgs);
                    result = bubbleArgs;
                }

                // Pump dispatcher briefly so synchronous/fast async void continuations settle.
                PumpDispatcher(dispatcher, 3);

                return result;
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevContext);
            }
        }

        private static void PumpDispatcher(System.Windows.Threading.Dispatcher dispatcher, int passes = 1)
        {
            for (var i = 0; i < passes; i++)
            {
                var frame = new System.Windows.Threading.DispatcherFrame();
                dispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.ApplicationIdle,
                    new Action(() => frame.Continue = false));
                System.Windows.Threading.Dispatcher.PushFrame(frame);
            }
        }

        private static void WaitUntilOnDispatcher(Func<bool> predicate, int timeoutMs = 3000)
        {
            var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
            var prevContext = SynchronizationContext.Current;
            SynchronizationContext.SetSynchronizationContext(
                new System.Windows.Threading.DispatcherSynchronizationContext(dispatcher));
            try
            {
                var deadline = Environment.TickCount64 + timeoutMs;
                while (!predicate() && Environment.TickCount64 < deadline)
                {
                    PumpDispatcher(dispatcher, 1);
                    if (!predicate())
                    {
                        Thread.Sleep(15);
                    }
                }
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(prevContext);
            }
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

        private static void PlaceOneTextElementWithUndo(MainWindow win)
        {
            var surface = new CanvasSize(400, 250);
            win.InvokeDailyReadOnlyGuardCheck_AddText();
            Assert.True(win.HandleCanvasLeftClickForTest(new CanvasPoint(40, 40), surface, clickCount: 1));
        }

        private static MainWindow CreateWindow(string tempDir)
        {
            var win = new MainWindow(
                repository: new AlblTemplateRepository(),
                configService: new LocalAppConfigService(Path.Combine(tempDir, "cfg.json")),
                backend: new FakePrintBackend(),
                installedPrintersProvider: () => new[] { "Zebra ZT411" },
                clock: new FixedClock(new DateTime(2026, 12, 18, 9, 0, 0)),
                logger: new NoOpLogger(),
                suppressModalDialogs: true);
            win.SetAiHistoryStoreForTest(Path.Combine(tempDir, "ai-sessions"));
            return win;
        }

        private static string SaveValidTemplate(string path, string templateName, string? fontFamily = null)
        {
            var repo = new AlblTemplateRepository();
            var tpl = new LabelTemplate
            {
                TemplateId = Guid.NewGuid(),
                Name = templateName,
                Page = new PageSetup { LabelWidthMm = 80, LabelHeightMm = 50, Columns = 1, ColumnGapMm = 0, RowGapMm = 2 },
                CalibrationOffset = new PrintOffset { OffsetXMm = 0, OffsetYMm = 0 },
                Elements = new List<LabelElement>
                {
                    new TextElement
                    {
                        Id = "txt-1",
                        Name = "文本 1",
                        XMm = 5,
                        YMm = 5,
                        WidthMm = 60,
                        HeightMm = 12,
                        FontFamily = fontFamily ?? "Microsoft YaHei UI",
                        FontSizePt = 10,
                        Segments = new List<DataSegment>
                        {
                            DataSegment.Fixed(templateName)
                        }
                    }
                }
            };
            var loaded = new LoadedTemplate
            {
                Manifest = new TemplateManifest { TemplateId = tpl.TemplateId },
                Template = tpl,
                RuntimeState = new TemplateRuntimeState()
            };
            repo.SaveTemplateAsync(path, loaded).GetAwaiter().GetResult();
            return path;
        }

        private static string CreateCorruptedAlbl(string path)
        {
            File.WriteAllText(path, "not-a-valid-zip-albl-archive", Encoding.UTF8);
            return path;
        }

        private static string CreateHighVersionAlbl(string path)
        {
            var validPath = SaveValidTemplate(path, "高版本模板");
            using var archive = ZipFile.Open(validPath, ZipArchiveMode.Update);
            var manifestEntry = archive.GetEntry("manifest.json");
            Assert.NotNull(manifestEntry);
            manifestEntry!.Delete();
            var replacement = archive.CreateEntry("manifest.json");
            using var writer = new StreamWriter(replacement.Open(), new UTF8Encoding(false));
            writer.Write("{\"schemaVersion\":999,\"format\":\"albl\"}");
            return validPath;
        }

        private static string CreateTinyPngFile(string path)
        {
            using var bmp = new SKBitmap(24, 12, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var c = new SKCanvas(bmp)) c.Clear(SKColors.Black);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            File.WriteAllBytes(path, data.ToArray());
            return path;
        }

        private static string ComputeSha256(string path)
        {
            using var sha = SHA256.Create();
            using var stream = File.OpenRead(path);
            return Convert.ToHexString(sha.ComputeHash(stream));
        }

        [Fact]
        public void TemplateFileDropService_FiltersNormalizesAndExcludesDirectories()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDropSvc_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var fileA = Path.Combine(tempDir, "alpha.albl");
                var fileB = Path.Combine(tempDir, "BETA.ALBL");
                var fakeDir = Path.Combine(tempDir, "folder.albl");
                var txtFile = Path.Combine(tempDir, "notes.txt");
                Directory.CreateDirectory(fakeDir);
                File.WriteAllText(fileA, "a");
                File.WriteAllText(fileB, "b");
                File.WriteAllText(txtFile, "txt");

                var collapsedInvalidSegment = Path.Combine(tempDir, "bad|segment", "..", "alpha.albl");
                var extracted = TemplateFileDropService.ExtractTemplateFiles(new[]
                {
                    "",
                    "   ",
                    txtFile,
                    fakeDir,
                    "bad\0name.albl",
                    Path.Combine(tempDir, "invalid|name.albl"),
                    Path.Combine(tempDir, "bad<seg>", "c.albl"),
                    collapsedInvalidSegment,
                    fileA,
                    fileA.ToUpperInvariant(),
                    fileB,
                    Path.Combine(tempDir, ".", "alpha.albl")
                });

                Assert.Equal(2, extracted.Count);
                Assert.True(TemplateFileDropService.PathsEqual(fileA, extracted[0]));
                Assert.True(TemplateFileDropService.PathsEqual(fileB, extracted[1]));
                Assert.False(TemplateFileDropService.HasTemplateFiles(new[]
                {
                    txtFile,
                    fakeDir,
                    "bad\0name.albl",
                    Path.Combine(tempDir, "invalid|name.albl"),
                    collapsedInvalidSegment
                }));
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_FILE_15_SingleTemplateDrop_CaseInsensitive_DualModeAndInvalidRejection()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDrop15_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var lowerAlbl = SaveValidTemplate(Path.Combine(tempDir, "design_lower.albl"), "设计模式模板");
                var upperAlbl = SaveValidTemplate(Path.Combine(tempDir, "DAILY_UPPER.ALBL"), "日常模式模板");
                var txtFile = Path.Combine(tempDir, "readme.txt");
                File.WriteAllText(txtFile, "plain text");
                var fakeAlblDir = Path.Combine(tempDir, "sub.albl");
                Directory.CreateDirectory(fakeAlblDir);

                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    try
                    {
                        Assert.True(win.AllowDrop);
                        Assert.True(win.IsDesignModeForTest);

                        // Invalid files / directories: rejected with DragDropEffects.None and no popup
                        Assert.Equal(DragDropEffects.None, win.EvaluateWindowDragOverForTest(new[] { txtFile }));
                        Assert.Equal(DragDropEffects.None, win.EvaluateWindowDragOverForTest(new[] { fakeAlblDir }));
                        var notifBefore = win.LastNotificationMessage;
                        Assert.Equal(0, win.OpenDroppedTemplateFilesAsync(new[] { txtFile, fakeAlblDir }).GetAwaiter().GetResult());
                        Assert.Equal(notifBefore, win.LastNotificationMessage);

                        // Design mode: .albl drop opens template
                        Assert.Equal(DragDropEffects.Copy, win.EvaluateWindowDragOverForTest(new[] { lowerAlbl }));
                        Assert.Equal(1, win.OpenDroppedTemplateFilesAsync(new[] { lowerAlbl }).GetAwaiter().GetResult());
                        Assert.Equal("设计模式模板", win.CurrentTemplateForTest?.Name);

                        // Daily Print mode: .ALBL (uppercase) drop opens template while preserving read-only guard
                        win.SetDesignMode(false);
                        Assert.False(win.IsDesignModeForTest);
                        Assert.Equal(DragDropEffects.Copy, win.EvaluateWindowDragOverForTest(new[] { upperAlbl }));
                        Assert.Equal(1, win.OpenDroppedTemplateFilesAsync(new[] { upperAlbl }).GetAwaiter().GetResult());
                        Assert.False(win.IsDesignModeForTest);
                        Assert.Equal("日常模式模板", win.CurrentTemplateForTest?.Name);

                        var elemCountBefore = win.CurrentTemplateForTest!.Elements.Count;
                        win.InvokeDailyReadOnlyGuardCheck_AddText();
                        Assert.Equal(elemCountBefore, win.CurrentTemplateForTest.Elements.Count);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_FILE_16_MultiFileAndMixedDrop_OrderedDeduplicatedAndEmptyRejection()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDrop16_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var firstAlbl = SaveValidTemplate(Path.Combine(tempDir, "one.albl"), "模板一");
                var secondAlbl = SaveValidTemplate(Path.Combine(tempDir, "two.ALBL"), "模板二");
                var txtFile = Path.Combine(tempDir, "ignore.txt");
                File.WriteAllText(txtFile, "ignored");
                var dirPath = Path.Combine(tempDir, "dir");
                Directory.CreateDirectory(dirPath);

                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    try
                    {
                        // Mixed batch with duplicate path in different case
                        var opened = win.OpenDroppedTemplateFilesAsync(new[]
                        {
                            txtFile,
                            firstAlbl,
                            dirPath,
                            firstAlbl.ToUpperInvariant(),
                            secondAlbl
                        }).GetAwaiter().GetResult();

                        Assert.Equal(2, opened);
                        Assert.Equal(2, win.OpenTabCountForTest);
                        Assert.Equal(1, win.ActiveTabIndexForTest);
                        Assert.Equal("模板二", win.CurrentTemplateForTest?.Name);

                        // Switch to first tab to confirm ordering
                        Assert.True(win.SwitchToTabForTest(0));
                        Assert.Equal("模板一", win.CurrentTemplateForTest?.Name);

                        // Batch with invalid-char paths + valid files: invalid paths filtered out, valid files open without error popup
                        var invalidCharPath = Path.Combine(tempDir, "bad|file.albl");
                        var nullCharPath = "bad\0path.albl";
                        Assert.Equal(DragDropEffects.None, win.EvaluateWindowDragOverForTest(new[] { invalidCharPath, nullCharPath }));
                        var notifBeforeInvalid = win.LastNotificationMessage;
                        Assert.Equal(0, win.OpenDroppedTemplateFilesAsync(new[] { invalidCharPath, nullCharPath }).GetAwaiter().GetResult());
                        Assert.Equal(notifBeforeInvalid, win.LastNotificationMessage);

                        // Batch without any .albl changes nothing and raises no notification
                        var tabCountBefore = win.OpenTabCountForTest;
                        var notifBefore = win.LastNotificationMessage;
                        Assert.Equal(0, win.OpenDroppedTemplateFilesAsync(new[] { txtFile, dirPath }).GetAwaiter().GetResult());
                        Assert.Equal(tabCountBefore, win.OpenTabCountForTest);
                        Assert.Equal(notifBefore, win.LastNotificationMessage);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_FILE_17_TabReuse_ReplaceUntouchedDemo_PreserveModifiedAndUnsavedOpenTab()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDrop17_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var fileA = SaveValidTemplate(Path.Combine(tempDir, "alpha.albl"), "模板 Alpha");
                var fileB = SaveValidTemplate(Path.Combine(tempDir, "beta.albl"), "模板 Beta");

                // Scenario 1: Untouched initial default demo is replaced; unsaved open tab is switched to without losing edits or undo stack
                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    try
                    {
                        // Initial untouched demo tab replaced by alpha.albl
                        Assert.Equal(1, win.OpenDroppedTemplateFilesAsync(new[] { fileA }).GetAwaiter().GetResult());
                        Assert.Equal(1, win.OpenTabCountForTest);
                        Assert.Equal("模板 Alpha", win.CurrentTemplateForTest?.Name);

                        // Make an unsaved edit with undo history in alpha.albl
                        var origCount = win.CurrentTemplateForTest!.Elements.Count;
                        PlaceOneTextElementWithUndo(win);
                        Assert.Equal(origCount + 1, win.CurrentTemplateForTest.Elements.Count);

                        // Drop beta.albl -> appends tab 2
                        Assert.Equal(1, AwaitOnDispatcher(() => win.OpenDroppedTemplateFilesAsync(new[] { fileB })));
                        Assert.Equal(2, win.OpenTabCountForTest);
                        Assert.Equal(1, win.ActiveTabIndexForTest);
                        Assert.Equal("模板 Beta", win.CurrentTemplateForTest?.Name);

                        // Re-drop alpha.albl (uppercase path) -> switches back to tab 0, preserving unsaved element and undo stack
                        Assert.Equal(1, AwaitOnDispatcher(() => win.OpenDroppedTemplateFilesAsync(new[] { fileA.ToUpperInvariant() })));
                        Assert.Equal(2, win.OpenTabCountForTest);
                        Assert.Equal(0, win.ActiveTabIndexForTest);
                        Assert.Equal("模板 Alpha", win.CurrentTemplateForTest?.Name);
                        Assert.Equal(origCount + 1, win.CurrentTemplateForTest!.Elements.Count);

                        // Undo stack still intact!
                        win.TriggerUndoForTest();
                        Assert.NotNull(win.CurrentTemplateForTest);
                        Assert.Equal(origCount, win.CurrentTemplateForTest!.Elements.Count);
                    }
                    finally
                    {
                        win.Close();
                    }
                });

                // Scenario 2: Modified initial default demo tab is preserved when dropping a new .albl
                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    try
                    {
                        PlaceOneTextElementWithUndo(win);
                        Assert.Equal(1, AwaitOnDispatcher(() => win.OpenDroppedTemplateFilesAsync(new[] { fileA })));
                        Assert.Equal(2, win.OpenTabCountForTest);
                        Assert.Equal(1, win.ActiveTabIndexForTest);
                        Assert.Equal("模板 Alpha", win.CurrentTemplateForTest?.Name);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_FILE_18_CorruptedHighVersionAndMissingFontDrop_FailClosedPreservesOriginalAndContinuesBatch()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDrop18_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var corruptPath = CreateCorruptedAlbl(Path.Combine(tempDir, "corrupt.albl"));
                var highVerPath = CreateHighVersionAlbl(Path.Combine(tempDir, "highver.albl"));
                var missingFontPath = SaveValidTemplate(
                    Path.Combine(tempDir, "missing_font.albl"),
                    "缺字体模板",
                    fontFamily: "LabelCraft_NonExistent_Font_XYZ_999");
                var validPath = SaveValidTemplate(Path.Combine(tempDir, "good.albl"), "合法模板");

                var corruptHashBefore = ComputeSha256(corruptPath);
                var highVerHashBefore = ComputeSha256(highVerPath);

                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    try
                    {
                        // Corrupted .albl fail-closed
                        Assert.Equal(0, win.OpenDroppedTemplateFilesAsync(new[] { corruptPath }).GetAwaiter().GetResult());
                        Assert.Contains(LabelCraftErrorCode.TemplateCorrupted.ToString(), win.StatusBarText.Text);
                        Assert.DoesNotContain("Exception", win.LastNotificationMessage ?? string.Empty);
                        Assert.Equal(corruptHashBefore, ComputeSha256(corruptPath));

                        // High-version .albl fail-closed
                        Assert.Equal(0, win.OpenDroppedTemplateFilesAsync(new[] { highVerPath }).GetAwaiter().GetResult());
                        Assert.Contains(LabelCraftErrorCode.TemplateVersionUnsupported.ToString(), win.StatusBarText.Text);
                        Assert.DoesNotContain("Exception", win.LastNotificationMessage ?? string.Empty);
                        Assert.Equal(highVerHashBefore, ComputeSha256(highVerPath));

                        // Missing font .albl opens with immediate FontMissing warning
                        Assert.Equal(1, win.OpenDroppedTemplateFilesAsync(new[] { missingFontPath }).GetAwaiter().GetResult());
                        Assert.Equal("缺字体模板", win.CurrentTemplateForTest?.Name);
                        Assert.Contains(win.LastValidationIssues, i => i.ErrorCode == LabelCraftErrorCode.FontMissing);

                        // Mixed batch: corrupted + high version + valid -> valid still opens and becomes active
                        var opened = win.OpenDroppedTemplateFilesAsync(new[] { corruptPath, highVerPath, validPath })
                            .GetAwaiter().GetResult();
                        Assert.Equal(1, opened);
                        Assert.Equal("合法模板", win.CurrentTemplateForTest?.Name);
                        Assert.Equal(corruptHashBefore, ComputeSha256(corruptPath));
                        Assert.Equal(highVerHashBefore, ComputeSha256(highVerPath));
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_FILE_19_AiPanelDropCoordination_TemplatesOpenAndPureAttachmentsPreserved()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDrop19_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var tplA = SaveValidTemplate(Path.Combine(tempDir, "ai_drop_a.albl"), "AI 拖入模板 A");
                var tplB = SaveValidTemplate(Path.Combine(tempDir, "ai_drop_b.albl"), "AI 拖入模板 B");
                var pngPath = CreateTinyPngFile(Path.Combine(tempDir, "ref.png"));

                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    try
                    {
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.True(win.IsAiPanelExpandedForTest);

                        // 1. Pure .albl dropped on AI panel -> opens template, no AI attachment added
                        Assert.Equal(DragDropEffects.Copy, win.EvaluateAiPanelFileDropDragOver(new[] { tplA }));
                        Assert.True(AwaitOnDispatcher(() => win.HandleAiPanelFileDropAsync(new[] { tplA })));
                        Assert.Equal("AI 拖入模板 A", win.CurrentTemplateForTest?.Name);
                        Assert.Empty(win.PendingAiAttachmentsForTest);

                        // 2. Mixed .albl + image dropped on AI panel -> opens template, ignores image for AI attachments
                        Assert.Equal(DragDropEffects.Copy, win.EvaluateAiPanelFileDropDragOver(new[] { tplB, pngPath }));
                        Assert.True(AwaitOnDispatcher(() => win.HandleAiPanelFileDropAsync(new[] { tplB, pngPath })));
                        Assert.Equal("AI 拖入模板 B", win.CurrentTemplateForTest?.Name);
                        Assert.Empty(win.PendingAiAttachmentsForTest);

                        // 3. Pure image dropped on AI panel -> preserves original AI attachment behavior
                        var tabCountBefore = win.OpenTabCountForTest;
                        Assert.Equal(DragDropEffects.Copy, win.EvaluateAiPanelFileDropDragOver(new[] { pngPath }));
                        Assert.True(AwaitOnDispatcher(() => win.HandleAiPanelFileDropAsync(new[] { pngPath })));
                        Assert.Equal(tabCountBefore, win.OpenTabCountForTest);
                        Assert.Single(win.PendingAiAttachmentsForTest);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }

        [Fact]
        public void TC_FILE_15_19_RealWpfDragDropRouting_Canvas_TextBox_AndAiPanelSingleExecution()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "LabelCraftDropRoute_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var tplA = SaveValidTemplate(Path.Combine(tempDir, "route_a.albl"), "路由模板 A");
                var tplB = SaveValidTemplate(Path.Combine(tempDir, "route_b.albl"), "路由模板 B");
                var pngPath = CreateTinyPngFile(Path.Combine(tempDir, "route_ref.png"));
                var txtPath = Path.Combine(tempDir, "notes.txt");
                File.WriteAllText(txtPath, "plain");

                RunOnSta(() =>
                {
                    var win = CreateWindow(tempDir);
                    try
                    {
                        win.SetAiAssistantPanelExpanded(true);
                        var canvas = Assert.IsType<System.Windows.Controls.Canvas>(win.FindName("DesignerSelectionOverlay"));
                        var propXBox = Assert.IsType<System.Windows.Controls.TextBox>(win.FindName("PropXBox"));
                        var aiPanel = Assert.IsType<System.Windows.Controls.Border>(win.FindName("AiAssistantPanel"));
                        var aiPromptBox = Assert.IsType<System.Windows.Controls.TextBox>(win.FindName("AiPromptInputBox"));

                        // 1. Non-.albl dragged onto canvas and regular TextBox -> rejected (None) with no popup
                        var canvasReject = DispatchWpfDragOver(canvas, new[] { txtPath });
                        Assert.Equal(DragDropEffects.None, canvasReject.Effects);
                        var textBoxReject = DispatchWpfDragOver(propXBox, new[] { txtPath });
                        Assert.Equal(DragDropEffects.None, textBoxReject.Effects);

                        var notifBefore = win.LastNotificationMessage;
                        DispatchWpfDrop(canvas, new[] { txtPath });
                        Assert.Equal(0, win.DroppedTemplateOpenInvocationCountForTest);
                        Assert.Equal(notifBefore, win.LastNotificationMessage);

                        // 2. .albl dragged onto canvas -> Window PreviewDragOver/PreviewDrop handles once
                        var canvasAccept = DispatchWpfDragOver(canvas, new[] { tplA });
                        Assert.Equal(DragDropEffects.Copy, canvasAccept.Effects);
                        Assert.True(canvasAccept.Handled);

                        var canvasDrop = DispatchWpfDrop(canvas, new[] { tplA });
                        Assert.True(canvasDrop.Handled);
                        Assert.Equal(1, win.DroppedTemplateOpenInvocationCountForTest);
                        Assert.Equal("路由模板 A", win.CurrentTemplateForTest?.Name);

                        // 3. Mixed (.albl + png) dragged onto AiPromptInputBox -> Window PreviewDrop intercepts once, no AI attachment added
                        var aiPromptAccept = DispatchWpfDragOver(aiPromptBox, new[] { tplB, pngPath });
                        Assert.Equal(DragDropEffects.Copy, aiPromptAccept.Effects);
                        Assert.True(aiPromptAccept.Handled);

                        var aiPromptDrop = DispatchWpfDrop(aiPromptBox, new[] { tplB, pngPath });
                        Assert.True(aiPromptDrop.Handled);
                        Assert.Equal(2, win.DroppedTemplateOpenInvocationCountForTest);
                        Assert.Equal("路由模板 B", win.CurrentTemplateForTest?.Name);
                        Assert.Empty(win.PendingAiAttachmentsForTest);

                        // 4. Pure png dragged onto AiAssistantPanel & AiPromptInputBox -> tunnels past Window, handled by AI panel
                        var aiPngHover = DispatchWpfDragOver(aiPanel, new[] { pngPath });
                        Assert.Equal(DragDropEffects.Copy, aiPngHover.Effects);
                        Assert.True(aiPngHover.Handled);

                        var tabCountBefore = win.OpenTabCountForTest;
                        var aiPngDrop = DispatchWpfDrop(aiPromptBox, new[] { pngPath });
                        Assert.True(aiPngDrop.Handled);
                        WaitUntilOnDispatcher(() => win.PendingAiAttachmentsForTest.Count == 1);
                        Assert.Equal(2, win.DroppedTemplateOpenInvocationCountForTest);
                        Assert.Equal(tabCountBefore, win.OpenTabCountForTest);
                        Assert.Single(win.PendingAiAttachmentsForTest);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true);
            }
        }
    }
}
