using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using AutoLabel.Ai.Client;
using AutoLabel.Ai.Models;
using AutoLabel.Core.Batch;
using AutoLabel.Core.Configuration;
using AutoLabel.Core.Diagnostics;
using AutoLabel.Core.Models;
using AutoLabel.Core.Storage;
using AutoLabel.Core.Validation;
using AutoLabel.Printing.Backends;
using SkiaSharp;
using Xunit;

namespace AutoLabel.Desktop.Tests
{
    public sealed class AiAssistantPanelTests
    {
        private static void RunOnSta(Action action)
        {
            Exception? captured = null;
            var thread = new Thread(() =>
            {
                try { action(); }
                catch (Exception ex) { captured = ex; }
                finally { System.Windows.Threading.Dispatcher.CurrentDispatcher.InvokeShutdown(); }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            if (captured != null) ExceptionDispatchInfo.Capture(captured).Throw();
        }

        private static byte[] CreateTinyPng()
        {
            using var bmp = new SKBitmap(24, 12, SKColorType.Bgra8888, SKAlphaType.Premul);
            using (var c = new SKCanvas(bmp)) c.Clear(SKColors.Black);
            using var img = SKImage.FromBitmap(bmp);
            using var data = img.Encode(SKEncodedImageFormat.Png, 100);
            return data.ToArray();
        }

        private static MainWindow CreateWindow(string tempDir, FakePrintBackend backend)
        {
            return new MainWindow(
                repository: new AlblTemplateRepository(),
                configService: new LocalAppConfigService(Path.Combine(tempDir, "cfg.json")),
                backend: backend,
                installedPrintersProvider: () => new[] { "Zebra ZT411" },
                clock: new FixedClock(new DateTime(2026, 12, 16, 12, 0, 0)),
                logger: new NoOpLogger(),
                suppressModalDialogs: true);
        }

        [Fact]
        public void TC_AI_01_RightPanelLayout_Toggle_ResizeBounds_AndDailyModeReadOnlyGuard()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "AutoLabelDesktopAi01_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        var toggleBtn = Assert.IsType<Button>(win.FindName("AiAssistantToggleBtn"));
                        var aiPanel = Assert.IsType<Border>(win.FindName("AiAssistantPanel"));
                        var aiCol = Assert.IsType<ColumnDefinition>(win.FindName("AiAssistantPanelCol"));
                        var legacyInspectorProp = Assert.IsType<TextBox>(win.FindName("PropXBox"));

                        // Design mode: AI toggle visible, panel initially collapsed, legacy inspector element preserved
                        Assert.Equal(Visibility.Visible, toggleBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, aiPanel.Visibility);
                        Assert.NotNull(legacyInspectorProp);

                        // Expand panel: default 360px, bounds 280..480px
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.True(win.IsAiPanelExpandedForTest);
                        Assert.Equal(Visibility.Visible, aiPanel.Visibility);
                        Assert.Equal(360.0, aiCol.Width.Value, 1);
                        Assert.Equal(280.0, aiCol.MinWidth, 1);
                        Assert.Equal(480.0, aiCol.MaxWidth, 1);

                        // Resize clamping to bounds
                        win.SetAiPanelWidthForTest(200.0);
                        Assert.Equal(280.0, aiCol.Width.Value, 1);
                        win.SetAiPanelWidthForTest(600.0);
                        Assert.Equal(480.0, aiCol.Width.Value, 1);

                        // Collapse back
                        win.SetAiAssistantPanelExpanded(false);
                        Assert.False(win.IsAiPanelExpandedForTest);
                        Assert.Equal(Visibility.Collapsed, aiPanel.Visibility);
                        Assert.Equal(0.0, aiCol.Width.Value, 1);

                        // Expand then switch to Daily Print Mode -> AI toggle & panel strictly hidden
                        win.SetAiAssistantPanelExpanded(true);
                        win.SetDesignMode(false);
                        Assert.Equal(Visibility.Collapsed, toggleBtn.Visibility);
                        Assert.Equal(Visibility.Collapsed, aiPanel.Visibility);
                        Assert.Equal(0.0, aiCol.Width.Value, 1);

                        // Trying to expand in Daily Print Mode is rejected
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.False(win.IsAiPanelExpandedForTest);
                        Assert.Equal(Visibility.Collapsed, aiPanel.Visibility);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void TC_AI_02_04_ManualApplyAndSingleStepUndoRestoresTemplateAndLogoAssetsWithoutPrinting()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "AutoLabelDesktopAi02_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        win.SetAiAssistantPanelExpanded(true);
                        Assert.True(win.AddImageAttachmentBytes("logo.png", CreateTinyPng(), AiAttachmentKind.EmbeddedImageAsset));
                        var logoAssetName = win.PendingAiAttachmentsForTest[0].RegisteredAssetFileName!;
                        Assert.False(string.IsNullOrWhiteSpace(logoAssetName));

                        var fakeClient = new StubAiChatClient($$"""
                        {
                          "message": "已新增公司 Logo 元素",
                          "mode": "patch",
                          "patch": {
                            "name": "AI精修模板",
                            "upsertElements": [
                              {
                                "type": "image",
                                "id": "el_ai_logo",
                                "name": "AI Logo",
                                "xMm": 55,
                                "yMm": 4,
                                "widthMm": 16,
                                "heightMm": 8,
                                "assetFileName": "{{logoAssetName}}",
                                "keepAspectRatio": true
                              }
                            ]
                          }
                        }
                        """);

                        win.SetAiServicesForTest(fakeClient, settings: new AiAssistantSettings
                        {
                            EndpointUrl = "http://127.0.0.1:11434/v1",
                            Model = "qwen2.5-vl:7b",
                            TimeoutSeconds = 30
                        });

                        var initialName = win.CurrentTemplateForTest!.Name;
                        var initialCount = win.CurrentTemplateForTest.Elements.Count;

                        var proposal = win.SendAiPromptFromUiAsync("右上角加入公司 Logo").GetAwaiter().GetResult();
                        Assert.NotNull(proposal);
                        Assert.True(proposal!.CanApply);

                        // Before clicking Apply: memory template, assets, and print queue are untouched
                        Assert.Equal(initialName, win.CurrentTemplateForTest.Name);
                        Assert.Equal(initialCount, win.CurrentTemplateForTest.Elements.Count);
                        Assert.Equal(0, backend.PrintCallCount);

                        // Apply proposal manually
                        Assert.True(win.TryApplyAiProposal(proposal));
                        Assert.Equal("AI精修模板", win.CurrentTemplateForTest.Name);
                        Assert.Equal(initialCount + 1, win.CurrentTemplateForTest.Elements.Count);
                        Assert.True(win.CurrentAssetsForTest!.ContainsKey(logoAssetName));
                        Assert.True(win.UndoRedo.CanUndo);
                        Assert.Equal(0, backend.PrintCallCount);

                        // Single-step Undo must revert BOTH template and registered logo asset
                        win.TriggerUndoForTest();
                        Assert.Equal(initialName, win.CurrentTemplateForTest.Name);
                        Assert.Equal(initialCount, win.CurrentTemplateForTest.Elements.Count);
                        Assert.False(win.CurrentAssetsForTest!.ContainsKey(logoAssetName));

                        // Re-applying an already applied proposal must be rejected (R1-01)
                        Assert.False(win.TryApplyAiProposal(proposal));
                        Assert.Equal(initialName, win.CurrentTemplateForTest.Name);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        [Fact]
        public void TC_AI_02_StaleProposalRejectedAfterManualEditOrDocumentSwitch()
        {
            var tempDir = Path.Combine(Path.GetTempPath(), "AutoLabelDesktopAiR101_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                RunOnSta(() =>
                {
                    var backend = new FakePrintBackend();
                    var win = CreateWindow(tempDir, backend);
                    try
                    {
                        win.SetAiAssistantPanelExpanded(true);
                        var fakeClient = new StubAiChatClient("""
                        {
                          "message": "已修改模板名称",
                          "mode": "patch",
                          "patch": {
                            "name": "旧AI方案名称"
                          }
                        }
                        """);
                        win.SetAiServicesForTest(fakeClient, settings: new AiAssistantSettings
                        {
                            EndpointUrl = "http://127.0.0.1:11434/v1",
                            Model = "qwen2.5-vl:7b",
                            TimeoutSeconds = 30
                        });

                        // Case 1: Manual edit after proposal generation invalidates stale proposal.
                        var proposal1 = win.SendAiPromptFromUiAsync("修改标题").GetAwaiter().GetResult();
                        Assert.NotNull(proposal1);
                        Assert.True(proposal1!.CanApply);

                        win.CurrentTemplateForTest!.Name = "用户手动修改后的标题";
                        Assert.False(win.TryApplyAiProposal(proposal1));
                        Assert.Equal("用户手动修改后的标题", win.CurrentTemplateForTest.Name);

                        // Case 2: Switching to a newly created document tab invalidates stale proposal from previous tab.
                        var proposal2 = win.SendAiPromptFromUiAsync("再次修改标题").GetAwaiter().GetResult();
                        Assert.NotNull(proposal2);
                        Assert.True(proposal2!.CanApply);

                        win.TriggerNewTemplateForTest();
                        var newTabName = win.CurrentTemplateForTest!.Name;
                        Assert.False(win.TryApplyAiProposal(proposal2));
                        Assert.Equal(newTabName, win.CurrentTemplateForTest.Name);

                        // Case 3: Unbound proposal (not registered by SendAiPromptFromUiAsync) fails closed (R2-01).
                        var unboundProposal = new AiEditProposal
                        {
                            Succeeded = true,
                            ActionKind = AiProposedActionKind.Patch,
                            CandidateTemplate = AutoLabel.Core.Editing.TemplateEditingHelper.CloneTemplate(win.CurrentTemplateForTest)
                        };
                        unboundProposal.CandidateTemplate.Name = "未绑定外部伪造方案";
                        Assert.False(win.TryApplyAiProposal(unboundProposal));
                        Assert.Equal(newTabName, win.CurrentTemplateForTest.Name);
                    }
                    finally
                    {
                        win.Close();
                    }
                });
            }
            finally
            {
                if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
            }
        }

        private sealed class StubAiChatClient : IAiChatClient
        {
            private readonly string _responseContent;
            public StubAiChatClient(string responseContent) => _responseContent = responseContent;

            public Task<AiChatResponse> SendChatAsync(AiChatRequest request, AiAssistantSettings settings, CancellationToken ct = default) =>
                Task.FromResult(new AiChatResponse { Succeeded = true, Content = _responseContent });

            public Task<AiConnectionTestResult> TestConnectionAsync(AiAssistantSettings settings, CancellationToken ct = default) =>
                Task.FromResult(new AiConnectionTestResult { Succeeded = true, Message = "OK" });
        }

        private sealed class FakePrintBackend : IPrintBackend
        {
            public int PrintCallCount { get; private set; }
            public string BackendName => "FakeAiTestBackend";

            public PrinterMediaInfo QueryPrinterMedia(string printerName) => new PrinterMediaInfo
            {
                PrinterName = printerName ?? string.Empty,
                IsAvailable = true,
                DpiX = 203,
                DpiY = 203,
                PaperSizeAvailable = true,
                PaperWidthMm = 80,
                PaperHeightMm = 50
            };

            public PrinterStatusInfo QueryPrinterStatus(string printerName) => new PrinterStatusInfo
            {
                PrinterName = printerName ?? string.Empty,
                IsOnline = true,
                StatusText = "就绪"
            };

            public Task<PrintSubmitResult> SubmitAsync(PrintJobContext job, CancellationToken ct = default)
            {
                PrintCallCount++;
                return Task.FromResult(new PrintSubmitResult { Submitted = true, RowsSubmitted = job.Rows.Count });
            }
        }

        private sealed class FixedClock : IClock
        {
            public FixedClock(DateTime now) => Now = now;
            public DateTime Now { get; }
        }

        private sealed class NoOpLogger : IDiagnosticLogger
        {
            public void LogInfo(string category, string message) { }
            public void LogError(string category, string errorCode, string safeMessage, Exception? exception = null) { }
        }
    }
}
